namespace WallstopStudios.DxAudio.Tests
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using NUnit.Framework;
    using WallstopStudios.DxAudio.Editor;

    /// <summary>
    /// A DSP chain and a DSP graph run on the audio thread, so neither may allocate per block (DxAudio#27, DxAudio#69,
    /// DxAudio#78). Runs on .NET only: <c>GC.GetAllocatedBytesForCurrentThread</c> is not something every Unity runtime
    /// offers.
    /// </summary>
    public sealed class DspAllocationTests
    {
        private const int SampleRate = 48_000;
        private const int BlockFrames = 256;
        private const int Channels = 2;
        private const int Blocks = 10_000;

        private static int AddNode(DspGraph graph, DspChain chain)
        {
            if (!graph.TryAddNode(chain, out int index))
            {
                throw new AssertionException("The graph fixture could not add a node.");
            }

            return index;
        }

        private static DspAuditionProcessor.Revision FullGraphRevision(int number, int blockFrames)
        {
            DspGraph graph = new();
            for (int index = 0; index < DspGraph.MaximumNodes; ++index)
            {
                DspChain chain = new();
                chain.Add(
                    new DspFilter
                    {
                        Mode = DspFilterMode.Bell,
                        FrequencyHz = 1_200f,
                        PeakDecibels = number % 2 == 0 ? 4f : 5f,
                    }
                );
                chain.Add(new DspCompressor());
                chain.Add(new DspLimiter { LookaheadSeconds = 0f });
                Assert.That(graph.TryAddNode(chain, out _), Is.True);
            }

            for (int distance = 1; graph.EdgeCount < DspGraph.MaximumEdges; ++distance)
            {
                for (int index = 0; index + distance < graph.NodeCount && graph.EdgeCount < DspGraph.MaximumEdges; ++index)
                {
                    Assert.That(graph.TryAddEdge(index, index + distance), Is.True);
                }
            }

            Assert.That(graph.TryPrepare(SampleRate, blockFrames, Channels, 0, graph.NodeCount - 1), Is.True);
            DspAuditionProcessor.Path[] shapes = { null, new DspAuditionProcessor.Path(blockFrames, Channels, null, graph) };
            return new DspAuditionProcessor.Revision(number, shapes);
        }

        private static long AllocatedBy(DspChain chain, float[] block)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int pass = 0; pass < Blocks; ++pass)
            {
                chain.Process(block, 0, block.Length, Channels);
            }

            return GC.GetAllocatedBytesForCurrentThread() - before;
        }

        private static float[] Sine()
        {
            float[] block = new float[BlockFrames * Channels];
            for (int frame = 0, blockLength = block.Length; frame < blockLength; ++frame)
            {
                block[frame] = (float)Math.Sin((2 * Math.PI * 1_000 * frame) / SampleRate);
            }

            return block;
        }

        [Test]
        public void AChainOfEveryEffectDoesNotAllocatePerBlock()
        {
            DspChain chain = new();
            chain.Add(new DspLimiter());
            chain.Add(new DspCompressor());
            chain.Add(new DspDistortion { Drive = 6f });
            chain.Add(new DspBitCrusher { Bits = 6, RateReduction = 2 });
            chain.Add(new DspPitchShifter { Semitones = 7f });
            chain.Add(new DspDelay());
            chain.Add(
                new DspFilter
                {
                    // The bell is the one mode that takes a square root each frame, so the probe must run it.
                    Mode = DspFilterMode.Bell,
                    FrequencyHz = 1_200f,
                    Quality = 2f,
                    PeakDecibels = 12f,
                }
            );
            chain.TryPrepare(SampleRate, BlockFrames, Channels);

            float[] block = Sine();
            chain.Process(block, 0, block.Length, Channels);

            long allocated = AllocatedBy(chain, block);
            Assert.That(allocated, Is.Zero, $"{Blocks} blocks through the effect chain allocated {allocated} bytes");
        }

        [Test]
        public void AGraphOfEveryEffectDoesNotAllocatePerBlock()
        {
            DspChain shifterBranch = new();
            shifterBranch.Add(new DspPitchShifter { Semitones = 7f });
            DspChain dynamicsBranch = new();
            dynamicsBranch.Add(new DspCompressor());
            dynamicsBranch.Add(new DspLimiter());
            dynamicsBranch.Add(new DspBitCrusher { Bits = 6, RateReduction = 2 });

            DspGraph graph = new();
            int input = AddNode(graph, new DspChain());
            int left = AddNode(graph, shifterBranch);
            int right = AddNode(graph, dynamicsBranch);
            int output = AddNode(graph, new DspChain());
            _ = graph.TryAddEdge(input, left);
            _ = graph.TryAddEdge(input, right);
            _ = graph.TryAddEdge(left, output);
            _ = graph.TryAddEdge(right, output);
            Assert.That(graph.TryPrepare(SampleRate, BlockFrames, Channels, input, output), Is.True);

            float[] block = Sine();
            graph.Process(block, 0, block.Length, Channels);

            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int pass = 0; pass < Blocks; ++pass)
            {
                graph.Process(block, 0, block.Length, Channels);
            }

            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.That(allocated, Is.Zero, $"{Blocks} blocks through two branches allocated {allocated} bytes");
        }

        [Test]
        public void FullGraphAuditionSwapsWithoutAllocatingOnTheCallback()
        {
            const int PreviewFrames = 1_024;
            const int Warmup = 32;
            const int Samples = 120;
            DspAuditionProcessor processor = new(SampleRate, PreviewFrames, Channels);
            float[] input = new float[PreviewFrames * Channels];
            float[] block = new float[input.Length];
            for (int index = 0, inputLength = input.Length; index < inputLength; ++index)
            {
                input[index] = 0.05f * (float)Math.Sin(2d * Math.PI * 1_000 * (index / Channels) / SampleRate);
            }

            for (int index = 0; index < Warmup; ++index)
            {
                processor.Publish(FullGraphRevision(index + 1, PreviewFrames));
                Array.Copy(input, block, input.Length);
                processor.Process(block, Channels);
            }

            GC.Collect(2, GCCollectionMode.Forced, blocking: true);
            GC.WaitForPendingFinalizers();
            GC.Collect(2, GCCollectionMode.Forced, blocking: true);
            long[] times = new long[Samples];
            long allocated = 0;
            for (int index = 0; index < Samples; ++index)
            {
                processor.Publish(FullGraphRevision(Warmup + index + 1, PreviewFrames));
                Array.Copy(input, block, input.Length);
                long start = Stopwatch.GetTimestamp();
                long before = GC.GetAllocatedBytesForCurrentThread();
                processor.Process(block, Channels);
                allocated += GC.GetAllocatedBytesForCurrentThread() - before;
                times[index] = Stopwatch.GetTimestamp() - start;
            }

            long controlStart = GC.GetAllocatedBytesForCurrentThread();
            GC.KeepAlive(new byte[32]);
            long control = GC.GetAllocatedBytesForCurrentThread() - controlStart;
            Assert.That(control, Is.GreaterThanOrEqualTo(32), "the allocation probe must detect a planted array");
            Assert.That(allocated, Is.Zero, "the audition callback must allocate nothing during a graph swap");
            Assert.That(processor.ActiveRevision, Is.EqualTo(Warmup + Samples));

            Array.Sort(times);
            double tickMilliseconds = 1_000d / Stopwatch.Frequency;
            double p50 = times[Samples / 2] * tickMilliseconds;
            double p95 = times[(int)Math.Ceiling(Samples * 0.95d) - 1] * tickMilliseconds;
            TestContext.Out.WriteLine(
                $"{Samples} warmed swaps at {SampleRate} Hz, {Channels} channels, {PreviewFrames} frames: "
                    + $"p50 {p50:F3} ms, p95 {p95:F3} ms, callback allocations {allocated} bytes, planted allocation {control} bytes."
            );
        }

        [Test]
        public void AllImpactSourcesAndSourceGraphAllocateNothingPerBlock()
        {
            DspAdEnvelope envelope = new()
            {
                Curve = DspEnvelopeCurve.Exponential,
                AttackSeconds = 0.005f,
                DecaySeconds = 0.25f,
            };
            DspNoise whiteNoise = new() { Color = DspNoiseColor.White };
            whiteNoise.SetSeed(1UL);
            DspNoise pinkNoise = new() { Color = DspNoiseColor.Pink };
            pinkNoise.SetSeed(2UL);
            DspPolyBlepOscillator oscillator = new()
            {
                Waveform = DspWaveform.Saw,
                FrequencyHz = 440f,
                PulseWidth = 0.3f,
            };
            DspResonatorBank resonator = new()
            {
                RatioSet = DspResonatorRatioSet.Metal,
                ModeCount = DspResonatorBank.MaximumModeCount,
                BaseFrequencyHz = 260f,
                DecaySeconds = 0.5f,
                Excitation = DspResonatorExcitation.NoiseBurst,
            };
            resonator.SetSeed(3UL);

            Assert.That(envelope.TryPrepare(SampleRate, BlockFrames, Channels), Is.True);
            Assert.That(whiteNoise.TryPrepare(SampleRate, BlockFrames, Channels), Is.True);
            Assert.That(pinkNoise.TryPrepare(SampleRate, BlockFrames, Channels), Is.True);
            Assert.That(oscillator.TryPrepare(SampleRate, BlockFrames, Channels), Is.True);
            Assert.That(resonator.TryPrepare(SampleRate, BlockFrames, Channels), Is.True);

            DspGraph sourceGraph = new();
            DspResonatorBank graphResonator = new() { ModeCount = 12, RatioSet = DspResonatorRatioSet.Stretched };
            graphResonator.SetSeed(4UL);
            DspNoise graphNoise = new() { Color = DspNoiseColor.Pink };
            graphNoise.SetSeed(5UL);
            Assert.That(sourceGraph.TryAddSource(graphResonator, out int resNode), Is.True);
            Assert.That(sourceGraph.TryAddSource(graphNoise, out int noiseNode), Is.True);
            DspChain outputChain = new();
            outputChain.Add(new DspFilter { Mode = DspFilterMode.LowPass, FrequencyHz = 4000f });
            int outNode = AddNode(sourceGraph, outputChain);
            Assert.That(sourceGraph.TryAddEdge(resNode, outNode), Is.True);
            Assert.That(sourceGraph.TryAddEdge(noiseNode, outNode), Is.True);
            Assert.That(sourceGraph.TryPrepare(SampleRate, BlockFrames, Channels, outNode), Is.True);

            float[] block = new float[BlockFrames * Channels];
            DspWaveform[] waveforms = { DspWaveform.Saw, DspWaveform.Square, DspWaveform.Triangle, DspWaveform.Pulse };

            // Warm up every source and waveform path before measuring.
            for (int warmup = 0; warmup < 32; ++warmup)
            {
                envelope.Trigger(0);
                envelope.Process(block, 0, block.Length, Channels);
                whiteNoise.Process(block, 0, block.Length, Channels);
                pinkNoise.Process(block, 0, block.Length, Channels);
                oscillator.Waveform = waveforms[warmup % waveforms.Length];
                oscillator.Process(block, 0, block.Length, Channels);
                resonator.Trigger(0, 0.8f);
                resonator.Process(block, 0, block.Length, Channels);
                graphResonator.Trigger(0, 0.8f);
                sourceGraph.Process(block, 0, block.Length, Channels);
            }

            GC.Collect(2, GCCollectionMode.Forced, blocking: true);
            GC.WaitForPendingFinalizers();
            GC.Collect(2, GCCollectionMode.Forced, blocking: true);

            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int pass = 0; pass < 2_000; ++pass)
            {
                if (pass % 64 == 0)
                {
                    envelope.Trigger(0);
                    resonator.Trigger(0, 0.8f);
                    graphResonator.Trigger(0, 0.8f);
                }

                envelope.Process(block, 0, block.Length, Channels);
                whiteNoise.Process(block, 0, block.Length, Channels);
                pinkNoise.Process(block, 0, block.Length, Channels);
                oscillator.Waveform = waveforms[pass % waveforms.Length];
                oscillator.Process(block, 0, block.Length, Channels);
                resonator.Process(block, 0, block.Length, Channels);
                sourceGraph.Process(block, 0, block.Length, Channels);
            }

            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

            long controlBefore = GC.GetAllocatedBytesForCurrentThread();
            GC.KeepAlive(new byte[32]);
            long control = GC.GetAllocatedBytesForCurrentThread() - controlBefore;

            Assert.That(control, Is.GreaterThanOrEqualTo(32L), "the allocation probe must detect a planted array");
            Assert.That(allocated, Is.Zero, $"2000 blocks across all R3 sources and source graph allocated {allocated} bytes");

            // Re-preparing with an unchanged channel count reuses pre-existing internal buffers without reallocating.
            long reprepareBefore = GC.GetAllocatedBytesForCurrentThread();
            bool reprepareOk = true;
            for (int pass = 0; pass < 128; ++pass)
            {
                bool noiseReady = pinkNoise.TryPrepare(SampleRate, BlockFrames, Channels);
                bool oscReady = oscillator.TryPrepare(SampleRate, BlockFrames, Channels);
                bool resReady = resonator.TryPrepare(SampleRate, BlockFrames, Channels);
                bool envReady = envelope.TryPrepare(SampleRate, BlockFrames, Channels);
                reprepareOk = reprepareOk && noiseReady && oscReady && resReady && envReady;
            }

            long reprepareAllocated = GC.GetAllocatedBytesForCurrentThread() - reprepareBefore;
            Assert.That(reprepareOk, Is.True);
            Assert.That(reprepareAllocated, Is.Zero, $"re-preparing with unchanged layout allocated {reprepareAllocated} bytes");
        }

        [Test]
        public void OfflineRendererAllocatesNothingDuringRenderAndReset()
        {
            const int TotalFrames = 2_048;

            DspGraph graph = new();
            DspResonatorBank resonator = new()
            {
                RatioSet = DspResonatorRatioSet.Metal,
                ModeCount = 8,
                BaseFrequencyHz = 240f,
                DecaySeconds = 0.35f,
                Excitation = DspResonatorExcitation.NoiseBurst,
            };
            DspNoise noise = new() { Color = DspNoiseColor.Pink, Gain = 0.2f };
            DspPolyBlepOscillator oscillator = new()
            {
                Waveform = DspWaveform.Saw,
                FrequencyHz = 220f,
                Gain = 0.2f,
            };
            Assert.That(graph.TryAddSource(resonator, "hit", out int hitNode), Is.True);
            Assert.That(graph.TryAddSource(noise, "bed", out int noiseNode), Is.True);
            Assert.That(graph.TryAddSource(oscillator, "osc", out int oscNode), Is.True);
            DspChain filterChain = new();
            filterChain.Add(new DspFilter { Mode = DspFilterMode.LowPass, FrequencyHz = 1_200f });
            Assert.That(graph.TryAddNode(filterChain, "filter", out int filterNode), Is.True);
            Assert.That(graph.TryAddEdge(hitNode, filterNode), Is.True);
            Assert.That(graph.TryAddEdge(noiseNode, filterNode), Is.True);
            Assert.That(graph.TryAddEdge(oscNode, filterNode), Is.True);

            DspRenderer renderer = new();
            Assert.That(renderer.TryPrepare(graph, SampleRate, BlockFrames, Channels, 42UL, TotalFrames), Is.True);
            Assert.That(renderer.TryScheduleParameter(0L, "hit", "trigger", 0.9f), Is.True);
            Assert.That(renderer.TryScheduleParameter(37L, "filter", "frequencyHz", 4_200f), Is.True);
            Assert.That(renderer.TryScheduleParameter(513L, "osc", "frequencyHz", 440f), Is.True);
            Assert.That(renderer.TryScheduleParameter(1_025L, "bed", "gain", 0.05f), Is.True);

            float[] chunk = new float[113 * Channels];

            // Warm up full render + reset passes before measuring.
            for (int warmup = 0; warmup < 8; ++warmup)
            {
                renderer.Reset();
                while (!renderer.IsComplete)
                {
                    int wrote = renderer.Render(113, chunk, 0);
                    Assert.That(0 < wrote, Is.True, "warmup Render must make progress");
                }
            }

            GC.Collect(2, GCCollectionMode.Forced, blocking: true);
            GC.WaitForPendingFinalizers();
            GC.Collect(2, GCCollectionMode.Forced, blocking: true);

            long before = GC.GetAllocatedBytesForCurrentThread();
            long renderedTotal = 0L;
            bool stalled = false;
            for (int pass = 0; pass < 128 && !stalled; ++pass)
            {
                renderer.Reset();
                while (!renderer.IsComplete)
                {
                    int wrote = renderer.Render(113, chunk, 0);
                    if (wrote <= 0)
                    {
                        stalled = true;
                        break;
                    }

                    renderedTotal += wrote;
                }
            }

            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

            long controlBefore = GC.GetAllocatedBytesForCurrentThread();
            GC.KeepAlive(new byte[32]);
            long control = GC.GetAllocatedBytesForCurrentThread() - controlBefore;

            Assert.That(stalled, Is.False, "measured Render stalled before completion");
            Assert.That(renderedTotal, Is.EqualTo(128L * TotalFrames));
            Assert.That(control, Is.GreaterThanOrEqualTo(32L), "the allocation probe must detect a planted array");
            Assert.That(allocated, Is.Zero, $"128 full render-and-reset passes allocated {allocated} bytes");

            // Also verify the 5-argument external-input Render overload allocates nothing once prepared.
            DspGraph inputGraph = new();
            DspChain inputChain = new();
            inputChain.Add(new DspFilter { Mode = DspFilterMode.LowPass, FrequencyHz = 1_000f });
            Assert.That(inputGraph.TryAddNode(inputChain, "in", out int inNode), Is.True);
            DspRenderer inputRenderer = new();
            Assert.That(inputRenderer.TryPrepare(inputGraph, inNode, inNode, SampleRate, BlockFrames, Channels, 9UL, TotalFrames, out _), Is.True);
            Assert.That(inputRenderer.TryScheduleParameter(200L, "in", "frequencyHz", 4_000f), Is.True);
            float[] sourceChunk = new float[113 * Channels];
            for (int warmup = 0; warmup < 8; ++warmup)
            {
                inputRenderer.Reset();
                while (!inputRenderer.IsComplete)
                {
                    int wrote = inputRenderer.Render(113, sourceChunk, 0, chunk, 0);
                    Assert.That(0 < wrote, Is.True, "warmup external-input Render must make progress");
                }
            }

            long inputBefore = GC.GetAllocatedBytesForCurrentThread();
            long inputRenderedTotal = 0L;
            bool inputStalled = false;
            for (int pass = 0; pass < 128 && !inputStalled; ++pass)
            {
                inputRenderer.Reset();
                while (!inputRenderer.IsComplete)
                {
                    int wrote = inputRenderer.Render(113, sourceChunk, 0, chunk, 0);
                    if (wrote <= 0)
                    {
                        inputStalled = true;
                        break;
                    }

                    inputRenderedTotal += wrote;
                }
            }

            long inputAllocated = GC.GetAllocatedBytesForCurrentThread() - inputBefore;
            Assert.That(inputStalled, Is.False, "measured external-input Render stalled before completion");
            Assert.That(inputRenderedTotal, Is.EqualTo(128L * TotalFrames));
            Assert.That(inputAllocated, Is.Zero, $"128 external-input render-and-reset passes allocated {inputAllocated} bytes");
        }

        [Test]
        public void WarmCacheHitsAllocateNothingWithStructKeys()
        {
            DspWarmCache<WarmKey, string> cache = new(budgetBytes: 1_024L);
            WarmKey first = new(1, 100UL);
            WarmKey second = new(2, 200UL);
            Assert.That(cache.TryPut(in first, "clip-a", 128L), Is.True);
            Assert.That(cache.TryPut(in second, "clip-b", 128L), Is.True);

            for (int warmup = 0; warmup < 64; ++warmup)
            {
                Assert.That(cache.TryGet(in first, out _), Is.True);
                Assert.That(cache.TryGet(in second, out _), Is.True);
            }

            GC.Collect(2, GCCollectionMode.Forced, blocking: true);
            long before = GC.GetAllocatedBytesForCurrentThread();
            int hits = 0;
            for (int iteration = 0; iteration < Blocks; ++iteration)
            {
                if (cache.TryGet(in first, out string firstClip) && firstClip != null)
                {
                    ++hits;
                }

                if (cache.TryGet(in second, out string secondClip) && secondClip != null)
                {
                    ++hits;
                }
            }

            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

            long controlBefore = GC.GetAllocatedBytesForCurrentThread();
            GC.KeepAlive(new byte[32]);
            long control = GC.GetAllocatedBytesForCurrentThread() - controlBefore;

            Assert.That(hits, Is.EqualTo(Blocks * 2));
            Assert.That(control, Is.GreaterThanOrEqualTo(32L), "the allocation probe must detect a planted array");
            Assert.That(allocated, Is.Zero, $"{Blocks * 2} warm cache hits allocated {allocated} bytes");
        }

        [Test]
        public void AsDxAudioEnumerableAllocatesNothingAcrossListArrayAndFallback()
        {
            IReadOnlyList<int> list = new List<int> { 1, 2, 3, 4 };
            IReadOnlyList<int> array = new[] { 5, 6, 7, 8 };
            IReadOnlyList<int> custom = new System.Collections.ObjectModel.ReadOnlyCollection<int>(new[] { 9, 10, 11, 12 });

            int warmupSum = 0;
            for (int iteration = 0; iteration < 16; ++iteration)
            {
                foreach (int value in list.AsDxAudioEnumerable())
                {
                    warmupSum += value;
                }

                foreach (int value in array.AsDxAudioEnumerable())
                {
                    warmupSum += value;
                }

                foreach (int value in custom.AsDxAudioEnumerable())
                {
                    warmupSum += value;
                }
            }

            GC.Collect(2, GCCollectionMode.Forced, blocking: true);
            GC.WaitForPendingFinalizers();
            GC.Collect(2, GCCollectionMode.Forced, blocking: true);

            long before = GC.GetAllocatedBytesForCurrentThread();
            int total = 0;
            for (int iteration = 0; iteration < Blocks; ++iteration)
            {
                foreach (int value in list.AsDxAudioEnumerable())
                {
                    total += value;
                }

                foreach (int value in array.AsDxAudioEnumerable())
                {
                    total += value;
                }

                foreach (int value in custom.AsDxAudioEnumerable())
                {
                    total += value;
                }
            }

            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

            long controlBefore = GC.GetAllocatedBytesForCurrentThread();
            GC.KeepAlive(new byte[32]);
            long control = GC.GetAllocatedBytesForCurrentThread() - controlBefore;

            Assert.That(warmupSum, Is.EqualTo(16 * 78));
            Assert.That(total, Is.EqualTo(Blocks * 78));
            Assert.That(control, Is.GreaterThanOrEqualTo(32L), "the allocation probe must detect a planted array");
            Assert.That(allocated, Is.Zero, $"AsDxAudioEnumerable allocated {allocated} bytes across {Blocks} iterations");
        }

        [Test]
        public void AllR6SourcesAllocateNothingPerBlockAndOnUnchangedReprepare()
        {
            DspKarplusString pluck = new() { FrequencyHz = 330f, DecaySeconds = 0.8f };
            DspFmBell bell = new()
            {
                BaseFrequencyHz = 440f,
                ModulatorRatio = 1.4f,
                ModulationIndex = 3f,
                DecaySeconds = 0.6f,
            };
            DspThud thud = new()
            {
                StartFrequencyHz = 220f,
                FrequencyHz = 55f,
                PitchDecaySeconds = 0.05f,
                DecaySeconds = 0.3f,
            };
            DspDust dust = new() { DensityHz = 80f, Gain = 0.8f };
            DspParticle particle = new()
            {
                BaseFrequencyHz = 1_000f,
                SpreadSemitones = 8f,
                RandomRateHz = 10f,
                DensityHz = 40f,
            };

            DspSource[] sources = { pluck, bell, thud, dust, particle };
            float[] block = new float[BlockFrames * Channels];
            foreach (DspSource source in sources)
            {
                source.SetSeed(123UL);
                Assert.That(source.TryPrepare(SampleRate, BlockFrames, Channels), Is.True);
                source.Trigger(0);
                source.Process(block, 0, block.Length, Channels);
            }

            GC.Collect(2, GCCollectionMode.Forced, blocking: true);
            GC.WaitForPendingFinalizers();
            GC.Collect(2, GCCollectionMode.Forced, blocking: true);

            const int MeasuredBlocks = 2_000;
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int iteration = 0; iteration < MeasuredBlocks; ++iteration)
            {
                if (iteration % 256 == 0)
                {
                    pluck.Trigger(0);
                    bell.Trigger(0);
                    thud.Trigger(0);
                    pluck.TrySetParameter("damping", 0.25f);
                    bell.TrySetParameter("modulationIndex", 3f);
                    thud.TrySetParameter("clickAmount", 0.2f);
                    dust.TrySetParameter("densityHz", 80f);
                    particle.TrySetParameter("baseFrequencyHz", 1_000f);
                }

                foreach (DspSource source in sources)
                {
                    source.Process(block, 0, block.Length, Channels);
                }
            }

            long processAllocated = GC.GetAllocatedBytesForCurrentThread() - before;

            bool allPrepared = true;
            long reprepareBefore = GC.GetAllocatedBytesForCurrentThread();
            for (int iteration = 0; iteration < 128; ++iteration)
            {
                foreach (DspSource source in sources)
                {
                    if (!source.TryPrepare(SampleRate, BlockFrames, Channels))
                    {
                        allPrepared = false;
                    }
                }
            }

            long reprepareAllocated = GC.GetAllocatedBytesForCurrentThread() - reprepareBefore;
            Assert.That(allPrepared, Is.True);

            long controlBefore = GC.GetAllocatedBytesForCurrentThread();
            GC.KeepAlive(new byte[32]);
            long control = GC.GetAllocatedBytesForCurrentThread() - controlBefore;

            Assert.That(control, Is.GreaterThanOrEqualTo(32L), "the allocation probe must detect a planted array");
            Assert.That(processAllocated, Is.Zero, $"R6 sources allocated {processAllocated} bytes across {MeasuredBlocks} blocks");
            Assert.That(reprepareAllocated, Is.Zero, $"R6 unchanged re-prepare allocated {reprepareAllocated} bytes");
        }

        [Test]
        public void AllR7ModulationSourcesAndModulatedGraphAllocateNothingOnHotPath()
        {
            DspDrift drift = new()
            {
                Center = 0f,
                Speed = 1f,
                MemorySeconds = 0.5f,
                Octaves = 4,
                FractalAmount = 0.5f,
            };
            DspLfo lfo = new() { Waveform = DspLfoWaveform.Sine, FrequencyHz = 2f };
            DspSampleHold sampleHold = new() { UseRandomInput = true, RateHz = 8f };
            DspChance chance = new() { Mode = DspChanceMode.PseudoRandomDistribution, Probability = 0.25f };
            DspPick pick = new() { Temperature = 1.2f };
            float[] weights = { 0.5f, 1.2f, 2.0f, 0.8f };
            float[] values = { 100f, 400f, 1_200f, 3_600f };
            float[] scratch = new float[weights.Length];
            Assert.That(pick.TrySetChoices(weights, weights.Length, values), Is.True);

            DspSource[] sources = { drift, lfo, sampleHold, chance, pick };
            float[] block = new float[BlockFrames * Channels];
            foreach (DspSource source in sources)
            {
                source.SetSeed(99UL);
                Assert.That(source.TryPrepare(SampleRate, BlockFrames, Channels), Is.True);
                source.Trigger(0);
                source.Process(block, 0, block.Length, Channels);
            }

            DspGraph modulatedGraph = new();
            DspNoise noise = new() { Color = DspNoiseColor.Pink, Gain = 0.7f };
            noise.SetSeed(7UL);
            DspLfo graphLfo = new() { Waveform = DspLfoWaveform.Sine, FrequencyHz = 1.5f };
            DspChain filterChain = new();
            filterChain.Add(new DspFilter { Mode = DspFilterMode.LowPass, FrequencyHz = 1_000f });
            Assert.That(modulatedGraph.TryAddSource(noise, "noise", out int noiseNode), Is.True);
            Assert.That(modulatedGraph.TryAddSource(graphLfo, "lfo", out int lfoNode), Is.True);
            Assert.That(modulatedGraph.TryAddNode(filterChain, "filter", out int filterNode), Is.True);
            Assert.That(modulatedGraph.TryAddEdge(noiseNode, filterNode), Is.True);
            Assert.That(modulatedGraph.TryAddModulationEdge(lfoNode, filterNode, "frequencyHz", 1_500f, 2_000f), Is.True);
            Assert.That(modulatedGraph.TryPrepare(SampleRate, BlockFrames, Channels, filterNode), Is.True);
            modulatedGraph.Process(block, 0, block.Length, Channels);

            SfxXoshiro256StarStar pickRng = new(42UL);
            GC.Collect(2, GCCollectionMode.Forced, blocking: true);
            GC.WaitForPendingFinalizers();
            GC.Collect(2, GCCollectionMode.Forced, blocking: true);

            const int MeasuredBlocks = 2_000;
            int sinkIndex = 0;
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int iteration = 0; iteration < MeasuredBlocks; ++iteration)
            {
                if (iteration % 64 == 0)
                {
                    chance.Trigger(0);
                    pick.Trigger(0);
                    sampleHold.Trigger(0);
                    _ = lfo.TrySetParameter("frequencyHz", 2f);
                    _ = drift.TryGetParameterDescriptor("speed", out _);
                }

                foreach (DspSource source in sources)
                {
                    source.Process(block, 0, block.Length, Channels);
                }

                modulatedGraph.Process(block, 0, block.Length, Channels);
                _ = chance.Evaluate();
                sinkIndex += DspPick.PickIndex(weights, weights.Length, 1.2f, scratch, ref pickRng);
            }

            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            long controlBefore = GC.GetAllocatedBytesForCurrentThread();
            GC.KeepAlive(new byte[32]);
            long control = GC.GetAllocatedBytesForCurrentThread() - controlBefore;

            Assert.That(0 <= sinkIndex, Is.True);
            Assert.That(control, Is.GreaterThanOrEqualTo(32L), "the allocation probe must detect a planted array");
            Assert.That(allocated, Is.Zero, $"R7 modulation hot path allocated {allocated} bytes across {MeasuredBlocks} blocks");
        }

        [Test]
        public void FlattenedModuleGraphAllocatesNothingOnHotPath()
        {
            const int WarmupBlocks = 64;
            const int MeasuredBlocks = 2_000;
            const int TimingBlocks = 5_000;

            long beforeGraph = GC.GetAllocatedBytesForCurrentThread();
            DspGraph[] emptyGraphs = new DspGraph[64];
            for (int i = 0; i < 64; ++i)
            {
                emptyGraphs[i] = new DspGraph();
            }

            long emptyGraphBytes = (GC.GetAllocatedBytesForCurrentThread() - beforeGraph) / 64;
            GC.KeepAlive(emptyGraphs);

            DspModuleDefinition drumModule = CreateThreeDrumModule("Drums");
            DspModuleDefinition singleRoot = new(
                "SingleRoot",
                new[] { DspModuleNodeDefinition.ForModule("drums", drumModule) },
                Array.Empty<DspModuleEdgeDefinition>(),
                string.Empty,
                "drums"
            );

            Assert.That(DspModuleFlattener.TryFlatten(singleRoot, out DspGraph singleGraph, out DspModuleFlattenResult singleResult), Is.True);
            Assert.That(singleGraph.TryPrepare(SampleRate, 1_024, Channels, singleResult.InputNode, singleResult.OutputNode), Is.True);
            int singleBytes1024 = singleGraph.PreparedBytes;
            Assert.That(singleGraph.TryPrepare(SampleRate, BlockFrames, Channels, singleResult.InputNode, singleResult.OutputNode), Is.True);
            int singleBytes256 = singleGraph.PreparedBytes;

            float[] block = new float[BlockFrames * Channels];
            for (int w = 0; w < WarmupBlocks; ++w)
            {
                singleGraph.Process(block, 0, block.Length, Channels);
            }

            System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
            for (int pass = 0; pass < TimingBlocks; ++pass)
            {
                singleGraph.Process(block, 0, block.Length, Channels);
            }

            sw.Stop();
            double singleUsPerBlock = sw.Elapsed.TotalMilliseconds * 1_000.0 / TimingBlocks;

            GC.Collect(2, GCCollectionMode.Forced, blocking: true);
            GC.WaitForPendingFinalizers();
            GC.Collect(2, GCCollectionMode.Forced, blocking: true);

            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int pass = 0; pass < MeasuredBlocks; ++pass)
            {
                singleGraph.Process(block, 0, block.Length, Channels);
            }

            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            long controlBefore = GC.GetAllocatedBytesForCurrentThread();
            GC.KeepAlive(new byte[32]);
            long control = GC.GetAllocatedBytesForCurrentThread() - controlBefore;

            TestContext.Progress.WriteLine(
                $"[Budget {DspGraph.MaximumNodes}/{DspGraph.MaximumEdges}] emptyGraph={emptyGraphBytes} B, "
                    + $"12-node PreparedBytes(256st)={singleBytes256} B, PreparedBytes(1024st)={singleBytes1024} B, "
                    + $"12-node cpu={singleUsPerBlock:F2} us/block"
            );

            DspModuleDefinition bedRoot = new(
                "BedRoot",
                new[]
                {
                    DspModuleNodeDefinition.ForModule("drumsA", drumModule),
                    DspModuleNodeDefinition.ForModule("drumsB", drumModule),
                    DspModuleNodeDefinition.ForModule("drumsC", drumModule),
                    DspModuleNodeDefinition.ForJunction("master"),
                },
                new[]
                {
                    DspModuleEdgeDefinition.ForAudio("drumsA", "master"),
                    DspModuleEdgeDefinition.ForAudio("drumsB", "master"),
                    DspModuleEdgeDefinition.ForAudio("drumsC", "master"),
                },
                string.Empty,
                "master"
            );

            Assert.That(DspModuleFlattener.TryFlatten(bedRoot, out DspGraph bedGraph, out DspModuleFlattenResult bedResult), Is.True);
            Assert.That(bedGraph.NodeCount, Is.EqualTo(37));
            Assert.That(bedGraph.EdgeCount, Is.EqualTo(36));
            Assert.That(bedGraph.TryPrepare(SampleRate, 1_024, Channels, bedResult.InputNode, bedResult.OutputNode), Is.True);
            int bedBytes1024 = bedGraph.PreparedBytes;
            Assert.That(bedGraph.TryPrepare(SampleRate, BlockFrames, Channels, bedResult.InputNode, bedResult.OutputNode), Is.True);
            int bedBytes256 = bedGraph.PreparedBytes;

            for (int w = 0; w < WarmupBlocks; ++w)
            {
                bedGraph.Process(block, 0, block.Length, Channels);
            }

            sw.Restart();
            for (int pass = 0; pass < TimingBlocks; ++pass)
            {
                bedGraph.Process(block, 0, block.Length, Channels);
            }

            sw.Stop();
            double bedUsPerBlock = sw.Elapsed.TotalMilliseconds * 1_000.0 / TimingBlocks;

            GC.Collect(2, GCCollectionMode.Forced, blocking: true);
            GC.WaitForPendingFinalizers();
            GC.Collect(2, GCCollectionMode.Forced, blocking: true);

            long bedBefore = GC.GetAllocatedBytesForCurrentThread();
            for (int pass = 0; pass < MeasuredBlocks; ++pass)
            {
                bedGraph.Process(block, 0, block.Length, Channels);
            }

            long bedAllocated = GC.GetAllocatedBytesForCurrentThread() - bedBefore;

            TestContext.Progress.WriteLine(
                $"[Budget {DspGraph.MaximumNodes}/{DspGraph.MaximumEdges}] 37-node/36-edge bed PreparedBytes(256st)={bedBytes256} B, "
                    + $"PreparedBytes(1024st)={bedBytes1024} B, 37-node cpu={bedUsPerBlock:F2} us/block"
            );

            Assert.That(control, Is.GreaterThanOrEqualTo(32L), "the allocation probe must detect a planted array");
            Assert.That(allocated, Is.Zero, $"Flattened 12-node module graph allocated {allocated} bytes across {MeasuredBlocks} blocks");
            Assert.That(bedAllocated, Is.Zero, $"Flattened 37-node 3-module bed allocated {bedAllocated} bytes across {MeasuredBlocks} blocks");

            static DspModuleDefinition CreateThreeDrumModule(string name)
            {
                return new DspModuleDefinition(
                    name,
                    new[]
                    {
                        DspModuleNodeDefinition.ForSource("kickBody", () => new DspThud()),
                        DspModuleNodeDefinition.ForSource("kickClick", () => new DspNoise()),
                        DspModuleNodeDefinition.ForChain(
                            "kickFilter",
                            () =>
                            {
                                DspChain c = new();
                                c.Add(new DspFilter { Mode = DspFilterMode.LowPass, FrequencyHz = 180f });
                                return c;
                            }
                        ),
                        DspModuleNodeDefinition.ForJunction("kickMix"),
                        DspModuleNodeDefinition.ForSource("snareBody", () => new DspThud { StartFrequencyHz = 220f }),
                        DspModuleNodeDefinition.ForSource("snareWire", () => new DspNoise { Color = DspNoiseColor.Pink }),
                        DspModuleNodeDefinition.ForChain(
                            "snareFilter",
                            () =>
                            {
                                DspChain c = new();
                                c.Add(new DspFilter { Mode = DspFilterMode.BandPass, FrequencyHz = 2_200f });
                                return c;
                            }
                        ),
                        DspModuleNodeDefinition.ForJunction("snareMix"),
                        DspModuleNodeDefinition.ForSource("hatNoise", () => new DspNoise()),
                        DspModuleNodeDefinition.ForChain(
                            "hatFilter",
                            () =>
                            {
                                DspChain c = new();
                                c.Add(new DspFilter { Mode = DspFilterMode.HighPass, FrequencyHz = 6_500f });
                                return c;
                            }
                        ),
                        DspModuleNodeDefinition.ForJunction("kitBus"),
                        DspModuleNodeDefinition.ForChain(
                            "kitShape",
                            () =>
                            {
                                DspChain c = new();
                                c.Add(new DspFilter { Mode = DspFilterMode.LowPass, FrequencyHz = 12_000f });
                                return c;
                            }
                        ),
                    },
                    new[]
                    {
                        DspModuleEdgeDefinition.ForAudio("kickBody", "kickFilter"),
                        DspModuleEdgeDefinition.ForAudio("kickFilter", "kickMix"),
                        DspModuleEdgeDefinition.ForAudio("kickClick", "kickMix"),
                        DspModuleEdgeDefinition.ForAudio("snareBody", "snareMix"),
                        DspModuleEdgeDefinition.ForAudio("snareWire", "snareFilter"),
                        DspModuleEdgeDefinition.ForAudio("snareFilter", "snareMix"),
                        DspModuleEdgeDefinition.ForAudio("hatNoise", "hatFilter"),
                        DspModuleEdgeDefinition.ForAudio("kickMix", "kitBus"),
                        DspModuleEdgeDefinition.ForAudio("snareMix", "kitBus"),
                        DspModuleEdgeDefinition.ForAudio("hatFilter", "kitBus"),
                        DspModuleEdgeDefinition.ForAudio("kitBus", "kitShape"),
                    },
                    string.Empty,
                    "kitShape"
                );
            }
        }

        private readonly struct WarmKey : IEquatable<WarmKey>
        {
            public readonly int Id;
            public readonly ulong Seed;

            public WarmKey(int id, ulong seed)
            {
                Id = id;
                Seed = seed;
            }

            public bool Equals(WarmKey other)
            {
                return Id == other.Id && Seed == other.Seed;
            }

            public override bool Equals(object obj)
            {
                return obj is WarmKey other && Equals(other);
            }

            public override int GetHashCode()
            {
                return HashCode.Combine(Id, Seed);
            }
        }
    }
}
