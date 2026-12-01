namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System;
    using System.Collections.Generic;
    using NUnit.Framework;

    /// <summary>
    /// Data-driven acoustic, determinism, and contract tests for the R6 sources
    /// (<see cref="DspKarplusString"/>, <see cref="DspFmBell"/>, <see cref="DspThud"/>,
    /// <see cref="DspDust"/>, and <see cref="DspParticle"/>). Runs on plain .NET and Unity EditMode.
    /// </summary>
    public sealed class DspPluckAndImpactSourcesTests
    {
        private const int SampleRate = 48_000;

        private static IEnumerable<TestCaseData> KarplusPitchCases()
        {
            float[] frequencies = { 110f, 220f, 440f, 880f, 1_318.5f, 2_000f };
            foreach (float frequency in frequencies)
            {
                yield return new TestCaseData(frequency).SetName($"KarplusString.Pitch.{frequency:0.#}Hz");
            }
        }

        private static IEnumerable<TestCaseData> KarplusDecayCases()
        {
            yield return new TestCaseData(220f, 0.35f, 0.15f).SetName("KarplusString.T60.220Hz.0.35s");
            yield return new TestCaseData(440f, 0.80f, 0.20f).SetName("KarplusString.T60.440Hz.0.80s");
            yield return new TestCaseData(880f, 1.20f, 0.25f).SetName("KarplusString.T60.880Hz.1.20s");
            yield return new TestCaseData(4_000f, 1.20f, 1.00f).SetName("KarplusString.T60.4000Hz.1.20s.FullDamping");
        }

        private static IEnumerable<TestCaseData> FmBellSidebandCases()
        {
            yield return new TestCaseData(1_000f, 0.25f, 2.0f).SetName("FmBell.Sidebands.1000Hz.Ratio0.25");
            yield return new TestCaseData(1_200f, 1.40f, 2.5f).SetName("FmBell.Sidebands.1200Hz.Ratio1.4");
            yield return new TestCaseData(800f, 2.13f, 2.2f).SetName("FmBell.Sidebands.800Hz.Ratio2.13");
        }

        private static IEnumerable<TestCaseData> ThudEnvelopeCases()
        {
            yield return new TestCaseData(240f, 60f, 0.08f).SetName("Thud.Envelope.240To60Hz.80ms");
            yield return new TestCaseData(360f, 80f, 0.12f).SetName("Thud.Envelope.360To80Hz.120ms");
            yield return new TestCaseData(180f, 45f, 0.15f).SetName("Thud.Envelope.180To45Hz.150ms");
        }

        private static IEnumerable<TestCaseData> DustDensityCases()
        {
            yield return new TestCaseData(80f, 101UL).SetName("Dust.Density80Hz.Seed101");
            yield return new TestCaseData(150f, 202UL).SetName("Dust.Density150Hz.Seed202");
            yield return new TestCaseData(300f, 303UL).SetName("Dust.Density300Hz.Seed303");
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

        private static double[] ComputeMagnitudeSpectrum(float[] samples, int offset, int fftSize)
        {
            double[] real = new double[fftSize];
            double[] imag = new double[fftSize];
            double denom = Math.Max(1, fftSize - 1);
            for (int index = 0; index < fftSize; ++index)
            {
                double window = 0.5d * (1d - Math.Cos((2d * Math.PI * index) / denom));
                real[index] = samples[offset + index] * window;
            }

            RunRadix2Fft(real, imag);
            int half = fftSize / 2;
            double[] magnitudes = new double[half + 1];
            for (int bin = 0; bin <= half; ++bin)
            {
                magnitudes[bin] = Math.Sqrt((real[bin] * real[bin]) + (imag[bin] * imag[bin]));
            }

            return magnitudes;
        }

        private static void RunRadix2Fft(double[] real, double[] imag)
        {
            int n = real.Length;
            int j = 0;
            for (int i = 1; i < n; ++i)
            {
                int bit = n >> 1;
                while ((j & bit) != 0)
                {
                    j ^= bit;
                    bit >>= 1;
                }

                j ^= bit;
                if (i < j)
                {
                    (real[i], real[j]) = (real[j], real[i]);
                    (imag[i], imag[j]) = (imag[j], imag[i]);
                }
            }

            for (int length = 2; length <= n; length <<= 1)
            {
                double angle = (-2d * Math.PI) / length;
                double wLenReal = Math.Cos(angle);
                double wLenImag = Math.Sin(angle);
                int half = length >> 1;
                for (int start = 0; start < n; start += length)
                {
                    double wReal = 1d;
                    double wImag = 0d;
                    for (int offset = 0; offset < half; ++offset)
                    {
                        int u = start + offset;
                        int v = u + half;
                        double vReal = (real[v] * wReal) - (imag[v] * wImag);
                        double vImag = (real[v] * wImag) + (imag[v] * wReal);
                        real[v] = real[u] - vReal;
                        imag[v] = imag[u] - vImag;
                        real[u] += vReal;
                        imag[u] += vImag;

                        double nextReal = (wReal * wLenReal) - (wImag * wLenImag);
                        wImag = (wReal * wLenImag) + (wImag * wLenReal);
                        wReal = nextReal;
                    }
                }
            }
        }

        private static int FindLocalPeakBin(double[] magnitudes, int centerBin, int halfWindow)
        {
            int start = Math.Max(1, centerBin - halfWindow);
            int end = Math.Min(magnitudes.Length - 1, centerBin + halfWindow);
            int bestBin = start;
            double bestMag = magnitudes[start];
            for (int bin = start + 1; bin <= end; ++bin)
            {
                if (bestMag < magnitudes[bin])
                {
                    bestMag = magnitudes[bin];
                    bestBin = bin;
                }
            }

            return bestBin;
        }

        [TestCaseSource(nameof(KarplusPitchCases))]
        public void KarplusStringTracksAuthoredPitchWithinFiftyCents(float frequencyHz)
        {
            DspKarplusString pluck = new()
            {
                FrequencyHz = frequencyHz,
                DecaySeconds = 1.5f,
                Brightness = 0.85f,
                Damping = 0.2f,
                Velocity = 1f,
            };
            pluck.SetSeed(77UL);
            Assert.That(pluck.TryPrepare(SampleRate, 256, 1), Is.True);
            pluck.Trigger(0);

            float[] samples = RenderBlocks(pluck, SampleRate / 2, 256, 1);
            AudioLevelSummary level = AudioMeasure.MeasureLevel(samples);
            Assert.That(level.HasNonFinite, Is.False);
            Assert.That(0.01f < level.Peak, Is.True);
            Assert.That(Math.Abs(level.DcOffset), Is.LessThan(0.01f));

            // Measure pitch after the initial excitation burst settles into the delay loop.
            int skip = SampleRate / 20;
            int measureCount = SampleRate / 4;
            float[] body = new float[measureCount];
            Array.Copy(samples, skip, body, 0, measureCount);

            Assert.That(AudioMeasure.TryMeasurePitchHz(body, SampleRate, out float measuredHz, 1, 80f, 3_000f), Is.True);
            double centsError = Math.Abs(1200d * Math.Log(measuredHz / frequencyHz, 2d));
            Assert.That(centsError, Is.LessThanOrEqualTo(50d), $"Expected {frequencyHz:0.#} Hz, measured {measuredHz:0.#} Hz ({centsError:0.0} cents)");
        }

        [TestCaseSource(nameof(KarplusDecayCases))]
        public void KarplusStringT60MatchesAuthoredDecayWithinTwentyPercent(float frequencyHz, float decaySeconds, float damping)
        {
            DspKarplusString pluck = new()
            {
                FrequencyHz = frequencyHz,
                DecaySeconds = decaySeconds,
                Brightness = 0.7f,
                Damping = damping,
                ExcitationDurationSeconds = 0.002f,
                Velocity = 1f,
            };
            pluck.SetSeed(99UL);
            Assert.That(pluck.TryPrepare(SampleRate, 256, 1), Is.True);
            pluck.Trigger(0);

            int totalFrames = (int)Math.Ceiling(SampleRate * (decaySeconds * 2.5d));
            float[] samples = RenderBlocks(pluck, totalFrames, 256, 1);
            Assert.That(AudioMeasure.TryMeasureT60Seconds(samples, SampleRate, out float measuredT60), Is.True);
            double relativeError = Math.Abs(measuredT60 - decaySeconds) / decaySeconds;
            Assert.That(relativeError, Is.LessThanOrEqualTo(0.20d), $"Expected T60 {decaySeconds:0.###}s, measured {measuredT60:0.###}s");
        }

        [Test]
        public void KarplusStringBurstAloneIsSilentAfterLoopFills()
        {
            DspKarplusString pluck = new()
            {
                FrequencyHz = 220f,
                DecaySeconds = 1.0f,
                ExcitationDurationSeconds = 0.004f,
                Feedback = 0f,
                Velocity = 1f,
            };
            pluck.SetSeed(123UL);
            Assert.That(pluck.TryPrepare(SampleRate, 256, 1), Is.True);
            pluck.Trigger(0);

            int totalFrames = SampleRate / 10;
            float[] samples = RenderBlocks(pluck, totalFrames, 256, 1);
            int burstAndLoopFrames = (int)Math.Ceiling(SampleRate * 0.004d) + (int)Math.Ceiling(SampleRate / 220d) + 32;
            float tailPeak = 0f;
            for (int index = burstAndLoopFrames; index < totalFrames; ++index)
            {
                float magnitude = Math.Abs(samples[index]);
                if (tailPeak < magnitude)
                {
                    tailPeak = magnitude;
                }
            }

            Assert.That(tailPeak, Is.EqualTo(0f));
            Assert.That(pluck.IsActive, Is.False);
        }

        [TestCaseSource(nameof(FmBellSidebandCases))]
        public void FmBellProducesAnalyticSidebandPeaksWithinOneFftBin(float carrierHz, float ratio, float modulationIndex)
        {
            DspFmBell bell = new()
            {
                BaseFrequencyHz = carrierHz,
                ModulatorRatio = ratio,
                ModulationIndex = modulationIndex,
                DecaySeconds = 8f,
                IndexDecaySeconds = 8f,
                Velocity = 1f,
            };
            Assert.That(bell.TryPrepare(SampleRate, 256, 1), Is.True);
            bell.Trigger(0);

            const int fftSize = 16_384;
            float[] samples = RenderBlocks(bell, fftSize, 256, 1);
            AudioLevelSummary level = AudioMeasure.MeasureLevel(samples);
            Assert.That(level.HasNonFinite, Is.False);
            Assert.That(0.1f < level.Peak, Is.True);

            double[] magnitudes = ComputeMagnitudeSpectrum(samples, 0, fftSize);
            double binHz = (double)SampleRate / fftSize;
            double modHz = carrierHz * ratio;

            // Check carrier plus and minus integer multiples k = 0..4 (folded across 0 Hz when negative).
            for (int k = 0; k <= 4; ++k)
            {
                double upperHz = carrierHz + (k * modHz);
                if (upperHz < (SampleRate * 0.45d))
                {
                    int expectedBin = (int)Math.Round(upperHz / binHz);
                    int bestBin = FindLocalPeakBin(magnitudes, expectedBin, 4);
                    Assert.That(
                        Math.Abs(bestBin - expectedBin),
                        Is.LessThanOrEqualTo(1),
                        $"Upper sideband k={k} expected near {upperHz:0.#} Hz (bin {expectedBin}), found bin {bestBin}"
                    );
                }

                if (0 < k)
                {
                    double lowerHz = Math.Abs(carrierHz - (k * modHz));
                    if (20d < lowerHz && lowerHz < (SampleRate * 0.45d))
                    {
                        int expectedBin = (int)Math.Round(lowerHz / binHz);
                        int bestBin = FindLocalPeakBin(magnitudes, expectedBin, 4);
                        Assert.That(
                            Math.Abs(bestBin - expectedBin),
                            Is.LessThanOrEqualTo(1),
                            $"Lower sideband k={k} expected near {lowerHz:0.#} Hz (bin {expectedBin}), found bin {bestBin}"
                        );
                    }
                }
            }
        }

        [TestCaseSource(nameof(ThudEnvelopeCases))]
        public void ThudInstantaneousFrequencyFollowsAuthoredPitchEnvelopeWithinFivePercent(float startHz, float endHz, float pitchDecaySeconds)
        {
            DspThud thud = new()
            {
                StartFrequencyHz = startHz,
                FrequencyHz = endHz,
                PitchDecaySeconds = pitchDecaySeconds,
                DecaySeconds = 0.6f,
                ClickAmount = 0f,
                Velocity = 1f,
            };
            Assert.That(thud.TryPrepare(SampleRate, 256, 1), Is.True);
            thud.Trigger(0);

            int totalFrames = (int)Math.Ceiling(SampleRate * 0.35d);
            float[] samples = RenderBlocks(thud, totalFrames, 256, 1);

            // Collect rising zero-crossing times with linear interpolation.
            List<double> crossings = new();
            for (int index = 1; index < totalFrames; ++index)
            {
                float previous = samples[index - 1];
                float current = samples[index];
                if (previous <= 0f && 0f < current)
                {
                    double fraction = -previous / (double)(current - previous);
                    crossings.Add(((index - 1) + fraction) / SampleRate);
                }
            }

            Assert.That(6 <= crossings.Count, Is.True, "Expected enough rising zero crossings to measure instantaneous frequency.");
            int checkedIntervals = 0;
            for (int index = 1; index < crossings.Count; ++index)
            {
                double t0 = crossings[index - 1];
                double t1 = crossings[index];
                double period = t1 - t0;
                double midpoint = 0.5d * (t0 + t1);
                if (0.25d < midpoint)
                {
                    break;
                }

                double measuredHz = 1d / period;
                double expectedHz = endHz + ((startHz - endHz) * Math.Exp((Math.Log(0.01d) * midpoint) / pitchDecaySeconds));
                double relativeError = Math.Abs(measuredHz - expectedHz) / expectedHz;
                Assert.That(
                    relativeError,
                    Is.LessThanOrEqualTo(0.05d),
                    $"At t={midpoint:0.####}s expected {expectedHz:0.#} Hz, measured {measuredHz:0.#} Hz (err {relativeError * 100d:0.0}%)"
                );
                ++checkedIntervals;
            }

            Assert.That(5 <= checkedIntervals, Is.True);
        }

        [TestCaseSource(nameof(DustDensityCases))]
        public void DustEventRateMatchesDensityWithinFivePercentOverTenSeconds(float densityHz, ulong seed)
        {
            DspDust dust = new()
            {
                DensityHz = densityHz,
                Gain = 1f,
                Bipolar = false,
            };
            dust.SetSeed(seed);
            Assert.That(dust.TryPrepare(SampleRate, 256, 1), Is.True);

            const int durationSeconds = 10;
            int totalFrames = SampleRate * durationSeconds;
            float[] samples = RenderBlocks(dust, totalFrames, 256, 1);

            double events = 0d;
            for (int index = 0; index < totalFrames; ++index)
            {
                events += samples[index];
            }

            double expected = densityHz * durationSeconds;
            double relativeError = Math.Abs(events - expected) / expected;
            Assert.That(relativeError, Is.LessThanOrEqualTo(0.05d), $"Expected ~{expected:0} events, observed {events:0} (err {relativeError * 100d:0.0}%)");
        }

        [Test]
        public void ParticleCentreFrequenciesStayWithinAuthoredSpread()
        {
            const float baseHz = 1_000f;
            const float spreadSemitones = 7f;
            DspParticle particle = new()
            {
                BaseFrequencyHz = baseHz,
                SpreadSemitones = spreadSemitones,
                RandomRateHz = 20f,
                DensityHz = 60f,
                Resonance = 16f,
                Gain = 1f,
            };
            particle.SetSeed(555UL);
            Assert.That(particle.TryPrepare(SampleRate, 256, 1), Is.True);

            double minAllowed = baseHz * Math.Pow(2d, -spreadSemitones / 12d) * 0.999d;
            double maxAllowed = baseHz * Math.Pow(2d, spreadSemitones / 12d) * 1.001d;
            float[] block = new float[256];
            float minObserved = float.MaxValue;
            float maxObserved = 0f;
            float peak = 0f;

            for (int index = 0; index < 200; ++index)
            {
                particle.Process(block, 0, block.Length, 1);
                float current = particle.CurrentFrequencyHz;
                Assert.That(minAllowed <= current && current <= maxAllowed, Is.True, $"CurrentFrequencyHz {current:0.#} outside [{minAllowed:0.#}, {maxAllowed:0.#}]");
                if (current < minObserved)
                {
                    minObserved = current;
                }

                if (maxObserved < current)
                {
                    maxObserved = current;
                }

                foreach (float sample in block)
                {
                    float magnitude = Math.Abs(sample);
                    if (peak < magnitude)
                    {
                        peak = magnitude;
                    }
                }
            }

            Assert.That(minObserved < maxObserved, Is.True, "Particle centre frequency should jump across the spread.");
            Assert.That(0.01f < peak, Is.True, "Particle source should emit audible resonant impulses.");
        }

        [Test]
        public void AllR6SourcesAreDeterministicForSameSeedAndSupportParameters()
        {
            DspSource[] sources =
            {
                new DspKarplusString { FrequencyHz = 330f, DecaySeconds = 0.6f },
                new DspFmBell
                {
                    BaseFrequencyHz = 520f,
                    ModulatorRatio = 1.4f,
                    ModulationIndex = 3f,
                    DecaySeconds = 0.5f,
                },
                new DspThud
                {
                    StartFrequencyHz = 200f,
                    FrequencyHz = 55f,
                    PitchDecaySeconds = 0.05f,
                    DecaySeconds = 0.3f,
                    ClickAmount = 0.4f,
                },
                new DspDust { DensityHz = 80f, Gain = 0.8f },
                new DspParticle
                {
                    BaseFrequencyHz = 1_200f,
                    SpreadSemitones = 6f,
                    RandomRateHz = 12f,
                    DensityHz = 40f,
                },
            };

            foreach (DspSource source in sources)
            {
                source.SetSeed(4242UL);
                Assert.That(source.TryPrepare(SampleRate, 256, 2), Is.True);
                source.Trigger(0);
                float[] first = RenderBlocks(source, 2_048, 256, 2);

                source.Reset();
                source.SetSeed(4242UL);
                source.Trigger(0);
                float[] second = RenderBlocks(source, 2_048, 256, 2);

                Assert.That(second, Is.EqualTo(first), $"{source.DisplayName} must render bit-identical audio for the same seed.");
            }
        }

        [Test]
        public void R6SourcesClampNonFiniteSettersAndRoundTripParameters()
        {
            DspKarplusString pluck = new();
            pluck.FrequencyHz = float.NaN;
            Assert.That(pluck.FrequencyHz, Is.EqualTo(DspKarplusString.DefaultFrequencyHz));
            Assert.That(pluck.TrySetParameter("frequencyHz", 500f), Is.True);
            Assert.That(pluck.TryGetParameter("frequencyHz", out float freq), Is.True);
            Assert.That(freq, Is.EqualTo(500f));
            Assert.That(pluck.TrySetParameter("frequencyHz", float.PositiveInfinity), Is.False);

            DspFmBell bell = new();
            Assert.That(bell.TrySetParameter("modulatorRatio", 2.5f), Is.True);
            Assert.That(bell.TryGetParameter("modulatorRatio", out float ratio), Is.True);
            Assert.That(ratio, Is.EqualTo(2.5f));

            DspThud thud = new();
            Assert.That(thud.TrySetParameter("clickAmount", 0.5f), Is.True);
            Assert.That(thud.TryGetParameter("clickAmount", out float click), Is.True);
            Assert.That(click, Is.EqualTo(0.5f));

            DspDust dust = new();
            Assert.That(dust.TrySetParameter("bipolar", 0f), Is.True);
            Assert.That(dust.Bipolar, Is.False);
            Assert.That(dust.TryGetParameter("bipolar", out float bipolar), Is.True);
            Assert.That(bipolar, Is.EqualTo(0f));

            DspParticle particle = new();
            Assert.That(particle.TrySetParameter("spreadSemitones", 10f), Is.True);
            Assert.That(particle.TryGetParameter("spreadSemitones", out float spread), Is.True);
            Assert.That(spread, Is.EqualTo(10f));
        }

        [Test]
        public void ThudAttackClickAddsInitialTransientAndVelocityScalesPeak()
        {
            DspThud dry = new()
            {
                StartFrequencyHz = 220f,
                FrequencyHz = 55f,
                ClickAmount = 0f,
                Velocity = 1f,
            };
            DspThud clicked = new()
            {
                StartFrequencyHz = 220f,
                FrequencyHz = 55f,
                ClickAmount = 0.8f,
                Velocity = 1f,
            };
            DspThud soft = new()
            {
                StartFrequencyHz = 220f,
                FrequencyHz = 55f,
                ClickAmount = 0f,
                Velocity = 0.25f,
            };
            dry.SetSeed(7UL);
            clicked.SetSeed(7UL);
            soft.SetSeed(7UL);
            Assert.That(dry.TryPrepare(SampleRate, 256, 1), Is.True);
            Assert.That(clicked.TryPrepare(SampleRate, 256, 1), Is.True);
            Assert.That(soft.TryPrepare(SampleRate, 256, 1), Is.True);
            dry.Trigger(0);
            clicked.Trigger(0);
            soft.Trigger(0);

            float[] drySamples = RenderBlocks(dry, 2_048, 256, 1);
            float[] clickedSamples = RenderBlocks(clicked, 2_048, 256, 1);
            float[] softSamples = RenderBlocks(soft, 2_048, 256, 1);

            float maxDiff = 0f;
            for (int index = 0; index < 256; ++index)
            {
                float diff = Math.Abs(clickedSamples[index] - drySamples[index]);
                if (maxDiff < diff)
                {
                    maxDiff = diff;
                }
            }

            Assert.That(0.05f < maxDiff, Is.True, "Attack click should add high-frequency onset energy.");
            float dryPeak = AudioMeasure.MeasureLevel(drySamples).Peak;
            float softPeak = AudioMeasure.MeasureLevel(softSamples).Peak;
            Assert.That(softPeak, Is.EqualTo(dryPeak * 0.25f).Within(0.01f));
        }

        [Test]
        public void ParticleResonantPeakTracksBaseFrequencyAndRespondsToMidStreamUpdates()
        {
            DspParticle particle = new()
            {
                BaseFrequencyHz = 1_500f,
                SpreadSemitones = 0f,
                RandomRateHz = 0.1f,
                DensityHz = 180f,
                Resonance = 20f,
                Gain = 1f,
            };
            particle.SetSeed(777UL);
            Assert.That(particle.TryPrepare(SampleRate, 256, 1), Is.True);

            const int fftSize = 8_192;
            float[] first = RenderBlocks(particle, fftSize, 256, 1);
            double[] firstMags = ComputeMagnitudeSpectrum(first, 0, fftSize);
            double binHz = (double)SampleRate / fftSize;
            int wideCenter = (int)Math.Round(2_500d / binHz);
            int wideHalf = (int)Math.Round(2_000d / binHz);
            int firstPeakBin = FindLocalPeakBin(firstMags, wideCenter, wideHalf);
            double firstPeakHz = firstPeakBin * binHz;
            Assert.That(0.1d < firstMags[firstPeakBin], Is.True, "Expected nontrivial resonant peak magnitude at 1500 Hz.");
            Assert.That(Math.Abs(firstPeakHz - 1_500d) / 1_500d, Is.LessThanOrEqualTo(0.05d), $"Expected peak near 1500 Hz, got {firstPeakHz:0.#} Hz");

            // Raising BaseFrequencyHz mid-stream must retune the SVF immediately without waiting for the 10s hop timer.
            Assert.That(particle.TrySetParameter("baseFrequencyHz", 3_000f), Is.True);
            Assert.That(particle.CurrentFrequencyHz, Is.EqualTo(3_000f).Within(1e-3f));
            _ = RenderBlocks(particle, 1_024, 256, 1);
            float[] second = RenderBlocks(particle, fftSize, 256, 1);
            double[] secondMags = ComputeMagnitudeSpectrum(second, 0, fftSize);
            int secondPeakBin = FindLocalPeakBin(secondMags, wideCenter, wideHalf);
            double secondPeakHz = secondPeakBin * binHz;
            Assert.That(0.1d < secondMags[secondPeakBin], Is.True, "Expected nontrivial resonant peak magnitude at 3000 Hz.");
            Assert.That(Math.Abs(secondPeakHz - 3_000d) / 3_000d, Is.LessThanOrEqualTo(0.05d), $"Expected peak near 3000 Hz, got {secondPeakHz:0.#} Hz");

            // Raising RandomRateHz from 0.1 Hz to 50 Hz with nonzero spread must clamp the hop countdown and hop promptly.
            particle.SpreadSemitones = 12f;
            particle.RandomRateHz = 50f;
            _ = RenderBlocks(particle, 2_048, 256, 1);
            Assert.That(Math.Abs(particle.CurrentFrequencyHz - 3_000f), Is.GreaterThan(1f), "Particle should hop promptly after raising RandomRateHz.");
        }

        [Test]
        public void FmBellIndexDecaysFasterThanCarrierAndTerminatesCleanly()
        {
            DspFmBell bell = new()
            {
                BaseFrequencyHz = 600f,
                ModulatorRatio = 2.5f,
                ModulationIndex = 5f,
                DecaySeconds = 0.6f,
                IndexDecaySeconds = 0.08f,
                Velocity = 1f,
            };
            Assert.That(bell.TryPrepare(SampleRate, 256, 1), Is.True);
            bell.Trigger(0);

            int totalFrames = SampleRate * 2;
            float[] samples = RenderBlocks(bell, totalFrames, 256, 1);
            Assert.That(bell.IsActive, Is.False, "FM bell should terminate cleanly after carrier decays below silence floor.");

            Assert.That(AudioMeasure.TryMeasureSpectralCentroid(samples, 0, 4_096, SampleRate, out float earlyCentroid), Is.True);
            Assert.That(AudioMeasure.TryMeasureSpectralCentroid(samples, SampleRate / 4, 4_096, SampleRate, out float lateCentroid), Is.True);
            Assert.That(lateCentroid < earlyCentroid, Is.True, $"Expected mellowing tail centroid ({lateCentroid:0.#} Hz) below strike ({earlyCentroid:0.#} Hz).");
        }
    }
}
