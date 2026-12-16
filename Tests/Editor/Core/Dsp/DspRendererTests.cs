namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System;
    using System.Collections.Generic;
    using NUnit.Framework;

    /// <summary>
    /// Determinism, block-size independence, sample-accurate parameter event, seed derivation, and contract tests for
    /// <see cref="DspRenderer"/> and <see cref="DspParameterEvent"/>. Runs on plain .NET and Unity EditMode.
    /// </summary>
    public sealed class DspRendererTests
    {
        private const int SampleRate = 48_000;

        private static IEnumerable<TestCaseData> BlockSizeCases()
        {
            int[] internalBlocks = { 64, 256, 1024 };
            int[] callerChunks = { 17, 64, 256, 1024 };
            int[] channelCounts = { 1, 2 };
            foreach (int channels in channelCounts)
            {
                foreach (int internalBlock in internalBlocks)
                {
                    foreach (int callerChunk in callerChunks)
                    {
                        yield return new TestCaseData(channels, internalBlock, callerChunk).SetName($"BlockSize.Ch{channels}.Internal{internalBlock}.Chunk{callerChunk}");
                    }
                }
            }
        }

        private static IEnumerable<TestCaseData> ArbitraryFrameCountCases()
        {
            int[] frameCounts = { 0, 1, 37, 256, 1000, 2503 };
            foreach (int frames in frameCounts)
            {
                yield return new TestCaseData(frames).SetName($"FrameCount.{frames}");
            }
        }

        private static DspGraph BuildImpactSynthGraph(out int outputNode)
        {
            DspGraph graph = new();

            DspResonatorBank resonator = new()
            {
                RatioSet = DspResonatorRatioSet.Metal,
                ModeCount = 8,
                BaseFrequencyHz = 240f,
                DecaySeconds = 0.35f,
                Excitation = DspResonatorExcitation.NoiseBurst,
            };
            DspNoise noise = new() { Color = DspNoiseColor.Pink, Gain = 0.25f };
            DspPolyBlepOscillator oscillator = new()
            {
                Waveform = DspWaveform.Saw,
                FrequencyHz = 220f,
                Gain = 0.2f,
            };

            Assert.That(graph.TryAddSource(resonator, "hit", out int hitNode), Is.True);
            Assert.That(graph.TryAddSource(noise, "bed/noise", out int noiseNode), Is.True);
            Assert.That(graph.TryAddSource(oscillator, "tone/osc", out int oscNode), Is.True);

            DspChain filterChain = new();
            filterChain.Add(
                new DspFilter
                {
                    Mode = DspFilterMode.LowPass,
                    FrequencyHz = 1_200f,
                    Quality = 1.2f,
                }
            );
            Assert.That(graph.TryAddNode(filterChain, "filter", out int filterNode), Is.True);

            DspChain masterChain = new();
            masterChain.Add(new DspFilter { Mode = DspFilterMode.HighPass, FrequencyHz = 40f });
            Assert.That(graph.TryAddNode(masterChain, "master", out outputNode), Is.True);

            Assert.That(graph.TryAddEdge(hitNode, filterNode), Is.True);
            Assert.That(graph.TryAddEdge(noiseNode, filterNode), Is.True);
            Assert.That(graph.TryAddEdge(oscNode, outputNode), Is.True);
            Assert.That(graph.TryAddEdge(filterNode, outputNode), Is.True);
            return graph;
        }

        private static void ScheduleImpactTimeline(DspRenderer renderer)
        {
            // Intentionally scheduled out of chronological order to verify deterministic sorting.
            Assert.That(renderer.TryScheduleParameter(513L, "tone/osc", "frequencyHz", 440f), Is.True);
            Assert.That(renderer.TryScheduleParameter(0L, "hit", "trigger", 0.9f), Is.True);
            Assert.That(renderer.TryScheduleParameter(37L, "filter", "frequencyHz", 4_800f), Is.True);
            Assert.That(renderer.TryScheduleParameter(199L, "bed/noise", "gain", 0.08f), Is.True);
            Assert.That(renderer.TryScheduleParameter(1_025L, "hit", "trigger", 0.6f), Is.True);
            Assert.That(renderer.TryScheduleParameter(1_025L, "filter", "frequencyHz", 900f), Is.True);
        }

        private static byte[] ToExactBytes(float[] samples)
        {
            byte[] bytes = new byte[samples.Length * sizeof(float)];
            Buffer.BlockCopy(samples, 0, bytes, 0, bytes.Length);
            return bytes;
        }

        private static float[] RenderAllInChunks(DspRenderer renderer, int totalFrames, int channels, int chunkFrames)
        {
            float[] output = new float[totalFrames * channels];
            int writtenFrames = 0;
            while (writtenFrames < totalFrames)
            {
                int written = renderer.Render(chunkFrames, output, writtenFrames * channels);
                Assert.That(0 < written, Is.True, "renderer must make progress until totalFrames is reached");
                writtenFrames += written;
            }

            Assert.That(writtenFrames, Is.EqualTo(totalFrames));
            Assert.That(renderer.IsComplete, Is.True);
            Assert.That(renderer.RemainingFrames, Is.Zero);
            Assert.That(renderer.Render(chunkFrames, output, 0), Is.Zero, "extra Render calls after completion return zero");
            return output;
        }

        private static float PeakMagnitude(float[] samples)
        {
            float peak = 0f;
            foreach (float sample in samples)
            {
                float abs = Math.Abs(sample);
                if (peak < abs)
                {
                    peak = abs;
                }
            }

            return peak;
        }

        [Test]
        public void SameGraphSeedAndEventsRenderToIdenticalBytesTwiceAndAcrossReset()
        {
            const int TotalFrames = 2_048;
            const int Channels = 2;
            const ulong Seed = 0x51A7_C0DE_BEEF_1234UL;

            DspGraph firstGraph = BuildImpactSynthGraph(out _);
            DspRenderer firstRenderer = new();
            Assert.That(firstRenderer.TryPrepare(firstGraph, SampleRate, 256, Channels, Seed, TotalFrames, out string error), Is.True, error);
            ScheduleImpactTimeline(firstRenderer);
            float[] firstPass = RenderAllInChunks(firstRenderer, TotalFrames, Channels, 256);

            Assert.That(0.01f < PeakMagnitude(firstPass), Is.True, "rendered synthesis graph must produce audible signal");

            // Re-render via Reset() on the same renderer and graph instance (must restore baseline filter/source knobs).
            firstRenderer.Reset();
            Assert.That(firstRenderer.RenderedFrames, Is.Zero);
            Assert.That(firstRenderer.IsComplete, Is.False);
            float[] resetPass = RenderAllInChunks(firstRenderer, TotalFrames, Channels, 256);

            // Re-render on a completely fresh graph and renderer instance.
            DspGraph secondGraph = BuildImpactSynthGraph(out _);
            DspRenderer secondRenderer = new();
            Assert.That(secondRenderer.TryPrepare(secondGraph, SampleRate, 256, Channels, Seed, TotalFrames, out string secondError), Is.True, secondError);
            ScheduleImpactTimeline(secondRenderer);
            float[] secondPass = RenderAllInChunks(secondRenderer, TotalFrames, Channels, 256);

            byte[] firstBytes = ToExactBytes(firstPass);
            Assert.That(ToExactBytes(resetPass), Is.EqualTo(firstBytes), "Reset() re-render must be bit-identical");
            Assert.That(ToExactBytes(secondPass), Is.EqualTo(firstBytes), "fresh renderer re-render must be bit-identical");
        }

        [TestCaseSource(nameof(BlockSizeCases))]
        public void BlockSizeAndCallerChunkSizeDoNotChangeRenderedBytes(int channels, int internalBlockFrames, int callerChunkFrames)
        {
            const int TotalFrames = 2_048;
            const ulong Seed = 42_001UL;

            DspGraph referenceGraph = BuildImpactSynthGraph(out _);
            DspRenderer referenceRenderer = new();
            Assert.That(referenceRenderer.TryPrepare(referenceGraph, SampleRate, 256, channels, Seed, TotalFrames, out string refError), Is.True, refError);
            ScheduleImpactTimeline(referenceRenderer);
            float[] reference = RenderAllInChunks(referenceRenderer, TotalFrames, channels, TotalFrames);

            DspGraph candidateGraph = BuildImpactSynthGraph(out _);
            DspRenderer candidateRenderer = new();
            Assert.That(candidateRenderer.TryPrepare(candidateGraph, SampleRate, internalBlockFrames, channels, Seed, TotalFrames, out string candError), Is.True, candError);
            ScheduleImpactTimeline(candidateRenderer);
            float[] candidate = RenderAllInChunks(candidateRenderer, TotalFrames, channels, callerChunkFrames);

            Assert.That(ToExactBytes(candidate), Is.EqualTo(ToExactBytes(reference)));
            Assert.That(candidateRenderer.AppliedEventCount, Is.EqualTo(referenceRenderer.AppliedEventCount));
        }

        [Test]
        public void ExternalInputGraphRendersBitIdenticallyAcrossBlockSizes()
        {
            const int TotalFrames = 1_500;
            const int Channels = 2;
            const ulong Seed = 99UL;

            float[] input = new float[TotalFrames * Channels];
            for (int frame = 0; frame < TotalFrames; ++frame)
            {
                float sample = 0.5f * (float)Math.Sin((2d * Math.PI * 330d * frame) / SampleRate);
                input[frame * Channels] = sample;
                input[(frame * Channels) + 1] = -sample * 0.75f;
            }

            float[] RenderWithBlock(int blockFrames, int chunkFrames)
            {
                DspGraph graph = new();
                DspChain inputChain = new();
                inputChain.Add(new DspFilter { Mode = DspFilterMode.LowPass, FrequencyHz = 800f });
                Assert.That(graph.TryAddNode(inputChain, "in", out int inNode), Is.True);
                DspChain outChain = new();
                outChain.Add(new DspCompressor());
                Assert.That(graph.TryAddNode(outChain, "out", out int outNode), Is.True);
                Assert.That(graph.TryAddEdge(inNode, outNode), Is.True);

                DspRenderer renderer = new();
                Assert.That(renderer.TryPrepare(graph, inNode, outNode, SampleRate, blockFrames, Channels, Seed, TotalFrames, out string error), Is.True, error);
                Assert.That(renderer.TryScheduleParameter(311L, "in", "frequencyHz", 5_000f), Is.True);

                float[] output = new float[TotalFrames * Channels];
                int written = 0;
                while (written < TotalFrames)
                {
                    int step = renderer.Render(chunkFrames, input, written * Channels, output, written * Channels);
                    Assert.That(0 < step, Is.True);
                    written += step;
                }

                return output;
            }

            byte[] reference = ToExactBytes(RenderWithBlock(256, 256));
            Assert.That(ToExactBytes(RenderWithBlock(64, 19)), Is.EqualTo(reference));
            Assert.That(ToExactBytes(RenderWithBlock(1024, 137)), Is.EqualTo(reference));
        }

        [Test]
        public void ParameterEventsApplyAtExactSampleBoundariesAndPreserveInsertionOrder()
        {
            const int TotalFrames = 200;
            const int Channels = 2;

            DspGraph graph = new();
            ConstantSource source = new() { Level = 0.25f };
            Assert.That(graph.TryAddSource(source, "src", out int srcNode), Is.True);
            DspChain chain = new();
            GainEffect firstGain = new() { Gain = 1f };
            GainEffect secondGain = new() { Gain = 1f };
            chain.Add(firstGain);
            chain.Add(secondGain);
            Assert.That(graph.TryAddNode(chain, "fx", out int fxNode), Is.True);
            Assert.That(graph.TryAddEdge(srcNode, fxNode), Is.True);

            DspRenderer renderer = new();
            Assert.That(renderer.TryPrepare(graph, SampleRate, 64, Channels, 7UL, TotalFrames), Is.True);

            // Same-frame events: insertion order wins (0.5 then 0.8 -> 0.8 at frame 37).
            Assert.That(renderer.TryScheduleEvent(new DspParameterEvent(37L, "src", "level", 0.5f)), Is.True);
            Assert.That(renderer.TryScheduleEvent(new DspParameterEvent(37L, "src", "level", 0.8f)), Is.True);
            // Indexed chain effect targeting: only effect index 1 changes at frame 100.
            Assert.That(renderer.TryScheduleParameter(100L, "fx", "1.gain", 0.5f), Is.True);

            float[] output = RenderAllInChunks(renderer, TotalFrames, Channels, 23);

            Assert.That(firstGain.Gain, Is.EqualTo(1f).Within(1e-6f), "effect 0 must remain unchanged");
            Assert.That(secondGain.Gain, Is.EqualTo(0.5f).Within(1e-6f), "effect 1 must receive the indexed event");

            for (int frame = 0; frame < TotalFrames; ++frame)
            {
                float expected = frame < 37 ? 0.25f : (frame < 100 ? 0.8f : 0.4f);
                for (int ch = 0; ch < Channels; ++ch)
                {
                    Assert.That(output[(frame * Channels) + ch], Is.EqualTo(expected).Within(1e-6f), $"mismatch at frame {frame} channel {ch}");
                }
            }

            Assert.That(renderer.AppliedEventCount, Is.EqualTo(3));
        }

        [Test]
        public void SetParameterAppliesBeforeRenderAndAtNextGraphBoundary()
        {
            const int TotalFrames = 128;
            DspGraph graph = new();
            ConstantSource source = new() { Level = 0.1f };
            Assert.That(graph.TryAddSource(source, "src", out _), Is.True);

            DspRenderer renderer = new();
            Assert.That(renderer.TryPrepare(graph, SampleRate, 64, 1, 1UL, TotalFrames), Is.True);
            renderer.SetParameter("src", "level", 0.5f);

            float[] output = new float[TotalFrames];
            Assert.That(renderer.Render(64, output, 0), Is.EqualTo(64));
            renderer.SetParameter("src", "level", 0.9f);
            Assert.That(renderer.Render(64, output, 64), Is.EqualTo(64));

            for (int i = 0; i < 64; ++i)
            {
                Assert.That(output[i], Is.EqualTo(0.5f).Within(1e-6f));
            }

            for (int i = 64; i < 128; ++i)
            {
                Assert.That(output[i], Is.EqualTo(0.9f).Within(1e-6f));
            }
        }

        [Test]
        public void PerNodeSeedDerivationDecorrelatesSiblingSourcesAndStaysStableWhenAnotherNodeIsAdded()
        {
            const int TotalFrames = 1_024;
            const ulong GraphSeed = 123_456_789UL;

            DspGraph graphA = new();
            DspNoise noiseOne = new() { Color = DspNoiseColor.White };
            DspNoise noiseTwo = new() { Color = DspNoiseColor.White };
            Assert.That(graphA.TryAddSource(noiseOne, "layer/a", out int nodeOne), Is.True);
            Assert.That(graphA.TryAddSource(noiseTwo, "layer/b", out int nodeTwo), Is.True);
            Assert.That(graphA.TryAddNode(new DspChain(), "out", out int outNode), Is.True);
            Assert.That(graphA.TryAddEdge(nodeOne, outNode), Is.True);
            Assert.That(graphA.TryAddEdge(nodeTwo, outNode), Is.True);

            DspRenderer rendererA = new();
            Assert.That(rendererA.TryPrepare(graphA, SampleRate, 256, 1, GraphSeed, TotalFrames), Is.True);

            Assert.That(noiseOne.Seed, Is.EqualTo(SfxRandomSeeds.NodeSeed(GraphSeed, "layer/a", 0UL)));
            Assert.That(noiseTwo.Seed, Is.EqualTo(SfxRandomSeeds.NodeSeed(GraphSeed, "layer/b", 0UL)));
            Assert.That(noiseOne.Seed, Is.Not.EqualTo(noiseTwo.Seed));

            // Adding an unrelated sibling node must not change "layer/a"'s derived seed.
            DspGraph graphB = new();
            DspNoise extraNoise = new() { Color = DspNoiseColor.White };
            DspNoise sameNoiseA = new() { Color = DspNoiseColor.White };
            Assert.That(graphB.TryAddSource(extraNoise, "layer/extra", out int extraNode), Is.True);
            Assert.That(graphB.TryAddSource(sameNoiseA, "layer/a", out int sameNodeA), Is.True);
            Assert.That(graphB.TryAddNode(new DspChain(), "out", out int outB), Is.True);
            Assert.That(graphB.TryAddEdge(extraNode, outB), Is.True);
            Assert.That(graphB.TryAddEdge(sameNodeA, outB), Is.True);

            DspRenderer rendererB = new();
            Assert.That(rendererB.TryPrepare(graphB, SampleRate, 256, 1, GraphSeed, TotalFrames), Is.True);
            Assert.That(sameNoiseA.Seed, Is.EqualTo(noiseOne.Seed));

            // Changing the graph seed produces a distinct render.
            float[] seedOneOutput = RenderAllInChunks(rendererA, TotalFrames, 1, 256);
            Assert.That(rendererA.TryPrepare(graphA, SampleRate, 256, 1, GraphSeed + 1UL, TotalFrames), Is.True);
            float[] seedTwoOutput = RenderAllInChunks(rendererA, TotalFrames, 1, 256);
            Assert.That(ToExactBytes(seedTwoOutput), Is.Not.EqualTo(ToExactBytes(seedOneOutput)));
        }

        [TestCaseSource(nameof(ArbitraryFrameCountCases))]
        public void RendersAnyFrameCountAndPreservesDestinationGuardBands(int totalFrames)
        {
            const int Channels = 2;
            const int GuardSamples = 8;

            DspGraph graph = new();
            ConstantSource source = new() { Level = 0.75f };
            Assert.That(graph.TryAddSource(source, "src", out _), Is.True);

            DspRenderer renderer = new();
            Assert.That(renderer.TryPrepare(graph, SampleRate, 128, Channels, 5UL, totalFrames), Is.True);

            float[] padded = new float[(totalFrames * Channels) + (GuardSamples * 2)];
            int paddedLength = padded.Length;
            for (int i = 0; i < paddedLength; ++i)
            {
                padded[i] = -99f;
            }

            int rendered = 0;
            while (!renderer.IsComplete)
            {
                int wrote = renderer.Render(53, padded, GuardSamples + (rendered * Channels));
                Assert.That(0 < wrote, Is.True);
                rendered += wrote;
            }

            Assert.That(rendered, Is.EqualTo(totalFrames));
            Assert.That(renderer.RenderedFrames, Is.EqualTo(totalFrames));
            Assert.That(renderer.RemainingFrames, Is.Zero);
            Assert.That(renderer.Render(53, padded, GuardSamples), Is.Zero);

            for (int i = 0; i < GuardSamples; ++i)
            {
                Assert.That(padded[i], Is.EqualTo(-99f), "leading guard band must remain untouched");
                Assert.That(padded[padded.Length - 1 - i], Is.EqualTo(-99f), "trailing guard band must remain untouched");
            }

            for (int i = 0; i < totalFrames * Channels; ++i)
            {
                Assert.That(padded[GuardSamples + i], Is.EqualTo(0.75f).Within(1e-6f));
            }
        }

        [Test]
        public void InvalidPrepareScheduleAndRenderCallsFailCleanlyWithoutCorruptingState()
        {
            DspRenderer renderer = new();

            Assert.That(renderer.TryPrepare(null, SampleRate, 256, 2, 1UL, 1024, out string nullError), Is.False);
            Assert.That(string.IsNullOrEmpty(nullError), Is.False);
            Assert.That(renderer.IsPrepared, Is.False);

            DspGraph emptyGraph = new();
            Assert.That(renderer.TryPrepare(emptyGraph, SampleRate, 256, 2, 1UL, 1024, out string emptyError), Is.False);
            Assert.That(string.IsNullOrEmpty(emptyError), Is.False);

            DspGraph validGraph = new();
            Assert.That(validGraph.TryAddSource(new ConstantSource(), "src", out _), Is.True);

            Assert.That(renderer.TryPrepare(validGraph, 0, 256, 2, 1UL, 1024, out _), Is.False);
            Assert.That(renderer.TryPrepare(validGraph, SampleRate, 0, 2, 1UL, 1024, out _), Is.False);
            Assert.That(renderer.TryPrepare(validGraph, SampleRate, 256, 0, 1UL, 1024, out _), Is.False);
            Assert.That(renderer.TryPrepare(validGraph, SampleRate, 256, 2, 1UL, -1L, out _), Is.False);
            Assert.That(renderer.TryPrepare(validGraph, SampleRate, int.MaxValue, 2, 1UL, 1024, out _), Is.False);

            // Scheduling while unprepared fails cleanly.
            Assert.That(renderer.TryScheduleParameter(0L, "src", "level", 0.5f), Is.False);
            Assert.That(renderer.Render(64, new float[128], 0), Is.Zero);

            // Prepare cleanly, then test invalid schedule and render calls.
            Assert.That(renderer.TryPrepare(validGraph, SampleRate, 64, 2, 1UL, 256, out string okError), Is.True, okError);
            Assert.That(renderer.TryScheduleParameter(-1L, "src", "level", 0.5f), Is.False);
            Assert.That(renderer.TryScheduleParameter(0L, "missing", "level", 0.5f), Is.False);
            Assert.That(renderer.TryScheduleParameter(0L, "   ", "level", 0.5f), Is.False);
            Assert.That(renderer.TryScheduleParameter(0L, "src", string.Empty, 0.5f), Is.False);
            Assert.That(renderer.TryScheduleParameter(0L, "src", "   ", 0.5f), Is.False);
            Assert.That(renderer.TryScheduleParameter(0L, "src", "bogus", 0.5f), Is.False);
            Assert.That(renderer.TryScheduleParameter(0L, "src", "level", float.NaN), Is.False);
            Assert.That(renderer.TryScheduleParameter(0L, "src", "level", float.PositiveInfinity), Is.False);

            Assert.That(renderer.Render(64, null, 0), Is.Zero);
            Assert.That(renderer.Render(0, new float[128], 0), Is.Zero);
            Assert.That(renderer.Render(64, new float[128], -1), Is.Zero);
            Assert.That(renderer.Render(64, new float[10], 0), Is.Zero);
            Assert.That(renderer.RenderedFrames, Is.Zero);

            // Advance past frame 64, then reject scheduling in the past.
            float[] dest = new float[128];
            Assert.That(renderer.Render(64, dest, 0), Is.EqualTo(64));
            Assert.That(renderer.TryScheduleParameter(10L, "src", "level", 0.9f), Is.False);

            // ClearEvents clears pending timeline cleanly.
            Assert.That(renderer.TryScheduleParameter(128L, "src", "level", 0.9f), Is.True);
            Assert.That(renderer.ScheduledEventCount, Is.EqualTo(1));
            renderer.ClearEvents();
            Assert.That(renderer.ScheduledEventCount, Is.Zero);
        }

        [Test]
        public void DuplicateExplicitNodePathsAreRejectedByDspGraph()
        {
            DspGraph graph = new();
            Assert.That(graph.TryAddSource(new ConstantSource(), "voice/a", out int first), Is.True);
            Assert.That(graph.TryAddSource(new ConstantSource(), "voice/a", out int duplicate), Is.False);
            Assert.That(duplicate, Is.EqualTo(-1));
            Assert.That(graph.TryFindNode("voice/a", out int found), Is.True);
            Assert.That(found, Is.EqualTo(first));

            // Unnamed node 0 owns default path "0"; explicit path "0" on node 1 must collide and be refused.
            DspGraph defaultPathGraph = new();
            Assert.That(defaultPathGraph.TryAddSource(new ConstantSource(), out _), Is.True);
            Assert.That(defaultPathGraph.TryAddSource(new ConstantSource(), "0", out int colliding), Is.False);
            Assert.That(colliding, Is.EqualTo(-1));
            Assert.That(defaultPathGraph.TryAddSource(new ConstantSource(), "1", out int second), Is.True);
            Assert.That(defaultPathGraph.TrySetNodePath(second, "0"), Is.False);
            Assert.That(defaultPathGraph.TrySetNodePath(second, "custom", 3UL), Is.True);
            Assert.That(defaultPathGraph.GetNodePath(second), Is.EqualTo("custom"));
            Assert.That(defaultPathGraph.GetNodeInstanceIndex(second), Is.EqualTo(3UL));
        }

        [Test]
        public void ParameterEventValueEqualityAndInvalidChainIndexSyntaxAreHandledCleanly()
        {
            DspParameterEvent a = new(10L, "osc", "frequencyHz", 440f);
            DspParameterEvent b = new(10L, "osc", "frequencyHz", 440f);
            DspParameterEvent c = new(11L, "osc", "frequencyHz", 440f);
            DspParameterEvent nulls = new(0L, null, null, 0f);

            Assert.That(a.Equals(b), Is.True);
            Assert.That(a.Equals(c), Is.False);
            Assert.That(a.Equals((object)b), Is.True);
            Assert.That(a.GetHashCode(), Is.EqualTo(b.GetHashCode()));
            Assert.That(nulls.NodePath, Is.EqualTo(string.Empty));
            Assert.That(nulls.ParameterKey, Is.EqualTo(string.Empty));

            DspGraph graph = new();
            Assert.That(graph.TryAddSource(new ConstantSource(), "src", out int srcNode), Is.True);
            DspChain chain = new();
            chain.Add(new GainEffect());
            Assert.That(graph.TryAddNode(chain, "fx", out int fxNode), Is.True);
            Assert.That(graph.TryAddEdge(srcNode, fxNode), Is.True);

            DspRenderer renderer = new();
            Assert.That(renderer.TryPrepare(graph, SampleRate, 64, 1, 1UL, 128), Is.True);

            string[] badKeys = { ".gain", "0.", "abc.gain", "1.gain", "999999999999.gain" };
            foreach (string badKey in badKeys)
            {
                Assert.That(renderer.TryScheduleParameter(0L, "fx", badKey, 0.5f), Is.False, $"expected invalid key '{badKey}' to be refused");
            }

            // Events at or beyond TotalFrames are accepted on the timeline and do not fire before render completes.
            Assert.That(renderer.TryScheduleParameter(128L, "src", "level", 0.9f), Is.True);
            float[] output = RenderAllInChunks(renderer, 128, 1, 64);
            Assert.That(renderer.AppliedEventCount, Is.Zero);
            Assert.That(output[127], Is.EqualTo(0.25f).Within(1e-6f));
        }

        [Test]
        public void AmbiguousMultiSinkUnpreparedGraphIsRefusedAndReprepareFromMismatchedGraphLayoutSucceeds()
        {
            DspGraph multiSink = new();
            Assert.That(multiSink.TryAddSource(new ConstantSource(), "a", out _), Is.True);
            Assert.That(multiSink.TryAddSource(new ConstantSource(), "b", out _), Is.True);

            DspRenderer renderer = new();
            Assert.That(renderer.TryPrepare(multiSink, SampleRate, 64, 1, 1UL, 128, out string error), Is.False);
            Assert.That(string.IsNullOrEmpty(error), Is.False);

            // Graph initially prepared at 44.1 kHz / 64 frames / mono must cleanly re-prepare at 48 kHz / 256 / stereo.
            DspGraph preparedGraph = BuildImpactSynthGraph(out int outNode);
            Assert.That(preparedGraph.TryPrepare(44_100, 64, 1, outNode), Is.True);
            Assert.That(renderer.TryPrepare(preparedGraph, SampleRate, 256, 2, 77UL, 512, out string reprepareError), Is.True, reprepareError);
            Assert.That(preparedGraph.SampleRate, Is.EqualTo(SampleRate));
            Assert.That(preparedGraph.Channels, Is.EqualTo(2));
            Assert.That(preparedGraph.MaxBlockSize, Is.EqualTo(256));
        }

        [Test]
        public void ImpactSourcesAndFilterExposeParameterRoundTripsAndRejectInvalidInputs()
        {
            DspAdEnvelope env = new();
            Assert.That(env.TrySetParameter("attackSeconds", 0.02f), Is.True);
            Assert.That(env.TrySetParameter("decaySeconds", 0.4f), Is.True);
            Assert.That(env.TryGetParameter("attackSeconds", out float atk), Is.True);
            Assert.That(env.TryGetParameter("decaySeconds", out float dec), Is.True);
            Assert.That(atk, Is.EqualTo(0.02f).Within(1e-6f));
            Assert.That(dec, Is.EqualTo(0.4f).Within(1e-6f));
            Assert.That(env.TrySetParameter("trigger", 1f), Is.True);
            Assert.That(env.IsActive, Is.True);
            Assert.That(env.TryGetParameter("trigger", out _), Is.False);
            Assert.That(env.TrySetParameter("attackSeconds", float.NaN), Is.False);
            Assert.That(env.TrySetParameter("unknown", 1f), Is.False);

            DspNoise noise = new();
            Assert.That(noise.TrySetParameter("gain", 0.35f), Is.True);
            Assert.That(noise.TryGetParameter("gain", out float noiseGain), Is.True);
            Assert.That(noiseGain, Is.EqualTo(0.35f).Within(1e-6f));
            Assert.That(noise.TrySetParameter("unknown", 1f), Is.False);

            DspPolyBlepOscillator osc = new();
            Assert.That(osc.TrySetParameter("frequencyHz", 880f), Is.True);
            Assert.That(osc.TrySetParameter("pulseWidth", 0.25f), Is.True);
            Assert.That(osc.TrySetParameter("gain", 0.6f), Is.True);
            Assert.That(osc.TryGetParameter("frequencyHz", out float freq), Is.True);
            Assert.That(osc.TryGetParameter("pulseWidth", out float pw), Is.True);
            Assert.That(osc.TryGetParameter("gain", out float oscGain), Is.True);
            Assert.That(freq, Is.EqualTo(880f).Within(1e-6f));
            Assert.That(pw, Is.EqualTo(0.25f).Within(1e-6f));
            Assert.That(oscGain, Is.EqualTo(0.6f).Within(1e-6f));

            DspResonatorBank res = new();
            Assert.That(res.TrySetParameter("baseFrequencyHz", 310f), Is.True);
            Assert.That(res.TrySetParameter("decaySeconds", 0.8f), Is.True);
            Assert.That(res.TrySetParameter("brightnessTilt", -0.25f), Is.True);
            Assert.That(res.TrySetParameter("dampingSpread", 0.5f), Is.True);
            Assert.That(res.TrySetParameter("excitationDurationSeconds", 0.01f), Is.True);
            Assert.That(res.TrySetParameter("velocity", 0.7f), Is.True);
            Assert.That(res.TryGetParameter("baseFrequencyHz", out float resFreq), Is.True);
            Assert.That(res.TryGetParameter("decaySeconds", out float resDecay), Is.True);
            Assert.That(res.TryGetParameter("brightnessTilt", out float tilt), Is.True);
            Assert.That(res.TryGetParameter("dampingSpread", out float spread), Is.True);
            Assert.That(res.TryGetParameter("excitationDurationSeconds", out float exc), Is.True);
            Assert.That(res.TryGetParameter("velocity", out float vel), Is.True);
            Assert.That(resFreq, Is.EqualTo(310f).Within(1e-6f));
            Assert.That(resDecay, Is.EqualTo(0.8f).Within(1e-6f));
            Assert.That(tilt, Is.EqualTo(-0.25f).Within(1e-6f));
            Assert.That(spread, Is.EqualTo(0.5f).Within(1e-6f));
            Assert.That(exc, Is.EqualTo(0.01f).Within(1e-6f));
            Assert.That(vel, Is.EqualTo(0.7f).Within(1e-6f));
            Assert.That(res.TrySetParameter("trigger", 0.75f), Is.True);
            Assert.That(res.IsActive, Is.True);
            Assert.That(res.TryGetParameter("trigger", out _), Is.False);

            DspFilter filter = new();
            Assert.That(filter.TrySetParameter("frequencyHz", 2_500f), Is.True);
            Assert.That(filter.TrySetParameter("quality", 1.8f), Is.True);
            Assert.That(filter.TrySetParameter("peakDecibels", 6f), Is.True);
            Assert.That(filter.TryGetParameter("frequencyHz", out float fHz), Is.True);
            Assert.That(filter.TryGetParameter("quality", out float q), Is.True);
            Assert.That(filter.TryGetParameter("peakDecibels", out float pk), Is.True);
            Assert.That(fHz, Is.EqualTo(2_500f).Within(1e-6f));
            Assert.That(q, Is.EqualTo(1.8f).Within(1e-6f));
            Assert.That(pk, Is.EqualTo(6f).Within(1e-6f));
        }

        [Test]
        public void TrySoloPreservesNodePathsAndInstanceIndices()
        {
            DspGraph graph = new();
            Assert.That(graph.TryAddSource(new ConstantSource(), "drop/me", out int dropped, 1UL), Is.True);
            Assert.That(graph.TryAddSource(new ConstantSource(), "keep/src", out int keptSrc, 2UL), Is.True);
            Assert.That(graph.TryAddNode(new DspChain(), "keep/out", out int keptOut, 3UL), Is.True);
            Assert.That(graph.TryAddEdge(dropped, keptOut), Is.True);
            Assert.That(graph.TryAddEdge(keptSrc, keptOut), Is.True);

            Assert.That(graph.TrySolo(-1, keptOut, keptSrc, out int soloInput, out int soloOutput), Is.True);
            Assert.That(soloInput, Is.EqualTo(-1));
            Assert.That(graph.TryFindNode("drop/me", out _), Is.False);
            Assert.That(graph.TryFindNode("keep/src", out int newSrc), Is.True);
            Assert.That(graph.TryFindNode("keep/out", out int newOut), Is.True);
            Assert.That(newOut, Is.EqualTo(soloOutput));
            Assert.That(graph.GetNodeInstanceIndex(newSrc), Is.EqualTo(2UL));
            Assert.That(graph.GetNodeInstanceIndex(newOut), Is.EqualTo(3UL));
        }

        [Test]
        public void TrySoloPreservesUnnamedNodePathsAndAvoidsCollisionWithExplicitZeroPath()
        {
            DspGraph graph = new();
            Assert.That(graph.TryAddSource(new ConstantSource(), "a", out int dropped), Is.True);
            Assert.That(graph.TryAddSource(new ConstantSource(), out int unnamed), Is.True);
            Assert.That(graph.TryAddNode(new DspChain(), "0", out int explicitZero), Is.True);
            Assert.That(graph.TryAddEdge(dropped, explicitZero), Is.True);
            Assert.That(graph.TryAddEdge(unnamed, explicitZero), Is.True);

            Assert.That(graph.TrySolo(-1, explicitZero, unnamed, out int soloInput, out int soloOutput), Is.True);
            Assert.That(soloInput, Is.EqualTo(-1));
            Assert.That(graph.NodeCount, Is.EqualTo(2));
            Assert.That(graph.TryFindNode("1", out int foundUnnamed), Is.True);
            Assert.That(graph.TryFindNode("0", out int foundZero), Is.True);
            Assert.That(foundUnnamed, Is.Not.EqualTo(foundZero));
            Assert.That(foundZero, Is.EqualTo(soloOutput));
        }

        [Test]
        public void MixedUnindexedAndIndexedChainKeysRestoreOriginalBaselineOnReset()
        {
            const int TotalFrames = 256;
            DspGraph graph = new();
            DspPolyBlepOscillator osc = new() { Waveform = DspWaveform.Saw, FrequencyHz = 220f };
            Assert.That(graph.TryAddSource(osc, "osc", out int oscNode), Is.True);

            DspChain chain = new();
            chain.Add(new GainEffect { Gain = 0.8f });
            chain.Add(new DspFilter { Mode = DspFilterMode.LowPass, FrequencyHz = 1_000f });
            Assert.That(graph.TryAddNode(chain, "fx", out int fxNode), Is.True);
            Assert.That(graph.TryAddEdge(oscNode, fxNode), Is.True);

            DspRenderer renderer = new();
            Assert.That(renderer.TryPrepare(graph, SampleRate, 64, 1, 7UL, TotalFrames), Is.True);

            // Schedule unindexed key before rendering, render past frame 10, then schedule indexed key for the same effect.
            Assert.That(renderer.TryScheduleParameter(10L, "fx", "frequencyHz", 4_000f), Is.True);
            float[] firstPass = new float[TotalFrames];
            Assert.That(renderer.Render(64, firstPass, 0), Is.EqualTo(64));
            Assert.That(renderer.TryScheduleParameter(100L, "fx", "1.frequencyHz", 2_000f), Is.True);
            Assert.That(renderer.Render(TotalFrames - 64, firstPass, 64), Is.EqualTo(TotalFrames - 64));

            renderer.Reset();
            float[] resetPass = RenderAllInChunks(renderer, TotalFrames, 1, 64);

            Assert.That(ToExactBytes(resetPass), Is.EqualTo(ToExactBytes(firstPass)));
        }

        [Test]
        public void UnindexedChainKeyUpdatesAllMatchingEffectsAndRestoresAllOnReset()
        {
            const int TotalFrames = 64;
            DspGraph graph = new();
            Assert.That(graph.TryAddSource(new ConstantSource { Level = 1f }, "src", out int srcNode), Is.True);

            DspChain chain = new();
            GainEffect firstGain = new() { Gain = 1f };
            GainEffect secondGain = new() { Gain = 1f };
            chain.Add(firstGain);
            chain.Add(secondGain);
            Assert.That(graph.TryAddNode(chain, "fx", out int fxNode), Is.True);
            Assert.That(graph.TryAddEdge(srcNode, fxNode), Is.True);

            DspRenderer renderer = new();
            Assert.That(renderer.TryPrepare(graph, SampleRate, 32, 1, 1UL, TotalFrames), Is.True);
            Assert.That(renderer.TryScheduleParameter(0L, "fx", "bogus", 0.5f), Is.False);
            Assert.That(renderer.TryScheduleParameter(0L, "fx", "0.bogus", 0.5f), Is.False);
            Assert.That(renderer.TryScheduleParameter(0L, "fx", "0.   ", 0.5f), Is.False);
            Assert.That(renderer.TryScheduleParameter(16L, "fx", "gain", 0.5f), Is.True);

            float[] firstPass = RenderAllInChunks(renderer, TotalFrames, 1, 32);
            Assert.That(firstGain.Gain, Is.EqualTo(0.5f).Within(1e-6f));
            Assert.That(secondGain.Gain, Is.EqualTo(0.5f).Within(1e-6f));
            Assert.That(firstPass[15], Is.EqualTo(1f).Within(1e-6f));
            Assert.That(firstPass[16], Is.EqualTo(0.25f).Within(1e-6f));

            renderer.Reset();
            Assert.That(firstGain.Gain, Is.EqualTo(1f).Within(1e-6f));
            Assert.That(secondGain.Gain, Is.EqualTo(1f).Within(1e-6f));
            float[] resetPass = RenderAllInChunks(renderer, TotalFrames, 1, 32);
            Assert.That(ToExactBytes(resetPass), Is.EqualTo(ToExactBytes(firstPass)));
        }

        [Test]
        public void DuplicateEffectInstanceInChainDeduplicatesBaselineAcrossSlots()
        {
            const int TotalFrames = 64;
            DspGraph graph = new();
            Assert.That(graph.TryAddSource(new ConstantSource { Level = 1f }, "src", out int srcNode), Is.True);

            GainEffect sharedGain = new() { Gain = 1f };
            DspChain chain = new();
            chain.Add(sharedGain);
            chain.Add(sharedGain);
            Assert.That(graph.TryAddNode(chain, "fx", out int fxNode), Is.True);
            Assert.That(graph.TryAddEdge(srcNode, fxNode), Is.True);

            DspRenderer renderer = new();
            Assert.That(renderer.TryPrepare(graph, SampleRate, 32, 1, 1UL, TotalFrames), Is.True);
            Assert.That(renderer.TryScheduleParameter(10L, "fx", "0.gain", 0.5f), Is.True);

            float[] firstPass = new float[TotalFrames];
            Assert.That(renderer.Render(32, firstPass, 0), Is.EqualTo(32));
            Assert.That(renderer.TryScheduleParameter(50L, "fx", "1.gain", 0.25f), Is.True);
            Assert.That(renderer.Render(32, firstPass, 32), Is.EqualTo(32));

            renderer.Reset();
            Assert.That(sharedGain.Gain, Is.EqualTo(1f).Within(1e-6f), "shared effect must restore original baseline 1f");
            float[] resetPass = RenderAllInChunks(renderer, TotalFrames, 1, 32);
            Assert.That(ToExactBytes(resetPass), Is.EqualTo(ToExactBytes(firstPass)));
        }

        [Test]
        public void InvalidatingGraphAfterPrepareStopsRenderingAndOutOfRangePreparePreservesLiveGraph()
        {
            DspGraph graph = new();
            Assert.That(graph.TryAddSource(new ConstantSource { Level = 0.5f }, "src", out int srcNode), Is.True);
            Assert.That(graph.TryPrepare(SampleRate, 64, 1, srcNode), Is.True);

            // Passing out-of-range outputNode must fail without invalidating the live prepared graph.
            DspRenderer badRenderer = new();
            Assert.That(badRenderer.TryPrepare(graph, -1, 1, SampleRate, 64, 1, 1UL, 128, out string indexError), Is.False);
            Assert.That(string.IsNullOrEmpty(indexError), Is.False);
            Assert.That(graph.IsPrepared, Is.True, "rejected out-of-range prepare must not invalidate a live graph");

            DspRenderer renderer = new();
            Assert.That(renderer.TryPrepare(graph, SampleRate, 64, 1, 1UL, 128), Is.True);
            float[] output = new float[128];
            Assert.That(renderer.Render(32, output, 0), Is.EqualTo(32));
            Assert.That(renderer.IsPrepared, Is.True);

            // Mutate graph structure: renderer must immediately detect invalidation and refuse to advance.
            Assert.That(graph.TryAddSource(new ConstantSource { Level = 0.25f }, "extra", out _), Is.True);
            Assert.That(renderer.IsPrepared, Is.False);
            Assert.That(renderer.Render(32, output, 32), Is.Zero);
            Assert.That(renderer.RenderedFrames, Is.EqualTo(32));
            Assert.That(renderer.TryScheduleParameter(64L, "src", "level", 0.9f), Is.False);

            // Renaming a node path or instance index after prepare must also invalidate the renderer so stale seeds are never reused.
            DspGraph renameGraph = new();
            Assert.That(renameGraph.TryAddSource(new DspNoise(), "a", out int noiseNode), Is.True);
            DspRenderer renameRenderer = new();
            Assert.That(renameRenderer.TryPrepare(renameGraph, SampleRate, 64, 1, 77UL, 128), Is.True);
            Assert.That(renameRenderer.IsPrepared, Is.True);
            Assert.That(renameGraph.TrySetNodePath(noiseNode, "b", 1UL), Is.True);
            Assert.That(renameRenderer.IsPrepared, Is.False);
            Assert.That(renameRenderer.Render(64, output, 0), Is.Zero);
            Assert.That(renameRenderer.TryScheduleParameter(0L, "b", "gain", 0.5f), Is.False);
        }

        [Test]
        public void ExternalInputRenderRejectsPartialOverlapAndAllowsExactInPlaceAndDisjointSlices()
        {
            DspGraph graph = new();
            DspChain chain = new();
            Assert.That(graph.TryAddNode(chain, "in", out int inNode), Is.True);

            DspRenderer renderer = new();
            Assert.That(renderer.TryPrepare(graph, inNode, inNode, SampleRate, 1, 1, 1UL, 4, out _), Is.True);

            // Forward partial overlap on the same array must be rejected without touching the array or cursor.
            float[] overlap = { 1f, 2f, 3f, 0f };
            Assert.That(renderer.Render(2, overlap, 0, overlap, 1), Is.Zero);
            Assert.That(renderer.RenderedFrames, Is.Zero);
            Assert.That(overlap, Is.EqualTo(new[] { 1f, 2f, 3f, 0f }));

            // Exact in-place rendering (source == destination, equal offsets) succeeds cleanly.
            float[] inPlace = { 1f, 2f };
            Assert.That(renderer.Render(2, inPlace, 0, inPlace, 0), Is.EqualTo(2));
            Assert.That(inPlace, Is.EqualTo(new[] { 1f, 2f }));

            // Disjoint slices on the same array succeed cleanly.
            float[] disjoint = { 3f, 4f, 0f, 0f };
            Assert.That(renderer.Render(2, disjoint, 0, disjoint, 2), Is.EqualTo(2));
            Assert.That(disjoint, Is.EqualTo(new[] { 3f, 4f, 3f, 4f }));
        }

        [Test]
        public void BaselineStorageIsBoundedAcrossClearEventsCycles()
        {
            DspGraph graph = new();
            DynamicKeySource source = new();
            Assert.That(graph.TryAddSource(source, "dyn", out _), Is.True);

            DspRenderer renderer = new();
            Assert.That(renderer.TryPrepare(graph, SampleRate, 32, 1, 1UL, 64), Is.True);

            for (int index = 0; index < DspRenderer.MaximumParameterBaselines; ++index)
            {
                string key = $"k{index}";
                Assert.That(renderer.TryScheduleParameter(0L, "dyn", key, 1f), Is.True);
                renderer.ClearEvents();
            }

            // A new distinct readable key past the cap must be rejected before inserting the event.
            Assert.That(renderer.TryScheduleParameter(0L, "dyn", "overflowKey", 1f), Is.False);
            Assert.That(renderer.ScheduledEventCount, Is.Zero);

            // Reusing an already-tracked key still succeeds at the cap.
            Assert.That(renderer.TryScheduleParameter(0L, "dyn", "k0", 2f), Is.True);
            Assert.That(renderer.ScheduledEventCount, Is.EqualTo(1));
        }

        [TestCase(false, false)]
        [TestCase(false, true)]
        [TestCase(true, false)]
        [TestCase(true, true)]
        public void CallbackSchedulesStartAtTheFirstOpenFrame(bool input, bool setter)
        {
            DspGraph graph = new();
            CallbackTone tone = new();
            Assert.That(graph.TryAddSource(tone, "tone", out int node), Is.True);
            DspRenderer renderer = new();
            Assert.That(renderer.TryPrepare(graph, SampleRate, 16, 1, 3UL, 16L), Is.True);
            Assert.That(renderer.TryScheduleParameter(3, "tone", "level", 0.25f), Is.True);
            int first = setter ? 1 : 3;
            int calls = 0;
            void Schedule()
            {
                ++calls;
                tone.OnRender = null;
                tone.OnLevel = null;
                Assert.That(graph.TrySetNodePath(node, "other"), Is.False);
                Assert.That(renderer.NextSchedulableFrame, Is.EqualTo(first));
                Assert.That(renderer.TryScheduleParameter(first - 1, "tone", "level", 0f), Is.False);
                Assert.That(renderer.TrySetParameter("tone", "level", 0f), Is.False);
                Assert.That(renderer.TryScheduleParameter(first, "tone", "level", 0.625f), Is.True);
                Assert.That(renderer.TryScheduleParameter(first, "tone", "level", 0.75f), Is.True);
            }

            if (setter)
            {
                tone.OnLevel = Schedule;
                Assert.That(renderer.TryScheduleParameter(0L, "tone", "level", 1f), Is.True);
            }
            else
            {
                tone.OnRender = Schedule;
            }

            float[] samples = new float[16];
            Assert.That(input ? renderer.Render(16, samples, 0, samples, 0) : renderer.Render(16, samples, 0), Is.EqualTo(16));
            Assert.That(calls, Is.EqualTo(1));
            int sampleCount = samples.Length;
            for (int frame = 0; frame < sampleCount; ++frame)
            {
                float expected =
                    frame < first ? 1f
                    : setter && 3 <= frame ? 0.25f
                    : 0.75f;
                Assert.That(samples[frame], Is.EqualTo(expected));
            }

            Assert.That(renderer.AppliedEventCount, Is.EqualTo(renderer.ScheduledEventCount));
            Assert.That(graph.TrySetNodePath(node, "after"), Is.True);
        }

        [Test]
        public void LiveSchedulesStartAfterTheBufferedBlock()
        {
            DspGraph graph = new();
            CallbackTone tone = new();
            Assert.That(graph.TryAddSource(tone, "tone", out _), Is.True);
            DspLiveGraphProducer producer = new();
            Assert.That(producer.NextSchedulableFrame, Is.Zero);
            Assert.That(producer.TryPrepare(graph, SampleRate, 16, 1, 3UL, 32L), Is.True);

            float[] samples = new float[16];
            producer.Render(samples, 1, 1, 0);
            Assert.That(producer.RenderedFrames, Is.EqualTo(1));
            Assert.That(producer.NextSchedulableFrame, Is.EqualTo(16));
            Assert.That(producer.TryScheduleParameter(producer.RenderedFrames, "tone", "level", 0.5f), Is.False);
            Assert.That(producer.TryScheduleParameter(producer.NextSchedulableFrame, "tone", "level", 0.5f), Is.True);
            producer.Render(samples, 16, 1, 1);
            Assert.That(samples[14], Is.EqualTo(1f));
            Assert.That(samples[15], Is.EqualTo(0.5f));
            producer.Reset();
            Assert.That(producer.NextSchedulableFrame, Is.Zero);
        }

        [Test]
        public void AScheduleReservesTheLastSlotBeforeCallingTheGetter()
        {
            DspGraph graph = new();
            CallbackTone tone = new();
            Assert.That(graph.TryAddSource(tone, "tone", out _), Is.True);
            DspRenderer renderer = new();
            Assert.That(renderer.TryPrepare(graph, SampleRate, 32, 1, 3UL, 32L), Is.True);
            int count = 0;
            while (count < DspRenderer.MaximumScheduledEvents - 1 && renderer.TryScheduleParameter(0L, "tone", "level", 0f))
            {
                ++count;
            }

            Assert.That(count, Is.EqualTo(DspRenderer.MaximumScheduledEvents - 1));
            tone.OnLookup = () =>
            {
                tone.OnLookup = null;
                Assert.That(renderer.TryScheduleParameter(1L, "tone", "level", 1f), Is.False);
            };
            Assert.That(renderer.TryScheduleParameter(0L, "tone", "extra", 0.5f), Is.True);
            Assert.That(renderer.ScheduledEventCount, Is.EqualTo(DspRenderer.MaximumScheduledEvents));
            float[] samples = new float[2];
            Assert.That(renderer.Render(2, samples, 0), Is.EqualTo(2));
            Assert.That(samples, Is.All.EqualTo(0.5f));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void AThrowReopensTheUnwrittenFrame(bool setter)
        {
            DspGraph graph = new();
            CallbackTone tone = new();
            Assert.That(graph.TryAddSource(tone, "tone", out _), Is.True);
            DspRenderer renderer = new();
            Assert.That(renderer.TryPrepare(graph, SampleRate, 32, 1, 3UL, 32L), Is.True);
            Assert.That(renderer.TryScheduleParameter(0L, "tone", "level", 1f), Is.True);
            if (setter)
            {
                tone.OnLevel = () => throw new InvalidOperationException();
            }
            else
            {
                tone.OnRender = () => throw new InvalidOperationException();
            }

            float[] samples = new float[32];
            Assert.Throws<InvalidOperationException>(() => renderer.Render(32, samples, 0));
            Assert.That(renderer.GraphFrameCursor, Is.Zero);
            Assert.That(renderer.NextSchedulableFrame, Is.Zero);
            tone.OnRender = null;
            tone.OnLevel = null;
            Assert.That(renderer.TryScheduleParameter(0L, "tone", "level", 0.5f), Is.True);
            Assert.That(renderer.Render(32, samples, 0), Is.EqualTo(32));
            Assert.That(samples, Is.All.EqualTo(0.5f));
        }

        private sealed class CallbackTone : DspSource
        {
            public override string DisplayName => "Callback";
            public Action OnRender;
            public Action OnLookup;
            public Action OnLevel;

            private float _level = 1f;

            public CallbackTone()
            {
                RegisterParameter(
                    "level",
                    () => _level,
                    value =>
                    {
                        OnLevel?.Invoke();
                        _level = value;
                    }
                );
                RegisterParameter(
                    "extra",
                    () =>
                    {
                        OnLookup?.Invoke();
                        return _level;
                    },
                    value => _level = value
                );
            }

            public override void Process(float[] buffer, int offset, int count, int channels)
            {
                OnRender?.Invoke();
                for (int i = 0; i < count; ++i)
                {
                    buffer[offset + i] = _level;
                }
            }

            protected override void PrepareCore(int sampleRate, int maxBlockSize, int channels) { }
        }

        private sealed class ConstantSource : DspSource
        {
            public override string DisplayName => "Constant";

            public float Level { get; set; } = 0.25f;

            public ConstantSource()
            {
                RegisterParameter("level", () => Level, value => Level = value);
            }

            public override void Process(float[] buffer, int offset, int count, int channels)
            {
                float level = Level;
                for (int sample = 0; sample < count; ++sample)
                {
                    buffer[offset + sample] = level;
                }
            }

            protected override void PrepareCore(int sampleRate, int maxBlockSize, int channels) { }
        }

        private sealed class GainEffect : DspEffect
        {
            public override string DisplayName => "Gain";

            public float Gain { get; set; } = 1f;

            public GainEffect()
            {
                RegisterParameter("gain", () => Gain, value => Gain = value);
            }

            public override void Process(float[] buffer, int offset, int count, int channels)
            {
                float gain = Gain;
                for (int sample = 0; sample < count; ++sample)
                {
                    buffer[offset + sample] *= gain;
                }
            }

            protected override void PrepareCore(int sampleRate, int maxBlockSize, int channels) { }
        }

        private sealed class DynamicKeySource : DspSource
        {
            public override string DisplayName => "Dynamic";

            public override bool SupportsParameter(string parameterKey)
            {
                return !string.IsNullOrWhiteSpace(parameterKey);
            }

            public override bool TrySetParameter(string parameterKey, float value)
            {
                return !string.IsNullOrWhiteSpace(parameterKey) && AudioMath.IsFinite(value);
            }

            public override bool TryGetParameter(string parameterKey, out float value)
            {
                value = 0f;
                return !string.IsNullOrWhiteSpace(parameterKey);
            }

            public override void Process(float[] buffer, int offset, int count, int channels)
            {
                Array.Clear(buffer, offset, count);
            }

            protected override void PrepareCore(int sampleRate, int maxBlockSize, int channels) { }
        }
    }
}
