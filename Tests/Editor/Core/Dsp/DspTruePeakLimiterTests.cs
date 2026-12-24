namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System;
    using System.Collections.Generic;
    using NUnit.Framework;

    public sealed class DspTruePeakLimiterTests
    {
        private const int SampleRate = 48_000;
        private const int BlockFrames = 256;
        private const int SignalFrames = 24_000;

        // The output multiply and the meter both round to float: a few parts in ten million.
        private const float RoundingAllowance = 1e-5f;

        private static readonly float[] Ceilings = { -1f, -6f };

        /*
            Found by a hill-climb on the meter's reading after a ceiling drops from full scale to -20 dB. In flight
            when it drops, these samples are turned down one by one and read over the new ceiling until the meter's
            window has passed them.
        */
        private static readonly float[] InFlightPattern =
        {
            0.076f,
            1f,
            0.039f,
            -1f,
            0.075f,
            0.903f,
            1f,
            0.335f,
            0.526f,
            0.155f,
            -0.725f,
            -0.78f,
            0.399f,
            -0.687f,
            -0.008f,
            -0.154f,
            0.076f,
            -1f,
            -0.159f,
            0.299f,
            0.186f,
            -0.316f,
            0.123f,
            0.018f,
        };

        private static readonly double[] PhaseZero =
        {
            0.0017089843750,
            0.0109863281250,
            -0.0196533203125,
            0.0332031250000,
            -0.0594482421875,
            0.1373291015625,
            0.9721679687500,
            -0.1022949218750,
            0.0476074218750,
            -0.0266113281250,
            0.0148925781250,
            -0.0083007812500,
        };

        private static readonly double[] PhaseOne =
        {
            -0.0291748046875,
            0.0292968750000,
            -0.0517578125000,
            0.0891113281250,
            -0.1665039062500,
            0.4650878906250,
            0.7797851562500,
            -0.2003173828125,
            0.1015625000000,
            -0.0582275390625,
            0.0330810546875,
            -0.0189208984375,
        };

        public static IEnumerable<TestCaseData> InterSamplePeakCases()
        {
            string[] signals = { "quarter-rate sine", "alternating pairs", "rising bursts", "enveloped noise", "random runs", "stereo mix" };
            foreach (string signal in signals)
            {
                foreach (float ceiling in Ceilings)
                {
                    // The default lookahead with a normal release, and the shortest delay with an instant release.
                    yield return new TestCaseData(signal, ceiling, 0.005f, 0.05f);
                    yield return new TestCaseData(signal, ceiling, 0f, 0f);
                }
            }
        }

        private static DspLimiter Prepared(int channels)
        {
            DspLimiter limiter = new()
            {
                TruePeak = true,
                CeilingDecibels = -1f,
                ReleaseSeconds = 0.02f,
            };
            Assert.That(limiter.TryPrepare(SampleRate, BlockFrames, channels), Is.True);
            return limiter;
        }

        private static float[] Render(DspEffect effect, float[] source, int channels, int blockFrames)
        {
            float[] output = new float[source.Length];
            Array.Copy(source, output, source.Length);
            int blockSamples = blockFrames * channels;
            for (int offset = 0, length = output.Length; offset < length; offset += blockSamples)
            {
                effect.Process(output, offset, Math.Min(blockSamples, length - offset), channels);
            }

            return output;
        }

        /*
            The meter the tests trust: ITU-R BS.1770-5 Annex 2 typed from the standard, not read from TruePeakFilter, and
            run as a plain double convolution. Phases 3 and 2 are phases 0 and 1 reversed. The points at frame n read
            samples n - 11 to n, so frames from firstFrame read some samples before it, as a running meter does.
        */
        private static double ReferenceTruePeak(float[] samples, int channels, int firstFrame, int endFrame)
        {
            double peak = 0.0;
            for (int channel = 0; channel < channels; ++channel)
            {
                for (int frame = firstFrame; frame < endFrame; ++frame)
                {
                    peak = Math.Max(peak, ReferenceFramePeak(samples, channels, channel, frame));
                }
            }

            return peak;
        }

        // One channel's sample at a frame, and the four points the meter finds there.
        private static double ReferenceFramePeak(float[] samples, int channels, int channel, int frame)
        {
            double zero = 0.0;
            double one = 0.0;
            double two = 0.0;
            double three = 0.0;
            for (int tap = 0; tap < 12 && tap <= frame; ++tap)
            {
                double sample = samples[((frame - tap) * channels) + channel];
                zero += PhaseZero[tap] * sample;
                one += PhaseOne[tap] * sample;
                two += PhaseOne[11 - tap] * sample;
                three += PhaseZero[11 - tap] * sample;
            }

            double points = Math.Max(Math.Max(Math.Abs(zero), Math.Abs(one)), Math.Max(Math.Abs(two), Math.Abs(three)));
            return Math.Max(Math.Abs(samples[(frame * channels) + channel]), points);
        }

        /*
            How far a gain that changes by s a sample can lift a mono frame's points: s times this sum. A sample's
            weight is the largest, over the phases, of its coefficient's size times its distance from the phase's
            centre: sample 6 for phases 0 and 1, sample 5 for phases 2 and 3.
        */
        private static double ReferenceSpread(float[] samples, int frame)
        {
            double spread = 0.0;
            for (int tap = 0; tap < 12 && tap <= frame; ++tap)
            {
                double nearSix = Math.Abs(tap - 6);
                double nearFive = Math.Abs(tap - 5);
                double early = Math.Max(Math.Abs(PhaseZero[tap]), Math.Abs(PhaseOne[tap])) * nearSix;
                double late = Math.Max(Math.Abs(PhaseOne[11 - tap]), Math.Abs(PhaseZero[11 - tap])) * nearFive;
                spread += Math.Max(early, late) * Math.Abs(samples[frame - tap]);
            }

            return spread;
        }

        private static double ReferenceTruePeak(float[] samples, int channels)
        {
            return ReferenceTruePeak(samples, channels, 0, samples.Length / channels);
        }

        private static double Decibels(double linear)
        {
            return 20.0 * Math.Log10(linear);
        }

        private static float SamplePeakOf(float[] samples)
        {
            float peak = 0f;
            foreach (float sample in samples)
            {
                peak = Math.Max(peak, Math.Abs(sample));
            }

            return peak;
        }

        private static int ChannelsOf(string signal)
        {
            return string.Equals(signal, "stereo mix", StringComparison.Ordinal) ? 2 : 1;
        }

        // A different signal on each channel, each a few frames later than the last.
        private static float[] Layout(int channels)
        {
            string[] kinds = { "rising bursts", "enveloped noise", "random runs", "alternating pairs", "quarter-rate sine" };
            float[] interleaved = new float[SignalFrames * channels];
            for (int channel = 0; channel < channels; ++channel)
            {
                float[] mono = Signal(kinds[channel % kinds.Length]);
                for (int frame = 0; frame < SignalFrames; ++frame)
                {
                    interleaved[(frame * channels) + channel] = mono[(frame + (7 * channel)) % SignalFrames];
                }
            }

            return interleaved;
        }

        /*
            Each signal puts its loudest moments between samples. A quarter-rate sine at 45 degrees reads 0.707 at
            every sample and 1.0 between them; the others add steps, noise and runs that move the gain inside the
            interpolator's 12-sample window, which is where a peak detector alone lets the output overshoot.
        */
        private static float[] Signal(string signal)
        {
            uint state = 0x9E3779B9u;
            float[] mono = new float[SignalFrames];
            switch (signal)
            {
                case "quarter-rate sine":
                    for (int frame = 0; frame < SignalFrames; ++frame)
                    {
                        mono[frame] = QuarterRate(frame, 1f);
                    }

                    return mono;
                case "alternating pairs":
                    for (int frame = 0; frame < SignalFrames; ++frame)
                    {
                        mono[frame] = frame % 4 < 2 ? 1.05f : -1.05f;
                    }

                    return mono;
                case "rising bursts":
                    return Bursts(ref state);
                case "enveloped noise":
                    return Noise(ref state);
                case "random runs":
                    for (int frame = 0; frame < SignalFrames; )
                    {
                        int run = 1 + (int)(Next(ref state) % 4u);
                        float value = (Next(ref state) % 2u == 0u ? 1f : -1f) * Uniform(ref state, 0.3f, 1.5f);
                        for (int step = 0; step < run && frame < SignalFrames; ++step, ++frame)
                        {
                            mono[frame] = value;
                        }
                    }

                    return mono;
                case "stereo mix":
                    float[] left = Noise(ref state);
                    float[] right = Bursts(ref state);
                    float[] interleaved = new float[SignalFrames * 2];
                    for (int frame = 0; frame < SignalFrames; ++frame)
                    {
                        interleaved[frame * 2] = left[frame];
                        interleaved[(frame * 2) + 1] = right[(frame + 3) % SignalFrames];
                    }

                    return interleaved;
                default:
                    throw new ArgumentOutOfRangeException(nameof(signal), signal, "no such test signal");
            }
        }

        private static float[] Bursts(ref uint state)
        {
            float[] samples = new float[SignalFrames];
            for (int frame = 0; frame < SignalFrames; )
            {
                int length = 5 + (int)(Next(ref state) % 295u);
                float amplitude = Uniform(ref state, 0.5f, 2f);
                for (int step = 0; step < length && frame < SignalFrames; ++step, ++frame)
                {
                    samples[frame] = QuarterRate(frame, amplitude);
                }
            }

            return samples;
        }

        private static float[] Noise(ref uint state)
        {
            float[] samples = new float[SignalFrames];
            float envelope = 1f;
            for (int frame = 0; frame < SignalFrames; ++frame)
            {
                if (frame % 64 == 0)
                {
                    envelope = Uniform(ref state, 0.2f, 2f);
                }

                samples[frame] = envelope * Uniform(ref state, -1f, 1f);
            }

            return samples;
        }

        private static float QuarterRate(int frame, float amplitude)
        {
            return amplitude * (float)Math.Sin((Math.PI * frame / 2) + (Math.PI / 4));
        }

        private static uint Next(ref uint state)
        {
            state ^= state << 13;
            state ^= state >> 17;
            state ^= state << 5;
            return state;
        }

        private static float Uniform(ref uint state, float low, float high)
        {
            return low + ((high - low) * (Next(ref state) >> 8) / 16_777_216f);
        }

        [TestCaseSource(nameof(InterSamplePeakCases))]
        public void ATruePeakLimiterHoldsTheInterpolatedPeakUnderItsCeiling(string signal, float ceilingDecibels, float lookaheadSeconds, float releaseSeconds)
        {
            int channels = ChannelsOf(signal);
            float[] source = Signal(signal);
            float ceiling = AudioMath.DecibelsToLinear(ceilingDecibels);
            Assert.That(ReferenceTruePeak(source, channels), Is.GreaterThan(ceiling * 1.1), "the source goes over the ceiling between its samples");

            DspLimiter limiter = new()
            {
                TruePeak = true,
                CeilingDecibels = ceilingDecibels,
                LookaheadSeconds = lookaheadSeconds,
                ReleaseSeconds = releaseSeconds,
            };
            Assert.That(limiter.TryPrepare(SampleRate, BlockFrames, channels), Is.True);
            float[] output = Render(limiter, source, channels, BlockFrames);

            double measured = ReferenceTruePeak(output, channels);
            Assert.That(measured, Is.LessThanOrEqualTo(ceiling * (1.0 + RoundingAllowance)), "a 4x oversampled meter reads the output under the ceiling");
            Assert.That(measured, Is.GreaterThan(ceiling * 0.5), "the limiter turns the signal down, not off");
        }

        [TestCase(1, 44_100)]
        [TestCase(6, 96_000)]
        [TestCase(8, 44_100)]
        public void ATruePeakLimiterHoldsItsCeilingAtAnyLayoutAndRate(int channels, int sampleRate)
        {
            float[] source = Layout(channels);
            float ceiling = AudioMath.DecibelsToLinear(-2f);
            DspLimiter limiter = new()
            {
                TruePeak = true,
                CeilingDecibels = -2f,
                ReleaseSeconds = 0.01f,
            };
            Assert.That(limiter.TryPrepare(sampleRate, BlockFrames, channels), Is.True);
            Assert.That(limiter.LatencySamples, Is.EqualTo((int)Math.Round(0.005 * sampleRate)), "the 5 ms default is over the minimum at these rates");

            double measured = ReferenceTruePeak(Render(limiter, source, channels, BlockFrames), channels);

            Assert.That(measured, Is.LessThanOrEqualTo(ceiling * (1.0 + RoundingAllowance)), "every channel is held under the ceiling");
            Assert.That(measured, Is.GreaterThan(ceiling * 0.5), "the limiter turns the signal down, not off");
        }

        /*
            The ceiling holds because every sample the meter reads for a held peak leaves at or under that peak's gain.
            One frame of misalignment in the hold or the ramp breaks that while the ceiling test can still pass, so
            this checks the gain itself: the output over the delayed input, against the gain the peak asks for.
        */
        [TestCase("rising bursts", 0f, 0f)]
        [TestCase("enveloped noise", 0f, 0f)]
        [TestCase("random runs", 0.002f, 0.05f)]
        public void EverySampleTheMeterReadsForAHeldPeakLeavesAtOrUnderThatPeaksGain(string signal, float lookaheadSeconds, float releaseSeconds)
        {
            float[] source = Signal(signal);
            float ceiling = AudioMath.DecibelsToLinear(-1f);
            DspLimiter limiter = new()
            {
                TruePeak = true,
                CeilingDecibels = -1f,
                LookaheadSeconds = lookaheadSeconds,
                ReleaseSeconds = releaseSeconds,
            };
            Assert.That(limiter.TryPrepare(SampleRate, BlockFrames, 1), Is.True);
            float[] output = Render(limiter, source, 1, BlockFrames);

            int delay = limiter.LatencySamples;
            // The ramp is the delay less 10 samples, as MinimumTruePeakLatencySamples documents.
            double slope = 1.0 / (delay - 10);
            int checkedSamples = 0;
            int violations = 0;
            string first = string.Empty;
            for (int frame = 0, length = source.Length; frame < length; ++frame)
            {
                double lifted = ReferenceFramePeak(source, 1, 0, frame) + (ReferenceSpread(source, frame) * slope);
                if (lifted <= ceiling)
                {
                    continue;
                }

                double needed = ceiling / lifted;
                for (int sample = Math.Max(0, frame - TruePeakFilter.Taps + 1); sample <= frame; ++sample)
                {
                    int leaves = sample + delay;
                    if (output.Length <= leaves || Math.Abs(source[sample]) < 0.001f)
                    {
                        continue;
                    }

                    ++checkedSamples;
                    float gain = output[leaves] / source[sample];
                    if (needed * (1f + RoundingAllowance) < gain)
                    {
                        if (0 == violations)
                        {
                            first = $"sample {sample} left at gain {gain} for the peak at frame {frame}, which asks for {needed}";
                        }

                        ++violations;
                    }
                }
            }

            Assert.That(checkedSamples, Is.GreaterThan(10_000), "the signal holds many peaks");
            Assert.That(violations, Is.Zero, first);
        }

        // The ramp is the delay less 10 samples, and costs up to a factor of 1 + 3.2 / ramp: 0.70, 0.12 and 0.06 dB.
        [TestCase(1f, 0f, 0.71)]
        [TestCase(1f, 0.005f, 0.13)]
        [TestCase(6f, 0.005f, 0.13)]
        [TestCase(12f, 0.005f, 0.13)]
        [TestCase(20f, 0.005f, 0.13)]
        [TestCase(120f, 0.005f, 0.13)]
        [TestCase(20f, 0.01f, 0.065)]
        public void TrueModeCostsTheSameLevelHoweverHardItLimits(float decibelsOver, float lookaheadSeconds, double mostCost)
        {
            float ceiling = AudioMath.DecibelsToLinear(-1f);
            float amplitude = ceiling * AudioMath.DecibelsToLinear(decibelsOver);
            float[] source = new float[SignalFrames];
            for (int frame = 0; frame < SignalFrames; ++frame)
            {
                source[frame] = amplitude * (float)Math.Sin((2 * Math.PI * 100 * frame) / SampleRate);
            }

            DspLimiter limiter = new()
            {
                TruePeak = true,
                CeilingDecibels = -1f,
                LookaheadSeconds = lookaheadSeconds,
            };
            Assert.That(limiter.TryPrepare(SampleRate, BlockFrames, 1), Is.True);
            double measured = Decibels(ReferenceTruePeak(Render(limiter, source, 1, BlockFrames), 1));

            Assert.That(measured, Is.LessThanOrEqualTo(-1.0), "the ceiling holds");
            Assert.That(measured, Is.GreaterThan(-1.0 - mostCost), "the ramp costs a level set by its length, not by how loud the input is");
        }

        /*
            A limiter guards against a broken signal upstream too. A tone that runs away at 1 dB a sample, bursts far
            over the ceiling between near-silent gaps, and samples near the largest float all put tiny gains in the ramp
            beside large ones, where a ramp sum that rounds can leave a gain too high or below zero.
        */
        [TestCase("runaway tone", 0.005f, 0.05f)]
        [TestCase("huge bursts", 0f, 0.001f)]
        [TestCase("largest floats", 0f, 0.001f)]
        public void ASignalFarOverTheCeilingStillLeavesUnderIt(string signal, float lookaheadSeconds, float releaseSeconds)
        {
            uint state = 0x9E3779B9u;
            float[] source = new float[SignalFrames];
            double amplitude = 0.5;
            for (int frame = 0; frame < SignalFrames; ++frame)
            {
                double noise = Uniform(ref state, -1f, 1f);
                switch (signal)
                {
                    case "runaway tone":
                        amplitude = frame < 1_000 ? amplitude : Math.Min(amplitude * 1.122, 1e37);
                        source[frame] = (float)(amplitude * Math.Sin((2 * Math.PI * 1_000 * frame) / SampleRate));
                        break;
                    case "huge bursts":
                        source[frame] = (float)(((frame / 600) % 2 == 0 ? 1e15 : 1e-5) * noise);
                        break;
                    default:
                        source[frame] = (float)((frame % 4 < 2 ? 3e38 : -3e38) * Math.Abs(noise));
                        break;
                }
            }

            float ceiling = AudioMath.DecibelsToLinear(-1f);
            DspLimiter limiter = new()
            {
                TruePeak = true,
                CeilingDecibels = -1f,
                LookaheadSeconds = lookaheadSeconds,
                ReleaseSeconds = releaseSeconds,
            };
            Assert.That(limiter.TryPrepare(SampleRate, BlockFrames, 1), Is.True);
            float[] output = Render(limiter, source, 1, BlockFrames);

            int latency = limiter.LatencySamples;
            for (int frame = latency; frame < SignalFrames; ++frame)
            {
                Assert.That(output[frame] * source[frame - latency], Is.GreaterThanOrEqualTo(0f), "no sample leaves with a negative gain");
            }

            Assert.That(ReferenceTruePeak(output, 1), Is.LessThanOrEqualTo(ceiling * (1.0 + RoundingAllowance)));
        }

        [Test]
        public void TrueModeLetsGoAfterALimitedPassage()
        {
            float[] loud = Signal("enveloped noise");
            float[] quiet = new float[SampleRate * 2];
            for (int frame = 0, length = quiet.Length; frame < length; ++frame)
            {
                quiet[frame] = 0.1f * (float)Math.Sin((2 * Math.PI * 440 * frame) / SampleRate);
            }

            DspLimiter limiter = Prepared(1);
            _ = Render(limiter, loud, 1, BlockFrames);
            float[] output = Render(limiter, quiet, 1, BlockFrames);

            // The double one-pole release settles back to unity within the ramp tolerance.
            int latency = limiter.LatencySamples;
            for (int frame = SampleRate, length = quiet.Length; frame < length; ++frame)
            {
                Assert.That(output[frame], Is.EqualTo(quiet[frame - latency]).Within(0.01).Percent, "the ramp lets the gain back to unity");
            }

            Assert.That(limiter.GainReductionDecibels, Is.GreaterThan(-0.001f));
        }

        [Test]
        public void ASamplePeakLimiterLetsTheInterpolatedPeakThrough()
        {
            // Samples at 1.06 go over a -1 dB ceiling, and the peaks between them reach 1.5.
            float[] source = new float[SignalFrames];
            for (int frame = 0; frame < SignalFrames; ++frame)
            {
                source[frame] = QuarterRate(frame, 1.5f);
            }

            float ceiling = AudioMath.DecibelsToLinear(-1f);
            DspLimiter limiter = new() { CeilingDecibels = -1f };
            Assert.That(limiter.TruePeak, Is.False, "sample-peak mode is the default");
            Assert.That(limiter.TryPrepare(SampleRate, BlockFrames, 1), Is.True);

            float[] output = Render(limiter, source, 1, BlockFrames);

            Assert.That(limiter.GainReductionDecibels, Is.LessThan(-1f), "the limiter turns the samples down");
            Assert.That(SamplePeakOf(output), Is.LessThanOrEqualTo(ceiling * (1f + RoundingAllowance)), "every sample is under the ceiling");
            Assert.That(ReferenceTruePeak(output, 1), Is.GreaterThan(ceiling * 1.3), "the peak between the samples is nearly 3 dB over it");
        }

        [Test]
        public void TheTruePeakReadoutHoldsTheLoudestBlockUntilItIsRead()
        {
            const int channels = 2;
            const int blocksPerRead = 3;
            float[] output = Signal("stereo mix");
            DspLimiter limiter = new() { TruePeak = true, CeilingDecibels = -3f };
            Assert.That(limiter.TryPrepare(SampleRate, BlockFrames, channels), Is.True);
            Assert.That(limiter.TryReadTruePeak(out float unread), Is.False, "nothing has left the limiter yet");
            Assert.That(unread, Is.EqualTo(AudioMath.SilentDecibels));

            // Three blocks leave between two reads, as when the audio thread runs ahead of a meter drawn each frame.
            int readFrames = blocksPerRead * BlockFrames;
            for (int firstFrame = 0; firstFrame + readFrames <= SignalFrames; firstFrame += readFrames)
            {
                for (int block = 0; block < blocksPerRead; ++block)
                {
                    limiter.Process(output, (firstFrame + (block * BlockFrames)) * channels, BlockFrames * channels, channels);
                }

                double expected = Decibels(ReferenceTruePeak(output, channels, firstFrame, firstFrame + readFrames));
                Assert.That(limiter.TryReadTruePeak(out float read), Is.True);
                Assert.That(read, Is.EqualTo(expected).Within(0.0001), "the readout is the loudest BS.1770 true peak since the last read");
                Assert.That(read, Is.LessThanOrEqualTo(-3f + 0.0001f));
                Assert.That(limiter.TryReadTruePeak(out _), Is.False, "a read starts a new interval");
            }

            Assert.That(limiter.GainReductionDecibels, Is.LessThan(-1f), "the gain reduction is still reported");

            DspLimiter samplePeak = new() { CeilingDecibels = -3f };
            Assert.That(samplePeak.TryPrepare(SampleRate, BlockFrames, channels), Is.True);
            _ = Render(samplePeak, Signal("stereo mix"), channels, BlockFrames);
            Assert.That(samplePeak.TryReadTruePeak(out _), Is.False, "sample-peak mode does not pay for a meter");
        }

        [Test]
        public void TrueModeDelaysAtLeastItsMinimumAndPassesAQuietSignalUntouched()
        {
            DspLimiter limiter = new() { CeilingDecibels = AudioMath.LinearToDecibels(0.5f), LookaheadSeconds = 0f };
            Assert.That(limiter.TryPrepare(SampleRate, BlockFrames, 1), Is.True);
            Assert.That(limiter.LatencySamples, Is.Zero);

            limiter.TruePeak = true;
            Assert.That(limiter.LatencySamples, Is.Zero, "the mode sizes the delay line, so it applies at the next prepare");
            Assert.That(limiter.TryPrepare(SampleRate, BlockFrames, 1), Is.True);
            int latency = limiter.LatencySamples;
            Assert.That(latency, Is.EqualTo(DspLimiter.MinimumTruePeakLatencySamples));

            float[] source = new float[4_800];
            for (int frame = 0, length = source.Length; frame < length; ++frame)
            {
                source[frame] = 0.1f * (float)Math.Sin((2 * Math.PI * 11_000 * frame) / SampleRate);
            }

            float[] output = Render(limiter, source, 1, BlockFrames);
            for (int frame = 0; frame < latency; ++frame)
            {
                Assert.That(output[frame], Is.Zero, "the lookahead delay is silent");
            }

            for (int frame = latency, length = source.Length; frame < length; ++frame)
            {
                Assert.That(output[frame], Is.EqualTo(source[frame - latency]), "a quiet signal is only delayed, never turned down");
            }
        }

        [Test]
        public void TheTruePeakOutputDoesNotDependOnBlockSize()
        {
            float[] source = Signal("stereo mix");
            float[] whole = Render(Prepared(2), source, 2, BlockFrames);

            Assert.That(Render(Prepared(2), source, 2, 1), Is.EqualTo(whole), "one frame at a time");
            Assert.That(Render(Prepared(2), source, 2, 7), Is.EqualTo(whole), "blocks that do not divide the signal");
        }

        [Test]
        public void AResetTruePeakLimiterSoundsLikeANewOne()
        {
            float[] loud = Signal("rising bursts");
            float[] next = Signal("enveloped noise");
            DspLimiter reused = Prepared(1);
            _ = Render(reused, loud, 1, BlockFrames);

            reused.Reset();

            Assert.That(reused.GainReductionDecibels, Is.Zero);
            Assert.That(reused.TryReadTruePeak(out _), Is.False, "a reset drops the unread peak");
            Assert.That(Render(reused, next, 1, BlockFrames), Is.EqualTo(Render(Prepared(1), next, 1, BlockFrames)), "no gain, ramp or detector history survives");
        }

        [TestCase(0f)]
        [TestCase(0.005f)]
        public void ALoweredCeilingHoldsTruePeaksOnceTheSamplesMeasuredAgainstTheOldOneHaveLeft(float lookaheadSeconds)
        {
            const float lowered = 0.1f;
            const int loweredAt = 4 * BlockFrames;
            const int resumesAt = loweredAt + (2 * BlockFrames);
            float[] output = new float[loweredAt * 3];
            int patternLength = InFlightPattern.Length;
            Array.Copy(InFlightPattern, 0, output, loweredAt - patternLength, patternLength);

            // After a gap longer than the delay, the signal plays on with peaks between its samples for the new ceiling.
            Array.Copy(Signal("rising bursts"), 0, output, resumesAt, output.Length - resumesAt);
            DspLimiter limiter = new()
            {
                TruePeak = true,
                CeilingDecibels = 0f,
                LookaheadSeconds = lookaheadSeconds,
                ReleaseSeconds = 0f,
            };
            Assert.That(limiter.TryPrepare(SampleRate, BlockFrames, 1), Is.True);
            for (int start = 0, length = output.Length; start < length; start += BlockFrames)
            {
                if (start == loweredAt)
                {
                    limiter.CeilingDecibels = AudioMath.LinearToDecibels(lowered);
                }

                limiter.Process(output, start, BlockFrames, 1);
            }

            float samplePeak = 0f;
            for (int frame = loweredAt, length = output.Length; frame < length; ++frame)
            {
                samplePeak = Math.Max(samplePeak, Math.Abs(output[frame]));
            }

            // From here on, every sample the meter reads left after being measured against the lowered ceiling.
            int settled = loweredAt + limiter.LatencySamples + TruePeakFilter.Taps - 1;
            Assert.That(samplePeak, Is.LessThanOrEqualTo(lowered * (1f + RoundingAllowance)), "samples hold the lowered ceiling at once");
            double settledPeak = ReferenceTruePeak(output, 1, settled, output.Length);
            Assert.That(settledPeak, Is.LessThanOrEqualTo(lowered * (1.0 + RoundingAllowance)), "true peaks hold it after the lookahead and the meter's window");
            Assert.That(settledPeak, Is.GreaterThan(lowered * 0.5), "the signal is turned down to the new ceiling, not off");
        }
    }
}
