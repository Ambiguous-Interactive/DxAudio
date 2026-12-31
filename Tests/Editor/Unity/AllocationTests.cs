namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System;
    using System.Collections.Generic;
    using System.Text.RegularExpressions;
    using NUnit.Framework;
    using UnityEngine;
    using UnityEngine.TestTools;
    using Stopwatch = System.Diagnostics.Stopwatch;

    /// <summary>Checks managed allocations during warmed play and render calls.</summary>
    /// <remarks>The IL2CPP allocation lane runs this file in a player (#272), so it must not use the editor assembly; <c>EditorAllocationTests</c> holds the editor cases.</remarks>
    public sealed class AllocationTests
    {
        internal const int MeasuredCalls = 100_000;
        internal const int WarmupCalls = 1_024;

        internal const string BaseCategory = "DxAudioAllocationBase";
        internal const string IntegrationCategory = "DxAudioAllocationIntegration";

        internal static SfxPlayer SfxPlayer(MadeObjects made, SfxLibrary library)
        {
            made.Track(library);
            SfxPlayer player = made.Track(new GameObject("sfx")).AddComponent<SfxPlayer>();
            player.Library = library;
            return player;
        }

        internal static SfxCue Cue(MadeObjects made, string key = null, SfxPriority priority = SfxPriority.Medium)
        {
            return made.Track(
                SfxCue.Create(
                    new SfxCueOptions(new[] { new SfxVariant(Clip(made)), new SfxVariant(Clip(made)) })
                    {
                        Key = key,
                        Priority = priority,
                        MinimumIntervalSeconds = 0f,
                        Loop = false,
                    }
                )
            );
        }

        private static void MeasureMusic(string operation, Action update)
        {
            for (int index = 0; index < WarmupCalls; ++index)
            {
                update();
            }

            long start = Stopwatch.GetTimestamp();
            long counted = AllocationCounter.Count(update, MeasuredCalls, out long compiled);
            double mean = (Stopwatch.GetTimestamp() - start) * 1_000_000d / Stopwatch.Frequency / MeasuredCalls;
            AllocationCounter.AssertNoAllocations(counted, compiled, operation);
            TestContext.Out.WriteLine($"Music timing for {operation} on {SystemInfo.processorType}, {MeasuredCalls} calls. Mean {mean:F3} us per call.");
        }

        private static AudioClip Clip(MadeObjects made)
        {
            return made.Track(AudioClip.Create("test clip", 4_000, 1, 8_000, stream: false));
        }

        private static void AssertPooledPlayDoesNotAllocate(MadeObjects made, SfxCue cue)
        {
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(cue) { VoiceCount = 1 }));
            AudioSource voice = player.GetComponentInChildren<AudioSource>();
            Assert.That(voice != null, Is.True, "The cue must use a pooled source.");
            int started = 0;
            void PlayAndRelease()
            {
                if (player.Play(cue))
                {
                    ++started;
                }

                voice.Stop();
            }

            for (int index = 0; index < WarmupCalls; ++index)
            {
                PlayAndRelease();
            }

            Assert.That(started, Is.EqualTo(WarmupCalls));
            started = 0;
            AllocationCounter.AssertNoAllocations(PlayAndRelease, MeasuredCalls, "A pooled Play and release");

            Assert.That(started, Is.EqualTo(MeasuredCalls), "Every measured play must reach the DSP host.");
        }

        [Test]
        public void LiveControlWritesAndReadsReuseTheBoundSlot()
        {
            DspLiveParameterChannel channel = new(1);
            Assert.That(channel.TryBind(new("osc", "gain"), out int slot), Is.True);
            int delivered = 0;
            void UpdateLevel()
            {
                if (channel.TryWrite(new("osc", "gain"), 0.25f) && channel.TryWriteBound(slot, 0.5f) && channel.TryReadNext(out _, out float level) && level == 0.5f)
                {
                    ++delivered;
                }
            }

            for (int index = 0; index < WarmupCalls; ++index)
            {
                UpdateLevel();
            }

            long start = Stopwatch.GetTimestamp();
            long counted = AllocationCounter.Count(UpdateLevel, MeasuredCalls, out long compiled);
            double mean = (Stopwatch.GetTimestamp() - start) * 1_000_000d / Stopwatch.Frequency / MeasuredCalls;
            AllocationCounter.AssertNoAllocations(counted, compiled, "A named write, a slot write and a live read");
            Assert.That(delivered, Is.EqualTo(WarmupCalls + MeasuredCalls));
            Assert.That(channel.CoalescedCount, Is.EqualTo(delivered));
            Assert.That(channel.PendingCount, Is.Zero);
            TestContext.Out.WriteLine($"Live control on {SystemInfo.processorType}, {MeasuredCalls} pairs of writes and one read. Mean {mean:F3} us per update.");
        }

        [Test]
        public void AHitAndItsLevelUseOnlyWarmedSlots()
        {
            DspGraph graph = new();
            Assert.That(graph.TryAddSource(new DspKickDrum(), "kick", out _), Is.True);
            DspLiveGraphProducer producer = new();
            Assert.That(producer.TryPrepare(graph, 48_000, 256, 2, 17UL), Is.True);
            DspLiveParameterChannel channel = new(2);
            Assert.That(channel.TryBind(new("kick", "trigger"), out int hit), Is.True);
            Assert.That(channel.TryBind(new("kick", "accent"), out int level), Is.True);
            Assert.That(producer.WarmParameter(new("kick", "trigger")), Is.True);
            Assert.That(producer.WarmParameter(new("kick", "accent")), Is.True);

            int hits = 0;
            void Strike()
            {
                if (channel.TryWriteBound(level, 0.5f) && channel.TryWriteBound(hit, 1f) && producer.DrainParameters(channel) == 2)
                {
                    ++hits;
                }
            }

            for (int index = 0; index < WarmupCalls; ++index)
            {
                Strike();
            }

            AllocationCounter.AssertNoAllocations(Strike, MeasuredCalls, "Applying a level and a hit");
            Assert.That(hits, Is.EqualTo(WarmupCalls + MeasuredCalls));
            Assert.That(channel.PendingCount, Is.Zero);
        }

        [Test]
        public void UpdatingALiveVoiceReusesTheHighRateRing()
        {
            using MadeObjects made = new();
            GameObject go = made.Track(new GameObject("live"));
            // This test is the only reader, including in a player with a real audio device.
            go.AddComponent<AudioSource>().enabled = false;
            DspLiveVoice voice = go.AddComponent<DspLiveVoice>();
            DspGraph graph = new();
            Assert.That(graph.TryAddSource(new DspPolyBlepOscillator(), "osc", out _), Is.True);
            Assert.That(voice.TryPrepare(graph, 192_000, 2, 17UL, long.MaxValue, out string error), Is.True, error);
            Assert.That(voice.TryBindParameter(new("osc", "gain"), out int level), Is.True);
            Assert.That(voice.StartLive(), Is.True);

            const int Frames = 256;
            float[] block = new float[Frames * 2];
            int calls = 0;
            int updates = 0;
            void Render()
            {
                if ((calls & 31) == 0 && voice.TrySetBoundParameter(level, (calls & 32) == 0 ? 0.125f : 0.5f) && voice.TrySetVolume(0.75f) && voice.TrySetPan(0.25f))
                {
                    ++updates;
                }

                _ = voice.Pump();
                voice.ProcessBuffer(block, 2);
                ++calls;
            }

            for (int index = 0; index < WarmupCalls; ++index)
            {
                Render();
            }

            long start = Stopwatch.GetTimestamp();
            long counted = AllocationCounter.Count(Render, MeasuredCalls, out long compiled);
            double mean = (Stopwatch.GetTimestamp() - start) * 1_000_000d / Stopwatch.Frequency / MeasuredCalls;
            AllocationCounter.AssertNoAllocations(counted, compiled, "Live voice controls, pump and callback");
            Assert.That(calls, Is.EqualTo(WarmupCalls + MeasuredCalls));
            Assert.That(updates, Is.EqualTo((calls + 31) / 32));
            Assert.That(voice.UnderrunCount, Is.EqualTo(0));
            Assert.That(AudioMeasure.MeasureLevel(block, 2).Peak, Is.GreaterThan(0f));
            voice.StopLive();
            TestContext.Out.WriteLine($"Live voice on {SystemInfo.processorType}, {MeasuredCalls} calls at 192 kHz. Mean {mean:F3} us per {Frames} stereo frames.");
        }

        [Test]
        public void ReplacingAnOverrideAndItsBusReusesEveryMusicVoice()
        {
            using MadeObjects made = new();
            MusicTrack town = made.Track(MusicTrack.Create(new MusicTrackOptions(Clip(made))));
            MusicTrack bridge = made.Track(MusicTrack.Create(new MusicTrackOptions(Clip(made))));
            MusicTrack chorus = made.Track(MusicTrack.Create(new MusicTrackOptions(Clip(made))));
            DspChainAsset filter = made.Track(DspChainAsset.Create(new(made.Track(DspDistortionAsset.Create(DspDistortionOptions.Default)))));
            MusicPlayer player = made.Track(new GameObject("music")).AddComponent<MusicPlayer>();
            player.Library = made.Track(MusicLibrary.Create(new(town, bridge, chorus) { FadeInSeconds = 0f, FadeOutSeconds = 0.2f }));
            MusicOverrideLease current = new();
            player.TrackChanged += track =>
            {
                if (track == bridge)
                {
                    current = player.Override(chorus);
                }
            };

            int returned = 0;
            void ChangeMusic()
            {
                player.BusChain = filter;
                MusicOverrideLease previous = player.Override(bridge);
                bool kept = previous.IsValid && !player.ReleaseOverride(previous) && player.Current == chorus;
                bool released = player.ReleaseOverride(current);
                player.BusChain = null;
                player.Tick(0.25f);
                if (kept && released && player.Current == town && player.IsPlaying)
                {
                    ++returned;
                }
            }

            player.Play(town);
            MeasureMusic("override and release", ChangeMusic);
            Assert.That(returned, Is.EqualTo(WarmupCalls + MeasuredCalls));
            MeasureMusic("Tick", () => player.Tick(1f / 60f));
            Assert.That(player.IsPlaying, Is.True);

            MusicTrack retired = made.Track(MusicTrack.Create(new MusicTrackOptions(town.Clip) { Context = "town-retired", VolumeScale = town.VolumeScale }));
            MusicTrack equivalent = made.Track(MusicTrack.Create(new MusicTrackOptions(town.Clip) { Context = "town-copy", VolumeScale = town.VolumeScale }));
            DspChainAsset alternateBus = made.Track(DspChainAsset.Create(new(made.Track(DspDistortionAsset.Create(DspDistortionOptions.Default)))));
            player.BusChain = alternateBus;
            player.BusChain = filter;
            player.BusChain = null;
            player.Play(retired);
            made.DestroyNow(retired);
            player.Play(town);
            MeasureMusic("equivalent track after retirement and warmed bus switch", () =>
            {
                player.BusChain = filter;
                player.Play(equivalent);
                player.BusChain = alternateBus;
                player.Play(town);
                player.BusChain = null;
            });
            Assert.That(player.Current == town, Is.True);
            Assert.That(player.IsPlaying, Is.True);
            player.Stop();
            player.Tick(0.25f);
        }

        [Test]
        [Category(BaseCategory)]
        public void PlayingWithMusicOptionsPitchRampAndNestedOverridesAllocatesNothing()
        {
            using MadeObjects made = new();
            MusicTrack town = made.Track(MusicTrack.Create(new MusicTrackOptions(Clip(made)) { Context = "town" }));
            MusicTrack boss = made.Track(MusicTrack.Create(new MusicTrackOptions(Clip(made)) { Context = "boss" }));
            MusicTrack victory = made.Track(MusicTrack.Create(new MusicTrackOptions(Clip(made)) { Context = "victory" }));
            MusicPlayer player = made.Track(new GameObject("music-options")).AddComponent<MusicPlayer>();
            player.Library = made.Track(MusicLibrary.Create(new(town, boss, victory) { FadeInSeconds = 0.2f, FadeOutSeconds = 0.2f }));
            MusicPlayOptions template = MusicPlayOptions.Default.WithFadeInEase(MusicEase.OutSine).WithFadeOutEase(MusicEase.InOutSine);
            int cycles = 0;

            void Exercise()
            {
                MusicPlayOptions fast = template.WithFadeInSeconds(0.1f).WithFadeOutSeconds(0.1f).WithStartTimeSeconds(0.05f);
                if (player.PlayContext("town", fast))
                {
                    player.SetPitch(0.75f, 0.2f, MusicEase.OutQuad);
                    player.Tick(0.05f);
                    MusicOverrideLease first = player.Override(boss, fast);
                    MusicOverrideLease second = player.Override(victory, fast);
                    bool buriedReleased = !player.ReleaseOverride(first);
                    bool topReleased = player.ReleaseOverride(second);
                    player.Tick(0.05f);
                    player.Pitch = 1f;
                    player.Stop(0.1f, MusicEase.Linear);
                    player.Tick(0.1f);
                    if (buriedReleased && topReleased && !player.IsOverridden)
                    {
                        ++cycles;
                    }
                }
            }

            MeasureMusic("options, pitch ramp, nested overrides, stop and tick", Exercise);
            Assert.That(cycles, Is.EqualTo(WarmupCalls + MeasuredCalls));
        }

        [Test]
        [Category(BaseCategory)]
        public void PlayingAndTickingTrackWithIntroClipAllocatesNothing()
        {
            using MadeObjects made = new();
            AudioClip introA = made.Track(AudioClip.Create("intro-a", 480_000, 1, 8_000, stream: false));
            AudioClip loopA = Clip(made);
            AudioClip introB = made.Track(AudioClip.Create("intro-b", 480_000, 1, 8_000, stream: false));
            AudioClip loopB = Clip(made);
            MusicTrack trackA = made.Track(MusicTrack.Create(new MusicTrackOptions(loopA) { IntroClip = introA, Context = "a" }));
            MusicTrack trackB = made.Track(MusicTrack.Create(new MusicTrackOptions(loopB) { IntroClip = introB, Context = "b" }));
            MusicDuck duck = made.Track(
                MusicDuck.Create(
                    new(MusicDuckHolders.One)
                    {
                        VolumeScale = 0.5f,
                        ApplySeconds = 0.1f,
                        ReleaseSeconds = 0.1f,
                    }
                )
            );
            MusicPlayer player = made.Track(new GameObject("music-intro-alloc")).AddComponent<MusicPlayer>();
            player.Library = made.Track(MusicLibrary.Create(new(trackA, trackB) { FadeInSeconds = 0.1f, FadeOutSeconds = 0.1f }));

            player.Play(trackA);
            MeasureMusic("intro Tick before hand-off", () => player.Tick(1f / 60f));
            Assert.That(player.IsPlaying, Is.True);

            int cycles = 0;
            void ExerciseIntroTransitions()
            {
                player.Play(trackB);
                MusicDuckLease lease = player.Duck(duck);
                player.SetPitch(1.1f, 0.1f, MusicEase.Linear);
                player.Tick(1f / 60f);
                player.Muted = true;
                player.Muted = false;
                player.Paused = true;
                player.Paused = false;
                bool released = player.Release(lease);
                player.Pitch = 1f;
                player.Play(trackA);
                player.Tick(0.1f);
                if (released && player.IsPlaying)
                {
                    ++cycles;
                }
            }

            string unexpectedLog = null;
            void CaptureLog(string condition, string stackTrace, LogType type)
            {
                if (unexpectedLog == null)
                {
                    unexpectedLog = $"{type}: {condition}\n{stackTrace}";
                }
            }

            Application.logMessageReceived += CaptureLog;
            try
            {
                ExerciseIntroTransitions();
            }
            finally
            {
                Application.logMessageReceived -= CaptureLog;
            }

            Assert.That(unexpectedLog == null, Is.True, unexpectedLog ?? "intro transitions must not emit Unity console logs or warnings");
            cycles = 0;

            MeasureMusic("intro crossfade, duck, pitch, mute, pause and tick", ExerciseIntroTransitions);
            Assert.That(cycles, Is.EqualTo(WarmupCalls + MeasuredCalls));
            player.Stop(0f);
        }

        [Test]
        public void AnExternalMixReusesTheVoicesAfterAPeak()
        {
            using MadeObjects made = new();
            MusicPlayer player = made.Track(new GameObject("external mix")).AddComponent<MusicPlayer>();
            MusicTrack[] tracks = new MusicTrack[4];
            int count = tracks.Length;
            for (int index = 0; index < count; ++index)
            {
                tracks[index] = made.Track(MusicTrack.Create(new MusicTrackOptions(Clip(made))));
            }
            player.Library = made.Track(MusicLibrary.Create(new(tracks) { FadeOutSeconds = 1f }));
            Assert.That(player.TryUseExternalMix(), Is.True);
            foreach (MusicTrack track in tracks)
            {
                player.Play(track);
                player.CurrentVoiceGain = 1f;
            }
            Assert.That(player.DeckCount, Is.EqualTo(4));
            int turn = 0;
            MeasureMusic("external gain during overlap", () =>
            {
                player.Play(tracks[turn++ % count]);
                player.CurrentVoiceGain = 0.75f;
                player.Tick(0f);
            });
            Assert.That(player.DeckCount, Is.EqualTo(4));
            player.Tick(1f);
            MeasureMusic("external gain after overlap", () =>
            {
                player.CurrentVoiceGain = 1f - player.CurrentVoiceGain;
                player.Tick(1f / 60f);
            });
            Assert.That(player.IsPlaying, Is.True);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void UpdatingAHeldLoopReusesTheVoiceWithoutAllocating(bool signal)
        {
            using MadeObjects made = new();
            SfxCue cue = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(Clip(made)) }) { Loop = true, SpatialBlend = 1f }));
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(cue) { VoiceCount = 1, LoopingVoiceLimit = 1 }));
            Assert.That(player.TryPlayLooping(cue, Vector3.zero, out SfxVoiceHandle previous), Is.True);
            Assert.That(player.Stop(previous), Is.True);
            bool started = signal ? player.TryPlayDrivenLoop(cue, Vector3.zero, out SfxVoiceHandle loop) : player.TryPlayLooping(cue, Vector3.zero, out loop);
            Assert.That(started, Is.True);
            try
            {
                const int Batches = 100;
                const int Calls = MeasuredCalls / Batches;
                long[] ticks = new long[Batches];
                long[] fresh = new long[Batches];
                int batch = 0;
                int updated = 0;
                int replaced = 0;
                void Replace()
                {
                    long start = Stopwatch.GetTimestamp();
                    for (int call = 0; call < Calls; ++call)
                    {
                        if (player.Stop(loop) && player.TryPlayDrivenLoop(cue, Vector3.zero, out loop))
                        {
                            ++replaced;
                        }
                    }
                    fresh[batch] = Stopwatch.GetTimestamp() - start;
                }

                void MeasureBatch()
                {
                    // Alternate which operation goes first on the same player.
                    bool first = batch % 2 == 0;
                    if (signal && first)
                    {
                        Replace();
                    }

                    long start = Stopwatch.GetTimestamp();
                    for (int call = 0; call < Calls; ++call)
                    {
                        float x = call / (float)Calls;
                        bool ok = signal
                            ? player.RestartLoop(loop)
                            : player.IsLoopHeld(loop) && player.TrySetVolume(loop, x) && player.TrySetPosition(loop, new Vector3(x, 0f, 1f)) && !player.Stop(previous);
                        if (ok)
                        {
                            ++updated;
                        }
                    }
                    ticks[batch] = Stopwatch.GetTimestamp() - start;
                    if (signal && !first)
                    {
                        Replace();
                    }
                    ++batch;
                }

                void Report(string operation, long[] durations)
                {
                    Array.Sort(durations);
                    double perCall = 1_000_000d / Stopwatch.Frequency / Calls;
                    double median = (durations[49] + durations[50]) * 0.5d * perCall;
                    TestContext.Out.WriteLine(
                        $"Held loop timing for {operation} on {SystemInfo.processorType}, {Batches} batches of {Calls}. Median {median:F3} us, p95 {durations[94] * perCall:F3} us per update."
                    );
                }

                MeasureBatch();
                Assert.That(updated, Is.EqualTo(Calls));
                Assert.That(replaced, Is.EqualTo(signal ? Calls : 0));
                batch = 0;
                updated = 0;
                replaced = 0;
                AllocationCounter.AssertNoAllocations(MeasureBatch, Batches, "A batch of held loop updates");
                Assert.That(updated, Is.EqualTo(MeasuredCalls));
                Assert.That(replaced, Is.EqualTo(signal ? MeasuredCalls : 0));
                Report(signal ? "restarts" : "updates", ticks);
                if (signal)
                {
                    Report("release and play", fresh);
                }
            }
            finally
            {
                _ = player.Stop(loop);
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        [Category(IntegrationCategory)]
        public void PlayingACueOnAFullPoolDoesNotAllocate(bool varyPlayback)
        {
            using MadeObjects made = new();
            SfxVariation variation = new(true, -50f, 50f, -1.5f, 0f)
            {
                UseShuffle = true,
                UseLowPass = true,
                MinimumLowPassHertz = 4_000f,
                MaximumLowPassHertz = 12_000f,
            };
            SfxCue cue = varyPlayback
                ? made.Track(
                    SfxCue.Create(
                        new SfxCueOptions(new[] { new SfxVariant(new(Clip(made)) { AttenuationDecibels = -3f }), new SfxVariant(Clip(made)), new SfxVariant(Clip(made)) })
                        {
                            Variation = variation,
                            MinimumIntervalSeconds = 0f,
                        }
                    )
                )
                : Cue(made);
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(cue) { VoiceCount = 4 }));
            Action play = () => player.Play(cue);
            for (int index = 0; index < WarmupCalls; ++index)
            {
                play();
            }

            AllocationCounter.AssertNoAllocations(play, MeasuredCalls, "Play on a full pool");
        }

        [Test]
        public void SweepingDestroyedDuckHoldersReusesStorageAndKeepsLiveHolds()
        {
            using MadeObjects made = new();
            MusicDuck speech = made.Track(MusicDuck.Create(new(MusicDuckHolders.Many) { VolumeScale = 0.5f }));
            MusicDuck pause = made.Track(MusicDuck.Create(new(MusicDuckHolders.Many) { VolumeScale = 0.25f }));
            MusicDuck echo = made.Track(MusicDuck.Create(new(MusicDuckHolders.Many) { VolumeScale = 0.1f }));
            GameObject live = made.Track(new GameObject("listener"));

            void Exercise(bool measure)
            {
                MusicDuckStack stack = new();
                MusicDuckLease kept = stack.Take(speech, speech.Attenuation, live);
                GameObject speaker = made.Track(new GameObject("speaker"));
                _ = stack.Take(speech, speech.Attenuation, speaker);
                MusicDuckLease previous = stack.Take(pause, pause.Attenuation, speaker);
                _ = stack.Take(echo, echo.Attenuation, speaker);
                made.DestroyNow(speaker);
                int reclaimed = 0;
                bool changed = false;
                MusicAttenuation afterSweep = new();
                MusicDuckLease replacement = new();
                MusicDuckLease other = new();
                void SweepAndRetake()
                {
                    changed = stack.SweepAbandoned(out reclaimed);
                    afterSweep = stack.Current;
                    replacement = stack.Take(pause, pause.Attenuation, live);
                    other = stack.Take(echo, echo.Attenuation, live);
                }

                if (measure)
                {
                    AllocationCounter.AssertNoAllocations(SweepAndRetake, 1, "Sweep three abandoned holds and retake the two released reasons");
                }
                else
                {
                    SweepAndRetake();
                }

                Assert.That(changed, Is.True);
                Assert.That(reclaimed, Is.EqualTo(3));
                Assert.That(afterSweep, Is.EqualTo(speech.Attenuation));
                Assert.That(stack.ActiveCount, Is.EqualTo(3));
                Assert.That(stack.HolderCount(speech), Is.EqualTo(1));
                Assert.That(stack.IsHeld(kept), Is.True);
                Assert.That(stack.Release(previous), Is.False);
                Assert.That(stack.IsHeld(replacement), Is.True);
                Assert.That(stack.IsHeld(other), Is.True);
                Assert.That(stack.Release(other), Is.True);
                Assert.That(stack.Release(replacement), Is.True);
                Assert.That(stack.Current, Is.EqualTo(speech.Attenuation));
            }

            // Warm the code on a separate stack so we measure the first cleanup of these holds.
            Exercise(measure: false);
            Exercise(measure: true);
        }

        [Test]
        public void StartingStealingMovingAndSeekingTheOnlyVoiceAllocateNothing()
        {
            using MadeObjects made = new();
            SfxCue cue = made.Track(
                SfxCue.Create(
                    new SfxCueOptions(new[] { new SfxVariant(Clip(made)) })
                    {
                        Key = "tap",
                        SpatialBlend = 1f,
                        MinimumIntervalSeconds = 0f,
                    }
                )
            );
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(cue) { VoiceCount = 1, LoopingVoiceLimit = 0 }));
            SfxPlayOptions urgent = SfxPlayOptions.Default.WithPriorityOverride(SfxPriority.High);
            int starts = 0;
            int steals = 0;
            int moves = 0;
            int seeks = 0;
            int stale = 0;
            int dropped = 0;
            int ended = 0;
            void Exercise()
            {
                if (player.TryPlay(cue, out SfxVoiceHandle first) && player.IsPlaying(first))
                {
                    ++starts;
                }
                if (player.TryPlay("tap", urgent, out SfxVoiceHandle next) && player.IsPlaying(next) && first.voice == next.voice)
                {
                    ++steals;
                }
                if (player.TrySetPosition(next, Vector3.right))
                {
                    ++moves;
                }
                if (player.TrySeekFromStart(next, 0.125f))
                {
                    ++seeks;
                }
                if (!player.IsPlaying(first) && !player.TrySetPosition(first, Vector3.up) && !player.TrySeekFromStart(first, 1f))
                {
                    ++stale;
                }
                if (!player.TryPlay("tap", out SfxVoiceHandle refused) && refused.Equals(SfxVoiceHandle.Invalid))
                {
                    ++dropped;
                }
                if (player.TrySeekFromStart(next, 1f) && !player.IsPlaying(next))
                {
                    ++ended;
                }
            }

            for (int index = 0; index < WarmupCalls; ++index)
            {
                Exercise();
            }
            starts = steals = moves = seeks = stale = dropped = ended = 0;
            AllocationCounter.AssertNoAllocations(Exercise, MeasuredCalls, "A play, a steal, movement, a seek, stale and full-pool refusals and expiry");
            Assert.That(starts, Is.EqualTo(MeasuredCalls));
            Assert.That(steals, Is.EqualTo(MeasuredCalls));
            Assert.That(moves, Is.EqualTo(MeasuredCalls));
            Assert.That(seeks, Is.EqualTo(MeasuredCalls));
            Assert.That(stale, Is.EqualTo(MeasuredCalls));
            Assert.That(dropped, Is.EqualTo(MeasuredCalls));
            Assert.That(ended, Is.EqualTo(MeasuredCalls));
            Assert.That(player.DropCounts.noVoice, Is.EqualTo(WarmupCalls + MeasuredCalls));
        }

        [Test]
        public void DrawingBeforeThePitchOfAFollowedTakeDoesNotAllocate()
        {
            const int Seed = 81;
            using MadeObjects made = new();
            SfxCue leader = Cue(made);
            SfxCue follower = made.Track(
                SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(Clip(made)), new SfxVariant(Clip(made)) }) { FollowsTakeOf = leader, MinimumIntervalSeconds = 0f })
            );
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(leader, follower) { VoiceCount = 1, DrawSeed = Seed }));
            CountingRandom takeAndPitch = new();
            player.RandomFactory = seed => seed == Seed ? takeAndPitch : new CountingRandom();
            player.ConsumeTakeDrawOnFollow = true;
            AudioSource voice = player.GetComponentInChildren<AudioSource>();
            Assert.That(player.Play(leader), Is.True);
            voice.Stop();

            AudioClip expected = follower.Variants[1].Clip;
            int matched = 0;
            void Follow()
            {
                if (player.Play(follower) && voice.clip == expected)
                {
                    ++matched;
                }
                voice.Stop();
            }

            for (int index = 0; index < WarmupCalls; ++index)
            {
                Follow();
            }
            Assert.That(matched, Is.EqualTo(WarmupCalls));
            matched = 0;
            int before = takeAndPitch.Draws;
            AllocationCounter.AssertNoAllocations(Follow, MeasuredCalls, "A followed take with one draw before pitch");
            Assert.That(matched, Is.EqualTo(MeasuredCalls));
            Assert.That(takeAndPitch.Draws - before, Is.EqualTo(2 * MeasuredCalls));
        }

        [Test]
        public void PlayingByKeyDoesNotAllocate()
        {
            using MadeObjects made = new();
            SfxCue cue = Cue(made, key: "hit");
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(cue) { VoiceCount = 4 }));
            Action play = () => player.Play("hit");
            for (int index = 0; index < WarmupCalls; ++index)
            {
                play();
            }

            AllocationCounter.AssertNoAllocations(play, MeasuredCalls, "Keyed Play");
        }

        [Test]
        [Category(BaseCategory)]
        public void PlayingWithOptionsAndKeyedLoopsDoesNotAllocate()
        {
            using MadeObjects made = new();
            SfxCue footstep = made.Track(
                SfxCue.Create(
                    new SfxCueOptions(
                        new[] { new SfxVariant(new(Clip(made)) { Context = "wood" }), new SfxVariant(new(Clip(made)) { AttenuationDecibels = -3f, Context = "wood" }) }
                    )
                    {
                        Key = "step",
                        MinimumIntervalSeconds = 0f,
                        SpatialBlend = 1f,
                    }
                )
            );
            SfxCue hum = made.Track(
                SfxCue.Create(
                    new SfxCueOptions(new[] { new SfxVariant(Clip(made)) })
                    {
                        Key = "hum",
                        Loop = true,
                        SpatialBlend = 1f,
                    }
                )
            );
            SfxCue strike = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(Clip(made)) }) { Key = "strike", Loop = true }));
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(footstep, hum, strike) { VoiceCount = 1, LoopingVoiceLimit = 1 }));
            AudioSource voice = player.GetComponentInChildren<AudioSource>();
            SfxPlayOptions template = SfxPlayOptions.Default.WithContext("wood").WithPriorityOverride(SfxPriority.High);
            Vector3 where = new(2f, 0f, 1f);
            int started = 0;

            void PlayChangedAndKeyedLoops()
            {
                SfxPlayOptions options = template
                    .WithVolumeScale(0.5f)
                    .WithPitchSemitones(3f)
                    .WithPosition(where)
                    .WithPanStereo(-0.25f)
                    .WithLowPassHertz(2_000f)
                    .WithMixerGroupOverride(null);
                if (player.Play(footstep, options))
                {
                    ++started;
                }

                voice.Stop();
                if (player.Play("step", options))
                {
                    ++started;
                }

                voice.Stop();
                SfxPlayOptions looped = options.WithContext(null);
                if (player.TryPlayLooping("hum", looped, out SfxVoiceHandle loop) && player.Stop(loop))
                {
                    ++started;
                }

                if (player.TryPlayDrivenLoop("strike", looped.WithPosition(null), out SfxVoiceHandle driven) && player.RestartLoop(driven) && player.Stop(driven))
                {
                    ++started;
                }
            }

            Action exercise = PlayChangedAndKeyedLoops;
            for (int index = 0; index < WarmupCalls; ++index)
            {
                exercise();
            }

            Assert.That(started, Is.EqualTo(4 * WarmupCalls));
            started = 0;
            AllocationCounter.AssertNoAllocations(exercise, MeasuredCalls, "Plays and keyed loops with SfxPlayOptions");
            Assert.That(started, Is.EqualTo(4 * MeasuredCalls), "every measured start must reach a voice");
        }

        [Test]
        [Category(BaseCategory)]
        public void HashingOptionsWithLiveAndDestroyedObjectsDoesNotAllocate()
        {
            using MadeObjects made = new();
            GameObject live = made.Track(new GameObject("live"));
            GameObject gone = made.Track(new GameObject("gone"));
            SfxPlayOptions following = SfxPlayOptions.Default.WithFollowTarget(live.transform).WithContext("wood").WithPosition(new Vector3(1f, 2f, 3f));
            SfxPlayOptions orphaned = SfxPlayOptions.Default.WithFollowTarget(gone.transform).WithVariantIndex(1);
            made.DestroyNow(gone);
            SfxCueOptions cue = new SfxCueOptions(new[] { new SfxVariant(Clip(made)) }).WithKey("hit").WithFollowsTakeOf(Cue(made));
            MusicTrackOptions track = new MusicTrackOptions().WithClip(Clip(made)).WithContext("calm");
            SfxRenderKnob knob = new(new("osc", "frequency"), 440f);
            int[] hashes = new int[5];
            Action hash = () =>
            {
                hashes[0] = following.GetHashCode();
                hashes[1] = orphaned.GetHashCode();
                hashes[2] = cue.GetHashCode();
                hashes[3] = track.GetHashCode();
                hashes[4] = knob.GetHashCode();
            };
            for (int index = 0; index < WarmupCalls; ++index)
            {
                hash();
            }

            AllocationCounter.AssertNoAllocations(hash, MeasuredCalls, "Hashing options and a render knob, with live and destroyed objects");
        }

        [Test]
        [Category(BaseCategory)]
        public void PlayingWithTimingOptionsAndTickingDoesNotAllocate()
        {
            using MadeObjects made = new();
            SfxCue near = made.Track(
                SfxCue.Create(
                    new SfxCueOptions(new[] { new SfxVariant(Clip(made)) })
                    {
                        Key = "near",
                        MinimumIntervalSeconds = 0f,
                        SpatialBlend = 1f,
                        HeardCentred = true,
                    }
                )
            );
            SfxCue hum = made.Track(
                SfxCue.Create(
                    new SfxCueOptions(new[] { new SfxVariant(Clip(made)) })
                    {
                        Key = "hum",
                        Loop = true,
                        SpatialBlend = 1f,
                    }
                )
            );
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(near, hum) { VoiceCount = 2, LoopingVoiceLimit = 1 }));
            player.Listener = made.Track(new GameObject("ears")).AddComponent<AudioListener>();
            AudioSource[] voices = player.GetComponentsInChildren<AudioSource>();
            Transform target = made.Track(new GameObject("target")).transform;
            SfxPlayOptions followed = SfxPlayOptions.Default.WithFollowTarget(target).WithFadeInSeconds(0.5f).WithFadeInEase(MusicEase.OutSine);
            Vector3 placed = new(0f, 1f, 2f);
            float x = 1f;
            int started = 0;

            void PlayTimedAndTick()
            {
                x = 4f - x;
                target.position = new Vector3(x, 0f, 4f);
                if (player.Play(near, followed))
                {
                    ++started;
                }

                player.Tick(0.01f);
                if (player.Play("near", followed.WithFollowTarget(null).WithDelaySeconds(30f)))
                {
                    ++started;
                }

                player.Tick(0.01f);
                voices[0].Stop();
                voices[1].Stop();
                player.Tick(0.01f);
                if (player.Play(near, SfxPlayOptions.Default.WithStartDspTime(AudioSettings.dspTime + 30d)))
                {
                    ++started;
                }

                voices[0].Stop();
                voices[1].Stop();
                if (player.TryPlayLooping("hum", followed, out SfxVoiceHandle loop) && player.TrySetVolume(loop, 0.5f))
                {
                    player.Tick(0.01f);
                    if (player.TrySetPosition(loop, placed) && player.TryClearLoopPosition(loop) && player.Stop(loop))
                    {
                        ++started;
                    }
                }

                player.Tick(0.01f);
            }

            Action exercise = PlayTimedAndTick;
            for (int index = 0; index < WarmupCalls; ++index)
            {
                exercise();
            }

            Assert.That(started, Is.EqualTo(4 * WarmupCalls));
            started = 0;
            AllocationCounter.AssertNoAllocations(exercise, MeasuredCalls, "Timed plays with SfxPlayOptions and Update ticks");
            Assert.That(started, Is.EqualTo(4 * MeasuredCalls), "every measured start must reach a voice");
            Assert.That(player.AnimatedVoiceCount, Is.Zero, "every tick ends when its voice stops");
        }

        [Test]
        [Category(BaseCategory)]
        public void ControllingOnePlayAndHearingItEndDoesNotAllocate()
        {
            using MadeObjects made = new();
            SfxCue tap = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(Clip(made)) }) { Key = "tap", MinimumIntervalSeconds = 0f }));
            SfxCue hum = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(Clip(made)) }) { Key = "hum", Loop = true }));
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(tap, hum) { VoiceCount = 3, LoopingVoiceLimit = 1 }));
            int ended = 0;
            int done = 0;
            player.VoiceStopped += (_, _) => ++ended;

            void ControlAndTick()
            {
                player.Pitch = 1.5f - player.Pitch;
                if (
                    player.TryPlay(tap, out SfxVoiceHandle first)
                    && player.TryPlay(tap, out SfxVoiceHandle second)
                    && player.TryPlayLooping(hum, out SfxVoiceHandle loop)
                    && player.TryGetPlaybackTime(first, out _)
                    && player.TrySetPaused(first, true)
                    && player.TrySetPaused(first, false)
                    && player.Stop(first, 0.01f)
                    && player.Stop(loop, 0.01f)
                    && player.IsPlaying(second)
                )
                {
                    ++done;
                }

                player.Tick(0.01f);
                player.Tick(0.01f);
                done += player.StopCue("tap") + player.StopCue(hum);
                _ = player.TryPlay(tap, out _);
                player.StopAll(0.01f);
                player.Tick(0.01f);
                player.Tick(0.01f);
            }

            Action exercise = ControlAndTick;
            for (int index = 0; index < WarmupCalls; ++index)
            {
                exercise();
            }

            Assert.That(done, Is.EqualTo(2 * WarmupCalls));
            Assert.That(ended, Is.EqualTo(4 * WarmupCalls));
            done = 0;
            ended = 0;
            AllocationCounter.AssertNoAllocations(exercise, MeasuredCalls, "Stops, fades, pauses, reads and end reports of single plays");
            Assert.That(done, Is.EqualTo(2 * MeasuredCalls), "every measured control must reach its play");
            Assert.That(ended, Is.EqualTo(4 * MeasuredCalls), "every measured play must report its end");
        }

        [Test]
        [Category(BaseCategory)]
        public void LiveRtpcVoiceControlsAndRampsDoNotAllocate()
        {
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
            SfxCue hum = made.Track(
                SfxCue.Create(
                    new SfxCueOptions(new[] { new SfxVariant(Clip(made)) })
                    {
                        Key = "hum",
                        Loop = true,
                        SpatialBlend = 1f,
                        Chain = chain,
                        Graph = graph,
                    }
                )
            );
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(hum) { VoiceCount = 1, LoopingVoiceLimit = 1 }));
            Transform target = made.Track(new GameObject("target")).transform;
            target.position = Vector3.right;
            Assert.That(player.TryPlayLooping(hum, Vector3.zero, out SfxVoiceHandle loop), Is.True);
            DspParameterAddress branchFreq = new("branch", "frequencyHz", 0);
            int updates = 0;

            void Modulate()
            {
                float phase = (updates & 1) == 0 ? 0.5f : 1f;
                if (
                    player.TrySetPitch(loop, 0.75f + (0.5f * phase), 0.02f, MusicEase.OutSine)
                    && player.TrySetVolume(loop, phase, 0.02f, MusicEase.Linear)
                    && player.TrySetFollowTarget(loop, (updates & 1) == 0 ? target : null)
                    && player.TrySetLowPass(loop, 800f + (400f * phase))
                    && player.TrySetDspParameter(loop, "frequencyHz", 900f + (200f * phase))
                    && player.TrySetDspParameter(loop, 0, "quality", 0.8f + (0.2f * phase))
                    && player.TrySetGraphParameter(loop, branchFreq, 1_000f + (200f * phase))
                )
                {
                    ++updates;
                }

                player.Tick(0.01f);
            }

            try
            {
                Action exercise = Modulate;
                for (int index = 0; index < WarmupCalls; ++index)
                {
                    exercise();
                }

                Assert.That(updates, Is.EqualTo(WarmupCalls));
                updates = 0;
                AllocationCounter.AssertNoAllocations(exercise, MeasuredCalls, "Live RTPC pitch, volume, follow, low-pass and DSP voice updates");
                Assert.That(updates, Is.EqualTo(MeasuredCalls), "every measured live update must apply");
            }
            finally
            {
                _ = player.Stop(loop);
            }
        }

        [Test]
        [Category(BaseCategory)]
        public void PlayingATakeWithPerPlayChainsAndGraphsDoesNotAllocate()
        {
            using MadeObjects made = new();
            DspChainAsset cueChain = made.Track(DspChainAsset.Create(new(made.Track(DspLimiterAsset.Create(DspLimiterOptions.Default)))));
            DspChainAsset insert = made.Track(DspChainAsset.Create(new(made.Track(DspFilterAsset.Create(new DspFilterOptions { FrequencyHz = 1_200f, Quality = 0.7f })))));
            DspChainAsset branch = made.Track(DspChainAsset.Create(new(made.Track(DspDistortionAsset.Create(DspDistortionOptions.Default)))));
            DspGraphAsset cueGraph = made.Track(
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
            DspGraphAsset radio = made.Track(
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
            SfxCue cue = made.Track(
                SfxCue.Create(
                    new SfxCueOptions(new[] { new SfxVariant(Clip(made)), new SfxVariant(Clip(made)) })
                    {
                        Graph = cueGraph,
                        MinimumIntervalSeconds = 0f,
                        Chain = cueChain,
                    }
                )
            );
            SfxCue hum = made.Track(
                SfxCue.Create(
                    new SfxCueOptions(new[] { new SfxVariant(Clip(made)) })
                    {
                        Graph = cueGraph,
                        Loop = true,
                        Chain = cueChain,
                    }
                )
            );
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(cue, hum) { VoiceCount = 2, LoopingVoiceLimit = 1 }));
            Assert.That(player.Warm(insert), Is.True);
            Assert.That(player.Warm(radio), Is.True);
            AudioSource[] voices = player.GetComponentsInChildren<AudioSource>();
            AudioFilterHost[] hosts = player.GetComponentsInChildren<AudioFilterHost>();
            foreach (AudioFilterHost host in hosts)
            {
                host.enabled = false;
            }

            int channels = hosts[0].ChannelCount;
            float[] block = new float[channels * 32];
            SfxPlayOptions appended = SfxPlayOptions.Default.WithChain(insert).WithChainMode(SfxDspOverrideMode.AppendAfterCue).WithVariantIndex(1);
            SfxPlayOptions replaced = SfxPlayOptions
                .Default.WithChain(insert)
                .WithChainMode(SfxDspOverrideMode.ReplaceCue)
                .WithGraph(radio)
                .WithGraphMode(SfxDspOverrideMode.ReplaceCue);
            SfxPlayOptions bypassed = SfxPlayOptions.Default.WithChainMode(SfxDspOverrideMode.BypassCue).WithGraphMode(SfxDspOverrideMode.BypassCue).WithVariantIndex(0);
            int started = 0;

            void PlayEachMode()
            {
                if (player.Play(cue, appended))
                {
                    ++started;
                }

                if (player.Play(cue, replaced))
                {
                    ++started;
                }

                hosts[0].ProcessBuffer(block, channels);
                hosts[1].ProcessBuffer(block, channels);
                voices[0].Stop();
                voices[1].Stop();
                if (player.Play(cue, bypassed))
                {
                    ++started;
                }

                if (player.TryPlayLooping(hum, appended.WithVariantIndex(null), out SfxVoiceHandle loop))
                {
                    hosts[loop.voice].ProcessBuffer(block, channels);
                    if (player.Stop(loop))
                    {
                        ++started;
                    }
                }

                voices[0].Stop();
                voices[1].Stop();
            }

            Action exercise = PlayEachMode;
            for (int index = 0; index < WarmupCalls; ++index)
            {
                exercise();
            }

            Assert.That(started, Is.EqualTo(4 * WarmupCalls));
            started = 0;
            AllocationCounter.AssertNoAllocations(exercise, MeasuredCalls, "Plays with VariantIndex and per-play DSP modes");
            Assert.That(started, Is.EqualTo(4 * MeasuredCalls), "every measured start must reach a voice");
            Assert.That(player.DspPool.GetPreparedSlotCount(insert), Is.EqualTo(2), "the warmed insert serves every play without a new slot");
            Assert.That(player.DspPool.GetPreparedSlotCount(radio), Is.EqualTo(2), "the warmed graph serves every play without a new slot");
        }

        [TestCase("Distortion")]
        [TestCase("Delay")]
        [TestCase("Noise Gate")]
        [TestCase("Chorus")]
        [TestCase("Tremolo")]
        [TestCase("Phaser")]
        [TestCase("Resonator")]
        [TestCase("Reverb")]
        [TestCase("Stereo Width")]
        [Category(BaseCategory)]
        public void PlayingACueWithAChainDoesNotAllocate(string stage)
        {
            using MadeObjects made = new();
            DspEffectAsset effect = stage switch
            {
                "Distortion" => made.Track(DspDistortionAsset.Create(DspDistortionOptions.Default)),
                "Delay" => made.Track(DspDelayAsset.Create(new DspDelayOptions { DelaySeconds = DspDelay.MaximumDelaySeconds })),
                "Chorus" => made.Track(DspChorusAsset.Create(DspChorusOptions.Default)),
                "Tremolo" => made.Track(DspTremoloAsset.Create(DspTremoloOptions.Default)),
                "Phaser" => made.Track(DspPhaserAsset.Create(DspPhaserOptions.Default)),
                "Resonator" => made.Track(DspResonatorFilterAsset.Create(DspResonatorFilterOptions.Default)),
                "Reverb" => made.Track(DspReverbAsset.Create(DspReverbOptions.Default)),
                "Stereo Width" => made.Track(DspStereoWidthAsset.Create(new DspStereoWidthOptions { Width = 0.5f })),
                _ => made.Track(DspNoiseGateAsset.Create(DspNoiseGateOptions.Default)),
            };
            DspChainAsset chain = made.Track(DspChainAsset.Create(new(made.Track(DspLimiterAsset.Create(DspLimiterOptions.Default)), effect)));
            SfxCue cue = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(Clip(made)) }) { MinimumIntervalSeconds = 0f, Chain = chain }));
            AssertPooledPlayDoesNotAllocate(made, cue);
        }

        [TestCase("Delay", TestName = "Rendering delay across reset and repeat does not allocate")]
        [TestCase("Distortion", TestName = "Rendering distortion across reset and repeat does not allocate")]
        [TestCase("Chorus", TestName = "Rendering chorus across reset and repeat does not allocate")]
        [TestCase("Tremolo", TestName = "Rendering tremolo across reset and repeat does not allocate")]
        [TestCase("Phaser", TestName = "Rendering phaser across reset and repeat does not allocate")]
        [TestCase("Resonator", TestName = "Rendering a resonator across reset and repeat does not allocate")]
        [TestCase("Reverb", TestName = "Rendering reverb across reset and repeat does not allocate")]
        [TestCase("Stereo Width", TestName = "Rendering stereo width across reset and repeat does not allocate")]
        public void RenderingAcrossResetAndRepeatDoesNotAllocate(string stage)
        {
            const int Channels = 2;
            const int Frames = 1_024;
            const int Blocks = 128;
            DspEffect effect = stage switch
            {
                "Distortion" => new DspDistortion(),
                "Chorus" => new DspChorus { DepthSeconds = DspChorus.MaximumDepthSeconds },
                "Tremolo" => new DspTremolo { RateHertz = DspTremolo.MaximumRateHertz, Depth = 1f },
                "Phaser" => new DspPhaser { RateHertz = DspPhaser.MaximumRateHertz, Depth = 1f },
                "Resonator" => new DspResonatorFilter { ModeCount = DspResonatorBank.MaximumModeCount, Mix = 1f },
                "Reverb" => new DspReverb { HighDecayRatio = 0.5f, WetLevel = 1f },
                "Stereo Width" => new DspStereoWidth { Width = 0.5f },
                _ => new DspDelay { DelaySeconds = DspDelay.MaximumDelaySeconds },
            };
            Assert.That(effect.TryPrepare(48_000, Frames, Channels), Is.True);
            float[] audio = new float[Frames * Channels];
            Action render = () =>
            {
                audio[0] = 0.125f;
                effect.Process(audio, 0, audio.Length, Channels);
            };

            for (int index = 0; index < Blocks; ++index)
            {
                render();
            }

            Action resetAndRepeat = () =>
            {
                effect.Reset();
                render();
            };
            resetAndRepeat();
            AllocationCounter.AssertNoAllocations(resetAndRepeat, Blocks, "A reset and its first render");
            AllocationCounter.AssertNoAllocations(render, Blocks, "A render after the effect resets");
        }

        [Test]
        [Category(BaseCategory)]
        public void RenderingANoiseGateThroughOpenAndCloseDoesNotAllocate()
        {
            // One cycle per call exercises both transitions throughout the 100,000-call window.
            const int HalfPeriod = 64;
            const int Frames = 2 * HalfPeriod;
            const int Channels = 2;
            DspNoiseGate gate = new();
            Assert.That(gate.TryPrepare(48_000, Frames, Channels), Is.True);
            float[] input = new float[Frames * Channels];
            float[] audio = new float[input.Length];
            for (int frame = 0; frame < Frames; ++frame)
            {
                input[frame * Channels + 1] = frame < HalfPeriod ? 0.001f : 0.25f;
            }

            Action render = () =>
            {
                Array.Copy(input, audio, input.Length);
                gate.Process(audio, 0, audio.Length, Channels);
            };
            for (int index = 0; index < WarmupCalls; ++index)
            {
                render();
            }

            gate.Reset();
            AllocationCounter.AssertNoAllocations(render, MeasuredCalls, "A noise gate render through open and close");
            int midpoint = HalfPeriod * Channels;
            Assert.That(audio[midpoint - 1], Is.LessThan(audio[1]), "The gate must close on quiet frames.");
            Assert.That(audio[audio.Length - 1], Is.GreaterThan(audio[midpoint + 1]), "The gate must open on loud frames.");
        }

        [TestCase("Distortion", TestName = "Playing a cue with distortion in a graph does not allocate")]
        [TestCase("Chorus", TestName = "Playing a cue with chorus in a graph does not allocate")]
        [TestCase("Tremolo", TestName = "Playing a cue with tremolo in a graph does not allocate")]
        [TestCase("Phaser", TestName = "Playing a cue with phaser in a graph does not allocate")]
        [TestCase("Resonator", TestName = "Playing a cue with a resonator in a graph does not allocate")]
        [TestCase("Reverb", TestName = "Playing a cue with reverb in a graph does not allocate")]
        [TestCase("Stereo Width", TestName = "Playing a cue with stereo width in a graph does not allocate")]
        [Category(IntegrationCategory)]
        public void PlayingACueWithAGraphDoesNotAllocate(string stage)
        {
            using MadeObjects made = new();
            DspEffectAsset effect = stage switch
            {
                "Chorus" => made.Track(DspChorusAsset.Create(DspChorusOptions.Default)),
                "Tremolo" => made.Track(DspTremoloAsset.Create(DspTremoloOptions.Default)),
                "Phaser" => made.Track(DspPhaserAsset.Create(DspPhaserOptions.Default)),
                "Resonator" => made.Track(DspResonatorFilterAsset.Create(DspResonatorFilterOptions.Default)),
                "Reverb" => made.Track(DspReverbAsset.Create(DspReverbOptions.Default)),
                "Stereo Width" => made.Track(DspStereoWidthAsset.Create(new DspStereoWidthOptions { Width = 0.5f })),
                _ => made.Track(DspDistortionAsset.Create(DspDistortionOptions.Default)),
            };
            DspChainAsset branch = made.Track(DspChainAsset.Create(new(made.Track(DspLimiterAsset.Create(DspLimiterOptions.Default)), effect)));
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
            SfxCue cue = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(Clip(made)) }) { Graph = graph, MinimumIntervalSeconds = 0f }));
            AssertPooledPlayDoesNotAllocate(made, cue);
        }

        [Test]
        [Category(IntegrationCategory)]
        public void RenderingAMixBusBlockDoesNotAllocate()
        {
            using MadeObjects made = new();
            DspChainAsset chain = made.Track(
                DspChainAsset.Create(new(made.Track(DspLimiterAsset.Create(DspLimiterOptions.Default)), made.Track(DspCompressorAsset.Create(DspCompressorOptions.Default))))
            );
            AudioMixBus bus = made.Track(new GameObject("mix bus")).AddComponent<AudioMixBus>();
            bus.Chain = chain;
            float[] block = new float[64];
            void Render()
            {
                for (int index = 0, blockLength = block.Length; index < blockLength; ++index)
                {
                    block[index] = 1f;
                }

                bus.ProcessBuffer(block, 1);
            }

            Action render = Render;
            for (int index = 0; index < WarmupCalls; ++index)
            {
                render();
            }

            // Reselect the prepared slot so recording includes its first block and reset.
            bus.Chain = null;
            bus.Chain = chain;
            AllocationCounter.AssertNoAllocations(render, MeasuredCalls, "A mix bus block");
            Assert.That(bus.SkippedBlocks, Is.Zero, "Every block must reach the chain.");
            Assert.That(block[0], Is.GreaterThan(0f).And.LessThan(0.95f), "The chain must attenuate the full-scale block.");
        }

        [Test]
        [Category(IntegrationCategory)]
        public void ImpactSourcesAndSourceGraphDoNotAllocatePerBlock()
        {
            const int Rate = 48_000;
            const int Frames = 256;
            const int Channels = 2;

            DspAdEnvelope envelope = new()
            {
                Curve = DspEnvelopeCurve.Exponential,
                AttackSeconds = 0.005f,
                DecaySeconds = 0.25f,
            };
            DspNoise whiteNoise = new() { Color = DspNoiseColor.White };
            whiteNoise.SetSeed(1UL);
            DspNoise pinkNoise = new() { Color = DspNoiseColor.Pink };
            pinkNoise.SetSeed(2UL);
            DspPolyBlepOscillator oscillator = new()
            {
                Waveform = DspWaveform.Saw,
                FrequencyHz = 440f,
                PulseWidth = 0.3f,
            };
            DspResonatorBank resonator = new()
            {
                RatioSet = DspResonatorRatioSet.Metal,
                ModeCount = DspResonatorBank.MaximumModeCount,
                BaseFrequencyHz = 260f,
                DecaySeconds = 0.5f,
                Excitation = DspResonatorExcitation.NoiseBurst,
            };
            resonator.SetSeed(3UL);
            DspToneBank toneBank = new()
            {
                DetuneCents = 8f,
                DriftDepth = 1f,
                DriftSeconds = 0.5f,
            };
            toneBank.SetSeed(6UL);
            DspTone[] twoTones = { new DspTone(1f, 1f), new DspTone(1.5f, 0.5f) };
            DspTone[] oneTone = { new DspTone(1f, 1f) };

            Assert.That(envelope.TryPrepare(Rate, Frames, Channels), Is.True);
            Assert.That(whiteNoise.TryPrepare(Rate, Frames, Channels), Is.True);
            Assert.That(pinkNoise.TryPrepare(Rate, Frames, Channels), Is.True);
            Assert.That(oscillator.TryPrepare(Rate, Frames, Channels), Is.True);
            Assert.That(resonator.TryPrepare(Rate, Frames, Channels), Is.True);
            Assert.That(toneBank.TryPrepare(Rate, Frames, Channels), Is.True);

            DspGraph sourceGraph = new();
            DspResonatorBank graphResonator = new() { ModeCount = 12, RatioSet = DspResonatorRatioSet.Stretched };
            graphResonator.SetSeed(4UL);
            DspNoise graphNoise = new() { Color = DspNoiseColor.Pink };
            graphNoise.SetSeed(5UL);
            Assert.That(sourceGraph.TryAddSource(graphResonator, out int resNode), Is.True);
            Assert.That(sourceGraph.TryAddSource(graphNoise, out int noiseNode), Is.True);
            DspChain outputChain = new();
            outputChain.Add(new DspFilter { Mode = DspFilterMode.LowPass, FrequencyHz = 4_000f });
            Assert.That(sourceGraph.TryAddNode(outputChain, out int outNode), Is.True);
            Assert.That(sourceGraph.TryAddEdge(resNode, outNode), Is.True);
            Assert.That(sourceGraph.TryAddEdge(noiseNode, outNode), Is.True);

            // Every block has a gate edge, and each stage of the envelope plays.
            DspControlEnvelope sweep = new()
            {
                AttackSeconds = 0.001f,
                HoldSeconds = 0.001f,
                DecaySeconds = 0.001f,
                ReleaseSeconds = 0.001f,
            };
            Assert.That(sourceGraph.TryAddSource(new DspClock { SecondsPerPulse = 0.01f }, out int clockNode), Is.True);
            Assert.That(sourceGraph.TryAddSource(sweep, out int sweepNode), Is.True);
            Assert.That(sourceGraph.TryAddModulationEdge(clockNode, sweepNode, "gate"), Is.True);
            Assert.That(sourceGraph.TryAddModulationEdge(sweepNode, outNode, "frequencyHz", 2_000f, 1_000f), Is.True);
            Assert.That(sourceGraph.TryPrepare(Rate, Frames, Channels, outNode), Is.True);

            float[] block = new float[Frames * Channels];
            DspWaveform[] waveforms = { DspWaveform.Saw, DspWaveform.Square, DspWaveform.Triangle, DspWaveform.Pulse, DspWaveform.Sine };
            int step = 0;

            void Render()
            {
                if (step % 64 == 0)
                {
                    envelope.Trigger(0);
                    resonator.Trigger(0, 0.8f);
                    graphResonator.Trigger(0, 0.8f);
                }

                envelope.Process(block, 0, block.Length, Channels);
                whiteNoise.Process(block, 0, block.Length, Channels);
                pinkNoise.Process(block, 0, block.Length, Channels);
                oscillator.Waveform = waveforms[step % waveforms.Length];
                oscillator.Process(block, 0, block.Length, Channels);
                resonator.Process(block, 0, block.Length, Channels);
                DspTone[] tones = step % 2 == 0 ? twoTones : oneTone;
                toneBank.TrySetTones(tones, tones.Length);
                toneBank.Waveform = waveforms[step % waveforms.Length];
                toneBank.StereoWidth = step % 4 * 0.25f;
                toneBank.Process(block, 0, block.Length, Channels);
                sourceGraph.Process(block, 0, block.Length, Channels);
                ++step;
            }

            Action render = Render;
            for (int warmup = 0; warmup < 32; ++warmup)
            {
                render();
            }

            AllocationCounter.AssertNoAllocations(render, 2_000, "An impact source and source graph block");
        }

        [Test]
        public void OfflineRendererDoesNotAllocateDuringRenderAndReset()
        {
            const int Rate = 48_000;
            const int BlockFrames = 256;
            const int Channels = 2;
            const int TotalFrames = 2_048;

            DspGraph graph = new();
            DspResonatorBank resonator = new()
            {
                RatioSet = DspResonatorRatioSet.Metal,
                ModeCount = 8,
                BaseFrequencyHz = 240f,
                DecaySeconds = 0.35f,
                Excitation = DspResonatorExcitation.NoiseBurst,
            };
            DspNoise noise = new() { Color = DspNoiseColor.Pink, Gain = 0.2f };
            DspPolyBlepOscillator oscillator = new()
            {
                Waveform = DspWaveform.Saw,
                FrequencyHz = 220f,
                Gain = 0.2f,
            };
            Assert.That(graph.TryAddSource(resonator, "hit", out int hitNode), Is.True);
            Assert.That(graph.TryAddSource(noise, "bed", out int noiseNode), Is.True);
            Assert.That(graph.TryAddSource(oscillator, "osc", out int oscNode), Is.True);
            DspChain filterChain = new();
            filterChain.Add(new DspFilter { Mode = DspFilterMode.LowPass, FrequencyHz = 1_200f });
            Assert.That(graph.TryAddNode(filterChain, "filter", out int filterNode), Is.True);
            Assert.That(graph.TryAddEdge(hitNode, filterNode), Is.True);
            Assert.That(graph.TryAddEdge(noiseNode, filterNode), Is.True);
            Assert.That(graph.TryAddEdge(oscNode, filterNode), Is.True);

            DspRenderer renderer = new();
            Assert.That(renderer.TryPrepare(graph, Rate, BlockFrames, Channels, 42UL, TotalFrames), Is.True);
            Assert.That(renderer.TryScheduleParameter(0L, new("hit", "trigger"), 0.9f), Is.True);
            Assert.That(renderer.TryScheduleParameter(37L, new("filter", "frequencyHz"), 4_200f), Is.True);
            Assert.That(renderer.TryScheduleParameter(513L, new("osc", "frequencyHz"), 440f), Is.True);
            Assert.That(renderer.TryScheduleParameter(1_025L, new("bed", "gain"), 0.05f), Is.True);

            float[] chunk = new float[113 * Channels];
            bool stalled = false;

            void RenderPass()
            {
                renderer.Reset();
                while (!renderer.IsComplete)
                {
                    int wrote = renderer.Render(113, chunk, 0);
                    if (wrote <= 0)
                    {
                        stalled = true;
                        break;
                    }
                }
            }

            Action run = RenderPass;
            for (int warmup = 0; warmup < 8; ++warmup)
            {
                run();
                Assert.That(stalled, Is.False, "warmup Render must make progress");
            }

            AllocationCounter.AssertNoAllocations(run, 128, "A DspRenderer render-and-reset pass");
            Assert.That(stalled, Is.False, "measured Render stalled before completion");

            DspGraph inputGraph = new();
            DspChain inputChain = new();
            inputChain.Add(new DspFilter { Mode = DspFilterMode.LowPass, FrequencyHz = 1_000f });
            Assert.That(inputGraph.TryAddNode(inputChain, "in", out int inNode), Is.True);
            DspRenderer inputRenderer = new();
            Assert.That(inputRenderer.TryPrepare(inputGraph, inNode, inNode, Rate, BlockFrames, Channels, 9UL, TotalFrames, out _), Is.True);
            Assert.That(inputRenderer.TryScheduleParameter(200L, new("in", "frequencyHz"), 4_000f), Is.True);
            float[] sourceChunk = new float[113 * Channels];
            bool inputStalled = false;

            void RenderInputPass()
            {
                inputRenderer.Reset();
                while (!inputRenderer.IsComplete)
                {
                    int wrote = inputRenderer.Render(113, sourceChunk, 0, chunk, 0);
                    if (wrote <= 0)
                    {
                        inputStalled = true;
                        break;
                    }
                }
            }

            Action runInput = RenderInputPass;
            for (int warmup = 0; warmup < 8; ++warmup)
            {
                runInput();
                Assert.That(inputStalled, Is.False, "warmup external-input Render must make progress");
            }

            AllocationCounter.AssertNoAllocations(runInput, 128, "A DspRenderer external-input pass");
            Assert.That(inputStalled, Is.False, "measured external-input Render stalled before completion");
        }

        [Test]
        public void ASyntheticCuePlaysWithZeroAllocationsAtPlay()
        {
            using MadeObjects made = new();
            DspResonatorBankAsset resonator = made.Track(
                DspResonatorBankAsset.Create(
                    new DspResonatorBankOptions
                    {
                        ModeCount = 6,
                        BaseFrequencyHz = 260f,
                        DecaySeconds = 0.25f,
                    }
                )
            );
            DspFilterAsset filter = made.Track(DspFilterAsset.Create(new DspFilterOptions { FrequencyHz = 3_600f }));
            DspChainAsset chain = made.Track(DspChainAsset.Create(new(filter)));
            DspGraphAsset graph = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[] { DspGraphNode.ForSource("hit", resonator), new DspGraphNode("out", chain) },
                        Edges = new[] { new DspGraphEdge("hit", "out") },
                        OutputNode = "out",
                    }
                )
            );
            SfxRenderRecipe firstRecipe = new(
                new(graph)
                {
                    Seed = 101UL,
                    LengthSeconds = 0.1f,
                    SampleRate = 16_000,
                    Channels = 1,
                    Knobs = new[] { new SfxRenderKnob(new("hit", "baseFrequencyHz"), 240f) },
                }
            );
            SfxRenderRecipe secondRecipe = new(
                new(graph)
                {
                    Seed = 202UL,
                    LengthSeconds = 0.1f,
                    SampleRate = 16_000,
                    Channels = 1,
                    Knobs = new[] { new SfxRenderKnob(new("hit", "baseFrequencyHz"), 320f) },
                }
            );
            SfxVariation variation = new(true, -50f, 50f, -1.5f, 0f)
            {
                UseShuffle = true,
                UseLowPass = true,
                MinimumLowPassHertz = 3_000f,
                MaximumLowPassHertz = 10_000f,
            };
            SfxCue cue = made.Track(
                SfxCue.Create(
                    new SfxCueOptions(new[] { new SfxVariant(new(firstRecipe) { StartTimeSeconds = 0.01f }), new SfxVariant(secondRecipe) })
                    {
                        Variation = variation,
                        Key = "synth-hit",
                        MinimumIntervalSeconds = 0f,
                    }
                )
            );
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(cue) { VoiceCount = 1, DrawSeed = 42 }));
            Assert.That(player.WarmClipCacheCount, Is.EqualTo(2), "BuildVoices must pre-render both synthetic takes before Play");

            AudioSource voice = player.GetComponentInChildren<AudioSource>();
            Assert.That(voice != null, Is.True, "The synthetic cue must use a pooled voice.");

            int started = 0;
            bool hadClip = true;
            void PlaySynthetic()
            {
                if (player.Play("synth-hit"))
                {
                    ++started;
                    if (voice.clip == null)
                    {
                        hadClip = false;
                    }
                }

                voice.Stop();
            }

            Action play = PlaySynthetic;
            for (int warmup = 0; warmup < 64; ++warmup)
            {
                play();
            }

            Assert.That(started, Is.EqualTo(64));
            Assert.That(hadClip, Is.True);

            const int Plays = 1_000;
            started = 0;
            AllocationCounter.AssertNoAllocations(play, Plays, "A warmed synthetic Play");

            Assert.That(started, Is.EqualTo(Plays), "Every warmed synthetic Play must succeed.");
            Assert.That(hadClip, Is.True, "Every synthetic Play must assign a rendered AudioClip.");

            // Reference cue warmed via SfxPlayer.Warm(cue) and an invalid-recipe cue must also allocate zero on Play.
            SfxCue referenceCue = made.Track(
                SfxCue.Create(
                    new SfxCueOptions(
                        new[]
                        {
                            new SfxVariant(
                                new SfxRenderRecipe(
                                    new(graph)
                                    {
                                        Seed = 303UL,
                                        LengthSeconds = 0.1f,
                                        SampleRate = 16_000,
                                        Channels = 1,
                                    }
                                )
                            ),
                        }
                    )
                    {
                        MinimumIntervalSeconds = 0f,
                    }
                )
            );
            Assert.That(player.Warm(referenceCue), Is.True);
            int referenceStarted = 0;
            void PlayReference()
            {
                if (player.Play(referenceCue))
                {
                    ++referenceStarted;
                }

                voice.Stop();
            }

            Action playReference = PlayReference;
            for (int warmup = 0; warmup < 16; ++warmup)
            {
                playReference();
            }

            referenceStarted = 0;
            AllocationCounter.AssertNoAllocations(playReference, Plays, "A warmed reference synthetic Play");
            Assert.That(referenceStarted, Is.EqualTo(Plays));

            SfxCue invalidCue = made.Track(
                SfxCue.Create(
                    new SfxCueOptions(
                        new[]
                        {
                            new SfxVariant(
                                new SfxRenderRecipe(
                                    new(graph)
                                    {
                                        Seed = 404UL,
                                        LengthSeconds = 0.1f,
                                        Knobs = new[] { new SfxRenderKnob(new("hit", "missingKnob"), 1f) },
                                    }
                                )
                            ),
                        }
                    )
                    {
                        MinimumIntervalSeconds = 0f,
                    }
                )
            );
            LogAssert.Expect(LogType.Warning, new Regex("missingKnob"));
            Assert.That(player.Warm(invalidCue), Is.False);
            int invalidStarted = 0;
            void PlayInvalid()
            {
                if (player.Play(invalidCue))
                {
                    ++invalidStarted;
                }
            }

            Action playInvalid = PlayInvalid;
            for (int warmup = 0; warmup < 16; ++warmup)
            {
                playInvalid();
            }

            AllocationCounter.AssertNoAllocations(playInvalid, Plays, "Playing a failed synthetic cue");
            Assert.That(invalidStarted, Is.Zero);
        }

        [Test]
        public void R6SourcesAndMultiVariantSyntheticCueAllocateNothingOnHotPath()
        {
            const int sampleRate = 48_000;
            const int blockFrames = 256;
            const int channels = 2;
            float[] block = new float[blockFrames * channels];

            DspKarplusString pluck = new() { FrequencyHz = 330f, DecaySeconds = 0.8f };
            DspFmBell bell = new()
            {
                BaseFrequencyHz = 440f,
                ModulatorRatio = 1.4f,
                ModulationIndex = 3f,
                DecaySeconds = 0.6f,
            };
            DspThud thud = new()
            {
                StartFrequencyHz = 220f,
                FrequencyHz = 55f,
                PitchDecaySeconds = 0.05f,
                DecaySeconds = 0.3f,
            };
            DspDust dust = new() { DensityHz = 80f, Gain = 0.8f };
            DspParticle particle = new()
            {
                BaseFrequencyHz = 1_000f,
                SpreadSemitones = 8f,
                RandomRateHz = 10f,
                DensityHz = 40f,
            };

            DspSource[] sources = { pluck, bell, thud, dust, particle };
            foreach (DspSource source in sources)
            {
                source.SetSeed(88UL);
                Assert.That(source.TryPrepare(sampleRate, blockFrames, channels), Is.True);
                source.Trigger(0);
            }

            void RunSources()
            {
                particle.TrySetScale(DspScale.Minor);
                foreach (DspSource source in sources)
                {
                    source.Process(block, 0, block.Length, channels);
                }
            }

            Action processSources = RunSources;
            for (int warmup = 0; warmup < 16; ++warmup)
            {
                processSources();
            }

            AllocationCounter.AssertNoAllocations(processSources, 500, "An R6 source block");

            using MadeObjects made = new();
            DspKarplusStringAsset pluckAsset = made.Track(DspKarplusStringAsset.Create(new DspKarplusStringOptions { FrequencyHz = 260f, DecaySeconds = 0.3f }));
            DspGraphAsset graph = made.Track(DspGraphAsset.Create(new DspGraphOptions { Nodes = new[] { DspGraphNode.ForSource("pluck", pluckAsset) }, OutputNode = "pluck" }));
            SfxRenderRecipe baseRecipe = new(
                new(graph)
                {
                    Seed = 505UL,
                    LengthSeconds = 0.1f,
                    SampleRate = 16_000,
                    Channels = 1,
                }
            );
            SfxVariant[] variants = SfxVariant.FromRecipeVariations(baseRecipe, 4, new[] { new SfxRenderKnobRange(new("pluck", "frequencyHz"), 200f, 340f) });
            SfxCue cue = made.Track(SfxCue.Create(new SfxCueOptions(variants) { Key = "multi-pluck", MinimumIntervalSeconds = 0f }));
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(cue) { VoiceCount = 1 }));
            AudioSource voice = player.GetComponentInChildren<AudioSource>();
            Assert.That(voice != null, Is.True);

            int started = 0;
            void PlayMulti()
            {
                if (player.Play("multi-pluck"))
                {
                    ++started;
                }

                voice.Stop();
            }

            Action play = PlayMulti;
            for (int warmup = 0; warmup < 32; ++warmup)
            {
                play();
            }

            started = 0;
            AllocationCounter.AssertNoAllocations(play, 1_000, "A multi-variant synthetic Play");
            Assert.That(started, Is.EqualTo(1_000));
        }

        [TestCase(false, TestName = "Warmed context take selection allocates zero bytes without shuffle")]
        [TestCase(true, TestName = "Warmed context take selection allocates zero bytes with shuffle")]
        public void ContextTakeSelectionAllocatesNothingAfterWarmup(bool useShuffle)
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
                        }
                    )
                    {
                        Variation = new SfxVariation { UseShuffle = useShuffle },
                        Key = "footstep-alloc",
                        MinimumIntervalSeconds = 0f,
                    }
                )
            );
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(footstep) { VoiceCount = 2 }));
            AudioSource[] voices = player.GetComponentsInChildren<AudioSource>();
            SfxPlayOptions wood = new() { Context = "wood/walk" };
            SfxPlayOptions tile = new() { Context = "tile/walk" };

            int played = 0;
            void Step()
            {
                if (player.Play(footstep, wood))
                {
                    ++played;
                }
                if (player.Play(footstep, tile))
                {
                    ++played;
                }

                voices[0].Stop();
                voices[1].Stop();
            }

            Action run = Step;
            for (int warmup = 0; warmup < 16; ++warmup)
            {
                run();
            }

            played = 0;
            AllocationCounter.AssertNoAllocations(run, 500, useShuffle ? "context Play with shuffle" : "context Play");
            Assert.That(played, Is.EqualTo(1_000));
        }

        [Test]
        public void PlayingOnASixteenVoicePoolAndCentredListenerDoesNotAllocate()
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
                GameObject cameraObject = made.Track(new GameObject("Allocation MainCamera"));
                cameraObject.tag = "MainCamera";
                cameraObject.transform.position = new Vector3(1f, 0f, 0f);
                cameraObject.transform.rotation = Quaternion.identity;
                _ = cameraObject.AddComponent<Camera>();
                _ = cameraObject.AddComponent<AudioListener>();

                SfxCue flat = Cue(made);
                SfxCueOptions centredOptions = new(new[] { new SfxVariant(Clip(made)), new SfxVariant(Clip(made)) })
                {
                    MinimumIntervalSeconds = 0f,
                    SpatialBlend = 1f,
                    HeardCentred = true,
                };
                SfxCue centred = made.Track(SfxCue.Create(in centredOptions));
                SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(flat, centred) { VoiceCount = 16 }));
                AudioSource[] voices = player.GetComponentsInChildren<AudioSource>();
                Assert.That(voices.Length, Is.EqualTo(16));

                const int Batches = 100;
                const int Calls = MeasuredCalls / Batches;
                long[] flatDurations = new long[Batches];
                long[] centredDurations = new long[Batches];
                long[] legacyScanDurations = new long[Batches];
                Vector3 sourcePosition = new(4f, 4f, 0f);
                int voiceCursor = 0;
                int flatStarted = 0;
                int centredStarted = 0;
                int legacyScans = 0;
                int batch = 0;

                void RunFlatBatch()
                {
                    long start = Stopwatch.GetTimestamp();
                    for (int call = 0; call < Calls; ++call)
                    {
                        if (player.Play(flat))
                        {
                            ++flatStarted;
                        }

                        voices[voiceCursor].Stop();
                        voiceCursor = (voiceCursor + 1) & 15;
                    }

                    flatDurations[batch] = Stopwatch.GetTimestamp() - start;
                }

                void RunCentredBatch()
                {
                    long start = Stopwatch.GetTimestamp();
                    for (int call = 0; call < Calls; ++call)
                    {
                        if (player.Play(centred, sourcePosition))
                        {
                            ++centredStarted;
                        }

                        voices[voiceCursor].Stop();
                        voiceCursor = (voiceCursor + 1) & 15;
                    }

                    centredDurations[batch] = Stopwatch.GetTimestamp() - start;
                }

                void RunLegacyControlBatch()
                {
                    long start = Stopwatch.GetTimestamp();
                    for (int call = 0; call < Calls; ++call)
                    {
                        for (int index = 0; index < 16; ++index)
                        {
                            _ = player.TryGetVoiceState(index, out _, out _);
                        }

                        Camera main = Camera.main;
                        if (main != null && main.TryGetComponent(out AudioListener _))
                        {
                            ++legacyScans;
                        }
                    }

                    legacyScanDurations[batch] = Stopwatch.GetTimestamp() - start;
                }

                void MeasureBatch()
                {
                    bool flatFirst = batch % 2 == 0;
                    if (flatFirst)
                    {
                        RunFlatBatch();
                        RunCentredBatch();
                        RunLegacyControlBatch();
                    }
                    else
                    {
                        RunLegacyControlBatch();
                        RunCentredBatch();
                        RunFlatBatch();
                    }

                    ++batch;
                }

                MeasureBatch();
                Assert.That(flatStarted, Is.EqualTo(Calls));
                Assert.That(centredStarted, Is.EqualTo(Calls));
                Assert.That(legacyScans, Is.EqualTo(Calls));

                batch = 0;
                flatStarted = 0;
                centredStarted = 0;
                legacyScans = 0;
                AllocationCounter.AssertNoAllocations(MeasureBatch, Batches, "16-voice flat and centred Play");
                Assert.That(flatStarted, Is.EqualTo(MeasuredCalls));
                Assert.That(centredStarted, Is.EqualTo(MeasuredCalls));
                Assert.That(legacyScans, Is.EqualTo(MeasuredCalls));

                Report("16-voice flat play", flatDurations);
                Report("16-voice centred cached play", centredDurations);
                Report("16-voice legacy scan + Camera.main lookup", legacyScanDurations);

                static void Report(string operation, long[] durations)
                {
                    Array.Sort(durations);
                    double perCall = 1_000_000d / Stopwatch.Frequency / Calls;
                    double median = (durations[49] + durations[50]) * 0.5d * perCall;
                    TestContext.Out.WriteLine(
                        $"Sfx play timing for {operation} on {SystemInfo.processorType}, {Batches} batches of {Calls}. Median {median:F3} us, p95 {durations[94] * perCall:F3} us per call."
                    );
                }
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
        [Category(BaseCategory)]
        public void DspVoicePoolWarmupSavingsAndWarmedPlayAllocateZeroBytes()
        {
            using MadeObjects made = new();
            const int Voices = 16;
            const int CueCount = 20;
            AudioClip clip = Clip(made);

            DspChainAsset[] chains = new DspChainAsset[CueCount];
            SfxCue[] cues = new SfxCue[CueCount];
            for (int index = 0; index < CueCount; ++index)
            {
                DspChainAsset chain = made.Track(
                    DspChainAsset.Create(
                        new(
                            made.Track(
                                DspDelayAsset.Create(
                                    new DspDelayOptions
                                    {
                                        DelaySeconds = 0.25f,
                                        Feedback = 0.3f,
                                        EchoLevel = 0.4f,
                                    }
                                )
                            ),
                            made.Track(DspLimiterAsset.Create(new DspLimiterOptions { CeilingDecibels = -1f, LookaheadSeconds = 0.005f }))
                        )
                    )
                );
                chains[index] = chain;
                cues[index] = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(clip) }) { MinimumIntervalSeconds = 0f, Chain = chain }));
            }

            // Warm one throwaway host so first-time Unity component/DSP type init does not skew warm-up counts.
            AudioFilterHost warmupHost = made.Track(new GameObject("warmup-dsp-host")).AddComponent<AudioFilterHost>();
            warmupHost.Warm(chains[0]);
            int channelCount = warmupHost.ChannelCount;

            // Measure legacy per-voice warming (16 voices each warming all 20 chains = 320 slots).
            AudioFilterHost[] legacyHosts = new AudioFilterHost[Voices];
            for (int voice = 0; voice < Voices; ++voice)
            {
                legacyHosts[voice] = made.Track(new GameObject($"legacy-dsp-host-{voice}")).AddComponent<AudioFilterHost>();
            }

            long legacyAllocSamples = AllocationCounter.Count(
                () =>
                {
                    foreach (AudioFilterHost host in legacyHosts)
                    {
                        foreach (DspChainAsset chain in chains)
                        {
                            host.Warm(chain);
                        }
                    }
                },
                1
            );
            int legacyInstances = Voices * CueCount * channelCount;

            // Measure pooled SfxPlayer warm-up (16 voices sharing DspVoicePool across 20 cues = 40 slots).
            SfxLibrary library = made.Track(SfxLibrary.Create(new(cues) { VoiceCount = Voices }));
            SfxPlayer pooledPlayer = made.Track(new GameObject("pooled-dsp-sfx")).AddComponent<SfxPlayer>();
            long pooledAllocSamples = AllocationCounter.Count(() => pooledPlayer.Library = library, 1);
            int pooledSlots = pooledPlayer.DspPool.PreparedChainSlotCount;
            int pooledInstances = pooledPlayer.DspPool.PreparedChainInstanceCount;

            Assert.That(pooledSlots, Is.EqualTo(CueCount * 2), "pooled warm-up prepares 2 slots per cue instead of VoiceCount per cue");
            Assert.That(pooledInstances, Is.EqualTo(CueCount * 2 * channelCount));
            Assert.That(pooledInstances * 8, Is.EqualTo(legacyInstances));
            Assert.That(pooledAllocSamples, Is.LessThan(legacyAllocSamples / 2), "pooled warm-up must reduce allocation count sharply");

            TestContext.Out.WriteLine(
                $"Dsp voice pool warm-up ({Voices} voices x {CueCount} cues x {channelCount}ch): legacy {legacyInstances} instances ({legacyAllocSamples:N0} {AllocationCounter.Unit}) -> pooled {pooledInstances} instances ({pooledAllocSamples:N0} {AllocationCounter.Unit})."
            );

            // Now verify 0-byte allocation on warmed Play, TryPlayLooping, dynamic Warm(chain/graph), and ProcessBuffer.
            DspChainAsset dynamicChain = made.Track(
                DspChainAsset.Create(new(made.Track(DspLimiterAsset.Create(DspLimiterOptions.Default)), made.Track(DspDistortionAsset.Create(DspDistortionOptions.Default))))
            );
            DspChainAsset branch = made.Track(DspChainAsset.Create(new(made.Track(DspLimiterAsset.Create(DspLimiterOptions.Default)))));
            DspGraphAsset dynamicGraph = made.Track(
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
            SfxCue dynamicCue = made.Track(
                SfxCue.Create(
                    new SfxCueOptions(new[] { new SfxVariant(clip) })
                    {
                        Graph = dynamicGraph,
                        MinimumIntervalSeconds = 0f,
                        Chain = dynamicChain,
                    }
                )
            );
            SfxCue loopCue = made.Track(
                SfxCue.Create(
                    new SfxCueOptions(new[] { new SfxVariant(clip) })
                    {
                        Graph = dynamicGraph,
                        MinimumIntervalSeconds = 0f,
                        Loop = true,
                        Chain = dynamicChain,
                    }
                )
            );

            SfxPlayer playPlayer = SfxPlayer(made, SfxLibrary.Create(new(cues[0]) { VoiceCount = 4, LoopingVoiceLimit = 2 }));
            Assert.That(playPlayer.Warm(dynamicChain), Is.True);
            Assert.That(playPlayer.Warm(dynamicGraph), Is.True);
            Assert.That(playPlayer.DspPool.GetPreparedSlotCount(dynamicChain), Is.EqualTo(4));
            Assert.That(playPlayer.DspPool.GetPreparedSlotCount(dynamicGraph), Is.EqualTo(4));

            AudioSource[] playVoices = playPlayer.GetComponentsInChildren<AudioSource>();
            AudioFilterHost[] playHosts = playPlayer.GetComponentsInChildren<AudioFilterHost>();
            foreach (AudioFilterHost host in playHosts)
            {
                host.enabled = false;
            }

            float[] block = new float[channelCount * 32];
            int started = 0;

            void ExercisePooledPlayAndLoop()
            {
                if (playPlayer.Play(cues[0]))
                {
                    ++started;
                }

                if (playPlayer.Play(dynamicCue))
                {
                    ++started;
                }

                if (playPlayer.TryPlayLooping(loopCue, out SfxVoiceHandle loop))
                {
                    ++started;
                    playHosts[loop.voice].ProcessBuffer(block, channelCount);
                    _ = playPlayer.Stop(loop);
                }

                foreach (AudioSource voice in playVoices)
                {
                    voice.Stop();
                }
            }

            Action exercise = ExercisePooledPlayAndLoop;
            for (int warmup = 0; warmup < 64; ++warmup)
            {
                exercise();
            }

            Assert.That(started, Is.EqualTo(64 * 3));
            started = 0;
            const int Cycles = 2_000;
            AllocationCounter.AssertNoAllocations(exercise, Cycles, "Warmed DspVoicePool Play, TryPlayLooping, and ProcessBuffer");
            Assert.That(started, Is.EqualTo(Cycles * 3));
            Assert.That(playPlayer.DspPool.GetPreparedSlotCount(dynamicChain), Is.EqualTo(4), "warmed dynamic chain must not grow pool slots during play");
            Assert.That(playPlayer.DspPool.GetPreparedSlotCount(dynamicGraph), Is.EqualTo(4), "warmed dynamic graph must not grow pool slots during play");
        }

        [Test]
        [Category(BaseCategory)]
        public void FluentOptionsBuildersAllocateZeroBytes()
        {
            using MadeObjects made = new();
            AudioClip clip = Clip(made);
            SfxVariant[] variants = { new SfxVariant(clip) };
            SfxCue leader = Cue(made, key: "leader");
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
            SfxVariation variation = new(true, -50f, 50f, -3f, 0f);
            SfxCueOptions cueTemplate = new SfxCueOptions(variants).WithKey("template").WithVolume(0.5f);
            MusicTrackOptions trackTemplate = new MusicTrackOptions(clip).WithContext("template").WithVolumeScale(0.8f);
            SfxCueOptions expectedCue = new(variants)
            {
                Key = "cue",
                Priority = SfxPriority.High,
                MinimumIntervalSeconds = 0f,
                Loop = true,
                Volume = 0f,
                PitchJitter = 0.1f,
                Variation = variation,
                SpatialBlend = 0.5f,
                FalloffStartUnits = 0f,
                FalloffEndUnits = 0f,
                HeardCentred = true,
                FollowsTakeOf = leader,
                IgnoresListenerPause = true,
                MixerGroupOverride = null,
                Chain = chain,
                Graph = graph,
            };
            SfxCueOptions expectedCueBranch = new(variants)
            {
                Key = "branch",
                Volume = 0.25f,
                Loop = false,
            };
            MusicTrackOptions expectedTrack = new(clip)
            {
                IntroClip = clip,
                Context = "boss",
                Loop = false,
                VolumeScale = 0f,
                StartTimeSeconds = 0.5f,
                ClipLoadType = MusicClipLoadType.Streaming,
                Chain = chain,
                Graph = graph,
            };
            MusicTrackOptions expectedTrackBranch = new(clip)
            {
                Context = "branch",
                Loop = true,
                VolumeScale = 0.5f,
            };
            int verified = 0;

            void ExerciseFluentBuilders()
            {
                SfxCueOptions cueOptions = SfxCueOptions
                    .Default.WithVariants(variants)
                    .WithKey("cue")
                    .WithPriority(SfxPriority.High)
                    .WithMinimumIntervalSeconds(0f)
                    .WithLoop()
                    .WithVolume(0f)
                    .WithPitchJitter(0.1f)
                    .WithVariation(in variation)
                    .WithSpatialBlend(0.5f)
                    .WithFalloffStartUnits(0f)
                    .WithFalloffEndUnits(0f)
                    .WithHeardCentred()
                    .WithFollowsTakeOf(leader)
                    .WithIgnoresListenerPause()
                    .WithMixerGroupOverride(null)
                    .WithChain(chain)
                    .WithGraph(graph);

                SfxCueOptions cueBranch = cueTemplate.WithKey("branch").WithVolume(0.25f).WithLoop(false);

                MusicTrackOptions trackOptions = MusicTrackOptions
                    .Default.WithClip(clip)
                    .WithIntroClip(clip)
                    .WithContext("boss")
                    .WithLoop(false)
                    .WithVolumeScale(0f)
                    .WithStartTimeSeconds(0.5f)
                    .WithClipLoadType(MusicClipLoadType.Streaming)
                    .WithChain(chain)
                    .WithGraph(graph);

                MusicTrackOptions trackBranch = trackTemplate.WithContext("branch").WithLoop().WithVolumeScale(0.5f);

                if (cueOptions.Equals(expectedCue) && cueBranch.Equals(expectedCueBranch) && trackOptions.Equals(expectedTrack) && trackBranch.Equals(expectedTrackBranch))
                {
                    ++verified;
                }
            }

            Action exercise = ExerciseFluentBuilders;
            for (int warmup = 0; warmup < WarmupCalls; ++warmup)
            {
                exercise();
            }

            Assert.That(verified, Is.EqualTo(WarmupCalls));
            verified = 0;
            AllocationCounter.AssertNoAllocations(exercise, MeasuredCalls, "Fluent SfxCueOptions and MusicTrackOptions builders");
            Assert.That(verified, Is.EqualTo(MeasuredCalls));
            Assert.That(cueTemplate.Key, Is.EqualTo("template"));
            Assert.That(cueTemplate.Volume, Is.EqualTo(0.5f));
            Assert.That(trackTemplate.Context, Is.EqualTo("template"));
            Assert.That(trackTemplate.VolumeScale, Is.EqualTo(0.8f));
        }

        [Test]
        [Category(BaseCategory)]
        public void PlayChainProcessBufferAndLiveParameterUpdatesAllocateZeroBytes()
        {
            using MadeObjects made = new();
            DspChainAsset chain = made.Track(
                DspChainAsset.Create(
                    new(
                        made.Track(DspFilterAsset.Create(new DspFilterOptions { FrequencyHz = 2_400f, Quality = 0.7f })),
                        made.Track(DspFilterAsset.Create(new DspFilterOptions { FrequencyHz = 4_200f, Quality = 1.0f }))
                    )
                )
            );
            DspChainAsset playChain = made.Track(DspChainAsset.Create(new(made.Track(DspFilterAsset.Create(new DspFilterOptions { FrequencyHz = 3_000f, Quality = 0.8f })))));
            DspChainAsset busChain = made.Track(DspChainAsset.Create(new(made.Track(DspFilterAsset.Create(new DspFilterOptions { FrequencyHz = 5_000f, Quality = 0.9f })))));
            DspChainAsset branchChain = made.Track(DspChainAsset.Create(new(made.Track(DspFilterAsset.Create(new DspFilterOptions { FrequencyHz = 1_800f, Quality = 0.75f })))));
            DspPolyBlepOscillatorAsset osc = made.Track(DspPolyBlepOscillatorAsset.Create(new DspPolyBlepOscillatorOptions { FrequencyHz = 220f, Gain = 0.25f }));
            DspGraphAsset graph = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[] { new DspGraphNode("in", null), DspGraphNode.ForSource("osc", osc), new DspGraphNode("branch", branchChain), new DspGraphNode("out", null) },
                        Edges = new[] { new DspGraphEdge("in", "branch"), new DspGraphEdge("osc", "branch"), new DspGraphEdge("branch", "out") },
                        InputNode = "in",
                        OutputNode = "out",
                    }
                )
            );

            AudioFilterHost host = made.Track(new GameObject("alloc-host")).AddComponent<AudioFilterHost>();
            host.enabled = false;
            host.PrepareCueLowPass();
            host.SetCueLowPass(1_600f);
            host.Chain = chain;
            host.PlayChain = playChain;
            host.Graph = graph;
            host.BusChain = busChain;

            AudioMixBus mixBus = made.Track(new GameObject("alloc-mixbus")).AddComponent<AudioMixBus>();
            mixBus.enabled = false;
            mixBus.Chain = playChain;
            mixBus.Chain = busChain;

            float[] stereoBlock = new float[128];
            float[] monoBlock = new float[64];
            int step = 0;
            int updated = 0;

            void Exercise()
            {
                float frequency = 600f + ((step & 15) * 100f);
                float quality = 0.7f + ((step & 7) * 0.1f);
                float gain = 0.1f + ((step & 7) * 0.05f);
                bool ok =
                    host.TrySetChainParameter("frequencyHz", frequency)
                    && host.TrySetChainParameter(1, "quality", quality)
                    && host.TrySetPlayChainParameter("frequencyHz", frequency)
                    && host.TrySetPlayChainParameter(0, "quality", quality)
                    && host.TrySetBusParameter("frequencyHz", frequency)
                    && host.TrySetBusParameter(0, "quality", quality)
                    && host.TrySetGraphParameter(new("branch", "frequencyHz"), frequency)
                    && host.TrySetGraphParameter(new("branch", "quality", 0), quality)
                    && host.TrySetGraphParameter(new("osc", "gain"), gain)
                    && mixBus.TrySetParameter("frequencyHz", frequency)
                    && mixBus.TrySetParameter(0, "quality", quality);

                if (ok)
                {
                    ++updated;
                }

                stereoBlock[0] = 0.5f;
                monoBlock[0] = 0.5f;
                host.ProcessBuffer(stereoBlock, 2);
                host.ProcessBuffer(monoBlock, 1);
                mixBus.ProcessBuffer(stereoBlock, 2);
                mixBus.ProcessBuffer(monoBlock, 1);

                if ((step & 31) == 31)
                {
                    // A new play hands each stage back and restores what the calls above changed.
                    host.Chain = chain;
                    host.PlayChain = playChain;
                    host.Graph = graph;
                    host.BusChain = busChain;
                    host.RestartEffects();
                    mixBus.Chain = playChain;
                    mixBus.Chain = busChain;
                    host.ProcessBuffer(stereoBlock, 2);
                }

                ++step;
            }

            Action exercise = Exercise;
            for (int warmup = 0; warmup < 128; ++warmup)
            {
                exercise();
            }

            Assert.That(updated, Is.EqualTo(128));
            updated = 0;
            const int Cycles = 2_000;
            AllocationCounter.AssertNoAllocations(exercise, Cycles, "warmed play chain blocks, parameter calls on every shape, and restores on a new play");
            Assert.That(updated, Is.EqualTo(Cycles));

            /*
                A host prepared just now has never recorded a change. Its first one must find room already made, so each
                measured call goes to another fresh host. The first host warms the delegate and its literals.
            */
            const int FreshHosts = 9;
            AudioFilterHost[] fresh = new AudioFilterHost[FreshHosts];
            for (int index = 0; index < FreshHosts; ++index)
            {
                AudioFilterHost prepared = made.Track(new GameObject($"alloc-fresh-host-{index}")).AddComponent<AudioFilterHost>();
                prepared.enabled = false;
                prepared.Chain = chain;
                prepared.PlayChain = playChain;
                prepared.Graph = graph;
                prepared.BusChain = busChain;
                fresh[index] = prepared;
            }

            int nextFresh = 0;
            int freshUpdated = 0;
            Action firstChange = () =>
            {
                AudioFilterHost target = fresh[nextFresh++];
                if (
                    target.TrySetChainParameter("frequencyHz", 700f)
                    && target.TrySetChainParameter("quality", 0.9f)
                    && target.TrySetPlayChainParameter("frequencyHz", 700f)
                    && target.TrySetBusParameter("frequencyHz", 700f)
                    && target.TrySetGraphParameter(new("branch", "frequencyHz"), 700f)
                    && target.TrySetGraphParameter(new("osc", "gain"), 0.3f)
                )
                {
                    ++freshUpdated;
                }
            };
            firstChange();
            AllocationCounter.AssertNoAllocations(firstChange, FreshHosts - 1, "the first parameter changes on a freshly prepared host");
            Assert.That(freshUpdated, Is.EqualTo(FreshHosts));
        }

        [Test]
        public void TheProfilerSeesASingleTransientAllocation()
        {
            Action allocate = static () => GC.KeepAlive(new byte[16]);
            allocate();
            long allocations = AllocationCounter.Count(allocate, 1);

            Assert.That(allocations, Is.EqualTo(1));
        }

        private sealed class CountingRandom : ISfxRandom
        {
            internal int Draws { get; private set; }

            public double NextDouble()
            {
                ++Draws;
                return 0.75;
            }
        }
    }
}
