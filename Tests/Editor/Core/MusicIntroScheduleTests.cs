namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System;
    using NUnit.Framework;

    public sealed class MusicIntroScheduleTests
    {
        [TestCase(48_000, 48_000, 0, 1f, 1d, TestName = "One second at unity pitch")]
        [TestCase(48_000, 48_000, 12_000, 1f, 0.75d, TestName = "Quarter-way through at unity pitch")]
        [TestCase(48_000, 48_000, 0, 2f, 0.5d, TestName = "Double pitch halves DSP duration")]
        [TestCase(48_000, 48_000, 0, 0.5f, 2d, TestName = "Half pitch doubles DSP duration")]
        [TestCase(48_000, 48_000, 24_000, 2f, 0.25d, TestName = "Halfway through at double pitch")]
        [TestCase(44_100, 44_100, -500, 1f, 1d, TestName = "Negative current sample clamps to zero")]
        [TestCase(44_100, 44_100, 44_100, 1f, 0d, TestName = "At end returns zero")]
        [TestCase(44_100, 44_100, 50_000, 1f, 0d, TestName = "Past end returns zero")]
        [TestCase(0, 44_100, 0, 1f, 0d, TestName = "Zero samples returns zero")]
        [TestCase(44_100, 0, 0, 1f, 0d, TestName = "Zero sample rate returns zero")]
        [TestCase(48_000, 48_000, 0, float.NaN, 1d, TestName = "NaN pitch falls back to unity")]
        [TestCase(48_000, 48_000, 0, float.PositiveInfinity, 1d, TestName = "Positive infinity pitch falls back to unity")]
        [TestCase(48_000, 48_000, 0, 100f, 1d / 3d, TestName = "Above maximum pitch clamps to maximum scale")]
        [TestCase(48_000, 48_000, 0, 0.001f, 8d, TestName = "Below minimum pitch clamps to minimum scale")]
        public void RemainingDspSecondsComputesExactDurationAcrossSamplesAndPitch(int totalSamples, int sampleRate, int currentSample, float pitch, double expected)
        {
            double actual = MusicIntroSchedule.RemainingDspSeconds(totalSamples, sampleRate, currentSample, pitch);
            Assert.That(actual, Is.EqualTo(expected).Within(1e-9d));
        }

        [Test]
        public void RemainingDspSecondsPreservesDoublePrecisionForFractionalClipLengths()
        {
            const int Samples = 132_301;
            const int Rate = 44_100;
            const int Offset = 17;
            double expected = (Samples - Offset) / (double)Rate;
            double actual = MusicIntroSchedule.RemainingDspSeconds(Samples, Rate, Offset, 1f);
            Assert.That(actual, Is.EqualTo(expected).Within(1e-12d));
        }

        [TestCase(48_000, 48_000, 0d, 0, TestName = "Zero start returns zero")]
        [TestCase(48_000, 48_000, -1d, 0, TestName = "Negative start returns zero")]
        [TestCase(48_000, 48_000, double.NaN, 0, TestName = "NaN start returns zero")]
        [TestCase(48_000, 48_000, double.PositiveInfinity, 0, TestName = "Infinity start returns zero")]
        [TestCase(48_000, 48_000, 0.5d, 24_000, TestName = "Midpoint returns exact sample")]
        [TestCase(48_000, 48_000, 5d, 47_520, TestName = "Past end clamps by minimum audible window")]
        [TestCase(200, 48_000, 0.5d, 0, TestName = "Very short clip clamps to zero")]
        [TestCase(0, 48_000, 0.5d, 0, TestName = "Empty clip returns zero")]
        [TestCase(48_000, 0, 0.5d, 0, TestName = "Zero sample rate returns zero")]
        public void ClampStartSamplesMatchesMinimumAudibleWindow(int totalSamples, int sampleRate, double startSeconds, int expected)
        {
            Assert.That(MusicIntroSchedule.ClampStartSamples(totalSamples, sampleRate, startSeconds), Is.EqualTo(expected));
        }

        [Test]
        public void PlanStartSchedulesIntroAndMainWithExactHandOff()
        {
            const double DspNow = 123.45d;
            const double LeadIn = 0.05d;
            MusicIntroSchedule.Plan plan = MusicIntroSchedule.PlanStart(
                introSamples: 96_000,
                introSampleRate: 48_000,
                mainSamples: 192_000,
                mainSampleRate: 48_000,
                startTimeSeconds: 0f,
                pitch: 1f,
                dspNow: DspNow,
                leadInSeconds: LeadIn
            );

            Assert.That(plan.playsIntro, Is.True);
            Assert.That(plan.introStartSamples, Is.Zero);
            Assert.That(plan.mainStartSamples, Is.Zero);
            Assert.That(plan.introStartDspTime, Is.EqualTo(DspNow + LeadIn).Within(1e-12d));
            Assert.That(plan.mainStartDspTime, Is.EqualTo(DspNow + LeadIn + 2d).Within(1e-12d));
        }

        [Test]
        public void PlanStartSplitsOffsetsAcrossIntroBoundaryAndIntoMainClip()
        {
            // 1.5 s intro at 44.1 kHz (66,150 samples) + 4.0 s main at 48 kHz (192,000 samples).
            const int IntroSamples = 66_150;
            const int IntroRate = 44_100;
            const int MainSamples = 192_000;
            const int MainRate = 48_000;

            // Inside intro: 0.5 s in -> 1.0 s remaining at pitch 1.0.
            MusicIntroSchedule.Plan midIntro = MusicIntroSchedule.PlanStart(IntroSamples, IntroRate, MainSamples, MainRate, 0.5f, 1f, 10d, 0.05d);
            Assert.That(midIntro.playsIntro, Is.True);
            Assert.That(midIntro.introStartSamples, Is.EqualTo(22_050));
            Assert.That(midIntro.mainStartDspTime - midIntro.introStartDspTime, Is.EqualTo(1d).Within(1e-12d));

            // Exact intro boundary (1.5 s): skips intro and starts at sample 0 of main.
            MusicIntroSchedule.Plan atBoundary = MusicIntroSchedule.PlanStart(IntroSamples, IntroRate, MainSamples, MainRate, 1.5f, 1f, 10d, 0.05d);
            Assert.That(atBoundary.playsIntro, Is.False);
            Assert.That(atBoundary.mainStartSamples, Is.Zero);
            Assert.That(atBoundary.introStartDspTime, Is.Zero);
            Assert.That(atBoundary.mainStartDspTime, Is.Zero);

            // Past intro (2.75 s total -> 1.25 s into main = 60,000 samples at 48 kHz).
            MusicIntroSchedule.Plan inMain = MusicIntroSchedule.PlanStart(IntroSamples, IntroRate, MainSamples, MainRate, 2.75f, 1f, 10d, 0.05d);
            Assert.That(inMain.playsIntro, Is.False);
            Assert.That(inMain.mainStartSamples, Is.EqualTo(60_000));

            // Past total length (100 s): skips intro and clamps short of main's end.
            MusicIntroSchedule.Plan pastTotal = MusicIntroSchedule.PlanStart(IntroSamples, IntroRate, MainSamples, MainRate, 100f, 1f, 10d, 0.05d);
            Assert.That(pastTotal.playsIntro, Is.False);
            Assert.That(pastTotal.mainStartSamples, Is.EqualTo(MainSamples - 480));
        }

        [Test]
        public void PlanStartHandlesMissingIntroNonFiniteInputsAndPitchScaling()
        {
            // No intro clip.
            MusicIntroSchedule.Plan noIntro = MusicIntroSchedule.PlanStart(0, 0, 48_000, 48_000, 0.25f, 1f, 5d, 0.05d);
            Assert.That(noIntro.playsIntro, Is.False);
            Assert.That(noIntro.mainStartSamples, Is.EqualTo(12_000));

            // Non-finite dspNow, leadIn, and startTime sanitize to zero; double pitch halves duration.
            MusicIntroSchedule.Plan sanitized = MusicIntroSchedule.PlanStart(48_000, 48_000, 48_000, 48_000, float.NaN, 2f, double.NaN, -1d);
            Assert.That(sanitized.playsIntro, Is.True);
            Assert.That(sanitized.introStartSamples, Is.Zero);
            Assert.That(sanitized.introStartDspTime, Is.Zero);
            Assert.That(sanitized.mainStartDspTime, Is.EqualTo(0.5d).Within(1e-12d));

            // Start time that rounds to the very last sample of intro skips straight to main sample 0.
            MusicIntroSchedule.Plan roundedEnd = MusicIntroSchedule.PlanStart(1_000, 1_000, 8_000, 8_000, 0.9999f, 1f, 5d, 0.05d);
            Assert.That(roundedEnd.playsIntro, Is.False);
            Assert.That(roundedEnd.mainStartSamples, Is.Zero);
        }

        [Test]
        public void TryPlanResumeRecomputesFreshHandOffFromSavedSampleOrSignalsCompletion()
        {
            Assert.That(MusicIntroSchedule.TryPlanResume(48_000, 48_000, 12_000, 1f, 50d, 0.05d, out double introStart, out double mainStart), Is.True);
            Assert.That(introStart, Is.EqualTo(50.05d).Within(1e-12d));
            Assert.That(mainStart, Is.EqualTo(50.80d).Within(1e-12d));

            // Negative saved sample clamps to 0.
            Assert.That(MusicIntroSchedule.TryPlanResume(48_000, 48_000, -100, 0.5f, 10d, 0.05d, out introStart, out mainStart), Is.True);
            Assert.That(mainStart - introStart, Is.EqualTo(2d).Within(1e-12d));

            // At or past end returns false so caller transitions straight to main clip.
            Assert.That(MusicIntroSchedule.TryPlanResume(48_000, 48_000, 48_000, 1f, 50d, 0.05d, out introStart, out mainStart), Is.False);
            Assert.That(introStart, Is.Zero);
            Assert.That(mainStart, Is.Zero);

            Assert.That(MusicIntroSchedule.TryPlanResume(0, 48_000, 0, 1f, 50d, 0.05d, out introStart, out mainStart), Is.False);
        }

        [Test]
        public void TryRescheduleMainStartHandlesLeadInWindowAndLivePlayback()
        {
            // Still in lead-in (dspNow < introStartDspTime): preserves introStartDspTime and scales full remaining intro.
            Assert.That(
                MusicIntroSchedule.TryRescheduleMainStart(
                    introSamples: 48_000,
                    introSampleRate: 48_000,
                    introOriginSample: 12_000,
                    currentIntroSample: 12_000,
                    introStartDspTime: 10.05d,
                    newPitch: 2f,
                    dspNow: 10.01d,
                    out double mainStart
                ),
                Is.True
            );
            Assert.That(mainStart, Is.EqualTo(10.05d + 0.375d).Within(1e-12d));

            // During playback (introStartDspTime <= dspNow): projects from dspNow using currentIntroSample.
            Assert.That(
                MusicIntroSchedule.TryRescheduleMainStart(
                    introSamples: 48_000,
                    introSampleRate: 48_000,
                    introOriginSample: 0,
                    currentIntroSample: 24_000,
                    introStartDspTime: 10.05d,
                    newPitch: 0.5f,
                    dspNow: 10.55d,
                    out mainStart
                ),
                Is.True
            );
            Assert.That(mainStart, Is.EqualTo(11.55d).Within(1e-12d));

            // Already at end returns false.
            Assert.That(MusicIntroSchedule.TryRescheduleMainStart(48_000, 48_000, 0, 48_000, 10.05d, 1.5f, 11.05d, out mainStart), Is.False);
            Assert.That(mainStart, Is.Zero);
        }

        [Test]
        public void PlanEqualityAndHashCodeCompareAllFields()
        {
            MusicIntroSchedule.Plan baseline = new(playsIntro: true, introStartSamples: 100, mainStartSamples: 0, introStartDspTime: 10.05d, mainStartDspTime: 12.05d);
            MusicIntroSchedule.Plan same = new(playsIntro: true, introStartSamples: 100, mainStartSamples: 0, introStartDspTime: 10.05d, mainStartDspTime: 12.05d);

            Assert.That(baseline.Equals(same), Is.True);
            Assert.That(baseline.Equals((object)same), Is.True);
            Assert.That(baseline.GetHashCode(), Is.EqualTo(same.GetHashCode()));
            Assert.That(baseline.Equals(null), Is.False);

            MusicIntroSchedule.Plan[] variants =
            {
                new(playsIntro: false, introStartSamples: 100, mainStartSamples: 0, introStartDspTime: 10.05d, mainStartDspTime: 12.05d),
                new(playsIntro: true, introStartSamples: 101, mainStartSamples: 0, introStartDspTime: 10.05d, mainStartDspTime: 12.05d),
                new(playsIntro: true, introStartSamples: 100, mainStartSamples: 1, introStartDspTime: 10.05d, mainStartDspTime: 12.05d),
                new(playsIntro: true, introStartSamples: 100, mainStartSamples: 0, introStartDspTime: 10.10d, mainStartDspTime: 12.05d),
                new(playsIntro: true, introStartSamples: 100, mainStartSamples: 0, introStartDspTime: 10.05d, mainStartDspTime: 12.10d),
            };
            foreach (MusicIntroSchedule.Plan variant in variants)
            {
                Assert.That(baseline.Equals(variant), Is.False);
                Assert.That(baseline.GetHashCode(), Is.Not.EqualTo(variant.GetHashCode()));
            }
        }

        [Test]
        public void SchedulingAndReschedulingAllocateNothing()
        {
            int count = 0;

            void Exercise()
            {
                MusicIntroSchedule.Plan plan = MusicIntroSchedule.PlanStart(48_000, 48_000, 96_000, 48_000, 0.1f, 1.25f, 100d, 0.05d);
                bool resumed = MusicIntroSchedule.TryPlanResume(48_000, 48_000, 12_000, 1.25f, 105d, 0.05d, out double rIntro, out double rMain);
                bool rescheduled = MusicIntroSchedule.TryRescheduleMainStart(48_000, 48_000, 0, 24_000, 105.05d, 0.75f, 105.55d, out double nextMain);
                if (plan.playsIntro && resumed && rescheduled && rIntro < rMain && 105.55d < nextMain)
                {
                    ++count;
                }
            }

            Action work = Exercise;
            for (int warmup = 0; warmup < 256; ++warmup)
            {
                work();
            }

            count = 0;
            AllocationCounter.AssertNoAllocations(work, 10_000, "MusicIntroSchedule plan, resume, and reschedule");
            Assert.That(count, Is.EqualTo(10_000));
        }
    }
}
