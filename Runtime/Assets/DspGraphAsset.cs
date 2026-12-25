namespace WallstopStudios.DxAudio
{
    using System;
    using System.Collections.Generic;
    using UnityEngine;

    /// <summary>A graph of chains, sources, and reusable modules, authored as data: which nodes run, how they connect, and where the signal enters and leaves.</summary>
    /// <remarks>
    /// A chain is a recipe for one signal path; a graph is a recipe for several that run side by side. This asset holds
    /// the recipe only: a voice builds its own <see cref="DspGraph" /> from it, with a fresh chain or source per node,
    /// because delay lines and envelopes belong to the voice that is playing. Module nodes reference another
    /// <see cref="DspGraphAsset" /> and flatten at build time via <see cref="DspModuleFlattener" />.
    ///
    /// Nodes are named, and edges name their two ends, so adding or removing a node does not move the edges that pass
    /// over another node. The name is the identity: two nodes may not share one, and an edge to a name no node holds
    /// is refused rather than guessed at.
    /// </remarks>
    [CreateAssetMenu(fileName = "DspGraph", menuName = "Wallstop Studios/DxAudio/DSP/Graph")]
    public sealed class DspGraphAsset : ScriptableObject
    {
        /// <summary>The rate <see cref="FindProblems" /> prepares at when it checks the memory budget.</summary>
        public const int ReferenceSampleRate = 48_000;

        /// <summary>The block size <see cref="FindProblems" /> prepares with when it checks the memory budget.</summary>
        public const int ReferenceBlockFrames = 1_024;

        /// <summary>The channel count <see cref="FindProblems" /> prepares with when it checks the memory budget.</summary>
        public const int ReferenceChannels = 2;

        [ThreadStatic]
        private static HashSet<DspGraphAsset> _sourceScanVisited;

        /// <summary>The authored nodes, in the order the account lists them.</summary>
        public IReadOnlyList<DspGraphNode> Nodes => _nodes;

        /// <summary>The authored connections.</summary>
        public IReadOnlyList<DspGraphEdge> Edges => _edges;

        /// <summary>The parameters exposed when this graph is referenced as a reusable module.</summary>
        public IReadOnlyList<DspExposedKnob> ExposedKnobs => _exposedKnobs;

        /// <summary>Optional loop length declared by this graph or module.</summary>
        public DspLoopLength LoopLength => _loopLength;

        /// <summary>The name of the node the signal enters.</summary>
        public string InputNode => _inputNode;

        /// <summary>The name of the node the signal leaves.</summary>
        public string OutputNode => _outputNode;

        /// <summary>How many nodes the graph holds.</summary>
        public int NodeCount => _nodes.Count;

        /// <summary>How many edges the graph holds.</summary>
        public int EdgeCount => _edges.Count;

        /// <summary>Whether at least one node in this graph or its referenced modules holds a <see cref="DspSourceAsset"/> root.</summary>
        public bool HasSourceNodes
        {
            get
            {
                bool hasModules = false;
                foreach (DspGraphNode node in _nodes)
                {
                    if (node == null)
                    {
                        continue;
                    }

                    if (node.IsSource)
                    {
                        return true;
                    }

                    if (node.IsModule)
                    {
                        hasModules = true;
                    }
                }

                if (!hasModules)
                {
                    return false;
                }

                HashSet<DspGraphAsset> visited = _sourceScanVisited ??= new HashSet<DspGraphAsset>();
                try
                {
                    return HasSourceNodesRecursive(visited);
                }
                finally
                {
                    visited.Clear();
                }
            }
        }

        internal IReadOnlyList<SfxRenderKnob> InitialParameters => _initialParameters;

        [SerializeField]
        [Tooltip("The nodes the signal can pass through. Each one runs a chain, generates from a source, references a module, or passes its input on as a junction.")]
        private List<DspGraphNode> _nodes = new();

        [SerializeField]
        [Tooltip("The connections between nodes. A node with several incoming edges sums them, and one with several outgoing edges feeds every one.")]
        private List<DspGraphEdge> _edges = new();

        [SerializeField]
        [Tooltip("The node that receives the voice's block. The signal enters here.")]
        private string _inputNode;

        [SerializeField]
        [Tooltip("The node that leaves the graph. The signal is read from here.")]
        private string _outputNode;

        [SerializeField]
        [Tooltip("Parameters exposed by this graph when used as a reusable module inside another graph.")]
        private List<DspExposedKnob> _exposedKnobs = new();

        [SerializeField]
        [Tooltip("Initial values for specific node parameters. Unpacking preserves module knob overrides here.")]
        private List<SfxRenderKnob> _initialParameters = new();

        [SerializeField]
        [Tooltip("Optional loop length declared musically (bars, meter, BPM) or in explicit seconds.")]
        private DspLoopLength _loopLength;

        /// <summary>Builds a graph asset in code, for tests and for games that author audio at runtime.</summary>
        public static DspGraphAsset Create(IEnumerable<DspGraphNode> nodes, IEnumerable<DspGraphEdge> edges, string inputNode, string outputNode)
        {
            return Create(nodes, edges, inputNode, outputNode, null, DspLoopLength.None);
        }

        /// <summary>Builds a graph asset in code with exposed module knobs.</summary>
        public static DspGraphAsset Create(
            IEnumerable<DspGraphNode> nodes,
            IEnumerable<DspGraphEdge> edges,
            string inputNode,
            string outputNode,
            IEnumerable<DspExposedKnob> exposedKnobs
        )
        {
            return Create(nodes, edges, inputNode, outputNode, exposedKnobs, DspLoopLength.None);
        }

        /// <summary>Builds a graph asset in code with exposed module knobs and an optional loop length.</summary>
        public static DspGraphAsset Create(
            IEnumerable<DspGraphNode> nodes,
            IEnumerable<DspGraphEdge> edges,
            string inputNode,
            string outputNode,
            IEnumerable<DspExposedKnob> exposedKnobs,
            DspLoopLength loopLength
        )
        {
            DspGraphAsset asset = CreateInstance<DspGraphAsset>();
            asset._nodes = nodes == null ? new List<DspGraphNode>() : new List<DspGraphNode>(nodes);
            asset._edges = edges == null ? new List<DspGraphEdge>() : new List<DspGraphEdge>(edges);
            asset._inputNode = inputNode ?? string.Empty;
            asset._outputNode = outputNode ?? string.Empty;
            asset._exposedKnobs = exposedKnobs == null ? new List<DspExposedKnob>() : new List<DspExposedKnob>(exposedKnobs);
            asset._loopLength = loopLength;
            return asset;
        }

        /// <summary>Builds a source-rooted synthesis graph asset with no external audio input.</summary>
        public static DspGraphAsset CreateSourceGraph(IEnumerable<DspGraphNode> nodes, IEnumerable<DspGraphEdge> edges, string outputNode)
        {
            return Create(nodes, edges, string.Empty, outputNode, null, DspLoopLength.None);
        }

        /// <summary>Builds a source-rooted synthesis graph asset with exposed module knobs.</summary>
        public static DspGraphAsset CreateSourceGraph(IEnumerable<DspGraphNode> nodes, IEnumerable<DspGraphEdge> edges, string outputNode, IEnumerable<DspExposedKnob> exposedKnobs)
        {
            return Create(nodes, edges, string.Empty, outputNode, exposedKnobs, DspLoopLength.None);
        }

        /// <summary>Builds a source-rooted synthesis graph asset with exposed module knobs and a declared loop length.</summary>
        public static DspGraphAsset CreateSourceGraph(
            IEnumerable<DspGraphNode> nodes,
            IEnumerable<DspGraphEdge> edges,
            string outputNode,
            IEnumerable<DspExposedKnob> exposedKnobs,
            DspLoopLength loopLength
        )
        {
            return Create(nodes, edges, string.Empty, outputNode, exposedKnobs, loopLength);
        }

        /// <summary>Adds a finding when the graph cannot be prepared at a reference output layout.</summary>
        private static DspGraph PrepareForFindings(Action<int, int, string> report, DspGraph graph, int input, int output)
        {
            if (!graph.TryPrepare(ReferenceSampleRate, ReferenceBlockFrames, ReferenceChannels, input, output))
            {
                report(
                    -1,
                    -1,
                    $"The graph cannot be prepared at {ReferenceSampleRate} Hz for {ReferenceChannels} channels and "
                        + $"{ReferenceBlockFrames}-frame blocks: a chain refused the layout, or the graph is over its {DspGraph.MaximumPreparedBytes / (1024 * 1024)} MiB budget."
                );
                return null;
            }

            return graph;
        }

        /// <summary>The position of the node named <paramref name="name" />, or -1 when no node holds that name.</summary>
        /// <remarks>
        /// The position is what <see cref="DspGraph" /> calls a node when the graph has no module nodes. When a graph
        /// contains modules, use <see cref="TryCreateGraph(out DspGraph, out DspModuleFlattenResult)" /> to resolve
        /// flattened node indices by path.
        /// </remarks>
        public int IndexOfNode(DspNodePath name)
        {
            string text = name.Text;
            if (string.IsNullOrEmpty(text))
            {
                return -1;
            }

            for (int index = 0; index < _nodes.Count; ++index)
            {
                DspGraphNode node = _nodes[index];
                if (node != null && string.Equals(node.Name, text, StringComparison.Ordinal))
                {
                    return index;
                }
            }

            return -1;
        }

        /// <summary>
        /// Builds a flattened graph holding one fresh chain or source per node, ready for <see cref="DspGraph.TryPrepare" />.
        /// </summary>
        /// <remarks>
        /// This is prepare work, not play work: it allocates the graph and one fresh chain or source per node, so a
        /// voice calls it from its warm-up or its first meet of the asset, never from the audio thread. A refused asset
        /// answers <see langword="false" /> and leaves <paramref name="graph" /> null, so the caller passes the block
        /// through instead of running half a graph. <see cref="FindProblems" /> says which part failed.
        /// </remarks>
        public bool TryCreateGraph(out DspGraph graph)
        {
            return TryCreateGraph(null, out graph, out _);
        }

        /// <summary>Builds a flattened graph and returns the resolved flattened input and output node indices.</summary>
        public bool TryCreateGraph(out DspGraph graph, out int inputNode, out int outputNode)
        {
            if (!TryCreateGraph(null, out DspGraph built, out DspModuleFlattenResult flatten))
            {
                graph = null;
                inputNode = -1;
                outputNode = -1;
                return false;
            }

            graph = built;
            inputNode = flatten.InputNode;
            outputNode = flatten.OutputNode;
            return true;
        }

        /// <summary>Builds a flattened graph and returns the full <see cref="DspModuleFlattenResult"/> path map and diagnostics.</summary>
        public bool TryCreateGraph(out DspGraph graph, out DspModuleFlattenResult result)
        {
            return TryCreateGraph(null, out graph, out result);
        }

        /// <summary>What stops this asset from playing, as one line per problem; empty means it can be built.</summary>
        /// <remarks>
        /// This is authoring and diagnostics work, so it allocates and reads the same fields the inspector shows. The
        /// audio path calls <see cref="TryCreateGraph(out DspGraph)" /> while it prepares a voice, never this.
        /// </remarks>
        public IReadOnlyList<string> FindProblems()
        {
            List<string> problems = new();
            CollectProblems(
                (_, _, message) =>
                {
                    problems.Add(message);
                }
            );
            return problems;
        }

        internal DspGraph CollectProblems(Action<int, int, string> report)
        {
            bool found = false;

            DspModuleDefinition definition = ToModuleDefinition();
            bool flattened = DspModuleFlattener.TryFlatten(definition, Add, out DspGraph built, out DspModuleFlattenResult flatten);
            if (!flattened || found)
            {
                return null;
            }

            AddPathProblems(Add, built, flatten);
            if (found)
            {
                return null;
            }

            return PrepareForFindings(Add, built, flatten.InputNode, flatten.OutputNode);

            void Add(int node, int edge, string message)
            {
                found = true;
                report(node, edge, message);
            }
        }

        internal bool TryCreateGraph(ISet<string> bypassedNodes, out DspGraph graph)
        {
            return TryCreateGraph(bypassedNodes, out graph, out _);
        }

        internal bool TryCreateGraph(ISet<string> bypassedNodes, out DspGraph graph, out DspModuleFlattenResult result)
        {
            DspModuleDefinition definition = ToModuleDefinition();
            return DspModuleFlattener.TryFlatten(definition, out graph, out result, 0UL, bypassedNodes);
        }

        internal void SetInitialParameters(List<SfxRenderKnob> parameters)
        {
            _initialParameters = parameters;
        }

        internal DspModuleDefinition ToModuleDefinition()
        {
            return ToModuleDefinition(new Dictionary<DspGraphAsset, DspModuleDefinition>());
        }

        private DspModuleDefinition ToModuleDefinition(Dictionary<DspGraphAsset, DspModuleDefinition> cache)
        {
            if (cache.TryGetValue(this, out DspModuleDefinition cached))
            {
                return cached;
            }

            List<DspModuleNodeDefinition> nodes = new(_nodes.Count);
            List<DspModuleEdgeDefinition> edges = new(_edges.Count);
            string displayName = string.IsNullOrWhiteSpace(name) ? "DspGraphAsset" : name;
            DspModuleDefinition definition = new(displayName, nodes, edges, _inputNode, _outputNode, _exposedKnobs, this, _loopLength);
            int parameterCount = _initialParameters.Count;
            if (parameterCount != 0)
            {
                (string, string, float)[] parameters = new (string, string, float)[parameterCount];
                for (int index = 0; index < parameters.Length; ++index)
                {
                    SfxRenderKnob knob = _initialParameters[index];
                    parameters[index] = (knob.NodePath, knob.ParameterKey, knob.Value);
                }

                definition.InitialParameters = parameters;
            }

            cache[this] = definition;

            foreach (DspGraphNode node in _nodes)
            {
                if (node == null)
                {
                    nodes.Add(null);
                    continue;
                }

                Func<DspChain> chainFactory = node.Chain != null ? () => node.CreateChain() : null;
                Func<DspSource> sourceFactory = node.Source != null ? () => node.CreateSource() : null;
                Func<string> sourceProblem = node.Source != null ? () => node.SourceProblem : null;
                DspModuleDefinition childModule = node.Module != null ? node.Module.ToModuleDefinition(cache) : null;
                nodes.Add(DspModuleNodeDefinition.CreateRaw(node.Name, chainFactory, sourceFactory, sourceProblem, childModule, node.KnobValues));
            }

            foreach (DspGraphEdge edge in _edges)
            {
                if (edge == null)
                {
                    edges.Add(null);
                }
                else if (edge.IsModulation)
                {
                    edges.Add(DspModuleEdgeDefinition.ForModulation(edge.From, edge.Target, edge.Attenuator, edge.Offset));
                }
                else
                {
                    edges.Add(DspModuleEdgeDefinition.ForAudio(edge.From, edge.To));
                }
            }

            return definition;
        }

        private bool HasSourceNodesRecursive(HashSet<DspGraphAsset> visited)
        {
            if (!visited.Add(this))
            {
                return false;
            }

            foreach (DspGraphNode node in _nodes)
            {
                if (node == null)
                {
                    continue;
                }

                if (node.IsSource)
                {
                    return true;
                }

                if (node.Module != null && node.Module.HasSourceNodesRecursive(visited))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>Adds one problem per node that no root can reach or that cannot reach the output.</summary>
        private void AddPathProblems(Action<int, int, string> report, DspGraph graph, DspModuleFlattenResult flatten)
        {
            int input = flatten.InputNode;
            int output = flatten.OutputNode;
            int nodeCount = graph.NodeCount;
            bool[] reached = new bool[nodeCount];
            bool[] reaches = new bool[nodeCount];
            if (0 <= input && input < nodeCount)
            {
                reached[input] = true;
            }

            for (int index = 0; index < nodeCount; ++index)
            {
                if (graph.TryGetSource(index, out _))
                {
                    reached[index] = true;
                }
            }

            if (0 <= output && output < nodeCount)
            {
                reaches[output] = true;
            }

            int edgeCount = graph.EdgeCount;
            bool grew = true;
            while (grew)
            {
                grew = false;
                for (int edge = 0; edge < edgeCount; ++edge)
                {
                    if (!graph.TryGetEdge(edge, out int from, out int to))
                    {
                        continue;
                    }

                    if (reached[from] && !reached[to])
                    {
                        reached[to] = true;
                        grew = true;
                    }

                    if (reaches[to] && !reaches[from])
                    {
                        reaches[from] = true;
                        grew = true;
                    }
                }
            }

            string origin = 0 <= input ? "the input" : "a root";
            for (int index = 0; index < nodeCount; ++index)
            {
                if (!reached[index] || !reaches[index])
                {
                    string path = graph.GetNodePath(index);
                    int topIndex = flatten.GetTopLevelOwner(index);
                    report(topIndex, -1, $"The node \"{path}\" is off the path from {origin} to the output, so it would never run.");
                }
            }
        }
    }
}
