namespace WallstopStudios.DxAudio.Tests
{
    using System;
    using System.Collections.Generic;
    using NUnit.Framework;
    using AllocationCounter = WallstopStudios.DxAudio.Tests.Editor.AllocationCounter;

    public sealed class DspStepPatternTests
    {
        private const int SampleRate = 48_000;

        private static TestCaseData Invalid(string name, DspStepPattern pattern, string problem)
        {
            return new TestCaseData(pattern, problem).SetName($"{nameof(AnInvalidPatternSaysWhyAndASequencerRefusesIt)}({name})");
        }

        private static IEnumerable<TestCaseData> InvalidPatterns()
        {
            const string NoSteps = "A pattern has 1 to 16 steps, not 0.";
            yield return Invalid("no steps", new DspStepPattern(), NoSteps);
            yield return Invalid("null text", (string)null, NoSteps);
            yield return Invalid("blank text", " \t", NoSteps);
            yield return Invalid("a letter", "1 0 O 0", "Step 3 of 4 is not a finite number.");
            yield return Invalid("a decimal comma", "0,5 1", "Step 1 of 2 is not a finite number.");
            yield return Invalid("NaN text", "1 NaN", "Step 2 of 2 is not a finite number.");
            yield return Invalid("infinite text", "Infinity", "Step 1 of 1 is not a finite number.");
            yield return Invalid("17 steps", "1 0 1 0 1 0 1 0 1 0 1 0 1 0 1 0 1", "A pattern has 1 to 16 steps, not 17.");
            yield return Invalid("null numbers", new DspStepPattern(null), NoSteps);
            yield return Invalid("NaN", new DspStepPattern(1f, 0f, float.NaN), "Step 3 of 3 is not a finite number.");
            yield return Invalid("17 numbers", new DspStepPattern(new float[17]), "A pattern has 1 to 16 steps, not 17.");
            yield return Invalid("a negative count", DspStepPattern.Hits(-1), "A pattern has 1 to 16 steps, not -1.");
            yield return Invalid("hits in 17 steps", DspStepPattern.Hits(17, 0), "A pattern has 1 to 16 steps, not 17.");
            yield return Invalid("a late hit", DspStepPattern.Hits(16, 0, 16), "Hit 16 is not one of the steps 0 to 15.");
            yield return Invalid("an early hit", DspStepPattern.Hits(4, -1), "Hit -1 is not one of the steps 0 to 3.");
        }

        private static IEnumerable<TestCaseData> PatternsForText()
        {
            yield return new TestCaseData(" .5\t2  -1 ", new DspStepPattern(0.5f, 1f, 0f), "0.5 1 0");
            yield return new TestCaseData("0.333333343 0 1e-1", new DspStepPattern(0.333333343f, 0f, 0.1f), "0.333333343 0 0.100000001");
            yield return new TestCaseData("1 0 0 0 1 0 0 0  1 0 0 0 1 0 0 0", DspStepPattern.Hits(16, 0, 4, 8, 12), "1 0 0 0 1 0 0 0 1 0 0 0 1 0 0 0");
            yield return new TestCaseData("0 0 0", DspStepPattern.Hits(3), "0 0 0");
            yield return new TestCaseData("0", DspStepPattern.Hits(1, null), "0");
        }

        [SetCulture("de-DE")]
        [TestCaseSource(nameof(PatternsForText))]
        public void TextNumbersAndHitsGiveTheSamePattern(string text, DspStepPattern expected, string expectedText)
        {
            DspStepPattern pattern = text;
            Assert.That(pattern.IsValid, Is.True, pattern.Problem);
            Assert.That(pattern.Problem, Is.Empty);
            Assert.That(pattern, Is.EqualTo(expected));
            Assert.That(pattern.GetHashCode(), Is.EqualTo(expected.GetHashCode()));

            // Text keeps the spacing it was written with, and numbers get text that reads back to the same steps.
            Assert.That(pattern.ToString(), Is.EqualTo(text));
            Assert.That(expected.ToString(), Is.EqualTo(expectedText));
            DspStepPattern copy = expected.ToString();
            Assert.That(copy, Is.EqualTo(expected));

            DspStepSequencer sequencer = new();
            Assert.That(sequencer.TrySetPattern(pattern), Is.True);
            Assert.That(sequencer.CopyPattern(), Is.EqualTo(expected));
            Assert.That(sequencer.StepCount, Is.EqualTo(expected.StepCount));
            for (int step = -1; step <= expected.StepCount; ++step)
            {
                Assert.That(pattern.GetStep(step), Is.EqualTo(expected.GetStep(step)), $"Step {step}");
                Assert.That(sequencer.GetStep(step), Is.EqualTo(expected.GetStep(step)), $"Step {step}");
            }
        }

        [TestCaseSource(nameof(InvalidPatterns))]
        public void AnInvalidPatternSaysWhyAndASequencerRefusesIt(DspStepPattern pattern, string problem)
        {
            Assert.That(pattern.IsValid, Is.False);
            Assert.That(pattern.Problem, Is.EqualTo(problem));
            Assert.That(pattern.StepCount, Is.Zero);
            Assert.That(pattern.GetStep(0), Is.Zero);

            DspStepSequencer sequencer = new();
            Assert.That(sequencer.TrySetPattern("1 0.5"), Is.True);
            Assert.That(sequencer.TrySetPattern(pattern), Is.False);
            Assert.That(sequencer.CopyPattern(), Is.EqualTo((DspStepPattern)"1 0.5"));
        }

