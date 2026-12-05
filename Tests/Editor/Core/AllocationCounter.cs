namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System;
    using NUnit.Framework;

    /// <summary>The one owner of allocation checks in tests: counts what an action allocates on the calling thread, with a counter that each runtime keeps exact.</summary>
    /// <remarks>
    /// <c>GC.GetAllocatedBytesForCurrentThread</c> reports 0 under Unity's Mono, and IL2CPP has no such count. So in Unity
    /// this counts samples of the <c>GC.Alloc</c> profiler marker on the calling thread only, because the process heap also
    /// holds other editor threads' allocations. On .NET it counts allocated bytes, which CoreCLR keeps exactly. The units
    /// differ, but zero means no allocation on both. Warm the action first, so that first-call work is not counted.
    /// </remarks>
    public static class AllocationCounter
    {
        /// <summary>What <see cref="Count"/> counts on this runtime, for failure messages.</summary>
#if UNITY_5_3_OR_NEWER
        public const string Unit = "GC.Alloc samples";
#else
        public const string Unit = "bytes";
#endif

        /// <param name="run">The warmed action to count.</param>
        /// <param name="calls">How many times to run it inside the window.</param>
        /// <returns>The <see cref="Unit"/> that <paramref name="calls"/> calls of <paramref name="run"/> allocate.</returns>
        public static long Count(Action run, int calls)
        {
#if UNITY_5_3_OR_NEWER
            using Unity.Profiling.ProfilerRecorder recorder = new(
                Unity.Profiling.ProfilerCategory.Internal,
                "GC.Alloc",
                1,
                Unity.Profiling.ProfilerRecorderOptions.SumAllSamplesInFrame | Unity.Profiling.ProfilerRecorderOptions.CollectOnlyOnCurrentThread
            );
            Assert.That(recorder.Valid, Is.True, "Unity must expose the GC.Alloc marker.");
            recorder.Start();
            for (int call = 0; call < calls; ++call)
            {
                run();
            }

            recorder.Stop();
            return recorder.Count == 0 ? 0 : recorder.GetSample(0).Count;
#else
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int call = 0; call < calls; ++call)
            {
                run();
            }

            return GC.GetAllocatedBytesForCurrentThread() - before;
#endif
        }

        /// <summary>Fails unless <paramref name="calls"/> calls of a warmed <paramref name="run"/> allocate nothing.</summary>
        /// <param name="run">The warmed action to count.</param>
        /// <param name="calls">How many times to run it inside the window.</param>
        /// <param name="what">What one call does, for the failure message, such as "Keyed Play".</param>
        public static void AssertNoAllocations(Action run, int calls, string what)
        {
            long counted = Count(run, calls);
            Assert.That(counted, Is.Zero, $"{what} allocated {counted} {Unit} over {calls:N0} calls.");
        }
    }
}
