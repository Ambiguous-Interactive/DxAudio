namespace WallstopStudios.DxAudio.Tests.Editor
{
    using NUnit.Framework;

    public sealed class SfxVoiceHandleTests
    {
        private static long Issued(int generation, int lease)
        {
            return ((long)generation << 32) | (uint)lease;
        }

        [Test]
        public void OnlyTheSameVoiceLeaseAndGenerationIdentifyTheSamePlay()
        {
            SfxVoiceHandle issued = new(1, Issued(7, int.MinValue));
            SfxVoiceHandle copy = new(1, Issued(7, int.MinValue));
            SfxVoiceHandle reused = new(1, Issued(8, int.MinValue));
            Assert.That(issued.voice, Is.EqualTo(1));
            Assert.That(issued.lease, Is.EqualTo(int.MinValue));
            Assert.That(issued, Is.EqualTo(copy));
            Assert.That(issued.Equals((object)copy), Is.True);
            Assert.That(issued.GetHashCode(), Is.EqualTo(copy.GetHashCode()));
            Assert.That(issued, Is.Not.EqualTo(new SfxVoiceHandle(2, Issued(7, int.MinValue))));
            Assert.That(issued, Is.Not.EqualTo(new SfxVoiceHandle(1, Issued(7, int.MinValue + 1))));
            Assert.That(issued, Is.Not.EqualTo(reused));
            Assert.That(issued.GetHashCode(), Is.Not.EqualTo(reused.GetHashCode()));
            Assert.That(issued.Matches(Issued(7, int.MinValue)), Is.True);
            Assert.That(reused.Matches(Issued(7, int.MinValue)), Is.False);
            Assert.That(issued.Matches(Issued(7, 1)), Is.False);
            Assert.That(new SfxVoiceHandle(1, Issued(int.MinValue, 1)).Matches(Issued(int.MinValue, 1)), Is.True);
            Assert.That(new SfxVoiceHandle(), Is.EqualTo(SfxVoiceHandle.Invalid));
            Assert.That(SfxVoiceHandle.Invalid.Matches(0L), Is.False);
            Assert.That(new SfxVoiceHandle(1, Issued(7, 0)).Matches(Issued(7, 0)), Is.False);
            Assert.That(new SfxVoiceHandle(1, Issued(0, 5)).Matches(5L), Is.False);
        }

        [TestCase(0f, 0.125f, 2f, false, 1000, false, TestName = "A zero seek restores the unscaled trim")]
        [TestCase(0.125f, 0.125f, 2f, false, 3000, false, TestName = "Only elapsed time scales with pitch")]
        [TestCase(0.1251f, 0f, 1f, false, 1001, false, TestName = "A fractional seek rounds to the nearest sample")]
        [TestCase(0.49999f, 0f, 1f, false, 3999, false, TestName = "Rounding cannot leave the clip early")]
        [TestCase(0.375f, 0.125f, 1f, false, 0, true, TestName = "The exact end of a pass is silent")]
        [TestCase(float.MaxValue, 0.125f, 3f, false, 0, true, TestName = "A very late seek expires a single pass")]
        [TestCase(0.49995f, 0f, 1f, true, 0, false, TestName = "The nearest loop sample can be across the wrap")]
        [TestCase(0.4999f, 0f, 1f, true, 3999, false, TestName = "The last sample remains reachable on a loop")]
        [TestCase(1.49995f, 0f, 1f, true, 0, false, TestName = "A later loop rounds across its wrap")]
        [TestCase(0.25f, 0f, 2f, true, 0, false, TestName = "A continuous loop wraps at the end")]
        [TestCase(6.25f, 0f, 0.5f, true, 1000, false, TestName = "A continuous loop can cross many cycles")]
        [TestCase(float.MaxValue, 0f, 3f, true, 0, false, TestName = "A very late seek still wraps a continuous loop")]
        public void SeekResolvesTheSampleOrTheEndOfThePass(float elapsed, float offset, float pitch, bool continuous, int expectedSample, bool expectedEnd)
        {
            Assert.That(SfxVoiceSeek.TryResolve(elapsed, offset, pitch, 8000, 4000, continuous, out int sample, out bool ended), Is.True);
            Assert.That(ended, Is.EqualTo(expectedEnd));
            Assert.That(sample, Is.EqualTo(expectedSample));
        }

        [TestCase(0.7f, 5600, 0f, 1f)]
        [TestCase(0.9f, 7200, 0f, 1f)]
        [TestCase(0.345f, 5600, 0.01f, 2f)]
        public void TheRepresentableEndOfTheFirstPassExpiresOrWraps(float elapsed, int samples, float offset, float pitch)
        {
            Assert.That(SfxVoiceSeek.TryResolve(elapsed, offset, pitch, 8000, samples, false, out _, out bool ended), Is.True);
            Assert.That(ended, Is.True);
            Assert.That(SfxVoiceSeek.TryResolve(elapsed, offset, pitch, 8000, samples, true, out int sample, out ended), Is.True);
            Assert.That(ended, Is.False);
            Assert.That(sample, Is.Zero);
        }

        [Test]
        public void AContinuousLoopWrapsAtTheRepresentableEndOfALaterPass()
        {
            Assert.That(SfxVoiceSeek.TryResolve(1.4f, 0f, 1f, 8000, 5600, true, out int sample, out bool ended), Is.True);
            Assert.That(ended, Is.False);
            Assert.That(sample, Is.Zero);
        }

        [TestCase(3600f, 48000, 6243, 3)]
        [TestCase(86400f, 48000, 6243, 72)]
        [TestCase(16777216f, 8000, 5600, 2400)]
        public void ALongRunningLoopKeepsWholeSamplesPastAWrap(float elapsed, int frequency, int samples, int expected)
        {
            Assert.That(SfxVoiceSeek.TryResolve(elapsed, 0f, 1f, frequency, samples, true, out int sample, out bool ended), Is.True);
            Assert.That(ended, Is.False);
            Assert.That(sample, Is.EqualTo(expected));
        }

        [TestCase(0, 0f, 1f, 0f, TestName = "The start of a take is zero")]
        [TestCase(3000, 0.125f, 2f, 0.125f, TestName = "Time counts from the offset at the pitch")]
        [TestCase(999, 0.12495f, 1f, 0f, TestName = "A start rounded down to a whole sample is still zero")]
        [TestCase(500, 0f, 0f, 0f, TestName = "A stalled pitch reads zero")]
        [TestCase(500, 0f, float.NaN, 0f, TestName = "A pitch that is no number reads zero")]
        public void ElapsedTimeCountsFromTheStartOffset(int sample, float offset, float pitch, float expected)
        {
            Assert.That(SfxVoiceSeek.ElapsedSeconds(sample, offset, pitch, 8000), Is.EqualTo(expected).Within(0.000001f));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ASeekToTheElapsedTimeReturnsToTheSameSample(bool continuous)
        {
            // A float time names each of the first 2^23 samples after the start, which is 174 seconds here. A start lies on or just under its offset.
            const int Rate = 48_000;
            const int Samples = 3_600 * Rate;
            const int Exact = 1 << 23;
            SfxXoshiro256StarStar random = new(461);
            for (int draw = 0; draw < 20_000; ++draw)
            {
                float offset = continuous ? 0f : (float)(random.NextDouble() * (Samples - 2 * Exact) / Rate);
                int first = AudioMath.FloorToInt((double)offset * Rate, 0, Samples);
                int sample = first + (draw < 1_000 ? 1 + draw % 100 : AudioMath.TruncateToInt(random.NextDouble() * Exact, 1, Exact - 1));
                float pitch = 0.125f + (float)(random.NextDouble() * 2.875d);
                float elapsed = SfxVoiceSeek.ElapsedSeconds(sample, offset, pitch, Rate);
                Assert.That(SfxVoiceSeek.TryResolve(elapsed, offset, pitch, Rate, Samples, continuous, out int back, out bool ended), Is.True);
                Assert.That(ended, Is.False);
                Assert.That(back, Is.EqualTo(sample), $"from {first} at pitch {pitch:R}");
            }
        }

        [TestCase(-1f, 1f, 8000, 4000)]
        [TestCase(float.NaN, 1f, 8000, 4000)]
        [TestCase(float.PositiveInfinity, 1f, 8000, 4000)]
        [TestCase(0f, float.NaN, 8000, 4000)]
        [TestCase(0f, float.PositiveInfinity, 8000, 4000)]
        [TestCase(0f, 0f, 8000, 4000)]
        [TestCase(0f, 1f, 0, 4000)]
        [TestCase(0f, 1f, 8000, 0)]
        public void BadTimePitchOrClipCannotSeekOrExpireAPlay(float elapsed, float pitch, int frequency, int samples)
        {
            Assert.That(SfxVoiceSeek.TryResolve(elapsed, 0f, pitch, frequency, samples, false, out _, out bool ended), Is.False);
            Assert.That(ended, Is.False);
        }
    }
}
