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
                Ceiling = AudioMath.DecibelsToLinear(-1f),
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

        private static float TruePeakOf(float[] samples, int channels)
        {
            return new TruePeakFilter(channels).Observe(samples, 0, samples.Length, channels);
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
            Assert.That(TruePeakOf(source, channels), Is.GreaterThan(ceiling * 1.1f), "the source goes over the ceiling between its samples");

            DspLimiter limiter = new()
            {
                TruePeak = true,
                Ceiling = ceiling,
                LookaheadSeconds = lookaheadSeconds,
                ReleaseSeconds = releaseSeconds,
            };
            Assert.That(limiter.TryPrepare(SampleRate, BlockFrames, channels), Is.True);
            float[] output = Render(limiter, source, channels, BlockFrames);

            float measured = TruePeakOf(output, channels);
            Assert.That(measured, Is.LessThanOrEqualTo(ceiling * (1f + RoundingAllowance)), "a 4x oversampled meter reads the output under the ceiling");
            Assert.That(measured, Is.GreaterThan(ceiling * 0.5f), "the limiter turns the signal down, not off");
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
                Ceiling = ceiling,
                LookaheadSeconds = lookaheadSeconds,
                ReleaseSeconds = releaseSeconds,
            };
            Assert.That(limiter.TryPrepare(SampleRate, BlockFrames, 1), Is.True);
            float[] output = Render(limiter, source, 1, BlockFrames);

            int delay = limiter.LatencySamples;
            float slope = 1f / (delay - (TruePeakFilter.Taps - 2));
            TruePeakFilter detector = new(1);
            int checkedSamples = 0;
            int violations = 0;
            string first = string.Empty;
            for (int frame = 0, length = source.Length; frame < length; ++frame)
            {
                float lifted = detector.ObserveFrame(source, frame, 1, out float spread) + (spread * slope);
                if (lifted <= ceiling)
                {
                    continue;
                }

                float needed = ceiling / lifted;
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

        [TestCase(1f)]
        [TestCase(6f)]
        [TestCase(12f)]
        [TestCase(20f)]
        public void TrueModeCostsTheSameLevelHoweverHardItLimits(float decibelsOver)
        {
            float ceiling = AudioMath.DecibelsToLinear(-1f);
            float amplitude = ceiling * AudioMath.DecibelsToLinear(decibelsOver);
            float[] source = new float[SignalFrames];
            for (int frame = 0; frame < SignalFrames; ++frame)
            {
                source[frame] = amplitude * (float)Math.Sin((2 * Math.PI * 100 * frame) / SampleRate);
            }

            DspLimiter limiter = new() { TruePeak = true, Ceiling = ceiling };
            Assert.That(limiter.TryPrepare(SampleRate, BlockFrames, 1), Is.True);
            float measured = AudioMath.LinearToDecibels(TruePeakOf(Render(limiter, source, 1, BlockFrames), 1));

            Assert.That(measured, Is.LessThanOrEqualTo(-1f), "the ceiling holds");
            Assert.That(measured, Is.GreaterThan(-1.15f), "the 5 ms ramp costs about 0.12 dB, not more as the input grows");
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

            // A float one-pole release settles a hair under one, as in sample-peak mode (.llm/references/dsp-precision.md).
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
            float[] source = Signal("quarter-rate sine");
            float ceiling = AudioMath.DecibelsToLinear(-1f);
            DspLimiter limiter = new() { Ceiling = ceiling };
            Assert.That(limiter.TruePeak, Is.False, "sample-peak mode is the default");
            Assert.That(limiter.TryPrepare(SampleRate, BlockFrames, 1), Is.True);

            float[] output = Render(limiter, source, 1, BlockFrames);

            Assert.That(SamplePeakOf(output), Is.LessThanOrEqualTo(ceiling), "every sample is under the ceiling");
            Assert.That(TruePeakOf(output, 1), Is.GreaterThan(ceiling * 1.1f), "the peak between the samples is not");
        }

        [Test]
        public void TheTruePeakReadoutMatchesAnIndependentMeter()
        {
            const int channels = 2;
            float[] source = Signal("stereo mix");
            DspLimiter limiter = new() { TruePeak = true, Ceiling = AudioMath.DecibelsToLinear(-3f) };
            Assert.That(limiter.TryPrepare(SampleRate, BlockFrames, channels), Is.True);
            Assert.That(limiter.TruePeakDecibels, Is.EqualTo(AudioMath.SilentDecibels), "nothing has left the limiter yet");

            TruePeakFilter meter = new(channels);
            float[] block = new float[BlockFrames * channels];
            for (int start = 0, length = source.Length - block.Length; start <= length; start += block.Length)
            {
                Array.Copy(source, start, block, 0, block.Length);
                limiter.Process(block, 0, block.Length, channels);
                float expected = AudioMath.LinearToDecibels(meter.Observe(block, 0, block.Length, channels));
                Assert.That(limiter.TruePeakDecibels, Is.EqualTo(expected), "the readout is the BS.1770 true peak of the block that just left");
            }

            Assert.That(limiter.TruePeakDecibels, Is.LessThanOrEqualTo(-3f + 0.0001f));
            Assert.That(limiter.GainReductionDecibels, Is.LessThan(-1f), "the gain reduction is still reported");

            DspLimiter samplePeak = new() { Ceiling = AudioMath.DecibelsToLinear(-3f) };
            Assert.That(samplePeak.TryPrepare(SampleRate, BlockFrames, channels), Is.True);
            _ = Render(samplePeak, source, channels, BlockFrames);
            Assert.That(samplePeak.TruePeakDecibels, Is.EqualTo(AudioMath.SilentDecibels), "sample-peak mode does not pay for a meter");
        }

        [Test]
        public void TrueModeDelaysAtLeastItsMinimumAndPassesAQuietSignalUntouched()
        {
            DspLimiter limiter = new() { Ceiling = 0.5f, LookaheadSeconds = 0f };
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
            Assert.That(reused.TruePeakDecibels, Is.EqualTo(AudioMath.SilentDecibels));
            Assert.That(Render(reused, next, 1, BlockFrames), Is.EqualTo(Render(Prepared(1), next, 1, BlockFrames)), "no gain, ramp or detector history survives");
        }

        [Test]
        public void TheTruePeakLimiterAppliesALoweredCeilingToTheSamplesInFlight()
        {
            DspLimiter limiter = new() { TruePeak = true, Ceiling = 1f };
            Assert.That(limiter.TryPrepare(SampleRate, BlockFrames, 1), Is.True);
            float[] steady = new float[BlockFrames];
            for (int frame = 0; frame < BlockFrames; ++frame)
            {
                steady[frame] = 0.5f;
            }

            _ = Render(limiter, steady, 1, BlockFrames);
            Assert.That(limiter.GainReductionDecibels, Is.Zero, "half scale sits well under a full-scale ceiling");

            limiter.Ceiling = 0.25f;
            float[] output = Render(limiter, new float[BlockFrames], 1, BlockFrames);

            Assert.That(SamplePeakOf(output), Is.LessThanOrEqualTo(0.25f), "a frame that was measured against the old ceiling leaves under the new one");
        }
    }
}
