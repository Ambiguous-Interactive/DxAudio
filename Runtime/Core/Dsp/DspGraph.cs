namespace WallstopStudios.DxAudio
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Runtime.CompilerServices;
    using System.Threading;

    /// <summary>A signal graph: an external input and/or internal <see cref="DspSource"/> roots fan out into parallel branches that sum into one output.</summary>
    /// <remarks>
    /// A chain runs stages in series. A graph runs stages in parallel instead: each node holds either a
    /// <see cref="DspChain"/> or a root <see cref="DspSource"/>, an edge carries a node's output into a later chain
    /// node, and a node that takes several edges sums them. A node with several outgoing edges feeds every one
    /// (fan-out), and a node with several incoming edges sums them (fan-in).
    ///
    /// Branches report their own delay, so two branches that reach the same node would arrive out of step. The graph
    /// delays the shorter branch on the edge that joins them, which keeps every path aligned, and reports the longest
    /// path as <see cref="LatencySamples"/>. A branch that adds no delay therefore needs no buffer.
    ///
    /// <see cref="TryPrepare"/> sizes every buffer and refuses a cycle, a stray node or a graph over the size budget
    /// before any audio runs. <see cref="Process"/> then allocates nothing, logs nothing, takes no lock and throws
    /// nothing for a prepared shape. Like a chain, a graph is built and prepared before a block runs it: preparing one
    /// while another thread is inside <see cref="Process"/> would hand that block half a graph.
    /// During a graph call, callbacks cannot edit the graph, prepare it, reset it or process another block on it.
    /// Make those changes between calls on the owning thread.
    /// </remarks>
    public sealed class DspGraph
    {
        /// <summary>How many nodes one graph holds.</summary>
        public const int MaximumNodes = 64;

        /// <summary>How many edges one graph holds, counted in one direction each.</summary>
        public const int MaximumEdges = 128;

        /// <summary>The most memory one prepared graph may reserve, in bytes.</summary>
        /// <remarks>
        /// A graph sizes a buffer per node and a delay line per edge that needs one, so its cost grows with every
        /// block shape. Two mebibytes remains the hard memory guard across flattened multi-module graphs; a graph that
        /// asks for more is refused in <see cref="TryPrepare"/> rather than allocated.
        /// </remarks>
        public const int MaximumPreparedBytes = 2 * 1024 * 1024;

        internal const string BusyMessage = "Wait for the current graph or parameter update to finish.";

        private const int ControlSubBlockFrames = 32;

        private static readonly string[] DefaultNodePaths = CreateDefaultNodePaths();

        /// <summary>How many nodes the graph holds.</summary>
        public int NodeCount { get; private set; }

        /// <summary>How many edges the graph holds.</summary>
        public int EdgeCount { get; private set; }

        /// <summary>Whether <see cref="TryPrepare"/> accepted this graph, so <see cref="Process"/> runs it.</summary>
        public bool IsPrepared { get; private set; }

        /// <summary>The delay of the longest path from the input to the output, in samples; zero until prepared.</summary>
        public int LatencySamples { get; private set; }

        /// <summary>How many bytes <see cref="TryPrepare"/> reserved; zero until prepared.</summary>
        public int PreparedBytes { get; private set; }

        /// <summary>Prepared sample rate in hertz; zero until prepared.</summary>
        public int SampleRate { get; private set; }

        /// <summary>Prepared interleaved channel count; zero until prepared.</summary>
        public int Channels => IsPrepared ? _channels : 0;

        /// <summary>Prepared maximum block length in frames; zero until prepared.</summary>
        public int MaxBlockSize => IsPrepared ? _blockFrames : 0;

        /// <summary>Prepared external input node index, or -1 for a source-only graph or an unprepared graph.</summary>
        public int InputNode => IsPrepared ? _input : -1;

        /// <summary>Prepared output node index, or -1 until prepared.</summary>
        public int OutputNode => IsPrepared ? _output : -1;

        // A layout failure clears IsPrepared. Reuse the input unless an edit connected another signal.
        internal int ReusableInput => 0 <= _input && _input < NodeCount && _sources[_input] == null && !HasIncomingAudioEdge(_input) ? _input : -1;

        /// <summary>Monotonic revision incremented whenever topology or prepared layout changes.</summary>
        internal int StructureVersion { get; private set; }
        internal bool IsBusy => 0 < _activeCalls || 0 < Volatile.Read(ref _controlCalls) || ControlScope.SharesModule(this);

        private readonly DspChain[] _chains = new DspChain[MaximumNodes];
        private readonly DspSource[] _sources = new DspSource[MaximumNodes];
        private readonly string[] _nodePaths = new string[MaximumNodes];
        private readonly ulong[] _nodeInstances = new ulong[MaximumNodes];
        private readonly int[] _edgeFrom = new int[MaximumEdges];
        private readonly int[] _edgeTo = new int[MaximumEdges];
        private readonly DspPortKind[] _edgeKind = new DspPortKind[MaximumEdges];
        private readonly string[] _edgeTargetKey = new string[MaximumEdges];
        private readonly int[] _edgeTargetEffectIndex = new int[MaximumEdges];
        private DspEffect[] _edgeEffects = Array.Empty<DspEffect>();
        private int[] _sharedKnobs = Array.Empty<int>();
        private readonly float[] _edgeAttenuator = new float[MaximumEdges];
        private readonly float[] _edgeOffset = new float[MaximumEdges];
        private readonly bool[] _edgeTargetWriteOnly = new bool[MaximumEdges];
        private readonly bool[] _edgeTargetGate = new bool[MaximumEdges]; // Set for each control edge when the graph prepares.
        private readonly bool[] _edgeLastTriggerHigh = new bool[MaximumEdges];
        private readonly float[] _edgeBaselineValue = new float[MaximumEdges];
        private readonly float[] _edgeLastAppliedValue = new float[MaximumEdges];
        private readonly bool[] _edgeBaselineDirty = new bool[MaximumEdges];
        private readonly int[] _edgeDelayFrames = new int[MaximumEdges];
        private readonly int[] _edgePosition = new int[MaximumEdges];
        private readonly int[] _order = new int[MaximumNodes];
        private readonly int[] _age = new int[MaximumNodes];
        private readonly int[] _incoming = new int[MaximumNodes];
        private readonly bool[] _reached = new bool[MaximumNodes];

        // What a knob wrote to a trigger or a gate, with no effect for a source. A reset clears it from the stage, and nothing can read it back.
        private readonly List<(int Node, DspEffect Effect, string Key, float Value)> _starts = new();

        // The starts that wait for the first block, so that each level set before it goes first.
        private readonly List<(int Node, DspEffect Effect, string Key, float Value)> _dueStarts = new();
        private int[] _firstLevel = Array.Empty<int>();
        private int[] _firstTrigger = Array.Empty<int>();
        private int[] _nextControl = Array.Empty<int>();
        private int _activeCalls;
        private int _controlCalls;
        private bool _hasAnyControlEdge;
        private int _controlSubBlockOffset;
        private int _channels;
        private int _blockFrames;
        private int _input = -1;
        private int _output;
        private float[][] _buffers;
        private float[][] _edgeLines;

        public DspGraph()
        {
            _buffers = Array.Empty<float[]>();
            _edgeLines = Array.Empty<float[]>();
        }

        private static string[] CreateDefaultNodePaths()
        {
            string[] paths = new string[MaximumNodes];
            for (int index = 0; index < MaximumNodes; ++index)
            {
                paths[index] = index.ToString(CultureInfo.InvariantCulture);
            }

            return paths;
        }

        private static int UniqueEffect(DspChain chain, string parameterKey)
        {
            using DspChain.ParameterScope parameters = new(chain);
            int slot = -1;
            for (int i = 0; i < chain.Count; ++i)
            {
                if (chain[i].TryGetParameterDescriptor(parameterKey, out _))
                {
                    if (0 <= slot)
                    {
                        return -1;
                    }

                    slot = i;
                }
            }

            return slot;
        }

        /// <summary>The delay of <paramref name="node"/> from the graph's input, in samples.</summary>
        /// <remarks>
        /// A node arrives as late as its own chain makes it plus the latest branch that feeds it, so this is the figure
        /// an inspector shows beside one branch. A prepared graph answers <see cref="LatencySamples"/> for its output
        /// node, because that is the longest path.
        /// </remarks>
        /// <returns><see langword="false"/> for a graph that is not prepared or an index no node holds.</returns>
        public bool TryGetNodeLatency(int node, out int latencySamples)
        {
            if (!IsPrepared || node < 0 || NodeCount <= node)
            {
                latencySamples = 0;
                return false;
            }

            latencySamples = _age[node];
            return true;
        }

        /// <summary>Adds a node that runs <paramref name="chain"/>, and answers its index.</summary>
        /// <remarks>
        /// Each node owns its chain. A chain is stateful, so a graph that ran one chain at two nodes would run the same
        /// delay line twice in a block and corrupt it, and the second node would see what the first left behind.
        /// </remarks>
        /// <returns>
        /// <see langword="false"/> for a null chain, a chain the graph already holds, or a graph already at
        /// <see cref="MaximumNodes"/>.
        /// </returns>
        public bool TryAddNode(DspChain chain, out int node)
        {
            return TryAddNode(chain, null, out node, 0UL);
        }

        /// <summary>Adds a node with an explicit path and instance index that runs <paramref name="chain"/>, and answers its index.</summary>
        /// <returns>
        /// <see langword="false"/> for a null chain, a chain or non-empty path the graph already holds, or a graph
        /// already at <see cref="MaximumNodes"/>.
        /// </returns>
        public bool TryAddNode(DspChain chain, string path, out int node, ulong instanceIndex = 0UL)
        {
            if (IsBusy || chain == null || MaximumNodes <= NodeCount || ConflictsWithExistingPath(path, NodeCount))
            {
                node = -1;
                return false;
            }

            for (int existing = 0; existing < NodeCount; ++existing)
            {
                if (ReferenceEquals(_chains[existing], chain))
                {
                    node = -1;
                    return false;
                }
            }

            using CallScope scope = new(this);
            using ControlScope controls = ControlScope.Enter(this);
            if (!TryInvalidate())
            {
                node = -1;
                return false;
            }

            int added = NodeCount;
            _chains[added] = chain;
            _sources[added] = null;
            _nodePaths[added] = string.IsNullOrWhiteSpace(path) ? null : path;
            _nodeInstances[added] = instanceIndex;
            ++NodeCount;
            node = added;
            return true;
        }

        /// <summary>Adds a root source node that runs <paramref name="source"/>, and answers its index.</summary>
        /// <remarks>
        /// A source node generates audio in place and has no incoming audio edges, so it acts as a root alongside or
        /// instead of an external input node. Each source belongs to at most one node.
        /// </remarks>
        /// <returns>
        /// <see langword="false"/> for a null source, a source the graph already holds, or a graph already at
        /// <see cref="MaximumNodes"/>.
        /// </returns>
        public bool TryAddSource(DspSource source, out int node)
        {
            return TryAddSource(source, null, out node, 0UL);
        }

        /// <summary>Adds a root source node with an explicit path and instance index, and answers its index.</summary>
        /// <returns>
        /// <see langword="false"/> for a null source, a source or non-empty path the graph already holds, or a graph
        /// already at <see cref="MaximumNodes"/>.
        /// </returns>
        public bool TryAddSource(DspSource source, string path, out int node, ulong instanceIndex = 0UL)
        {
            if (IsBusy || source == null || MaximumNodes <= NodeCount || ConflictsWithExistingPath(path, NodeCount))
            {
                node = -1;
                return false;
            }

            for (int existing = 0; existing < NodeCount; ++existing)
            {
                if (ReferenceEquals(_sources[existing], source))
                {
                    node = -1;
                    return false;
                }
            }

            using CallScope scope = new(this);
            using ControlScope controls = ControlScope.Enter(this);
            if (!TryInvalidate())
            {
                node = -1;
                return false;
            }

            int added = NodeCount;
            _chains[added] = null;
            _sources[added] = source;
            _nodePaths[added] = string.IsNullOrWhiteSpace(path) ? null : path;
            _nodeInstances[added] = instanceIndex;
            ++NodeCount;
            node = added;
            return true;
        }

        /// <summary>Updates the path and instance index metadata on an existing node.</summary>
        public bool TrySetNodePath(int node, string path, ulong instanceIndex = 0UL)
        {
            if (0 < _activeCalls || node < 0 || NodeCount <= node || ConflictsWithExistingPath(path, node))
            {
                return false;
            }

            string normalizedPath = string.IsNullOrWhiteSpace(path) ? null : path;
            if (!string.Equals(_nodePaths[node], normalizedPath, StringComparison.Ordinal) || _nodeInstances[node] != instanceIndex)
            {
                _nodePaths[node] = normalizedPath;
                _nodeInstances[node] = instanceIndex;
                ++StructureVersion;
            }

            return true;
        }

        /// <summary>Returns the node's explicit path, or its deterministic index path when unnamed.</summary>
        public string GetNodePath(int node)
        {
            if (node < 0 || NodeCount <= node)
            {
                return string.Empty;
            }

            return _nodePaths[node] ?? DefaultNodePaths[node];
        }

        /// <summary>Returns the node's instance index used for per-instance seed derivation.</summary>
        public ulong GetNodeInstanceIndex(int node)
        {
            if (node < 0 || NodeCount <= node)
            {
                return 0UL;
            }

            return _nodeInstances[node];
        }

        /// <summary>Finds a node by its explicit or default index path using ordinal comparison.</summary>
        public bool TryFindNode(DspNodePath path, out int node)
        {
            string text = path.Text;
            if (!string.IsNullOrWhiteSpace(text))
            {
                for (int index = 0; index < NodeCount; ++index)
                {
                    if (string.Equals(GetNodePath(index), text, StringComparison.Ordinal))
                    {
                        node = index;
                        return true;
                    }
                }
            }

            node = -1;
            return false;
        }

        /// <summary>Returns the <see cref="DspSource"/> hosted at <paramref name="node"/>, if any.</summary>
        public bool TryGetSource(int node, out DspSource source)
        {
            if (0 <= node && node < NodeCount && _sources[node] != null)
            {
                source = _sources[node];
                return true;
            }

            source = null;
            return false;
        }

        /// <summary>Returns the <see cref="DspChain"/> hosted at <paramref name="node"/>, if any.</summary>
        public bool TryGetChain(int node, out DspChain chain)
        {
            if (0 <= node && node < NodeCount && _chains[node] != null)
            {
                chain = _chains[node];
                return true;
            }

            chain = null;
            return false;
        }

        /// <summary>Whether <paramref name="node"/> has an incoming control modulation wire targeting <paramref name="parameterKey"/>.</summary>
        public bool HasIncomingModulation(int node, string parameterKey)
        {
            if (node < 0 || NodeCount <= node || string.IsNullOrWhiteSpace(parameterKey))
            {
                return false;
            }

            for (int edge = 0; edge < EdgeCount; ++edge)
            {
                if (_edgeKind[edge] == DspPortKind.Control && _edgeTo[edge] == node && string.Equals(_edgeTargetKey[edge], parameterKey, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>Adds an edge that carries the output of <paramref name="from"/> into <paramref name="to"/>.</summary>
        /// <remarks>
        /// A node that receives several edges sums them, so adding an edge is also how a fan-in is built. A cycle or
        /// an edge targeting a source node is refused here, and not a block later.
        /// </remarks>
        /// <returns>
        /// <see langword="false"/> for an index no node holds, a node joined to itself, a source target, an edge the
        /// graph already holds, a graph already at <see cref="MaximumEdges"/>, or an edge that would close a cycle.
        /// </returns>
        public bool TryAddEdge(int from, int to)
        {
            if (IsBusy || from < 0 || to < 0 || NodeCount <= from || NodeCount <= to || from == to || _sources[to] != null || MaximumEdges <= EdgeCount)
            {
                return false;
            }

            using CallScope scope = new(this);
            using ControlScope controls = ControlScope.Enter(this);
            if (_sources[from] != null && _sources[from].OutputKind != DspPortKind.Audio)
            {
                return false;
            }

            for (int edge = 0; edge < EdgeCount; ++edge)
            {
                if (_edgeKind[edge] == DspPortKind.Audio && _edgeFrom[edge] == from && _edgeTo[edge] == to)
                {
                    return false;
                }
            }

            if (Reaches(to, from) || !TryInvalidate())
            {
                return false;
            }

            int added = EdgeCount;
            _edgeFrom[added] = from;
            _edgeTo[added] = to;
            _edgeKind[added] = DspPortKind.Audio;
            _edgeTargetKey[added] = null;
            _edgeTargetEffectIndex[added] = -1;
            _edgeAttenuator[added] = 1f;
            _edgeOffset[added] = 0f;
            _edgeTargetWriteOnly[added] = false;
            _edgeLastTriggerHigh[added] = false;
            _edgeBaselineValue[added] = 0f;
            _edgeLastAppliedValue[added] = 0f;
            _edgeBaselineDirty[added] = false;
            ++EdgeCount;
            return true;
        }

        /// <summary>
        /// Connects a control-rate source node <paramref name="from"/> to a parameter socket on <paramref name="to"/>,
        /// overriding that parameter's knob as <c>offset + (signal * attenuator)</c>.
        /// </summary>
        /// <remarks>
        /// A level follows the wire every 32 frames, which is 0.67 ms at 48 kHz. A write-only parameter, such as a trigger,
        /// hears the exact frame where the wire rises to 0.5, and a gate also the frame where it falls below. Between those
        /// frames, a knob or a scheduled change still reaches it.
        /// </remarks>
        /// <returns>
        /// <see langword="false"/> when indices are out of range, <paramref name="from"/> does not output
        /// <see cref="DspPortKind.Control"/>, the target parameter does not exist or is not control-kind, the socket
        /// already has a wire, <paramref name="attenuator"/> or <paramref name="offset"/> is non-finite, the graph is
        /// at <see cref="MaximumEdges"/>, or the edge would close a cycle.
        /// </returns>
        public bool TryAddModulationEdge(int from, int to, string parameterKey, float attenuator = 1f, float offset = 0f, int targetEffectIndex = -1)
        {
            if (
                IsBusy
                || from < 0
                || to < 0
                || NodeCount <= from
                || NodeCount <= to
                || from == to
                || MaximumEdges <= EdgeCount
                || string.IsNullOrWhiteSpace(parameterKey)
                || !AudioMath.IsFinite(attenuator)
                || !AudioMath.IsFinite(offset)
            )
            {
                return false;
            }

            using CallScope scope = new(this);
            using ControlScope controls = ControlScope.Enter(this);
            if (_sources[from] == null || _sources[from].OutputKind != DspPortKind.Control)
            {
                return false;
            }

            (parameterKey, targetEffectIndex) = TargetOf(to, parameterKey, targetEffectIndex);
            if (!TryResolveTargetParameter(to, targetEffectIndex, parameterKey, out DspParameterDescriptor descriptor) || descriptor.Kind != DspPortKind.Control)
            {
                return false;
            }

            if (targetEffectIndex < 0 && _chains[to] != null && UniqueEffect(_chains[to], parameterKey) < 0)
            {
                return false;
            }

            for (int edge = 0; edge < EdgeCount; ++edge)
            {
                bool sameOrOverlappingTarget = _edgeTargetEffectIndex[edge] == targetEffectIndex || _edgeTargetEffectIndex[edge] < 0 || targetEffectIndex < 0;
                if (
                    _edgeKind[edge] == DspPortKind.Control
                    && _edgeTo[edge] == to
                    && sameOrOverlappingTarget
                    && string.Equals(_edgeTargetKey[edge], parameterKey, StringComparison.Ordinal)
                )
                {
                    return false;
                }
            }

            if (Reaches(to, from) || !TryInvalidate())
            {
                return false;
            }

            int added = EdgeCount;
            _edgeFrom[added] = from;
            _edgeTo[added] = to;
            _edgeKind[added] = DspPortKind.Control;
            _edgeTargetKey[added] = parameterKey;
            _edgeTargetEffectIndex[added] = targetEffectIndex;
            _edgeAttenuator[added] = attenuator;
            _edgeOffset[added] = offset;
            _edgeTargetWriteOnly[added] = descriptor.IsWriteOnly;
            _edgeLastTriggerHigh[added] = false;
            _edgeBaselineValue[added] = 0f;
            _edgeLastAppliedValue[added] = 0f;
            _edgeBaselineDirty[added] = false;
            ++EdgeCount;
            return true;
        }

        /// <summary>Returns the endpoints of <paramref name="edge"/>.</summary>
        public bool TryGetEdge(int edge, out int from, out int to)
        {
            if (0 <= edge && edge < EdgeCount)
            {
                from = _edgeFrom[edge];
                to = _edgeTo[edge];
                return true;
            }

            from = -1;
            to = -1;
            return false;
        }

        /// <summary>Returns the signal kind carried by <paramref name="edge"/>.</summary>
        public bool TryGetEdgeKind(int edge, out DspPortKind kind)
        {
            if (0 <= edge && edge < EdgeCount)
            {
                kind = _edgeKind[edge];
                return true;
            }

            kind = default;
            return false;
        }

        /// <summary>Returns a snapshot of one parameter modulation socket on <paramref name="node"/>.</summary>
        public bool TryGetModulationSocket(int node, string parameterKey, out DspModulationSocket socket, int targetEffectIndex = -1)
        {
            if (node < 0 || NodeCount <= node || string.IsNullOrWhiteSpace(parameterKey))
            {
                socket = new();
                return false;
            }

            using CallScope scope = new(this);
            using ControlScope controls = ControlScope.Enter(this);
            (parameterKey, targetEffectIndex) = TargetOf(node, parameterKey, targetEffectIndex);
            if (!TryResolveTargetParameter(node, targetEffectIndex, parameterKey, out DspParameterDescriptor descriptor))
            {
                socket = new();
                return false;
            }

            float knobValue = 0f;
            if (!descriptor.IsWriteOnly)
            {
                if (_sources[node] != null)
                {
                    if (_sources[node].TryGetParameter(parameterKey, out float sourceValue))
                    {
                        knobValue = sourceValue;
                    }
                }
                else if (0 <= targetEffectIndex)
                {
                    if (_chains[node].TryGetParameter(targetEffectIndex, parameterKey, out float effectValue))
                    {
                        knobValue = effectValue;
                    }
                }
                else if (_chains[node].TryGetParameter(parameterKey, out float chainValue))
                {
                    knobValue = chainValue;
                }
            }

            for (int edge = 0; edge < EdgeCount; ++edge)
            {
                if (_edgeKind[edge] != DspPortKind.Control || _edgeTo[edge] != node || !string.Equals(_edgeTargetKey[edge], parameterKey, StringComparison.Ordinal))
                {
                    continue;
                }

                int target = _edgeTargetEffectIndex[edge];
                bool matchesTarget = target == targetEffectIndex || (0 <= targetEffectIndex && target < 0);
                if (IsPrepared)
                {
                    if (descriptor.IsWriteOnly != _edgeTargetWriteOnly[edge] || !TryFindSlot(node, edge, out int slot))
                    {
                        continue;
                    }

                    if (0 <= targetEffectIndex)
                    {
                        matchesTarget = slot == targetEffectIndex;
                    }
                    else if (0 <= slot)
                    {
                        matchesTarget = target < 0 && UniqueEffect(_chains[node], parameterKey) == slot;
                    }
                }

                if (matchesTarget)
                {
                    float resolvedKnob = KnobValue(KnobIndex(edge), knobValue);
                    socket = new DspModulationSocket(descriptor, resolvedKnob, _edgeFrom[edge], _edgeAttenuator[edge], _edgeOffset[edge]);
                    return true;
                }
            }

            socket = new DspModulationSocket(descriptor, knobValue, -1, 1f, 0f);
            return true;
        }

        /// <summary>Sizes every buffer, aligns every branch and holds a source-only graph ready to run.</summary>
        public bool TryPrepare(int sampleRate, int maxBlockSize, int channels, int outputNode)
        {
            return TryPrepare(sampleRate, maxBlockSize, channels, -1, outputNode, out _);
        }

        /// <summary>Sizes every buffer, aligns every branch and holds a source-only graph ready to run, reporting any refusal reason.</summary>
        public bool TryPrepare(int sampleRate, int maxBlockSize, int channels, int outputNode, out string error)
        {
            return TryPrepare(sampleRate, maxBlockSize, channels, -1, outputNode, out error);
        }

        /// <summary>Sizes every buffer, aligns every branch and holds the graph ready to run.</summary>
        /// <remarks>
        /// The input node receives the caller's block when non-negative; passing a negative <paramref name="inputNode"/>
        /// prepares a generator graph rooted at its source nodes. Every node has to be reachable from the input or at
        /// least one source node and able to reach the output; a node that fails either test is dead weight and is
        /// refused.
        ///
        /// The node buffers are budgeted before any stage is prepared, because chains and sources allocate from the
        /// layout too: a channel count that cannot fit the graph is refused without the stages spending memory first.
        /// The edge lines are budgeted once every stage reports its delay.
        /// </remarks>
        /// <returns>
        /// <see langword="false"/> for a layout that is not positive in every part, an index no node holds, a missing
        /// root, a cycle, a node off the path, or a graph that would reserve more than <see cref="MaximumPreparedBytes"/>.
        /// A refused call reserves no graph buffer.
        /// </returns>
        public bool TryPrepare(int sampleRate, int maxBlockSize, int channels, int inputNode, int outputNode)
        {
            return TryPrepare(sampleRate, maxBlockSize, channels, inputNode, outputNode, out _);
        }

        /// <summary>Sizes every buffer, aligns every branch and holds the graph ready to run, naming any refusal reason.</summary>
        public bool TryPrepare(int sampleRate, int maxBlockSize, int channels, int inputNode, int outputNode, out string error)
        {
            if (IsBusy)
            {
                error = BusyMessage;
                return false;
            }

            using CallScope scope = new(this);
            if (!TryInvalidate())
            {
                error = "A modulation target refused its original value.";
                return false;
            }

            if (sampleRate <= 0 || maxBlockSize <= 0 || channels <= 0)
            {
                error = "Layout dimensions must be positive.";
                return false;
            }

            if (outputNode < 0 || NodeCount <= outputNode)
            {
                error = $"Output node {outputNode} is out of range.";
                return false;
            }

            if (NodeCount <= inputNode)
            {
                error = $"Input node {inputNode} is out of range.";
                return false;
            }

            if (0 <= inputNode && _sources[inputNode] != null)
            {
                error = $"Node {inputNode} is a source and cannot be used as the input node.";
                return false;
            }

            if (0 <= inputNode && HasIncomingAudioEdge(inputNode))
            {
                error = $"Input node {inputNode} cannot have incoming audio edges.";
                return false;
            }

            if (inputNode < 0 && !HasAnySource())
            {
                error = "Graph has no input node and no source nodes.";
                return false;
            }

            if (!ValidateEdgePortKinds(out string portError))
            {
                error = portError;
                return false;
            }

            if (!OrderNodes())
            {
                error = "Graph contains a cycle.";
                return false;
            }

            if (!AllOnThePath(inputNode, outputNode, out string pathError))
            {
                error = pathError;
                return false;
            }

            const int maximumSamples = MaximumPreparedBytes / sizeof(float);
            long blockSamples = (long)maxBlockSize * channels;
            if (maximumSamples / NodeCount < blockSamples)
            {
                error = "Node buffers exceed MaximumPreparedBytes.";
                return false;
            }

            long samples = NodeCount * blockSamples;
            for (int node = 0; node < NodeCount; ++node)
            {
                bool prepared =
                    _sources[node] != null ? _sources[node].TryPrepare(sampleRate, maxBlockSize, channels) : _chains[node].TryPrepare(sampleRate, maxBlockSize, channels);
                if (!prepared)
                {
                    error = $"Node {node} failed to prepare.";
                    return false;
                }
            }

            /*
                A node arrives as late as its latest predecessor, then its own stage adds its delay. Every edge then
                waits the difference, so all paths reach the output with the same age.
            */
            for (int index = 0; index < NodeCount; ++index)
            {
                int node = _order[index];
                int arrival = 0;
                for (int edge = 0; edge < EdgeCount; ++edge)
                {
                    if (_edgeKind[edge] == DspPortKind.Audio && _edgeTo[edge] == node && arrival < _age[_edgeFrom[edge]])
                    {
                        arrival = _age[_edgeFrom[edge]];
                    }
                }

                int nodeLatency = NodeLatency(node);
                if (nodeLatency < 0 || int.MaxValue < (long)arrival + nodeLatency)
                {
                    error = $"Node {node} latency overflows int range.";
                    return false;
                }

                _age[node] = arrival + nodeLatency;
            }

            for (int edge = 0; edge < EdgeCount; ++edge)
            {
                if (_edgeKind[edge] != DspPortKind.Audio)
                {
                    _edgeDelayFrames[edge] = 0;
                    continue;
                }

                int destination = _edgeTo[edge];
                int delay = _age[destination] - NodeLatency(destination) - _age[_edgeFrom[edge]];
                if (delay < 0)
                {
                    error = $"Edge {edge} produced negative alignment delay.";
                    return false;
                }

                _edgeDelayFrames[edge] = delay;
                if (0 < delay)
                {
                    samples += ((long)delay + maxBlockSize) * channels;
                }
            }

            if (maximumSamples < samples)
            {
                error = "Prepared buffers exceed MaximumPreparedBytes.";
                return false;
            }

            float[][] buffers = new float[NodeCount][];
            for (int node = 0; node < NodeCount; ++node)
            {
                buffers[node] = new float[(int)blockSamples];
            }

            _hasAnyControlEdge = false;
            float[][] lines = new float[EdgeCount][];
            for (int edge = 0; edge < EdgeCount; ++edge)
            {
                int delay = _edgeDelayFrames[edge];
                lines[edge] = 0 < delay ? new float[(delay + maxBlockSize) * channels] : Array.Empty<float>();
                _edgePosition[edge] = 0;
                _edgeBaselineDirty[edge] = false;
                if (_edgeKind[edge] == DspPortKind.Control)
                {
                    _hasAnyControlEdge = true;
                }
            }

            _buffers = buffers;
            _edgeLines = lines;
            using ControlScope controls = ControlScope.Enter(this);
            _controlSubBlockOffset = 0;
            if (_hasAnyControlEdge)
            {
                PrepareControls();
            }

            ResetCore();
            SampleRate = sampleRate;
            _channels = channels;
            _blockFrames = maxBlockSize;
            _input = inputNode;
            _output = outputNode;
            LatencySamples = _age[outputNode];
            PreparedBytes = (int)samples * sizeof(float);
            ++StructureVersion;
            IsPrepared = true;
            error = string.Empty;
            return true;
        }

        /// <summary>Runs the graph over <paramref name="count"/> interleaved samples of <paramref name="buffer"/> in place.</summary>
        /// <remarks>
        /// A block no prepared graph matches passes through untouched, the same rule a chain and an effect keep.
        /// </remarks>
        public void Process(float[] buffer, int offset, int count, int channels)
        {
#if UNITY_EDITOR || !UNITY_5_3_OR_NEWER
            Process(buffer, offset, count, channels, null);
#else
            // Mirrors Process(..., DspGraphMeterTap) with meters == null; kept inline so Tiered JIT does not recompile a loop-free helper.
            if (IsBusy || !IsPrepared || buffer == null || channels != _channels || offset < 0 || count <= 0 || count % channels != 0 || buffer.Length - count < offset)
            {
                return;
            }

            if (_blockFrames < count / channels)
            {
                return;
            }

            ControlScope.Push(this);
            ++_activeCalls;
            try
            {
                float[][] buffers = _buffers;
                foreach (float[] nodeBuffer in buffers)
                {
                    Array.Clear(nodeBuffer, 0, count);
                }

                if (0 <= _input)
                {
                    Array.Copy(buffer, offset, buffers[_input], 0, count);
                }

                int blockStartPhase = _controlSubBlockOffset;
                for (int index = 0; index < NodeCount; ++index)
                {
                    int node = _order[index];
                    float[] produced = buffers[node];
                    ProcessNodeWithModulation(node, produced, count, channels, blockStartPhase);
                    for (int edge = 0; edge < EdgeCount; ++edge)
                    {
                        if (_edgeKind[edge] == DspPortKind.Audio && _edgeFrom[edge] == node)
                        {
                            Carry(edge, produced, count, channels, buffers[_edgeTo[edge]]);
                        }
                    }
                }

                if (_hasAnyControlEdge)
                {
                    _controlSubBlockOffset = (blockStartPhase + (count / channels)) % ControlSubBlockFrames;
                }

                Array.Copy(buffers[_output], 0, buffer, offset, count);
            }
            finally
            {
                --_activeCalls;
                ControlScope.Pop(this);
            }
#endif
        }

        /// <summary>Clears every node buffer and delay line and resets every stage, so a reused graph starts from the beginning.</summary>
        /// <remarks>
        /// A module knob on a trigger or a gate starts its source in the next block, as it does after <c>TryPrepare</c>. It
        /// replaces a hit or a gate that you gave the source itself before that block.
        /// </remarks>
        public void Reset()
        {
            if (IsBusy)
            {
                return;
            }

            try
            {
                _ = TryRestoreModulation();
            }
            finally
            {
                Reset(null);
            }
        }

        /// <summary>Writes a knob to the source at <paramref name="node"/>, or to an <paramref name="effect"/> of its chain.</summary>
        /// <remarks>On a trigger or a gate, the graph writes the last value again in the first block after each reset.</remarks>
        internal bool TrySetKnob(int node, DspEffect effect, string key, float value)
        {
            DspSource source = _sources[node];
            if (!(effect != null ? effect.TrySetParameter(key, value) : source.TrySetParameter(key, value)))
            {
                return false;
            }

            bool known = effect != null ? effect.TryGetParameterDescriptor(key, out DspParameterDescriptor descriptor) : source.TryGetParameterDescriptor(key, out descriptor);
            if (known && descriptor.IsWriteOnly)
            {
                int index = FindStart(node, effect, key);
                if (0 <= index)
                {
                    _starts[index] = (node, effect, key, value);
                }
                else
                {
                    _starts.Add((node, effect, key, value));
                }
            }

            return true;
        }

        /// <summary>Drops the start that is due on a trigger or a gate, because a later value replaces it. A negative effect means a source, or each effect.</summary>
        internal void ReplaceStart(int node, int effectIndex, string key)
        {
            for (int index = _dueStarts.Count - 1; 0 <= index; --index)
            {
                (int startNode, DspEffect effect, string startKey, _) = _dueStarts[index];
                if (startNode == node && string.Equals(startKey, key, StringComparison.Ordinal) && (effectIndex < 0 || ReferenceEquals(_chains[node][effectIndex], effect)))
                {
                    _dueStarts.RemoveAt(index);
                }
            }
        }

        /// <summary>Writes each knob on a trigger or a gate that still waits for the first block.</summary>
        internal void WriteStarts()
        {
            while (0 < _dueStarts.Count)
            {
                (int node, DspEffect effect, string key, float value) = _dueStarts[0];
                _dueStarts.RemoveAt(0);
                _ = effect != null ? effect.TrySetParameter(key, value) : _sources[node].TrySetParameter(key, value);
            }
        }

        /// <summary>The trigger that a knob gives the source at <paramref name="node"/> when the graph starts.</summary>
        internal bool TryGetStartTrigger(int node, out float value)
        {
            int index = FindStart(node, null, DspSource.TriggerKey);
            value = index < 0 ? 0f : _starts[index].Value;
            return 0 <= index;
        }

        /// <summary>Gives the nodes, the edges and the starts as a definition with no modules, in their order here, so that it renders the same bits.</summary>
        internal DspModuleDefinition ToFlatDefinition(int inputNode, int outputNode)
        {
            int nodeCount = NodeCount;
            DspModuleNodeDefinition[] nodes = new DspModuleNodeDefinition[nodeCount];
            for (int node = 0; node < nodeCount; ++node)
            {
                DspSource source = _sources[node];
                DspChain chain = _chains[node];
                nodes[node] =
                    source != null ? DspModuleNodeDefinition.ForSource(GetNodePath(node), () => source) : DspModuleNodeDefinition.ForChain(GetNodePath(node), () => chain);
            }

            int edgeCount = EdgeCount;
            DspModuleEdgeDefinition[] edges = new DspModuleEdgeDefinition[edgeCount];
            for (int edge = 0; edge < edgeCount; ++edge)
            {
                string from = GetNodePath(_edgeFrom[edge]);
                string to = GetNodePath(_edgeTo[edge]);
                edges[edge] =
                    _edgeKind[edge] == DspPortKind.Control
                        ? DspModuleEdgeDefinition.ForModulation(
                            from,
                            DspParameterAddress.OfEdge(to, _edgeTargetKey[edge], _edgeTargetEffectIndex[edge]),
                            _edgeAttenuator[edge],
                            _edgeOffset[edge]
                        )
                        : DspModuleEdgeDefinition.ForAudio(from, to);
            }

            int startCount = _starts.Count;
            (string, string, float)[] starts = new (string, string, float)[startCount];
            for (int index = 0; index < startCount; ++index)
            {
                (int node, DspEffect effect, string key, float value) = _starts[index];
                int slot = -1;
                for (int stage = 0; effect != null && stage < _chains[node].Count; ++stage)
                {
                    slot = ReferenceEquals(_chains[node][stage], effect) ? stage : slot;
                }

                starts[index] = (GetNodePath(node), slot < 0 ? key : new DspParameterAddress(string.Empty, key, slot).KeyText, value);
            }

            return new DspModuleDefinition("Live", nodes, edges, GetNodePath(inputNode), GetNodePath(outputNode)) { InitialParameters = starts };
        }

        /// <summary>Whether a wire or a knob starts the source at <paramref name="node"/> of a prepared graph, through its trigger or a gate.</summary>
        internal bool IsStarted(int node)
        {
            foreach ((int started, _, string key, _) in _starts)
            {
                if (started == node && _sources[node].TryGetParameterDescriptor(key, out DspParameterDescriptor descriptor) && descriptor.IsGate)
                {
                    return true;
                }
            }

            for (int edge = 0; edge < EdgeCount; ++edge)
            {
                if (_edgeKind[edge] == DspPortKind.Control && _edgeTo[edge] == node && _edgeTargetGate[edge])
                {
                    return true;
                }
            }

            return HasIncomingModulation(node, DspSource.TriggerKey) || TryGetStartTrigger(node, out _);
        }

        internal void Reset(ulong[] sourceSeeds)
        {
            if (IsBusy || !IsPrepared)
            {
                return;
            }

            using CallScope scope = new(this);
            using ControlScope controls = ControlScope.Enter(this);
            if (sourceSeeds != null)
            {
                for (int node = 0; node < NodeCount; ++node)
                {
                    _sources[node]?.SetSeed(sourceSeeds[node]);
                }
            }

            ResetCore();
        }

#if UNITY_EDITOR || !UNITY_5_3_OR_NEWER
        internal DspModuleFlattener.RootLayout Layout { get; set; }

        internal bool TryGetAuthoredLatency(int index, out int samples)
        {
            return TryGetNodeLatency(Layout.FlatPorts(index).Output, out samples);
        }

        internal void Process(float[] buffer, int offset, int count, int channels, DspGraphMeterTap meters)
        {
            if (IsBusy || !IsPrepared || buffer == null || channels != _channels || offset < 0 || count <= 0 || count % channels != 0 || buffer.Length - count < offset)
            {
                return;
            }

            if (_blockFrames < count / channels)
            {
                return;
            }

            // Keep cleanup inline so a tier change cannot compile Dispose in a warmed block.
            ControlScope.Push(this);
            ++_activeCalls;
            try
            {
                float[][] buffers = _buffers;
                foreach (float[] nodeBuffer in buffers)
                {
                    Array.Clear(nodeBuffer, 0, count);
                }

                DspGraphSpectrumTap spectrum = meters?.Spectrum;
                (int spectrumInput, int spectrumOutput) = spectrum?.BeginBlock(meters, count / channels) ?? (-1, -1);
                if (0 <= _input)
                {
                    Array.Copy(buffer, offset, buffers[_input], 0, count);
                }

                int blockStartPhase = _controlSubBlockOffset;
                for (int index = 0; index < NodeCount; ++index)
                {
                    int node = _order[index];
                    float[] produced = buffers[node];
                    if (node == spectrumInput)
                    {
                        spectrum.CaptureInput(produced, channels);
                    }

                    ProcessNodeWithModulation(node, produced, count, channels, blockStartPhase);
                    if (node == spectrumOutput)
                    {
                        spectrum.CaptureOutput(produced, channels);
                    }

                    for (int edge = 0; edge < EdgeCount; ++edge)
                    {
                        if (_edgeKind[edge] == DspPortKind.Audio && _edgeFrom[edge] == node)
                        {
                            Carry(edge, produced, count, channels, buffers[_edgeTo[edge]]);
                        }
                    }
                }

                if (_hasAnyControlEdge)
                {
                    _controlSubBlockOffset = (blockStartPhase + (count / channels)) % ControlSubBlockFrames;
                }

                if (meters != null)
                {
                    ObserveMeters(meters, count, channels);
                }

                Array.Copy(buffers[_output], 0, buffer, offset, count);
            }
            finally
            {
                --_activeCalls;
                ControlScope.Pop(this);
            }
        }

        /// <summary>Keeps only root-to-output paths through one node in a fresh audition graph.</summary>
        internal bool TrySolo(int inputNode, int outputNode, int soloNode, out int soloInput, out int soloOutput, DspGraphMeterTap meters = null)
        {
            if (
                IsBusy
                || IsPrepared
                || outputNode < 0
                || soloNode < 0
                || NodeCount <= inputNode
                || NodeCount <= outputNode
                || NodeCount <= soloNode
                || (0 <= inputNode && _sources[inputNode] != null)
                || (0 <= inputNode && HasIncomingAudioEdge(inputNode))
                || (inputNode < 0 && !HasAnySource())
                || !OrderNodes()
                || !AllOnThePath(inputNode, outputNode, out _)
            )
            {
                soloInput = -1;
                soloOutput = -1;
                return false;
            }

            Span<bool> leadsToSolo = stackalloc bool[MaximumNodes];
            Span<bool> followsSolo = stackalloc bool[MaximumNodes];
            Span<bool> keptNode = stackalloc bool[MaximumNodes];
            Span<int> remap = stackalloc int[MaximumNodes];
            for (int node = 0; node < NodeCount; ++node)
            {
                leadsToSolo[node] = Reaches(node, soloNode);
                followsSolo[node] = Reaches(soloNode, node);
                keptNode[node] = leadsToSolo[node] || followsSolo[node];
            }

            // Retain control sources (and their transitive control dependencies) driving any kept node.
            bool addedControl = true;
            while (addedControl)
            {
                addedControl = false;
                for (int edge = 0; edge < EdgeCount; ++edge)
                {
                    if (_edgeKind[edge] == DspPortKind.Control && keptNode[_edgeTo[edge]] && !keptNode[_edgeFrom[edge]])
                    {
                        keptNode[_edgeFrom[edge]] = true;
                        addedControl = true;
                    }
                }
            }

            int keptNodes = 0;
            for (int node = 0; node < NodeCount; ++node)
            {
                bool keep = keptNode[node];
                meters?.MapNode(node, keep ? keptNodes : -1);
                if (keep)
                {
                    remap[node] = keptNodes;
                    _chains[keptNodes] = _chains[node];
                    _sources[keptNodes] = _sources[node];
                    _nodePaths[keptNodes] = GetNodePath(node);
                    _nodeInstances[keptNodes] = _nodeInstances[node];
                    ++keptNodes;
                }
            }

            for (int index = _starts.Count - 1; 0 <= index; --index)
            {
                (int node, DspEffect effect, string key, float value) = _starts[index];
                if (keptNode[node])
                {
                    _starts[index] = (remap[node], effect, key, value);
                }
                else
                {
                    _starts.RemoveAt(index);
                }
            }

            int keptEdges = 0;
            for (int edge = 0; edge < EdgeCount; ++edge)
            {
                int from = _edgeFrom[edge];
                int to = _edgeTo[edge];
                // Audio shortcuts from before Solo to after it can join two kept nodes and still miss Solo.
                bool keep = _edgeKind[edge] == DspPortKind.Control ? keptNode[from] && keptNode[to] : leadsToSolo[to] || followsSolo[from];
                meters?.MapEdge(edge, keep ? keptEdges : -1);
                if (keep)
                {
                    _edgeFrom[keptEdges] = remap[from];
                    _edgeTo[keptEdges] = remap[to];
                    _edgeKind[keptEdges] = _edgeKind[edge];
                    _edgeTargetKey[keptEdges] = _edgeTargetKey[edge];
                    _edgeTargetEffectIndex[keptEdges] = _edgeTargetEffectIndex[edge];
                    _edgeAttenuator[keptEdges] = _edgeAttenuator[edge];
                    _edgeOffset[keptEdges] = _edgeOffset[edge];
                    _edgeTargetWriteOnly[keptEdges] = _edgeTargetWriteOnly[edge];
                    _edgeLastTriggerHigh[keptEdges] = false;
                    _edgeBaselineValue[keptEdges] = 0f;
                    _edgeLastAppliedValue[keptEdges] = 0f;
                    _edgeBaselineDirty[keptEdges] = false;
                    ++keptEdges;
                }
            }

            Array.Clear(_chains, keptNodes, NodeCount - keptNodes);
            Array.Clear(_sources, keptNodes, NodeCount - keptNodes);
            Array.Clear(_nodePaths, keptNodes, NodeCount - keptNodes);
            Array.Clear(_nodeInstances, keptNodes, NodeCount - keptNodes);
            Array.Clear(_edgeTargetKey, keptEdges, EdgeCount - keptEdges);
            Array.Clear(_edgeBaselineValue, keptEdges, EdgeCount - keptEdges);
            Array.Clear(_edgeLastAppliedValue, keptEdges, EdgeCount - keptEdges);
            Array.Clear(_edgeBaselineDirty, keptEdges, EdgeCount - keptEdges);
            NodeCount = keptNodes;
            EdgeCount = keptEdges;
            ++StructureVersion;
            soloInput = 0 <= inputNode && leadsToSolo[inputNode] ? remap[inputNode] : -1;
            soloOutput = remap[outputNode];
            return true;
        }
#endif

        internal bool TryFindUniqueSink(out int outputNode)
        {
            if (NodeCount <= 0)
            {
                outputNode = -1;
                return false;
            }

            int sink = -1;
            for (int node = 0; node < NodeCount; ++node)
            {
                bool hasOutgoing = false;
                for (int edge = 0; edge < EdgeCount; ++edge)
                {
                    if (_edgeFrom[edge] == node)
                    {
                        hasOutgoing = true;
                        break;
                    }
                }

                if (!hasOutgoing)
                {
                    if (0 <= sink)
                    {
                        outputNode = -1;
                        return false;
                    }

                    sink = node;
                }
            }

            if (sink < 0)
            {
                outputNode = -1;
                return false;
            }

            outputNode = sink;
            return true;
        }

        internal (DspChain chain, int node, int slot) FindStage(DspEffect effect, int original, int hint)
        {
            // Prefer the original chain when more than one node uses the same stage.
            DspChain chain = _chains[original];
            int slot = chain?.FindSlot(effect, hint) ?? -1;
            if (0 <= slot)
            {
                return (chain, original, slot);
            }

            for (int node = 0; node < NodeCount; ++node)
            {
                chain = _chains[node];
                if (node != original && chain != null)
                {
                    slot = chain.FindSlot(effect, -1);
                    if (0 <= slot)
                    {
                        return (chain, node, slot);
                    }
                }
            }

            return (null, -1, -1);
        }

        /// <summary>Whether a wire moves <paramref name="key"/> of this source or this stage, not of another stage in its chain.</summary>
        internal bool HasWire(int node, DspEffect stage, string key)
        {
            for (int edge = 0; edge < EdgeCount; ++edge)
            {
                if (Targets(edge, node, stage, key))
                {
                    return true;
                }
            }

            return false;
        }

        internal float? UnmodulatedValue(int node, DspEffect stage, string key, float? sample)
        {
            if (sample.HasValue && _hasAnyControlEdge)
            {
                for (int edge = 0; edge < EdgeCount; ++edge)
                {
                    if (_edgeBaselineDirty[edge] && Targets(edge, node, stage, key))
                    {
                        return KnobValue(edge, sample.Value);
                    }
                }
            }

            return sample;
        }

        internal bool TryPrepareForRender(int sampleRate, int blockFrames, int channels, int inputNode, int outputNode, out string error)
        {
            bool matches = IsPrepared && SampleRate == sampleRate && Channels == channels && blockFrames <= MaxBlockSize && InputNode == inputNode && OutputNode == outputNode;
            if (!matches && !TryPrepare(sampleRate, blockFrames, channels, inputNode, outputNode, out error))
            {
                return false;
            }

            if (!TryRestoreModulation())
            {
                error = "A modulation target refused its original value.";
                return false;
            }

            error = string.Empty;
            return true;
        }

        internal bool TryRestoreModulation()
        {
            if (!_hasAnyControlEdge)
            {
                return true;
            }

            using CallScope scope = new(this);
            using ControlScope controls = ControlScope.Enter(this);
            bool restored = true;
            for (int edge = 0; edge < EdgeCount; ++edge)
            {
                if (!_edgeBaselineDirty[edge])
                {
                    continue;
                }

                int node = _edgeTo[edge];
                int slot = _edgeTargetEffectIndex[edge];
                DspChain chain = _chains[node];
                if (chain != null)
                {
                    (chain, node, slot) = FindStage(_edgeEffects[edge], node, slot);
                    if (chain == null)
                    {
                        _edgeBaselineDirty[edge] = false;
                        continue;
                    }
                }

                using DspChain.ParameterScope parameters = new(chain);
                bool readable = TryReadControl(node, edge, out float value);
                bool known = TryResolveTargetParameter(node, slot, _edgeTargetKey[edge], out DspParameterDescriptor descriptor);
                if (!known || !descriptor.IsWriteOnly)
                {
                    // Leave a knob edited after playback alone. Keep a refused reset for the next attempt.
                    if (!known || !readable || (IsModulated(edge, value) && !TryRestoreControl(node, edge)))
                    {
                        restored = false;
                        continue;
                    }
                }

                _edgeBaselineDirty[edge] = false;
            }

            return restored;
        }

        private bool Targets(int edge, int node, DspEffect stage, string key)
        {
            return (stage == null ? _edgeTo[edge] == node : edge < _edgeEffects.Length && ReferenceEquals(_edgeEffects[edge], stage))
                && string.Equals(_edgeTargetKey[edge], key, StringComparison.Ordinal);
        }

        private void ResetCore()
        {
            for (int node = 0; node < _buffers.Length; ++node)
            {
                Array.Clear(_buffers[node], 0, _buffers[node].Length);
                if (_sources[node] != null)
                {
                    _sources[node].Reset();
                }
                else
                {
                    _chains[node].Reset();
                }
            }

            for (int edge = 0; edge < _edgeLines.Length; ++edge)
            {
                Array.Clear(_edgeLines[edge], 0, _edgeLines[edge].Length);
                _edgePosition[edge] = 0;
                _edgeLastTriggerHigh[edge] = false;
            }

            _dueStarts.Clear();
            foreach ((int, DspEffect, string, float) start in _starts)
            {
                _dueStarts.Add(start);
            }

            _controlSubBlockOffset = 0;
        }

        private int FindStart(int node, DspEffect effect, string key)
        {
            int count = _starts.Count;
            for (int index = 0; index < count; ++index)
            {
                (int startNode, DspEffect startEffect, string startKey, _) = _starts[index];
                if (startNode == node && ReferenceEquals(startEffect, effect) && string.Equals(startKey, key, StringComparison.Ordinal))
                {
                    return index;
                }
            }

            return -1;
        }

#if UNITY_EDITOR || !UNITY_5_3_OR_NEWER
        private void ObserveMeters(DspGraphMeterTap meters, int count, int channels)
        {
            meters.Advance(count / channels);
            for (int node = 0; node < NodeCount; ++node)
            {
                meters.ObserveNode(node, _buffers[node], count, channels);
            }

            for (int edge = 0; edge < EdgeCount; ++edge)
            {
                int delay = _edgeDelayFrames[edge];
                if (delay == 0)
                {
                    meters.ObserveEdge(edge, _edgeFrom[edge]);
                    continue;
                }

                // Read the same block Carry just read. The cursor now points past the written block.
                float[] line = _edgeLines[edge];
                int start = _edgePosition[edge] - count - delay * channels;
                meters.ObserveDelayedEdge(edge, line, start < 0 ? start + line.Length : start, count, channels);
            }
        }
#endif

        /// <summary>Carries one node's block along one edge, delayed, and sums it into the destination.</summary>
        private void Carry(int edge, float[] source, int count, int channels, float[] destination)
        {
            int delayFrames = _edgeDelayFrames[edge];
            if (delayFrames == 0)
            {
                for (int sample = 0; sample < count; ++sample)
                {
                    destination[sample] += source[sample];
                }

                return;
            }

            /*
                The line holds the block that is still on its way plus the block being written, so one wrap covers a
                whole read. Everything that ran before this edge wrote its block, so the delay is whole blocks of lag.
            */
            float[] line = _edgeLines[edge];
            int capacity = line.Length;
            int position = _edgePosition[edge];
            for (int sample = 0; sample < count; ++sample)
            {
                line[position] = source[sample];
                ++position;
                if (position == capacity)
                {
                    position = 0;
                }
            }

            int read = position - count - (delayFrames * channels);
            if (read < 0)
            {
                read += capacity;
            }

            for (int sample = 0; sample < count; ++sample)
            {
                destination[sample] += line[read];
                ++read;
                if (read == capacity)
                {
                    read = 0;
                }
            }

            _edgePosition[edge] = position;
        }

        /// <summary>Orders the nodes so every node follows all of its predecessors, and refuses a cycle.</summary>
        private bool OrderNodes()
        {
            for (int node = 0; node < NodeCount; ++node)
            {
                _incoming[node] = 0;
            }

            for (int edge = 0; edge < EdgeCount; ++edge)
            {
                ++_incoming[_edgeTo[edge]];
            }

            int ordered = 0;
            for (int node = 0; node < NodeCount; ++node)
            {
                if (_incoming[node] == 0)
                {
                    _order[ordered] = node;
                    ++ordered;
                }
            }

            for (int index = 0; index < ordered; ++index)
            {
                int node = _order[index];
                for (int edge = 0; edge < EdgeCount; ++edge)
                {
                    if (_edgeFrom[edge] == node)
                    {
                        int next = _edgeTo[edge];
                        _incoming[next]--;
                        if (_incoming[next] == 0)
                        {
                            _order[ordered] = next;
                            ++ordered;
                        }
                    }
                }
            }

            return ordered == NodeCount;
        }

        /// <summary>Whether every node follows at least one root (input or source) and reaches the output.</summary>
        private bool AllOnThePath(int inputNode, int outputNode, out string error)
        {
            for (int node = 0; node < NodeCount; ++node)
            {
                _reached[node] = _sources[node] != null;
            }

            if (0 <= inputNode)
            {
                _reached[inputNode] = true;
            }

            for (int index = 0; index < NodeCount; ++index)
            {
                int node = _order[index];
                if (!_reached[node])
                {
                    continue;
                }

                for (int edge = 0; edge < EdgeCount; ++edge)
                {
                    if (_edgeFrom[edge] == node)
                    {
                        _reached[_edgeTo[edge]] = true;
                    }
                }
            }

            for (int node = 0; node < NodeCount; ++node)
            {
                if (!_reached[node])
                {
                    error = $"Node {node} is not reachable from the input or any source.";
                    return false;
                }
            }

            for (int node = 0; node < NodeCount; ++node)
            {
                _reached[node] = false;
            }

            _reached[outputNode] = true;
            for (int index = NodeCount - 1; 0 <= index; index--)
            {
                int node = _order[index];
                if (!_reached[node])
                {
                    continue;
                }

                for (int edge = 0; edge < EdgeCount; ++edge)
                {
                    if (_edgeTo[edge] == node)
                    {
                        _reached[_edgeFrom[edge]] = true;
                    }
                }
            }

            for (int node = 0; node < NodeCount; ++node)
            {
                if (!_reached[node])
                {
                    error = $"Node {node} cannot reach output node {outputNode}.";
                    return false;
                }
            }

            error = string.Empty;
            return true;
        }

        private bool HasIncomingAudioEdge(int node)
        {
            for (int edge = 0; edge < EdgeCount; ++edge)
            {
                if (_edgeKind[edge] == DspPortKind.Audio && _edgeTo[edge] == node)
                {
                    return true;
                }
            }

            return false;
        }

        private bool ValidateEdgePortKinds(out string error)
        {
            using ControlScope controls = ControlScope.Enter(this);
            for (int edge = 0; edge < EdgeCount; ++edge)
            {
                int from = _edgeFrom[edge];
                int to = _edgeTo[edge];
                if (_edgeKind[edge] == DspPortKind.Audio)
                {
                    if (_sources[from] != null && _sources[from].OutputKind != DspPortKind.Audio)
                    {
                        error = $"Edge {edge} connects control source {from} to audio input on node {to}.";
                        return false;
                    }

                    if (_sources[to] != null)
                    {
                        error = $"Edge {edge} connects audio output to source node {to}.";
                        return false;
                    }
                }
                else if (_edgeKind[edge] == DspPortKind.Control)
                {
                    if (_sources[from] == null || _sources[from].OutputKind != DspPortKind.Control)
                    {
                        error = $"Modulation edge {edge} source node {from} does not produce a control stream.";
                        return false;
                    }

                    if (
                        !TryResolveTargetParameter(to, _edgeTargetEffectIndex[edge], _edgeTargetKey[edge], out DspParameterDescriptor descriptor)
                        || descriptor.Kind != DspPortKind.Control
                    )
                    {
                        error = $"Modulation edge {edge} target '{_edgeTargetKey[edge]}' on node {to} is missing or not a control socket.";
                        return false;
                    }

                    if (_chains[to] != null)
                    {
                        int slot = _edgeTargetEffectIndex[edge];
                        if (slot < 0)
                        {
                            slot = UniqueEffect(_chains[to], _edgeTargetKey[edge]);
                            if (slot < 0)
                            {
                                error = $"Modulation edge {edge} target '{_edgeTargetKey[edge]}' on chain node {to} matches multiple effects; specify targetEffectIndex.";
                                return false;
                            }
                        }

                        if (_edgeEffects.Length == 0)
                        {
                            _edgeEffects = new DspEffect[EdgeCount];
                        }

                        _edgeEffects[edge] = _chains[to][slot];
                        for (int earlier = 0; earlier < edge; ++earlier)
                        {
                            if (
                                ReferenceEquals(_edgeEffects[earlier], _edgeEffects[edge]) && string.Equals(_edgeTargetKey[earlier], _edgeTargetKey[edge], StringComparison.Ordinal)
                            )
                            {
                                if (_sharedKnobs.Length == 0)
                                {
                                    _sharedKnobs = new int[EdgeCount];
                                }

                                // A single effect in several slots still has just one knob.
                                _sharedKnobs[edge] = earlier + 1;
                                break;
                            }
                        }
                    }

                    _edgeTargetWriteOnly[edge] = descriptor.IsWriteOnly;
                    _edgeTargetGate[edge] = descriptor.IsGate;
                }
                else
                {
                    error = $"Edge {edge} has an unset port kind.";
                    return false;
                }
            }

            error = string.Empty;
            return true;
        }

        // A source has no effects, so it reads the effect and the key as one key.
        private (string key, int targetEffectIndex) TargetOf(int node, string parameterKey, int targetEffectIndex)
        {
            return 0 <= targetEffectIndex && _sources[node] != null
                ? (DspParameterAddress.OfEdge(null, parameterKey, targetEffectIndex).KeyText, -1)
                : (parameterKey, targetEffectIndex);
        }

        private bool TryResolveTargetParameter(int node, int targetEffectIndex, string parameterKey, out DspParameterDescriptor descriptor)
        {
            if (_sources[node] != null)
            {
                if (0 <= targetEffectIndex)
                {
                    descriptor = new();
                    return false;
                }

                return _sources[node].TryGetParameterDescriptor(parameterKey, out descriptor);
            }

            if (_chains[node] != null)
            {
                return 0 <= targetEffectIndex
                    ? _chains[node].TryGetParameterDescriptor(targetEffectIndex, parameterKey, out descriptor)
                    : _chains[node].TryGetParameterDescriptor(parameterKey, out descriptor);
            }

            descriptor = new();
            return false;
        }

        private bool HasAnySource()
        {
            for (int node = 0; node < NodeCount; ++node)
            {
                if (_sources[node] != null)
                {
                    return true;
                }
            }

            return false;
        }

        private int NodeLatency(int node)
        {
            return _sources[node] != null ? _sources[node].LatencySamples : _chains[node].LatencySamples;
        }

        private void PrepareControls()
        {
            _firstLevel = new int[NodeCount];
            _firstTrigger = new int[NodeCount];
            _nextControl = new int[EdgeCount];
            for (int node = 0; node < NodeCount; ++node)
            {
                _firstLevel[node] = -1;
                _firstTrigger[node] = -1;
            }

            // Prepend in reverse so each node visits its level and trigger wires in connection order.
            for (int edge = EdgeCount - 1; 0 <= edge; --edge)
            {
                if (_edgeKind[edge] == DspPortKind.Control)
                {
                    int node = _edgeTo[edge];
                    int[] first = _edgeTargetWriteOnly[edge] ? _firstTrigger : _firstLevel;
                    _nextControl[edge] = first[node];
                    first[node] = edge;
                }
            }

            for (int edge = 0; edge < EdgeCount; ++edge)
            {
                if (_edgeKind[edge] != DspPortKind.Control || _edgeTargetWriteOnly[edge])
                {
                    continue;
                }

                int node = _edgeTo[edge];
                using DspChain.ParameterScope parameters = new(_chains[node]);
                if (TryFindSlot(node, edge, out _) && TryReadControl(node, edge, out float baseline))
                {
                    _edgeBaselineValue[edge] = baseline;
                    _edgeLastAppliedValue[edge] = baseline;
                }
            }
        }

        private void ProcessNodeWithModulation(int node, float[] produced, int count, int channels, int startPhase)
        {
            if (0 < _dueStarts.Count)
            {
                WriteStarts();
            }

            if (!_hasAnyControlEdge || (_firstTrigger[node] < 0 && _firstLevel[node] < 0))
            {
                ProcessNode(node, produced, 0, count, channels);
                return;
            }

            int totalFrames = count / channels;
            int frame = 0;
            int phase = startPhase;
            bool hasTriggers = 0 <= _firstTrigger[node];
            while (frame < totalFrames)
            {
                if (phase == 0)
                {
                    ApplyContinuousControlEdgesAtFrame(node, frame, channels);
                }

                int untilBoundary = ControlSubBlockFrames - phase;
                int remaining = totalFrames - frame;
                int subFrames = remaining < untilBoundary ? remaining : untilBoundary;
                int subEnd = frame + subFrames;

                if (hasTriggers)
                {
                    int segmentStart = frame;
                    for (int f = frame; f < subEnd; ++f)
                    {
                        int sampleIndex = f * channels;
                        if (!HasTriggerChange(node, sampleIndex, out bool isHeard))
                        {
                            continue;
                        }

                        if (isHeard)
                        {
                            if (segmentStart < f)
                            {
                                ProcessNode(node, produced, segmentStart * channels, (f - segmentStart) * channels, channels);
                                segmentStart = f;
                            }

                            ApplyContinuousControlEdgesAtFrame(node, f, channels);
                        }

                        ApplyTriggerChanges(node, sampleIndex);
                    }

                    if (segmentStart < subEnd)
                    {
                        ProcessNode(node, produced, segmentStart * channels, (subEnd - segmentStart) * channels, channels);
                    }
                }
                else
                {
                    ProcessNode(node, produced, frame * channels, subFrames * channels, channels);
                }

                phase = (phase + subFrames) % ControlSubBlockFrames;
                frame = subEnd;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private bool TryReadModulation(int edge, int sampleIndex, out float value)
        {
            // A finite scale and offset cannot turn NaN or infinity into a finite value.
            float sample = _buffers[_edgeFrom[edge]][sampleIndex];
            value = _edgeOffset[edge] + (sample * _edgeAttenuator[edge]);
            return AudioMath.IsFinite(value);
        }

        private void ApplyContinuousControlEdgesAtFrame(int node, int frame, int channels)
        {
            int sampleIndex = frame * channels;
            for (int edge = _firstLevel[node]; 0 <= edge; edge = _nextControl[edge])
            {
                if (!TryReadModulation(edge, sampleIndex, out float value))
                {
                    continue;
                }

                ApplyModulatedParameterValue(node, edge, value);
            }
        }

        // The node hears a rise, and the fall of a gate. Finish the samples before it, then commit every change on its frame.
        private bool HasTriggerChange(int node, int sampleIndex, out bool isHeard)
        {
            bool hasChange = false;
            for (int edge = _firstTrigger[node]; 0 <= edge; edge = _nextControl[edge])
            {
                if (!TryReadModulation(edge, sampleIndex, out float value))
                {
                    continue;
                }

                bool high = 0.5f <= value;
                if (high != _edgeLastTriggerHigh[edge])
                {
                    if (high || _edgeTargetGate[edge])
                    {
                        isHeard = true;
                        return true;
                    }

                    hasChange = true;
                }
            }

            isHeard = false;
            return hasChange;
        }

        private void ApplyTriggerChanges(int node, int sampleIndex)
        {
            for (int edge = _firstTrigger[node]; 0 <= edge; edge = _nextControl[edge])
            {
                if (!TryReadModulation(edge, sampleIndex, out float value))
                {
                    continue;
                }

                bool high = 0.5f <= value;
                bool isHeard = high != _edgeLastTriggerHigh[edge] && (high || _edgeTargetGate[edge]);
                _edgeLastTriggerHigh[edge] = high;
                if (isHeard)
                {
                    ApplyModulatedParameterValue(node, edge, value);
                }
            }
        }

        private void ApplyModulatedParameterValue(int node, int edge, float value)
        {
            if (!TryFindSlot(node, edge, out int slot))
            {
                return;
            }

            using DspChain.ParameterScope parameters = new(_chains[node]);
            if (_edgeTargetWriteOnly[edge])
            {
                if (TryResolveTargetParameter(node, slot, _edgeTargetKey[edge], out DspParameterDescriptor descriptor) && descriptor.IsWriteOnly)
                {
                    _ = TrySetControl(node, edge, value);
                }
            }
            else if (
                TryReadControl(node, edge, out float knob)
                && TryResolveTargetParameter(node, slot, _edgeTargetKey[edge], out DspParameterDescriptor level)
                && !level.IsWriteOnly
            )
            {
                int index = KnobIndex(edge);
                bool dirty = IsModulated(index, knob);
                if (!dirty)
                {
                    _edgeBaselineValue[index] = knob;
                }

                // A setter or its readback can throw after the write. Keep the knob until we know the result.
                _edgeLastAppliedValue[index] = float.NaN;
                _edgeBaselineDirty[index] = true;
                if (TrySetControl(node, edge, value))
                {
                    _edgeLastAppliedValue[index] = TryReadControl(node, edge, out float appliedValue) ? appliedValue : float.NaN;
                }
                else
                {
                    _edgeLastAppliedValue[index] = knob;
                    _edgeBaselineDirty[index] = dirty;
                }
            }
        }

        private bool TryRestoreControl(int node, int edge)
        {
            _edgeLastAppliedValue[edge] = float.NaN;
            return TrySetControl(node, edge, _edgeBaselineValue[edge]);
        }

        private int KnobIndex(int edge)
        {
            return _sharedKnobs.Length != 0 && 0 < _sharedKnobs[edge] ? _sharedKnobs[edge] - 1 : edge;
        }

        private bool IsModulated(int edge, float value)
        {
            return _edgeBaselineDirty[edge] && (float.IsNaN(_edgeLastAppliedValue[edge]) || value.Equals(_edgeLastAppliedValue[edge]));
        }

        private float KnobValue(int edge, float value)
        {
            return IsModulated(edge, value) ? _edgeBaselineValue[edge] : value;
        }

        private bool TryFindSlot(int node, int edge, out int slot)
        {
            // An effect can move between blocks. Never write to a replacement or broadcast to a new stage.
            DspChain chain = _chains[node];
            if (chain == null)
            {
                slot = -1;
                return true;
            }

            slot = chain.FindSlot(_edgeEffects[edge], _edgeTargetEffectIndex[edge]);
            return 0 <= slot;
        }

        private bool TrySetControl(int node, int edge, float value)
        {
            string key = _edgeTargetKey[edge];
            return _sources[node] != null ? _sources[node].TrySetParameter(key, value) : _edgeEffects[edge].TrySetParameter(key, value);
        }

        private bool TryReadControl(int node, int edge, out float value)
        {
            string key = _edgeTargetKey[edge];
            return _sources[node] != null ? _sources[node].TryGetParameter(key, out value) : _edgeEffects[edge].TryGetParameter(key, out value);
        }

        private void ProcessNode(int node, float[] produced, int offset, int count, int channels)
        {
            if (_sources[node] != null)
            {
                _sources[node].Process(produced, offset, count, channels);
            }
            else
            {
                _chains[node].Process(produced, offset, count, channels);
            }
        }

        /// <summary>Whether an edge from <paramref name="start"/> can already reach <paramref name="target"/>.</summary>
        private bool Reaches(int start, int target)
        {
            if (start == target)
            {
                return true;
            }

            for (int node = 0; node < NodeCount; ++node)
            {
                _reached[node] = false;
            }

            _reached[start] = true;
            bool grew = true;
            while (grew)
            {
                grew = false;
                for (int edge = 0; edge < EdgeCount; ++edge)
                {
                    if (_reached[_edgeFrom[edge]] && !_reached[_edgeTo[edge]])
                    {
                        _reached[_edgeTo[edge]] = true;
                        grew = true;
                    }
                }
            }

            return _reached[target];
        }

        private bool ConflictsWithExistingPath(string path, int targetNode)
        {
            string candidate = string.IsNullOrWhiteSpace(path) ? DefaultNodePaths[targetNode] : path;
            for (int existing = 0; existing < NodeCount; ++existing)
            {
                if (existing != targetNode && string.Equals(GetNodePath(existing), candidate, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>Drops every prepared buffer, so the next block passes through until the graph is prepared again.</summary>
        private bool TryInvalidate()
        {
            if (!TryRestoreModulation())
            {
                return false;
            }

            Array.Clear(_edgeBaselineDirty, 0, _edgeBaselineDirty.Length);
            Array.Clear(_edgeBaselineValue, 0, _edgeBaselineValue.Length);
            Array.Clear(_edgeLastAppliedValue, 0, _edgeLastAppliedValue.Length);
            IsPrepared = false;
            ++StructureVersion;
            SampleRate = 0;
            LatencySamples = 0;
            PreparedBytes = 0;
            _controlSubBlockOffset = 0;
            ReleaseBuffers();
            return true;
        }

        private void ReleaseBuffers()
        {
            _edgeEffects = Array.Empty<DspEffect>();
            _sharedKnobs = Array.Empty<int>();
            _firstLevel = Array.Empty<int>();
            _firstTrigger = Array.Empty<int>();
            _nextControl = Array.Empty<int>();
            _buffers = Array.Empty<float[]>();
            _edgeLines = Array.Empty<float[]>();
        }

        // Check for shared modules on setup so parameter writes never walk the rack.
        internal readonly struct ControlScope : IDisposable
        {
            [ThreadStatic]
            private static DspGraph[] _active;

            [ThreadStatic]
            private static int _activeCount;

            private readonly DspGraph _graph;

            private ControlScope(DspGraph graph)
            {
                _graph = graph;
            }

            internal static ControlScope Enter(DspGraph graph)
            {
                Push(graph);
                return new ControlScope(graph);
            }

            internal static void Push(DspGraph graph)
            {
                if (graph == null)
                {
                    return;
                }

                _ = Interlocked.Increment(ref graph._controlCalls);
                DspGraph[] stack = _active;
                int count = _activeCount;
                if (stack == null)
                {
                    stack = new DspGraph[8];
                    _active = stack;
                }
                else
                {
                    int capacity = stack.Length;
                    if (capacity <= count)
                    {
                        DspGraph[] grown = new DspGraph[capacity * 2];
                        Array.Copy(stack, 0, grown, 0, count);
                        stack = grown;
                        _active = stack;
                    }
                }

                stack[count] = graph;
                _activeCount = count + 1;
            }

            internal static void Pop(DspGraph graph)
            {
                if (graph == null)
                {
                    return;
                }

                int count = _activeCount;
                if (0 < count)
                {
                    int top = count - 1;
                    _active[top] = null;
                    _activeCount = top;
                }

                _ = Interlocked.Decrement(ref graph._controlCalls);
            }

            internal static bool SharesModule(DspGraph graph)
            {
                int count = _activeCount;
                if (0 < count)
                {
                    for (int node = 0; node < graph.NodeCount; ++node)
                    {
                        if (Uses(graph._sources[node]) || Uses(graph._chains[node]))
                        {
                            return true;
                        }
                    }
                }

                return false;
            }

            internal static bool Uses(object module)
            {
                int count = _activeCount;
                if (count <= 0 || module == null)
                {
                    return false;
                }

                if (module is DspChain rack)
                {
                    foreach (DspEffect stage in rack)
                    {
                        if (Uses(stage))
                        {
                            return true;
                        }
                    }
                }

                DspGraph[] stack = _active;
                for (int index = count - 1; 0 <= index; --index)
                {
                    DspGraph active = stack[index];
                    if (active == null)
                    {
                        continue;
                    }

                    for (int node = 0; node < active.NodeCount; ++node)
                    {
                        DspChain chain = active._chains[node];
                        if (
                            ReferenceEquals(active._sources[node], module)
                            || ReferenceEquals(chain, module)
                            || (module is DspEffect stage && chain != null && 0 <= chain.FindSlot(stage, -1))
                        )
                        {
                            return true;
                        }
                    }
                }

                return false;
            }

            public void Dispose()
            {
                Pop(_graph);
            }
        }

        // Socket reads may nest. An inner query must not allow edits while an outer call still uses the buffers.
        internal readonly struct CallScope : IDisposable
        {
            private readonly DspGraph _graph;

            internal CallScope(DspGraph graph)
            {
                _graph = graph;
                ++graph._activeCalls;
            }

            public void Dispose()
            {
                --_graph._activeCalls;
                // Failed setup may leave a partial map. Solo only compacts an unprepared graph.
                if (!_graph.IsPrepared && _graph._activeCalls == 0)
                {
                    _graph.ReleaseBuffers();
                }
            }
        }
    }
}
