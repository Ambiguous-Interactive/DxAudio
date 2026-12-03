namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System;
    using NUnit.Framework;
    using UnityEditor.Compilation;

    /// <summary>A game that keys cues or duck reasons by a struct must not allocate per call on Unity's Mono (#207).</summary>
    /// <remarks>
    /// A null test on a type parameter compiles to a box. CoreCLR's JIT drops it for a struct, so the .NET run of
    /// <c>StructKeyAllocationTests</c> cannot see it; Mono's keeps it for Debug-compiled scripts.
    /// </remarks>
    public sealed class StructKeyAllocationTests
    {
        private const int MeasuredCalls = 10_000;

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
            SfxThrottle<CueId> throttle = new();
            SfxSelection<CueId> selection = new();
            MusicDuckReasonTable<DuckReason> reasons = new(static _ => MusicDuckHolders.Many);
            CueId footstep = new(1);
            CueId pickup = new(2);
            double doubleClock = 0d;
            float floatClock = 0f;
            Assert.That(selection.TryNext(pickup, 4, 0.5f, out _), Is.True, "the leader has a take to follow");

            // Each TryBegin moves its clock a second, past the window, so every measured call also writes its key.
            Action run = call switch
            {
                "SfxThrottle.IsReady, double clock" => () => _ = throttle.IsReady(footstep, doubleClock, 0.05d),
                "SfxThrottle.IsReady, float clock" => () => _ = throttle.IsReady(footstep, floatClock, 0.05f),
                "SfxThrottle.TryBegin, double clock" => () => _ = throttle.TryBegin(footstep, ++doubleClock, 0.05d),
                "SfxThrottle.TryBegin, float clock" => () => _ = throttle.TryBegin(footstep, ++floatClock, 0.05f),
                "SfxThrottle.Forget" => () => throttle.Forget(footstep),
                "SfxSelection.TryNext" => () => _ = selection.TryNext(footstep, 4, 0.5f, out _),
                "SfxSelection.TryFollow" => () => _ = selection.TryFollow(footstep, pickup, 4, out _),
                "SfxSelection.Forget" => () => selection.Forget(footstep),
                "MusicDuckReasonTable.Of" => () => _ = reasons.Of(DuckReason.Dialogue),
                _ => throw new ArgumentOutOfRangeException(nameof(call), call, "No such call."),
            };
            run();

            long events = AllocationTests.AllocationEvents(run, MeasuredCalls);

            Assert.That(events, Is.Zero, $"{MeasuredCalls} warmed calls allocated {events} times; scripts compile in {CompilationPipeline.codeOptimization} mode.");
        }

        private enum DuckReason
        {
            [Obsolete("Declare a reason; Unknown is what an unset value holds.", true)]
            Unknown = 0,

            Dialogue = 1,
        }

        private readonly struct CueId : IEquatable<CueId>
        {
            private readonly int _id;

            public CueId(int id)
            {
                _id = id;
            }

            public bool Equals(CueId other)
            {
                return _id == other._id;
            }

            public override bool Equals(object obj)
            {
                return obj is CueId other && Equals(other);
            }

            public override int GetHashCode()
            {
                return _id;
            }
        }
    }
}
