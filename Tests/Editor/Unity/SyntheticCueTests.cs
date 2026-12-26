namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System;
    using System.Collections.Generic;
    using System.Text;
    using NUnit.Framework;
    using UnityEditor;
    using UnityEngine;
    using UnityEngine.UIElements;
    using WallstopStudios.DxAudio.Editor;
    using static WallstopStudios.DxAudio.Editor.DxAudioValidation;
    using Stopwatch = System.Diagnostics.Stopwatch;

    /// <summary>Covers R5 source assets, source-rooted graph assets, clip sink, warm cache, synthetic cues, and Web capability diagnostics.</summary>
    public sealed class SyntheticCueTests
    {
        private static DspGraphAsset CreateImpactGraph(MadeObjects made, float frequencyHz = 280f, float cutoffHz = 3_200f)
        {
            DspResonatorBankAsset resonator = made.Track(
                DspResonatorBankAsset.Create(
                    new DspResonatorBankOptions
                    {
                        ModeCount = 6,
                        BaseFrequencyHz = frequencyHz,
                        DecaySeconds = 0.25f,
                        Velocity = 0.85f,
                    }
                )
            );
            DspFilterAsset filter = made.Track(DspFilterAsset.Create(new DspFilterOptions { FrequencyHz = cutoffHz }));
            DspChainAsset chain = made.Track(DspChainAsset.Create(new(filter)));
            return made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[] { DspGraphNode.ForSource("hit", resonator), new DspGraphNode("out", chain) },
                        Edges = new[] { new DspGraphEdge("hit", "out") },
                        OutputNode = "out",
                    }
                )
            );
        }

        private static AudioClip Clip(MadeObjects made)
        {
            return made.Track(AudioClip.Create("test clip", 400, 1, 8_000, stream: false));
        }

        private static DspGraphAsset CreateNoiseGraph(MadeObjects made)
        {
            DspNoiseAsset noise = made.Track(DspNoiseAsset.Create(new DspNoiseOptions { Color = DspNoiseColor.Pink, Gain = 0.5f }));
            return made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[] { DspGraphNode.ForSource("noise", noise), new DspGraphNode("out", null) },
                        Edges = new[] { new DspGraphEdge("noise", "out") },
                        OutputNode = "out",
                    }
                )
            );
        }

        /// <summary>
        /// Managed heap growth across <paramref name="action"/>, counting garbage it leaves uncollected. A collection inside can only
        /// lower the reading; <paramref name="collections"/> reports how many completed there, for a failure to explain itself.
        /// </summary>
        private static long HeapGrowth(Action action, out int collections)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            int collectionsBefore = GC.CollectionCount(0);
            long before = GC.GetTotalMemory(false);
            action();
            long growth = GC.GetTotalMemory(false) - before;
            collections = GC.CollectionCount(0) - collectionsBefore;
            return growth;
        }

        /// <summary>
        /// What <see cref="DspClipSink.TryRender"/> did before #227: render a managed copy of the whole clip, write it once, drop it.
        /// Nothing allocates after the copy dies.
        /// </summary>
        private static bool TryRenderThroughOneWholeCopy(SfxRenderRecipe recipe, out AudioClip clip, out string error)
        {
            if (!DspClipSink.TryRenderPcm(recipe, out float[] pcm, out int frames, out int channels, out int rate, out string renderError))
            {
                clip = null;
                error = renderError;
                return false;
            }

            AudioClip created = AudioClip.Create("whole copy", frames, channels, rate, stream: false);
            bool written = created.SetData(pcm, 0);
            clip = created;
            error = written ? string.Empty : "AudioClip.SetData refused the whole copy.";
            return written;
        }

        private static IEnumerable<TestCaseData> ClipStreamCases()
        {
            // TryRender writes the clip in chunks of DspClipSink.ClipChunkFrames: less than one, exactly two, and two plus a tail.
            yield return new TestCaseData(DspClipSink.ClipChunkFrames / 2, 1, 0f).SetName("ClipStream.BelowOneChunk");
            yield return new TestCaseData(2 * DspClipSink.ClipChunkFrames, 1, 0f).SetName("ClipStream.TwoWholeChunks");
            yield return new TestCaseData((2 * DspClipSink.ClipChunkFrames) + 1_000, 1, 0f).SetName("ClipStream.ChunksAndTail");
            yield return new TestCaseData((2 * DspClipSink.ClipChunkFrames) + 1_000, 2, -6f).SetName("ClipStream.StereoTailAttenuated");
        }

        [Test]
        public void SourceAssetsBuildConfiguredSourcesAndDescribeTheirSettings()
        {
            using MadeObjects made = new();
            DspAdEnvelopeAsset env = made.Track(
                DspAdEnvelopeAsset.Create(
                    new DspAdEnvelopeOptions
                    {
                        AttackSeconds = 0.01f,
                        DecaySeconds = 0.4f,
                        Curve = DspEnvelopeCurve.Linear,
                    }
                )
            );
            DspNoiseAsset noise = made.Track(DspNoiseAsset.Create(new DspNoiseOptions { Color = DspNoiseColor.Pink, Gain = 0.6f }));
            DspPolyBlepOscillatorAsset osc = made.Track(
                DspPolyBlepOscillatorAsset.Create(
                    new DspPolyBlepOscillatorOptions
                    {
                        Waveform = DspWaveform.Pulse,
                        FrequencyHz = 330f,
                        PulseWidth = 0.25f,
                        Gain = 0.7f,
                    }
                )
            );
            DspPolyBlepOscillatorAsset sine = made.Track(DspPolyBlepOscillatorAsset.Create(new DspPolyBlepOscillatorOptions { Waveform = DspWaveform.Sine, FrequencyHz = 330f }));
            DspResonatorBankAsset res = made.Track(
                DspResonatorBankAsset.Create(
                    new DspResonatorBankOptions
                    {
                        ModeCount = 5,
                        BaseFrequencyHz = 440f,
                        RatioSet = DspResonatorRatioSet.Glass,
                        DecaySeconds = 0.5f,
                        BrightnessTilt = 0.2f,
                        DampingSpread = 0.4f,
                        Excitation = DspResonatorExcitation.Click,
                        ExcitationDurationSeconds = 0.002f,
                        Velocity = 0.75f,
                    }
                )
            );

            DspAdEnvelope builtEnv = env.CreateSource() as DspAdEnvelope;
            DspNoise builtNoise = noise.CreateSource() as DspNoise;
            DspPolyBlepOscillator builtOsc = osc.CreateSource() as DspPolyBlepOscillator;
            DspResonatorBank builtRes = res.CreateSource() as DspResonatorBank;

            Assert.That(builtEnv != null, Is.True);
            Assert.That(builtEnv.AttackSeconds, Is.EqualTo(0.01f).Within(1e-5f));
            Assert.That(builtEnv.DecaySeconds, Is.EqualTo(0.4f).Within(1e-5f));
            Assert.That(builtEnv.Curve, Is.EqualTo(DspEnvelopeCurve.Linear));
            Assert.That(env.Describe(), Does.Contain("linear"));

            Assert.That(builtNoise != null, Is.True);
            Assert.That(builtNoise.Color, Is.EqualTo(DspNoiseColor.Pink));
            Assert.That(builtNoise.Gain, Is.EqualTo(0.6f).Within(1e-5f));
            Assert.That(noise.Describe(), Does.Contain("pink"));

            Assert.That(builtOsc != null, Is.True);
            Assert.That(builtOsc.Waveform, Is.EqualTo(DspWaveform.Pulse));
            Assert.That(builtOsc.FrequencyHz, Is.EqualTo(330f).Within(1e-4f));
            Assert.That(builtOsc.PulseWidth, Is.EqualTo(0.25f).Within(1e-5f));
            Assert.That(builtOsc.Gain, Is.EqualTo(0.7f).Within(1e-5f));
            Assert.That(((DspPolyBlepOscillator)sine.CreateSource()).Waveform, Is.EqualTo(DspWaveform.Sine));
            Assert.That(sine.Describe(), Does.StartWith("sine 330"));
            Assert.That(osc.Describe(), Does.Contain("pulse"));

            Assert.That(builtRes != null, Is.True);
            Assert.That(builtRes.ModeCount, Is.EqualTo(5));
            Assert.That(builtRes.BaseFrequencyHz, Is.EqualTo(440f).Within(1e-4f));
            Assert.That(builtRes.RatioSet, Is.EqualTo(DspResonatorRatioSet.Glass));
            Assert.That(builtRes.Velocity, Is.EqualTo(0.75f).Within(1e-5f));
            Assert.That(res.Describe(), Does.Contain("glass"));
        }

        [Test]
        public void SourceRootedGraphAssetBuildsValidatesAndRefusesInvalidWiring()
        {
            using MadeObjects made = new();
            DspGraphAsset valid = CreateImpactGraph(made);
            Assert.That(valid.HasSourceNodes, Is.True);
            Assert.That(valid.FindProblems(), Is.Empty);
            Assert.That(valid.TryCreateGraph(out DspGraph built), Is.True);
            Assert.That(built.TryFindNode("hit", out int hitIndex), Is.True);
            Assert.That(built.TryGetSource(hitIndex, out _), Is.True);

            DspNoiseAsset noise = made.Track(DspNoiseAsset.Create(DspNoiseOptions.Default));
            DspChainAsset chain = made.Track(DspChainAsset.Create(new(made.Track(DspLimiterAsset.Create(DspLimiterOptions.Default)))));
            DspGraphAsset incomingToSource = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[] { DspGraphNode.ForSource("a", noise), DspGraphNode.ForSource("b", noise), new DspGraphNode("out", null) },
                        Edges = new[] { new DspGraphEdge("a", "b"), new DspGraphEdge("b", "out") },
                        OutputNode = "out",
                    }
                )
            );
            Assert.That(string.Join(" ", incomingToSource.FindProblems()), Does.Contain("source node \"b\""));

            DspGraphAsset sourceAsInput = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[] { DspGraphNode.ForSource("src", noise), new DspGraphNode("out", chain) },
                        Edges = new[] { new DspGraphEdge("src", "out") },
                        InputNode = "src",
                        OutputNode = "out",
                    }
                )
            );
            Assert.That(sourceAsInput.TryCreateGraph(out _), Is.False);
            Assert.That(string.Join(" ", sourceAsInput.FindProblems()), Does.Contain("cannot accept external input"));

            DspGraphNode conflicted = new("both", chain);
            DspGraphAsset conflictedGraph = made.Track(DspGraphAsset.Create(new DspGraphOptions { Nodes = new[] { conflicted }, OutputNode = "both" }));
            SerializedObject serialized = new(conflictedGraph);
            serialized.FindProperty("_nodes").GetArrayElementAtIndex(0).FindPropertyRelative("_source").objectReferenceValue = noise;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            Assert.That(conflictedGraph.TryCreateGraph(out _), Is.False);
            Assert.That(string.Join(" ", conflictedGraph.FindProblems()), Does.Contain("both a chain and a source"));
        }

        [Test]
        public void ClipSinkRendersDeterministicAudioAndAppliesKnobsAndAttenuation()
        {
            using MadeObjects made = new();
            DspGraphAsset graph = CreateImpactGraph(made);
            SfxRenderKnob[] knobs = { new(new("hit", "baseFrequencyHz"), 410f), new(new("out", "frequencyHz", 0), 5_000f) };
            SfxRenderRecipe first = new(
                new(graph)
                {
                    Seed = 123UL,
                    LengthSeconds = 0.1f,
                    SampleRate = 16_000,
                    Channels = 1,
                    Knobs = knobs,
                }
            );
            SfxRenderRecipe second = new(
                new(graph)
                {
                    Seed = 123UL,
                    LengthSeconds = 0.1f,
                    SampleRate = 16_000,
                    Channels = 1,
                    Knobs = knobs,
                }
            );
            SfxRenderRecipe attenuated = new(
                new(graph)
                {
                    Seed = 123UL,
                    LengthSeconds = 0.1f,
                    SampleRate = 16_000,
                    Channels = 1,
                    AttenuationDecibels = -6f,
                    Knobs = knobs,
                }
            );
            SfxRenderRecipe otherSeed = new(
                new(graph)
                {
                    Seed = 999UL,
                    LengthSeconds = 0.1f,
                    SampleRate = 16_000,
                    Channels = 1,
                    Knobs = knobs,
                }
            );

            Assert.That(DspClipSink.TryRenderPcm(first, out float[] pcmA, out int framesA, out int chA, out int rateA, out string errA), Is.True, errA);
            Assert.That(DspClipSink.TryRenderPcm(second, out float[] pcmB, out _, out _, out _, out string errB), Is.True, errB);
            Assert.That(DspClipSink.TryRenderPcm(attenuated, out float[] pcmQuiet, out _, out _, out _, out string errQ), Is.True, errQ);
            Assert.That(DspClipSink.TryRenderPcm(otherSeed, out float[] pcmOther, out _, out _, out _, out string errO), Is.True, errO);

            Assert.That(framesA, Is.EqualTo(1_600));
            Assert.That(chA, Is.EqualTo(1));
            Assert.That(rateA, Is.EqualTo(16_000));
            Assert.That(pcmA, Is.EqualTo(pcmB), "same graph, seed, and knobs must render identically");

            float peak = 0f;
            bool differsBySeed = false;
            float expectedScale = AudioMath.DecibelsToLinear(-6f);
            for (int index = 0, sampleCount = pcmA.Length; index < sampleCount; ++index)
            {
                float abs = Mathf.Abs(pcmA[index]);
                if (peak < abs)
                {
                    peak = abs;
                }

                if (1e-6f < Mathf.Abs(pcmA[index] - pcmOther[index]))
                {
                    differsBySeed = true;
                }

                Assert.That(pcmQuiet[index], Is.EqualTo(pcmA[index] * expectedScale).Within(1e-6f));
            }

            Assert.That(0.01f < peak, Is.True, "rendered synthetic impact must be audible");
            Assert.That(differsBySeed, Is.True, "different seeds must produce distinct stochastic strikes");

            Assert.That(DspClipSink.TryRender(first, out AudioClip clip, out string clipError), Is.True, clipError);
            made.Track(clip);
            Assert.That(clip != null, Is.True);
            Assert.That(clip.samples, Is.EqualTo(1_600));
            Assert.That(clip.channels, Is.EqualTo(1));
            Assert.That(clip.frequency, Is.EqualTo(16_000));
        }

        [TestCaseSource(nameof(ClipStreamCases))]
        public void ClipSinkStreamsTheSameSamplesIntoTheClipAsTryRenderPcm(int frames, int channels, float attenuationDecibels)
        {
            const int SampleRate = 16_000;
            using MadeObjects made = new();
            DspGraphAsset graph = CreateNoiseGraph(made);
            SfxRenderRecipe recipe = new(
                new(graph)
                {
                    Seed = 31UL,
                    LengthSeconds = (float)frames / SampleRate,
                    SampleRate = SampleRate,
                    Channels = channels,
                    AttenuationDecibels = attenuationDecibels,
                }
            );

            Assert.That(DspClipSink.TryRenderPcm(recipe, out float[] pcm, out int renderedFrames, out _, out _, out string pcmError), Is.True, pcmError);
            Assert.That(DspClipSink.TryRender(recipe, out AudioClip clip, out string clipError), Is.True, clipError);
            made.Track(clip);

            Assert.That(renderedFrames, Is.EqualTo(frames));
            Assert.That(
                0.01f < AudioMeasure.MeasureLevel(pcm, pcm.Length - (1_000 * channels), 1_000 * channels, channels).Peak,
                Is.True,
                "the tail must be loud enough to show a bad write"
            );
            // A lost, short, or wrapped chunk moves samples by about 0.1. The tolerance only allows for how Unity stores clip samples.
            float[] clipSamples = new float[pcm.Length];
            Assert.That(clip.samples, Is.EqualTo(frames));
            Assert.That(clip.GetData(clipSamples, 0), Is.True);
            Assert.That(clipSamples, Is.EqualTo(pcm).Within(1e-4f));
        }

        [Test]
        public void ClipSinkStreamingCostsAboutAsMuchAsOneWholeClipWrite()
        {
            /*
                30 s of mono at 48 kHz streams as 352 chunks. If each SetData cost grew with the clip, streaming would cost 352
                whole-clip copies (about 2 GB) against one; a fixed cost per call stays far inside the bound.
            */
            const int SampleRate = 48_000;
            using MadeObjects made = new();
            DspGraphAsset graph = CreateNoiseGraph(made);
            SfxRenderRecipe recipe = new(
                new(graph)
                {
                    Seed = 5UL,
                    LengthSeconds = 30f,
                    SampleRate = SampleRate,
                    Channels = 1,
                }
            );
            double streamedMilliseconds = double.MaxValue;
            double wholeMilliseconds = double.MaxValue;
            for (int round = 0; round < 3; ++round)
            {
                Stopwatch watch = Stopwatch.StartNew();
                Assert.That(DspClipSink.TryRender(recipe, out AudioClip streamed, out string error), Is.True, error);
                streamedMilliseconds = Math.Min(streamedMilliseconds, watch.Elapsed.TotalMilliseconds);
                made.Track(streamed);

                watch.Restart();
                Assert.That(DspClipSink.TryRenderPcm(recipe, out float[] pcm, out int frames, out int channels, out int rate, out string pcmError), Is.True, pcmError);
                AudioClip whole = made.Track(AudioClip.Create("whole clip", frames, channels, rate, stream: false));
                Assert.That(whole.SetData(pcm, 0), Is.True);
                wholeMilliseconds = Math.Min(wholeMilliseconds, watch.Elapsed.TotalMilliseconds);
            }

            TestContext.Out.WriteLine($"30 s mono clip, best of 3: streamed {streamedMilliseconds:0.0} ms, one whole write {wholeMilliseconds:0.0} ms");
            Assert.That(
                streamedMilliseconds <= (2d * wholeMilliseconds) + 50d,
                Is.True,
                $"streamed {streamedMilliseconds:0.0} ms against one whole write {wholeMilliseconds:0.0} ms"
            );
        }

        [Test]
        public void ClipSinkRenderLeavesNoManagedCopyOfTheWholeClip()
        {
            const int SampleRate = 48_000;
            const long WholeClipBytes = 60L * SampleRate * sizeof(float);
            using MadeObjects made = new();
            SfxRenderRecipe recipe = new(
                new(CreateNoiseGraph(made))
                {
                    Seed = 9UL,
                    LengthSeconds = 60f,
                    SampleRate = SampleRate,
                    Channels = 1,
                }
            );

            /*
                Positive control: the probe must see the dead 11.5 MB copy that the old path left for the collector. Both actions only
                store their results, so nothing on this thread allocates between a copy dying and the closing read, and Boehm
                collects only when something allocates. The assertions run after both readings.
            */
            bool copied = false;
            AudioClip copyClip = null;
            string copyError = null;
            long wholeCopy = HeapGrowth(
                () =>
                {
                    copied = TryRenderThroughOneWholeCopy(recipe, out copyClip, out copyError);
                },
                out int copyCollections
            );
            if (copyClip != null)
            {
                made.Track(copyClip);
            }

            bool rendered = false;
            AudioClip streamedClip = null;
            string streamedError = null;
            long streamed = HeapGrowth(
                () =>
                {
                    rendered = DspClipSink.TryRender(recipe, out streamedClip, out streamedError);
                },
                out int streamedCollections
            );
            if (streamedClip != null)
            {
                made.Track(streamedClip);
            }

            TestContext.Out.WriteLine(
                $"60 s mono clip, heap growth: whole copy {wholeCopy:N0} B ({copyCollections} collections inside), streamed {streamed:N0} B ({streamedCollections})"
            );
            Assert.That(copied, Is.True, copyError);
            Assert.That(rendered, Is.True, streamedError);
            Assert.That((WholeClipBytes * 2L / 3L) < wholeCopy, Is.True, $"the heap probe missed a whole-clip copy: {wholeCopy:N0} B, {copyCollections} collection(s) inside");
            Assert.That(streamed < (WholeClipBytes / 6L), Is.True, $"TryRender grew the heap by {streamed:N0} B, {streamedCollections} collection(s) inside");
        }

        [Test]
        public void ClipWriterRefusesAMissingOrDestroyedClip()
        {
            using MadeObjects made = new();
            float[] samples = new float[8];
            DspClipSink.ClipWriter missing = new(null);
            Assert.That(missing.TryWrite(samples, 0, out string missingError), Is.False);
            Assert.That(missingError, Does.Contain("missing or was destroyed"));

            AudioClip clip = made.Track(AudioClip.Create("destroyed before fill", 8, 1, 48_000, stream: false));
            DspClipSink.ClipWriter destroyed = new(clip);
            UnityObjectLifetime.SmartDestroy(clip);
            Assert.That(destroyed.TryWrite(samples, 0, out string destroyedError), Is.False);
            Assert.That(destroyedError, Does.Contain("missing or was destroyed"));
        }

        [Test]
        public void LegacyClipOnlyVariantsKeepDefaultUnconfiguredRecipe()
        {
            SfxVariant legacy = JsonUtility.FromJson<SfxVariant>("{\"_startTimeSeconds\":0.125}");
            Assert.That(legacy.HasRecipe, Is.False);
            Assert.That(legacy.IsPlayable, Is.False);
            Assert.That(legacy.StartTimeSeconds, Is.EqualTo(0.125f));

            SfxRenderRecipe partial = JsonUtility.FromJson<SfxRenderRecipe>("{\"_seed\":5}");
            Assert.That(partial.Seed, Is.EqualTo(5UL));
            Assert.That(partial.IsEnabled, Is.False);
            Assert.That(partial.LengthSeconds, Is.EqualTo(SfxRenderRecipe.DefaultLengthSeconds));
            Assert.That(partial.Knobs, Is.Empty);
        }

        [Test]
        public void EligibilityTracksMissingTakesAndTheFirstRemainingPlayableTake()
        {
            using MadeObjects made = new();
            AudioClip clip = made.Track(AudioClip.Create("First take", 800, 1, 8_000, stream: false));
            DspGraphAsset graph = CreateImpactGraph(made);
            SfxVariant recorded = new(clip);
            SfxVariant synthetic = new(new SfxRenderRecipe(new(graph) { Seed = 4UL, LengthSeconds = 0.2f }));
            SfxCue cue = made.Track(SfxCue.Create(new SfxCueOptions(new[] { null, new SfxVariant(new()), recorded, null, synthetic })));
            Assert.That(cue.IsPlayable, Is.True);
            Assert.That(cue.PlayableVariantCount, Is.EqualTo(2));
            Assert.That(cue.TryGetPlayableVariant(0, out SfxVariant first) && first == recorded, Is.True);
            Assert.That(cue.TryGetPlayableVariant(1, out SfxVariant second) && second == synthetic, Is.True);
            UnityObjectLifetime.SmartDestroy(clip);
            Assert.That(cue.IsPlayable, Is.True);
            Assert.That(cue.PlayableVariantCount, Is.EqualTo(1));
            Assert.That(cue.TryGetPlayableVariant(0, out first) && first == synthetic, Is.True);
            Assert.That(cue.TryGetPlayableVariant(1, out _), Is.False);
            UnityObjectLifetime.SmartDestroy(graph);
            Assert.That(cue.IsPlayable, Is.False);
            Assert.That(cue.PlayableVariantCount, Is.Zero);
            Assert.That(cue.TryGetPlayableVariant(0, out _), Is.False);
        }

        [Test]
        public void DisablingARecipeDisablesSynthesisEvenWhenAGraphIsAssigned()
        {
            using MadeObjects made = new();
            DspGraphAsset graph = CreateImpactGraph(made);
            SfxVariant variant = new SfxVariant(new SfxRenderRecipe(new(graph) { Seed = 4UL, LengthSeconds = 0.2f }));
            SfxCue cue = made.Track(SfxCue.Create(new SfxCueOptions(new[] { variant })));
            Assert.That(variant.HasRecipe, Is.True);
            Assert.That(variant.IsPlayable, Is.True);
            Assert.That(cue.IsPlayable, Is.True);

            SerializedObject serialized = new(cue);
            serialized.FindProperty("_variants").GetArrayElementAtIndex(0).FindPropertyRelative("_recipe").FindPropertyRelative("_enabled").boolValue = false;
            serialized.ApplyModifiedPropertiesWithoutUndo();

            Assert.That(variant.HasRecipe, Is.False);
            Assert.That(cue.IsPlayable, Is.False);
            Assert.That(variant.Recipe.CanRender, Is.False);
            Assert.That(variant.IsPlayable, Is.False);
            Assert.That(DspClipSink.TryValidate(variant.Recipe, out string error), Is.False);
            Assert.That(error, Does.Contain("disabled"));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void WarmClipCacheEvictsLeastRecentlyUsedAndProtectsHeldLoopVoices(bool driven)
        {
            using MadeObjects made = new();
            DspGraphAsset graph = CreateImpactGraph(made);
            // Half a second, so a playhead check on the held loop never spans the whole clip (#498).
            SfxRenderRecipe recipeA = new(
                new(graph)
                {
                    Seed = 1UL,
                    LengthSeconds = 0.5f,
                    SampleRate = 16_000,
                    Channels = 1,
                }
            );
            SfxRenderRecipe recipeB = new(
                new(graph)
                {
                    Seed = 2UL,
                    LengthSeconds = 0.5f,
                    SampleRate = 16_000,
                    Channels = 1,
                }
            );
            SfxRenderRecipe recipeC = new(
                new(graph)
                {
                    Seed = 3UL,
                    LengthSeconds = 0.5f,
                    SampleRate = 16_000,
                    Channels = 1,
                }
            );
            long oneClipBytes = recipeA.EstimatedPcmBytes;

            DspWarmClipCache standalone = new(budgetBytes: oneClipBytes * 2L);
            try
            {
                Assert.That(standalone.Warm(recipeA), Is.True);
                Assert.That(standalone.Warm(recipeB), Is.True);
                Assert.That(standalone.TryGetCached(recipeA, out AudioClip cachedA), Is.True);
                Assert.That(cachedA != null, Is.True);
                Assert.That(standalone.Warm(recipeC), Is.True);
                Assert.That(standalone.TryGetCached(recipeA, out _), Is.True, "most recently touched clip must remain cached");
                Assert.That(standalone.TryGetCached(recipeB, out _), Is.False, "least recently used clip must be evicted");
                Assert.That(standalone.TryGetCached(recipeC, out _), Is.True);
                Assert.That(standalone.EvictionCount, Is.EqualTo(1));
            }
            finally
            {
                standalone.Clear();
            }

            SfxCue loopCue = made.Track(
                SfxCue.Create(
                    new SfxCueOptions(new[] { new SfxVariant(new(recipeA) { StartTimeSeconds = 0.035f }) })
                    {
                        Key = "loop",
                        MinimumIntervalSeconds = 0f,
                        Loop = true,
                    }
                )
            );
            SfxCue otherCue = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(recipeB) }) { Key = "other", MinimumIntervalSeconds = 0f }));
            SfxPlayer player = made.Track(new GameObject("loop protection player")).AddComponent<SfxPlayer>();
            player.Library = made.Track(SfxLibrary.Create(new(loopCue) { VoiceCount = 2, LoopingVoiceLimit = 1 }));
            player.WarmClipCacheBudgetBytes = oneClipBytes;

            Playhead mark = Playhead.Mark();
            bool started = driven ? player.TryPlayDrivenLoop(loopCue, out SfxLoopHandle handle) : player.TryPlayLooping(loopCue, out handle);
            Assert.That(started, Is.True);
            AudioSource loopVoice = player.GetMonitorSource(handle.voice);
            Assert.That(loopVoice != null && loopVoice.clip != null, Is.True);
            AudioClip clip = loopVoice.clip;
            mark.AssertFrom(loopVoice, driven ? 560 : 0);
            if (driven)
            {
                loopVoice.Stop();
            }
            Assert.That(player.HeldVoiceCount, Is.EqualTo(1));

            // Warming another cue evicts recipeA from the cache, but the held loop's clip must stay alive until stopped.
            Assert.That(player.Warm(otherCue), Is.True);
            Assert.That(player.WarmClipCacheRetiredCount, Is.EqualTo(1));
            player.ReclaimLostHolds();
            Assert.That(player.HeldVoiceCount, Is.EqualTo(1));
            Assert.That(loopVoice.clip != null, Is.True);
            if (driven)
            {
                Playhead restarted = Playhead.Mark();
                Assert.That(player.RestartLoop(handle), Is.True);
                Assert.That(loopVoice.clip, Is.SameAs(clip));
                restarted.AssertFrom(loopVoice, 560);
                loopVoice.Stop();
            }

            Assert.That(player.StopLoop(handle), Is.True);
            Assert.That(player.HeldVoiceCount, Is.Zero);
            Assert.That(player.WarmClipCacheRetiredCount, Is.Zero, "stopping the loop must flush and destroy the retired clip");
        }

        [Test]
        public void SfxPlayerWarmsSyntheticCuesEvictsOverBudgetAndClearsOnLibraryUnload()
        {
            using MadeObjects made = new();
            DspGraphAsset graph = CreateImpactGraph(made);
            SfxRenderRecipe recipeA = new(
                new(graph)
                {
                    Seed = 1UL,
                    LengthSeconds = 0.1f,
                    SampleRate = 16_000,
                    Channels = 1,
                }
            );
            SfxRenderRecipe recipeB = new(
                new(graph)
                {
                    Seed = 2UL,
                    LengthSeconds = 0.1f,
                    SampleRate = 16_000,
                    Channels = 1,
                }
            );
            SfxRenderRecipe recipeC = new(
                new(graph)
                {
                    Seed = 3UL,
                    LengthSeconds = 0.1f,
                    SampleRate = 16_000,
                    Channels = 1,
                }
            );
            long oneClipBytes = recipeA.EstimatedPcmBytes;

            SfxCue cue = made.Track(
                SfxCue.Create(
                    new SfxCueOptions(new[] { new SfxVariant(new(recipeA) { StartTimeSeconds = 0.02f }), new SfxVariant(recipeB) }) { Key = "impact", MinimumIntervalSeconds = 0f }
                )
            );
            SfxLibrary library = made.Track(SfxLibrary.Create(new(cue) { VoiceCount = 2, DrawSeed = 19 }));
            SfxPlayer player = made.Track(new GameObject("synthetic player")).AddComponent<SfxPlayer>();
            player.Library = library;

            Assert.That(player.WarmClipCacheCount, Is.EqualTo(2), "BuildVoices must pre-render both synthetic takes");
            Assert.That(player.WarmClipCacheUsedBytes, Is.EqualTo(oneClipBytes * 2L));

            AudioSource firstVoice = player.GetComponentInChildren<AudioSource>();
            Assert.That(player.Play("impact"), Is.True);
            Assert.That(firstVoice != null && firstVoice.clip != null, Is.True);

            // Enforce an LRU budget that fits two clips and verify warming a third evicts the oldest.
            player.WarmClipCacheBudgetBytes = oneClipBytes * 2L;
            SfxCue thirdCue = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(recipeC) }) { Key = "third", MinimumIntervalSeconds = 0f }));
            Assert.That(player.Warm(thirdCue), Is.True);
            Assert.That(player.WarmClipCacheCount, Is.EqualTo(2));
            Assert.That(player.WarmClipCacheUsedBytes, Is.EqualTo(oneClipBytes * 2L));

            // Unloading/destroying the library must clear the player's warm clip cache.
            made.DestroyNow(library);
            Assert.That(player.WarmClipCacheCount, Is.Zero);
            Assert.That(player.WarmClipCacheUsedBytes, Is.Zero);
        }

        [Test]
        public void ValidatorReportsMissingOrInvalidRecipeWithNamedProblems()
        {
            using MadeObjects made = new();
            SfxCue missingGraph = made.Track(
                SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(new SfxRenderRecipe(new() { Seed = 1UL, LengthSeconds = 0.25f })) }) { Key = "missing" })
            );
            List<Finding> missingFindings = DxAudioValidation.Find(missingGraph, targetIsWebGl: false);
            List<string> missingMessages = DxAudioValidation.Validate(missingGraph, BuildTarget.StandaloneLinux64);

            Assert.That(missingFindings, Has.Count.EqualTo(2));
            Assert.That(missingFindings[0].Rule, Is.EqualTo(Rule.NoPlayableTake));
            Assert.That(missingFindings[1].Rule, Is.EqualTo(Rule.InvalidRenderRecipe));
            Assert.That(string.Join(" | ", missingMessages), Does.Contain("no graph asset assigned"));

            DspGraphAsset graph = CreateImpactGraph(made);
            SfxRenderRecipe badKnob = new(
                new(graph)
                {
                    Seed = 1UL,
                    LengthSeconds = 0.2f,
                    Knobs = new[] { new SfxRenderKnob(new("hit", "nonExistentKnob"), 1f) },
                }
            );
            SfxCue badKnobCue = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(badKnob) }) { Key = "bad-knob" }));
            List<Finding> knobFindings = DxAudioValidation.Find(badKnobCue, targetIsWebGl: false);

            Assert.That(knobFindings, Has.Count.EqualTo(1));
            Assert.That(knobFindings[0].Rule, Is.EqualTo(Rule.InvalidRenderRecipe));
            Assert.That(knobFindings[0].Message, Does.Contain("hit.nonExistentKnob"));
        }

        [Test]
        public void ValidatorAndDiagnosticsReportWebUnsupportedDspWithoutFlaggingPureSyntheticCues()
        {
            using MadeObjects made = new();
            DspChainAsset chain = made.Track(DspChainAsset.Create(new(made.Track(DspLimiterAsset.Create(DspLimiterOptions.Default)))));
            DspGraphAsset synthGraph = CreateImpactGraph(made);

            SfxCue chainedCue = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(Clip(made)) }) { Key = "chained", Chain = chain }));
            chainedCue.name = "HeroBlast";
            SfxCue syntheticCue = made.Track(
                SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(new SfxRenderRecipe(new(synthGraph) { Seed = 5UL, LengthSeconds = 0.2f })) }) { Key = "synth" })
            );
            syntheticCue.name = "WarmImpact";
            SfxLibrary library = made.Track(SfxLibrary.Create(new(chainedCue, syntheticCue) { VoiceCount = 2 }));

            MusicTrack chainedTrack = made.Track(MusicTrack.Create(new MusicTrackOptions(Clip(made)) { Context = "boss", Chain = chain }));
            chainedTrack.name = "BossTheme";
            MusicLibrary musicLibrary = made.Track(MusicLibrary.Create(new(chainedTrack)));

            // Desktop target reports zero Web capability warnings.
            Assert.That(DxAudioValidation.Validate(library, BuildTarget.StandaloneWindows64), Is.Empty);
            Assert.That(DxAudioValidation.Validate(musicLibrary, BuildTarget.StandaloneWindows64), Is.Empty);

            // WebGL target flags per-block DSP on cues and tracks, but accepts warm-rendered synthetic cues cleanly.
            List<Finding> webCueFindings = DxAudioValidation.Find(library, targetIsWebGl: true);
            Assert.That(webCueFindings, Has.Count.EqualTo(1));
            Assert.That(webCueFindings[0].Rule, Is.EqualTo(Rule.WebUnsupportedDsp));
            Assert.That(webCueFindings[0].Message, Does.Contain("Cue 'HeroBlast'"));
            Assert.That(webCueFindings[0].Message, Does.Contain("does not run on Web builds"));

            List<Finding> webTrackFindings = DxAudioValidation.Find(musicLibrary, targetIsWebGl: true);
            Assert.That(webTrackFindings, Has.Count.EqualTo(1));
            Assert.That(webTrackFindings[0].Rule, Is.EqualTo(Rule.WebUnsupportedDsp));
            Assert.That(webTrackFindings[0].Message, Does.Contain("Track 'BossTheme'"));

            SfxPlayer player = made.Track(new GameObject("web diag player")).AddComponent<SfxPlayer>();
            player.Library = library;
            Assert.That(DxAudioMixMonitorWindow.BuildWebCapabilityWarning(player, null, null, targetIsWebGl: false), Is.Empty);
            Assert.That(DxAudioMixMonitorWindow.BuildWebCapabilityWarning(player, null, null, targetIsWebGl: true), Does.Contain("Cue 'HeroBlast'"));

            StringBuilder overlay = new();
            AudioDiagnosticsOverlay.AppendCapabilityDiagnostics(overlay, player, null, supportsPerBlockDsp: true);
            Assert.That(overlay.Length, Is.Zero);
            AudioDiagnosticsOverlay.AppendCapabilityDiagnostics(overlay, player, null, supportsPerBlockDsp: false);
            Assert.That(overlay.ToString(), Does.Contain("does not run on Web builds"));
        }

        [Test]
        public void SfxAuditionPlaysAndCleansUpSyntheticVariantPreview()
        {
            using MadeObjects made = new();
            DspGraphAsset graph = CreateImpactGraph(made);
            SfxVariant variant = new SfxVariant(
                new SfxRenderRecipe(
                    new(graph)
                    {
                        Seed = 11UL,
                        LengthSeconds = 0.1f,
                        SampleRate = 16_000,
                        Channels = 1,
                    }
                )
            );
            SfxCue cue = made.Track(SfxCue.Create(new SfxCueOptions(new[] { variant })));

            try
            {
                AudioSource source = SfxAudition.Play(cue, variant);
                Assert.That(source != null, Is.True);
                Assert.That(source.clip != null, Is.True);
                Assert.That(source.clip.samples, Is.EqualTo(1_600));
            }
            finally
            {
                SfxAudition.DestroyPreview();
            }

            VisualElement takesView = SfxCueEditor.BuildTakes(cue);
            Assert.That(takesView.Q<Button>(SfxCueEditor.AuditionName) != null, Is.True);
        }

        [Test]
        public void PlayModeStateChangeIsExitingModeMatchesTransitionStates()
        {
            Assert.That(PlayModeStateChange.ExitingEditMode.IsExitingMode(), Is.True);
            Assert.That(PlayModeStateChange.ExitingPlayMode.IsExitingMode(), Is.True);
            Assert.That(PlayModeStateChange.EnteredEditMode.IsExitingMode(), Is.False);
            Assert.That(PlayModeStateChange.EnteredPlayMode.IsExitingMode(), Is.False);
        }

        [Test]
        public void AToneBankAssetBuildsItsTonesAndRefusesUnusableOnes()
        {
            using MadeObjects made = new();
            DspTone[] tones = { new DspTone(1f, 0.8f), new DspTone(1.5f, 0.4f) };
            DspToneBankOptions options = new DspToneBankOptions(tones)
                .WithWaveform(DspWaveform.Pulse)
                .WithBaseFrequencyHz(147f)
                .WithPulseWidth(0.2f)
                .WithGain(0.6f)
                .WithDetuneCents(7f)
                .WithDriftDepth(0.5f)
                .WithDriftSeconds(3f)
                .WithStereoWidth(0.75f);
            DspToneBankAsset asset = made.Track(DspToneBankAsset.Create(in options));
            tones[0] = new DspTone();

            Assert.That(asset.Problem, Is.Empty);
            Assert.That(asset.CreateSource() is DspToneBank, Is.True);
            DspToneBank bank = (DspToneBank)asset.CreateSource();
            Assert.That(bank.CopyTones(), Is.EqualTo(new DspTone[] { new DspTone(1f, 0.8f), new DspTone(1.5f, 0.4f) }), "the asset keeps its own copy");
            Assert.That(bank.Waveform, Is.EqualTo(DspWaveform.Pulse));
            Assert.That(bank.BaseFrequencyHz, Is.EqualTo(147f));
            Assert.That(bank.PulseWidth, Is.EqualTo(0.2f));
            Assert.That(bank.Gain, Is.EqualTo(0.6f));
            Assert.That(bank.DetuneCents, Is.EqualTo(7f));
            Assert.That(bank.DriftDepth, Is.EqualTo(0.5f));
            Assert.That(bank.DriftSeconds, Is.EqualTo(3f));
            Assert.That(bank.StereoWidth, Is.EqualTo(0.75f));
            Assert.That(asset.Describe(), Does.StartWith("2 pulse tones, 147 Hz"));

            DspToneBankAsset menuAsset = made.Track(DspToneBankAsset.Create(new DspToneBankOptions()));
            Assert.That(((DspToneBank)menuAsset.CreateSource()).CopyTones(), Is.EqualTo(new DspToneBank().CopyTones()));

            DspToneBankAsset clamped = made.Track(
                DspToneBankAsset.Create(
                    DspToneBankOptions
                        .Default.WithWaveform((DspWaveform)99)
                        .WithBaseFrequencyHz(1f)
                        .WithPulseWidth(1f)
                        .WithGain(2f)
                        .WithDetuneCents(-1f)
                        .WithDriftDepth(float.NaN)
                        .WithDriftSeconds(100f)
                        .WithStereoWidth(2f)
                )
            );
            Assert.That(clamped.Waveform, Is.EqualTo(DspToneBank.DefaultWaveform));
            Assert.That(clamped.BaseFrequencyHz, Is.EqualTo(DspToneBank.MinimumBaseFrequencyHz));
            Assert.That(clamped.PulseWidth, Is.EqualTo(DspPolyBlepOscillator.MaximumPulseWidth));
            Assert.That(clamped.Gain, Is.EqualTo(1f));
            Assert.That(clamped.DetuneCents, Is.EqualTo(0f));
            Assert.That(clamped.DriftDepth, Is.EqualTo(0f));
            Assert.That(clamped.DriftSeconds, Is.EqualTo(DspToneBank.MaximumDriftSeconds));
            Assert.That(clamped.StereoWidth, Is.EqualTo(1f));

            SerializedObject serialized = new(menuAsset);
            serialized.FindProperty("_tones").arraySize = 0;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            Assert.That(menuAsset.Problem, Is.EqualTo("A tone bank has 1 to 64 tones, not 0."));
            Assert.That(menuAsset.CreateSource() == null, Is.True);
            Assert.That(menuAsset.Describe(), Does.StartWith("invalid tones"));

            // A field that never carried a waveform plays the default and says so.
            SerializedObject unset = new(asset);
            unset.FindProperty("_waveform").intValue = 0;
            unset.ApplyModifiedPropertiesWithoutUndo();
            Assert.That(asset.Describe(), Does.StartWith("2 unset tones"));
            Assert.That(((DspToneBank)asset.CreateSource()).Waveform, Is.EqualTo(DspToneBank.DefaultWaveform));
        }

        [Test]
        public void SourceAssetDescriptionsReportUnsetForUnknownEnums()
        {
            using MadeObjects made = new();
            DspPolyBlepOscillatorAsset osc = made.Track(ScriptableObject.CreateInstance<DspPolyBlepOscillatorAsset>());
            DspResonatorBankAsset resonator = made.Track(ScriptableObject.CreateInstance<DspResonatorBankAsset>());
            DspNoiseAsset noise = made.Track(ScriptableObject.CreateInstance<DspNoiseAsset>());

            SerializedObject oscSerialized = new(osc);
            oscSerialized.FindProperty("_waveform").intValue = 0;
            oscSerialized.ApplyModifiedPropertiesWithoutUndo();

            SerializedObject resonatorSerialized = new(resonator);
            resonatorSerialized.FindProperty("_ratioSet").intValue = 0;
            resonatorSerialized.ApplyModifiedPropertiesWithoutUndo();

            SerializedObject noiseSerialized = new(noise);
            noiseSerialized.FindProperty("_color").intValue = 0;
            noiseSerialized.ApplyModifiedPropertiesWithoutUndo();

            Assert.That(osc.Describe(), Does.StartWith("unset "));
            Assert.That(resonator.Describe(), Does.StartWith("unset "));
            Assert.That(noise.Describe(), Does.StartWith("unset "));
        }

        [Test]
        public void R6SourceAssetsBuildConfiguredSourcesAndDescribeTheirSettings()
        {
            using MadeObjects made = new();
            DspKarplusStringAsset pluck = made.Track(
                DspKarplusStringAsset.Create(
                    new DspKarplusStringOptions
                    {
                        FrequencyHz = 330f,
                        DecaySeconds = 1.4f,
                        Brightness = 0.8f,
                        Damping = 0.3f,
                        ExcitationDurationSeconds = 0.005f,
                        Velocity = 0.9f,
                        Feedback = 0.95f,
                    }
                )
            );
            DspFmBellAsset bell = made.Track(
                DspFmBellAsset.Create(
                    new DspFmBellOptions
                    {
                        BaseFrequencyHz = 520f,
                        ModulatorRatio = 1.41f,
                        ModulationIndex = 3.5f,
                        DecaySeconds = 1.8f,
                        IndexDecaySeconds = 0.4f,
                        Velocity = 0.85f,
                    }
                )
            );
            DspThudAsset thud = made.Track(
                DspThudAsset.Create(
                    new DspThudOptions
                    {
                        FrequencyHz = 50f,
                        StartFrequencyHz = 210f,
                        PitchDecaySeconds = 0.07f,
                        DecaySeconds = 0.4f,
                        ClickAmount = 0.35f,
                        ClickDurationSeconds = 0.004f,
                        Velocity = 0.8f,
                    }
                )
            );
            DspDustAsset dust = made.Track(
                DspDustAsset.Create(
                    new DspDustOptions
                    {
                        DensityHz = 25f,
                        Gain = 0.7f,
                        Bipolar = false,
                    }
                )
            );
            DspParticleAsset particle = made.Track(
                DspParticleAsset.Create(
                    new DspParticleOptions
                    {
                        DensityHz = 18f,
                        BaseFrequencyHz = 1_400f,
                        SpreadSemitones = 9f,
                        RandomRateHz = 12f,
                        Resonance = 15f,
                        Gain = 0.9f,
                    }
                )
            );

            DspKarplusString builtPluck = pluck.CreateSource() as DspKarplusString;
            DspFmBell builtBell = bell.CreateSource() as DspFmBell;
            DspThud builtThud = thud.CreateSource() as DspThud;
            DspDust builtDust = dust.CreateSource() as DspDust;
            DspParticle builtParticle = particle.CreateSource() as DspParticle;

            Assert.That(builtPluck != null, Is.True);
            Assert.That(builtPluck.FrequencyHz, Is.EqualTo(330f).Within(1e-4f));
            Assert.That(builtPluck.DecaySeconds, Is.EqualTo(1.4f).Within(1e-4f));
            Assert.That(builtPluck.Damping, Is.EqualTo(0.3f).Within(1e-5f));
            Assert.That(builtPluck.Feedback, Is.EqualTo(0.95f).Within(1e-5f));
            Assert.That(pluck.Describe(), Does.Contain("string"));

            Assert.That(builtBell != null, Is.True);
            Assert.That(builtBell.BaseFrequencyHz, Is.EqualTo(520f).Within(1e-4f));
            Assert.That(builtBell.ModulatorRatio, Is.EqualTo(1.41f).Within(1e-4f));
            Assert.That(builtBell.ModulationIndex, Is.EqualTo(3.5f).Within(1e-4f));
            Assert.That(bell.Describe(), Does.Contain("FM bell"));

            Assert.That(builtThud != null, Is.True);
            Assert.That(builtThud.FrequencyHz, Is.EqualTo(50f).Within(1e-4f));
            Assert.That(builtThud.StartFrequencyHz, Is.EqualTo(210f).Within(1e-4f));
            Assert.That(builtThud.ClickAmount, Is.EqualTo(0.35f).Within(1e-5f));
            Assert.That(thud.Describe(), Does.Contain("thud"));

            Assert.That(builtDust != null, Is.True);
            Assert.That(builtDust.DensityHz, Is.EqualTo(25f).Within(1e-4f));
            Assert.That(builtDust.Bipolar, Is.False);
            Assert.That(dust.Describe(), Does.Contain("unipolar"));

            Assert.That(builtParticle != null, Is.True);
            Assert.That(builtParticle.BaseFrequencyHz, Is.EqualTo(1_400f).Within(1e-4f));
            Assert.That(builtParticle.SpreadSemitones, Is.EqualTo(9f).Within(1e-4f));
            Assert.That(builtParticle.Resonance, Is.EqualTo(15f).Within(1e-4f));
            Assert.That(particle.Describe(), Does.Contain("particle"));
        }

        [Test]
        public void PerCueVariationRangesDeriveSeveralDistinctDeterministicVariants()
        {
            using MadeObjects made = new();
            DspKarplusStringAsset pluck = made.Track(DspKarplusStringAsset.Create(new DspKarplusStringOptions { FrequencyHz = 220f, DecaySeconds = 0.4f }));
            DspGraphAsset graph = made.Track(DspGraphAsset.Create(new DspGraphOptions { Nodes = new[] { DspGraphNode.ForSource("pluck", pluck) }, OutputNode = "pluck" }));
            SfxRenderRecipe baseRecipe = new(
                new(graph)
                {
                    Seed = 707UL,
                    LengthSeconds = 0.15f,
                    SampleRate = 16_000,
                    Channels = 1,
                }
            );

            SfxRenderKnobRange[] ranges = { new(new("pluck", "frequencyHz"), 190f, 330f), new(new("pluck", "damping"), 0.1f, 0.6f) };
            SfxRenderKnobRange[] reversedRanges = { ranges[1], ranges[0] };

            SfxVariant[] variants = SfxVariant.FromRecipeVariations(baseRecipe, 4, ranges);
            SfxVariant[] repeated = SfxVariant.FromRecipeVariations(baseRecipe, 4, reversedRanges);
            Assert.That(variants.Length, Is.EqualTo(4));

            HashSet<ulong> seenSeeds = new();
            List<float[]> renderedPcm = new();
            for (int index = 0; index < variants.Length; ++index)
            {
                SfxRenderRecipe recipe = variants[index].Recipe;
                SfxRenderRecipe other = repeated[index].Recipe;
                Assert.That(recipe != null, Is.True);
                Assert.That(recipe.Seed, Is.EqualTo(other.Seed));
                Assert.That(seenSeeds.Add(recipe.Seed), Is.True, "Each derived variant must carry a distinct seed.");

                float freq = 0f;
                float damping = 0f;
                foreach (SfxRenderKnob knob in recipe.Knobs)
                {
                    if (string.Equals(knob.ParameterKey, "frequencyHz", StringComparison.Ordinal))
                    {
                        freq = knob.Value;
                    }
                    else if (string.Equals(knob.ParameterKey, "damping", StringComparison.Ordinal))
                    {
                        damping = knob.Value;
                    }
                }

                Assert.That(190f <= freq && freq <= 330f, Is.True, $"Sampled frequency {freq} outside [190, 330].");
                Assert.That(0.1f <= damping && damping <= 0.6f, Is.True, $"Sampled damping {damping} outside [0.1, 0.6].");

                Assert.That(DspClipSink.TryRenderPcm(recipe, out float[] pcm, out _, out _, out _, out string error), Is.True, error);
                Assert.That(DspClipSink.TryRenderPcm(other, out float[] otherPcm, out _, out _, out _, out string otherError), Is.True, otherError);
                Assert.That(otherPcm, Is.EqualTo(pcm), "Reordering variation ranges must not change rendered audio.");
                Assert.That(0.01f < AudioMeasure.MeasureLevel(pcm).Peak, Is.True);
                renderedPcm.Add(pcm);
            }

            // Confirm at least two variants differ acoustically.
            bool foundDifference = false;
            for (int sampleIndex = 0; sampleIndex < renderedPcm[0].Length; ++sampleIndex)
            {
                if (1e-4f < Mathf.Abs(renderedPcm[0][sampleIndex] - renderedPcm[1][sampleIndex]))
                {
                    foundDifference = true;
                    break;
                }
            }

            Assert.That(foundDifference, Is.True, "Distinct variants must produce distinct waveforms.");

            SfxVariation cueVariation = new(usePitchCents: true, minimumPitchCents: -25f, maximumPitchCents: 25f, minimumLevelDecibels: -3f, maximumLevelDecibels: 0f)
            {
                UseShuffle = true,
            };
            SfxCue cue = made.Track(
                SfxCue.Create(
                    new SfxCueOptions(variants)
                    {
                        Variation = cueVariation,
                        Key = "pluck-multi",
                        MinimumIntervalSeconds = 0f,
                    }
                )
            );
            SfxLibrary library = made.Track(SfxLibrary.Create(new(cue) { VoiceCount = 4 }));
            SfxPlayer player = made.Track(new GameObject("PluckPlayer")).AddComponent<SfxPlayer>();
            player.Library = library;
            Assert.That(player.Warm(cue), Is.True);

            HashSet<AudioClip> playedClips = new();
            for (int play = 0; play < 4; ++play)
            {
                Assert.That(player.Play("pluck-multi"), Is.True);
                AudioSource voice = player.GetMonitorSource(play);
                if (voice != null && voice.clip != null)
                {
                    playedClips.Add(voice.clip);
                }
            }

            Assert.That(playedClips.Count, Is.EqualTo(4), "Shuffle playback across 4 rendered variants should visit all 4 clips.");
        }
    }
}
