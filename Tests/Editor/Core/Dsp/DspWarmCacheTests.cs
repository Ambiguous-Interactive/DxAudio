namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System;
    using System.Collections.Generic;
    using NUnit.Framework;

    /// <summary>Verifies LRU budget eviction, key semantics, and platform capability reporting in Core.</summary>
    public sealed class DspWarmCacheTests
    {
        [Test]
        public void EvictsLeastRecentlyUsedEntriesToStayWithinByteBudget()
        {
            DspWarmCache<int, string> cache = new(budgetBytes: 256L);
            List<string> evicted = new();

            Assert.That(cache.TryPut(1, "one", 100L, evicted.Add), Is.True);
            Assert.That(cache.TryPut(2, "two", 100L, evicted.Add), Is.True);
            Assert.That(cache.Count, Is.EqualTo(2));
            Assert.That(cache.UsedBytes, Is.EqualTo(200L));

            // Touch key 1 so key 2 becomes the least recently used entry.
            Assert.That(cache.TryGet(1, out string hit), Is.True);
            Assert.That(hit, Is.EqualTo("one"));

            Assert.That(cache.TryPut(3, "three", 100L, evicted.Add), Is.True);
            Assert.That(evicted, Is.EqualTo(new[] { "two" }));
            Assert.That(cache.EvictionCount, Is.EqualTo(1));
            Assert.That(cache.Count, Is.EqualTo(2));
            Assert.That(cache.UsedBytes, Is.EqualTo(200L));
            Assert.That(cache.TryGet(2, out string missing), Is.False);
            Assert.That(missing == null, Is.True);
            Assert.That(cache.TryGet(1, out string keptOne), Is.True);
            Assert.That(keptOne, Is.EqualTo("one"));
            Assert.That(cache.TryGet(3, out string keptThree), Is.True);
            Assert.That(keptThree, Is.EqualTo("three"));
        }

        [Test]
        public void RejectsEntriesLargerThanBudgetWithoutEvictingExistingItems()
        {
            DspWarmCache<int, string> cache = new(budgetBytes: 200L);
            List<string> evicted = new();

            Assert.That(cache.TryPut(1, "small", 120L, evicted.Add), Is.True);
            Assert.That(cache.TryPut(2, "oversized", 201L, evicted.Add), Is.False);
            Assert.That(cache.TryPut(3, "negative", -1L, evicted.Add), Is.False);
            Assert.That(cache.TryPut(4, null, 16L, evicted.Add), Is.False);

            Assert.That(evicted, Is.Empty);
            Assert.That(cache.Count, Is.EqualTo(1));
            Assert.That(cache.UsedBytes, Is.EqualTo(120L));
            Assert.That(cache.TryGet(1, out string kept), Is.True);
            Assert.That(kept, Is.EqualTo("small"));
        }

        [Test]
        public void ReplacingAnExistingKeyUpdatesByteAccountingAndDisposesPreviousValue()
        {
            DspWarmCache<int, string> cache = new(budgetBytes: 256L);
            List<string> disposed = new();

            Assert.That(cache.TryPut(1, "first", 100L, disposed.Add), Is.True);
            Assert.That(cache.TryPut(2, "second", 100L, disposed.Add), Is.True);
            Assert.That(cache.TryPut(1, "replacement", 150L, disposed.Add), Is.True);

            Assert.That(disposed, Is.EqualTo(new[] { "first" }));
            Assert.That(cache.Count, Is.EqualTo(2));
            Assert.That(cache.UsedBytes, Is.EqualTo(250L));
            Assert.That(cache.TryGet(1, out string value), Is.True);
            Assert.That(value, Is.EqualTo("replacement"));
        }

        [Test]
        public void ShrinkingBudgetEvictsOldestEntriesAndClearReleasesEverything()
        {
            DspWarmCache<int, string> cache = new(budgetBytes: 300L);
            List<string> released = new();

            Assert.That(cache.TryPut(1, "a", 100L), Is.True);
            Assert.That(cache.TryPut(2, "b", 100L), Is.True);
            Assert.That(cache.TryPut(3, "c", 100L), Is.True);

            cache.SetBudgetBytes(150L, released.Add);
            Assert.That(released, Is.EqualTo(new[] { "a", "b" }));
            Assert.That(cache.Count, Is.EqualTo(1));
            Assert.That(cache.UsedBytes, Is.EqualTo(100L));
            Assert.That(cache.EvictionCount, Is.EqualTo(2));

            released.Clear();
            cache.Clear(released.Add);
            Assert.That(released, Is.EqualTo(new[] { "c" }));
            Assert.That(cache.Count, Is.Zero);
            Assert.That(cache.UsedBytes, Is.Zero);
        }

        [Test]
        public void ReplacementCommitsBeforeCallbacksAndBudgetShrinkCompletesAcrossCallbackErrors()
        {
            DspWarmCache<int, string> cache = new(budgetBytes: 200L);
            Assert.That(cache.TryPut(1, "old-a", 100L), Is.True);
            Assert.That(cache.TryPut(2, "b", 100L), Is.True);

            string observedDuringCallback = null;
            List<string> notifications = new();
            Assert.That(
                cache.TryPut(
                    1,
                    "new-a",
                    150L,
                    evicted =>
                    {
                        notifications.Add(evicted);
                        if (cache.TryGet(1, out string current))
                        {
                            observedDuringCallback = current;
                        }
                    }
                ),
                Is.True
            );
            Assert.That(observedDuringCallback, Is.EqualTo("new-a"));
            Assert.That(notifications, Is.EqualTo(new[] { "b", "old-a" }));

            cache.Clear();
            Assert.That(cache.TryPut(1, "x", 1L), Is.True);
            Assert.That(cache.TryPut(2, "y", 1L), Is.True);
            Assert.That(cache.TryPut(3, "z", 1L), Is.True);

            List<string> shrinkNotifications = new();
            Assert.Throws<InvalidOperationException>(() =>
                cache.SetBudgetBytes(
                    0L,
                    evicted =>
                    {
                        shrinkNotifications.Add(evicted);
                        if (string.Equals(evicted, "x", StringComparison.Ordinal))
                        {
                            throw new InvalidOperationException("boom");
                        }
                    }
                )
            );

            Assert.That(cache.Count, Is.Zero);
            Assert.That(cache.UsedBytes, Is.Zero);
            Assert.That(shrinkNotifications, Is.EqualTo(new[] { "x", "y", "z" }));

            // Reentrant cache mutations inside an eviction callback must not corrupt the outer callback slice.
            cache.SetBudgetBytes(2L);
            Assert.That(cache.TryPut(1, "outer-a", 1L), Is.True);
            Assert.That(cache.TryPut(2, "outer-b", 1L), Is.True);
            List<string> reentrantNotifications = new();
            cache.SetBudgetBytes(
                0L,
                evicted =>
                {
                    reentrantNotifications.Add(evicted);
                    if (string.Equals(evicted, "outer-a", StringComparison.Ordinal))
                    {
                        cache.SetBudgetBytes(1L);
                        Assert.That(cache.TryPut(3, "inner", 1L), Is.True);
                        cache.Clear(innerEvicted => reentrantNotifications.Add(innerEvicted));
                    }
                }
            );
            Assert.That(reentrantNotifications, Is.EqualTo(new[] { "outer-a", "inner", "outer-b" }));
        }

        [Test]
        public void RemoveReleasesOnlyTheTargetEntry()
        {
            DspWarmCache<int, string> cache = new(budgetBytes: 256L);
            List<string> removed = new();

            Assert.That(cache.TryPut(1, "a", 64L), Is.True);
            Assert.That(cache.TryPut(2, "b", 64L), Is.True);
            Assert.That(cache.Remove(1, removed.Add), Is.True);
            Assert.That(cache.Remove(1, removed.Add), Is.False);

            Assert.That(removed, Is.EqualTo(new[] { "a" }));
            Assert.That(cache.Count, Is.EqualTo(1));
            Assert.That(cache.UsedBytes, Is.EqualTo(64L));
            Assert.That(cache.EvictionCount, Is.Zero);
            Assert.That(cache.TryGet(2, out string kept), Is.True);
            Assert.That(kept, Is.EqualTo("b"));
        }

        [Test]
        public void StructKeyCacheHitsStayAllocationFreeAndReuseFreedSlots()
        {
            DspWarmCache<CacheProbeKey, string> cache = new(budgetBytes: 256L);
            for (int cycle = 0; cycle < 64; ++cycle)
            {
                CacheProbeKey key = new(cycle, (ulong)(cycle + 1));
                Assert.That(cache.TryPut(key, "clip", 64L), Is.True);
            }

            Assert.That(cache.Count, Is.EqualTo(4));
            Assert.That(cache.UsedBytes, Is.EqualTo(256L));

            CacheProbeKey active = new(63, 64UL);
            for (int warmup = 0; warmup < 32; ++warmup)
            {
                Assert.That(cache.TryGet(in active, out _), Is.True);
            }

#if !UNITY_5_3_OR_NEWER
            long before = GC.GetAllocatedBytesForCurrentThread();
#endif
            int hits = 0;
            for (int lookup = 0; lookup < 1_000; ++lookup)
            {
                if (cache.TryGet(in active, out string value) && string.Equals(value, "clip", StringComparison.Ordinal))
                {
                    ++hits;
                }
            }
#if !UNITY_5_3_OR_NEWER
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.That(allocated, Is.Zero, $"1,000 cache hits allocated {allocated} bytes");
#endif
            Assert.That(hits, Is.EqualTo(1_000));
        }

        [TestCase(false, true, TestName = "Non-WebGL platforms support per-block managed DSP")]
        [TestCase(true, false, TestName = "WebGL players do not support per-block managed DSP")]
        public void CapabilitiesReportPerBlockDspHonestyByTargetPlatform(bool isWebGlPlayer, bool expectedSupport)
        {
            Assert.That(DxAudioAudioCapabilities.SupportsPerBlockDspForPlatform(isWebGlPlayer), Is.EqualTo(expectedSupport));
            Assert.That(DxAudioAudioCapabilities.SupportsPerBlockDsp, Is.True);
        }

        [Test]
        public void CapabilitiesFormatNamesTheAssetAndRecommendsBaking()
        {
            string named = DxAudioAudioCapabilities.FormatUnsupportedPerBlockDspMessage("Cue", "Explosion");
            string unnamed = DxAudioAudioCapabilities.FormatUnsupportedPerBlockDspMessage("Track", "  ");

            Assert.That(named, Does.Contain("Cue 'Explosion'"));
            Assert.That(named, Does.Contain("does not run on Web builds"));
            Assert.That(named, Does.Contain("Bake it"));
            Assert.That(unnamed, Does.StartWith("Track has a chain or graph"));
        }

        [Test]
        public void AsDxAudioEnumerableCoversListArrayFallbackAndNull()
        {
            IReadOnlyList<int> list = new List<int> { 1, 2, 3 };
            IReadOnlyList<int> array = new[] { 4, 5, 6 };
            IReadOnlyList<int> custom = new ReadOnlyRange(7, 3);
            IReadOnlyList<int> missing = null;

            int listSum = 0;
            foreach (int value in list.AsDxAudioEnumerable())
            {
                listSum += value;
            }

            int arraySum = 0;
            foreach (int value in array.AsDxAudioEnumerable())
            {
                arraySum += value;
            }

            int customSum = 0;
            foreach (int value in custom.AsDxAudioEnumerable())
            {
                customSum += value;
            }

            int nullCount = 0;
            foreach (int _ in missing.AsDxAudioEnumerable())
            {
                ++nullCount;
            }

            Assert.That(listSum, Is.EqualTo(6));
            Assert.That(arraySum, Is.EqualTo(15));
            Assert.That(customSum, Is.EqualTo(24));
            Assert.That(nullCount, Is.Zero);
        }

        private sealed class ReadOnlyRange : IReadOnlyList<int>
        {
            public int Count { get; }

            public int this[int index] => _start + index;

            private readonly int _start;

            public ReadOnlyRange(int start, int count)
            {
                _start = start;
                Count = count;
            }

            public IEnumerator<int> GetEnumerator()
            {
                for (int index = 0; index < Count; ++index)
                {
                    yield return _start + index;
                }
            }

            System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator()
            {
                return GetEnumerator();
            }
        }

        private readonly struct CacheProbeKey : IEquatable<CacheProbeKey>
        {
            public readonly int Id;
            public readonly ulong Seed;

            public CacheProbeKey(int id, ulong seed)
            {
                Id = id;
                Seed = seed;
            }

            public bool Equals(CacheProbeKey other)
            {
                return Id == other.Id && Seed == other.Seed;
            }

            public override bool Equals(object obj)
            {
                return obj is CacheProbeKey other && Equals(other);
            }

            public override int GetHashCode()
            {
                return HashCode.Combine(Id, Seed);
            }
        }
    }
}
