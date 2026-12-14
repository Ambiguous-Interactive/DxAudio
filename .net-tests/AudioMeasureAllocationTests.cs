namespace WallstopStudios.DxAudio.Tests
{
    using System;
    using NUnit.Framework;
    using AllocationCounter = WallstopStudios.DxAudio.Tests.Editor.AllocationCounter;

    /// <summary>
    /// Checks allocation budgets for level, attack and integrated loudness measurements.
    /// </summary>
    public sealed class AudioMeasureAllocationTests
    {
        [Test]
        public void SixHoursOfIntegratedLoudnessStayBelowSixtyFourKiBPerUpdate()
        {
            const int Hops = 6 * 60 * 60 * 10;
            const double Step = 1d / 524_288;
            const double Expected = (Hops + (Hops - 1) * 0.5d) * Step;
            LoudnessGate gate = null;
            double? mean = null;
            int next = 0;
            Action create = () => gate = new LoudnessGate(1e-7d);
            Action append = () =>
            {
                // Every 100 ms hop has a distinct, exactly representable energy above both gates.
                gate.Add((Hops + next++) * Step);
                mean = gate.Mean();
            };

            create();
            append();
            next = 0;
            long largest = AllocationCounter.Count(create, 1);
            for (int hop = 0; hop < Hops; ++hop)
            {
                largest = Math.Max(largest, AllocationCounter.Count(append, 1));
            }

            Assert.That(mean, Is.EqualTo(Expected));
            Assert.That(largest, Is.LessThan(64L * 1_024));
            gate.Clear();
            next = 0;
            AllocationCounter.AssertNoAllocations(append, Hops, "Reuse six hours of integrated loudness");
            Assert.That(mean, Is.EqualTo(Expected));
        }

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
