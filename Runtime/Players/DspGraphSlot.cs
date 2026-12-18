namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>One graph asset prepared for every block shape one voice can be handed.</summary>
    /// <remarks>
    /// A graph holds a buffer per node and a line per waiting edge, so it follows the same rule a chain does: one
    /// prepared slot runs on at most one voice at a time, and every block shape up to the output layout is prepared so
    /// narrower callbacks never bypass the graph silently.
    /// </remarks>
    internal sealed class DspGraphSlot : DspPoolSlot, AudioLayout.IStage
    {
        private const int MaxKnobReads = 4;

        /// <summary>The asset every graph in this slot was built from.</summary>
        public DspGraphAsset Asset { get; }

        /// <summary>How many channel block shapes this slot has prepared.</summary>
        internal int PreparedShapeCount => _graphs.Length;

        private DspGraph[] _graphs = Array.Empty<DspGraph>();

        public DspGraphSlot(DspGraphAsset asset)
        {
            Asset = asset;
        }

        private static int CountParameters(DspGraph graph)
        {
            int parameters = 0;
            int nodes = graph.NodeCount;
            for (int node = 0; node < nodes; ++node)
            {
                if (graph.TryGetSource(node, out DspSource source))
                {
                    parameters += source.ParameterCount;
                }
                else if (graph.TryGetChain(node, out DspChain chain))
                {
                    foreach (DspEffect effect in chain)
                    {
                        parameters += effect.ParameterCount;
                    }
                }
            }

            return parameters;
        }

        private static bool TryRead(DspGraph graph, int node, int effect, string parameterKey, out float value)
        {
            if (graph.TryGetSource(node, out DspSource source))
            {
                return source.TryGetParameter(parameterKey, out value);
            }

            if (graph.TryGetChain(node, out DspChain chain))
            {
                return chain.TryGetParameter(effect, parameterKey, out value);
            }

            value = 0f;
            return false;
        }

        private static bool TryWrite(DspGraph graph, int node, int effect, string parameterKey, float value)
        {
            if (graph.TryGetSource(node, out DspSource source))
            {
                return source.TrySetParameter(parameterKey, value);
            }

            return graph.TryGetChain(node, out DspChain chain) && chain.TrySetParameter(effect, parameterKey, value);
        }

        /// <summary>Builds one graph for every block shape up to <paramref name="shapes" /> channels.</summary>
        public void Prepare(int sampleRate, int blockSize, int shapes)
        {
            // Freshly built nodes carry the authored values, so nothing is left to put back.
            ForgetChanges();
            if (Asset == null)
            {
                _graphs = Array.Empty<DspGraph>();
                return;
            }

            _graphs = new DspGraph[shapes];
            for (int index = 0; index < shapes; ++index)
            {
                if (Asset == null)
                {
                    _graphs = Array.Empty<DspGraph>();
                    return;
                }

                /*
                    An asset that cannot be built leaves an unprepared graph, which passes every block through, the
                    same answer a chain that refuses its layout gives. The inspector reports why it was refused.
                */
                bool created = Asset.TryCreateGraph(out DspGraph built, out int inputNode, out int outputNode);
                DspGraph graph = created ? built : new DspGraph();
                if (created)
                {
                    _ = graph.TryPrepare(sampleRate, blockSize, index + 1, inputNode, outputNode);
                }

                _graphs[index] = graph;
            }

            if (0 < shapes)
            {
                ReserveChanges(CountParameters(_graphs[0]));
            }

            NoteStructure();
        }

        /// <summary>The graph prepared for <paramref name="channels" />, or null when that shape is wider than the layout.</summary>
        public DspGraph For(int channels)
        {
            if (channels <= 0 || _graphs.Length < channels)
            {
                return null;
            }

            return _graphs[channels - 1];
        }

        /// <summary>Sets <paramref name="parameterKey" /> on the node at <paramref name="nodePath" />, in every prepared block shape.</summary>
        /// <remarks>
        /// A source node takes the key itself; a chain node sets it on every effect that accepts it. Main thread only. The
        /// slot puts the authored value back when it is next assigned.
        /// </remarks>
        public bool TrySetParameter(string nodePath, string parameterKey, float value)
        {
            if (!TryFindNode(nodePath, parameterKey, value, out int node))
            {
                return false;
            }

            DspGraph template = _graphs[0];
            if (template.TryGetSource(node, out _))
            {
                return SetEveryShape(node, -1, parameterKey, value);
            }

            bool updated = false;
            int effects = template.TryGetChain(node, out DspChain chain) ? chain.Count : 0;
            for (int effect = 0; effect < effects; ++effect)
            {
                if (SetEveryShape(node, effect, parameterKey, value))
                {
                    updated = true;
                }
            }

            return updated;
        }

        /// <summary>Sets <paramref name="parameterKey" /> on one effect of the chain node at <paramref name="nodePath" />, in every prepared block shape.</summary>
        /// <remarks>Main thread only. The slot puts the authored value back when it is next assigned.</remarks>
        public bool TrySetParameter(string nodePath, int effectIndex, string parameterKey, float value)
        {
            if (!TryFindNode(nodePath, parameterKey, value, out int node) || effectIndex < 0 || !_graphs[0].TryGetChain(node, out DspChain chain) || chain.Count <= effectIndex)
            {
                return false;
            }

            return SetEveryShape(node, effectIndex, parameterKey, value);
        }

        /// <summary>Clears every block shape this asset prepared, so a reused voice starts silent at any width.</summary>
        public override void Reset()
        {
            foreach (DspGraph graph in _graphs)
            {
                graph.Reset();
            }
        }

        // A wire can be driving the parameter on this shape. The knob under it is what a new play starts from.
        protected override bool TryReadFirstShape(int node, int effect, string parameterKey, out float value)
        {
            DspGraph graph = _graphs[0];
            DspEffect stage = 0 <= effect && graph.TryGetChain(node, out DspChain chain) ? chain[effect] : null;
            float knob = 0f;
            for (int attempt = 0; attempt < MaxKnobReads; ++attempt)
            {
                if (!TryRead(graph, node, effect, parameterKey, out float live))
                {
                    value = 0f;
                    return false;
                }

                knob = graph.UnmodulatedValue(node, stage, parameterKey, live) ?? live;

                // The audio thread can apply the wire between the two reads. Read again until the value holds still.
                if (TryRead(graph, node, effect, parameterKey, out float again) && again == live)
                {
                    break;
                }
            }

            if (!AudioMath.IsFinite(knob))
            {
                value = 0f;
                return false;
            }

            value = knob;
            return true;
        }

        /*
            Node edits only ever add to a graph's version, so while that sum holds, the same chains are summed below and
            an effect added to or removed from one of them moves the second sum.
        */
        protected override long ReadStructure()
        {
            long graphs = 0L;
            long chains = 0L;
            foreach (DspGraph graph in _graphs)
            {
                graphs += graph.StructureVersion;
                int nodes = graph.NodeCount;
                for (int node = 0; node < nodes; ++node)
                {
                    if (graph.TryGetChain(node, out DspChain chain))
                    {
                        chains += chain.StructureVersion;
                    }
                }
            }

            return (graphs << 32) ^ chains;
        }

        protected override bool WriteEveryShape(int node, int effect, string parameterKey, float value)
        {
            bool updated = false;
            foreach (DspGraph graph in _graphs)
            {
                if (TryWrite(graph, node, effect, parameterKey, value))
                {
                    updated = true;
                }
            }

            return updated;
        }

        // Every shape is built from one asset, so a node keeps its index and path in each of them.
        private bool TryFindNode(string nodePath, string parameterKey, float value, out int node)
        {
            if (_graphs.Length == 0 || !_graphs[0].IsPrepared || string.IsNullOrWhiteSpace(parameterKey) || !AudioMath.IsFinite(value))
            {
                node = -1;
                return false;
            }

            return _graphs[0].TryFindNode(nodePath, out node);
        }
    }
}
