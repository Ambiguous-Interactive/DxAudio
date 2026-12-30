namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System;
    using System.Diagnostics;
    using NUnit.Framework;
    using UnityEditor;
    using UnityEngine;
    using WallstopStudios.DxAudio.Editor;

    /// <summary>
    /// Keeps the mix bus honest: it sees the sum, holds a ceiling over it, and adds only its chain's delay.
    /// </summary>
    /// <remarks>
    /// These Edit Mode tests sum the blocks and pass them to <c>AudioMixBus.ProcessBuffer</c>.
    /// The standalone player measurements in the mix bus reference cover Unity's listener routing.
    /// </remarks>
    public sealed class AudioMixBusTests
    {
        private static DspChainAsset Chain(MadeObjects made, params DspEffectAsset[] effects)
        {
            return made.Track(DspChainAsset.Create(new(effects)));
        }

        private static AudioFilterHost Host(MadeObjects made, DspChainAsset chain)
        {
            AudioFilterHost host = made.Track(new GameObject("host")).AddComponent<AudioFilterHost>();
            host.Chain = chain;
            return host;
        }

        private static AudioMixBus Bus(MadeObjects made, DspChainAsset chain)
        {
            AudioMixBus bus = made.Track(new GameObject("mix bus")).AddComponent<AudioMixBus>();
            bus.Chain = chain;
            return bus;
        }

        private static StereoPeakTap AttachSyntheticTap(AudioMixBus bus)
        {
            // A synthetic test must be the only producer of captured samples.
            bus.gameObject.SetActive(false);
            Assert.That(bus.TryAttachPeakTap(out StereoPeakTap tap), Is.True);
            return tap;
        }

        private static float[] Sum(float[] left, float[] right)
        {
            float[] sum = new float[left.Length];
            for (int index = 0, leftLength = left.Length; index < leftLength; ++index)
            {
                sum[index] = left[index] + right[index];
            }

            return sum;
        }

        private static float[] FullScale(int count)
        {
            float[] block = new float[count];
            for (int index = 0; index < count; ++index)
            {
                block[index] = 1f;
            }

            return block;
        }

        private static float[] Quiet(float level, int count)
        {
            float[] block = new float[count];
            for (int index = 0; index < count; ++index)
            {
                block[index] = level;
            }

            return block;
        }

        private static float Peak(float[] samples)
        {
            float peak = 0f;
            foreach (float sample in samples)
            {
                float magnitude = Mathf.Abs(sample);
                if (peak < magnitude)
                {
                    peak = magnitude;
                }
            }

            return peak;
        }

        [Test]
        public void AMixBusHoldsACeilingThatTheSumOfTwoVoicesPasses()
        {
            using MadeObjects made = new();
            DspChainAsset ceiling = Chain(made, made.Track(DspLimiterAsset.Create(new DspLimiterOptions { CeilingDecibels = -6f, LookaheadSeconds = 0f })));
            AudioFilterHost first = Host(made, ceiling);
            AudioFilterHost second = Host(made, ceiling);
            int channels = first.ChannelCount;
            float[] left = FullScale(channels * 64);
            float[] right = FullScale(channels * 64);

            first.OnAudioFilterRead(left, channels);
            second.OnAudioFilterRead(right, channels);
            float[] mix = Sum(left, right);

            Assert.That(Peak(left), Is.LessThanOrEqualTo(0.51f), "each voice holds the ceiling on its own");
            Assert.That(Peak(mix), Is.GreaterThan(0.95f), "two voices that each held -6 dB still sum above it, which no per-voice bus can see");

            AudioMixBus bus = Bus(made, ceiling);
            bus.ProcessBuffer(mix, channels);

            Assert.That(Peak(mix), Is.LessThanOrEqualTo(0.51f), "the mix bus holds the ceiling of the sum");
            Assert.That(bus.SkippedBlocks, Is.Zero);
        }

        [Test]
        public void TheMasterMeterReadsTheSignalAfterTheBusChain()
        {
            using MadeObjects made = new();
            AudioMixBus bus = Bus(made, Chain(made, made.Track(DspLimiterAsset.Create(new DspLimiterOptions { CeilingDecibels = -6f, LookaheadSeconds = 0f }))));
            StereoPeakTap tap = AttachSyntheticTap(bus);
            MixMonitorMasterMeter meter = new();
            meter.ReadCapturedAudio(tap, 0d);
            Assert.That(meter.HasSignal, Is.False);

            float[] block = FullScale(bus.ChannelCount * 64);
            bus.ProcessBuffer(block, bus.ChannelCount);
            meter.ReadCapturedAudio(tap, 0.05d);

            Assert.That(meter.HasSignal, Is.True);
            Assert.That(meter.Left.Level, Is.EqualTo(block[0]));
            Assert.That(meter.Right.Level, Is.EqualTo(block[0]));
            Assert.That(meter.Left.Level, Is.EqualTo(AudioMath.DecibelsToLinear(-6f)).Within(0.001f));
        }

        [Test]
        public void TheMasterDisplaysPostChainTruePeakAndHoldsItThroughSilence()
        {
            using MadeObjects made = new();
            AudioMixBus bus = Bus(made, Chain(made, made.Track(DspLimiterAsset.Create(new DspLimiterOptions { CeilingDecibels = -6f, LookaheadSeconds = 0f }))));
            StereoPeakTap tap = AttachSyntheticTap(bus);
            MixMonitorMasterMeter meter = new();
            meter.ReadCapturedAudio(tap, 0d);
            Assert.That(meter.TruePeak.HasValue, Is.False);

            int channels = bus.ChannelCount;
            float[] block = new float[64 * channels];
            for (int frame = 0; frame < 64; ++frame)
            {
                block[frame * channels] = frame % 4 < 2 ? 0.75f : -0.75f;
            }

            bus.ProcessBuffer(block, channels);
            meter.ReadCapturedAudio(tap, 0.05d);
            float expected = AudioMath.DecibelsToLinear(-6f) * Mathf.Sqrt(2f);
            Assert.That(meter.TruePeak, Is.EqualTo(expected).Within(0.03f));
            Assert.That(meter.Left.Level, Is.EqualTo(AudioMath.DecibelsToLinear(-6f)).Within(0.001f));

            Array.Clear(block, 0, block.Length);
            bus.ProcessBuffer(block, channels);
            meter.ReadCapturedAudio(tap, 0.1d);
            Assert.That(meter.TruePeak, Is.EqualTo(expected).Within(0.03f));
            bus.ProcessBuffer(block, channels);
            meter.ReadCapturedAudio(tap, 1.1d);
            Assert.That(meter.TruePeak, Is.Zero);
            meter.Clear();
            Assert.That(meter.TruePeak.HasValue, Is.False);
        }

        [Test]
        public void ATruePeakLimiterAssetHoldsTheMasterTruePeakUnderItsCeiling()
        {
            using MadeObjects made = new();
            DspLimiterAsset limiter = made.Track(
                DspLimiterAsset.Create(
                    new DspLimiterOptions
                    {
                        CeilingDecibels = -6f,
                        LookaheadSeconds = 0.005f,
                        ReleaseSeconds = 0.05f,
                        TruePeak = true,
                    }
                )
            );
            Assert.That(limiter.Describe(), Does.Contain("dBTP"));
            AudioMixBus bus = Bus(made, Chain(made, limiter));
            StereoPeakTap tap = AttachSyntheticTap(bus);
            MixMonitorMasterMeter meter = new();

            // The same pattern that leaves a sample-peak limiter 3 dB over its ceiling between the samples.
            int channels = bus.ChannelCount;
            float[] block = new float[1_024 * channels];
            float loudest = 0f;
            for (int pass = 0; pass < 8; ++pass)
            {
                for (int frame = 0; frame < 1_024; ++frame)
                {
                    block[frame * channels] = frame % 4 < 2 ? 0.75f : -0.75f;
                }

                bus.ProcessBuffer(block, channels);
                meter.ReadCapturedAudio(tap, 0.05d * (pass + 1));
                loudest = Math.Max(loudest, meter.TruePeak.GetValueOrDefault());
            }

            float ceiling = AudioMath.DecibelsToLinear(-6f);
            Assert.That(loudest, Is.LessThanOrEqualTo(ceiling * 1.00001f), "the master meter reads the limited sum at or under -6 dBTP");
            Assert.That(loudest, Is.GreaterThan(ceiling * 0.9f), "the signal reaches the meter, turned down rather than off");
        }

        [Test]
        public void TheMasterReadsPostChainLoudnessAndClearsItAfterAStop()
        {
            using MadeObjects made = new();
            AudioMixBus bus = Bus(made, Chain(made, made.Track(DspLimiterAsset.Create(new DspLimiterOptions { CeilingDecibels = -12f, LookaheadSeconds = 0f }))));
            StereoPeakTap tap = AttachSyntheticTap(bus);
            MixMonitorMasterMeter meter = new();
            meter.ReadCapturedAudio(tap, 0d);
            Assert.That(meter.IntegratedLufs.HasValue, Is.False);

            MasterLoudness reference = new();
            int channels = bus.ChannelCount;
            int rate = bus.PreparedSampleRate;
            int frames = (int)Math.Round(rate / 10d, MidpointRounding.AwayFromZero) / 5;
            int count = frames * channels;
            float[] block = new float[count];
            for (int index = 0; index < 155; ++index)
            {
                Array.Clear(block, 0, count);
                for (int frame = 0; frame < frames; ++frame)
                {
                    block[frame * channels] = (float)(0.8d * Math.Sin(2d * Math.PI * 1_000d * (frames * index + frame) / rate));
                }

                bus.ProcessBuffer(block, channels);
                reference.Observe(block, 0, count, channels, rate);
                meter.ReadCapturedAudio(tap, (index + 1) * 0.02d);
            }

            Assert.That(reference.ShortTerm, Is.LessThan(-12d));
            Assert.That(meter.ShortTermLufs, Is.EqualTo(reference.ShortTerm).Within(0.01));
            Assert.That(meter.IntegratedLufs, Is.EqualTo(reference.Integrated).Within(0.01));

            meter.ReadCapturedAudio(tap, 3.5d);
            Assert.That(meter.ShortTermLufs.HasValue, Is.False);
            Assert.That(meter.IntegratedLufs.HasValue, Is.False);

            bus.ProcessBuffer(block, channels);
            meter.ReadCapturedAudio(tap, 3.52d);
            Assert.That(meter.HasSignal, Is.True);
            Assert.That(meter.IntegratedLufs.HasValue, Is.False);

            for (int index = 1; index < 25; ++index)
            {
                bus.ProcessBuffer(block, channels);
                meter.ReadCapturedAudio(tap, 3.52d + index * 0.02d);
            }
            Assert.That(meter.IntegratedLufs.HasValue, Is.True);
            Assert.That(meter.ShortTermLufs.HasValue, Is.False);

            bus.DetachPeakTap(tap);
            meter.Clear();
            Assert.That(meter.IntegratedLufs.HasValue, Is.False);
        }

        [Test]
        public void MasterAuditionFollowsTheInsertsAndClearsOnDetach()
        {
            using MadeObjects made = new();
            DspChainAsset chain = Chain(made, made.Track(DspLimiterAsset.Create(new DspLimiterOptions { CeilingDecibels = -6f, LookaheadSeconds = 0f })));
            AudioMixBus bus = Bus(made, chain);
            _ = bus.gameObject.AddComponent<AudioListener>();
            MixMonitorMasterMeter meter = new();
            meter.Sample(bus, 0d);
            Assert.That(meter.IsAttached, Is.True);
            // Drive the attached tap without native audio callbacks changing the synthetic input.
            bus.gameObject.SetActive(false);
            int channels = bus.ChannelCount;
            int count = Math.Max(512, bus.PreparedSampleRate / 50) * channels;
            float postInsert = AudioMath.DecibelsToLinear(-6f);
            float postFader = postInsert * AudioMath.DecibelsToLinear(-12f);

            meter.SetAudition(-12f, false);
            float[] attenuated = FullScale(count);
            bus.ProcessBuffer(attenuated, channels);
            Assert.That(attenuated[count - 1], Is.EqualTo(postFader).Within(0.001f));

            meter.SetAudition(meter.FaderDecibels, true);
            float[] muted = FullScale(count);
            bus.ProcessBuffer(muted, channels);
            Assert.That(muted[count - 1], Is.Zero);
            Assert.That(meter.FaderDecibels, Is.EqualTo(-12f));

            meter.SetAudition(meter.FaderDecibels, false);
            float[] unmuted = FullScale(count);
            bus.ProcessBuffer(unmuted, channels);
            Assert.That(unmuted[count - 1], Is.EqualTo(postFader).Within(0.001f));

            meter.SetAudition(meter.FaderDecibels, true);
            meter.Sample(bus, 0.05d);
            float[] detached = FullScale(count);
            bus.ProcessBuffer(detached, channels);
            Assert.That(detached[count - 1], Is.EqualTo(postInsert).Within(0.001f));
            Assert.That(meter.IsAttached, Is.False);
            Assert.That(meter.FaderDecibels, Is.Zero);
            Assert.That(meter.Muted, Is.False);
            Assert.That(bus.Chain, Is.SameAs(chain));
        }

        [Test]
        public void ATruePeakRemainsVisibleForOneSecondWithoutCallbacks()
        {
            using MadeObjects made = new();
            AudioMixBus bus = Bus(made, null);
            StereoPeakTap tap = AttachSyntheticTap(bus);
            MixMonitorMasterMeter meter = new();
            meter.ReadCapturedAudio(tap, 0d);
            bus.ProcessBuffer(new[] { 0.8f, 0.2f }, 2);
            meter.ReadCapturedAudio(tap, 0d);

            meter.ReadCapturedAudio(tap, 0.3d);
            Assert.That(meter.HasSignal, Is.False);
            Assert.That(meter.TruePeak, Is.EqualTo(0.8f));

            meter.ReadCapturedAudio(tap, 1d);
            Assert.That(meter.TruePeak.HasValue, Is.False);
        }

        [Test]
        public void TheMasterMeterHoldsEachPeakUntilItsOwnDeadline()
        {
            using MadeObjects made = new();
            AudioMixBus bus = Bus(made, null);
            StereoPeakTap tap = AttachSyntheticTap(bus);
            MixMonitorMasterMeter meter = new();
            meter.ReadCapturedAudio(tap, 0d);

            bus.ProcessBuffer(new[] { 0.8f, 0.2f }, 2);
            meter.ReadCapturedAudio(tap, 0.05d);
            bus.ProcessBuffer(new[] { 0.2f, 0.6f }, 2);
            meter.ReadCapturedAudio(tap, 0.1d);
            meter.ReadCapturedAudio(tap, 0.15d);

            Assert.That(meter.HasSignal, Is.True);
            Assert.That(meter.Left.Level, Is.EqualTo(0.2f));
            Assert.That(meter.Left.Held, Is.EqualTo(0.8f));
            Assert.That(meter.Right.Held, Is.EqualTo(0.6f));

            meter.ReadCapturedAudio(tap, 0.4d);
            Assert.That(meter.HasSignal, Is.False);
            Assert.That(meter.Left.Level, Is.Zero);
            Assert.That(meter.Left.Held, Is.EqualTo(0.8f));

            meter.ReadCapturedAudio(tap, 1.05d);
            Assert.That(meter.Left.Held, Is.Zero);
            Assert.That(meter.Right.Held, Is.EqualTo(0.6f));
            meter.ReadCapturedAudio(tap, 1.1d);
            Assert.That(meter.Right.Held, Is.Zero);
        }

        [Test]
        public void TheMasterHoldExpiresWhileTheLatestBlockIsStillCurrent()
        {
            using MadeObjects made = new();
            AudioMixBus bus = Bus(made, null);
            StereoPeakTap tap = AttachSyntheticTap(bus);
            MixMonitorMasterMeter meter = new();
            meter.ReadCapturedAudio(tap, 0d);
            bus.ProcessBuffer(new[] { 0.8f, 0.4f }, 2);
            meter.ReadCapturedAudio(tap, 0d);
            bus.ProcessBuffer(new[] { 0.2f, 0.1f }, 2);
            meter.ReadCapturedAudio(tap, 0.875d);
            meter.ReadCapturedAudio(tap, 1.0625d);

            Assert.That(meter.HasSignal, Is.True);
            Assert.That(meter.Left.Level, Is.EqualTo(0.2f));
            Assert.That(meter.Left.Held, Is.EqualTo(0.2f));
        }

        [Test]
        public void TheMasterMeterReleasesItsTapAndDiscardsOldPeaks()
        {
            using MadeObjects made = new();
            AudioMixBus bus = Bus(made, null);
            MixMonitorMasterMeter first = new();
            MixMonitorMasterMeter second = new();
            first.Sample(bus, 0d);
            Assert.That(first.IsAttached, Is.False);

            AudioListener listener = bus.gameObject.AddComponent<AudioListener>();
            first.Sample(bus, 0d);
            bus.ProcessBuffer(new[] { 0.7f, 0.8f }, 2);
            first.Sample(bus, 0.05d);
            second.Sample(bus, 0.05d);
            Assert.That(first.HasSignal, Is.True);
            Assert.That(second.IsAttached, Is.False);

            first.Sample(null, 0.1d);
            second.Sample(bus, 0.1d);
            Assert.That(first.Left.Held, Is.Zero);
            Assert.That(second.IsAttached, Is.True);
            Assert.That(second.HasSignal, Is.False);

            listener.enabled = false;
            second.Sample(bus, 0.15d);
            Assert.That(second.IsAttached, Is.False);
            listener.enabled = true;
            Assert.That(bus.TryAttachPeakTap(out StereoPeakTap tap), Is.True);
            bus.DetachPeakTap(tap);
            _ = bus.gameObject.AddComponent<AudioSource>();
            first.Sample(bus, 0.2d);
            Assert.That(first.IsAttached, Is.False);
        }

        [Test]
        public void ADetachedMasterTapReleasesMuteForACallbackHoldingIt()
        {
            using MadeObjects made = new();
            AudioMixBus bus = Bus(made, null);
            bus.gameObject.SetActive(false);
            Assert.That(bus.TryAttachPeakTap(out StereoPeakTap tap), Is.True);
            tap.AuditionGain = 0f;
            int channels = bus.ChannelCount;
            int count = Math.Max(512, bus.PreparedSampleRate / 50) * channels;
            float[] muted = FullScale(count);
            bus.ProcessBuffer(muted, channels);
            Assert.That(muted[count - 1], Is.Zero);

            bus.DetachPeakTap(tap);
            float[] retained = FullScale(count);
            tap.Observe(retained, channels);
            Assert.That(retained[count - 1], Is.EqualTo(1f));
        }

        [TestCase(2, false)]
        [TestCase(8, false)]
        [TestCase(2, true)]
        [TestCase(8, true)]
        [Category(AllocationTests.IntegrationCategory)]
        public void AListenerPeakTapUsesLessThanOnePercentOfABlockDeadline(int channels, bool rampAuditionGain)
        {
            const int Frames = 512;
            const int SampleRate = 48_000;
            const int Batches = 21;
            const int BlocksPerRead = 16;
            const int BlocksPerBatch = 2 * BlocksPerRead;
            using MadeObjects made = new();
            AudioMixBus bus = Bus(made, null);
            bus.gameObject.SetActive(false);
            int samplesPerBlock = Frames * channels;
            float[] block = new float[samplesPerBlock];
            for (int frame = 0; frame < Frames; ++frame)
            {
                for (int channel = 0; channel < channels; ++channel)
                {
                    block[frame * channels + channel] = 0.65f * Mathf.Sin(frame * (0.21f + channel * 0.067f));
                }
            }

            float[][] rendered = new float[BlocksPerRead][];
            for (int index = 0; index < BlocksPerRead; ++index)
            {
                rendered[index] = new float[samplesPerBlock];
            }

            (long Callback, long Drain) Measure(bool enabled, MasterLoudness loudness = null)
            {
                StereoPeakTap tap = null;
                if (enabled)
                {
                    Assert.That(bus.TryAttachPeakTap(out tap), Is.True);
                }

                long callback = 0;
                long drain = 0;
                for (int group = 0; group < BlocksPerBatch / BlocksPerRead; ++group)
                {
                    foreach (float[] output in rendered)
                    {
                        Array.Copy(block, output, samplesPerBlock);
                    }

                    long start = Stopwatch.GetTimestamp();
                    if (rampAuditionGain && tap != null)
                    {
                        for (int index = 0; index < BlocksPerRead; ++index)
                        {
                            tap.AuditionGain = index % 2 == 0 ? 0f : 1f;
                            bus.ProcessBuffer(rendered[index], channels);
                        }
                    }
                    else
                    {
                        foreach (float[] output in rendered)
                        {
                            bus.ProcessBuffer(output, channels);
                        }
                    }

                    callback += Stopwatch.GetTimestamp() - start;
                    if (tap != null)
                    {
                        start = Stopwatch.GetTimestamp();
                        bool received = tap.TryReadTruePeak(out _, out bool overrun, loudness);
                        tap.TryRead(out _, out _);
                        if (loudness != null)
                        {
                            _ = loudness.ShortTerm;
                            _ = loudness.Integrated;
                        }
                        drain += Stopwatch.GetTimestamp() - start;
                        Assert.That(received, Is.True, "the callback must enqueue every measured block");
                        Assert.That(overrun, Is.False);
                    }
                }

                bus.DetachPeakTap(tap);
                return (callback, drain);
            }

            _ = Measure(false);
            _ = Measure(true);
            // At 48 kHz the 21 batches feed the same meter over seven seconds of audio for its three-second window.
            MasterLoudness meter = new();
            _ = Measure(true, meter);
            long[] addedTicks = new long[Batches];
            long[] addedDrain = new long[Batches];
            for (int batch = 0; batch < Batches; ++batch)
            {
                bool baselineFirst = batch % 2 == 0;
                (long Callback, long Drain) passThrough = baselineFirst ? Measure(false) : (0L, 0L);
                (long Callback, long Drain) peaks = baselineFirst ? Measure(true) : (0L, 0L);
                (long Callback, long Drain) full = Measure(true, meter);
                if (!baselineFirst)
                {
                    peaks = Measure(true);
                    passThrough = Measure(false);
                }

                addedTicks[batch] = full.Callback - passThrough.Callback;
                addedDrain[batch] = full.Drain - peaks.Drain;
            }

            Assert.That(meter.ShortTerm.HasValue, Is.True);
            Assert.That(meter.Integrated.HasValue, Is.True);
            Array.Sort(addedTicks);
            Array.Sort(addedDrain);
            double ticksToMicrosecondsPerBlock = 1_000_000d / Stopwatch.Frequency / BlocksPerBatch;
            double median = addedTicks[Batches / 2] * ticksToMicrosecondsPerBlock;
            int p95Index = (95 * Batches + 99) / 100 - 1;
            double p95 = addedTicks[p95Index] * ticksToMicrosecondsPerBlock;
            double drainMedian = addedDrain[Batches / 2] * ticksToMicrosecondsPerBlock * BlocksPerRead;
            double drainP95 = addedDrain[p95Index] * ticksToMicrosecondsPerBlock * BlocksPerRead;
            double budget = Frames * 10_000d / SampleRate;
            string mode = rampAuditionGain ? "full audition ramps" : "unity gain";
            string report = $"Listener meter tap, {channels} channels, {mode}: added p50 {median:F2} us, p95 {p95:F2} us, budget {budget:F2} us.";
            TestContext.Out.WriteLine(report);
            TestContext.Out.WriteLine($"Added loudness drain per {BlocksPerRead} blocks: p50 {drainMedian:F2} us, p95 {drainP95:F2} us.");
            Assert.That(median, Is.LessThan(budget), report);
        }

        [Test]
        public void AMixBusAddsOnlyItsChainsLatency()
        {
            using MadeObjects made = new();
            AudioMixBus bus = Bus(made, Chain(made, made.Track(DspLimiterAsset.Create(new DspLimiterOptions { LookaheadSeconds = 0.005f }))));
            int lookahead = Mathf.RoundToInt(0.005f * bus.PreparedSampleRate);
            int channels = bus.ChannelCount;
            float[] block = new float[channels * (lookahead + 16)];
            for (int channel = 0; channel < channels; ++channel)
            {
                block[channel] = 0.25f;
            }

            bus.ProcessBuffer(block, channels);

            Assert.That(bus.LatencySamples, Is.EqualTo(lookahead));
            Assert.That(block[(lookahead - 1) * channels], Is.Zero, "the step has not arrived one frame early");
            Assert.That(block[lookahead * channels], Is.EqualTo(0.25f).Within(0.0001f), "the bus delays by its chain's lookahead and no block of its own");
        }

        [Test]
        public void AMixBusPassesTheMixWhenNoChainRuns()
        {
            using MadeObjects made = new();
            AudioMixBus bus = Bus(made, null);
            float[] block = Quiet(0.3f, 32);

            bus.ProcessBuffer(block, 2);

            Assert.That(block, Is.EqualTo(Quiet(0.3f, 32)), "a bus with no chain leaves the mix untouched");
            Assert.That(bus.SkippedBlocks, Is.Zero, "nothing was asked to run, so nothing was skipped");
        }

        [Test]
        public void AMixBusSkipsAndCountsABlockWiderThanItsLayout()
        {
            using MadeObjects made = new();
            AudioMixBus bus = Bus(made, Chain(made, made.Track(DspLimiterAsset.Create(new DspLimiterOptions { CeilingDecibels = -6f, LookaheadSeconds = 0f }))));
            float[] block = FullScale(12);

            bus.ProcessBuffer(block, bus.ChannelCount + 1);

            Assert.That(block, Is.EqualTo(FullScale(12)), "a chain prepared for a narrower block would index past its state");
            Assert.That(bus.GainReductionDecibels, Is.Zero);
            Assert.That(bus.SkippedBlocks, Is.EqualTo(1), "a block that never reached the chain must be visible, not silent");
        }

        [Test]
        public void ClearingAndRestoringTheChainStartsItClean()
        {
            using MadeObjects made = new();
            // A slow release leaves the last block's gain in the chain long enough to see it if it survives.
            DspChainAsset chain = Chain(
                made,
                made.Track(
                    DspLimiterAsset.Create(
                        new DspLimiterOptions
                        {
                            CeilingDecibels = -6f,
                            LookaheadSeconds = 0f,
                            ReleaseSeconds = 10f,
                        }
                    )
                )
            );
            AudioMixBus bus = Bus(made, chain);
            int channels = bus.ChannelCount;

            bus.ProcessBuffer(FullScale(channels * 16), channels);
            float[] held = Quiet(0.1f, channels * 16);
            bus.ProcessBuffer(held, channels);
            Assert.That(Peak(held), Is.LessThan(0.06f), "the held gain stays down for the rest of this bus");

            bus.Chain = null;
            bus.Chain = chain;
            float[] fresh = Quiet(0.1f, channels * 16);
            bus.ProcessBuffer(fresh, channels);

            Assert.That(Peak(fresh), Is.EqualTo(0.1f).Within(0.001f), "a restored chain must not inherit the last block's gain");
        }

        [Test]
        public void SettingTheRunningChainAgainKeepsItsState()
        {
            using MadeObjects made = new();
            DspChainAsset chain = Chain(
                made,
                made.Track(
                    DspLimiterAsset.Create(
                        new DspLimiterOptions
                        {
                            CeilingDecibels = -6f,
                            LookaheadSeconds = 0f,
                            ReleaseSeconds = 10f,
                        }
                    )
                )
            );
            AudioMixBus bus = Bus(made, chain);
            int channels = bus.ChannelCount;
            bus.ProcessBuffer(FullScale(channels * 16), channels);

            bus.Chain = chain;
            float[] held = Quiet(0.1f, channels * 16);
            bus.ProcessBuffer(held, channels);

            Assert.That(Peak(held), Is.LessThan(0.06f), "a scene that sets the same bus again must not restart its release");
        }

        [Test]
        public void ARateChangeRepreparesTheChain()
        {
            using MadeObjects made = new();
            AudioMixBus bus = Bus(made, Chain(made, made.Track(DspLimiterAsset.Create(new DspLimiterOptions { CeilingDecibels = -6f, LookaheadSeconds = 0f }))));
            int channels = bus.ChannelCount;
            bus.ProcessBuffer(FullScale(channels * 64), channels);
            DspChain before = bus.LiveChain;

            bus.OnAudioConfigurationChanged(deviceChanged: true);

            Assert.That(bus.LiveChain, Is.Not.SameAs(before), "a chain sized for the old rate must not survive a device change");
            Assert.That(bus.LiveChain.Count, Is.EqualTo(1), "the chain is rebuilt for the new device instead of kept at the old rate");
            float[] block = FullScale(channels * 64);
            bus.ProcessBuffer(block, channels);
            Assert.That(Peak(block), Is.LessThanOrEqualTo(0.51f), "the rebuilt chain runs");
            Assert.That(bus.SkippedBlocks, Is.Zero);
        }

        [Test]
        public void InitializePreparesTheSavedChain()
        {
            using MadeObjects made = new();
            DspChainAsset chain = Chain(made, made.Track(DspBitCrusherAsset.Create(new DspBitCrusherOptions { Bits = 1 })));
            AudioMixBus bus = made.Track(new GameObject("mix bus")).AddComponent<AudioMixBus>();
            SerializedObject serialized = new(bus);
            serialized.FindProperty("_chain").objectReferenceValue = chain;
            serialized.ApplyModifiedPropertiesWithoutUndo();

            bus.Initialize();

            Assert.That(bus.LiveChain != null, Is.True, "a chain saved on the object must be prepared when it loads");
            float[] block = Quiet(0.3f, bus.ChannelCount * 4);
            bus.ProcessBuffer(block, bus.ChannelCount);
            Assert.That(Peak(block), Is.EqualTo(1f).Within(0.0001f), "one bit keeps only the ends of the range, so 0.3 leaves as 1");
        }

        [Test]
        public void TheLayoutMatchesTheDeviceItRead()
        {
            AudioLayout layout = new();
            Assert.That(layout.MatchesDevice(), Is.False, "nothing is prepared before the first read");

            layout.Refresh();

            Assert.That(layout.SampleRate, Is.GreaterThan(0));
            Assert.That(layout.MatchesDevice(), Is.True, "an enable after no device change must not re-prepare a running chain");
        }

        [Test]
        public void AMixBusNamesTheListenerItNeeds()
        {
            using MadeObjects made = new();
            AudioMixBus bus = Bus(made, null);
            Assert.That(bus.IsOnListener, Is.False, "a bus on any other object receives no block");

            made.Track(bus.gameObject.AddComponent<AudioListener>());

            Assert.That(bus.IsOnListener, Is.True);
        }

        [Test]
        public void AMixBusPreparesAChainBeforeItRuns()
        {
            using MadeObjects made = new();
            DspChainAsset chain = Chain(made, made.Track(DspCompressorAsset.Create(new DspCompressorOptions { ThresholdDecibels = -20f })));

            AudioMixBus bus = Bus(made, null);
            bus.Warm(chain);
            Assert.That(bus.IsPrepared(chain), Is.True, "a warmed chain is ready, so switching to it on the audio path allocates nothing");

            bus.Chain = chain;

            Assert.That(bus.LiveChain.Count, Is.EqualTo(1));
            Assert.That(bus.SkippedBlocks, Is.Zero);
        }

        [Test]
        public void AMixBusParameterReachesEveryShapeAndEndsWhenAnotherChainRuns()
        {
            using MadeObjects made = new();
            AudioMixBus bus = Bus(made, null);
            Assert.That(bus.TrySetParameter("frequencyHz", 500f), Is.False);
            Assert.That(bus.TrySetParameter(0, "frequencyHz", 500f), Is.False);

            DspChainAsset primary = Chain(
                made,
                made.Track(DspFilterAsset.Create(new DspFilterOptions { FrequencyHz = 2_500f, Quality = 0.7f })),
                made.Track(DspFilterAsset.Create(new DspFilterOptions { FrequencyHz = 4_500f, Quality = 1.1f }))
            );
            DspChainAsset alternate = Chain(made, made.Track(DspFilterAsset.Create(new DspFilterOptions { FrequencyHz = 1_800f, Quality = 0.8f })));

            bus.Chain = primary;
            Assert.That(bus.TrySetParameter("frequencyHz", 800f), Is.True);
            Assert.That(bus.TrySetParameter(1, "frequencyHz", 1_600f), Is.True);
            Assert.That(bus.TrySetParameter("missing", 500f), Is.False);
            Assert.That(bus.TrySetParameter("frequencyHz", float.NaN), Is.False);
            Assert.That(bus.TrySetParameter(2, "frequencyHz", 500f), Is.False);

            int[] shapes = 2 <= bus.ChannelCount ? new[] { 1, 2 } : new[] { 1 };
            foreach (int channels in shapes)
            {
                bus.ProcessBuffer(new float[64 * channels], channels);
                Assert.That(bus.LiveChain.TryGetParameter(0, "frequencyHz", out float freq0), Is.True);
                Assert.That(bus.LiveChain.TryGetParameter(1, "frequencyHz", out float freq1), Is.True);
                Assert.That(freq0, Is.EqualTo(800f).Within(1e-3f), $"MixBus[0] mismatch at {channels}ch");
                Assert.That(freq1, Is.EqualTo(1_600f).Within(1e-3f), $"MixBus[1] mismatch at {channels}ch");
            }

            // Assigning the running asset again does nothing, so the change stays.
            bus.Chain = primary;
            bus.ProcessBuffer(new float[64], 1);
            Assert.That(bus.LiveChain.TryGetParameter(0, "frequencyHz", out float kept), Is.True);
            Assert.That(kept, Is.EqualTo(800f).Within(1e-3f), "assigning the running chain again keeps its change");

            // A chain selected again after another one ran starts from its authored values in every shape.
            bus.Chain = alternate;
            bus.Chain = primary;
            foreach (int channels in shapes)
            {
                bus.ProcessBuffer(new float[64 * channels], channels);
                Assert.That(bus.LiveChain.TryGetParameter(0, "frequencyHz", out float restored0), Is.True);
                Assert.That(bus.LiveChain.TryGetParameter(1, "frequencyHz", out float restored1), Is.True);
                Assert.That(restored0, Is.EqualTo(2_500f).Within(1e-3f), $"MixBus[0] default not restored at {channels}ch");
                Assert.That(restored1, Is.EqualTo(4_500f).Within(1e-3f), $"MixBus[1] default not restored at {channels}ch");
            }
        }

        [Test]
        public void AMixBusLiveParameterSurvivesDeviceChangeInEveryShapeAndRestoresAfterSwitchingChains()
        {
            using MadeObjects made = new();
            DspChainAsset primary = Chain(
                made,
                made.Track(DspFilterAsset.Create(new DspFilterOptions { FrequencyHz = 2_500f, Quality = 0.7f })),
                made.Track(DspFilterAsset.Create(new DspFilterOptions { FrequencyHz = 4_500f, Quality = 1.1f }))
            );
            DspChainAsset alternate = Chain(made, made.Track(DspFilterAsset.Create(new DspFilterOptions { FrequencyHz = 1_800f, Quality = 0.8f })));
            AudioMixBus bus = Bus(made, primary);

            Assert.That(bus.TrySetParameter(0, "frequencyHz", 750f), Is.True);
            Assert.That(bus.TrySetParameter(1, "quality", 2.3f), Is.True);
            DspChain before = bus.LiveChain;

            bus.OnAudioConfigurationChanged(deviceChanged: true);
            Assert.That(bus.LiveChain, Is.Not.SameAs(before), "a device change rebuilds the mix bus chain");

            // A second device change keeps carrying the same live values.
            DspChain afterFirst = bus.LiveChain;
            bus.OnAudioConfigurationChanged(deviceChanged: true);
            Assert.That(bus.LiveChain, Is.Not.SameAs(afterFirst));

            int[] shapes = 2 <= bus.ChannelCount ? new[] { 1, 2 } : new[] { 1 };
            foreach (int channels in shapes)
            {
                bus.ProcessBuffer(new float[64 * channels], channels);
                Assert.That(bus.LiveChain.TryGetParameter(0, "frequencyHz", out float freq0), Is.True);
                Assert.That(bus.LiveChain.TryGetParameter(1, "quality", out float quality1), Is.True);
                Assert.That(freq0, Is.EqualTo(750f).Within(1e-3f), $"MixBus[0] frequency lost across rebuild at {channels}ch");
                Assert.That(quality1, Is.EqualTo(2.3f).Within(1e-3f), $"MixBus[1] quality lost across rebuild at {channels}ch");
            }

            bus.Chain = alternate;
            bus.Chain = primary;
            foreach (int channels in shapes)
            {
                bus.ProcessBuffer(new float[64 * channels], channels);
                Assert.That(bus.LiveChain.TryGetParameter(0, "frequencyHz", out float restored0), Is.True);
                Assert.That(bus.LiveChain.TryGetParameter(1, "quality", out float restored1), Is.True);
                Assert.That(restored0, Is.EqualTo(2_500f).Within(1e-3f), $"MixBus[0] authored frequency not restored after rebuild at {channels}ch");
                Assert.That(restored1, Is.EqualTo(1.1f).Within(1e-3f), $"MixBus[1] authored quality not restored after rebuild at {channels}ch");
            }
        }
    }
}
