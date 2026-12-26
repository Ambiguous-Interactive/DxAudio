namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System;
    using System.Collections.Generic;
    using System.Reflection;
    using NUnit.Framework;
    using UnityEditor;
    using UnityEngine;
    using UnityEngine.Audio;
    using Object = UnityEngine.Object;

    public sealed class SfxPlayOptionsTests
    {
        private const float Tolerance = 0.000001f;

        private static SfxPlayer SfxPlayer(MadeObjects made, SfxLibrary library)
        {
            made.Track(library);
            SfxPlayer player = made.Track(new GameObject("sfx")).AddComponent<SfxPlayer>();
            player.Library = library;
            return player;
        }

        private static AudioClip Clip(MadeObjects made)
        {
            return made.Track(AudioClip.Create("test clip", 4_000, 1, 8_000, stream: false));
        }

        private static SfxCueOptions OneShot(MadeObjects made, string key = null)
        {
            return new SfxCueOptions(new[] { new SfxVariant(Clip(made)) }) { Key = key, MinimumIntervalSeconds = 0f };
        }

        private static SfxCue Cue(MadeObjects made, in SfxCueOptions options)
        {
            return made.Track(SfxCue.Create(options));
        }

        private static AudioSource OnlyVoice(SfxPlayer player)
        {
            AudioSource[] voices = player.GetComponentsInChildren<AudioSource>();
            Assert.That(voices.Length, Is.EqualTo(1));
            return voices[0];
        }

        private static float PlayedVolume(float cueVolume, float scale)
        {
            using MadeObjects made = new();
            SfxCue cue = Cue(made, OneShot(made).WithVolume(cueVolume));
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(cue) { VoiceCount = 1 }));
            Assert.That(player.Play(cue, new SfxPlayOptions { VolumeScale = scale }), Is.True);
            return OnlyVoice(player).volume;
        }

        private static void AssertSameVoice(AudioSource expected, AudioSource actual)
        {
            Assert.That(actual.clip == expected.clip, Is.True, "the same take");
            Assert.That(actual.volume, Is.EqualTo(expected.volume));
            Assert.That(actual.pitch, Is.EqualTo(expected.pitch));
            Assert.That(actual.panStereo, Is.EqualTo(expected.panStereo));
            Assert.That(actual.spatialBlend, Is.EqualTo(expected.spatialBlend));
            Assert.That(actual.outputAudioMixerGroup == expected.outputAudioMixerGroup, Is.True);
            Assert.That(actual.GetComponent<AudioFilterHost>().CueLowPassHertz, Is.EqualTo(expected.GetComponent<AudioFilterHost>().CueLowPassHertz));
        }

        private static void AssertChanged(AudioSource voice)
        {
            Assert.That(voice.volume, Is.EqualTo(0.5f).Within(Tolerance));
            Assert.That(voice.pitch, Is.EqualTo(2f).Within(Tolerance));
            Assert.That(voice.panStereo, Is.EqualTo(0.25f).Within(Tolerance));
        }

        private static AudioMixerGroup MixerGroup(string folder, string name)
        {
            // Unity has no public call that makes a mixer, so use the one its Create menu uses.
            MethodInfo create = null;
            foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type controller = assembly.GetType("UnityEditor.Audio.AudioMixerController", throwOnError: false);
                if (controller != null)
                {
                    create = controller.GetMethod("CreateMixerControllerAtPath", BindingFlags.Public | BindingFlags.Static);
                    break;
                }
            }

            Assert.That(create != null, Is.True, "Unity's mixer factory moved; this test needs the new way to make a mixer asset.");
            string path = $"{folder}/{name}.mixer";
            _ = create.Invoke(null, new object[] { path });
            foreach (Object asset in AssetDatabase.LoadAllAssetsAtPath(path))
            {
                AudioMixerGroup group = asset as AudioMixerGroup;
                if (group != null)
                {
                    return group;
                }
            }

            Assert.Fail($"The mixer at {path} has no group.");
            return null;
        }

        private static void AssertRoute(SfxPlayer player, AudioSource voice, SfxCue cue, in SfxPlayOptions options, AudioMixerGroup expected, string label)
        {
            Assert.That(player.Play(cue, options), Is.True);
            Assert.That(voice.outputAudioMixerGroup == expected, Is.True, label);
            voice.Stop();
        }

        [Test]
        public void DefaultOptionsPlayACueExactlyAsAuthored()
        {
            using MadeObjects made = new();
            SfxPlayOptions unset = new();
            Assert.That(SfxPlayOptions.Default.Equals(unset), Is.True);
            Assert.That(unset.VolumeScale, Is.EqualTo(1f));
            Assert.That(unset.PitchScale, Is.EqualTo(1f));
            Assert.That(unset.Position.HasValue, Is.False);
            Assert.That(unset.PanStereo, Is.Zero);
            Assert.That(unset.LowPassHertz, Is.Zero);
            Assert.That(unset.MixerGroupOverride == null, Is.True);
            Assert.That(unset.PriorityOverride.HasValue, Is.False);
            Assert.That(unset.Context == null, Is.True);
            Assert.That(unset.VariantIndex.HasValue, Is.False);
            Assert.That(unset.Chain == null, Is.True);
            Assert.That(unset.ChainMode, Is.EqualTo(SfxDspOverrideMode.UseCue));
            Assert.That(unset.Graph == null, Is.True);
            Assert.That(unset.GraphMode, Is.EqualTo(SfxDspOverrideMode.UseCue));

            SfxVariation variation = new(true, -300f, 300f, -6f, 0f)
            {
                UseLowPass = true,
                MinimumLowPassHertz = 2_000f,
                MaximumLowPassHertz = 9_000f,
            };
            SfxCue cue = made.Track(
                SfxCue.Create(
                    new SfxCueOptions(new[] { new SfxVariant(Clip(made)), new SfxVariant(new(Clip(made)) { AttenuationDecibels = -2f }) })
                    {
                        Variation = variation,
                        MinimumIntervalSeconds = 0f,
                    }
                )
            );
            SfxPlayer authoredPlayer = SfxPlayer(made, SfxLibrary.Create(new(cue) { VoiceCount = 1, DrawSeed = 7 }));
            SfxPlayer byDefault = SfxPlayer(made, SfxLibrary.Create(new(cue) { VoiceCount = 1, DrawSeed = 7 }));
            SfxPlayer byUnset = SfxPlayer(made, SfxLibrary.Create(new(cue) { VoiceCount = 1, DrawSeed = 7 }));
            AudioSource authored = OnlyVoice(authoredPlayer);
            for (int play = 0; play < 8; ++play)
            {
                Assert.That(authoredPlayer.Play(cue), Is.True);
                Assert.That(byDefault.Play(cue, SfxPlayOptions.Default), Is.True);
                Assert.That(byUnset.Play(cue, unset), Is.True);
                AssertSameVoice(authored, OnlyVoice(byDefault));
                AssertSameVoice(authored, OnlyVoice(byUnset));
                authored.Stop();
                OnlyVoice(byDefault).Stop();
                OnlyVoice(byUnset).Stop();
            }
        }

        [Test]
        public void PlayOptionsHaveNoImplicitConversion()
        {
            foreach (MethodInfo method in typeof(SfxPlayOptions).GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static))
            {
                Assert.That(method.Name, Is.Not.EqualTo("op_Implicit"));
            }
        }

        [Test]
        public void FluentBuildersMatchObjectInitializersAndLeaveTheTemplateAsItWas()
        {
            using MadeObjects made = new();
            Transform target = made.Track(new GameObject("target")).transform;
            DspChainAsset chain = made.Track(DspChainAsset.Create(new(made.Track(DspLimiterAsset.Create(DspLimiterOptions.Default)))));
            DspGraphAsset graph = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[] { new DspGraphNode("in", null), new DspGraphNode("out", null) },
                        Edges = new[] { new DspGraphEdge("in", "out") },
                        InputNode = "in",
                        OutputNode = "out",
                    }
                )
            );
            Vector3 where = new(1f, 2f, 3f);
            SfxPlayOptions template = SfxPlayOptions.Default.WithVolumeScale(0.5f).WithContext("template");
            SfxPlayOptions fluent = template
                .WithVolumeScale(0.25f)
                .WithPitchScale(1.5f)
                .WithPosition(where)
                .WithPanStereo(-0.5f)
                .WithLowPassHertz(2_000f)
                .WithMixerGroupOverride(null)
                .WithPriorityOverride(SfxPriority.High)
                .WithContext("wood")
                .WithFollowTarget(target)
                .WithDelaySeconds(0.25f)
                .WithStartDspTime(12.5d)
                .WithFadeInSeconds(0.5f)
                .WithFadeInEase(MusicEase.OutSine)
                .WithVariantIndex(1)
                .WithChain(chain)
                .WithChainMode(SfxDspOverrideMode.AppendAfterCue)
                .WithGraph(graph)
                .WithGraphMode(SfxDspOverrideMode.ReplaceCue);
            SfxPlayOptions initialized = new()
            {
                VolumeScale = 0.25f,
                PitchScale = 1.5f,
                Position = where,
                PanStereo = -0.5f,
                LowPassHertz = 2_000f,
                MixerGroupOverride = null,
                PriorityOverride = SfxPriority.High,
                Context = "wood",
                FollowTarget = target,
                DelaySeconds = 0.25f,
                StartDspTime = 12.5d,
                FadeInSeconds = 0.5f,
                FadeInEase = MusicEase.OutSine,
                VariantIndex = 1,
                Chain = chain,
                ChainMode = SfxDspOverrideMode.AppendAfterCue,
                Graph = graph,
                GraphMode = SfxDspOverrideMode.ReplaceCue,
            };

            Assert.That(fluent.Equals(initialized), Is.True);
            Assert.That(fluent.Equals((object)initialized), Is.True);
            Assert.That(fluent.GetHashCode(), Is.EqualTo(initialized.GetHashCode()));
            Assert.That(template.VolumeScale, Is.EqualTo(0.5f));
            Assert.That(template.PitchScale, Is.EqualTo(1f));
            Assert.That(template.Context, Is.EqualTo("template"));
            Assert.That(template.FollowTarget == null, Is.True);
            Assert.That(template.FadeInSeconds, Is.Zero);
            Assert.That(template.VariantIndex.HasValue, Is.False);
            Assert.That(template.Chain == null, Is.True);
            Assert.That(template.GraphMode, Is.EqualTo(SfxDspOverrideMode.UseCue));

            SfxPlayOptions explicitDefaults = initialized
                .WithVolumeScale(1f)
                .WithPitchScale(1f)
                .WithPosition(null)
                .WithPanStereo(0f)
                .WithLowPassHertz(0f)
                .WithPriorityOverride(null)
                .WithContext(null)
                .WithFollowTarget(null)
                .WithDelaySeconds(0f)
                .WithStartDspTime(0d)
                .WithFadeInSeconds(0f)
                .WithFadeInEase(MusicEase.Linear)
                .WithVariantIndex(null)
                .WithChain(null)
                .WithChainMode(SfxDspOverrideMode.UseCue)
                .WithGraph(null)
                .WithGraphMode(SfxDspOverrideMode.UseCue);
            Assert.That(explicitDefaults.Equals(SfxPlayOptions.Default), Is.True);
            Assert.That(SfxPlayOptions.Default.WithPitchSemitones(12f).PitchScale, Is.EqualTo(2f).Within(Tolerance));
            Assert.That(SfxPlayOptions.Default.WithPitchCents(-1_200f).PitchScale, Is.EqualTo(0.5f).Within(Tolerance));

            SfxPlayOptions[] singles =
            {
                SfxPlayOptions.Default.WithVolumeScale(0f),
                SfxPlayOptions.Default.WithPitchScale(2f),
                SfxPlayOptions.Default.WithPosition(Vector3.zero),
                SfxPlayOptions.Default.WithPanStereo(1f),
                SfxPlayOptions.Default.WithLowPassHertz(1_000f),
                SfxPlayOptions.Default.WithPriorityOverride(SfxPriority.Low),
                SfxPlayOptions.Default.WithContext(string.Empty),
                SfxPlayOptions.Default.WithFollowTarget(target),
                SfxPlayOptions.Default.WithDelaySeconds(1f),
                SfxPlayOptions.Default.WithStartDspTime(1d),
                SfxPlayOptions.Default.WithFadeInSeconds(1f),
                SfxPlayOptions.Default.WithFadeInEase(MusicEase.InQuad),
                SfxPlayOptions.Default.WithVariantIndex(0),
                SfxPlayOptions.Default.WithChain(chain),
                SfxPlayOptions.Default.WithChainMode(SfxDspOverrideMode.BypassCue),
                SfxPlayOptions.Default.WithGraph(graph),
                SfxPlayOptions.Default.WithGraphMode(SfxDspOverrideMode.BypassCue),
            };
            for (int index = 0; index < singles.Length; ++index)
            {
                Assert.That(singles[index].Equals(SfxPlayOptions.Default), Is.False, $"field {index} set alone must differ from the default");
            }
        }

        [Test]
        public void OptionsWithADestroyedFollowTargetEqualAndHashLikeOptionsWithNone()
        {
            using MadeObjects made = new();
            GameObject target = made.Track(new GameObject("target"));
            SfxPlayOptions following = SfxPlayOptions.Default.WithFollowTarget(target.transform).WithContext("wood");
            made.DestroyNow(target);
            SfxPlayOptions none = SfxPlayOptions.Default.WithContext("wood");

            Assert.That(following.Equals(none), Is.True, "Unity's == treats a destroyed target as null");
            Assert.That(following.GetHashCode(), Is.EqualTo(none.GetHashCode()), "equal options must hash alike");
        }

        [TestCase(0.8f, 0.5f, 0.4f)]
        [TestCase(0.8f, 1f, 0.8f)]
        [TestCase(0.8f, 0f, 0f)]
        [TestCase(0.8f, 2f, 0.8f)]
        [TestCase(0.8f, -1f, 0f)]
        [TestCase(0.8f, float.NaN, 0.8f)]
        [TestCase(0.8f, float.PositiveInfinity, 0.8f)]
        [TestCase(1.6f, 0.5f, 0.5f)]
        [TestCase(1.6f, 1f, 1f)]
        public void AVolumeScaleScalesTheTakeLevelWithinZeroToOne(float cueVolume, float scale, float expected)
        {
            Assert.That(PlayedVolume(cueVolume, scale), Is.EqualTo(expected).Within(Tolerance));
        }

        [Test]
        public void ALoopGainOfOneReturnsToTheScaledLevel()
        {
            using MadeObjects made = new();
            SfxCue hum = Cue(made, OneShot(made).WithVolume(0.8f).WithLoop());
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(hum) { VoiceCount = 1, LoopingVoiceLimit = 1 }));
            AudioSource voice = OnlyVoice(player);
            Assert.That(player.TryPlayLooping(hum, new SfxPlayOptions { VolumeScale = 0.5f }, out SfxLoopHandle handle), Is.True);
            try
            {
                Assert.That(voice.volume, Is.EqualTo(0.4f).Within(Tolerance));
                Assert.That(player.TrySetLoopGain(handle, 0.5f), Is.True);
                Assert.That(voice.volume, Is.EqualTo(0.2f).Within(Tolerance));
                Assert.That(player.TrySetLoopGain(handle, 1f), Is.True);
                Assert.That(voice.volume, Is.EqualTo(0.4f).Within(Tolerance));
            }
            finally
            {
                _ = player.StopLoop(handle);
            }
        }

        [TestCase(2f, 2f)]
        [TestCase(0.5f, 0.5f)]
        [TestCase(10f, AudioPitchMath.MaximumPitchScale)]
        [TestCase(0f, AudioPitchMath.MinimumPitchScale)]
        [TestCase(-2f, AudioPitchMath.MinimumPitchScale)]
        [TestCase(float.NaN, 1f)]
        public void APitchScaleSetsTheVoicePitchWithinThePlayableRange(float scale, float expected)
        {
            using MadeObjects made = new();
            SfxCue cue = Cue(made, OneShot(made));
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(cue) { VoiceCount = 1 }));
            Assert.That(player.Play(cue, new SfxPlayOptions { PitchScale = scale }), Is.True);
            Assert.That(OnlyVoice(player).pitch, Is.EqualTo(expected).Within(Tolerance));
        }

        [Test]
        public void APitchScaleMultipliesTheDrawnPitch()
        {
            using MadeObjects made = new();
            SfxVariation octaveUp = new(true, 1_200f, 1_200f, 0f, 0f);
            SfxCue cue = made.Track(
                SfxCue.Create(
                    new SfxCueOptions(new[] { new SfxVariant(Clip(made)) })
                    {
                        Variation = octaveUp,
                        Key = "up",
                        MinimumIntervalSeconds = 0f,
                    }
                )
            );
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(cue) { VoiceCount = 1 }));
            AudioSource voice = OnlyVoice(player);

            Assert.That(player.Play(cue), Is.True);
            Assert.That(voice.pitch, Is.EqualTo(2f).Within(Tolerance));
            voice.Stop();
            Assert.That(player.Play("up", SfxPlayOptions.Default.WithPitchSemitones(-12f)), Is.True);
            Assert.That(voice.pitch, Is.EqualTo(1f).Within(Tolerance));
            voice.Stop();
            Assert.That(player.Play(cue, SfxPlayOptions.Default.WithPitchCents(-2_400f)), Is.True);
            Assert.That(voice.pitch, Is.EqualTo(0.5f).Within(Tolerance));
        }

        [Test]
        public void APositionPlacesAPositionalCueAndAFlatCueIgnoresIt()
        {
            using MadeObjects made = new();
            SfxCue placed = Cue(made, OneShot(made, "placed").WithSpatialBlend(1f).WithFalloffStartUnits(2f).WithFalloffEndUnits(30f));
            SfxCue flat = Cue(made, OneShot(made));
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(placed, flat) { VoiceCount = 1 }));
            AudioSource voice = OnlyVoice(player);
            List<SfxDropReason> drops = new();
            player.CueDropped += (_, reason) => drops.Add(reason);
            Vector3 where = new(3f, 4f, 5f);

            Assert.That(player.Play("placed", new SfxPlayOptions { Position = where }), Is.True);
            Assert.That((voice.transform.position - where).sqrMagnitude, Is.LessThan(Tolerance));
            Assert.That(voice.spatialBlend, Is.EqualTo(1f));
            Assert.That(voice.minDistance, Is.EqualTo(2f));
            Assert.That(voice.maxDistance, Is.EqualTo(30f));
            voice.Stop();

            Assert.That(player.Play(flat, new SfxPlayOptions { Position = where }), Is.True);
            Assert.That(voice.spatialBlend, Is.Zero, "a cue with no spatial blend ignores the position");
            Assert.That(voice.transform.localPosition == Vector3.zero, Is.True);
            voice.Stop();

            Assert.That(player.Play(placed, SfxPlayOptions.Default), Is.True);
            Assert.That(voice.spatialBlend, Is.Zero, "no position plays a positional cue flat");
            voice.Stop();

            Assert.That(player.Play(placed, new SfxPlayOptions { Position = new Vector3(float.NaN, 0f, 0f) }), Is.False);
            Assert.That(drops, Is.EqualTo(new[] { SfxDropReason.NotPlayable }));
        }

        [TestCase(-0.5f, -0.5f)]
        [TestCase(0.75f, 0.75f)]
        [TestCase(3f, 1f)]
        [TestCase(float.NegativeInfinity, -1f)]
        [TestCase(float.NaN, 0f)]
        public void APanPansOnePlayAndTheNextPlayOnItsVoiceIsCentred(float pan, float expected)
        {
            using MadeObjects made = new();
            SfxCue cue = Cue(made, OneShot(made));
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(cue) { VoiceCount = 1 }));
            AudioSource voice = OnlyVoice(player);

            Assert.That(player.Play(cue, new SfxPlayOptions { PanStereo = pan }), Is.True);
            Assert.That(voice.panStereo, Is.EqualTo(expected).Within(Tolerance));
            voice.Stop();
            Assert.That(player.Play(cue), Is.True);
            Assert.That(voice.panStereo, Is.Zero);
        }

        [TestCase(1_000f, 1_000f)]
        [TestCase(100f, SfxVariation.LowestLowPassHertz)]
        [TestCase(50_000f, SfxVariation.HighestLowPassHertz)]
        [TestCase(0f, 8_000f)]
        [TestCase(-5f, 8_000f)]
        [TestCase(float.NaN, 8_000f)]
        public void ALowPassCutoffReplacesTheCuesDrawnBrightness(float cutoff, float expected)
        {
            using MadeObjects made = new();
            SfxVariation darkened = new(false, 0f, 0f, 0f, 0f)
            {
                UseLowPass = true,
                MinimumLowPassHertz = 8_000f,
                MaximumLowPassHertz = 8_000f,
            };
            SfxCue bright = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(Clip(made)) }) { Variation = darkened, MinimumIntervalSeconds = 0f }));
            SfxCue open = Cue(made, OneShot(made));
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(bright, open) { VoiceCount = 1 }));
            AudioSource voice = OnlyVoice(player);
            AudioFilterHost host = voice.GetComponent<AudioFilterHost>();

            Assert.That(player.Play(bright, new SfxPlayOptions { LowPassHertz = cutoff }), Is.True);
            Assert.That(host.CueLowPassHertz, Is.EqualTo(expected));
            voice.Stop();
            Assert.That(player.Play(bright), Is.True);
            Assert.That(host.CueLowPassHertz, Is.EqualTo(8_000f), "the next play draws the cue's own brightness");
            voice.Stop();
            Assert.That(player.Play(open, new SfxPlayOptions { LowPassHertz = cutoff }), Is.True);
            Assert.That(host.CueLowPassHertz, Is.EqualTo(0f < cutoff ? expected : 0f), "a cue with no brightness draw takes the cutoff alone");
            voice.Stop();
            Assert.That(player.Play(open), Is.True);
            Assert.That(host.CueLowPassHertz, Is.Zero);
        }

        [Test]
        public void AMixerGroupOverrideRoutesOnePlayAheadOfTheCueAndLibraryGroups()
        {
            string folder = AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder("Assets", "DxAudioPlayOptionsMixers"));
            try
            {
                using MadeObjects made = new();
                AudioMixerGroup libraryGroup = MixerGroup(folder, "Library");
                AudioMixerGroup cueGroup = MixerGroup(folder, "Cue");
                AudioMixerGroup playGroup = MixerGroup(folder, "Play");
                SfxCue routed = Cue(made, OneShot(made).WithMixerGroupOverride(cueGroup));
                SfxCue plain = Cue(made, OneShot(made));
                SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(routed, plain) { VoiceCount = 1, MixerGroup = libraryGroup }));
                AudioSource voice = OnlyVoice(player);
                SfxPlayOptions toPlayGroup = new() { MixerGroupOverride = playGroup };

                AssertRoute(player, voice, plain, SfxPlayOptions.Default, libraryGroup, "a plain cue goes to the library group");
                AssertRoute(player, voice, routed, SfxPlayOptions.Default, cueGroup, "a cue override replaces the library group");
                AssertRoute(player, voice, routed, toPlayGroup, playGroup, "the play's group replaces the cue override");
                AssertRoute(player, voice, plain, toPlayGroup, playGroup, "the play's group replaces the library group");
                AssertRoute(player, voice, routed, SfxPlayOptions.Default, cueGroup, "the play's group lasts one play");

                Assert.That(made.Track(MusicLibrary.Create(new() { MixerGroup = libraryGroup })).MixerGroup == libraryGroup, Is.True);
                int groups = 0;
                foreach (Type optionsType in OptionsTests.OptionsTypes())
                {
                    foreach (PropertyInfo setting in SettingValues.SettingsOf(optionsType))
                    {
                        if (setting.PropertyType == typeof(AudioMixerGroup))
                        {
                            ++groups;
                            AssetCreateTests.AssertSetAndCompared(setting, libraryGroup);
                        }
                    }
                }

                Assert.That(groups, Is.EqualTo(4), "a cue, a play and both libraries take a mixer group");
            }
            finally
            {
                AssetDatabase.DeleteAsset(folder);
            }
        }

        [Test]
        public void APriorityOverrideClaimsAndKeepsAVoiceInPlaceOfTheCuesPriority()
        {
            using MadeObjects made = new();
            SfxCue low = Cue(made, OneShot(made).WithPriority(SfxPriority.Low));
            SfxCue medium = Cue(made, OneShot(made));
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(low, medium) { VoiceCount = 1 }));
            List<SfxDropReason> drops = new();
            player.CueDropped += (_, reason) => drops.Add(reason);

            Assert.That(player.Play(medium), Is.True);
            Assert.That(player.Play(low), Is.False, "Low cannot take a Medium voice");
            Assert.That(player.Play(low, new SfxPlayOptions { PriorityOverride = SfxPriority.High }), Is.True, "the override claims the voice");
            Assert.That(player.TryGetVoiceState(0, out SfxVoiceState state, out _), Is.True);
            Assert.That(state.priority, Is.EqualTo(SfxPriority.High));
            Assert.That(player.Play(medium), Is.False, "the voice keeps the override's priority");
            Assert.That(player.Play(medium, new SfxPlayOptions { PriorityOverride = SfxPriority.Low }), Is.False);
            Assert.That(player.Play(medium, new SfxPlayOptions { PriorityOverride = (SfxPriority)99 }), Is.False, "a value that names no priority is refused");
            Assert.That(player.Play(medium, new SfxPlayOptions { PriorityOverride = (SfxPriority)(-1) }), Is.False);
            Assert.That(drops, Is.EqualTo(new[] { SfxDropReason.NoVoice, SfxDropReason.NoVoice, SfxDropReason.NoVoice, SfxDropReason.NotPlayable, SfxDropReason.NotPlayable }));
        }

        [Test]
        public void AContextChoosesATakeTaggedWithIt()
        {
            using MadeObjects made = new();
            AudioClip wood = Clip(made);
            AudioClip tile = Clip(made);
            SfxCue footstep = Cue(
                made,
                new SfxCueOptions(new[] { new SfxVariant(new(wood) { Context = "wood/walk" }), new SfxVariant(new(tile) { Context = "tile/walk" }) })
                {
                    Key = "footstep",
                    MinimumIntervalSeconds = 0f,
                }
            );
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(footstep) { VoiceCount = 1 }));
            AudioSource voice = OnlyVoice(player);
            List<SfxDropReason> drops = new();
            player.CueDropped += (_, reason) => drops.Add(reason);

            for (int play = 0; play < 4; ++play)
            {
                Assert.That(player.Play("footstep", new SfxPlayOptions { Context = "tile/walk" }), Is.True);
                Assert.That(voice.clip == tile, Is.True);
                voice.Stop();
                Assert.That(player.Play(footstep, SfxPlayOptions.Default.WithContext("wood/walk")), Is.True);
                Assert.That(voice.clip == wood, Is.True);
                voice.Stop();
            }

            Assert.That(player.Play(footstep, new SfxPlayOptions { Context = "ice/walk" }), Is.False);
            Assert.That(player.Play(footstep, new SfxPlayOptions { Context = string.Empty }), Is.False, "an empty context names the takes with no context");
            Assert.That(drops, Is.EqualTo(new[] { SfxDropReason.NotPlayable, SfxDropReason.NotPlayable }));
            Assert.That(player.Play(footstep, SfxPlayOptions.Default), Is.True, "no context draws from every take");
        }

        [Test]
        public void AVariantIndexPlaysThatAuthoredTakeAndIgnoresTheContext()
        {
            using MadeObjects made = new();
            AudioClip wood = Clip(made);
            AudioClip tile = Clip(made);
            SfxVariant[] takes = { new SfxVariant(new(wood) { Context = "wood" }), new SfxVariant(new()), new SfxVariant(new(tile) { Context = "tile" }) };
            SfxCue footstep = Cue(made, new SfxCueOptions(takes) { Key = "footstep", MinimumIntervalSeconds = 0f });
            SfxCue hum = Cue(made, new SfxCueOptions(takes) { Key = "hum", Loop = true });
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(footstep, hum) { VoiceCount = 1, LoopingVoiceLimit = 1 }));
            AudioSource voice = OnlyVoice(player);

            for (int play = 0; play < 4; ++play)
            {
                Assert.That(player.Play(footstep, new SfxPlayOptions { VariantIndex = 2 }), Is.True);
                Assert.That(voice.clip == tile, Is.True, "the index counts every authored take, an empty one included");
                voice.Stop();
                Assert.That(player.Play("footstep", SfxPlayOptions.Default.WithVariantIndex(0).WithContext("tile")), Is.True);
                Assert.That(voice.clip == wood, Is.True, "an explicit take ignores the context");
                voice.Stop();
            }

            Assert.That(player.TryPlayLooping("hum", SfxPlayOptions.Default.WithVariantIndex(2), out SfxLoopHandle loop), Is.True);
            Assert.That(voice.clip == tile, Is.True, "a loop plays the explicit take too");
            Assert.That(player.StopLoop(loop), Is.True);
            Assert.That(player.DropCounts.Total, Is.Zero);
        }

        [TestCase(-1)]
        [TestCase(1)]
        [TestCase(3)]
        [TestCase(int.MaxValue)]
        [TestCase(int.MinValue)]
        public void AVariantIndexOutsideTheTakesOrOnAnEmptyTakeDropsThePlay(int index)
        {
            using MadeObjects made = new();
            SfxVariant[] takes = { new SfxVariant(Clip(made)), new SfxVariant(new()), new SfxVariant(Clip(made)) };
            SfxCue cue = Cue(made, new SfxCueOptions(takes) { MinimumIntervalSeconds = 0f });
            SfxCue hum = Cue(made, new SfxCueOptions(takes) { Loop = true });
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(cue, hum) { VoiceCount = 1, LoopingVoiceLimit = 1 }));
            List<SfxDropReason> drops = new();
            player.CueDropped += (_, reason) => drops.Add(reason);
            SfxPlayOptions options = SfxPlayOptions.Default.WithVariantIndex(index);

            Assert.That(player.Play(cue, options), Is.False);
            Assert.That(player.TryPlayLooping(hum, options, out SfxLoopHandle loop), Is.False);
            Assert.That(loop.Equals(new SfxLoopHandle()), Is.True);
            Assert.That(drops, Is.EqualTo(new[] { SfxDropReason.NotPlayable, SfxDropReason.NotPlayable }));
            Assert.That(OnlyVoice(player).isPlaying, Is.False);
            Assert.That(player.Play(cue, options.WithVariantIndex(null)), Is.True, "no index draws a take");
        }

        [Test]
        public void AnExplicitTakeLeavesTheShuffleBagTheTakeHistoryAndFollowersAlone()
        {
            using MadeObjects made = new();
            AudioClip[] clips = { Clip(made), Clip(made), Clip(made), Clip(made) };
            SfxVariant[] takes = { new SfxVariant(clips[0]), new SfxVariant(clips[1]), new SfxVariant(clips[2]), new SfxVariant(clips[3]) };
            SfxCue shuffled = Cue(
                made,
                new SfxCueOptions(takes)
                {
                    MinimumIntervalSeconds = 0f,
                    Variation = new SfxVariation { UseShuffle = true },
                }
            );
            AudioClip[] answers = { Clip(made), Clip(made), Clip(made), Clip(made) };
            SfxVariant[] answerTakes = { new SfxVariant(answers[0]), new SfxVariant(answers[1]), new SfxVariant(answers[2]), new SfxVariant(answers[3]) };
            SfxCue answer = Cue(made, new SfxCueOptions(answerTakes) { MinimumIntervalSeconds = 0f, FollowsTakeOf = shuffled });
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(shuffled, answer) { VoiceCount = 1, DrawSeed = 11 }));
            AudioSource voice = OnlyVoice(player);

            int PlayedTake(SfxCue cue, AudioClip[] from, in SfxPlayOptions options)
            {
                Assert.That(player.Play(cue, options), Is.True);
                int played = Array.IndexOf(from, voice.clip);
                voice.Stop();
                Assert.That(played, Is.Not.EqualTo(-1), "the play used one of the cue's takes");
                return played;
            }

            int last = -1;
            for (int cycle = 0; cycle < 16; ++cycle)
            {
                bool[] drawn = new bool[clips.Length];
                int first = PlayedTake(shuffled, clips, SfxPlayOptions.Default);
                Assert.That(first, Is.Not.EqualTo(last), "a new cycle never repeats the last drawn take");
                drawn[first] = true;
                int second = PlayedTake(shuffled, clips, SfxPlayOptions.Default);
                drawn[second] = true;
                int waiting = 0;
                while (drawn[waiting])
                {
                    ++waiting;
                }

                int explicitTake = cycle % 2 == 0 ? waiting : first;
                Assert.That(PlayedTake(shuffled, clips, SfxPlayOptions.Default.WithVariantIndex(explicitTake)), Is.EqualTo(explicitTake));
                Assert.That(PlayedTake(answer, answers, SfxPlayOptions.Default), Is.EqualTo(second), "a following cue follows the last drawn take, not the explicit one");
                int third = PlayedTake(shuffled, clips, SfxPlayOptions.Default);
                drawn[third] = true;
                last = PlayedTake(shuffled, clips, SfxPlayOptions.Default);
                drawn[last] = true;
                foreach (bool seen in drawn)
                {
                    Assert.That(seen, Is.True, $"cycle {cycle} draws every take once, though take {explicitTake} also played by index");
                }
            }
        }

        [Test]
        public void KeyedLoopsStartThroughTheLibraryAndAnUnknownKeyDrops()
        {
            using MadeObjects made = new();
            SfxCue hum = Cue(made, OneShot(made, "hum").WithLoop().WithSpatialBlend(1f));
            SfxCue strike = Cue(made, OneShot(made, "strike").WithLoop());
            SfxCue hit = Cue(made, OneShot(made, "hit"));
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(hum, strike, hit) { VoiceCount = 8, LoopingVoiceLimit = 8 }));
            AudioSource[] voices = player.GetComponentsInChildren<AudioSource>();
            List<SfxDropReason> drops = new();
            player.CueDropped += (_, reason) => drops.Add(reason);
            List<SfxLoopHandle> held = new();
            Vector3 where = new(1f, 2f, 3f);
            SfxPlayOptions changed = new()
            {
                VolumeScale = 0.5f,
                PitchScale = 2f,
                PanStereo = 0.25f,
            };
            try
            {
                Assert.That(player.TryPlayLooping("hum", out SfxLoopHandle flat), Is.True);
                held.Add(flat);
                Assert.That(voices[flat.voice].loop, Is.True);
                Assert.That(voices[flat.voice].spatialBlend, Is.Zero);
                Assert.That(player.TryPlayLooping("hum", where, out SfxLoopHandle placed), Is.True);
                held.Add(placed);
                Assert.That(voices[placed.voice].spatialBlend, Is.EqualTo(1f));
                Assert.That((voices[placed.voice].transform.position - where).sqrMagnitude, Is.LessThan(Tolerance));
                Assert.That(player.TryPlayLooping("hum", changed, out SfxLoopHandle byKey), Is.True);
                held.Add(byKey);
                AssertChanged(voices[byKey.voice]);
                Assert.That(player.TryPlayLooping(hum, changed, out SfxLoopHandle byReference), Is.True);
                held.Add(byReference);
                AssertChanged(voices[byReference.voice]);

                Assert.That(player.TryPlayDrivenLoop("strike", out SfxLoopHandle driven), Is.True);
                held.Add(driven);
                Assert.That(voices[driven.voice].loop, Is.False, "a driven loop plays one pass per signal");
                Assert.That(player.RestartLoop(driven), Is.True);
                Assert.That(player.TryPlayDrivenLoop("strike", where, out SfxLoopHandle drivenPlaced), Is.True);
                held.Add(drivenPlaced);
                Assert.That(voices[drivenPlaced.voice].spatialBlend, Is.Zero, "a 2D cue ignores the position");
                Assert.That(player.TryPlayDrivenLoop("strike", changed, out SfxLoopHandle drivenByKey), Is.True);
                held.Add(drivenByKey);
                Assert.That(player.RestartLoop(drivenByKey), Is.True);
                AssertChanged(voices[drivenByKey.voice]);
                Assert.That(player.TryPlayDrivenLoop(strike, changed, out SfxLoopHandle drivenByReference), Is.True);
                held.Add(drivenByReference);
                AssertChanged(voices[drivenByReference.voice]);
                Assert.That(player.HeldVoiceCount, Is.EqualTo(8));
            }
            finally
            {
                foreach (SfxLoopHandle handle in held)
                {
                    _ = player.StopLoop(handle);
                }
            }

            Assert.That(player.HeldVoiceCount, Is.Zero);
            Assert.That(player.TryPlayLooping("missing", out SfxLoopHandle missing), Is.False);
            Assert.That(missing.Equals(new SfxLoopHandle()), Is.True);
            Assert.That(player.TryPlayDrivenLoop("missing", where, out _), Is.False);
            Assert.That(player.TryPlayLooping("hit", out _), Is.False);
            Assert.That(player.TryPlayDrivenLoop("hit", changed, out _), Is.False);
            Assert.That(drops, Is.EqualTo(new[] { SfxDropReason.NotPlayable, SfxDropReason.NotPlayable, SfxDropReason.WrongPlayMethod, SfxDropReason.WrongPlayMethod }));
        }
    }
}
