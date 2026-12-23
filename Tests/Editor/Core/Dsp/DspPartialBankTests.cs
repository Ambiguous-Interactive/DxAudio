namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System;
    using System.Collections.Generic;
    using NUnit.Framework;

    /// <summary>Tuning, level, drift and determinism tests for <see cref="DspPartialBank"/>. Runs on plain .NET and Unity EditMode.</summary>
    public sealed class DspPartialBankTests
    {
        private const int SampleRate = 48_000;
        private const int BlockFrames = 512;

        private static IEnumerable<TestCaseData> RefusedPartialCases()
        {
            DspPartial tonic = new(1f, 1f);
            yield return new TestCaseData(null, 1).SetName("PartialBank.Refuses.NullArray");
            yield return new TestCaseData(new DspPartial[] { tonic }, 0).SetName("PartialBank.Refuses.NoPartials");
            yield return new TestCaseData(new DspPartial[] { tonic }, 2).SetName("PartialBank.Refuses.CountPastTheArray");
            yield return new TestCaseData(new DspPartial[DspPartialBank.MaximumPartials + 1], DspPartialBank.MaximumPartials + 1).SetName("PartialBank.Refuses.SeventeenPartials");
            yield return new TestCaseData(new DspPartial[] { tonic, new DspPartial() }, 2).SetName("PartialBank.Refuses.UnsetPartial");
            yield return new TestCaseData(new DspPartial[] { tonic, new DspPartial(-1f, 1f) }, 2).SetName("PartialBank.Refuses.NegativeRatio");
            yield return new TestCaseData(new DspPartial[] { tonic, new DspPartial(float.NaN, 1f) }, 2).SetName("PartialBank.Refuses.NanRatio");
            yield return new TestCaseData(new DspPartial[] { tonic, new DspPartial(2f, -0.1f) }, 2).SetName("PartialBank.Refuses.NegativeAmplitude");
            yield return new TestCaseData(new DspPartial[] { tonic, new DspPartial(2f, float.PositiveInfinity) }, 2).SetName("PartialBank.Refuses.InfiniteAmplitude");
            yield return new TestCaseData(new DspPartial[] { new DspPartial(1f, 0f), new DspPartial(2f, 0f) }, 2).SetName("PartialBank.Refuses.AllSilent");
        }

        private static DspPartialBank Bank(params DspPartial[] partials)
        {
            DspPartialBank bank = new();
            Assert.That(bank.TrySetPartials(partials, partials.Length), Is.True);
            return bank;
        }

        private static DspPartialBank FullBank()
        {
            DspPartial[] partials = new DspPartial[DspPartialBank.MaximumPartials];
            for (int index = 0; index < DspPartialBank.MaximumPartials; ++index)
            {
                partials[index] = new DspPartial(index + 1f, 1f / (index + 1f));
            }

            return Bank(partials);
        }

        private static float[] Render(DspSource source, int frames, int blockFrames = BlockFrames)
        {
            float[] output = new float[frames];
            for (int frame = 0; frame < frames; frame += blockFrames)
            {
                source.Process(output, frame, Math.Min(blockFrames, frames - frame), 1);
            }

            return output;
        }

        private static float Peak(float[] samples, int start, int count)
        {
            return AudioMeasure.MeasureLevel(samples, start, count).Peak;
        }

        private static float LargestDifference(float[] first, float[] second)
        {
            float largest = 0f;
            int count = Math.Min(first.Length, second.Length);
            for (int index = 0; index < count; ++index)
            {
                largest = Math.Max(largest, Math.Abs(first[index] - second[index]));
            }

            return largest;
        }

        private static float LargestStep(float[] samples, int start, int count)
        {
            float largest = 0f;
            for (int index = start + 1; index < start + count; ++index)
            {
                largest = Math.Max(largest, Math.Abs(samples[index] - samples[index - 1]));
            }

            return largest;
        }

        [TestCase(55f)]
        [TestCase(440f)]
        [TestCase(7_993f)]
        public void OnePartialMatchesTheSineOscillator(float frequencyHz)
        {
            DspPartialBank bank = Bank(new DspPartial(1f, 0.3f));
            bank.BaseFrequencyHz = frequencyHz;
            DspPolyBlepOscillator sine = new() { Waveform = DspWaveform.Sine, FrequencyHz = frequencyHz };
            Assert.That(bank.TryPrepare(SampleRate, BlockFrames, 1), Is.True);
            Assert.That(sine.TryPrepare(SampleRate, BlockFrames, 1), Is.True);

            const int frames = SampleRate * 10;
            Assert.That(LargestDifference(Render(bank, frames), Render(sine, frames)), Is.LessThan(1e-5f));
            Assert.That(bank.LatencySamples, Is.EqualTo(sine.LatencySamples));
        }

        [Test]
        public void ASeedReplaysExactlyWhateverTheBlockSize()
        {
            const int frames = SampleRate * 2;
            DspPartialBank bank = FullBank();
            bank.DetuneCents = 12f;
            bank.DriftDepth = 1f;
            bank.DriftSeconds = 0.5f;
            bank.SetSeed(41UL);
            Assert.That(bank.TryPrepare(SampleRate, 1_024, 1), Is.True);
            float[] expected = Render(bank, frames);

            foreach (int blockFrames in new int[] { 1, 37, 64, 1_024 })
            {
                bank.Reset();
                Assert.That(Render(bank, frames, blockFrames), Is.EqualTo(expected), $"{blockFrames}-frame blocks");
            }

            bank.SetSeed(42UL);
            bank.Reset();
            Assert.That(Render(bank, frames), Is.Not.EqualTo(expected), "another seed drifts differently");
        }

        [TestCase(0f)]
        [TestCase(1f)]
        public void SixteenPartialsNeverExceedFullScale(float driftDepth)
        {
            DspPartialBank bank = FullBank();
            bank.BaseFrequencyHz = 110f;
            bank.DetuneCents = DspPartialBank.MaximumDetuneCents;
            bank.DriftDepth = driftDepth;
            bank.DriftSeconds = DspPartialBank.MinimumDriftSeconds;
            Assert.That(bank.TryPrepare(SampleRate, BlockFrames, 1), Is.True);

            AudioLevelSummary level = AudioMeasure.MeasureLevel(Render(bank, SampleRate * 60));

            Assert.That(level.HasNonFinite, Is.False);
            Assert.That(level.Peak, Is.LessThanOrEqualTo(1f));
            Assert.That(level.Peak, Is.GreaterThan(0.3f), "the bank must still be loud enough to test the limit");
        }

        [Test]
        public void DriftMovesTheLevelButAddsNoNoiseAroundAPureTone()
        {
            DspPartialBank bank = Bank(new DspPartial(1f, 1f));
            bank.BaseFrequencyHz = 440f;
            bank.DriftDepth = 1f;
            bank.DriftSeconds = DspPartialBank.MinimumDriftSeconds;
            Assert.That(bank.TryPrepare(SampleRate, BlockFrames, 1), Is.True);
            const int seconds = 20;
            float[] samples = Render(bank, SampleRate * seconds);

            float quietest = 1f;
            float loudest = 0f;
            float worstNoiseDecibels = float.NegativeInfinity;
            for (int second = 0; second < seconds; ++second)
            {
                float[] window = new float[SampleRate];
                Array.Copy(samples, second * SampleRate, window, 0, SampleRate);
                float peak = Peak(window, 0, SampleRate / 100);
                quietest = Math.Min(quietest, peak);
                loudest = Math.Max(loudest, peak);
                Assert.That(AudioMeasure.TryMeasureAliasFloorDecibels(window, SampleRate, 440f, out float noiseDecibels), Is.True);
                worstNoiseDecibels = Math.Max(worstNoiseDecibels, noiseDecibels);
            }

            Assert.That(quietest, Is.LessThan(0.35f), "full drift reaches a soft level");
            Assert.That(loudest, Is.GreaterThan(0.65f), "full drift reaches a loud level");
            Assert.That(worstNoiseDecibels, Is.LessThan(-60f), "a rough level walk would add noise around the tone");
        }

        [Test]
        public void APartialKeepsItsDriftWhenOthersAreAdded()
        {
            DspPartialBank alone = Bank(new DspPartial(1f, 1f));
            DspPartialBank joined = Bank(new DspPartial(1f, 1f), new DspPartial(500f, 1f), new DspPartial(500f, 2f));
            foreach (DspPartialBank bank in new DspPartialBank[] { alone, joined })
            {
                bank.DriftDepth = 1f;
                bank.SetSeed(9UL);
                Assert.That(bank.TryPrepare(SampleRate, BlockFrames, 1), Is.True);
            }

            // The added partials sit above the band, so they are silent and only the shared level sum tells the two apart.
            alone.Gain = 0.25f;
            float[] expected = Render(alone, SampleRate);

            Assert.That(LargestDifference(Render(joined, SampleRate), expected), Is.LessThan(1e-6f));
            Assert.That(Peak(expected, 0, SampleRate), Is.GreaterThan(0.02f));
        }

        [TestCase(0, -30d)]
        [TestCase(1, 0d)]
        [TestCase(2, 30d)]
        public void DetuneRunsEvenlyFromBelowPitchToAbove(int audible, double expectedCents)
        {
            // Every partial shares one ratio and only one is audible, so its pitch is the detuning of its place.
            DspPartial[] partials = { new DspPartial(1f, 0f), new DspPartial(1f, 0f), new DspPartial(1f, 0f) };
            partials[audible] = new DspPartial(1f, 1f);
            DspPartialBank bank = Bank(partials);
            bank.BaseFrequencyHz = 1_000f;
            bank.DetuneCents = 30f;
            DspPolyBlepOscillator sine = new() { Waveform = DspWaveform.Sine, FrequencyHz = (float)(1_000d * Math.Pow(2d, expectedCents / 1_200d)) };
            Assert.That(bank.TryPrepare(SampleRate, BlockFrames, 1), Is.True);
            Assert.That(sine.TryPrepare(SampleRate, BlockFrames, 1), Is.True);

            Assert.That(LargestDifference(Render(bank, SampleRate), Render(sine, SampleRate)), Is.LessThan(1e-3f));
        }

        [Test]
        public void APartialPastTheBandFadesOutAndLeavesTheOthersAlone()
        {
            DspPartialBank bank = Bank(new DspPartial(1f, 1f), new DspPartial(6f, 1f));
            bank.BaseFrequencyHz = 3_000f;
            Assert.That(bank.TryPrepare(SampleRate, BlockFrames, 1), Is.True);
            Render(bank, SampleRate / 10);

            // 6 x 4 kHz is above 0.45 x 48 kHz, and 4 kHz repeats every 12 frames.
            bank.BaseFrequencyHz = 4_000f;
            float[] samples = Render(bank, SampleRate / 10);

            float[] settled = new float[SampleRate / 20];
            Array.Copy(samples, SampleRate / 20, settled, 0, settled.Length);
            Assert.That(Peak(settled, 0, settled.Length), Is.EqualTo(0.5f).Within(0.02f), "the remaining partial keeps its half of the level");
            Assert.That(AudioMeasure.TryMeasureBandEnergyFraction(settled, SampleRate, 3_900f, 4_100f, out float fraction), Is.True);
            Assert.That(fraction, Is.GreaterThan(0.9999f));
        }

        [Test]
        public void NewPartialsFadeInWithoutAClick()
        {
            DspPartialBank bank = Bank(new DspPartial(1f, 1f));
            bank.BaseFrequencyHz = 100f;
            Assert.That(bank.TryPrepare(SampleRate, BlockFrames, 1), Is.True);
            float[] before = Render(bank, SampleRate / 4 / BlockFrames * BlockFrames);
            float steady = LargestStep(before, 0, before.Length);

            Assert.That(bank.TrySetPartials(new DspPartial[] { new DspPartial(1f, 0.5f), new DspPartial(1.5f, 0.5f) }, 2), Is.True);
            float[] after = Render(bank, SampleRate / 4);

            Assert.That(bank.PartialCount, Is.EqualTo(2));
            Assert.That(Math.Abs(after[0] - before[before.Length - 1]), Is.LessThan(steady * 1.05f), "no step at the change");
            Assert.That(LargestStep(after, 0, after.Length), Is.LessThan(steady * 1.5f), "no step in the fade");
        }

        [TestCaseSource(nameof(RefusedPartialCases))]
        public void UnusablePartialsAreRefusedAndChangeNothing(DspPartial[] partials, int count)
        {
            DspPartialBank bank = Bank(new DspPartial(2f, 0.5f));

            Assert.That(bank.TrySetPartials(partials, count), Is.False);

            Assert.That(bank.PartialCount, Is.EqualTo(1));
            Assert.That(bank.GetPartial(0), Is.EqualTo(new DspPartial(2f, 0.5f)));
        }

        [Test]
        public void PartialsCompareAndHashByValue()
        {
            DspPartial partial = new(1.5f, 0.25f);

            Assert.That(partial.Equals((object)new DspPartial(1.5f, 0.25f)), Is.True);
            Assert.That(partial.GetHashCode(), Is.EqualTo(new DspPartial(1.5f, 0.25f).GetHashCode()));
            Assert.That(partial.Equals(new DspPartial(1.25f, 0.25f)), Is.False);
            Assert.That(partial.Equals(new DspPartial(1.5f, 0.5f)), Is.False);
            Assert.That(partial.Equals(null), Is.False);
        }
    }
}
