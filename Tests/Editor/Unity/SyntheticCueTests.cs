namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System.Collections.Generic;
    using System.Text;
    using NUnit.Framework;
    using UnityEditor;
    using UnityEngine;
    using UnityEngine.UIElements;
    using WallstopStudios.DxAudio.Editor;
    using static WallstopStudios.DxAudio.Editor.DxAudioValidation;

    /// <summary>Covers R5 source assets, source-rooted graph assets, clip sink, warm cache, synthetic cues, and Web capability diagnostics.</summary>
    public sealed class SyntheticCueTests
    {
        private static DspGraphAsset CreateImpactGraph(MadeObjects made, float frequencyHz = 280f, float cutoffHz = 3_200f)
        {
            DspResonatorBankAsset resonator = made.Track(
                DspResonatorBankAsset.Create(
                    modeCount: 6,
                    baseFrequencyHz: frequencyHz,
                    ratioSet: DspResonatorRatioSet.Metal,
                    decaySeconds: 0.25f,
                    excitation: DspResonatorExcitation.NoiseBurst,
                    velocity: 0.85f
                )
            );
            DspFilterAsset filter = made.Track(DspFilterAsset.Create(DspFilterMode.LowPass, frequencyHz: cutoffHz));
            DspChainAsset chain = made.Track(DspChainAsset.Create(new DspEffectAsset[] { filter }));
            return made.Track(
                DspGraphAsset.CreateSourceGraph(new[] { DspGraphNode.ForSource("hit", resonator), new DspGraphNode("out", chain) }, new[] { new DspGraphEdge("hit", "out") }, "out")
            );
        }

        private static AudioClip Clip(MadeObjects made)
        {
            return made.Track(AudioClip.Create("test clip", 400, 1, 8_000, stream: false));
        }

        [Test]
        public void SourceAssetsBuildConfiguredSourcesAndDescribeTheirSettings()
        {
            using MadeObjects made = new();
            DspAdEnvelopeAsset env = made.Track(DspAdEnvelopeAsset.Create(0.01f, 0.4f, DspEnvelopeCurve.Linear));
            DspNoiseAsset noise = made.Track(DspNoiseAsset.Create(DspNoiseColor.Pink, 0.6f));
            DspPolyBlepOscillatorAsset osc = made.Track(DspPolyBlepOscillatorAsset.Create(DspWaveform.Pulse, 330f, 0.25f, 0.7f));
            DspResonatorBankAsset res = made.Track(
                DspResonatorBankAsset.Create(5, 440f, DspResonatorRatioSet.Glass, 0.5f, 0.2f, 0.4f, DspResonatorExcitation.Click, 0.002f, 0.75f)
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

            DspNoiseAsset noise = made.Track(DspNoiseAsset.Create());
            DspChainAsset chain = made.Track(DspChainAsset.Create(new DspEffectAsset[] { made.Track(DspLimiterAsset.Create()) }));
            DspGraphAsset incomingToSource = made.Track(
                DspGraphAsset.CreateSourceGraph(
                    new[] { DspGraphNode.ForSource("a", noise), DspGraphNode.ForSource("b", noise), new DspGraphNode("out", null) },
                    new[] { new DspGraphEdge("a", "b"), new DspGraphEdge("b", "out") },
                    "out"
                )
            );
            Assert.That(string.Join(" ", incomingToSource.FindProblems()), Does.Contain("source node \"b\""));

            DspGraphAsset sourceAsInput = made.Track(
                DspGraphAsset.Create(new[] { DspGraphNode.ForSource("src", noise), new DspGraphNode("out", chain) }, new[] { new DspGraphEdge("src", "out") }, "src", "out")
            );
            Assert.That(sourceAsInput.TryCreateGraph(out _), Is.False);
            Assert.That(string.Join(" ", sourceAsInput.FindProblems()), Does.Contain("cannot accept external input"));

            DspGraphNode conflicted = new("both", chain);
            DspGraphAsset conflictedGraph = made.Track(DspGraphAsset.CreateSourceGraph(new[] { conflicted }, null, "both"));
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
            SfxRenderKnob[] knobs = { new("hit", "baseFrequencyHz", 410f), new("out", "0.frequencyHz", 5_000f) };
            SfxRenderRecipe first = new(graph, seed: 123UL, lengthSeconds: 0.1f, knobs: knobs, attenuationDecibels: 0f, sampleRate: 16_000, channels: 1);
            SfxRenderRecipe second = new(graph, seed: 123UL, lengthSeconds: 0.1f, knobs: knobs, attenuationDecibels: 0f, sampleRate: 16_000, channels: 1);
            SfxRenderRecipe attenuated = new(graph, seed: 123UL, lengthSeconds: 0.1f, knobs: knobs, attenuationDecibels: -6f, sampleRate: 16_000, channels: 1);
            SfxRenderRecipe otherSeed = new(graph, seed: 999UL, lengthSeconds: 0.1f, knobs: knobs, attenuationDecibels: 0f, sampleRate: 16_000, channels: 1);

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

        [Test]
        public void LegacyClipOnlyVariantsKeepDefaultUnconfiguredRecipe()
        {
            SfxVariant legacy = JsonUtility.FromJson<SfxVariant>("{\"_startTimeSeconds\":0.125}");
            Assert.That(legacy.HasRecipe, Is.False);
            Assert.That(legacy.IsPlayable, Is.False);
            Assert.That(legacy.StartTimeSeconds, Is.EqualTo(0.125f));
        }

        [Test]
        public void DisablingARecipeDisablesSynthesisEvenWhenAGraphIsAssigned()
        {
            using MadeObjects made = new();
            DspGraphAsset graph = CreateImpactGraph(made);
            SfxVariant variant = SfxVariant.FromRecipe(new SfxRenderRecipe(graph, seed: 4UL, lengthSeconds: 0.2f));
            SfxCue cue = made.Track(SfxCue.Create(new[] { variant }));
            Assert.That(variant.HasRecipe, Is.True);
            Assert.That(variant.IsPlayable, Is.True);

            SerializedObject serialized = new(cue);
            serialized.FindProperty("_variants").GetArrayElementAtIndex(0).FindPropertyRelative("_recipe").FindPropertyRelative("_enabled").boolValue = false;
            serialized.ApplyModifiedPropertiesWithoutUndo();

            Assert.That(variant.HasRecipe, Is.False);
            Assert.That(variant.Recipe.CanRender, Is.False);
            Assert.That(variant.IsPlayable, Is.False);
            Assert.That(DspClipSink.TryValidate(variant.Recipe, out string error), Is.False);
            Assert.That(error, Does.Contain("disabled"));
        }

        [Test]
        public void WarmClipCacheEvictsLeastRecentlyUsedAndProtectsHeldLoopVoices()
        {
            using MadeObjects made = new();
            DspGraphAsset graph = CreateImpactGraph(made);
            SfxRenderRecipe recipeA = new(graph, seed: 1UL, lengthSeconds: 0.1f, sampleRate: 16_000, channels: 1);
            SfxRenderRecipe recipeB = new(graph, seed: 2UL, lengthSeconds: 0.1f, sampleRate: 16_000, channels: 1);
            SfxRenderRecipe recipeC = new(graph, seed: 3UL, lengthSeconds: 0.1f, sampleRate: 16_000, channels: 1);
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

            SfxCue loopCue = made.Track(SfxCue.Create(new[] { SfxVariant.FromRecipe(recipeA) }, key: "loop", loop: true, minimumIntervalSeconds: 0f));
            SfxCue otherCue = made.Track(SfxCue.Create(new[] { SfxVariant.FromRecipe(recipeB) }, key: "other", minimumIntervalSeconds: 0f));
            SfxPlayer player = made.Track(new GameObject("loop protection player")).AddComponent<SfxPlayer>();
            player.Library = made.Track(SfxLibrary.Create(new[] { loopCue }, voiceCount: 2, loopingVoiceLimit: 1));
            player.WarmClipCacheBudgetBytes = oneClipBytes;

            Assert.That(player.TryPlayLooping(loopCue, out SfxLoopHandle handle), Is.True);
            AudioSource loopVoice = player.GetComponentInChildren<AudioSource>();
            Assert.That(loopVoice != null && loopVoice.clip != null, Is.True);
            Assert.That(player.HeldVoiceCount, Is.EqualTo(1));

            // Warming another cue evicts recipeA from the cache, but the held loop's clip must stay alive until stopped.
            Assert.That(player.Warm(otherCue), Is.True);
            Assert.That(player.WarmClipCacheRetiredCount, Is.EqualTo(1));
            player.ReclaimLostHolds();
            Assert.That(player.HeldVoiceCount, Is.EqualTo(1));
            Assert.That(loopVoice.clip != null, Is.True);

            Assert.That(player.StopLoop(handle), Is.True);
            Assert.That(player.HeldVoiceCount, Is.Zero);
            Assert.That(player.WarmClipCacheRetiredCount, Is.Zero, "stopping the loop must flush and destroy the retired clip");
        }

        [Test]
        public void SfxPlayerWarmsSyntheticCuesEvictsOverBudgetAndClearsOnLibraryUnload()
        {
            using MadeObjects made = new();
            DspGraphAsset graph = CreateImpactGraph(made);
            SfxRenderRecipe recipeA = new(graph, seed: 1UL, lengthSeconds: 0.1f, sampleRate: 16_000, channels: 1);
            SfxRenderRecipe recipeB = new(graph, seed: 2UL, lengthSeconds: 0.1f, sampleRate: 16_000, channels: 1);
            SfxRenderRecipe recipeC = new(graph, seed: 3UL, lengthSeconds: 0.1f, sampleRate: 16_000, channels: 1);
            long oneClipBytes = recipeA.EstimatedPcmBytes;

            SfxCue cue = made.Track(
                SfxCue.Create(new[] { SfxVariant.FromRecipe(recipeA, startTimeSeconds: 0.02f), SfxVariant.FromRecipe(recipeB) }, key: "impact", minimumIntervalSeconds: 0f)
            );
            SfxLibrary library = made.Track(SfxLibrary.Create(new[] { cue }, voiceCount: 2, drawSeed: 19));
            SfxPlayer player = made.Track(new GameObject("synthetic player")).AddComponent<SfxPlayer>();
            player.Library = library;

            Assert.That(player.WarmClipCacheCount, Is.EqualTo(2), "BuildVoices must pre-render both synthetic takes");
            Assert.That(player.WarmClipCacheUsedBytes, Is.EqualTo(oneClipBytes * 2L));

            AudioSource firstVoice = player.GetComponentInChildren<AudioSource>();
            Assert.That(player.Play("impact"), Is.True);
            Assert.That(firstVoice != null && firstVoice.clip != null, Is.True);

            // Enforce an LRU budget that fits two clips and verify warming a third evicts the oldest.
            player.WarmClipCacheBudgetBytes = oneClipBytes * 2L;
            SfxCue thirdCue = made.Track(SfxCue.Create(new[] { SfxVariant.FromRecipe(recipeC) }, key: "third", minimumIntervalSeconds: 0f));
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
            SfxCue missingGraph = made.Track(SfxCue.Create(new[] { SfxVariant.FromRecipe(new SfxRenderRecipe(null, seed: 1UL, lengthSeconds: 0.25f)) }, key: "missing"));
            List<Finding> missingFindings = DxAudioValidation.Find(missingGraph, targetIsWebGl: false);
            List<string> missingMessages = DxAudioValidation.Validate(missingGraph, BuildTarget.StandaloneLinux64);

            Assert.That(missingFindings, Has.Count.EqualTo(2));
            Assert.That(missingFindings[0].Rule, Is.EqualTo(Rule.NoPlayableTake));
            Assert.That(missingFindings[1].Rule, Is.EqualTo(Rule.InvalidRenderRecipe));
            Assert.That(string.Join(" | ", missingMessages), Does.Contain("no graph asset assigned"));

            DspGraphAsset graph = CreateImpactGraph(made);
            SfxRenderRecipe badKnob = new(graph, seed: 1UL, lengthSeconds: 0.2f, knobs: new[] { new SfxRenderKnob("hit", "nonExistentKnob", 1f) });
            SfxCue badKnobCue = made.Track(SfxCue.Create(new[] { SfxVariant.FromRecipe(badKnob) }, key: "bad-knob"));
            List<Finding> knobFindings = DxAudioValidation.Find(badKnobCue, targetIsWebGl: false);

            Assert.That(knobFindings, Has.Count.EqualTo(1));
            Assert.That(knobFindings[0].Rule, Is.EqualTo(Rule.InvalidRenderRecipe));
            Assert.That(knobFindings[0].Message, Does.Contain("hit.nonExistentKnob"));
        }

        [Test]
        public void ValidatorAndDiagnosticsReportWebUnsupportedDspWithoutFlaggingPureSyntheticCues()
        {
            using MadeObjects made = new();
            DspChainAsset chain = made.Track(DspChainAsset.Create(new DspEffectAsset[] { made.Track(DspLimiterAsset.Create()) }));
            DspGraphAsset synthGraph = CreateImpactGraph(made);

            SfxCue chainedCue = made.Track(SfxCue.Create(new[] { new SfxVariant(Clip(made)) }, key: "chained", chain: chain));
            chainedCue.name = "HeroBlast";
            SfxCue syntheticCue = made.Track(SfxCue.Create(new[] { SfxVariant.FromRecipe(new SfxRenderRecipe(synthGraph, seed: 5UL, lengthSeconds: 0.2f)) }, key: "synth"));
            syntheticCue.name = "WarmImpact";
            SfxLibrary library = made.Track(SfxLibrary.Create(new[] { chainedCue, syntheticCue }, voiceCount: 2));

            MusicTrack chainedTrack = made.Track(MusicTrack.Create(Clip(made), context: "boss", chain: chain));
            chainedTrack.name = "BossTheme";
            MusicLibrary musicLibrary = made.Track(MusicLibrary.Create(new[] { chainedTrack }));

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
            SfxVariant variant = SfxVariant.FromRecipe(new SfxRenderRecipe(graph, seed: 11UL, lengthSeconds: 0.1f, sampleRate: 16_000, channels: 1));
            SfxCue cue = made.Track(SfxCue.Create(new[] { variant }));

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
    }
}
