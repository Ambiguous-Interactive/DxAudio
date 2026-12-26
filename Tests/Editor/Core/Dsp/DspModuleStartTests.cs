namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using NUnit.Framework;

    /// <summary>
    /// Checks that a knob of a module node starts, holds or mutes a source through its trigger or gate, in each way that a
    /// graph plays. Runs on plain .NET and Unity EditMode.
    /// </summary>
    [TestFixture]
    public sealed class DspModuleStartTests
    {
        private const int SampleRate = 48_000;
        private const int BlockFrames = 256;
        private const int Frames = 12_000;
        private const float Sustain = 0.7f;

        private static readonly DspLoopLength Pass = DspLoopLength.FromSeconds((float)Frames / SampleRate);
        private static readonly string[] Players = { "clip", "looped clip", "vibe", "loop", "long loop", "graph", "live voice" };

        private static IEnumerable<TestCaseData> KnobsOnEachPlayer()
        {
            foreach (string player in Players)
            {
                yield return new TestCaseData(player, "trigger", 0f).Returns("silent").SetName($"Start.{player}.TriggerZero");
                yield return new TestCaseData(player, "trigger", 1f).Returns("plays").SetName($"Start.{player}.TriggerOne");
                yield return new TestCaseData(player, "gate", 0f).Returns("silent").SetName($"Start.{player}.GateZero");
                yield return new TestCaseData(player, "gate", 1f).Returns("holds").SetName($"Start.{player}.GateOne");
            }
        }

        private static IEnumerable<TestCaseData> StartsAtExactFrames()
        {
            yield return Case("NoKnob", "0:trigger 1, 9000:trigger 1");
            yield return Case("TriggerOnAModule", "0:trigger 0.4, 9000:trigger 0.4", inner: new[] { ("trigger", 0.4f) });
            yield return Case("TriggerOnAModuleAtZero", "0:trigger 0, 9000:trigger 0", inner: new[] { ("trigger", 0f) });
            yield return Case("GateOnAModule", "0:gate 1", inner: new[] { ("gate", 1f) });
            yield return Case("GateOnAModuleAtZero", "0:gate 0", inner: new[] { ("gate", 0f) });
            yield return Case("TriggerAndGateOnAModule", "0:trigger 0.4, 0:gate 1, 9000:trigger 0.4", inner: new[] { ("trigger", 0.4f), ("gate", 1f) });
            yield return Case("AnotherWriteOnlyKnobDoesNotStartTheSource", "0:trigger 1, 0:other 0.3, 9000:trigger 1", inner: new[] { ("other", 0.3f) });
            yield return Case("AReadableKnobDoesNotStartTheSource", "0:trigger 0.25, 9000:trigger 0.25", inner: new[] { ("velocity", 0.25f) });
            yield return Case("TheOuterModuleWins", "0:trigger 0.9, 9000:trigger 0.9", inner: new[] { ("trigger", 0.4f) }, outer: new[] { ("trigger", 0.9f) });
            yield return Case("TheOuterModuleMutes", "0:trigger 0, 9000:trigger 0", inner: new[] { ("trigger", 0.4f) }, outer: new[] { ("trigger", 0f) });
            yield return Case("AParameterOfTheGraph", "0:trigger 0.6, 9000:trigger 0.6", parameters: new[] { ("trigger", 0.6f) });
            yield return Case("AModuleKnobWinsOverAParameter", "0:trigger 0.4, 9000:trigger 0.4", parameters: new[] { ("trigger", 0.6f) }, inner: new[] { ("trigger", 0.4f) });
            yield return Case("ARecipeKnobWins", "0:trigger 0.8, 9000:trigger 0.8", inner: new[] { ("trigger", 0.4f) }, recipe: new[] { ("trigger", 0.8f) });
            yield return Case("ARecipeKnobMutes", "0:trigger 0, 9000:trigger 0", inner: new[] { ("trigger", 0.4f) }, recipe: new[] { ("trigger", 0f) });
            yield return Case("ARecipeKnobClosesTheGate", "0:gate 0", inner: new[] { ("gate", 1f) }, recipe: new[] { ("gate", 0f) });
            yield return Case(
                "ARecipeKnobLeavesTheOtherStart",
                "0:trigger 0.8, 0:gate 1, 9000:trigger 0.8",
                inner: new[] { ("trigger", 0.4f), ("gate", 1f) },
                recipe: new[] { ("trigger", 0.8f) }
            );

            static TestCaseData Case(
                string name,
                string expected,
                (string Key, float Value)[] parameters = null,
                (string Key, float Value)[] inner = null,
                (string Key, float Value)[] outer = null,
                (string Key, float Value)[] recipe = null
            )
            {
                return new TestCaseData(parameters, inner, outer, recipe).Returns(expected).SetName("Start." + name);
            }
        }

        private static DspKnobValue[] Knobs((string Key, float Value)[] values)
        {
            int count = values?.Length ?? 0;
            DspKnobValue[] knobs = new DspKnobValue[count];
            for (int index = 0; index < count; ++index)
            {
                knobs[index] = new DspKnobValue(values[index].Key, values[index].Value);
            }

            return knobs;
        }

        /// <summary>A module that holds one node and exposes each of its <paramref name="keys"/> as a knob of the same name.</summary>
        private static DspModuleDefinition Wrap(DspModuleNodeDefinition node, string path, params string[] keys)
        {
            int count = keys.Length;
            DspExposedKnob[] exposed = new DspExposedKnob[count];
            for (int index = 0; index < count; ++index)
            {
                exposed[index] = new DspExposedKnob(keys[index], new(path, keys[index]), 0f, 0f, 1f);
            }

            return new DspModuleDefinition("Wrap", new[] { node }, null, string.Empty, node.Name, exposed, loopLength: Pass);
        }

        private static DspSource SourceWith(string key)
        {
            return key switch
            {
                "gate" => new DspEnvelope { SustainLevel = Sustain },
                _ => new DspKickDrum(),
            };
        }

        private static DspModuleDefinition RecorderVoice(Recorder recorder)
        {
            return Wrap(DspModuleNodeDefinition.ForSource("source", () => recorder), "source", Recorder.Keys);
        }

        /// <summary>Noise through a chain of an effect with no trigger and two that have one.</summary>
        private static DspModuleDefinition StruckVoice(Struck first, Struck second, params DspExposedKnob[] knobs)
        {
            DspChain chain = new();
            chain.Add(new DspFilter());
            chain.Add(first);
            chain.Add(second);
            DspModuleNodeDefinition[] nodes = { DspModuleNodeDefinition.ForSource("source", () => new DspNoise()), DspModuleNodeDefinition.ForChain("tone", () => chain) };
            return new DspModuleDefinition("Voice", nodes, new[] { DspModuleEdgeDefinition.ForAudio("source", "tone") }, string.Empty, "tone", knobs);
        }

        private static string Levels(Struck first, Struck second)
        {
            return FormattableString.Invariant($"first {first.Level}, second {second.Level}");
        }

        private static DspGraph Flatten(DspModuleDefinition root)
        {
            bool flattened = DspModuleFlattener.TryFlatten(root, out DspGraph graph, out DspModuleFlattenResult result);
            Assert.That(flattened, Is.True, string.Join(" ", result.Problems));
            return graph;
        }

        private static void PlayOneBlock(DspGraph graph)
        {
            Assert.That(graph.TryPrepare(SampleRate, BlockFrames, 1, graph.NodeCount - 1, out string error), Is.True, error);
            graph.Process(new float[BlockFrames], 0, BlockFrames, 1);
        }

        private static float[] RenderClip(DspModuleDefinition root, long loopStart, params (string Path, string Key, float Value)[] recipe)
        {
            DspRenderer renderer = new();
            Assert.That(renderer.TryPrepare(Flatten(root), SampleRate, BlockFrames, 1, 7UL, loopStart + Frames, out string error), Is.True, error);
            foreach ((string path, string key, float value) in recipe)
            {
                Assert.That(renderer.TryScheduleParameter(0L, new(path, key), value), Is.True, key);
            }

            Assert.That(renderer.TryStartSources(loopStart, out string refused), Is.True, refused);
            float[] samples = new float[Frames];
            Assert.That(DspRenderStream.TryFill(renderer, loopStart, 1f, samples, out error), Is.True, error);
            return samples;
        }

        /// <summary>What the source of <paramref name="root"/> does over 0.25 seconds, or over the loop after the first pass.</summary>
        private static string Play(string player, DspModuleDefinition root)
        {
            float[] samples = new float[Frames];
            string error;
            switch (player)
            {
                case "clip":
                    samples = RenderClip(root, 0L);
                    break;
                case "looped clip":
                    samples = RenderClip(root, Frames);
                    break;
                case "vibe":
                    DspVibeDefinition vibe = new(
                        "Vibe",
                        root,
                        null,
                        renderSeconds: (float)Frames / SampleRate,
                        sampleRate: SampleRate,
                        candidateCount: 2,
                        qualityGate: new(-90f, 12f, 2f, 2f, 0f, requireDecayOrCrest: false)
                    );
                    Assert.That(DspVibeGenerator.TryGenerate(vibe, DspVibeAmount.Roll, 7UL, 1, out DspVibeBatchResult batch, out error), Is.True, error);
                    Assert.That(batch.Accepted.Count == 0 || batch.Rejected.Count == 0, Is.True, "Each take starts the same way.");
                    return batch.Accepted.Count == 0 ? $"{batch.Rejected[0].Rejection}".ToLowerInvariant()
                        : Sustain <= batch.Accepted[0].Features.Level.Rms ? "holds"
                        : "plays";
                case "loop":
                    Assert.That(DspLoopRenderer.TryRenderLoop(root, SampleRate, 1, 7UL, out samples, out error), Is.True, error);
                    break;
                case "long loop":
                    Assert.That(DspLoopRenderer.TryRenderLoop(root, SampleRate, 1, 7UL, out samples, out error, warmupLoops: 3), Is.True, error);
                    break;
                case "graph":
                    DspGraph graph = Flatten(root);
                    Assert.That(graph.TryPrepare(SampleRate, Frames, 1, graph.NodeCount - 1, out error), Is.True, error);
                    graph.Process(samples, 0, Frames, 1);
                    break;
                default:
                    DspLiveGraphProducer live = new();
                    Assert.That(live.TryPrepare(Flatten(root), SampleRate, BlockFrames, 1, 7UL, long.MaxValue, out error), Is.True, error);
                    live.Render(samples, Frames, 1, 0L);
                    break;
            }

            float peak = 0f;
            foreach (float sample in samples)
            {
                peak = Math.Max(peak, Math.Abs(sample));
            }

            return peak == 0f ? "silent"
                : samples[Frames - 1] == Sustain ? "holds"
                : "plays";
        }

        /// <summary>Plays one <see cref="Recorder"/> two modules down as a clip, twice, and returns what reached it at which frame.</summary>
        private static string RecordClip(
            Recorder recorder,
            (string Key, float Value)[] parameters,
            (string Key, float Value)[] inner,
            (string Key, float Value)[] outer,
            (string Key, float Value)[] recipe
        )
        {
            DspModuleDefinition voice = RecorderVoice(recorder);
            if (parameters != null)
            {
                int count = parameters.Length;
                (string, string, float)[] initial = new (string, string, float)[count];
                for (int index = 0; index < count; ++index)
                {
                    initial[index] = ("source", parameters[index].Key, parameters[index].Value);
                }

                voice.InitialParameters = initial;
            }

            DspModuleDefinition middle = Wrap(DspModuleNodeDefinition.ForModule("voice", voice, Knobs(inner)), "voice/source", Recorder.Keys);
            DspGraph graph = Flatten(Wrap(DspModuleNodeDefinition.ForModule("outer", middle, Knobs(outer)), "outer/voice/source"));
            DspRenderer renderer = new();
            Assert.That(renderer.TryPrepare(graph, SampleRate, BlockFrames, 1, 7UL, 10_000L, out string error), Is.True, error);
            foreach ((string key, float value) in recipe ?? Array.Empty<(string, float)>())
            {
                Assert.That(renderer.TryScheduleParameter(0L, new("outer/voice/source", key), value), Is.True, key);
            }

            Assert.That(renderer.TryStartSources(9_000L, out string refused), Is.True, refused);
            float[] samples = new float[10_000];
            Assert.That(renderer.Render(10_000, samples, 0), Is.EqualTo(10_000));
            string first = string.Join(", ", recorder.Log);
            renderer.Reset();
            Assert.That(renderer.Render(10_000, samples, 0), Is.EqualTo(10_000));
            Assert.That(string.Join(", ", recorder.Log), Is.EqualTo(first), "A rewind starts the graph the same way.");
            return first;
        }

        [TestCaseSource(nameof(KnobsOnEachPlayer))]
        public string AModuleKnobStartsHoldsOrMutesItsSource(string player, string key, float value)
        {
            DspModuleNodeDefinition source = DspModuleNodeDefinition.ForSource("source", () => SourceWith(key));
            return Play(player, Wrap(DspModuleNodeDefinition.ForModule("voice", Wrap(source, "source", key), new[] { new DspKnobValue(key, value) }), "voice/source", key));
        }

        [TestCaseSource(nameof(StartsAtExactFrames))]
        public string AClipStartsASourceFromTheLastKnobThatWasSet(
            (string Key, float Value)[] parameters,
            (string Key, float Value)[] inner,
            (string Key, float Value)[] outer,
            (string Key, float Value)[] recipe
        )
        {
            return RecordClip(new Recorder(), parameters, inner, outer, recipe);
        }

        [TestCase(0, ExpectedResult = "0:trigger 0.4")]
        [TestCase(1, ExpectedResult = "0:trigger 0.4, 12000:trigger 0.4")]
        [TestCase(3, ExpectedResult = "0:trigger 0.4, 12000:trigger 0.4, 24000:trigger 0.4, 36000:trigger 0.4")]
        public string ALoopRepeatsATriggerKnobInEachPassAndNotAGate(int warmupLoops)
        {
            Recorder recorder = new();
            DspModuleDefinition voice = RecorderVoice(recorder);
            DspModuleDefinition root = Wrap(DspModuleNodeDefinition.ForModule("voice", voice, new[] { new DspKnobValue("trigger", 0.4f) }), "voice/source");
            Assert.That(DspLoopRenderer.TryRenderLoop(root, SampleRate, 1, 7UL, out _, out string error, warmupLoops: warmupLoops), Is.True, error);
            return string.Join(", ", recorder.Log);
        }

        [Test]
        public void ALoopRepeatsTheTriggerOfEachModule()
        {
            Recorder left = new();
            Recorder right = new();
            DspModuleNodeDefinition[] nodes =
            {
                DspModuleNodeDefinition.ForModule("left", RecorderVoice(left), new[] { new DspKnobValue("trigger", 0.4f) }),
                DspModuleNodeDefinition.ForModule("right", RecorderVoice(right), new[] { new DspKnobValue("trigger", 0.8f) }),
                DspModuleNodeDefinition.ForJunction("out"),
            };
            DspModuleEdgeDefinition[] edges = { DspModuleEdgeDefinition.ForAudio("left", "out"), DspModuleEdgeDefinition.ForAudio("right", "out") };
            DspModuleDefinition root = new("Root", nodes, edges, string.Empty, "out", loopLength: Pass);
            Assert.That(DspLoopRenderer.TryRenderLoop(root, SampleRate, 1, 7UL, out _, out string error, warmupLoops: 1), Is.True, error);
            Assert.That(left.Log, Is.EqualTo(new[] { "0:trigger 0.4", "12000:trigger 0.4" }));
            Assert.That(right.Log, Is.EqualTo(new[] { "0:trigger 0.8", "12000:trigger 0.8" }));
        }

        [TestCase("left gate 1", "", ExpectedResult = "0:gate 1 | 0:trigger 1")]
        [TestCase("left trigger 0.4, right trigger 0.8", "", ExpectedResult = "0:trigger 0.4 | 0:trigger 0.8")]
        [TestCase("left trigger 0.4, right trigger 0.8", "left trigger 0.9", ExpectedResult = "0:trigger 0.9 | 0:trigger 0.8")]
        [TestCase("left trigger 0.4", "left trigger 0.9, right velocity 0.5", ExpectedResult = "0:trigger 0.9 | 0:trigger 0.5")]
        public string EachSourceStartsByItsOwnKnobs(string modules, string recipe)
        {
            Recorder left = new();
            Recorder right = new();
            DspModuleNodeDefinition[] nodes =
            {
                DspModuleNodeDefinition.ForModule("left", RecorderVoice(left), Knobs(Read(modules, "left"))),
                DspModuleNodeDefinition.ForModule("right", RecorderVoice(right), Knobs(Read(modules, "right"))),
                DspModuleNodeDefinition.ForJunction("out"),
            };
            DspModuleEdgeDefinition[] edges = { DspModuleEdgeDefinition.ForAudio("left", "out"), DspModuleEdgeDefinition.ForAudio("right", "out") };
            List<(string, string, float)> scheduled = new();
            foreach (string node in new[] { "left", "right" })
            {
                foreach ((string key, float value) in Read(recipe, node))
                {
                    scheduled.Add((node + "/source", key, value));
                }
            }

            RenderClip(new DspModuleDefinition("Root", nodes, edges, string.Empty, "out", loopLength: Pass), 0L, scheduled.ToArray());
            return string.Join(", ", left.Log) + " | " + string.Join(", ", right.Log);

            static (string Key, float Value)[] Read(string text, string node)
            {
                List<(string, float)> values = new();
                foreach (string entry in text.Split(new[] { ", " }, StringSplitOptions.RemoveEmptyEntries))
                {
                    string[] words = entry.Split(' ');
                    if (string.Equals(words[0], node, StringComparison.Ordinal))
                    {
                        values.Add((words[1], float.Parse(words[2], CultureInfo.InvariantCulture)));
                    }
                }

                return values.ToArray();
            }
        }

        [Test]
        public void AModuleKnobStartsEachSourceAsARecipeKnobDoes()
        {
            int knobs = 0;
            foreach (DspNodeDescriptor node in DspNodeRegistry.SourceNodes)
            {
                foreach (DspParameterDescriptor parameter in node.Parameters)
                {
                    if (!parameter.IsWriteOnly)
                    {
                        continue;
                    }

                    foreach (float value in new[] { 0f, 0.3f, 1f })
                    {
                        DspModuleDefinition voice = Wrap(DspModuleNodeDefinition.ForSource("source", node.SourceFactory), "source", parameter.Key);
                        float[] module = RenderClip(Root(new DspKnobValue(parameter.Key, value)), 0L);
                        float[] recipe = RenderClip(Root(), 0L, ("voice/source", parameter.Key, value));
                        float[] both = RenderClip(Root(new DspKnobValue(parameter.Key, 0.6f)), 0L, ("voice/source", parameter.Key, value));
                        Assert.That(module, Is.EqualTo(recipe), $"{node.TypeId} {parameter.Key} {value}");
                        Assert.That(both, Is.EqualTo(recipe), $"{node.TypeId} {parameter.Key} {value} replaces the one of the module");
                        ++knobs;

                        DspModuleDefinition Root(params DspKnobValue[] values)
                        {
                            return Wrap(DspModuleNodeDefinition.ForModule("voice", voice, values), "voice/source");
                        }
                    }
                }
            }

            Assert.That(50 < knobs, Is.True, "Each source has a trigger.");
        }

        [Test]
        public void ALevelOfAClipGoesBeforeTheTriggerOfAModule()
        {
            Recorder recorder = new();
            DspModuleDefinition root = Wrap(DspModuleNodeDefinition.ForModule("voice", RecorderVoice(recorder), new[] { new DspKnobValue("trigger", 1f) }), "voice/source");
            RenderClip(root, 0L, ("voice/source", "velocity", 0.2f));
            Assert.That(recorder.Log, Is.EqualTo(new[] { "0:trigger 1" }));
            Assert.That(recorder.HitVelocity, Is.EqualTo(0.2f));
        }

        [TestCase(true)]
        [TestCase(false)]
        public void AChangeBeforeTheFirstBlockOfALiveVoiceGoesBeforeOrReplacesAKnob(bool isQueued)
        {
            Recorder recorder = new();
            DspKnobValue[] knobs = { new("trigger", 1f), new("gate", 1f) };
            DspModuleDefinition root = Wrap(DspModuleNodeDefinition.ForModule("voice", RecorderVoice(recorder), knobs), "voice/source");
            DspLiveGraphProducer live = new();
            Assert.That(live.TryPrepare(Flatten(root), SampleRate, BlockFrames, 1, 7UL, long.MaxValue, out string error), Is.True, error);
            DspLiveParameterChannel channel = new();
            Set("gate", 0f);
            Set("velocity", 0.2f);
            _ = live.DrainParameters(channel);

            float[] samples = new float[2 * BlockFrames];
            live.Render(samples, 2 * BlockFrames, 1, 0L);
            Assert.That(recorder.Log, Is.EqualTo(new[] { "0:gate 0", "0:trigger 1" }), "A gate that the game closes stays closed.");
            Assert.That(recorder.HitVelocity, Is.EqualTo(0.2f));

            live.Reset();
            live.Render(samples, 2 * BlockFrames, 1, 0L);
            Assert.That(recorder.Log, Is.EqualTo(new[] { "0:trigger 1", "0:gate 1" }), "A restart plays the knobs of the module again.");

            void Set(string key, float value)
            {
                DspParameterAddress address = new("voice/source", key);
                Assert.That(live.WarmParameter(address), Is.True, key);
                Assert.That(isQueued ? channel.TryWrite(address, value) : live.TryApplyParameter(address, value), Is.True, key);
            }
        }

        [Test]
        public void AChangeToEachEffectReplacesTheKnobOfOne()
        {
            Struck first = new();
            Struck second = new();
            DspModuleDefinition voice = StruckVoice(first, second, new DspExposedKnob("hit", new("tone", "hit", 2), 0f, 0f, 1f));
            DspLiveGraphProducer live = new();
            DspGraph graph = Flatten(Wrap(DspModuleNodeDefinition.ForModule("voice", voice, new[] { new DspKnobValue("hit", 0.4f) }), "voice/tone"));
            Assert.That(live.TryPrepare(graph, SampleRate, BlockFrames, 1, 7UL, long.MaxValue, out string error), Is.True, error);
            DspParameterAddress each = new("voice/tone", "hit");
            DspLiveParameterChannel channel = new();
            Assert.That(live.WarmParameter(each), Is.True);
            Assert.That(channel.TryWrite(each, 0.9f), Is.True);
            _ = live.DrainParameters(channel);
            live.Render(new float[BlockFrames], BlockFrames, 1, 0L);
            Assert.That(Levels(first, second), Is.EqualTo("first 0.9, second 0.9"));
            Assert.That(second.Hits, Is.EqualTo(1));
        }

        [Test]
        public void ARestartKeepsALevelThatChangedAfterItsModuleKnob()
        {
            Recorder recorder = new();
            DspGraph graph = Flatten(Wrap(DspModuleNodeDefinition.ForModule("voice", RecorderVoice(recorder), new[] { new DspKnobValue("velocity", 0.25f) }), "voice/source"));
            Assert.That(graph.TryPrepare(SampleRate, BlockFrames, 1, 0, out string error), Is.True, error);
            Assert.That(recorder.TrySetParameter("velocity", 0.5f), Is.True);
            graph.Reset();
            graph.Process(new float[BlockFrames], 0, BlockFrames, 1);
            Assert.That(recorder.TryGetParameter("velocity", out float velocity), Is.True);
            Assert.That(velocity, Is.EqualTo(0.5f));
        }

        [TestCase(false, null, ExpectedResult = "first 0.4, second 0")]
        [TestCase(false, 1, ExpectedResult = "first 0.4, second 0")]
        [TestCase(false, 2, ExpectedResult = "first 0, second 0.4")]
        [TestCase(false, 0, ExpectedResult = "refused")]
        [TestCase(false, 3, ExpectedResult = "refused")]
        [TestCase(true, null, ExpectedResult = "first 0.4, second 0")]
        [TestCase(true, 1, ExpectedResult = "first 0.4, second 0")]
        [TestCase(true, 2, ExpectedResult = "first 0, second 0.4")]
        [TestCase(true, 0, ExpectedResult = "refused")]
        [TestCase(true, 3, ExpectedResult = "refused")]
        public string AKnobReachesTheEffectAtItsIndexOrTheFirstThatTakesIt(bool isParameterOfTheGraph, int? effect)
        {
            Struck first = new();
            Struck second = new();
            DspParameterAddress hit = new("tone", "hit", effect);
            DspExposedKnob[] exposed = isParameterOfTheGraph ? Array.Empty<DspExposedKnob>() : new[] { new DspExposedKnob("hit", hit, 0f, 0f, 1f) };
            DspModuleDefinition voice = StruckVoice(first, second, exposed);
            DspKnobValue[] knobs = isParameterOfTheGraph ? Array.Empty<DspKnobValue>() : new[] { new DspKnobValue("hit", 0.4f) };
            if (isParameterOfTheGraph)
            {
                voice.InitialParameters = new[] { ("tone", hit.KeyText, 0.4f) };
            }

            DspModuleDefinition root = Wrap(DspModuleNodeDefinition.ForModule("voice", voice, knobs), "voice/tone");
            if (!DspModuleFlattener.TryFlatten(root, out DspGraph graph, out _))
            {
                return "refused";
            }

            PlayOneBlock(graph);
            return Levels(first, second);
        }

        [Test]
        public void TwoEffectsOfOneChainKeepTheirOwnKnobs()
        {
            Struck first = new();
            Struck second = new();
            DspModuleDefinition voice = StruckVoice(
                first,
                second,
                new DspExposedKnob("one", new("tone", "hit", 1), 0f, 0f, 1f),
                new DspExposedKnob("two", new("tone", "hit", 2), 0f, 0f, 1f)
            );
            DspKnobValue[] knobs = { new("one", 0.4f), new("two", 0.8f) };
            DspGraph graph = Flatten(Wrap(DspModuleNodeDefinition.ForModule("voice", voice, knobs), "voice/tone"));
            PlayOneBlock(graph);
            Assert.That(Levels(first, second), Is.EqualTo("first 0.4, second 0.8"));
        }

        [TestCase(null, null, ExpectedResult = "first 0.4, second 0")]
        [TestCase(1, 0.9f, ExpectedResult = "first 0.9, second 0")]
        [TestCase(2, 0.9f, ExpectedResult = "first 0.4, second 0.9")]
        [TestCase(null, 0.9f, ExpectedResult = "first 0.9, second 0.9")]
        public string AModuleKnobReachesTheTriggerOfAnEffectAtEachStart(int? recipeEffect, float? recipe)
        {
            Struck first = new();
            Struck second = new();
            DspModuleDefinition voice = StruckVoice(first, second, new DspExposedKnob("hit", new("tone", "hit"), 0f, 0f, 1f));
            DspGraph graph = Flatten(Wrap(DspModuleNodeDefinition.ForModule("voice", voice, new[] { new DspKnobValue("hit", 0.4f) }), "voice/tone"));
            DspRenderer renderer = new();
            Assert.That(renderer.TryPrepare(graph, SampleRate, BlockFrames, 1, 7UL, Frames), Is.True);
            if (recipe.HasValue)
            {
                Assert.That(renderer.TryScheduleParameter(0L, new("voice/tone", "hit", recipeEffect), recipe.Value), Is.True);
            }

            Assert.That(renderer.TryStartSources(0L, out string refused), Is.True, refused);
            float[] samples = new float[Frames];
            Assert.That(renderer.Render(Frames, samples, 0), Is.EqualTo(Frames));
            Assert.That(first.Hits <= 1 && second.Hits <= 1, Is.True, "The knob of the render replaces the one of the module.");
            return Levels(first, second);
        }

        [Test]
        public void SoloKeepsTheStartOfEachNodeThatItKeeps()
        {
            Recorder left = new();
            Recorder right = new();
            Recorder[] recorders = { left, right };
            DspModuleNodeDefinition[] nodes =
            {
                DspModuleNodeDefinition.ForModule("left", RecorderVoice(left), new[] { new DspKnobValue("trigger", 0.4f) }),
                DspModuleNodeDefinition.ForModule("right", RecorderVoice(right), new[] { new DspKnobValue("trigger", 0.8f) }),
                DspModuleNodeDefinition.ForJunction("out"),
            };
            DspModuleEdgeDefinition[] edges = { DspModuleEdgeDefinition.ForAudio("left", "out"), DspModuleEdgeDefinition.ForAudio("right", "out") };
            for (int solo = 0; solo < 2; ++solo)
            {
                DspGraph graph = Flatten(new DspModuleDefinition("Root", nodes, edges, string.Empty, "out", loopLength: Pass));
                left.Log.Clear();
                right.Log.Clear();
                Assert.That(graph.TrySolo(-1, 2, solo, out int input, out int output), Is.True);
                Assert.That(graph.TryPrepare(SampleRate, BlockFrames, 1, input, output, out string error), Is.True, error);
                graph.Process(new float[BlockFrames], 0, BlockFrames, 1);
                Assert.That(string.Join(" ", recorders[solo].Log), Is.EqualTo(solo == 0 ? "0:trigger 0.4" : "0:trigger 0.8"));
                Assert.That(recorders[1 - solo].Log, Is.Empty);
            }
        }

        [TestCase("trigger", 0f, ExpectedResult = "silent")]
        [TestCase("trigger", 1f, ExpectedResult = "plays")]
        [TestCase("gate", 0f, ExpectedResult = "silent")]
        [TestCase("gate", 1f, ExpectedResult = "holds")]
        public string AParameterOfAGraphDocumentStartsItsSource(string key, float value)
        {
            string json = FormattableString.Invariant(
                $@"{{ ""format"": ""dxaudio-graph"", ""version"": 1, ""edges"": [], ""nodes"": [{{ ""name"": ""source"", ""type"": ""source.envelope"" }}], ""outputNode"": ""source"", ""parameters"": [{{ ""nodePath"": ""source"", ""parameterKey"": ""{key}"", ""value"": {value} }}] }}"
            );
            Assert.That(DspGraphJson.TryImport(json, out DspModuleDefinition definition, out IReadOnlyList<DspGraphJsonError> errors), Is.True, string.Join(" ", errors));
            return Play("clip", definition);
        }

        [Test]
        public void AModuleKnobOnALevelGivesTheSoundOfASourceWithThatLevel()
        {
            int levels = 0;
            foreach (DspNodeDescriptor node in DspNodeRegistry.SourceNodes)
            {
                foreach (DspParameterDescriptor parameter in node.Parameters)
                {
                    if (parameter.IsWriteOnly)
                    {
                        continue;
                    }

                    foreach (float value in new[] { parameter.MinimumValue, 0.5f * (parameter.MinimumValue + parameter.MaximumValue), parameter.MaximumValue })
                    {
                        DspSource authored = node.SourceFactory();
                        Assert.That(authored.TrySetParameter(parameter.Key, value), Is.True, node.TypeId);
                        DspModuleDefinition voice = new(
                            "Voice",
                            new[] { DspModuleNodeDefinition.ForSource("source", node.SourceFactory) },
                            null,
                            string.Empty,
                            "source",
                            new[] { new DspExposedKnob("level", new("source", parameter.Key), value, value, value) }
                        );
                        DspModuleDefinition knobbed = Wrap(DspModuleNodeDefinition.ForModule("source", voice, new[] { new DspKnobValue("level", value) }), "source/source");
                        DspModuleDefinition plain = Wrap(DspModuleNodeDefinition.ForSource("source/source", () => authored), "source/source");
                        Assert.That(RenderClip(knobbed, 0L), Is.EqualTo(RenderClip(plain, 0L)), $"{node.TypeId} {parameter.Key} {value}");
                        ++levels;
                    }
                }
            }

            Assert.That(100 < levels, Is.True, "Most levels of each source are checked.");
        }

        [Test]
        public void AStartAllocatesNothing()
        {
            DspModuleDefinition envelope = Wrap(DspModuleNodeDefinition.ForSource("source", () => new DspEnvelope()), "source", "gate", "trigger");
            DspKnobValue[] knobs = { new("gate", 1f), new("trigger", 1f) };
            DspGraph graph = Flatten(Wrap(DspModuleNodeDefinition.ForModule("voice", envelope, knobs), "voice/source"));
            Assert.That(graph.TryPrepare(SampleRate, BlockFrames, 1, 0, out string error), Is.True, error);
            float[] samples = new float[BlockFrames];
            Action start = () =>
            {
                graph.Reset();
                graph.Process(samples, 0, BlockFrames, 1);
            };
            for (int warmup = 0; warmup < 8; ++warmup)
            {
                start();
            }

            AllocationCounter.AssertNoAllocations(start, 1_000, "a start with a gate and a trigger");
            Assert.That(0f < samples[BlockFrames - 1], Is.True);
        }

        /// <summary>An effect with a trigger, which holds the level of the last hit since the last reset.</summary>
        private sealed class Struck : DspEffect
        {
            public override string DisplayName => "Struck";
            public float Level { get; private set; }
            public int Hits { get; private set; }

            public Struck()
            {
                RegisterWriteOnlyParameter("hit", Hit);
            }

            public override void Reset()
            {
                Level = 0f;
                Hits = 0;
            }

            public override void Process(float[] buffer, int offset, int count, int channels) { }

            protected override void PrepareCore(int sampleRate, int maxBlockSize, int channels) { }

            private void Hit(float value)
            {
                Level = value;
                ++Hits;
            }
        }

        /// <summary>A source that records what reaches its write-only parameters since the last reset.</summary>
        private sealed class Recorder : DspSource
        {
            internal static readonly string[] Keys = { "trigger", "gate", "other", "velocity" };

            public override string DisplayName => "Recorder";
            public List<string> Log { get; } = new();

            /// <summary>The velocity at the last value that reached the trigger, as a source that reads its levels in its setter has it.</summary>
            public float HitVelocity { get; private set; }

            private int _frame;
            private float _velocity = 1f;

            public Recorder()
            {
                RegisterParameter("velocity", () => _velocity, value => _velocity = value);
                RegisterWriteOnlyParameter("trigger", Hit);
                RegisterWriteOnlyParameter("other", value => Record("other", value));
                RegisterWriteOnlyParameter(new DspParameterDescriptor("gate", "Gate", 0f, 1f, 0f, isGate: true), value => Record("gate", value));
            }

            public override void Reset()
            {
                Log.Clear();
                _frame = 0;
            }

            public override void Process(float[] buffer, int offset, int count, int channels)
            {
                _frame += count / channels;
            }

            protected override void PrepareCore(int sampleRate, int maxBlockSize, int channels) { }

            private void Hit(float value)
            {
                HitVelocity = _velocity;
                Record("trigger", value);
            }

            private void Record(string key, float value)
            {
                Log.Add(FormattableString.Invariant($"{_frame}:{key} {value}"));
            }
        }
    }
}
