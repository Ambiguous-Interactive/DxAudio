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
        /// <summary>The asset every graph in this slot was built from.</summary>
        public DspGraphAsset Asset { get; }

        /// <summary>How many channel block shapes this slot has prepared.</summary>
        internal int PreparedShapeCount => _graphs.Length;

        private DspGraph[] _graphs = Array.Empty<DspGraph>();

        public DspGraphSlot(DspGraphAsset asset)
        {
            Asset = asset;
        }

        /// <summary>Builds one graph for every block shape up to <paramref name="shapes" /> channels.</summary>
        public void Prepare(int sampleRate, int blockSize, int shapes)
        {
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

        /// <summary>Clears every block shape this asset prepared, so a reused voice starts silent at any width.</summary>
        public override void Reset()
        {
            foreach (DspGraph graph in _graphs)
            {
                graph.Reset();
            }
        }
    }
}
