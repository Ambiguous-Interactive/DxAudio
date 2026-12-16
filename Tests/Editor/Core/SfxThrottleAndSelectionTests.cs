namespace WallstopStudios.DxAudio.Tests.Editor
{
    using NUnit.Framework;

    public sealed class SfxThrottleAndSelectionTests
    {
        private static void AssertEveryCallRefusesANullKey<TKey>(TKey key)
        {
            TKey none = default;
            string type = typeof(TKey).Name;
            SfxThrottle<TKey> throttle = new();
            Assert.That(throttle.IsReady(none, 0d, 0d), Is.False, $"{type}: IsReady on a double clock");
            Assert.That(throttle.IsReady(none, 0f, 0f), Is.False, $"{type}: IsReady on a float clock");
            Assert.That(throttle.TryBegin(none, 0d, 0d), Is.False, $"{type}: TryBegin on a double clock");
            Assert.That(throttle.TryBegin(none, 0f, 0f), Is.False, $"{type}: TryBegin on a float clock");
            Assert.DoesNotThrow(() => throttle.Forget(none), $"{type}: Forget");

            SfxSelection<TKey> selection = new();
            Assert.That(selection.TryNext(key, 3, 0.5f, out _), Is.True, $"{type}: a real key still plays");
            Assert.That(selection.TryNext(none, 3, 0.5f, out _), Is.False, $"{type}: TryNext");
            Assert.That(selection.TryFollow(none, key, 3, out _), Is.False, $"{type}: TryFollow with a null key");
            Assert.That(selection.TryFollow(key, none, 3, out _), Is.False, $"{type}: TryFollow with a null leader");
            Assert.DoesNotThrow(() => selection.Forget(none), $"{type}: Forget");
        }

        [TestCase(0f, 0.04f, false, TestName = "Inside the window is refused")]
        [TestCase(0f, 0.05f, true, TestName = "The window's end is allowed")]
        [TestCase(0f, 1f, true, TestName = "Past the window is allowed")]
        public void ThrottleRefusesOnlyInsideTheWindow(float first, float second, bool expected)
        {
            SfxThrottle<string> throttle = new();
            Assert.That(throttle.TryBegin("step", first, 0.05f), Is.True);

            Assert.That(throttle.TryBegin("step", second, 0.05f), Is.EqualTo(expected));
        }

        [TestCase(float.NaN, false, TestName = "A float clock refuses NaN without changing the window")]
        [TestCase(float.PositiveInfinity, false, TestName = "A float clock refuses positive infinity without changing the window")]
        [TestCase(float.NegativeInfinity, false, TestName = "A float clock refuses negative infinity without changing the window")]
        [TestCase(float.NaN, true, TestName = "A double clock refuses NaN without changing the window")]
        [TestCase(float.PositiveInfinity, true, TestName = "A double clock refuses positive infinity without changing the window")]
        [TestCase(float.NegativeInfinity, true, TestName = "A double clock refuses negative infinity without changing the window")]
        public void AThrottleRefusesNonFiniteTimesAndIntervals(float invalid, bool useDouble)
        {
            SfxThrottle<string> throttle = new();
            AssertRefused(invalid, 1f);
            AssertRefused(2f, invalid);
            Assert.That(throttle.TryBegin("step", 1d, 1d), Is.True, "a fresh key still starts");
            AssertRefused(invalid, 0f);
            AssertRefused(1.5f, invalid);
            Assert.That(throttle.IsReady("step", 1.5d, 1d), Is.False, "the original window still applies");
            Assert.That(throttle.TryBegin("step", 2d, 1d), Is.True, "the original deadline still works");

            void AssertRefused(float now, float interval)
            {
                bool ready = useDouble ? throttle.IsReady("step", (double)now, interval) : throttle.IsReady("step", now, interval);
                bool started = useDouble ? throttle.TryBegin("step", (double)now, interval) : throttle.TryBegin("step", now, interval);
                Assert.That(ready, Is.False, $"IsReady at {now} with interval {interval}");
                Assert.That(started, Is.False, $"TryBegin at {now} with interval {interval}");
            }
        }

        [Test]
        public void AThrottleAcceptsBothEndsOfEachFiniteClock()
        {
            SfxThrottle<int> throttle = new();
            Assert.That(throttle.TryBegin(0, float.MinValue, float.MaxValue), Is.True);
            Assert.That(throttle.TryBegin(0, float.MaxValue, float.MinValue), Is.True);
            Assert.That(throttle.TryBegin(1, double.MinValue, double.MaxValue), Is.True);
            Assert.That(throttle.TryBegin(1, double.MaxValue, double.MinValue), Is.True);
        }

        [Test]
        public void ThrottleKeepsKeysApartAndZeroIntervalsOpen()
        {
            SfxThrottle<string> throttle = new();
            Assert.That(throttle.TryBegin("step", 0f, 1f), Is.True);
            Assert.That(throttle.TryBegin("pickup", 0f, 1f), Is.True, "another key has its own window");
            Assert.That(throttle.TryBegin("tick", 0f, 0f), Is.True);
            Assert.That(throttle.TryBegin("tick", 0f, 0f), Is.True, "a zero interval lets every request through");
            Assert.That(throttle.TryBegin(null, 0f, 0f), Is.False, "a null key names nothing");
        }

        [Test]
        public void IsReadyDoesNotSpendTheWindow()
        {
            SfxThrottle<string> throttle = new();
            Assert.That(throttle.IsReady("step", 0f, 1f), Is.True);
            Assert.That(throttle.IsReady("step", 0f, 1f), Is.True);
            Assert.That(throttle.TryBegin("step", 0f, 1f), Is.True);
            Assert.That(throttle.IsReady("step", 0.5f, 1f), Is.False);
            throttle.Forget("step");
            Assert.That(throttle.IsReady("step", 0.5f, 1f), Is.True, "a forgotten key starts over");
        }

        [Test]
        public void ARefusedAttemptDoesNotPushTheWindowOut()
        {
            SfxThrottle<string> throttle = new();
            Assert.That(throttle.TryBegin("drop", 0f, 0.1f), Is.True);
            Assert.That(throttle.TryBegin("drop", 0.05f, 0.1f), Is.False);

            Assert.That(throttle.TryBegin("drop", 0.11f, 0.1f), Is.True, "the window runs from the last play");
        }

        [Test]
        public void ADoubleClockKeepsAShortWindowAtALargeUptime()
        {
            SfxThrottle<string> throttle = new();
            const double Start = 1_000_000d;
            Assert.That(throttle.TryBegin("step", Start, 0.01d), Is.True);
            Assert.That(throttle.IsReady("step", Start + 0.009d, 0.01d), Is.False);
            Assert.That(throttle.TryBegin("step", Start + 0.01d, 0.01d), Is.True, "the clock kept the 10 ms window");
        }

        [Test]
        public void FloatAndDoubleClocksShareOneWindow()
        {
            SfxThrottle<string> throttle = new();
            Assert.That(throttle.TryBegin("step", 2f, 1f), Is.True);
            Assert.That(throttle.IsReady("step", 2.5d, 1d), Is.False, "the float window applies to a double read");
            Assert.That(throttle.IsReady("step", 3d, 1d), Is.True);
        }

        [TestCase(0.003f, 0.015f, 0.012f)]
        public void TheFloatOverloadKeepsTheLegacyComparison(float last, float now, float interval)
        {
            SfxThrottle<string> throttle = new();
            Assert.That(throttle.TryBegin("step", last, interval), Is.True);

            Assert.That(throttle.IsReady("step", now, interval), Is.EqualTo(interval <= now - last), "the float overload must use the legacy float comparison");
        }

        [Test]
        public void ClearingForgetsEveryKey()
        {
            SfxThrottle<string> throttle = new();
            SfxSelection<string> selection = new();
            Assert.That(throttle.TryBegin("drop", 0f, 10f), Is.True);
            Assert.That(selection.TryNext("step", 3, 0f, out int first), Is.True);

            throttle.Clear();
            selection.Clear();

            Assert.That(throttle.TryBegin("drop", 0f, 10f), Is.True, "the throttle forgot the last play");
            Assert.That(selection.TryNext("step", 3, 0f, out int again), Is.True);
            Assert.That(again, Is.EqualTo(first), "the selection forgot the last take, so it may repeat");
        }

        [TestCase(2)]
        [TestCase(3)]
        [TestCase(5)]
        public void SelectionNeverRepeatsAndReachesEveryVariant(int variantCount)
        {
            SfxSelection<string> selection = new();
            bool[] seen = new bool[variantCount];
            int previous = -1;
            const int Draws = 200;
            for (int draw = 0; draw < Draws; ++draw)
            {
                float unitRandom = (draw * 0.37f) % 1f;
                Assert.That(selection.TryNext("cue", variantCount, unitRandom, out int index), Is.True);
                Assert.That(index, Is.InRange(0, variantCount - 1));
                Assert.That(index, Is.Not.EqualTo(previous), $"draw {draw} repeated variant {index}");
                seen[index] = true;
                previous = index;
            }

            Assert.That(seen, Is.All.True, "every variant is reachable");
        }

        [TestCase(-5f)]
        [TestCase(0f)]
        [TestCase(0.99999f)]
        [TestCase(7f)]
        public void SelectionClampsOutOfRangeDraws(float unitRandom)
        {
            SfxSelection<string> selection = new();
            Assert.That(selection.TryNext("cue", 4, unitRandom, out int first), Is.True);
            Assert.That(selection.TryNext("cue", 4, unitRandom, out int second), Is.True);

            Assert.That(first, Is.InRange(0, 3));
            Assert.That(second, Is.InRange(0, 3).And.Not.EqualTo(first));
        }

        [Test]
        public void EveryCallRefusesANullKey()
        {
            AssertEveryCallRefusesANullKey("step");
            AssertEveryCallRefusesANullKey<int?>(7);
        }

        [Test]
        public void AStructKeyWithItsDefaultValueIsAKey()
        {
            SfxThrottle<int> throttle = new();
            Assert.That(throttle.TryBegin(0, 0d, 1d), Is.True);
            Assert.That(throttle.IsReady(0, 0.5d, 1d), Is.False, "the zero key keeps its own window");
            throttle.Forget(0);
            Assert.That(throttle.IsReady(0, 0.5d, 1d), Is.True, "the zero key can be forgotten");

            SfxSelection<int> selection = new();
            Assert.That(selection.TryNext(0, 3, 0.5f, out int led), Is.True);
            Assert.That(selection.TryFollow(1, 0, 3, out int followed), Is.True, "the zero key can lead");
            Assert.That(followed, Is.EqualTo(led));
        }

        [Test]
        public void SelectionHandlesDegenerateCounts()
        {
            SfxSelection<string> selection = new();
            Assert.That(selection.TryNext("cue", 0, 0.5f, out _), Is.False, "nothing to choose");
            Assert.That(selection.TryNext(null, 3, 0.5f, out _), Is.False, "a null key names nothing");
            Assert.That(selection.TryNext("one", 1, 0.9f, out int only), Is.True);
            Assert.That(only, Is.Zero);
            Assert.That(selection.TryNext("one", 1, 0.9f, out only), Is.True, "a lone variant may repeat");
            Assert.That(only, Is.Zero);
        }

        [Test]
        public void SelectionMemoryIsPerKeyAndSurvivesAShrink()
        {
            SfxSelection<string> selection = new();
            Assert.That(selection.TryNext("step", 4, 0.99f, out int step), Is.True);
            Assert.That(step, Is.EqualTo(3));
            Assert.That(selection.TryNext("pickup", 4, 0.99f, out int pickup), Is.True);
            Assert.That(pickup, Is.EqualTo(3), "another key does not inherit the step's history");
            Assert.That(selection.TryNext("step", 2, 0.99f, out int shrunk), Is.True, "a last pick past the new count is ignored");
            Assert.That(shrunk, Is.InRange(0, 1));
        }

        [Test]
        public void FollowingPlaysTheLeadersTake()
        {
            SfxSelection<string> selection = new();
            Assert.That(selection.TryFollow("answer", "question", 3, out _), Is.False, "the leader has played nothing");
            Assert.That(selection.TryNext("question", 3, 0.99f, out int asked), Is.True);

            Assert.That(selection.TryFollow("answer", "question", 3, out int answered), Is.True);
            Assert.That(answered, Is.EqualTo(asked));
            Assert.That(selection.TryFollow("answer", "question", asked, out _), Is.False, "the follower lacks that take");
            Assert.That(selection.TryFollow("question", "question", 3, out _), Is.False, "a cue cannot follow itself");
        }

        [TestCase(1)]
        [TestCase(2)]
        [TestCase(3)]
        [TestCase(65)]
        public void EveryShuffleCycleCoversAllTakesAndAvoidsRepeatsAtTheBoundary(int count)
        {
            SfxShuffleBag bag = new();
            bag.Reserve(count);
            int previous = -1;
            for (int cycle = 0; cycle < 4; ++cycle)
            {
                bool[] seen = new bool[count];
                for (int draw = 0; draw < count; ++draw)
                {
                    int index = bag.Next(count, 0, previous, 0f);
                    Assert.That(seen[index], Is.False);
                    if (1 < count)
                    {
                        Assert.That(index, Is.Not.EqualTo(previous));
                    }
                    seen[index] = true;
                    previous = index;
                }
                Assert.That(seen, Is.All.True);
            }
        }

        [Test]
        public void AChangedTakeListStartsANewCycle()
        {
            SfxShuffleBag bag = new();
            int first = bag.Next(4, 1, -1, 0f);
            int second = bag.Next(4, 1, first, 0f);
            int afterEdit = bag.Next(4, 2, second, 0f);
            Assert.That(afterEdit, Is.EqualTo(first));
            Assert.That(bag.Next(1, 2, afterEdit, 1f), Is.Zero);
        }

        [Test]
        public void ARefilledBagKeepsThePreviousTakeForLaterDraws()
        {
            SfxShuffleBag bag = new();
            Assert.That(bag.Next(3, 0, -1, 0f), Is.EqualTo(0));
            Assert.That(bag.Next(3, 0, 0, 1f), Is.EqualTo(1));
            Assert.That(bag.Next(3, 0, 1, 1f), Is.EqualTo(2));
            Assert.That(bag.Next(3, 0, 2, 1f), Is.EqualTo(1));
            Assert.That(bag.Next(3, 0, 1, 1f), Is.EqualTo(2));
        }

        [TestCase(float.NaN, 0, 1, TestName = "NaN draw picks take 0 then advances to take 1")]
        [TestCase(float.NegativeInfinity, 0, 1, TestName = "Negative infinity draw clamps to take 0 then 1")]
        [TestCase(float.PositiveInfinity, 3, 2, TestName = "Positive infinity draw clamps to last take then second to last")]
        public void SelectionHandlesNonFiniteDrawsDeterministically(float unitRandom, int expectedFirst, int expectedSecond)
        {
            SfxSelection<string> selection = new();
            Assert.That(selection.TryNext("cue", 4, unitRandom, out int first), Is.True);
            Assert.That(selection.TryNext("cue", 4, unitRandom, out int second), Is.True);

            Assert.That(first, Is.EqualTo(expectedFirst));
            Assert.That(second, Is.EqualTo(expectedSecond));
        }

        [TestCase(float.NaN, 0, 3, TestName = "Shuffle bag maps NaN draw to index 0 and avoids previous on refill")]
        [TestCase(float.NegativeInfinity, 0, 3, TestName = "Shuffle bag clamps negative infinity draw to index 0 and avoids previous on refill")]
        [TestCase(float.PositiveInfinity, 3, 2, TestName = "Shuffle bag clamps positive infinity draw to last index and avoids previous on refill")]
        public void ShuffleBagHandlesNonFiniteDrawsDeterministically(float unitRandom, int expectedFirst, int expectedAfterPreviousZero)
        {
            SfxShuffleBag firstBag = new();
            Assert.That(firstBag.Next(4, 0, -1, unitRandom), Is.EqualTo(expectedFirst));

            SfxShuffleBag refillBag = new();
            Assert.That(refillBag.Next(4, 0, 0, unitRandom), Is.EqualTo(expectedAfterPreviousZero));
        }
    }
}
