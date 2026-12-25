namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System;
    using System.Reflection;
    using NUnit.Framework;
    using WallstopStudios.DxAudio;

    [TestFixture]
    public sealed class DspEnvelopeAssetTests
    {
        private const int SampleRate = SfxRenderRecipe.DefaultSampleRate;

        private static readonly DspEnvelopeOptions Flat = new()
        {
            AttackSeconds = 0f,
            DecaySeconds = 0f,
            SustainLevel = 0.5f,
            ReleaseSeconds = 0.1f,
            Curve = DspEnvelopeCurve.Linear,
        };

        private static float[] Render(DspGraphAsset graph, params SfxRenderKnob[] knobs)
        {
            SfxRenderRecipe recipe = new(graph, lengthSeconds: 0.5f, knobs: knobs);
            Assert.That(DspClipSink.TryRenderPcm(recipe, out float[] samples, out _, out _, out _, out string error), Is.True, error);
            return samples;
        }

        [TestCase(DspPortKind.Audio, typeof(DspEnvelope), "audio, ")]
        [TestCase(DspPortKind.Control, typeof(DspControlEnvelope), "control, ")]
        [TestCase((DspPortKind)99, typeof(DspEnvelope), "audio, ")]
        public void TheOutputPicksTheSource(DspPortKind output, Type expected, string described)
        {
            using MadeObjects made = new();
            DspEnvelopeAsset asset = made.Track(DspEnvelopeAsset.Create(Flat.WithOutput(output)));
            DspSource source = asset.CreateSource();
            Assert.That(source.GetType(), Is.EqualTo(expected));
            Assert.That(asset.Output, Is.EqualTo(source.OutputKind));
            Assert.That(asset.Describe(), Does.StartWith(described));
        }

        [Test]
        public void AFileWithNoOutputGivesAudio()
        {
            using MadeObjects made = new();
            DspEnvelopeAsset asset = made.Track(DspEnvelopeAsset.Create(Flat.WithOutput(DspPortKind.Control)));
            FieldInfo saved = typeof(DspEnvelopeAsset).GetField("_output", BindingFlags.Instance | BindingFlags.NonPublic);
            saved.SetValue(asset, default(DspPortKind));
            Assert.That(asset.Output, Is.EqualTo(DspPortKind.Audio));
            Assert.That(asset.CreateSource().OutputKind, Is.EqualTo(DspPortKind.Audio));
        }

        [Test]
        public void AClipPlaysAnEnvelopeOnceUnlessItsGateSaysOtherwise()
        {
            using MadeObjects made = new();
            DspEnvelopeAsset envelope = made.Track(DspEnvelopeAsset.Create(Flat));
            DspGraphAsset graph = made.Track(DspGraphAsset.Create(new() { Nodes = new[] { DspGraphNode.ForSource("envelope", envelope) }, OutputNode = "envelope" }));

            float[] once = Render(graph);
            Assert.That(once[0], Is.EqualTo(0.5f));
            Assert.That(once[SampleRate / 20], Is.EqualTo(0.25f).Within(0.001f), "in the middle of the release");
            Assert.That(once[once.Length - 1], Is.Zero);

            Assert.That(Render(graph, new SfxRenderKnob(new("envelope", "gate"), 1f)), Is.All.EqualTo(0.5f));
            Assert.That(Render(graph, new SfxRenderKnob(new("envelope", "gate"), 0f)), Is.All.Zero);

            // A looped clip starts after a silent end of the warm-up, so only a second trigger makes its first frame loud.
            DspGraphAsset loop = made.Track(
                DspGraphAsset.Create(
                    new()
                    {
                        Nodes = new[] { DspGraphNode.ForSource("envelope", envelope) },
                        OutputNode = "envelope",
                        LoopLength = DspLoopLength.FromSeconds(0.5f),
                    }
                )
            );
            Assert.That(Render(loop), Is.EqualTo(once));
        }

        [Test]
        public void AClipNamesAKnobThatItsGraphDoesNotHave()
        {
            using MadeObjects made = new();
            DspEnvelopeAsset envelope = made.Track(DspEnvelopeAsset.Create(Flat));
            DspGraphAsset graph = made.Track(DspGraphAsset.Create(new() { Nodes = new[] { DspGraphNode.ForSource("envelope", envelope) }, OutputNode = "envelope" }));
            SfxRenderRecipe recipe = new(graph, knobs: new[] { new SfxRenderKnob(new("envelope", "velocity"), 1f) });
            Assert.That(DspClipSink.TryRenderPcm(recipe, out _, out _, out _, out _, out string error), Is.False);
            Assert.That(error, Does.Contain("'envelope.velocity'"));
        }

        [Test]
        public void AClockWirePlaysTheEnvelopeOnEachBeatOfAClip()
        {
            using MadeObjects made = new();
            DspEnvelopeAsset envelope = made.Track(DspEnvelopeAsset.Create(Flat.WithReleaseSeconds(0f)));
            DspClockAsset clock = made.Track(DspClockAsset.Create(new() { SecondsPerPulse = 0.1f, PulseWidth = 0.5f }));
            DspGraphAsset graph = made.Track(
                DspGraphAsset.Create(
                    new()
                    {
                        Nodes = new[] { DspGraphNode.ForSource("clock", clock), DspGraphNode.ForSource("envelope", envelope) },
                        Edges = new[] { DspGraphEdge.ForModulation("clock", new("envelope", "gate")) },
                        OutputNode = "envelope",
                    }
                )
            );
            float[] samples = Render(graph);
            int period = SampleRate / 10;
            int count = samples.Length;
            for (int frame = 0; frame < count; ++frame)
            {
                Assert.That(samples[frame], Is.EqualTo(frame % period < period / 2 ? 0.5f : 0f), $"frame {frame}");
            }
        }
    }
}
