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

        protected override int ShapeCount => _graphs.Length;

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

        private static bool TryReadKnob(DspGraph graph, int node, int effect, string parameterKey, out float value)
        {
            DspEffect stage = 0 <= effect && graph.TryGetChain(node, out DspChain chain) && effect < chain.Count ? chain[effect] : null;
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

        private static bool TryFindSource(DspGraph graph, int nodeHint, DspSource target, out int node)
        {
            if (graph.TryGetSource(nodeHint, out DspSource hinted) && ReferenceEquals(hinted, target))
            {
                node = nodeHint;
                return true;
            }

            int nodes = graph.NodeCount;
            for (int index = 0; index < nodes; ++index)
            {
                if (index != nodeHint && graph.TryGetSource(index, out DspSource candidate) && ReferenceEquals(candidate, target))
                {
                    node = index;
                    return true;
                }
            }

            node = -1;
            return false;
        }

        private static bool TryFindEffect(DspGraph graph, int nodeHint, int effectHint, DspEffect target, out int node, out DspChain chain, out int slot)
        {
            if (graph.TryGetChain(nodeHint, out DspChain hinted))
            {
                int hintedSlot = hinted.FindSlot(target, effectHint);
                if (0 <= hintedSlot)
                {
                    node = nodeHint;
                    chain = hinted;
                    slot = hintedSlot;
                    return true;
                }
            }

            int nodes = graph.NodeCount;
            for (int index = 0; index < nodes; ++index)
            {
                if (index != nodeHint && graph.TryGetChain(index, out DspChain candidate))
                {
                    int found = candidate.FindSlot(target, effectHint);
                    if (0 <= found)
                    {
                        node = index;
                        chain = candidate;
                        slot = found;
                        return true;
                    }
                }
            }

            node = -1;
            chain = null;
            slot = -1;
            return false;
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

        /// <summary>Sets the parameter at <paramref name="address" /> in every prepared block shape.</summary>
        /// <remarks>
        /// In a chain, an address with no effect sets every effect that accepts the key. Main thread only. The slot puts the
        /// authored value back when it is next assigned.
        /// </remarks>
        public bool TrySetParameter(in DspParameterAddress address, float value)
        {
            if (_graphs.Length == 0 || !_graphs[0].IsPrepared || !address.IsComplete || !AudioMath.IsFinite(value) || !_graphs[0].TryFindNode(address.Node, out int node))
            {
                return false;
            }

            // Every shape is built from one asset, so a node keeps its index and path in each of them.
            DspGraph template = _graphs[0];
            if (template.TryGetSource(node, out _))
            {
                return SetEveryShape(node, -1, address.KeyText, value);
            }

            if (!template.TryGetChain(node, out _))
            {
                return false;
            }

            int maxEffects = MaxChainEffectCount(node);
            if (address.EffectIndex.HasValue && (address.EffectIndex.Value < 0 || maxEffects <= address.EffectIndex.Value))
            {
                return false;
            }

            string key = address.Key;
            bool updated = false;
            int first = address.EffectIndex ?? 0;
            int end = address.EffectIndex.HasValue ? first + 1 : maxEffects;
            for (int effect = first; effect < end; ++effect)
            {
                if (SetEveryShape(node, effect, key, value))
                {
                    updated = true;
                }
            }

            return updated;
        }

        /// <summary>Clears every block shape this asset prepared, so a reused voice starts silent at any width.</summary>
        public override void Reset()
        {
            foreach (DspGraph graph in _graphs)
            {
                graph.Reset();

                // Start each shape now. One that plays later must not open a gate that the game closed by then.
                graph.WriteStarts();
            }
        }

        protected override void CaptureAuthoredStages()
        {
            if (_graphs.Length == 0 || !_graphs[0].IsPrepared)
            {
                BeginAuthoredStages(0, hasNodes: true);
                return;
            }

            DspGraph template = _graphs[0];
            int nodes = template.NodeCount;
            int total = 0;
            for (int node = 0; node < nodes; ++node)
            {
                if (template.TryGetSource(node, out _))
                {
                    ++total;
                }
                else if (template.TryGetChain(node, out DspChain chain))
                {
                    total += chain.Count;
                }
            }

            BeginAuthoredStages(total, hasNodes: true);
            int stage = 0;
            for (int node = 0; node < nodes; ++node)
            {
                if (template.TryGetSource(node, out _))
                {
                    RecordAuthoredStage(stage++, node, -1);
                }
                else if (template.TryGetChain(node, out DspChain chain))
                {
                    int effects = chain.Count;
                    for (int effect = 0; effect < effects; ++effect)
                    {
                        RecordAuthoredStage(stage++, node, effect);
                    }
                }
            }
        }

        protected override object ResolveTarget(int shape, int node, int effect)
        {
            if (shape < 0 || _graphs.Length <= shape)
            {
                return null;
            }

            DspGraph graph = _graphs[shape];
            if (effect < 0)
            {
                return graph.TryGetSource(node, out DspSource source) ? source : null;
            }

            return graph.TryGetChain(node, out DspChain chain) && effect < chain.Count ? chain[effect] : null;
        }

        // A wire can be driving the parameter on this shape. The knob under it is what a new play starts from.
        protected override bool TryReadShape(int shape, int node, int effect, string parameterKey, out float value)
        {
            if (0 <= shape && shape < _graphs.Length)
            {
                return TryReadKnob(_graphs[shape], node, effect, parameterKey, out value);
            }

            value = 0f;
            return false;
        }

        protected override bool TryReadTarget(int shape, int node, int effect, object target, string parameterKey, out float value)
        {
            if (0 <= shape && shape < _graphs.Length)
            {
                DspGraph graph = _graphs[shape];
                if (target is DspSource source && TryFindSource(graph, node, source, out int sourceNode))
                {
                    return TryReadKnob(graph, sourceNode, -1, parameterKey, out value);
                }

                if (target is DspEffect stage && TryFindEffect(graph, node, effect, stage, out int chainNode, out _, out int slot))
                {
                    return TryReadKnob(graph, chainNode, slot, parameterKey, out value);
                }
            }

            value = 0f;
            return false;
        }

        protected override bool TryWriteTarget(int shape, int node, int effect, object target, string parameterKey, float value)
        {
            if (0 <= shape && shape < _graphs.Length)
            {
                DspGraph graph = _graphs[shape];
                if (target is DspSource source && TryFindSource(graph, node, source, out _))
                {
                    return source.TrySetParameter(parameterKey, value);
                }

                if (target is DspEffect stage && TryFindEffect(graph, node, effect, stage, out _, out DspChain chain, out int slot))
                {
                    return chain.TrySetParameter(slot, parameterKey, value);
                }
            }

            return false;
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

        private int MaxChainEffectCount(int node)
        {
            int max = 0;
            foreach (DspGraph graph in _graphs)
            {
                if (graph.TryGetChain(node, out DspChain chain) && max < chain.Count)
                {
                    max = chain.Count;
                }
            }

            return max;
        }
    }
}
