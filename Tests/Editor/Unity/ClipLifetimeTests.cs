namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System.Collections.Generic;
    using NUnit.Framework;
    using UnityEditor;
    using UnityEngine;

    /// <summary>What the players promise when a clip is released while a voice still refers to it.</summary>
    public sealed class ClipLifetimeTests
    {
        /// <summary>The committed sound file, with its audio data loaded: only an imported clip can unload data.</summary>
        private static AudioClip ImportedClip()
        {
            /*
                Pinned by GUID: the host project may carry a file of the same name, and unloading that one would be both
                wrong and destructive.
            */
            string path = AssetDatabase.GUIDToAssetPath("5081b21fa3e1420dbfaac900a77b4b24");
            AudioClip found = path.Length == 0 ? null : AssetDatabase.LoadAssetAtPath<AudioClip>(path);
            Assert.That(found != null, Is.True, "Tests/Editor/Unity/Data/TestTone.wav is missing or was not imported as an AudioClip.");

            // A freshly imported clip reports its data as unloaded until something loads it.
            Assert.That(found.LoadAudioData(), Is.True, "the fixture clip loads its audio data");
            Assert.That(found.loadState, Is.EqualTo(AudioDataLoadState.Loaded));
            return found;
        }

        private static SfxPlayer SfxPlayer(MadeObjects made, SfxLibrary library)
        {
            made.Track(library);
            SfxPlayer player = made.Track(new GameObject("sfx")).AddComponent<SfxPlayer>();
            player.Library = library;
            return player;
        }

        private static MusicPlayer MusicPlayer(MadeObjects made, MusicLibrary library)
        {
            made.Track(library);
            MusicPlayer player = made.Track(new GameObject("music")).AddComponent<MusicPlayer>();
            player.Library = library;
            return player;
        }

        private static SfxCue Cue(MadeObjects made, AudioClip clip, bool loop)
        {
            return made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(clip) }) { MinimumIntervalSeconds = 0f, Loop = loop }));
        }

        private static AudioClip Clip(MadeObjects made)
        {
            return made.Track(AudioClip.Create("test clip", 4_000, 1, 8_000, stream: false));
        }

        [Test]
        public void AReleasedCueIsRefusedAsNotPlayable()
        {
            using MadeObjects made = new();
            AudioClip clip = Clip(made);
            SfxCue cue = Cue(made, clip, loop: false);
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new[] { cue }, voiceCount: 2));
            List<SfxDropReason> drops = new();
            player.CueDropped += (_, reason) => drops.Add(reason);

            Assert.That(player.Play(cue), Is.True);

            made.DestroyNow(clip);

            Assert.That(player.Play(cue), Is.False, "a cue whose every clip is released has nothing to play");
            Assert.That(drops, Is.EqualTo(new[] { SfxDropReason.NotPlayable }));
        }

        [Test]
        public void AReleasedLoopClipFreesItsVoiceAndItsHandle()
        {
            using MadeObjects made = new();
            AudioClip clip = Clip(made);
            SfxCue hum = Cue(made, clip, loop: true);
            SfxCue other = Cue(made, Clip(made), loop: true);
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new[] { hum }, voiceCount: 2, loopingVoiceLimit: 1));

            Assert.That(player.TryPlayLooping(hum, out SfxLoopHandle held), Is.True);
            Assert.That(player.HeldVoiceCount, Is.EqualTo(1));

            made.DestroyNow(clip);

            // The same entry point the component's Update calls each frame. A Unity message cannot run in EditMode.
            player.ReclaimLostHolds();
            int heldAfterRelease = player.HeldVoiceCount;
            bool staleStops = player.StopLoop(held);
            bool restarted = player.TryPlayLooping(other, out SfxLoopHandle restartedHandle);

            Assert.That(heldAfterRelease, Is.Zero, "a released clip must not hold a voice for the session");
            Assert.That(staleStops, Is.False, "the hold is gone, so its handle stops nothing");
            Assert.That(restarted, Is.True, "a released clip no longer counts against the looping limit");
            Assert.That(player.StopLoop(restartedHandle), Is.True);
        }

        [Test]
        public void AReleasedClipLeavesItsVoiceFreeForTheNextCue()
        {
            using MadeObjects made = new();
            AudioClip released = Clip(made);
            SfxCue hit = Cue(made, released, loop: false);
            SfxCue next = Cue(made, Clip(made), loop: false);
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new[] { hit, next }, voiceCount: 1));

            Assert.That(player.Play(hit), Is.True, "the pool has one voice, and the cue takes it");

            made.DestroyNow(released);

            Assert.That(player.Play(next), Is.True, "a voice whose clip was released makes no sound, so it is free rather than busy");
        }

        [Test]
        public void AReleasedMusicClipStopsTheVoiceAndTheNextTrackStarts()
        {
            using MadeObjects made = new();
            AudioClip released = Clip(made);
            MusicTrack town = made.Track(MusicTrack.Create(new MusicTrackOptions(released) { Context = "town" }));
            MusicTrack cave = made.Track(MusicTrack.Create(new MusicTrackOptions(Clip(made)) { Context = "cave" }));
            MusicPlayer player = MusicPlayer(made, MusicLibrary.Create(new[] { town, cave }, fadeInSeconds: 0f, fadeOutSeconds: 0f));

            Assert.That(player.PlayContext("town"), Is.True);
            Assert.That(player.IsPlaying, Is.True);

            made.DestroyNow(released);

            Assert.That(player.IsPlaying, Is.False, "a released clip is not music anyone can hear");
            player.Tick(0.016f);
            Assert.That(player.IsPlaying, Is.False, "the voice stops instead of reporting playback");
            Assert.That(player.PlayContext("town"), Is.True, "the context still exists");
            Assert.That(player.Current == null, "a track whose clip is released is refused, not faded in");
            Assert.That(player.PlayContext("cave"), Is.True);
            Assert.That(player.Current, Is.SameAs(cave));
            Assert.That(player.IsPlaying, Is.True, "the released clip does not stick as what is sounding");
        }

        [Test]
        public void AStopListenerCanResumeAndReplaceMusicWhenPauseFindsALostClip()
        {
            using MadeObjects made = new();
            AudioClip released = Clip(made);
            MusicTrack town = made.Track(MusicTrack.Create(new MusicTrackOptions(released) { Context = "town" }));
            MusicTrack intro = made.Track(MusicTrack.Create(new MusicTrackOptions(Clip(made)) { Context = "intro" }));
            MusicTrack cave = made.Track(MusicTrack.Create(new MusicTrackOptions(Clip(made)) { Context = "cave" }));
            MusicPlayer player = MusicPlayer(made, MusicLibrary.Create(new[] { town, intro, cave }, fadeInSeconds: 0f, fadeOutSeconds: 1f));
            Assert.That(player.PlayContext("town"), Is.True);
            int stops = 0;
            player.Stopped += () =>
            {
                ++stops;
                Assert.That(stops, Is.EqualTo(1));
                player.Paused = false;
                Assert.That(player.PlayContext("intro"), Is.True);
                Assert.That(player.PlayContext("cave"), Is.True);
            };

            made.DestroyNow(released);
            player.Paused = true;

            Assert.That(stops, Is.EqualTo(1));
            Assert.That(player.Paused, Is.False);
            Assert.That(player.Current, Is.SameAs(cave));
            Assert.That(player.IsPlaying, Is.True, "The original pause must finish before the listener starts a crossfade.");
        }

        [Test]
        public void AContextAsksForItsMusicAgainOnceAClipIsBack()
        {
            using MadeObjects made = new();
            AudioClip released = Clip(made);
            MusicTrack town = made.Track(MusicTrack.Create(new MusicTrackOptions(released) { Context = "town" }));
            MusicPlayer player = MusicPlayer(made, MusicLibrary.Create(new[] { town }, fadeInSeconds: 0f, fadeOutSeconds: 0f));

            Assert.That(player.PlayContext("town"), Is.True);
            Assert.That(player.IsPlaying, Is.True);
            made.DestroyNow(released);
            Assert.That(player.IsPlaying, Is.False, "the released clip stopped the music");

            AudioClip returned = Clip(made);
            using (SerializedObject serialized = new(town))
            {
                SerializedProperty clip = serialized.FindProperty("_clip");
                Assert.That(clip != null, "MusicTrack keeps a private _clip field for this test");
                clip.objectReferenceValue = returned;
                serialized.ApplyModifiedPropertiesWithoutUndo();
            }

            // No tick in between: a clip can come back in the frame that stopped the voice.
            Assert.That(player.PlayContext("town"), Is.True);
            Assert.That(player.Current, Is.SameAs(town), "the same music is still what the context wants");
            Assert.That(player.IsPlaying, Is.True, "the selection did not change, but nothing was sounding it");

            player.Tick(0.016f);
            Assert.That(player.IsPlaying, Is.True, "the frame sweep keeps the new clip playing");
        }

        [Test]
        public void SmartDestroyEndsAnyObjectAtOnceInEditModeAndIgnoresAMissingOne()
        {
            using MadeObjects made = new();
            AudioClip clip = made.Track(AudioClip.Create("smart destroy", 8, 1, 48_000, stream: false));
            GameObject voice = made.Track(new GameObject("smart destroy voice"));

            UnityObjectLifetime.SmartDestroy(null);
            UnityObjectLifetime.SmartDestroy(clip);
            UnityObjectLifetime.SmartDestroy(voice);
            UnityObjectLifetime.SmartDestroy(clip);

            Assert.That(clip == null, Is.True, "an edit-mode clip is destroyed at once");
            Assert.That(voice == null, Is.True, "an edit-mode GameObject is destroyed at once");
        }

        [TestCase(false, false)]
        [TestCase(false, true)]
        [TestCase(true, false)]
        [TestCase(true, true)]
        public void PausingOrStoppingReleasesASilentLostSourceOnce(bool destroySource, bool pause)
        {
            using MadeObjects made = new();
            SfxCue hum = Cue(made, Clip(made), loop: true);
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new[] { hum }, voiceCount: 1));
            Assert.That(player.TryPlayLooping(hum, out SfxLoopHandle held), Is.True);
            AudioSource voice = player.GetMonitorSource(held.voice);
            voice.Stop();
            if (destroySource)
            {
                made.DestroyNow(made.Track(voice.gameObject));
            }
            else
            {
                voice.clip = null;
            }
            player.Paused = pause;
            Assert.That(player.StopLoop(held), Is.EqualTo(!pause));
            Assert.That(player.HeldVoiceCount, Is.Zero);
            Assert.That(player.StopLoop(held), Is.False);
        }

        [Test]
        public void UnloadingDataAfterPauseKeepsTheHoldForAnExplicitStop()
        {
            using MadeObjects made = new();
            AudioClip clip = ImportedClip();
            try
            {
                SfxCue cue = Cue(made, clip, loop: true);
                SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new[] { cue }, voiceCount: 1));
                Assert.That(player.TryPlayLooping(cue, out SfxLoopHandle held), Is.True);
                player.Paused = true;
                Assert.That(clip.UnloadAudioData(), Is.True);
                player.ReclaimLostHolds();
                Assert.That(player.IsLoopHeld(held), Is.True);
                Assert.That(player.TrySetLoopGain(held, 0.5f), Is.True);
                Assert.That(player.StopLoop(held), Is.True);
            }
            finally
            {
                clip.LoadAudioData();
            }
        }

        [TestCase(false, false)]
        [TestCase(true, false)]
        [TestCase(false, true)]
        public void ALoopWhoseClipDataWasUnloadedFreesItsVoice(bool readFirst, bool pauseFirst)
        {
            using MadeObjects made = new();
            AudioClip unloaded = ImportedClip();
            try
            {
                SfxCue hum = Cue(made, unloaded, loop: true);
                SfxCue other = Cue(made, Clip(made), loop: true);
                SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new[] { hum }, voiceCount: 2, loopingVoiceLimit: 1));

                Assert.That(player.TryPlayLooping(hum, out SfxLoopHandle held), Is.True);
                Assert.That(player.HeldVoiceCount, Is.EqualTo(1));
                Assert.That(unloaded.UnloadAudioData(), Is.True, "an imported clip unloads its audio data");
                Assert.That(unloaded.loadState, Is.EqualTo(AudioDataLoadState.Unloaded));

                Assert.That(player.TryObserveVoiceState(held.voice, out SfxVoiceState observed, out _, out _, out _, out _), Is.True);
                Assert.That(observed.isPlaying, Is.False);
                Assert.That(observed.isHeld, Is.True);
                Assert.That(player.HeldVoiceCount, Is.EqualTo(1), "A monitor read must leave cleanup to the player.");
                if (pauseFirst)
                {
                    player.Paused = true;
                    Assert.That(player.HeldVoiceCount, Is.Zero);
                }
                if (readFirst)
                {
                    Assert.That(player.TryGetVoiceState(held.voice, out SfxVoiceState repaired, out int previous), Is.True);
                    Assert.That(repaired.IsFree, Is.True);
                    Assert.That(previous, Is.Zero);
                }
                player.ReclaimLostHolds();
                int heldAfterUnload = player.HeldVoiceCount;
                bool staleStops = player.StopLoop(held);
                if (!player.TryGetVoiceState(held.voice, out SfxVoiceState read, out int lease))
                {
                    Assert.Fail("The voice must still describe its state after the clip unloads.");
                    return;
                }

                Assert.That(heldAfterUnload, Is.Zero, "a clip with no audio data cannot hold a voice");
                Assert.That(staleStops, Is.False, "the hold is gone, so its handle stops nothing");
                Assert.That(read.isUsable, Is.True, "the voice itself is still there for the next cue");
                Assert.That(lease, Is.Zero, "a freed voice holds no lease");
                Assert.That(player.TryPlayLooping(other, out SfxLoopHandle restarted), Is.True, "a clip with no data no longer counts against the looping limit");
                Assert.That(player.StopLoop(restarted), Is.True);
            }
            finally
            {
                unloaded.LoadAudioData();
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void MusicWhoseClipDataWasUnloadedStopsTheVoice(bool pauseFirst)
        {
            using MadeObjects made = new();
            AudioClip unloaded = ImportedClip();
            try
            {
                MusicTrack town = made.Track(MusicTrack.Create(new MusicTrackOptions(unloaded) { Context = "town" }));
                MusicTrack cave = made.Track(MusicTrack.Create(new MusicTrackOptions(Clip(made)) { Context = "cave" }));
                MusicPlayer player = MusicPlayer(made, MusicLibrary.Create(new[] { town, cave }, fadeInSeconds: 0f, fadeOutSeconds: 0f));

                Assert.That(player.PlayContext("town"), Is.True);
                Assert.That(player.IsPlaying, Is.True);
                Assert.That(unloaded.UnloadAudioData(), Is.True, "an imported clip unloads its audio data");

                Assert.That(player.IsPlaying, Is.False, "music over a clip with no data makes no sound");
                int stops = 0;
                player.Stopped += () => ++stops;
                player.Paused = pauseFirst;
                player.Tick(0.016f);
                Assert.That(stops, Is.EqualTo(1));
                player.Paused = false;

                int stranded = 0;
                for (int index = 0; index < player.transform.childCount; ++index)
                {
                    AudioSource voice = player.transform.GetChild(index).GetComponent<AudioSource>();
                    if (voice != null && voice.clip == unloaded)
                    {
                        ++stranded;
                        Assert.That(voice.isPlaying, Is.False, "the frame sweep stops the voice it stranded");
                    }
                }

                Assert.That(stranded, Is.EqualTo(1), "one music voice played the clip with no data");
                Assert.That(player.PlayContext("cave"), Is.True);
                Assert.That(player.IsPlaying, Is.True, "a voice the unloaded clip gave up plays the next track");
            }
            finally
            {
                unloaded.LoadAudioData();
            }
        }
    }
}
