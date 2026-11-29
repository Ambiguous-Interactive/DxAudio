namespace WallstopStudios.DxAudio.Tests
{
    using System;
    using System.Collections.Generic;
    using NUnit.Framework;

    public sealed class LiveAudioPumpTests
    {
        public static IEnumerable<TestCaseData> InvalidPrepareLayouts()
        {
            yield return new TestCaseData(0, 1, 512, 0.1d, 4d, 0.015d).SetName("ZeroSampleRateIsRefused");
            yield return new TestCaseData(-44100, 1, 512, 0.1d, 4d, 0.015d).SetName("NegativeSampleRateIsRefused");
            yield return new TestCaseData(44100, 0, 512, 0.1d, 4d, 0.015d).SetName("ZeroChannelsIsRefused");
            yield return new TestCaseData(44100, 3, 512, 0.1d, 4d, 0.015d).SetName("MoreThanStereoChannelsIsRefused");
            yield return new TestCaseData(44100, 1, 32, 0.1d, 4d, 0.015d).SetName("TinyChunkSizeIsRefused");
            yield return new TestCaseData(44100, 1, 8192, 0.1d, 4d, 0.015d).SetName("OversizedChunkSizeIsRefused");
            yield return new TestCaseData(44100, 1, 512, 0.005d, 4d, 0.002d).SetName("LeadBelowFloorIsRefused");
            yield return new TestCaseData(44100, 1, 512, 0.75d, 4d, 0.015d).SetName("LeadAboveCeilingIsRefused");
            yield return new TestCaseData(44100, 1, 512, double.NaN, 4d, 0.015d).SetName("NonFiniteLeadIsRefused");
            yield return new TestCaseData(44100, 1, 512, 0.1d, 0d, 0.015d).SetName("ZeroBudgetIsRefused");
            yield return new TestCaseData(44100, 1, 512, 0.1d, 4d, 0.004d).SetName("TinyFlushKeepIsRefused");
            yield return new TestCaseData(44100, 1, 512, 0.1d, 4d, 0.1d).SetName("FlushKeepAtLeadIsRefused");
        }

        [TestCaseSource(nameof(InvalidPrepareLayouts))]
        public void InvalidPrepareLayoutLeavesThePumpUnprepared(
            int sampleRate,
            int channels,
            int chunkFrames,
            double targetLeadSeconds,
            double frameBudgetMilliseconds,
            double flushKeepSeconds
        )
        {
            LiveAudioPump pump = new();
            bool prepared = pump.TryPrepare(sampleRate, channels, chunkFrames, targetLeadSeconds, frameBudgetMilliseconds, flushKeepSeconds);

            Assert.That(prepared, Is.False);
            Assert.That(pump.IsPrepared, Is.False);
        }

        [Test]
        public void PumpingFillsUpToTargetLeadWithContinuousSampleCursors()
        {
            LiveAudioPump pump = new();
            Assert.That(pump.TryPrepare(44100, 1, chunkFrames: 512, targetLeadSeconds: 0.100d), Is.True);

            StubSink sink = new(44100, 1);
            RampProducer producer = new(gain: 1f);

            int pushed = pump.Pump(producer, sink);

            Assert.That(pushed, Is.EqualTo(9));
            Assert.That(pump.ChunksPushed, Is.EqualTo(9L));
            Assert.That(pump.FrameCursor, Is.EqualTo(9L * 512L));
            Assert.That(sink.BufferedSeconds, Is.GreaterThanOrEqualTo(0.100d));
            Assert.That(sink.BufferedSeconds, Is.LessThanOrEqualTo(LiveAudioPump.MaximumLeadSeconds));
            Assert.That(sink.RecordedStarts.Count, Is.EqualTo(9));
            for (int index = 0; index < sink.RecordedStarts.Count; ++index)
            {
                Assert.That(sink.RecordedStarts[index], Is.EqualTo(index * 512L));
            }
        }

        [Test]
        public void PumpingStopsOnceTheFrameBudgetIsSpent()
        {
            LiveAudioPump pump = new();
            Assert.That(pump.TryPrepare(44100, 1, chunkFrames: 512, targetLeadSeconds: 0.100d, frameBudgetMilliseconds: 4.0d), Is.True);

            StubSink sink = new(44100, 1);
            RampProducer producer = new(gain: 1f);
            int calls = 0;

            int pushed = pump.Pump(
                producer,
                sink,
                () =>
                {
                    ++calls;
                    return calls * 2.5d;
                }
            );

            Assert.That(pushed, Is.EqualTo(2));
            Assert.That(pump.ChunksPushed, Is.EqualTo(2L));
            Assert.That(pump.LastPumpMilliseconds, Is.EqualTo(5.0d).Within(1e-6));
        }

        [Test]
        public void AStalledSinkNeverCausesAnInfinitePumpLoop()
        {
            LiveAudioPump pump = new();
            Assert.That(pump.TryPrepare(44100, 1, chunkFrames: 512, targetLeadSeconds: 0.050d), Is.True);

            StubSink sink = new(44100, 1, advanceBufferOnPush: false);
            RampProducer producer = new(gain: 1f);

            int pushed = pump.Pump(producer, sink);

            Assert.That(pushed, Is.GreaterThan(0));
            Assert.That(pushed, Is.LessThanOrEqualTo(8));
        }

        [Test]
        public void ParameterChangeFlushesQueuedChunksAndRestartsAtTheKeptFrameBoundary()
        {
            LiveAudioPump pump = new();
            Assert.That(pump.TryPrepare(44100, 1, chunkFrames: 512, targetLeadSeconds: 0.100d, frameBudgetMilliseconds: 4.0d, flushKeepSeconds: 0.015d), Is.True);

            StubSink sink = new(44100, 1);
            RampProducer producer = new(gain: 1f);
            pump.Pump(producer, sink);

            producer.Gain = 3f;
            bool flushed = pump.TryNotifyParameterChanged(producer, sink);

            Assert.That(flushed, Is.True);
            Assert.That(pump.FlushCount, Is.EqualTo(1));
            Assert.That(sink.LastFlushKeepSeconds, Is.EqualTo(0.015d).Within(1e-9));
            Assert.That(sink.BufferedSeconds, Is.GreaterThanOrEqualTo(0.100d));
            Assert.That(sink.KeptEndFrame, Is.LessThan(9L * 512L));
            Assert.That(sink.FirstPostFlushStartFrame, Is.EqualTo(sink.KeptEndFrame));
            Assert.That(sink.FirstPostFlushSample, Is.EqualTo(3f).Within(1e-6f));
        }

        [Test]
        public void VolumeAndPanClampFiniteInputsAndRejectNonFiniteOnes()
        {
            LiveAudioPump pump = new();
            StubSink sink = new(44100, 2);

            Assert.That(pump.TrySetVolume(sink, 1.8f), Is.True);
            Assert.That(sink.Volume, Is.EqualTo(1f));
            Assert.That(pump.TrySetVolume(sink, -0.5f), Is.True);
            Assert.That(sink.Volume, Is.EqualTo(0f));
            Assert.That(pump.TrySetVolume(sink, float.NaN), Is.False);
            Assert.That(sink.Volume, Is.EqualTo(0f));

            Assert.That(pump.TrySetPan(sink, 2.5f), Is.True);
            Assert.That(sink.Pan, Is.EqualTo(1f));
            Assert.That(pump.TrySetPan(sink, -2.5f), Is.True);
            Assert.That(sink.Pan, Is.EqualTo(-1f));
            Assert.That(pump.TrySetPan(sink, float.PositiveInfinity), Is.False);
            Assert.That(sink.Pan, Is.EqualTo(-1f));
        }

        [Test]
        public void MismatchedOrClosedSinkPushesNothing()
        {
            LiveAudioPump pump = new();
            Assert.That(pump.TryPrepare(44100, 2), Is.True);
            RampProducer producer = new(gain: 1f);

            StubSink wrongRate = new(48000, 2);
            StubSink wrongChannels = new(44100, 1);
            StubSink closed = new(44100, 2, isOpen: false);

            Assert.That(pump.Pump(producer, wrongRate), Is.EqualTo(0));
            Assert.That(pump.Pump(producer, wrongChannels), Is.EqualTo(0));
            Assert.That(pump.Pump(producer, closed), Is.EqualTo(0));
            Assert.That(pump.Pump(null, new StubSink(44100, 2)), Is.EqualTo(0));
            Assert.That(pump.Pump(producer, null), Is.EqualTo(0));
        }

        private sealed class RampProducer : ILiveAudioProducer
        {
            public float Gain { get; set; }

            public long LastStartFrame { get; private set; }

            public RampProducer(float gain)
            {
                Gain = gain;
            }

            public void Render(float[] interleavedBuffer, int frameCount, int channels, long startFrame)
            {
                LastStartFrame = startFrame;
                int total = frameCount * channels;
                for (int index = 0; index < total; ++index)
                {
                    interleavedBuffer[index] = Gain;
                }
            }
        }

        private sealed class StubSink : ILiveAudioSink
        {
            public bool IsOpen { get; private set; }

            public int SampleRate { get; }

            public int Channels { get; }

            public double BufferedSeconds => _bufferedSeconds;

            public int UnderrunCount => 0;

            public float Volume { get; private set; } = 1f;

            public float Pan { get; private set; }

            public double LastFlushKeepSeconds { get; private set; }

            public long KeptEndFrame { get; private set; }

            public long FirstPostFlushStartFrame { get; private set; } = -1L;

            public float FirstPostFlushSample { get; private set; }

            public List<long> RecordedStarts { get; } = new();

            private readonly bool _advanceBufferOnPush;
            private double _bufferedSeconds;
            private long _queuedFrames;
            private bool _expectPostFlush;

            public StubSink(int sampleRate, int channels, bool isOpen = true, bool advanceBufferOnPush = true)
            {
                SampleRate = sampleRate;
                Channels = channels;
                IsOpen = isOpen;
                _advanceBufferOnPush = advanceBufferOnPush;
            }

            public bool TryPush(float[] interleavedBuffer, int frameCount, out double bufferedSeconds)
            {
                if (!IsOpen || interleavedBuffer == null || frameCount <= 0)
                {
                    bufferedSeconds = _bufferedSeconds;
                    return false;
                }

                long startFrame = _queuedFrames;
                RecordedStarts.Add(startFrame);
                if (_expectPostFlush)
                {
                    FirstPostFlushStartFrame = startFrame;
                    FirstPostFlushSample = interleavedBuffer[0];
                    _expectPostFlush = false;
                }

                _queuedFrames += frameCount;
                if (_advanceBufferOnPush)
                {
                    _bufferedSeconds += frameCount / (double)SampleRate;
                }

                bufferedSeconds = _bufferedSeconds;
                return true;
            }

            public bool TrySetVolume(float volume)
            {
                if (!IsOpen)
                {
                    return false;
                }

                Volume = volume;
                return true;
            }

            public bool TrySetPan(float pan)
            {
                if (!IsOpen)
                {
                    return false;
                }

                Pan = pan;
                return true;
            }

            public bool TryFlushAfter(double keepSeconds, out long keptEndFrame)
            {
                if (!IsOpen)
                {
                    keptEndFrame = 0L;
                    return false;
                }

                LastFlushKeepSeconds = keepSeconds;
                int keptChunks = Math.Max(1, (int)Math.Ceiling((keepSeconds * SampleRate) / 512d));
                KeptEndFrame = keptChunks * 512L;
                _queuedFrames = KeptEndFrame;
                _bufferedSeconds = KeptEndFrame / (double)SampleRate;
                _expectPostFlush = true;
                keptEndFrame = KeptEndFrame;
                return true;
            }

            public void Stop()
            {
                _bufferedSeconds = 0d;
                _queuedFrames = 0L;
            }
        }
    }
}
