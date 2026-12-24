namespace WallstopStudios.DxAudio.Tests
{
    using System;
    using System.Collections.Generic;
    using NUnit.Framework;
    using AllocationCounter = WallstopStudios.DxAudio.Tests.Editor.AllocationCounter;

    public sealed class DspStepPatternTests
    {
        private const int SampleRate = 48_000;
        private const string OneStepTooMany = "1 0 1 0 1 0 1 0 1 0 1 0 1 0 1 0 1";

        private static TestCaseData Invalid(string name, DspStepPattern pattern, string problem, string savedProblem = null)
        {
            return new TestCaseData(pattern, problem, savedProblem ?? problem).SetName($"{nameof(AnInvalidPatternSaysWhyAndASequencerRefusesIt)}({name})");
        }

        private static IEnumerable<TestCaseData> InvalidPatterns()
        {
            const string NoSteps = "A pattern has 1 to 16 steps, not 0.";
            yield return Invalid("no steps", new DspStepPattern(), NoSteps);
            yield return Invalid("null text", (string)null, NoSteps);
            yield return Invalid("blank text", " \t", NoSteps);
            yield return Invalid("a letter", "1 0 O 0", "Step 3 of 4, \"O\", is not a finite number.");
            yield return Invalid("a decimal comma", "0,5 1", "Step 1 of 2, \"0,5\", is not a finite number.");
            yield return Invalid("NaN text", "1 NaN", "Step 2 of 2, \"NaN\", is not a finite number.");
            yield return Invalid("infinite text", "Infinity", "Step 1 of 1, \"Infinity\", is not a finite number.");
            yield return Invalid("17 steps", OneStepTooMany, "A pattern has 1 to 16 steps, not 17.");
            yield return Invalid("null numbers", new DspStepPattern(null), NoSteps);
            yield return Invalid("NaN", new DspStepPattern(1f, 0f, float.NaN), "Step 3 of 3, \"NaN\", is not a finite number.");
            yield return Invalid("17 numbers", new DspStepPattern(new float[17]), "A pattern has 1 to 16 steps, not 17.");
            yield return Invalid("a negative count", DspStepPattern.Hits(-1), "A pattern has 1 to 16 steps, not -1.", NoSteps);
            yield return Invalid("hits in 17 steps", DspStepPattern.Hits(17, 0), "A pattern has 1 to 16 steps, not 17.", NoSteps);
            yield return Invalid("a late hit", DspStepPattern.Hits(16, 0, 16), "Hit 16 is not one of the steps 0 to 15.", NoSteps);
            yield return Invalid("an early hit", DspStepPattern.Hits(4, -1), "Hit -1 is not one of the steps 0 to 3.", NoSteps);
        }

        private static IEnumerable<TestCaseData> PatternsForText()
        {
            yield return new TestCaseData(" .5\t2  -1 ", new DspStepPattern(0.5f, 1f, 0f), "0.5 1 0");
            yield return new TestCaseData("0.333333343 0 1e-1", new DspStepPattern(0.333333343f, 0f, 0.1f), "0.333333343 0 0.100000001");
            yield return new TestCaseData("1 0 0 0 1 0 0 0  1 0 0 0 1 0 0 0", DspStepPattern.Hits(16, 0, 4, 8, 12), "1 0 0 0 1 0 0 0 1 0 0 0 1 0 0 0");
            yield return new TestCaseData("0 0 0", DspStepPattern.Hits(3), "0 0 0");
            yield return new TestCaseData("0", DspStepPattern.Hits(1, null), "0");
        }

        private static DspGraph Flatten(DspDrumPatternOptions options)
        {
            Assert.That(DspLoopRenderer.TryCreateDrumPatternModule(options, out DspModuleDefinition module, out string error), Is.True, error);
            Assert.That(DspModuleFlattener.TryFlatten(module, out DspGraph graph, out _), Is.True);
            return graph;
        }

        private static void AssertRefused(DspDrumPatternOptions options, string expected)
        {
            Assert.That(DspLoopRenderer.TryCreateDrumPatternModule(options, out DspModuleDefinition module, out string error), Is.False);
            Assert.That(module == null, Is.True);
            Assert.That(error, Is.EqualTo(expected));
        }

        private static T Source<T>(DspGraph graph, string name)
            where T : DspSource
        {
            Assert.That(graph.TryFindNode(name, out int node), Is.True, name);
            Assert.That(graph.TryGetSource(node, out DspSource source), Is.True, name);
            return (T)source;
        }

        private static DspChain Mix(DspGraph graph)
        {
            Assert.That(graph.TryFindNode("mix", out int node), Is.True);
            Assert.That(graph.TryGetChain(node, out DspChain chain), Is.True);
            return chain;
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
        public void AnInvalidPatternSaysWhyAndASequencerRefusesIt(DspStepPattern pattern, string problem, string savedProblem)
        {
            Assert.That(pattern.IsValid, Is.False);
            Assert.That(pattern.Problem, Is.EqualTo(problem));
            Assert.That(pattern.StepCount, Is.Zero);
            Assert.That(pattern.GetStep(0), Is.Zero);

            // An asset saves this text, so it must tell the same problem later. Only hits that do not fit have none.
            DspStepPattern saved = pattern.ToString();
            Assert.That(saved.Problem, Is.EqualTo(savedProblem));

            DspStepSequencer sequencer = new();
            Assert.That(sequencer.TrySetPattern("1 0.5"), Is.True);
            Assert.That(sequencer.TrySetPattern(pattern), Is.False);
            Assert.That(sequencer.CopyPattern(), Is.EqualTo((DspStepPattern)"1 0.5"));
        }

        [Test]
        public void PatternsCompareByTheirStepsAndInvalidOnesByTheirText()
        {
            DspStepPattern[] different = { "1 0", "1 0 0", "0 1", "1 0.5", "1 O", "0 O", "O 1", string.Empty, DspStepPattern.Hits(2, 2), OneStepTooMany, OneStepTooMany + "0" };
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
            Assert.That(badText.GetHashCode(), Is.Not.EqualTo(new DspStepPattern().GetHashCode()));
            DspStepPattern blank = string.Empty;
            Assert.That(blank, Is.EqualTo(new DspStepPattern()));
            Assert.That(blank.GetHashCode(), Is.EqualTo(new DspStepPattern().GetHashCode()));
            Assert.That(new DspStepPattern(-0f), Is.EqualTo(new DspStepPattern(0f)));
            Assert.That(new DspStepPattern(-0f).GetHashCode(), Is.EqualTo(new DspStepPattern(0f).GetHashCode()));
        }

        [Test]
        public void ANewSequencerHitsTheFirstOfFourSteps()
        {
            Assert.That(new DspStepSequencer().CopyPattern(), Is.EqualTo((DspStepPattern)"1 0 0 0"));
            Assert.That(DspStepSequencerOptions.Default.Pattern, Is.EqualTo((DspStepPattern)"1 0 0 0"));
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

        [Test]
        public void ADrumModuleNamesThePatternWithABadStep()
        {
            const string Problem = "The {0} pattern is not valid. Step 3 of 4, \"O\", is not a finite number.";
            DspStepPattern bad = "1 0 O 0";
            AssertRefused(new DspDrumPatternOptions { KickPattern = bad }, string.Format(Problem, "kick"));
            AssertRefused(new DspDrumPatternOptions { SnarePattern = bad }, string.Format(Problem, "snare"));
            AssertRefused(new DspDrumPatternOptions { HatPattern = bad }, string.Format(Problem, "hi-hat"));
        }

        [TestCase(15, 16, 16, 1, "15, 16 and 16 steps, which repeat together only in a multiple of 15 bars of 16 steps. The loop has 1.")]
        [TestCase(16, 6, 16, 2, "16, 6 and 16 steps, which repeat together only in a multiple of 3 bars of 16 steps. The loop has 2.")]
        [TestCase(16, 16, 12, 1, "16, 16 and 12 steps, which repeat together only in a multiple of 3 bars of 16 steps. The loop has 1.")]
        [TestCase(3, 5, 16, 5, "3, 5 and 16 steps, which repeat together only in a multiple of 15 bars of 16 steps. The loop has 5.")]
        [TestCase(13, 14, 15, 256, "13, 14 and 15 steps, which do not repeat together within 256 bars of 16 steps.")]
        public void ADrumModuleSaysHowManyBarsItsPatternsNeed(int kick, int snare, int hat, int bars, string problem)
        {
            DspDrumPatternOptions options = new()
            {
                Bars = bars,
                KickPattern = DspStepPattern.Hits(kick, 0),
                SnarePattern = DspStepPattern.Hits(snare, 0),
                HatPattern = DspStepPattern.Hits(hat, 0),
            };
            AssertRefused(options, "The kick, snare and hi-hat patterns have " + problem);
        }

        [Test]
        public void ADrumModulePlaysSixteenStepsAt120BpmByDefault()
        {
            DspGraph drums = Flatten(new DspDrumPatternOptions());
            Assert.That(Source<DspClock>(drums, "clock").Bpm, Is.EqualTo(120f));
            Assert.That(Source<DspClock>(drums, "clock").Division, Is.EqualTo(4));
            Assert.That(Source<DspStepSequencer>(drums, "kickSeq").CopyPattern().ToString(), Is.EqualTo("1 0 0 0 1 0 0 0 1 0 0 0 1 0 0 0"));
            Assert.That(Source<DspStepSequencer>(drums, "snareSeq").CopyPattern().ToString(), Is.EqualTo("0 0 0 0 1 0 0 0 0 0 0 0 1 0 0 0"));
            Assert.That(Source<DspStepSequencer>(drums, "hatSeq").CopyPattern().ToString(), Is.EqualTo("1 0 1 0 1 0 1 0 1 0 1 0 1 0 1 0"));
            Assert.That(Source<DspChance>(drums, "hatChance").Probability, Is.EqualTo(1f));
            Assert.That(0f < Source<DspKickDrum>(drums, "kick").Click, Is.True);
            Assert.That(0f < Source<DspSnareDrum>(drums, "snare").Snappy, Is.True);
            Assert.That(Mix(drums).Count, Is.Zero);
        }

        [Test]
        public void EachDrumOptionReachesItsNode()
        {
            DspDrumPatternOptions options = new()
            {
                Bpm = 90f,
                StepsPerBeat = 8,
                KickPattern = "1 0",
                SnarePattern = "0 0.5",
                HatPattern = "1 0 0 1",
                HatChanceProbability = 0.25f,
                ReverbMix = 0.5f,
                DeterministicDrums = true,
            };
            DspGraph drums = Flatten(options);
            Assert.That(Source<DspClock>(drums, "clock").Bpm, Is.EqualTo(90f));
            Assert.That(Source<DspClock>(drums, "clock").Division, Is.EqualTo(8));
            Assert.That(Source<DspStepSequencer>(drums, "kickSeq").CopyPattern(), Is.EqualTo(options.KickPattern));
            Assert.That(Source<DspStepSequencer>(drums, "snareSeq").CopyPattern(), Is.EqualTo(options.SnarePattern));
            Assert.That(Source<DspStepSequencer>(drums, "hatSeq").CopyPattern(), Is.EqualTo(options.HatPattern));
            Assert.That(Source<DspChance>(drums, "hatChance").Probability, Is.EqualTo(0.25f));
            Assert.That(Source<DspKickDrum>(drums, "kick").Click, Is.Zero);
            Assert.That(Source<DspSnareDrum>(drums, "snare").Snappy, Is.Zero);
            Assert.That(((DspReverb)Mix(drums)[0]).WetLevel, Is.EqualTo(0.5f));
        }

        [TestCase(7, 5_000f, 2f, 8, DspClock.MaximumBpm, 1f)]
        [TestCase(-1, -5f, -2f, 1, DspClock.MinimumBpm, 0f)]
        [TestCase(6, float.NaN, float.NaN, 4, DspClock.DefaultBpm, 1f)]
        public void ADrumNumberOutOfRangeMovesToTheNearestLimit(int stepsPerBeat, float bpm, float chance, int division, float tempo, float probability)
        {
            DspDrumPatternOptions options = new()
            {
                Bars = 4,
                StepsPerBeat = stepsPerBeat,
                Bpm = bpm,
                HatChanceProbability = chance,
            };
            DspGraph drums = Flatten(options);
            Assert.That(Source<DspClock>(drums, "clock").Division, Is.EqualTo(division));
            Assert.That(Source<DspClock>(drums, "clock").Bpm, Is.EqualTo(tempo));
            Assert.That(Source<DspChance>(drums, "hatChance").Probability, Is.EqualTo(probability));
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
