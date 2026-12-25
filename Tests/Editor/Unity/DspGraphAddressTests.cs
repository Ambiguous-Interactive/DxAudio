namespace WallstopStudios.DxAudio.Tests.Editor
{
    using NUnit.Framework;
    using WallstopStudios.DxAudio.Editor;

    /// <summary>Checks that graph assets take nodes and addresses, and save the same data as they do from names.</summary>
    public sealed class DspGraphAddressTests
    {
        [Test]
        public void AGraphWiredFromItsNodesSavesTheSameDataAsOneWiredFromNames()
        {
            using MadeObjects made = new();
            DspGraphNode clock = new("clock", null);
            DspGraphNode tone = new("tone", null);
            DspGraphNode[] nodes = { clock, tone };
            DspGraphAsset fromNodes = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = nodes,
                        Edges = new[]
                        {
                            new DspGraphEdge(clock, tone),
                            DspGraphEdge.ForModulation(clock, new(tone, "gain", 1), 0.5f, 0.25f),
                            DspGraphEdge.ForModulation(clock, new(tone, "pan")),
                        },
                        InputNode = clock.Name,
                        OutputNode = tone.Name,
                    }
                )
            );
            DspGraphAsset fromNames = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = nodes,
                        Edges = new[]
                        {
                            new DspGraphEdge("clock", "tone"),
                            DspGraphEdge.ForModulation("clock", new("tone", "1.gain"), 0.5f, 0.25f),
                            DspGraphEdge.ForModulation("clock", new("tone", "pan")),
                        },
                        InputNode = "clock",
                        OutputNode = "tone",
                    }
                )
            );

            Assert.That(DspAssetBaker.ComputeGraphHash(fromNodes), Is.EqualTo(DspAssetBaker.ComputeGraphHash(fromNames)));
            Assert.That(fromNodes.IndexOfNode(tone), Is.EqualTo(1));
            Assert.That(fromNodes.IndexOfNode("tone"), Is.EqualTo(1));
            Assert.That(fromNodes.IndexOfNode((DspGraphNode)null), Is.EqualTo(-1));

            DspGraphEdge effect = fromNames.Edges[1];
            Assert.That(effect.IsModulation, Is.True);
            Assert.That((effect.From, effect.To, effect.ParameterKey, effect.TargetEffectIndex), Is.EqualTo(("clock", "tone", "gain", 1)));
            Assert.That((effect.Attenuator, effect.Offset), Is.EqualTo((0.5f, 0.25f)));
            Assert.That(fromNames.Edges[2].TargetEffectIndex, Is.EqualTo(-1), "The edge finds the effect by its key.");
        }

        [TestCase("gain", null, "gain")]
        [TestCase("gain", 1, "1.gain")]
        [TestCase("1.gain", null, "1.gain")]
        [TestCase("01.gain", null, "01.gain")]
        [TestCase(null, null, "")]
        public void ASavedKnobKeepsTheTextOfItsAddress(string key, int? effect, string saved)
        {
            DspParameterAddress address = new("tone", key, effect);
            SfxRenderKnob knob = new(address, 0.5f);
            SfxRenderKnobRange range = new(address, 0.25f, 0.75f);

            Assert.That((knob.NodePath, knob.ParameterKey, knob.Value), Is.EqualTo(("tone", saved, 0.5f)));
            Assert.That((range.NodePath, range.ParameterKey, range.MinimumValue, range.MaximumValue), Is.EqualTo(("tone", saved, 0.25f, 0.75f)));
            Assert.That(knob.Address, Is.EqualTo(address));
            Assert.That(range.Address, Is.EqualTo(address));
        }
    }
}
