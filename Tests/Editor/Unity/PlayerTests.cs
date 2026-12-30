namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System;
    using System.Collections.Generic;
    using System.Reflection;
    using NUnit.Framework;
    using UnityEditor;
    using UnityEngine;
    using WallstopStudios.DxAudio.Editor;

    public sealed class PlayerTests
    {
        private static SfxPlayer SfxPlayer(MadeObjects made, SfxLibrary library)
        {
            made.Track(library);
            SfxPlayer player = made.Track(new GameObject("sfx")).AddComponent<SfxPlayer>();
            player.Library = library;
            return player;
        }

        private static AudioSource PlayingSource(MonoBehaviour player)
        {
            AudioSource[] sources = player.GetComponentsInChildren<AudioSource>();
            foreach (AudioSource source in sources)
            {
                if (source.isPlaying)
                {
                    return source;
                }
            }

            return null;
        }

        private static AudioSource SourceWithClip(MonoBehaviour player, AudioClip clip)
        {
            AudioSource[] sources = player.GetComponentsInChildren<AudioSource>();
            foreach (AudioSource source in sources)
            {
                if (source.clip == clip)
                {
                    return source;
                }
            }

            return null;
        }

        private static MusicPlayer MusicPlayer(MadeObjects made)
        {
            return made.Track(new GameObject("music")).AddComponent<MusicPlayer>();
        }

        private static SfxCue Cue(MadeObjects made, bool loop, string key = null, float minimumIntervalSeconds = 0f, SfxPriority priority = SfxPriority.Medium)
        {
            return made.Track(
                SfxCue.Create(
                    new SfxCueOptions(new[] { new SfxVariant(Clip(made)) })
                    {
                        Key = key,
                        Priority = priority,
                        MinimumIntervalSeconds = minimumIntervalSeconds,
                        Loop = loop,
                    }
                )
            );
        }

        private static AudioClip Clip(MadeObjects made)
        {
            return made.Track(AudioClip.Create("test clip", 4_000, 1, 8_000, stream: false));
        }

        private static void AssertRejected(SfxPlayer player, SfxVoiceHandle handle)
        {
            Assert.That(player.IsLoopHeld(handle), Is.False);
            Assert.That(player.RestartLoop(handle), Is.False);
            Assert.That(player.TryClearLoopPosition(handle), Is.False);
            Assert.That(player.TrySetVolume(handle, 0f), Is.False);
            Assert.That(player.TrySetVolume(handle, 0.5f, 0.1f), Is.False);
            Assert.That(player.TrySetPitch(handle, 1.5f), Is.False);
            Assert.That(player.TrySetPitch(handle, 1.5f, 0.1f), Is.False);
            Assert.That(player.TrySetPosition(handle, Vector3.zero), Is.False);
            Assert.That(player.TrySetFollowTarget(handle, null), Is.False);
            Assert.That(player.TrySetLowPass(handle, 1_000f), Is.False);
            Assert.That(player.TrySetDspParameter(handle, "frequencyHz", 900f), Is.False);
            Assert.That(player.TrySetDspParameter(handle, 0, "frequencyHz", 900f), Is.False);
            Assert.That(player.TrySetGraphParameter(handle, new DspParameterAddress("branch", "frequencyHz", 0), 900f), Is.False);
            Assert.That(player.Stop(handle), Is.False);
        }

        [Test]
        public void TheSfxPlayerRefusesWhatItCannotPlayAndSaysWhy()
        {
            using MadeObjects made = new();
            SfxCue oneShot = Cue(made, loop: false, key: "hit");
            SfxCue loop = Cue(made, loop: true);
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(oneShot) { VoiceCount = 4 }));
            List<SfxDropReason> drops = new();
            player.CueDropped += (_, reason) => drops.Add(reason);

            Assert.That(player.VoiceCount, Is.EqualTo(4));
            Assert.That(player.Play((SfxCue)null), Is.False);
            Assert.That(player.Play("missing"), Is.False);
            Assert.That(player.Play(loop), Is.False, "a loop sent to the one-shot path would hold a voice forever");
            Assert.That(player.TryPlayLooping(oneShot, out _), Is.False);

            Assert.That(drops, Is.EqualTo(new[] { SfxDropReason.NotPlayable, SfxDropReason.NotPlayable, SfxDropReason.WrongPlayMethod, SfxDropReason.WrongPlayMethod }));
        }

        [Test]
        public void DestroyingAnEditedCueReleasesOnlyItsOwnHistory()
        {
            using MadeObjects made = new();
            SfxVariant[] takes = { new(new(Clip(made)) { Context = "stone" }), new(new(Clip(made)) { Context = "stone" }) };
            SfxCueOptions options = new(takes)
            {
                MinimumIntervalSeconds = 0f,
                Variation = new SfxVariation { UseShuffle = true },
            };
            SfxCue kept = made.Track(SfxCue.Create(options));
            SfxCue limited = Cue(made, loop: false, minimumIntervalSeconds: 1_000f);
            SfxCue loop = Cue(made, loop: true);
            SfxPlayOptions stone = new() { Context = "stone" };
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new() { VoiceCount = 8, LoopingVoiceLimit = 1 }));
            Assert.That(player.TryPlayLooping(loop, out SfxVoiceHandle handle), Is.True);
            Assert.That(player.Play(limited), Is.True);
            Assert.That(player.TryPlay(kept, stone, out SfxVoiceHandle first), Is.True);
            AudioClip previous = player.GetMonitorSource(first.voice).clip;
            int before = player.HistoryEntryCount;
            for (int pass = 0; pass < 2; ++pass)
            {
                SfxCue copy = made.Track(SfxCue.Create(options));
                Assert.That(player.Warm(copy), Is.True);
                Assert.That(player.Play(copy), Is.True);
                Assert.That(player.Play(copy, stone), Is.True);
                Assert.That(player.HistoryEntryCount, Is.GreaterThan(before));
                using (SerializedObject edit = new(copy))
                {
                    edit.FindProperty("_variants").arraySize = 0;
                    _ = edit.ApplyModifiedPropertiesWithoutUndo();
                }
                Assert.That(copy.Variants.Count, Is.Zero);
                player.enabled = false;
                made.DestroyNow(copy);
                Assert.That(player.HistoryEntryCount, Is.EqualTo(before));
                player.enabled = true;
            }

            Assert.That(player.Play(limited), Is.False);
            Assert.That(player.TryPlay(kept, stone, out SfxVoiceHandle next), Is.True);
            Assert.That(player.GetMonitorSource(next.voice).clip != previous, Is.True);
            Assert.That(player.Stop(handle), Is.True);
            player.Library = null;
            Assert.That(player.HistoryEntryCount, Is.Zero);
        }

        [Test]
        public void ReleasingPreviewClipsKeepsOnlyLiveCueHistory()
        {
            using MadeObjects made = new();
            SfxPlaybackResolver resolver = new();
            resolver.Reset(37);
            SfxVariant[] takes = { new(Clip(made)), new(Clip(made)) };
            SfxCueOptions options = new(takes) { Variation = new SfxVariation { UseShuffle = true } };
            SfxCue kept = made.Track(SfxCue.Create(options));
            SfxCue removed = made.Track(SfxCue.Create(options));
            Assert.That(resolver.TryResolve(kept, out SfxPlayback first), Is.True);
            int before = resolver.HistoryEntryCount;
            Assert.That(resolver.TryResolve(removed, out _), Is.True);
            Assert.That(resolver.HistoryEntryCount, Is.GreaterThan(before));
            made.DestroyNow(removed);
            resolver.ClearWarmClips();
            Assert.That(resolver.HistoryEntryCount, Is.EqualTo(before));
            Assert.That(resolver.TryResolve(kept, out SfxPlayback next), Is.True);
            Assert.That(next.Clip != first.Clip, Is.True);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ADrawCannotStoreHistoryForACueItDestroys(bool forceTake)
        {
            using MadeObjects made = new();
            const int Seed = 47;
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new() { VoiceCount = 1, DrawSeed = Seed }));
            SfxCue cue = Cue(made, loop: false);
            SfxCue current = Cue(made, loop: false, priority: SfxPriority.Low);
            player.Paused = true;
            Assert.That(player.TryPlay(current, out SfxVoiceHandle held), Is.True);
            int before = player.HistoryEntryCount;
            DrawOnce draw = new() { onDraw = () => made.DestroyNow(cue) };
            player.RandomFactory = seed => seed == Seed ? draw : new DrawOnce();
            SfxPlayOptions options = new() { VariantIndex = forceTake ? 0 : null };
            Assert.That(player.Play(cue, options), Is.False);
            Assert.That(player.HistoryEntryCount, Is.EqualTo(before));
            Assert.That(player.TryGetVoiceState(held.voice, out SfxVoiceState state, out _), Is.True);
            Assert.That(state.isPaused, Is.True);
        }

        [Test]
        public void TheSfxPlayerThrottlesACueInsideItsWindow()
        {
            using MadeObjects made = new();
            SfxCue hit = Cue(made, loop: false, minimumIntervalSeconds: 1_000f);
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(hit) { VoiceCount = 4 }));
            List<SfxDropReason> drops = new();
            player.CueDropped += (_, reason) => drops.Add(reason);

            Assert.That(player.Play(hit), Is.True);
            Assert.That(player.Play(hit), Is.False);
            Assert.That(drops, Is.EqualTo(new[] { SfxDropReason.Throttled }));
        }

        [Test]
        public void ALoopHoldsItsVoiceUntilItsOwnHandleStopsIt()
        {
            using MadeObjects made = new();
            SfxCue hum = Cue(made, loop: true, minimumIntervalSeconds: 0f);
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(hum) { VoiceCount = 4, LoopingVoiceLimit = 2 }));
            List<SfxDropReason> drops = new();
            player.CueDropped += (_, reason) => drops.Add(reason);

            Assert.That(player.TryPlayLooping(hum, out SfxVoiceHandle first), Is.True);
            Assert.That(player.TryPlayLooping(hum, out SfxVoiceHandle second), Is.True);
            Assert.That(player.TryPlayLooping(hum, out _), Is.False, "the looping limit leaves voices for one-shots");
            Assert.That(drops, Is.EqualTo(new[] { SfxDropReason.LoopLimit }));
            Assert.That(player.HeldVoiceCount, Is.EqualTo(2));
            Assert.That(first.voice, Is.Not.EqualTo(second.voice));

            Assert.That(player.Stop(first), Is.True);
            Assert.That(player.Stop(first), Is.False, "a handle stops once");
            player.StopAll();
            Assert.That(player.HeldVoiceCount, Is.Zero);
            Assert.That(player.Stop(second), Is.False);
        }

        [Test]
        public void AStaleHandleNeverStopsANewerLoopOnItsVoice()
        {
            using MadeObjects made = new();
            // The default interval, so a rate limit on loops would refuse the restart in the same frame.
            SfxCue hum = Cue(made, loop: true, minimumIntervalSeconds: 0.05f);
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(hum) { VoiceCount = 1, LoopingVoiceLimit = 1 }));

            Assert.That(player.TryPlayLooping(hum, out SfxVoiceHandle first), Is.True);
            Assert.That(player.Stop(first), Is.True);
            Assert.That(player.TryPlayLooping(hum, out SfxVoiceHandle reused), Is.True, "a loop is never rate-limited");
            Assert.That(reused.voice, Is.EqualTo(first.voice), "the only voice is reused");
            Assert.That(player.Stop(first), Is.False, "a stale handle never stops a newer loop on its voice");
            Assert.That(player.HeldVoiceCount, Is.EqualTo(1));

            player.Library = made.Track(SfxLibrary.Create(new(hum) { VoiceCount = 1, LoopingVoiceLimit = 1 }));
            Assert.That(player.TryPlayLooping(hum, out SfxVoiceHandle rebuilt), Is.True);
            Assert.That(player.Stop(first), Is.False, "the first lease is never handed out again after a rebuild");
            Assert.That(player.Stop(reused), Is.False, "a handle from before a rebuild matches nothing after it");
            Assert.That(player.Stop(rebuilt), Is.True);
        }

        [Test]
        public void MovingAndScalingALoopKeepsItsTakeAndLeavesTheOtherVoiceAlone()
        {
            using MadeObjects made = new();
            AudioClip clip = Clip(made);
            SfxCue cue = made.Track(
                SfxCue.Create(
                    new SfxCueOptions(new[] { new SfxVariant(new(clip) { AttenuationDecibels = -6f }) })
                    {
                        Loop = true,
                        Volume = 0.8f,
                        SpatialBlend = 0.75f,
                    }
                )
            );
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(cue) { VoiceCount = 2, LoopingVoiceLimit = 2 }));
            Vector3 start = new(-2f, 3f, 7f);
            Vector3 end = new(5f, 2f, 8f);
            Assert.That(player.TryPlayLooping(cue, out SfxVoiceHandle moving), Is.True);
            Assert.That(player.TryPlayLooping(cue, start, out SfxVoiceHandle other), Is.True);
            AudioSource voice = player.GetMonitorSource(moving.voice);
            AudioSource neighbor = player.GetMonitorSource(other.voice);
            float initial = 0.8f * AudioMath.DecibelsToLinear(-6f);
            Assert.That(voice.volume, Is.EqualTo(initial).Within(0.0001f));
            Assert.That(voice.spatialBlend, Is.Zero);
            player.Paused = true;
            voice.timeSamples = 1_000;
            Assert.That(player.IsLoopHeld(moving), Is.True);
            Assert.That(player.TrySetPosition(moving, end), Is.True);
            Assert.That(player.TrySetVolume(moving, -1f), Is.True);
            Assert.That(voice.volume, Is.Zero);
            Assert.That(player.HeldVoiceCount, Is.EqualTo(2));
            Assert.That(neighbor.volume, Is.EqualTo(initial).Within(0.0001f));
            player.Muted = true;
            player.SetAuditionGain(0f);
            player.Volume = 0.5f;
            Assert.That(player.TrySetVolume(moving, 0.25f), Is.True);
            Assert.That(voice.volume, Is.Zero);
            player.SetAuditionGain(0.5f);
            Assert.That(voice.volume, Is.EqualTo(initial / 16f).Within(0.0001f));
            Assert.That(player.TrySetVolume(moving, 0.25f), Is.True);
            Assert.That(voice.mute, Is.True);
            Assert.That(voice.timeSamples, Is.EqualTo(1_000), "moving and scaling a paused loop keeps its playhead");
            player.Muted = false;
            Playhead resumed = Playhead.Mark();
            player.Paused = false;
            Assert.That(voice.volume, Is.EqualTo(initial / 16f).Within(0.0001f));
            Assert.That(voice.mute, Is.False);
            Assert.That(voice.clip, Is.EqualTo(clip));
            resumed.AssertFrom(voice, 1_000);
            Assert.That(voice.spatialBlend, Is.EqualTo(0.75f));
            Assert.That(voice.transform.position, Is.EqualTo(end));
            Assert.That(neighbor.transform.position, Is.EqualTo(start));
            Assert.That(neighbor.volume, Is.EqualTo(initial / 4f).Within(0.0001f));
            Assert.That(player.IsLoopHeld(other), Is.True);
            Assert.That(player.TrySetVolume(moving, 2f), Is.True);
            Assert.That(voice.volume, Is.EqualTo(neighbor.volume));
            Assert.That(player.TrySetVolume(moving, 0.25f), Is.True);
            Assert.That(player.Stop(moving), Is.True);
            Assert.That(player.TryPlayLooping(cue, start, out SfxVoiceHandle replacement), Is.True);
            Assert.That(replacement.voice, Is.EqualTo(moving.voice));
            AssertRejected(player, moving);
            player.Volume = 1f;
            Assert.That(voice.volume, Is.EqualTo(initial / 2f).Within(0.0001f));
            Assert.That(voice.volume, Is.EqualTo(neighbor.volume));
            Assert.That(voice.transform.position, Is.EqualTo(start));
            Assert.That(player.Stop(other), Is.True);
            Assert.That(player.Stop(replacement), Is.True);
        }

        [Test]
        public void APlayheadBoundAllowsWhatTheMixerRanButNotARestart()
        {
            using MadeObjects made = new();
            AudioSource voice = made.Track(new GameObject("playhead")).AddComponent<AudioSource>();
            voice.clip = made.Track(AudioClip.Create("long clip", 32_000, 1, 8_000, stream: false));
            AudioSettings.GetDSPBufferSize(out int blockFrames, out _);
            int rate = AudioSettings.outputSampleRate;
            Assert.That(0 < rate, Is.True, "the editor reports an output rate");
            int block = (int)Math.Ceiling(blockFrames * 8_000d / rate);
            int still = Playhead.MostAhead(voice, 0d);
            int stalled = Playhead.MostAhead(voice, 0.05d);
            Assert.That(still, Is.EqualTo(2 * block).Within(2), "with no mixing, a block at each end");
            int expected = stalled + 1_000;
            int end = voice.clip.samples - 10;
            (bool loop, int expected, int position, int ahead, bool allowed, string why)[] cases =
            {
                (false, expected, expected, still, true, "a voice that has not moved"),
                (false, expected, expected + block, still, true, "one mix block, as in #498"),
                (false, expected, expected - Playhead.Slack, still, true, "the slack before the seek"),
                (false, expected, expected - Playhead.Slack - 1, still, false, "a voice that went back"),
                (false, expected, expected + stalled + Playhead.Slack, stalled, true, "50 ms of mixing"),
                (false, expected, expected + stalled + Playhead.Slack + 1, stalled, false, "further than the mixing allows"),
                (false, expected, 0, stalled, false, "a restart"),
                (true, expected, stalled, stalled, false, "a looping restart that played the whole allowance"),
                (true, end, 100, still, true, "a loop that wrapped"),
                (false, end, 100, still, false, "a one-shot that cannot wrap"),
                (true, expected, expected, voice.clip.samples, false, "an allowance as long as the clip"),
            };
            foreach ((bool loop, int start, int position, int ahead, bool allowed, string why) in cases)
            {
                voice.loop = loop;
                Assert.That(Playhead.Allows(voice, start, position, ahead), Is.EqualTo(allowed), why);
            }

            Assert.That(still, Is.LessThan(stalled), "the bound grows with the mixing since the mark");
        }

        [Test]
        public void LoopPlacementRetainsTheDistanceRangeAndRejectsInvalidUpdates()
        {
            using MadeObjects made = new();
            SfxVariant[] takes = { new(Clip(made)) };
            SfxCue near = made.Track(
                SfxCue.Create(
                    new SfxCueOptions(takes)
                    {
                        Loop = true,
                        SpatialBlend = 1f,
                        FalloffStartUnits = 2f,
                        FalloffEndUnits = 5f,
                    }
                )
            );
            SfxCue far = made.Track(
                SfxCue.Create(
                    new SfxCueOptions(takes)
                    {
                        Loop = true,
                        SpatialBlend = 1f,
                        FalloffStartUnits = 30f,
                        FalloffEndUnits = 70f,
                        HeardCentred = true,
                    }
                )
            );
            SfxCue flat = Cue(made, loop: true);
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(near, far, flat) { VoiceCount = 1, LoopingVoiceLimit = 1 }));
            player.Listener = made.Track(new GameObject("Loop listener")).AddComponent<AudioListener>();
            player.Listener.transform.position = new Vector3(1f, 0f, 0f);
            Vector3 invalid = new(float.NaN, 0f, 0f);
            Assert.That(player.TryPlayLooping(near, invalid, out _), Is.False);
            Assert.That(player.HeldVoiceCount, Is.Zero);
            foreach (SfxCue cue in new[] { near, far, near })
            {
                Assert.That(player.TryPlayLooping(cue, out SfxVoiceHandle loop), Is.True);
                AudioSource voice = player.GetMonitorSource(loop.voice);
                Vector3 point = new(4f, 4f, 0f);
                Assert.That(player.TrySetPosition(loop, point), Is.True);
                Assert.That(player.TrySetPosition(loop, invalid), Is.False);
                Assert.That(player.TrySetVolume(loop, float.PositiveInfinity), Is.False);
                Assert.That(voice.volume, Is.EqualTo(1f));
                Assert.That(voice.minDistance, Is.EqualTo(cue.FalloffStartUnits));
                Assert.That(voice.maxDistance, Is.EqualTo(cue.FalloffEndUnits));
                Assert.That(voice.transform.position, Is.EqualTo(cue == near ? point : new Vector3(1f, 0f, 5f)));
                Assert.That(player.Stop(loop), Is.True);
            }

            Assert.That(player.TryPlayLooping(flat, out SfxVoiceHandle unplaced), Is.True);
            Assert.That(player.TrySetPosition(unplaced, Vector3.forward), Is.False);
            Assert.That(player.TrySetVolume(unplaced, 0.5f), Is.True);
            Assert.That(player.GetMonitorSource(unplaced.voice).volume, Is.EqualTo(0.5f));
            Assert.That(player.Stop(unplaced), Is.True);
        }

        [Test]
        public void IssuedHandlesKeepTheirOwnerWhenThePublicLeaseWraps()
        {
            using MadeObjects made = new();
            SfxCue cue = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(Clip(made)) }) { Loop = true, SpatialBlend = 1f }));
            SfxPlayer first = SfxPlayer(made, SfxLibrary.Create(new(cue) { VoiceCount = 1, LoopingVoiceLimit = 1 }));
            SfxPlayer second = SfxPlayer(made, SfxLibrary.Create(new(cue) { VoiceCount = 1, LoopingVoiceLimit = 1 }));
            FieldInfo counter = typeof(SfxPlayer).GetField("_nextLease", BindingFlags.NonPublic | BindingFlags.Static);
            object saved = counter.GetValue(null);
            try
            {
                counter.SetValue(null, (long)uint.MaxValue);
                Assert.That(first.TryPlayLooping(cue, out SfxVoiceHandle previous), Is.True);
                Assert.That(previous.lease, Is.Not.Zero);
                Assert.That(second.TryPlayLooping(cue, out SfxVoiceHandle current), Is.True);
                AssertRejected(second, new SfxVoiceHandle());
                AssertRejected(second, previous);
                AssertRejected(first, current);
                Assert.That(first.Stop(previous), Is.True);
                counter.SetValue(null, (2L << 32) - 1);
                Assert.That(first.TryPlayLooping(cue, out SfxVoiceHandle reused), Is.True);
                Assert.That(reused.voice, Is.EqualTo(previous.voice));
                Assert.That(reused.lease, Is.EqualTo(previous.lease));
                Assert.That(reused, Is.Not.EqualTo(previous), "The generation tells two plays with one public lease apart.");
                AssertRejected(first, previous);
                AssertRejected(second, reused);
                Assert.That(first.IsPlaying(previous), Is.False);
                Assert.That(first.TrySeekFromStart(previous, 0f), Is.False);
                Assert.That(first.IsPlaying(reused), Is.True);
                Assert.That(first.Stop(reused), Is.True);
                Assert.That(second.Stop(current), Is.True);

                SfxCue oneShot = Cue(made, loop: false);
                counter.SetValue(null, (1L << 32) + int.MaxValue);
                Assert.That(first.TryPlay(oneShot, out SfxVoiceHandle negative), Is.True);
                Assert.That(negative.lease, Is.EqualTo(int.MinValue));
                Assert.That(first.IsPlaying(negative), Is.True);
                first.StopAll();
                counter.SetValue(null, (2L << 32) + int.MaxValue);
                Assert.That(first.TryPlay(oneShot, out SfxVoiceHandle wrapped), Is.True);
                Assert.That(wrapped.lease, Is.EqualTo(negative.lease));
                Assert.That(first.IsPlaying(negative), Is.False);
                Assert.That(first.IsPlaying(wrapped), Is.True);
            }
            finally
            {
                counter.SetValue(null, saved);
            }
        }

        [TestCase(0, false)]
        [TestCase(1, false)]
        [TestCase(4, false)]
        [TestCase(0, true)]
        [TestCase(1, true)]
        [TestCase(4, true)]
        public void AFactoryCanReplaceTheBankEvenWhileVoicesAreBeingBuilt(int count, bool changeFactory)
        {
            using MadeObjects made = new();
            const int Seed = 257;
            SfxCue cue = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(Clip(made)) }) { Loop = true, PitchJitter = 0.1f }));
            SfxLibrary first = SfxLibrary.Create(
                new(new[] { cue })
                {
                    VoiceCount = 2,
                    LoopingVoiceLimit = 2,
                    DrawSeed = 128,
                }
            );
            SfxLibrary next =
                count == 0
                    ? null
                    : made.Track(
                        SfxLibrary.Create(
                            new(new[] { cue })
                            {
                                VoiceCount = count,
                                LoopingVoiceLimit = count,
                                DrawSeed = Seed,
                            }
                        )
                    );
            SfxPlayer player = SfxPlayer(made, first);
            Assert.That(player.TryPlayLooping(cue, out SfxVoiceHandle previous), Is.True);
            bool replace = changeFactory;
            player.RandomFactory = seed =>
            {
                if (replace)
                {
                    replace = false;
                    player.Library = next;
                }

                return new DrawOnce { value = seed == Seed ? 0.95 : 0.05 };
            };
            if (!changeFactory)
            {
                replace = true;
                player.Library = first;
            }

            Assert.That(player.Library == next, Is.True);
            Assert.That(player.VoiceCount, Is.EqualTo(count));
            Assert.That(player.GetComponentsInChildren<AudioSource>().Length, Is.EqualTo(count));
            Assert.That(player.Stop(previous), Is.False);
            try
            {
                for (int index = 0; index < count; ++index)
                {
                    Assert.That(player.TryPlayLooping(cue, out SfxVoiceHandle loop), Is.True);
                    Assert.That(player.GetMonitorSource(loop.voice).pitch, Is.GreaterThan(1f), "The replacement must use its own seeded streams.");
                }
            }
            finally
            {
                player.StopAll();
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ANewFactoryAppliesBeforeTheNextDrawAndLeavesOtherVoicesPlaying(bool duringSeed)
        {
            using MadeObjects made = new();
            const int Seed = 53;
            SfxCue cue = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(Clip(made)) }) { Loop = true, PitchJitter = 0.1f }));
            SfxPlayer player = SfxPlayer(
                made,
                SfxLibrary.Create(
                    new(new[] { cue })
                    {
                        VoiceCount = 3,
                        LoopingVoiceLimit = 3,
                        DrawSeed = Seed,
                    }
                )
            );
            Assert.That(player.TryPlayLooping(cue, out SfxVoiceHandle other), Is.True);
            int replacements = 0;
            System.Func<int, ISfxRandom> next = _ =>
            {
                ++replacements;
                return new DrawOnce { value = 0.95 };
            };
            DrawOnce original = new() { value = 0.05 };
            player.RandomFactory = seed =>
            {
                if (seed != Seed)
                {
                    return new DrawOnce();
                }
                if (duringSeed)
                {
                    player.RandomFactory = next;
                }
                else
                {
                    original.onDraw = () => player.RandomFactory = next;
                }

                return original;
            };

            if (!duringSeed)
            {
                Assert.That(player.TryPlayLooping(cue, out SfxVoiceHandle first), Is.True);
                Assert.That(player.GetMonitorSource(first.voice).pitch, Is.LessThan(1f));
                Assert.That(original.count, Is.EqualTo(2));
            }

            Assert.That(player.RandomFactory, Is.SameAs(next));
            Assert.That(replacements, Is.Zero, "Prepare the replacements outside the original callback.");
            Assert.That(player.TryPlayLooping(cue, out SfxVoiceHandle second), Is.True);
            Assert.That(player.GetMonitorSource(second.voice).pitch, Is.GreaterThan(1f));
            Assert.That(replacements, Is.EqualTo(2));
            Assert.That(player.IsLoopHeld(other), Is.True);
            player.StopAll();
        }

        [Test]
        public void RepeatedFactoryChangesCancelOnePlayWithoutRecursiveSetup()
        {
            using MadeObjects made = new();
            const int Seed = 17;
            SfxCue cue = Cue(made, loop: true);
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(cue) { VoiceCount = 1, DrawSeed = Seed }));
            int changes = 0;
            bool replacing = true;
            ISfxRandom First(int seed)
            {
                if (replacing && seed == Seed)
                {
                    Assert.That(++changes, Is.EqualTo(1));
                    player.RandomFactory = Second;
                }
                return new DrawOnce();
            }
            ISfxRandom Second(int seed)
            {
                if (replacing && seed == Seed)
                {
                    Assert.That(++changes, Is.EqualTo(2));
                    player.RandomFactory = First;
                }
                return new DrawOnce();
            }

            player.RandomFactory = First;
            Assert.That(changes, Is.EqualTo(1));
            Assert.That(player.TryPlayLooping(cue, out SfxVoiceHandle stale), Is.False);
            AssertRejected(player, stale);
            Assert.That(changes, Is.EqualTo(2));
            Assert.That(player.DropCounts.noVoice, Is.EqualTo(1));
            replacing = false;
            Assert.That(player.TryPlayLooping(cue, out SfxVoiceHandle loop), Is.True);
            Assert.That(player.Stop(loop), Is.True);
        }

        [Test]
        public void AFailedVoiceBuildCanRecoverOnTheNextPlay()
        {
            using MadeObjects made = new();
            SfxCue cue = Cue(made, loop: true);
            SfxLibrary first = SfxLibrary.Create(new(cue) { VoiceCount = 1, LoopingVoiceLimit = 1 });
            SfxPlayer player = SfxPlayer(made, first);
            bool fail = false;
            player.RandomFactory = seed =>
            {
                if (fail)
                {
                    fail = false;
                    throw new System.InvalidOperationException("Factory unavailable");
                }
                return new DrawOnce();
            };

            fail = true;
            Assert.Throws<System.InvalidOperationException>(() => player.Library = first);
            Assert.That(player.VoiceCount, Is.Zero);
            Assert.That(player.TryPlayLooping(cue, out SfxVoiceHandle loop), Is.True);
            Assert.That(player.Stop(loop), Is.True);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ACustomDrawCannotClaimOrReplaceTheChosenVoice(bool rebuild)
        {
            using MadeObjects made = new();
            SfxCue cue = Cue(made, loop: true);
            const int Seed = 289;
            SfxLibrary library = SfxLibrary.Create(
                new(new[] { cue })
                {
                    VoiceCount = 1,
                    LoopingVoiceLimit = 1,
                    DrawSeed = Seed,
                }
            );
            SfxPlayer player = SfxPlayer(made, library);
            DrawOnce draw = new();
            DrawOnce original = draw;
            player.RandomFactory = seed => seed == Seed ? draw : new DrawOnce();
            draw.onDraw = () =>
            {
                if (rebuild)
                {
                    draw = new DrawOnce();
                    player.Library = library;
                    Assert.That(player.Warm(cue), Is.False, "The current hosts will be replaced.");
                }
                else
                {
                    Assert.That(player.TryPlayLooping(cue, out _), Is.False);
                }
            };

            Assert.That(player.TryPlayLooping(cue, out SfxVoiceHandle loop), Is.EqualTo(!rebuild));
            Assert.That(player.DropCounts.noVoice, Is.EqualTo(1));
            Assert.That(original.count, Is.EqualTo(2), "Finish both take and pitch on the original stream.");
            Assert.That(draw.count, Is.EqualTo(rebuild ? 0 : 2), "The cancelled play cannot draw pitch from the next bank.");
            player.ReclaimLostHolds();
            Assert.That(player.Stop(loop), Is.EqualTo(!rebuild));
            Assert.That(player.TryPlayLooping(cue, out loop), Is.True);
            Assert.That(player.Stop(loop), Is.True);
        }

        [Test]
        public void ARejectedFallbackCountsWithoutCallingTheSameDropHandlerAgain()
        {
            using MadeObjects made = new();
            SfxCue loop = Cue(made, loop: true);
            SfxCue fallback = Cue(made, loop: false);
            const int Seed = 215;
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(loop, fallback) { VoiceCount = 1, DrawSeed = Seed }));
            DrawOnce draw = new() { onDraw = () => Assert.That(player.Play(fallback), Is.False) };
            player.RandomFactory = seed => seed == Seed ? draw : new DrawOnce();
            int events = 0;
            player.CueDropped += (_, reason) =>
            {
                ++events;
                if (events == 1 && reason == SfxDropReason.NoVoice)
                {
                    Assert.That(player.Play(fallback), Is.False);
                }
            };
            Assert.That(player.TryPlayLooping(loop, out SfxVoiceHandle held), Is.True);
            Assert.That(events, Is.EqualTo(1));
            Assert.That(player.DropCounts.noVoice, Is.EqualTo(2));
            Assert.That(player.Stop(held), Is.True);
            Assert.That(player.Play("missing"), Is.False);
            Assert.That(events, Is.EqualTo(2));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void SignalsReplayTheHeldTakeWithoutChangingTheMixOrTheLease(bool ignoreListenerPause)
        {
            using MadeObjects made = new();
            AudioClip first = Clip(made);
            AudioClip second = Clip(made);
            SfxVariant[] takes =
            {
                new(new(first) { StartTimeSeconds = 0.125f, AttenuationDecibels = -3f }),
                new(new(second) { StartTimeSeconds = 0.25f, AttenuationDecibels = -6f }),
            };
            SfxCue cue = made.Track(
                SfxCue.Create(
                    new SfxCueOptions(takes)
                    {
                        Loop = true,
                        Volume = 0.8f,
                        PitchJitter = 0.2f,
                        SpatialBlend = 0.75f,
                        IgnoresListenerPause = ignoreListenerPause,
                    }
                )
            );
            SfxCue oneShot = Cue(made, loop: false);
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(cue) { VoiceCount = 1, LoopingVoiceLimit = 1 }));
            SfxPlayer peer = SfxPlayer(made, SfxLibrary.Create(new(cue) { VoiceCount = 1, LoopingVoiceLimit = 1 }));
            Assert.That(player.TryPlayDrivenLoop(oneShot, out _), Is.False);
            Assert.That(player.DropCounts.wrongPlayMethod, Is.EqualTo(1));
            bool pause = AudioListener.pause;
            Vector3 location = new(1f, 2f, 4f);
            try
            {
                AudioListener.pause = false;
                Playhead started = Playhead.Mark();
                Assert.That(player.TryPlayDrivenLoop(cue, location, out SfxVoiceHandle loop), Is.True);
                AudioSource voice = player.GetMonitorSource(loop.voice);
                AudioClip chosen = voice.clip;
                int offset = chosen == first ? 1_000 : 2_000;
                float pitch = voice.pitch;
                float gain = voice.volume;
                Assert.That(voice.loop, Is.False);
                started.AssertFrom(voice, offset);
                Assert.That(voice.transform.position, Is.EqualTo(location));
                Assert.That(voice.spatialBlend, Is.EqualTo(0.75f));
                Assert.That(player.TrySetVolume(loop, 0.5f), Is.True);
                player.Volume = 0.5f;
                player.Muted = true;
                Assert.That(player.TryObserveVoiceState(loop.voice, out _, out _, out _, out int previous, out _), Is.True);
                Assert.That(peer.TryPlayDrivenLoop(cue, out SfxVoiceHandle other), Is.True);
                Assert.That(peer.GetMonitorSource(other.voice).loop, Is.False);
                Assert.That(player.RestartLoop(other), Is.False);
                Assert.That(peer.Stop(other), Is.True);

                player.Paused = true;
                voice.timeSamples = 3_000;
                Assert.That(player.RestartLoop(loop), Is.False);
                Assert.That(voice.isPlaying, Is.False);
                Assert.That(voice.timeSamples, Is.EqualTo(3_000));
                Playhead resumed = Playhead.Mark();
                player.Paused = false;
                AudioListener.pause = true;
                Assert.That(player.RestartLoop(loop), Is.EqualTo(ignoreListenerPause));
                AudioListener.pause = false;
                resumed.AssertFrom(voice, ignoreListenerPause ? offset : 3_000);
                for (int cycle = 0; cycle < 6; ++cycle)
                {
                    // Simulate a gap on alternate cycles. The offline render also checks a natural end.
                    if (cycle % 2 == 1)
                    {
                        voice.Stop();
                        player.ReclaimLostHolds();
                        Assert.That(player.Play(oneShot), Is.False);
                        Assert.That(player.TryPlayLooping(cue, out _), Is.False);
                        Assert.That(player.TryPlayDrivenLoop(cue, out _), Is.False);
                    }
                    else
                    {
                        voice.timeSamples = 3_000;
                    }

                    Playhead restarted = Playhead.Mark();
                    Assert.That(player.RestartLoop(loop), Is.True);
                    Assert.That(player.TryObserveVoiceState(loop.voice, out _, out _, out _, out int current, out _), Is.True);
                    Assert.That(current, Is.Not.EqualTo(previous), "The monitor must distinguish a new pass from a continuous loop wrapping.");
                    previous = current;
                    Assert.That(player.TryGetVoiceState(loop.voice, out SfxVoiceState state, out int lease), Is.True);
                    Assert.That(lease, Is.EqualTo(loop.lease));
                    Assert.That(state.isHeld, Is.True);
                    Assert.That(state.isPlaying, Is.True);
                    Assert.That(player.HeldVoiceCount, Is.EqualTo(1));
                    Assert.That(voice.clip, Is.SameAs(chosen));
                    restarted.AssertFrom(voice, offset);
                    Assert.That(voice.transform.position, Is.EqualTo(location));
                    Assert.That(voice.volume, Is.EqualTo(gain * 0.25f).Within(0.0001f));
                    Assert.That(voice.pitch, Is.EqualTo(pitch));
                    Assert.That(voice.mute, Is.True);
                }

                Assert.That(player.DropCounts.loopLimit, Is.EqualTo(6));
                Assert.That(player.DropCounts.noVoice, Is.EqualTo(3));
                voice.Stop();
                Assert.That(player.Stop(loop), Is.True);
                Playhead looped = Playhead.Mark();
                Assert.That(player.TryPlayLooping(cue, out SfxVoiceHandle continuous), Is.True);
                Assert.That(voice.loop, Is.True);
                looped.AssertFrom(voice, 0);
                Playhead sought = Playhead.Mark();
                voice.timeSamples = 3_000;
                Assert.That(player.RestartLoop(loop), Is.False);
                Assert.That(player.RestartLoop(continuous), Is.False);
                sought.AssertFrom(voice, 3_000);
                Assert.That(player.Stop(continuous), Is.True);
            }
            finally
            {
                player.StopAll();
                peer.StopAll();
                AudioListener.pause = pause;
            }
        }

        [Test]
        public void MutingReachesEveryVoice()
        {
            using MadeObjects made = new();
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(Cue(made, loop: false)) { VoiceCount = 3 }));
            player.Muted = true;

            foreach (AudioSource voice in player.GetComponentsInChildren<AudioSource>())
            {
                Assert.That(voice.mute, Is.True);
            }

            Assert.That(player.GetComponentsInChildren<AudioSource>().Length, Is.EqualTo(3));
        }

        [TestCase(false, false)]
        [TestCase(false, true)]
        [TestCase(true, false)]
        [TestCase(true, true)]
        public void ADrawMayEvictTheSelectedRecipeOrReleaseARecording(bool duringPitch, bool synthetic)
        {
            using MadeObjects made = new();
            AudioClip clip = Clip(made);
            DspNoiseAsset noise = made.Track(DspNoiseAsset.Create(DspNoiseOptions.Default));
            DspGraphAsset graph = made.Track(DspGraphAsset.Create(new DspGraphOptions { Nodes = new[] { DspGraphNode.ForSource("noise", noise) }, OutputNode = "noise" }));
            SfxRenderRecipe first = new(new(graph) { Seed = 1UL, LengthSeconds = 0.1f });
            SfxRenderRecipe other = new(new(graph) { Seed = 2UL, LengthSeconds = 0.1f });
            SfxVariant take = synthetic ? new SfxVariant(first) : new SfxVariant(clip);
            SfxCue loop = made.Track(SfxCue.Create(new SfxCueOptions(new[] { take }) { Loop = true }));
            SfxCue replacement = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(other) })));
            const int Seed = 37;
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(loop) { VoiceCount = 1, DrawSeed = Seed }));
            player.WarmClipCacheBudgetBytes = first.EstimatedPcmBytes;
            DrawOnce pitch = new();
            DrawOnce level = new();
            player.RandomFactory = seed => seed == Seed ? pitch : level;
            void Release()
            {
                if (synthetic)
                {
                    Assert.That(player.Warm(replacement), Is.True);
                }
                else
                {
                    made.DestroyNow(clip);
                }
            }

            if (duringPitch)
            {
                pitch.onDraw = () => pitch.onDraw = Release;
            }
            else
            {
                level.onDraw = Release;
            }
            Assert.That(player.TryPlayLooping(loop, out SfxVoiceHandle held), Is.EqualTo(synthetic));
            Assert.That(player.WarmClipCacheRetiredCount, Is.EqualTo(synthetic ? 1 : 0));
            player.ReclaimLostHolds();
            Assert.That(player.IsLoopHeld(held), Is.EqualTo(synthetic));
            Assert.That(player.Stop(held), Is.EqualTo(synthetic));
            Assert.That(player.WarmClipCacheRetiredCount, Is.Zero);
        }

        [Test]
        public void PlayerVolumeHalvesLiveVoicesWithoutRestarting()
        {
            using MadeObjects made = new();
            MusicPlayer music = MusicPlayer(made);
            MusicTrack track = made.Track(MusicTrack.Create(new MusicTrackOptions(Clip(made)) { VolumeScale = 0.8f }));
            MusicDuck duck = made.Track(MusicDuck.Create(new(MusicDuckHolders.One) { VolumeScale = 0.5f, ApplySeconds = 0f }));
            SfxCue cue = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(Clip(made)) }) { Loop = true, Volume = 0.6f }));
            AudioClip hitClip = Clip(made);
            SfxCue hit = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(hitClip) }) { Volume = 2f }));
            SfxPlayer sfx = SfxPlayer(made, SfxLibrary.Create(new(cue, hit) { VoiceCount = 2 }));
            music.Play(track);
            MusicDuckLease duckLease = music.Duck(duck);
            music.Tick(1f / 60f);
            Assert.That(sfx.TryPlayLooping(cue, out SfxVoiceHandle loop), Is.True);
            try
            {
                AudioSource musicVoice = PlayingSource(music);
                AudioSource sfxVoice = PlayingSource(sfx);
                Assert.That(sfx.Play(hit), Is.True);
                AudioSource hitVoice = SourceWithClip(sfx, hitClip);
                Assert.That(musicVoice != null && sfxVoice != null && hitVoice != null);
                Playhead sought = Playhead.Mark();
                musicVoice.timeSamples = 2_000;
                sfxVoice.timeSamples = 1_000;
                Assert.That(musicVoice.volume, Is.EqualTo(0.4f).Within(0.001f));
                Assert.That(sfxVoice.volume, Is.EqualTo(0.6f).Within(0.001f));
                Assert.That(hitVoice.volume, Is.EqualTo(1f).Within(0.001f));

                sfx.Volume = 0.5f;
                music.Volume = 0.5f;
                music.Tick(1f / 60f);

                Assert.That(sfxVoice.volume, Is.EqualTo(0.3f).Within(0.001f));
                Assert.That(hitVoice.volume, Is.EqualTo(0.5f).Within(0.001f));
                Assert.That(musicVoice.volume, Is.EqualTo(0.2f).Within(0.001f));
                Assert.That(musicVoice.isPlaying && sfxVoice.isPlaying, Is.True);
                sought.AssertFrom(musicVoice, 2_000);
                sought.AssertFrom(sfxVoice, 1_000);

                sfx.Volume = -1f;
                Assert.That(sfxVoice.volume, Is.Zero);
                sfx.Volume = 2f;
                Assert.That(sfxVoice.volume, Is.EqualTo(0.6f).Within(0.001f));
            }
            finally
            {
                _ = sfx.Stop(loop);
                _ = music.Release(duckLease);
            }
        }

        [Test]
        public void MusicVolumeRampsWhileTheTrackFadesIn()
        {
            using MadeObjects made = new();
            MusicTrack track = made.Track(MusicTrack.Create(new MusicTrackOptions(Clip(made))));
            MusicPlayer music = MusicPlayer(made);
            music.Library = made.Track(MusicLibrary.Create(new(track) { FadeInSeconds = 0.02f }));
            music.Play(track);
            AudioSource voice = SourceWithClip(music, track.Clip);
            Assert.That(voice != null);
            Assert.That(voice.volume, Is.Zero);

            music.Volume = 0.5f;
            music.Tick(0.005f);
            float fade = MusicEasing.Evaluate(music.Library.FadeInEase, 0.25f);
            Assert.That(voice.volume, Is.EqualTo(0.75f * fade).Within(0.001f));

            music.Volume = 1f;
            music.Tick(0f);
            Assert.That(voice.volume, Is.EqualTo(0.75f * fade).Within(0.001f));
            music.Tick(0.02f);
            Assert.That(voice.volume, Is.EqualTo(1f).Within(0.001f));
        }

        [Test]
        public void SfxAuditionScalesCurrentAndNewVoicesWithGameVolume()
        {
            using MadeObjects made = new();
            SfxCue first = Cue(made, loop: false);
            SfxCue second = Cue(made, loop: false);
            SfxPlayer sfx = SfxPlayer(made, SfxLibrary.Create(new(first, second) { VoiceCount = 2 }));
            sfx.Paused = true;
            sfx.Volume = 0.8f;

            Assert.That(sfx.Play(first), Is.True);
            AudioSource firstVoice = SourceWithClip(sfx, first.Variants[0].Clip);
            Assert.That(firstVoice != null, Is.True);
            sfx.SetAuditionGain(0.5f);
            Assert.That(firstVoice.volume, Is.EqualTo(0.4f).Within(0.001f));

            Assert.That(sfx.Play(second), Is.True);
            AudioSource secondVoice = SourceWithClip(sfx, second.Variants[0].Clip);
            Assert.That(secondVoice != null, Is.True);
            Assert.That(secondVoice.volume, Is.EqualTo(0.4f).Within(0.001f));

            sfx.SetAuditionGain(0f);
            sfx.Volume = 0.6f;
            sfx.Muted = true;
            Assert.That(firstVoice.volume, Is.Zero);
            Assert.That(secondVoice.volume, Is.Zero);
            sfx.SetAuditionGain(1f);

            Assert.That(firstVoice.volume, Is.EqualTo(0.6f).Within(0.001f));
            Assert.That(secondVoice.volume, Is.EqualTo(0.6f).Within(0.001f));
            Assert.That(sfx.Volume, Is.EqualTo(0.6f));
            Assert.That(sfx.Muted && firstVoice.mute && secondVoice.mute, Is.True);
        }

        [Test]
        public void MusicAuditionComposesWithFadesAndDucks()
        {
            using MadeObjects made = new();
            MusicTrack track = made.Track(MusicTrack.Create(new MusicTrackOptions(Clip(made)) { VolumeScale = 0.8f }));
            MusicDuck duck = made.Track(MusicDuck.Create(new(MusicDuckHolders.One) { VolumeScale = 0.5f, ApplySeconds = 0f }));
            MusicPlayer music = MusicPlayer(made);
            music.Paused = true;
            music.Volume = 0.5f;
            music.Library = made.Track(MusicLibrary.Create(new(track) { FadeInSeconds = 1f }));
            music.SetAuditionGain(0.5f);
            music.Play(track);
            MusicDuckLease lease = music.Duck(duck);
            try
            {
                music.Tick(0.5f);
                AudioSource voice = SourceWithClip(music, track.Clip);
                Assert.That(voice != null, Is.True);
                Assert.That(voice.volume, Is.EqualTo(0.1f * MusicEasing.Evaluate(music.Library.FadeInEase, 0.5f)).Within(0.001f));

                music.SetAuditionGain(0f);
                Assert.That(voice.volume, Is.Zero);
                music.Tick(0.5f);
                music.SetAuditionGain(1f);

                Assert.That(voice.volume, Is.EqualTo(0.2f).Within(0.001f));
                Assert.That(voice.clip, Is.SameAs(track.Clip));
                Assert.That(music.Volume, Is.EqualTo(0.5f));
                Assert.That(music.IsHeld(lease), Is.True);
            }
            finally
            {
                _ = music.Release(lease);
            }
        }

        [Test]
        public void MixMonitorSoloAndMuteRestoreWhenSelectionChangesOrWindowCloses()
        {
            using MadeObjects made = new();
            SfxCue cue = Cue(made, loop: false);
            SfxPlayer sfx = SfxPlayer(made, SfxLibrary.Create(new(cue) { VoiceCount = 1 }));
            sfx.Paused = true;
            Assert.That(sfx.Play(cue), Is.True);
            AudioSource sfxVoice = SourceWithClip(sfx, cue.Variants[0].Clip);
            MusicTrack track = made.Track(MusicTrack.Create(new MusicTrackOptions(Clip(made))));
            MusicPlayer music = MusicPlayer(made);
            music.Paused = true;
            music.Library = made.Track(MusicLibrary.Create(new(track) { FadeInSeconds = 0f }));
            music.Play(track);
            AudioSource musicVoice = SourceWithClip(music, track.Clip);
            Assert.That(sfxVoice != null && musicVoice != null, Is.True);
            DxAudioMixMonitorWindow monitor = made.Track(ScriptableObject.CreateInstance<DxAudioMixMonitorWindow>());
            monitor.SelectPlayers(sfx, music);

            monitor.SetPlayerAudition(forSfx: true, -6f, muted: false, solo: true);
            Assert.That(sfxVoice.volume, Is.EqualTo(AudioMath.DecibelsToLinear(-6f)).Within(0.001f));
            Assert.That(musicVoice.volume, Is.Zero);

            monitor.SetPlayerAudition(forSfx: false, 0f, muted: false, solo: true);
            Assert.That(sfxVoice.volume, Is.Zero);
            Assert.That(musicVoice.volume, Is.EqualTo(1f));
            monitor.SetPlayerAudition(forSfx: false, 0f, muted: false, solo: false);
            Assert.That(sfxVoice.volume, Is.EqualTo(AudioMath.DecibelsToLinear(-6f)).Within(0.001f));
            Assert.That(musicVoice.volume, Is.EqualTo(1f));

            monitor.SelectPlayers(null, music);
            Assert.That(sfxVoice.volume, Is.EqualTo(1f));
            monitor.SetPlayerAudition(forSfx: false, -6f, muted: true, solo: false);
            Assert.That(musicVoice.volume, Is.Zero);
            made.DestroyNow(monitor);
            Assert.That(musicVoice.volume, Is.EqualTo(1f));
        }

        [TestCase(false, TestName = "Mix Monitor clears solo when its target is destroyed")]
        [TestCase(true, TestName = "Mix Monitor clears solo when the other player is destroyed")]
        public void MixMonitorClearsSoloWhenEitherPlayerIsDestroyed(bool soloSfx)
        {
            using MadeObjects made = new();
            SfxPlayer sfx = SfxPlayer(made, SfxLibrary.Create(new() { VoiceCount = 1 }));
            MusicPlayer music = MusicPlayer(made);
            DxAudioMixMonitorWindow monitor = made.Track(ScriptableObject.CreateInstance<DxAudioMixMonitorWindow>());
            monitor.SelectPlayers(sfx, music);
            monitor.SetPlayerAudition(forSfx: soloSfx, 0f, muted: false, solo: true);
            Assert.That(monitor.HasPlayerSolo, Is.True);

            made.DestroyNow(music.gameObject);
            monitor.RefreshPlayerAudition();

            Assert.That(monitor.HasPlayerSolo, Is.False);
        }

        [Test]
        public void PlayerVolumeSurvivesLibraryChangesAndAppliesToNewVoices()
        {
            using MadeObjects made = new();
            MusicTrack track = made.Track(MusicTrack.Create(new MusicTrackOptions(Clip(made)) { Context = "town" }));
            SfxCue cue = Cue(made, loop: false, key: "hit");
            SfxPlayer sfx = SfxPlayer(made, SfxLibrary.Create(new(cue) { VoiceCount = 1 }));
            MusicPlayer music = MusicPlayer(made);
            music.Library = made.Track(MusicLibrary.Create(new(track)));

            sfx.Volume = 0.25f;
            music.Volume = 0.75f;
            sfx.Library = made.Track(SfxLibrary.Create(new(cue) { VoiceCount = 2 }));
            music.Library = made.Track(MusicLibrary.Create(new(track) { FadeInSeconds = 0f }));

            Assert.That(sfx.Play("hit"), Is.True);
            Assert.That(music.PlayContext("town"), Is.True);
            Assert.That(sfx.Volume, Is.EqualTo(0.25f));
            Assert.That(music.Volume, Is.EqualTo(0.75f));
            AudioSource sfxVoice = PlayingSource(sfx);
            AudioSource musicVoice = PlayingSource(music);
            Assert.That(sfxVoice != null && musicVoice != null);
            Assert.That(sfxVoice.volume, Is.EqualTo(0.25f).Within(0.001f));
            Assert.That(musicVoice.volume, Is.EqualTo(0.75f).Within(0.001f));
        }

        [TestCase(float.NaN)]
        [TestCase(float.PositiveInfinity)]
        [TestCase(float.NegativeInfinity)]
        public void NonFiniteMusicDurationsApplyAndReleaseImmediately(float duration)
        {
            using MadeObjects made = new();
            MusicPlayer player = MusicPlayer(made);
            MusicLibrary library = made.Track(MusicLibrary.Create(new() { FadeInSeconds = duration, FadeOutSeconds = duration }));
            MusicDuck duck = made.Track(
                MusicDuck.Create(
                    new(MusicDuckHolders.One)
                    {
                        VolumeScale = 0.5f,
                        ApplySeconds = duration,
                        ReleaseSeconds = duration,
                    }
                )
            );
            Assert.That(library.FadeInSeconds, Is.Zero);
            Assert.That(library.FadeOutSeconds, Is.Zero);
            Assert.That(duck.ApplySeconds, Is.Zero);
            Assert.That(duck.ReleaseSeconds, Is.Zero);

            MusicDuckLease lease = player.Duck(duck);
            Assert.That(player.Attenuation.volumeScale, Is.EqualTo(0.5f).Within(0.001f));
            Assert.That(player.Release(lease), Is.True);
            Assert.That(player.Attenuation.volumeScale, Is.EqualTo(1f).Within(0.001f));
        }

        [Test]
        public void DucksComposeRampAndRelease()
        {
            using MadeObjects made = new();
            MusicPlayer player = MusicPlayer(made);
            MusicDuck menu = made.Track(
                MusicDuck.Create(
                    new(MusicDuckHolders.One)
                    {
                        VolumeScale = 0.5f,
                        ApplySeconds = 1f,
                        ReleaseSeconds = 2f,
                    }
                )
            );
            MusicDuck dialogue = made.Track(
                MusicDuck.Create(
                    new(MusicDuckHolders.Many)
                    {
                        VolumeScale = 0.2f,
                        LowPassCutoffHz = 1_000f,
                        ApplySeconds = 0f,
                    }
                )
            );

            MusicDuckLease menuLease = player.Duck(menu);
            Assert.That(player.Attenuation.volumeScale, Is.EqualTo(1f).Within(0.001f), "a duck ramps rather than jumps");
            player.Tick(1f);
            Assert.That(player.Attenuation.volumeScale, Is.EqualTo(0.5f).Within(0.001f));

            GameObject speaker = made.Track(new GameObject("speaker"));
            _ = player.Duck(dialogue, speaker);
            Assert.That(player.Attenuation, Is.EqualTo(new MusicAttenuation(0.2f, 1_000f, MusicAttenuation.OpenHighPassCutoffHz)));
            Assert.That(player.IsDucked(dialogue), Is.True);

            made.DestroyNow(speaker);
            player.Tick(0.5f);
            Assert.That(player.IsDucked(dialogue), Is.False, "a holder destroyed without releasing is released for it");
            Assert.That(player.TargetAttenuation, Is.EqualTo(menu.Attenuation));

            player.Tick(10f);
            Assert.That(player.Release(menuLease), Is.True);
            player.Tick(1f);
            Assert.That(player.Attenuation.volumeScale, Is.InRange(0.5f, 1f), "halfway through the menu's two-second release");
            player.Tick(1f);
            Assert.That(player.Attenuation, Is.EqualTo(MusicAttenuation.Unattenuated));
        }

        [Test]
        public void OverridesAndContextsChooseTheMusic()
        {
            using MadeObjects made = new();
            MusicTrack town = made.Track(MusicTrack.Create(new MusicTrackOptions(Clip(made)) { Context = "town" }));
            MusicTrack boss = made.Track(MusicTrack.Create(new MusicTrackOptions(Clip(made))));
            MusicPlayer player = MusicPlayer(made);
            player.Library = made.Track(MusicLibrary.Create(new(town) { FadeInSeconds = 0f, FadeOutSeconds = 0f }));

            Assert.That(player.PlayContext("cave"), Is.False);
            Assert.That(player.Current == null);
            Assert.That(player.PlayContext("town"), Is.True);
            Assert.That(player.Current, Is.SameAs(town));

            using (player.Override(boss))
            {
                Assert.That(player.Current, Is.SameAs(boss));
                Assert.That(player.IsOverridden, Is.True);
            }

            Assert.That(player.Current, Is.SameAs(town), "disposing the lease hands back");
            player.Stop();
            Assert.That(player.Current == null);
        }

        [Test]
        public void ADestroyedOverrideTrackHandsTheMusicBack()
        {
            using MadeObjects made = new();
            MusicTrack town = made.Track(MusicTrack.Create(new MusicTrackOptions(Clip(made)) { Context = "town" }));
            MusicTrack boss = made.Track(MusicTrack.Create(new MusicTrackOptions(Clip(made))));
            List<MusicTrack> heard = new();
            MusicOverride<MusicTrack> selection = new(heard.Add);
            _ = selection.SetContextTrack(town);
            MusicOverrideLease lease = selection.Take(boss);

            made.DestroyNow(boss);

            Assert.That(selection.Current, Is.SameAs(town), "a destroyed override no longer counts");
            Assert.That(selection.Take(boss).IsValid, Is.False, "a destroyed track is refused");
            Assert.That(selection.Release(lease), Is.True, "the player still plays the destroyed track");
            Assert.That(heard, Has.Count.EqualTo(3));
            Assert.That(heard[2], Is.SameAs(town), "the release hands the music back");
        }

        [Test]
        public void PausingHoldsEachPlayerAtItsPlayheadAndResumingContinues()
        {
            using MadeObjects made = new();
            MusicTrack town = made.Track(MusicTrack.Create(new MusicTrackOptions(Clip(made)) { Context = "town" }));
            MusicPlayer music = MusicPlayer(made);
            music.Library = made.Track(MusicLibrary.Create(new(town) { FadeInSeconds = 0f, FadeOutSeconds = 0f }));
            SfxCue hum = Cue(made, loop: true);
            SfxPlayer sfx = SfxPlayer(made, SfxLibrary.Create(new(hum) { VoiceCount = 2, LoopingVoiceLimit = 1 }));
            Assert.That(music.PlayContext("town"), Is.True);
            Assert.That(sfx.TryPlayLooping(hum, out SfxVoiceHandle loop), Is.True);
            try
            {
                sfx.Muted = true;

                AudioSource musicSource = PlayingSource(music);
                AudioSource sfxSource = PlayingSource(sfx);
                Assert.That(musicSource != null && sfxSource != null, "both players sound before the pause");
                music.Paused = true;
                sfx.Paused = true;
                musicSource.timeSamples = 2_000;
                sfxSource.timeSamples = 1_000;

                Assert.That(musicSource.isPlaying, Is.False, "a paused voice stops sounding");
                Assert.That(sfxSource.isPlaying, Is.False);
                Assert.That(musicSource.timeSamples, Is.EqualTo(2_000), "the music is held at its playhead");
                Assert.That(sfxSource.timeSamples, Is.EqualTo(1_000), "the loop is held at its playhead");
                Assert.That(sfx.HeldVoiceCount, Is.EqualTo(1), "a pause is not a stop");

                Playhead resumed = Playhead.Mark();
                music.Paused = false;
                sfx.Paused = false;

                Assert.That(musicSource.isPlaying, Is.True);
                Assert.That(sfxSource.isPlaying, Is.True);
                resumed.AssertFrom(musicSource, 2_000);
                resumed.AssertFrom(sfxSource, 1_000);
                Assert.That(sfx.HeldVoiceCount, Is.EqualTo(1), "the loop keeps its lease");
                Assert.That(sfx.Muted, Is.True, "the sound setting survives a pause");
            }
            finally
            {
                _ = sfx.Stop(loop);
            }
        }

        [Test]
        public void VoicesStartedDuringAPauseWaitAtTheirStart()
        {
            using MadeObjects made = new();
            MusicTrack town = made.Track(MusicTrack.Create(new MusicTrackOptions(Clip(made)) { Context = "town" }));
            MusicPlayer music = MusicPlayer(made);
            music.Library = made.Track(MusicLibrary.Create(new(town) { FadeInSeconds = 0f, FadeOutSeconds = 0f }));
            SfxCue hit = Cue(made, loop: false, key: "hit");
            SfxPlayer sfx = SfxPlayer(made, SfxLibrary.Create(new(hit) { VoiceCount = 1 }));
            music.Paused = true;
            sfx.Paused = true;

            Assert.That(music.PlayContext("town"), Is.True);
            Assert.That(sfx.Play(hit), Is.True);
            AudioSource musicVoice = SourceWithClip(music, town.Clip);
            Assert.That(hit.TryGetPlayableVariant(0, out SfxVariant variant), Is.True);
            AudioSource sfxVoice = SourceWithClip(sfx, variant.Clip);

            Assert.That(musicVoice != null && sfxVoice != null, "a started voice holds its clip while paused");
            Assert.That(musicVoice.isPlaying, Is.False, "music started during a pause waits");
            Assert.That(sfxVoice.isPlaying, Is.False, "a cue started during a pause waits");
            Assert.That(musicVoice.timeSamples, Is.Zero);
            Assert.That(sfxVoice.timeSamples, Is.Zero);

            music.Paused = false;
            sfx.Paused = false;
            Assert.That(musicVoice.isPlaying, Is.True);
            Assert.That(sfxVoice.isPlaying, Is.True);
        }

        [Test]
        public void ACueStartedDuringAPauseMayReuseAPausedOneShot()
        {
            using MadeObjects made = new();
            SfxCue hit = Cue(made, loop: false, key: "hit");
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(hit) { VoiceCount = 1 }));
            Assert.That(player.Play(hit), Is.True);
            player.Paused = true;

            Assert.That(player.Play(hit), Is.True, "a paused one-shot is not audible, so its voice can be reused");
            Assert.That(player.DropCounts.Total, Is.Zero);
            Assert.That(player.VoiceCount, Is.EqualTo(1));
            Assert.That(PlayingSource(player) == null, "the reused voice waits at its start");
        }

        [Test]
        public void RetryingAKeyAfterFailedSetupCannotPlayTheOldBankOnTheNewVoices()
        {
            using MadeObjects made = new();
            SfxCue before = Cue(made, loop: false, key: "step");
            SfxCue after = Cue(made, loop: false, key: "step");
            SfxPlayer player = made.Track(new GameObject("Key retry")).AddComponent<SfxPlayer>();
            SfxLibrary first = made.Track(SfxLibrary.Create(new(before) { VoiceCount = 1 }));
            SfxLibrary second = made.Track(SfxLibrary.Create(new(after) { VoiceCount = 1 }));
            int attempt = 0;
            player.RandomFactory = _ =>
            {
                Assert.That(player.Warm(before), Is.False, "The hosts do not exist yet.");
                if (++attempt == 1)
                {
                    throw new System.InvalidOperationException();
                }
                if (attempt == 2)
                {
                    player.Library = second;
                }
                return new DrawOnce();
            };
            Assert.Throws<System.InvalidOperationException>(() => player.Library = first);
            Assert.That(player.Play("step"), Is.False);
            Assert.That(player.DropCounts.noVoice, Is.EqualTo(1));
            Assert.That(player.Play("step"), Is.True);
            Assert.That(player.GetMonitorSource(0).clip == after.Variants[0].Clip, Is.True);
        }

        [TestCase(true, false)]
        [TestCase(false, false)]
        [TestCase(true, true)]
        [TestCase(false, true)]
        public void AReplacementBusReachesEveryVoice(bool building, bool remove)
        {
            using MadeObjects made = new();
            SfxCue cue = Cue(made, loop: true);
            SfxLibrary bank = made.Track(SfxLibrary.Create(new(cue) { VoiceCount = 3 }));
            SfxPlayer player = made.Track(new GameObject("Bus replacement")).AddComponent<SfxPlayer>();
            ReleaseRecording effect = made.Track(ScriptableObject.CreateInstance<ReleaseRecording>());
            DspChainAsset requested = made.Track(DspChainAsset.Create(new(effect)));
            DspChainAsset next = remove ? null : made.Track(DspChainAsset.Create(new(made.Track(DspLimiterAsset.Create(DspLimiterOptions.Default)))));
            effect.release = () =>
            {
                Assert.That(player.TryPlayDrivenLoop(cue, out _), Is.False);
                if (remove)
                {
                    made.DestroyNow(requested);
                }
                else
                {
                    player.BusChain = next;
                }
            };
            if (!building)
            {
                player.Library = bank;
            }
            player.BusChain = requested;
            if (building)
            {
                player.Library = bank;
            }
            Assert.That(player.BusChain == next, Is.True);
            AudioFilterHost[] hosts = player.GetComponentsInChildren<AudioFilterHost>();
            Assert.That(hosts, Has.Length.EqualTo(3));
            foreach (AudioFilterHost host in hosts)
            {
                Assert.That(host.BusChain == next, Is.True);
                Assert.That(host.LiveBusChain == null, Is.EqualTo(remove));
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ARejectedBusLeavesVoicesPlayingAndAllowsNewStarts(bool replace)
        {
            using MadeObjects made = new();
            SfxCue cue = Cue(made, loop: true);
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(cue) { VoiceCount = 3, LoopingVoiceLimit = 3 }));
            DspChainAsset original = made.Track(DspChainAsset.Create(new(made.Track(DspLimiterAsset.Create(DspLimiterOptions.Default)))));
            player.BusChain = original;
            Assert.That(player.TryPlayLooping(cue, out SfxVoiceHandle held), Is.True);
            ReleaseRecording effect = made.Track(ScriptableObject.CreateInstance<ReleaseRecording>());
            DspChainAsset rejected = made.Track(DspChainAsset.Create(new(effect)));
            effect.release = () =>
            {
                if (replace)
                {
                    player.BusChain = null;
                }
                throw new System.InvalidOperationException();
            };

            Assert.Throws<System.InvalidOperationException>(() => player.BusChain = rejected);
            AudioFilterHost[] hosts = player.GetComponentsInChildren<AudioFilterHost>();
            Assert.That(hosts, Has.Length.EqualTo(3));
            foreach (AudioFilterHost host in hosts)
            {
                Assert.That(host.BusChain == original, Is.True);
            }
            Assert.That(player.TryPlayDrivenLoop(cue, out SfxVoiceHandle started), Is.True);
            Assert.That(player.IsLoopHeld(held), Is.True);
            DspChainAsset expected = replace ? null : original;
            Assert.That(player.BusChain == expected, Is.True);
            foreach (AudioFilterHost host in hosts)
            {
                Assert.That(host.BusChain == expected, Is.True);
            }
            Assert.That(player.Stop(started), Is.True);
            Assert.That(player.Stop(held), Is.True);
        }

        [Test]
        public void ACancelledStealReleasesTheStoppedOneShotDuringPause()
        {
            using MadeObjects made = new();
            SfxCue high = Cue(made, loop: false, priority: SfxPriority.High);
            SfxCue low = Cue(made, loop: false, priority: SfxPriority.Low);
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(high, low) { VoiceCount = 1 }));
            AudioClip clip = Clip(made);
            ReleaseRecording effect = made.Track(ScriptableObject.CreateInstance<ReleaseRecording>());
            effect.release = () => made.DestroyNow(clip);
            DspChainAsset chain = made.Track(DspChainAsset.Create(new(effect)));
            SfxCue cold = made.Track(
                SfxCue.Create(
                    new SfxCueOptions(new[] { new SfxVariant(clip) })
                    {
                        Priority = SfxPriority.High,
                        Loop = true,
                        Chain = chain,
                    }
                )
            );

            Assert.That(player.Play(high), Is.True);
            player.Paused = true;
            Assert.That(player.TryPlayLooping(cold, out SfxVoiceHandle handle), Is.False);
            AssertRejected(player, handle);
            Assert.That(player.TryGetVoiceState(0, out SfxVoiceState state, out _), Is.True);
            Assert.That(state.IsFree, Is.True);
            Assert.That(player.Play(low), Is.True);
            player.Paused = false;
            Assert.That(PlayingSource(player) != null, Is.True);
        }

        [Test]
        public void ALowerPriorityCueDoesNotReplaceAPausedOneShot()
        {
            using MadeObjects made = new();
            SfxCue high = Cue(made, loop: false, key: "high", priority: SfxPriority.High);
            SfxCue low = Cue(made, loop: false, key: "low", priority: SfxPriority.Low);
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(high, low) { VoiceCount = 1 }));
            Assert.That(player.Play(high), Is.True);
            player.Paused = true;

            Assert.That(player.Play(low), Is.False, "the paused High cue will resume, so Low cannot take its voice");
            Assert.That(player.DropCounts.Total, Is.EqualTo(1));
        }

        [TestCase(true, TestName = "The Mix Monitor keeps the sampled victim through two steals")]
        [TestCase(false, TestName = "The Mix Monitor leaves no cut after a dropped cue and ordinary reuse")]
        public void TheMixMonitorMarksOnlyThePlaybackThatWasStolen(bool steal)
        {
            using MadeObjects made = new();
            SfxCue first = Cue(made, loop: false, priority: SfxPriority.Low);
            SfxCue next = Cue(made, loop: false, priority: SfxPriority.Medium);
            SfxCue last = Cue(made, loop: false, priority: SfxPriority.High);
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(first, next, last) { VoiceCount = 1 }));
            DxAudioMixMonitorWindow monitor = made.Track(ScriptableObject.CreateInstance<DxAudioMixMonitorWindow>());
            monitor.SelectPlayers(player, null);

            Assert.That(player.Play(first), Is.True);
            AudioSource source = PlayingSource(player);
            Assert.That(source != null, Is.True);
            monitor.SamplePlayer();
            int victimFrame = monitor.Timeline.Count - 1;

            if (steal)
            {
                Assert.That(player.Play(next), Is.True);
            }
            else
            {
                Assert.That(player.Play(first), Is.False);
                source.Stop();
            }

            Assert.That(player.Play(last), Is.True);
            source.Stop();
            monitor.SamplePlayer();
            monitor.SamplePlayer();

            Assert.That(monitor.Timeline.VoiceWasStolen(victimFrame, 0, 1d), Is.EqualTo(steal));
            Assert.That(monitor.Timeline.VoiceWasStolen(victimFrame + 1, 0, 1d), Is.False);
        }

        [TestCase(float.NaN)]
        [TestCase(float.PositiveInfinity)]
        [TestCase(float.NegativeInfinity)]
        public void AnInvalidFrameCannotMoveTheStopDeadline(float seconds)
        {
            using MadeObjects made = new();
            MusicTrack town = made.Track(MusicTrack.Create(new MusicTrackOptions(Clip(made)) { Context = "town" }));
            MusicPlayer player = MusicPlayer(made);
            player.Library = made.Track(MusicLibrary.Create(new(town) { FadeInSeconds = 0f, FadeOutSeconds = 1f }));
            Assert.That(player.PlayContext("town"), Is.True);
            player.Paused = true;
            player.Stop();

            player.Tick(seconds);
            player.Tick(0.5f);
            Assert.That(player.TryObserveDeck(0, out MusicTrack fading, out float fade), Is.True);
            Assert.That(fading, Is.SameAs(town));
            Assert.That(fade, Is.EqualTo(0.5f).Within(0.001f));
            player.Tick(0.5f);
            Assert.That(player.TryObserveDeck(0, out _, out _), Is.False);
        }

        [Test]
        public void TheMusicPlayerReportsOneStopWhenItStopsWhilePaused()
        {
            using MadeObjects made = new();
            MusicTrack town = made.Track(MusicTrack.Create(new MusicTrackOptions(Clip(made)) { Context = "town" }));
            MusicPlayer player = MusicPlayer(made);
            player.Library = made.Track(MusicLibrary.Create(new(town) { FadeInSeconds = 0f, FadeOutSeconds = 0f }));
            int stops = 0;
            player.Stopped += () =>
            {
                ++stops;
            };
            Assert.That(player.PlayContext("town"), Is.True);
            player.Paused = true;

            player.Stop();

            Assert.That(stops, Is.EqualTo(1), "one stop is one fact");
            Assert.That(player.Current == null);
            player.Paused = false;
            player.Tick(1f);
            Assert.That(stops, Is.EqualTo(1), "finishing the fade reports nothing more");
        }

        [Test]
        public void ANonLoopingTrackReportsStoppedWhenItEnds()
        {
            using MadeObjects made = new();
            MusicTrack sting = made.Track(MusicTrack.Create(new MusicTrackOptions(Clip(made)) { Context = "sting", Loop = false }));
            MusicPlayer player = MusicPlayer(made);
            player.Library = made.Track(MusicLibrary.Create(new(sting) { FadeInSeconds = 0f, FadeOutSeconds = 0f }));
            int stops = 0;
            player.Stopped += () =>
            {
                ++stops;
            };
            Assert.That(player.PlayContext("sting"), Is.True);
            AudioSource source = PlayingSource(player);
            Assert.That(source != null);

            source.Stop();
            player.Tick(0.1f);

            Assert.That(player.IsPlaying, Is.False, "a finished track is no longer sounding");
            Assert.That(stops, Is.EqualTo(1));
            Assert.That(player.PlayContext("sting"), Is.True, "the same context can start again");
            Assert.That(player.IsPlaying, Is.True);
        }

        [Test]
        public void TheMusicPlayerReportsTheTrackThatPlaysAndTheStop()
        {
            using MadeObjects made = new();
            MusicTrack town = made.Track(MusicTrack.Create(new MusicTrackOptions(Clip(made)) { Context = "town" }));
            MusicPlayer player = MusicPlayer(made);
            player.Library = made.Track(MusicLibrary.Create(new(town) { FadeInSeconds = 0f, FadeOutSeconds = 0f }));
            List<MusicTrack> changed = new();
            int stops = 0;
            player.TrackChanged += changed.Add;
            player.Stopped += () =>
            {
                ++stops;
            };

            Assert.That(player.PlayContext("town"), Is.True);
            Assert.That(changed, Is.EqualTo(new[] { town }), "the change names the track that plays");

            player.Stop();
            Assert.That(stops, Is.EqualTo(1));
            Assert.That(player.Current == null);
        }

        [Test]
        public void ContextTakeSelectionKeepsRepeatHistoryPerGroup()
        {
            using MadeObjects made = new();
            AudioClip woodA = Clip(made);
            AudioClip woodB = Clip(made);
            AudioClip tileA = Clip(made);
            SfxCue footstep = made.Track(
                SfxCue.Create(
                    new SfxCueOptions(
                        new[]
                        {
                            new SfxVariant(new(woodA) { Context = "wood/walk" }),
                            new SfxVariant(new(woodB) { Context = "wood/walk" }),
                            new SfxVariant(new(tileA) { Context = "tile/walk" }),
                            new SfxVariant(new() { Context = "ice/walk" }),
                        }
                    )
                    {
                        Key = "footstep",
                        MinimumIntervalSeconds = 0f,
                    }
                )
            );
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(footstep) { VoiceCount = 4 }));

            Assert.That(footstep.PlayableVariantCountFor("wood/walk"), Is.EqualTo(2));
            Assert.That(footstep.PlayableVariantCountFor("tile/walk"), Is.EqualTo(1));
            Assert.That(footstep.PlayableVariantCountFor("ice/walk"), Is.Zero);
            Assert.That(footstep.HasPlayableVariantFor("ice/walk"), Is.False);
            Assert.That(footstep.HasPlayableVariantFor("stone/run"), Is.False);

            List<SfxDropReason> drops = new();
            player.CueDropped += (_, reason) => drops.Add(reason);

            Assert.That(player.Play(footstep, new SfxPlayOptions { Context = "ice/walk" }), Is.False);
            Assert.That(player.Play("footstep", new SfxPlayOptions { Context = "stone/run" }), Is.False);
            Assert.That(player.Play("footstep", new SfxPlayOptions { Context = string.Empty }), Is.False, "an empty context names the untagged takes");
            Assert.That(player.Play(footstep, new SfxPlayOptions { Context = string.Empty }), Is.False);
            Assert.That(drops, Is.EqualTo(new[] { SfxDropReason.NotPlayable, SfxDropReason.NotPlayable, SfxDropReason.NotPlayable, SfxDropReason.NotPlayable }));

            Assert.That(player.Play(footstep, new SfxPlayOptions { Context = "wood/walk" }), Is.True);
            AudioClip firstWood = player.GetComponentsInChildren<AudioSource>()[0].clip;
            Assert.That(firstWood == woodA || firstWood == woodB, Is.True);

            Assert.That(player.Play("footstep", new SfxPlayOptions { Context = "tile/walk" }), Is.True);
            AudioClip playedTile = player.GetComponentsInChildren<AudioSource>()[1].clip;
            Assert.That(playedTile == tileA, Is.True);

            Assert.That(player.Play(footstep, new SfxPlayOptions { Context = "wood/walk" }), Is.True);
            AudioClip secondWood = player.GetComponentsInChildren<AudioSource>()[2].clip;
            Assert.That(secondWood == woodA || secondWood == woodB, Is.True);
            Assert.That(secondWood == firstWood, Is.False, "wood, tile, wood must play both wood takes");

            // Unfiltered Play (including default position) remains unambiguous and unchanged.
            Assert.That(player.Play(footstep, new Vector3(0f, 0f, 0f)), Is.True);
            AudioClip unfiltered = player.GetComponentsInChildren<AudioSource>()[3].clip;
            Assert.That(unfiltered == woodA || unfiltered == woodB || unfiltered == tileA, Is.True);
        }

        [Test]
        public void ContextTakeSelectionSharesThePerCueRateLimitAndDoesNotSpendItOnMiss()
        {
            using MadeObjects made = new();
            AudioClip wood = Clip(made);
            AudioClip tile = Clip(made);
            SfxCue footstep = made.Track(
                SfxCue.Create(
                    new SfxCueOptions(new[] { new SfxVariant(new(wood) { Context = "wood/run" }), new SfxVariant(new(tile) { Context = "tile/run" }) })
                    {
                        Key = "footstep-rate",
                        MinimumIntervalSeconds = 60f,
                    }
                )
            );
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(footstep) { VoiceCount = 2 }));
            List<SfxDropReason> drops = new();
            player.CueDropped += (_, reason) => drops.Add(reason);

            // A missing context must not spend the cue's rate-limit window.
            Assert.That(player.Play(footstep, new SfxPlayOptions { Context = "missing" }), Is.False);
            Assert.That(player.Play(footstep, new SfxPlayOptions { Context = "wood/run" }), Is.True);
            // A different context on the same cue is still rate-limited per cue.
            Assert.That(player.Play(footstep, new SfxPlayOptions { Context = "tile/run" }), Is.False);
            Assert.That(drops, Is.EqualTo(new[] { SfxDropReason.NotPlayable, SfxDropReason.Throttled }));
        }

        [Test]
        public void ContextTakeSelectionSupportsLoopsAndShuffleAndFollowsTake()
        {
            using MadeObjects made = new();
            AudioClip woodA = Clip(made);
            AudioClip woodB = Clip(made);
            AudioClip tileA = Clip(made);
            AudioClip followWoodA = Clip(made);
            AudioClip followWoodB = Clip(made);
            SfxCue leader = made.Track(
                SfxCue.Create(
                    new SfxCueOptions(
                        new[] { new SfxVariant(new(woodA) { Context = "wood" }), new SfxVariant(new(woodB) { Context = "wood" }), new SfxVariant(new(tileA) { Context = "tile" }) }
                    )
                    {
                        Variation = new SfxVariation { UseShuffle = true },
                        MinimumIntervalSeconds = 0f,
                    }
                )
            );
            SfxCue follower = made.Track(
                SfxCue.Create(
                    new SfxCueOptions(new[] { new SfxVariant(new(followWoodA) { Context = "wood" }), new SfxVariant(new(followWoodB) { Context = "wood" }) })
                    {
                        MinimumIntervalSeconds = 0f,
                        FollowsTakeOf = leader,
                    }
                )
            );
            SfxCue loopCue = made.Track(
                SfxCue.Create(
                    new SfxCueOptions(new[] { new SfxVariant(new(woodA) { Context = "wood" }), new SfxVariant(new(tileA) { Context = "tile" }) })
                    {
                        MinimumIntervalSeconds = 0f,
                        Loop = true,
                    }
                )
            );
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(leader, follower, loopCue) { VoiceCount = 4, LoopingVoiceLimit = 2 }));

            SfxPlayOptions wood = new() { Context = "wood" };
            SfxPlayOptions tile = new() { Context = "tile" };
            Assert.That(player.Play(leader, wood), Is.True);
            AudioSource[] voices = player.GetComponentsInChildren<AudioSource>();
            AudioClip firstWood = voices[0].clip;
            bool leaderPlayedA = firstWood == woodA;
            Assert.That(player.Play(follower, wood), Is.True);
            Assert.That(voices[1].clip == (leaderPlayedA ? followWoodA : followWoodB), Is.True);

            // Interleaving another context must not disturb the wood shuffle cycle.
            Assert.That(player.Play(leader, tile), Is.True);
            Assert.That(voices[2].clip == tileA, Is.True);
            Assert.That(player.Play(leader, wood.WithPosition(new Vector3(1f, 0f, 0f))), Is.True);
            Assert.That(voices[3].clip == (leaderPlayedA ? woodB : woodA), Is.True);
            player.StopAll();

            Assert.That(player.TryPlayLooping(loopCue, tile.WithPosition(new Vector3(2f, 0f, 0f)), out SfxVoiceHandle loopHandle), Is.True);
            Assert.That(voices[0].clip == tileA, Is.True);
            Assert.That(player.TryPlayDrivenLoop(loopCue, wood.WithPosition(new Vector3(3f, 0f, 0f)), out SfxVoiceHandle drivenHandle), Is.True);
            Assert.That(voices[1].clip == woodA, Is.True);
            Assert.That(player.TryPlayLooping(loopCue, new SfxPlayOptions { Context = "missing" }, out _), Is.False);
            Assert.That(player.Stop(loopHandle), Is.True);
            Assert.That(player.Stop(drivenHandle), Is.True);

            // An empty context matches untagged variants, and a take from a recipe keeps its context tag.
            DspKickDrumAsset kick = made.Track(DspKickDrumAsset.Create(new DspKickDrumOptions { FrequencyHz = 60f }));
            DspGraphAsset recipeGraph = made.Track(DspGraphAsset.Create(new DspGraphOptions { Nodes = new[] { DspGraphNode.ForSource("kick", kick) }, OutputNode = "kick" }));
            SfxRenderRecipe recipe = new(
                new(recipeGraph)
                {
                    Seed = 7UL,
                    LengthSeconds = 0.05f,
                    SampleRate = 16_000,
                    Channels = 1,
                }
            );
            SfxVariant untagged = new(woodA);
            SfxVariant syntheticContext = new(new(recipe) { Context = "metal" });
            Assert.That(untagged.Context, Is.Empty);
            Assert.That(syntheticContext.Context, Is.EqualTo("metal"));
            SfxCue mixed = made.Track(SfxCue.Create(new SfxCueOptions(new[] { untagged, syntheticContext }) { Key = "mixed", MinimumIntervalSeconds = 0f }));
            SfxPlayer mixedPlayer = SfxPlayer(made, SfxLibrary.Create(new(mixed) { VoiceCount = 2 }));
            Assert.That(mixedPlayer.Play(mixed, new SfxPlayOptions { Context = string.Empty }), Is.True);
            Assert.That(mixedPlayer.GetComponentsInChildren<AudioSource>()[0].clip == woodA, Is.True);
            Assert.That(mixedPlayer.Play("mixed", new SfxPlayOptions { Context = "metal", Position = Vector3.zero }), Is.True);
            Assert.That(mixedPlayer.GetComponentsInChildren<AudioSource>()[1].clip != null, Is.True);
            Assert.That(mixedPlayer.GetComponentsInChildren<AudioSource>()[1].clip == woodA, Is.False);
        }

        [Test]
        public void CentredCachesFallbackListenerAndReResolvesAfterDestruction()
        {
            using MadeObjects made = new();
            List<Camera> disabledMainCameras = new();
            Camera existing = Camera.main;
            while (existing != null)
            {
                disabledMainCameras.Add(existing);
                existing.enabled = false;
                existing = Camera.main;
            }

            try
            {
                AudioClip clip = Clip(made);
                SfxCueOptions oneShotOptions = new(new[] { new SfxVariant(clip) })
                {
                    MinimumIntervalSeconds = 0f,
                    SpatialBlend = 1f,
                    HeardCentred = true,
                };
                SfxCueOptions loopOptions = new(new[] { new SfxVariant(clip) })
                {
                    Loop = true,
                    SpatialBlend = 1f,
                    HeardCentred = true,
                };
                SfxCue oneShot = made.Track(SfxCue.Create(in oneShotOptions));
                SfxCue loopCue = made.Track(SfxCue.Create(in loopOptions));
                SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(oneShot, loopCue) { VoiceCount = 2, LoopingVoiceLimit = 1 }));

                GameObject cameraAObject = made.Track(new GameObject("Centred Camera A"));
                cameraAObject.tag = "MainCamera";
                cameraAObject.transform.position = new Vector3(1f, 0f, 0f);
                cameraAObject.transform.rotation = Quaternion.identity;
                _ = cameraAObject.AddComponent<Camera>();
                AudioListener listenerA = made.Track(cameraAObject.AddComponent<AudioListener>());

                Assert.That(player.Play(oneShot, new Vector3(4f, 4f, 0f)), Is.True);
                AudioSource voice0 = player.GetMonitorSource(0);
                Assert.That(voice0.transform.position, Is.EqualTo(new Vector3(1f, 0f, 5f)));
                voice0.Stop();

                // Swap MainCamera while listenerA stays alive: Centred must keep the cached fallback with zero Camera.main repeat.
                cameraAObject.tag = "Untagged";
                GameObject cameraBObject = made.Track(new GameObject("Centred Camera B"));
                cameraBObject.tag = "MainCamera";
                cameraBObject.transform.position = new Vector3(20f, 0f, 0f);
                cameraBObject.transform.rotation = Quaternion.identity;
                _ = cameraBObject.AddComponent<Camera>();
                _ = cameraBObject.AddComponent<AudioListener>();

                Assert.That(player.Play(oneShot, new Vector3(4f, 4f, 0f)), Is.True);
                AudioSource voice1 = player.GetMonitorSource(1);
                Assert.That(voice1.transform.position, Is.EqualTo(new Vector3(1f, 0f, 5f)));
                voice1.Stop();

                Assert.That(player.TryPlayLooping(loopCue, new Vector3(4f, 4f, 0f), out SfxVoiceHandle held), Is.True);
                AudioSource loopVoice = player.GetMonitorSource(held.voice);
                Assert.That(loopVoice.transform.position, Is.EqualTo(new Vector3(1f, 0f, 5f)));

                // Destroy listenerA: Unity == null detects destruction and re-resolves Camera.main (cameraB).
                made.DestroyNow(listenerA);
                Assert.That(player.TrySetPosition(held, new Vector3(23f, 4f, 0f)), Is.True);
                Assert.That(loopVoice.transform.position, Is.EqualTo(new Vector3(20f, 0f, 5f)));
                Assert.That(player.Stop(held), Is.True);

                // Explicit Listener clears the cached fallback so destroying it resolves the current Camera.main.
                GameObject explicitObject = made.Track(new GameObject("Explicit Listener"));
                explicitObject.transform.position = new Vector3(-10f, 0f, 0f);
                explicitObject.transform.rotation = Quaternion.identity;
                AudioListener explicitListener = made.Track(explicitObject.AddComponent<AudioListener>());
                player.Listener = explicitListener;

                Assert.That(player.Play(oneShot, new Vector3(-7f, 4f, 0f)), Is.True);
                AudioSource explicitVoice = player.GetMonitorSource(1);
                Assert.That(explicitVoice.transform.position, Is.EqualTo(new Vector3(-10f, 0f, 5f)));
                explicitVoice.Stop();

                cameraBObject.tag = "Untagged";
                GameObject cameraCObject = made.Track(new GameObject("Centred Camera C"));
                cameraCObject.tag = "MainCamera";
                cameraCObject.transform.position = new Vector3(50f, 0f, 0f);
                cameraCObject.transform.rotation = Quaternion.identity;
                _ = cameraCObject.AddComponent<Camera>();
                _ = cameraCObject.AddComponent<AudioListener>();

                made.DestroyNow(explicitListener);
                Assert.That(player.Play(oneShot, new Vector3(53f, 4f, 0f)), Is.True);
                AudioSource restoredFallbackVoice = player.GetMonitorSource(0);
                Assert.That(restoredFallbackVoice.transform.position, Is.EqualTo(new Vector3(50f, 0f, 5f)));
                restoredFallbackVoice.Stop();

                // Destroying cameraC with no remaining MainCamera returns the raw source position.
                made.DestroyNow(cameraCObject);
                Vector3 rawSource = new(7f, 2f, -3f);
                Assert.That(player.Play(oneShot, rawSource), Is.True);
                AudioSource rawVoice = player.GetMonitorSource(1);
                Assert.That(rawVoice.transform.position, Is.EqualTo(rawSource));
                rawVoice.Stop();
            }
            finally
            {
                foreach (Camera disabledCamera in disabledMainCameras)
                {
                    if (disabledCamera != null)
                    {
                        disabledCamera.enabled = true;
                    }
                }
            }
        }

        [Test]
        public void SinglePassRefreshReclaimsMultipleLostHoldsAtLoopLimitAndSpreadsIdleOneShots()
        {
            using MadeObjects made = new();
            AudioClip lostClipA = Clip(made);
            AudioClip lostClipB = Clip(made);
            AudioClip liveClip = Clip(made);
            SfxCue loopA = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(lostClipA) }) { Loop = true }));
            SfxCue loopB = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(lostClipB) }) { Loop = true }));
            SfxCue loopC = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(liveClip) }) { Loop = true }));
            SfxCue lowOneShot = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(liveClip) }) { Priority = SfxPriority.Low, MinimumIntervalSeconds = 0f }));
            SfxCue highOneShot = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(liveClip) }) { Priority = SfxPriority.High, MinimumIntervalSeconds = 0f }));
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(loopA, loopB, loopC, lowOneShot, highOneShot) { VoiceCount = 4, LoopingVoiceLimit = 2 }));

            Assert.That(player.TryPlayLooping(loopA, out SfxVoiceHandle handleA), Is.True);
            Assert.That(player.TryPlayLooping(loopB, out SfxVoiceHandle handleB), Is.True);
            Assert.That(player.HeldVoiceCount, Is.EqualTo(2));

            // Destroy both loop clips without calling ReclaimLostHolds(); a single TryPlayLooping reclaims both in one pass.
            made.DestroyNow(lostClipA);
            made.DestroyNow(lostClipB);

            Assert.That(player.TryPlayLooping(loopC, out SfxVoiceHandle handleC), Is.True);
            Assert.That(player.HeldVoiceCount, Is.EqualTo(1));
            Assert.That(player.IsLoopHeld(handleA), Is.False);
            Assert.That(player.IsLoopHeld(handleB), Is.False);
            Assert.That(player.IsLoopHeld(handleC), Is.True);
            Assert.That(player.Stop(handleC), Is.True);

            // Zero looping voice limit drops immediately with LoopLimit.
            SfxPlayer zeroLoopPlayer = SfxPlayer(made, SfxLibrary.Create(new(loopC) { VoiceCount = 2, LoopingVoiceLimit = 0 }));
            List<SfxDropReason> drops = new();
            zeroLoopPlayer.CueDropped += (_, reason) => drops.Add(reason);
            Assert.That(zeroLoopPlayer.TryPlayLooping(loopC, out _), Is.False);
            Assert.That(drops, Is.EqualTo(new[] { SfxDropReason.LoopLimit }));

            // With no held loops, idle one-shots advance round-robin and fall back cleanly to arbitration when busy or destroyed.
            player.StopAll();
            SfxPlayer idlePlayer = SfxPlayer(made, SfxLibrary.Create(new(lowOneShot, highOneShot) { VoiceCount = 3 }));
            AudioSource[] voices = idlePlayer.GetComponentsInChildren<AudioSource>();
            Assert.That(idlePlayer.Play(lowOneShot), Is.True);
            Assert.That(voices[0].isPlaying, Is.True);
            Assert.That(idlePlayer.Play(lowOneShot), Is.True);
            Assert.That(voices[1].isPlaying, Is.True);
            Assert.That(idlePlayer.Play(lowOneShot), Is.True);
            Assert.That(voices[2].isPlaying, Is.True);

            // Destroy voice 1 while voices 0 and 2 remain playing: full-pool arbitration skips unusable voice 1 and steals for higher priority.
            made.DestroyNow(made.Track(voices[1].gameObject));
            Assert.That(idlePlayer.Play(lowOneShot), Is.False);
            Assert.That(idlePlayer.Play(highOneShot), Is.True);
            Assert.That(idlePlayer.TryGetVoiceState(1, out SfxVoiceState missingState, out _), Is.True);
            Assert.That(missingState.isUsable, Is.False);
        }

        private sealed class ReleaseRecording : DspEffectAsset
        {
            internal System.Action release;

            public override string Describe()
            {
                return "Release a recording during setup";
            }

            public override DspEffect CreateEffect()
            {
                release?.Invoke();
                release = null;
                return new DspLimiter();
            }
        }

        private sealed class DrawOnce : ISfxRandom
        {
            internal System.Action onDraw;
            internal int count;
            internal double value = 0.5;

            public double NextDouble()
            {
                ++count;
                System.Action draw = onDraw;
                onDraw = null;
                draw?.Invoke();
                return value;
            }
        }
    }
}
