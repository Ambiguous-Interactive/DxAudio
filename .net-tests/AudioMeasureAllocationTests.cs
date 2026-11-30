namespace WallstopStudios.DxAudio.Tests
{
    using System;
    using NUnit.Framework;

    /// <summary>
    /// Verifies that the single-pass level and attack measurements allocate zero bytes on the managed heap
    /// for mono and stereo buffers.
    /// </summary>
    public sealed class AudioMeasureAllocationTests
    {
        [Test]
        public void MeasureLevelAndAttackAllocateNothingOnMonoAndStereoBuffers()
        {
            float[] stereo = new float[8192];
            double step = 2d * Math.PI * 440d / 48_000d;
            for (int frame = 0; frame < 4096; ++frame)
            {
                float sample = (float)Math.Sin(step * frame);
                stereo[frame * 2] = sample;
                stereo[(frame * 2) + 1] = sample * 0.5f;
            }

            // Warm up JIT before sampling heap growth.
            for (int warmup = 0; warmup < 32; ++warmup)
            {
                AudioMeasure.MeasureLevel(stereo, channels: 2);
                AudioMeasure.TryMeasureAttackSeconds(stereo, 48_000, out _, channels: 2);
            }

            GC.Collect(2, GCCollectionMode.Forced, blocking: true);
            GC.WaitForPendingFinalizers();
            GC.Collect(2, GCCollectionMode.Forced, blocking: true);

            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int iteration = 0; iteration < 2_000; ++iteration)
            {
                AudioLevelSummary level = AudioMeasure.MeasureLevel(stereo, channels: 2);
                bool hasAttack = AudioMeasure.TryMeasureAttackSeconds(stereo, 48_000, out float attack, channels: 2);
                if (level.FrameCount < 0 || !hasAttack || attack < 0f)
                {
                    Assert.Fail("Unexpected measurement failure during allocation probe.");
                }
            }

            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

            long controlBefore = GC.GetAllocatedBytesForCurrentThread();
            GC.KeepAlive(new byte[32]);
            long control = GC.GetAllocatedBytesForCurrentThread() - controlBefore;

            Assert.That(control, Is.GreaterThanOrEqualTo(32L), "the allocation probe must detect a planted array");
            Assert.That(allocated, Is.Zero, $"level and attack measurement allocated {allocated} bytes");
        }
    }
}
