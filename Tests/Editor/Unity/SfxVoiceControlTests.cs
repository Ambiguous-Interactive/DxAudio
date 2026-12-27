namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System;
    using System.Collections.Generic;
    using NUnit.Framework;
    using UnityEngine;

    /// <summary>Stops one play, every play of a cue or everything, at once or with a fade.</summary>
    public sealed class SfxVoiceControlTests
    {
        private const float Tolerance = 0.000001f;
        private const float CueVolume = 0.8f;
        private const float Tick = 0.25f;

        // Longer than any test runs, so only a test ends a sound.
        private const int ClipSamples = 480_000;
        private const int ClipRate = 8_000;

        private static SfxPlayer Player(MadeObjects made, SfxLibrary library)
        {
            made.Track(library);
            SfxPlayer player = made.Track(new GameObject("sfx")).AddComponent<SfxPlayer>();
            player.Library = library;
            return player;
        }

        private static SfxCue Cue(MadeObjects made, string key, bool loop = false, SfxPriority priority = SfxPriority.Medium)
        {
            AudioClip clip = made.Track(AudioClip.Create(key, ClipSamples, 1, ClipRate, stream: false));
            return made.Track(
                SfxCue.Create(
                    new SfxCueOptions(new[] { new SfxVariant(clip) })
                    {
                        Key = key,
                        Loop = loop,
                        Priority = priority,
                        MinimumIntervalSeconds = 0f,
                        SpatialBlend = 1f,
                    }.WithVolume(CueVolume)
                )
            );
        }

        private static AudioSource Voice(SfxPlayer player, in SfxVoiceHandle play)
        {
            return player.GetComponentsInChildren<AudioSource>()[play.voice];
        }

        private static SfxVoiceState State(SfxPlayer player, in SfxVoiceHandle play)
        {
            Assert.That(player.TryGetVoiceState(play.voice, out SfxVoiceState state, out _), Is.True);
            return state;
        }

        private static void AssertLevel(AudioSource voice, float share, string because)
        {
            Assert.That(voice.volume, Is.EqualTo(CueVolume * share).Within(Tolerance), because);
        }

        [Test]
        public void AFadeReachesSilenceOneUpdateBeforeItsSourceStops()
        {
            using MadeObjects made = new();
            SfxCue cue = Cue(made, "tap");
            SfxPlayer player = Player(made, SfxLibrary.Create(new(cue) { VoiceCount = 1 }));
            Assert.That(player.TryPlay(cue, out SfxVoiceHandle play), Is.True);
            AudioSource voice = Voice(player, play);
            Assert.That(player.Stop(play, 4f * Tick, MusicEase.Linear), Is.True);
            player.Tick(Tick, Time.frameCount, AudioSettings.dspTime);
            AssertLevel(voice, 1f, "a fade starts where the sound is, with the next frame");
            foreach (float share in new[] { 0.75f, 0.5f, 0.25f, 0f })
            {
                player.Tick(Tick);
                AssertLevel(voice, share, "a linear fade falls by the same step in each update");
                Assert.That(player.IsPlaying(play), Is.True);
            }

            Assert.That(player.TrySetPosition(play, Vector3.up), Is.True, "a move in the silent update does not cancel the stop");
            player.Tick(Tick);
            Assert.That(voice.isPlaying, Is.False);
            Assert.That(player.IsPlaying(play), Is.False);
            Assert.That(player.Stop(play, Tick), Is.False);
            Assert.That(player.AnimatedVoiceCount, Is.Zero);

            Assert.That(player.TryPlay(cue, out SfxVoiceHandle next), Is.True);
            AssertLevel(voice, 1f, "the next play starts at its own level");
            Assert.That(player.Stop(play), Is.False, "a stale handle stops nothing");
            Assert.That(player.Stop(SfxVoiceHandle.Invalid), Is.False);
            Assert.That(player.Stop(next), Is.True);
            Assert.That(voice.isPlaying, Is.False, "no fade stops the source at once");
        }

        [Test]
        public void AFadeOutGoesOnFromTheLevelOfAFadeInAndOnlyGetsShorter()
        {
            using MadeObjects made = new();
            SfxCue cue = Cue(made, "tap");
            SfxPlayer player = Player(made, SfxLibrary.Create(new(cue) { VoiceCount = 1 }));
            Assert.That(player.TryPlay(cue, SfxPlayOptions.Default.WithFadeInSeconds(4f * Tick), out SfxVoiceHandle play), Is.True);
            AudioSource voice = Voice(player, play);
            player.Tick(2f * Tick);
            AssertLevel(voice, 0.5f, "half of the fade-in");
            Assert.That(player.Stop(play, 4f * Tick, MusicEase.Linear), Is.True);
            player.Tick(Tick);
            AssertLevel(voice, 0.375f, "the fade-out starts at the level it finds");
            Assert.That(player.Stop(play, 100f, MusicEase.Linear), Is.True);
            player.Tick(Tick);
            AssertLevel(voice, 0.25f, "a longer fade changes nothing");
            Assert.That(player.Stop(play, Tick, MusicEase.Linear), Is.True);
            player.Tick(Tick);
            AssertLevel(voice, 0f, "a shorter one ends the sound sooner");
            player.Tick(Tick);
            Assert.That(voice.isPlaying, Is.False);

            Assert.That(player.TryPlay(cue, new SfxPlayOptions { StartDspTime = 0.001d }, out play), Is.True);
            Assert.That(player.Stop(play, 4f * Tick, MusicEase.Linear), Is.True);
            player.Tick(3f * Tick);
            AssertLevel(voice, 0.25f, "a sound that a DSP time started fades like any other");
            Assert.That(player.Stop(play, 2f * Tick, MusicEase.Linear), Is.True);
            player.Tick(Tick);
            AssertLevel(voice, 0f, "only the rest of the fade counts, not its whole length");
            player.Tick(Tick);

            Assert.That(player.TryPlay(cue, out play), Is.True);
            for (int update = 0; update < 5; ++update)
            {
                Assert.That(player.Stop(play, 4f * Tick), Is.True, "a game can ask again in each frame");
                player.Tick(Tick);
            }

            Assert.That(voice.isPlaying, Is.False);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ALoopReleasesItsHoldAtOnceAndFadesOutWithItsFollow(bool driven)
        {
            using MadeObjects made = new();
            SfxCue hum = Cue(made, "hum", loop: true);
            SfxPlayer player = Player(made, SfxLibrary.Create(new(hum) { VoiceCount = 2, LoopingVoiceLimit = 1 }));
            Transform target = made.Track(new GameObject("target")).transform;
            SfxPlayOptions follow = SfxPlayOptions.Default.WithFollowTarget(target);
            SfxLoopHandle loop;
            Assert.That(driven ? player.TryPlayDrivenLoop(hum, follow, out loop) : player.TryPlayLooping(hum, follow, out loop), Is.True);
            SfxVoiceHandle play = loop.ToVoiceHandle();
            AudioSource voice = Voice(player, play);
            Assert.That(player.StopLoop(loop, 2f * Tick, MusicEase.Linear), Is.True);
            Assert.That(player.HeldVoiceCount, Is.Zero);
            Assert.That(player.IsLoopHeld(loop), Is.False);
            Assert.That(player.TrySetLoopGain(loop, 1f), Is.False);
            Assert.That(player.RestartLoop(loop), Is.False);
            Assert.That(player.IsPlaying(play), Is.True, "the voice handle still names the sound");
            SfxVoiceState state = State(player, play);
            Assert.That(state.isHeld, Is.False);
            Assert.That(state.isFadingOut, Is.True);

            Assert.That(player.TryPlayLooping(hum, out SfxLoopHandle next), Is.True, "the limit is free for another loop");
            Assert.That(next.voice, Is.Not.EqualTo(loop.voice));
            target.position = Vector3.right;
            player.Tick(Tick);
            AssertLevel(voice, 0.5f, "half of the fade");
            Assert.That((voice.transform.position - Vector3.right).sqrMagnitude, Is.LessThan(Tolerance));
            player.Tick(Tick);
            player.Tick(Tick);
            Assert.That(voice.isPlaying, Is.False);
            Assert.That(State(player, play).isFadingOut, Is.False);
            Assert.That(player.StopLoop(loop), Is.False);
            Assert.That(player.StopLoop(next, 100f), Is.True);
            Assert.That(player.StopLoop(next), Is.True, "a loop handle can still end its own fade");
            Assert.That(Voice(player, next.ToVoiceHandle()).isPlaying, Is.False);
            Assert.That(player.TryPlayLooping(hum, out next), Is.True);
            Assert.That(player.Stop(next.ToVoiceHandle()), Is.True, "a voice handle ends a loop as well");
            Assert.That(player.HeldVoiceCount, Is.Zero);
            Assert.That(player.TryPlay(Cue(made, "tap"), out SfxVoiceHandle shot), Is.True);
            Assert.That(player.StopLoop(new SfxLoopHandle(shot.voice, shot.lease)), Is.False, "a loop handle never stops a one-shot");
        }

        [Test]
        public void ANewCueTakesAVoiceThatFadesOutBeforeASoundThatShouldGoOn()
        {
            using MadeObjects made = new();
            SfxCue alarm = Cue(made, "alarm", priority: SfxPriority.High);
            SfxCue step = Cue(made, "step", priority: SfxPriority.Low);
            SfxPlayer player = Player(made, SfxLibrary.Create(new(alarm, step) { VoiceCount = 2 }));
            Assert.That(player.TryPlay(step, out SfxVoiceHandle first), Is.True);
            Assert.That(player.TryPlay(alarm, out SfxVoiceHandle fading), Is.True);
            Assert.That(player.Stop(fading, 10f), Is.True);
            Assert.That(player.TryPlay(step, out SfxVoiceHandle second), Is.True);
            Assert.That(second.voice, Is.EqualTo(fading.voice));
            Assert.That(player.IsPlaying(first), Is.True);
            Assert.That(player.IsPlaying(fading), Is.False);
            Assert.That(State(player, second).isFadingOut, Is.False);
            AssertLevel(Voice(player, second), 1f, "the old fade does not reach the new play");
            player.Tick(20f);
            Assert.That(player.IsPlaying(second), Is.True);
            Assert.That(player.Play(step), Is.False, "an equal cue still takes no voice");
        }

        [Test]
        public void StoppingACueReachesEachOfItsPlaysAndNoOther()
        {
            using MadeObjects made = new();
            SfxCue rain = Cue(made, "rain");
            SfxCue wind = Cue(made, "wind", loop: true);
            SfxPlayer player = Player(made, SfxLibrary.Create(new(rain, wind) { VoiceCount = 4, LoopingVoiceLimit = 2 }));
            Assert.That(player.TryPlay(rain, out SfxVoiceHandle first), Is.True);
            Assert.That(player.TryPlayLooping(wind, out SfxLoopHandle loop), Is.True);
            Assert.That(player.TryPlay(rain, out SfxVoiceHandle second), Is.True);
            Assert.That(player.StopCue("rain", 2f * Tick), Is.EqualTo(2));
            Assert.That(State(player, first).isFadingOut && State(player, second).isFadingOut, Is.True);
            Assert.That(player.IsLoopHeld(loop), Is.True);
            Assert.That(player.StopCue(rain), Is.EqualTo(2), "a stop without a fade ends the ones that fade out");
            Assert.That(player.IsPlaying(first) || player.IsPlaying(second), Is.False);
            Assert.That(player.StopCue(rain), Is.Zero);
            Assert.That(player.StopCue("missing"), Is.Zero);
            Assert.That(player.StopCue((SfxCue)null), Is.Zero);
            Assert.That(player.DropCounts, Is.EqualTo(SfxDropCounts.None), "a stop is not a play");
            Assert.That(player.StopCue("wind"), Is.EqualTo(1));
            Assert.That(player.HeldVoiceCount, Is.Zero);
        }

        [Test]
        public void StoppingEverySoundCanFadeAndStillForgetsTheRateLimits()
        {
            using MadeObjects made = new();
            AudioClip clip = made.Track(AudioClip.Create("tap", ClipSamples, 1, ClipRate, stream: false));
            SfxCue tap = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(clip) }) { MinimumIntervalSeconds = 600f }));
            SfxCue hum = Cue(made, "hum", loop: true);
            SfxPlayer player = Player(made, SfxLibrary.Create(new(tap, hum) { VoiceCount = 3, LoopingVoiceLimit = 1 }));
            Assert.That(player.TryPlay(tap, out SfxVoiceHandle play), Is.True);
            Assert.That(player.TryPlayLooping(hum, out SfxLoopHandle loop), Is.True);
            Assert.That(player.Play(tap), Is.False);
            player.StopAll(Tick);
            Assert.That(player.HeldVoiceCount, Is.Zero);
            Assert.That(player.IsPlaying(play) && player.IsPlaying(loop.ToVoiceHandle()), Is.True);
            Assert.That(player.Play(tap), Is.True, "the rate limit is gone");
            player.Tick(Tick);
            player.Tick(Tick);
            Assert.That(player.IsPlaying(play) || player.IsPlaying(loop.ToVoiceHandle()), Is.False);
            Assert.That(player.TryPlay(tap, out play), Is.False, "its rate limit counts again");
            Assert.That(player.Play(hum), Is.False);
            player.StopAll();
            Assert.That(player.Play(tap), Is.True);
            made.DestroyNow(clip);
            player.StopAll(Tick);
            foreach (AudioSource voice in player.GetComponentsInChildren<AudioSource>())
            {
                Assert.That(voice.isPlaying, Is.False);
            }
        }

        [Test]
        public void ASoundThatNobodyHearsStopsAtOnce()
        {
            using MadeObjects made = new();
            SfxCue tap = Cue(made, "tap");
            SfxCue hum = Cue(made, "hum", loop: true);
            SfxPlayer player = Player(made, SfxLibrary.Create(new(tap, hum) { VoiceCount = 1, LoopingVoiceLimit = 1 }));
            AudioSource voice = player.GetComponentInChildren<AudioSource>();
            bool saved = AudioListener.pause;
            try
            {
                AudioListener.pause = false;
                Assert.That(player.TryPlay(tap, SfxPlayOptions.Default.WithDelaySeconds(600f), out SfxVoiceHandle waiting), Is.True);
                Assert.That(player.Stop(waiting, 10f), Is.True);
                Assert.That(voice.isPlaying || player.Stop(waiting), Is.False, "a sound that waits for its start");

                Assert.That(player.TryPlay(tap, out SfxVoiceHandle paused), Is.True);
                player.Paused = true;
                Assert.That(player.Stop(paused, 10f), Is.True);
                player.Paused = false;
                Assert.That(voice.isPlaying, Is.False, "a paused sound");

                Assert.That(player.TryPlay(tap, out SfxVoiceHandle muffled), Is.True);
                AudioListener.pause = true;
                Assert.That(player.Stop(muffled, 10f), Is.True);
                AudioListener.pause = false;
                Assert.That(voice.isPlaying || player.IsPlaying(muffled), Is.False, "a sound under a listener pause");

                Assert.That(player.TryPlayDrivenLoop(hum, out SfxLoopHandle loop), Is.True);
                voice.Stop();
                Assert.That(player.StopLoop(loop, 10f), Is.True);
                Assert.That(player.HeldVoiceCount, Is.Zero, "a driven loop between passes");
                Assert.That(State(player, loop.ToVoiceHandle()).IsFree, Is.True);
            }
            finally
            {
                AudioListener.pause = saved;
            }
        }

        [Test]
        public void AFadeOutWaitsForAPause()
        {
            using MadeObjects made = new();
            SfxCue tap = Cue(made, "tap");
            SfxPlayer player = Player(made, SfxLibrary.Create(new(tap) { VoiceCount = 1 }));
            Assert.That(player.TryPlay(tap, out SfxVoiceHandle play), Is.True);
            Assert.That(player.Stop(play, 2f * Tick, MusicEase.Linear), Is.True);
            player.Tick(Tick);
            player.Paused = true;
            player.Tick(10f);
            player.Paused = false;
            Assert.That(player.IsPlaying(play), Is.True);
            AssertLevel(Voice(player, play), 0.5f, "a paused fade holds its level");
            player.Tick(Tick);
            AssertLevel(Voice(player, play), 0f, "it goes on from there");
        }

        [TestCase(float.NaN)]
        [TestCase(float.PositiveInfinity)]
        [TestCase(-1f)]
        public void AFadeWithNoLengthStopsAtOnce(float seconds)
        {
            using MadeObjects made = new();
            SfxCue tap = Cue(made, "tap");
            SfxPlayer player = Player(made, SfxLibrary.Create(new(tap) { VoiceCount = 1 }));
            Assert.That(player.TryPlay(tap, out SfxVoiceHandle play), Is.True);
            Assert.That(player.Stop(play, seconds), Is.True);
            Assert.That(Voice(player, play).isPlaying, Is.False);
        }

        [TestCase(false, false)]
        [TestCase(false, true)]
        [TestCase(true, false)]
        [TestCase(true, true)]
        public void ASoundThatTheApplicationSuspendsGoesOnAfterwards(bool follows, bool begun)
        {
            using MadeObjects made = new();
            SfxCue tap = Cue(made, "tap");
            SfxPlayer player = Player(made, SfxLibrary.Create(new(tap) { VoiceCount = 1 }));
            Transform target = follows ? made.Track(new GameObject("target")).transform : null;
            Assert.That(player.TryPlay(tap, SfxPlayOptions.Default.WithFollowTarget(target), out SfxVoiceHandle play), Is.True);

            // Unity reports a suspended source as stopped, as a pause behind the player's back does. Only one that has begun has moved.
            AudioSource voice = Voice(player, play);
            voice.timeSamples = begun ? 5 * ClipRate : 0;
            voice.Pause();
            player.Tick(Tick);
            voice.UnPause();
            Assert.That(voice.isPlaying, Is.True);
            player.Tick(Tick);
            Assert.That(voice.isPlaying, Is.True);
            Assert.That(!begun || player.IsPlaying(play), Is.True);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ALoopThatWasSuspendedInItsFadeOutStillStops(bool driven)
        {
            using MadeObjects made = new();
            SfxCue hum = Cue(made, "hum", loop: true);
            SfxPlayer player = Player(made, SfxLibrary.Create(new(hum) { VoiceCount = 1, LoopingVoiceLimit = 1 }));
            Assert.That(driven ? player.TryPlayDrivenLoop(hum, out SfxLoopHandle loop) : player.TryPlayLooping(hum, out loop), Is.True);
            SfxVoiceHandle play = loop.ToVoiceHandle();
            Assert.That(player.TrySeekFromStart(play, 5f), Is.True);
            Assert.That(!driven || player.RestartLoop(loop), Is.True);
            Assert.That(player.StopLoop(loop, 4f * Tick), Is.True);

            // A restart or a wrap brings the loop to a place before the seek, and then the application suspends it.
            AudioSource voice = Voice(player, play);
            voice.timeSamples = ClipRate;
            voice.Pause();
            player.Tick(Tick);
            voice.UnPause();
            Assert.That(player.IsPlaying(play), Is.True);
            for (int update = 0; update < 5; ++update)
            {
                player.Tick(Tick);
            }

            Assert.That(voice.isPlaying, Is.False, "a loop that no longer has an owner never ends");
        }

        [Test]
        public void ALoopThatWasSuspendedAtItsFirstSampleInItsFadeOutStops()
        {
            using MadeObjects made = new();
            SfxCue hum = Cue(made, "hum", loop: true);
            SfxPlayer player = Player(made, SfxLibrary.Create(new(hum) { VoiceCount = 1, LoopingVoiceLimit = 1 }));
            Assert.That(player.TryPlayLooping(hum, out SfxLoopHandle loop), Is.True);
            Assert.That(player.StopLoop(loop, 4f * Tick), Is.True);

            // No reading tells this source from one that ran out, so the stop that the game asked for decides.
            AudioSource voice = Voice(player, loop.ToVoiceHandle());
            voice.timeSamples = 0;
            voice.Pause();
            player.Tick(Tick);
            voice.UnPause();
            for (int update = 0; update < 5; ++update)
            {
                player.Tick(Tick);
            }

            Assert.That(voice.isPlaying, Is.False, "a loop that no longer has an owner never ends");
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ASoundThatLosesItsVoiceStaysSilentWhenTheNextOneCannotStart(bool loop)
        {
            using MadeObjects made = new();
            SfxCue hum = Cue(made, "hum", loop);
            DspChainAsset broken = made.Track(DspChainAsset.Create(new(made.Track(ScriptableObject.CreateInstance<BrokenEffect>()))));
            SfxCue tap = Cue(made, "tap");
            SfxPlayer player = Player(made, SfxLibrary.Create(new(hum, tap) { VoiceCount = 1, LoopingVoiceLimit = 1 }));
            SfxLoopHandle held = new();
            SfxVoiceHandle play = SfxVoiceHandle.Invalid;
            Assert.That(loop ? player.TryPlayLooping(hum, out held) : player.TryPlay(hum, out play), Is.True);
            play = loop ? held.ToVoiceHandle() : play;
            Assert.That(!loop || player.StopLoop(held, 4f * Tick), Is.True);

            // A pause behind the player's back makes the voice look idle.
            AudioSource voice = Voice(player, play);
            voice.timeSamples = ClipRate;
            voice.Pause();
            SfxPlayOptions options = SfxPlayOptions.Default.WithChain(broken).WithChainMode(SfxDspOverrideMode.ReplaceCue);
            Assert.That(() => player.Play(tap, options), Throws.InvalidOperationException);
            voice.UnPause();
            Assert.That(player.Stop(play), Is.False);
            Assert.That(voice.isPlaying, Is.False, "it has no owner any more");
        }

        [TestCase(0f, 0f)]
        [TestCase(1f, 0f)]
        [TestCase(0f, 2f)]
        [TestCase(1f, 2f)]
        public void ASoundThatRunsOutEndsWhereverItStarted(float startSeconds, float seekSeconds)
        {
            using MadeObjects made = new();
            AudioClip clip = made.Track(AudioClip.Create("tap", ClipSamples, 1, ClipRate, stream: false));
            DspChainAsset chain = made.Track(DspChainAsset.Create(new(made.Track(DspDistortionAsset.Create(DspDistortionOptions.Default)))));
            SfxCue tap = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(new(clip) { StartTimeSeconds = startSeconds }) }) { Chain = chain, SpatialBlend = 1f }));
            SfxPlayer player = Player(made, SfxLibrary.Create(new(tap) { VoiceCount = 1 }));
            Transform target = made.Track(new GameObject("target")).transform;
            Assert.That(player.TryPlay(tap, SfxPlayOptions.Default.WithFollowTarget(target), out SfxVoiceHandle play), Is.True);
            Assert.That(seekSeconds == 0f || player.TrySeekFromStart(play, seekSeconds), Is.True);
            player.Tick(Tick);
            Assert.That(player.DspPool.LentCount, Is.EqualTo(1));
            Assert.That(player.AnimatedVoiceCount, Is.EqualTo(1));

            // Unity leaves a source whose clip ran out at the last position that was set, as the native audio test measures.
            AudioSource voice = Voice(player, play);
            int last = (int)((startSeconds + seekSeconds) * ClipRate);
            voice.Stop();
            voice.timeSamples = last;
            Assert.That(voice.timeSamples, Is.EqualTo(last));
            Assert.That(player.StopCue(tap), Is.Zero);
            Assert.That(player.Stop(play), Is.False);
            player.Tick(Tick);
            Assert.That(player.DspPool.LentCount, Is.Zero, "its effects are free again");
            Assert.That(player.AnimatedVoiceCount, Is.Zero, "nothing follows for it");
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ASoundThatLosesItsClipStopsItsSource(bool paused)
        {
            using MadeObjects made = new();
            AudioClip clip = made.Track(AudioClip.Create("tap", ClipSamples, 1, ClipRate, stream: false));
            SfxCue tap = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(clip) })));
            SfxPlayer player = Player(made, SfxLibrary.Create(new(tap) { VoiceCount = 1 }));
            Assert.That(player.TryPlay(tap, out SfxVoiceHandle play), Is.True);
            player.Paused = paused;
            made.DestroyNow(clip);
            player.Tick(Tick);
            player.Paused = false;
            Assert.That(Voice(player, play).isPlaying, Is.False, "Unity leaves a source without a clip playing");
            Assert.That(player.Stop(play), Is.False);
        }

        [Test]
        public void ADestroyedSourceEndsItsFollowAndItsFade([Values] bool loop, [Values] bool stopping, [Values] bool paused)
        {
            using MadeObjects made = new();
            SfxCue hum = Cue(made, "hum", loop);
            SfxPlayer player = Player(made, SfxLibrary.Create(new(hum) { VoiceCount = 1, LoopingVoiceLimit = 1 }));
            Transform target = made.Track(new GameObject("target")).transform;
            SfxPlayOptions options = SfxPlayOptions.Default.WithFollowTarget(target).WithFadeInSeconds(8f * Tick);
            SfxLoopHandle held = new();
            SfxVoiceHandle play = SfxVoiceHandle.Invalid;
            Assert.That(loop ? player.TryPlayLooping(hum, options, out held) : player.TryPlay(hum, options, out play), Is.True);
            play = loop ? held.ToVoiceHandle() : play;
            player.Tick(Tick);
            Assert.That(!stopping || player.Stop(play, 8f * Tick), Is.True);
            player.Paused = paused;
            Assert.That(player.AnimatedVoiceCount, Is.EqualTo(1));
            made.DestroyNow(made.Track(Voice(player, play)));
            Assert.That(() => player.Tick(Tick), Throws.Nothing);
            Assert.That(player.AnimatedVoiceCount + player.HeldVoiceCount, Is.Zero);
            Assert.That(player.Stop(play), Is.False);
        }

        [Test]
        public void AnEndedSoundStaysEndedDuringAListenerPause()
        {
            using MadeObjects made = new();
            SfxCue high = Cue(made, "high", priority: SfxPriority.High);
            SfxCue low = Cue(made, "low", priority: SfxPriority.Low);
            SfxCue hum = Cue(made, "hum", loop: true);
            SfxPlayer player = Player(made, SfxLibrary.Create(new(high, low, hum) { VoiceCount = 2, LoopingVoiceLimit = 1 }));
            Assert.That(player.TryPlay(high, out SfxVoiceHandle ended), Is.True);
            Assert.That(player.TryPlayDrivenLoop(hum, out _), Is.True);
            foreach (AudioSource voice in player.GetComponentsInChildren<AudioSource>())
            {
                voice.Stop();
            }

            player.Tick(Tick);
            bool saved = AudioListener.pause;
            try
            {
                AudioListener.pause = true;
                Assert.That(player.Stop(ended), Is.False);
                Assert.That(player.StopCue(high), Is.Zero);
                player.Paused = true;
                Assert.That(State(player, ended).isPaused, Is.False);
                Assert.That(player.Play(low), Is.True, "nothing will resume on that voice, so any cue can have it");
            }
            finally
            {
                AudioListener.pause = saved;
            }
        }

        [TestCase(1UL)]
        [TestCase(2UL)]
        [TestCase(3UL)]
        public void ARandomHistoryCountsItsHoldsAndLeavesNoVoiceBusy(ulong seed)
        {
            const int Steps = 3_000;
            using MadeObjects made = new();
            SfxCue[] shots = { Cue(made, "low", priority: SfxPriority.Low), Cue(made, "medium"), Cue(made, "high", priority: SfxPriority.High) };
            SfxCue hum = Cue(made, "hum", loop: true);
            SfxLibrary library = made.Track(SfxLibrary.Create(new(shots[0], shots[1], shots[2], hum) { VoiceCount = 4, LoopingVoiceLimit = 2 }));
            SfxPlayer player = Player(made, library);
            SfxXoshiro256StarStar random = new(seed);
            List<SfxVoiceHandle> plays = new();
            for (int step = 0; step < Steps; ++step)
            {
                SfxVoiceHandle any = plays.Count == 0 ? SfxVoiceHandle.Invalid : plays[(int)(random.NextUInt64() % (ulong)Math.Min(plays.Count, 6)) + Math.Max(0, plays.Count - 6)];
                float fade = random.NextUInt64() % 2UL == 0UL ? 0f : Tick * (random.NextUInt64() % 4UL);
                switch (random.NextUInt64() % 16UL)
                {
                    case 0UL:
                    case 1UL:
                    case 2UL:
                    case 3UL:
                        SfxCue shot = shots[random.NextUInt64() % 3UL];
                        if (player.TryPlay(shot, SfxPlayOptions.Default.WithFadeInSeconds(fade), out SfxVoiceHandle started))
                        {
                            plays.Add(started);
                        }

                        break;
                    case 4UL:
                    case 5UL:
                        SfxLoopHandle loop;
                        if (random.NextUInt64() % 2UL == 0UL ? player.TryPlayLooping(hum, out loop) : player.TryPlayDrivenLoop(hum, out loop))
                        {
                            plays.Add(loop.ToVoiceHandle());
                        }

                        break;
                    case 6UL:
                    case 7UL:
                        _ = player.Stop(any, fade);
                        break;
                    case 8UL:
                        _ = player.StopCue(random.NextUInt64() % 2UL == 0UL ? hum : shots[random.NextUInt64() % 3UL], fade);
                        break;
                    case 9UL:
                        _ = player.TrySeekFromStart(any, Tick);
                        break;
                    case 10UL:
                        player.Paused = random.NextUInt64() % 3UL == 0UL;
                        break;
                    case 11UL when any.lease != 0:
                        Voice(player, any).Stop();
                        break;
                    case 12UL when random.NextUInt64() % 16UL == 0UL:
                        player.StopAll(fade);
                        break;
                    case 13UL when random.NextUInt64() % 32UL == 0UL:
                        player.Library = library;
                        break;
                    default:
                        player.Tick(Tick);
                        break;
                }

                int held = 0;
                for (int voice = 0; voice < player.VoiceCount; ++voice)
                {
                    Assert.That(player.TryGetVoiceState(voice, out SfxVoiceState state, out int lease), Is.True);
                    held += state.isHeld ? 1 : 0;
                    Assert.That(state.isHeld && state.isFadingOut, Is.False);
                    Assert.That(lease != 0, Is.EqualTo(state.isHeld));
                }

                Assert.That(player.HeldVoiceCount, Is.EqualTo(held), $"step {step}");
                Assert.That(held, Is.LessThanOrEqualTo(2));
            }

            player.Paused = false;
            player.StopAll();
            Assert.That(plays.Count, Is.GreaterThan(Steps / 16));
            foreach (SfxVoiceHandle play in plays)
            {
                Assert.That(player.IsPlaying(play) || player.Stop(play), Is.False);
            }

            Assert.That(player.AnimatedVoiceCount, Is.Zero);
        }

        private sealed class BrokenEffect : DspEffectAsset
        {
            public override DspEffect CreateEffect()
            {
                throw new InvalidOperationException("No effect");
            }

            public override string Describe()
            {
                return "Broken";
            }
        }
    }
}
