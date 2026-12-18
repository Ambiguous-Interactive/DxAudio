namespace WallstopStudios.DxAudio.Tests.Editor
{
    using NUnit.Framework;

    public sealed class AudioPitchMathTests
    {
        private const float Tolerance = 0.000001f;

        [TestCase(0f, 1f)]
        [TestCase(12f, 2f)]
        [TestCase(-12f, 0.5f)]
        [TestCase(7f, 1.4983071f)]
        [TestCase(19f, 2.9966142f)]
        [TestCase(-36f, AudioPitchMath.MinimumPitchScale)]
        [TestCase(24f, AudioPitchMath.MaximumPitchScale)]
        [TestCase(-48f, AudioPitchMath.MinimumPitchScale)]
        [TestCase(float.NaN, 1f)]
        [TestCase(float.PositiveInfinity, AudioPitchMath.MaximumPitchScale)]
        [TestCase(float.NegativeInfinity, AudioPitchMath.MinimumPitchScale)]
        [TestCase(float.MaxValue, AudioPitchMath.MaximumPitchScale)]
        [TestCase(float.MinValue, AudioPitchMath.MinimumPitchScale)]
        public void SemitonesBecomeABoundedPitchScale(float semitones, float expected)
        {
            Assert.That(AudioPitchMath.SemitonesToPitchScale(semitones), Is.EqualTo(expected).Within(Tolerance));
        }

        [TestCase(0f, 1f)]
        [TestCase(1_200f, 2f)]
        [TestCase(-1_200f, 0.5f)]
        [TestCase(100f, 1.0594631f)]
        [TestCase(-3_600f, AudioPitchMath.MinimumPitchScale)]
        [TestCase(2_400f, AudioPitchMath.MaximumPitchScale)]
        [TestCase(float.NaN, 1f)]
        [TestCase(float.PositiveInfinity, AudioPitchMath.MaximumPitchScale)]
        [TestCase(float.NegativeInfinity, AudioPitchMath.MinimumPitchScale)]
        [TestCase(float.MaxValue, AudioPitchMath.MaximumPitchScale)]
        [TestCase(float.MinValue, AudioPitchMath.MinimumPitchScale)]
        public void CentsBecomeABoundedPitchScale(float cents, float expected)
        {
            Assert.That(AudioPitchMath.CentsToPitchScale(cents), Is.EqualTo(expected).Within(Tolerance));
        }

        [TestCase(1f, 1f)]
        [TestCase(0.5f, 0.5f)]
        [TestCase(2.5f, 2.5f)]
        [TestCase(AudioPitchMath.MinimumPitchScale, AudioPitchMath.MinimumPitchScale)]
        [TestCase(AudioPitchMath.MaximumPitchScale, AudioPitchMath.MaximumPitchScale)]
        [TestCase(0f, AudioPitchMath.MinimumPitchScale)]
        [TestCase(-1f, AudioPitchMath.MinimumPitchScale)]
        [TestCase(float.Epsilon, AudioPitchMath.MinimumPitchScale)]
        [TestCase(4f, AudioPitchMath.MaximumPitchScale)]
        [TestCase(float.NaN, 1f)]
        [TestCase(float.PositiveInfinity, AudioPitchMath.MaximumPitchScale)]
        [TestCase(float.NegativeInfinity, AudioPitchMath.MinimumPitchScale)]
        [TestCase(float.MaxValue, AudioPitchMath.MaximumPitchScale)]
        [TestCase(float.MinValue, AudioPitchMath.MinimumPitchScale)]
        public void AScaleStaysInTheRangeEveryPlayerPlaysForward(float scale, float expected)
        {
            Assert.That(AudioPitchMath.ClampPitchScale(scale), Is.EqualTo(expected).Within(Tolerance));
        }

        [Test]
        public void SemitonesAndCentsGiveTheSameScale()
        {
            for (int semitones = -40; semitones <= 22; ++semitones)
            {
                float fromSemitones = AudioPitchMath.SemitonesToPitchScale(semitones);
                float fromCents = AudioPitchMath.CentsToPitchScale(semitones * 100f);
                Assert.That(fromCents, Is.EqualTo(fromSemitones).Within(Tolerance), $"{semitones} semitones");
            }
        }
    }
}
