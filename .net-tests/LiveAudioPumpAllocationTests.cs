namespace WallstopStudios.DxAudio.Tests
{
    using System;
    using NUnit.Framework;

    /// <summary>
    /// Verifies that warmed live-audio pump ticks, volume/pan updates, and flush-ahead parameter updates allocate
    /// zero bytes on the managed heap (PLAN W1, design contract 4).
    /// </summary>
    public sealed class LiveAudioPumpAllocationTests
    {
        [Test]
        public void WarmedPumpTicksAndParameterUpdatesAllocateNothing()
        {
            LiveAudioPump pump = new();
            Assert.That(pump.TryPrepare(44100, 1, chunkFrames: 512, targetLeadSeconds: 0.100d), Is.True);

            SilentProducer producer = new();
            MeteredSink sink = new(44100, 1);

            for (int warmup = 0; warmup < 64; ++warmup)
            {
                sink.AdvanceTime(0.016d);
                pump.Pump(producer, sink);
                pump.TrySetVolume(sink, 0.8f);
                pump.TrySetPan(sink, 0.1f);
                pump.TryNotifyParameterChanged(producer, sink);
            }

            GC.Collect(2, GCCollectionMode.Forced, blocking: true);
            GC.WaitForPendingFinalizers();
            GC.Collect(2, GCCollectionMode.Forced, blocking: true);

            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int tick = 0; tick < 5_000; ++tick)
            {
                sink.AdvanceTime(0.016d);
                pump.Pump(producer, sink);
                pump.TrySetVolume(sink, 0.75f);
                pump.TrySetPan(sink, -0.2f);
                if ((tick & 63) == 0)
                {
                    pump.TryNotifyParameterChanged(producer, sink);
                }
            }

            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

            long controlBefore = GC.GetAllocatedBytesForCurrentThread();
            GC.KeepAlive(new byte[32]);
            long control = GC.GetAllocatedBytesForCurrentThread() - controlBefore;

            Assert.That(control, Is.GreaterThanOrEqualTo(32L), "the allocation probe must detect a planted array");
            Assert.That(allocated, Is.Zero, $"warmed live-audio pump allocated {allocated} bytes");
        }

        private sealed class SilentProducer : ILiveAudioProducer
        {
            public void Render(float[] interleavedBuffer, int frameCount, int channels, long startFrame)
            {
                int count = frameCount * channels;
                for (int index = 0; index < count; ++index)
                {
                    interleavedBuffer[index] = 0f;
                }
            }
        }

        private sealed class MeteredSink : ILiveAudioSink
        {
            public bool IsOpen => true;

            public int SampleRate { get; }

            public int Channels { get; }

            public double BufferedSeconds => _bufferedSeconds;

            public int UnderrunCount => 0;

            private double _bufferedSeconds;
            private long _frames;

            public MeteredSink(int sampleRate, int channels)
            {
                SampleRate = sampleRate;
                Channels = channels;
            }

            public void AdvanceTime(double seconds)
            {
                _bufferedSeconds = Math.Max(0d, _bufferedSeconds - seconds);
            }

            public bool TryPush(float[] interleavedBuffer, int frameCount, out double bufferedSeconds)
            {
                _frames += frameCount;
                _bufferedSeconds += frameCount / (double)SampleRate;
                bufferedSeconds = _bufferedSeconds;
                return true;
            }

            public bool TrySetVolume(float volume)
            {
                return true;
            }

            public bool TrySetPan(float pan)
            {
                return true;
            }

            public bool TryFlushAfter(double keepSeconds, out long keptEndFrame)
            {
                _bufferedSeconds = Math.Min(_bufferedSeconds, keepSeconds);
                keptEndFrame = _frames;
                return true;
            }

            public void Stop()
            {
                _bufferedSeconds = 0d;
                _frames = 0L;
            }
        }
    }
}
