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
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new[] { placed }, voiceCount: 1));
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
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new[] { centred }, voiceCount: 1));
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
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new[] { flat, placed }, voiceCount: 1));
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
        public void ALoopPlacementReplacesItsFollowTargetAndALoopGainKeepsWorking()
        {
            using MadeObjects made = new();
            SfxCue hum = Cue(made, OneShot(made).WithSpatialBlend(1f).WithLoop());
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new[] { hum }, voiceCount: 1, loopingVoiceLimit: 1));
            AudioSource voice = OnlyVoice(player);
            Transform target = Target(made, new Vector3(1f, 0f, 0f));
            Vector3 placedAt = new(7f, 8f, 9f);

            Assert.That(player.TryPlayLooping(hum, new SfxPlayOptions { FollowTarget = target }, out SfxLoopHandle handle), Is.True);
            try
            {
                Assert.That(player.TrySetLoopGain(handle, 0.5f), Is.True);
                AssertLevel(voice, CueVolume * 0.5f, "a loop gain scales a following loop");
                target.position = new Vector3(2f, 0f, 0f);
                player.Tick(Tick);
                AssertAt(voice, new Vector3(2f, 0f, 0f), "a gain change keeps the follow");

                Assert.That(player.TrySetLoopPosition(handle, placedAt), Is.True);
                AssertAt(voice, placedAt, "a loop placement moves the voice");
                Assert.That(player.AnimatedVoiceCount, Is.Zero, "a placement ends the follow");
                target.position = new Vector3(3f, 0f, 0f);
                player.Tick(Tick);
                AssertAt(voice, placedAt, "the placement holds after the target moves");
            }
            finally
            {
                _ = player.StopLoop(handle);
            }
        }

        [TestCase(MusicEase.Linear, 0.5f)]
        [TestCase(MusicEase.InQuad, 0.25f)]
        [TestCase(MusicEase.OutQuad, 0.75f)]
        public void AFadeInRampsTheLevelFromSilenceAlongItsEase(MusicEase ease, float halfway)
        {
            using MadeObjects made = new();
            SfxCue cue = Cue(made, OneShot(made));
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new[] { cue }, voiceCount: 1));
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
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new[] { cue }, voiceCount: 1));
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
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new[] { hum }, voiceCount: 1, loopingVoiceLimit: 1));
            AudioSource voice = OnlyVoice(player);

            Assert.That(player.TryPlayLooping(hum, new SfxPlayOptions { FadeInSeconds = 1f }, out SfxLoopHandle handle), Is.True);
            try
            {
                AssertLevel(voice, 0f, "a fading loop starts from silence");
                player.Tick(0.5f);
                AssertLevel(voice, CueVolume * 0.5f, "halfway through the fade");
                Assert.That(player.TrySetLoopGain(handle, 0.5f), Is.True);
                AssertLevel(voice, CueVolume * 0.5f * 0.5f, "a loop gain scales the rising level at once");
                player.Tick(0.25f);
                AssertLevel(voice, CueVolume * 0.75f * 0.5f, "the fade carries on at the new gain");
                player.Tick(1f);
                AssertLevel(voice, CueVolume * 0.5f, "the fade ends at the scaled level");
                Assert.That(player.AnimatedVoiceCount, Is.Zero);
                Assert.That(player.TrySetLoopGain(handle, 1f), Is.True);
                AssertLevel(voice, CueVolume, "a gain of one returns to the play's level");
            }
            finally
            {
                _ = player.StopLoop(handle);
            }

            Assert.That(player.AnimatedVoiceCount, Is.Zero);
        }

        [Test]
        public void APausedPlayerHoldsAFadeWhereItIs()
        {
            using MadeObjects made = new();
            SfxCue cue = Cue(made, OneShot(made));
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new[] { cue }, voiceCount: 1));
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
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new[] { cue }, voiceCount: 1));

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
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new[] { cue, quiet }, voiceCount: 1));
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
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new[] { cue }, voiceCount: 1));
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
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new[] { cue }, voiceCount: 1));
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
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new[] { cue }, voiceCount: 1));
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
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new[] { cue }, voiceCount: 1));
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
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new[] { cue }, voiceCount: 1));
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
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new[] { low, high }, voiceCount: 1));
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
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new[] { cue }, voiceCount: 1));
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
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new[] { strike }, voiceCount: 1, loopingVoiceLimit: 1));
            AudioSource voice = OnlyVoice(player);

            Assert.That(player.TryPlayDrivenLoop(strike, new SfxPlayOptions { DelaySeconds = LongWaitSeconds, FadeInSeconds = 1f }, out SfxLoopHandle handle), Is.True);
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
                _ = player.StopLoop(handle);
            }
        }

        [Test]
        public void AnUpdateWithNothingToFollowOrFadeTouchesNoVoice()
        {
            using MadeObjects made = new();
            SfxCue placed = Cue(made, OneShot(made).WithSpatialBlend(1f));
            SfxCue hum = Cue(made, OneShot(made).WithSpatialBlend(1f).WithLoop());
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new[] { placed, hum }, voiceCount: 2, loopingVoiceLimit: 1));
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

            Assert.That(player.TryPlayLooping(hum, where, out SfxLoopHandle loop), Is.True);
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
                _ = player.StopLoop(loop);
            }

            Transform target = Target(made, where);
            Assert.That(player.Play(placed, new SfxPlayOptions { FollowTarget = target, FadeInSeconds = 1f }), Is.True);
            Assert.That(player.AnimatedVoiceCount, Is.EqualTo(1));
            player.StopAll();
            Assert.That(player.AnimatedVoiceCount, Is.Zero, "stopping every voice ends every tick");
            Assert.That(player.Play(placed, new SfxPlayOptions { FollowTarget = target }), Is.True);
            player.Library = made.Track(SfxLibrary.Create(new[] { placed }, voiceCount: 1));
            Assert.That(player.AnimatedVoiceCount, Is.Zero, "a new pool starts with nothing to tick");
        }
    }
}
