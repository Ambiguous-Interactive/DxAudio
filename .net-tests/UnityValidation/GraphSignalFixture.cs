namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System;
    using UnityEngine;
    using UnityEngine.UIElements;
    using WallstopStudios.DxAudio.Editor;

    /// <summary>Feeds a known signal through the editor's audition graph without an audio device.</summary>
    internal static class GraphSignalFixture
    {
        private const int Rate = 48000;
        private const int Frames = MixMonitorPlayerMeter.SampleCount;

        public static void Capture(VisualElement root, Action<DspGraphAsset> show, Action save)
        {
            using MadeObjects made = new();
            DspGraphAsset graph = Build(made);
            string initial = Contents(graph);
            show(graph);
            DspGraphCanvas canvas = root.Q<DspGraphCanvas>();
            DspAuditionPanel panel = root.Q<DspAuditionPanel>();
            if (canvas == null || panel == null || canvas.Q("DxAudioGraphProblemBadge") == null)
            {
                throw new InvalidOperationException("The missing effect on Air has no finding.");
            }

            canvas.SelectNode(-1);
            canvas.FrameSelection();
            canvas.SelectNode(2);
            DspGraphSpectrumView spectrum = root.Q<DspGraphSpectrumView>();
            DspGraphMeterTap tap = new(Rate, new DspGraphSpectrumTap(Rate, Frames));
            if (spectrum == null || !panel.TryCreateAuditionGraph(graph, out DspGraph path, out int input, out int output, tap))
            {
                throw new InvalidOperationException("Crunch has no audition graph or spectrum.");
            }

            if (!path.TryPrepare(Rate, Frames, 2, input, output, out string error))
            {
                throw new InvalidOperationException(error);
            }

            spectrum.DisplaySpectrum(tap);
            float[] buffer = new float[Frames * 2];
            for (int block = 0; block < 8; ++block)
            {
                for (int frame = 0; frame < Frames; ++frame)
                {
                    double phase = 2d * Math.PI * (frame + block * Frames) / Frames;
                    buffer[2 * frame] = (float)(0.29d * Math.Sin(5d * phase) + 0.11d * Math.Cos(47d * phase));
                    buffer[2 * frame + 1] = (float)(0.21d * Math.Sin(7d * phase) + 0.08d * Math.Sin(89d * phase));
                }

                path.Process(buffer, 0, buffer.Length, 2, tap);
                spectrum.DisplaySpectrum(tap);
            }

            for (int node = 0; node < graph.NodeCount; ++node)
            {
                if (!(0f < tap.ReadNode(node).Left && 0f < tap.ReadNode(node).Right))
                {
                    throw new InvalidOperationException($"No signal on {graph.Nodes[node].Name}.");
                }
            }

            for (int edge = 0; edge < graph.EdgeCount; ++edge)
            {
                if (!(0f < tap.ReadEdge(edge).Left && 0f < tap.ReadEdge(edge).Right))
                {
                    throw new InvalidOperationException($"No signal on edge {edge}.");
                }
            }

            canvas.DisplayMeters(tap);
            save();
            if (!string.Equals(initial, Contents(graph), StringComparison.Ordinal))
            {
                throw new InvalidOperationException("Audition changed the graph, a chain or an effect.");
            }
        }

        private static string Contents(DspGraphAsset graph)
        {
            string snapshot = JsonUtility.ToJson(graph);
            foreach (DspGraphNode node in graph.Nodes)
            {
                if (node.Chain == null)
                {
                    continue;
                }

                snapshot += JsonUtility.ToJson(node.Chain);
                foreach (DspEffectAsset effect in node.Chain.Effects)
                {
                    if (effect != null)
                    {
                        snapshot += JsonUtility.ToJson(effect);
                    }
                }
            }

            return snapshot;
        }

        private static DspGraphAsset Build(MadeObjects made)
        {
            DspGraphNode Node(string name, int x, int y, params DspEffectAsset[] stages)
            {
                DspChainAsset chain = null;
                if (0 < stages.Length)
                {
                    chain = made.Track(DspChainAsset.Create(new(stages)));
                    chain.name = name;
                }

                return new DspGraphNode(name, chain).CopyAt(name, new Vector2(x, y), true);
            }

            DspGraphNode[] nodes =
            {
                Node("Input", 0, 158),
                Node(
                    "Body",
                    232,
                    0,
                    made.Track(DspFilterAsset.Create(new DspFilterOptions { Mode = DspFilterMode.HighPass, FrequencyHz = 120f })),
                    made.Track(DspCompressorAsset.Create(new DspCompressorOptions { ThresholdDecibels = -18f, Ratio = 3f }))
                ),
                Node(
                    "Crunch",
                    232,
                    158,
                    made.Track(DspDistortionAsset.Create(new DspDistortionOptions { Drive = 0.45f })),
                    made.Track(DspBitCrusherAsset.Create(new DspBitCrusherOptions { Bits = 10, RateReduction = 2 }))
                ),
                Node("Air", 232, 316, made.Track(DspPitchShifterAsset.Create(new DspPitchShifterOptions { Semitones = 12f })), null),
                Node(
                    "Glue",
                    464,
                    158,
                    made.Track(DspCompressorAsset.Create(new DspCompressorOptions { ThresholdDecibels = -12f, Ratio = 2f })),
                    made.Track(DspLimiterAsset.Create(new DspLimiterOptions { CeilingDecibels = -1f }))
                ),
                Node("Output", 696, 158),
            };
            DspGraphEdge[] edges =
            {
                new("Input", "Body"),
                new("Input", "Crunch"),
                new("Input", "Air"),
                new("Body", "Glue"),
                new("Crunch", "Glue"),
                new("Air", "Glue"),
                new("Glue", "Output"),
            };
            DspGraphAsset graph = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = nodes,
                        Edges = edges,
                        InputNode = "Input",
                        OutputNode = "Output",
                    }
                )
            );
            graph.name = "impact_layered";
            return graph;
        }
    }
}
