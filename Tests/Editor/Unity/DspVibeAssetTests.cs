namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System;
    using System.Collections.Generic;
    using NUnit.Framework;
    using WallstopStudios.DxAudio.Editor;

    public sealed class DspVibeAssetTests
    {
        private static DspGraphAsset CreatePluckGraph(MadeObjects made)
        {
            DspKarplusStringAsset pluck = made.Track(
                DspKarplusStringAsset.Create(
                    new DspKarplusStringOptions
                    {
                        FrequencyHz = 220f,
                        Damping = 0.3f,
                        DecaySeconds = 0.4f,
                        Velocity = 0.7f,
                    }
                )
            );
            DspFilterAsset filter = made.Track(DspFilterAsset.Create(new DspFilterOptions { FrequencyHz = 3200f, Quality = 0.8f }));
            DspChainAsset toneChain = made.Track(DspChainAsset.Create(new(filter)));

            DspGraphNode[] nodes = { DspGraphNode.ForSource("pluck", pluck), new DspGraphNode("tone", toneChain) };
            DspGraphEdge[] edges = { new DspGraphEdge("pluck", "tone") };
            DspExposedKnob[] knobs =
            {
                new("pitch", new("pluck", "frequencyHz"), 220f, 100f, 600f),
                new("damping", new("pluck", "damping"), 0.3f, 0.1f, 0.75f),
                new("cutoff", new("tone", "frequencyHz"), 3200f, 600f, 8000f),
                new("velocity", new("pluck", "velocity"), 0.7f, 0.2f, 0.85f),
            };

            return made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = nodes,
                        Edges = edges,
                        OutputNode = "tone",
                        ExposedKnobs = knobs,
                    }
                )
            );
        }

        [Test]
        public void VibeAssetGeneratesDiverseCandidatesAndCapturesPlayableVariant()
        {
            using MadeObjects made = new();
            DspGraphAsset template = CreatePluckGraph(made);
            DspKnobRange[] ranges =
            {
                new("pluck", "pitch", 140f, 440f, DspKnobRangeShape.Centered),
                new("pluck", "damping", 0.15f, 0.65f, DspKnobRangeShape.LowBiased),
                new("tone", "cutoff", 1000f, 6000f, DspKnobRangeShape.Uniform),
            };
            DspKnobLock[] locks = { new("pluck", "velocity", 0.65f) };

            DspVibeAsset vibe = made.Track(
                DspVibeAsset.Create(
                    new DspVibeOptions
                    {
                        Template = template,
                        Ranges = ranges,
                        Locks = locks,
                        RenderSeconds = 0.35f,
                        Candidates = 12,
                    }
                )
            );

            IReadOnlyList<string> problems = vibe.FindProblems();
            Assert.That(problems.Count, Is.EqualTo(0));

            bool generated = vibe.TryGenerate(DspVibeAmount.Roll, 20261202UL, 4, out DspVibeBatchResult batch, out string genError);
            Assert.That(generated, Is.True, genError);
            Assert.That(batch.TotalEvaluated, Is.EqualTo(12));
            Assert.That(batch.AcceptedCount, Is.EqualTo(12));
            Assert.That(0 < batch.Selected.Count && batch.Selected.Count <= 4, Is.True);

            DspVibeCandidate chosen = batch.Selected[0];
            bool captured = vibe.TryCaptureVariant(chosen, out SfxVariant variant, out string captureError);
            Assert.That(captured, Is.True, captureError);
            Assert.That(variant != null, Is.True);
            Assert.That(variant.Recipe != null, Is.True);
            Assert.That(variant.Recipe.CanRender, Is.True);
            Assert.That(variant.Recipe.ResolvedSampleRate, Is.EqualTo(chosen.SampleRate));
            Assert.That(variant.Recipe.ResolvedChannels, Is.EqualTo(chosen.Channels));
            Assert.That(variant.Recipe.LengthSeconds, Is.EqualTo(chosen.RenderSeconds).Within(1e-6f));

            bool rendered = DspClipSink.TryRenderPcm(variant.Recipe, out float[] pcm, out int frames, out int channels, out int sampleRate, out string renderError);
            Assert.That(rendered, Is.True, renderError);
            Assert.That(0 < frames, Is.True);

            DspVibeFeatures capturedFeatures = DspVibeGenerator.MeasureFeatures(pcm, sampleRate, channels);
            Assert.That(capturedFeatures, Is.EqualTo(chosen.Features));

            Assert.That(vibe.TryCaptureVariant(chosen, out SfxVariant stereo, out string stereoError, sampleRate: 16_000, channels: 2), Is.True, stereoError);
            Assert.That(stereo.Recipe.SampleRate, Is.EqualTo(16_000));
            Assert.That(stereo.Recipe.Channels, Is.EqualTo(2));
        }

        [Test]
        public void VibeAssetFindProblemsReportsMissingTemplateAndInvalidKnob()
        {
            using MadeObjects made = new();
            DspVibeAsset emptyVibe = made.Track(DspVibeAsset.Create(new DspVibeOptions()));
            Assert.That(0 < emptyVibe.FindProblems().Count, Is.True);

            DspGraphAsset template = CreatePluckGraph(made);
            DspVibeAsset badKnobVibe = made.Track(
                DspVibeAsset.Create(new DspVibeOptions { Template = template, Ranges = new[] { new DspKnobRange("pluck", "nonexistent", 0f, 1f) } })
            );
            IReadOnlyList<string> problems = badKnobVibe.FindProblems();
            Assert.That(0 < problems.Count, Is.True);
            Assert.That(problems[0], Does.Contain("nonexistent"));

            List<DxAudioValidation.Finding> findings = DxAudioValidation.FindAsset(badKnobVibe);
            Assert.That(0 < findings.Count, Is.True);
            Assert.That(findings[0].Message, Does.Contain("nonexistent"));
        }

        [Test]
        public void AVibeGivesItsDefinitionEachSetting()
        {
            using MadeObjects made = new();
            DspKnobRange[] ranges = { new("pluck", "pitch", 140f, 440f) };
            DspKnobLock[] locks = { new("pluck", "velocity", 0.65f) };
            DspVibeQualityGate gate = new(-50f, -2f, 0.02f, 0.9f, 1f, false);
            DspVibeAsset vibe = made.Track(
                DspVibeAsset.Create(
                    new DspVibeOptions
                    {
                        Template = CreatePluckGraph(made),
                        Ranges = ranges,
                        Locks = locks,
                        RenderSeconds = 0.35f,
                        Candidates = 12,
                        GridAxisX = DspVibeFeatureAxis.CrestDecibels,
                        GridAxisY = DspVibeFeatureAxis.AttackSeconds,
                        GridResolution = 3,
                        QualityGate = gate,
                    }
                )
            );
            vibe.name = "Plucks";
            DspVibeFeatures reference = new(new AudioLevelSummary(), 900f, true, 0.2f, true, 0.4f, true, 0.01f, true);

            Assert.That(
                vibe.TryCreateDefinition(out DspVibeDefinition definition, out string error, sampleRate: 16_000, channels: 2, referenceFeatures: reference),
                Is.True,
                error
            );
            Assert.That(definition.Name, Is.EqualTo("Plucks"));
            Assert.That(definition.Template.ExposedKnobs, Is.EqualTo(vibe.Template.ExposedKnobs));
            Assert.That(definition.Ranges, Is.EqualTo(ranges));
            Assert.That(definition.Locks, Is.EqualTo(locks));
            Assert.That(definition.RenderSeconds, Is.EqualTo(0.35f));
            Assert.That(definition.SampleRate, Is.EqualTo(16_000));
            Assert.That(definition.Channels, Is.EqualTo(2));
            Assert.That(definition.CandidateCount, Is.EqualTo(12));
            Assert.That(definition.GridAxisX, Is.EqualTo(DspVibeFeatureAxis.CrestDecibels));
            Assert.That(definition.GridAxisY, Is.EqualTo(DspVibeFeatureAxis.AttackSeconds));
            Assert.That(definition.GridResolution, Is.EqualTo(3));
            Assert.That(definition.QualityGate, Is.EqualTo(gate));
            Assert.That(definition.HasReferenceFeatures, Is.True);
            Assert.That(definition.ReferenceFeatures, Is.EqualTo(reference));
        }

        [Test]
        public void AVibeListsEachProblemOfItsTemplateOnce()
        {
            using MadeObjects made = new();
            DspGraphNode osc = DspGraphNode.ForSource("osc", made.Track(DspPolyBlepOscillatorAsset.Create(new DspPolyBlepOscillatorOptions())));
            DspGraphNode tone = new("tone", null);
            DspGraphOptions plays = new()
            {
                Nodes = new[] { osc, tone },
                Edges = new[] { new DspGraphEdge(osc, tone) },
                OutputNode = tone,
                ExposedKnobs = new[] { new DspExposedKnob("pitch", new(osc, "frequencyHz"), 220f, 40f, 880f) },
            };
            const string BadVibe = "Vibe candidate count must be between 1 and 256.";
            (DspGraphOptions Template, string[] Problems)[] cases =
            {
                (plays, Array.Empty<string>()),
                (
                    plays.WithExposedKnobs(new[] { new DspExposedKnob("pitch", new("ghost", "frequencyHz"), 220f, 40f, 880f) }),
                    new[] { "Template graph: Exposed knob \"pitch\" targets node \"ghost\", which does not exist." }
                ),
                (
                    plays.WithOutputNode("nowhere").WithExposedKnobs(new[] { new DspExposedKnob("pitch", new(osc, "nothing"), 220f, 40f, 880f) }),
                    new[]
                    {
                        "Template graph: The output node \"nowhere\" is no node in this graph.",
                        "Template graph: Exposed knob \"pitch\" targets parameter \"nothing\" on \"osc\", which does not exist.",
                    }
                ),
                (
                    new DspGraphOptions
                    {
                        Nodes = new[] { tone },
                        InputNode = tone,
                        OutputNode = tone,
                    },
                    new[] { "Template graph must contain at least one source node." }
                ),
            };

            foreach ((DspGraphOptions template, string[] problems) in cases)
            {
                DspVibeOptions options = new() { Template = made.Track(DspGraphAsset.Create(template)) };
                DspVibeAsset vibe = made.Track(DspVibeAsset.Create(options));
                Assert.That(vibe.FindProblems(), Is.EqualTo(problems));
                Assert.That(vibe.TryCreateDefinition(out _, out string error), Is.EqualTo(problems.Length == 0), error);

                DspVibeAsset badVibe = made.Track(DspVibeAsset.Create(options.WithCandidates(0)));
                List<string> both = new() { BadVibe };
                both.AddRange(problems);
                Assert.That(badVibe.FindProblems(), Is.EqualTo(both));
            }
        }

        [Test]
        public void TwoVibeOptionsDifferByTheirTemplate()
        {
            using MadeObjects made = new();
            DspGraphAsset template = made.Track(DspGraphAsset.Create(new DspGraphOptions()));
            DspVibeOptions options = DspVibeOptions.Default.WithTemplate(template);
            Assert.That(options.Template == template, Is.True);
            Assert.That(options, Is.EqualTo(new DspVibeOptions { Template = template }));
            Assert.That(options, Is.Not.EqualTo(DspVibeOptions.Default));
            Assert.That(options, Is.Not.EqualTo(options.WithTemplate(made.Track(DspGraphAsset.Create(new DspGraphOptions())))));
            Assert.That(options.GetHashCode(), Is.Not.EqualTo(DspVibeOptions.Default.GetHashCode()));

            made.DestroyNow(template);
            Assert.That(options, Is.EqualTo(DspVibeOptions.Default), "Unity's == treats the destroyed template as null");
            Assert.That(options.GetHashCode(), Is.EqualTo(DspVibeOptions.Default.GetHashCode()));
        }
    }
}
