namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System;
    using System.Collections.Generic;
    using NUnit.Framework;
    using UnityEngine;

    /// <summary>Checks that a source asset says why it creates no source, and that the graphs that hold it repeat the reason.</summary>
    [TestFixture]
    public sealed class DspSourceProblemTests
    {
        private static IEnumerable<Type> SourceAssetTypes()
        {
            foreach (Type type in typeof(DspSourceAsset).Assembly.GetTypes())
            {
                if (type.IsSubclassOf(typeof(DspSourceAsset)) && !type.IsAbstract)
                {
                    yield return type;
                }
            }
        }

        private static IEnumerable<TestCaseData> AssetsThatCreateNoSource()
        {
            yield return Sequencer("1 0 O 0", "Step 3 of 4, \"O\", is not a finite number.").SetName("SourceProblem.LetterInAPattern");
            yield return Sequencer("1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1", "A pattern has 1 to 16 steps, not 17.").SetName("SourceProblem.PatternTooLong");
            yield return Sequencer(string.Empty, "A pattern has 1 to 16 steps, not 0.").SetName("SourceProblem.BlankPattern");
            yield return ToneBank("Tone 2 of 2 needs a finite ratio above 0 and a finite amplitude of at least 0, not -1.5 and 0.5.", new DspTone(1f, 1f), new DspTone(-1.5f, 0.5f))
                .SetName("SourceProblem.NegativeRatio");
            yield return ToneBank("At least one tone needs an amplitude above 0.", new DspTone(1f, 0f)).SetName("SourceProblem.SilentTones");
            yield return ToneBank("A tone bank has 1 to 64 tones, not 0.").SetName("SourceProblem.NoTones");
            yield return Particle("Note 2 of 3, NaN, is not a finite number.", 0f, float.NaN, 7f).SetName("SourceProblem.NoteThatIsNoNumber");
            yield return Particle("A scale has up to 24 notes, not 25.", new float[25]).SetName("SourceProblem.TooManyNotes");
            yield return Resonator("Custom ratio 2 of 3 needs a finite number above 0, not 0.", 1f, 0f, 2f).SetName("SourceProblem.RatioOfZero");
            yield return Resonator("Custom ratio 1 of 1 needs a finite number above 0, not NaN.", float.NaN).SetName("SourceProblem.RatioThatIsNoNumber");
            yield return Resonator("Custom ratio 1 of 1 is too large: 3E+38.", 3E+38f).SetName("SourceProblem.RatioTooLargeForTheNextModes");
            yield return Resonator("A resonator has up to 16 custom ratios, not 17.", new float[17]).SetName("SourceProblem.TooManyRatios");
            yield return Custom("Choose a wavetable.").SetName("SourceProblem.CustomReason");
            yield return Custom(string.Empty).SetName("SourceProblem.CustomWithNoReason");
            yield return Custom(null).SetName("SourceProblem.CustomWithNullReason");
        }

        private static TestCaseData Sequencer(string pattern, string problem)
        {
            return new TestCaseData(
                (Func<MadeObjects, DspSourceAsset>)(made => made.Track(DspStepSequencerAsset.Create(new DspStepSequencerOptions { Pattern = pattern }))),
                problem
            );
        }

        private static TestCaseData ToneBank(string problem, params DspTone[] tones)
        {
            return new TestCaseData((Func<MadeObjects, DspSourceAsset>)(made => made.Track(DspToneBankAsset.Create(new DspToneBankOptions(tones)))), problem);
        }

        private static TestCaseData Particle(string problem, params float[] notes)
        {
            return new TestCaseData(
                (Func<MadeObjects, DspSourceAsset>)(made => made.Track(DspParticleAsset.Create(new DspParticleOptions { Scale = new DspScale(notes) }))),
                problem
            );
        }

        private static TestCaseData Resonator(string problem, params float[] ratios)
        {
            return new TestCaseData(
                (Func<MadeObjects, DspSourceAsset>)(made => made.Track(DspResonatorBankAsset.Create(new DspResonatorBankOptions { CustomRatios = ratios }))),
                problem
            );
        }

        private static TestCaseData Custom(string problem)
        {
            Func<MadeObjects, DspSourceAsset> create = made =>
            {
                SilentAsset asset = made.Track(ScriptableObject.CreateInstance<SilentAsset>());
                asset.Reason = problem;
                return asset;
            };
            return new TestCaseData(create, problem);
        }

        [TestCaseSource(nameof(AssetsThatCreateNoSource))]
        public void AGraphNamesTheNodeAndTheReasonInOneProblem(Func<MadeObjects, DspSourceAsset> create, string problem)
        {
            using MadeObjects made = new();
            DspSourceAsset asset = create(made);
            Assert.That(asset.CreateSource() == null, Is.True);
            Assert.That(asset.Problem, Is.EqualTo(problem));

            // The knob, its override, the initial value and the edge all need the source, so none of them can be checked.
            DspGraphAsset drums = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[] { DspGraphNode.ForSource("seq", asset), new DspGraphNode("out", null) },
                        Edges = new[] { new DspGraphEdge("seq", "out") },
                        OutputNode = "out",
                        ExposedKnobs = new[] { new DspExposedKnob("level", new("seq", "gain"), 0.5f, 0f, 1f) },
                    }
                )
            );
            drums.SetInitialParameters(new List<SfxRenderKnob> { new(new("seq", "gain"), 0.25f) });
            DspGraphAsset song = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions { Nodes = new[] { DspGraphNode.ForModule("drums", drums, new[] { new DspKnobValue("level", 0.75f) }) }, OutputNode = "drums" }
                )
            );
            string reason = string.IsNullOrEmpty(problem) ? string.Empty : " " + problem;
            Assert.That(drums.FindProblems(), Is.EqualTo(new[] { $"Source node \"seq\" failed to create a source instance.{reason}" }));
            Assert.That(song.FindProblems(), Is.EqualTo(new[] { $"Source node \"drums/seq\" failed to create a source instance.{reason}" }));

            Assert.That(DspGraphJson.TryExport(drums.ToModuleDefinition(), out _, out IReadOnlyList<DspGraphJsonError> errors), Is.False);
            Assert.That(errors, Is.EqualTo(new[] { new DspGraphJsonError("seq", string.IsNullOrEmpty(problem) ? "Source factory returned null." : problem) }));
        }

        [Test]
        public void AKnobOfAMissingNodeIsStillAProblemBesideASourceThatFails()
        {
            using MadeObjects made = new();
            DspStepSequencerAsset sequencer = made.Track(DspStepSequencerAsset.Create(new DspStepSequencerOptions { Pattern = "1 x" }));
            DspGraphAsset graph = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[] { DspGraphNode.ForSource("seq", sequencer) },
                        OutputNode = "seq",
                        ExposedKnobs = new[] { new DspExposedKnob("level", new("seq2", "gain"), 0.5f, 0f, 1f), new DspExposedKnob("tone", new("seq/pad", "gain"), 0.5f, 0f, 1f) },
                    }
                )
            );

            Assert.That(
                graph.FindProblems(),
                Is.EqualTo(
                    new[]
                    {
                        "Source node \"seq\" failed to create a source instance. Step 2 of 2, \"x\", is not a finite number.",
                        "Exposed knob \"level\" targets node \"seq2\", which does not exist.",
                        "Exposed knob \"tone\" targets node \"seq/pad\", which does not exist.",
                    }
                )
            );
        }

        [Test]
        public void AKnobIsCheckedOnTheSourceThatPlaysWhenOneThatFailsHasTheSamePath()
        {
            using MadeObjects made = new();
            DspStepSequencerAsset plays = made.Track(DspStepSequencerAsset.Create(new DspStepSequencerOptions { Pattern = "1" }));
            DspStepSequencerAsset fails = made.Track(DspStepSequencerAsset.Create(new DspStepSequencerOptions { Pattern = "1 x" }));
            DspGraphAsset drums = made.Track(DspGraphAsset.Create(new DspGraphOptions { Nodes = new[] { DspGraphNode.ForSource("seq", plays) }, OutputNode = "seq" }));
            DspGraphAsset graph = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[] { DspGraphNode.ForModule("drums", drums), DspGraphNode.ForSource("drums/seq", fails) },
                        OutputNode = "drums",
                        ExposedKnobs = new[] { new DspExposedKnob("level", new("drums/seq", "loudness"), 0.5f, 0f, 1f) },
                    }
                )
            );

            Assert.That(
                graph.FindProblems(),
                Is.EqualTo(
                    new[]
                    {
                        "Source node \"drums/seq\" failed to create a source instance. Step 2 of 2, \"x\", is not a finite number.",
                        "Exposed knob \"level\" targets parameter \"loudness\" on \"drums/seq\", which does not exist.",
                    }
                )
            );
        }

        [Test]
        public void ASourceThatIsDestroyedAfterTheDefinitionIsMadeIsStillReported()
        {
            using MadeObjects made = new();
            SilentAsset asset = made.Track(ScriptableObject.CreateInstance<SilentAsset>());
            asset.Reason = "Choose a wavetable.";
            DspModuleDefinition definition = made.Track(DspGraphAsset.Create(new DspGraphOptions { Nodes = new[] { DspGraphNode.ForSource("seq", asset) }, OutputNode = "seq" }))
                .ToModuleDefinition();
            made.DestroyNow(asset);

            Assert.That(DspModuleFlattener.FindProblems(definition), Is.EqualTo(new[] { "Source node \"seq\" failed to create a source instance." }));
        }

        [TestCaseSource(nameof(SourceAssetTypes))]
        public void AnAssetFromTheCreateMenuCreatesASourceAndHasNoProblem(Type type)
        {
            using MadeObjects made = new();
            DspSourceAsset asset = made.Track((DspSourceAsset)ScriptableObject.CreateInstance(type));

            Assert.That(asset.CreateSource() != null, Is.True);
            Assert.That(asset.Problem, Is.Empty);
        }

        /// <summary>A game's own source asset with settings that cannot play.</summary>
        private sealed class SilentAsset : DspSourceAsset
        {
            public override string Problem => Reason;

            public string Reason { get; set; }

            public override string Describe()
            {
                return "Silent source";
            }

            public override DspSource CreateSource()
            {
                return null;
            }
        }
    }
}
