namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System;
    using System.Collections.Generic;
    using System.Text.RegularExpressions;
    using NUnit.Framework;
    using UnityEngine;
    using UnityEngine.TestTools;

    /// <summary>Stops, fades, pauses, times and pitches one play, and hears each play end.</summary>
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

        /// <summary>Deactivates the player's object and activates it again. Unity tells each voice only in Play mode.</summary>
        private static void SwitchOffAndOn(SfxPlayer player, bool inactive = true)
        {
            player.gameObject.SetActive(!inactive);
            foreach (AudioFilterHost host in player.GetComponentsInChildren<AudioFilterHost>(includeInactive: true))
            {
                host.OnDisable();
            }

            player.gameObject.SetActive(true);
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
            SfxVoiceHandle loop;
            Assert.That(driven ? player.TryPlayDrivenLoop(hum, follow, out loop) : player.TryPlayLooping(hum, follow, out loop), Is.True);
            AudioSource voice = Voice(player, loop);
            Assert.That(player.Stop(loop, 2f * Tick, MusicEase.Linear), Is.True);
            Assert.That(player.HeldVoiceCount, Is.Zero);
            Assert.That(player.IsLoopHeld(loop), Is.False);
            Assert.That(player.RestartLoop(loop), Is.False);
            Assert.That(player.TryClearLoopPosition(loop), Is.False);
            Assert.That(player.IsPlaying(loop), Is.True, "the handle still names the sound");
            SfxVoiceState state = State(player, loop);
            Assert.That(state.isHeld, Is.False);
            Assert.That(state.isFadingOut, Is.True);

            Assert.That(player.TryPlayLooping(hum, out SfxVoiceHandle next), Is.True, "the limit is free for another loop");
            Assert.That(next.voice, Is.Not.EqualTo(loop.voice));
            target.position = Vector3.right;
            player.Tick(Tick);
            AssertLevel(voice, 0.5f, "half of the fade");
            Assert.That((voice.transform.position - Vector3.right).sqrMagnitude, Is.LessThan(Tolerance));
            player.Tick(Tick);
            player.Tick(Tick);
            Assert.That(voice.isPlaying, Is.False);
            Assert.That(State(player, loop).isFadingOut, Is.False);
            Assert.That(player.Stop(loop), Is.False);
            Assert.That(player.Stop(next, 100f), Is.True);
            Assert.That(player.TrySetVolume(next, 0.5f), Is.True, "a fading loop still takes volume changes");
            AssertLevel(Voice(player, next), 0.5f, "the new volume applies to the fade");
            Assert.That(player.TrySetPosition(next, Vector3.up), Is.True, "a fading loop still moves");
            Assert.That((Voice(player, next).transform.position - Vector3.up).sqrMagnitude, Is.LessThan(Tolerance));
            Assert.That(player.Stop(next), Is.True, "a second stop ends the fade");
            Assert.That(Voice(player, next).isPlaying, Is.False);
            Assert.That(player.TryPlayLooping(hum, out next), Is.True);
            Assert.That(player.Stop(next), Is.True);
            Assert.That(player.HeldVoiceCount, Is.Zero);
        }

        [Test]
        public void AOneShotIsNoLoopAndTakesTheCallsOfEveryPlay()
        {
            using MadeObjects made = new();
            SfxCue tap = Cue(made, "tap");
            AudioClip clip = made.Track(AudioClip.Create("flat", ClipSamples, 1, ClipRate, stream: false));
            SfxCue flat = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(clip) })));
            SfxPlayer player = Player(made, SfxLibrary.Create(new(tap, flat) { VoiceCount = 2 }));
            SfxPlayOptions quiet = SfxPlayOptions.Default.WithVolumeScale(0.5f).WithFadeInSeconds(2f * Tick).WithFadeInEase(MusicEase.Linear);
            Assert.That(player.TryPlay(tap, quiet, out SfxVoiceHandle play), Is.True);
            AudioSource voice = Voice(player, play);
            Assert.That(player.IsLoopHeld(play) || player.RestartLoop(play) || player.TryClearLoopPosition(play), Is.False);
            Assert.That(player.IsPlaying(play), Is.True, "a call for loops leaves a one-shot alone");
            Assert.That(voice.spatialBlend, Is.Zero);

            Assert.That(player.TrySetVolume(play, 0.5f), Is.True);
            Assert.That(player.TrySetVolume(play, float.NaN) || player.TrySetVolume(play, float.PositiveInfinity) || player.TrySetVolume(play, float.NegativeInfinity), Is.False);
            player.Tick(Tick);
            AssertLevel(voice, 0.125f, "a volume scales the level of the play and its fade");
            player.Tick(Tick);
            AssertLevel(voice, 0.25f, "it stays after the fade");
            Assert.That(player.TrySetPaused(play, true), Is.True);
            Assert.That(player.TrySetPosition(play, Vector3.right), Is.True, "a paused sound can move");
            Assert.That(player.TrySetVolume(play, 5f), Is.True);
            AssertLevel(voice, 0.5f, "one restores the level at the start");
            Assert.That(voice.spatialBlend, Is.EqualTo(1f));
            Assert.That((voice.transform.position - Vector3.right).sqrMagnitude, Is.LessThan(Tolerance));
            Assert.That(player.TrySetVolume(play, -1f), Is.True);
            Assert.That(player.TrySetPaused(play, false), Is.True);
            Assert.That(player.TrySeekFromStart(play, 0.5f), Is.True);
            int sample = voice.timeSamples;
            Assert.That(player.IsLoopHeld(play) || player.RestartLoop(play) || player.TryClearLoopPosition(play), Is.False);
            Assert.That(voice.spatialBlend, Is.EqualTo(1f), "loop-only calls do not clear a one-shot's placement");
            Assert.That((voice.transform.position - Vector3.right).sqrMagnitude, Is.LessThan(Tolerance));
            Assert.That(voice.timeSamples, Is.EqualTo(sample), "RestartLoop does not rewind a one-shot");
            AssertLevel(voice, 0f, "no level is silent");
            Assert.That(player.IsPlaying(play), Is.True, "and the play goes on");
            Assert.That(player.Stop(play, 2f * Tick, MusicEase.Linear), Is.True);
            Assert.That(player.TrySetVolume(play, 1f), Is.True);
            player.Tick(Tick);
            AssertLevel(voice, 0.25f, "a volume does not cancel a fade-out");
            Assert.That(player.Stop(play), Is.True);
            Assert.That(player.TrySetVolume(play, 1f) || player.TrySetPosition(play, Vector3.up), Is.False, "the play has ended");

            Assert.That(player.TryPlay(flat, out SfxVoiceHandle placeless), Is.True);
            Assert.That(player.TrySetPosition(placeless, Vector3.right), Is.False, "a 2D cue has no place");
            Assert.That(player.TryPlay(tap, out play), Is.True);
            AssertLevel(Voice(player, play), 1f, "the next play starts at its own level");
            Voice(player, play).Stop();
            Assert.That(player.TrySetVolume(play, 0.5f) || player.TrySetPosition(play, Vector3.up), Is.False, "a sound that ran out");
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
            Assert.That(player.TryPlayLooping(wind, out SfxVoiceHandle loop), Is.True);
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
            Assert.That(player.TryPlayLooping(hum, out SfxVoiceHandle loop), Is.True);
            Assert.That(player.Play(tap), Is.False);
            player.StopAll(Tick);
            Assert.That(player.HeldVoiceCount, Is.Zero);
            Assert.That(player.IsPlaying(play) && player.IsPlaying(loop), Is.True);
            Assert.That(player.Play(tap), Is.True, "the rate limit is gone");
            player.Tick(Tick);
            player.Tick(Tick);
            Assert.That(player.IsPlaying(play) || player.IsPlaying(loop), Is.False);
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
                Assert.That(player.TrySetPaused(paused, true), Is.True);
                Assert.That(player.Stop(paused, 10f), Is.True);
                Assert.That(player.TrySetPaused(paused, false), Is.False);
                Assert.That(voice.isPlaying, Is.False, "a paused sound");

                Assert.That(player.TryPlay(tap, out SfxVoiceHandle muffled), Is.True);
                AudioListener.pause = true;
                Assert.That(player.Stop(muffled, 10f), Is.True);
                AudioListener.pause = false;
                Assert.That(voice.isPlaying || player.IsPlaying(muffled), Is.False, "a sound under a listener pause");

                Assert.That(player.TryPlayDrivenLoop(hum, out SfxVoiceHandle loop), Is.True);
                voice.Stop();
                Assert.That(player.Stop(loop, 10f), Is.True);
                Assert.That(player.HeldVoiceCount, Is.Zero, "a driven loop between passes");
                Assert.That(State(player, loop).IsFree, Is.True);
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

        [Test]
        public void EachPauseEndsOnItsOwnAndAFadeWaitsForBoth()
        {
            using MadeObjects made = new();
            SfxCue tap = Cue(made, "tap");
            SfxPlayer player = Player(made, SfxLibrary.Create(new(tap) { VoiceCount = 2 }));
            Assert.That(player.TryPlay(tap, out SfxVoiceHandle play), Is.True);
            Assert.That(player.TryPlay(tap, out SfxVoiceHandle other), Is.True);
            AudioSource voice = Voice(player, play);
            Assert.That(player.Stop(play, 2f * Tick, MusicEase.Linear), Is.True);
            player.Tick(Tick);
            Assert.That(player.TrySetPaused(play, true), Is.True);
            Assert.That(player.TrySetPaused(play, true), Is.True);
            int sample = voice.timeSamples;
            Assert.That(voice.isPlaying || player.IsPlaying(play), Is.False);
            Assert.That(player.IsPlaying(other), Is.True);
            Assert.That(State(player, play).isPaused, Is.True);

            player.Paused = true;
            Assert.That(player.TrySetPaused(play, false), Is.True);
            Assert.That(voice.isPlaying, Is.False, "the player still holds it");
            Assert.That(player.TrySetPaused(play, true), Is.True);
            player.Paused = false;
            Assert.That(player.IsPlaying(other), Is.True);
            Assert.That(voice.isPlaying, Is.False, "the caller still holds it");
            player.Tick(10f);
            AssertLevel(voice, 0.5f, "a paused fade holds its level");
            Assert.That(voice.timeSamples, Is.EqualTo(sample));
            Assert.That(player.TrySetPaused(play, false), Is.True);
            Assert.That(player.IsPlaying(play), Is.True);
            player.Tick(Tick);
            AssertLevel(voice, 0f, "the fade goes on from there");
            player.Tick(Tick);
            Assert.That(player.TrySetPaused(play, true), Is.False);

            Assert.That(player.TrySetPaused(other, true), Is.True);
            Assert.That(player.TryPlay(tap, out SfxVoiceHandle idle), Is.True);
            Assert.That(player.TryPlay(tap, out SfxVoiceHandle taken), Is.True);
            Assert.That(taken.voice, Is.EqualTo(other.voice));
            Assert.That(player.IsPlaying(idle), Is.True);
            Assert.That(voice.isPlaying && Voice(player, other).isPlaying, Is.True, "the pause does not reach the next play on the voice");
            Assert.That(player.TrySetPaused(other, true) || player.TrySetPaused(other, false), Is.False);
            Assert.That(player.TryGetPlaybackTime(other, out float gone), Is.False, "nor does its handle read the next play");
            Assert.That(gone, Is.Zero);
            Assert.That(player.IsPlaying(taken), Is.True);
            player.Paused = true;
            player.Paused = false;
            Assert.That(player.IsPlaying(taken), Is.True, "nor does it come back with the next pause of the player");
            Voice(player, taken).Stop();
            Assert.That(player.TrySetPaused(taken, true), Is.False, "a sound that ran out cannot pause");
        }

        [TestCase(false, false)]
        [TestCase(false, true)]
        [TestCase(true, false)]
        [TestCase(true, true)]
        public void APlayWhoseSourceIsOffCannotPauseAndHasNoTime(bool loop, bool time)
        {
            using MadeObjects made = new();
            SfxCue tap = Cue(made, "tap", loop: loop);
            SfxPlayer player = Player(made, SfxLibrary.Create(new(tap) { VoiceCount = 1, LoopingVoiceLimit = 1 }));
            Assert.That(loop ? player.TryPlayLooping(tap, out SfxVoiceHandle play) : player.TryPlay(tap, out play), Is.True);

            // A listener pause hides whether a one-shot has ended.
            bool saved = AudioListener.pause;
            try
            {
                AudioListener.pause = true;
                Voice(player, play).enabled = false;
                Assert.That(time ? player.TryGetPlaybackTime(play, out _) : player.TrySetPaused(play, true), Is.False);
                Assert.That(player.HeldVoiceCount, Is.Zero);
            }
            finally
            {
                AudioListener.pause = saved;
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void AnInactivePlayerEndsItsSoundsButADrivenLoopWaitsForItsNextSignal(bool inactive)
        {
            using MadeObjects made = new();
            SfxCue tap = Cue(made, "tap");
            SfxCue hum = Cue(made, "hum", loop: true);
            SfxPlayer player = Player(made, SfxLibrary.Create(new(tap, hum) { VoiceCount = 4, LoopingVoiceLimit = 2 }));
            List<SfxVoiceHandle> ended = new();
            player.VoiceStopped += (play, _) => ended.Add(play);
            Assert.That(player.TryPlay(tap, out SfxVoiceHandle shot) && player.TrySetPaused(shot, true), Is.True);
            Assert.That(player.TryPlayDrivenLoop(hum, out SfxVoiceHandle fading) && player.Stop(fading, 100f), Is.True);
            Assert.That(player.TrySetPaused(fading, true), Is.True);
            Assert.That(player.TryPlayLooping(hum, out SfxVoiceHandle loop), Is.True);
            Assert.That(player.TryPlayDrivenLoop(hum, out SfxVoiceHandle driven), Is.True);

            player.enabled = false;
            SwitchOffAndOn(player, inactive);
            player.enabled = true;
            Assert.That(player.TryPlayLooping(hum, out SfxVoiceHandle next), Is.EqualTo(inactive), "a loop that Unity stopped does not count toward the limit");
            Assert.That(player.IsLoopHeld(loop), Is.Not.EqualTo(inactive));
            Assert.That(player.TrySetPaused(shot, true) || player.TrySetPaused(fading, true), Is.Not.EqualTo(inactive), "a pause does not keep a sound that Unity stopped");
            Assert.That(player.IsPlaying(driven), Is.Not.EqualTo(inactive));
            Assert.That(player.IsLoopHeld(driven) && player.RestartLoop(driven) && player.IsPlaying(driven), Is.True, "the next signal plays");
            player.Tick(Tick);
            Assert.That(ended, Is.EquivalentTo(inactive ? new[] { shot, fading, loop } : Array.Empty<SfxVoiceHandle>()));
            Assert.That(player.TrySetPaused(next, true), Is.EqualTo(inactive));
            player.Tick(Tick);
            Assert.That(player.IsLoopHeld(next), Is.EqualTo(inactive), "a pause holds a new loop on the same voice");
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ALoopThatUnityStoppedEndsWithoutItsFilterHost(bool removed)
        {
            using MadeObjects made = new();
            SfxCue hum = Cue(made, "hum", loop: true);
            SfxCue tap = Cue(made, "tap");
            SfxPlayer player = Player(made, SfxLibrary.Create(new(hum, tap) { VoiceCount = 2, LoopingVoiceLimit = 1 }));
            List<SfxVoiceHandle> ended = new();
            player.VoiceStopped += (play, _) => ended.Add(play);
            Assert.That(player.TryPlayLooping(hum, out SfxVoiceHandle loop), Is.True);
            Assert.That(player.TryPlay(tap, out SfxVoiceHandle shot), Is.True);
            AudioSource voice = Voice(player, loop);
            AudioSource single = Voice(player, shot);
            foreach (AudioFilterHost host in player.GetComponentsInChildren<AudioFilterHost>())
            {
                if (removed)
                {
                    UnityEngine.Object.DestroyImmediate(host); // UNH-SUPPRESS: the test removes the host on purpose
                }
                else
                {
                    host.enabled = false;
                }
            }

            single.Pause();
            player.Tick(Tick);
            single.UnPause();
            Assert.That(single.isPlaying, Is.True, "a single sound that the game paused at its start goes on");
            ended.Clear();
            Assert.That(player.TrySetPaused(loop, true), Is.True);
            player.Tick(Tick);
            Assert.That(player.TrySetPaused(loop, false), Is.True);
            player.Tick(Tick);
            Assert.That(player.IsLoopHeld(loop), Is.True, "a loop does not need its host");
            voice.timeSamples = ClipRate;
            voice.Pause();
            player.Tick(Tick);
            Assert.That(player.IsLoopHeld(loop), Is.True, "the game can pause its source");
            voice.UnPause();

            // Unity sends no message to a component that is disabled or gone.
            player.gameObject.SetActive(false);
            player.gameObject.SetActive(true);
            player.Tick(Tick);
            Assert.That(player.IsLoopHeld(loop), Is.False);
            Assert.That(ended, Is.EqualTo(new[] { loop }));
        }

        [Test]
        public void ALoopThatTheGamePausesAtItsStartStaysHeld()
        {
            using MadeObjects made = new();
            SfxCue hum = Cue(made, "hum", loop: true);
            SfxPlayer player = Player(made, SfxLibrary.Create(new(hum) { VoiceCount = 1, LoopingVoiceLimit = 1 }));
            Assert.That(player.TryPlayLooping(hum, out SfxVoiceHandle loop), Is.True);
            AudioSource voice = Voice(player, loop);
            voice.Pause();
            player.Tick(Tick);
            Assert.That(player.IsLoopHeld(loop), Is.True);
            voice.UnPause();
            Assert.That(player.IsPlaying(loop), Is.True);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void APauseBetweenPassesHoldsAnUnfinishedFadeIn(bool wholePlayer)
        {
            using MadeObjects made = new();
            SfxCue hum = Cue(made, "hum", loop: true);
            SfxPlayer player = Player(made, SfxLibrary.Create(new(hum) { VoiceCount = 1, LoopingVoiceLimit = 1 }));
            SfxPlayOptions rising = SfxPlayOptions.Default.WithFadeInSeconds(4f * Tick).WithFadeInEase(MusicEase.Linear);
            Assert.That(player.TryPlayDrivenLoop(hum, rising, out SfxVoiceHandle loop), Is.True);
            AudioSource voice = Voice(player, loop);
            player.Tick(Tick);
            AssertLevel(voice, 0.25f, "the first pass rises");
            voice.Stop();
            if (wholePlayer)
            {
                player.Paused = true;
            }
            else
            {
                Assert.That(player.TrySetPaused(loop, true), Is.True);
            }

            player.Tick(Tick);
            player.Tick(Tick);
            AssertLevel(voice, 0.25f, "a pause holds the fade");
            player.Paused = false;
            Assert.That(player.TrySetPaused(loop, false), Is.True);
            Assert.That(player.IsPlaying(loop), Is.False, "the gap stays silent after the pause");
            Assert.That(player.RestartLoop(loop), Is.True);
            player.Tick(Tick);
            AssertLevel(voice, 0.5f, "the next pass goes on from there");
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ASoundThatStartsAfterItsPlayerWasInactiveHoldsInAPause(bool listener)
        {
            using MadeObjects made = new();
            SfxCue hum = Cue(made, "hum", loop: true);
            SfxPlayer player = Player(made, SfxLibrary.Create(new(hum) { VoiceCount = 3, LoopingVoiceLimit = 3 }));
            Assert.That(player.TryPlayLooping(hum, out SfxVoiceHandle own), Is.True);
            Assert.That(player.TryPlayDrivenLoop(hum, out SfxVoiceHandle driven), Is.True);
            SwitchOffAndOn(player);
            Voice(player, own).Play();
            Assert.That(player.IsLoopHeld(own), Is.True, "the game started its loop again");
            Assert.That(player.RestartLoop(driven) && player.Stop(driven, 100f), Is.True);

            bool saved = AudioListener.pause;
            SfxVoiceHandle next;
            try
            {
                AudioListener.pause = listener;
                player.Paused = !listener;
                Assert.That(player.TryPlayLooping(hum, out next), Is.True);
                player.Tick(Tick);
                player.Tick(Tick);
                player.Paused = false;
            }
            finally
            {
                AudioListener.pause = saved;
            }

            Assert.That(player.IsPlaying(own), Is.True, "a loop that the game started again");
            Assert.That(player.IsPlaying(driven), Is.True, "the fade-out of a loop that its caller started again");
            Assert.That(player.IsPlaying(next), Is.True, "a new loop");
        }

        [Test]
        public void AHandleCannotPauseOrTimeAClipThatTheGamePutOnItsSource()
        {
            using MadeObjects made = new();
            SfxCue tap = Cue(made, "tap");
            SfxPlayer player = Player(made, SfxLibrary.Create(new(tap) { VoiceCount = 1 }));
            Assert.That(player.TryPlay(tap, out SfxVoiceHandle play), Is.True);
            AudioSource voice = Voice(player, play);
            voice.Stop();
            voice.clip = made.Track(AudioClip.Create("own", ClipSamples, 1, ClipRate, stream: false));
            voice.Play();
            Assert.That(player.TrySetPaused(play, true), Is.False);
            Assert.That(player.TryGetPlaybackTime(play, out _), Is.False);
            Assert.That(voice.isPlaying, Is.True);
        }

        [Test]
        public void APauseOfThePlayerHoldsASoundThatTheListenerPausedFirst()
        {
            using MadeObjects made = new();
            SfxCue tap = Cue(made, "tap");
            SfxPlayer player = Player(made, SfxLibrary.Create(new(tap) { VoiceCount = 1 }));
            bool saved = AudioListener.pause;
            try
            {
                AudioListener.pause = false;
                Assert.That(player.TryPlay(tap, out SfxVoiceHandle play), Is.True);
                AudioListener.pause = true;
                player.Paused = true;
                AudioListener.pause = false;
                Assert.That(Voice(player, play).isPlaying, Is.False);
                player.Paused = false;
                Assert.That(player.IsPlaying(play), Is.True);
            }
            finally
            {
                AudioListener.pause = saved;
            }
        }

        [TestCase(0f)]
        [TestCase(1f)]
        public void ADrivenLoopHeldByItsCallerSkipsSignals(float startSeconds)
        {
            using MadeObjects made = new();
            AudioClip clip = made.Track(AudioClip.Create("hum", ClipSamples, 1, ClipRate, stream: false));
            SfxCue hum = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(new(clip) { StartTimeSeconds = startSeconds }) }) { Loop = true }));
            SfxPlayer player = Player(made, SfxLibrary.Create(new(hum) { VoiceCount = 1, LoopingVoiceLimit = 1 }));
            Assert.That(player.TryPlayDrivenLoop(hum, out SfxVoiceHandle loop), Is.True);

            Assert.That(player.TryGetPlaybackTime(loop, out float begun), Is.True, "a pass that plays has a time");
            Assert.That(begun, Is.LessThan(1f));
            Assert.That(player.TrySeekFromStart(loop, 2f), Is.True);
            Playhead held = Playhead.Mark();
            Assert.That(player.TrySetPaused(loop, true), Is.True);
            AudioSource voice = Voice(player, loop);
            voice.timeSamples += ClipRate;
            Assert.That(player.TryGetPlaybackTime(loop, out float paused), Is.True, "a pause in a pass keeps its time");
            Assert.That(paused, Is.InRange(2.9f, 4.5f));
            held.AssertFrom(voice, (int)((startSeconds + 3f) * ClipRate));
            Assert.That(player.TrySetPaused(loop, false), Is.True);

            // A pass that runs out leaves its source at the last position that was set.
            voice.Stop();
            voice.timeSamples = (int)(startSeconds * ClipRate);
            Assert.That(player.TryGetPlaybackTime(loop, out float between), Is.False);
            Assert.That(between, Is.Zero);
            Assert.That(player.TrySetPaused(loop, true), Is.True);
            Assert.That(player.RestartLoop(loop), Is.False);
            Assert.That(player.TrySetPaused(loop, false), Is.True);
            Assert.That(player.RestartLoop(loop), Is.True);
            Assert.That(player.IsPlaying(loop), Is.True);
        }

        [Test]
        public void APlaybackTimeLeadsBackToTheSamePlace()
        {
            using MadeObjects made = new();
            AudioClip clip = made.Track(AudioClip.Create("speech", ClipSamples, 1, ClipRate, stream: false));
            SfxCue speech = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(new(clip) { StartTimeSeconds = 0.25f }) }) { MinimumIntervalSeconds = 0f }));
            SfxPlayer player = Player(made, SfxLibrary.Create(new(speech) { VoiceCount = 1 }));
            Assert.That(player.TryPlay(speech, SfxPlayOptions.Default.WithPitchScale(2f), out SfxVoiceHandle play), Is.True);
            Assert.That(player.TrySeekFromStart(play, 5f), Is.True);
            Assert.That(player.TrySetPaused(play, true), Is.True);
            Assert.That(player.TryGetPlaybackTime(play, out float saved), Is.True, "a pause keeps the time");
            Assert.That(saved, Is.InRange(4.99f, 7f));
            int sample = Voice(player, play).timeSamples;
            Assert.That(player.Stop(play), Is.True);
            Assert.That(player.TryGetPlaybackTime(play, out _), Is.False);

            Assert.That(player.TryPlay(speech, SfxPlayOptions.Default.WithPitchScale(2f), out play), Is.True);
            Playhead back = Playhead.Mark();
            Assert.That(player.TrySeekFromStart(play, saved), Is.True);
            back.AssertFrom(Voice(player, play), sample);
            player.StopAll();

            Assert.That(player.TryPlay(speech, SfxPlayOptions.Default.WithDelaySeconds(600f), out play), Is.True);
            Assert.That(player.TryGetPlaybackTime(play, out float waiting), Is.True);
            Assert.That(waiting, Is.Zero);
        }

        [Test]
        public void ThePitchOfThePlayerScalesActiveAndNewVoices()
        {
            using MadeObjects made = new();
            SfxCue tap = Cue(made, "tap");
            SfxPlayer player = Player(made, SfxLibrary.Create(new(tap) { VoiceCount = 2 }));
            Assert.That(player.Pitch, Is.EqualTo(1f));
            Assert.That(player.TryPlay(tap, SfxPlayOptions.Default.WithPitchScale(1.5f), out SfxVoiceHandle active), Is.True);
            player.Pitch = 0.5f;
            Assert.That(player.TryPlay(tap, out SfxVoiceHandle started), Is.True);
            Assert.That(Voice(player, active).pitch, Is.EqualTo(0.75f).Within(Tolerance));
            Assert.That(Voice(player, started).pitch, Is.EqualTo(0.5f).Within(Tolerance));
            player.Pitch = float.NaN;
            Assert.That(player.Pitch, Is.EqualTo(0.5f));
            player.Pitch = 0f;
            Assert.That(player.Pitch, Is.EqualTo(AudioPitchMath.MinimumPitchScale));
            player.Pitch = float.PositiveInfinity;
            Assert.That(player.Pitch, Is.EqualTo(AudioPitchMath.MaximumPitchScale));
            player.Pitch = 1f;
            Assert.That(Voice(player, active).pitch, Is.EqualTo(1.5f).Within(Tolerance), "a change keeps no trace of the last one");
        }

        [TestCase(PlayEnd.Finish)]
        [TestCase(PlayEnd.Stop)]
        [TestCase(PlayEnd.Fade)]
        [TestCase(PlayEnd.Steal)]
        [TestCase(PlayEnd.StopCue)]
        [TestCase(PlayEnd.StopAll)]
        [TestCase(PlayEnd.NewLibrary)]
        [TestCase(PlayEnd.LostClip)]
        public void AHandlerHearsEachEndOnceInTheNextUpdate(PlayEnd end)
        {
            using MadeObjects made = new();
            AudioClip clip = made.Track(AudioClip.Create("tap", ClipSamples, 1, ClipRate, stream: false));
            SfxCue tap = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(clip) }) { MinimumIntervalSeconds = 0f }));
            SfxCue alarm = Cue(made, "alarm", priority: SfxPriority.High);
            SfxPlayer player = Player(made, SfxLibrary.Create(new(tap, alarm) { VoiceCount = 1 }));
            List<SfxVoiceHandle> ended = new();
            Assert.That(player.Play(tap), Is.True);
            player.StopAll();
            player.VoiceStopped += (play, cue) =>
            {
                Assert.That(cue, Is.SameAs(tap));
                ended.Add(play);
            };
            player.Tick(Tick);
            Assert.That(ended, Is.Empty, "a handler does not hear of an earlier end");
            Assert.That(player.TryPlay(tap, out SfxVoiceHandle play), Is.True);
            player.Tick(Tick);
            Assert.That(ended, Is.Empty);
            switch (end)
            {
                case PlayEnd.Finish:
                    Voice(player, play).Stop();
                    break;
                case PlayEnd.Stop:
                    Assert.That(player.Stop(play), Is.True);
                    break;
                case PlayEnd.Fade:
                    Assert.That(player.Stop(play, Tick), Is.True);
                    player.Tick(Tick);
                    break;
                case PlayEnd.Steal:
                    Assert.That(player.Play(alarm), Is.True);
                    break;
                case PlayEnd.StopCue:
                    Assert.That(player.StopCue(tap), Is.EqualTo(1));
                    break;
                case PlayEnd.StopAll:
                    player.StopAll();
                    break;
                case PlayEnd.NewLibrary:
                    player.Library = made.Track(SfxLibrary.Create(new(tap) { VoiceCount = 3 }));
                    break;
                case PlayEnd.LostClip:
                    made.DestroyNow(clip);
                    break;
                default:
                    Assert.Fail($"No test for {end}.");
                    break;
            }

            Assert.That(ended, Is.Empty, "the player reports an end in its update");
            player.Tick(Tick);
            Assert.That(ended, Is.EqualTo(new[] { play }));
            player.Tick(Tick);
            Assert.That(ended.Count, Is.EqualTo(1));
        }

        [Test]
        public void AHandlerCanPlayTheNextSoundAndAnErrorInItLosesNoReport()
        {
            using MadeObjects made = new();
            SfxCue tap = Cue(made, "tap");
            SfxPlayer player = Player(made, SfxLibrary.Create(new(tap) { VoiceCount = 2 }));
            List<SfxVoiceHandle> ended = new();
            SfxVoiceHandle next = SfxVoiceHandle.Invalid;
            player.VoiceStopped += (play, cue) =>
            {
                ended.Add(play);
                if (ended.Count == 1)
                {
                    throw new InvalidOperationException("handler");
                }

                if (ended.Count == 2)
                {
                    Assert.That(player.TryPlay(cue, out next), Is.True);
                    Assert.That(player.Stop(next), Is.True);
                }
            };
            Assert.That(player.TryPlay(tap, out SfxVoiceHandle first), Is.True);
            Assert.That(player.TryPlay(tap, out SfxVoiceHandle second), Is.True);
            player.StopAll();
            LogAssert.Expect(LogType.Exception, new Regex("handler"));
            player.Tick(Tick);
            Assert.That(ended, Is.EqualTo(new[] { first, second }), "an error in one report does not hold up the next one");
            player.Tick(Tick);
            Assert.That(ended, Is.EqualTo(new[] { first, second, next }), "a sound that ends in a handler is reported in the next update");
        }

        [Test]
        public void AHandlerThatLeavesInAReportCanComeBackAndMissNothing()
        {
            using MadeObjects made = new();
            SfxCue tap = Cue(made, "tap");
            SfxPlayer player = Player(made, SfxLibrary.Create(new(tap) { VoiceCount = 2 }));
            int ended = 0;
            void Handle(SfxVoiceHandle play, SfxCue cue)
            {
                ++ended;
                player.VoiceStopped -= Handle;
                player.VoiceStopped += Handle;
            }

            player.VoiceStopped += Handle;
            Assert.That(player.Play(tap) && player.Play(tap), Is.True);
            player.StopAll();
            player.Tick(Tick);
            Assert.That(ended, Is.EqualTo(2));
            Assert.That(player.Play(tap), Is.True);
            player.StopAll();
            player.VoiceStopped -= Handle;
            player.Tick(Tick);
            player.VoiceStopped += Handle;
            player.Tick(Tick);
            Assert.That(ended, Is.EqualTo(2), "a report that nobody waits for is gone after one update");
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
            if (begun)
            {
                Assert.That(player.IsPlaying(play), Is.True);
                voice.Pause();
                Assert.That(player.TryGetPlaybackTime(play, out float seconds), Is.True);
                Assert.That(seconds, Is.GreaterThan(4.9f));
                Assert.That(player.TrySetPaused(play, true), Is.True);
                Assert.That(State(player, play).isPaused, Is.True, "the player holds it as well");
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ALoopThatWasSuspendedInItsFadeOutStillStops(bool driven)
        {
            using MadeObjects made = new();
            SfxCue hum = Cue(made, "hum", loop: true);
            SfxPlayer player = Player(made, SfxLibrary.Create(new(hum) { VoiceCount = 1, LoopingVoiceLimit = 1 }));
            Assert.That(driven ? player.TryPlayDrivenLoop(hum, out SfxVoiceHandle loop) : player.TryPlayLooping(hum, out loop), Is.True);
            Assert.That(player.TrySeekFromStart(loop, 5f), Is.True);
            Assert.That(!driven || player.RestartLoop(loop), Is.True);
            Assert.That(player.Stop(loop, 4f * Tick), Is.True);

            // A restart or a wrap brings the loop to a place before the seek, and then the application suspends it.
            AudioSource voice = Voice(player, loop);
            voice.timeSamples = ClipRate;
            voice.Pause();
            player.Tick(Tick);
            voice.UnPause();
            Assert.That(player.IsPlaying(loop), Is.True);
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
            Assert.That(player.TryPlayLooping(hum, out SfxVoiceHandle loop), Is.True);
            Assert.That(player.Stop(loop, 4f * Tick), Is.True);

            // No reading tells this source from one that ran out, so the stop that the game asked for decides.
            AudioSource voice = Voice(player, loop);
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
            Assert.That(loop ? player.TryPlayLooping(hum, out SfxVoiceHandle play) : player.TryPlay(hum, out play), Is.True);
            Assert.That(!loop || player.Stop(play, 4f * Tick), Is.True);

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
            Assert.That(loop ? player.TryPlayLooping(hum, options, out SfxVoiceHandle play) : player.TryPlay(hum, options, out play), Is.True);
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
            Assert.That(player.TryPlayDrivenLoop(hum, out SfxVoiceHandle loop), Is.True);
            foreach (AudioSource voice in player.GetComponentsInChildren<AudioSource>())
            {
                voice.Stop();
            }

            player.Tick(Tick);
            bool saved = AudioListener.pause;
            try
            {
                AudioListener.pause = true;
                Assert.That(player.TryGetPlaybackTime(ended, out _), Is.False);
                Assert.That(player.TryGetPlaybackTime(loop, out _), Is.False, "a driven loop between passes has no time");
                Assert.That(player.TrySetPaused(ended, true), Is.False);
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
        public void ARandomHistoryReportsEachPlayOnceAndCountsItsHolds(ulong seed)
        {
            const int Steps = 3_000;
            using MadeObjects made = new();
            SfxCue[] shots = { Cue(made, "low", priority: SfxPriority.Low), Cue(made, "medium"), Cue(made, "high", priority: SfxPriority.High) };
            SfxCue hum = Cue(made, "hum", loop: true);
            SfxLibrary library = made.Track(SfxLibrary.Create(new(shots[0], shots[1], shots[2], hum) { VoiceCount = 4, LoopingVoiceLimit = 2 }));
            SfxPlayer player = Player(made, library);
            SfxXoshiro256StarStar random = new(seed);
            List<SfxVoiceHandle> plays = new();
            Dictionary<SfxVoiceHandle, SfxCue> open = new();
            int reported = 0;
            player.VoiceStopped += (play, cue) =>
            {
                Assert.That(open.TryGetValue(play, out SfxCue expected), Is.True, "a play that ended before, or never started");
                Assert.That(cue, Is.SameAs(expected));
                Assert.That(player.IsPlaying(play) || player.Stop(play), Is.False);
                _ = open.Remove(play);
                ++reported;
            };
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
                            open.Add(started, shot);
                        }

                        break;
                    case 4UL:
                    case 5UL:
                        SfxVoiceHandle loop;
                        if (random.NextUInt64() % 2UL == 0UL ? player.TryPlayLooping(hum, out loop) : player.TryPlayDrivenLoop(hum, out loop))
                        {
                            plays.Add(loop);
                            open.Add(loop, hum);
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
                        _ = player.TrySetPaused(any, random.NextUInt64() % 2UL == 0UL);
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
                    case 14UL:
                        _ = player.TrySeekFromStart(any, Tick);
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
            player.Tick(Tick);
            Assert.That(open, Is.Empty);
            Assert.That(reported, Is.EqualTo(plays.Count));
            Assert.That(plays.Count, Is.GreaterThan(Steps / 16));
            Assert.That(player.AnimatedVoiceCount, Is.Zero);
        }

        [Test]
        public void PitchAndVolumeRampsComposeWithPlayerControlsAndHoldWhilePaused()
        {
            using MadeObjects made = new();
            SfxCue hum = Cue(made, "hum", loop: true);
            SfxCue tap = Cue(made, "tap");
            SfxPlayer player = Player(made, SfxLibrary.Create(new(hum, tap) { VoiceCount = 2, LoopingVoiceLimit = 1 }));
            SfxPlayOptions options = SfxPlayOptions.Default.WithVolumeScale(0.5f).WithPitchScale(0.8f);
            Assert.That(player.TryPlayLooping(hum, options, out SfxVoiceHandle loop), Is.True);
            AudioSource voice = Voice(player, loop);
            Assert.That(voice.pitch, Is.EqualTo(0.8f).Within(Tolerance));
            AssertLevel(voice, 0.5f, "initial play options level");

            Assert.That(player.TrySetPitch(loop, float.NaN) || player.TrySetPitch(loop, float.PositiveInfinity) || player.TrySetPitch(loop, float.NegativeInfinity), Is.False);
            Assert.That(player.TrySetPitch(loop, 2f, 4f * Tick, MusicEase.Linear), Is.True);
            Assert.That(player.TrySetVolume(loop, 0.2f, 4f * Tick, MusicEase.Linear), Is.True);
            Assert.That(player.AnimatedVoiceCount, Is.EqualTo(1));

            // Halfway through both ramps: pitchScale = 1.5, scale = 0.6.
            player.Tick(2f * Tick);
            Assert.That(voice.pitch, Is.EqualTo(0.8f * 1.5f).Within(Tolerance));
            AssertLevel(voice, 0.5f * 0.6f, "halfway volume ramp");

            // Player.Pitch and Player.Volume compose with live voice ramps.
            player.Pitch = 0.5f;
            player.Volume = 0.5f;
            Assert.That(voice.pitch, Is.EqualTo(0.8f * 1.5f * 0.5f).Within(Tolerance));
            AssertLevel(voice, 0.5f * 0.6f * 0.5f, "player volume scales active ramp");

            // Paused voice holds both ramps in place.
            Assert.That(player.TrySetPaused(loop, true), Is.True);
            player.Tick(2f * Tick);
            Assert.That(voice.pitch, Is.EqualTo(0.8f * 1.5f * 0.5f).Within(Tolerance));
            AssertLevel(voice, 0.5f * 0.6f * 0.5f, "paused sound holds volume ramp");

            // Retarget halfway from current scale (1.5 -> 0.5 over 2 ticks) and resume.
            Assert.That(player.TrySetPitch(loop, 0.5f, 2f * Tick, MusicEase.Linear), Is.True);
            Assert.That(player.TrySetPaused(loop, false), Is.True);
            player.Tick(Tick);
            Assert.That(voice.pitch, Is.EqualTo(0.8f * 1.0f * 0.5f).Within(Tolerance));
            player.Tick(Tick);
            Assert.That(voice.pitch, Is.EqualTo(0.8f * 0.5f * 0.5f).Within(Tolerance));
            AssertLevel(voice, 0.5f * 0.2f * 0.5f, "volume ramp reached target");
            Assert.That(player.AnimatedVoiceCount, Is.Zero, "finished ramps leave no animated voices");

            // Clamping and immediate reset.
            Assert.That(player.TrySetPitch(loop, 100f), Is.True);
            Assert.That(voice.pitch, Is.EqualTo(0.8f * AudioPitchMath.MaximumPitchScale * 0.5f).Within(Tolerance));
            Assert.That(player.TrySetPitch(loop, 0.001f), Is.True);
            Assert.That(voice.pitch, Is.EqualTo(0.8f * AudioPitchMath.MinimumPitchScale * 0.5f).Within(Tolerance));
            Assert.That(player.Stop(loop), Is.True);
            Assert.That(player.TrySetPitch(loop, 1f), Is.False, "stale handle rejected");

            // Reused voice resets pitch and volume scales to 1.
            player.Pitch = 1f;
            player.Volume = 1f;
            Assert.That(player.TryPlay(tap, out SfxVoiceHandle shot), Is.True);
            Assert.That(Voice(player, shot).pitch, Is.EqualTo(1f).Within(Tolerance));
            AssertLevel(Voice(player, shot), 1f, "next play starts at authored level");

            // Non-linear ease, immediate cancellation, and simultaneous fade-out composition.
            Assert.That(player.TrySetPitch(shot, 2f, 2f * Tick, MusicEase.OutSine), Is.True);
            player.Tick(Tick);
            float easedHalfway = AudioMath.Lerp(1f, 2f, MusicEasing.Evaluate(MusicEase.OutSine, 0.5f));
            Assert.That(Voice(player, shot).pitch, Is.EqualTo(easedHalfway).Within(Tolerance), "non-linear ease applies to pitch ramp");

            // Cancelling mid-ramp with zero, negative, or nonfinite duration applies immediately and stops animating.
            Assert.That(player.TrySetPitch(shot, 1.25f, float.NaN), Is.True);
            Assert.That(Voice(player, shot).pitch, Is.EqualTo(1.25f).Within(Tolerance));
            Assert.That(player.AnimatedVoiceCount, Is.Zero, "immediate pitch update ends ramp animation");

            // Retargeting a running volume ramp to its current scale cancels the ramp cleanly.
            Assert.That(player.TrySetVolume(shot, 0.2f, 4f * Tick, MusicEase.Linear), Is.True);
            player.Tick(2f * Tick);
            AssertLevel(Voice(player, shot), 0.6f, "halfway volume scale");
            Assert.That(player.TrySetVolume(shot, 0.6f, 4f * Tick, MusicEase.Linear), Is.True);
            Assert.That(player.AnimatedVoiceCount, Is.Zero, "retargeting to current value stops volume ramp");

            // Live volume ramp composes with Stop fade-out.
            Assert.That(player.TrySetVolume(shot, 0.2f, 2f * Tick, MusicEase.Linear), Is.True);
            Assert.That(player.Stop(shot, 2f * Tick, MusicEase.Linear), Is.True);
            player.Tick(Tick);
            AssertLevel(Voice(player, shot), 0.4f * 0.5f, "live volume ramp and fade-out compose");
            Assert.That(player.Stop(shot), Is.True);
        }

        [Test]
        public void DelayedPlayRampWaitsForStartAndLaterRampSkipsItsOwnStartFrame()
        {
            using MadeObjects made = new();
            SfxCue tap = Cue(made, "tap");
            SfxPlayer player = Player(made, SfxLibrary.Create(new(tap) { VoiceCount = 2 }));
            int frame = Time.frameCount;
            double start = AudioSettings.dspTime + 600d;

            // Case 1: ramp queued before a scheduled/delayed start waits until startsAt, then advances only elapsed audio time.
            Assert.That(player.TryPlay(tap, SfxPlayOptions.Default.WithStartDspTime(start).WithDelaySeconds(0.5f), out SfxVoiceHandle waiting), Is.True);
            AudioSource waitingVoice = Voice(player, waiting);
            Assert.That(player.TrySetPitch(waiting, 2f, 1f, MusicEase.Linear), Is.True);
            Assert.That(player.TrySetVolume(waiting, 0f, 1f, MusicEase.Linear), Is.True);
            player.Tick(0.25f, unchecked(frame + 1), start + 0.25d);
            Assert.That(waitingVoice.pitch, Is.EqualTo(1f).Within(Tolerance), "pitch ramp waits for delayed start");
            AssertLevel(waitingVoice, 1f, "volume ramp waits for delayed start");
            player.Tick(0.25f, unchecked(frame + 2), start + 0.6d);
            Assert.That(waitingVoice.pitch, Is.EqualTo(1.1f).Within(Tolerance), "pitch ramp counts only time after start");
            AssertLevel(waitingVoice, 0.9f, "volume ramp counts only time after start");
            Assert.That(player.Stop(waiting), Is.True);

            // Case 2: scheduled/delayed play without fade-in starts, then a ramp begins later; same-frame Tick must not advance it.
            Assert.That(player.TryPlay(tap, SfxPlayOptions.Default.WithStartDspTime(start).WithDelaySeconds(0.5f), out SfxVoiceHandle started), Is.True);
            AudioSource startedVoice = Voice(player, started);
            Assert.That(player.AnimatedVoiceCount, Is.Zero, "unanimated delayed play leaves startsAt pending");
            Assert.That(player.TrySetPitch(started, 2f, 1f, MusicEase.Linear), Is.True);
            Assert.That(player.TrySetVolume(started, 0f, 1f, MusicEase.Linear), Is.True);
            player.Tick(0.5f, frame, start + 5d);
            Assert.That(startedVoice.pitch, Is.EqualTo(1f).Within(Tolerance), "same-frame update must not advance new pitch ramp");
            AssertLevel(startedVoice, 1f, "same-frame update must not advance new volume ramp");
            player.Tick(0.5f, unchecked(frame + 1), start + 5.5d);
            Assert.That(startedVoice.pitch, Is.EqualTo(1.5f).Within(Tolerance), "next frame advances pitch ramp");
            AssertLevel(startedVoice, 0.5f, "next frame advances volume ramp");
            Assert.That(player.Stop(started), Is.True);
        }

        [Test]
        public void FollowTargetAttachesSwitchesAndDetachesWithoutCancellingRamps()
        {
            using MadeObjects made = new();
            SfxCue tap = Cue(made, "tap");
            AudioClip clip = made.Track(AudioClip.Create("flat", ClipSamples, 1, ClipRate, stream: false));
            SfxCue flat = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(clip) })));
            SfxPlayer player = Player(made, SfxLibrary.Create(new(tap, flat) { VoiceCount = 2 }));
            Transform first = made.Track(new GameObject("first")).transform;
            Transform second = made.Track(new GameObject("second")).transform;
            first.position = new Vector3(1f, 2f, 3f);
            second.position = new Vector3(4f, 5f, 6f);

            Assert.That(player.TryPlay(flat, out SfxVoiceHandle twoD), Is.True);
            Assert.That(player.TrySetFollowTarget(twoD, first), Is.False, "a 2D cue refuses follow");
            Assert.That(player.TrySetFollowTarget(twoD, null), Is.False, "a 2D cue refuses detaching follow");

            Assert.That(player.TryPlay(tap, out SfxVoiceHandle play), Is.True);
            AudioSource voice = Voice(player, play);
            Assert.That(voice.spatialBlend, Is.Zero);
            Assert.That(player.TrySetPitch(play, 2f, 2f * Tick, MusicEase.Linear), Is.True);
            Assert.That(player.TrySetFollowTarget(play, first), Is.True);
            Assert.That(voice.spatialBlend, Is.EqualTo(1f));
            Assert.That((voice.transform.position - first.position).sqrMagnitude, Is.LessThan(Tolerance));

            first.position = new Vector3(2f, 2f, 3f);
            player.Tick(Tick);
            Assert.That((voice.transform.position - first.position).sqrMagnitude, Is.LessThan(Tolerance));
            Assert.That(voice.pitch, Is.EqualTo(1.5f).Within(Tolerance));

            // Detaching with null keeps the active pitch ramp running and leaves the voice in place.
            Assert.That(player.TrySetFollowTarget(play, null), Is.True);
            first.position = new Vector3(9f, 9f, 9f);
            player.Tick(Tick);
            Assert.That((voice.transform.position - new Vector3(2f, 2f, 3f)).sqrMagnitude, Is.LessThan(Tolerance));
            Assert.That(voice.pitch, Is.EqualTo(2f).Within(Tolerance), "detaching follow did not cancel pitch ramp");
            Assert.That(player.AnimatedVoiceCount, Is.Zero);

            // Re-attaching switches to a new target and moves immediately; a rejected non-finite position leaves follow intact.
            Assert.That(player.TrySetFollowTarget(play, second), Is.True);
            Assert.That((voice.transform.position - second.position).sqrMagnitude, Is.LessThan(Tolerance));
            Assert.That(player.TrySetPosition(play, new Vector3(float.NaN, 0f, 0f)), Is.False, "non-finite position rejected");
            second.position = new Vector3(7f, 8f, 9f);
            player.Tick(Tick);
            Assert.That((voice.transform.position - second.position).sqrMagnitude, Is.LessThan(Tolerance), "existing follow target stays active");

            // Destroyed target detaches cleanly, leaving the voice where it is.
            Transform ephemeral = made.Track(new GameObject("ephemeral")).transform;
            ephemeral.position = new Vector3(10f, 0f, 0f);
            Assert.That(player.TrySetFollowTarget(play, ephemeral), Is.True);
            made.DestroyNow(ephemeral.gameObject);
            Assert.That(player.TrySetFollowTarget(play, ephemeral), Is.True, "destroyed target detaches like null");
            Assert.That(player.AnimatedVoiceCount, Is.Zero, "detaching with destroyed target ends animation");
            Assert.That((voice.transform.position - new Vector3(10f, 0f, 0f)).sqrMagnitude, Is.LessThan(Tolerance));

            Assert.That(player.Stop(play), Is.True);
            Assert.That(player.TrySetFollowTarget(play, first), Is.False, "stale handle rejected");
        }

        [Test]
        public void LiveLowPassAndDspParametersApplyAcrossShapesAndResetOnReuse()
        {
            using MadeObjects made = new();
            DspFilterAsset cueFilter = made.Track(DspFilterAsset.Create(new DspFilterOptions { FrequencyHz = 2_000f, Quality = 0.7071f }));
            DspFilterAsset playFilter = made.Track(DspFilterAsset.Create(new DspFilterOptions { FrequencyHz = 3_000f, Quality = 0.7071f }));
            DspChainAsset cueChain = made.Track(DspChainAsset.Create(new(cueFilter)));
            DspChainAsset playChain = made.Track(DspChainAsset.Create(new(playFilter)));
            DspFilterAsset branchFilter = made.Track(DspFilterAsset.Create(new DspFilterOptions { FrequencyHz = 1_500f, Quality = 0.7071f }));
            DspChainAsset branch = made.Track(DspChainAsset.Create(new(branchFilter)));
            DspGraphAsset graph = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[] { new DspGraphNode("in", null), new DspGraphNode("branch", branch), new DspGraphNode("out", null) },
                        Edges = new[] { new DspGraphEdge("in", "branch"), new DspGraphEdge("branch", "out") },
                        InputNode = "in",
                        OutputNode = "out",
                    }
                )
            );
            AudioClip clip = made.Track(AudioClip.Create("dsp", ClipSamples, 1, ClipRate, stream: false));
            SfxCue cue = made.Track(
                SfxCue.Create(
                    new SfxCueOptions(new[] { new SfxVariant(clip) })
                    {
                        MinimumIntervalSeconds = 0f,
                        Chain = cueChain,
                        Graph = graph,
                    }
                )
            );
            SfxPlayer player = Player(made, SfxLibrary.Create(new(cue) { VoiceCount = 1 }));
            Assert.That(player.Warm(playChain, 1), Is.True);

            // Verify TrySetLowPass actually filters audio, clamps, glides without click, bypasses at 0, and resets on reuse.
            AudioClip rawClip = made.Track(AudioClip.Create("raw", ClipSamples, 1, ClipRate, stream: false));
            SfxCue rawCue = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(rawClip) }) { MinimumIntervalSeconds = 0f }));
            SfxPlayer lowPassPlayer = Player(made, SfxLibrary.Create(new(rawCue) { VoiceCount = 1 }));
            Assert.That(lowPassPlayer.TryPlay(rawCue, out SfxVoiceHandle lpFirst), Is.True);
            AudioFilterHost lpHost = Voice(lowPassPlayer, lpFirst).GetComponent<AudioFilterHost>();

            Assert.That(
                lowPassPlayer.TrySetLowPass(lpFirst, float.NaN) || lowPassPlayer.TrySetLowPass(lpFirst, -100f) || lowPassPlayer.TrySetLowPass(lpFirst, float.PositiveInfinity),
                Is.False
            );

            // At 800 Hz, a Nyquist (+1/-1) buffer is strongly attenuated while DC passes and charges filter state.
            Assert.That(lowPassPlayer.TrySetLowPass(lpFirst, 800f), Is.True);
            float[] nyquist = new float[64];
            int nyquistLength = nyquist.Length;
            for (int index = 0; index < nyquistLength; ++index)
            {
                nyquist[index] = (index & 1) == 0 ? 1f : -1f;
            }
            lpHost.ProcessBuffer(nyquist, 1);
            Assert.That(Math.Abs(nyquist[63]), Is.LessThan(0.25f), "live low-pass attenuates high frequencies");

            // Charge DC state, glide to 1,200 Hz without resetting, then verify tail stays non-zero.
            float[] dc = new float[64];
            int dcLength = dc.Length;
            for (int index = 0; index < dcLength; ++index)
            {
                dc[index] = 1f;
            }
            lpHost.ProcessBuffer(dc, 1);
            Assert.That(lowPassPlayer.TrySetLowPass(lpFirst, 1_200f), Is.True);
            float[] glideTail = new float[8];
            lpHost.ProcessBuffer(glideTail, 1);
            Assert.That(glideTail[0], Is.GreaterThan(0.3f), "live cutoff update preserves filter state");

            // Clamping below minimum and above maximum updates CueLowPassHertz; 0 Hz bypasses dry.
            Assert.That(lowPassPlayer.TrySetLowPass(lpFirst, 100f), Is.True);
            Assert.That(lpHost.CueLowPassHertz, Is.EqualTo(SfxVariation.LowestLowPassHertz).Within(Tolerance));
            Assert.That(lowPassPlayer.TrySetLowPass(lpFirst, 50_000f), Is.True);
            Assert.That(lpHost.CueLowPassHertz, Is.EqualTo(SfxVariation.HighestLowPassHertz).Within(Tolerance));
            Assert.That(lowPassPlayer.TrySetLowPass(lpFirst, 50_000f), Is.True, "unchanged positive cutoff succeeds as a no-op");
            Assert.That(lowPassPlayer.TrySetLowPass(lpFirst, 0f), Is.True);
            Assert.That(lpHost.CueLowPassHertz, Is.Zero);
            float[] bypassed = { 1f, -1f, 0.5f, -0.5f };
            lpHost.ProcessBuffer(bypassed, 1);
            Assert.That(bypassed, Is.EqualTo(new[] { 1f, -1f, 0.5f, -0.5f }), "zero cutoff bypasses dry");

            // Leave live low-pass active on stop, then reuse the voice and confirm authored dry (0 Hz) returns.
            Assert.That(lowPassPlayer.TrySetLowPass(lpFirst, 800f), Is.True);
            Assert.That(lowPassPlayer.Stop(lpFirst), Is.True);
            Assert.That(lowPassPlayer.TryPlay(rawCue, out SfxVoiceHandle lpSecond), Is.True);
            float[] reusedDry = { 1f, -1f, 0.5f, -0.5f };
            lpHost.ProcessBuffer(reusedDry, 1);
            Assert.That(reusedDry, Is.EqualTo(new[] { 1f, -1f, 0.5f, -0.5f }), "reused voice restores authored bypass");
            Assert.That(lowPassPlayer.Stop(lpSecond), Is.True);

            SfxPlayOptions appended = SfxPlayOptions.Default.WithChain(playChain).WithChainMode(SfxDspOverrideMode.AppendAfterCue);
            Assert.That(player.TryPlay(cue, appended, out SfxVoiceHandle first), Is.True);
            AudioFilterHost host = Voice(player, first).GetComponent<AudioFilterHost>();

            Assert.That(player.TrySetDspParameter(first, "frequencyHz", 900f), Is.True);
            host.ProcessBuffer(new float[64], 1);
            Assert.That(host.LivePlayChain.TryGetParameter(0, "frequencyHz", out float playHzByKey), Is.True);
            Assert.That(playHzByKey, Is.EqualTo(900f).Within(Tolerance), "key-based DSP update also reaches appended play chain");
            Assert.That(player.TrySetDspParameter(first, 0, "quality", 1.5f), Is.True);
            Assert.That(player.TrySetDspParameter(first, 1, "frequencyHz", 1_100f), Is.True, "effect index continues into appended play chain");
            Assert.That(player.TrySetDspParameter(first, 2, "frequencyHz", 1_100f), Is.False);
            Assert.That(player.TrySetDspParameter(first, -1, "frequencyHz", 1_100f), Is.False);
            Assert.That(player.TrySetDspParameter(first, "frequencyHz", float.NaN), Is.False);

            DspParameterAddress branchFreq = new("branch", "frequencyHz", 0);
            Assert.That(player.TrySetGraphParameter(first, branchFreq, 600f), Is.True);
            Assert.That(player.TrySetGraphParameter(first, new("missing", "frequencyHz"), 600f), Is.False);
            Assert.That(player.TrySetGraphParameter(first, branchFreq, float.NaN), Is.False);

            int maxChannels = 2 <= host.ChannelCount ? 2 : 1;
            for (int channels = 1; channels <= maxChannels; ++channels)
            {
                host.ProcessBuffer(new float[64 * channels], channels);
                DspChain chain = host.LiveChain;
                DspChain insert = host.LivePlayChain;
                DspGraph runningGraph = host.LiveGraph;
                Assert.That(chain.TryGetParameter(0, "frequencyHz", out float chainHz), Is.True);
                Assert.That(chainHz, Is.EqualTo(900f).Within(Tolerance));
                Assert.That(chain.TryGetParameter(0, "quality", out float chainQ), Is.True);
                Assert.That(chainQ, Is.EqualTo(1.5f).Within(Tolerance));
                Assert.That(insert.TryGetParameter(0, "frequencyHz", out float playHz), Is.True);
                Assert.That(playHz, Is.EqualTo(1_100f).Within(Tolerance));
                Assert.That(runningGraph.TryFindNode("branch", out int node), Is.True);
                Assert.That(runningGraph.TryGetChain(node, out DspChain graphChain), Is.True);
                Assert.That(graphChain.TryGetParameter(0, "frequencyHz", out float graphHz), Is.True);
                Assert.That(graphHz, Is.EqualTo(600f).Within(Tolerance));
            }

            Assert.That(player.Stop(first), Is.True);
            Assert.That(
                player.TrySetLowPass(first, 900f) || player.TrySetDspParameter(first, "frequencyHz", 900f) || player.TrySetGraphParameter(first, branchFreq, 600f),
                Is.False
            );

            // Reusing the same voice restores authored DSP values in every shape, and the stale handle cannot mutate the new play.
            Assert.That(player.TryPlay(cue, appended, out SfxVoiceHandle second), Is.True);
            Assert.That(
                player.TrySetLowPass(first, 500f)
                    || player.TrySetDspParameter(first, "frequencyHz", 500f)
                    || player.TrySetDspParameter(first, 0, "quality", 2f)
                    || player.TrySetGraphParameter(first, branchFreq, 500f),
                Is.False,
                "stale handle cannot mutate DSP or low-pass of the new play on the same voice"
            );
            for (int channels = 1; channels <= maxChannels; ++channels)
            {
                host.ProcessBuffer(new float[64 * channels], channels);
                DspChain chain = host.LiveChain;
                DspChain insert = host.LivePlayChain;
                DspGraph runningGraph = host.LiveGraph;
                Assert.That(chain.TryGetParameter(0, "frequencyHz", out float chainHz), Is.True);
                Assert.That(chainHz, Is.EqualTo(2_000f).Within(Tolerance));
                Assert.That(chain.TryGetParameter(0, "quality", out float chainQ), Is.True);
                Assert.That(chainQ, Is.EqualTo(0.7071f).Within(0.001f));
                Assert.That(insert.TryGetParameter(0, "frequencyHz", out float playHz), Is.True);
                Assert.That(playHz, Is.EqualTo(3_000f).Within(Tolerance));
                Assert.That(runningGraph.TryFindNode("branch", out int node), Is.True);
                Assert.That(runningGraph.TryGetChain(node, out DspChain graphChain), Is.True);
                Assert.That(graphChain.TryGetParameter(0, "frequencyHz", out float graphHz), Is.True);
                Assert.That(graphHz, Is.EqualTo(1_500f).Within(Tolerance));
            }
            Assert.That(player.Stop(second), Is.True);

            // TrySetDspParameter leaves BusChain untouched and reaches an AppendAfterCue chain when the cue has no Chain.
            DspFilterAsset busFilter = made.Track(DspFilterAsset.Create(new DspFilterOptions { FrequencyHz = 4_000f, Quality = 0.7071f }));
            DspChainAsset busChain = made.Track(DspChainAsset.Create(new(busFilter)));
            SfxCue plainCue = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(rawClip) }) { MinimumIntervalSeconds = 0f }));
            SfxPlayer busPlayer = Player(made, SfxLibrary.Create(new(plainCue) { VoiceCount = 1 }));
            busPlayer.BusChain = busChain;
            Assert.That(busPlayer.Warm(playChain, 1), Is.True);
            Assert.That(busPlayer.TryPlay(plainCue, appended, out SfxVoiceHandle onlyPlayChain), Is.True);
            AudioFilterHost busHost = Voice(busPlayer, onlyPlayChain).GetComponent<AudioFilterHost>();
            Assert.That(busPlayer.TrySetDspParameter(onlyPlayChain, 0, "frequencyHz", 1_300f), Is.True, "index 0 targets appended play chain when cue has no chain");
            busHost.ProcessBuffer(new float[64], 1);
            Assert.That(busHost.LivePlayChain.TryGetParameter(0, "frequencyHz", out float onlyPlayHz), Is.True);
            Assert.That(onlyPlayHz, Is.EqualTo(1_300f).Within(Tolerance));
            Assert.That(busHost.LiveBusChain.TryGetParameter(0, "frequencyHz", out float busHz), Is.True);
            Assert.That(busHz, Is.EqualTo(4_000f).Within(Tolerance), "voice DSP control never mutates player bus chain");
            Assert.That(busPlayer.Stop(onlyPlayChain), Is.True);
        }

        [Test]
        public void RepeatedRampedCallsKeepEaseProgressAndRespectPausesAndFadeIn()
        {
            using MadeObjects made = new();
            SfxCue normal = Cue(made, "normal", loop: true);
            AudioClip clip = made.Track(AudioClip.Create("ignores", ClipSamples, 1, ClipRate, stream: false));
            SfxCue ignoresPause = made.Track(
                SfxCue.Create(
                    new SfxCueOptions(new[] { new SfxVariant(clip) })
                    {
                        Loop = true,
                        IgnoresListenerPause = true,
                        Volume = CueVolume,
                    }
                )
            );
            SfxPlayer player = Player(made, SfxLibrary.Create(new(normal, ignoresPause) { VoiceCount = 2, LoopingVoiceLimit = 2 }));
            SfxPlayOptions fadeIn = SfxPlayOptions.Default.WithFadeInSeconds(4f * Tick).WithFadeInEase(MusicEase.Linear);
            Assert.That(player.TryPlayLooping(normal, fadeIn, out SfxVoiceHandle loop), Is.True);
            AudioSource voice = Voice(player, loop);
            int frame = Time.frameCount;
            double now = AudioSettings.dspTime;

            Assert.That(player.TrySetPitch(loop, 2f, 4f * Tick, MusicEase.InQuad), Is.True);
            Assert.That(player.TrySetVolume(loop, 0.2f, 4f * Tick, MusicEase.InQuad), Is.True);
            player.Tick(Tick, frame, now);
            Assert.That(voice.pitch, Is.EqualTo(1f).Within(Tolerance), "initial start frame does not advance");

            // Calling TrySetPitch / TrySetVolume again each frame with the same target preserves InQuad progress.
            for (int step = 1; step <= 2; ++step)
            {
                Assert.That(player.TrySetPitch(loop, 2f, 4f * Tick, MusicEase.InQuad), Is.True);
                Assert.That(player.TrySetVolume(loop, 0.2f, 4f * Tick, MusicEase.InQuad), Is.True);
                player.Tick(Tick, unchecked(frame + step), now);
                float eased = MusicEasing.Evaluate(MusicEase.InQuad, step * 0.25f);
                float expectedPitch = AudioMath.Lerp(1f, 2f, eased);
                float expectedScale = AudioMath.Lerp(1f, 0.2f, eased);
                float expectedFade = step * 0.25f;
                Assert.That(voice.pitch, Is.EqualTo(expectedPitch).Within(Tolerance), $"InQuad pitch step {step}");
                AssertLevel(voice, expectedScale * expectedFade, $"InQuad volume ramp composed with fade-in step {step}");
            }

            // Player.Paused holds both ramps.
            float heldPitch = voice.pitch;
            float heldVolume = voice.volume;
            player.Paused = true;
            player.Tick(Tick, unchecked(frame + 3), now);
            Assert.That(voice.pitch, Is.EqualTo(heldPitch).Within(Tolerance), "player pause holds pitch ramp");
            Assert.That(voice.volume, Is.EqualTo(heldVolume).Within(Tolerance), "player pause holds volume ramp");
            player.Paused = false;

            // AudioListener.pause holds normal cue ramps while IgnoresListenerPause cue ramps advance.
            Assert.That(player.TryPlayLooping(ignoresPause, out SfxVoiceHandle unpaused), Is.True);
            Assert.That(player.TrySetPitch(unpaused, 2f, 2f * Tick, MusicEase.Linear), Is.True);
            bool savedListenerPause = AudioListener.pause;
            try
            {
                AudioListener.pause = true;
                player.Tick(Tick, unchecked(frame + 4), now);
                Assert.That(voice.pitch, Is.EqualTo(heldPitch).Within(Tolerance), "listener pause holds normal cue ramp");
                Assert.That(Voice(player, unpaused).pitch, Is.EqualTo(1.5f).Within(Tolerance), "IgnoresListenerPause cue ramp advances");
            }
            finally
            {
                AudioListener.pause = savedListenerPause;
            }

            Assert.That(player.Stop(loop), Is.True);
            Assert.That(player.Stop(unpaused), Is.True);
        }

        [Test]
        public void CentredFollowTargetAndDrivenLoopRestartPreserveLiveRtpc()
        {
            using MadeObjects made = new();
            AudioListener listener = made.Track(new GameObject("listener")).AddComponent<AudioListener>();
            listener.transform.position = Vector3.zero;

            DspFilterAsset filter = made.Track(DspFilterAsset.Create(new DspFilterOptions { FrequencyHz = 2_000f, Quality = 0.7071f }));
            DspChainAsset chain = made.Track(DspChainAsset.Create(new(filter)));
            AudioClip clip = made.Track(AudioClip.Create("centred", ClipSamples, 1, ClipRate, stream: false));
            SfxCue cue = made.Track(
                SfxCue.Create(
                    new SfxCueOptions(new[] { new SfxVariant(clip) })
                    {
                        Loop = true,
                        SpatialBlend = 1f,
                        HeardCentred = true,
                        MinimumIntervalSeconds = 0f,
                        Volume = CueVolume,
                        Chain = chain,
                    }
                )
            );
            SfxPlayer player = Player(made, SfxLibrary.Create(new(cue) { VoiceCount = 1, LoopingVoiceLimit = 1 }));
            player.Listener = listener;
            Transform target = made.Track(new GameObject("target")).transform;
            target.position = new Vector3(3f, 0f, 4f);

            Assert.That(player.TryPlayDrivenLoop(cue, out SfxVoiceHandle driven), Is.True);
            AudioSource voice = Voice(player, driven);
            AudioFilterHost host = voice.GetComponent<AudioFilterHost>();

            Assert.That(player.TrySetFollowTarget(driven, target), Is.True);
            Assert.That((voice.transform.position - new Vector3(0f, 0f, 5f)).sqrMagnitude, Is.LessThan(Tolerance), "centred follow places straight ahead at target distance");
            Assert.That(player.TrySetPitch(driven, 2f, 2f * Tick, MusicEase.Linear), Is.True);
            Assert.That(player.TrySetVolume(driven, 0.2f, 2f * Tick, MusicEase.Linear), Is.True);
            Assert.That(player.TrySetLowPass(driven, 900f), Is.True);
            Assert.That(player.TrySetDspParameter(driven, "frequencyHz", 750f), Is.True);

            // Charge low-pass DC state and advance ramps halfway.
            float[] dc = new float[64];
            int dcLength = dc.Length;
            for (int index = 0; index < dcLength; ++index)
            {
                dc[index] = 1f;
            }
            host.ProcessBuffer(dc, 1);
            player.Tick(Tick);
            Assert.That(voice.pitch, Is.EqualTo(1.5f).Within(Tolerance));
            AssertLevel(voice, 0.6f, "halfway volume ramp before restart");

            // RestartLoop keeps live ramps, follow, low-pass cutoff, and DSP parameter while resetting filter history.
            target.position = new Vector3(0f, 0f, 10f);
            Assert.That(player.RestartLoop(driven), Is.True);
            float[] silence = new float[8];
            host.ProcessBuffer(silence, 1);
            Assert.That(silence, Is.All.Zero, "RestartLoop resets low-pass filter history");
            Assert.That(host.CueLowPassHertz, Is.EqualTo(900f).Within(Tolerance), "RestartLoop keeps live low-pass cutoff");
            Assert.That(host.LiveChain.TryGetParameter(0, "frequencyHz", out float restartedHz), Is.True);
            Assert.That(restartedHz, Is.EqualTo(750f).Within(Tolerance), "RestartLoop keeps live DSP parameter");

            player.Tick(Tick);
            Assert.That((voice.transform.position - new Vector3(0f, 0f, 10f)).sqrMagnitude, Is.LessThan(Tolerance), "RestartLoop keeps centred follow target");
            Assert.That(voice.pitch, Is.EqualTo(2f).Within(Tolerance), "RestartLoop carries on pitch ramp");
            AssertLevel(voice, 0.2f, "RestartLoop carries on volume ramp");
            Assert.That(player.Stop(driven), Is.True);
        }

        [TestCase(11UL)]
        [TestCase(12UL)]
        [TestCase(13UL)]
        public void ARandomLiveRtpcHistoryMaintainsInvariantsAndResetsOnReuse(ulong seed)
        {
            const int Steps = 2_000;
            using MadeObjects made = new();
            DspFilterAsset filter = made.Track(DspFilterAsset.Create(new DspFilterOptions { FrequencyHz = 2_000f, Quality = 0.7071f }));
            DspChainAsset chain = made.Track(DspChainAsset.Create(new(filter)));
            DspChainAsset branch = made.Track(DspChainAsset.Create(new(made.Track(DspFilterAsset.Create(new DspFilterOptions { FrequencyHz = 1_500f, Quality = 0.7071f })))));
            DspGraphAsset graph = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[] { new DspGraphNode("in", null), new DspGraphNode("branch", branch), new DspGraphNode("out", null) },
                        Edges = new[] { new DspGraphEdge("in", "branch"), new DspGraphEdge("branch", "out") },
                        InputNode = "in",
                        OutputNode = "out",
                    }
                )
            );
            AudioClip clip = made.Track(AudioClip.Create("rtpc", ClipSamples, 1, ClipRate, stream: false));
            SfxCue shot = made.Track(
                SfxCue.Create(
                    new SfxCueOptions(new[] { new SfxVariant(clip) })
                    {
                        MinimumIntervalSeconds = 0f,
                        SpatialBlend = 1f,
                        Volume = CueVolume,
                        Chain = chain,
                        Graph = graph,
                    }
                )
            );
            SfxCue loopCue = made.Track(
                SfxCue.Create(
                    new SfxCueOptions(new[] { new SfxVariant(clip) })
                    {
                        Loop = true,
                        MinimumIntervalSeconds = 0f,
                        SpatialBlend = 1f,
                        Chain = chain,
                        Graph = graph,
                    }
                )
            );
            SfxPlayer player = Player(made, SfxLibrary.Create(new(shot, loopCue) { VoiceCount = 3, LoopingVoiceLimit = 2 }));
            Transform targetA = made.Track(new GameObject("targetA")).transform;
            Transform targetB = made.Track(new GameObject("targetB")).transform;
            targetA.position = new Vector3(1f, 2f, 3f);
            targetB.position = new Vector3(-2f, 4f, 1f);
            DspParameterAddress branchFreq = new("branch", "frequencyHz", 0);
            SfxXoshiro256StarStar random = new(seed);
            List<SfxVoiceHandle> plays = new();
            Dictionary<SfxVoiceHandle, SfxCue> open = new();
            int reported = 0;
            player.VoiceStopped += (play, cue) =>
            {
                Assert.That(open.TryGetValue(play, out SfxCue expected), Is.True);
                Assert.That(cue, Is.SameAs(expected));
                _ = open.Remove(play);
                ++reported;
            };

            for (int step = 0; step < Steps; ++step)
            {
                SfxVoiceHandle any = plays.Count == 0 ? SfxVoiceHandle.Invalid : plays[(int)(random.NextUInt64() % (ulong)Math.Min(plays.Count, 5)) + Math.Max(0, plays.Count - 5)];
                float ramp = random.NextUInt64() % 2UL == 0UL ? 0f : Tick * (1UL + (random.NextUInt64() % 4UL));
                switch (random.NextUInt64() % 14UL)
                {
                    case 0UL:
                    case 1UL:
                        if (player.TryPlay(shot, SfxPlayOptions.Default.WithFadeInSeconds(ramp), out SfxVoiceHandle started))
                        {
                            plays.Add(started);
                            open.Add(started, shot);
                        }
                        break;
                    case 2UL:
                        SfxVoiceHandle loop;
                        if (random.NextUInt64() % 2UL == 0UL ? player.TryPlayLooping(loopCue, out loop) : player.TryPlayDrivenLoop(loopCue, out loop))
                        {
                            plays.Add(loop);
                            open.Add(loop, loopCue);
                        }
                        break;
                    case 3UL:
                        float pitchScale = 0.25f + (0.25f * (random.NextUInt64() % 10UL));
                        _ = player.TrySetPitch(any, pitchScale, ramp, (random.NextUInt64() & 1UL) == 0UL ? MusicEase.Linear : MusicEase.OutSine);
                        break;
                    case 4UL:
                        float volumeScale = 0.1f * (random.NextUInt64() % 11UL);
                        _ = player.TrySetVolume(any, volumeScale, ramp, (random.NextUInt64() & 1UL) == 0UL ? MusicEase.Linear : MusicEase.InOutSine);
                        break;
                    case 5UL:
                        ulong targetChoice = random.NextUInt64() % 3UL;
                        Transform chosen =
                            targetChoice == 0UL ? null
                            : targetChoice == 1UL ? targetA
                            : targetB;
                        _ = player.TrySetFollowTarget(any, chosen);
                        break;
                    case 6UL:
                        _ = player.TrySetPosition(any, new Vector3((float)(step % 7), 0f, 1f));
                        break;
                    case 7UL:
                        float cutoff = (random.NextUInt64() % 3UL) == 0UL ? 0f : 600f + (200f * (random.NextUInt64() % 10UL));
                        _ = player.TrySetLowPass(any, cutoff);
                        break;
                    case 8UL:
                        _ = player.TrySetDspParameter(any, "frequencyHz", 700f + (100f * (random.NextUInt64() % 8UL)));
                        _ = player.TrySetDspParameter(any, 0, "quality", 0.7f + (0.1f * (random.NextUInt64() % 6UL)));
                        break;
                    case 9UL:
                        _ = player.TrySetGraphParameter(any, branchFreq, 500f + (100f * (random.NextUInt64() % 8UL)));
                        break;
                    case 10UL:
                        _ = player.TrySetPaused(any, (random.NextUInt64() & 1UL) == 0UL);
                        break;
                    case 11UL:
                        _ = player.Stop(any, ramp);
                        break;
                    case 12UL:
                        _ = player.RestartLoop(any);
                        break;
                    default:
                        targetA.position = new Vector3((float)(step % 11), 1f, 0f);
                        player.Tick(Tick);
                        break;
                }

                Assert.That(player.AnimatedVoiceCount, Is.InRange(0, player.VoiceCount), $"step {step}");
                Assert.That(player.HeldVoiceCount, Is.InRange(0, 2), $"step {step}");
            }

            player.Paused = false;
            player.StopAll();
            player.Tick(Tick);
            Assert.That(open, Is.Empty);
            Assert.That(reported, Is.EqualTo(plays.Count));
            Assert.That(player.AnimatedVoiceCount, Is.Zero);

            // Reusing a voice after a randomized RTPC history starts from clean authored defaults.
            Assert.That(player.TryPlay(shot, out SfxVoiceHandle fresh), Is.True);
            AudioSource voice = Voice(player, fresh);
            AudioFilterHost host = voice.GetComponent<AudioFilterHost>();
            Assert.That(voice.pitch, Is.EqualTo(1f).Within(Tolerance));
            AssertLevel(voice, 1f, "reused voice starts at authored gain");
            host.ProcessBuffer(new float[64], 1);
            Assert.That(host.LiveChain.TryGetParameter(0, "frequencyHz", out float chainHz), Is.True);
            Assert.That(chainHz, Is.EqualTo(2_000f).Within(Tolerance));
            Assert.That(host.LiveGraph.TryFindNode("branch", out int node), Is.True);
            Assert.That(host.LiveGraph.TryGetChain(node, out DspChain graphChain), Is.True);
            Assert.That(graphChain.TryGetParameter(0, "frequencyHz", out float graphHz), Is.True);
            Assert.That(graphHz, Is.EqualTo(1_500f).Within(Tolerance));
            Assert.That(player.Stop(fresh), Is.True);
        }

        [Test]
        public void ConfigurationResetRecoversContinuousAndPausedLoopsAndReportsEndedOneShot()
        {
            using MadeObjects made = new();
            SfxCue loopCue = Cue(made, "hum", loop: true);
            SfxCue shotCue = Cue(made, "tap", loop: false);
            SfxPlayer player = Player(made, SfxLibrary.Create(new(loopCue, shotCue) { VoiceCount = 4, LoopingVoiceLimit = 3 }));

            List<SfxVoiceHandle> ended = new();
            player.VoiceStopped += (handle, _) => ended.Add(handle);

            Assert.That(player.TryPlayLooping(loopCue, out SfxVoiceHandle cont), Is.True);
            Assert.That(player.TryPlayLooping(loopCue, out SfxVoiceHandle paused), Is.True);
            Assert.That(player.TryPlayDrivenLoop(loopCue, out SfxVoiceHandle driven), Is.True);
            Assert.That(player.TryPlay(shotCue, out SfxVoiceHandle shot), Is.True);

            AudioSource contSource = Voice(player, cont);
            AudioSource pausedSource = Voice(player, paused);
            AudioSource drivenSource = Voice(player, driven);
            AudioSource shotSource = Voice(player, shot);

            contSource.timeSamples = 16_000;
            pausedSource.timeSamples = 24_000;
            player.Tick(Tick);
            Assert.That(player.TrySetPaused(paused, true), Is.True);

            // Simulate Unity's AudioSettings.Reset stopping every source and zeroing timeSamples.
            contSource.Stop();
            contSource.timeSamples = 0;
            pausedSource.Stop();
            pausedSource.timeSamples = 0;
            drivenSource.Stop();
            drivenSource.timeSamples = 0;
            shotSource.Stop();
            shotSource.timeSamples = 0;

            player.OnAudioConfigurationChanged(deviceChanged: false);
            player.Tick(Tick);

            Assert.That(player.IsLoopHeld(cont), Is.True, "continuous loop stays held");
            Assert.That(contSource.isPlaying, Is.True, "continuous loop restarts playing");
            Assert.That(contSource.timeSamples, Is.EqualTo(16_000), "continuous loop resumes at its last observed sample");

            Assert.That(player.IsLoopHeld(paused), Is.True, "paused loop stays held");
            Assert.That(pausedSource.isPlaying, Is.False, "paused loop stays paused");
            Assert.That(pausedSource.timeSamples, Is.EqualTo(24_000), "paused loop keeps its paused sample");
            Assert.That(player.TrySetPaused(paused, false), Is.True);
            Assert.That(pausedSource.isPlaying, Is.True, "unpausing after reset resumes the paused loop");

            Assert.That(player.IsLoopHeld(driven), Is.True, "driven loop stays held for its next RestartLoop");
            Assert.That(drivenSource.isPlaying, Is.False, "idle driven loop is not auto-started");
            Assert.That(player.RestartLoop(driven), Is.True);
            Assert.That(drivenSource.isPlaying, Is.True);

            Assert.That(player.IsPlaying(shot), Is.False, "stopped one-shot ends cleanly");
            Assert.That(ended, Is.EqualTo(new[] { shot }), "only the one-shot is reported");

            // A continuous loop whose clip disappeared during reset ends with VoiceStopped.
            contSource.Stop();
            contSource.clip = null;
            player.OnAudioConfigurationChanged(deviceChanged: false);
            player.Tick(Tick);
            Assert.That(player.IsLoopHeld(cont), Is.False);
            Assert.That(ended, Is.EqualTo(new[] { shot, cont }));

            player.StopAll();
        }

        [Test]
        public void ConfigurationResetRecoveredPausedOneShotEndsCleanlyAtRestAndScheduledStartUsesDspClock()
        {
            using MadeObjects made = new();
            SfxCue shotCue = Cue(made, "tap", loop: false);
            SfxCue loopCue = Cue(made, "hum", loop: true);
            SfxPlayer player = Player(made, SfxLibrary.Create(new(shotCue, loopCue) { VoiceCount = 3, LoopingVoiceLimit = 1 }));

            List<SfxVoiceHandle> ended = new();
            player.VoiceStopped += (handle, _) => ended.Add(handle);

            // 1. Paused one-shot recovered after reset updates origin to resumeSamples so finishing at that playhead retires it.
            Assert.That(player.TryPlay(shotCue, out SfxVoiceHandle pausedShot), Is.True);
            AudioSource pausedSource = Voice(player, pausedShot);
            pausedSource.timeSamples = 12_000;
            Assert.That(player.TrySetPaused(pausedShot, true), Is.True);

            pausedSource.Stop();
            pausedSource.timeSamples = 0;
            player.OnAudioConfigurationChanged(deviceChanged: false);
            Assert.That(pausedSource.isPlaying, Is.False);
            Assert.That(pausedSource.timeSamples, Is.EqualTo(12_000));

            Assert.That(player.TrySetPaused(pausedShot, false), Is.True);
            Assert.That(pausedSource.isPlaying, Is.True);

            // Simulate Unity finishing the one-shot and returning timeSamples to the resume position written before Play().
            pausedSource.Stop();
            pausedSource.timeSamples = 12_000;
            player.Tick(Tick);
            Assert.That(player.IsPlaying(pausedShot), Is.False, "recovered paused one-shot finishes cleanly when resting at its resume sample");
            Assert.That(ended, Is.EqualTo(new[] { pausedShot }), "VoiceStopped fires once for the finished recovered one-shot");

            // 2. Driven loop paused mid-pass keeps its TryGetPlaybackTime across reset, and reports between-pass rest once unpaused and finished.
            Assert.That(player.TryPlayDrivenLoop(loopCue, out SfxVoiceHandle driven), Is.True);
            AudioSource drivenSource = Voice(player, driven);
            drivenSource.timeSamples = 16_000;
            Assert.That(player.TrySetPaused(driven, true), Is.True);
            Assert.That(player.TryGetPlaybackTime(driven, out float beforeDriven), Is.True);

            drivenSource.Stop();
            drivenSource.timeSamples = 0;
            player.OnAudioConfigurationChanged(deviceChanged: false);
            drivenSource.Stop();
            drivenSource.timeSamples = 0;
            player.OnAudioConfigurationChanged(deviceChanged: false);
            Assert.That(drivenSource.isPlaying, Is.False);
            Assert.That(drivenSource.timeSamples, Is.EqualTo(16_000));
            Assert.That(player.TryGetPlaybackTime(driven, out float afterDriven), Is.True, "paused mid-pass driven loop keeps its playback time across repeated resets");
            Assert.That(afterDriven, Is.EqualTo(beforeDriven).Within(1e-4f));

            Assert.That(player.TrySetPaused(driven, false), Is.True);
            drivenSource.Stop();
            drivenSource.timeSamples = 16_000;
            Assert.That(player.TryGetPlaybackTime(driven, out _), Is.False, "recovered driven loop reads as between passes after its pass finishes");

            // 3. Scheduled voice waiting while AudioListener.pause is true keeps its DSP-clock start time across reset.
            bool savedPause = AudioListener.pause;
            try
            {
                AudioListener.pause = true;
                double scheduled = AudioSettings.dspTime + 5d;
                Assert.That(player.TryPlay(shotCue, SfxPlayOptions.Default.WithStartDspTime(scheduled), out SfxVoiceHandle waiting), Is.True);
                AudioSource waitingSource = Voice(player, waiting);
                waitingSource.Stop();
                waitingSource.timeSamples = 0;

                player.OnAudioConfigurationChanged(deviceChanged: false);
                Assert.That(waitingSource.isPlaying, Is.True, "scheduled voice stays scheduled across reset while listener is paused");
                Assert.That(player.IsPlaying(waiting), Is.False, "a voice waiting on a future DSP start is not yet sounding");
                Assert.That(player.TryGetPlaybackTime(waiting, out float waitingTime), Is.True, "scheduled voice remains live after reset");
                Assert.That(waitingTime, Is.Zero);
            }
            finally
            {
                AudioListener.pause = savedPause;
                player.StopAll();
            }
        }

        public enum PlayEnd
        {
            [Obsolete("Name how the play ends.", true)]
            Unknown = 0,
            Finish = 1,
            Stop = 2,
            Fade = 3,
            Steal = 4,
            StopCue = 5,
            StopAll = 6,
            NewLibrary = 7,
            LostClip = 8,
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
