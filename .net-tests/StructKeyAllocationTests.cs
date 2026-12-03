namespace WallstopStudios.DxAudio.Tests
{
    using System;
    using NUnit.Framework;

    /// <summary>
    /// A game that keys cues or duck reasons by a struct must not allocate per call (DxAudio#5, #207). Runs on .NET
    /// only: <c>GC.GetAllocatedBytesForCurrentThread</c> is not something every Unity runtime offers.
    /// </summary>
    /// <remarks>
    /// A null test on a type parameter compiles to a box. The JIT skips it in Release IL and runs it in Debug IL,
    /// which the Unity editor can compile. <c>run_checks.py</c> runs this in both.
    /// </remarks>
    public sealed class StructKeyAllocationTests
    {
        private const int Calls = 1000;

#if DEBUG
        private static bool IsNullWithoutTheFix<T>(T value)
        {
            if (value == null)
            {
                return true;
            }

            return false;
        }

        [Test]
        public void ADebugBuildStillRunsTheBoxThatTheseTestsGuardAgainst()
        {
            CueKey key = new(1);
            Assert.That(IsNullWithoutTheFix(key), Is.False);

            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int index = 0; index < Calls; ++index)
            {
                _ = IsNullWithoutTheFix(key);
            }

            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.That(allocated, Is.Positive, "a JIT that skips this box makes the Debug pass blind to #207; plant another control");
        }
#endif

        [TestCase("SfxThrottle.IsReady, double clock", TestName = "A struct key does not allocate in SfxThrottle.IsReady on a double clock")]
        [TestCase("SfxThrottle.IsReady, float clock", TestName = "A struct key does not allocate in SfxThrottle.IsReady on a float clock")]
        [TestCase("SfxThrottle.TryBegin, double clock", TestName = "A struct key does not allocate in SfxThrottle.TryBegin on a double clock")]
        [TestCase("SfxThrottle.TryBegin, float clock", TestName = "A struct key does not allocate in SfxThrottle.TryBegin on a float clock")]
        [TestCase("SfxThrottle.Forget", TestName = "A struct key does not allocate in SfxThrottle.Forget")]
        [TestCase("SfxSelection.TryNext", TestName = "A struct key does not allocate in SfxSelection.TryNext")]
        [TestCase("SfxSelection.TryFollow", TestName = "A struct key does not allocate in SfxSelection.TryFollow")]
        [TestCase("SfxSelection.Forget", TestName = "A struct key does not allocate in SfxSelection.Forget")]
        [TestCase("MusicDuckReasonTable.Of", TestName = "An enum key does not allocate in MusicDuckReasonTable.Of")]
        public void AStructKeyDoesNotAllocate(string call)
        {
            SfxThrottle<CueKey> throttle = new();
            SfxSelection<CueKey> selection = new();
            MusicDuckReasonTable<DuckReason> reasons = new(static _ => MusicDuckHolders.Many);
            CueKey footstep = new(1);
            CueKey pickup = new(2);
            double doubleClock = 1d;
            float floatClock = 1f;
            Assert.That(throttle.TryBegin(footstep, 0d, 0.05d), Is.True, "the key has a window to look up");
            Assert.That(selection.TryNext(pickup, 4, 0.5f, out _), Is.True, "the leader has a take to follow");

            // Each call returns whether it took its working path; a TryBegin moves its clock a second, past the window.
            Func<bool> run = call switch
            {
                "SfxThrottle.IsReady, double clock" => () => throttle.IsReady(footstep, doubleClock, 0.05d),
                "SfxThrottle.IsReady, float clock" => () => throttle.IsReady(footstep, floatClock, 0.05f),
                "SfxThrottle.TryBegin, double clock" => () => throttle.TryBegin(footstep, ++doubleClock, 0.05d),
                "SfxThrottle.TryBegin, float clock" => () => throttle.TryBegin(footstep, ++floatClock, 0.05f),
                // Forget returns nothing, and after the warm-up it finds no key; the null test runs first either way.
                "SfxThrottle.Forget" => () =>
                {
                    throttle.Forget(footstep);
                    return true;
                },
                "SfxSelection.TryNext" => () => selection.TryNext(footstep, 4, 0.5f, out _),
                "SfxSelection.TryFollow" => () => selection.TryFollow(footstep, pickup, 4, out _),
                "SfxSelection.Forget" => () =>
                {
                    selection.Forget(footstep);
                    return true;
                },
                "MusicDuckReasonTable.Of" => () => reasons.Of(DuckReason.Dialogue) != null,
                _ => throw new ArgumentOutOfRangeException(nameof(call), call, "No such call."),
            };
            Assert.That(run(), Is.True, "the warm-up call takes its working path");

            int worked = 0;
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int index = 0; index < Calls; ++index)
            {
                if (run())
                {
                    ++worked;
                }
            }

            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.That(worked, Is.EqualTo(Calls), "every measured call takes its working path");
            Assert.That(allocated, Is.Zero, $"{Calls} warmed calls allocated {allocated} bytes");
        }

        private enum DuckReason
        {
            [Obsolete("Declare a reason; Unknown is what an unset value holds.", true)]
            Unknown = 0,

            Dialogue = 1,
        }

        private readonly struct CueKey : IEquatable<CueKey>
        {
            private readonly int _id;

            public CueKey(int id)
            {
                _id = id;
            }

            public bool Equals(CueKey other)
            {
                return _id == other._id;
            }

            public override bool Equals(object obj)
            {
                return obj is CueKey other && Equals(other);
            }

            public override int GetHashCode()
            {
                return _id;
            }
        }
    }
}
