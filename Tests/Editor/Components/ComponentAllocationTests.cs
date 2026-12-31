namespace WallstopStudios.DxAudio.Tests.Components
{
    using System;
    using NUnit.Framework;
    using UnityEngine;
    using WallstopStudios.DxAudio.Components;
    using WallstopStudios.DxAudio.Tests.Editor;
    using Stopwatch = System.Diagnostics.Stopwatch;

    /// <summary>Verifies warmed steady-state trigger, zone enter/tick/exit, and lease release paths allocate zero bytes.</summary>
    [TestFixture]
    public sealed class ComponentAllocationTests
    {
        private const int WarmupCalls = 256;
        private const int MeasuredCalls = 10_000;

        private static void Measure(string operation, Action action)
        {
            for (int index = 0; index < WarmupCalls; ++index)
            {
                action();
            }

            long start = Stopwatch.GetTimestamp();
            long counted = AllocationCounter.Count(action, MeasuredCalls);
            double meanMicroseconds = (Stopwatch.GetTimestamp() - start) * 1_000_000d / Stopwatch.Frequency / MeasuredCalls;
            Assert.That(counted, Is.Zero, $"{operation} ({MeasuredCalls:N0} calls) allocated {counted} {AllocationCounter.Unit}.");
            TestContext.Out.WriteLine($"Component timing for {operation} on {SystemInfo.processorType}, {MeasuredCalls} calls. Mean {meanMicroseconds:F3} us per call.");
        }

        [Test]
        public void SfxEmitterWarmedTriggerAndStopAllocateNothing()
        {
            using MadeObjects made = new();
            AudioClip clip = made.Track(AudioClip.Create("alloc-sfx", 4_000, 1, 8_000, stream: false));
            SfxCue cue = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(clip) }) { Key = "hit", MinimumIntervalSeconds = 0f }));
            SfxLibrary library = made.Track(SfxLibrary.Create(new SfxLibraryOptions(cue) { VoiceCount = 4, LoopingVoiceLimit = 1 }));
            SfxPlayer player = made.Track(new GameObject("alloc-sfx-player")).AddComponent<SfxPlayer>();
            player.Library = library;

            SfxEmitter emitter = made.Track(new GameObject("alloc-sfx-emitter")).AddComponent<SfxEmitter>();
            emitter.Player = player;
            emitter.Cue = cue;
            emitter.TriggerEvent = SfxEmitterTrigger.OnTriggerEnter;
            emitter.LayerMask = 1 << 5;
            emitter.RequiredTag = "Player";

            GameObject actor = made.Track(new GameObject("alloc-actor"));
            actor.layer = 5;
            actor.tag = "Player";

            int completed = 0;
            Measure("SfxEmitter trigger+stop", () =>
            {
                emitter.HandleTriggerEnter(actor);
                if (emitter.IsPlaying && emitter.TryStop(0f))
                {
                    ++completed;
                }
            });
            Assert.That(completed, Is.EqualTo(WarmupCalls + MeasuredCalls));
        }

        [Test]
        public void MusicTriggerZoneWarmedEnterTickAndExitAllocateNothing()
        {
            using MadeObjects made = new();
            AudioClip townClip = made.Track(AudioClip.Create("alloc-town", 4_000, 1, 8_000, stream: false));
            AudioClip bossClip = made.Track(AudioClip.Create("alloc-boss", 4_000, 1, 8_000, stream: false));
            MusicTrack town = made.Track(MusicTrack.Create(new MusicTrackOptions(townClip) { Context = "town" }));
            MusicTrack boss = made.Track(MusicTrack.Create(new MusicTrackOptions(bossClip) { Context = "boss" }));
            MusicLibrary library = made.Track(MusicLibrary.Create(new MusicLibraryOptions(town, boss) { FadeInSeconds = 0f, FadeOutSeconds = 0f }));
            MusicPlayer player = made.Track(new GameObject("alloc-music-player")).AddComponent<MusicPlayer>();
            player.Library = library;
            player.PlayContext("town");

            MusicTriggerZone zone = made.Track(new GameObject("alloc-music-zone")).AddComponent<MusicTriggerZone>();
#if DXAUDIO_PHYSICS_3D
            BoxCollider zoneTrigger = zone.gameObject.AddComponent<BoxCollider>();
            zoneTrigger.isTrigger = true;
#endif
            zone.Player = player;
            zone.Mode = MusicTriggerZoneMode.HoldOverride;
            zone.OverrideTrack = boss;
            zone.LayerMask = 1 << 5;
            zone.RequiredTag = "Player";

            GameObject actor = made.Track(new GameObject("alloc-actor"));
            actor.layer = 5;
            actor.tag = "Player";

            int completed = 0;
            Measure("MusicTriggerZone enter+tick+exit", () =>
            {
                zone.HandleTriggerEnter(actor, actor);
                bool held = zone.IsHoldingOverride;
                zone.Tick();
                zone.HandleTriggerExit(actor);
                if (held && !zone.IsHoldingOverride)
                {
                    ++completed;
                }
            });
            Assert.That(completed, Is.EqualTo(WarmupCalls + MeasuredCalls));
        }

        [Test]
        public void MusicDuckZoneWarmedEnterTickAndExitAllocateNothing()
        {
            using MadeObjects made = new();
            AudioClip clip = made.Track(AudioClip.Create("alloc-duck-music", 4_000, 1, 8_000, stream: false));
            MusicTrack track = made.Track(MusicTrack.Create(new MusicTrackOptions(clip) { Context = "main" }));
            MusicLibrary library = made.Track(MusicLibrary.Create(new MusicLibraryOptions(track) { FadeInSeconds = 0f, FadeOutSeconds = 0f }));
            MusicPlayer player = made.Track(new GameObject("alloc-duck-player")).AddComponent<MusicPlayer>();
            player.Library = library;
            player.PlayContext("main");

            MusicDuck duck = made.Track(
                MusicDuck.Create(
                    new MusicDuckOptions(MusicDuckHolders.Many)
                    {
                        VolumeScale = 0.4f,
                        ApplySeconds = 0f,
                        ReleaseSeconds = 0f,
                    }
                )
            );
            MusicDuckZone zone = made.Track(new GameObject("alloc-duck-zone")).AddComponent<MusicDuckZone>();
#if DXAUDIO_PHYSICS_3D
            BoxCollider zoneTrigger = zone.gameObject.AddComponent<BoxCollider>();
            zoneTrigger.isTrigger = true;
#endif
            zone.Player = player;
            zone.Duck = duck;
            zone.LayerMask = 1 << 5;
            zone.RequiredTag = "Player";

            GameObject actor = made.Track(new GameObject("alloc-actor"));
            actor.layer = 5;
            actor.tag = "Player";

            int completed = 0;
            Measure("MusicDuckZone enter+tick+exit", () =>
            {
                zone.HandleTriggerEnter(actor, actor);
                bool held = zone.IsHoldingDuck;
                zone.Tick();
                zone.HandleTriggerExit(actor);
                if (held && !zone.IsHoldingDuck)
                {
                    ++completed;
                }
            });
            Assert.That(completed, Is.EqualTo(WarmupCalls + MeasuredCalls));
        }
    }
}
