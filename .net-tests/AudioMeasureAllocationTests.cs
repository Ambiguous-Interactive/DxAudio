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
        public void MeasureLevelAndAttackAllocateNothingOnMonoStereoAndWideBuffers()
        {
            float[] mono = new float[4096];
            float[] stereo = new float[8192];
            const int wideChannels = 20;
            float[] wide = new float[256 * wideChannels];
            double step = 2d * Math.PI * 440d / 48_000d;
            for (int frame = 0; frame < 4096; ++frame)
            {
                float sample = (float)Math.Sin(step * frame);
                mono[frame] = sample;
                stereo[frame * 2] = sample;
                stereo[(frame * 2) + 1] = sample * 0.5f;
                if (frame < 256)
                {
                    wide[(frame * wideChannels) + 19] = sample;
                }
            }

            // Warm up JIT before sampling heap growth.
            for (int warmup = 0; warmup < 32; ++warmup)
            {
                AudioMeasure.MeasureLevel(mono, channels: 1);
                AudioMeasure.TryMeasureAttackSeconds(mono, 48_000, out _, channels: 1);
                AudioMeasure.MeasureLevel(stereo, channels: 2);
                AudioMeasure.TryMeasureAttackSeconds(stereo, 48_000, out _, channels: 2);
                AudioMeasure.MeasureLevel(wide, channels: wideChannels);
                AudioMeasure.TryMeasureAttackSeconds(wide, 48_000, out _, channels: wideChannels);
            }

            GC.Collect(2, GCCollectionMode.Forced, blocking: true);
            GC.WaitForPendingFinalizers();
            GC.Collect(2, GCCollectionMode.Forced, blocking: true);

            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int iteration = 0; iteration < 2_000; ++iteration)
            {
                AudioLevelSummary monoLevel = AudioMeasure.MeasureLevel(mono, channels: 1);
                bool hasMonoAttack = AudioMeasure.TryMeasureAttackSeconds(mono, 48_000, out float monoAttack, channels: 1);
                AudioLevelSummary stereoLevel = AudioMeasure.MeasureLevel(stereo, channels: 2);
                bool hasStereoAttack = AudioMeasure.TryMeasureAttackSeconds(stereo, 48_000, out float stereoAttack, channels: 2);
                AudioLevelSummary wideLevel = AudioMeasure.MeasureLevel(wide, channels: wideChannels);
                bool hasWideAttack = AudioMeasure.TryMeasureAttackSeconds(wide, 48_000, out float wideAttack, channels: wideChannels);
                if (
                    monoLevel.FrameCount < 0
                    || !hasMonoAttack
                    || monoAttack < 0f
                    || stereoLevel.FrameCount < 0
                    || !hasStereoAttack
                    || stereoAttack < 0f
                    || wideLevel.FrameCount < 0
                    || !hasWideAttack
                    || wideAttack < 0f
                )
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
