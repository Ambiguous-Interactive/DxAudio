namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System;
    using System.Collections.Generic;
    using NUnit.Framework;
    using UnityEngine;

    public sealed class MusicControlTests
    {
        private static DspChainAsset Chain(MadeObjects made, float gain, out Stage stage, Action create = null)
        {
            stage = made.Track(ScriptableObject.CreateInstance<Stage>());
            stage.gain = gain;
            stage.create = create;
            return made.Track(DspChainAsset.Create(new(stage)));
        }

        private static AudioSource SourceFor(MusicPlayer player, AudioClip clip)
        {
            for (int index = 0; index < player.DeckCount; ++index)
            {
                AudioSource source = player.GetMonitorSource(index);
                if (source != null && source.clip == clip)
                {
                    return source;
                }
            }

            return null;
        }

        private static AudioClip Clip(MadeObjects made, string name = "music", int samples = 32_000, int frequency = 8_000)
        {
            return made.Track(AudioClip.Create(name, samples, 1, frequency, stream: false));
        }

        private static MusicTrack Track(MadeObjects made, string context, bool loop = true, float startTimeSeconds = 0f, float volumeScale = 1f, DspChainAsset chain = null)
        {
            return made.Track(
                MusicTrack.Create(
                    new MusicTrackOptions(Clip(made, context))
                    {
                        Context = context,
                        Loop = loop,
                        StartTimeSeconds = startTimeSeconds,
                        VolumeScale = volumeScale,
                        Chain = chain,
                    }
                )
            );
        }

        private static MusicPlayer Player(MadeObjects made, float fadeIn = 1f, float fadeOut = 1f, params MusicTrack[] tracks)
        {
            MusicPlayer player = made.Track(new GameObject("music-control")).AddComponent<MusicPlayer>();
            player.Library = made.Track(
                MusicLibrary.Create(
                    new(tracks)
                    {
                        FadeInSeconds = fadeIn,
                        FadeInEase = MusicEase.Linear,
                        FadeOutSeconds = fadeOut,
                        FadeOutEase = MusicEase.Linear,
                    }
                )
            );
            return player;
        }

        [Test]
        public void PlayAndPlayContextOptionsOverrideLibraryFadesEasesAndStartTime()
        {
            using MadeObjects made = new();
            MusicTrack town = Track(made, "town", startTimeSeconds: 0.5f);
            MusicTrack boss = Track(made, "boss", startTimeSeconds: 0.5f);
            MusicTrack victory = Track(made, "victory", startTimeSeconds: 1f);
            MusicPlayer player = Player(made, fadeIn: 2f, fadeOut: 2f, town, boss, victory);

            // Hard-cut start at an explicit offset overriding the track's authored 0.5 s offset.
            MusicPlayOptions startNow = MusicPlayOptions.Default.WithFadeInSeconds(0f).WithStartTimeSeconds(1.25f);
            Assert.That(player.PlayContext("town", startNow), Is.True);
            AudioSource deck0 = player.GetMonitorSource(0);
            Assert.That(deck0.isPlaying, Is.True);
            Assert.That(deck0.volume, Is.EqualTo(1f).Within(0.0001f));
            Assert.That(deck0.timeSamples, Is.EqualTo(10_000));

            // Crossfade with custom per-call durations, eases, and explicit zero start time overriding 0.5 s.
            MusicPlayOptions custom = MusicPlayOptions
                .Default.WithFadeInSeconds(0.5f)
                .WithFadeInEase(MusicEase.InQuad)
                .WithFadeOutSeconds(0.4f)
                .WithFadeOutEase(MusicEase.OutCubic)
                .WithStartTimeSeconds(0f);
            player.Play(boss, custom);
            AudioSource deck1 = player.GetMonitorSource(1);
            Assert.That(deck1.clip, Is.SameAs(boss.Clip));
            Assert.That(deck1.timeSamples, Is.Zero, "explicit zero start time overrides track StartTimeSeconds");

            player.Tick(0.2f);
            float expectedIn = MusicEasing.Evaluate(MusicEase.InQuad, 0.2f / 0.5f);
            float expectedOut = 1f - MusicEasing.Evaluate(MusicEase.OutCubic, 0.2f / 0.4f);
            Assert.That(deck1.volume, Is.EqualTo(expectedIn).Within(0.0005f));
            Assert.That(deck0.volume, Is.EqualTo(expectedOut).Within(0.0005f));

            player.Tick(0.2f);
            Assert.That(deck0.isPlaying, Is.False, "custom 0.4 s fade-out completes on time");
            Assert.That(deck1.volume, Is.EqualTo(MusicEasing.Evaluate(MusicEase.InQuad, 0.4f / 0.5f)).Within(0.0005f));

            player.Tick(0.1f);
            Assert.That(deck1.volume, Is.EqualTo(1f).Within(0.0001f));

            // Subsequent plain PlayContext uses library defaults again (no leaked options).
            Assert.That(player.PlayContext("victory"), Is.True);
            AudioSource deck2 = player.GetMonitorSource(0);
            Assert.That(deck2.timeSamples, Is.EqualTo(8_000), "authored 1.0 s start time is used when options are omitted");
            player.Tick(1f);
            Assert.That(deck1.volume, Is.EqualTo(0.5f).Within(0.001f), "library 2 s fade-out is not polluted by prior options");
            Assert.That(deck2.volume, Is.EqualTo(0.5f).Within(0.001f), "library 2 s fade-in is not polluted by prior options");
            player.Stop(0f);
        }

        [Test]
        public void PlayContextWithUnknownContextReturnsFalseWithoutLeakingOptions()
        {
            using MadeObjects made = new();
            MusicTrack town = Track(made, "town");
            MusicPlayer player = Player(made, fadeIn: 1f, fadeOut: 1f, town);

            Assert.That(player.PlayContext("missing", MusicPlayOptions.Default.WithFadeInSeconds(0f)), Is.False);
            Assert.That(player.PlayContext("town"), Is.True);
            Assert.That(player.GetMonitorSource(0).volume, Is.Zero, "library fade-in still applies after a missed lookup");
            player.Stop(0f);
        }

        [Test]
        public void HardCutPlayRetiresOutgoingVoiceImmediatelyAndKeepSoundingPreservesPlayhead()
        {
            using MadeObjects made = new();
            MusicTrack town = Track(made, "town");
            MusicTrack boss = Track(made, "boss");
            MusicPlayer player = Player(made, fadeIn: 2f, fadeOut: 2f, town, boss);

            player.Play(town, MusicPlayOptions.Default.WithFadeInSeconds(0f));
            AudioSource deck0 = player.GetMonitorSource(0);
            deck0.timeSamples = 12_000;

            // Calling Play on the already-playing track keeps its playhead and does not leak options.
            player.Play(town, MusicPlayOptions.Default.WithFadeInSeconds(0f).WithFadeOutSeconds(0f).WithStartTimeSeconds(0.5f));
            Assert.That(deck0.timeSamples, Is.EqualTo(12_000));

            // Switching with FadeOutSeconds = 0 retires the outgoing voice immediately before any Tick.
            player.Play(boss, MusicPlayOptions.Default.WithFadeInSeconds(0f).WithFadeOutSeconds(0f));
            Assert.That(deck0.isPlaying, Is.False);
            Assert.That(deck0.volume, Is.Zero);
            Assert.That(player.Current, Is.SameAs(boss));
            Assert.That(player.IsPlaying, Is.True);
            player.Stop(0f);
        }

        [Test]
        public void ReclaimingAnOutgoingTrackWithOptionsUsesPerCallFadeAndKeepsPlayhead()
        {
            using MadeObjects made = new();
            MusicTrack town = Track(made, "town");
            MusicTrack boss = Track(made, "boss");
            MusicPlayer player = Player(made, fadeIn: 2f, fadeOut: 2f, town, boss);

            player.Play(town, MusicPlayOptions.Default.WithFadeInSeconds(0f));
            AudioSource townSource = player.GetMonitorSource(0);
            townSource.timeSamples = 9_000;

            player.Play(boss, MusicPlayOptions.Default.WithFadeInSeconds(0f).WithFadeOutSeconds(1f));
            player.Tick(0.5f);
            Assert.That(townSource.volume, Is.EqualTo(0.5f).Within(0.001f));

            // Reclaim town with a fast 0.25 s linear fade-in and hard-cut boss.
            player.Play(town, MusicPlayOptions.Default.WithFadeInSeconds(0.25f).WithFadeInEase(MusicEase.Linear).WithFadeOutSeconds(0f).WithStartTimeSeconds(0f));
            Assert.That(player.GetMonitorSource(1).isPlaying, Is.False);
            Assert.That(townSource.timeSamples, Is.EqualTo(9_000), "reclaimed track keeps its playhead");
            player.Tick(0.125f);
            Assert.That(townSource.volume, Is.EqualTo(0.75f).Within(0.001f));
            player.Tick(0.125f);
            Assert.That(townSource.volume, Is.EqualTo(1f).Within(0.001f));
            player.Stop(0f);
        }

        [Test]
        public void StopWithFadeOverridesLibraryAndShortensExistingOutgoingFades()
        {
            using MadeObjects made = new();
            MusicTrack town = Track(made, "town");
            MusicTrack boss = Track(made, "boss");
            MusicPlayer player = Player(made, fadeIn: 0f, fadeOut: 2f, town, boss);
            int stops = 0;
            player.Stopped += () => ++stops;

            player.Play(town);
            AudioSource deck0 = player.GetMonitorSource(0);
            player.Stop(0.5f, MusicEase.OutQuad);
            Assert.That(stops, Is.EqualTo(1));
            Assert.That(player.Current == null, Is.True);

            player.Tick(0.25f);
            float expected = 1f - MusicEasing.Evaluate(MusicEase.OutQuad, 0.5f);
            Assert.That(deck0.volume, Is.EqualTo(expected).Within(0.0005f));

            // A longer Stop does not lengthen an already-shorter outgoing fade, nor fire Stopped again.
            player.Stop(4f, MusicEase.Linear);
            Assert.That(stops, Is.EqualTo(1));
            player.Tick(0.25f);
            Assert.That(deck0.isPlaying, Is.False);

            // A shorter Stop(0f) cuts an in-progress slow fade immediately.
            player.Play(town);
            player.Play(boss);
            AudioSource fading = player.GetMonitorSource(0);
            AudioSource active = player.GetMonitorSource(1);
            Assert.That(fading.isPlaying, Is.True);
            Assert.That(active.isPlaying, Is.True);

            player.Stop(0f);
            Assert.That(stops, Is.EqualTo(2));
            Assert.That(fading.isPlaying, Is.False);
            Assert.That(active.isPlaying, Is.False);
            Assert.That(player.IsPlaying, Is.False);

            // Stop(fade) also clears stacked overrides.
            player.Play(town);
            MusicOverrideLease first = player.Override(boss);
            player.Stop(0.2f, MusicEase.Linear);
            Assert.That(player.IsOverridden, Is.False);
            Assert.That(player.ReleaseOverride(first), Is.False);
            player.Tick(0.2f);
            Assert.That(player.IsPlaying, Is.False);
        }

        [Test]
        public void PitchPropertyAndSetPitchRampClampSanitizeAndApplyToAllVoices()
        {
            using MadeObjects made = new();
            MusicTrack town = Track(made, "town");
            MusicTrack boss = Track(made, "boss");
            MusicPlayer player = Player(made, fadeIn: 0f, fadeOut: 1f, town, boss);

            Assert.That(player.Pitch, Is.EqualTo(1f));
            player.Play(town);
            AudioSource deck0 = player.GetMonitorSource(0);
            Assert.That(deck0.pitch, Is.EqualTo(1f));

            // Direct assignment applies immediately and clamps to AudioPitchMath bounds; NaN is ignored.
            player.Pitch = 0.5f;
            Assert.That(player.Pitch, Is.EqualTo(0.5f));
            Assert.That(deck0.pitch, Is.EqualTo(0.5f));
            player.Pitch = float.NaN;
            Assert.That(player.Pitch, Is.EqualTo(0.5f));
            player.Pitch = 10f;
            Assert.That(player.Pitch, Is.EqualTo(AudioPitchMath.MaximumPitchScale));
            Assert.That(deck0.pitch, Is.EqualTo(AudioPitchMath.MaximumPitchScale));
            player.Pitch = -2f;
            Assert.That(player.Pitch, Is.EqualTo(AudioPitchMath.MinimumPitchScale));
            Assert.That(deck0.pitch, Is.EqualTo(AudioPitchMath.MinimumPitchScale));

            // Reset to 1, start a crossfade so two voices are in use, and ramp pitch with ease.
            player.Pitch = 1f;
            player.Play(boss);
            AudioSource deck1 = player.GetMonitorSource(1);
            Assert.That(deck1.pitch, Is.EqualTo(1f));

            player.SetPitch(0.5f, 1f, MusicEase.InQuad);
            Assert.That(player.Pitch, Is.EqualTo(0.5f));
            Assert.That(deck0.pitch, Is.EqualTo(1f));
            Assert.That(deck1.pitch, Is.EqualTo(1f));

            player.Tick(0.5f);
            float midpoint = AudioMath.Lerp(1f, 0.5f, MusicEasing.Evaluate(MusicEase.InQuad, 0.5f));
            Assert.That(deck0.pitch, Is.EqualTo(midpoint).Within(0.0005f), "outgoing crossfade voice follows pitch ramp");
            Assert.That(deck1.pitch, Is.EqualTo(midpoint).Within(0.0005f), "current voice follows pitch ramp");

            // Retargeting mid-ramp starts smoothly from the current ramped value.
            player.SetPitch(1.5f, 1f, MusicEase.Linear);
            Assert.That(deck1.pitch, Is.EqualTo(midpoint).Within(0.0005f));
            player.Tick(0.5f);
            float retargetMid = AudioMath.Lerp(midpoint, 1.5f, 0.5f);
            Assert.That(deck1.pitch, Is.EqualTo(retargetMid).Within(0.0005f));

            // NaN leaves an active ramp untouched.
            player.SetPitch(float.NaN, 0.5f, MusicEase.Linear);
            Assert.That(player.Pitch, Is.EqualTo(1.5f));
            player.Tick(0.5f);
            Assert.That(deck1.pitch, Is.EqualTo(1.5f).Within(0.0005f));

            // Immediate SetPitch (0 or negative duration) snaps immediately and survives device reset.
            player.SetPitch(0.75f, -1f, (MusicEase)99);
            Assert.That(deck1.pitch, Is.EqualTo(0.75f));
            deck1.Stop();
            deck1.pitch = 1f;
            player.OnAudioConfigurationChanged(deviceChanged: true);
            Assert.That(deck1.pitch, Is.EqualTo(0.75f));
            player.Stop(0f);
        }

        [Test]
        public void NestedOverridesStackLifoHandleBuriedReleasesAndDestroyedTracks()
        {
            using MadeObjects made = new();
            MusicTrack town = Track(made, "town");
            MusicTrack boss = Track(made, "boss");
            MusicTrack victory = Track(made, "victory");
            MusicTrack jingle = Track(made, "jingle");
            MusicPlayer player = Player(made, fadeIn: 0f, fadeOut: 0f, town, boss, victory, jingle);
            List<MusicTrack> changed = new();
            player.TrackChanged += changed.Add;

            player.Play(town);
            MusicOverrideLease bossLease = player.Override(boss);
            MusicOverrideLease victoryLease = player.Override(victory, MusicPlayOptions.Default.WithStartTimeSeconds(0.5f));
            Assert.That(player.Current, Is.SameAs(victory));
            AudioSource victorySource = SourceFor(player, victory.Clip);
            Assert.That(victorySource != null, Is.True);
            Assert.That(victorySource.timeSamples, Is.EqualTo(4_000));

            // Releasing victory hands back to boss, not town.
            Assert.That(player.ReleaseOverride(victoryLease), Is.True);
            Assert.That(player.IsOverridden, Is.True);
            Assert.That(player.Current, Is.SameAs(boss));

            // Stack jingle over boss, destroy jingle, and verify fallback goes to live boss.
            MusicOverrideLease jingleLease = player.Override(jingle);
            Assert.That(player.Current, Is.SameAs(jingle));
            made.DestroyNow(jingle);
            Assert.That(player.Current, Is.SameAs(boss), "destroyed top override falls back to live buried override");
            Assert.That(player.ReleaseOverride(jingleLease), Is.True);
            Assert.That(player.Current, Is.SameAs(boss));

            // Destroy buried boss while victory is on top; releasing victory skips destroyed boss to town.
            MusicOverrideLease top = player.Override(victory);
            made.DestroyNow(boss);
            Assert.That(player.Current, Is.SameAs(victory));
            Assert.That(player.ReleaseOverride(top), Is.True);
            Assert.That(player.Current, Is.SameAs(town));
            Assert.That(player.ReleaseOverride(bossLease), Is.False);
            Assert.That(player.IsOverridden, Is.False);
            Assert.That(changed, Is.EqualTo(new[] { town, boss, victory, boss, jingle, boss, victory, town }));
            player.Stop(0f);
        }

        [Test]
        public void FailingNestedOverrideKeepsPriorOverrideAndThrowingPriorOverrideFadesReleasedTop()
        {
            using MadeObjects made = new();
            MusicTrack town = Track(made, "town");
            DspChainAsset bossChain = Chain(made, 0.5f, out Stage bossStage);
            MusicTrack boss = Track(made, "boss", chain: bossChain);
            MusicTrack victory = Track(made, "victory");
            MusicTrack broken = Track(made, "broken", chain: Chain(made, 0.5f, out _, () => throw new InvalidOperationException("broken")));
            MusicPlayer player = Player(made, fadeIn: 0f, fadeOut: 0.5f, town, boss, victory);

            player.Play(town);
            using MusicOverrideLease bossLease = player.Override(boss);
            AudioSource bossSource = player.GetMonitorSource(1);
            bossSource.timeSamples = 6_000;

            int changes = 0;
            int stops = 0;
            player.TrackChanged += _ => ++changes;
            player.Stopped += () => ++stops;

            // A failing nested override must NOT fade out, stop, or restart the active lower override.
            Assert.Throws<InvalidOperationException>(() => player.Override(broken, MusicPlayOptions.Default.WithFadeOutSeconds(0f)));
            Assert.That(player.Current, Is.SameAs(boss));
            Assert.That(player.IsOverridden, Is.True);
            Assert.That(bossSource.isPlaying, Is.True);
            Assert.That(bossSource.timeSamples, Is.EqualTo(6_000));
            Assert.That(changes, Is.Zero);
            Assert.That(stops, Is.Zero);

            // Releasing victory when boss's effect throws must still fade victory out cleanly.
            MusicOverrideLease victoryLease = player.Override(victory);
            player.Tick(0.5f);
            AudioSource victorySource = SourceFor(player, victory.Clip);
            Assert.That(victorySource != null, Is.True);
            Assert.That(victorySource.clip, Is.SameAs(victory.Clip));

            bossStage.create = () => throw new InvalidOperationException("boss failed");
            Assert.Throws<InvalidOperationException>(() => victoryLease.Dispose());
            Assert.That(player.Current, Is.SameAs(boss));
            player.Tick(0.5f);
            Assert.That(victorySource.isPlaying, Is.False, "released top override fades out even when lower override fails");
            player.Stop(0f);
        }

        [TestCase(0f)]
        [TestCase(0.25f)]
        public void ExternallyPausedNonLoopingTrackStaysAliveAndStillEndsWhenItRunsOut(float startTimeSeconds)
        {
            using MadeObjects made = new();
            MusicTrack sting = Track(made, "sting", loop: false, startTimeSeconds: startTimeSeconds);
            MusicPlayer player = Player(made, fadeIn: 0f, fadeOut: 0f, sting);
            int stops = 0;
            player.Stopped += () => ++stops;

            player.Play(sting);
            AudioSource source = player.GetMonitorSource(0);
            int originSamples = source.timeSamples;
            Assert.That(originSamples, Is.EqualTo(Mathf.RoundToInt(startTimeSeconds * 8_000)));

            // Simulate playback advancing, then the game pausing the AudioSource directly (not MusicPlayer.Paused).
            source.timeSamples = 12_000;
            source.Pause();
            Assert.That(source.isPlaying, Is.False);

            for (int frame = 0; frame < 5; ++frame)
            {
                player.Tick(0.1f);
            }

            Assert.That(stops, Is.Zero, "external AudioSource.Pause must not fire Stopped");
            Assert.That(player.Current, Is.SameAs(sting));
            Assert.That(player.TryObserveDeck(0, out MusicTrack held, out _), Is.True);
            Assert.That(held, Is.SameAs(sting));
            Assert.That(source.timeSamples, Is.EqualTo(12_000));

            // Toggling MusicPlayer.Paused while externally paused must not falsely silence the track.
            player.Paused = true;
            Assert.That(stops, Is.Zero);
            player.Paused = false;
            Assert.That(stops, Is.Zero);

            // Re-pause externally and verify UnPause resumes cleanly from the paused playhead.
            source.timeSamples = 12_000;
            source.Pause();
            player.Tick(0.1f);
            Assert.That(stops, Is.Zero);
            source.UnPause();
            Assert.That(source.isPlaying, Is.True);
            Assert.That(player.IsPlaying, Is.True);
            Assert.That(source.timeSamples, Is.GreaterThanOrEqualTo(12_000));

            // Natural run-out: Unity stops the source and leaves timeSamples at originSamples (after the end frame).
            source.Stop();
            source.timeSamples = originSamples;
            player.Tick(0.1f);
            Assert.That(stops, Is.EqualTo(1), "a track that ran out back to its origin ends on the next update");
            Assert.That(player.IsPlaying, Is.False);

            // Replaying restarts and also detects Stop() at sample 0.
            player.Play(sting);
            Assert.That(player.IsPlaying, Is.True);
            source.Stop();
            player.Tick(0.1f);
            Assert.That(stops, Is.EqualTo(2));
            Assert.That(player.IsPlaying, Is.False);
        }

        [Test]
        public void ReentrantFactoryPlayWithoutOptionsDoesNotInheritOuterOptions()
        {
            using MadeObjects made = new();
            MusicTrack town = Track(made, "town");
            MusicTrack fallback = Track(made, "fallback", startTimeSeconds: 0.5f);
            MusicPlayer player = Player(made, fadeIn: 2f, fadeOut: 2f, town, fallback);

            DspChainAsset redirect = Chain(made, 1f, out _, () => player.Play(fallback));
            MusicTrack triggered = Track(made, "triggered", chain: redirect);

            player.Play(town, MusicPlayOptions.Default.WithFadeInSeconds(0f));
            player.Play(triggered, MusicPlayOptions.Default.WithFadeInSeconds(0f).WithFadeOutSeconds(0f).WithStartTimeSeconds(0f));

            Assert.That(player.Current, Is.SameAs(fallback));
            Assert.That(player.GetMonitorSource(0).isPlaying, Is.True, "fallback used library fade-out instead of outer hard cut");
            AudioSource fallbackSource = player.GetMonitorSource(1);
            Assert.That(fallbackSource.clip, Is.SameAs(fallback.Clip));
            Assert.That(fallbackSource.timeSamples, Is.EqualTo(4_000), "fallback used its own StartTimeSeconds");
            Assert.That(fallbackSource.volume, Is.Zero, "fallback used library fade-in instead of outer hard cut");
            player.Stop(0f);
        }

        [Test]
        public void ReentrantScopedOverrideAndRejectedOverridePreserveExpectedOptions()
        {
            using MadeObjects made = new();
            MusicTrack town = Track(made, "town");
            MusicTrack flash = Track(made, "flash");
            MusicPlayer player = Player(made, fadeIn: 2f, fadeOut: 2f, town, flash);
            player.Play(town, MusicPlayOptions.Default.WithFadeInSeconds(0f));

            // Finding 1: a scoped Override(..., custom) created and disposed inside CreateEffect must not leak onto triggered.
            DspChainAsset scopedChain = Chain(made, 1f, out _, () =>
            {
                using (player.Override(flash, MusicPlayOptions.Default.WithFadeInSeconds(0f).WithFadeOutSeconds(0f).WithStartTimeSeconds(3f))) { }
            });
            MusicTrack triggered = Track(made, "triggered", startTimeSeconds: 0.5f, chain: scopedChain);
            player.Play(triggered);
            AudioSource triggeredSource = player.GetMonitorSource(1);
            Assert.That(player.Current, Is.SameAs(triggered));
            Assert.That(triggeredSource.timeSamples, Is.EqualTo(4_000), "disposed scoped override did not leak StartTimeSeconds");
            Assert.That(triggeredSource.volume, Is.Zero, "disposed scoped override did not leak FadeInSeconds");
            Assert.That(player.GetMonitorSource(0).isPlaying, Is.True, "disposed scoped override did not leak FadeOutSeconds");
            player.Stop(0f);

            // Finding 2: a rejected Override(null/unplayable, ...) during PrepareVoices must not clobber outer Play options.
            player.Play(town, MusicPlayOptions.Default.WithFadeInSeconds(0f));
            DspChainAsset rejectChain = Chain(made, 1f, out _, () => _ = player.Override(null, MusicPlayOptions.Default));
            MusicTrack customTrack = Track(made, "custom", startTimeSeconds: 0.25f, chain: rejectChain);
            player.Play(customTrack, MusicPlayOptions.Default.WithFadeInSeconds(0f).WithFadeOutSeconds(0f).WithStartTimeSeconds(1.5f));
            AudioSource customSource = player.GetMonitorSource(1);
            Assert.That(player.Current, Is.SameAs(customTrack));
            Assert.That(customSource.timeSamples, Is.EqualTo(12_000), "rejected override did not clobber StartTimeSeconds");
            Assert.That(customSource.volume, Is.EqualTo(1f).Within(0.0001f), "rejected override did not clobber FadeInSeconds");
            Assert.That(player.GetMonitorSource(0).isPlaying, Is.False, "rejected override did not clobber FadeOutSeconds");
            player.Stop(0f);
        }

        [Test]
        public void ReentrantStopWithFadeShortensExistingOutgoingFades()
        {
            using MadeObjects made = new();
            MusicTrack town = Track(made, "town");
            MusicTrack boss = Track(made, "boss");
            MusicPlayer player = Player(made, fadeIn: 0f, fadeOut: 2f, town, boss);

            player.Play(town);
            player.Play(boss);
            AudioSource outgoingTown = player.GetMonitorSource(0);
            AudioSource activeBoss = player.GetMonitorSource(1);
            Assert.That(outgoingTown.isPlaying, Is.True);
            Assert.That(activeBoss.isPlaying, Is.True);

            MusicTrack stopper = Track(made, "stopper", chain: Chain(made, 1f, out _, () => player.Stop(0f)));
            player.Play(stopper);

            Assert.That(player.Current == null, Is.True);
            Assert.That(activeBoss.isPlaying, Is.False);
            Assert.That(outgoingTown.isPlaying, Is.False, "re-entrant Stop(0f) also shortens already-fading outgoing voices");

            // Re-entrant Stop(0f) inside a BusChain factory when Current is already null must still shorten outgoing fades.
            player.Play(town);
            player.Stop(2f);
            AudioSource fading = player.GetMonitorSource(0);
            Assert.That(fading.isPlaying, Is.True);
            player.BusChain = Chain(made, 0.5f, out _, () => player.Stop(0f));
            Assert.That(fading.isPlaying, Is.False, "Stop(0f) from a BusChain factory shortens outgoing fades even when Current is null");
        }

        [Test]
        public void DeferredBusRetryInPlayPreservesCallerOptions()
        {
            using MadeObjects made = new();
            MusicTrack town = Track(made, "town");
            MusicPlayer player = Player(made, fadeIn: 2f, fadeOut: 2f, town);
            player.Play(town, MusicPlayOptions.Default.WithFadeInSeconds(0f));

            DspChainAsset bus3 = Chain(made, 0.25f, out _);
            DspChainAsset bus2 = Chain(made, 0.5f, out _, () => player.BusChain = bus3);
            DspChainAsset bus1 = Chain(made, 0.75f, out _, () => player.BusChain = bus2);
            MusicTrack boss = Track(made, "boss", startTimeSeconds: 0.25f, chain: Chain(made, 1f, out _, () => player.BusChain = bus1));

            player.Play(boss, MusicPlayOptions.Default.WithFadeInSeconds(0f).WithStartTimeSeconds(1.25f));

            Assert.That(player.Current, Is.SameAs(boss));
            AudioSource bossSource = player.GetMonitorSource(1);
            Assert.That(bossSource.clip, Is.SameAs(boss.Clip));
            Assert.That(bossSource.volume, Is.EqualTo(1f).Within(0.0001f), "deferred Resume kept FadeInSeconds=0");
            Assert.That(bossSource.timeSamples, Is.EqualTo(10_000), "deferred Resume kept StartTimeSeconds=1.25");
            player.Stop(0f);
        }

        [Test]
        public void RepeatedIdenticalSetPitchDoesNotRestartActiveRampAndInitialPitchReachesFirstVoice()
        {
            using MadeObjects made = new();
            MusicTrack town = Track(made, "town");
            MusicPlayer player = Player(made, fadeIn: 0f, fadeOut: 0f, town);

            // Setting Pitch before first Play applies when voices are created.
            player.Pitch = float.PositiveInfinity;
            Assert.That(player.Pitch, Is.EqualTo(AudioPitchMath.MaximumPitchScale));
            player.Pitch = float.NegativeInfinity;
            Assert.That(player.Pitch, Is.EqualTo(AudioPitchMath.MinimumPitchScale));
            player.Pitch = 1.5f;
            player.Play(town);
            AudioSource deck0 = player.GetMonitorSource(0);
            Assert.That(deck0.pitch, Is.EqualTo(1.5f));

            // Non-finite durations apply immediately; repeated identical SetPitch calls advance smoothly to completion.
            player.SetPitch(1f, float.NaN, MusicEase.Linear);
            Assert.That(deck0.pitch, Is.EqualTo(1f));
            player.SetPitch(0.5f, float.PositiveInfinity, MusicEase.Linear);
            Assert.That(deck0.pitch, Is.EqualTo(0.5f));
            player.Pitch = 1f;

            for (int step = 0; step < 10; ++step)
            {
                player.SetPitch(0.5f, 1f, MusicEase.InQuad);
                player.Tick(0.1f);
            }

            Assert.That(deck0.pitch, Is.EqualTo(0.5f).Within(0.0005f), "calling SetPitch with the same target each frame must not stall the ramp");
            player.Stop(0f);
        }

        [Test]
        public void ExternallyPausedLoopingTrackAfterWrapAroundStaysAliveAcrossPauseAndReplay()
        {
            using MadeObjects made = new();
            MusicTrack theme = Track(made, "theme", loop: true, startTimeSeconds: 2f);
            MusicPlayer player = Player(made, fadeIn: 0f, fadeOut: 0f, theme);
            int stops = 0;
            player.Stopped += () => ++stops;

            player.Play(theme);
            AudioSource source = player.GetMonitorSource(0);
            Assert.That(source.timeSamples, Is.EqualTo(16_000));

            // Simulate loop wrapping around past clip end to sample 4_000 (< 16_000), then game calling source.Pause().
            source.timeSamples = 4_000;
            source.Pause();
            player.Tick(0.1f);
            player.Paused = true;
            player.Paused = false;
            player.Play(theme);

            Assert.That(stops, Is.Zero, "externally paused looping track after wrap-around must not fire Stopped");
            Assert.That(source.timeSamples, Is.EqualTo(4_000), "Play(sameTrack) must keep the wrapped playhead");
            source.UnPause();
            Assert.That(source.isPlaying, Is.True);
            player.Stop(0f);
        }

        [Test]
        public void StopWithFadeInExternalMixShortensStoppingDeckAndNonLoopingResetRecoveryDetectsRunOut()
        {
            using MadeObjects made = new();
            MusicTrack theme = Track(made, "theme");
            MusicPlayer external = Player(made, fadeIn: 0f, fadeOut: 2f, theme);
            Assert.That(external.TryUseExternalMix(), Is.True);
            external.Pitch = 0.8f;
            external.Play(theme);
            external.CurrentVoiceGain = 0.8f;
            AudioSource extSource = external.GetMonitorSource(0);
            Assert.That(extSource.pitch, Is.EqualTo(0.8f));
            external.Stop();
            external.Tick(0.5f);
            Assert.That(extSource.isPlaying, Is.True);
            external.Stop(0f);
            Assert.That(extSource.isPlaying, Is.False);
            Assert.That(extSource.clip == null, Is.True);

            // Non-looping track started with per-call StartTimeSeconds survives config reset and still ends on run-out.
            MusicTrack sting = Track(made, "sting", loop: false, startTimeSeconds: 0f);
            MusicPlayer player = Player(made, fadeIn: 0f, fadeOut: 0f, sting);
            int stops = 0;
            player.Stopped += () => ++stops;
            player.Play(sting, MusicPlayOptions.Default.WithStartTimeSeconds(1f));
            AudioSource source = player.GetMonitorSource(0);
            Assert.That(source.timeSamples, Is.EqualTo(8_000));

            source.timeSamples = 14_000;
            player.Tick(0.05f);
            source.Stop();
            source.timeSamples = 0;
            player.OnAudioConfigurationChanged(deviceChanged: true);
            Assert.That(source.isPlaying, Is.True);
            Assert.That(source.timeSamples, Is.EqualTo(14_000));

            // Natural run-out after recovery returns playhead to recovered origin (14_000).
            source.Stop();
            source.timeSamples = 14_000;
            player.Tick(0.05f);
            Assert.That(stops, Is.EqualTo(1));
            Assert.That(player.IsPlaying, Is.False);
        }

        private sealed class Stage : DspEffectAsset
        {
            internal Action create;
            internal float gain;

            public override string Describe()
            {
                return "Scale each sample";
            }

            public override DspEffect CreateEffect()
            {
                Action first = create;
                create = null;
                first?.Invoke();
                return new Scale(gain);
            }
        }

        private sealed class Scale : DspEffect
        {
            public override string DisplayName => "Scale";
            private readonly float _gain;

            public Scale(float gain)
            {
                _gain = gain;
            }

            public override void Process(float[] buffer, int offset, int count, int channels)
            {
                for (int index = offset; index < offset + count; ++index)
                {
                    buffer[index] *= _gain;
                }
            }

            protected override void PrepareCore(int sampleRate, int maxBlockSize, int channels) { }
        }
    }
}
