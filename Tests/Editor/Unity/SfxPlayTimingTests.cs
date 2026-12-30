namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System.Collections.Generic;
    using NUnit.Framework;
    using UnityEngine;

    public sealed class SfxPlayTimingTests
    {
        private const float Tolerance = 0.000001f;
        private const float CueVolume = 0.8f;
        private const float Tick = 0.02f;

        // Far enough ahead that no test outlives the wait.
        private const float LongWaitSeconds = 600f;

        private static SfxPlayer SfxPlayer(MadeObjects made, SfxLibrary library)
        {
            made.Track(library);
            SfxPlayer player = made.Track(new GameObject("sfx")).AddComponent<SfxPlayer>();
            player.Library = library;
            return player;
        }

        private static SfxCueOptions OneShot(MadeObjects made)
        {
            AudioClip clip = made.Track(AudioClip.Create("timing clip", 80_000, 1, 8_000, stream: false));
            return new SfxCueOptions(new[] { new SfxVariant(clip) }) { MinimumIntervalSeconds = 0f }.WithVolume(CueVolume);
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

        private static Transform Target(MadeObjects made, Vector3 position)
        {
            Transform target = made.Track(new GameObject("target")).transform;
            target.position = position;
            return target;
        }

        private static void AssertAt(AudioSource voice, Vector3 expected, string because)
        {
            Assert.That((voice.transform.position - expected).sqrMagnitude, Is.LessThan(Tolerance), because);
        }

        private static void AssertLevel(AudioSource voice, float expected, string because)
        {
            Assert.That(voice.volume, Is.EqualTo(expected).Within(Tolerance), because);
        }

        private static void AssertVoiceRefused(SfxPlayer player, SfxVoiceHandle handle)
        {
            Assert.That(player.IsPlaying(handle), Is.False);
            Assert.That(player.TrySetPosition(handle, Vector3.up), Is.False);
            Assert.That(player.TrySetFollowTarget(handle, null), Is.False);
            Assert.That(player.TrySetVolume(handle, 0.5f), Is.False);
            Assert.That(player.TrySetVolume(handle, 0.5f, 0.1f), Is.False);
            Assert.That(player.TrySetPitch(handle, 1.5f), Is.False);
            Assert.That(player.TrySetPitch(handle, 1.5f, 0.1f), Is.False);
            Assert.That(player.TrySetLowPass(handle, 1_000f), Is.False);
            Assert.That(player.TrySetDspParameter(handle, "frequencyHz", 900f), Is.False);
            Assert.That(player.TrySetDspParameter(handle, 0, "frequencyHz", 900f), Is.False);
            Assert.That(player.TrySetGraphParameter(handle, new DspParameterAddress("branch", "frequencyHz", 0), 900f), Is.False);
            Assert.That(player.TrySeekFromStart(handle, 1f), Is.False);
        }

        private static void AssertSilentPlayCanMove(SfxPlayer player, SfxVoiceHandle handle, AudioSource voice, float baseVolume)
        {
            Assert.That(player.IsPlaying(handle), Is.False);
            Assert.That(player.TrySeekFromStart(handle, 1f), Is.False);
            Assert.That(player.TrySetPosition(handle, Vector3.up), Is.True);
            AssertAt(voice, Vector3.up, "a play that goes on moves in its silence");
            Assert.That(player.TrySetVolume(handle, 0.25f), Is.True);
            AssertLevel(voice, baseVolume * 0.25f, "a play that goes on changes level in its silence");
            Assert.That(player.TrySetVolume(handle, 0.5f), Is.True);
            AssertLevel(voice, baseVolume * 0.5f, "a later level change in silence takes effect");
            float originalPitch = voice.pitch;
            Assert.That(player.TrySetPitch(handle, 1.5f), Is.True);
            Assert.That(voice.pitch, Is.EqualTo(originalPitch * 1.5f).Within(Tolerance), "a play that goes on changes pitch in its silence");
            Assert.That(player.TrySetPitch(handle, 1f), Is.True);
            Assert.That(player.TrySetLowPass(handle, 1_000f), Is.True);
            Assert.That(player.TrySetLowPass(handle, 0f), Is.True);
        }

        [Test]
        public void AnInactiveSourceCannotTakeAPlayOrSpendItsRateLimit()
        {
            using MadeObjects made = new();
            AudioClip clip = made.Track(AudioClip.Create("tap", 80_000, 1, 8_000, stream: false));
            SfxCue cue = Cue(made, new SfxCueOptions(new[] { new SfxVariant(clip) }) { MinimumIntervalSeconds = LongWaitSeconds });
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(cue) { VoiceCount = 2 }));
            AudioSource[] voices = player.GetComponentsInChildren<AudioSource>();
            voices[0].enabled = false;
            voices[1].gameObject.SetActive(false);
            Assert.That(player.TryPlay(cue, out SfxVoiceHandle missing), Is.False);
            Assert.That(missing, Is.EqualTo(SfxVoiceHandle.Invalid));

            voices[1].gameObject.SetActive(true);
            Assert.That(player.TryPlay(cue, out SfxVoiceHandle live), Is.True);
            Assert.That(live.voice, Is.EqualTo(1));
            Assert.That(player.IsPlaying(live), Is.True);
            Assert.That(player.TryPlay(cue, out _), Is.False);
        }

        [Test]
        public void AStolenStoppedOrForeignHandleCannotReachTheCurrentPlay()
        {
            using MadeObjects made = new();
            SfxCue cue = Cue(made, OneShot(made).WithKey("tap").WithSpatialBlend(1f));
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(cue) { VoiceCount = 1, LoopingVoiceLimit = 0 }));
            SfxPlayer other = SfxPlayer(made, SfxLibrary.Create(new(cue) { VoiceCount = 1 }));
            Assert.That(player.TryPlay("tap", out SfxVoiceHandle first), Is.True);
            Assert.That(player.IsPlaying(first), Is.True);
            Assert.That(player.HeldVoiceCount, Is.Zero);
            Assert.That(player.TryGetVoiceState(first.voice, out SfxVoiceState state, out int lease), Is.True);
            Assert.That(state.isHeld, Is.False);
            Assert.That(state.isPlaying, Is.True);
            Assert.That(lease, Is.Zero);
            Assert.That(player.TryPlay(cue, out SfxVoiceHandle dropped), Is.False);
            Assert.That(dropped, Is.EqualTo(SfxVoiceHandle.Invalid));
            Assert.That(player.DropCounts.noVoice, Is.EqualTo(1));
            Assert.That(other.TryPlay(cue, out SfxVoiceHandle foreign), Is.True);
            SfxPlayOptions urgent = SfxPlayOptions.Default.WithPosition(Vector3.right).WithPriorityOverride(SfxPriority.High);
            Assert.That(player.TryPlay("tap", urgent, out SfxVoiceHandle current), Is.True);
            Assert.That(current.voice, Is.EqualTo(first.voice));
            AudioSource voice = OnlyVoice(player);
            Playhead start = Playhead.Mark();
            Assert.That(player.TrySeekFromStart(current, 3f), Is.True);
            AssertVoiceRefused(player, first);
            AssertVoiceRefused(player, foreign);
            AssertVoiceRefused(player, dropped);
            Assert.That(player.IsPlaying(current), Is.True);
            Assert.That(other.IsPlaying(foreign), Is.True);
            AssertAt(voice, Vector3.right, "a stale placement leaves the new play alone");
            start.AssertFrom(voice, 24_000);

            voice.Stop();
            AssertVoiceRefused(player, current);
            Assert.That(player.TryPlay(cue, out SfxVoiceHandle next), Is.True);
            AssertVoiceRefused(player, current);
            player.StopAll();
            AssertVoiceRefused(player, next);
            Assert.That(player.TryPlay(cue, out SfxVoiceHandle beforeRebuild), Is.True);
            player.Library = made.Track(SfxLibrary.Create(new(cue) { VoiceCount = 1 }));
            Assert.That(player.TryPlay(cue, out SfxVoiceHandle rebuilt), Is.True);
            AssertVoiceRefused(player, beforeRebuild);
            Assert.That(player.IsPlaying(rebuilt), Is.True);
            Assert.That(player.Play(cue, urgent), Is.True);
            AssertVoiceRefused(player, rebuilt);
        }

        [Test]
        public void AFlatStartKeepsItsOwnSpatialRangeAndAnExplicitMoveReplacesAFollow()
        {
            using MadeObjects made = new();
            SfxCue near = Cue(made, OneShot(made).WithSpatialBlend(1f).WithFalloffStartUnits(1f).WithFalloffEndUnits(3f));
            SfxCue far = Cue(made, OneShot(made).WithSpatialBlend(0.75f).WithFalloffStartUnits(10f).WithFalloffEndUnits(20f));
            SfxCue flat = Cue(made, OneShot(made));
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(near, far, flat) { VoiceCount = 1 }));
            AudioSource voice = OnlyVoice(player);
            Transform target = Target(made, Vector3.up);
            Assert.That(player.Play(near, Vector3.forward), Is.True);
            Assert.That(voice.maxDistance, Is.EqualTo(3f));
            voice.Stop();
            Assert.That(player.TryPlay(far, out SfxVoiceHandle placed), Is.True);
            Assert.That(voice.spatialBlend, Is.Zero);
            Assert.That(player.TrySetPosition(placed, Vector3.right), Is.True);
            Assert.That(voice.spatialBlend, Is.EqualTo(0.75f));
            Assert.That(voice.minDistance, Is.EqualTo(10f));
            Assert.That(voice.maxDistance, Is.EqualTo(20f));
            Assert.That(player.TrySetPosition(placed, new Vector3(0f, float.NaN, 0f)), Is.False);
            Assert.That(player.TrySetPosition(placed, new Vector3(float.PositiveInfinity, 0f, 0f)), Is.False);
            AssertAt(voice, Vector3.right, "bad coordinates leave the last position in place");
            voice.Stop();
            Assert.That(player.TryPlay(near, SfxPlayOptions.Default.WithFollowTarget(target), out SfxVoiceHandle followed), Is.True);
            Assert.That(player.TrySetPosition(followed, Vector3.left), Is.True);
            target.position = Vector3.down;
            player.Tick(Tick);
            AssertAt(voice, Vector3.left, "a follow cannot move the voice back");
            Assert.That(voice.minDistance, Is.EqualTo(1f));
            Assert.That(voice.maxDistance, Is.EqualTo(3f));
            Assert.That(player.AnimatedVoiceCount, Is.Zero);
            voice.Stop();
            Assert.That(player.TryPlay(flat, out SfxVoiceHandle unplaced), Is.True);
            Assert.That(player.TrySetPosition(unplaced, Vector3.right), Is.False);
            Assert.That(voice.spatialBlend, Is.Zero);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void AVoiceWaitsForItsStartAndRespectsThePauseThatAppliesToIt(bool ignoresListener)
        {
            using MadeObjects made = new();
            SfxCue cue = Cue(made, OneShot(made).WithSpatialBlend(1f).WithIgnoresListenerPause(ignoresListener));
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(cue) { VoiceCount = 1 }));
            bool saved = AudioListener.pause;
            try
            {
                AudioListener.pause = false;
                SfxPlayOptions delayed = SfxPlayOptions.Default.WithDelaySeconds(LongWaitSeconds);
                SfxPlayOptions scheduled = SfxPlayOptions.Default.WithStartDspTime(AudioSettings.dspTime + LongWaitSeconds);
                foreach (SfxPlayOptions options in new[] { delayed, scheduled })
                {
                    Assert.That(player.TryPlay(cue, options, out SfxVoiceHandle waiting), Is.True);
                    AssertSilentPlayCanMove(player, waiting, OnlyVoice(player), CueVolume);
                    player.StopAll();
                }

                player.Paused = true;
                Assert.That(player.TryPlay(cue, out SfxVoiceHandle held), Is.True);
                AssertSilentPlayCanMove(player, held, OnlyVoice(player), CueVolume);
                player.Paused = false;
                Assert.That(player.IsPlaying(held), Is.True);
                AudioListener.pause = true;
                Assert.That(player.IsPlaying(held), Is.EqualTo(ignoresListener));
                Assert.That(player.TrySetPosition(held, Vector3.forward), Is.True);
                Assert.That(player.TrySetVolume(held, 0.75f), Is.True);
                AssertLevel(OnlyVoice(player), CueVolume * 0.75f, "a listener pause keeps volume changes");
                Assert.That(player.TrySeekFromStart(held, 2f), Is.EqualTo(ignoresListener));
                AudioListener.pause = false;
                Assert.That(player.TrySeekFromStart(held, 4f), Is.True);
                player.Paused = true;
                AudioSource voice = OnlyVoice(player);
                int sample = voice.timeSamples;
                AssertSilentPlayCanMove(player, held, voice, CueVolume);
                Assert.That(voice.timeSamples, Is.EqualTo(sample));
            }
            finally
            {
                AudioListener.pause = saved;
                player.Paused = false;
            }
        }

        [Test]
        public void ASeekUsesTheSelectedTrimAndPitchAndExpiryKeepsTheRateLimit()
        {
            using MadeObjects made = new();
            AudioClip chosen = made.Track(AudioClip.Create("selected", 80_000, 1, 8_000, stream: false));
            SfxVariant[] takes =
            {
                new(made.Track(AudioClip.Create("other", 80_000, 1, 8_000, stream: false))),
                new(new(chosen) { StartTimeSeconds = 0.25f, AttenuationDecibels = -6f }),
            };
            SfxCue cue = Cue(made, new SfxCueOptions(takes) { Key = "strike", MinimumIntervalSeconds = LongWaitSeconds });
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(cue) { VoiceCount = 1 }));
            SfxPlayOptions options = SfxPlayOptions.Default.WithVariantIndex(1).WithPitchScale(2f).WithVolumeScale(0.5f).WithFadeInSeconds(1f);
            Assert.That(player.TryPlay("strike", options, out SfxVoiceHandle handle), Is.True);
            AudioSource voice = OnlyVoice(player);
            player.Tick(0.5f);
            float volume = voice.volume;
            Assert.That(0f < volume, Is.True);
            player.Muted = true;
            Playhead moved = Playhead.Mark();
            Assert.That(player.TrySeekFromStart(handle, 1f), Is.True);
            Assert.That(player.TrySeekFromStart(handle, float.NaN), Is.False);
            Assert.That(player.TrySeekFromStart(handle, float.PositiveInfinity), Is.False);
            Assert.That(player.TrySeekFromStart(handle, -1f), Is.False);
            moved.AssertFrom(voice, 18_000);
            Assert.That(voice.pitch, Is.EqualTo(2f));
            Assert.That(voice.volume, Is.EqualTo(volume));
            Assert.That(voice.clip, Is.SameAs(chosen));
            Assert.That(voice.mute, Is.True);
            Playhead back = Playhead.Mark();
            Assert.That(player.TrySeekFromStart(handle, 0f), Is.True);
            back.AssertFrom(voice, 2_000);
            Assert.That(player.TrySeekFromStart(handle, 4.875f), Is.True);
            AssertVoiceRefused(player, handle);
            Assert.That(voice.isPlaying, Is.False);
            Assert.That(player.AnimatedVoiceCount, Is.Zero);
            Assert.That(player.TryPlay(cue, out SfxVoiceHandle denied), Is.False);
            Assert.That(denied, Is.EqualTo(SfxVoiceHandle.Invalid));
            Assert.That(player.DropCounts.throttled, Is.EqualTo(1));
            Assert.That(player.TryPlay("missing", out denied), Is.False);
            Assert.That(denied, Is.EqualTo(SfxVoiceHandle.Invalid));
            Assert.That(player.DropCounts.notPlayable, Is.EqualTo(1));
        }

        [Test]
        public void SeekingAndExpiringAPlayLeavesTheNextTakeAndPitchDrawsAlone()
        {
            using MadeObjects made = new();
            const int TakeCount = 3;
            SfxVariant[] variants = new SfxVariant[TakeCount];
            for (int index = 0; index < TakeCount; ++index)
            {
                variants[index] = new SfxVariant(made.Track(AudioClip.Create("take", 80_000, 1, 8_000, stream: false)));
            }
            SfxCue cue = Cue(made, new SfxCueOptions(variants) { MinimumIntervalSeconds = 0f, PitchJitter = 0.25f });
            SfxPlayer reference = SfxPlayer(made, SfxLibrary.Create(new(cue) { VoiceCount = 1, DrawSeed = 314 }));
            SfxPlayer seeking = SfxPlayer(made, SfxLibrary.Create(new(cue) { VoiceCount = 1, DrawSeed = 314 }));
            AudioSource control = OnlyVoice(reference);
            AudioSource voice = OnlyVoice(seeking);
            for (int draw = 0; draw < 8; ++draw)
            {
                Assert.That(reference.Play(cue), Is.True);
                Assert.That(seeking.TryPlay(cue, out SfxVoiceHandle handle), Is.True);
                Assert.That(seeking.TrySeekFromStart(handle, 1f), Is.True);
                Assert.That(seeking.TrySeekFromStart(handle, 0.5f), Is.True);
                Assert.That(voice.clip, Is.SameAs(control.clip));
                Assert.That(voice.pitch, Is.EqualTo(control.pitch));
                Assert.That(seeking.TrySeekFromStart(handle, 20f), Is.True);
                Assert.That(voice.isPlaying, Is.False);
                control.Stop();
            }
        }

        [Test]
        public void AContinuousSeekWrapsWhileAnExpiredDrivenPassWaitsForARestart()
        {
            using MadeObjects made = new();
            AudioClip clip = made.Track(AudioClip.Create("repeat", 80_000, 1, 8_000, stream: false));
            SfxCue cue = Cue(made, new SfxCueOptions(new[] { new SfxVariant(new(clip) { StartTimeSeconds = 0.25f }) }) { Loop = true, SpatialBlend = 1f });
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(cue) { VoiceCount = 1, LoopingVoiceLimit = 1 }));
            AudioSource voice = OnlyVoice(player);
            Assert.That(player.TryPlay(cue, out SfxVoiceHandle wrong), Is.False);
            Assert.That(wrong, Is.EqualTo(SfxVoiceHandle.Invalid));
            SfxPlayOptions options = SfxPlayOptions.Default.WithPitchScale(0.5f);
            Assert.That(player.TryPlayLooping(cue, options, out SfxVoiceHandle loop), Is.True);
            try
            {
                Playhead wrapped = Playhead.Mark();
                Assert.That(player.TrySeekFromStart(loop, 44f), Is.True);
                wrapped.AssertFrom(voice, 16_000);
                Assert.That(player.IsLoopHeld(loop), Is.True);
                Assert.That(player.Stop(loop), Is.True);
                Assert.That(player.TryPlayDrivenLoop(cue, options, out SfxVoiceHandle driven), Is.True);
                AssertVoiceRefused(player, loop);
                Assert.That(player.TrySetPosition(driven, Vector3.right), Is.True);
                Assert.That(player.TrySetVolume(driven, 0.5f), Is.True);
                Assert.That(player.TrySeekFromStart(driven, 19.5f), Is.True);
                AssertSilentPlayCanMove(player, driven, voice, 1f);
                Assert.That(player.IsLoopHeld(driven), Is.True);
                Assert.That(player.HeldVoiceCount, Is.EqualTo(1));
                Assert.That(player.TryPlayLooping(cue, out _), Is.False);
                Assert.That(player.DropCounts.loopLimit, Is.EqualTo(1));
                Assert.That(player.RestartLoop(driven), Is.True);
                Playhead restarted = Playhead.Mark();
                Assert.That(player.TrySeekFromStart(driven, 2f), Is.True);
                restarted.AssertFrom(voice, 10_000);
                AssertAt(voice, Vector3.up, "a restart keeps its placement");
                AssertLevel(voice, 0.5f, "a restart keeps its gain");
                Assert.That(player.Stop(driven), Is.True);
                AssertVoiceRefused(player, driven);
                Assert.That(player.HeldVoiceCount, Is.Zero);
            }
            finally
            {
                player.StopAll();
            }
        }

        [TestCase(false, false)]
        [TestCase(false, true)]
        [TestCase(true, false)]
        [TestCase(true, true)]
        public void ALostDrivenPassCannotRestartWithOrWithoutAStateRead(bool replace, bool inspect)
        {
            using MadeObjects made = new();
            AudioClip clip = made.Track(AudioClip.Create("pass", 80_000, 1, 8_000, stream: false));
            SfxCue cue = Cue(made, new SfxCueOptions(new[] { new SfxVariant(clip) }) { Loop = true });
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(cue) { VoiceCount = 1, LoopingVoiceLimit = 1 }));
            Assert.That(player.TryPlayDrivenLoop(cue, SfxPlayOptions.Default, out SfxVoiceHandle loop), Is.True);
            Assert.That(player.TrySeekFromStart(loop, 20f), Is.True);
            AudioSource voice = OnlyVoice(player);
            if (replace)
            {
                voice.clip = made.Track(AudioClip.Create("replacement", 80_000, 1, 8_000, stream: false));
            }
            else
            {
                voice.enabled = false;
            }

            if (inspect)
            {
                Assert.That(player.TryGetVoiceState(loop.voice, out SfxVoiceState state, out int lease), Is.True);
                Assert.That(state.isHeld, Is.False);
                Assert.That(lease, Is.Zero);
            }
            Assert.That(player.RestartLoop(loop), Is.False);
            Assert.That(player.IsLoopHeld(loop), Is.False);
            Assert.That(player.HeldVoiceCount, Is.Zero);
            Assert.That(voice.isPlaying, Is.False);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void AHandleCannotReachAMissingOrReplacedClip(bool replace)
        {
            using MadeObjects made = new();
            SfxCue cue = Cue(made, OneShot(made).WithSpatialBlend(1f));
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(cue) { VoiceCount = 1 }));
            Assert.That(player.TryPlay(cue, out SfxVoiceHandle current), Is.True);
            AudioSource voice = OnlyVoice(player);
            if (replace)
            {
                voice.Stop();
                voice.clip = made.Track(AudioClip.Create("replacement", 80_000, 1, 8_000, stream: false));
                voice.Play();
            }
            else
            {
                made.DestroyNow(voice.clip);
            }
            AssertVoiceRefused(player, current);
            AssertAt(voice, Vector3.zero, "no handle may move a different clip");
            GameObject child = made.Track(voice.gameObject);
            made.DestroyNow(child);
            AssertVoiceRefused(player, current);
        }

        [Test]
        public void TimingOptionsDefaultToAnImmediateFullLevelPlayThatStaysInPlace()
        {
            SfxPlayOptions unset = new();
            Assert.That(unset.FollowTarget == null, Is.True);
            Assert.That(unset.DelaySeconds, Is.Zero);
            Assert.That(unset.StartDspTime, Is.Zero);
            Assert.That(unset.FadeInSeconds, Is.Zero);
            Assert.That(unset.FadeInEase, Is.EqualTo(MusicEase.Linear));
            Assert.That(unset.WithFadeInEase(MusicEase.Linear).Equals(unset), Is.True, "an explicit Linear ease is the default");
        }

        [Test]
        public void AFollowedVoiceTracksItsTargetEachTickAndStaysWhereTheTargetWasDestroyed()
        {
            using MadeObjects made = new();
            SfxCue placed = Cue(made, OneShot(made).WithSpatialBlend(1f));
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(placed) { VoiceCount = 1 }));
            AudioSource voice = OnlyVoice(player);
            Transform target = Target(made, new Vector3(1f, 2f, 3f));

            Assert.That(player.Play(placed, new SfxPlayOptions { FollowTarget = target, Position = new Vector3(9f, 9f, 9f) }), Is.True);
            AssertAt(voice, new Vector3(1f, 2f, 3f), "a follow target places the voice in place of the position");
            Assert.That(voice.spatialBlend, Is.EqualTo(1f));
            Assert.That(player.AnimatedVoiceCount, Is.EqualTo(1));

            target.position = new Vector3(4f, 5f, 6f);
            player.Tick(Tick);
            AssertAt(voice, new Vector3(4f, 5f, 6f), "each tick moves the voice to the target");

            made.DestroyNow(target.gameObject);
            player.Tick(Tick);
            AssertAt(voice, new Vector3(4f, 5f, 6f), "the voice stays where the destroyed target was");
            Assert.That(voice.isPlaying, Is.True, "losing the target does not stop the sound");
            Assert.That(player.AnimatedVoiceCount, Is.Zero, "a voice with nothing to follow or fade stops ticking");
        }

        [Test]
        public void AFollowedCentredCueStaysAheadOfTheListenerAtTheTargetsDistance()
        {
            using MadeObjects made = new();
            SfxCue centred = Cue(made, OneShot(made).WithSpatialBlend(1f).WithHeardCentred());
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(centred) { VoiceCount = 1 }));
            player.Listener = made.Track(new GameObject("ears")).AddComponent<AudioListener>();
            AudioSource voice = OnlyVoice(player);
            Transform target = Target(made, new Vector3(3f, 0f, 4f));

            Assert.That(player.Play(centred, SfxPlayOptions.Default.WithFollowTarget(target)), Is.True);
            AssertAt(voice, new Vector3(0f, 0f, 5f), "a centred cue starts ahead of the listener");
            target.position = new Vector3(0f, 6f, 8f);
            player.Tick(Tick);
            AssertAt(voice, new Vector3(0f, 0f, 10f), "a centred cue keeps the target's distance, straight ahead");
        }

        [Test]
        public void AFlatCueOrADestroyedTargetPlaysWithoutFollowing()
        {
            using MadeObjects made = new();
            SfxCue flat = Cue(made, OneShot(made));
            SfxCue placed = Cue(made, OneShot(made).WithSpatialBlend(1f));
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(flat, placed) { VoiceCount = 1 }));
            AudioSource voice = OnlyVoice(player);
            Transform target = Target(made, new Vector3(1f, 2f, 3f));
            Vector3 where = new(-4f, 0f, 2f);

            Assert.That(player.Play(flat, new SfxPlayOptions { FollowTarget = target }), Is.True);
            Assert.That(voice.spatialBlend, Is.Zero, "a cue with no spatial blend ignores the target");
            Assert.That(voice.transform.localPosition == Vector3.zero, Is.True);
            Assert.That(player.AnimatedVoiceCount, Is.Zero);
            voice.Stop();

            made.DestroyNow(target.gameObject);
            Assert.That(player.Play(placed, new SfxPlayOptions { FollowTarget = target, Position = where }), Is.True);
            AssertAt(voice, where, "a destroyed target leaves the position in charge");
            Assert.That(player.AnimatedVoiceCount, Is.Zero);
        }

        [Test]
        public void AFlatCueRefusesBothPlacementChanges()
        {
            using MadeObjects made = new();
            SfxCue hum = Cue(made, OneShot(made).WithLoop());
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(hum) { VoiceCount = 1, LoopingVoiceLimit = 1 }));
            Assert.That(player.TryPlayLooping(hum, out SfxVoiceHandle loop), Is.True);
            try
            {
                Assert.That(player.TryClearLoopPosition(loop), Is.False);
                Assert.That(player.TrySetPosition(loop, Vector3.up), Is.False);
                Assert.That(player.IsLoopHeld(loop), Is.True);
            }
            finally
            {
                _ = player.Stop(loop);
            }
        }

        [Test]
        public void ClearingAPlacementKeepsTheHoldFadeAndPlayhead()
        {
            using MadeObjects made = new();
            SfxCue hum = Cue(made, OneShot(made).WithSpatialBlend(0.75f).WithLoop());
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(hum) { VoiceCount = 1, LoopingVoiceLimit = 1 }));
            AudioSource voice = OnlyVoice(player);
            Transform target = Target(made, Vector3.right);
            SfxPlayOptions options = new() { FollowTarget = target, FadeInSeconds = 1f };
            Assert.That(player.TryPlayLooping(hum, options, out SfxVoiceHandle loop), Is.True);
            try
            {
                Assert.That(player.TrySetVolume(loop, 0.5f), Is.True);
                player.Tick(0.25f);
                player.Paused = true;
                voice.timeSamples = 8_000;
                Assert.That(player.TryClearLoopPosition(loop), Is.True);
                Assert.That(voice.spatialBlend, Is.Zero);
                Assert.That(voice.timeSamples, Is.EqualTo(8_000));
                Assert.That(player.IsLoopHeld(loop), Is.True);
                Assert.That(player.AnimatedVoiceCount, Is.EqualTo(1));
                player.Paused = false;
                target.position = Vector3.up;
                player.Tick(1f);
                Assert.That(voice.transform.localPosition == Vector3.zero, Is.True);
                AssertLevel(voice, CueVolume * 0.5f, "clearing the position preserves the fade and the loop gain");
                Assert.That(player.AnimatedVoiceCount, Is.Zero);
                Assert.That(player.TrySetPosition(loop, Vector3.left), Is.True);
                Assert.That(voice.spatialBlend, Is.EqualTo(0.75f));
                AssertAt(voice, Vector3.left, "placing it again restores the authored blend");
            }
            finally
            {
                _ = player.Stop(loop);
            }
        }

        [Test]
        public void OnlyTheCurrentLeaseCanClearADrivenLoopBetweenPasses()
        {
            using MadeObjects made = new();
            SfxCue hum = Cue(made, OneShot(made).WithSpatialBlend(1f).WithLoop());
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(hum) { VoiceCount = 1, LoopingVoiceLimit = 1 }));
            AudioSource voice = OnlyVoice(player);
            Transform target = Target(made, Vector3.forward);
            SfxPlayOptions options = new() { FollowTarget = target };
            Assert.That(player.TryPlayLooping(hum, options, out SfxVoiceHandle stale), Is.True);
            Assert.That(player.Stop(stale), Is.True);
            Assert.That(player.TryPlayDrivenLoop(hum, options, out SfxVoiceHandle live), Is.True);
            try
            {
                voice.Stop();
                Assert.That(player.TryClearLoopPosition(stale), Is.False);
                Assert.That(voice.spatialBlend, Is.EqualTo(1f));
                Assert.That(player.TryClearLoopPosition(live), Is.True);
                Assert.That(player.AnimatedVoiceCount, Is.Zero);
                Assert.That(player.RestartLoop(live), Is.True);
                Assert.That(voice.spatialBlend, Is.Zero);
                Assert.That(player.TrySetPosition(live, Vector3.up), Is.True);
                AssertAt(voice, Vector3.up, "the same hold can move after a restart");
            }
            finally
            {
                _ = player.Stop(live);
            }
        }

        [Test]
        public void ALoopPlacementReplacesItsFollowTargetAndALoopGainKeepsWorking()
        {
            using MadeObjects made = new();
            SfxCue hum = Cue(made, OneShot(made).WithSpatialBlend(1f).WithLoop());
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(hum) { VoiceCount = 1, LoopingVoiceLimit = 1 }));
            AudioSource voice = OnlyVoice(player);
            Transform target = Target(made, new Vector3(1f, 0f, 0f));
            Vector3 placedAt = new(7f, 8f, 9f);

            Assert.That(player.TryPlayLooping(hum, new SfxPlayOptions { FollowTarget = target }, out SfxVoiceHandle handle), Is.True);
            try
            {
                Assert.That(player.TrySetVolume(handle, 0.5f), Is.True);
                AssertLevel(voice, CueVolume * 0.5f, "a loop gain scales a following loop");
                target.position = new Vector3(2f, 0f, 0f);
                player.Tick(Tick);
                AssertAt(voice, new Vector3(2f, 0f, 0f), "a gain change keeps the follow");

                Assert.That(player.TrySetPosition(handle, placedAt), Is.True);
                AssertAt(voice, placedAt, "a loop placement moves the voice");
                Assert.That(player.AnimatedVoiceCount, Is.Zero, "a placement ends the follow");
                target.position = new Vector3(3f, 0f, 0f);
                player.Tick(Tick);
                AssertAt(voice, placedAt, "the placement holds after the target moves");
            }
            finally
            {
                _ = player.Stop(handle);
            }
        }

        [TestCase(MusicEase.Linear, 0.5f)]
        [TestCase(MusicEase.InQuad, 0.25f)]
        [TestCase(MusicEase.OutQuad, 0.75f)]
        public void AFadeInRampsTheLevelFromSilenceAlongItsEase(MusicEase ease, float halfway)
        {
            using MadeObjects made = new();
            SfxCue cue = Cue(made, OneShot(made));
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(cue) { VoiceCount = 1 }));
            AudioSource voice = OnlyVoice(player);

            Assert.That(player.Play(cue, SfxPlayOptions.Default.WithFadeInSeconds(1f).WithFadeInEase(ease)), Is.True);
            AssertLevel(voice, 0f, "a fade starts from silence");
            Assert.That(player.AnimatedVoiceCount, Is.EqualTo(1));
            player.Tick(0.5f);
            AssertLevel(voice, CueVolume * halfway, "halfway through the fade");
            player.Tick(1f);
            AssertLevel(voice, CueVolume, "a finished fade reaches the play's level");
            Assert.That(player.AnimatedVoiceCount, Is.Zero);
        }

        [Test]
        public void AnUnsetEaseFadesLinearlyAndThePlayerVolumeScalesTheRisingLevel()
        {
            using MadeObjects made = new();
            SfxCue cue = Cue(made, OneShot(made));
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(cue) { VoiceCount = 1 }));
            AudioSource voice = OnlyVoice(player);

            Assert.That(player.Play(cue, new SfxPlayOptions { FadeInSeconds = 1f }), Is.True);
            player.Tick(0.25f);
            AssertLevel(voice, CueVolume * 0.25f, "an unset ease is linear");
            player.Volume = 0.5f;
            AssertLevel(voice, CueVolume * 0.25f * 0.5f, "the player volume scales the rising level");
            player.Tick(0.25f);
            AssertLevel(voice, CueVolume * 0.5f * 0.5f, "the fade carries on under the new volume");
        }

        [Test]
        public void ALoopGainScalesAFadingLoopAndTheFadeEndsAtTheScaledLevel()
        {
            using MadeObjects made = new();
            SfxCue hum = Cue(made, OneShot(made).WithLoop());
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(hum) { VoiceCount = 1, LoopingVoiceLimit = 1 }));
            AudioSource voice = OnlyVoice(player);

            Assert.That(player.TryPlayLooping(hum, new SfxPlayOptions { FadeInSeconds = 1f }, out SfxVoiceHandle handle), Is.True);
            try
            {
                AssertLevel(voice, 0f, "a fading loop starts from silence");
                player.Tick(0.5f);
                AssertLevel(voice, CueVolume * 0.5f, "halfway through the fade");
                Assert.That(player.TrySetVolume(handle, 0.5f), Is.True);
                AssertLevel(voice, CueVolume * 0.5f * 0.5f, "a loop gain scales the rising level at once");
                player.Tick(0.25f);
                AssertLevel(voice, CueVolume * 0.75f * 0.5f, "the fade carries on at the new gain");
                player.Tick(1f);
                AssertLevel(voice, CueVolume * 0.5f, "the fade ends at the scaled level");
                Assert.That(player.AnimatedVoiceCount, Is.Zero);
                Assert.That(player.TrySetVolume(handle, 1f), Is.True);
                AssertLevel(voice, CueVolume, "a gain of one returns to the play's level");
            }
            finally
            {
                _ = player.Stop(handle);
            }

            Assert.That(player.AnimatedVoiceCount, Is.Zero);
        }

        [Test]
        public void APausedPlayerHoldsAFadeWhereItIs()
        {
            using MadeObjects made = new();
            SfxCue cue = Cue(made, OneShot(made));
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(cue) { VoiceCount = 1 }));
            AudioSource voice = OnlyVoice(player);

            Assert.That(player.Play(cue, new SfxPlayOptions { FadeInSeconds = 1f }), Is.True);
            player.Tick(0.25f);
            player.Paused = true;
            player.Tick(1f);
            AssertLevel(voice, CueVolume * 0.25f, "a pause holds the fade");
            Assert.That(player.AnimatedVoiceCount, Is.EqualTo(1), "a paused fade still waits to finish");
            player.Paused = false;
            player.Tick(0.25f);
            AssertLevel(voice, CueVolume * 0.5f, "the fade resumes where it stopped");
        }

        [TestCase(0f)]
        [TestCase(-1f)]
        [TestCase(float.NaN)]
        [TestCase(float.PositiveInfinity)]
        public void AFadeThatIsNotAPositiveFiniteTimeStartsAtFullLevel(float seconds)
        {
            using MadeObjects made = new();
            SfxCue cue = Cue(made, OneShot(made));
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(cue) { VoiceCount = 1 }));

            Assert.That(player.Play(cue, new SfxPlayOptions { FadeInSeconds = seconds }), Is.True);
            AssertLevel(OnlyVoice(player), CueVolume, "no fade plays at the play's level");
            Assert.That(player.AnimatedVoiceCount, Is.Zero);
        }

        [TestCase(LongWaitSeconds, false)]
        [TestCase(0f, true)]
        [TestCase(LongWaitSeconds, true)]
        public void ADelayedOrScheduledPlayKeepsItsVoiceAndHoldsItsFadeUntilItStarts(float delaySeconds, bool scheduled)
        {
            using MadeObjects made = new();
            SfxCue cue = Cue(made, OneShot(made));
            SfxCue quiet = Cue(made, OneShot(made).WithPriority(SfxPriority.Low));
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(cue, quiet) { VoiceCount = 1 }));
            AudioSource voice = OnlyVoice(player);
            double startDspTime = scheduled ? AudioSettings.dspTime + LongWaitSeconds : 0d;

            Assert.That(
                player.Play(
                    cue,
                    new SfxPlayOptions
                    {
                        DelaySeconds = delaySeconds,
                        StartDspTime = startDspTime,
                        FadeInSeconds = 0.1f,
                    }
                ),
                Is.True
            );
            Assert.That(voice.isPlaying, Is.True, "Unity reports a waiting voice as playing");
            Assert.That(player.Play(quiet), Is.False, "a waiting voice is busy, so a lower priority cue cannot take it");
            player.Tick(1f);
            AssertLevel(voice, 0f, "the fade waits for the sound to start");
            Assert.That(player.AnimatedVoiceCount, Is.EqualTo(1));

            voice.Stop();
            player.Tick(Tick);
            Assert.That(player.AnimatedVoiceCount, Is.Zero, "a stopped one-shot stops ticking");
        }

        [TestCase(-1f, 0d)]
        [TestCase(0f, -5d)]
        public void ANegativeDelayOrStartTimeStartsThePlayAtOnce(float delaySeconds, double startDspTime)
        {
            using MadeObjects made = new();
            SfxCue cue = Cue(made, OneShot(made));
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(cue) { VoiceCount = 1 }));
            AudioSource voice = OnlyVoice(player);

            Assert.That(
                player.Play(
                    cue,
                    new SfxPlayOptions
                    {
                        DelaySeconds = delaySeconds,
                        StartDspTime = startDspTime,
                        FadeInSeconds = 1f,
                    }
                ),
                Is.True
            );
            player.Tick(0.5f);
            AssertLevel(voice, CueVolume * 0.5f, "a play that starts at once fades at once");
        }

        [Test]
        public void ANegativeStartTimeCountsAsZeroSoItsDelayStillWaits()
        {
            using MadeObjects made = new();
            SfxCue cue = Cue(made, OneShot(made));
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(cue) { VoiceCount = 1 }));
            AudioSource voice = OnlyVoice(player);

            Assert.That(
                player.Play(
                    cue,
                    new SfxPlayOptions
                    {
                        StartDspTime = -1d,
                        DelaySeconds = LongWaitSeconds,
                        FadeInSeconds = 1f,
                    }
                ),
                Is.True
            );
            player.Tick(0.5f);
            AssertLevel(voice, 0f, "the delay counts from now, as it does with no start time");
            Assert.That(voice.isPlaying, Is.True, "the voice waits for its delay");
        }

        [Test]
        public void AFadeStartedThisFrameRisesFromTheNextFrame()
        {
            using MadeObjects made = new();
            SfxCue cue = Cue(made, OneShot(made));
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(cue) { VoiceCount = 1 }));
            AudioSource voice = OnlyVoice(player);
            int frame = Time.frameCount;
            double now = AudioSettings.dspTime;

            Assert.That(player.Play(cue, new SfxPlayOptions { FadeInSeconds = 0.1f }), Is.True);
            player.Tick(1f, frame, now);
            AssertLevel(voice, 0f, "the play's own frame passed before it, so even a long frame leaves it silent");
            Assert.That(player.AnimatedVoiceCount, Is.EqualTo(1));
            player.Tick(0.05f, unchecked(frame + 1), now);
            AssertLevel(voice, CueVolume * 0.5f, "the next frame moves the fade on");
        }

        [Test]
        public void AScheduledFadeCountsOnlyTheTimeAfterItsSoundStarts()
        {
            using MadeObjects made = new();
            SfxCue cue = Cue(made, OneShot(made));
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(cue) { VoiceCount = 1 }));
            AudioSource voice = OnlyVoice(player);
            int frame = Time.frameCount;
            double start = AudioSettings.dspTime + LongWaitSeconds;

            Assert.That(
                player.Play(
                    cue,
                    new SfxPlayOptions
                    {
                        StartDspTime = start,
                        DelaySeconds = 0.5f,
                        FadeInSeconds = 1f,
                    }
                ),
                Is.True
            );
            player.Tick(0.25f, unchecked(frame + 1), start + 0.25d);
            AssertLevel(voice, 0f, "the delay counts from the start time");
            player.Tick(0.25f, unchecked(frame + 2), start + 0.6d);
            AssertLevel(voice, CueVolume * 0.1f, "only the part of the update after the sound started counts");
            player.Tick(0.25f, unchecked(frame + 3), start + 0.85d);
            AssertLevel(voice, CueVolume * 0.35f, "once the sound plays, each update moves the fade a whole step");
        }

        [Test]
        public void AScheduleAlreadyPastFadesFromThePlayNotFromItsStartTime()
        {
            using MadeObjects made = new();
            SfxCue cue = Cue(made, OneShot(made));
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(cue) { VoiceCount = 1 }));
            AudioSource voice = OnlyVoice(player);
            int frame = Time.frameCount;
            double before = AudioSettings.dspTime;

            Assert.That(player.Play(cue, new SfxPlayOptions { StartDspTime = double.Epsilon, FadeInSeconds = 1f }), Is.True);
            double after = AudioSettings.dspTime;
            player.Tick(0.5f, unchecked(frame + 1), after + 0.25d);
            float latest = CueVolume * (0.25f + (float)(after - before));
            Assert.That(voice.volume, Is.InRange(CueVolume * 0.25f - Tolerance, latest + Tolerance), "a past start sounds at the play, so only the time since counts");
        }

        [Test]
        public void ATakenOrReusedVoiceCountsOnlyItsNewPlay()
        {
            using MadeObjects made = new();
            SfxCue low = Cue(made, OneShot(made).WithSpatialBlend(1f).WithPriority(SfxPriority.Low));
            SfxCue high = Cue(made, OneShot(made).WithSpatialBlend(1f).WithPriority(SfxPriority.High));
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(low, high) { VoiceCount = 1 }));
            AudioSource voice = OnlyVoice(player);
            Transform target = Target(made, new Vector3(1f, 0f, 0f));
            SfxPlayOptions animated = new() { FollowTarget = target, FadeInSeconds = 1f };

            Assert.That(player.Play(low, animated), Is.True);
            Assert.That(player.AnimatedVoiceCount, Is.EqualTo(1));
            Assert.That(player.Play(high), Is.True, "a higher priority takes the fading, following voice");
            Assert.That(player.AnimatedVoiceCount, Is.Zero, "the taken play's fade and follow end with it");
            AssertLevel(voice, CueVolume, "the new play starts at its full level");
            Vector3 kept = voice.transform.position;
            target.position = new Vector3(5f, 0f, 0f);
            player.Tick(Tick);
            AssertAt(voice, kept, "the new play does not follow the old target");

            voice.Stop();
            Assert.That(player.Play(low, animated), Is.True);
            voice.Stop();
            Assert.That(player.Play(low, animated), Is.True, "a finished voice is reused before any update sees it stop");
            Assert.That(player.AnimatedVoiceCount, Is.EqualTo(1), "a reused voice counts once");
            player.Tick(Tick);
            AssertAt(voice, new Vector3(5f, 0f, 0f), "the reused voice follows its new play's target");
            player.StopAll();
            Assert.That(player.AnimatedVoiceCount, Is.Zero);
        }

        [TestCase(float.NaN, 0d)]
        [TestCase(float.PositiveInfinity, 0d)]
        [TestCase(float.NegativeInfinity, 0d)]
        [TestCase(0f, double.NaN)]
        [TestCase(0f, double.PositiveInfinity)]
        [TestCase(0f, double.NegativeInfinity)]
        public void ADelayOrStartTimeThatIsNotFiniteDropsThePlay(float delaySeconds, double startDspTime)
        {
            using MadeObjects made = new();
            SfxCue cue = Cue(made, OneShot(made));
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(cue) { VoiceCount = 1 }));
            List<SfxDropReason> drops = new();
            player.CueDropped += (_, reason) => drops.Add(reason);

            Assert.That(player.Play(cue, new SfxPlayOptions { DelaySeconds = delaySeconds, StartDspTime = startDspTime }), Is.False);
            Assert.That(drops, Is.EqualTo(new[] { SfxDropReason.NotPlayable }));
            Assert.That(OnlyVoice(player).isPlaying, Is.False, "a dropped play leaves its voice alone");
        }

        [Test]
        public void ARestartStartsADelayedDrivenLoopAtOnceAndItsFadeCarriesOn()
        {
            using MadeObjects made = new();
            SfxCue strike = Cue(made, OneShot(made).WithLoop());
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(strike) { VoiceCount = 1, LoopingVoiceLimit = 1 }));
            AudioSource voice = OnlyVoice(player);

            Assert.That(player.TryPlayDrivenLoop(strike, new SfxPlayOptions { DelaySeconds = LongWaitSeconds, FadeInSeconds = 1f }, out SfxVoiceHandle handle), Is.True);
            try
            {
                player.Tick(0.5f);
                AssertLevel(voice, 0f, "the first pass is still waiting");
                Assert.That(player.RestartLoop(handle), Is.True);
                player.Tick(0.5f);
                AssertLevel(voice, CueVolume * 0.5f, "a restart starts the pass now, so the fade runs");
                Assert.That(player.RestartLoop(handle), Is.True);
                AssertLevel(voice, CueVolume * 0.5f, "a restart keeps the level where the fade is");
                player.Tick(1f);
                AssertLevel(voice, CueVolume, "the fade finishes across passes");
            }
            finally
            {
                _ = player.Stop(handle);
            }
        }

        [Test]
        public void AnUpdateWithNothingToFollowOrFadeTouchesNoVoice()
        {
            using MadeObjects made = new();
            SfxCue placed = Cue(made, OneShot(made).WithSpatialBlend(1f));
            SfxCue hum = Cue(made, OneShot(made).WithSpatialBlend(1f).WithLoop());
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(placed, hum) { VoiceCount = 2, LoopingVoiceLimit = 1 }));
            Vector3 where = new(1f, 2f, 3f);
            SfxPlayOptions[] still =
            {
                SfxPlayOptions.Default,
                SfxPlayOptions.Default.WithPosition(where),
                SfxPlayOptions.Default.WithDelaySeconds(LongWaitSeconds),
                SfxPlayOptions.Default.WithStartDspTime(AudioSettings.dspTime + LongWaitSeconds),
                SfxPlayOptions.Default.WithFadeInSeconds(0f),
            };
            foreach (SfxPlayOptions options in still)
            {
                Assert.That(player.Play(placed, options), Is.True);
                Assert.That(player.AnimatedVoiceCount, Is.Zero, "a play that neither follows nor fades does not tick");
                player.StopAll();
            }

            Assert.That(player.TryPlayLooping(hum, where, out SfxVoiceHandle loop), Is.True);
            try
            {
                Assert.That(player.AnimatedVoiceCount, Is.Zero);
                AudioSource voice = player.GetComponentsInChildren<AudioSource>()[loop.voice];
                Vector3 moved = new(40f, 0f, 0f);
                voice.transform.position = moved;
                voice.volume = 0.125f;
                player.Tick(Tick);
                AssertAt(voice, moved, "an idle tick leaves a voice where it is");
                AssertLevel(voice, 0.125f, "an idle tick leaves a voice's level alone");
            }
            finally
            {
                _ = player.Stop(loop);
            }

            Transform target = Target(made, where);
            Assert.That(player.Play(placed, new SfxPlayOptions { FollowTarget = target, FadeInSeconds = 1f }), Is.True);
            Assert.That(player.AnimatedVoiceCount, Is.EqualTo(1));
            player.StopAll();
            Assert.That(player.AnimatedVoiceCount, Is.Zero, "stopping every voice ends every tick");
            Assert.That(player.Play(placed, new SfxPlayOptions { FollowTarget = target }), Is.True);
            player.Library = made.Track(SfxLibrary.Create(new(placed) { VoiceCount = 1 }));
            Assert.That(player.AnimatedVoiceCount, Is.Zero, "a new pool starts with nothing to tick");
        }
    }
}
