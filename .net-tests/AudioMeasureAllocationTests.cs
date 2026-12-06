namespace WallstopStudios.DxAudio.Tests
{
    using System;
    using NUnit.Framework;
    using AllocationCounter = WallstopStudios.DxAudio.Tests.Editor.AllocationCounter;

    /// <summary>
    /// Verifies that the single-pass level and attack measurements allocate nothing on the managed heap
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

            Action measure = () =>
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
            };
            for (int warmup = 0; warmup < 32; ++warmup)
            {
                measure();
            }

            AllocationCounter.AssertNoAllocations(measure, 2_000, "Level and attack measurement of mono, stereo and wide buffers");
        }
    }
}
