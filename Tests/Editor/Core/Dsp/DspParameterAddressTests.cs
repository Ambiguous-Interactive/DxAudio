namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System;
    using System.Collections.Generic;
    using NUnit.Framework;

    /// <summary>One value names a parameter: the node, the key and, in a chain, the effect. Runs on plain .NET and Unity EditMode.</summary>
    public sealed class DspParameterAddressTests
    {
        private const int SampleRate = 48_000;

        private static IEnumerable<TestCaseData> FactoryVibes()
        {
            yield return new TestCaseData(DspFactoryVibes.CreateLofi()).SetName("Lofi edges from nodes");
            yield return new TestCaseData(DspFactoryVibes.CreateAtmospheric()).SetName("Atmospheric edges from nodes");
            yield return new TestCaseData(DspFactoryVibes.CreateDark()).SetName("Dark edges from nodes");
        }

        private static (string From, string To, string Key, int Effect, float Attenuator, float Offset) Values(DspModuleEdgeDefinition edge)
        {
            return (edge.From, edge.To, edge.ParameterKey, edge.TargetEffectIndex, edge.Attenuator, edge.Offset);
        }

        private static DspModuleNodeDefinition FindNode(DspModuleDefinition definition, string name)
        {
            foreach (DspModuleNodeDefinition node in definition.Nodes)
            {
                if (string.Equals(node.Name, name, StringComparison.Ordinal))
                {
                    return node;
                }
            }

            throw new ArgumentException($"There is no node \"{name}\".", nameof(name));
        }

        private static float[] Render(DspModuleDefinition definition)
        {
            const int Frames = 24_000;
            Assert.That(DspModuleFlattener.TryFlatten(definition, out DspGraph graph, out DspModuleFlattenResult result), Is.True, string.Join("; ", result.Problems));
            DspRenderer renderer = new();
            Assert.That(renderer.TryPrepare(graph, result.InputNode, result.OutputNode, SampleRate, 256, 1, 9UL, Frames, out string error), Is.True, error);
            foreach (DspModuleNodeDefinition node in definition.Nodes)
            {
                // A struck source is silent until its first hit. Other nodes refuse the key.
                _ = renderer.TryScheduleParameter(0L, new(node, "trigger"), 1f);
            }

            float[] output = new float[Frames];
            Assert.That(renderer.Render(Frames, output, 0), Is.EqualTo(Frames));
            return output;
        }

        private static DspRenderer PrepareTwoGains(out DspChain chain)
        {
            DspGraph graph = new();
            Assert.That(graph.TryAddSource(new NumberedKeySource(), "src", out int source), Is.True);
            chain = new DspChain();
            chain.Add(new GainEffect());
            chain.Add(new GainEffect());
            Assert.That(graph.TryAddNode(chain, "fx", out int fx), Is.True);
            Assert.That(graph.TryAddEdge(source, fx), Is.True);
            DspRenderer renderer = new();
            Assert.That(renderer.TryPrepare(graph, SampleRate, 64, 1, 1UL, 64), Is.True);
            return renderer;
        }

        [TestCase("1.gain", "gain", 1)]
        [TestCase("0.level", "level", 0)]
        [TestCase("12.a.b", "a.b", 12)]
        [TestCase("0.0.gain", "0.gain", 0)]
        [TestCase("10.gain", "gain", 10)]
        [TestCase("2147483647.gain", "gain", int.MaxValue)]
        public void TextWithAnEffectInFrontGivesTheSameAddressAsTheEffect(string text, string key, int effect)
        {
            DspParameterAddress read = new("tone", text);
            DspParameterAddress stated = new("tone", key, effect);

            Assert.That(read.Key, Is.EqualTo(key));
            Assert.That(read.EffectIndex, Is.EqualTo(effect));
            Assert.That(read, Is.EqualTo(stated));
            Assert.That(read.GetHashCode(), Is.EqualTo(stated.GetHashCode()));
            Assert.That(read.KeyText, Is.EqualTo(text), "A saved knob keeps its text.");
            Assert.That(stated.KeyText, Is.EqualTo(effect + "." + key));
            Assert.That(stated.ToString(), Is.EqualTo("tone." + effect + "." + key));
        }

        [TestCase("01.gain", "1.gain", 1)]
        [TestCase("00.gain", "0.gain", 0)]
        [TestCase("000.gain", "00.gain", 0)]
        [TestCase("012.gain", "12.gain", 12)]
        public void ExtraZerosNameTheSameEffectButAnotherKeyOfASource(string text, string other, int effect)
        {
            DspParameterAddress address = new("tone", text);
            DspParameterAddress stated = new("tone", "gain", effect);

            Assert.That(address.Key, Is.EqualTo("gain"));
            Assert.That(address.EffectIndex, Is.EqualTo(effect));
            Assert.That(address.KeyText, Is.EqualTo(text));
            Assert.That(address, Is.EqualTo(new DspParameterAddress("tone", text)));
            Assert.That(address.Equals(new DspParameterAddress("tone", other)), Is.False);
            Assert.That(new DspParameterAddress("tone", other).Equals(address), Is.False);
            Assert.That(address.Equals(stated), Is.False);
            Assert.That(stated.Equals(address), Is.False);

            DspParameterAddress edge = DspModuleEdgeDefinition.ForModulation("lfo", address).Target;
            Assert.That(edge.KeyText, Is.EqualTo(text), "An edge keeps the zeros.");
        }

        [Test]
        public void ASourceKeepsNumberedKeysApart()
        {
            DspGraph graph = new();
            NumberedKeySource numbered = new();
            Assert.That(graph.TryAddSource(numbered, "src", out _), Is.True);
            DspRenderer renderer = new();
            Assert.That(renderer.TryPrepare(graph, SampleRate, 64, 1, 1UL, 64), Is.True);
            renderer.TrackLiveParameters = true;
            DspLiveParameterChannel channel = new(4);

            Assert.That(channel.TryWrite(new("src", "0.level"), 0.5f), Is.True);
            Assert.That(channel.TryWrite(new("src", "00.level"), 0.25f), Is.True);
            while (channel.TryReadNext(out DspParameterAddress address, out float value))
            {
                Assert.That(renderer.TryApplyParameterNow(address, value), Is.True);
            }

            Assert.That(numbered.TryGetParameter("0.level", out float level), Is.True);
            Assert.That(numbered.TryGetParameter("00.level", out float second), Is.True);
            Assert.That((level, second), Is.EqualTo((0.5f, 0.25f)));
        }

        [TestCase("0.level", -1, true)]
        [TestCase("level", 0, true)]
        [TestCase("00.level", -1, true)]
        [TestCase("level", -1, false)]
        [TestCase("0.level", 0, false)]
        public void ASocketOfASourceReadsTheSameKeyAsItsEdge(string key, int effect, bool found)
        {
            DspGraph graph = new();
            Assert.That(graph.TryAddSource(new DspLfo(), "lfo", out int lfo), Is.True);
            Assert.That(graph.TryAddSource(new NumberedKeySource(), "src", out int source), Is.True);

            Assert.That(graph.TryGetModulationSocket(source, key, out _, effect), Is.EqualTo(found));
            Assert.That(graph.TryAddModulationEdge(lfo, source, key, 0.5f, 0.25f, effect), Is.EqualTo(found));
            Assert.That(graph.TryGetModulationSocket(source, key, out DspModulationSocket socket, effect), Is.EqualTo(found));
            if (found)
            {
                Assert.That((socket.SourceNode, socket.Attenuator, socket.Offset), Is.EqualTo((lfo, 0.5f, 0.25f)));
            }
        }

        [TestCase("gain")]
        [TestCase(".gain")]
        [TestCase("0.")]
        [TestCase("0.  ")]
        [TestCase("abc.gain")]
        [TestCase("-1.gain")]
        [TestCase("+1.gain")]
        [TestCase(" 1.gain")]
        [TestCase("12")]
        [TestCase("1x.gain")]
        [TestCase("\u0661.gain")]
        [TestCase("2147483648.gain")]
        [TestCase("999999999999.gain")]
        public void TextWithNoEffectInFrontStaysTheWholeKey(string text)
        {
            DspParameterAddress address = new("tone", text);

            Assert.That(address.Key, Is.EqualTo(text));
            Assert.That(address.EffectIndex.HasValue, Is.False);
            Assert.That(address.KeyText, Is.EqualTo(text));
        }

        [Test]
        public void AStatedEffectLeavesTheKeyAsItIs()
        {
            DspParameterAddress address = new("tone", "1.gain", 2);

            Assert.That(address.Key, Is.EqualTo("1.gain"));
            Assert.That(address.EffectIndex, Is.EqualTo(2));
        }

        [TestCase(null, "gain")]
        [TestCase("", "gain")]
        [TestCase("  ", "gain")]
        [TestCase("tone", null)]
        [TestCase("tone", "")]
        [TestCase("tone", "  ")]
        public void AnAddressWithNoNodeOrNoKeyNamesNothing(string node, string key)
        {
            DspParameterAddress address = new(node, key);

            Assert.That(address.IsComplete, Is.False);
            Assert.That(address.Key, Is.EqualTo(key ?? string.Empty));
            Assert.That(address.Node.ToString(), Is.EqualTo(node ?? string.Empty));
        }

        [Test]
        public void AnEmptyAddressEqualsOneWithNullNames()
        {
            DspParameterAddress empty = new();

            Assert.That(empty, Is.EqualTo(new DspParameterAddress(null, null)));
            Assert.That(empty.GetHashCode(), Is.EqualTo(new DspParameterAddress(string.Empty, string.Empty).GetHashCode()));
            Assert.That(empty.IsComplete, Is.False);
        }

        [Test]
        public void EachPartOfAnAddressTellsItApart()
        {
            HashSet<DspParameterAddress> addresses = new()
            {
                new("tone", "gain"),
                new("tone", "gain", 0),
                new("tone", "gain", 1),
                new("tone", "Gain"),
                new("bass", "gain"),
                new("tone", "1.gain"),
            };

            Assert.That(addresses.Count, Is.EqualTo(5), "Only the last one repeats an address.");
        }

        // Equals by itself, because a set compares only the values whose hashes agree.
        [TestCase("tone", "gain", null)]
        [TestCase("tone", "gain", 1)]
        [TestCase("tone", "Gain", 0)]
        [TestCase("tone", "pan", 0)]
        [TestCase("Tone", "gain", 0)]
        [TestCase("tone", "1.gain", null)]
        [TestCase("tone", "0.Gain", null)]
        public void AnotherAddressIsNotEqual(string node, string key, int? effect)
        {
            DspParameterAddress address = new("tone", "gain", 0);
            DspParameterAddress other = new(node, key, effect);

            Assert.That(address.Equals(other), Is.False);
            Assert.That(other.Equals(address), Is.False);
            Assert.That(address.Equals((object)other), Is.False);
            Assert.That(address.Equals((object)"tone.0.gain"), Is.False);
            Assert.That(address.Node.Equals(other.Node), Is.EqualTo(string.Equals(node, "tone", StringComparison.Ordinal)));
        }

        [Test]
        public void ANodeGivesItsName()
        {
            DspModuleNodeDefinition node = DspModuleNodeDefinition.ForJunction("kick");
            DspModuleNodeDefinition none = null;

            Assert.That((DspNodePath)node, Is.EqualTo((DspNodePath)"kick"));
            Assert.That(new DspParameterAddress(node, "level"), Is.EqualTo(new DspParameterAddress("kick", "level")));
            Assert.That((DspNodePath)none, Is.EqualTo((DspNodePath)null));
        }

        [Test]
        public void EdgesFromNodesHoldTheSameValuesAsEdgesFromNames()
        {
            DspModuleNodeDefinition clock = DspModuleNodeDefinition.ForJunction("clock");
            DspModuleNodeDefinition tone = DspModuleNodeDefinition.ForJunction("tone");

            Assert.That(Values(DspModuleEdgeDefinition.ForAudio(clock, tone)), Is.EqualTo(Values(DspModuleEdgeDefinition.ForAudio("clock", "tone"))));
            DspModuleEdgeDefinition fromNodes = DspModuleEdgeDefinition.ForModulation(clock, new(tone, "gain", 0), 0.5f, 0.25f);
            DspModuleEdgeDefinition fromNames = DspModuleEdgeDefinition.ForModulation("clock", new("tone", "0.gain"), 0.5f, 0.25f);
            Assert.That(Values(fromNodes), Is.EqualTo(Values(fromNames)));
            Assert.That(Values(fromNodes), Is.EqualTo(("clock", "tone", "gain", 0, 0.5f, 0.25f)));
        }

        [TestCaseSource(nameof(FactoryVibes))]
        public void AFactoryVibeSoundsTheSameWithEdgesFromItsNodes(DspVibeDefinition vibe)
        {
            DspModuleDefinition named = vibe.Template;
            List<DspModuleEdgeDefinition> edges = new();
            foreach (DspModuleEdgeDefinition edge in named.Edges)
            {
                DspModuleNodeDefinition from = FindNode(named, edge.From);
                DspModuleNodeDefinition to = FindNode(named, edge.To);
                int? effect = edge.TargetEffectIndex < 0 ? null : edge.TargetEffectIndex;
                edges.Add(
                    edge.Kind == DspPortKind.Audio
                        ? DspModuleEdgeDefinition.ForAudio(from, to)
                        : DspModuleEdgeDefinition.ForModulation(from, new(to, edge.ParameterKey, effect), edge.Attenuator, edge.Offset)
                );
            }

            DspModuleNodeDefinition output = FindNode(named, named.OutputNode);
            DspModuleDefinition wired = new(named.Name, named.Nodes, edges, named.InputNode, output, named.ExposedKnobs, loopLength: named.LoopLength);

            Assert.That(edges.Exists(edge => edge.Kind != DspPortKind.Audio), Is.True, "The vibe also tests modulation edges.");
            float[] expected = Render(named);
            Assert.That(Array.Exists(expected, sample => sample != 0f), Is.True);
            Assert.That(Render(wired), Is.EqualTo(expected));
        }

        [Test]
        public void ASavedEdgeKeepsAKeyThatLooksLikeAnEffect()
        {
            DspParameterAddress saved = DspParameterAddress.OfEdge("tone", "1.gain", -1);

            Assert.That(saved.Key, Is.EqualTo("1.gain"));
            Assert.That(saved.EffectIndex.HasValue, Is.False);
            Assert.That(DspParameterAddress.OfEdge("tone", "gain", 0), Is.EqualTo(new DspParameterAddress("tone", "gain", 0)));
            Assert.That(DspParameterAddress.OfEdge("tone", "gain", 1), Is.EqualTo(new DspParameterAddress("tone", "gain", 1)));
            Assert.That(DspParameterAddress.OfEdge("tone", "gain", -2), Is.EqualTo(new DspParameterAddress("tone", "gain")));
        }

        [TestCase(null, 0.25f)]
        [TestCase(0, 0.5f)]
        [TestCase(1, 0.5f)]
        public void AnEffectIndexSetsOneEffectAndNoIndexSetsEach(int? effect, float level)
        {
            DspRenderer renderer = PrepareTwoGains(out _);

            Assert.That(renderer.TrySetParameter(new("fx", "gain", effect), 0.5f), Is.True);

            float[] output = new float[64];
            Assert.That(renderer.Render(64, output, 0), Is.EqualTo(64));
            Assert.That(output[63], Is.EqualTo(level).Within(1e-6f));
        }

        [TestCase(-1)]
        [TestCase(2)]
        [TestCase(int.MaxValue)]
        [TestCase(int.MinValue)]
        public void AnEffectThatTheChainDoesNotHaveIsRefused(int effect)
        {
            DspRenderer renderer = PrepareTwoGains(out DspChain chain);
            DspParameterAddress address = new("fx", "gain", effect);

            Assert.That(renderer.TryWarmParameter(address), Is.False);
            Assert.That(renderer.TrySetParameter(address, 0.5f), Is.False);
            Assert.That(renderer.TryApplyParameterNow(address, 0.5f), Is.False);
            Assert.That(chain.TryGetParameter("gain", out float gain), Is.True);
            Assert.That(gain, Is.EqualTo(1f));
        }

        [TestCase("0.level", null)]
        [TestCase("level", 0)]
        public void ASourceReadsTheAddressAsItsWholeKey(string key, int? effect)
        {
            DspGraph graph = new();
            Assert.That(graph.TryAddSource(new NumberedKeySource(), "src", out _), Is.True);
            DspRenderer renderer = new();
            Assert.That(renderer.TryPrepare(graph, SampleRate, 64, 1, 1UL, 64), Is.True);

            Assert.That(renderer.TrySetParameter(new("src", key, effect), 0.75f), Is.True);
            Assert.That(renderer.ResolveLiveTarget(0, new("src", key, effect)).effect, Is.EqualTo(-1), "A source has no effects.");

            float[] output = new float[64];
            Assert.That(renderer.Render(64, output, 0), Is.EqualTo(64));
            Assert.That(output[63], Is.EqualTo(0.75f));
        }

        [TestCase("0.level", null, true)]
        [TestCase("00.level", null, true)]
        [TestCase("000.level", null, false)]
        [TestCase("level", 0, true)]
        [TestCase("level", null, false)]
        [TestCase("0.level", 0, false)]
        public void AnEdgeDrivesASourceByItsWholeKey(string key, int? effect, bool found)
        {
            DspModuleDefinition definition = new(
                "Edge",
                new[] { DspModuleNodeDefinition.ForSource("lfo", () => new DspLfo { FrequencyHz = 40f }), DspModuleNodeDefinition.ForSource("src", () => new NumberedKeySource()) },
                new[] { DspModuleEdgeDefinition.ForModulation("lfo", new("src", key, effect), 0.5f) },
                string.Empty,
                "src"
            );

            Assert.That(DspModuleFlattener.TryFlatten(definition, out _, out _), Is.EqualTo(found));
            if (found)
            {
                float[] output = Render(definition);
                Assert.That(Array.Exists(output, sample => sample != output[0]), Is.True, "The LFO moves the level.");
            }
        }

        [TestCase("0.level", "src")]
        [TestCase("gain", "fx")]
        [TestCase("0.gain", "fx")]
        [TestCase("1.gain", "fx")]
        public void AModuleKnobSetsTheParameterAtItsAddress(string key, string node)
        {
            DspModuleDefinition module = new("Module", new[] { DspModuleNodeDefinition.ForSource("src", () => new NumberedKeySource()), DspModuleNodeDefinition.ForChain("fx", () =>
                    {
                        DspChain chain = new();
                        chain.Add(new GainEffect());
                        chain.Add(new GainEffect());
                        return chain;
                    }) }, new[] { DspModuleEdgeDefinition.ForAudio("src", "fx") }, string.Empty, "fx", new[] { new DspExposedKnob("knob", new(node, key), 0.5f, 0f, 1f) });
            DspModuleDefinition root = new("Root", new[] { DspModuleNodeDefinition.ForModule("m", module, new[] { new DspKnobValue("knob", 0.75f) }) }, null, string.Empty, "m");

            // One value, applied once: a knob with no effect sets the first effect that takes the key.
            float[] output = Render(root);
            Assert.That(output[output.Length - 1], Is.EqualTo(0.75f));

            Assert.That(DspModuleFlattener.TryFlatten(root, out DspGraph graph, out DspModuleFlattenResult result), Is.True);
            Assert.That(result.TryResolvePath("m/fx", out int fx), Is.True);
            Assert.That(graph.TryGetChain(fx, out DspChain built), Is.True);
            Assert.That(built.TryGetParameter(1, "gain", out float second), Is.True);
            Assert.That(second, Is.EqualTo(string.Equals(key, "1.gain", StringComparison.Ordinal) ? 0.75f : 1f));
        }

        [TestCase(null, "gain")]
        [TestCase(" ", "gain")]
        [TestCase("src", null)]
        [TestCase("src", " ")]
        public void AnIncompleteAddressNeverReachesASource(string node, string key)
        {
            DspGraph graph = new();
            AnyKeySource source = new();
            Assert.That(graph.TryAddSource(source, "src", out _), Is.True);
            DspRenderer renderer = new();
            Assert.That(renderer.TryPrepare(graph, SampleRate, 64, 1, 1UL, 64), Is.True);
            DspLiveParameterChannel channel = new(2);
            DspParameterAddress address = new(node, key);
            Assert.That(renderer.TryWarmParameter(new("src", "any")), Is.True);
            source.Calls = 0;

            Assert.That(renderer.TryWarmParameter(address), Is.False);
            Assert.That(renderer.TrySetParameter(address, 0.5f), Is.False);
            Assert.That(renderer.TryScheduleParameter(0L, address, 0.5f), Is.False);
            Assert.That(renderer.TryApplyParameterNow(address, 0.5f), Is.False);
            Assert.That(channel.TryBind(address, out int slot), Is.False);
            Assert.That(slot, Is.EqualTo(-1));
            Assert.That(channel.TryWrite(address, 0.5f), Is.False);
            Assert.That(channel.BoundCount, Is.Zero);
            Assert.That(source.Calls, Is.Zero);
        }

        [Test]
        public void ALiveWriteToAnEffectAllocatesNothingWithAnIndexOrWithText()
        {
            DspRenderer renderer = PrepareTwoGains(out _);
            DspLiveParameterChannel channel = new(4);
            int applied = 0;
            void SetBoth()
            {
                DspParameterAddress text = new("fx", "1.gain");
                DspParameterAddress index = new("fx", "gain", 1);
                if (
                    text.Equals(index)
                    && text.GetHashCode() == index.GetHashCode()
                    && renderer.TryApplyParameterNow(text, 0.5f)
                    && renderer.TryApplyParameterNow(index, 0.25f)
                    && channel.TryWrite(text, 0.5f)
                    && channel.TryWrite(index, 0.25f)
                    && channel.TryReadNext(out DspParameterAddress read, out _)
                    && read.Equals(text)
                )
                {
                    ++applied;
                }
            }

            Assert.That(renderer.TryWarmParameter(new("fx", "1.gain")), Is.True);
            SetBoth();
            Assert.That(applied, Is.EqualTo(1));

            AllocationCounter.AssertNoAllocations(SetBoth, 10_000, "a live write to one effect of a chain");
            Assert.That(applied, Is.GreaterThan(10_000));
            Assert.That(channel.BoundCount, Is.EqualTo(1), "Both forms share one slot.");
        }

        [Test]
        public void ARefusedLiveWriteAllocatesNothing()
        {
            DspRenderer renderer = PrepareTwoGains(out _);
            DspLiveGraphProducer producer = new();
            DspGraph graph = new();
            Assert.That(graph.TryAddSource(new NumberedKeySource(), "src", out int source), Is.True);
            DspChain one = new();
            one.Add(new GainEffect());
            Assert.That(graph.TryAddNode(one, "fx", out int fx), Is.True);
            Assert.That(graph.TryAddEdge(source, fx), Is.True);
            Assert.That(producer.TryPrepare(graph, SampleRate, 64, 1, 1UL), Is.True);
            DspLiveParameterChannel channel = new(2);
            int refused = 0;
            void WriteToAMissingEffect()
            {
                DspParameterAddress missing = new("fx", "5.gain");
                if (!renderer.TryWarmParameter(missing) && !renderer.TryApplyParameterNow(missing, 0.5f) && !renderer.TryScheduleParameter(0L, missing, 0.5f))
                {
                    ++refused;
                }

                // A bound slot outlives the graph that had its effect.
                _ = channel.TryWrite(missing, 0.5f);
                _ = producer.DrainParameters(channel);
            }

            WriteToAMissingEffect();
            Assert.That(refused, Is.EqualTo(1));

            AllocationCounter.AssertNoAllocations(WriteToAMissingEffect, 10_000, "a live write to an effect that the chain does not have");
        }

        /// <summary>A custom source whose keys look like effects of a chain. It writes the sum of its levels.</summary>
        private sealed class NumberedKeySource : DspSource
        {
            public override string DisplayName => "Numbered key";

            private float _level = 1f;
            private float _second;

            public NumberedKeySource()
            {
                RegisterParameter("0.level", () => _level, value => _level = value);
                RegisterParameter("00.level", () => _second, value => _second = value);
            }

            public override void Process(float[] buffer, int offset, int count, int channels)
            {
                Array.Fill(buffer, _level + _second, offset, count);
            }

            protected override void PrepareCore(int sampleRate, int maxBlockSize, int channels) { }
        }

        /// <summary>A custom source that takes any key, so only the caller can refuse a blank one.</summary>
        private sealed class AnyKeySource : DspSource
        {
            public override string DisplayName => "Any key";

            public int Calls { get; set; }

            public override void Process(float[] buffer, int offset, int count, int channels) { }

            public override bool SupportsParameter(string parameterKey)
            {
                ++Calls;
                return true;
            }

            public override bool TryGetParameter(string parameterKey, out float value)
            {
                ++Calls;
                value = 0f;
                return true;
            }

            public override bool TrySetParameter(string parameterKey, float value)
            {
                ++Calls;
                return true;
            }

            protected override void PrepareCore(int sampleRate, int maxBlockSize, int channels) { }
        }

        private sealed class GainEffect : DspEffect
        {
            public override string DisplayName => "Gain";

            private float _gain = 1f;

            public GainEffect()
            {
                RegisterParameter("gain", () => _gain, value => _gain = value);
            }

            public override void Process(float[] buffer, int offset, int count, int channels)
            {
                for (int sample = 0; sample < count; ++sample)
                {
                    buffer[offset + sample] *= _gain;
                }
            }

            protected override void PrepareCore(int sampleRate, int maxBlockSize, int channels) { }
        }
    }
}
