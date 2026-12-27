namespace WallstopStudios.DxAudio.Tests
{
    using System;
    using System.Collections.Generic;
    using System.Reflection;
    using NUnit.Framework;
    using UnityEngine;
    using WallstopStudios.DxAudio.Editor;
    using WallstopStudios.DxAudio.Tests.Editor;

    [TestFixture]
    public sealed class DspGraphJsonUnityTests
    {
        private const int SampleRate = 48_000;
        private const int Channels = 2;
        private const int RenderFrames = 2_048;
        private const ulong TestSeed = 0x7711_8822_9933_AA44UL;

        private readonly List<UnityEngine.Object> _created = new();

        private static float[] RenderAsset(DspGraphAsset asset)
        {
            Assert.That(asset.TryCreateGraph(out DspGraph graph, out int inputNode, out int outputNode), Is.True);
            Assert.That(graph.TryPrepare(SampleRate, 256, Channels, inputNode, outputNode), Is.True);

            DspRenderer renderer = new();
            Assert.That(renderer.TryPrepare(graph, SampleRate, 256, Channels, TestSeed, RenderFrames), Is.True);
            float[] output = new float[RenderFrames * Channels];
            Assert.That(renderer.Render(RenderFrames, output, 0), Is.EqualTo(RenderFrames));
            return output;
        }

        [TearDown]
        public void TearDown()
        {
            for (int index = _created.Count - 1; 0 <= index; --index)
            {
                UnityEngine.Object obj = _created[index];
                if (obj != null)
                {
                    UnityEngine.Object.DestroyImmediate(obj);
                }
            }

            _created.Clear();
        }

        [Test]
        public void ExportAndImportDspGraphAssetRendersBitIdenticalAudio()
        {
            DspPolyBlepOscillatorAsset osc = Track(
                DspPolyBlepOscillatorAsset.Create(
                    new DspPolyBlepOscillatorOptions
                    {
                        Waveform = DspWaveform.Square,
                        FrequencyHz = 220f,
                        Gain = 0.7f,
                    }
                )
            );
            DspToneBankAsset pad = Track(
                DspToneBankAsset.Create(
                    new DspToneBankOptions(new DspTone[] { new DspTone(1f, 0.8f), new DspTone(1.5f, 0.4f) })
                        .WithWaveform(DspWaveform.Pulse)
                        .WithBaseFrequencyHz(147f)
                        .WithPulseWidth(0.2f)
                        .WithGain(0.6f)
                        .WithDetuneCents(7f)
                        .WithDriftDepth(0.5f)
                        .WithDriftSeconds(3f)
                        .WithStereoWidth(0.75f)
                )
            );
            DspFilterAsset filter = Track(
                DspFilterAsset.Create(
                    new DspFilterOptions
                    {
                        FrequencyHz = 1_100f,
                        Quality = 1.1f,
                        PeakDecibels = 0f,
                    }
                )
            );
            DspDelayAsset delay = Track(
                DspDelayAsset.Create(
                    new DspDelayOptions
                    {
                        DelaySeconds = 0.012f,
                        Feedback = 0.3f,
                        EchoLevel = 0.45f,
                    }
                )
            );
            DspChainAsset chain = Track(DspChainAsset.Create(new(filter, delay)));

            DspGraphAsset original = Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new DspGraphNode[] { DspGraphNode.ForSource("osc", osc), DspGraphNode.ForSource("pad", pad), new DspGraphNode("fx", chain) },
                        Edges = new DspGraphEdge[] { new DspGraphEdge("osc", "fx"), new DspGraphEdge("pad", "fx") },
                        OutputNode = "fx",
                        ExposedKnobs = new DspExposedKnob[] { new DspExposedKnob("cutoff", new("fx", "0.frequencyHz"), 1_100f, 80f, 12_000f) },
                        LoopLength = DspLoopLength.FromBars(1, 120f),
                    }
                )
            );
            original.name = "UnityRoundTripGraph";

            Assert.That(DspGraphJsonEditor.TryExport(original, out string json, out IReadOnlyList<DspGraphJsonError> exportErrors), Is.True);
            Assert.That(exportErrors, Is.Empty);
            Assert.That(json, Does.Contain("\"format\": \"dxaudio-graph\""));
            Assert.That(json, Does.Contain("\"version\": 1"));

            Assert.That(DspGraphJsonEditor.TryImport(json, out DspGraphAsset imported, out IReadOnlyList<DspGraphJsonError> importErrors), Is.True);
            Assert.That(importErrors, Is.Empty);
            Assert.That(imported != null, Is.True);
            TrackGraphAndSubAssets(imported);

            Assert.That(imported.LoopLength, Is.EqualTo(original.LoopLength));
            Assert.That(imported.ExposedKnobs.Count, Is.EqualTo(1));

            float[] expected = RenderAsset(original);
            float[] actual = RenderAsset(imported);
            Assert.That(actual, Is.EqualTo(expected));
        }

        [Test]
        public void ExportAndImportKeepTheEndsOfAGraphThatTakesASignal()
        {
            DspGraphNode enter = new("enter", null);
            DspGraphNode leave = new("leave", null);
            DspGraphAsset original = Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[] { enter, leave },
                        Edges = new[] { new DspGraphEdge(enter, leave) },
                        InputNode = enter,
                        OutputNode = leave,
                    }
                )
            );

            Assert.That(
                DspGraphJsonEditor.TryExport(original, out string json, out IReadOnlyList<DspGraphJsonError> exportErrors),
                Is.True,
                DspGraphJsonEditor.FormatErrors(exportErrors)
            );
            Assert.That(
                DspGraphJsonEditor.TryImport(json, out DspGraphAsset imported, out IReadOnlyList<DspGraphJsonError> errors),
                Is.True,
                DspGraphJsonEditor.FormatErrors(errors)
            );
            TrackGraphAndSubAssets(imported);
            Assert.That(imported.InputNode, Is.EqualTo("enter"));
            Assert.That(imported.OutputNode, Is.EqualTo("leave"));
            Assert.That(imported.FindProblems(), Is.Empty);
        }

        [Test]
        public void ExportAndImportModuleAssetPreservesReferenceAndRendersIdentically()
        {
            DspPolyBlepOscillatorAsset osc = Track(DspPolyBlepOscillatorAsset.Create(new DspPolyBlepOscillatorOptions { FrequencyHz = 110f, Gain = 0.6f }));
            DspGraphAsset moduleAsset = Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new DspGraphNode[] { DspGraphNode.ForSource("osc", osc) },
                        OutputNode = "osc",
                        ExposedKnobs = new DspExposedKnob[] { new DspExposedKnob("freq", new("osc", "frequencyHz"), 110f, 40f, 880f) },
                    }
                )
            );
            moduleAsset.name = "BassVoiceModule";

            DspGraphAsset parent = Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new DspGraphNode[]
                        {
                            DspGraphNode.ForModule("sub", moduleAsset, new DspKnobValue[] { new DspKnobValue("freq", 164.8f) }),
                            new DspGraphNode("out", null),
                        },
                        Edges = new DspGraphEdge[] { new DspGraphEdge("sub", "out") },
                        OutputNode = "out",
                    }
                )
            );
            parent.name = "ParentWithModule";

            Assert.That(DspGraphJsonEditor.TryExport(parent, out string json, out IReadOnlyList<DspGraphJsonError> exportErrors), Is.True);
            Assert.That(exportErrors, Is.Empty);
            Assert.That(json, Does.Contain("\"module\": \"BassVoiceModule\""));

            Assert.That(
                DspGraphJsonEditor.TryImport(json, out DspGraphAsset imported, out IReadOnlyList<DspGraphJsonError> importErrors, id =>
                    string.Equals(id, "BassVoiceModule", StringComparison.Ordinal) ? moduleAsset : null
                ),
                Is.True
            );
            Assert.That(importErrors, Is.Empty);
            Assert.That(imported != null, Is.True);
            TrackGraphAndSubAssets(imported);

            float[] expected = RenderAsset(parent);
            float[] actual = RenderAsset(imported);
            Assert.That(actual, Is.EqualTo(expected));
        }

        [TestCaseSource(typeof(DspOptionsTests), nameof(DspOptionsTests.NodeOptionsTypes))]
        public void AnExportAndImportKeepEverySettingOfASourceOrAnEffect(Type optionsType)
        {
            ScriptableObject original = Track(AssetCreateTests.Create(DspOptionsTests.ChangedOptions(optionsType)));
            DspSourceAsset source = original as DspSourceAsset;
            DspGraphAsset graph = Track(
                source != null
                    ? DspGraphAsset.Create(new DspGraphOptions { Nodes = new[] { DspGraphNode.ForSource("node", source) }, OutputNode = "node" })
                    : DspGraphAsset.Create(
                        new DspGraphOptions
                        {
                            Nodes = new[] { new DspGraphNode("node", Track(DspChainAsset.Create(new((DspEffectAsset)original)))) },
                            InputNode = "node",
                            OutputNode = "node",
                        }
                    )
            );

            Assert.That(DspGraphJsonEditor.TryExport(graph, out string json, out IReadOnlyList<DspGraphJsonError> errors), Is.True, DspGraphJsonEditor.FormatErrors(errors));
            Assert.That(DspGraphJsonEditor.TryImport(json, out DspGraphAsset imported, out errors), Is.True, DspGraphJsonEditor.FormatErrors(errors));
            TrackGraphAndSubAssets(imported);

            ScriptableObject copy = source != null ? imported.Nodes[0].Source : (ScriptableObject)imported.Nodes[0].Chain.Effects[0];
            Assert.That(copy.GetType(), Is.EqualTo(original.GetType()));
            foreach (PropertyInfo setting in SettingValues.SettingsOf(DspOptionsTests.CreateNode(optionsType).GetType()))
            {
                PropertyInfo stored = original.GetType().GetProperty(setting.Name);
                Assert.That(stored.GetValue(copy), Is.EqualTo(stored.GetValue(original)), setting.Name);
            }
        }

        [TestCase("", "\"type\": \"source.resonator-bank\", \"properties\": {\"customRatios\": [1, 2.5], \"bowPressure\": 0.25, \"bowVelocity\": 0.75}")]
        [TestCase("a", "\"type\": \"chain\", \"effects\": [{\"type\": \"effect.resonator\", \"properties\": {\"customRatios\": [1, 2.5]}}]")]
        public void AnAssetKeepsTheCustomRatiosAndTheBowOfAnImport(string inputNode, string node)
        {
            string json =
                $"{{\"format\": \"dxaudio-graph\", \"version\": 1, \"name\": \"g\", \"inputNode\": \"{inputNode}\", \"outputNode\": \"a\", \"nodes\": [{{\"name\": \"a\", {node}}}], \"edges\": []}}";
            Assert.That(
                DspGraphJsonEditor.TryImport(json, out DspGraphAsset asset, out IReadOnlyList<DspGraphJsonError> errors),
                Is.True,
                errors.Count == 0 ? string.Empty : errors[0].Reason
            );
            Track(asset);
            if (asset.Nodes[0].Source is DspResonatorBankAsset bank)
            {
                Assert.That(bank.CustomRatios, Is.EqualTo(new float[] { 1f, 2.5f }));
                Assert.That(bank.BowPressure, Is.EqualTo(0.25f));
                Assert.That(bank.BowVelocity, Is.EqualTo(0.75f));
            }
            else
            {
                DspResonatorFilterAsset effect = (DspResonatorFilterAsset)asset.Nodes[0].Chain.Effects[0];
                Assert.That(effect.CustomRatios, Is.EqualTo(new float[] { 1f, 2.5f }));
            }
        }

        [Test]
        public void ImportIntoTargetRefusesInvalidJsonWithoutModifyingTarget()
        {
            DspPolyBlepOscillatorAsset osc = Track(DspPolyBlepOscillatorAsset.Create(new DspPolyBlepOscillatorOptions { FrequencyHz = 220f, Gain = 0.5f }));
            DspGraphAsset target = Track(DspGraphAsset.Create(new DspGraphOptions { Nodes = new DspGraphNode[] { DspGraphNode.ForSource("osc", osc) }, OutputNode = "osc" }));

            string badJson =
                "{\"format\": \"dxaudio-graph\", \"version\": 1, \"outputNode\": \"mystery\", \"nodes\": [{\"name\": \"mystery\", \"type\": \"source.unknown-synth\"}], \"edges\": []}";

            bool imported = DspGraphJsonEditor.TryImportInto(target, badJson, out IReadOnlyList<DspGraphJsonError> errors);
            Assert.That(imported, Is.False);
            Assert.That(errors, Is.Not.Empty);
            Assert.That(errors[0].NodeName, Is.EqualTo("mystery"));
            Assert.That(target.NodeCount, Is.EqualTo(1));
            Assert.That(target.Nodes[0].Name, Is.EqualTo("osc"));
        }

        [Test]
        public void RegistryDrivesSourceAssetCreationForEverySupportedSourceType()
        {
            IReadOnlyList<DspNodeDescriptor> sources = DspNodeRegistry.SourceNodes;
            int assetCount = 0;
            for (int index = 0; index < sources.Count; ++index)
            {
                DspNodeDescriptor descriptor = sources[index];
                if (!DspGraphJsonEditor.HasSourceAsset(descriptor.TypeId))
                {
                    continue;
                }

                Assert.That(DspGraphJsonEditor.TryCreateSourceAsset(descriptor.TypeId, out DspSourceAsset created), Is.True, descriptor.TypeId);
                Assert.That(created != null, Is.True);
                Track(created);
                DspSource runtime = created.CreateSource();
                Assert.That(runtime.GetType(), Is.EqualTo(descriptor.RuntimeType));
                ++assetCount;
            }

            Assert.That(assetCount, Is.EqualTo(17));
        }

        private T Track<T>(T obj)
            where T : UnityEngine.Object
        {
            if (obj != null)
            {
                _created.Add(obj);
            }

            return obj;
        }

        private void TrackGraphAndSubAssets(DspGraphAsset graph)
        {
            if (graph == null)
            {
                return;
            }

            Track(graph);
            IReadOnlyList<DspGraphNode> nodes = graph.Nodes;
            for (int index = 0; index < nodes.Count; ++index)
            {
                DspGraphNode node = nodes[index];
                if (node == null)
                {
                    continue;
                }

                if (node.Source != null)
                {
                    Track(node.Source);
                }

                if (node.Chain != null)
                {
                    Track(node.Chain);
                    IReadOnlyList<DspEffectAsset> effects = node.Chain.Effects;
                    for (int effectIndex = 0; effectIndex < effects.Count; ++effectIndex)
                    {
                        if (effects[effectIndex] != null)
                        {
                            Track(effects[effectIndex]);
                        }
                    }
                }
            }
        }
    }
}
