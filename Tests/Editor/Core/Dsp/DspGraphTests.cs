namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System;
    using NUnit.Framework;

    public sealed class DspGraphTests
    {
        private const int SampleRate = 48_000;

        /// <summary>A fan-out into two branches that fan back in to one output: nodes 0, 1, 2, then the output at 3.</summary>
        private static DspGraph FanIn(DspChain first, DspChain second)
        {
            DspGraph graph = new();
            int input = AddNode(graph, new DspChain());
            int left = AddNode(graph, first);
            int right = AddNode(graph, second);
            int output = AddNode(graph, new DspChain());
            Assert.That(graph.TryAddEdge(input, left), Is.True);
            Assert.That(graph.TryAddEdge(input, right), Is.True);
            Assert.That(graph.TryAddEdge(left, output), Is.True);
            Assert.That(graph.TryAddEdge(right, output), Is.True);
            return graph;
        }

        private static int AddNode(DspGraph graph, DspChain chain)
        {
            if (!graph.TryAddNode(chain, out int index))
            {
                throw new AssertionException("The graph fixture could not add a node.");
            }

            return index;
        }

        private static DspChain ChainOf(DspEffect effect)
        {
            DspChain chain = new();
            chain.Add(effect);
            return chain;
        }

        private static float[] Impulse(int frames, int channels, int frame, float value)
        {
            float[] block = new float[frames * channels];
            for (int channel = 0; channel < channels; ++channel)
            {
                block[(frame * channels) + channel] = value;
            }

            return block;
        }

        private static int NonZeroCount(float[] block)
        {
            int count = 0;
            foreach (float sample in block)
            {
                if (sample != 0f)
                {
                    ++count;
                }
            }

            return count;
        }

        [Test]
        public void AFanOutFeedsEveryBranch()
        {
            DspGraph graph = new();
            int input = AddNode(graph, new DspChain());
            int quiet = AddNode(graph, ChainOf(new DelayEffect(3) { Gain = 0.25f }));
            int loud = AddNode(graph, ChainOf(new DelayEffect(7) { Gain = 0.75f }));
            int output = AddNode(graph, new DspChain());
            Assert.That(graph.TryAddEdge(input, quiet), Is.True);
            Assert.That(graph.TryAddEdge(input, loud), Is.True);
            Assert.That(graph.TryAddEdge(quiet, output), Is.True);
            Assert.That(graph.TryAddEdge(loud, output), Is.True);
            graph.TryPrepare(SampleRate, 64, 1, input, output);

            float[] block = Impulse(64, 1, 0, 1f);
            graph.Process(block, 0, block.Length, 1);

            Assert.That(block[7], Is.EqualTo(1f).Within(1e-6f), "both branches arrive together and sum");
            Assert.That(NonZeroCount(block), Is.EqualTo(1), "neither branch arrives anywhere else");
        }

        [Test]
        public void ANodeFansOutAgainAfterAFanIn()
        {
            DspGraph graph = new();
            int input = AddNode(graph, new DspChain());
            int first = AddNode(graph, ChainOf(new DelayEffect(0) { Gain = 2f }));
            int second = AddNode(graph, ChainOf(new DelayEffect(0) { Gain = 3f }));
            int third = AddNode(graph, ChainOf(new DelayEffect(0) { Gain = 5f }));
            int output = AddNode(graph, new DspChain());
            Assert.That(graph.TryAddEdge(input, first), Is.True);
            Assert.That(graph.TryAddEdge(first, second), Is.True);
            Assert.That(graph.TryAddEdge(first, third), Is.True);
            Assert.That(graph.TryAddEdge(second, output), Is.True);
            Assert.That(graph.TryAddEdge(third, output), Is.True);
            graph.TryPrepare(SampleRate, 64, 1, input, output);

            float[] block = Impulse(64, 1, 0, 1f);
            graph.Process(block, 0, block.Length, 1);

            Assert.That(block[0], Is.EqualTo(16f).Within(1e-5f), "one branch feeds two, and both of those sum");
        }

        [Test]
        public void SoloKeepsAllPathsThroughTheSelectedNodeAndDropsShortcuts()
        {
            DspGraph graph = new();
            int output = AddNode(graph, new DspChain());
            int side = AddNode(graph, ChainOf(new DelayEffect(20)));
            int upstream = AddNode(graph, ChainOf(new DelayEffect(1) { Gain = 2f }));
            int solo = AddNode(graph, ChainOf(new DelayEffect(2) { Gain = 3f }));
            int input = AddNode(graph, new DspChain());
            int downstream = AddNode(graph, ChainOf(new DelayEffect(4) { Gain = 5f }));
            Assert.That(graph.TryAddEdge(input, upstream), Is.True);
            Assert.That(graph.TryAddEdge(input, solo), Is.True);
            Assert.That(graph.TryAddEdge(upstream, solo), Is.True);
            Assert.That(graph.TryAddEdge(solo, downstream), Is.True);
            Assert.That(graph.TryAddEdge(solo, output), Is.True);
            Assert.That(graph.TryAddEdge(downstream, output), Is.True);
            Assert.That(graph.TryAddEdge(upstream, downstream), Is.True, "the shortcut joins two nodes on the solo path");
            Assert.That(graph.TryAddEdge(input, side), Is.True);
            Assert.That(graph.TryAddEdge(side, output), Is.True);

            Assert.That(graph.TrySolo(input, output, solo, out int soloInput, out int soloOutput), Is.True);
            Assert.That(graph.TryPrepare(SampleRate, 64, 1, soloInput, soloOutput), Is.True);
            float[] block = Impulse(64, 1, 0, 1f);
            graph.Process(block, 0, block.Length, 1);

            Assert.That(graph.LatencySamples, Is.EqualTo(7));
            Assert.That(block[7], Is.EqualTo(54f), "both inputs reach Solo and both outputs leave it");
            Assert.That(NonZeroCount(block), Is.EqualTo(1));
            Assert.That(graph.NodeCount, Is.EqualTo(5));
            Assert.That(graph.EdgeCount, Is.EqualTo(6));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ModuleMetersFollowTheExternalPortsAfterSolo(bool solo)
        {
            DspModuleDefinition module = new(
                "Return",
                new[]
                {
                    DspModuleNodeDefinition.ForChain("end", () => ChainOf(new DelayEffect(3) { Gain = 0.5f })),
                    DspModuleNodeDefinition.ForChain("start", () => ChainOf(new DelayEffect(2) { Gain = 0.25f })),
                },
                new[] { DspModuleEdgeDefinition.ForAudio("start", "end") },
                "start",
                "end"
            );
            DspModuleDefinition root = new(
                "Mix",
                new[]
                {
                    DspModuleNodeDefinition.ForJunction("in"),
                    DspModuleNodeDefinition.ForModule("rack", module),
                    DspModuleNodeDefinition.ForChain("dry", () => ChainOf(new DelayEffect(0) { Gain = 0.25f })),
                    DspModuleNodeDefinition.ForJunction("out"),
                },
                new[]
                {
                    DspModuleEdgeDefinition.ForAudio("rack", "out"),
                    DspModuleEdgeDefinition.ForAudio("in", "rack"),
                    DspModuleEdgeDefinition.ForAudio("in", "dry"),
                    DspModuleEdgeDefinition.ForAudio("dry", "out"),
                },
                "in",
                "out"
            );
            Assert.That(DspModuleFlattener.TryFlatten(root, out DspGraph graph, out DspModuleFlattenResult result), Is.True);
            DspGraphSpectrumTap spectrum = new(SampleRate, 8);
            DspGraphMeterTap meters = new(SampleRate, spectrum) { Layout = graph.Layout };
            int start = result.InputNode;
            int end = result.OutputNode;
            if (solo)
            {
                Assert.That(result.TryResolvePath("dry", out int dry), Is.True);
                Assert.That(graph.TrySolo(start, end, dry, out start, out end, meters), Is.True);
            }
            Assert.That(graph.TryPrepare(SampleRate, 4, 1, start, end), Is.True);
            float[] first = Impulse(4, 1, 0, 0.5f);
            float[] second = new float[4];
            float[] input = new float[16];
            float[] output = new float[16];
            spectrum.Select(1);
            graph.Process(first, 0, first.Length, 1, meters);
            Assert.That(meters.ReadEdge(1).Active, Is.EqualTo(!solo));
            Assert.That(meters.ReadEdge(1).Left, Is.EqualTo(solo ? 0f : 0.5f));
            Assert.That(meters.ReadEdge(3).Left, Is.EqualTo(solo ? 0.125f : 0f));
            Assert.That(meters.ReadNode(2).Left, Is.EqualTo(0.125f));
            graph.Process(second, 0, second.Length, 1, meters);
            Assert.That(meters.ReadNode(1).Active, Is.EqualTo(!solo));
            Assert.That(meters.ReadNode(1).Left, Is.EqualTo(solo ? 0f : 0.0625f));
            Assert.That(meters.ReadNode(3).Left, Is.EqualTo(solo ? 0f : 0.1875f));
            Assert.That(meters.ReadEdge(0).Left, Is.EqualTo(solo ? 0f : 0.0625f));
            Assert.That(meters.ReadEdge(3).Left, Is.EqualTo(solo ? 0f : 0.125f));
            Assert.That(spectrum.TryRead(input, output), Is.EqualTo(!solo));
            if (solo)
            {
                Assert.That(first[0], Is.EqualTo(0.125f));
                Assert.That(second, Is.All.Zero);
            }
            else
            {
                Assert.That(second[1], Is.EqualTo(0.1875f));
                Assert.That(input, Is.EqualTo(Impulse(8, 2, 0, 0.5f)));
                Assert.That(output, Is.EqualTo(Impulse(8, 2, 5, 0.0625f)));
                Assert.That(graph.TryGetAuthoredLatency(1, out int moduleDelay), Is.True);
                Assert.That(moduleDelay, Is.EqualTo(5));
                Assert.That(graph.TryGetAuthoredLatency(2, out int dryDelay), Is.True);
                Assert.That(dryDelay, Is.Zero);
                Assert.That(graph.TryGetAuthoredLatency(3, out int total), Is.True);
                Assert.That(total, Is.EqualTo(graph.LatencySamples));
                Assert.That(graph.TryGetAuthoredLatency(4, out _), Is.False);
            }
        }

        [Test]
        public void ASourceModuleHasNoSpectrumInputAfterChangingSelection()
        {
            ImpulseSource source = new(0, 0.75f);
            DspModuleDefinition voice = new(
                "Voice",
                new[] { DspModuleNodeDefinition.ForSource("strike", () => source), DspModuleNodeDefinition.ForChain("shape", () => ChainOf(new DelayEffect(0) { Gain = 0.5f })) },
                new[] { DspModuleEdgeDefinition.ForAudio("strike", "shape") },
                string.Empty,
                "shape"
            );
            DspModuleDefinition root = new(
                "Root",
                new[] { DspModuleNodeDefinition.ForModule("voice", voice), DspModuleNodeDefinition.ForJunction("mix") },
                new[] { DspModuleEdgeDefinition.ForAudio("voice", "mix") },
                string.Empty,
                "mix"
            );
            Assert.That(DspModuleFlattener.TryFlatten(root, out DspGraph graph, out DspModuleFlattenResult result), Is.True);
            Assert.That(graph.TryPrepare(SampleRate, 4, 2, result.InputNode, result.OutputNode), Is.True);
            DspGraphSpectrumTap spectrum = new(SampleRate, 4);
            DspGraphMeterTap meters = new(SampleRate, spectrum) { Layout = graph.Layout };
            float[] block = new float[8];
            float[] input = new float[8];
            float[] output = new float[8];
            for (int selected = 1; 0 <= selected; --selected)
            {
                spectrum.Select(selected);
                source.Trigger();
                graph.Process(block, 0, block.Length, 2, meters);
                Assert.That(spectrum.TryRead(input, output), Is.True);
                Assert.That(input, Is.EqualTo(Impulse(4, 2, 0, selected == 1 ? 0.375f : 0f)));
                Assert.That(output, Is.EqualTo(Impulse(4, 2, 0, 0.375f)));
                Assert.That(block, Is.EqualTo(output));
            }
        }

        [Test]
        public void GraphMetersShowStereoNodeOutputAndTheSignalAnAlignedEdgeCarries()
        {
            DspGraph graph = FanIn(ChainOf(new DelayEffect(0) { Gain = 2f }), ChainOf(new DelayEffect(5) { Gain = 0.5f }));
            DspGraphMeterTap meters = new(8);
            Assert.That(graph.TryPrepare(8, 4, 2, 0, 3), Is.True);
            graph.Process(new[] { -0.75f, 0.25f, 0f, 0f, 0f, 0f, 0f, 0f }, 0, 8, 2, meters);
            Assert.That(meters.ReadNode(1).Left, Is.EqualTo(1.5f));
            Assert.That(meters.ReadNode(1).Right, Is.EqualTo(0.5f));
            Assert.That(meters.ReadNode(1).Clipped, Is.True);
            Assert.That(meters.ReadEdge(2).Left, Is.Zero, "the short branch has yet to arrive");

            float[] silence = new float[8];
            graph.Process(silence, 0, silence.Length, 2, meters);
            Assert.That(meters.ReadEdge(2).Left, Is.EqualTo(1.5f));
            Assert.That(meters.ReadEdge(2).Right, Is.EqualTo(0.5f));
            Assert.That(meters.ReadEdge(3).Left, Is.EqualTo(0.375f));
            Assert.That(meters.ReadNode(3).Left, Is.EqualTo(1.875f));
            Assert.That(silence[2], Is.EqualTo(-1.875f), "metering preserves the audible sum");
            Assert.That(meters.ReadNode(1).Left, Is.Zero);
            Assert.That(meters.ReadNode(1).HeldLeft, Is.EqualTo(1.5f));

            Array.Clear(silence, 0, silence.Length);
            for (int block = 0; block < 3; ++block)
            {
                graph.Process(silence, 0, silence.Length, 2, meters);
            }
            Assert.That(meters.ReadNode(1).HeldLeft, Is.Zero, "the peak expires after two seconds of audio");
            Assert.That(meters.ReadNode(1).Clipped, Is.False);
        }

        [Test]
        public void SpectrumPairsTheSelectedNodesInputAndOutputAcrossBlocks()
        {
            DspGraph graph = FanIn(ChainOf(new DelayEffect(0) { Gain = 2f }), ChainOf(new DelayEffect(0) { Gain = 0.5f }));
            DspGraphSpectrumTap spectrum = new(SampleRate, 4);
            DspGraphMeterTap meters = new(SampleRate, spectrum);
            Assert.That(graph.TryPrepare(SampleRate, 4, 2, 0, 3), Is.True);
            float[] first = { 0.125f, -0.25f, 0.25f, 0.125f };
            float[] second = { 0.25f, 0.125f, 0.125f, -0.25f };
            float[] input = new float[8];
            float[] output = new float[8];

            spectrum.Select(1);
            graph.Process(first, 0, first.Length, 2, meters);
            Assert.That(spectrum.TryRead(input, output), Is.False);
            graph.Process(second, 0, second.Length, 2, meters);
            Assert.That(spectrum.TryRead(input, output), Is.True);
            Assert.That(input, Is.EqualTo(new[] { 0.125f, -0.25f, 0.25f, 0.125f, 0.25f, 0.125f, 0.125f, -0.25f }));
            Assert.That(output, Is.EqualTo(new[] { 0.25f, -0.5f, 0.5f, 0.25f, 0.5f, 0.25f, 0.25f, -0.5f }));
            Assert.That(first, Is.EqualTo(new[] { 0.3125f, -0.625f, 0.625f, 0.3125f }), "the audible sum is unchanged");
        }

        [Test]
        public void SpectrumDiscardsACompletedWindowWhenSelectionChanges()
        {
            DspGraph graph = FanIn(new DspChain(), ChainOf(new DelayEffect(0) { Gain = 0.25f }));
            DspGraphSpectrumTap spectrum = new(SampleRate, 2);
            DspGraphMeterTap meters = new(SampleRate, spectrum);
            Assert.That(graph.TrySolo(0, 3, 2, out int start, out int end, meters), Is.True);
            Assert.That(graph.TryPrepare(SampleRate, 2, 1, start, end), Is.True);
            float[] input = new float[4];
            float[] output = new float[4];

            spectrum.Select(2);
            graph.Process(new[] { 0.5f, 0.25f }, 0, 2, 1, meters);
            spectrum.Select(1);
            Assert.That(spectrum.TryRead(input, output), Is.False, "discard the old selection");
            graph.Process(new[] { 0.5f, 0.25f }, 0, 2, 1, meters);
            Assert.That(spectrum.TryRead(input, output), Is.False, "the pruned node has no audition signal");

            spectrum.Select(2);
            graph.Process(new[] { 0.5f, 0.25f }, 0, 2, 1, meters);
            Assert.That(spectrum.TryRead(input, output), Is.True);
            Assert.That(input, Is.EqualTo(new[] { 0.5f, 0.5f, 0.25f, 0.25f }));
            Assert.That(output, Is.EqualTo(new[] { 0.125f, 0.125f, 0.0625f, 0.0625f }));

            graph.Process(new[] { 0.5f, 0.25f }, 0, 2, 1, meters);
            spectrum.Select(1);
            spectrum.Select(2);
            Assert.That(spectrum.TryRead(input, output), Is.False, "reselecting a node discards its old window");
        }

        [Test]
        public void SoloMetersRetainAuthoredIndicesAfterCompaction()
        {
            DspGraph graph = FanIn(new DspChain(), ChainOf(new DelayEffect(0) { Gain = 0.25f }));
            DspGraphMeterTap meters = new(SampleRate);
            Assert.That(graph.TrySolo(0, 3, 2, out int input, out int output, meters), Is.True);
            Assert.That(graph.TryPrepare(SampleRate, 4, 1, input, output), Is.True);

            graph.Process(new[] { 0f, 0.5f, 0f, 0f }, 0, 4, 1, meters);
            Assert.That(meters.ReadNode(1).Active, Is.False);
            Assert.That(meters.ReadNode(2).Active, Is.True);
            Assert.That(meters.ReadNode(2).Right, Is.EqualTo(0.125f), "mono feeds both display channels");
            Assert.That(meters.ReadEdge(0).Active, Is.False);
            Assert.That(meters.ReadEdge(1).Left, Is.EqualTo(0.5f));
            Assert.That(meters.ReadEdge(2).Active, Is.False);
            Assert.That(meters.ReadEdge(3).Left, Is.EqualTo(0.125f));
        }

        [Test]
        public void SoloRefusesAnAuthoredGraphWithANodeOffThePath()
        {
            DspGraph graph = FanIn(new DspChain(), new DspChain());
            AddNode(graph, new DspChain());

            Assert.That(graph.TrySolo(0, 3, 1, out _, out _), Is.False);
            Assert.That(graph.NodeCount, Is.EqualTo(5));
            Assert.That(graph.EdgeCount, Is.EqualTo(4));
        }

        [TestCase(3, 7, 7, TestName = "The later branch sets the delay")]
        [TestCase(300, 100, 300, TestName = "The order nodes were added in does not set the delay")]
        public void TheLongestBranchSetsTheReportedLatency(int firstDelay, int secondDelay, int expected)
        {
            DspGraph graph = FanIn(ChainOf(new DelayEffect(firstDelay)), ChainOf(new DelayEffect(secondDelay)));
            graph.TryPrepare(SampleRate, 64, 1, 0, 3);

            Assert.That(graph.LatencySamples, Is.EqualTo(expected));
        }

        [Test]
        public void AShortBranchWaitsForTheLongOne()
        {
            DspGraph graph = FanIn(ChainOf(new DelayEffect(100)), ChainOf(new DelayEffect(300)));
            graph.TryPrepare(SampleRate, 512, 1, 0, 3);

            float[] block = Impulse(512, 1, 0, 0.5f);
            graph.Process(block, 0, block.Length, 1);

            Assert.That(block[300], Is.EqualTo(1f).Within(1e-5f), "the shorter branch is delayed to the longer one");
            Assert.That(NonZeroCount(block), Is.EqualTo(1), "no branch arrives early");
        }

        [Test]
        public void AShifterBranchAndALimiterBranchStayAligned()
        {
            DspPitchShifter shifter = new() { Semitones = 0f };
            DspLimiter limiter = new();
            DspGraph graph = FanIn(ChainOf(shifter), ChainOf(limiter));
            graph.TryPrepare(SampleRate, 2_048, 1, 0, 3);
            int shifterLatency = shifter.LatencySamples;

            float[] block = Impulse(2_048, 1, 0, 0.25f);
            graph.Process(block, 0, block.Length, 1);

            Assert.That(graph.LatencySamples, Is.EqualTo(shifterLatency));
            Assert.That(graph.PreparedBytes, Is.EqualTo(44_804), "four node buffers plus the 961-frame line the limiter branch waits on, in mono");
            Assert.That(limiter.LatencySamples, Is.LessThan(shifterLatency), "the branches report different delays");
            Assert.That(block[shifterLatency], Is.EqualTo(0.5f).Within(1e-5f), "both arrive at the same frame, so they sum without a comb");
            Assert.That(NonZeroCount(block), Is.EqualTo(1));
        }

        [Test]
        public void ACycleIsRefusedAtTheEdgeThatClosesIt()
        {
            DspGraph graph = new();
            int first = AddNode(graph, new DspChain());
            int second = AddNode(graph, new DspChain());
            int third = AddNode(graph, new DspChain());

            Assert.That(graph.TryAddEdge(first, second), Is.True);
            Assert.That(graph.TryAddEdge(second, third), Is.True);
            Assert.That(graph.TryAddEdge(third, first), Is.False, "the edge would close a cycle");
            Assert.That(graph.TryAddEdge(second, first), Is.False, "a shorter cycle is refused the same way");
            Assert.That(graph.TryAddEdge(first, first), Is.False, "a node joined to itself is a cycle");
            Assert.That(graph.TryAddEdge(first, second), Is.False, "the one-directional pair is held once");
            Assert.That(graph.TryAddEdge(first, third), Is.True, "a forward edge across two nodes is not a cycle");
            Assert.That(graph.EdgeCount, Is.EqualTo(3));
        }

        [Test]
        public void ANodeOffThePathIsRefused()
        {
            DspGraph stranded = new();
            int input = AddNode(stranded, new DspChain());
            int middle = AddNode(stranded, new DspChain());
            int output = AddNode(stranded, new DspChain());
            _ = stranded.TryAddNode(new DspChain(), out _);
            _ = stranded.TryAddEdge(input, middle);
            _ = stranded.TryAddEdge(middle, output);

            Assert.That(stranded.TryPrepare(SampleRate, 128, 1, input, output), Is.False, "a fourth node reaches nothing");

            _ = stranded.TryAddEdge(middle, 3);
            Assert.That(stranded.TryPrepare(SampleRate, 128, 1, input, 3), Is.False, "the middle node now reaches the output, and the old one is stranded");
        }

        [TestCase(-1, 1, TestName = "A node index below the graph is refused")]
        [TestCase(0, 4, TestName = "A node index past the graph is refused")]
        public void ANamedNodeHasToExist(int input, int output)
        {
            DspGraph graph = FanIn(ChainOf(new DelayEffect(0)), ChainOf(new DelayEffect(0)));

            Assert.That(graph.TryPrepare(SampleRate, 128, 2, input, output), Is.False);
            Assert.That(graph.IsPrepared, Is.False);
        }

        [Test]
        public void AnOversizedGraphIsRefusedBeforeItAllocates()
        {
            DspGraph graph = FanIn(ChainOf(new LatencyClaimEffect(400_000)), ChainOf(new DelayEffect(0)));

            Assert.That(graph.TryPrepare(SampleRate, 256, 2, 0, 3), Is.False);
            Assert.That(graph.IsPrepared, Is.False);
            Assert.That(graph.PreparedBytes, Is.Zero);

            float[] block = Impulse(512, 2, 0, 1f);
            float[] before = (float[])block.Clone();
            graph.Process(block, 0, block.Length, 2);
            Assert.That(block, Is.EqualTo(before), "a refused graph passes the block through");
        }

        [TestCase(0, 256, 2, TestName = "A zero sample rate is refused")]
        [TestCase(48_000, 0, 2, TestName = "A zero block size is refused")]
        [TestCase(48_000, 256, 0, TestName = "A zero channel count is refused")]
        public void PrepareRefusesAnImpossibleLayout(int sampleRate, int maxBlockSize, int channels)
        {
            DspGraph graph = FanIn(ChainOf(new DelayEffect(0)), ChainOf(new DelayEffect(0)));

            Assert.That(graph.TryPrepare(sampleRate, maxBlockSize, channels, 0, 3), Is.False);
        }

        [Test]
        public void AnUnpreparedGraphPassesTheBlockThrough()
        {
            DspGraph graph = new();
            int input = AddNode(graph, ChainOf(new DelayEffect(0) { Gain = 0f }));

            float[] block = Impulse(256, 1, 0, 1f);
            float[] before = (float[])block.Clone();
            graph.Process(block, 0, block.Length, 1);

            Assert.That(block, Is.EqualTo(before));
        }

        [Test]
        public void ABlockOfAnotherShapePassesThrough()
        {
            DspGraph graph = FanIn(ChainOf(new DelayEffect(0) { Gain = 0f }), ChainOf(new DelayEffect(0) { Gain = 0f }));
            graph.TryPrepare(SampleRate, 256, 2, 0, 3);

            float[] block = Impulse(256, 1, 0, 1f);
            float[] before = (float[])block.Clone();
            graph.Process(block, 0, block.Length, 1);

            Assert.That(block, Is.EqualTo(before), "a mono block is not the prepared stereo shape");
        }

        [Test]
        public void ABlockLargerThanThePreparedShapePassesThrough()
        {
            DspGraph graph = FanIn(ChainOf(new DelayEffect(0) { Gain = 0f }), ChainOf(new DelayEffect(0) { Gain = 0f }));
            graph.TryPrepare(SampleRate, 64, 2, 0, 3);

            float[] block = Impulse(128, 2, 0, 1f);
            float[] before = (float[])block.Clone();
            graph.Process(block, 0, block.Length, 2);

            Assert.That(block, Is.EqualTo(before), "a block wider than the prepared one is not the shape the graph holds");
        }

        [Test]
        public void AnEdgeDelayLongerThanTheBlockStillArrivesOnTime()
        {
            const int offset = 8;
            DspGraph graph = FanIn(ChainOf(new DelayEffect(300)), ChainOf(new DelayEffect(10)));
            graph.TryPrepare(SampleRate, 64, 1, 0, 3);

            float[] gathered = new float[64 * 8];
            float[] block = new float[64 + offset];
            for (int pass = 0; pass < 8; ++pass)
            {
                Array.Clear(block, 0, block.Length);
                if (pass == 0)
                {
                    block[offset] = 0.5f;
                }

                graph.Process(block, offset, 64, 1);
                Array.Copy(block, offset, gathered, pass * 64, 64);
            }

            Assert.That(gathered[300], Is.EqualTo(1f).Within(1e-5f), "a 290-frame edge delay spans four blocks");
            Assert.That(NonZeroCount(gathered), Is.EqualTo(1), "the short branch waits across every block");
        }

        [Test]
        public void ResetClearsEveryBranchAndLine()
        {
            DspGraph graph = FanIn(ChainOf(new DelayEffect(100)), ChainOf(new DelayEffect(300)));
            graph.TryPrepare(SampleRate, 512, 1, 0, 3);
            float[] block = Impulse(200, 1, 0, 1f);
            graph.Process(block, 0, block.Length, 1);
            graph.Reset();

            float[] silence = new float[512];
            graph.Process(silence, 0, silence.Length, 1);
            graph.Process(silence, 0, silence.Length, 1);

            Assert.That(NonZeroCount(silence), Is.Zero, "the impulse was still in a delay line when the reset ran");
        }

        [Test]
        public void TheSameChainIsNotTwoNodes()
        {
            DspGraph graph = new();
            DspChain shared = ChainOf(new DelayEffect(10));
            Assert.That(graph.TryAddNode(shared, out int first), Is.True);

            Assert.That(graph.TryAddNode(shared, out int second), Is.False, "a stateful chain belongs to one node");
            Assert.That(second, Is.EqualTo(-1));
            Assert.That(graph.NodeCount, Is.EqualTo(1));
            Assert.That(first, Is.Zero);
        }

        [Test]
        public void AnOversizedLayoutIsRefusedBeforeAChainPrepares()
        {
            DspLimiter limiter = new();
            DspGraph graph = FanIn(ChainOf(limiter), ChainOf(new DelayEffect(0)));

            Assert.That(graph.TryPrepare(SampleRate, 64, 20_000, 0, 3), Is.False);
            Assert.That(limiter.LatencySamples, Is.Zero, "the graph refused the layout before a stage spent its memory");
        }

        [Test]
        public void AnOverflowingLayoutIsRefusedAndTheGraphCanPrepareAgain()
        {
            DspGraph graph = new();
            DspChain chain = ChainOf(new DelayEffect(0) { Gain = 0f });
            int node = AddNode(graph, chain);
            float[] block = { 1f };
            Assert.That(graph.TryPrepare(SampleRate, 1, 1, node, node), Is.True);

            Assert.That(graph.TryPrepare(SampleRate, int.MaxValue, int.MaxValue, node, node), Is.False);
            Assert.That(graph.IsPrepared, Is.False);
            Assert.That(graph.PreparedBytes, Is.Zero);
            graph.Process(block, 0, block.Length, 1);
            Assert.That(block[0], Is.EqualTo(1f));

            Assert.That(graph.TryPrepare(SampleRate, 1, 1, node, node), Is.True);
            graph.Process(block, 0, block.Length, 1);
            Assert.That(block[0], Is.Zero);
        }

        [TestCase(0, true, TestName = "Graph buffers exactly at the budget are accepted")]
        [TestCase(1, false, TestName = "Graph buffers one stereo frame over the budget are refused")]
        public void NodesAndDelayedEdgesShareThePreparationBudget(int extraFrames, bool accepted)
        {
            const int frames = 16;
            const int channels = 2;
            const int budgetFrames = DspGraph.MaximumPreparedBytes / (channels * sizeof(float));
            // Four node buffers and one delayed edge also hold one block each.
            int delay = budgetFrames - (5 * frames) + extraFrames;
            DspGraph graph = FanIn(ChainOf(new LatencyClaimEffect(delay)), new DspChain());

            Assert.That(graph.TryPrepare(SampleRate, frames, channels, 0, 3), Is.EqualTo(accepted));
            Assert.That(graph.IsPrepared, Is.EqualTo(accepted));
            Assert.That(graph.PreparedBytes, Is.EqualTo(accepted ? DspGraph.MaximumPreparedBytes : 0));
        }

        [Test]
        public void PreparationReservesOneBufferPerNodeAndOneLinePerDelayedEdge()
        {
            DspGraph graph = FanIn(ChainOf(new DelayEffect(100)), ChainOf(new DelayEffect(300)));
            graph.TryPrepare(SampleRate, 256, 2, 0, 3);

            // Four node buffers of 256 stereo frames, plus the 200-frame edge line the short branch needs.
            int expected = ((4 * 256 * 2) + ((200 + 256) * 2)) * sizeof(float);
            Assert.That(graph.PreparedBytes, Is.EqualTo(expected));
            Assert.That(graph.PreparedBytes, Is.LessThan(DspGraph.MaximumPreparedBytes));
        }

        [Test]
        public void AddingANodeAfterPrepareDropsThePreparedGraph()
        {
            DspGraph graph = FanIn(ChainOf(new DelayEffect(0) { Gain = 0f }), ChainOf(new DelayEffect(0) { Gain = 0f }));
            graph.TryPrepare(SampleRate, 256, 1, 0, 3);

            _ = graph.TryAddNode(new DspChain(), out _);

            Assert.That(graph.IsPrepared, Is.False);
            Assert.That(graph.LatencySamples, Is.Zero);
        }

        [Test]
        public void EachNodeReportsTheDelayItWaitsFor()
        {
            DspGraph graph = FanIn(ChainOf(new DelayEffect(100)), ChainOf(new DelayEffect(300)));
            graph.TryPrepare(SampleRate, 64, 1, 0, 3);

            Assert.That(graph.TryGetNodeLatency(0, out int input), Is.True);
            Assert.That(graph.TryGetNodeLatency(1, out int first), Is.True);
            Assert.That(graph.TryGetNodeLatency(2, out int second), Is.True);
            Assert.That(graph.TryGetNodeLatency(3, out int output), Is.True);
            Assert.That(input, Is.Zero, "the input arrives with the block");
            Assert.That(first, Is.EqualTo(100));
            Assert.That(second, Is.EqualTo(300));
            Assert.That(output, Is.EqualTo(graph.LatencySamples), "the output node holds the longest path");
        }

        [Test]
        public void ANodeLatencyIsRefusedBeforePrepareAndOutsideTheGraph()
        {
            DspGraph graph = FanIn(ChainOf(new DelayEffect(100)), ChainOf(new DelayEffect(300)));
            Assert.That(graph.TryGetNodeLatency(0, out int refused), Is.False, "an unprepared graph has no arrival");
            Assert.That(refused, Is.Zero);

            graph.TryPrepare(SampleRate, 64, 1, 0, 3);

            Assert.That(graph.TryGetNodeLatency(-1, out int before), Is.False);
            Assert.That(graph.TryGetNodeLatency(graph.NodeCount, out int after), Is.False);
            Assert.That(before, Is.Zero);
            Assert.That(after, Is.Zero);
        }

        [Test]
        public void TheNodeCountIsBounded()
        {
            DspGraph graph = new();
            for (int node = 0; node < DspGraph.MaximumNodes; ++node)
            {
                Assert.That(graph.TryAddNode(new DspChain(), out _), Is.True);
            }

            Assert.That(graph.TryAddNode(new DspChain(), out int extra), Is.False);
            Assert.That(extra, Is.EqualTo(-1));
            Assert.That(graph.NodeCount, Is.EqualTo(DspGraph.MaximumNodes));
            Assert.That(graph.TryAddNode(null, out _), Is.False, "a null chain is not a node");
        }

        [Test]
        public void ASourceOnlyGraphPreparesWithoutAnInputNodeAndRendersThroughEffects()
        {
            DspGraph graph = new();
            DspPolyBlepOscillator osc = new() { Waveform = DspWaveform.Saw, FrequencyHz = 440f };
            Assert.That(graph.TryAddSource(osc, out int sourceNode), Is.True);
            int outputNode = AddNode(graph, ChainOf(new DelayEffect(0) { Gain = 0.5f }));
            Assert.That(graph.TryAddEdge(sourceNode, outputNode), Is.True);

            Assert.That(graph.TryPrepare(SampleRate, 256, 1, outputNode, out string error), Is.True, error);
            Assert.That(error, Is.Empty);
            Assert.That(graph.LatencySamples, Is.EqualTo(osc.LatencySamples));

            float[] block = new float[256];
            int blockLength = block.Length;
            for (int index = 0; index < blockLength; ++index)
            {
                block[index] = 9f;
            }

            graph.Process(block, 0, block.Length, 1);
            AudioLevelSummary level = AudioMeasure.MeasureLevel(block, 1);
            Assert.That(level.HasNonFinite, Is.False);
            Assert.That(level.Peak, Is.LessThan(0.75f), "downstream 0.5 gain attenuates oscillator output and replaces caller buffer");
            Assert.That(level.Rms, Is.GreaterThan(0.05f));
        }

        [Test]
        public void MultipleSourceRootsAlignLatencyAndResetDeterministically()
        {
            DspGraph graph = new();
            ImpulseSource early = new(latencySamples: 0, amplitude: 0.25f);
            ImpulseSource late = new(latencySamples: 5, amplitude: 0.75f);
            Assert.That(graph.TryAddSource(early, out int first), Is.True);
            Assert.That(graph.TryAddSource(late, out int second), Is.True);
            int output = AddNode(graph, new DspChain());
            Assert.That(graph.TryAddEdge(first, output), Is.True);
            Assert.That(graph.TryAddEdge(second, output), Is.True);

            Assert.That(graph.TryPrepare(SampleRate, 64, 1, -1, output, out string error), Is.True, error);
            Assert.That(graph.LatencySamples, Is.EqualTo(5));

            early.Trigger(0);
            late.Trigger(0);
            float[] block = new float[64];
            graph.Process(block, 0, block.Length, 1);

            Assert.That(block[5], Is.EqualTo(1f).Within(1e-6f), "early source is delayed by 5 frames to align with late source");
            Assert.That(NonZeroCount(block), Is.EqualTo(1));

            graph.Reset();
            early.Trigger(0);
            late.Trigger(0);
            float[] replay = new float[64];
            graph.Process(replay, 0, replay.Length, 1);
            Assert.That(replay, Is.EqualTo(block));
        }

        [Test]
        public void SourceGraphRefusesUnreachableNodesEdgesIntoSourcesAndMissingRootsWithNamedErrors()
        {
            DspGraph graph = new();
            DspNoise noise = new();
            Assert.That(graph.TryAddSource(null, out _), Is.False, "null source is refused");
            Assert.That(graph.TryAddSource(noise, out int sourceNode), Is.True);
            Assert.That(graph.TryAddSource(noise, out _), Is.False, "duplicate source instance is refused");
            int output = AddNode(graph, new DspChain());
            int stranded = AddNode(graph, new DspChain());
            Assert.That(graph.TryAddEdge(output, sourceNode), Is.False, "edges cannot target a source node");
            Assert.That(graph.TryAddEdge(sourceNode, output), Is.True);

            Assert.That(graph.TryPrepare(SampleRate, 64, 1, -1, output, out string unreachableError), Is.False);
            Assert.That(unreachableError, Does.Contain(stranded.ToString()), "refusal names the unreachable node");

            Assert.That(graph.TryPrepare(SampleRate, 64, 1, sourceNode, output, out string sourceAsInputError), Is.False);
            Assert.That(sourceAsInputError, Does.Contain(sourceNode.ToString()), "source node cannot also serve as external input");

            DspGraph noRoots = new();
            int onlyChain = AddNode(noRoots, new DspChain());
            Assert.That(noRoots.TryPrepare(SampleRate, 64, 1, -1, onlyChain, out string noRootError), Is.False);
            Assert.That(noRootError, Is.Not.Empty);
        }

        [Test]
        public void MixedInputAndSourceRootsSumIntoOneOutput()
        {
            DspGraph graph = new();
            int input = AddNode(graph, new DspChain());
            ImpulseSource source = new(latencySamples: 0, amplitude: 0.4f);
            Assert.That(graph.TryAddSource(source, out int sourceNode), Is.True);
            int output = AddNode(graph, new DspChain());
            Assert.That(graph.TryAddEdge(input, output), Is.True);
            Assert.That(graph.TryAddEdge(sourceNode, output), Is.True);
            Assert.That(graph.TryPrepare(SampleRate, 64, 1, input, output, out string error), Is.True, error);

            source.Trigger(0);
            float[] block = Impulse(64, 1, 0, 0.6f);
            graph.Process(block, 0, block.Length, 1);

            Assert.That(block[0], Is.EqualTo(1f).Within(1e-6f));
            Assert.That(NonZeroCount(block), Is.EqualTo(1));
        }

        [Test]
        public void AnIncomingEdgeIntoTheExternalInputNodeIsRefusedInPrepareAndSolo()
        {
            DspGraph graph = new();
            DspPolyBlepOscillator source = new() { Waveform = DspWaveform.Saw, FrequencyHz = 440f };
            Assert.That(graph.TryAddSource(source, out int sourceNode), Is.True);
            int input = AddNode(graph, new DspChain());
            int output = AddNode(graph, new DspChain());
            Assert.That(graph.TryAddEdge(sourceNode, input), Is.True);
            Assert.That(graph.TryAddEdge(input, output), Is.True);

            Assert.That(graph.TryPrepare(SampleRate, 64, 1, input, output, out string error), Is.False);
            Assert.That(error, Does.Contain(input.ToString()), "refusal must name the input node with incoming edges");
            Assert.That(graph.TrySolo(input, output, output, out _, out _), Is.False);
        }

        [Test]
        public void TrySoloSupportsSourceOnlyAndMixedGraphs()
        {
            // Source-only graph: two parallel sources into one output; soloing one keeps only that source.
            DspGraph sourceOnly = new();
            ImpulseSource firstSource = new(latencySamples: 0, amplitude: 0.3f);
            ImpulseSource secondSource = new(latencySamples: 0, amplitude: 0.7f);
            Assert.That(sourceOnly.TryAddSource(firstSource, out int first), Is.True);
            Assert.That(sourceOnly.TryAddSource(secondSource, out int second), Is.True);
            int output = AddNode(sourceOnly, new DspChain());
            Assert.That(sourceOnly.TryAddEdge(first, output), Is.True);
            Assert.That(sourceOnly.TryAddEdge(second, output), Is.True);

            Assert.That(sourceOnly.TrySolo(-1, output, first, out int soloInput, out int soloOutput), Is.True);
            Assert.That(soloInput, Is.EqualTo(-1));
            Assert.That(sourceOnly.TryPrepare(SampleRate, 64, 1, soloInput, soloOutput, out string error), Is.True, error);

            firstSource.Trigger(0);
            secondSource.Trigger(0);
            float[] block = new float[64];
            sourceOnly.Process(block, 0, block.Length, 1);
            Assert.That(block[0], Is.EqualTo(0.3f).Within(1e-6f), "only the soloed source reaches output");

            // Mixed graph: external input + source into output; soloing the source drops the external input.
            DspGraph mixed = new();
            int extInput = AddNode(mixed, new DspChain());
            ImpulseSource mixedSource = new(latencySamples: 0, amplitude: 0.4f);
            Assert.That(mixed.TryAddSource(mixedSource, out int srcNode), Is.True);
            int mixedOut = AddNode(mixed, new DspChain());
            Assert.That(mixed.TryAddEdge(extInput, mixedOut), Is.True);
            Assert.That(mixed.TryAddEdge(srcNode, mixedOut), Is.True);

            Assert.That(mixed.TrySolo(extInput, mixedOut, srcNode, out int mixedSoloIn, out int mixedSoloOut), Is.True);
            Assert.That(mixedSoloIn, Is.EqualTo(-1), "soloing a source drops the external input root");
            Assert.That(mixed.TryPrepare(SampleRate, 64, 1, mixedSoloIn, mixedSoloOut, out string mixedErr), Is.True, mixedErr);

            mixedSource.Trigger(0);
            float[] mixedBlock = Impulse(64, 1, 0, 0.6f);
            mixed.Process(mixedBlock, 0, mixedBlock.Length, 1);
            Assert.That(mixedBlock[0], Is.EqualTo(0.4f).Within(1e-6f));
        }

        [Test]
        public void CumulativeLatencyOverflowIsRefusedCleanly()
        {
            DspGraph graph = new();
            ImpulseSource hugeLatency = new(latencySamples: int.MaxValue, amplitude: 1f);
            Assert.That(graph.TryAddSource(hugeLatency, out int sourceNode), Is.True);
            int outputNode = AddNode(graph, ChainOf(new DelayEffect(1)));
            Assert.That(graph.TryAddEdge(sourceNode, outputNode), Is.True);

            Assert.That(graph.TryPrepare(SampleRate, 64, 1, -1, outputNode, out string error), Is.False);
            Assert.That(error, Does.Contain(outputNode.ToString()));
            Assert.That(graph.IsPrepared, Is.False);
            Assert.That(graph.LatencySamples, Is.Zero);
        }

        [TestCase("prepare")]
        [TestCase("render")]
        [TestCase("reset")]
        [TestCase("read")]
        public void ACallbackCannotInvalidateGraphBuffers(string phase)
        {
            DspGraph graph = new();
            CallbackSource source = new();
            Assert.That(graph.TryAddSource(source, out int output), Is.True);
            Assert.That(graph.TryAddSource(new DspLfo(), out int lfo), Is.True);
            Assert.That(graph.TryAddModulationEdge(lfo, output, "gain", 0f, 0.25f), Is.True);
            int calls = 0;
            float[] samples = new float[32];
            void CheckEdit()
            {
                source.OnRead = null;
                ++calls;
                Assert.That(graph.TryGetModulationSocket(output, "gain", out _), Is.True);
                Assert.That(graph.TryAddNode(new DspChain(), out int node), Is.False);
                Assert.That(node, Is.EqualTo(-1));
                Assert.That(graph.TryAddSource(new DspLfo(), out _), Is.False);
                Assert.That(graph.TrySetNodePath(output, "other"), Is.False);
                Assert.That(graph.TryPrepare(44_100, 16, 2, output, out string error), Is.False);
                Assert.That(error, Is.Not.Empty);
            }

            if (string.Equals(phase, "prepare", StringComparison.Ordinal))
            {
                source.OnRead = CheckEdit;
            }

            Assert.That(graph.TryPrepare(SampleRate, 32, 1, output), Is.True);
            if (string.Equals(phase, "render", StringComparison.Ordinal))
            {
                source.OnRead = CheckEdit;
            }

            graph.Process(samples, 0, samples.Length, 1);
            Assert.That(samples, Is.All.EqualTo(0.25f));
            if (string.Equals(phase, "reset", StringComparison.Ordinal) || string.Equals(phase, "read", StringComparison.Ordinal))
            {
                source.OnRead = CheckEdit;
            }

            if (string.Equals(phase, "read", StringComparison.Ordinal))
            {
                Assert.That(graph.TryGetModulationSocket(output, "gain", out _), Is.True);
            }

            graph.Reset();
            Assert.That(calls, Is.EqualTo(1));
            Assert.That(source.Gain, Is.EqualTo(0.75f));
            Assert.That(graph.IsPrepared, Is.True);
            Assert.That(graph.SampleRate, Is.EqualTo(SampleRate));
            Assert.That(graph.TryAddNode(new DspChain(), out _), Is.True);
        }

        [Test]
        public void AnEditThatCannotRestoreAGainLeavesTheGraphIntact()
        {
            DspGraph graph = new();
            CallbackSource source = new();
            Assert.That(graph.TryAddSource(source, out int output), Is.True);
            Assert.That(graph.TryAddSource(new DspLfo(), out int lfo), Is.True);
            Assert.That(graph.TryAddModulationEdge(lfo, output, "gain", 0f, 0.25f), Is.True);
            Assert.That(graph.TryPrepare(SampleRate, 32, 1, output), Is.True);
            graph.Process(new float[32], 0, 32, 1);
            source.OnRead = () => throw new InvalidOperationException();
            Assert.Throws<InvalidOperationException>(() => graph.TryAddNode(new DspChain(), out _));
            Assert.That(graph.NodeCount, Is.EqualTo(2));
            Assert.That(graph.IsPrepared, Is.True);
            source.OnRead = null;
            Assert.That(graph.TryAddNode(new DspChain(), out int added), Is.True);
            Assert.That(added, Is.EqualTo(2));
            Assert.That(source.Gain, Is.EqualTo(0.75f));
            Assert.That(graph.IsPrepared, Is.False);
        }

        [TestCase(false, false)]
        [TestCase(false, true)]
        [TestCase(true, false)]
        [TestCase(true, true)]
        public void NestedSetupAndRenderingLeaveTheCurrentBlockIntact(bool input, bool explicitNodes)
        {
            DspGraph graph = new();
            CallbackSource source = new();
            Assert.That(graph.TryAddSource(source, out int output), Is.True);
            DspRenderer renderer = new();
            Assert.That(renderer.TryPrepare(graph, SampleRate, 32, 1, 7UL, 96), Is.True);
            DspLiveGraphProducer live = new();
            DspGraph other = new();
            Assert.That(other.TryAddSource(new CallbackSource(), out _), Is.True);
            Assert.That(live.TryPrepare(other, 44_100, 32, 2, 3UL), Is.True);

            float[] block = new float[32];
            float[] nested = new float[32];
            Assert.That(renderer.Render(32, block, 0), Is.EqualTo(32));
            ulong seed = source.Seed;
            int calls = 0;
            source.OnRender = () =>
            {
                source.OnRender = null;
                ++calls;
                bool changed = explicitNodes ? live.TryPrepare(graph, -1, output, SampleRate, 32, 1, 11UL, 96, out _) : live.TryPrepare(graph, SampleRate, 32, 1, 11UL);
                Assert.That(changed, Is.False);
                Assert.That(renderer.TryPrepare(other, SampleRate, 32, 1, 11UL, 96), Is.False);
                renderer.Reset();
                int count = input ? renderer.Render(32, block, 0, nested, 0) : renderer.Render(32, nested, 0);
                Assert.That(count, Is.Zero);
                Assert.That(renderer.RenderedFrames, Is.EqualTo(32));
            };

            Assert.That(renderer.Render(32, block, 0), Is.EqualTo(32));
            Assert.That(calls, Is.EqualTo(1));
            Assert.That(block, Is.All.EqualTo(0.75f));
            Assert.That(source.Seed, Is.EqualTo(seed));
            Assert.That(renderer.RenderedFrames, Is.EqualTo(64));
            Assert.That(live.IsPrepared, Is.True);
            Assert.That(live.SampleRate, Is.EqualTo(44_100));
            Assert.That(live.Channels, Is.EqualTo(2));
            Assert.That(live.TryPrepare(graph, SampleRate, 32, 1, 11UL), Is.True);
        }

        [TestCase(true)]
        [TestCase(false)]
        public void SetupCallbacksCannotReplaceTheGraphOrChangeItsSeed(bool duringPrepare)
        {
            DspLiveGraphProducer live = new();
            DspGraph graph = new();
            CallbackSource source = new();
            Assert.That(graph.TryAddSource(source, out int output), Is.True);
            DspGraph other = new();
            Assert.That(other.TryAddSource(new CallbackSource(), out _), Is.True);
            float[] samples = new float[32];
            int calls = 0;
            void TryInterrupt()
            {
                ++calls;
                Assert.That(live.TryPrepare(other, 44_100, 32, 1, 3UL), Is.False);
                Assert.That(graph.TrySetNodePath(output, "other"), Is.False);
                live.Render(samples, 32, 1, 0L);
                Assert.That(live.RenderedFrames, Is.Zero);
            }

            if (duringPrepare)
            {
                source.OnPrepare = TryInterrupt;
            }
            else
            {
                source.OnSeed = TryInterrupt;
            }

            Assert.That(live.TryPrepare(graph, SampleRate, 32, 1, 2UL, 32L), Is.True);
            Assert.That(calls, Is.EqualTo(1));
            Assert.That(live.IsPrepared, Is.True);
            Assert.That(live.SampleRate, Is.EqualTo(SampleRate));
            live.Render(samples, 32, 1, 0L);
            Assert.That(samples, Is.All.EqualTo(source.Gain));
            Assert.That(live.RenderedFrames, Is.EqualTo(32L));
        }

        [Test]
        public void AnInterruptedSeedAssignmentLeavesTheRendererAvailableForSetup()
        {
            DspGraph graph = new();
            CallbackSource source = new() { OnSeed = () => throw new InvalidOperationException() };
            Assert.That(graph.TryAddSource(source, out int output), Is.True);
            DspRenderer renderer = new();
            Assert.Throws<InvalidOperationException>(() => renderer.TryPrepare(graph, SampleRate, 32, 1, 7UL, 32L));
            Assert.That(renderer.IsPrepared, Is.False);
            source.OnSeed = null;
            Assert.That(graph.TrySetNodePath(output, "retry"), Is.True);
            Assert.That(renderer.TryPrepare(graph, SampleRate, 32, 1, 2UL, 32L), Is.True);
            Assert.That(renderer.Render(32, new float[32], 0), Is.EqualTo(32));
        }

        [Test]
        public void ARecursiveLiveRenderCannotSilenceTheActiveBlock()
        {
            DspLiveGraphProducer live = new();
            DspGraph graph = new();
            CallbackSource source = new() { OnOutput = buffer => live.Render(buffer, 32, 1, 0L) };
            Assert.That(graph.TryAddSource(source, out _), Is.True);
            Assert.That(live.TryPrepare(graph, SampleRate, 32, 1, 2UL, 32L), Is.True);
            float[] samples = new float[32];
            live.Render(samples, 32, 1, 0L);
            Assert.That(samples, Is.All.EqualTo(source.Gain));
            Assert.That(live.RenderedFrames, Is.EqualTo(32L));
        }

        [Test]
        public void ACallbackCannotPublishOrFlushARefusedBlock()
        {
            DspGraph graph = new();
            CallbackSource source = new();
            Assert.That(graph.TryAddSource(source, out int output), Is.True);
            DspLiveGraphProducer live = new();
            Assert.That(live.TryPrepare(graph, SampleRate, 64, 1, 1UL), Is.True);
            NativeLiveAudioRingSink sink = new();
            Assert.That(sink.TryOpenVoice(SampleRate, 1, LiveAudioPump.DefaultTargetLeadSeconds, 64), Is.True);
            LiveAudioPump pump = new();
            Assert.That(pump.TryPrepare(SampleRate, 1, 64), Is.True);
            int calls = 0;
            source.OnRead = () =>
            {
                source.OnRead = null;
                ++calls;
                Assert.That(pump.Pump(live, sink), Is.Zero);
                Assert.That(pump.TryNotifyParameterChanged(live, sink), Is.False);
                Assert.That(DspClipProcessor.TryProcess(new float[32], 32, 1, SampleRate, null, graph, 32, out float[] pcm, out string error), Is.False);
                Assert.That(pcm == null, Is.True);
                Assert.That(error, Is.Not.Empty);
            };

            Assert.That(graph.TryGetModulationSocket(output, "gain", out _), Is.True);
            Assert.That(calls, Is.EqualTo(1));
            Assert.That(pump.FrameCursor, Is.Zero);
            Assert.That(pump.FlushCount, Is.Zero);
            Assert.That(live.RenderedFrames, Is.Zero);
            Assert.That(pump.Pump(live, sink), Is.GreaterThan(0));
            Assert.That(pump.FrameCursor, Is.EqualTo(live.RenderedFrames));
            float[] samples = new float[64];
            _ = sink.ReadBlock(samples, 64, 1);
            Assert.That(samples, Is.All.EqualTo(source.Gain));
        }

        [Test]
        public void AFailedInitialResetPublishesNoLayout()
        {
            DspGraph graph = new();
            CallbackSource source = new() { Latency = 7, OnReset = () => throw new InvalidOperationException() };
            Assert.That(graph.TryAddSource(source, out int node), Is.True);
            Assert.Throws<InvalidOperationException>(() => graph.TryPrepare(SampleRate, 32, 1, node));
            Assert.That(graph.IsPrepared, Is.False);
            Assert.That(graph.SampleRate, Is.Zero);
            Assert.That(graph.LatencySamples, Is.Zero);
            Assert.That(graph.PreparedBytes, Is.Zero);
            source.OnReset = null;
            Assert.That(graph.TryPrepare(SampleRate, 32, 1, node), Is.True);
            Assert.That(graph.LatencySamples, Is.EqualTo(7));
        }

        [Test]
        public void SpectrumTapRefreshesPortsWhenMappingChangesWithoutReselecting()
        {
            DspGraphSpectrumTap spectrum = new(SampleRate, 4);
            spectrum.Select(0);

            DspGraphMeterTap first = new(SampleRate);
            first.MapNode(0, 1);
            Assert.That(spectrum.BeginBlock(first, 2), Is.EqualTo((1, 1)));
            float[] early = new float[4] { 0.25f, 0.25f, 0.25f, 0.25f };
            spectrum.CaptureInput(early, 2);
            spectrum.CaptureOutput(early, 2);

            DspGraphMeterTap rebuilt = new(SampleRate);
            rebuilt.MapNode(0, 3);
            Assert.That(spectrum.BeginBlock(rebuilt, 2), Is.EqualTo((3, 3)));
            float[] fresh = new float[4] { 0.75f, 0.75f, 0.75f, 0.75f };
            spectrum.CaptureInput(fresh, 2);
            spectrum.CaptureOutput(fresh, 2);

            float[] readInput = new float[8];
            float[] readOutput = new float[8];
            Assert.That(spectrum.TryRead(readInput, readOutput), Is.False, "Rebuilt mapping must restart the partial window.");

            Assert.That(spectrum.BeginBlock(rebuilt, 2), Is.EqualTo((3, 3)));
            spectrum.CaptureInput(fresh, 2);
            spectrum.CaptureOutput(fresh, 2);
            Assert.That(spectrum.TryRead(readInput, readOutput), Is.True);
            Assert.That(readOutput, Is.All.EqualTo(0.75f));

            // A ready window must also be rejected if the mapping changes before TryRead consumes it.
            Assert.That(spectrum.BeginBlock(rebuilt, 4), Is.EqualTo((3, 3)));
            float[] fullOld = new float[8] { 0.5f, 0.5f, 0.5f, 0.5f, 0.5f, 0.5f, 0.5f, 0.5f };
            spectrum.CaptureInput(fullOld, 2);
            spectrum.CaptureOutput(fullOld, 2);

            DspGraphMeterTap third = new(SampleRate);
            third.MapNode(0, 4);
            Assert.That(spectrum.BeginBlock(third, 4), Is.EqualTo((-1, -1)));
            Assert.That(spectrum.TryRead(readInput, readOutput), Is.False, "Ready capture from old mapping must be rejected.");

            Assert.That(spectrum.BeginBlock(third, 4), Is.EqualTo((4, 4)));
            float[] fullNew = new float[8] { 0.9f, 0.9f, 0.9f, 0.9f, 0.9f, 0.9f, 0.9f, 0.9f };
            spectrum.CaptureInput(fullNew, 2);
            spectrum.CaptureOutput(fullNew, 2);
            Assert.That(spectrum.TryRead(readInput, readOutput), Is.True);
            Assert.That(readOutput, Is.All.EqualTo(0.9f));
        }

        private sealed class CallbackSource : DspSource
        {
            public override string DisplayName => "Callback";
            public override int LatencySamples => Latency;
            public float Gain { get; private set; } = 0.75f;
            public int Latency;
            public Action OnReset;
            public Action OnPrepare;
            public Action OnSeed;
            public Action<float[]> OnOutput;
            public Action OnRead;
            public Action OnRender;

            public CallbackSource()
            {
                RegisterParameter("gain", Read, value => Gain = value);
            }

            public override void Process(float[] buffer, int offset, int count, int channels)
            {
                OnRender?.Invoke();
                for (int i = 0; i < count; ++i)
                {
                    buffer[offset + i] = Gain;
                }

                OnOutput?.Invoke(buffer);
            }

            public override void Reset()
            {
                OnReset?.Invoke();
            }

            protected override void PrepareCore(int sampleRate, int maxBlockSize, int channels)
            {
                OnPrepare?.Invoke();
            }

            protected override void OnSeedChanged(ulong seed)
            {
                OnSeed?.Invoke();
            }

            private float Read()
            {
                OnRead?.Invoke();
                return Gain;
            }
        }

        /// <summary>Emits a single impulse delayed by <see cref="LatencySamples"/> when triggered.</summary>
        private sealed class ImpulseSource : DspSource
        {
            public override string DisplayName => "Impulse";

            public override int LatencySamples => _latencySamples;

            public override bool IsActive => 0 <= _countdown;

            private readonly int _latencySamples;
            private readonly float _amplitude;
            private int _countdown = -1;

            public ImpulseSource(int latencySamples, float amplitude)
            {
                _latencySamples = latencySamples;
                _amplitude = amplitude;
            }

            public override void Trigger(int sampleOffset)
            {
                _countdown = Math.Max(0, sampleOffset) + _latencySamples;
            }

            public override void Process(float[] buffer, int offset, int count, int channels)
            {
                Array.Clear(buffer, offset, count);
                int frames = count / channels;
                if (0 <= _countdown && _countdown < frames)
                {
                    int frameOffset = offset + (_countdown * channels);
                    for (int channel = 0; channel < channels; ++channel)
                    {
                        buffer[frameOffset + channel] = _amplitude;
                    }

                    _countdown = -1;
                }
                else if (frames <= _countdown)
                {
                    _countdown -= frames;
                }
            }

            public override void Reset()
            {
                _countdown = -1;
            }

            protected override void PrepareCore(int sampleRate, int maxBlockSize, int channels)
            {
                Reset();
            }
        }

        /// <summary>Delays the signal by a whole number of frames, so a branch arrives late for real.</summary>
        private sealed class DelayEffect : DspEffect
        {
            public float Gain { get; set; } = 1f;

            public override string DisplayName => "Delay";

            public override int LatencySamples => _frames;
            private readonly int _frames;
            private float[] _line = Array.Empty<float>();
            private int _position;

            public DelayEffect(int frames)
            {
                _frames = frames;
            }

            public override void Process(float[] buffer, int offset, int count, int channels)
            {
                if (_frames == 0)
                {
                    for (int sample = 0; sample < count; ++sample)
                    {
                        buffer[offset + sample] *= Gain;
                    }

                    return;
                }

                int capacity = _line.Length;
                for (int sample = 0; sample < count; ++sample)
                {
                    float held = _line[_position];
                    _line[_position] = buffer[offset + sample];
                    buffer[offset + sample] = held * Gain;
                    ++_position;
                    if (_position == capacity)
                    {
                        _position = 0;
                    }
                }
            }

            public override void Reset()
            {
                if (_line != null)
                {
                    Array.Clear(_line, 0, _line.Length);
                }

                _position = 0;
            }

            protected override void PrepareCore(int sampleRate, int maxBlockSize, int channels)
            {
                _line = 0 < _frames ? new float[_frames * channels] : Array.Empty<float>();
                _position = 0;
            }
        }

        /// <summary>Reports a delay it does not hold, so a graph can be made to reserve more than it may.</summary>
        private sealed class LatencyClaimEffect : DspEffect
        {
            public override string DisplayName => "Claim";

            public override int LatencySamples => _frames;
            private readonly int _frames;

            public LatencyClaimEffect(int frames)
            {
                _frames = frames;
            }

            public override void Process(float[] buffer, int offset, int count, int channels) { }

            protected override void PrepareCore(int sampleRate, int maxBlockSize, int channels) { }
        }
    }
}
