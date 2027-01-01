namespace WallstopStudios.DxAudio.Tests.Dsp
{
    using System;
    using System.Collections.Generic;
    using NUnit.Framework;

    /// <summary>The document that carries a flattened graph to an audio thread which shares no objects with the game.</summary>
    [TestFixture]
    public sealed class DspLiveGraphDocumentTests
    {
        private const int SampleRate = 48_000;
        private const int BlockFrames = 128;
        private const int Channels = 2;
        private const int RenderFrames = 96 * BlockFrames;

        private static (DspGraph Graph, DspModuleFlattenResult Flat) Flatten(DspModuleDefinition definition)
        {
            bool flattened = DspModuleFlattener.TryFlatten(definition, out DspGraph graph, out DspModuleFlattenResult result);
            Assert.That(flattened, Is.True, () => string.Join("\n", result.Problems));
            return (graph, result);
        }

        private static DspLiveGraphProducer Prepare(DspGraph graph, int inputNode, int outputNode)
        {
            DspLiveGraphProducer producer = new();
            Assert.That(producer.TryPrepare(graph, inputNode, outputNode, SampleRate, BlockFrames, Channels, 7UL, long.MaxValue, out string error), Is.True, () => error);
            return producer;
        }

        private static (DspGraph Graph, DspModuleFlattenResult Flat) Copy(DspGraph graph, DspModuleFlattenResult flat)
        {
            DspModuleDefinition definition = graph.ToFlatDefinition(flat.InputNode, flat.OutputNode);
            Assert.That(DspGraphJson.TryExport(definition, out string json, out IReadOnlyList<DspGraphJsonError> exportErrors), Is.True, () => exportErrors[0].ToString());
            Assert.That(DspGraphJson.TryImport(json, out DspModuleDefinition imported, out IReadOnlyList<DspGraphJsonError> errors), Is.True, () => errors[0].ToString());
            return Flatten(imported);
        }

        private static float[] Render(DspLiveGraphProducer producer, int frames)
        {
            float[] samples = new float[frames * Channels];
            float[] block = new float[BlockFrames * Channels];
            for (int frame = 0; frame < frames; frame += BlockFrames)
            {
                producer.Render(block, BlockFrames, Channels, frame);
                Array.Copy(block, 0, samples, frame * Channels, block.Length);
            }

            return samples;
        }

        private static (int Index, float Peak) FirstDifference(float[] expected, float[] actual)
        {
            float peak = 0f;
            int first = -1;
            int length = expected.Length;
            for (int index = 0; index < length; ++index)
            {
                peak = Math.Max(peak, Math.Abs(expected[index]));
                if (first < 0 && BitConverter.SingleToInt32Bits(expected[index]) != BitConverter.SingleToInt32Bits(actual[index]))
                {
                    first = index;
                }
            }

            return (first, peak);
        }

        private static DspModuleDefinition CreateChainStart()
        {
            return new DspModuleDefinition(
                "ChainStart",
                new[]
                {
                    DspModuleNodeDefinition.ForSource("osc", () => new DspPolyBlepOscillator()),
                    DspModuleNodeDefinition.ForSource("env", () => new DspControlEnvelope()),
                    DspModuleNodeDefinition.ForJunction("out"),
                },
                new[] { DspModuleEdgeDefinition.ForAudio("osc", "out"), DspModuleEdgeDefinition.ForModulation("env", new("osc", "gain")) },
                string.Empty,
                "out"
            )
            {
                InitialParameters = new[] { ("env", "gate", 1f) },
            };
        }

        [Test]
        public void RandomModuleTreesRenderTheSameBitsFromTheirDocument()
        {
            int audible = 0;
            int nested = 0;
            for (int seed = 0; seed < 60; ++seed)
            {
                DspModuleDefinition definition = RandomDspModules.Create(new Random(seed), seed % 3, "m" + seed);
                (DspGraph original, DspModuleFlattenResult flat) = Flatten(definition);
                (DspGraph source, DspModuleFlattenResult sourceFlat) = Flatten(definition);
                (DspGraph copy, DspModuleFlattenResult copyFlat) = Copy(source, sourceFlat);
                Assert.That(copyFlat.NodePaths, Is.EqualTo(flat.NodePaths), $"seed {seed}");

                float[] expected = Render(Prepare(original, flat.InputNode, flat.OutputNode), RenderFrames);
                float[] actual = Render(Prepare(copy, copyFlat.InputNode, copyFlat.OutputNode), RenderFrames);
                (int difference, float peak) = FirstDifference(expected, actual);
                Assert.That(difference, Is.EqualTo(-1), $"seed {seed}");
                audible += 0.001f < peak ? 1 : 0;
                nested += seed % 3 == 0 ? 0 : 1;
            }

            Assert.That(audible, Is.GreaterThan(30), "Most of the random graphs must make a sound, or the comparison shows nothing.");
            Assert.That(nested, Is.EqualTo(40));
        }

        [Test]
        public void TheDocumentKeepsAGateThatTheAssetHoldsOpen()
        {
            (DspGraph graph, DspModuleFlattenResult flat) = Flatten(CreateChainStart());
            DspModuleDefinition definition = graph.ToFlatDefinition(flat.InputNode, flat.OutputNode);

            Assert.That(definition.InitialParameters, Is.EqualTo(new[] { ("env", "gate", 1f) }));
        }

        [Test]
        public void AStartOnAnEffectKeepsItsPlaceInTheChain()
        {
            DspChain bells = new();
            bells.Add(new Bell());
            bells.Add(new Bell());
            DspModuleDefinition struck = new(
                "Struck",
                new[] { DspModuleNodeDefinition.ForSource("osc", () => new DspPolyBlepOscillator()), DspModuleNodeDefinition.ForChain("fx", () => bells) },
                new[] { DspModuleEdgeDefinition.ForAudio("osc", "fx") },
                string.Empty,
                "fx"
            )
            {
                InitialParameters = new[] { ("fx", "1.hit", 1f) },
            };
            (DspGraph graph, DspModuleFlattenResult flat) = Flatten(struck);
            DspModuleDefinition definition = graph.ToFlatDefinition(flat.InputNode, flat.OutputNode);

            Assert.That(definition.InitialParameters, Is.EqualTo(new[] { ("fx", "1.hit", 1f) }));
        }

        [Test]
        public void AGraphThatFollowsAClockStopsAtItsEnd()
        {
            (DspGraph graph, DspModuleFlattenResult flat) = Flatten(CreateChainStart());
            DspLiveGraphProducer producer = new();
            Assert.That(producer.TryPrepare(graph, flat.InputNode, flat.OutputNode, SampleRate, BlockFrames, Channels, 7UL, 1_000L, out string error), Is.True, () => error);

            producer.Renderer.FollowTo(5_000L);
            Assert.That(producer.RenderedFrames, Is.EqualTo(1_000L));
            Assert.That(producer.IsComplete, Is.True);
        }

        [Test]
        public void AGraphThatFollowsAClockAppliesTheSameEventsAsOneThatRenders()
        {
            (DspGraph graph, DspModuleFlattenResult flat) = Flatten(CreateChainStart());
            DspLiveGraphProducer producer = Prepare(graph, flat.InputNode, flat.OutputNode);
            DspParameterAddress pitch = new("osc", "frequencyHz");
            Assert.That(graph.TryGetSource(0, out DspSource oscillator), Is.True);
            Assert.That(producer.TryScheduleParameter(100L, pitch, 200f), Is.True);
            Assert.That(producer.TryScheduleParameter(200L, pitch, 300f), Is.True);

            producer.Renderer.FollowTo(100L);
            Assert.That(oscillator.TryGetParameter("frequencyHz", out float before), Is.True);
            Assert.That(before, Is.Not.EqualTo(200f), "An event belongs to the audio that starts on its frame, which has not played.");
            Assert.That(producer.NextSchedulableFrame, Is.EqualTo(100L));
            Assert.That(producer.TryScheduleParameter(99L, pitch, 50f), Is.False, "That frame has played.");

            producer.Renderer.FollowTo(101L);
            Assert.That(oscillator.TryGetParameter("frequencyHz", out float first), Is.True);
            Assert.That(first, Is.EqualTo(200f));

            producer.Renderer.FollowTo(50L);
            Assert.That(producer.RenderedFrames, Is.EqualTo(101L), "The clock must not go back.");

            producer.Renderer.FollowTo(5_000L);
            Assert.That(oscillator.TryGetParameter("frequencyHz", out float second), Is.True);
            Assert.That(second, Is.EqualTo(300f));
            Assert.That(producer.Renderer.TryCaptureParameterChanges(out List<(string path, int effect, string key, float value, bool isGate)> changes), Is.True);
            Assert.That(changes, Has.Some.EqualTo(("osc", -1, "frequencyHz", 300f, false)), "A device change must find the scheduled level.");
        }

        private sealed class Bell : DspEffect
        {
            public override string DisplayName => "Bell";

            public Bell()
            {
                RegisterWriteOnlyParameter("hit", _ => { });
            }

            public override void Reset() { }

            public override void Process(float[] buffer, int offset, int count, int channels) { }

            protected override void PrepareCore(int sampleRate, int maxBlockSize, int channels) { }
        }
    }
}
