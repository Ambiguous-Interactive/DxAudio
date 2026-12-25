namespace WallstopStudios.DxAudio.Tests
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using NUnit.Framework;
    using WallstopStudios.DxAudio.Editor;
    using AllocationCounter = WallstopStudios.DxAudio.Tests.Editor.AllocationCounter;
    using CacheProbeKey = WallstopStudios.DxAudio.Tests.Editor.DspWarmCacheTests.CacheProbeKey;

    /// <summary>
    /// A DSP chain and a DSP graph run on the audio thread, so neither may allocate per block (DxAudio#27, DxAudio#69,
    /// DxAudio#78). A window is warmed with its own calls, so no method it takes compiles inside it (#277), and then its
    /// fixture is reset, so it measures from the first block again.
    /// </summary>
    public sealed class DspAllocationTests
    {
        private const int SampleRate = 48_000;
        private const int BlockFrames = 256;
        private const int Channels = 2;
        private const int Blocks = 10_000;
        private const int WarmupCalls = 64;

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

        /// <param name="run">One call of the window, such as one block.</param>
        /// <param name="reset">Returns the fixture to the state that the window's first call meets: a render window resets its
        /// sources, a re-prepare window resets them and renders one triggered block so its voices sound, and a window that
        /// changes no state passes an empty action.</param>
        /// <param name="calls">How many calls the window counts.</param>
        /// <param name="what">What one call does, for the failure message.</param>
        private static void AssertWarmedCallsAllocateNothing(Action run, Action reset, int calls, string what)
        {
            for (int warmup = 0; warmup < WarmupCalls; ++warmup)
            {
                run();
            }

            reset();
            AllocationCounter.AssertNoAllocations(run, calls, what);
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
            chain.Add(new DspLimiter { TruePeak = true, CeilingDecibels = -6f });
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
            AssertWarmedCallsAllocateNothing(() => chain.Process(block, 0, block.Length, Channels), chain.Reset, Blocks, "A block through every effect");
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
            AssertWarmedCallsAllocateNothing(() => graph.Process(block, 0, block.Length, Channels), graph.Reset, Blocks, "A block through two effect branches");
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

            // The callback times itself, so a sample excludes the counter's own reads around it.
            long callbackTicks = 0L;
            Action process = () =>
            {
                long start = Stopwatch.GetTimestamp();
                processor.Process(block, Channels);
                callbackTicks = Stopwatch.GetTimestamp() - start;
            };
            for (int index = 0; index < Warmup; ++index)
            {
                processor.Publish(FullGraphRevision(index + 1, PreviewFrames));
                Array.Copy(input, block, input.Length);
                _ = AllocationCounter.Count(process, 1);
            }

            long[] times = new long[Samples];
            long allocated = 0L;
            long compiled = 0L;
            for (int index = 0; index < Samples; ++index)
            {
                // Publishing builds the next graph on this thread, so only the callback is inside a window.
                processor.Publish(FullGraphRevision(Warmup + index + 1, PreviewFrames));
                Array.Copy(input, block, input.Length);
                allocated += AllocationCounter.Count(process, 1, out long compiledInCall);
                times[index] = callbackTicks;
                compiled += compiledInCall;
            }

            AllocationCounter.AssertNoAllocations(allocated, compiled, $"An audition callback that swaps in a new graph ({Samples} calls)");
            Assert.That(processor.ActiveRevision, Is.EqualTo(Warmup + Samples));

            Array.Sort(times);
            double tickMilliseconds = 1_000d / Stopwatch.Frequency;
            double p50 = times[Samples / 2] * tickMilliseconds;
            double p95 = times[(int)Math.Ceiling(Samples * 0.95d) - 1] * tickMilliseconds;
            TestContext.Out.WriteLine(
                $"{Samples} warmed swaps at {SampleRate} Hz, {Channels} channels, {PreviewFrames} frames: "
                    + $"p50 {p50:F3} ms, p95 {p95:F3} ms, callback allocations {allocated} {AllocationCounter.Unit}."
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
            DspToneBank toneBank = new()
            {
                DetuneCents = 8f,
                DriftDepth = 1f,
                DriftSeconds = 0.5f,
            };
            toneBank.SetSeed(6UL);
            DspTone[] twoTones = { new DspTone(1f, 1f), new DspTone(1.5f, 0.5f) };
            DspTone[] oneTone = { new DspTone(1f, 1f) };

            Assert.That(envelope.TryPrepare(SampleRate, BlockFrames, Channels), Is.True);
            Assert.That(whiteNoise.TryPrepare(SampleRate, BlockFrames, Channels), Is.True);
            Assert.That(pinkNoise.TryPrepare(SampleRate, BlockFrames, Channels), Is.True);
            Assert.That(oscillator.TryPrepare(SampleRate, BlockFrames, Channels), Is.True);
            Assert.That(resonator.TryPrepare(SampleRate, BlockFrames, Channels), Is.True);
            Assert.That(toneBank.TryPrepare(SampleRate, BlockFrames, Channels), Is.True);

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

            // Every block has a gate edge, and each stage of the envelope plays.
            DspControlEnvelope sweep = new()
            {
                AttackSeconds = 0.001f,
                HoldSeconds = 0.001f,
                DecaySeconds = 0.001f,
                ReleaseSeconds = 0.001f,
            };
            Assert.That(sourceGraph.TryAddSource(new DspClock { SecondsPerPulse = 0.01f }, out int clockNode), Is.True);
            Assert.That(sourceGraph.TryAddSource(sweep, out int sweepNode), Is.True);
            Assert.That(sourceGraph.TryAddModulationEdge(clockNode, sweepNode, "gate"), Is.True);
            Assert.That(sourceGraph.TryAddModulationEdge(sweepNode, outNode, "frequencyHz", 2_000f, 1_000f), Is.True);
            Assert.That(sourceGraph.TryPrepare(SampleRate, BlockFrames, Channels, outNode), Is.True);

            float[] block = new float[BlockFrames * Channels];
            DspWaveform[] waveforms = { DspWaveform.Saw, DspWaveform.Square, DspWaveform.Triangle, DspWaveform.Pulse, DspWaveform.Sine };
            int pass = 0;
            Action render = () =>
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
                DspTone[] tones = pass % 2 == 0 ? twoTones : oneTone;
                toneBank.TrySetTones(tones, tones.Length);
                toneBank.Waveform = waveforms[pass % waveforms.Length];
                toneBank.StereoWidth = pass % 4 * 0.25f;
                toneBank.Process(block, 0, block.Length, Channels);
                sourceGraph.Process(block, 0, block.Length, Channels);
                ++pass;
            };
            Action reset = () =>
            {
                envelope.Reset();
                whiteNoise.Reset();
                pinkNoise.Reset();
                oscillator.Reset();
                resonator.Reset();
                toneBank.Reset();
                sourceGraph.Reset();
                pass = 0;
            };
            AssertWarmedCallsAllocateNothing(render, reset, 2_000, "A block of every impact source and the source graph");

            // Re-preparing with an unchanged channel count reuses pre-existing internal buffers without reallocating.
            bool reprepareOk = true;
            Action reprepare = () =>
            {
                bool noiseReady = pinkNoise.TryPrepare(SampleRate, BlockFrames, Channels);
                bool oscReady = oscillator.TryPrepare(SampleRate, BlockFrames, Channels);
                bool resReady = resonator.TryPrepare(SampleRate, BlockFrames, Channels);
                bool bankReady = toneBank.TryPrepare(SampleRate, BlockFrames, Channels);
                bool envReady = envelope.TryPrepare(SampleRate, BlockFrames, Channels);
                reprepareOk = reprepareOk && noiseReady && oscReady && resReady && bankReady && envReady;
            };
            Action sounding = () =>
            {
                reset();
                render();
            };
            AssertWarmedCallsAllocateNothing(reprepare, sounding, 128, "An unchanged re-prepare of the impact sources");
            Assert.That(reprepareOk, Is.True);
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
            Assert.That(renderer.TryScheduleParameter(0L, new("hit", "trigger"), 0.9f), Is.True);
            Assert.That(renderer.TryScheduleParameter(37L, new("filter", "frequencyHz"), 4_200f), Is.True);
            Assert.That(renderer.TryScheduleParameter(513L, new("osc", "frequencyHz"), 440f), Is.True);
            Assert.That(renderer.TryScheduleParameter(1_025L, new("bed", "gain"), 0.05f), Is.True);

            float[] chunk = new float[113 * Channels];
            long renderedTotal = 0L;
            bool stalled = false;
            Action pass = () =>
            {
                renderer.Reset();
                while (!renderer.IsComplete)
                {
                    int wrote = renderer.Render(113, chunk, 0);
                    if (wrote <= 0)
                    {
                        stalled = true;
                        return;
                    }

                    renderedTotal += wrote;
                }
            };
            for (int warmup = 0; warmup < 8; ++warmup)
            {
                pass();
            }

            Assert.That(stalled, Is.False, "warm-up Render must make progress");
            renderedTotal = 0L;
            AllocationCounter.AssertNoAllocations(pass, 128, "A full render-and-reset pass");
            Assert.That(stalled, Is.False, "measured Render stalled before completion");
            Assert.That(renderedTotal, Is.EqualTo(128L * TotalFrames));

            // Also verify the 5-argument external-input Render overload allocates nothing once prepared.
            DspGraph inputGraph = new();
            DspChain inputChain = new();
            inputChain.Add(new DspFilter { Mode = DspFilterMode.LowPass, FrequencyHz = 1_000f });
            Assert.That(inputGraph.TryAddNode(inputChain, "in", out int inNode), Is.True);
            DspRenderer inputRenderer = new();
            Assert.That(inputRenderer.TryPrepare(inputGraph, inNode, inNode, SampleRate, BlockFrames, Channels, 9UL, TotalFrames, out _), Is.True);
            Assert.That(inputRenderer.TryScheduleParameter(200L, new("in", "frequencyHz"), 4_000f), Is.True);
            float[] sourceChunk = new float[113 * Channels];
            long inputRenderedTotal = 0L;
            bool inputStalled = false;
            Action inputPass = () =>
            {
                inputRenderer.Reset();
                while (!inputRenderer.IsComplete)
                {
                    int wrote = inputRenderer.Render(113, sourceChunk, 0, chunk, 0);
                    if (wrote <= 0)
                    {
                        inputStalled = true;
                        return;
                    }

                    inputRenderedTotal += wrote;
                }
            };
            for (int warmup = 0; warmup < 8; ++warmup)
            {
                inputPass();
            }

            Assert.That(inputStalled, Is.False, "warm-up external-input Render must make progress");
            inputRenderedTotal = 0L;
            AllocationCounter.AssertNoAllocations(inputPass, 128, "An external-input render-and-reset pass");
            Assert.That(inputStalled, Is.False, "measured external-input Render stalled before completion");
            Assert.That(inputRenderedTotal, Is.EqualTo(128L * TotalFrames));
        }

        [Test]
        public void WarmCacheHitsAllocateNothingWithStructKeys()
        {
            DspWarmCache<CacheProbeKey, string> cache = new(budgetBytes: 1_024L);
            CacheProbeKey first = new(1, 100UL);
            CacheProbeKey second = new(2, 200UL);
            Assert.That(cache.TryPut(in first, "clip-a", 128L), Is.True);
            Assert.That(cache.TryPut(in second, "clip-b", 128L), Is.True);

            int hits = 0;
            Action lookup = () =>
            {
                if (cache.TryGet(in first, out string firstClip) && firstClip != null)
                {
                    ++hits;
                }

                if (cache.TryGet(in second, out string secondClip) && secondClip != null)
                {
                    ++hits;
                }
            };
            AssertWarmedCallsAllocateNothing(lookup, () => { }, Blocks, "Two warm cache hits");
            Assert.That(hits, Is.EqualTo((WarmupCalls + Blocks) * 2));
        }

        [Test]
        public void AsDxAudioEnumerableAllocatesNothingAcrossListArrayAndFallback()
        {
            IReadOnlyList<int> list = new List<int> { 1, 2, 3, 4 };
            IReadOnlyList<int> array = new[] { 5, 6, 7, 8 };
            IReadOnlyList<int> custom = new System.Collections.ObjectModel.ReadOnlyCollection<int>(new[] { 9, 10, 11, 12 });

            int total = 0;
            Action iterate = () =>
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
            };
            AssertWarmedCallsAllocateNothing(iterate, () => { }, Blocks, "Iterating a list, an array and a fallback collection");
            Assert.That(total, Is.EqualTo((WarmupCalls + Blocks) * 78));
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

            int iteration = 0;
            Action render = () =>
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
                    particle.TrySetScale(DspScale.Minor);
                }

                foreach (DspSource source in sources)
                {
                    source.Process(block, 0, block.Length, Channels);
                }

                ++iteration;
            };
            Action reset = () =>
            {
                foreach (DspSource source in sources)
                {
                    source.Reset();
                }

                iteration = 0;
            };
            AssertWarmedCallsAllocateNothing(render, reset, 2_000, "A block of every R6 source");

            bool allPrepared = true;
            Action reprepare = () =>
            {
                foreach (DspSource source in sources)
                {
                    if (!source.TryPrepare(SampleRate, BlockFrames, Channels))
                    {
                        allPrepared = false;
                    }
                }
            };
            Action sounding = () =>
            {
                reset();
                render();
            };
            AssertWarmedCallsAllocateNothing(reprepare, sounding, 128, "An unchanged re-prepare of every R6 source");
            Assert.That(allPrepared, Is.True);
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
            int sinkIndex = 0;
            int iteration = 0;
            Action render = () =>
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
                ++iteration;
            };
            Action reset = () =>
            {
                foreach (DspSource source in sources)
                {
                    source.Reset();
                }

                modulatedGraph.Reset();
                iteration = 0;
            };
            AssertWarmedCallsAllocateNothing(render, reset, 2_000, "A block of every R7 modulation source and the modulated graph");
            Assert.That(0 <= sinkIndex, Is.True);
        }

        [Test]
        public void FlattenedModuleGraphAllocatesNothingOnHotPath()
        {
            const int WarmupBlocks = 64;
            const int MeasuredBlocks = 2_000;
            const int TimingBlocks = 5_000;

            DspGraph[] emptyGraphs = new DspGraph[65];
            int madeGraphs = 0;
            Action makeEmptyGraph = () => emptyGraphs[madeGraphs++] = new DspGraph();
            makeEmptyGraph();
            long emptyGraphBytes = AllocationCounter.Count(makeEmptyGraph, 64, out long emptyGraphCompiled) / 64;
            Assert.That(
                emptyGraphCompiled,
                Is.Zero,
                $"The JIT compiled {emptyGraphCompiled} method(s) while the empty graphs were counted, so the reported bytes would include a runtime table (#277)."
            );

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
            Action processSingle = () => singleGraph.Process(block, 0, block.Length, Channels);
            for (int w = 0; w < WarmupBlocks; ++w)
            {
                processSingle();
            }

            System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
            for (int pass = 0; pass < TimingBlocks; ++pass)
            {
                singleGraph.Process(block, 0, block.Length, Channels);
            }

            sw.Stop();
            double singleUsPerBlock = sw.Elapsed.TotalMilliseconds * 1_000.0 / TimingBlocks;
            TestContext.Progress.WriteLine(
                $"[Budget {DspGraph.MaximumNodes}/{DspGraph.MaximumEdges}] emptyGraph={emptyGraphBytes} B, "
                    + $"12-node PreparedBytes(256st)={singleBytes256} B, PreparedBytes(1024st)={singleBytes1024} B, "
                    + $"12-node cpu={singleUsPerBlock:F2} us/block"
            );
            AllocationCounter.AssertNoAllocations(processSingle, MeasuredBlocks, "A block through the flattened 12-node module graph");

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

            Action processBed = () => bedGraph.Process(block, 0, block.Length, Channels);
            for (int w = 0; w < WarmupBlocks; ++w)
            {
                processBed();
            }

            sw.Restart();
            for (int pass = 0; pass < TimingBlocks; ++pass)
            {
                bedGraph.Process(block, 0, block.Length, Channels);
            }

            sw.Stop();
            double bedUsPerBlock = sw.Elapsed.TotalMilliseconds * 1_000.0 / TimingBlocks;
            TestContext.Progress.WriteLine(
                $"[Budget {DspGraph.MaximumNodes}/{DspGraph.MaximumEdges}] 37-node/36-edge bed PreparedBytes(256st)={bedBytes256} B, "
                    + $"PreparedBytes(1024st)={bedBytes1024} B, 37-node cpu={bedUsPerBlock:F2} us/block"
            );
            AllocationCounter.AssertNoAllocations(processBed, MeasuredBlocks, "A block through the flattened 37-node bed of three modules");

            static DspModuleDefinition CreateThreeDrumModule(string name)
            {
                return new DspModuleDefinition(
                    name,
                    new[]
                    {
                        DspModuleNodeDefinition.ForSource("kickBody", () => new DspThud()),
                        DspModuleNodeDefinition.ForSource("kickClick", () => new DspNoise()),
                        DspModuleNodeDefinition.ForChain("kickFilter", () =>
                        {
                            DspChain c = new();
                            c.Add(new DspFilter { Mode = DspFilterMode.LowPass, FrequencyHz = 180f });
                            return c;
                        }),
                        DspModuleNodeDefinition.ForJunction("kickMix"),
                        DspModuleNodeDefinition.ForSource("snareBody", () => new DspThud { StartFrequencyHz = 220f }),
                        DspModuleNodeDefinition.ForSource("snareWire", () => new DspNoise { Color = DspNoiseColor.Pink }),
                        DspModuleNodeDefinition.ForChain("snareFilter", () =>
                        {
                            DspChain c = new();
                            c.Add(new DspFilter { Mode = DspFilterMode.BandPass, FrequencyHz = 2_200f });
                            return c;
                        }),
                        DspModuleNodeDefinition.ForJunction("snareMix"),
                        DspModuleNodeDefinition.ForSource("hatNoise", () => new DspNoise()),
                        DspModuleNodeDefinition.ForChain("hatFilter", () =>
                        {
                            DspChain c = new();
                            c.Add(new DspFilter { Mode = DspFilterMode.HighPass, FrequencyHz = 6_500f });
                            return c;
                        }),
                        DspModuleNodeDefinition.ForJunction("kitBus"),
                        DspModuleNodeDefinition.ForChain("kitShape", () =>
                        {
                            DspChain c = new();
                            c.Add(new DspFilter { Mode = DspFilterMode.LowPass, FrequencyHz = 12_000f });
                            return c;
                        }),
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
    }
}
