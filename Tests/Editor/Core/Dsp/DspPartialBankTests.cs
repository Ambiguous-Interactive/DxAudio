namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using NUnit.Framework;

    /// <summary>Tuning, level, drift and determinism tests for <see cref="DspPartialBank"/>. Runs on plain .NET and Unity EditMode.</summary>
    public sealed class DspPartialBankTests
    {
        private const int SampleRate = 48_000;
        private const int BlockFrames = 512;

        private static IEnumerable<TestCaseData> RefusedPartialCases()
        {
            DspPartial tonic = new(1f, 1f);
            const int tooMany = DspPartialBank.MaximumPartials + 1;
            DspPartial[] oneTooMany = new DspPartial[tooMany];
            Array.Fill(oneTooMany, tonic);

            yield return new TestCaseData(null, 1).SetName("PartialBank.Refuses.NullArray");
            yield return new TestCaseData(new DspPartial[] { tonic }, 0).SetName("PartialBank.Refuses.NoPartials");
            yield return new TestCaseData(new DspPartial[] { tonic }, 2).SetName("PartialBank.Refuses.CountPastTheArray");
            yield return new TestCaseData(oneTooMany, tooMany).SetName("PartialBank.Refuses.OnePartialTooMany");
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

        private static DspPartialBank DriftingPair(float detuneCents)
        {
            DspPartialBank bank = Bank(new DspPartial(1f, 1f), new DspPartial(1f, 1f));
            bank.DetuneCents = detuneCents;
            bank.DriftDepth = 1f;
            bank.DriftSeconds = DspPartialBank.MinimumDriftSeconds;
            return bank;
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

        private static float[] Difference(float[] first, float[] second)
        {
            int count = first.Length;
            float[] difference = new float[count];
            for (int index = 0; index < count; ++index)
            {
                difference[index] = first[index] - second[index];
            }

            return difference;
        }

        /// <summary>The peak of each window in turn, which follows the level of a tone that has a whole cycle in each.</summary>
        private static float[] Swell(float[] samples, int windowFrames)
        {
            int windows = samples.Length / windowFrames;
            float[] peaks = new float[windows];
            for (int window = 0; window < windows; ++window)
            {
                peaks[window] = Peak(samples, window * windowFrames, windowFrames);
            }

            return peaks;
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
        public void TheLastPartialOfAFullBankSounds()
        {
            DspPartial[] partials = new DspPartial[DspPartialBank.MaximumPartials];
            Array.Fill(partials, new DspPartial(1f, 0f));
            partials[DspPartialBank.MaximumPartials - 1] = new DspPartial(1f, 1f);
            DspPartialBank full = Bank(partials);
            DspPartialBank lone = Bank(new DspPartial(1f, 1f));
            Assert.That(full.TryPrepare(SampleRate, BlockFrames, 1), Is.True);
            Assert.That(lone.TryPrepare(SampleRate, BlockFrames, 1), Is.True);

            Assert.That(Render(full, SampleRate), Is.EqualTo(Render(lone, SampleRate)));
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
        public void AFullBankNeverExceedsFullScale(float driftDepth)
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

        [TestCase(0.001f, 100f)]
        [TestCase(6f, 3_700f)]
        public void APartialOutsideTheBandFadesOutAndLeavesTheOthersAlone(float ratio, float outsideHz)
        {
            // The second partial starts in the band, at 6 Hz or 18 kHz, and the new base takes it to 0.1 Hz or 22.2 kHz.
            float insideHz = ratio < 1f ? 6_000f : 3_000f;
            DspPartialBank bank = Bank(new DspPartial(1f, 1f), new DspPartial(ratio, 1f));
            DspPartialBank lone = Bank(new DspPartial(1f, 1f));
            foreach (DspPartialBank each in new DspPartialBank[] { bank, lone })
            {
                each.BaseFrequencyHz = insideHz;
                Assert.That(each.TryPrepare(SampleRate, BlockFrames, 1), Is.True);
            }

            // One partial alone at half the gain renders the first partial's share, so the rest is the second partial.
            lone.Gain = 0.5f;
            const int beforeFrames = 1_997;
            float[] before = Difference(Render(bank, beforeFrames), Render(lone, beforeFrames));
            Assert.That(Peak(before, 0, beforeFrames), Is.GreaterThan(0.4f));

            bank.BaseFrequencyHz = outsideHz;
            lone.BaseFrequencyHz = outsideHz;
            float[] after = Difference(Render(bank, SampleRate / 10), Render(lone, SampleRate / 10));

            Assert.That(Peak(after, 0, SampleRate / 400), Is.GreaterThan(0.2f), "the partial fades and does not stop at once");
            Assert.That(Peak(after, SampleRate / 40, SampleRate / 20), Is.LessThan(1e-6f), "only the partial inside the band is left");
        }

        [Test]
        public void NewPartialsFadeInWithoutAClick()
        {
            DspPartialBank bank = Bank(new DspPartial(1f, 1f));
            bank.BaseFrequencyHz = 101f;
            Assert.That(bank.TryPrepare(SampleRate, BlockFrames, 1), Is.True);
            float[] before = Render(bank, SampleRate / 4 / BlockFrames * BlockFrames);
            float steady = LargestStep(before, 0, before.Length);

            Assert.That(bank.TrySetPartials(new DspPartial[] { new DspPartial(1f, 0.5f), new DspPartial(5f, 0.5f) }, 2), Is.True);
            float[] after = Render(bank, SampleRate);

            Assert.That(bank.PartialCount, Is.EqualTo(2));
            Assert.That(Math.Abs(after[0] - before[before.Length - 1]), Is.LessThan(steady * 1.05f), "no step at the change");
            Assert.That(LargestStep(after, 0, after.Length), Is.LessThan(steady * 3.1f), "no step above the new partials' own slope");
            Assert.That(AudioMeasure.TryMeasureBandEnergyFraction(after, SampleRate, 450f, 550f, out float fraction), Is.True);
            Assert.That(fraction, Is.EqualTo(0.5f).Within(0.02f), "the new partial takes half of the level");
        }

        [Test]
        public void ASilencedPartialFadesAtItsLastPitch()
        {
            DspPartialBank bank = Bank(new DspPartial(1f, 1f));
            bank.BaseFrequencyHz = 203f;
            Assert.That(bank.TryPrepare(SampleRate, BlockFrames, 1), Is.True);
            float[] before = Render(bank, SampleRate / 10);

            // The old partial goes silent and gets a ratio that would play 4 kHz, and a new one takes over at 203 Hz.
            Assert.That(bank.TrySetPartials(new DspPartial[] { new DspPartial(20f, 0f), new DspPartial(1f, 1f) }, 2), Is.True);
            float[] fade = Render(bank, SampleRate / 25);

            float steady = LargestStep(before, 0, before.Length);
            Assert.That(Math.Abs(fade[0] - before[before.Length - 1]), Is.LessThan(steady * 1.05f), "no step at the change");
            Assert.That(LargestStep(fade, 0, fade.Length), Is.LessThan(steady * 1.5f), "4 kHz moves 20 times as fast as 203 Hz");
        }

        [Test]
        public void AReusedBankMatchesAFreshOne()
        {
            DspPartialBank reused = DriftingPair(0f);
            Assert.That(reused.TryPrepare(44_100, BlockFrames, 1), Is.True);
            Render(reused, BlockFrames);

            Assert.That(reused.TryPrepare(SampleRate, BlockFrames, 1), Is.True);
            DspPartialBank fresh = DriftingPair(0f);
            Assert.That(fresh.TryPrepare(SampleRate, BlockFrames, 1), Is.True);
            Assert.That(Render(reused, BlockFrames), Is.EqualTo(Render(fresh, BlockFrames)), "prepared again at another rate");

            reused.DetuneCents = 20f;
            reused.Reset();
            fresh = DriftingPair(20f);
            Assert.That(fresh.TryPrepare(SampleRate, BlockFrames, 1), Is.True);
            Assert.That(Render(reused, SampleRate), Is.EqualTo(Render(fresh, SampleRate)), "detuned and reset");

            Assert.That(reused.TrySetPartials(new DspPartial[] { new DspPartial(1f, 1f) }, 1), Is.True);
            reused.Reset();
            fresh = Bank(new DspPartial(1f, 1f));
            fresh.DetuneCents = reused.DetuneCents;
            fresh.DriftDepth = reused.DriftDepth;
            fresh.DriftSeconds = reused.DriftSeconds;
            Assert.That(fresh.TryPrepare(SampleRate, BlockFrames, 1), Is.True);
            Assert.That(Render(reused, SampleRate), Is.EqualTo(Render(fresh, SampleRate)), "a removed partial leaves nothing behind after a reset");

            DspPartial[] pair = { new DspPartial(1f, 1f), new DspPartial(1f, 1f) };
            Assert.That(reused.TrySetPartials(pair, 2) && fresh.TrySetPartials(pair, 2), Is.True);
            Assert.That(Render(reused, SampleRate), Is.EqualTo(Render(fresh, SampleRate)), "it drifts from the start of its stream when it returns");
        }

        [Test]
        public void PartialsSetFromAnotherThreadNeverBreakTheLevel()
        {
            // A half-finished write can leave both partials silent, or make a quiet partial loud between two reads.
            DspPartial[] first = { new DspPartial(1f, 1f), new DspPartial(1.5f, 0f) };
            DspPartial[] second = { new DspPartial(1f, 0f), new DspPartial(1.5f, 1f) };
            DspPartial[] quiet = { new DspPartial(1f, 0.001f) };
            DspPartialBank bank = Bank(first);
            Assert.That(bank.TryPrepare(8_000, 80, 1), Is.True);
            float[] block = new float[80];
            bank.Process(block, 0, block.Length, 1);

            using ManualResetEventSlim done = new(false);
            Thread writer = new(() =>
            {
                while (!done.IsSet)
                {
                    bank.TrySetPartials(first, 2);
                    bank.TrySetPartials(second, 2);
                    bank.TrySetPartials(quiet, 1);
                }
            });
            writer.Start();

            /*
                Each block tunes the bank again and is one 10 ms segment long, so every broken tuning reaches the output.
                Its last 8 frames hold most of a cycle at the final level, which is near 0 only when the bank drops out.
            */
            int brokenBlocks = 0;
            int silentBlocks = 0;
            try
            {
                for (int index = 0; index < 40_000; ++index)
                {
                    bank.BaseFrequencyHz = 1_000f + (index % 100);
                    bank.Process(block, 0, block.Length, 1);
                    AudioLevelSummary level = AudioMeasure.MeasureLevel(block);
                    brokenBlocks += level.HasNonFinite || 1f < level.Peak ? 1 : 0;
                    silentBlocks += Peak(block, 72, 8) < 0.2f ? 1 : 0;
                }
            }
            finally
            {
                done.Set();
                writer.Join();
            }

            Assert.That(brokenBlocks, Is.EqualTo(0));
            Assert.That(silentBlocks, Is.EqualTo(0));
        }

        [Test]
        public void ASeedSwellsTheSameWayAtEverySampleRate()
        {
            List<float[]> swells = new();
            foreach (int sampleRate in new int[] { 44_100, SampleRate, 96_000 })
            {
                DspPartialBank bank = Bank(new DspPartial(1f, 1f));
                bank.BaseFrequencyHz = 1_000f;
                bank.DriftDepth = 1f;
                bank.DriftSeconds = DspPartialBank.MinimumDriftSeconds;
                bank.SetSeed(5UL);
                Assert.That(bank.TryPrepare(sampleRate, BlockFrames, 1), Is.True);
                swells.Add(Swell(Render(bank, sampleRate * 10), sampleRate / 100));
            }

            Assert.That(LargestDifference(swells[0], swells[1]), Is.LessThan(0.01f));
            Assert.That(LargestDifference(swells[2], swells[1]), Is.LessThan(0.01f));
        }

        [Test]
        public void EachPartialDriftsOnItsOwn()
        {
            List<float[]> swells = new();
            for (int audible = 0; audible < 2; ++audible)
            {
                DspPartial[] partials = { new DspPartial(1f, 0f), new DspPartial(1f, 0f) };
                partials[audible] = new DspPartial(1f, 1f);
                DspPartialBank bank = Bank(partials);
                bank.BaseFrequencyHz = 1_000f;
                bank.DriftDepth = 1f;
                bank.DriftSeconds = DspPartialBank.MinimumDriftSeconds;
                Assert.That(bank.TryPrepare(SampleRate, BlockFrames, 1), Is.True);
                swells.Add(Swell(Render(bank, SampleRate * 10), SampleRate / 100));
            }

            Assert.That(LargestDifference(swells[0], swells[1]), Is.GreaterThan(0.2f));
        }

        [Test]
        public void ASeedChangedDuringPlaybackSteersTheDriftWithoutAClick()
        {
            DspPartialBank changed = DriftingPair(0f);
            DspPartialBank unchanged = DriftingPair(0f);
            foreach (DspPartialBank bank in new DspPartialBank[] { changed, unchanged })
            {
                bank.BaseFrequencyHz = 1_003f;
                Assert.That(bank.TryPrepare(SampleRate, BlockFrames, 1), Is.True);
            }

            Assert.That(Render(changed, SampleRate), Is.EqualTo(Render(unchanged, SampleRate)));
            changed.SetSeed(77UL);
            float[] after = Render(changed, SampleRate * 5);
            float[] expected = Render(unchanged, SampleRate * 5);

            Assert.That(LargestDifference(after, expected), Is.GreaterThan(0.1f), "the new seed takes effect");
            Assert.That(Peak(Difference(after, expected), 0, SampleRate / 100), Is.LessThan(0.05f), "the level moves on from where it was");
        }

        [Test]
        public void ALongerDriftTimeSwellsMoreSlowly()
        {
            float[] driftSeconds = { 0.5f, 8f };
            float[] travel = new float[2];
            for (int index = 0; index < 2; ++index)
            {
                DspPartialBank bank = Bank(new DspPartial(1f, 1f));
                bank.BaseFrequencyHz = 1_000f;
                bank.DriftDepth = 1f;
                bank.DriftSeconds = driftSeconds[index];
                Assert.That(bank.TryPrepare(SampleRate, BlockFrames, 1), Is.True);
                float[] swell = Swell(Render(bank, SampleRate * 20), SampleRate / 100);
                int windows = swell.Length;
                for (int window = 1; window < windows; ++window)
                {
                    travel[index] += Math.Abs(swell[window] - swell[window - 1]);
                }
            }

            Assert.That(travel[1] * 4f, Is.LessThan(travel[0]), "16 times the drift time moves the level far less");
        }

        [TestCaseSource(nameof(RefusedPartialCases))]
        public void UnusablePartialsAreRefusedAndChangeNothing(DspPartial[] partials, int count)
        {
            DspPartialBank bank = Bank(new DspPartial(2f, 0.5f));

            Assert.That(bank.TrySetPartials(partials, count), Is.False);

            Assert.That(bank.PartialCount, Is.EqualTo(1));
            Assert.That(bank.CopyPartials(), Is.EqualTo(new DspPartial[] { new DspPartial(2f, 0.5f) }));
        }

        [Test]
        public void OptionsStartAtTheDefaultsOfTheBank()
        {
            DspPartialBank bank = new();
            DspPartialBankOptions options = new();

            Assert.That(options.Partials == null, Is.True);
            Assert.That(options.BaseFrequencyHz, Is.EqualTo(bank.BaseFrequencyHz));
            Assert.That(options.Gain, Is.EqualTo(bank.Gain));
            Assert.That(options.DetuneCents, Is.EqualTo(bank.DetuneCents));
            Assert.That(options.DriftDepth, Is.EqualTo(bank.DriftDepth));
            Assert.That(options.DriftSeconds, Is.EqualTo(bank.DriftSeconds));

            DspPartialBankOptions silent = options.WithGain(0f).WithBaseFrequencyHz(0f).WithDriftSeconds(0f);
            Assert.That(silent.Gain, Is.EqualTo(0f), "an explicit zero replaces a default");
            Assert.That(silent.BaseFrequencyHz, Is.EqualTo(0f));
            Assert.That(silent.DriftSeconds, Is.EqualTo(0f));
        }

        [Test]
        public void FluentOptionsMatchInitializersAndLeaveTheTemplateAsItWas()
        {
            DspPartial[] partials = { new DspPartial(1f, 1f) };
            DspPartialBankOptions template = DspPartialBankOptions.Default;
            DspPartialBankOptions[] steps =
            {
                template.WithPartials(partials),
                template.WithBaseFrequencyHz(147f),
                template.WithGain(0.6f),
                template.WithDetuneCents(7f),
                template.WithDriftDepth(0.5f),
                template.WithDriftSeconds(3f),
            };
            DspPartialBankOptions[] expected =
            {
                new DspPartialBankOptions(partials),
                new DspPartialBankOptions { BaseFrequencyHz = 147f },
                new DspPartialBankOptions { Gain = 0.6f },
                new DspPartialBankOptions { DetuneCents = 7f },
                new DspPartialBankOptions { DriftDepth = 0.5f },
                new DspPartialBankOptions { DriftSeconds = 3f },
            };

            int count = steps.Length;
            for (int index = 0; index < count; ++index)
            {
                Assert.That(steps[index], Is.EqualTo(expected[index]), $"step {index}");
                Assert.That(steps[index].GetHashCode(), Is.EqualTo(expected[index].GetHashCode()), $"step {index}");
                Assert.That(steps[index].Equals(template), Is.False, $"step {index} must differ from the template");
                Assert.That(steps[index].GetHashCode(), Is.Not.EqualTo(template.GetHashCode()), $"step {index}");
            }

            Assert.That(template, Is.EqualTo(new DspPartialBankOptions()));
        }

        [Test]
        public void FluentOptionsAllocateNothing()
        {
            DspPartial[] partials = { new DspPartial(1f, 1f) };
            DspPartialBankOptions expected = new(partials)
            {
                BaseFrequencyHz = 147f,
                Gain = 0f,
                DetuneCents = 7f,
                DriftDepth = 0.5f,
                DriftSeconds = 3f,
            };
            int matches = 0;
            Action build = () =>
            {
                DspPartialBankOptions options = DspPartialBankOptions
                    .Default.WithPartials(partials)
                    .WithBaseFrequencyHz(147f)
                    .WithGain(0f)
                    .WithDetuneCents(7f)
                    .WithDriftDepth(0.5f)
                    .WithDriftSeconds(3f);
                if (options.Equals(expected))
                {
                    ++matches;
                }
            };
            build();

            AllocationCounter.AssertNoAllocations(build, 1_000, "Fluent DspPartialBankOptions");
            Assert.That(matches, Is.EqualTo(1_001));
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
