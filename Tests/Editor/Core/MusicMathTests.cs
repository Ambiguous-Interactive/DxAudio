namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System;
    using System.Collections.Generic;
    using NUnit.Framework;

    public sealed class MusicMathTests
    {
        private const float Tolerance = 0.0001f;

        public static IEnumerable<MusicEase> Eases()
        {
            MusicEase[] values = (MusicEase[])Enum.GetValues(typeof(MusicEase));
            foreach (MusicEase value in values)
            {
                // The unset sentinel is not a fade curve; its own case asserts it renders as linear.
                if (value != default)
                {
                    yield return value;
                }
            }
        }

        [Test]
        public void AnUnsetEaseRendersAsLinear()
        {
            Assert.That(MusicEasing.Evaluate(default, 0.25f), Is.EqualTo(0.25f).Within(Tolerance));
            Assert.That(MusicEasing.Evaluate(default, 0.75f), Is.EqualTo(0.75f).Within(Tolerance));
        }

        [TestCaseSource(nameof(Eases))]
        public void EveryEaseRunsFromZeroToOneWithoutGoingBack(MusicEase ease)
        {
            Assert.That(MusicEasing.Evaluate(ease, 0f), Is.EqualTo(0f).Within(Tolerance));
            Assert.That(MusicEasing.Evaluate(ease, 1f), Is.EqualTo(1f).Within(Tolerance));
            Assert.That(MusicEasing.Evaluate(ease, -3f), Is.EqualTo(0f).Within(Tolerance), "clamped below");
            Assert.That(MusicEasing.Evaluate(ease, 4f), Is.EqualTo(1f).Within(Tolerance), "clamped above");
            float previous = 0f;
            for (int step = 1; step <= 100; ++step)
            {
                float value = MusicEasing.Evaluate(ease, step / 100f);
                Assert.That(value, Is.GreaterThanOrEqualTo(previous - Tolerance), $"{ease} went back at step {step}");
                previous = value;
            }
        }

        [Test]
        public void ARampAdvancesRetargetsAndFinishes()
        {
            MusicRamp ramp = new(0f, 1f, 2f, MusicEase.Linear);
            Assert.That(ramp.Advance(1f), Is.EqualTo(0.5f).Within(Tolerance));
            Assert.That(ramp.IsFinished, Is.False);

            MusicRamp back = ramp.Retarget(0f, 1f, MusicEase.Linear);
            Assert.That(back.Value, Is.EqualTo(0.5f).Within(Tolerance), "a retarget starts where the ramp is");
            Assert.That(back.Advance(5f), Is.EqualTo(0f).Within(Tolerance));
            Assert.That(back.IsFinished, Is.True);

            MusicRamp instant = new(0.2f, 0.8f, 0f, MusicEase.InOutSine);
            Assert.That(instant.Value, Is.EqualTo(0.8f).Within(Tolerance), "a zero-second ramp is already there");
            Assert.That(MusicRamp.At(0.3f).Advance(1f), Is.EqualTo(0.3f).Within(Tolerance));
            Assert.That(new MusicRamp(0f, 1f, 1f, MusicEase.Linear).Advance(-1f), Is.Zero, "time never runs backwards");
        }

        [TestCase(float.NaN)]
        [TestCase(float.PositiveInfinity)]
        [TestCase(float.NegativeInfinity)]
        [TestCase(-1f)]
        public void AnInvalidRampDurationLandsOnItsTarget(float seconds)
        {
            MusicRamp ramp = new(0f, 1f, seconds, MusicEase.Linear);
            Assert.That(ramp.seconds, Is.Zero);
            Assert.That(ramp.IsFinished, Is.True);
            Assert.That(ramp.Progress, Is.EqualTo(1f));
            Assert.That(ramp.Value, Is.EqualTo(1f));
            Assert.That(ramp.Advance(10f), Is.EqualTo(1f));

            MusicRamp fadeOut = ramp.Retarget(0f, seconds, MusicEase.InOutSine);
            Assert.That(fadeOut.IsFinished, Is.True);
            Assert.That(fadeOut.Value, Is.Zero.Within(Tolerance));
        }

        [TestCase(float.NaN)]
        [TestCase(float.PositiveInfinity)]
        [TestCase(float.NegativeInfinity)]
        public void AnInvalidFadeDurationStopsTheVoiceOnce(float seconds)
        {
            MusicStopSchedule schedule = new();
            schedule.Arm(now: 5f, fadeSeconds: seconds);
            Assert.That(schedule.TryFinish(5f), Is.True);
            Assert.That(schedule.IsScheduled, Is.False);
            Assert.That(schedule.TryFinish(5f), Is.False);
        }

        [Test]
        public void AttenuationClampsComposesAndInterpolates()
        {
            MusicAttenuation wild = new(3f, 50_000f, 90_000f);
            Assert.That(wild.volumeScale, Is.EqualTo(1f));
            Assert.That(wild.lowPassCutoffHz, Is.EqualTo(MusicAttenuation.OpenLowPassCutoffHz));
            Assert.That(wild.highPassCutoffHz, Is.LessThanOrEqualTo(wild.lowPassCutoffHz), "crossed filters would cut everything");

            MusicAttenuation crossed = new(0.5f, 500f, 2_000f);
            Assert.That(crossed.highPassCutoffHz, Is.EqualTo(500f));

            MusicAttenuation a = new(0.5f, 1_000f, 100f);
            MusicAttenuation b = new(0.8f, 4_000f, 400f);
            Assert.That(MusicAttenuation.MostRestrictive(a, b), Is.EqualTo(new MusicAttenuation(0.5f, 1_000f, 400f)));

            Assert.That(MusicAttenuation.Lerp(a, b, 0f), Is.EqualTo(a));
            Assert.That(MusicAttenuation.Lerp(a, b, 1f), Is.EqualTo(b));
            MusicAttenuation middle = MusicAttenuation.Lerp(a, b, 0.5f);
            Assert.That(middle.lowPassCutoffHz, Is.EqualTo(2_000f).Within(1f), "cutoffs move in log frequency");
            Assert.That(middle.volumeScale, Is.EqualTo(0.65f).Within(Tolerance));
        }

        [TestCase(22_000f, 10f, 10f, TestName = "An ordered band is kept")]
        [TestCase(900f, 4_000f, 900f, TestName = "A crossing high-pass yields to the low-pass")]
        [TestCase(500f, 500f, 500f, TestName = "An equal band is kept")]
        [TestCase(1_000f, -50f, 10f, TestName = "A high-pass below range is lifted to open")]
        [TestCase(80_000f, 90_000f, 22_000f, TestName = "Two overshooting cutoffs are held at the ceiling")]
        public void TheHighPassStaysInsideTheBand(float lowPassCutoffHz, float highPassCutoffHz, float expected)
        {
            MusicAttenuation attenuation = new(1f, lowPassCutoffHz, highPassCutoffHz);

            Assert.That(attenuation.highPassCutoffHz, Is.EqualTo(expected));
        }

        // A NaN has no order, so a clamp passes it through, and the cast in Equals has no defined result for it (#299).
        [TestCase(float.NaN, 1_000f, 100f, 1f, 1_000f, 100f, TestName = "A NaN volume leaves the volume full")]
        [TestCase(0.5f, float.NaN, 100f, 0.5f, MusicAttenuation.OpenLowPassCutoffHz, 100f, TestName = "A NaN low-pass leaves the low-pass open")]
        [TestCase(0.5f, 1_000f, float.NaN, 0.5f, 1_000f, MusicAttenuation.OpenHighPassCutoffHz, TestName = "A NaN high-pass leaves the high-pass open")]
        [TestCase(float.NaN, float.NaN, float.NaN, 1f, MusicAttenuation.OpenLowPassCutoffHz, MusicAttenuation.OpenHighPassCutoffHz, TestName = "All NaN is unattenuated")]
        [TestCase(float.NegativeInfinity, 1_000f, 100f, 1f, 1_000f, 100f, TestName = "An infinite volume leaves the volume full")]
        [TestCase(0.5f, float.NegativeInfinity, 100f, 0.5f, MusicAttenuation.OpenLowPassCutoffHz, 100f, TestName = "An infinite low-pass leaves the low-pass open")]
        [TestCase(0.5f, 1_000f, float.PositiveInfinity, 0.5f, 1_000f, MusicAttenuation.OpenHighPassCutoffHz, TestName = "An infinite high-pass leaves the high-pass open")]
        public void ANonFiniteInputLeavesItsPartOpen(float volume, float lowPassHz, float highPassHz, float expectedVolume, float expectedLowPassHz, float expectedHighPassHz)
        {
            MusicAttenuation attenuation = new(volume, lowPassHz, highPassHz);
            MusicAttenuation expected = new(expectedVolume, expectedLowPassHz, expectedHighPassHz);

            Assert.That(attenuation.volumeScale, Is.EqualTo(expectedVolume));
            Assert.That(attenuation.lowPassCutoffHz, Is.EqualTo(expectedLowPassHz));
            Assert.That(attenuation.highPassCutoffHz, Is.EqualTo(expectedHighPassHz));
            Assert.That(attenuation, Is.EqualTo(expected));
            Assert.That(attenuation.GetHashCode(), Is.EqualTo(expected.GetHashCode()));
        }

        [Test]
        public void AttenuationEqualityIsQuantizedAndAgreesWithItsHash()
        {
            MusicAttenuation a = new(0.5f, 1_000f, 100f);
            MusicAttenuation nearlyA = new(0.50001f, 1_000.1f, 100.1f);
            MusicAttenuation notA = new(0.51f, 1_000f, 100f);

            Assert.That(nearlyA, Is.EqualTo(a));
            Assert.That(nearlyA.GetHashCode(), Is.EqualTo(a.GetHashCode()));
            Assert.That(notA, Is.Not.EqualTo(a));
            Assert.That(MusicAttenuation.Unattenuated.IsUnattenuated, Is.True);
        }

        [TestCase(true, true, false, ExpectedResult = MusicHandOffKind.KeepSounding)]
        [TestCase(true, true, true, ExpectedResult = MusicHandOffKind.KeepSounding)]
        [TestCase(false, true, true, ExpectedResult = MusicHandOffKind.ReclaimOutgoing)]
        [TestCase(true, false, true, ExpectedResult = MusicHandOffKind.ReclaimOutgoing)]
        [TestCase(false, true, false, ExpectedResult = MusicHandOffKind.Crossfade)]
        [TestCase(false, false, false, ExpectedResult = MusicHandOffKind.StartFromSilence)]
        [TestCase(true, false, false, ExpectedResult = MusicHandOffKind.StartFromSilence)]
        public object HandOffFollowsItsTable(bool same, bool audible, bool fadingOut)
        {
            return MusicHandOff.Decide(same, audible, fadingOut);
        }

        [Test]
        public void AStopScheduleFinishesOnceAtItsDeadline()
        {
            MusicStopSchedule schedule = new();
            Assert.That(schedule.TryFinish(100f), Is.False, "nothing is scheduled");
            schedule.Arm(now: 1f, fadeSeconds: 2f);
            Assert.That(schedule.TryFinish(2.9f), Is.False);
            Assert.That(schedule.TryFinish(3f), Is.True);
            Assert.That(schedule.TryFinish(4f), Is.False, "a passed deadline is spent");
            schedule.Arm(now: 0f, fadeSeconds: -5f);
            Assert.That(schedule.TryFinish(0f), Is.True, "a negative fade is an immediate stop");
        }

        [Test]
        public void ACancelledStopNeverFinishes()
        {
            MusicStopSchedule schedule = new();
            schedule.Arm(now: 0f, fadeSeconds: 1f);

            schedule.Cancel();

            Assert.That(schedule.IsScheduled, Is.False);
            Assert.That(schedule.TryFinish(5f), Is.False);
        }

        [TestCase(-21f, -6f, -21f, 0f, 1f, TestName = "A clip already on target keeps unity gain")]
        [TestCase(-15f, -6f, -21f, 0f, 0.5012f, TestName = "A loud clip comes down to target")]
        [TestCase(-30f, -12f, -21f, 0f, 1f, TestName = "A quiet clip is never boosted")]
        [TestCase(-15f, 4f, -21f, 0f, 0.4467f, TestName = "The peak ceiling wins when it is lower")]
        [TestCase(-21f, -6f, -21f, 6f, 0.5012f, TestName = "The bus gain is taken off")]
        public void LoudnessGainMeetsTheTarget(float lufs, float peak, float target, float busDb, float expected)
        {
            Assert.That(AudioLoudness.GainFor(lufs, peak, target, busDb), Is.EqualTo(expected).Within(0.001f));
        }

        [Test]
        public void LoudnessReportsPeakLimitingAndHeardLevels()
        {
            Assert.That(AudioLoudness.IsPeakLimited(-15f, 4f, -21f, 0f), Is.True);
            Assert.That(AudioLoudness.IsPeakLimited(-15f, -6f, -21f, 0f), Is.False);
            Assert.That(AudioLoudness.TryGetHeardLufs(-15f, 0.5012f, 0f, out float heard), Is.True);
            Assert.That(heard, Is.EqualTo(-21f).Within(0.01f));
            Assert.That(AudioLoudness.TryGetHeardLufs(-15f, 0f, 0f, out _), Is.False, "zero gain is heard as nothing");
        }

        [TestCase(1f, 0f)]
        [TestCase(0.5f, -6.0206f)]
        [TestCase(0f, AudioMath.SilentDecibels)]
        [TestCase(-1f, AudioMath.SilentDecibels)]
        [TestCase(0.00001f, AudioMath.SilentDecibels)]
        public void DecibelsRoundTrip(float linear, float decibels)
        {
            Assert.That(AudioMath.LinearToDecibels(linear), Is.EqualTo(decibels).Within(0.001f));
            float back = AudioMath.DecibelsToLinear(decibels);
            float expectedBack = decibels <= AudioMath.SilentDecibels ? 0f : linear;
            Assert.That(back, Is.EqualTo(expectedBack).Within(0.0001f));
        }

        [TestCase(5, 3, 2)]
        [TestCase(-1, 3, 2)]
        [TestCase(-3, 3, 0)]
        [TestCase(0, 3, 0)]
        public void PositiveModNeverGoesNegative(int value, int divisor, int expected)
        {
            Assert.That(AudioMath.PositiveMod(value, divisor), Is.EqualTo(expected));
        }

        [TestCase(double.NaN, -10, 10, 0, 0, TestName = "TruncateToInt maps NaN to fallback")]
        [TestCase(double.NegativeInfinity, -10, 10, 0, -10, TestName = "TruncateToInt clamps negative infinity to min")]
        [TestCase(double.PositiveInfinity, -10, 10, 0, 10, TestName = "TruncateToInt clamps positive infinity to max")]
        [TestCase(3e9d, int.MinValue, int.MaxValue, 0, int.MaxValue, TestName = "TruncateToInt saturates above int.MaxValue")]
        [TestCase(-3e9d, int.MinValue, int.MaxValue, 0, int.MinValue, TestName = "TruncateToInt saturates below int.MinValue")]
        [TestCase(2147483648d, int.MinValue, int.MaxValue, 0, int.MaxValue, TestName = "TruncateToInt saturates at 2^31")]
        [TestCase(-2147483648d, int.MinValue, int.MaxValue, 0, int.MinValue, TestName = "TruncateToInt keeps int.MinValue")]
        [TestCase(2.9d, 0, 10, 0, 2, TestName = "TruncateToInt truncates toward zero")]
        [TestCase(-2.9d, -10, 10, 0, -2, TestName = "TruncateToInt truncates negatives toward zero")]
        public void TruncateToIntBoundsNonFiniteAndOutOfRangeValues(double value, int minimum, int maximum, int fallback, int expected)
        {
            Assert.That(AudioMath.TruncateToInt(value, minimum, maximum, fallback), Is.EqualTo(expected));
        }

        [TestCase(double.NaN, 1, 10, 0, MidpointRounding.ToEven, 0, TestName = "RoundToInt maps NaN to fallback")]
        [TestCase(double.PositiveInfinity, 1, 10, 0, MidpointRounding.AwayFromZero, 10, TestName = "RoundToInt clamps +Inf to max")]
        [TestCase(double.NegativeInfinity, 1, 10, 0, MidpointRounding.AwayFromZero, 1, TestName = "RoundToInt clamps -Inf to min")]
        [TestCase(2.5d, 0, 10, 0, MidpointRounding.ToEven, 2, TestName = "RoundToInt honors ToEven")]
        [TestCase(2.5d, 0, 10, 0, MidpointRounding.AwayFromZero, 3, TestName = "RoundToInt honors AwayFromZero")]
        [TestCase(2147483647.6d, int.MinValue, int.MaxValue, 0, MidpointRounding.AwayFromZero, int.MaxValue, TestName = "RoundToInt saturates when rounding crosses int.MaxValue")]
        public void RoundToIntBoundsAndRoundsConsistently(double value, int minimum, int maximum, int fallback, MidpointRounding mode, int expected)
        {
            Assert.That(AudioMath.RoundToInt(value, minimum, maximum, fallback, mode), Is.EqualTo(expected));
        }

        [Test]
        public void FloorAndCeilingToIntHandleEdges()
        {
            Assert.That(AudioMath.TruncateToInt(double.NaN, 1, 10), Is.EqualTo(1));
            Assert.That(AudioMath.TruncateToInt(-5.9d, -5, 5), Is.EqualTo(-5));
            Assert.That(AudioMath.TruncateToInt(3d, 10, 1), Is.EqualTo(10));
            Assert.That(AudioMath.TruncateToInt(20d, 10, 1), Is.EqualTo(1));
            Assert.That(AudioMath.TruncateToInt64(double.NaN, 2L, 10L), Is.EqualTo(2L));
            Assert.That(AudioMath.FloorToInt(double.NaN, 1, 10), Is.EqualTo(1));
            Assert.That(AudioMath.FloorToInt(double.NaN, 1, 10, 5), Is.EqualTo(5));
            Assert.That(AudioMath.FloorToInt(-0.1d, -10, 10), Is.EqualTo(-1));
            Assert.That(AudioMath.FloorToInt(-2147483648.1d, int.MinValue, int.MaxValue), Is.EqualTo(int.MinValue));
            Assert.That(AudioMath.FloorToInt(3e9d, int.MinValue, int.MaxValue), Is.EqualTo(int.MaxValue));

            Assert.That(AudioMath.CeilingToInt(double.NaN, 1, 10), Is.EqualTo(1));
            Assert.That(AudioMath.CeilingToInt(double.NaN, 1, 10, 5), Is.EqualTo(5));
            Assert.That(AudioMath.CeilingToInt(0.1d, 0, 10), Is.EqualTo(1));
            Assert.That(AudioMath.CeilingToInt(2147483647.1d, int.MinValue, int.MaxValue), Is.EqualTo(int.MaxValue));
        }

        [TestCase(double.NaN, -10L, 10L, 0L, 0L, TestName = "TruncateToInt64 maps NaN to fallback")]
        [TestCase(double.NegativeInfinity, -10L, 10L, 0L, -10L, TestName = "TruncateToInt64 clamps -Inf to min")]
        [TestCase(double.PositiveInfinity, -10L, 10L, 0L, 10L, TestName = "TruncateToInt64 clamps +Inf to max")]
        [TestCase(9223372036854775808d, long.MinValue, long.MaxValue, 0L, long.MaxValue, TestName = "TruncateToInt64 saturates at 2^63")]
        [TestCase(-9223372036854775808d, long.MinValue, long.MaxValue, 0L, long.MinValue, TestName = "TruncateToInt64 keeps -2^63")]
        [TestCase(9223372036854774784d, long.MinValue, long.MaxValue, 0L, 9223372036854774784L, TestName = "TruncateToInt64 keeps largest double below 2^63")]
        [TestCase(1e25d, 0L, 500L, 0L, 500L, TestName = "TruncateToInt64 clamps huge positive value to custom max")]
        [TestCase(-1e25d, -500L, 500L, 0L, -500L, TestName = "TruncateToInt64 clamps huge negative value to custom min")]
        public void TruncateToInt64BoundsAtInt64DoubleEdges(double value, long minimum, long maximum, long fallback, long expected)
        {
            Assert.That(AudioMath.TruncateToInt64(value, minimum, maximum, fallback), Is.EqualTo(expected));
        }

        [Test]
        public void RoundToInt64BoundsAndRoundsAtInt64Edges()
        {
            Assert.That(AudioMath.RoundToInt64(double.NaN, 1L, 10L), Is.EqualTo(1L));
            Assert.That(AudioMath.RoundToInt64(double.NaN, 1L, 10L, 0L), Is.EqualTo(0L));
            Assert.That(AudioMath.RoundToInt64(2.5d, 0L, 10L, MidpointRounding.AwayFromZero), Is.EqualTo(3L));
            Assert.That(AudioMath.RoundToInt64(9223372036854775808d, 0L, long.MaxValue), Is.EqualTo(long.MaxValue));
            Assert.That(AudioMath.RoundToInt64(-9223372036854775808d, long.MinValue, long.MaxValue), Is.EqualTo(long.MinValue));
        }
    }
}
