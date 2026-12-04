namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System;

    /// <summary>Counts what an action allocates on the calling thread, with a counter that each runtime keeps exact.</summary>
    /// <remarks>
    /// <c>GC.GetAllocatedBytesForCurrentThread</c> reports 0 under Unity's Mono, and IL2CPP has no such count. So in Unity
    /// this counts samples of the <c>GC.Alloc</c> profiler marker through <c>AllocationTests.AllocationEvents</c>, which
    /// owns that recorder. On .NET it counts allocated bytes, which CoreCLR keeps exactly. The units differ, but zero
    /// means no allocation on both. Warm the action first, so that first-call work is not counted.
    /// </remarks>
    internal static class AllocationCounter
    {
        /// <returns>The <c>GC.Alloc</c> samples in Unity, or the allocated bytes on .NET, over <paramref name="calls"/> calls.</returns>
        internal static long Count(Action run, int calls)
        {
#if UNITY_5_3_OR_NEWER
            return AllocationTests.AllocationEvents(run, calls);
#else
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int call = 0; call < calls; ++call)
            {
                run();
            }

            return GC.GetAllocatedBytesForCurrentThread() - before;
#endif
        }
    }
}
