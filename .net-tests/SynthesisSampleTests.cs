namespace WallstopStudios.DxAudio.Tests
{
    using NUnit.Framework;
    using WallstopStudios.DxAudio.Samples;

    public sealed class SynthesisSampleTests
    {
        private static float[] Render(bool open, ulong seed)
        {
            Assert.That(DrumGroove.TryRender(open, seed, out float[] samples, out string error), Is.True, error);
            return samples;
        }

        [TestCase(false)]
        [TestCase(true)]
        public void BothPresetsPlayOneRepeatableBar(bool open)
        {
            float[] samples = Render(open, DrumGroove.Seed);
            Assert.That(samples.Length, Is.EqualTo(96_000));
            AudioLevelSummary level = AudioMeasure.MeasureLevel(samples);
            Assert.That(level.HasNonFinite, Is.False);
            Assert.That(level.Peak, Is.InRange(0.1f, 1f));
            Assert.That(level.Rms, Is.GreaterThan(0.01f));
            Assert.That(Render(open, DrumGroove.Seed), Is.EqualTo(samples));
            Assert.That(Render(open, DrumGroove.Seed + 1UL), Is.Not.EqualTo(samples));
        }

        [Test]
        public void TheOpenPresetLetsTheFirstKickRingLonger()
        {
            // Listen from 150 to 240 ms, after the attack and before the first hi-hat.
            AudioLevelSummary tight = AudioMeasure.MeasureLevel(Render(false, DrumGroove.Seed), 7_200, 4_320, 1);
            AudioLevelSummary open = AudioMeasure.MeasureLevel(Render(true, DrumGroove.Seed), 7_200, 4_320, 1);
            Assert.That(open.Rms, Is.GreaterThan(0.01f));
            Assert.That(open.Rms, Is.GreaterThan(2f * tight.Rms));
        }
    }
}
