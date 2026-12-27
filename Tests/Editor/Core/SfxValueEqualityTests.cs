namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System;
    using NUnit.Framework;

    public sealed class SfxValueEqualityTests
    {
        private static void AssertEqual<T>(T left, T right)
            where T : struct, IEquatable<T>
        {
            Assert.That(left.Equals(right), Is.True);
            Assert.That(right.Equals(left), Is.True);
            Assert.That(left.Equals((object)right), Is.True);
            Assert.That(left.Equals(null), Is.False);
            Assert.That(left.Equals("other type"), Is.False);
            Assert.That(left.GetHashCode(), Is.EqualTo(right.GetHashCode()));
        }

        private static void AssertDistinct<T>(T original, params T[] changes)
            where T : struct, IEquatable<T>
        {
            foreach (T changed in changes)
            {
                Assert.That(original.Equals(changed), Is.False);
                Assert.That(changed.Equals(original), Is.False);
                Assert.That(original.Equals((object)changed), Is.False);
                Assert.That(original.GetHashCode(), Is.Not.EqualTo(changed.GetHashCode()));
            }
        }

        [Test]
        public void DropCountsCompareEachReasonEvenWhenTheTotalsMatch()
        {
            AssertEqual(SfxDropCounts.None, new SfxDropCounts());
            SfxDropCounts one = new(1, 0, 0, 0, 0);
            AssertDistinct(SfxDropCounts.None, one, new(0, 1, 0, 0, 0), new(0, 0, 1, 0, 0), new(0, 0, 0, 1, 0), new(0, 0, 0, 0, 1));
            AssertDistinct(one, new SfxDropCounts(0, 1, 0, 0, 0));
        }

        [Test]
        public void EachFlagPriorityAndStartTimeDistinguishesAVoice()
        {
            AssertEqual(SfxVoiceState.Idle, new SfxVoiceState(true, false, false, SfxPriority.Medium, -0f));
            AssertDistinct(
                SfxVoiceState.Idle,
                new(false, false, false, SfxPriority.Medium, 0f),
                new(true, true, false, SfxPriority.Medium, 0f),
                new(true, false, true, SfxPriority.Medium, 0f),
                new(true, false, false, SfxPriority.Medium, 0f, isPaused: true),
                new(true, false, false, SfxPriority.Medium, 0f, isFadingOut: true),
                new(true, false, false, SfxPriority.High, 0f),
                new(true, false, false, SfxPriority.Medium, 1f)
            );
        }

        [Test]
        public void VariationComparesEvenTheBoundsOfDisabledControls()
        {
            AssertDistinct(
                new SfxVariation(),
                new() { UsePitchCents = true },
                new() { MinimumPitchCents = -1f },
                new() { MaximumPitchCents = 1f },
                new() { MinimumAttenuationDecibels = -6f },
                new() { MaximumAttenuationDecibels = -1f },
                new() { UseShuffle = true },
                new() { UseLowPass = true },
                new() { MinimumLowPassHertz = 500f },
                new() { MaximumLowPassHertz = 16_000f }
            );
        }

        [TestCase(float.NaN, 0x7FC12345, TestName = "Different NaN payloads compare and hash alike")]
        [TestCase(0f, int.MinValue, TestName = "Both signs of zero compare and hash alike")]
        public void EquivalentFloatValuesMatchInEveryField(float left, int rightBits)
        {
            float right = BitConverter.Int32BitsToSingle(rightBits);
            AssertEqual(new SfxVoiceState(true, true, false, SfxPriority.Low, left), new SfxVoiceState(true, true, false, SfxPriority.Low, right));
            AssertEqual(
                new SfxVariation(true, left, left, left, left) { MinimumLowPassHertz = left, MaximumLowPassHertz = left },
                new SfxVariation(true, right, right, right, right) { MinimumLowPassHertz = right, MaximumLowPassHertz = right }
            );
        }
    }
}
