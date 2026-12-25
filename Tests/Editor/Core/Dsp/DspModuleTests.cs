namespace WallstopStudios.DxAudio.Tests
{
    using System;
    using System.Collections.Generic;
    using NUnit.Framework;

    [TestFixture]
    public sealed class DspModuleTests
    {
        private const int SampleRate = 48_000;
        private const int BlockFrames = 256;
        private const int RenderFrames = 2_048;

        private static DspModuleDefinition CreateVoiceModule(string name, float frequencyHz, float cutoffHz)
        {
            return new DspModuleDefinition(name, new[] { DspModuleNodeDefinition.ForSource("osc", () =>
                    {
                        DspPolyBlepOscillator osc = new();
                        osc.FrequencyHz = frequencyHz;
                        osc.Waveform = DspWaveform.Saw;
                        return osc;
                    }), DspModuleNodeDefinition.ForChain("filter", () =>
                    {
                        DspChain chain = new();
                        DspFilter filter = new();
                        filter.Mode = DspFilterMode.LowPass;
                        filter.FrequencyHz = cutoffHz;
                        chain.Add(filter);
                        return chain;
                    }) }, new[] { DspModuleEdgeDefinition.ForAudio("osc", "filter") }, string.Empty, "filter", new[] { new DspExposedKnob("pitch", new("osc", "frequencyHz"), 330f, 20f, 4_000f), new DspExposedKnob("cutoff", new("filter", "0.frequencyHz"), cutoffHz, 40f, 18_000f) });
        }

        private static DspModuleDefinition CreateProcessorModule(string name, float cutoffHz)
        {
            return new DspModuleDefinition(name, new[] { DspModuleNodeDefinition.ForJunction("in"), DspModuleNodeDefinition.ForChain("tone", () =>
                    {
                        DspChain chain = new();
                        DspFilter filter = new();
                        filter.Mode = DspFilterMode.LowPass;
                        filter.FrequencyHz = cutoffHz;
                        chain.Add(filter);
                        return chain;
                    }) }, new[] { DspModuleEdgeDefinition.ForAudio("in", "tone") }, "in", "tone", new[] { new DspExposedKnob("cutoff", new("tone", "0.frequencyHz"), cutoffHz, 40f, 18_000f) });
        }

        private static float[] RenderGraph(DspGraph graph, int inputNode, int outputNode, ulong seed, int frames, int channels = 1)
        {
            DspRenderer renderer = new();
            Assert.That(renderer.TryPrepare(graph, inputNode, outputNode, SampleRate, BlockFrames, channels, seed, frames, out string error), Is.True, error);
            float[] output = new float[frames * channels];
            int written = renderer.Render(frames, output, 0);
            Assert.That(written, Is.EqualTo(frames));
            return output;
        }

        [Test]
        public void LocalParametersRetainTheirValueUnderAModuleInstance()
        {
            DspModuleDefinition voice = CreateVoiceModule("Voice", 220f, 1_400f);
            voice.InitialParameters = new[] { ("osc", "frequencyHz", 330f) };
            DspModuleDefinition root = new(
                "Root",
                new[] { DspModuleNodeDefinition.ForModule("voice", voice, new[] { new DspKnobValue("pitch", 440f) }) },
                null,
                string.Empty,
                "voice"
            );

            Assert.That(DspModuleFlattener.TryFlatten(root, out DspGraph graph, out DspModuleFlattenResult result), Is.True);
            Assert.That(result.TryResolvePath("voice/osc", out int index), Is.True);
            Assert.That(graph.TryGetSource(index, out DspSource source), Is.True);
            Assert.That(source.TryGetParameter("frequencyHz", out float overridden), Is.True);
            Assert.That(overridden, Is.EqualTo(440f));

            Assert.That(DspModuleFlattener.TryFlatten(voice, out graph, out result), Is.True);
            Assert.That(result.TryResolvePath("osc", out index), Is.True);
            Assert.That(graph.TryGetSource(index, out source), Is.True);
            Assert.That(source.TryGetParameter("frequencyHz", out float local), Is.True);
            Assert.That(local, Is.EqualTo(330f));
        }

        [Test]
        public void ModuleRendersBitIdenticallyToPastedContents()
        {
            DspModuleDefinition voice = CreateVoiceModule("Voice", 220f, 1_400f);
            DspModuleDefinition rootWithModule = new(
                "Root",
                new[] { DspModuleNodeDefinition.ForModule("lead", voice), DspModuleNodeDefinition.ForJunction("out") },
                new[] { DspModuleEdgeDefinition.ForAudio("lead", "out") },
                string.Empty,
                "out"
            );

            DspModuleDefinition pasted = new("Pasted", new[] { DspModuleNodeDefinition.ForSource("lead/osc", () =>
                    {
                        DspPolyBlepOscillator osc = new();
                        osc.FrequencyHz = 220f;
                        osc.Waveform = DspWaveform.Saw;
                        return osc;
                    }), DspModuleNodeDefinition.ForChain("lead/filter", () =>
                    {
                        DspChain chain = new();
                        DspFilter filter = new();
                        filter.Mode = DspFilterMode.LowPass;
                        filter.FrequencyHz = 1_400f;
                        chain.Add(filter);
                        return chain;
                    }), DspModuleNodeDefinition.ForJunction("out") }, new[] { DspModuleEdgeDefinition.ForAudio("lead/osc", "lead/filter"), DspModuleEdgeDefinition.ForAudio("lead/filter", "out") }, string.Empty, "out");

            Assert.That(DspModuleFlattener.TryFlatten(rootWithModule, out DspGraph moduleGraph, out DspModuleFlattenResult moduleResult), Is.True);
            Assert.That(DspModuleFlattener.TryFlatten(pasted, out DspGraph pastedGraph, out DspModuleFlattenResult pastedResult), Is.True);

            float[] fromModule = RenderGraph(moduleGraph, moduleResult.InputNode, moduleResult.OutputNode, 42UL, RenderFrames);
            float[] fromPasted = RenderGraph(pastedGraph, pastedResult.InputNode, pastedResult.OutputNode, 42UL, RenderFrames);

            Assert.That(fromModule, Is.EqualTo(fromPasted));
            Assert.That(moduleResult.TryResolvePath("lead/osc", out int oscIndex), Is.True);
            Assert.That(moduleGraph.GetNodePath(oscIndex), Is.EqualTo("lead/osc"));
        }

        [Test]
        public void ProcessorModuleRendersBitIdenticallyToPastedContents()
        {
            DspModuleDefinition tone = CreateProcessorModule("Tone", 900f);
            DspModuleDefinition rootWithModule = new(
                "Root",
                new[] { DspModuleNodeDefinition.ForSource("src", () => new DspNoise()), DspModuleNodeDefinition.ForModule("fx", tone), DspModuleNodeDefinition.ForJunction("out") },
                new[] { DspModuleEdgeDefinition.ForAudio("src", "fx"), DspModuleEdgeDefinition.ForAudio("fx", "out") },
                string.Empty,
                "out"
            );

            DspModuleDefinition pasted = new(
                "Pasted",
                new[]
                {
                    DspModuleNodeDefinition.ForSource("src", () => new DspNoise()),
                    DspModuleNodeDefinition.ForJunction("fx/in"),
                    DspModuleNodeDefinition.ForChain("fx/tone", () =>
                    {
                        DspChain chain = new();
                        DspFilter filter = new();
                        filter.Mode = DspFilterMode.LowPass;
                        filter.FrequencyHz = 900f;
                        chain.Add(filter);
                        return chain;
                    }),
                    DspModuleNodeDefinition.ForJunction("out"),
                },
                new[]
                {
                    DspModuleEdgeDefinition.ForAudio("src", "fx/in"),
                    DspModuleEdgeDefinition.ForAudio("fx/in", "fx/tone"),
                    DspModuleEdgeDefinition.ForAudio("fx/tone", "out"),
                },
                string.Empty,
                "out"
            );

            Assert.That(DspModuleFlattener.TryFlatten(rootWithModule, out DspGraph moduleGraph, out DspModuleFlattenResult moduleResult), Is.True);
            Assert.That(DspModuleFlattener.TryFlatten(pasted, out DspGraph pastedGraph, out DspModuleFlattenResult pastedResult), Is.True);

            float[] fromModule = RenderGraph(moduleGraph, moduleResult.InputNode, moduleResult.OutputNode, 99UL, RenderFrames);
            float[] fromPasted = RenderGraph(pastedGraph, pastedResult.InputNode, pastedResult.OutputNode, 99UL, RenderFrames);

            Assert.That(fromModule, Is.EqualTo(fromPasted));
        }

        [Test]
        public void ModuleContainingParentIsRefusedAndNamesCycleChain()
        {
            List<DspModuleNodeDefinition> childNodes = new();
            DspModuleDefinition child = new("Child", childNodes, new[] { DspModuleEdgeDefinition.ForAudio("in", "back") }, "in", "back");

            DspModuleDefinition parent = new(
                "Parent",
                new[] { DspModuleNodeDefinition.ForJunction("in"), DspModuleNodeDefinition.ForModule("sub", child) },
                new[] { DspModuleEdgeDefinition.ForAudio("in", "sub") },
                "in",
                "sub"
            );

            childNodes.Add(DspModuleNodeDefinition.ForJunction("in"));
            childNodes.Add(DspModuleNodeDefinition.ForModule("back", parent));

            Assert.That(DspModuleFlattener.TryFlatten(parent, out DspGraph graph, out DspModuleFlattenResult result), Is.False);
            Assert.That(graph == null, Is.True);
            Assert.That(result.Problems.Count, Is.GreaterThan(0));
            Assert.That(result.Problems[0], Does.Contain("Parent"));
            Assert.That(result.Problems[0], Does.Contain("Child"));
        }

        [Test]
        public void ModuleExceedingMaximumDepthIsRefusedAndNamesPath()
        {
            DspModuleDefinition leaf = CreateProcessorModule("Leaf", 1_200f);

            DspModuleDefinition atLimit = BuildChain(DspModuleFlattener.MaximumModuleDepth);
            Assert.That(DspModuleFlattener.TryFlatten(atLimit, out DspGraph okGraph, out DspModuleFlattenResult okResult), Is.True);
            Assert.That(okGraph != null, Is.True);
            Assert.That(okResult.Succeeded, Is.True);

            DspModuleDefinition overLimit = BuildChain(DspModuleFlattener.MaximumModuleDepth + 1);
            Assert.That(DspModuleFlattener.TryFlatten(overLimit, out DspGraph failGraph, out DspModuleFlattenResult failResult), Is.False);
            Assert.That(failGraph == null, Is.True);
            Assert.That(failResult.Problems.Count, Is.GreaterThan(0));
            Assert.That(failResult.Problems[0], Does.Contain("depth").IgnoreCase);
            Assert.That(failResult.Problems[0], Does.Contain("m1"));

            DspModuleDefinition BuildChain(int depth)
            {
                DspModuleDefinition current = leaf;
                for (int level = depth; 1 <= level; --level)
                {
                    string moduleName = $"L{level}";
                    current = new DspModuleDefinition(
                        moduleName,
                        new[] { DspModuleNodeDefinition.ForModule($"m{level}", current) },
                        Array.Empty<DspModuleEdgeDefinition>(),
                        $"m{level}",
                        $"m{level}"
                    );
                }

                return current;
            }
        }

        [Test]
        public void InstanceKnobOverrideChangesOnlyThatInstance()
        {
            DspModuleDefinition voice = CreateVoiceModule("Voice", 220f, 1_500f);

            DspModuleDefinition twoInstances = new(
                "Root",
                new[]
                {
                    DspModuleNodeDefinition.ForModule("high", voice, new[] { new DspKnobValue("pitch", 440f) }),
                    DspModuleNodeDefinition.ForModule("base", voice),
                    DspModuleNodeDefinition.ForJunction("mix"),
                },
                new[] { DspModuleEdgeDefinition.ForAudio("high", "mix"), DspModuleEdgeDefinition.ForAudio("base", "mix") },
                string.Empty,
                "mix"
            );

            Assert.That(DspModuleFlattener.TryFlatten(twoInstances, out DspGraph graph, out DspModuleFlattenResult result), Is.True);
            Assert.That(result.TryResolvePath("high/osc", out int highIndex), Is.True);
            Assert.That(result.TryResolvePath("base/osc", out int baseIndex), Is.True);
            Assert.That(graph.TryGetSource(highIndex, out DspSource highSource), Is.True);
            Assert.That(graph.TryGetSource(baseIndex, out DspSource baseSource), Is.True);
            Assert.That(highSource.TryGetParameter("frequencyHz", out float highFreq), Is.True);
            Assert.That(baseSource.TryGetParameter("frequencyHz", out float baseFreq), Is.True);
            Assert.That(highFreq, Is.EqualTo(440f).Within(1e-4f));
            Assert.That(baseFreq, Is.EqualTo(220f).Within(1e-4f));
        }

        [Test]
        public void TwoInstancesOfSameModuleDeriveDistinctSeedsAndOwnState()
        {
            DspModuleDefinition rain = new(
                "Rain",
                new[] { DspModuleNodeDefinition.ForSource("noise", () => new DspNoise()) },
                Array.Empty<DspModuleEdgeDefinition>(),
                string.Empty,
                "noise"
            );

            DspModuleDefinition leftRoot = new(
                "LeftRoot",
                new[] { DspModuleNodeDefinition.ForModule("rainA", rain) },
                Array.Empty<DspModuleEdgeDefinition>(),
                string.Empty,
                "rainA"
            );
            DspModuleDefinition rightRoot = new(
                "RightRoot",
                new[] { DspModuleNodeDefinition.ForModule("rainB", rain) },
                Array.Empty<DspModuleEdgeDefinition>(),
                string.Empty,
                "rainB"
            );

            Assert.That(DspModuleFlattener.TryFlatten(leftRoot, out DspGraph leftGraph, out DspModuleFlattenResult leftResult), Is.True);
            Assert.That(DspModuleFlattener.TryFlatten(rightRoot, out DspGraph rightGraph, out DspModuleFlattenResult rightResult), Is.True);

            float[] samplesA = RenderGraph(leftGraph, leftResult.InputNode, leftResult.OutputNode, 777UL, 512);
            float[] samplesB = RenderGraph(rightGraph, rightResult.InputNode, rightResult.OutputNode, 777UL, 512);

            bool anyDifference = false;
            int sampleCount = samplesA.Length;
            for (int i = 0; i < sampleCount; ++i)
            {
                if (1e-5f < Math.Abs(samplesA[i] - samplesB[i]))
                {
                    anyDifference = true;
                    break;
                }
            }

            Assert.That(anyDifference, Is.True, "two module instances at different paths must derive decorrelated seeds");
        }

        [Test]
        public void LoopThroughModuleBoundaryIsRefused()
        {
            DspModuleDefinition proc = CreateProcessorModule("Proc", 1_000f);
            DspModuleDefinition cyclic = new(
                "Cyclic",
                new[]
                {
                    DspModuleNodeDefinition.ForJunction("in"),
                    DspModuleNodeDefinition.ForJunction("a"),
                    DspModuleNodeDefinition.ForModule("m", proc),
                    DspModuleNodeDefinition.ForJunction("out"),
                },
                new[]
                {
                    DspModuleEdgeDefinition.ForAudio("in", "a"),
                    DspModuleEdgeDefinition.ForAudio("a", "m"),
                    DspModuleEdgeDefinition.ForAudio("m", "a"),
                    DspModuleEdgeDefinition.ForAudio("m", "out"),
                },
                "in",
                "out"
            );

            Assert.That(DspModuleFlattener.TryFlatten(cyclic, out DspGraph graph, out DspModuleFlattenResult result), Is.False);
            Assert.That(graph == null, Is.True);
            Assert.That(result.Problems.Count, Is.GreaterThan(0));
        }

        [Test]
        public void InvalidKnobOverridesAreRefused()
        {
            DspModuleDefinition voice = CreateVoiceModule("Voice", 220f, 1_500f);

            DspModuleDefinition unknownKnob = new(
                "UnknownKnob",
                new[] { DspModuleNodeDefinition.ForModule("v", voice, new[] { new DspKnobValue("missing", 100f) }) },
                Array.Empty<DspModuleEdgeDefinition>(),
                string.Empty,
                "v"
            );

            Assert.That(DspModuleFlattener.TryFlatten(unknownKnob, out _, out DspModuleFlattenResult unknownResult), Is.False);
            Assert.That(unknownResult.Problems[0], Does.Contain("missing"));

            DspModuleDefinition outOfRange = new(
                "OutOfRange",
                new[] { DspModuleNodeDefinition.ForModule("v", voice, new[] { new DspKnobValue("pitch", 99_999f) }) },
                Array.Empty<DspModuleEdgeDefinition>(),
                string.Empty,
                "v"
            );

            Assert.That(DspModuleFlattener.TryFlatten(outOfRange, out _, out DspModuleFlattenResult rangeResult), Is.False);
            Assert.That(rangeResult.Problems[0], Does.Contain("pitch"));
        }

        [Test]
        public void SourceOnlyModuleRefusesIncomingAudioEdge()
        {
            DspModuleDefinition voice = CreateVoiceModule("Voice", 220f, 1_500f);
            DspModuleDefinition invalid = new(
                "Invalid",
                new[] { DspModuleNodeDefinition.ForJunction("in"), DspModuleNodeDefinition.ForModule("v", voice) },
                new[] { DspModuleEdgeDefinition.ForAudio("in", "v") },
                "in",
                "v"
            );

            Assert.That(DspModuleFlattener.TryFlatten(invalid, out DspGraph graph, out DspModuleFlattenResult result), Is.False);
            Assert.That(graph == null, Is.True);
            Assert.That(result.Problems.Count, Is.GreaterThan(0));
        }

        [Test]
        public void NestedModulesSupportChainedPathsAndOuterOverrides()
        {
            DspModuleDefinition inner = CreateVoiceModule("Inner", 110f, 800f);
            DspModuleDefinition middle = new(
                "Middle",
                new[] { DspModuleNodeDefinition.ForModule("kick", inner, new[] { new DspKnobValue("pitch", 80f) }) },
                Array.Empty<DspModuleEdgeDefinition>(),
                string.Empty,
                "kick",
                new[] { new DspExposedKnob("kickPitch", new("kick/osc", "frequencyHz"), 80f, 30f, 300f) }
            );
            DspModuleDefinition outer = new(
                "Outer",
                new[] { DspModuleNodeDefinition.ForModule("drums", middle, new[] { new DspKnobValue("kickPitch", 55f) }) },
                Array.Empty<DspModuleEdgeDefinition>(),
                string.Empty,
                "drums"
            );

            Assert.That(DspModuleFlattener.TryFlatten(outer, out DspGraph graph, out DspModuleFlattenResult result), Is.True);
            Assert.That(result.TryResolvePath("drums/kick/osc", out int oscIndex), Is.True);
            Assert.That(graph.TryGetSource(oscIndex, out DspSource source), Is.True);
            Assert.That(source.TryGetParameter("frequencyHz", out float freq), Is.True);
            Assert.That(freq, Is.EqualTo(55f).Within(1e-4f));
        }

        [Test]
        public void ModulationEdgesInsideModuleFlattenAndModulateTarget()
        {
            DspModuleDefinition staticRoot = BuildModulatedRoot(0f);
            DspModuleDefinition modulatedRoot = BuildModulatedRoot(600f);

            Assert.That(DspModuleFlattener.TryFlatten(staticRoot, out DspGraph staticGraph, out DspModuleFlattenResult staticResult), Is.True);
            Assert.That(DspModuleFlattener.TryFlatten(modulatedRoot, out DspGraph modGraph, out DspModuleFlattenResult modResult), Is.True);

            float[] staticOut = RenderGraph(staticGraph, staticResult.InputNode, staticResult.OutputNode, 123UL, RenderFrames);
            float[] modOut = RenderGraph(modGraph, modResult.InputNode, modResult.OutputNode, 123UL, RenderFrames);

            float maxDiff = 0f;
            int sampleCount = staticOut.Length;
            for (int index = 0; index < sampleCount; ++index)
            {
                float diff = Math.Abs(staticOut[index] - modOut[index]);
                if (maxDiff < diff)
                {
                    maxDiff = diff;
                }
            }

            Assert.That(0.01f < maxDiff, Is.True, "LFO modulation wire inside module must alter the filtered output");

            static DspModuleDefinition BuildModulatedRoot(float attenuator)
            {
                DspModuleDefinition modulatedVoice = new(
                    "ModVoice",
                    new[] { DspModuleNodeDefinition.ForSource("noise", () => new DspNoise()), DspModuleNodeDefinition.ForSource("lfo", () =>
                        {
                            DspLfo lfo = new();
                            lfo.FrequencyHz = 4f;
                            return lfo;
                        }), DspModuleNodeDefinition.ForChain("filter", () =>
                        {
                            DspChain chain = new();
                            DspFilter filter = new();
                            filter.Mode = DspFilterMode.LowPass;
                            filter.FrequencyHz = 1_000f;
                            chain.Add(filter);
                            return chain;
                        }) },
                    new[]
                    {
                        DspModuleEdgeDefinition.ForAudio("noise", "filter"),
                        DspModuleEdgeDefinition.ForModulation("lfo", new("filter", "frequencyHz", 0), attenuator, 1_000f),
                    },
                    string.Empty,
                    "filter"
                );

                return new DspModuleDefinition(
                    "Root",
                    new[] { DspModuleNodeDefinition.ForModule("pad", modulatedVoice) },
                    Array.Empty<DspModuleEdgeDefinition>(),
                    string.Empty,
                    "pad"
                );
            }
        }

        [Test]
        public void FlattenedMultiModuleBedBuildsAndOverBudgetIsRefused()
        {
            DspModuleDefinition voice = CreateVoiceModule("Voice", 220f, 1_400f);
            List<DspModuleNodeDefinition> bedNodes = new();
            List<DspModuleEdgeDefinition> bedEdges = new();
            const int ModuleCount = 12;
            for (int i = 0; i < ModuleCount; ++i)
            {
                string name = $"v{i}";
                bedNodes.Add(DspModuleNodeDefinition.ForModule(name, voice));
                bedEdges.Add(DspModuleEdgeDefinition.ForAudio(name, "mix"));
            }

            bedNodes.Add(DspModuleNodeDefinition.ForJunction("mix"));
            DspModuleDefinition bed = new("Bed", bedNodes, bedEdges, string.Empty, "mix");

            Assert.That(DspModuleFlattener.TryFlatten(bed, out DspGraph graph, out DspModuleFlattenResult result), Is.True);
            Assert.That(graph.NodeCount, Is.EqualTo((ModuleCount * 2) + 1));
            Assert.That(graph.TryPrepare(SampleRate, BlockFrames, 2, result.InputNode, result.OutputNode), Is.True);

            List<DspModuleNodeDefinition> overNodes = new();
            List<DspModuleEdgeDefinition> overEdges = new();
            int overCount = (DspGraph.MaximumNodes / 2) + 1;
            for (int i = 0; i < overCount; ++i)
            {
                string name = $"v{i}";
                overNodes.Add(DspModuleNodeDefinition.ForModule(name, voice));
                overEdges.Add(DspModuleEdgeDefinition.ForAudio(name, "mix"));
            }

            overNodes.Add(DspModuleNodeDefinition.ForJunction("mix"));
            DspModuleDefinition overBudget = new("OverBudget", overNodes, overEdges, string.Empty, "mix");

            Assert.That(DspModuleFlattener.TryFlatten(overBudget, out DspGraph failGraph, out DspModuleFlattenResult failResult), Is.False);
            Assert.That(failGraph == null, Is.True);
            Assert.That(failResult.Problems.Count, Is.GreaterThan(0));
            Assert.That(failResult.Problems[0], Does.Contain($"{DspGraph.MaximumNodes}"));
        }

        [Test]
        public void ModulationEdgeTargetingModuleIsRefused()
        {
            DspModuleDefinition voice = CreateVoiceModule("Voice", 220f, 1_400f);
            DspModuleDefinition root = new(
                "Root",
                new[] { DspModuleNodeDefinition.ForSource("lfo", () => new DspLfo()), DspModuleNodeDefinition.ForModule("v", voice) },
                new[] { DspModuleEdgeDefinition.ForModulation("lfo", new("v", "frequencyHz"), 100f, 220f) },
                string.Empty,
                "v"
            );

            Assert.That(DspModuleFlattener.TryFlatten(root, out DspGraph graph, out DspModuleFlattenResult result), Is.False);
            Assert.That(graph == null, Is.True);
            Assert.That(result.Problems.Count, Is.GreaterThan(0));
            Assert.That(result.Problems[0], Does.Contain("v"));
        }

        [Test]
        public void TwoSiblingInstancesInSameGraphOwnStateAndDeriveDistinctSeeds()
        {
            DspModuleDefinition rain = new(
                "Rain",
                new[] { DspModuleNodeDefinition.ForSource("noise", () => new DspNoise()) },
                Array.Empty<DspModuleEdgeDefinition>(),
                string.Empty,
                "noise"
            );

            DspModuleDefinition shared = new(
                "Shared",
                new[] { DspModuleNodeDefinition.ForModule("rainA", rain), DspModuleNodeDefinition.ForModule("rainB", rain), DspModuleNodeDefinition.ForJunction("mix") },
                new[] { DspModuleEdgeDefinition.ForAudio("rainA", "mix"), DspModuleEdgeDefinition.ForAudio("rainB", "mix") },
                string.Empty,
                "mix"
            );

            Assert.That(DspModuleFlattener.TryFlatten(shared, out DspGraph graph, out DspModuleFlattenResult result), Is.True);
            Assert.That(result.TryResolvePath("rainA/noise", out int aIndex), Is.True);
            Assert.That(result.TryResolvePath("rainB/noise", out int bIndex), Is.True);
            Assert.That(graph.TryGetSource(aIndex, out DspSource sourceA), Is.True);
            Assert.That(graph.TryGetSource(bIndex, out DspSource sourceB), Is.True);
            Assert.That(sourceA, Is.Not.SameAs(sourceB));

            DspRenderer renderer = new();
            Assert.That(renderer.TryPrepare(graph, result.InputNode, result.OutputNode, SampleRate, BlockFrames, 1, 777UL, 256, out string error), Is.True, error);
            Assert.That(sourceA.Seed, Is.Not.EqualTo(sourceB.Seed));
        }

        [Test]
        public void DuplicateKnobOverrideAndInvalidExposedKnobsAreRefused()
        {
            DspModuleDefinition voice = CreateVoiceModule("Voice", 220f, 1_400f);

            DspModuleDefinition duplicateOverride = new(
                "DupOverride",
                new[] { DspModuleNodeDefinition.ForModule("v", voice, new[] { new DspKnobValue("pitch", 300f), new DspKnobValue("pitch", 400f) }) },
                Array.Empty<DspModuleEdgeDefinition>(),
                string.Empty,
                "v"
            );

            Assert.That(DspModuleFlattener.TryFlatten(duplicateOverride, out _, out DspModuleFlattenResult dupResult), Is.False);
            Assert.That(dupResult.Problems[0], Does.Contain("pitch"));

            DspModuleDefinition invalidExposed = new(
                "InvalidExposed",
                new[] { DspModuleNodeDefinition.ForSource("osc", () => new DspPolyBlepOscillator()) },
                Array.Empty<DspModuleEdgeDefinition>(),
                string.Empty,
                "osc",
                new[]
                {
                    new DspExposedKnob("badBounds", new("osc", "frequencyHz"), 100f, 200f, 50f),
                    new DspExposedKnob("missingNode", new("ghost", "frequencyHz"), 100f, 20f, 500f),
                    new DspExposedKnob("missingParam", new("osc", "noSuchParam"), 100f, 20f, 500f),
                }
            );

            IReadOnlyList<string> problems = DspModuleFlattener.FindProblems(invalidExposed);
            Assert.That(problems.Count, Is.EqualTo(3));
        }

        [TestCase("gain", false, TestName = "AStageCannotEditItsChainFromAFlattenParameterCall(every stage, write)")]
        [TestCase("0.gain", false, TestName = "AStageCannotEditItsChainFromAFlattenParameterCall(one stage, write)")]
        [TestCase("gain", true, TestName = "AStageCannotEditItsChainFromAFlattenParameterCall(every stage, read)")]
        [TestCase("0.gain", true, TestName = "AStageCannotEditItsChainFromAFlattenParameterCall(one stage, read)")]
        public void AStageCannotEditItsChainFromAFlattenParameterCall(string parameterKey, bool onRead)
        {
            ChainEditingEffect stage = new();
            DspChain built = null;
            DspModuleDefinition tone = new("Tone", new[] { DspModuleNodeDefinition.ForJunction("in"), DspModuleNodeDefinition.ForChain("tone", () =>
                    {
                        built = new DspChain();
                        built.Add(stage);
                        stage.Chain = built;
                        return built;
                    }) }, new[] { DspModuleEdgeDefinition.ForAudio("in", "tone") }, "in", "tone", onRead ? new[] { new DspExposedKnob("level", new("tone", parameterKey), 1f, 0f, 2f) } : null);
            if (!onRead)
            {
                tone.InitialParameters = new[] { ("tone", parameterKey, 0.5f) };
            }

            Assert.That(DspModuleFlattener.TryFlatten(tone, out DspGraph graph, out DspModuleFlattenResult result), Is.True, string.Join("; ", result.Problems));
            Assert.That(graph != null, Is.True);
            Assert.That(stage.Refused, Is.True, "the chain refuses an edit from its own parameter call");
            Assert.That(built.Count, Is.EqualTo(1));
        }

        [Test]
        public void BypassingNodeDoesNotFailExposedKnobValidation()
        {
            DspModuleDefinition tone = CreateProcessorModule("Tone", 900f);
            DspModuleDefinition root = new(
                "Root",
                new[]
                {
                    DspModuleNodeDefinition.ForJunction("in"),
                    DspModuleNodeDefinition.ForModule("fx", tone, new[] { new DspKnobValue("cutoff", 600f) }),
                    DspModuleNodeDefinition.ForJunction("out"),
                },
                new[] { DspModuleEdgeDefinition.ForAudio("in", "fx"), DspModuleEdgeDefinition.ForAudio("fx", "out") },
                "in",
                "out"
            );

            HashSet<string> bypassed = new(StringComparer.Ordinal) { "fx/tone" };
            Assert.That(DspModuleFlattener.TryFlatten(root, out DspGraph graph, out DspModuleFlattenResult result, 0UL, bypassed), Is.True);
            Assert.That(graph != null, Is.True);
            Assert.That(result.Succeeded, Is.True);
        }

        [Test]
        public void KnobTargetCannotResolveOutsideOwningModuleInstance()
        {
            DspModuleDefinition badModule = new(
                "BadModule",
                new[] { DspModuleNodeDefinition.ForJunction("tone") },
                Array.Empty<DspModuleEdgeDefinition>(),
                "tone",
                "tone",
                new[] { new DspExposedKnob("pitch", new("osc", "frequencyHz"), 220f, 40f, 4_000f) }
            );

            DspModuleDefinition root = new(
                "Root",
                new[]
                {
                    DspModuleNodeDefinition.ForSource("m/osc", () => new DspPolyBlepOscillator()),
                    DspModuleNodeDefinition.ForModule("m", badModule, new[] { new DspKnobValue("pitch", 440f) }),
                    DspModuleNodeDefinition.ForJunction("out"),
                },
                new[] { DspModuleEdgeDefinition.ForAudio("m/osc", "m"), DspModuleEdgeDefinition.ForAudio("m", "out") },
                string.Empty,
                "out"
            );

            Assert.That(DspModuleFlattener.TryFlatten(root, out DspGraph graph, out DspModuleFlattenResult result), Is.False);
            Assert.That(graph == null, Is.True);
            Assert.That(result.Problems.Count, Is.GreaterThan(0));
            Assert.That(result.Problems[0], Does.Contain("m/osc"));
        }

        [Test]
        public void TypedNodeFactoriesRejectNullPayloads()
        {
            Assert.Throws<ArgumentNullException>(() => DspModuleNodeDefinition.ForChain("c", null));
            Assert.Throws<ArgumentNullException>(() => DspModuleNodeDefinition.ForSource("s", null));
            Assert.Throws<ArgumentNullException>(() => DspModuleNodeDefinition.ForModule("m", null));
        }

        private sealed class ChainEditingEffect : DspEffect
        {
            public override string DisplayName => "Chain editing";

            public DspChain Chain { get; set; }

            public bool Refused { get; private set; }

            public override bool TrySetParameter(string parameterKey, float value)
            {
                TryEditChain();
                return true;
            }

            public override bool TryGetParameter(string parameterKey, out float value)
            {
                TryEditChain();
                value = 1f;
                return true;
            }

            public override void Process(float[] buffer, int offset, int count, int channels) { }

            protected override void PrepareCore(int sampleRate, int maxBlockSize, int channels) { }

            private void TryEditChain()
            {
                try
                {
                    Chain.Add(new DspLimiter());
                }
                catch (InvalidOperationException)
                {
                    Refused = true;
                }
            }
        }
    }
}
