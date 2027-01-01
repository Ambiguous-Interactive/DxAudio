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

            int pushed = pump.Pump(producer, sink, () => 0d);

            Assert.That(pushed, Is.EqualTo(9));
            Assert.That(pump.ChunksPushed, Is.EqualTo(9L));
            Assert.That(pump.FrameCursor, Is.EqualTo(9L * 512L));
            Assert.That(sink.BufferedSeconds, Is.GreaterThanOrEqualTo(0.100d));
            Assert.That(sink.BufferedSeconds, Is.LessThanOrEqualTo(LiveAudioPump.MaximumLeadSeconds));
            Assert.That(producer.RenderStarts.Count, Is.EqualTo(9));
            Assert.That(sink.RecordedStarts.Count, Is.EqualTo(9));
            for (int index = 0; index < 9; ++index)
            {
                long expectedStart = index * 512L;
                Assert.That(producer.RenderStarts[index], Is.EqualTo(expectedStart));
                Assert.That(sink.RecordedStarts[index], Is.EqualTo(expectedStart));
            }
        }

        [TestCase(0d, 9, TestName = "An empty stream fills to the target past the frame budget")]
        [TestCase(0.049d, 5, TestName = "A stream under half the target fills to it past the frame budget")]
        [TestCase(0.050d, 2, TestName = "A stream at half the target stops once the frame budget is spent")]
        public void OnlyATopUpStopsAtTheFrameBudget(double heldSeconds, int expectedChunks)
        {
            LiveAudioPump pump = new();
            Assert.That(pump.TryPrepare(44100, 1, chunkFrames: 512, targetLeadSeconds: 0.100d, frameBudgetMilliseconds: 4.0d), Is.True);

            StubSink sink = new(44100, 1);
            sink.Hold(heldSeconds);
            RampProducer producer = new(gain: 1f);
            int calls = 0;

            // Each chunk costs 2.5 ms, so the 4 ms budget stops a top-up after its second chunk (#502).
            int pushed = pump.Pump(producer, sink, () =>
            {
                ++calls;
                return calls * 2.5d;
            });

            Assert.That(pushed, Is.EqualTo(expectedChunks));
            Assert.That(pump.ChunksPushed, Is.EqualTo((long)expectedChunks));
            Assert.That(pump.LastPumpMilliseconds, Is.EqualTo(expectedChunks * 2.5d).Within(1e-6));
        }

        [Test]
        public void AFlushRefillsToTheTargetPastTheFrameBudget()
        {
            LiveAudioPump pump = new();
            Assert.That(pump.TryPrepare(44100, 1, chunkFrames: 512, targetLeadSeconds: 0.100d, frameBudgetMilliseconds: 4.0d, flushKeepSeconds: 0.015d), Is.True);

            StubSink sink = new(44100, 1);
            RampProducer producer = new(gain: 1f);
            pump.Pump(producer, sink, () => 0d);
            int calls = 0;

            bool flushed = pump.TryNotifyParameterChanged(producer, sink, () =>
            {
                ++calls;
                return calls * 2.5d;
            });

            Assert.That(flushed, Is.True);
            Assert.That(sink.KeptEndFrame, Is.EqualTo(1024L), "the flush keeps two chunks, under half the target");
            Assert.That(sink.BufferedSeconds, Is.GreaterThanOrEqualTo(0.100d));
        }

        [Test]
        public void FailedPushRecordsElapsedTimeWithoutAdvancingTheCursor()
        {
            LiveAudioPump pump = new();
            Assert.That(pump.TryPrepare(44100, 1, chunkFrames: 512, targetLeadSeconds: 0.100d), Is.True);

            StubSink sink = new(44100, 1, failAfterPushes: 1);
            RampProducer producer = new(gain: 1f);
            int calls = 0;

            int pushed = pump.Pump(producer, sink, () =>
            {
                ++calls;
                return calls * 1.25d;
            });

            Assert.That(pushed, Is.EqualTo(1));
            Assert.That(pump.FrameCursor, Is.EqualTo(512L));
            Assert.That(pump.LastPumpMilliseconds, Is.EqualTo(2.5d).Within(1e-6));
            Assert.That(pump.PeakPumpMilliseconds, Is.EqualTo(2.5d).Within(1e-6));
        }

        [Test]
        public void AStalledSinkNeverCausesAnInfinitePumpLoop()
        {
            LiveAudioPump pump = new();
            Assert.That(pump.TryPrepare(44100, 1, chunkFrames: 512, targetLeadSeconds: 0.050d), Is.True);

            StubSink sink = new(44100, 1, advanceBufferOnPush: false);
            RampProducer producer = new(gain: 1f);

            int pushed = pump.Pump(producer, sink, () => 0d);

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
            pump.Pump(producer, sink, () => 0d);
            int rendersBeforeFlush = producer.RenderStarts.Count;

            producer.Gain = 3f;
            bool flushed = pump.TryNotifyParameterChanged(producer, sink, () => 0d);

            Assert.That(flushed, Is.True);
            Assert.That(pump.FlushCount, Is.EqualTo(1));
            Assert.That(sink.LastFlushKeepSeconds, Is.EqualTo(0.015d).Within(1e-9));
            Assert.That(sink.BufferedSeconds, Is.GreaterThanOrEqualTo(0.100d));
            Assert.That(sink.KeptEndFrame, Is.LessThan(9L * 512L));
            Assert.That(producer.RenderStarts.Count, Is.GreaterThan(rendersBeforeFlush));
            Assert.That(producer.RenderStarts[rendersBeforeFlush], Is.EqualTo(sink.KeptEndFrame));
            Assert.That(sink.FirstPostFlushStartFrame, Is.EqualTo(sink.KeptEndFrame));
            Assert.That(sink.FirstPostFlushSample, Is.EqualTo(3f).Within(1e-6f));
        }

        [Test]
        public void RefusedFlushLeavesFlushCountAndCursorUnchanged()
        {
            LiveAudioPump pump = new();
            Assert.That(pump.TryPrepare(44100, 1, chunkFrames: 512, targetLeadSeconds: 0.100d), Is.True);

            StubSink sink = new(44100, 1, allowFlush: false);
            RampProducer producer = new(gain: 1f);
            pump.Pump(producer, sink, () => 0d);
            long cursorBefore = pump.FrameCursor;

            bool flushed = pump.TryNotifyParameterChanged(producer, sink, () => 0d);

            Assert.That(flushed, Is.False);
            Assert.That(pump.FlushCount, Is.EqualTo(0));
            Assert.That(pump.FrameCursor, Is.EqualTo(cursorBefore));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void CallbacksCannotReplaceOrResetTheActivePump(bool flush)
        {
            LiveAudioPump pump = new();
            Assert.That(pump.TryPrepare(48_000, 1), Is.True);
            StubSink sink = new(48_000, 1);
            RampProducer current = new(0.75f);
            RampProducer other = new(0.125f);
            current.DuringRender = () =>
            {
                if (current.RenderStarts.Count != 2)
                {
                    return;
                }

                pump.Reset();
                Assert.That(pump.FrameCursor, Is.EqualTo(sink.KeptEndFrame + 512L));
                Assert.That(pump.TryPrepare(48_000, 1), Is.False);
                Assert.That(pump.Pump(other, sink), Is.Zero);
                Assert.That(pump.TryNotifyParameterChanged(other, sink), Is.False);
            };
            if (flush)
            {
                Assert.That(pump.TryNotifyParameterChanged(current, sink, () => 0d), Is.True);
            }
            else
            {
                Assert.That(pump.Pump(current, sink, () => 0d), Is.GreaterThan(1));
            }

            Assert.That(current.RenderStarts.Count, Is.GreaterThan(1));
            Assert.That(other.RenderStarts, Is.Empty);
            Assert.That(pump.FrameCursor, Is.EqualTo(sink.KeptEndFrame + current.RenderStarts.Count * 512L));
            Assert.That(pump.ChunksPushed, Is.EqualTo(current.RenderStarts.Count));
            current.DuringRender = () => throw new InvalidOperationException();
            Assert.Throws<InvalidOperationException>(() => pump.TryNotifyParameterChanged(current, sink));
            Assert.That(pump.TryPrepare(48_000, 1), Is.True);
            Assert.That(pump.TryNotifyParameterChanged(other, sink), Is.True);
            Assert.That(other.RenderStarts, Is.Not.Empty);
        }

        [Test]
        public void ResetClearsCountersWhilePreservingPreparedLayoutAndInvalidRePrepareInvalidates()
        {
            LiveAudioPump pump = new();
            Assert.That(pump.TryPrepare(44100, 2, chunkFrames: 512, targetLeadSeconds: 0.100d), Is.True);

            StubSink sink = new(44100, 2);
            RampProducer producer = new(gain: 1f);
            pump.Pump(producer, sink, () => 0.5d);
            pump.Reset();

            Assert.That(pump.IsPrepared, Is.True);
            Assert.That(pump.SampleRate, Is.EqualTo(44100));
            Assert.That(pump.Channels, Is.EqualTo(2));
            Assert.That(pump.FrameCursor, Is.EqualTo(0L));
            Assert.That(pump.ChunksPushed, Is.EqualTo(0L));
            Assert.That(pump.FlushCount, Is.EqualTo(0));
            Assert.That(pump.PeakBufferedSeconds, Is.EqualTo(0d));
            Assert.That(pump.PeakPumpMilliseconds, Is.EqualTo(0d));

            Assert.That(pump.TryPrepare(0, 2), Is.False);
            Assert.That(pump.IsPrepared, Is.False);
            Assert.That(pump.Pump(producer, sink, () => 0d), Is.EqualTo(0));
        }

        [Test]
        public void SharedMathHelpersCheckFiniteDoublesAndConvertStopwatchTicks()
        {
            Assert.That(AudioMath.IsFinite(0d), Is.True);
            Assert.That(AudioMath.IsFinite(-123.45d), Is.True);
            Assert.That(AudioMath.IsFinite(double.NaN), Is.False);
            Assert.That(AudioMath.IsFinite(double.PositiveInfinity), Is.False);
            Assert.That(AudioMath.IsFinite(double.NegativeInfinity), Is.False);
            Assert.That(AudioMath.TicksToMilliseconds(0L), Is.EqualTo(0d));
            Assert.That(AudioMath.TicksToMilliseconds(System.Diagnostics.Stopwatch.Frequency), Is.EqualTo(1000d).Within(1e-6));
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

        [Test]
        public void LiveAudioSinksValidatesLayoutsAndDisposesRejectedSinks()
        {
            LiveAudioSinks.Register(null);
            try
            {
                Assert.That(LiveAudioSinks.HasFactory, Is.False);
                Assert.That(LiveAudioSinks.TryCreate(48_000, 2, LiveAudioPump.DefaultTargetLeadSeconds, out ILiveAudioSink missing), Is.False);
                Assert.That(missing == null, Is.True);

                int factoryCalls = 0;
                LiveAudioSinks.Register(
                    (int sampleRate, int channels, double leadSeconds, out ILiveAudioSink sink) =>
                    {
                        ++factoryCalls;
                        sink = new DisposableStubSink(sampleRate, channels);
                        return true;
                    }
                );

                Assert.That(LiveAudioSinks.HasFactory, Is.True);
                Assert.That(LiveAudioSinks.TryCreate(0, 2, 0.1d, out _), Is.False);
                Assert.That(LiveAudioSinks.TryCreate(48_000, 0, 0.1d, out _), Is.False);
                Assert.That(LiveAudioSinks.TryCreate(48_000, 3, 0.1d, out _), Is.False);
                Assert.That(LiveAudioSinks.TryCreate(48_000, 2, double.NaN, out _), Is.False);
                Assert.That(LiveAudioSinks.TryCreate(48_000, 2, 0.001d, out _), Is.False);
                Assert.That(LiveAudioSinks.TryCreate(48_000, 2, 1.0d, out _), Is.False);
                Assert.That(factoryCalls, Is.EqualTo(0), "invalid layouts are refused before calling the factory");

                Assert.That(LiveAudioSinks.TryCreate(48_000, 2, LiveAudioPump.DefaultTargetLeadSeconds, out ILiveAudioSink valid), Is.True);
                Assert.That(valid != null, Is.True);
                Assert.That(valid.SampleRate, Is.EqualTo(48_000));
                Assert.That(valid.Channels, Is.EqualTo(2));
                Assert.That(factoryCalls, Is.EqualTo(1));

                DisposableStubSink closedSink = new(48_000, 2, isOpen: false);
                LiveAudioSinks.Register(
                    (int sampleRate, int channels, double leadSeconds, out ILiveAudioSink sink) =>
                    {
                        sink = closedSink;
                        return true;
                    }
                );
                Assert.That(LiveAudioSinks.TryCreate(48_000, 2, 0.1d, out ILiveAudioSink rejectedClosed), Is.False);
                Assert.That(rejectedClosed == null, Is.True);
                Assert.That(closedSink.Disposed, Is.True);

                DisposableStubSink mismatchedSink = new(44_100, 2, isOpen: true);
                LiveAudioSinks.Register(
                    (int sampleRate, int channels, double leadSeconds, out ILiveAudioSink sink) =>
                    {
                        sink = mismatchedSink;
                        return true;
                    }
                );
                Assert.That(LiveAudioSinks.TryCreate(48_000, 2, 0.1d, out ILiveAudioSink rejectedRate), Is.False);
                Assert.That(rejectedRate == null, Is.True);
                Assert.That(mismatchedSink.Disposed, Is.True);
            }
            finally
            {
                LiveAudioSinks.Register(null);
            }

            Assert.That(LiveAudioSinks.HasFactory, Is.False);
        }

        [Test]
        public void ResetQueueRewindsCursorWithoutClearingCumulativeCounters()
        {
            LiveAudioPump pump = new();
            Assert.That(pump.TryPrepare(48_000, 1, chunkFrames: 512, targetLeadSeconds: 0.100d), Is.True);
            StubSink sink = new(48_000, 1);
            RampProducer producer = new(gain: 0.25f);

            int pushed = pump.Pump(producer, sink, () => 0.75d);
            Assert.That(0 < pushed, Is.True);
            Assert.That(pump.TryNotifyParameterChanged(producer, sink, () => 0.5d), Is.True);
            long chunksBefore = pump.ChunksPushed;
            int flushesBefore = pump.FlushCount;
            double peakBefore = pump.PeakPumpMilliseconds;

            sink.Stop();
            pump.ResetQueue();

            Assert.That(pump.FrameCursor, Is.EqualTo(0L));
            Assert.That(pump.LastBufferedSeconds, Is.EqualTo(0d));
            Assert.That(pump.ChunksPushed, Is.EqualTo(chunksBefore));
            Assert.That(pump.FlushCount, Is.EqualTo(flushesBefore));
            Assert.That(pump.PeakPumpMilliseconds, Is.EqualTo(peakBefore));

            int refilled = pump.Pump(producer, sink, () => 0.25d);
            Assert.That(0 < refilled, Is.True);
            Assert.That(pump.ChunksPushed, Is.EqualTo(chunksBefore + refilled));
        }

        private sealed class DisposableStubSink : ILiveAudioSink, IDisposable
        {
            public bool IsOpen { get; }
            public int SampleRate { get; }
            public int Channels { get; }
            public double BufferedSeconds => 0d;
            public int UnderrunCount => 0;
            public bool Disposed { get; private set; }

            public DisposableStubSink(int sampleRate, int channels, bool isOpen = true)
            {
                SampleRate = sampleRate;
                Channels = channels;
                IsOpen = isOpen;
            }

            public bool TryPush(float[] interleavedBuffer, int frameCount, out double bufferedSeconds)
            {
                bufferedSeconds = 0d;
                return false;
            }

            public bool TrySetVolume(float volume)
            {
                return false;
            }

            public bool TrySetPan(float pan)
            {
                return false;
            }

            public bool TryFlushAfter(double keepSeconds, out long keptEndFrame)
            {
                keptEndFrame = 0L;
                return false;
            }

            public void Stop() { }

            public void Dispose()
            {
                Disposed = true;
            }
        }

        private sealed class RampProducer : ILiveAudioProducer
        {
            public float Gain { get; set; }

            public List<long> RenderStarts { get; } = new();
            public Action DuringRender { get; set; }

            public RampProducer(float gain)
            {
                Gain = gain;
            }

            public void Render(float[] interleavedBuffer, int frameCount, int channels, long startFrame)
            {
                RenderStarts.Add(startFrame);
                DuringRender?.Invoke();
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
            private readonly bool _allowFlush;
            private readonly int _failAfterPushes;
            private double _bufferedSeconds;
            private long _queuedFrames;
            private int _pushCount;
            private bool _expectPostFlush;

            public StubSink(int sampleRate, int channels, bool isOpen = true, bool advanceBufferOnPush = true, bool allowFlush = true, int failAfterPushes = -1)
            {
                SampleRate = sampleRate;
                Channels = channels;
                IsOpen = isOpen;
                _advanceBufferOnPush = advanceBufferOnPush;
                _allowFlush = allowFlush;
                _failAfterPushes = failAfterPushes;
            }

            public bool TryPush(float[] interleavedBuffer, int frameCount, out double bufferedSeconds)
            {
                if (!IsOpen || interleavedBuffer == null || frameCount <= 0 || (0 <= _failAfterPushes && _failAfterPushes <= _pushCount))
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

                ++_pushCount;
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
                if (!IsOpen || !_allowFlush)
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

            public void Hold(double seconds)
            {
                _bufferedSeconds = seconds;
            }
        }
    }
}
