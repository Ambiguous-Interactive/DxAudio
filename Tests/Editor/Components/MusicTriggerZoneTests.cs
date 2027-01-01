namespace WallstopStudios.DxAudio.Tests.Components
{
    using NUnit.Framework;
    using UnityEngine;
    using WallstopStudios.DxAudio.Components;
    using WallstopStudios.DxAudio.Tests.Editor;

    /// <summary>Verifies <see cref="MusicTriggerZone"/> context switches, override leases, filtering, multi-occupant tracking, and teardown release.</summary>
    [TestFixture]
    public sealed class MusicTriggerZoneTests
    {
        private static AudioClip CreateClip(MadeObjects made, string name)
        {
            return made.Track(AudioClip.Create(name, 8_000, 1, 8_000, stream: false));
        }

        private static MusicTrack CreateTrack(MadeObjects made, string context)
        {
            return made.Track(MusicTrack.Create(new MusicTrackOptions(CreateClip(made, context)) { Context = context }));
        }

        private static MusicPlayer CreatePlayer(MadeObjects made, params MusicTrack[] tracks)
        {
            MusicLibrary library = made.Track(MusicLibrary.Create(new MusicLibraryOptions(tracks) { FadeInSeconds = 0f, FadeOutSeconds = 0f }));
            MusicPlayer player = made.Track(new GameObject("music-player")).AddComponent<MusicPlayer>();
            player.Library = library;
            return player;
        }

        private static MusicTriggerZone CreateZone(MadeObjects made, MusicPlayer player, MusicTriggerZoneMode mode)
        {
            MusicTriggerZone zone = made.Track(new GameObject("music-zone")).AddComponent<MusicTriggerZone>();
            zone.Player = player;
            zone.Mode = mode;
            return zone;
        }

        [Test]
        public void SwitchContextModeSwitchesOnEntryAndAllowsCleanReEntry()
        {
            using MadeObjects made = new();
            MusicTrack town = CreateTrack(made, "town");
            MusicTrack forest = CreateTrack(made, "forest");
            MusicPlayer player = CreatePlayer(made, town, forest);
            player.PlayContext("town");

            MusicTriggerZone zone = CreateZone(made, player, MusicTriggerZoneMode.SwitchContext);
            zone.Context = "forest";
            zone.LayerMask = 1 << 5;
            zone.RequiredTag = "Player";

            GameObject wrongTag = made.Track(new GameObject("wrong-tag"));
            wrongTag.layer = 5;
            wrongTag.tag = "MainCamera";

            GameObject hero = made.Track(new GameObject("hero"));
            hero.layer = 5;
            hero.tag = "Player";

            zone.HandleTriggerEnter(wrongTag, wrongTag);
            Assert.That(player.Current == town, Is.True);
            Assert.That(zone.IsOccupied, Is.False);

            zone.HandleTriggerEnter(hero, hero);
            Assert.That(player.Current == forest, Is.True);
            Assert.That(zone.IsOccupied, Is.True);
            Assert.That(zone.IsHoldingOverride, Is.False);

            // Another switch while occupied followed by a second matching actor entering switches back cleanly.
            player.PlayContext("town");
            Assert.That(player.Current == town, Is.True);
            GameObject secondHero = made.Track(new GameObject("second-hero"));
            secondHero.layer = 5;
            secondHero.tag = "Player";
            zone.HandleTriggerEnter(secondHero, secondHero);
            Assert.That(player.Current == forest, Is.True);

            // Exiting a SwitchContext zone does not revert the context.
            zone.HandleTriggerExit(hero);
            zone.HandleTriggerExit(secondHero);
            Assert.That(zone.IsOccupied, Is.False);
            Assert.That(player.Current == forest, Is.True);

            // Another switch after emptying followed by re-entering switches back cleanly.
            player.PlayContext("town");
            Assert.That(player.Current == town, Is.True);
            zone.HandleTriggerEnter(hero, hero);
            Assert.That(player.Current == forest, Is.True);
        }

        [Test]
        public void HoldOverrideModeHoldsOneLeaseAcrossMultipleOccupantsAndReleasesOnLastExit()
        {
            using MadeObjects made = new();
            MusicTrack town = CreateTrack(made, "town");
            MusicTrack boss = CreateTrack(made, "boss");
            MusicPlayer player = CreatePlayer(made, town, boss);
            player.PlayContext("town");

            MusicTriggerZone zone = CreateZone(made, player, MusicTriggerZoneMode.HoldOverride);
            zone.OverrideTrack = boss;
            zone.LayerMask = 1 << 5;
            zone.RequiredTag = "Player";

            GameObject heroBody = made.Track(new GameObject("hero-body"));
            heroBody.layer = 5;
            heroBody.tag = "Player";
            GameObject heroSensor = made.Track(new GameObject("hero-sensor"));
            heroSensor.layer = 5;
            heroSensor.tag = "Player";

            zone.enabled = false;
            zone.HandleTriggerEnter(heroBody, heroBody);
            Assert.That(zone.IsHoldingOverride, Is.False);
            Assert.That(zone.IsOccupied, Is.False);
            Assert.That(player.IsOverridden, Is.False);

            // Re-enabling the zone component while heroBody stayed inside restores the override lease without needing a new enter event.
            zone.enabled = true;
            zone.HandleEnable();
            Assert.That(zone.IsHoldingOverride, Is.True);
            Assert.That(zone.OccupantCount, Is.EqualTo(1));
            Assert.That(player.IsOverridden, Is.True);
            Assert.That(player.Current == boss, Is.True);

            // Disabling only the component releases the lease, and re-enabling restores it while the occupant remains inside.
            zone.enabled = false;
            zone.HandleDisable();
            Assert.That(zone.IsHoldingOverride, Is.False);
            Assert.That(player.IsOverridden, Is.False);
            zone.enabled = true;
            zone.HandleEnable();
            Assert.That(zone.IsHoldingOverride, Is.True);
            Assert.That(player.IsOverridden, Is.True);

            MusicOverrideLease firstLease = zone.ActiveLease;
            zone.HandleTriggerEnter(heroSensor, heroSensor);
            Assert.That(zone.OccupantCount, Is.EqualTo(2));
            Assert.That(zone.ActiveLease.Equals(firstLease), Is.True);

            // Compound trigger overlap for heroBody requires two exits before removing heroBody.
            zone.HandleTriggerEnter(heroBody, heroBody);
            zone.HandleTriggerExit(heroBody);
            Assert.That(zone.OccupantCount, Is.EqualTo(2));
            zone.HandleTriggerExit(heroBody);
            Assert.That(zone.OccupantCount, Is.EqualTo(1));
            Assert.That(zone.IsHoldingOverride, Is.True);
            Assert.That(player.IsOverridden, Is.True);

            // Exit works even if the occupant's layer/tag changed while inside.
            heroSensor.layer = 0;
            heroSensor.tag = "MainCamera";
            zone.HandleTriggerExit(heroSensor);
            Assert.That(zone.OccupantCount, Is.Zero);
            Assert.That(zone.IsHoldingOverride, Is.False);
            Assert.That(player.IsOverridden, Is.False);
            Assert.That(player.Current == town, Is.True);
        }

        [Test]
        public void HoldOverrideModeResolvesContextFallbackAndReleasesOnDisableDestroyAndPrune()
        {
            using MadeObjects made = new();
            MusicTrack town = CreateTrack(made, "town");
            MusicTrack shrine = CreateTrack(made, "shrine");
            MusicPlayer player = CreatePlayer(made, town, shrine);
            player.PlayContext("town");

            MusicTriggerZone zone = CreateZone(made, player, MusicTriggerZoneMode.HoldOverride);
            zone.Context = "shrine";

            GameObject hero = made.Track(new GameObject("hero"));

            // Disable releases override cleanly.
            zone.HandleTriggerEnter(hero, hero);
            Assert.That(player.IsOverridden, Is.True);
            Assert.That(player.Current == shrine, Is.True);
            zone.HandleDisable();
            Assert.That(zone.IsOccupied, Is.False);
            Assert.That(zone.IsHoldingOverride, Is.False);
            Assert.That(player.IsOverridden, Is.False);
            Assert.That(player.Current == town, Is.True);

            // Destroy releases override cleanly.
            zone.HandleTriggerEnter(hero, hero);
            Assert.That(player.IsOverridden, Is.True);
            zone.HandleDestroy();
            Assert.That(player.IsOverridden, Is.False);
            Assert.That(player.Current == town, Is.True);

            // Deactivated occupant is pruned on Tick and releases override.
            zone.HandleTriggerEnter(hero, hero);
            Assert.That(player.IsOverridden, Is.True);
            hero.SetActive(false);
            zone.Tick();
            Assert.That(zone.IsOccupied, Is.False);
            Assert.That(player.IsOverridden, Is.False);
            Assert.That(player.Current == town, Is.True);

            // Destroyed occupant is pruned on Tick and releases override.
            GameObject transient = made.Track(new GameObject("transient"));
            zone.HandleTriggerEnter(transient, transient);
            Assert.That(player.IsOverridden, Is.True);
            made.DestroyNow(transient);
            zone.Tick();
            Assert.That(zone.IsOccupied, Is.False);
            Assert.That(player.IsOverridden, Is.False);
            Assert.That(player.Current == town, Is.True);

            // Destroyed occupant passed to HandleTriggerExit releases immediately without waiting for Tick.
            GameObject immediateGone = made.Track(new GameObject("immediate-gone"));
            zone.HandleTriggerEnter(immediateGone, immediateGone);
            Assert.That(zone.IsHoldingOverride, Is.True);
            made.DestroyNow(immediateGone);
            zone.HandleTriggerExit(immediateGone);
            Assert.That(zone.IsOccupied, Is.False);
            Assert.That(zone.IsHoldingOverride, Is.False);
            Assert.That(player.IsOverridden, Is.False);

            // External context switch clears the override stack, and IsHoldingOverride reflects the player's live state immediately.
            hero.SetActive(true);
            zone.HandleTriggerEnter(hero, hero);
            Assert.That(zone.IsHoldingOverride, Is.True);
            player.PlayContext("town");
            Assert.That(player.IsOverridden, Is.False);
            Assert.That(zone.IsHoldingOverride, Is.False);
            zone.HandleTriggerExit(hero);
        }

        [Test]
        public void BuildPlayOptionsMapsOverridesAndSwappingOrDestroyingPlayerReleasesSafely()
        {
            using MadeObjects made = new();
            MusicTrack town = CreateTrack(made, "town");
            MusicTrack boss = CreateTrack(made, "boss");
            MusicPlayer playerA = CreatePlayer(made, town, boss);
            MusicPlayer playerB = CreatePlayer(made, town, boss);
            playerA.PlayContext("town");

            MusicTriggerZone zone = CreateZone(made, playerA, MusicTriggerZoneMode.HoldOverride);
            zone.OverrideTrack = boss;

            Assert.That(zone.BuildPlayOptions().Equals(MusicPlayOptions.Default), Is.True);

            zone.FadeInSeconds = 0.4f;
            zone.FadeInEase = MusicEase.OutSine;
            zone.FadeOutSeconds = 0.6f;
            zone.FadeOutEase = MusicEase.InQuad;
            zone.StartTimeSeconds = 1.5f;

            MusicPlayOptions built = zone.BuildPlayOptions();
            Assert.That(built.FadeInSeconds, Is.EqualTo(0.4f));
            Assert.That(built.FadeInEase, Is.EqualTo(MusicEase.OutSine));
            Assert.That(built.FadeOutSeconds, Is.EqualTo(0.6f));
            Assert.That(built.FadeOutEase, Is.EqualTo(MusicEase.InQuad));
            Assert.That(built.StartTimeSeconds, Is.EqualTo(1.5f));

            zone.FadeInSeconds = null;
            zone.FadeInEase = null;
            zone.FadeOutSeconds = null;
            zone.FadeOutEase = null;
            zone.StartTimeSeconds = null;
            Assert.That(zone.BuildPlayOptions().Equals(MusicPlayOptions.Default), Is.True);

            GameObject hero = made.Track(new GameObject("hero"));
            zone.HandleTriggerEnter(hero, hero);
            Assert.That(playerA.IsOverridden, Is.True);

            // Reassigning Player still releases the original lease on playerA.
            zone.Player = playerB;
            zone.HandleTriggerExit(hero);
            Assert.That(playerA.IsOverridden, Is.False);
            Assert.That(playerB.IsOverridden, Is.False);

            // Destroying the player before the zone does not throw on teardown.
            zone.HandleTriggerEnter(hero, hero);
            Assert.That(playerB.IsOverridden, Is.True);
            made.DestroyNow(playerB.gameObject);
            Assert.DoesNotThrow(() =>
            {
                zone.HandleDisable();
                zone.HandleDestroy();
            });
        }

        [Test]
        public void UndefinedRequiredTagAndReentrantCallbacksDuringOverrideStaySafe()
        {
            using MadeObjects made = new();
            MusicTrack town = CreateTrack(made, "town");
            MusicTrack boss = CreateTrack(made, "boss");
            MusicPlayer playerA = CreatePlayer(made, town, boss);
            MusicPlayer playerB = CreatePlayer(made, town, boss);
            playerA.PlayContext("town");

            MusicTriggerZone zone = CreateZone(made, playerA, MusicTriggerZoneMode.HoldOverride);
            zone.OverrideTrack = boss;
            zone.RequiredTag = "DxAudioUndefinedTag";
            GameObject hero = made.Track(new GameObject("hero"));
            Assert.DoesNotThrow(() =>
            {
                zone.HandleTriggerEnter(hero, hero);
                zone.HandleTriggerEnter(hero, hero);
            });
            Assert.That(zone.IsHoldingOverride, Is.False);

            // Re-entrant disable + re-enable inside TrackChanged must immediately release the newly returned override lease.
            zone.RequiredTag = string.Empty;
            bool disableOnTrackChanged = true;
            playerA.TrackChanged += _ =>
            {
                if (disableOnTrackChanged)
                {
                    disableOnTrackChanged = false;
                    zone.HandleDisable();
                }
            };
            zone.HandleTriggerEnter(hero, hero);
            Assert.That(zone.IsHoldingOverride, Is.False);
            Assert.That(playerA.IsOverridden, Is.False);

            // Re-entrant Player reassignment inside TrackChanged must still release the lease on playerA.
            bool swapPlayerOnTrackChanged = true;
            playerA.TrackChanged += _ =>
            {
                if (swapPlayerOnTrackChanged)
                {
                    swapPlayerOnTrackChanged = false;
                    zone.Player = playerB;
                }
            };
            zone.HandleTriggerEnter(hero, hero);
            Assert.That(playerA.IsOverridden, Is.True);
            Assert.That(zone.IsHoldingOverride, Is.True);
            zone.HandleTriggerExit(hero);
            Assert.That(playerA.IsOverridden, Is.False);
            Assert.That(zone.IsHoldingOverride, Is.False);

            // Re-entrant disable + re-enable inside TrackChanged during ReleaseOverride preserves the newly acquired lease.
            zone.Player = playerA;
            zone.HandleTriggerEnter(hero, hero);
            Assert.That(zone.IsHoldingOverride, Is.True);
            bool reenableOnRelease = true;
            playerA.TrackChanged += _ =>
            {
                if (reenableOnRelease)
                {
                    reenableOnRelease = false;
                    zone.enabled = false;
                    zone.HandleDisable();
                    zone.enabled = true;
                    zone.HandleEnable();
                }
            };
            zone.ReleaseOverride();
            Assert.That(zone.IsHoldingOverride, Is.True);
            Assert.That(playerA.IsOverridden, Is.True);
            zone.HandleTriggerExit(hero);
            Assert.That(zone.IsHoldingOverride, Is.False);
            Assert.That(playerA.IsOverridden, Is.False);
        }

#if DXAUDIO_PHYSICS_3D
        [Test]
        public void Physics3DColliderDisabledWhileInsideIsPrunedOnTick()
        {
            using MadeObjects made = new();
            MusicTrack town = CreateTrack(made, "town");
            MusicTrack cave = CreateTrack(made, "cave");
            MusicPlayer player = CreatePlayer(made, town, cave);
            player.PlayContext("town");

            MusicTriggerZone zone = CreateZone(made, player, MusicTriggerZoneMode.HoldOverride);
            zone.OverrideTrack = cave;
            BoxCollider zoneTrigger = zone.gameObject.AddComponent<BoxCollider>();
            zoneTrigger.isTrigger = true;

            GameObject actor = made.Track(new GameObject("actor-3d"));
            BoxCollider collider = actor.AddComponent<BoxCollider>();

            zone.HandleTriggerEnter(collider, actor);
            Assert.That(player.IsOverridden, Is.True);

            collider.enabled = false;
            zone.Tick();
            Assert.That(zone.IsOccupied, Is.False);
            Assert.That(player.IsOverridden, Is.False);

            // Disabling the zone's own trigger collider clears occupancy and releases the override on Tick.
            collider.enabled = true;
            zone.HandleTriggerEnter(collider, actor);
            Assert.That(player.IsOverridden, Is.True);
            zoneTrigger.enabled = false;
            zone.Tick();
            Assert.That(zone.IsOccupied, Is.False);
            Assert.That(player.IsOverridden, Is.False);

            // Destroying the zone's own trigger collider also releases on Tick.
            zoneTrigger.enabled = true;
            zone.HandleTriggerEnter(collider, actor);
            Assert.That(player.IsOverridden, Is.True);
            made.Track(zoneTrigger);
            made.DestroyNow(zoneTrigger);
            zone.Tick();
            Assert.That(zone.IsOccupied, Is.False);
            Assert.That(player.IsOverridden, Is.False);

            // Three triggers (A, B overlapping actor; C far away): disabling A caps actor to 1 overlap (B only) so exiting B releases.
            BoxCollider triggerA = zone.gameObject.AddComponent<BoxCollider>();
            triggerA.isTrigger = true;
            BoxCollider triggerB = zone.gameObject.AddComponent<BoxCollider>();
            triggerB.isTrigger = true;
            BoxCollider triggerC = zone.gameObject.AddComponent<BoxCollider>();
            triggerC.isTrigger = true;
            triggerC.center = new Vector3(100f, 0f, 0f);

            zone.HandleTriggerEnter(collider, actor);
            zone.HandleTriggerEnter(collider, actor);
            Assert.That(player.IsOverridden, Is.True);
            triggerA.enabled = false;
            zone.Tick();
            Assert.That(player.IsOverridden, Is.True);
            zone.HandleTriggerExit(collider);
            Assert.That(zone.IsOccupied, Is.False);
            Assert.That(player.IsOverridden, Is.False);

            // Replacing the only overlapping trigger with a distant enabled trigger (count stays 1) still reconciles and releases on Tick.
            triggerB.enabled = true;
            triggerC.enabled = false;
            zone.HandleTriggerEnter(collider, actor);
            Assert.That(player.IsOverridden, Is.True);
            triggerB.enabled = false;
            triggerC.enabled = true;
            zone.Tick();
            Assert.That(zone.IsOccupied, Is.False);
            Assert.That(player.IsOverridden, Is.False);
        }
#endif

#if DXAUDIO_PHYSICS_2D
        [Test]
        public void Physics2DColliderDisabledWhileInsideIsPrunedOnTick()
        {
            using MadeObjects made = new();
            MusicTrack town = CreateTrack(made, "town");
            MusicTrack cave = CreateTrack(made, "cave");
            MusicPlayer player = CreatePlayer(made, town, cave);
            player.PlayContext("town");

            MusicTriggerZone zone = CreateZone(made, player, MusicTriggerZoneMode.HoldOverride);
            zone.OverrideTrack = cave;
            BoxCollider2D zoneTrigger = zone.gameObject.AddComponent<BoxCollider2D>();
            zoneTrigger.isTrigger = true;

            GameObject actor = made.Track(new GameObject("actor-2d"));
            actor.transform.position = new Vector3(0f, 0f, 5f);
            BoxCollider2D collider = actor.AddComponent<BoxCollider2D>();

            zone.HandleTriggerEnter(collider, actor);
            Assert.That(player.IsOverridden, Is.True);

            // 2D actor overlapping in XY at a different Z keeps its lease across component disable and re-enable.
            zone.enabled = false;
            zone.HandleDisable();
            Assert.That(player.IsOverridden, Is.False);
            zone.enabled = true;
            zone.HandleEnable();
            Assert.That(zone.IsOccupied, Is.True);
            Assert.That(player.IsOverridden, Is.True);

            collider.enabled = false;
            zone.Tick();
            Assert.That(zone.IsOccupied, Is.False);
            Assert.That(player.IsOverridden, Is.False);

            collider.enabled = true;
            zone.HandleTriggerEnter(collider, actor);
            Assert.That(player.IsOverridden, Is.True);
            zoneTrigger.enabled = false;
            zone.Tick();
            Assert.That(zone.IsOccupied, Is.False);
            Assert.That(player.IsOverridden, Is.False);
        }
#endif
    }
}