        [Test]
        public void PatternsCompareByTheirStepsAndInvalidOnesByTheirText()
        {
            DspStepPattern[] different = { "1 0", "1 0 0", "0 1", "1 0.5", "1 O", "0 O", "O 1", string.Empty, DspStepPattern.Hits(2, 2) };
            int count = different.Length;
            for (int i = 0; i < count; ++i)
            {
                for (int j = 0; j < count; ++j)
                {
                    Assert.That(different[i].Equals(different[j]), Is.EqualTo(i == j), $"\"{different[i]}\" and \"{different[j]}\"");
                    Assert.That(different[i].Equals((object)different[j]), Is.EqualTo(i == j), $"\"{different[i]}\" and \"{different[j]}\"");
                }
            }

            DspStepPattern badText = new string("1 O".ToCharArray());
            Assert.That(badText, Is.EqualTo(different[4]));
            Assert.That(badText.GetHashCode(), Is.EqualTo(different[4].GetHashCode()));
            DspStepPattern blank = string.Empty;
            Assert.That(blank, Is.EqualTo(new DspStepPattern()));
            Assert.That(blank.GetHashCode(), Is.EqualTo(new DspStepPattern().GetHashCode()));
            Assert.That(new DspStepPattern(-0f), Is.EqualTo(new DspStepPattern(0f)));
            Assert.That(new DspStepPattern(-0f).GetHashCode(), Is.EqualTo(new DspStepPattern(0f).GetHashCode()));
        }

        [Test]
        public void APatternKeepsItsStepsWhenTheArrayItWasMadeFromChanges()
        {
            float[] steps = { 1f, 0f };
            DspStepPattern pattern = new(steps);
            steps[1] = 1f;
            Assert.That(pattern, Is.EqualTo((DspStepPattern)"1 0"));
        }

        [Test]
        public void APreparedSequencerTakesAPatternWithoutAllocations()
        {
            DspStepPattern[] patterns = { "1 0 0.5 0", DspStepPattern.Hits(16, 0, 7) };
            DspStepSequencer sequencer = new();
            Assert.That(sequencer.TryPrepare(SampleRate, 64, 1), Is.True);
            float[] buffer = new float[64];
            int next = 0;
            int taken = 0;
            Action change = () =>
            {
                DspStepPattern pattern = patterns[next];
                next = 1 - next;
                if (sequencer.TrySetPattern(pattern) && sequencer.StepCount == pattern.StepCount)
                {
                    ++taken;
                }

                sequencer.Trigger(0);
                sequencer.Process(buffer, 0, buffer.Length, 1);
            };
            change();

            AllocationCounter.AssertNoAllocations(change, 1_000, "A pattern change");
            Assert.That(taken, Is.EqualTo(1_001));
        }

        [TestCase("1 0 O 0", "The kick pattern is not valid. Step 3 of 4 is not a finite number.")]
        [TestCase("1 0 0 0 1 0 0 0 1 0 0 0 1 0 0", "The kick pattern has 15 steps, so it repeats evenly only in a multiple of 15 bars of 16 steps. The loop has 1.")]
        [TestCase("1 0 0 0 0 0", "The kick pattern has 6 steps, so it repeats evenly only in a multiple of 3 bars of 16 steps. The loop has 1.")]
        public void ADrumModuleRefusesAPatternByName(string kick, string expected)
        {
            DspDrumPatternOptions options = new() { KickPattern = kick };
            Assert.That(DspLoopRenderer.TryCreateDrumPatternModule(options, out DspModuleDefinition module, out string error), Is.False);
            Assert.That(module == null, Is.True);
            Assert.That(error, Is.EqualTo(expected));

            DspStepPattern other = DspDrumPatternOptions.Default.KickPattern;
            options = options.WithKickPattern(other).WithSnarePattern(kick);
            Assert.That(DspLoopRenderer.TryCreateDrumPatternModule(options, out _, out error), Is.False);
            Assert.That(error, Is.EqualTo(expected.Replace("kick", "snare")));

            options = options.WithSnarePattern(other).WithHatPattern(kick);
            Assert.That(DspLoopRenderer.TryCreateDrumPatternModule(options, out _, out error), Is.False);
            Assert.That(error, Is.EqualTo(expected.Replace("kick", "hi-hat")));
        }

        [TestCase(1, 1, 16, 4)]
        [TestCase(0, 1, 8, 4)]
        [TestCase(2, 2, 16, 2)]
        [TestCase(3, 3, 6, 4)]
        [TestCase(15, 15, 15, 4)]
        [TestCase(30, 30, 15, 4)]
        [TestCase(1_000, 256, 16, 4)]
        public void ADrumLoopLastsTheBarsThatYouSet(int bars, int expectedBars, int kickSteps, int stepsPerBeat)
        {
            DspDrumPatternOptions options = new()
            {
                Bars = bars,
                StepsPerBeat = stepsPerBeat,
                KickPattern = DspStepPattern.Hits(kickSteps, 0),
            };
            Assert.That(DspLoopRenderer.TryCreateDrumPatternModule(options, out DspModuleDefinition module, out string error), Is.True, error);
            Assert.That(error, Is.Empty);
            Assert.That(module.LoopLength, Is.EqualTo(DspLoopLength.FromBars(expectedBars, 120f, stepsPerBeat)));
            Assert.That(module.LoopLength.IsValid, Is.True);
        }
    }
}
