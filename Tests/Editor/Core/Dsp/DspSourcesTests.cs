namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System;
    using System.Collections.Generic;
    using NUnit.Framework;

    /// <summary>
    /// Data-driven acoustic, determinism, and contract tests for <see cref="DspSource"/> and the R3 impact sources
    /// (<see cref="DspAdEnvelope"/>, <see cref="DspNoise"/>, <see cref="DspPolyBlepOscillator"/>, and
    /// <see cref="DspResonatorBank"/>). Runs on plain .NET and Unity EditMode.
    /// </summary>
    public sealed class DspSourcesTests
    {
        private const int SampleRate = 48_000;

        private static IEnumerable<TestCaseData> EnvelopeAttackCases()
        {
            float[] attackTimes = { 0.001f, 0.01f, 0.1f, 1.0f, 4.0f };
            DspEnvelopeCurve[] curves = { DspEnvelopeCurve.Linear, DspEnvelopeCurve.Exponential };
            foreach (DspEnvelopeCurve curve in curves)
            {
                foreach (float attackSeconds in attackTimes)
                {
                    yield return new TestCaseData(curve, attackSeconds).SetName($"Envelope.{curve}.Attack{attackSeconds:0.###}s");
                }
            }
        }

        private static IEnumerable<TestCaseData> PinkNoiseCases()
        {
            ulong[] seeds = { 1UL, 42UL, 9001UL };
            int[] sampleRates = { 44_100, 48_000 };
            foreach (int rate in sampleRates)
            {
                foreach (ulong seed in seeds)
                {
                    yield return new TestCaseData(rate, seed).SetName($"PinkNoise.{rate}Hz.Seed{seed}");
                }
            }
        }

        private static IEnumerable<TestCaseData> PolyBlepAliasCases()
        {
            DspWaveform[] waveforms = { DspWaveform.Saw, DspWaveform.Square, DspWaveform.Triangle, DspWaveform.Pulse };
            float[] frequencies = { 110f, 440f, 997f, 1760f, 1973f };
            foreach (DspWaveform waveform in waveforms)
            {
                foreach (float frequency in frequencies)
                {
                    yield return new TestCaseData(waveform, frequency).SetName($"PolyBlep.{waveform}.{frequency:0}Hz");
                }
            }
        }

        private static IEnumerable<TestCaseData> ResonatorRatioCases()
        {
            yield return new TestCaseData(DspResonatorRatioSet.Harmonic, 8, 220f, new float[] { 1f, 2f, 3f, 4f, 5f, 6f, 7f, 8f }).SetName("Resonator.Harmonic.8Modes");
            yield return new TestCaseData(
                DspResonatorRatioSet.Stretched,
                10,
                220f,
                new float[] { 1.000000f, 2.044505f, 3.174902f, 4.427189f, 5.830952f, 7.409453f, 9.180414f, 11.157061f, 13.349157f, 15.763883f }
            ).SetName("Resonator.Stretched.10Modes");
            yield return new TestCaseData(
                DspResonatorRatioSet.Metal,
                12,
                300f,
                new float[] { 1.00f, 1.59f, 2.14f, 2.30f, 2.65f, 2.92f, 3.16f, 3.50f, 3.60f, 4.06f, 4.15f, 4.60f }
            ).SetName("Resonator.Metal.12Modes");
            yield return new TestCaseData(DspResonatorRatioSet.Wood, 8, 260f, new float[] { 1.00f, 1.47f, 2.09f, 2.56f, 3.18f, 3.84f, 4.52f, 5.21f }).SetName(
                "Resonator.Wood.8Modes"
            );
            yield return new TestCaseData(
                DspResonatorRatioSet.Glass,
                12,
                340f,
                new float[] { 1.00f, 2.00f, 2.81f, 3.89f, 4.98f, 6.12f, 7.34f, 8.61f, 9.92f, 11.28f, 12.69f, 14.14f }
            ).SetName("Resonator.Glass.12Modes");
        }

        private static IEnumerable<TestCaseData> ResonatorDecayCases()
        {
            yield return new TestCaseData(0.01f, 0f, DspResonatorExcitation.Click).SetName("Resonator.T60.0.01s.Click");
            yield return new TestCaseData(0.02f, 0f, DspResonatorExcitation.Click).SetName("Resonator.T60.0.02s.Click");
            yield return new TestCaseData(0.05f, 0f, DspResonatorExcitation.Click).SetName("Resonator.T60.0.05s.Click");
            yield return new TestCaseData(0.05f, 0f, DspResonatorExcitation.NoiseBurst).SetName("Resonator.T60.0.05s.NoiseBurst");
            yield return new TestCaseData(0.2f, 0f, DspResonatorExcitation.NoiseBurst).SetName("Resonator.T60.0.2s.UniformDamping");
            yield return new TestCaseData(0.5f, 0f, DspResonatorExcitation.NoiseBurst).SetName("Resonator.T60.0.5s.UniformDamping");
            yield return new TestCaseData(1.2f, 0f, DspResonatorExcitation.NoiseBurst).SetName("Resonator.T60.1.2s.UniformDamping");
            yield return new TestCaseData(0.6f, 0.25f, DspResonatorExcitation.NoiseBurst).SetName("Resonator.T60.0.6s.ModerateSpread");
        }

        private static float[] RenderBlocks(DspSource source, int totalFrames, int blockFrames, int channels)
        {
            float[] output = new float[totalFrames * channels];
            int frame = 0;
            while (frame < totalFrames)
            {
                int chunkFrames = Math.Min(blockFrames, totalFrames - frame);
                source.Process(output, frame * channels, chunkFrames * channels, channels);
                frame += chunkFrames;
            }

            return output;
        }

        private static double FindPeakFrequencyNear(float[] samples, int sampleRate, double expectedHz, double searchHalfFraction)
        {
            int fftSize = 1;
            while (fftSize < samples.Length && fftSize < 32_768)
            {
                fftSize <<= 1;
            }

            int windowLength = Math.Min(fftSize, samples.Length);
            double[] real = new double[fftSize];
            double[] imag = new double[fftSize];
            double denom = Math.Max(1, windowLength - 1);
            for (int index = 0; index < windowLength; ++index)
            {
                double phase = (2d * Math.PI * index) / denom;
                double w = 0.5d * (1d - Math.Cos(phase));
                real[index] = samples[index] * w;
            }

            ComputeRadix2Fft(real, imag);

            double binHz = sampleRate / (double)fftSize;
            int minBin = Math.Max(1, (int)Math.Floor((expectedHz * (1d - searchHalfFraction)) / binHz));
            int maxBin = Math.Min((fftSize / 2) - 1, (int)Math.Ceiling((expectedHz * (1d + searchHalfFraction)) / binHz));
            int bestBin = minBin;
            double bestMagSq = -1d;
            for (int bin = minBin; bin <= maxBin; ++bin)
            {
                double magSq = (real[bin] * real[bin]) + (imag[bin] * imag[bin]);
                if (bestMagSq < magSq)
                {
                    bestMagSq = magSq;
                    bestBin = bin;
                }
            }

            double refinedBin = bestBin;
            if (1 <= bestBin && bestBin < (fftSize / 2) - 1)
            {
                double left = Math.Sqrt((real[bestBin - 1] * real[bestBin - 1]) + (imag[bestBin - 1] * imag[bestBin - 1]));
                double center = Math.Sqrt((real[bestBin] * real[bestBin]) + (imag[bestBin] * imag[bestBin]));
                double right = Math.Sqrt((real[bestBin + 1] * real[bestBin + 1]) + (imag[bestBin + 1] * imag[bestBin + 1]));
                double denominator = left - (2d * center) + right;
                if (1e-12d < Math.Abs(denominator))
                {
                    double delta = 0.5d * (left - right) / denominator;
                    if (-1d <= delta && delta <= 1d)
                    {
                        refinedBin = bestBin + delta;
                    }
                }
            }

            return refinedBin * binHz;
        }

        private static void ComputeRadix2Fft(double[] real, double[] imag)
        {
            int length = real.Length;
            int j = 0;
            for (int i = 1; i < length; ++i)
            {
                int bit = length >> 1;
                while (0 < (j & bit))
                {
                    j ^= bit;
                    bit >>= 1;
                }

                j ^= bit;
                if (i < j)
                {
                    double tempReal = real[i];
                    real[i] = real[j];
                    real[j] = tempReal;
                    double tempImag = imag[i];
                    imag[i] = imag[j];
                    imag[j] = tempImag;
                }
            }

            for (int size = 2; size <= length; size <<= 1)
            {
                int half = size >> 1;
                double angleStep = (-2d * Math.PI) / size;
                double wStepReal = Math.Cos(angleStep);
                double wStepImag = Math.Sin(angleStep);
                for (int start = 0; start < length; start += size)
                {
                    double wReal = 1d;
                    double wImag = 0d;
                    for (int k = 0; k < half; ++k)
                    {
                        int even = start + k;
                        int odd = even + half;
                        double tReal = (wReal * real[odd]) - (wImag * imag[odd]);
                        double tImag = (wReal * imag[odd]) + (wImag * real[odd]);
                        real[odd] = real[even] - tReal;
                        imag[odd] = imag[even] - tImag;
                        real[even] += tReal;
                        imag[even] += tImag;
                        double nextReal = (wReal * wStepReal) - (wImag * wStepImag);
                        wImag = (wReal * wStepImag) + (wImag * wStepReal);
                        wReal = nextReal;
                    }
                }
            }
        }

        [TestCase(0, 256, 1)]
        [TestCase(48_000, 0, 1)]
        [TestCase(48_000, 256, 0)]
        [TestCase(-48_000, 256, 2)]
        public void TryPrepareRefusesNonPositiveLayoutsForAllSources(int sampleRate, int maxBlockSize, int channels)
        {
            DspSource[] sources = { new DspAdEnvelope(), new DspEnvelope(), new DspNoise(), new DspPolyBlepOscillator(), new DspResonatorBank() };
            foreach (DspSource source in sources)
            {
                Assert.That(source.TryPrepare(sampleRate, maxBlockSize, channels), Is.False, source.DisplayName);
            }
        }

        [Test]
        public void ProcessOverwritesExistingBufferAndIgnoresInvalidSlices()
        {
            DspNoise noise = new() { Color = DspNoiseColor.White };
            noise.SetSeed(1234UL);
            Assert.That(noise.TryPrepare(SampleRate, 128, 2), Is.True);

            float[] buffer = new float[256];
            int bufferLength = buffer.Length;
            for (int index = 0; index < bufferLength; ++index)
            {
                buffer[index] = 7.5f;
            }

            float[] snapshot = (float[])buffer.Clone();

            // Invalid shapes leave the entire buffer untouched after each rejected call.
            noise.Process(null, 0, 16, 2);
            Assert.That(buffer, Is.EqualTo(snapshot));
            noise.Process(buffer, -1, 16, 2);
            Assert.That(buffer, Is.EqualTo(snapshot));
            noise.Process(buffer, 0, 15, 2);
            Assert.That(buffer, Is.EqualTo(snapshot));
            noise.Process(buffer, 0, 16, 1);
            Assert.That(buffer, Is.EqualTo(snapshot));
            noise.Process(buffer, 248, 16, 2);
            Assert.That(buffer, Is.EqualTo(snapshot));

            // Valid call overwrites rather than adding onto sentinel values.
            noise.Process(buffer, 0, buffer.Length, 2);
            AudioLevelSummary summary = AudioMeasure.MeasureLevel(buffer, 2);
            Assert.That(summary.HasNonFinite, Is.False);
            Assert.That(summary.Peak, Is.LessThanOrEqualTo(1f));
            Assert.That(summary.Rms, Is.GreaterThan(0.1f));
        }

        [TestCaseSource(nameof(EnvelopeAttackCases))]
        public void EnvelopeCrossesNinetyPercentWithinOneSampleOfAuthoredAttack(DspEnvelopeCurve curve, float attackSeconds)
        {
            DspAdEnvelope envelope = new()
            {
                Curve = curve,
                AttackSeconds = attackSeconds,
                DecaySeconds = 0.5f,
            };
            Assert.That(envelope.TryPrepare(SampleRate, 1024, 1), Is.True);
            Assert.That(envelope.IsActive, Is.False);

            envelope.Trigger(0);
            Assert.That(envelope.IsActive, Is.True);

            // Render long enough to pass the peak cleanly even on exponential rise.
            int totalFrames = (int)Math.Ceiling((attackSeconds * 2.0d + 0.05d) * SampleRate);
            float[] buffer = RenderBlocks(envelope, totalFrames, 1024, 1);

            Assert.That(AudioMeasure.TryMeasureAttackSeconds(buffer, SampleRate, out float measuredSeconds, channels: 1, thresholdFraction: 0.9f), Is.True);
            double errorSamples = Math.Abs(measuredSeconds - attackSeconds) * SampleRate;
            Assert.That(errorSamples, Is.LessThanOrEqualTo(1.0001d), $"curve={curve}, attack={attackSeconds}s, measured={measuredSeconds}s");
        }

        [Test]
        public void EnvelopeTriggerOffsetCompletionPulseAndGateEdgeWorkSampleAccurately()
        {
            DspAdEnvelope envelope = new()
            {
                Curve = DspEnvelopeCurve.Linear,
                AttackSeconds = 0.002f,
                DecaySeconds = 0.005f,
            };
            Assert.That(envelope.TryPrepare(SampleRate, 128, 1), Is.True);

            // Trigger 200 samples ahead (spans across two 128-sample blocks).
            envelope.Trigger(200);
            float[] first = new float[128];
            float[] second = new float[128];
            envelope.Process(first, 0, first.Length, 1);
            envelope.Process(second, 0, second.Length, 1);

            for (int frame = 0; frame < 128; ++frame)
            {
                Assert.That(first[frame], Is.Zero, "frames before trigger offset stay silent");
            }

            for (int frame = 0; frame < 72; ++frame)
            {
                Assert.That(second[frame], Is.Zero, "frames up to sample 199 stay silent");
            }

            Assert.That(second[73], Is.GreaterThan(0f), "envelope rises immediately after sample 200");

            // Drain until completion pulse fires.
            bool sawCompletion = false;
            float[] tail = new float[128];
            for (int block = 0; block < 20; ++block)
            {
                envelope.Process(tail, 0, tail.Length, 1);
                if (envelope.CompletedThisBlock)
                {
                    sawCompletion = true;
                    Assert.That(envelope.CompletionSampleOffset, Is.GreaterThanOrEqualTo(0));
                    Assert.That(envelope.CompletionSampleOffset, Is.LessThan(128));
                    break;
                }
            }

            Assert.That(sawCompletion, Is.True, "completion pulse must fire when decay reaches silence");
            Assert.That(envelope.IsActive, Is.False);

            // Subsequent block writes silence and clears completion pulse.
            envelope.Process(tail, 0, tail.Length, 1);
            Assert.That(envelope.CompletedThisBlock, Is.False);
            Assert.That(AudioMeasure.MeasureLevel(tail, 1).Peak, Is.Zero);

            // Rising gate triggers sample-accurately; holding gate high does not retrigger.
            float[] gate = new float[128];
            for (int frame = 30; frame < 128; ++frame)
            {
                gate[frame] = 1f;
            }

            float[] gated = new float[128];
            envelope.ProcessWithGate(gated, 0, gated.Length, 1, gate, 0);
            Assert.That(gated[29], Is.Zero);
            Assert.That(gated[31], Is.GreaterThan(0f));
        }

        [Test]
        public void EnvelopeExponentialDecayMatchesAuthoredT60()
        {
            DspAdEnvelope envelope = new()
            {
                Curve = DspEnvelopeCurve.Exponential,
                AttackSeconds = 0f,
                DecaySeconds = 0.4f,
            };
            Assert.That(envelope.TryPrepare(SampleRate, 512, 1), Is.True);
            envelope.Trigger(0);
            float[] output = RenderBlocks(envelope, SampleRate, 512, 1);

            Assert.That(output[0], Is.EqualTo(1f).Within(1e-6f));
            Assert.That(AudioMeasure.TryMeasureT60Seconds(output, SampleRate, out float t60, channels: 1), Is.True);
            Assert.That(Math.Abs(t60 - 0.4f) / 0.4f, Is.LessThan(0.10f), $"measured T60 {t60:F3}s vs authored 0.4s");
        }

        [TestCaseSource(nameof(PinkNoiseCases))]
        public void PinkNoiseMeetsMinus3dBPerOctaveSlopeLowDcAndPeakUnderOne(int sampleRate, ulong seed)
        {
            DspNoise noise = new() { Color = DspNoiseColor.Pink };
            noise.SetSeed(seed);
            Assert.That(noise.TryPrepare(sampleRate, 1024, 1), Is.True);

            // Render 6 seconds so Welch spectral slope has tight statistical variance.
            float[] samples = RenderBlocks(noise, sampleRate * 6, 1024, 1);
            AudioLevelSummary level = AudioMeasure.MeasureLevel(samples, 1);

            Assert.That(level.HasNonFinite, Is.False);
            Assert.That(Math.Abs(level.DcOffset), Is.LessThan(0.01f), $"DC={level.DcOffset:F5}");
            Assert.That(level.Peak, Is.LessThan(1f), $"Peak={level.Peak:F5}");
            Assert.That(AudioMeasure.TryMeasureSpectralSlopeDecibelsPerOctave(samples, sampleRate, 100f, 10_000f, out float slope, channels: 1), Is.True);
            Assert.That(slope, Is.InRange(-3.3f, -2.7f), $"Pink noise slope {slope:F3} dB/oct outside -3.0 +/- 0.3");
        }

        [Test]
        public void WhiteNoiseIsFlatLowDcSeedDeterministicAndBlockSizeIndependent()
        {
            Assert.That(new DspNoise().Color, Is.EqualTo(DspNoiseColor.White), "A graph document that names no color plays white noise.");

            DspNoise first = new() { Color = DspNoiseColor.White };
            first.SetSeed(777UL);
            Assert.That(first.TryPrepare(SampleRate, 256, 2), Is.True);
            float[] block256 = RenderBlocks(first, SampleRate * 2, 256, 2);

            first.Reset();
            float[] replay = RenderBlocks(first, SampleRate * 2, 256, 2);
            Assert.That(replay, Is.EqualTo(block256), "Reset must reproduce bit-identical noise");

            DspNoise second = new() { Color = DspNoiseColor.White };
            second.SetSeed(777UL);
            Assert.That(second.TryPrepare(SampleRate, 1024, 2), Is.True);
            float[] block64 = RenderBlocks(second, SampleRate * 2, 64, 2);
            Assert.That(block64, Is.EqualTo(block256), "Block size must not alter noise output");

            DspNoise otherSeed = new() { Color = DspNoiseColor.White };
            otherSeed.SetSeed(778UL);
            Assert.That(otherSeed.TryPrepare(SampleRate, 256, 2), Is.True);
            float[] different = RenderBlocks(otherSeed, 256, 256, 2);
            float[] firstPrefix = new float[512];
            Array.Copy(block256, 0, firstPrefix, 0, 512);
            Assert.That(different, Is.Not.EqualTo(firstPrefix));

            AudioLevelSummary level = AudioMeasure.MeasureLevel(block256, 2);
            Assert.That(Math.Abs(level.DcOffset), Is.LessThan(0.01f));
            Assert.That(level.Peak, Is.LessThanOrEqualTo(1f));
            Assert.That(AudioMeasure.TryMeasureSpectralSlopeDecibelsPerOctave(block256, SampleRate, 100f, 10_000f, out float slope, channels: 2), Is.True);
            Assert.That(Math.Abs(slope), Is.LessThan(0.5f), $"White noise slope {slope:F3} dB/oct should be near 0");
        }

        [TestCaseSource(nameof(PolyBlepAliasCases))]
        public void PolyBlepOscillatorKeepsAliasFloorAtLeast50dBBelowFundamental(DspWaveform waveform, float frequencyHz)
        {
            DspPolyBlepOscillator osc = new()
            {
                Waveform = waveform,
                FrequencyHz = frequencyHz,
                PulseWidth = 0.25f,
            };
            Assert.That(osc.TryPrepare(SampleRate, 512, 1), Is.True);

            float[] samples = RenderBlocks(osc, 16_384, 512, 1);
            float minBandHz = Math.Min(20f * frequencyHz, SampleRate * 0.25f);
            Assert.That(AudioMeasure.TryMeasureAliasFloorDecibels(samples, SampleRate, frequencyHz, minBandHz, out float aliasFloorDb, channels: 1), Is.True);
            Assert.That(aliasFloorDb, Is.LessThanOrEqualTo(-50f), $"{waveform} at {frequencyHz} Hz measured {aliasFloorDb:F2} dB above {minBandHz:F0} Hz");

            Assert.That(AudioMeasure.TryMeasurePitchHz(samples, SampleRate, out float measuredHz, channels: 1, minimumHz: 50f, maximumHz: 4000f), Is.True);
            Assert.That(Math.Abs(measuredHz - frequencyHz) / frequencyHz, Is.LessThan(0.005f), $"pitch {measuredHz:F2} Hz vs {frequencyHz:F2} Hz");
        }

        [TestCase(440f)]
        [TestCase(997f)]
        [TestCase(1973f)]
        public void NaiveSawControlFailsThe50dBAliasFloorProbe(float frequencyHz)
        {
            float[] naive = new float[16_384];
            double phase = 0d;
            double dt = frequencyHz / (double)SampleRate;
            int naiveLength = naive.Length;
            for (int frame = 0; frame < naiveLength; ++frame)
            {
                naive[frame] = (float)((2d * phase) - 1d);
                phase += dt;
                if (1d <= phase)
                {
                    phase -= 1d;
                }
            }

            float minBandHz = Math.Min(20f * frequencyHz, SampleRate * 0.25f);
            Assert.That(AudioMeasure.TryMeasureAliasFloorDecibels(naive, SampleRate, frequencyHz, minBandHz, out float aliasFloorDb, channels: 1), Is.True);
            Assert.That(aliasFloorDb, Is.GreaterThan(-35f), $"Naive saw control at {frequencyHz} Hz must show strong aliasing (measured {aliasFloorDb:F2} dB)");
        }

        [Test]
        public void PolyBlepOscillatorIsDcBalancedResettableAndBlockSizeIndependent()
        {
            DspPolyBlepOscillator osc = new()
            {
                Waveform = DspWaveform.Pulse,
                FrequencyHz = 480f,
                PulseWidth = 0.2f,
            };
            Assert.That(osc.TryPrepare(SampleRate, 1024, 1), Is.True);
            float[] full = RenderBlocks(osc, SampleRate, 256, 1);

            AudioLevelSummary level = AudioMeasure.MeasureLevel(full, 1);
            Assert.That(Math.Abs(level.DcOffset), Is.LessThan(0.01f), "asymmetric pulse wave must remain DC-balanced");

            osc.Reset();
            float[] chunked = RenderBlocks(osc, SampleRate, 64, 1);
            Assert.That(chunked, Is.EqualTo(full), "Reset + smaller blocks must match bit-identically");
        }

        [TestCase(true)]
        [TestCase(false)]
        public void TheDecimatorAnswersAnImpulseTheSameWayWhereverItLands(bool isFirstOfPair)
        {
            // 40 impulses, 23 pairs apart, land on every place of a history that is shorter than their distance.
            const int spacing = 23;
            const int responseFrames = 17;
            DspHalfRateDecimator decimator = new();
            double[] expected = new double[spacing];
            for (int frame = 0; frame < spacing * 40; ++frame)
            {
                int age = frame % spacing;
                double impulse = age == 0 ? 1d : 0d;
                double output = isFirstOfPair ? decimator.Process(impulse, 0d) : decimator.Process(0d, impulse);
                if (frame < spacing)
                {
                    expected[age] = output;
                }

                Assert.That(output, Is.EqualTo(expected[age]), $"frame {frame}");
            }

            // The 33 taps split into 16 for the first input of a pair and 17 for the second, each symmetric around the delay.
            int count = isFirstOfPair ? responseFrames - 1 : responseFrames;
            double sum = 0d;
            for (int frame = 0; frame < spacing; ++frame)
            {
                sum += expected[frame];
                Assert.That(expected[frame], Is.EqualTo(frame < count ? expected[count - 1 - frame] : 0d), $"frame {frame}");
            }

            Assert.That(count / 2, Is.EqualTo(DspHalfRateDecimator.LatencySamples));
            Assert.That(sum, Is.EqualTo(0.5d).Within(1e-3d), "each input of a pair carries half of a steady signal");
        }

        [Test]
        public void ASineIsPureAndReachesFullScaleWithNoDelay()
        {
            DspPolyBlepOscillator osc = new()
            {
                Waveform = DspWaveform.Sine,
                FrequencyHz = 1_000f,
                PulseWidth = 0.1f,
            };
            Assert.That(osc.LatencySamples, Is.Zero);
            Assert.That(osc.TryPrepare(SampleRate, 512, 1), Is.True);
            float[] samples = RenderBlocks(osc, SampleRate, 512, 1);

            Assert.That(samples[0], Is.Zero);
            Assert.That(AudioMeasure.MeasureLevel(samples, 1).Peak, Is.EqualTo(1f).Within(1e-4f));

            // Everything that is not the 1 kHz fundamental: harmonics, aliases and rounding.
            double inPhase = 0d;
            double total = 0d;
            for (int frame = 0; frame < SampleRate; ++frame)
            {
                inPhase += samples[frame] * Math.Sin((2d * Math.PI * (frame % 48)) / 48d);
                total += (double)samples[frame] * samples[frame];
            }

            double fundamental = (2d * inPhase * inPhase) / SampleRate;
            double distortionDecibels = 10d * Math.Log10(Math.Max(1e-30d, (total - fundamental) / total));
            Assert.That(distortionDecibels, Is.LessThan(-90d));

            osc.Reset();
            Assert.That(RenderBlocks(osc, SampleRate, 37, 1), Is.EqualTo(samples), "Reset and other blocks must replay the same bits");
        }

        [TestCase(DspWaveform.Saw, 2, 6, true)]
        [TestCase(DspWaveform.Sine, 0, 10, true)]
        [TestCase(DspWaveform.Sine, 2, 6, true)]
        [TestCase(DspWaveform.Sine, 4, 6, true)]
        [TestCase(DspWaveform.Sine, 2, 5, false)]
        [TestCase(DspWaveform.Sine, 6, 6, false)]
        [TestCase(DspWaveform.Sine, -2, 6, false)]
        public void AnOscillatorWritesExactlyItsSliceOrNothing(DspWaveform waveform, int offset, int count, bool isValid)
        {
            const float untouched = 9f;
            DspPolyBlepOscillator osc = new() { Waveform = waveform, FrequencyHz = 1_000f };
            Assert.That(osc.TryPrepare(SampleRate, 8, 2), Is.True);
            float[] buffer = new float[10];
            Array.Fill(buffer, untouched);

            osc.Process(buffer, offset, count, 2);

            for (int index = 0; index < 10; ++index)
            {
                bool written = isValid && offset <= index && index < offset + count;
                Assert.That(buffer[index] == untouched, Is.EqualTo(!written), $"sample {index}");
            }
        }

        [Test]
        public void ASineAppliesItsGainAndFrequencyLimitToEveryChannel()
        {
            const int lowRate = 8_000;
            DspPolyBlepOscillator osc = new()
            {
                Waveform = DspWaveform.Sine,
                FrequencyHz = 20_000f,
                Gain = 0.5f,
            };
            Assert.That(osc.TryPrepare(lowRate, 64, 2), Is.True);
            float[] samples = RenderBlocks(osc, 640, 64, 2);

            // 20 kHz is above the 0.45 limit, so 8 kHz audio plays 3.6 kHz.
            float worst = 0f;
            for (int frame = 0; frame < 640; ++frame)
            {
                float expected = (float)(0.5d * Math.Sin(2d * Math.PI * 0.45d * frame));
                worst = Math.Max(worst, Math.Max(Math.Abs(samples[frame * 2] - expected), Math.Abs(samples[(frame * 2) + 1] - expected)));
            }

            Assert.That(worst, Is.LessThan(1e-6f));
        }

        [TestCaseSource(nameof(ResonatorRatioCases))]
        public void ResonatorBankProducesPartialsWithinOnePercentOfAuthoredRatios(DspResonatorRatioSet ratioSet, int modeCount, float baseFrequencyHz, float[] expectedRatios)
        {
            DspResonatorBank bank = new()
            {
                RatioSet = ratioSet,
                ModeCount = modeCount,
                BaseFrequencyHz = baseFrequencyHz,
                DecaySeconds = 0.8f,
                DampingSpread = 0.1f,
                BrightnessTilt = 0.2f,
                Excitation = DspResonatorExcitation.Click,
            };
            bank.SetSeed(101UL);
            Assert.That(bank.TryPrepare(SampleRate, 512, 1), Is.True);

            bank.Trigger(0, 1f);
            float[] samples = RenderBlocks(bank, 32_768, 512, 1);

            AudioLevelSummary level = AudioMeasure.MeasureLevel(samples, 1);
            Assert.That(level.HasNonFinite, Is.False);
            Assert.That(Math.Abs(level.DcOffset), Is.LessThan(0.01f), $"DC={level.DcOffset:F5}");
            Assert.That(level.Peak, Is.GreaterThan(0.05f));

            float[] reportedRatios = new float[modeCount];
            int copied = bank.CopyModeRatios(reportedRatios);
            Assert.That(copied, Is.EqualTo(modeCount));

            for (int mode = 0; mode < modeCount; ++mode)
            {
                Assert.That(reportedRatios[mode], Is.EqualTo(expectedRatios[mode]).Within(1e-4f));
                double expectedHz = baseFrequencyHz * expectedRatios[mode];
                if (SampleRate * 0.42d <= expectedHz)
                {
                    continue;
                }

                // Bound the search window below half the gap to any neighboring mode so closely spaced metal modes stay distinct.
                double searchHalfFraction = 0.04d;
                for (int other = 0; other < modeCount; ++other)
                {
                    if (other == mode)
                    {
                        continue;
                    }

                    double neighborHz = baseFrequencyHz * expectedRatios[other];
                    double halfGapFraction = (0.45d * Math.Abs(neighborHz - expectedHz)) / expectedHz;
                    if (0.005d < halfGapFraction && halfGapFraction < searchHalfFraction)
                    {
                        searchHalfFraction = halfGapFraction;
                    }
                }

                double peakHz = FindPeakFrequencyNear(samples, SampleRate, expectedHz, searchHalfFraction);
                double relativeError = Math.Abs(peakHz - expectedHz) / expectedHz;
                Assert.That(relativeError, Is.LessThan(0.01d), $"mode {mode} ({ratioSet}): peak {peakHz:F2} Hz vs expected {expectedHz:F2} Hz");
            }
        }

        [TestCaseSource(nameof(ResonatorDecayCases))]
        public void ResonatorBankMatchesT60Within20PercentAndSilencesAfterThreeTimesLongestT60(float decaySeconds, float dampingSpread, DspResonatorExcitation excitation)
        {
            DspResonatorBank bank = new()
            {
                RatioSet = DspResonatorRatioSet.Stretched,
                ModeCount = 8,
                BaseFrequencyHz = 280f,
                DecaySeconds = decaySeconds,
                DampingSpread = dampingSpread,
                Excitation = excitation,
                ExcitationDurationSeconds = Math.Min(0.004f, decaySeconds * 0.05f),
            };
            bank.SetSeed(42UL);
            Assert.That(bank.TryPrepare(SampleRate, 512, 1), Is.True);

            bank.Trigger(0, 0.9f);
            int threeT60Frames = (int)Math.Ceiling(((decaySeconds * 3.0d) + 0.005d) * SampleRate);
            int totalFrames = threeT60Frames + 1024;
            float[] fullCapture = new float[totalFrames];
            int stopBlockStart = -1;
            bool wasActive = bank.IsActive;
            int rendered = 0;
            while (rendered < totalFrames)
            {
                int chunk = Math.Min(64, totalFrames - rendered);
                bank.Process(fullCapture, rendered, chunk, 1);
                if (wasActive && !bank.IsActive)
                {
                    stopBlockStart = rendered;
                    wasActive = false;
                }

                rendered += chunk;
            }

            int ringFrames = Math.Min(fullCapture.Length, Math.Max(256, (int)Math.Ceiling((decaySeconds * 2.5d) * SampleRate)));
            AudioLevelSummary ringLevel = AudioMeasure.MeasureLevel(fullCapture, 0, ringFrames, 1);
            Assert.That(ringLevel.HasNonFinite, Is.False);
            Assert.That(Math.Abs(ringLevel.DcOffset), Is.LessThan(0.01f));
            Assert.That(AudioMeasure.TryMeasureT60Seconds(fullCapture, 0, ringFrames, SampleRate, out float measuredT60, channels: 1), Is.True);
            Assert.That(Math.Abs(measuredT60 - decaySeconds) / decaySeconds, Is.LessThan(0.20f), $"measured T60 {measuredT60:F4}s vs authored {decaySeconds:F4}s");

            // Check the exact active-to-inactive transition for click-free decay into silence.
            Assert.That(stopBlockStart, Is.GreaterThanOrEqualTo(0), "bank must transition to inactive during capture");
            Assert.That(stopBlockStart, Is.LessThanOrEqualTo(threeT60Frames), "bank must finish by 3*T60");
            int transitionSearchEnd = Math.Min(fullCapture.Length - 1, stopBlockStart + 64);
            int lastNonZero = -1;
            for (int frame = transitionSearchEnd; 0 <= frame; --frame)
            {
                if (fullCapture[frame] != 0f)
                {
                    lastNonZero = frame;
                    break;
                }
            }

            Assert.That(lastNonZero, Is.GreaterThanOrEqualTo(0));
            Assert.That(Math.Abs(fullCapture[lastNonZero]), Is.LessThan(1e-4f), $"sample right before silence cutoff was {fullCapture[lastNonZero]:E3}");

            AudioLevelSummary tailLevel = AudioMeasure.MeasureLevel(fullCapture, threeT60Frames, 1024, 1);
            Assert.That(tailLevel.Peak, Is.LessThanOrEqualTo(1e-5f), $"tail peak {tailLevel.Peak:E3} after 3*T60");
            Assert.That(bank.IsActive, Is.False, "one-shot resonator bank must report inactive once its tail finishes");
        }

        [Test]
        public void ResonatorBankVelocityTracksLevelAndBrightnessAndCustomRatiosAreDeterministic()
        {
            DspResonatorBank bank = new()
            {
                ModeCount = 8,
                BaseFrequencyHz = 240f,
                DecaySeconds = 0.5f,
                DampingSpread = 0.2f,
                Excitation = DspResonatorExcitation.NoiseBurst,
            };
            float[] customRatios = { 1f, 1.5f, 2.25f, 3.1f, 4.4f, 5.8f, 7.2f, 9.0f };
            Assert.That(bank.TrySetCustomRatios(customRatios), Is.True);
            bank.SetSeed(555UL);
            Assert.That(bank.TryPrepare(SampleRate, 512, 1), Is.True);

            bank.Trigger(0, 0.2f);
            float[] soft = RenderBlocks(bank, 24_000, 512, 1);

            bank.Reset();
            bank.Trigger(0, 0.95f);
            float[] hard = RenderBlocks(bank, 24_000, 512, 1);

            AudioLevelSummary softLevel = AudioMeasure.MeasureLevel(soft, 1);
            AudioLevelSummary hardLevel = AudioMeasure.MeasureLevel(hard, 1);
            Assert.That(hardLevel.Rms, Is.GreaterThan(softLevel.Rms * 2f), "harder velocity produces louder impact");

            Assert.That(AudioMeasure.TryMeasureSpectralCentroid(soft, SampleRate, out float softCentroid, channels: 1), Is.True);
            Assert.That(AudioMeasure.TryMeasureSpectralCentroid(hard, SampleRate, out float hardCentroid, channels: 1), Is.True);
            Assert.That(hardCentroid, Is.GreaterThan(softCentroid), $"harder hit centroid ({hardCentroid:F1} Hz) must exceed soft hit ({softCentroid:F1} Hz)");

            // Same seed + Reset reproduces bit-identical output across block sizes.
            bank.Reset();
            bank.Trigger(0, 0.95f);
            float[] hardReplay = RenderBlocks(bank, 24_000, 128, 1);
            Assert.That(hardReplay, Is.EqualTo(hard));

            // Check one custom partial frequency.
            double expectedPartial = 240d * 2.25d;
            double foundPartial = FindPeakFrequencyNear(hard, SampleRate, expectedPartial, 0.04d);
            Assert.That(Math.Abs(foundPartial - expectedPartial) / expectedPartial, Is.LessThan(0.01d));

            // Oversized, non-finite, or overflow-extrapolated tables are refused while preserving installed ratios.
            float[] readBack = new float[8];
            float[] tooMany = new float[DspResonatorBank.MaximumModeCount + 1];
            int tooManyLength = tooMany.Length;
            for (int index = 0; index < tooManyLength; ++index)
            {
                tooMany[index] = index + 1f;
            }

            Assert.That(bank.TrySetCustomRatios(tooMany), Is.False);
            Assert.That(bank.CopyModeRatios(readBack), Is.EqualTo(8));
            Assert.That(readBack, Is.EqualTo(customRatios));

            Assert.That(bank.TrySetCustomRatios(new float[] { 1f, float.NaN }), Is.False);
            Assert.That(bank.CopyModeRatios(readBack), Is.EqualTo(8));
            Assert.That(readBack, Is.EqualTo(customRatios));

            Assert.That(bank.TrySetCustomRatios(new float[] { float.MaxValue }), Is.False);
            Assert.That(bank.CopyModeRatios(readBack), Is.EqualTo(8));
            Assert.That(readBack, Is.EqualTo(customRatios));
        }

        [Test]
        public void EnvelopeSetGateHoldAndStereoSlicePreserveSurroundingSamples()
        {
            DspAdEnvelope envelope = new()
            {
                Curve = DspEnvelopeCurve.Linear,
                AttackSeconds = 0.001f,
                DecaySeconds = 0.01f,
            };
            Assert.That(envelope.TryPrepare(SampleRate, 64, 2), Is.True);
            envelope.SetGate(true);
            float[] stereoBuffer = new float[160];
            stereoBuffer[0] = 3.25f;
            stereoBuffer[159] = -2.5f;
            envelope.Process(stereoBuffer, 8, 128, 2);
            Assert.That(stereoBuffer[0], Is.EqualTo(3.25f), "prefix outside slice stays untouched");
            Assert.That(stereoBuffer[159], Is.EqualTo(-2.5f), "suffix outside slice stays untouched");
            Assert.That(stereoBuffer[10], Is.EqualTo(stereoBuffer[11]), "stereo channels match on envelope frames");
            Assert.That(stereoBuffer[10], Is.GreaterThan(0f));

            // Holding gate high does not retrigger once finished.
            float[] drain = new float[128];
            for (int block = 0; block < 16; ++block)
            {
                envelope.SetGate(true);
                envelope.Process(drain, 0, drain.Length, 2);
            }

            Assert.That(envelope.IsActive, Is.False);
        }

        [TestCase(DspPolyBlepOscillator.MinimumPulseWidth)]
        [TestCase(DspPolyBlepOscillator.MaximumPulseWidth)]
        public void PolyBlepOscillatorMeetsAliasFloorAtExtremePulseWidths(float pulseWidth)
        {
            DspPolyBlepOscillator osc = new()
            {
                Waveform = DspWaveform.Pulse,
                FrequencyHz = 1973f,
                PulseWidth = pulseWidth,
            };
            Assert.That(osc.TryPrepare(SampleRate, 512, 2), Is.True);
            float[] stereo = RenderBlocks(osc, 16_384, 512, 2);
            Assert.That(AudioMeasure.TryMeasureAliasFloorDecibels(stereo, SampleRate, 1973f, 12_000f, out float aliasDb, channels: 2), Is.True);
            Assert.That(aliasDb, Is.LessThanOrEqualTo(-50f), $"PulseWidth={pulseWidth} measured {aliasDb:F2} dB");
        }

        [Test]
        public void ResonatorBankHandlesOffsetRetriggerLiveEditsAndOutOfBandModesWithoutClicks()
        {
            DspResonatorBank bank = new()
            {
                BaseFrequencyHz = float.NaN,
                DecaySeconds = float.PositiveInfinity,
                BrightnessTilt = float.NegativeInfinity,
                DampingSpread = float.NaN,
                Excitation = DspResonatorExcitation.Click,
            };
            Assert.That(bank.BaseFrequencyHz, Is.EqualTo(DspResonatorBank.DefaultBaseFrequencyHz));
            Assert.That(bank.DecaySeconds, Is.EqualTo(DspResonatorBank.DefaultDecaySeconds));
            Assert.That(bank.TryPrepare(SampleRate, 128, 2), Is.True);

            bank.Trigger(40, 0.8f);
            float[] blockWithOffset = new float[256];
            bank.Process(blockWithOffset, 0, blockWithOffset.Length, 2);
            for (int frame = 0; frame < 40; ++frame)
            {
                Assert.That(blockWithOffset[frame * 2], Is.Zero);
                Assert.That(blockWithOffset[(frame * 2) + 1], Is.Zero);
            }

            Assert.That(Math.Abs(blockWithOffset[41 * 2]), Is.GreaterThan(0f));
            Assert.That(blockWithOffset[41 * 2], Is.EqualTo(blockWithOffset[(41 * 2) + 1]));

            // Retrigger while already active keeps finite non-zero output.
            bank.Trigger(10, 1f);
            bank.Process(blockWithOffset, 0, blockWithOffset.Length, 2);
            AudioLevelSummary retriggered = AudioMeasure.MeasureLevel(blockWithOffset, 2);
            Assert.That(retriggered.HasNonFinite, Is.False);
            Assert.That(retriggered.Peak, Is.GreaterThan(0.01f));

            // Shortening DecaySeconds mid-ring decays smoothly rather than hard-stopping at frame 2400.
            DspResonatorBank liveDecay = new()
            {
                ModeCount = 1,
                BaseFrequencyHz = 220f,
                DecaySeconds = 0.5f,
                Excitation = DspResonatorExcitation.Click,
            };
            Assert.That(liveDecay.TryPrepare(SampleRate, 256, 1), Is.True);
            liveDecay.Trigger(0, 1f);
            float[] beforeEdit = RenderBlocks(liveDecay, 2_400, 200, 1);
            liveDecay.DecaySeconds = 0.01f;
            float[] afterEdit = RenderBlocks(liveDecay, 256, 256, 1);
            Assert.That(liveDecay.IsActive, Is.True, "shortening DecaySeconds must not abruptly silence a sounding tail");
            Assert.That(Math.Abs(afterEdit[0]), Is.GreaterThan(0.01f), "tail continues smoothly after shortening DecaySeconds");
            int beforeLength = beforeEdit.Length;
            float boundaryStep = Math.Abs(afterEdit[0] - beforeEdit[beforeLength - 1]);
            float prevStep = Math.Abs(beforeEdit[beforeLength - 1] - beforeEdit[beforeLength - 2]);
            Assert.That(boundaryStep, Is.LessThan(Math.Max(0.05f, prevStep * 4f)), "no sudden drop to zero at DecaySeconds edit");

            // Pushing a sounding mode out of band lets it fade smoothly without a click, ignores new strikes, and falls silent.
            DspResonatorBank outOfBand = new()
            {
                ModeCount = 1,
                BaseFrequencyHz = 220f,
                DecaySeconds = 0.05f,
                Excitation = DspResonatorExcitation.Click,
            };
            Assert.That(outOfBand.TryPrepare(SampleRate, 64, 1), Is.True);
            outOfBand.Trigger(0, 1f);
            float[] initial = new float[64];
            outOfBand.Process(initial, 0, initial.Length, 1);
            Assert.That(outOfBand.TrySetCustomRatios(new float[] { 100f }), Is.True);
            float[] fading = new float[64];
            outOfBand.Process(fading, 0, fading.Length, 1);
            Assert.That(AudioMeasure.MeasureLevel(fading, 1).Peak, Is.GreaterThan(0.01f), "out-of-band mode fades instead of cutting to zero");
            int initialLength = initial.Length;
            float outOfBandBoundaryStep = Math.Abs(fading[0] - initial[initialLength - 1]);
            float outOfBandPrevStep = Math.Abs(initial[initialLength - 1] - initial[initialLength - 2]);
            Assert.That(outOfBandBoundaryStep, Is.LessThan(Math.Max(0.05f, outOfBandPrevStep * 4f)), "no sudden drop to zero when mode goes out of band");
            float[] tail = RenderBlocks(outOfBand, SampleRate / 2, 256, 1);
            Assert.That(outOfBand.IsActive, Is.False, "fading out-of-band mode still falls silent");
            Assert.That(AudioMeasure.MeasureLevel(tail, 1).HasNonFinite, Is.False);
            outOfBand.Trigger(0, 1f);
            float[] afterRetrigger = RenderBlocks(outOfBand, 256, 64, 1);
            Assert.That(AudioMeasure.MeasureLevel(afterRetrigger, 1).Peak, Is.Zero, "out-of-band mode gets no energy from new strikes");
            Assert.That(outOfBand.IsActive, Is.False);

            // Switching Excitation mid-strike finishes the running noise burst cleanly.
            DspResonatorBank midStrike = new()
            {
                ModeCount = 4,
                BaseFrequencyHz = 220f,
                DecaySeconds = 0.2f,
                Excitation = DspResonatorExcitation.NoiseBurst,
                ExcitationDurationSeconds = 0.01f,
            };
            midStrike.SetSeed(99UL);
            Assert.That(midStrike.TryPrepare(SampleRate, 64, 1), Is.True);
            midStrike.Trigger(0, 1f);
            float[] burstFirst = new float[64];
            midStrike.Process(burstFirst, 0, burstFirst.Length, 1);
            midStrike.Excitation = DspResonatorExcitation.Click;
            float[] burstSecond = new float[64];
            midStrike.Process(burstSecond, 0, burstSecond.Length, 1);

            DspResonatorBank reference = new()
            {
                ModeCount = 4,
                BaseFrequencyHz = 220f,
                DecaySeconds = 0.2f,
                Excitation = DspResonatorExcitation.NoiseBurst,
                ExcitationDurationSeconds = 0.01f,
            };
            reference.SetSeed(99UL);
            Assert.That(reference.TryPrepare(SampleRate, 64, 1), Is.True);
            reference.Trigger(0, 1f);
            float[] refFirst = new float[64];
            float[] refSecond = new float[64];
            reference.Process(refFirst, 0, refFirst.Length, 1);
            reference.Process(refSecond, 0, refSecond.Length, 1);
            Assert.That(burstSecond, Is.EqualTo(refSecond), "active strike keeps its captured excitation shape");
        }

        [Test]
        public void RandomGeneratorsResetInPlaceWithoutReallocating()
        {
            SfxXoshiro256StarStar rng = new(42UL);
            ulong first = rng.NextUInt64();
            ulong second = rng.NextUInt64();
            rng.Reset();
            Assert.That(rng.NextUInt64(), Is.EqualTo(first));
            Assert.That(rng.NextUInt64(), Is.EqualTo(second));

            rng.Reset(99UL);
            Assert.That(rng.Seed, Is.EqualTo(99UL));
            Assert.That(rng.NextUInt64(), Is.EqualTo(new SfxXoshiro256StarStar(99UL).NextUInt64()));

            SfxRandomStream stream = new(42UL);
            double firstGaussian = stream.NextGaussian(0d, 1d);
            double firstUniform = stream.NextDouble();
            stream.Reset();
            Assert.That(stream.NextGaussian(0d, 1d), Is.EqualTo(firstGaussian));
            Assert.That(stream.NextDouble(), Is.EqualTo(firstUniform));

            stream.Reset(100UL);
            Assert.That(stream.Seed, Is.EqualTo(100UL));
            Assert.That(stream.NextDouble(), Is.EqualTo(new SfxRandomStream(100UL).NextDouble()));
        }
    }
}
