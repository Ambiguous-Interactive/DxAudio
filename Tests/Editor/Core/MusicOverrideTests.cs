namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System;
    using System.Collections.Generic;
    using NUnit.Framework;

    public sealed class MusicOverrideTests
    {
        [TestCase(false)]
        [TestCase(true)]
        public void ANewerOverrideKeepsItsOwnLeaseWhenTheFirstAnnouncementReturns(bool fail)
        {
            MusicOverrideLease winner = new();
            MusicOverride<string> music = null;
            music = new MusicOverride<string>(selected =>
            {
                if (string.Equals(selected, "bridge", StringComparison.Ordinal))
                {
                    winner = music.Take("chorus");
                    if (fail)
                    {
                        throw new InvalidOperationException();
                    }
                }
            });
            _ = music.SetContextTrack("intro");
            if (fail)
            {
                Assert.Throws<InvalidOperationException>(() => music.Take("bridge"));
            }
            else
            {
                MusicOverrideLease previous = music.Take("bridge");
                Assert.That(previous.IsValid, Is.True);
                Assert.That(previous.Equals(winner), Is.False);
                Assert.That(music.Release(previous), Is.False);
                previous.Dispose();
            }

            Assert.That(music.Current, Is.EqualTo("chorus"));
            Assert.That(music.Release(winner), Is.True);
            Assert.That(music.Current, Is.EqualTo("intro"));
        }

        [Test]
        public void AFailedAnnouncementCannotStrandAnOverrideOrReviveAnOlderLease()
        {
            MusicOverrideLease previous = new();
            MusicOverride<string> music = new(selected =>
            {
                if (string.Equals(selected, "chorus", StringComparison.Ordinal))
                {
                    previous.Dispose();
                    throw new InvalidOperationException();
                }
            });
            _ = music.SetContextTrack("intro");
            previous = music.Take("bridge");
            Assert.Throws<InvalidOperationException>(() => music.Take("chorus"));
            Assert.That(music.IsOverridden, Is.False);
            Assert.That(music.Current, Is.EqualTo("intro"));
            Assert.That(music.Release(previous), Is.False);
        }

        [Test]
        public void AnOverridePlaysOverTheContextAndHandsBack()
        {
            List<string> heard = new();
            MusicOverride<string> selection = new(heard.Add);

            Assert.That(selection.SetContextTrack("town"), Is.True);
            MusicOverrideLease boss = selection.Take("boss");
            Assert.That(selection.Current, Is.EqualTo("boss"));
            Assert.That(selection.IsOverridden, Is.True);
            Assert.That(selection.Release(boss), Is.True);

            Assert.That(selection.Current, Is.EqualTo("town"));
            Assert.That(heard, Is.EqualTo(new[] { "town", "boss", "town" }));
        }

        [Test]
        public void OnlyTheNewestOverridesLeaseReleasesIt()
        {
            MusicOverride<string> selection = new();
            _ = selection.SetContextTrack("town");
            MusicOverrideLease older = selection.Take("elevator");
            MusicOverrideLease newer = selection.Take("boss");

            Assert.That(selection.Release(older), Is.False, "an older holder releasing late keeps the newer music");
            Assert.That(selection.Current, Is.EqualTo("boss"));
            newer.Dispose();
            Assert.That(selection.Current, Is.EqualTo("town"), "disposing releases");
            Assert.That(selection.Release(newer), Is.False, "a lease releases once");
        }

        [Test]
        public void AContextChangeClearsTheOverride()
        {
            MusicOverride<string> selection = new();
            _ = selection.SetContextTrack("town");
            MusicOverrideLease boss = selection.Take("boss");
            _ = selection.SetContextTrack("cave");

            Assert.That(selection.IsOverridden, Is.False);
            Assert.That(selection.Current, Is.EqualTo("cave"));
            Assert.That(selection.Release(boss), Is.False, "the override belonged to the old context");
        }

        [Test]
        public void ATrackThePlayableCheckRejectsIsNeverTaken()
        {
            List<string> heard = new();
            MusicOverride<string> selection = new(heard.Add, isPlayable: track => 0 < track.Length);
            _ = selection.SetContextTrack("town");

            Assert.That(selection.Take("").IsValid, Is.False, "a silent track is refused, not held");
            Assert.That(selection.IsOverridden, Is.False);
            Assert.That(selection.Current, Is.EqualTo("town"));
            Assert.That(selection.Take("boss").IsValid, Is.True);
            Assert.That(heard, Is.EqualTo(new[] { "town", "boss" }));
        }

        [Test]
        public void TheSameMusicIsNotAChange()
        {
            int changes = 0;
            MusicOverride<string> selection = new(_ => changes++, StringComparer.OrdinalIgnoreCase);
            _ = selection.SetContextTrack("Town");

            Assert.That(selection.SetContextTrack("TOWN"), Is.False);
            Assert.That(selection.Take(null).IsValid, Is.False);
            Assert.That(changes, Is.EqualTo(1));
            Assert.That(selection.SetContextTrack(null), Is.True, "silence is a change");
            Assert.That(selection.SetContextTrack(null), Is.False);
        }

        [Test]
        public void NestedOverridesRestorePreviousOverridesInLifoOrder()
        {
            List<string> heard = new();
            MusicOverride<string> selection = new(heard.Add);

            Assert.That(selection.SetContextTrack("town"), Is.True);
            MusicOverrideLease boss = selection.Take("boss");
            MusicOverrideLease victory = selection.Take("victory");
            MusicOverrideLease fanfare = selection.Take("fanfare");

            Assert.That(selection.IsOverridden, Is.True);
            Assert.That(selection.Depth, Is.EqualTo(3));
            Assert.That(selection.Current, Is.EqualTo("fanfare"));

            Assert.That(selection.Release(fanfare), Is.True);
            Assert.That(selection.IsOverridden, Is.True);
            Assert.That(selection.Depth, Is.EqualTo(2));
            Assert.That(selection.Current, Is.EqualTo("victory"));

            Assert.That(selection.Release(victory), Is.True);
            Assert.That(selection.IsOverridden, Is.True);
            Assert.That(selection.Depth, Is.EqualTo(1));
            Assert.That(selection.Current, Is.EqualTo("boss"));

            Assert.That(selection.Release(boss), Is.True);
            Assert.That(selection.IsOverridden, Is.False);
            Assert.That(selection.Depth, Is.Zero);
            Assert.That(selection.Current, Is.EqualTo("town"));
            Assert.That(heard, Is.EqualTo(new[] { "town", "boss", "victory", "fanfare", "victory", "boss", "town" }));
        }

        [Test]
        public void ReleasingABuriedOverrideLeavesTheTopPlayingAndSkipsItLater()
        {
            List<string> heard = new();
            MusicOverride<string> selection = new(heard.Add);

            _ = selection.SetContextTrack("town");
            MusicOverrideLease boss = selection.Take("boss");
            MusicOverrideLease victory = selection.Take("victory");
            MusicOverrideLease fanfare = selection.Take("fanfare");

            Assert.That(selection.Release(victory), Is.False, "removing a buried entry does not change the top");
            Assert.That(selection.Depth, Is.EqualTo(2));
            Assert.That(selection.Current, Is.EqualTo("fanfare"));
            Assert.That(selection.Release(victory), Is.False, "a buried lease releases once");

            Assert.That(selection.Release(fanfare), Is.True, "releasing the top skips the removed entry");
            Assert.That(selection.Current, Is.EqualTo("boss"));
            Assert.That(selection.Depth, Is.EqualTo(1));

            Assert.That(selection.Release(boss), Is.True);
            Assert.That(selection.Current, Is.EqualTo("town"));
            Assert.That(selection.IsOverridden, Is.False);
            Assert.That(heard, Is.EqualTo(new[] { "town", "boss", "victory", "fanfare", "boss", "town" }));
        }

        [Test]
        public void ReleasingTheBottomOfAStackStillUnwindsTheRemainingOverrides()
        {
            List<string> heard = new();
            MusicOverride<string> selection = new(heard.Add);
            _ = selection.SetContextTrack("town");
            MusicOverrideLease first = selection.Take("boss");
            MusicOverrideLease second = selection.Take("cutscene");
            MusicOverrideLease third = selection.Take("victory");

            Assert.That(selection.Release(first), Is.False);
            Assert.That(selection.Current, Is.EqualTo("victory"));
            Assert.That(selection.Release(third), Is.True);
            Assert.That(selection.Current, Is.EqualTo("cutscene"));
            Assert.That(selection.Release(second), Is.True);
            Assert.That(selection.Current, Is.EqualTo("town"));
            Assert.That(selection.IsOverridden, Is.False);
            Assert.That(heard, Is.EqualTo(new[] { "town", "boss", "cutscene", "victory", "cutscene", "town" }));
        }

        [Test]
        public void AContextChangeClearsEveryStackedOverrideAndInvalidatesAllLeases()
        {
            MusicOverride<string> selection = new();
            _ = selection.SetContextTrack("town");
            MusicOverrideLease first = selection.Take("boss");
            MusicOverrideLease second = selection.Take("victory");
            MusicOverrideLease third = selection.Take("fanfare");

            Assert.That(selection.SetContextTrack("cave"), Is.True);
            Assert.That(selection.IsOverridden, Is.False);
            Assert.That(selection.Depth, Is.Zero);
            Assert.That(selection.Current, Is.EqualTo("cave"));
            Assert.That(selection.Release(third), Is.False);
            Assert.That(selection.Release(second), Is.False);
            Assert.That(selection.Release(first), Is.False);
        }

        [Test]
        public void StackGrowsBeyondInitialCapacityAndUnwindsCleanly()
        {
            MusicOverride<string> selection = new();
            _ = selection.SetContextTrack("context");
            const int Total = 12;
            MusicOverrideLease[] leases = new MusicOverrideLease[Total];
            for (int index = 0; index < Total; ++index)
            {
                leases[index] = selection.Take($"track-{index}");
                Assert.That(leases[index].IsValid, Is.True);
                Assert.That(selection.Current, Is.EqualTo($"track-{index}"));
            }

            Assert.That(selection.Depth, Is.EqualTo(Total));
            Assert.That(selection.Release(leases[5]), Is.False);
            Assert.That(selection.Depth, Is.EqualTo(Total - 1));

            for (int index = Total - 1; 0 <= index; --index)
            {
                if (index == 5)
                {
                    Assert.That(selection.Release(leases[index]), Is.False);
                    continue;
                }

                Assert.That(selection.Release(leases[index]), Is.True);
            }

            Assert.That(selection.IsOverridden, Is.False);
            Assert.That(selection.Current, Is.EqualTo("context"));
        }

        [Test]
        public void ReleasingAnEquivalentTopOverrideAdoptsThePreviousInstanceWithoutAnnouncing()
        {
            int changes = 0;
            string adoptedFrom = null;
            string adoptedTo = null;
            MusicOverride<string> selection = new(_ => ++changes, StringComparer.OrdinalIgnoreCase)
            {
                OnEquivalentTrack = (previous, current) =>
                {
                    adoptedFrom = previous;
                    adoptedTo = current;
                },
            };

            _ = selection.SetContextTrack("town");
            MusicOverrideLease lower = selection.Take("boss");
            MusicOverrideLease upper = selection.Take("BOSS");
            Assert.That(changes, Is.EqualTo(2));

            Assert.That(selection.Release(upper), Is.False);
            Assert.That(adoptedFrom, Is.EqualTo("BOSS"));
            Assert.That(adoptedTo, Is.EqualTo("boss"));
            Assert.That(selection.Current, Is.EqualTo("boss"));
            Assert.That(selection.Release(lower), Is.True);
            Assert.That(selection.Current, Is.EqualTo("town"));
        }

        [Test]
        public void SteadyStateNestedOverridesAllocateNothing()
        {
            MusicOverride<string> selection = new();
            _ = selection.SetContextTrack("town");
            int completed = 0;
            Action cycle = () =>
            {
                MusicOverrideLease first = selection.Take("boss");
                MusicOverrideLease second = selection.Take("victory");
                MusicOverrideLease third = selection.Take("fanfare");
                bool buried = !selection.Release(second);
                bool poppedTop = selection.Release(third);
                bool poppedFirst = selection.Release(first);
                if (buried && poppedTop && poppedFirst && !selection.IsOverridden)
                {
                    ++completed;
                }
            };

            for (int index = 0; index < 32; ++index)
            {
                cycle();
            }

            AllocationCounter.AssertNoAllocations(cycle, 1_000, "Nested MusicOverride push, buried release, and unwind");
            Assert.That(completed, Is.EqualTo(1_032));
        }

        [Test]
        public void OnSelectionReleasedFiresOnlyWhenAReleaseChangesTheWantedTrack()
        {
            int releasedSelections = 0;
            MusicOverride<string> selection = new() { OnSelectionReleased = () => ++releasedSelections };
            _ = selection.SetContextTrack("town");
            MusicOverrideLease boss = selection.Take("boss");
            MusicOverrideLease victory = selection.Take("victory");

            Assert.That(selection.Release(boss), Is.False);
            Assert.That(releasedSelections, Is.Zero, "releasing a buried lease does not change selection");

            Assert.That(selection.Release(victory), Is.True);
            Assert.That(releasedSelections, Is.EqualTo(1), "releasing the top lease invokes OnSelectionReleased");

            Assert.That(selection.Release(victory), Is.False);
            Assert.That(releasedSelections, Is.EqualTo(1));
        }

        [Test]
        public void IsHeldReportsLiveOverrideLeasesAndRejectsReleasedForeignAndClearedLeases()
        {
            MusicOverride<string> selection = new();
            MusicOverride<string> other = new();
            _ = selection.SetContextTrack("town");
            _ = other.SetContextTrack("town");

            Assert.That(selection.IsHeld(MusicOverrideLease.None), Is.False);

            MusicOverrideLease first = selection.Take("boss");
            MusicOverrideLease second = selection.Take("victory");
            MusicOverrideLease foreign = other.Take("boss");

            Assert.That(selection.IsHeld(first), Is.True);
            Assert.That(selection.IsHeld(second), Is.True);
            Assert.That(selection.IsHeld(foreign), Is.False);

            Assert.That(selection.Release(first), Is.False);
            Assert.That(selection.IsHeld(first), Is.False);
            Assert.That(selection.IsHeld(second), Is.True);

            _ = selection.SetContextTrack("cave");
            Assert.That(selection.IsHeld(second), Is.False);
        }
    }
}
