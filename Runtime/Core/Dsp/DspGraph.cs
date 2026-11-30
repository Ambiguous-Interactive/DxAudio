namespace WallstopStudios.DxAudio
{
    using System;
    using System.Globalization;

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
    /// </remarks>
    public sealed class DspGraph
    {
        /// <summary>How many nodes one graph holds.</summary>
        public const int MaximumNodes = 16;

        /// <summary>How many edges one graph holds, counted in one direction each.</summary>
        public const int MaximumEdges = 32;

        /// <summary>The most memory one prepared graph may reserve, in bytes.</summary>
        /// <remarks>
        /// A graph sizes a buffer per node and a delay line per edge that needs one, so its cost grows with every
        /// block shape. Two mebibytes holds a stereo graph of sixteen nodes and thirty-two edges at any Unity block
        /// size; a graph that asks for more is refused in <see cref="TryPrepare"/> rather than allocated.
        /// </remarks>
        public const int MaximumPreparedBytes = 2 * 1024 * 1024;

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

        /// <summary>Monotonic revision incremented whenever topology or prepared layout changes.</summary>
        internal int StructureVersion { get; private set; }

        private readonly DspChain[] _chains = new DspChain[MaximumNodes];
        private readonly DspSource[] _sources = new DspSource[MaximumNodes];
        private readonly string[] _nodePaths = new string[MaximumNodes];
        private readonly ulong[] _nodeInstances = new ulong[MaximumNodes];
        private readonly int[] _edgeFrom = new int[MaximumEdges];
        private readonly int[] _edgeTo = new int[MaximumEdges];
        private readonly int[] _edgeDelayFrames = new int[MaximumEdges];
        private readonly int[] _edgePosition = new int[MaximumEdges];
        private readonly int[] _order = new int[MaximumNodes];
        private readonly int[] _age = new int[MaximumNodes];
        private readonly int[] _incoming = new int[MaximumNodes];
        private readonly bool[] _reached = new bool[MaximumNodes];
        private int _channels;
        private int _blockFrames;
        private int _input;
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
            if (chain == null || MaximumNodes <= NodeCount || ConflictsWithExistingPath(path, NodeCount))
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

            int added = NodeCount;
            _chains[added] = chain;
            _sources[added] = null;
            _nodePaths[added] = string.IsNullOrWhiteSpace(path) ? null : path;
            _nodeInstances[added] = instanceIndex;
            ++NodeCount;
            Invalidate();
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
            if (source == null || MaximumNodes <= NodeCount || ConflictsWithExistingPath(path, NodeCount))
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

            int added = NodeCount;
            _chains[added] = null;
            _sources[added] = source;
            _nodePaths[added] = string.IsNullOrWhiteSpace(path) ? null : path;
            _nodeInstances[added] = instanceIndex;
            ++NodeCount;
            Invalidate();
            node = added;
            return true;
        }

        /// <summary>Updates the path and instance index metadata on an existing node.</summary>
        public bool TrySetNodePath(int node, string path, ulong instanceIndex = 0UL)
        {
            if (node < 0 || NodeCount <= node || ConflictsWithExistingPath(path, node))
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
        public bool TryFindNode(string path, out int node)
        {
            if (!string.IsNullOrWhiteSpace(path))
            {
                for (int index = 0; index < NodeCount; ++index)
                {
                    if (string.Equals(GetNodePath(index), path, StringComparison.Ordinal))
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
            if (from < 0 || to < 0 || NodeCount <= from || NodeCount <= to || from == to || _sources[to] != null || MaximumEdges <= EdgeCount)
            {
                return false;
            }

            for (int edge = 0; edge < EdgeCount; ++edge)
            {
                if (_edgeFrom[edge] == from && _edgeTo[edge] == to)
                {
                    return false;
                }
            }

            if (Reaches(to, from))
            {
                return false;
            }

            _edgeFrom[EdgeCount] = from;
            _edgeTo[EdgeCount] = to;
            ++EdgeCount;
            Invalidate();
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
            Invalidate();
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

            if (0 <= inputNode && HasIncomingEdge(inputNode))
            {
                error = $"Input node {inputNode} cannot have incoming edges.";
                return false;
            }

            if (inputNode < 0 && !HasAnySource())
            {
                error = "Graph has no input node and no source nodes.";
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
                    if (_edgeTo[edge] == node && arrival < _age[_edgeFrom[edge]])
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

            float[][] lines = new float[EdgeCount][];
            for (int edge = 0; edge < EdgeCount; ++edge)
            {
                int delay = _edgeDelayFrames[edge];
                lines[edge] = 0 < delay ? new float[(delay + maxBlockSize) * channels] : Array.Empty<float>();
                _edgePosition[edge] = 0;
            }

            _buffers = buffers;
            _edgeLines = lines;
            SampleRate = sampleRate;
            _channels = channels;
            _blockFrames = maxBlockSize;
            _input = inputNode;
            _output = outputNode;
            LatencySamples = _age[outputNode];
            PreparedBytes = (int)samples * sizeof(float);
            IsPrepared = true;
            ++StructureVersion;
            Reset();
            error = string.Empty;
            return true;
        }

        /// <summary>Runs the graph over <paramref name="count"/> interleaved samples of <paramref name="buffer"/> in place.</summary>
        /// <remarks>
        /// A block no prepared graph matches passes through untouched, the same rule a chain and an effect keep.
        /// </remarks>
        public void Process(float[] buffer, int offset, int count, int channels)
        {
            Process(buffer, offset, count, channels, null);
        }

        /// <summary>Clears every node buffer and delay line and resets every stage, so a reused graph starts silent.</summary>
        public void Reset()
        {
            if (!IsPrepared)
            {
                return;
            }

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
            }
        }

        internal void Process(float[] buffer, int offset, int count, int channels, DspGraphMeterTap meters)
        {
            if (!IsPrepared || buffer == null || channels != _channels || offset < 0 || count <= 0 || count % channels != 0 || buffer.Length - count < offset)
            {
                return;
            }

            if (_blockFrames < count / channels)
            {
                return;
            }

            float[][] buffers = _buffers;
            foreach (float[] nodeBuffer in buffers)
            {
                Array.Clear(nodeBuffer, 0, count);
            }

            DspGraphSpectrumTap spectrum = meters?.Spectrum;
            int spectrumNode = spectrum?.BeginBlock(meters, count / channels) ?? -1;
            if (0 <= _input)
            {
                Array.Copy(buffer, offset, buffers[_input], 0, count);
            }

            for (int index = 0; index < NodeCount; ++index)
            {
                int node = _order[index];
                float[] produced = buffers[node];
                if (node == spectrumNode)
                {
                    spectrum.CaptureInput(produced, channels);
                    ProcessNode(node, produced, count, channels);
                    spectrum.CaptureOutput(produced, channels);
                }
                else
                {
                    ProcessNode(node, produced, count, channels);
                }

                for (int edge = 0; edge < EdgeCount; ++edge)
                {
                    if (_edgeFrom[edge] == node)
                    {
                        Carry(edge, produced, count, channels, buffers[_edgeTo[edge]]);
                    }
                }
            }

            if (meters != null)
            {
                ObserveMeters(meters, count, channels);
            }

            Array.Copy(buffers[_output], 0, buffer, offset, count);
        }

        /// <summary>Keeps only root-to-output paths through one node in a fresh audition graph.</summary>
        internal bool TrySolo(int inputNode, int outputNode, int soloNode, out int soloInput, out int soloOutput, DspGraphMeterTap meters = null)
        {
            if (
                IsPrepared
                || outputNode < 0
                || soloNode < 0
                || NodeCount <= inputNode
                || NodeCount <= outputNode
                || NodeCount <= soloNode
                || (0 <= inputNode && _sources[inputNode] != null)
                || (0 <= inputNode && HasIncomingEdge(inputNode))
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
            Span<int> remap = stackalloc int[MaximumNodes];
            int keptNodes = 0;
            for (int node = 0; node < NodeCount; ++node)
            {
                leadsToSolo[node] = Reaches(node, soloNode);
                followsSolo[node] = Reaches(soloNode, node);
                bool keep = leadsToSolo[node] || followsSolo[node];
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

            int keptEdges = 0;
            for (int edge = 0; edge < EdgeCount; ++edge)
            {
                int from = _edgeFrom[edge];
                int to = _edgeTo[edge];
                // A shortcut from before Solo to after it can join two kept nodes and still miss Solo.
                bool keep = leadsToSolo[to] || followsSolo[from];
                meters?.MapEdge(edge, keep ? keptEdges : -1);
                if (keep)
                {
                    _edgeFrom[keptEdges] = remap[from];
                    _edgeTo[keptEdges] = remap[to];
                    ++keptEdges;
                }
            }

            Array.Clear(_chains, keptNodes, NodeCount - keptNodes);
            Array.Clear(_sources, keptNodes, NodeCount - keptNodes);
            Array.Clear(_nodePaths, keptNodes, NodeCount - keptNodes);
            Array.Clear(_nodeInstances, keptNodes, NodeCount - keptNodes);
            NodeCount = keptNodes;
            EdgeCount = keptEdges;
            ++StructureVersion;
            soloInput = 0 <= inputNode && leadsToSolo[inputNode] ? remap[inputNode] : -1;
            soloOutput = remap[outputNode];
            return true;
        }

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

        private bool HasIncomingEdge(int node)
        {
            for (int edge = 0; edge < EdgeCount; ++edge)
            {
                if (_edgeTo[edge] == node)
                {
                    return true;
                }
            }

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

        private void ProcessNode(int node, float[] produced, int count, int channels)
        {
            if (_sources[node] != null)
            {
                _sources[node].Process(produced, 0, count, channels);
            }
            else
            {
                _chains[node].Process(produced, 0, count, channels);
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
        private void Invalidate()
        {
            IsPrepared = false;
            ++StructureVersion;
            SampleRate = 0;
            LatencySamples = 0;
            PreparedBytes = 0;
            _buffers = Array.Empty<float[]>();
            _edgeLines = Array.Empty<float[]>();
        }
    }
}
