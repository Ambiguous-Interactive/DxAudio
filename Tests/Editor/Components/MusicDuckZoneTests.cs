namespace WallstopStudios.DxAudio.Tests.Components
{
    using NUnit.Framework;
    using UnityEngine;
    using WallstopStudios.DxAudio.Components;
    using WallstopStudios.DxAudio.Tests.Editor;

    /// <summary>Verifies <see cref="MusicDuckZone"/> duck lease lifecycle, filtering, composition, and teardown release.</summary>
    [TestFixture]
    public sealed class MusicDuckZoneTests
    {
        private static MusicPlayer CreatePlayer(MadeObjects made)
        {
            AudioClip clip = made.Track(AudioClip.Create("music-clip", 8_000, 1, 8_000, stream: false));
            MusicTrack track = made.Track(MusicTrack.Create(new MusicTrackOptions(clip) { Context = "main" }));
            MusicLibrary library = made.Track(MusicLibrary.Create(new MusicLibraryOptions(track) { FadeInSeconds = 0f, FadeOutSeconds = 0f }));
            MusicPlayer player = made.Track(new GameObject("music-player")).AddComponent<MusicPlayer>();
            player.Library = library;
            player.PlayContext("main");
            return player;
        }

        private static MusicDuck CreateDuck(MadeObjects made, MusicDuckHolders holders = MusicDuckHolders.Many, float volumeScale = 0.4f)
        {
            return made.Track(
                MusicDuck.Create(
                    new MusicDuckOptions(holders)
                    {
                        VolumeScale = volumeScale,
                        ApplySeconds = 0f,
                        ReleaseSeconds = 0f,
                    }
                )
            );
        }

        private static MusicDuckZone CreateZone(MadeObjects made, MusicPlayer player, MusicDuck duck)
        {
            MusicDuckZone zone = made.Track(new GameObject("duck-zone")).AddComponent<MusicDuckZone>();
            zone.Player = player;
            zone.Duck = duck;
            return zone;
        }

        [Test]
        public void HoldsOneDuckLeaseAcrossMultipleOccupantsAndReleasesOnLastExit()
        {
            using MadeObjects made = new();
            MusicPlayer player = CreatePlayer(made);
            MusicDuck duck = CreateDuck(made, MusicDuckHolders.Many, 0.35f);
            MusicDuckZone zone = CreateZone(made, player, duck);
            zone.LayerMask = 1 << 5;
            zone.RequiredTag = "Player";

            GameObject wrongLayer = made.Track(new GameObject("wrong-layer"));
            wrongLayer.layer = 4;
            wrongLayer.tag = "Player";
            GameObject wrongTag = made.Track(new GameObject("wrong-tag"));
            wrongTag.layer = 5;
            wrongTag.tag = "MainCamera";

            GameObject first = made.Track(new GameObject("hero-a"));
            first.layer = 5;
            first.tag = "Player";
            GameObject second = made.Track(new GameObject("hero-b"));
            second.layer = 5;
            second.tag = "Player";

            zone.HandleTriggerEnter(wrongLayer, wrongLayer);
            zone.HandleTriggerEnter(wrongTag, wrongTag);
            Assert.That(zone.IsOccupied, Is.False);
            Assert.That(zone.IsHoldingDuck, Is.False);
            Assert.That(player.IsDucked(duck), Is.False);

            zone.enabled = false;
            zone.HandleTriggerEnter(first, first);
            Assert.That(zone.IsHoldingDuck, Is.False);
            Assert.That(zone.IsOccupied, Is.False);

            // Re-enabling the zone component while first stayed inside restores the duck lease automatically.
            zone.enabled = true;
            zone.HandleEnable();
            Assert.That(zone.IsOccupied, Is.True);
            Assert.That(zone.OccupantCount, Is.EqualTo(1));
            Assert.That(zone.IsHoldingDuck, Is.True);
            Assert.That(player.IsDucked(duck), Is.True);
            Assert.That(player.TargetAttenuation.volumeScale, Is.EqualTo(0.35f).Within(0.001f));

            // Disabling only the component releases the duck, and re-enabling restores it while occupied.
            zone.enabled = false;
            zone.HandleDisable();
            Assert.That(zone.IsHoldingDuck, Is.False);
            Assert.That(player.IsDucked(duck), Is.False);
            zone.enabled = true;
            zone.HandleEnable();
            Assert.That(zone.IsHoldingDuck, Is.True);
            Assert.That(player.IsDucked(duck), Is.True);

            MusicDuckLease lease = zone.ActiveLease;
            zone.HandleTriggerEnter(second, second);
            Assert.That(zone.OccupantCount, Is.EqualTo(2));
            Assert.That(zone.ActiveLease.Equals(lease), Is.True);

            zone.HandleTriggerExit(first);
            Assert.That(zone.OccupantCount, Is.EqualTo(1));
            Assert.That(zone.IsHoldingDuck, Is.True);
            Assert.That(player.IsDucked(duck), Is.True);

            zone.HandleTriggerExit(second);
            Assert.That(zone.OccupantCount, Is.Zero);
            Assert.That(zone.IsHoldingDuck, Is.False);
            Assert.That(player.IsDucked(duck), Is.False);
            Assert.That(player.TargetAttenuation.volumeScale, Is.EqualTo(1f).Within(0.001f));
        }

        [Test]
        public void ReleasesDuckLeaseOnDisableDestroyAndWhenOccupantDisappears()
        {
            using MadeObjects made = new();
            MusicPlayer player = CreatePlayer(made);
            MusicDuck duck = CreateDuck(made, MusicDuckHolders.Many, 0.25f);
            MusicDuckZone zone = CreateZone(made, player, duck);
            GameObject hero = made.Track(new GameObject("hero"));

            zone.HandleTriggerEnter(hero, hero);
            Assert.That(player.IsDucked(duck), Is.True);
            zone.HandleDisable();
            Assert.That(zone.IsOccupied, Is.False);
            Assert.That(zone.IsHoldingDuck, Is.False);
            Assert.That(player.IsDucked(duck), Is.False);

            zone.HandleTriggerEnter(hero, hero);
            Assert.That(player.IsDucked(duck), Is.True);
            zone.HandleDestroy();
            Assert.That(zone.IsOccupied, Is.False);
            Assert.That(player.IsDucked(duck), Is.False);

            zone.HandleTriggerEnter(hero, hero);
            Assert.That(player.IsDucked(duck), Is.True);
            hero.SetActive(false);
            zone.Tick();
            Assert.That(zone.IsOccupied, Is.False);
            Assert.That(player.IsDucked(duck), Is.False);

            GameObject transient = made.Track(new GameObject("transient"));
            zone.HandleTriggerEnter(transient, transient);
            Assert.That(player.IsDucked(duck), Is.True);
            made.DestroyNow(transient);
            zone.Tick();
            Assert.That(zone.IsOccupied, Is.False);
            Assert.That(player.IsDucked(duck), Is.False);

            // Destroyed occupant passed to HandleTriggerExit releases immediately without waiting for Tick.
            GameObject immediateGone = made.Track(new GameObject("immediate-gone"));
            zone.HandleTriggerEnter(immediateGone, immediateGone);
            Assert.That(zone.IsHoldingDuck, Is.True);
            made.DestroyNow(immediateGone);
            zone.HandleTriggerExit(immediateGone);
            Assert.That(zone.IsOccupied, Is.False);
            Assert.That(zone.IsHoldingDuck, Is.False);
            Assert.That(player.IsDucked(duck), Is.False);
        }

        [Test]
        public void TwoDuckZonesComposeAndReleaseIndependentlyAndSurviveSwappedOrGonePlayer()
        {
            using MadeObjects made = new();
            MusicPlayer playerA = CreatePlayer(made);
            MusicPlayer playerB = CreatePlayer(made);
            MusicDuck sharedDuck = CreateDuck(made, MusicDuckHolders.Many, 0.5f);
            MusicDuck deepDuck = CreateDuck(made, MusicDuckHolders.Many, 0.2f);

            MusicDuckZone zoneA = CreateZone(made, playerA, sharedDuck);
            MusicDuckZone zoneB = CreateZone(made, playerA, deepDuck);
            GameObject hero = made.Track(new GameObject("hero"));

            zoneA.HandleTriggerEnter(hero, hero);
            zoneB.HandleTriggerEnter(hero, hero);
            Assert.That(playerA.TargetAttenuation.volumeScale, Is.EqualTo(0.2f).Within(0.001f));

            zoneB.HandleTriggerExit(hero);
            Assert.That(playerA.IsDucked(sharedDuck), Is.True);
            Assert.That(playerA.IsDucked(deepDuck), Is.False);
            Assert.That(playerA.TargetAttenuation.volumeScale, Is.EqualTo(0.5f).Within(0.001f));

            // Two separate zones sharing the same MusicDuckHolders.Many asset keep independent leases.
            MusicDuckZone sharedZonePeer = CreateZone(made, playerA, sharedDuck);
            sharedZonePeer.HandleTriggerEnter(hero, hero);
            Assert.That(sharedZonePeer.IsHoldingDuck, Is.True);
            sharedZonePeer.HandleTriggerExit(hero);
            Assert.That(sharedZonePeer.IsHoldingDuck, Is.False);
            Assert.That(zoneA.IsHoldingDuck, Is.True);
            Assert.That(playerA.IsDucked(sharedDuck), Is.True);

            // Reassigning Player still releases the original duck on playerA.
            zoneA.Player = playerB;
            zoneA.HandleTriggerExit(hero);
            Assert.That(playerA.IsDucked(sharedDuck), Is.False);
            Assert.That(playerA.TargetAttenuation.volumeScale, Is.EqualTo(1f).Within(0.001f));

            // Destroying playerB before zoneA teardown must not throw.
            zoneA.HandleTriggerEnter(hero, hero);
            Assert.That(playerB.IsDucked(sharedDuck), Is.True);
            made.DestroyNow(playerB.gameObject);
            Assert.DoesNotThrow(() =>
            {
                zoneA.HandleDisable();
                zoneA.HandleDestroy();
            });
        }

        [Test]
        public void UndefinedRequiredTagFailsFilterWithoutThrowing()
        {
            using MadeObjects made = new();
            MusicPlayer player = CreatePlayer(made);
            MusicDuck duck = CreateDuck(made, MusicDuckHolders.Many, 0.3f);
            MusicDuckZone zone = CreateZone(made, player, duck);
            zone.RequiredTag = "DxAudioUndefinedTag";

            GameObject hero = made.Track(new GameObject("hero"));
            Assert.DoesNotThrow(() =>
            {
                zone.HandleTriggerEnter(hero, hero);
                zone.HandleTriggerEnter(hero, hero);
            });
            Assert.That(zone.IsHoldingDuck, Is.False);
            Assert.That(player.IsDucked(duck), Is.False);
        }

#if DXAUDIO_PHYSICS_3D
        [Test]
        public void DisablingOrDestroyingZoneTriggerColliderReleasesDuckOnTick()
        {
            using MadeObjects made = new();
            MusicPlayer player = CreatePlayer(made);
            MusicDuck duck = CreateDuck(made, MusicDuckHolders.Many, 0.3f);
            MusicDuckZone zone = CreateZone(made, player, duck);
            BoxCollider zoneTrigger = zone.gameObject.AddComponent<BoxCollider>();
            zoneTrigger.isTrigger = true;

            GameObject actor = made.Track(new GameObject("actor-3d"));
            BoxCollider actorCollider = actor.AddComponent<BoxCollider>();

            zone.HandleTriggerEnter(actorCollider, actor);
            Assert.That(player.IsDucked(duck), Is.True);
            zoneTrigger.enabled = false;
            zone.Tick();
            Assert.That(zone.IsOccupied, Is.False);
            Assert.That(zone.IsHoldingDuck, Is.False);
            Assert.That(player.IsDucked(duck), Is.False);

            zoneTrigger.enabled = true;
            zone.HandleTriggerEnter(actorCollider, actor);
            Assert.That(player.IsDucked(duck), Is.True);
            made.Track(zoneTrigger);
            made.DestroyNow(zoneTrigger);
            zone.Tick();
            Assert.That(zone.IsOccupied, Is.False);
            Assert.That(player.IsDucked(duck), Is.False);

            // Three triggers (A, B overlapping actor; C far away): disabling A caps actor to 1 overlap (B only) so exiting B releases.
            BoxCollider triggerA = zone.gameObject.AddComponent<BoxCollider>();
            triggerA.isTrigger = true;
            BoxCollider triggerB = zone.gameObject.AddComponent<BoxCollider>();
            triggerB.isTrigger = true;
            BoxCollider triggerC = zone.gameObject.AddComponent<BoxCollider>();
            triggerC.isTrigger = true;
            triggerC.center = new Vector3(100f, 0f, 0f);
            zone.HandleTriggerEnter(actorCollider, actor);
            zone.HandleTriggerEnter(actorCollider, actor);
            Assert.That(player.IsDucked(duck), Is.True);
            triggerA.enabled = false;
            zone.Tick();
            Assert.That(player.IsDucked(duck), Is.True);
            zone.HandleTriggerExit(actorCollider);
            Assert.That(zone.IsOccupied, Is.False);
            Assert.That(player.IsDucked(duck), Is.False);

            // Replacing the only overlapping trigger with a distant enabled trigger (count stays 1) still reconciles and releases on Tick.
            triggerB.enabled = true;
            triggerC.enabled = false;
            zone.HandleTriggerEnter(actorCollider, actor);
            Assert.That(player.IsDucked(duck), Is.True);
            triggerB.enabled = false;
            triggerC.enabled = true;
            zone.Tick();
            Assert.That(zone.IsOccupied, Is.False);
            Assert.That(player.IsDucked(duck), Is.False);

            // Bounds-only diagonal overlap with a SphereCollider must not retain an occupant after its real trigger is disabled.
            GameObject sphereZoneObj = made.Track(new GameObject("sphere-zone"));
            MusicDuckZone sphereZone = sphereZoneObj.AddComponent<MusicDuckZone>();
            sphereZone.Player = player;
            sphereZone.Duck = duck;
            BoxCollider realTrigger = sphereZoneObj.AddComponent<BoxCollider>();
            realTrigger.isTrigger = true;
            SphereCollider sphereTrigger = sphereZoneObj.AddComponent<SphereCollider>();
            sphereTrigger.isTrigger = true;
            sphereTrigger.radius = 1f;
            sphereTrigger.center = new Vector3(1.5f, 1.5f, 1.5f);

            GameObject cornerActor = made.Track(new GameObject("corner-actor"));
            cornerActor.transform.position = new Vector3(0.55f, 0.55f, 0.55f);
            SphereCollider cornerCollider = cornerActor.AddComponent<SphereCollider>();
            cornerCollider.radius = 0.25f;

            sphereZone.HandleTriggerEnter(cornerCollider, cornerActor);
            Assert.That(player.IsDucked(duck), Is.True);
            realTrigger.enabled = false;
            sphereZone.Tick();
            Assert.That(sphereZone.IsOccupied, Is.False);
            Assert.That(player.IsDucked(duck), Is.False);

            // Removing trigger A then receiving a new occupant on trigger B before Tick still reconciles stale occupant A.
            realTrigger.enabled = true;
            GameObject secondActor = made.Track(new GameObject("second-actor"));
            secondActor.transform.position = new Vector3(1.5f, 1.5f, 1.5f);
            SphereCollider secondCollider = secondActor.AddComponent<SphereCollider>();
            secondCollider.radius = 0.25f;

            sphereZone.HandleTriggerEnter(cornerCollider, cornerActor);
            realTrigger.enabled = false;
            sphereZone.HandleTriggerEnter(secondCollider, secondActor);
            sphereZone.HandleTriggerExit(secondCollider);
            Assert.That(sphereZone.IsOccupied, Is.False);
            Assert.That(player.IsDucked(duck), Is.False);

            // Changing tag while inside trigger A and overlapping trigger B keeps enter/exit counts balanced.
            realTrigger.enabled = true;
            BoxCollider overlapTriggerB = sphereZoneObj.AddComponent<BoxCollider>();
            overlapTriggerB.isTrigger = true;
            sphereZone.RequiredTag = "Player";
            cornerActor.tag = "Player";
            sphereZone.HandleTriggerEnter(cornerCollider, cornerActor);
            cornerActor.tag = "MainCamera";
            sphereZone.HandleTriggerEnter(cornerCollider, cornerActor);
            sphereZone.HandleTriggerExit(cornerCollider);
            Assert.That(sphereZone.IsHoldingDuck, Is.True);
            sphereZone.HandleTriggerExit(cornerCollider);
            Assert.That(sphereZone.IsHoldingDuck, Is.False);

            // Repeated enter on a 1-trigger zone (missed exit from collider toggle) caps overlap to 1 so a single exit releases.
            sphereZone.RequiredTag = string.Empty;
            sphereTrigger.enabled = false;
            overlapTriggerB.enabled = false;
            sphereZone.HandleTriggerEnter(cornerCollider, cornerActor);
            sphereZone.HandleTriggerEnter(cornerCollider, cornerActor);
            Assert.That(sphereZone.IsHoldingDuck, Is.True);
            sphereZone.HandleTriggerExit(cornerCollider);
            Assert.That(sphereZone.IsHoldingDuck, Is.False);
            Assert.That(player.IsDucked(duck), Is.False);

            // Physics.IgnoreCollision excludes trigger B during reconciliation so disabling trigger A releases the lease.
            overlapTriggerB.enabled = true;
            Physics.IgnoreCollision(overlapTriggerB, cornerCollider, ignore: true);
            sphereZone.HandleTriggerEnter(cornerCollider, cornerActor);
            Assert.That(sphereZone.IsHoldingDuck, Is.True);
            realTrigger.enabled = false;
            sphereZone.Tick();
            Assert.That(sphereZone.IsOccupied, Is.False);
            Assert.That(sphereZone.IsHoldingDuck, Is.False);
            Assert.That(player.IsDucked(duck), Is.False);
        }
#endif
    }
}
