namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System;
    using System.Collections.Generic;
    using NUnit.Framework;

    /// <summary>The one owner of allocation checks in tests: counts what an action allocates on the calling thread, with a counter that each runtime keeps exact.</summary>
    /// <remarks>
    /// <c>GC.GetAllocatedBytesForCurrentThread</c> reports 0 under Unity's Mono, and IL2CPP has no such count. So in Unity
    /// this counts samples of the <c>GC.Alloc</c> profiler marker on the calling thread only, because the process heap also
    /// holds other editor threads' allocations. On .NET it counts allocated bytes, which CoreCLR keeps exactly unless a
    /// background GC voids the thread's allocation context, so the .NET test project turns those off (#277). The units
    /// differ, but zero means no allocation on both. Warm the action first, so that first-call work is not counted.
    /// On .NET, <see cref="AssertNoAllocations"/> also fails a window in which the JIT compiled code on the calling thread,
    /// because compiling can make that thread grow a shared runtime table, such as the cast cache. The failure names the
    /// methods, and the .NET test project turns tiered compilation off, so that no warmed method compiles again (#477).
    /// </remarks>
    public static class AllocationCounter
    {
        /// <summary>What <see cref="Count(Action, int)"/> counts on this runtime, for failure messages.</summary>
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
            return Count(run, calls, out _);
        }

        /// <summary>Checks that the default comparer matches a copied key and returns the expected hash without allocating after warmup.</summary>
        public static void AssertNoKeyAllocations<T>(T key, int expectedHash)
            where T : struct
        {
            EqualityComparer<T> comparer = EqualityComparer<T>.Default;
            T copy = key;
            int matches = 0;
            Action compare = () =>
            {
                if (comparer.Equals(key, copy) && comparer.GetHashCode(key) == expectedHash)
                {
                    ++matches;
                }
            };
            for (int warmup = 0; warmup < 8; ++warmup)
            {
                compare();
            }

            matches = 0;
            AssertNoAllocations(compare, 10_000, typeof(T).Name);
            Assert.That(matches, Is.EqualTo(10_000), "each lookup compares equal and hashes all fields in declaration order");
        }

        /// <summary>Fails unless <paramref name="calls"/> calls of a warmed <paramref name="run"/> allocate nothing and compile nothing.</summary>
        /// <param name="run">The warmed action to count.</param>
        /// <param name="calls">How many times to run it inside the window.</param>
        /// <param name="what">What one call does, for the failure message, such as "Keyed Play".</param>
        public static void AssertNoAllocations(Action run, int calls, string what)
        {
            long counted = Count(run, calls, out long compiled);
            AssertNoAllocations(counted, compiled, $"{what} ({calls:N0} calls)");
        }

        /// <summary>Fails unless the windows that <see cref="Count(Action, int, out long)"/> measured, summed, allocated nothing and compiled nothing.</summary>
        /// <param name="counted">The summed <see cref="Unit"/> of the windows.</param>
        /// <param name="compiled">The summed methods that the JIT compiled on the calling thread inside the windows.</param>
        /// <param name="what">What the windows ran, for the failure message, such as "Keyed Play (1,000 calls)".</param>
        internal static void AssertNoAllocations(long counted, long compiled, string what)
        {
#if !UNITY_5_3_OR_NEWER
            if (compiled != 0L)
            {
                Assert.Fail(
                    $"{what}: the JIT compiled code on this thread inside the measured calls (methods: {compiled}: {JitMethodLog.Describe(compiled)}; counted: {counted} {Unit}). "
                        + "Compiling can grow a runtime table on this thread (#277). Warm the path that the measured calls take."
                );
            }
#endif
            Assert.That(counted, Is.Zero, $"{what} allocated {counted} {Unit}.");
        }

        /// <param name="run">The warmed action to count.</param>
        /// <param name="calls">How many times to run it inside the window.</param>
        /// <param name="compiled">How many methods the JIT compiled on the calling thread inside the window. Always 0 in Unity, whose Mono has no such count.</param>
        /// <returns>The <see cref="Unit"/> that <paramref name="calls"/> calls of <paramref name="run"/> allocate.</returns>
        internal static long Count(Action run, int calls, out long compiled)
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
            compiled = 0L;
            return recorder.Count == 0 ? 0 : recorder.GetSample(0).Count;
#else
            DateTime start = JitMethodLog.StartWindow();
            long compiledBefore = System.Runtime.JitInfo.GetCompiledMethodCount(currentThread: true);
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int call = 0; call < calls; ++call)
            {
                run();
            }

            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            compiled = System.Runtime.JitInfo.GetCompiledMethodCount(currentThread: true) - compiledBefore;
            DateTime end = DateTime.UtcNow;
            if (compiled != 0L)
            {
                JitMethodLog.AddWindow(start, end, compiled);
            }

            return allocated;
#endif
        }
    }
}
