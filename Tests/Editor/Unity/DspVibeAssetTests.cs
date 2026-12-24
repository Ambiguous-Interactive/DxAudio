namespace WallstopStudios.DxAudio.Tests.Editor
{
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
            DspChainAsset toneChain = made.Track(DspChainAsset.Create(new DspEffectAsset[] { filter }));

            DspGraphNode[] nodes = { DspGraphNode.ForSource("pluck", pluck), new DspGraphNode("tone", toneChain) };
            DspGraphEdge[] edges = { new DspGraphEdge("pluck", "tone") };
            DspExposedKnob[] knobs =
            {
                new("pitch", "pluck", "frequencyHz", 220f, 100f, 600f),
                new("damping", "pluck", "damping", 0.3f, 0.1f, 0.75f),
                new("cutoff", "tone", "frequencyHz", 3200f, 600f, 8000f),
                new("velocity", "pluck", "velocity", 0.7f, 0.2f, 0.85f),
            };

            return made.Track(DspGraphAsset.CreateSourceGraph(nodes, edges, "tone", knobs));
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

            DspVibeAsset vibe = made.Track(DspVibeAsset.Create(template, ranges, locks, renderSeconds: 0.35f, candidates: 12));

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
        }

        [Test]
        public void VibeAssetFindProblemsReportsMissingTemplateAndInvalidKnob()
        {
            using MadeObjects made = new();
            DspVibeAsset emptyVibe = made.Track(DspVibeAsset.Create(null, null));
            Assert.That(0 < emptyVibe.FindProblems().Count, Is.True);

            DspGraphAsset template = CreatePluckGraph(made);
            DspVibeAsset badKnobVibe = made.Track(DspVibeAsset.Create(template, new[] { new DspKnobRange("pluck", "nonexistent", 0f, 1f) }));
            IReadOnlyList<string> problems = badKnobVibe.FindProblems();
            Assert.That(0 < problems.Count, Is.True);
            Assert.That(problems[0], Does.Contain("nonexistent"));

            List<DxAudioValidation.Finding> findings = DxAudioValidation.FindAsset(badKnobVibe);
            Assert.That(0 < findings.Count, Is.True);
            Assert.That(findings[0].Message, Does.Contain("nonexistent"));
        }
    }
}
