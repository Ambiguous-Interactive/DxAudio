namespace WallstopStudios.DxAudio.Tests
{
    using System;
    using NUnit.Framework;

    /// <summary>
    /// Engine-free tests for R7: parameter descriptors, modulation sockets and port-kind validation, click-free filter
    /// sweeps, and the five modulation sources (<see cref="DspDrift"/>, <see cref="DspLfo"/>,
    /// <see cref="DspSampleHold"/>, <see cref="DspChance"/>, and <see cref="DspPick"/>).
    /// </summary>
    public sealed class DspModulationTests
    {
        private const int SampleRate = 48_000;
        private const int BlockFrames = 256;

        private static float[] RenderMono(DspSource source, int totalFrames)
        {
            float[] output = new float[totalFrames];
            int offset = 0;
            while (offset < totalFrames)
            {
                int frames = Math.Min(BlockFrames, totalFrames - offset);
                source.Process(output, offset, frames, 1);
                offset += frames;
            }

            return output;
        }

        private static void AssertValidDescriptor(string owner, in DspParameterDescriptor descriptor)
        {
            Assert.That(string.IsNullOrWhiteSpace(descriptor.Key), Is.False, $"{owner} descriptor key must not be empty");
            Assert.That(string.IsNullOrWhiteSpace(descriptor.DisplayName), Is.False, $"{owner}.{descriptor.Key} display name must not be empty");
            Assert.That(AudioMath.IsFinite(descriptor.MinimumValue), Is.True, $"{owner}.{descriptor.Key} min must be finite");
            Assert.That(AudioMath.IsFinite(descriptor.MaximumValue), Is.True, $"{owner}.{descriptor.Key} max must be finite");
            Assert.That(AudioMath.IsFinite(descriptor.DefaultValue), Is.True, $"{owner}.{descriptor.Key} default must be finite");
            Assert.That(descriptor.MinimumValue <= descriptor.MaximumValue, Is.True, $"{owner}.{descriptor.Key} min <= max");
            Assert.That(
                descriptor.MinimumValue <= descriptor.DefaultValue && descriptor.DefaultValue <= descriptor.MaximumValue,
                Is.True,
                $"{owner}.{descriptor.Key} default in range"
            );
            Assert.That(descriptor.UnitLabel != null, Is.True, $"{owner}.{descriptor.Key} unit label must not be null");
            Assert.That(descriptor.Kind == DspPortKind.Audio || descriptor.Kind == DspPortKind.Control, Is.True, $"{owner}.{descriptor.Key} kind must be Audio or Control");
        }

        [Test]
        public void ParameterizedSourcesAndFilterExposeValidDescriptors()
        {
            DspSource[] sources =
            {
                new DspAdEnvelope(),
                new DspEnvelope(),
                new DspControlEnvelope(),
                new DspNoise(),
                new DspPolyBlepOscillator(),
                new DspToneBank(),
                new DspResonatorBank(),
                new DspKarplusString(),
                new DspFmBell(),
                new DspThud(),
                new DspDust(),
                new DspParticle(),
                new DspDrift(),
                new DspLfo(),
                new DspSampleHold(),
                new DspChance(),
                new DspPick(),
            };

            foreach (DspSource source in sources)
            {
                Assert.That(0 < source.ParameterCount, Is.True, $"{source.DisplayName} should expose parameter descriptors");
                for (int i = 0; i < source.ParameterCount; ++i)
                {
                    Assert.That(source.TryGetParameterDescriptor(i, out DspParameterDescriptor descriptor), Is.True);
                    AssertValidDescriptor(source.DisplayName, descriptor);
                    Assert.That(source.TryGetParameterDescriptor(descriptor.Key, out DspParameterDescriptor byKey), Is.True);
                    Assert.That(byKey.Key, Is.EqualTo(descriptor.Key));
                    Assert.That(source.SupportsParameter(descriptor.Key), Is.True);
                    if (!descriptor.IsWriteOnly)
                    {
                        Assert.That(source.TryGetParameter(descriptor.Key, out float current), Is.True);
                        Assert.That(
                            descriptor.MinimumValue <= current && current <= descriptor.MaximumValue,
                            Is.True,
                            $"{source.DisplayName}.{descriptor.Key} initial value out of range"
                        );
                    }
                }
            }

            DspFilter filter = new();
            Assert.That(filter.ParameterCount, Is.EqualTo(3));
            Assert.That(filter.TryGetParameterDescriptor("frequencyHz", out DspParameterDescriptor cutoff), Is.True);
            AssertValidDescriptor("Filter", cutoff);
            Assert.That(cutoff.Unit, Is.EqualTo(DspParameterUnit.Hertz));
            Assert.That(cutoff.UnitLabel, Is.EqualTo("Hz"));
            Assert.That(cutoff.MinimumValue, Is.EqualTo(DspFilter.MinimumFrequencyHz));
            Assert.That(cutoff.MaximumValue, Is.EqualTo(DspFilter.MaximumFrequencyHz));
            Assert.That(cutoff.DefaultValue, Is.EqualTo(DspFilter.DefaultFrequencyHz));
            Assert.That(cutoff.Kind, Is.EqualTo(DspPortKind.Control));

            // Custom unit extension point preserves user-supplied unit suffix.
            DspParameterDescriptor custom = new("customParam", "Custom", 0f, 100f, 50f, DspParameterUnit.Custom, DspPortKind.Control, false, "%");
            Assert.That(custom.Unit, Is.EqualTo(DspParameterUnit.Custom));
            Assert.That(custom.CustomUnit, Is.EqualTo("%"));
            Assert.That(custom.UnitLabel, Is.EqualTo("%"));
        }

        [Test]
        public void PortKindValidationRefusesAudioToControlAndControlToAudioEdges()
        {
            DspGraph graph = new();
            DspPolyBlepOscillator osc = new();
            DspLfo lfo = new();
            DspChain filterChain = new();
            filterChain.Add(new DspFilter { Mode = DspFilterMode.LowPass, FrequencyHz = 1_000f });

            Assert.That(osc.OutputKind, Is.EqualTo(DspPortKind.Audio));
            Assert.That(lfo.OutputKind, Is.EqualTo(DspPortKind.Control));
            Assert.That(new DspDrift().OutputKind, Is.EqualTo(DspPortKind.Control));
            Assert.That(new DspSampleHold().OutputKind, Is.EqualTo(DspPortKind.Control));
            Assert.That(new DspChance().OutputKind, Is.EqualTo(DspPortKind.Control));
            Assert.That(new DspPick().OutputKind, Is.EqualTo(DspPortKind.Control));

            Assert.That(graph.TryAddSource(osc, "osc", out int oscNode), Is.True);
            Assert.That(graph.TryAddSource(lfo, "lfo", out int lfoNode), Is.True);
            Assert.That(graph.TryAddNode(filterChain, "filter", out int filterNode), Is.True);

            // Control source cannot connect to an audio edge.
            Assert.That(graph.TryAddEdge(lfoNode, filterNode), Is.False);
            // Audio source cannot connect to a control modulation socket.
            Assert.That(graph.TryAddModulationEdge(oscNode, filterNode, "frequencyHz", 1_000f, 1_500f), Is.False);
            // Unknown parameter key is refused.
            Assert.That(graph.TryAddModulationEdge(lfoNode, filterNode, "nonExistent", 1f, 0f), Is.False);
            // Valid audio + control edges succeed.
            Assert.That(graph.TryAddEdge(oscNode, filterNode), Is.True);
            Assert.That(graph.TryAddModulationEdge(lfoNode, filterNode, "frequencyHz", 1_000f, 1_500f), Is.True);
            // Duplicate wire to the same socket is refused.
            Assert.That(graph.TryAddModulationEdge(lfoNode, filterNode, "frequencyHz", 500f, 1_000f), Is.False);

            // Socket reports wired state with attenuator and offset.
            Assert.That(graph.TryGetModulationSocket(filterNode, "frequencyHz", out DspModulationSocket wiredSocket), Is.True);
            Assert.That(wiredSocket.IsWired, Is.True);
            Assert.That(wiredSocket.SourceNode, Is.EqualTo(lfoNode));
            Assert.That(wiredSocket.Attenuator, Is.EqualTo(1_000f));
            Assert.That(wiredSocket.Offset, Is.EqualTo(1_500f));

            // Unwired parameter socket reports knob state.
            Assert.That(graph.TryGetModulationSocket(filterNode, "quality", out DspModulationSocket knobSocket), Is.True);
            Assert.That(knobSocket.IsWired, Is.False);
            Assert.That(knobSocket.SourceNode, Is.EqualTo(-1));
            Assert.That(knobSocket.KnobValue, Is.EqualTo(DspFilter.DefaultQuality).Within(1e-5f));

            Assert.That(graph.TryPrepare(SampleRate, BlockFrames, 1, filterNode, out string error), Is.True, error);
        }

        [Test]
        public void LfoIntoFilterCutoffSweepsCentroidAndStepChangeHasNoClick()
        {
            DspGraph graph = new();
            DspNoise noise = new() { Color = DspNoiseColor.Pink, Gain = 0.8f };
            DspLfo lfo = new()
            {
                Waveform = DspLfoWaveform.Sine,
                FrequencyHz = 1f,
                Depth = 1f,
                Offset = 0f,
            };
            DspFilter filter = new()
            {
                Mode = DspFilterMode.LowPass,
                FrequencyHz = 500f,
                Quality = 1.2f,
            };
            DspChain filterChain = new();
            filterChain.Add(filter);

            Assert.That(graph.TryAddSource(noise, "noise", out int noiseNode), Is.True);
            Assert.That(graph.TryAddSource(lfo, "lfo", out int lfoNode), Is.True);
            Assert.That(graph.TryAddNode(filterChain, "filter", out int filterNode), Is.True);
            Assert.That(graph.TryAddEdge(noiseNode, filterNode), Is.True);
            // Wire overrides the 500 Hz knob: sweeps from 400 Hz (at -1) to 6400 Hz (at +1).
            Assert.That(graph.TryAddModulationEdge(lfoNode, filterNode, "frequencyHz", 3_000f, 3_400f), Is.True);

            int totalFrames = SampleRate;
            float[] rendered = new float[totalFrames];
            DspRenderer renderer = new();
            Assert.That(renderer.TryPrepare(graph, SampleRate, BlockFrames, 1, 42UL, totalFrames, out string error), Is.True, error);
            Assert.That(renderer.Render(totalFrames, rendered, 0), Is.EqualTo(totalFrames));

            // Peak of sine LFO is at t = 0.25 s; trough is at t = 0.75 s.
            const int WindowFrames = 4_096;
            float[] peakSlice = new float[WindowFrames];
            float[] troughSlice = new float[WindowFrames];
            Array.Copy(rendered, (SampleRate / 4) - (WindowFrames / 2), peakSlice, 0, WindowFrames);
            Array.Copy(rendered, ((3 * SampleRate) / 4) - (WindowFrames / 2), troughSlice, 0, WindowFrames);

            Assert.That(AudioMeasure.TryMeasureSpectralCentroid(peakSlice, SampleRate, out float peakCentroid), Is.True);
            Assert.That(AudioMeasure.TryMeasureSpectralCentroid(troughSlice, SampleRate, out float troughCentroid), Is.True);
            Assert.That(troughCentroid * 2.0f < peakCentroid, Is.True, $"Expected LFO peak centroid ({peakCentroid:F1} Hz) > 2x trough centroid ({troughCentroid:F1} Hz)");

            // Block-size invariance: rendering at non-multiple-of-32 block size 113 must match block size 256 bit-for-bit.
            float[] renderedOddBlocks = new float[totalFrames];
            Assert.That(renderer.TryPrepare(graph, SampleRate, 113, 1, 42UL, totalFrames, out error), Is.True, error);
            Assert.That(renderer.Render(totalFrames, renderedOddBlocks, 0), Is.EqualTo(totalFrames));
            Assert.That(renderedOddBlocks, Is.EqualTo(rendered));

            // Step change test (Square LFO): no sample-to-sample jump larger than 3x the 99th-percentile step.
            lfo.Waveform = DspLfoWaveform.Square;
            lfo.FrequencyHz = 2f;
            float[] stepped = new float[SampleRate];
            Assert.That(renderer.TryPrepare(graph, SampleRate, BlockFrames, 1, 42UL, SampleRate, out error), Is.True, error);
            Assert.That(renderer.Render(SampleRate, stepped, 0), Is.EqualTo(SampleRate));

            // Skip initial 1024-sample startup transient.
            int start = 1_024;
            int stepCount = SampleRate - start - 1;
            float[] diffs = new float[stepCount];
            float maxDiff = 0f;
            for (int i = 0; i < stepCount; ++i)
            {
                float d = Math.Abs(stepped[start + i + 1] - stepped[start + i]);
                diffs[i] = d;
                if (maxDiff < d)
                {
                    maxDiff = d;
                }
            }

            Array.Sort(diffs);
            float p99 = diffs[(int)(stepCount * 0.99d)];
            Assert.That(0f < p99, Is.True);
            Assert.That(maxDiff <= 3f * p99, Is.True, $"Step change click detected: maxDiff={maxDiff:F5}, 3*p99={3f * p99:F5}");
        }

        [TestCase(0.8f, 0.25f, 0.2f)]
        [TestCase(1.5f, 0.5f, -0.3f)]
        public void DriftOrnsteinUhlenbeckMatchesStationarySpreadAndFractalLoopsCleanly(float speed, float memorySeconds, float center)
        {
            DspDrift drift = new()
            {
                Center = center,
                Speed = speed,
                MemorySeconds = memorySeconds,
                Octaves = 0,
            };
            drift.SetSeed(12345UL);
            Assert.That(drift.TryPrepare(SampleRate, BlockFrames, 1), Is.True);

            // Render 60 seconds so the OU process explores many correlation times (60 / memorySeconds >= 120).
            const int Seconds = 60;
            int totalFrames = SampleRate * Seconds;
            float[] block = new float[BlockFrames];
            double sum = 0d;
            double sumSquares = 0d;
            int rendered = 0;
            while (rendered < totalFrames)
            {
                int frames = Math.Min(BlockFrames, totalFrames - rendered);
                drift.Process(block, 0, frames, 1);
                for (int i = 0; i < frames; ++i)
                {
                    double v = block[i];
                    sum += v;
                    sumSquares += v * v;
                }

                rendered += frames;
            }

            double mean = sum / totalFrames;
            double variance = Math.Max(0d, (sumSquares / totalFrames) - (mean * mean));
            double stdDev = Math.Sqrt(variance);
            double expectedSpread = drift.StationarySpread;

            Assert.That(Math.Abs(mean - center), Is.LessThan(expectedSpread * 0.35d), $"Mean {mean:F4} drifted too far from center {center:F4}");
            Assert.That(Math.Abs(stdDev - expectedSpread) / expectedSpread, Is.LessThan(0.20d), $"Spread {stdDev:F4} vs expected {expectedSpread:F4}");

            // Fractal octave mode with integer lacunarity loops cleanly across LoopPeriodSeconds.
            DspDrift fractal = new()
            {
                Center = 0f,
                Speed = 0f,
                Octaves = 4,
                Lacunarity = 2,
                Persistence = 0.5f,
                FractalAmount = 1f,
                LoopPeriodSeconds = 1f,
            };
            fractal.SetSeed(99UL);
            Assert.That(fractal.TryPrepare(SampleRate, BlockFrames, 1), Is.True);
            float[] loop1 = RenderMono(fractal, SampleRate);
            float[] loop2 = RenderMono(fractal, SampleRate);
            float maxLoopDiff = 0f;
            for (int i = 0; i < SampleRate; ++i)
            {
                float d = Math.Abs(loop1[i] - loop2[i]);
                if (maxLoopDiff < d)
                {
                    maxLoopDiff = d;
                }
            }

            Assert.That(maxLoopDiff, Is.LessThan(1e-5f), "Integer-lacunarity fractal octaves must loop seamlessly");
        }

        [TestCase(DspLfoWaveform.Sine)]
        [TestCase(DspLfoWaveform.Triangle)]
        [TestCase(DspLfoWaveform.Saw)]
        [TestCase(DspLfoWaveform.Square)]
        public void LfoGeneratesExpectedRangeAndTempoSyncedFrequency(DspLfoWaveform waveform)
        {
            DspLfo lfo = new()
            {
                Waveform = waveform,
                TempoSync = true,
                TempoBpm = 120f,
                BeatsPerCycle = 0.5f, // 120 BPM = 2 beats/s -> 0.5 beats/cycle = 4 Hz
                Depth = 1f,
                Offset = 0f,
            };
            Assert.That(lfo.EffectiveFrequencyHz, Is.EqualTo(4f).Within(1e-5f));
            Assert.That(lfo.TryPrepare(SampleRate, BlockFrames, 1), Is.True);

            float[] samples = RenderMono(lfo, SampleRate);
            float min = float.MaxValue;
            float max = float.MinValue;
            int risingCrossings = 0;
            int sampleLength = samples.Length;
            for (int i = 0; i < sampleLength; ++i)
            {
                if (samples[i] < min)
                {
                    min = samples[i];
                }

                if (max < samples[i])
                {
                    max = samples[i];
                }

                if (0 < i && samples[i - 1] < 0f && 0f <= samples[i])
                {
                    ++risingCrossings;
                }
            }

            Assert.That(min, Is.LessThan(-0.95f));
            Assert.That(max, Is.GreaterThan(0.95f));
            Assert.That(risingCrossings, Is.InRange(3, 5));
        }

        [Test]
        public void SampleHoldHoldsBetweenTriggersAndUpdatesAtTriggerOffset()
        {
            DspSampleHold sh = new()
            {
                UseRandomInput = false,
                InputValue = 0.75f,
                SlewSeconds = 0f,
            };
            Assert.That(sh.TryPrepare(SampleRate, BlockFrames, 1), Is.True);

            float[] block = new float[BlockFrames];
            sh.Trigger(64);
            sh.Process(block, 0, BlockFrames, 1);

            for (int i = 0; i < 64; ++i)
            {
                Assert.That(block[i], Is.EqualTo(0f));
            }

            for (int i = 64; i < BlockFrames; ++i)
            {
                Assert.That(block[i], Is.EqualTo(0.75f));
            }

            // Changing InputValue without triggering keeps the held value.
            sh.InputValue = -0.25f;
            sh.Process(block, 0, BlockFrames, 1);
            for (int i = 0; i < BlockFrames; ++i)
            {
                Assert.That(block[i], Is.EqualTo(0.75f));
            }

            // Next trigger captures the new value.
            sh.Trigger(10);
            sh.Process(block, 0, BlockFrames, 1);
            Assert.That(block[9], Is.EqualTo(0.75f));
            Assert.That(block[10], Is.EqualTo(-0.25f));
            Assert.That(sh.HeldValue, Is.EqualTo(-0.25f));
        }

        [Test]
        public void SampleHoldLongSlewKeepsMovingAcrossBlocksWithoutStallingAtFloatUlp()
        {
            DspSampleHold sh = new()
            {
                UseRandomInput = false,
                InputValue = 0.999f,
                SlewSeconds = 0f,
            };
            Assert.That(sh.TryPrepare(SampleRate, BlockFrames, 1), Is.True);

            float[] block = new float[BlockFrames];
            sh.Trigger(0);
            sh.Process(block, 0, BlockFrames, 1);
            Assert.That(block[BlockFrames - 1], Is.EqualTo(0.999f));

            // A 10 s slew from 0.999 toward 1 moves ~2.08e-9 per frame (below half a float ULP) and exercises deferred sync.
            sh.SlewSeconds = 10f;
            sh.InputValue = 1f;
            sh.Trigger(0);
            int remaining = SampleRate;
            float lastSample = 0f;
            while (0 < remaining)
            {
                int frames = Math.Min(BlockFrames, remaining);
                sh.Process(block, 0, frames, 1);
                lastSample = block[frames - 1];
                remaining -= frames;
            }

            float expected = (float)(1d - (0.001d * Math.Exp(-0.1d)));
            Assert.That(lastSample, Is.EqualTo(expected).Within(1e-5f));
        }

        [TestCase(0.05d)]
        [TestCase(0.10d)]
        [TestCase(0.25d)]
        [TestCase(0.50d)]
        public void ChancePseudoRandomDistributionMatchesMeanWithinOnePercentAndShortensStreaks(double probability)
        {
            const int Rolls = 1_000_000;
            DspChance prd = new() { Mode = DspChanceMode.PseudoRandomDistribution, Probability = (float)probability };
            prd.SetSeed(777UL);

            DspChance plain = new() { Mode = DspChanceMode.Plain, Probability = (float)probability };
            plain.SetSeed(777UL);

            int prdHits = 0;
            int prdMaxMissStreak = 0;
            int prdMissStreak = 0;
            int plainMaxMissStreak = 0;
            int plainMissStreak = 0;

            for (int i = 0; i < Rolls; ++i)
            {
                if (prd.Evaluate())
                {
                    ++prdHits;
                    prdMissStreak = 0;
                }
                else
                {
                    ++prdMissStreak;
                    if (prdMaxMissStreak < prdMissStreak)
                    {
                        prdMaxMissStreak = prdMissStreak;
                    }
                }

                if (plain.Evaluate())
                {
                    plainMissStreak = 0;
                }
                else
                {
                    ++plainMissStreak;
                    if (plainMaxMissStreak < plainMissStreak)
                    {
                        plainMaxMissStreak = plainMissStreak;
                    }
                }
            }

            double expectedAttempts = 1d / probability;
            double simulatedAttempts = (double)Rolls / prdHits;
            double relativeError = Math.Abs(simulatedAttempts - expectedAttempts) / expectedAttempts;
            Assert.That(relativeError, Is.LessThan(0.01d), $"PRD p={probability}: mean attempts {simulatedAttempts:F4} vs {expectedAttempts:F4}");
            Assert.That(prdMaxMissStreak < plainMaxMissStreak, Is.True, $"PRD max miss streak ({prdMaxMissStreak}) should be shorter than plain ({plainMaxMissStreak})");
        }

        [Test]
        public void ChancePityGuaranteesHitWithinMaxMissesAndEndpointsConsumeNoDraws()
        {
            const int MaxMisses = 5;
            DspChance pity = new()
            {
                Mode = DspChanceMode.Pity,
                Probability = 0.05f,
                PityStep = 0.05f,
                PityMaxMisses = MaxMisses,
            };
            pity.SetSeed(31415UL);

            int streak = 0;
            int maxObservedStreak = 0;
            const int PityRolls = 10_000;
            for (int i = 0; i < PityRolls; ++i)
            {
                if (pity.Evaluate())
                {
                    streak = 0;
                }
                else
                {
                    ++streak;
                    if (maxObservedStreak < streak)
                    {
                        maxObservedStreak = streak;
                    }
                }
            }

            Assert.That(maxObservedStreak <= MaxMisses, Is.True, $"Pity miss streak {maxObservedStreak} exceeded guarantee {MaxMisses}");

            // Sparing draw discipline: probability 0 or 1 consumes no RNG draws.
            DspChance zero = new() { Mode = DspChanceMode.Plain, Probability = 0f };
            zero.SetSeed(11UL);
            for (int i = 0; i < 100; ++i)
            {
                Assert.That(zero.Evaluate(), Is.False);
            }

            Assert.That(zero.RandomDrawsConsumed, Is.EqualTo(0L));

            DspChance one = new() { Mode = DspChanceMode.Plain, Probability = 1f };
            one.SetSeed(11UL);
            for (int i = 0; i < 100; ++i)
            {
                Assert.That(one.Evaluate(), Is.True);
            }

            Assert.That(one.RandomDrawsConsumed, Is.EqualTo(0L));
        }

        [Test]
        public void PickTemperatureZeroIsArgmaxAndPositiveTemperatureMatchesSoftmax()
        {
            float[] weights = { 1.0f, 3.0f, 2.0f, 0.5f };
            float[] scratch = new float[weights.Length];
            SfxXoshiro256StarStar rng = new(999UL);
            RandomStreamState before = rng.Capture();

            int argmax = DspPick.PickIndex(weights, weights.Length, 0f, scratch, ref rng);
            Assert.That(argmax, Is.EqualTo(1));
            Assert.That(rng.Capture(), Is.EqualTo(before), "Temperature 0 must consume zero RNG draws");

            const float Temperature = 1.5f;
            const int Trials = 200_000;
            int[] counts = new int[weights.Length];
            for (int i = 0; i < Trials; ++i)
            {
                int chosen = DspPick.PickIndex(weights, weights.Length, Temperature, scratch, ref rng);
                Assert.That(0 <= chosen && chosen < weights.Length, Is.True);
                ++counts[chosen];
            }

            double maxW = 3.0d;
            int weightCount = weights.Length;
            double[] expected = new double[weightCount];
            double sum = 0d;
            for (int i = 0; i < weightCount; ++i)
            {
                expected[i] = Math.Exp((weights[i] - maxW) / Temperature);
                sum += expected[i];
            }

            for (int i = 0; i < weightCount; ++i)
            {
                double expectedProb = expected[i] / sum;
                double actualProb = (double)counts[i] / Trials;
                Assert.That(Math.Abs(actualProb - expectedProb), Is.LessThan(0.005d), $"Index {i}: actual {actualProb:F4} vs expected {expectedProb:F4}");
            }
        }

        [Test]
        public void GraphResetRestoresKnobBaselineAndTrySoloKeepsModulationWires()
        {
            DspGraph graph = new();
            DspNoise noise = new() { Color = DspNoiseColor.White, Gain = 0.5f };
            DspLfo lfo = new()
            {
                Waveform = DspLfoWaveform.Square,
                FrequencyHz = 1f,
                Depth = 1f,
                Offset = 0f,
            };
            DspFilter filter = new() { Mode = DspFilterMode.LowPass, FrequencyHz = 850f };
            DspChain filterChain = new();
            filterChain.Add(filter);

            Assert.That(graph.TryAddSource(noise, "noise", out int noiseNode), Is.True);
            Assert.That(graph.TryAddSource(lfo, "lfo", out int lfoNode), Is.True);
            Assert.That(graph.TryAddNode(filterChain, "filter", out int filterNode), Is.True);
            Assert.That(graph.TryAddEdge(noiseNode, filterNode), Is.True);
            Assert.That(graph.TryAddModulationEdge(lfoNode, filterNode, "frequencyHz", 2_000f, 3_000f), Is.True);
            Assert.That(graph.TryPrepare(SampleRate, BlockFrames, 1, filterNode), Is.True);

            float[] block = new float[BlockFrames];
            graph.Process(block, 0, block.Length, 1);
            // Square LFO starts at +1 -> filter cutoff was overridden to 5000 Hz.
            Assert.That(filter.FrequencyHz, Is.EqualTo(5_000f).Within(1e-3f));

            graph.Reset();
            Assert.That(filter.FrequencyHz, Is.EqualTo(850f).Within(1e-3f));

            // Indexed socket query on effect 0 reflects the unindexed wire and saved baseline.
            Assert.That(graph.TryGetModulationSocket(filterNode, "frequencyHz", out DspModulationSocket indexedSocket, 0), Is.True);
            Assert.That(indexedSocket.IsWired, Is.True);
            Assert.That(indexedSocket.KnobValue, Is.EqualTo(850f).Within(1e-3f));

            // Explicit knob edit after Process() is preserved by Reset() instead of reverting to stale 850 Hz.
            graph.Process(block, 0, block.Length, 1);
            filter.FrequencyHz = 2_000f;
            graph.Reset();
            Assert.That(filter.FrequencyHz, Is.EqualTo(2_000f).Within(1e-3f));

            // Multi-filter chain refuses ambiguous unindexed modulation and requires targetEffectIndex.
            DspGraph multiGraph = new();
            DspNoise multiNoise = new();
            DspLfo multiLfo = new();
            DspChain multiChain = new();
            multiChain.Add(new DspFilter { FrequencyHz = 1_000f });
            multiChain.Add(new DspFilter { FrequencyHz = 4_000f });
            Assert.That(multiGraph.TryAddSource(multiNoise, "noise", out int mNoise), Is.True);
            Assert.That(multiGraph.TryAddSource(multiLfo, "lfo", out int mLfo), Is.True);
            Assert.That(multiGraph.TryAddNode(multiChain, "filters", out int mFilters), Is.True);
            Assert.That(multiGraph.TryAddEdge(mNoise, mFilters), Is.True);
            Assert.That(multiGraph.TryAddModulationEdge(mLfo, mFilters, "frequencyHz", 500f, 1_000f), Is.False);
            Assert.That(multiGraph.TryAddModulationEdge(mLfo, mFilters, "frequencyHz", 500f, 1_000f, 0), Is.True);

            // Soloing the filter node on a fresh graph keeps its incoming LFO modulation wire.
            DspGraph soloGraph = new();
            DspNoise soloNoise = new() { Color = DspNoiseColor.White };
            DspLfo soloLfo = new() { Waveform = DspLfoWaveform.Sine, FrequencyHz = 2f };
            DspChain soloChain = new();
            soloChain.Add(new DspFilter { Mode = DspFilterMode.LowPass, FrequencyHz = 1_000f });
            Assert.That(soloGraph.TryAddSource(soloNoise, "noise", out int sNoise), Is.True);
            Assert.That(soloGraph.TryAddSource(soloLfo, "lfo", out int sLfo), Is.True);
            Assert.That(soloGraph.TryAddNode(soloChain, "filter", out int sFilter), Is.True);
            Assert.That(soloGraph.TryAddEdge(sNoise, sFilter), Is.True);
            Assert.That(soloGraph.TryAddModulationEdge(sLfo, sFilter, "frequencyHz", 500f, 1_000f), Is.True);
            // Soloing the upstream audio source keeps the LFO modulating its downstream filter.
            Assert.That(soloGraph.TrySolo(-1, sFilter, sNoise, out int soloInput, out int soloOutput), Is.True);
            Assert.That(soloInput, Is.EqualTo(-1));
            Assert.That(soloGraph.TryPrepare(SampleRate, BlockFrames, 1, soloOutput, out string error), Is.True, error);
            Assert.That(soloGraph.TryGetModulationSocket(soloOutput, "frequencyHz", out DspModulationSocket socket), Is.True);
            Assert.That(socket.IsWired, Is.True);
        }

        [Test]
        public void ChanceAndPickControlSourcesDriveDownstreamParameterSockets()
        {
            DspGraph graph = new();
            DspChance chance = new()
            {
                Mode = DspChanceMode.Plain,
                Probability = 1f,
                HoldResult = true,
            };
            DspPick pick = new() { Temperature = 0f };
            float[] weights = { 0.1f, 5.0f, 0.2f };
            float[] values = { 200f, 1_600f, 4_000f };
            Assert.That(pick.TrySetChoices(weights, weights.Length, values), Is.True);
            DspPolyBlepOscillator osc = new() { FrequencyHz = 440f };

            Assert.That(graph.TryAddSource(chance, "chance", out int chanceNode), Is.True);
            Assert.That(graph.TryAddSource(pick, "pick", out int pickNode), Is.True);
            Assert.That(graph.TryAddSource(osc, "osc", out int oscNode), Is.True);
            Assert.That(graph.TryAddModulationEdge(chanceNode, pickNode, "trigger", 1f, 0f), Is.True);
            Assert.That(graph.TryAddModulationEdge(pickNode, oscNode, "frequencyHz", 1f, 0f), Is.True);
            Assert.That(graph.TryPrepare(SampleRate, BlockFrames, 1, oscNode, out string error), Is.True, error);

            float[] block = new float[BlockFrames];
            chance.Trigger(0);
            graph.Process(block, 0, block.Length, 1);

            Assert.That(chance.LastResult, Is.True);
            Assert.That(pick.SelectedIndex, Is.EqualTo(1));
            Assert.That(pick.SelectedValue, Is.EqualTo(1_600f));
            Assert.That(osc.FrequencyHz, Is.EqualTo(1_600f).Within(1e-3f));
        }

        [Test]
        public void OneFrameTriggerPulseMidSubBlockTriggersDownstreamSampleHoldAtExactSample()
        {
            DspGraph graph = new();
            DspChance chance = new()
            {
                Mode = DspChanceMode.Plain,
                Probability = 1f,
                HoldResult = false,
            };
            DspSampleHold sh = new()
            {
                UseRandomInput = false,
                InputValue = 0.625f,
                SlewSeconds = 0f,
            };
            Assert.That(graph.TryAddSource(chance, "chance", out int chanceNode), Is.True);
            Assert.That(graph.TryAddSource(sh, "sh", out int shNode), Is.True);
            Assert.That(graph.TryAddModulationEdge(chanceNode, shNode, "trigger", 1f, 0f), Is.True);
            Assert.That(graph.TryPrepare(SampleRate, BlockFrames, 1, shNode, out string error), Is.True, error);

            float[] block = new float[BlockFrames];
            chance.Trigger(13);
            graph.Process(block, 0, block.Length, 1);

            for (int i = 0; i < 13; ++i)
            {
                Assert.That(block[i], Is.EqualTo(0f), $"Expected 0 before pulse at frame 13, saw {block[i]} at frame {i}");
            }

            for (int i = 13; i < BlockFrames; ++i)
            {
                Assert.That(block[i], Is.EqualTo(0.625f), $"Expected 0.625 at and after pulse frame 13, saw {block[i]} at frame {i}");
            }
        }

        [Test]
        public void TinyPrdProbabilityAndExtremeSoftmaxWeightsStayBoundedAndExact()
        {
            DspChance tiny = new() { Mode = DspChanceMode.PseudoRandomDistribution, Probability = 1e-6f };
            double coefficient = tiny.PrdCoefficient;
            Assert.That(0d < coefficient && !double.IsInfinity(coefficient) && !double.IsNaN(coefficient), Is.True);

            float[] extremeWeights = { 100f, 100f, -1_000f };
            float[] scratch = new float[extremeWeights.Length];
            SfxXoshiro256StarStar rng = new(1234UL);
            const int Trials = 10_000;
            for (int i = 0; i < Trials; ++i)
            {
                int chosen = DspPick.PickIndex(extremeWeights, extremeWeights.Length, 1f, scratch, ref rng);
                Assert.That(chosen == 0 || chosen == 1, Is.True, $"Zero-probability index {chosen} must never be chosen");
            }
        }

        [TestCase(1, false, TestName = "A trigger pair fires in connection order at the new level")]
        [TestCase(1, true, TestName = "Swapping trigger wires reverses the hits")]
        [TestCase(32, true, TestName = "All 128 wires work after a short block and after solo")]
        public void ASharedClockDeliversBothHitsAtTheNewLevel(int voices, bool reverse)
        {
            DspGraph graph = new();
            Assert.That(graph.TryAddSource(new PulseTrain(), out int clock), Is.True);
            Assert.That(graph.TryAddNode(new DspChain(), out int bus), Is.True);
            int voice = -1;
            for (int i = 0; i < voices; ++i)
            {
                Assert.That(graph.TryAddSource(new HitPair(), out voice), Is.True);
                Assert.That(graph.TryAddModulationEdge(clock, voice, reverse ? "b" : "a"), Is.True);
                Assert.That(graph.TryAddEdge(voice, bus), Is.True);
                Assert.That(graph.TryAddModulationEdge(clock, voice, "level", 0.5f), Is.True);
                Assert.That(graph.TryAddModulationEdge(clock, voice, reverse ? "a" : "b"), Is.True);
            }

            CheckHits(bus, voices);
            Assert.That(graph.TryPrepare(0, BlockFrames, 1, bus), Is.False);
            Assert.That(graph.TrySolo(-1, bus, voice, out _, out int solo), Is.True);
            CheckHits(solo, 1);

            void CheckHits(int outputNode, int count)
            {
                Assert.That(graph.TryPrepare(96_000, BlockFrames, 1, outputNode, out string error), Is.True, error);
                const int Frames = 48;
                float[] samples = new float[Frames];
                graph.Process(samples, 0, 13, 1);
                graph.Process(samples, 13, Frames - 13, 1);
                float hit = count * (reverse ? 21 : 12) * 0.5f / 512f;
                for (int frame = 0; frame < Frames; ++frame)
                {
                    Assert.That(samples[frame], Is.EqualTo(frame == 11 || frame == 32 ? hit : 0f), $"frame {frame} with {count} voices");
                }
            }
        }

        private sealed class PulseTrain : DspSource
        {
            public override string DisplayName => "Pulse train";
            public override DspPortKind OutputKind => DspPortKind.Control;

            private int _frame;

            public override void Reset()
            {
                _frame = 0;
            }

            public override void Process(float[] buffer, int offset, int count, int channels)
            {
                // The invalid sample in the middle of the first pulse must not cause another rise.
                for (int i = 0; i < count; ++i, ++_frame)
                {
                    bool high = (11 <= _frame && _frame <= 14) || _frame == 32;
                    buffer[offset + i] =
                        _frame == 13 ? float.NaN
                        : high ? 1f
                        : 0f;
                }
            }

            protected override void PrepareCore(int sampleRate, int maxBlockSize, int channels) { }
        }

        private sealed class HitPair : DspSource
        {
            public override string DisplayName => "Hit pair";

            private float _level;
            private float _hit;

            public HitPair()
            {
                RegisterParameter("level", () => _level, value => _level = value);
                RegisterWriteOnlyParameter("a", value => _hit = (_hit * 10f) + _level);
                RegisterWriteOnlyParameter("b", value => _hit = (_hit * 10f) + (2f * _level));
            }

            public override void Process(float[] buffer, int offset, int count, int channels)
            {
                Array.Clear(buffer, offset, count);
                buffer[offset] = _hit / 512f;
                _hit = 0f;
            }

            protected override void PrepareCore(int sampleRate, int maxBlockSize, int channels) { }
        }
    }
}
