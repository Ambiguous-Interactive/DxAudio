namespace WallstopStudios.DxAudio.Tests.Components
{
    using System;
    using NUnit.Framework;
    using WallstopStudios.DxAudio.Components;
    using WallstopStudios.DxAudio.Tests.Editor;

    /// <summary>Verifies engine-free trigger zone occupancy, compound overlap counting, layer mask filtering, pruning, and zero-allocation transitions.</summary>
    [TestFixture]
    public sealed class TriggerZoneStateTests
    {
        private static readonly Func<FakeOccupant, bool> IsActive = occupant => occupant != null && occupant.active;

        [TestCase(0, ~0, true, TestName = "Layer 0 matches Everything mask")]
        [TestCase(31, ~0, true, TestName = "Layer 31 matches Everything mask")]
        [TestCase(31, 1 << 31, true, TestName = "Layer 31 matches sign-bit mask")]
        [TestCase(5, 1 << 5, true, TestName = "Exact layer bit matches")]
        [TestCase(5, 1 << 4, false, TestName = "Different layer bit does not match")]
        [TestCase(5, 0, false, TestName = "Empty mask rejects valid layer")]
        [TestCase(-1, ~0, false, TestName = "Negative layer is rejected")]
        [TestCase(32, ~0, false, TestName = "Layer 32 is out of Unity range and rejected")]
        public void MatchesLayerChecksBitRangeSafely(int layer, int layerMask, bool expected)
        {
            Assert.That(TriggerZoneState<FakeOccupant>.MatchesLayer(layer, layerMask), Is.EqualTo(expected));
        }

        [Test]
        public void FirstEnterBecomesOccupiedAndLastExitBecomesEmpty()
        {
            TriggerZoneState<FakeOccupant> state = new();
            FakeOccupant first = new();
            FakeOccupant second = new();

            Assert.That(state.TryEnter(first, out bool becameOccupied, out bool isNewOccupant), Is.True);
            Assert.That(becameOccupied, Is.True);
            Assert.That(isNewOccupant, Is.True);
            Assert.That(state.Count, Is.EqualTo(1));
            Assert.That(state.IsOccupied, Is.True);

            Assert.That(state.TryEnter(second, out becameOccupied, out isNewOccupant), Is.True);
            Assert.That(becameOccupied, Is.False);
            Assert.That(isNewOccupant, Is.True);
            Assert.That(state.Count, Is.EqualTo(2));

            Assert.That(state.TryExit(first, out bool becameEmpty), Is.True);
            Assert.That(becameEmpty, Is.False);
            Assert.That(state.Count, Is.EqualTo(1));
            Assert.That(state.IsOccupied, Is.True);

            Assert.That(state.TryExit(second, out becameEmpty), Is.True);
            Assert.That(becameEmpty, Is.True);
            Assert.That(state.Count, Is.Zero);
            Assert.That(state.IsOccupied, Is.False);
        }

        [Test]
        public void CompoundTriggerOverlapsRequireMatchingExitsAndNullOrUnknownCallsAreIgnored()
        {
            TriggerZoneState<FakeOccupant> state = new();
            FakeOccupant occupant = new();
            FakeOccupant stranger = new();

            Assert.That(state.TryEnter(null, out bool becameOccupied, out bool isNewOccupant), Is.False);
            Assert.That(becameOccupied, Is.False);
            Assert.That(isNewOccupant, Is.False);
            Assert.That(state.TryExit(null, out bool becameEmpty), Is.False);
            Assert.That(becameEmpty, Is.False);

            // Entering two compound trigger colliders on the same zone counts overlaps for one distinct occupant.
            Assert.That(state.TryEnter(occupant, out becameOccupied, out isNewOccupant), Is.True);
            Assert.That(becameOccupied, Is.True);
            Assert.That(isNewOccupant, Is.True);
            Assert.That(state.TryEnter(occupant, out becameOccupied, out isNewOccupant), Is.True);
            Assert.That(becameOccupied, Is.False);
            Assert.That(isNewOccupant, Is.False);
            Assert.That(state.Count, Is.EqualTo(1));

            Assert.That(state.TryExit(stranger, out becameEmpty), Is.False);
            Assert.That(becameEmpty, Is.False);
            Assert.That(state.Count, Is.EqualTo(1));

            // Leaving the first trigger keeps the occupant inside until the second trigger also exits.
            Assert.That(state.TryExit(occupant, out becameEmpty), Is.True);
            Assert.That(becameEmpty, Is.False);
            Assert.That(state.Count, Is.EqualTo(1));
            Assert.That(state.IsOccupied, Is.True);

            Assert.That(state.TryExit(occupant, out becameEmpty), Is.True);
            Assert.That(becameEmpty, Is.True);
            Assert.That(state.Count, Is.Zero);
            Assert.That(state.TryExit(occupant, out becameEmpty), Is.False);
            Assert.That(becameEmpty, Is.False);
        }

        [Test]
        public void EnteringMoreThanInitialCapacityGrowsAndRemovesCleanly()
        {
            TriggerZoneState<FakeOccupant> state = new();
            FakeOccupant[] occupants = new FakeOccupant[10];
            for (int index = 0; index < occupants.Length; ++index)
            {
                occupants[index] = new FakeOccupant();
                Assert.That(state.TryEnter(occupants[index], out bool becameOccupied, out bool isNewOccupant), Is.True);
                Assert.That(becameOccupied, Is.EqualTo(index == 0));
                Assert.That(isNewOccupant, Is.True);
            }

            Assert.That(state.Count, Is.EqualTo(10));

            for (int index = 0; index < occupants.Length; ++index)
            {
                Assert.That(state.TryExit(occupants[index], out bool becameEmpty), Is.True);
                Assert.That(becameEmpty, Is.EqualTo(index == occupants.Length - 1));
            }

            Assert.That(state.Count, Is.Zero);
        }

        [Test]
        public void PruneInactiveRemovesDeadOccupantsEvenWithMultipleOverlaps()
        {
            TriggerZoneState<FakeOccupant> state = new();
            FakeOccupant first = new();
            FakeOccupant second = new();
            FakeOccupant third = new();

            Assert.That(state.PruneInactive(IsActive, out bool becameEmpty), Is.False);
            Assert.That(becameEmpty, Is.False);

            state.TryEnter(first, out _, out _);
            state.TryEnter(second, out _, out _);
            state.TryEnter(second, out _, out _);
            state.TryEnter(third, out _, out _);

            Assert.That(state.PruneInactive(null, out becameEmpty), Is.False);
            Assert.That(becameEmpty, Is.False);
            Assert.That(state.Count, Is.EqualTo(3));

            second.active = false;
            Assert.That(state.PruneInactive(IsActive, out becameEmpty), Is.True);
            Assert.That(becameEmpty, Is.False);
            Assert.That(state.Count, Is.EqualTo(2));

            Assert.That(state.PruneInactive(IsActive, out becameEmpty), Is.False);
            Assert.That(becameEmpty, Is.False);

            first.active = false;
            third.active = false;
            Assert.That(state.PruneInactive(IsActive, out becameEmpty), Is.True);
            Assert.That(becameEmpty, Is.True);
            Assert.That(state.Count, Is.Zero);
            Assert.That(state.IsOccupied, Is.False);
        }

        [Test]
        public void ClearEmptiesTrackedOccupantsAndAllowsCleanReentry()
        {
            TriggerZoneState<FakeOccupant> state = new();
            FakeOccupant first = new();
            FakeOccupant second = new();

            Assert.That(state.Clear(), Is.False);
            state.TryEnter(first, out _, out _);
            state.TryEnter(second, out _, out _);

            Assert.That(state.Clear(), Is.True);
            Assert.That(state.Count, Is.Zero);
            Assert.That(state.IsOccupied, Is.False);
            Assert.That(state.Clear(), Is.False);

            Assert.That(state.TryEnter(first, out bool becameOccupied, out bool isNewOccupant), Is.True);
            Assert.That(becameOccupied, Is.True);
            Assert.That(isNewOccupant, Is.True);
        }

        [Test]
        public void ReconcileOverlapsCapsPerOccupantAndPrunesZero()
        {
            TriggerZoneState<FakeOccupant> state = new();
            FakeOccupant staying = new();
            FakeOccupant leaving = new();

            state.TryEnter(staying, out _, out _);
            state.TryEnter(staying, out _, out _);
            state.TryEnter(leaving, out _, out _);

            Assert.That(state.ReconcileOverlaps(occ => ReferenceEquals(occ, staying) ? 1 : 0, out bool becameEmpty), Is.True);
            Assert.That(becameEmpty, Is.False);
            Assert.That(state.Count, Is.EqualTo(1));

            // Staying occupant was capped from 2 overlaps to 1, so one exit empties the state.
            Assert.That(state.TryExit(staying, out becameEmpty), Is.True);
            Assert.That(becameEmpty, Is.True);
            Assert.That(state.Count, Is.Zero);

            state.TryEnter(staying, out _, out _);
            Assert.That(state.ReconcileOverlaps(_ => 0, out becameEmpty), Is.True);
            Assert.That(becameEmpty, Is.True);
            Assert.That(state.Count, Is.Zero);
        }

        [Test]
        public void WarmedEnterPruneAndExitCyclesAllocateNothing()
        {
            TriggerZoneState<FakeOccupant> state = new();
            FakeOccupant first = new();
            FakeOccupant second = new();

            void RunCycle()
            {
                state.TryEnter(first, out _, out _);
                state.TryEnter(first, out _, out _);
                state.TryEnter(second, out _, out _);
                state.PruneInactive(IsActive, out _);
                state.TryExit(first, out _);
                state.TryExit(first, out _);
                state.TryExit(second, out _);
            }

            for (int warmup = 0; warmup < 64; ++warmup)
            {
                RunCycle();
            }

            AllocationCounter.AssertNoAllocations(RunCycle, 50_000, "Warmed TriggerZoneState enter/prune/exit cycle");
        }

        private sealed class FakeOccupant
        {
            public bool active = true;
        }
    }
}
