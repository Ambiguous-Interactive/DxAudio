namespace WallstopStudios.DxAudio
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Engine-free pool of prepared <see cref="DspPoolSlot" /> instances keyed by asset reference.
    /// </summary>
    /// <remarks>
    /// <see cref="TryRent" /> and <see cref="Return" /> allocate nothing once warmed, and <see cref="TryRent" />
    /// skips any released slot whose 32-bit <see cref="DspPoolSlot.IsBusy" /> audio-thread fence is still non-zero.
    /// </remarks>
    internal sealed class DspSlotPool<TKey, TSlot>
        where TKey : class
        where TSlot : DspPoolSlot
    {
        /// <summary>Number of slots currently leased to voices.</summary>
        public int LentCount => _lentCount;

        /// <summary>Total slots retained across all keys in this pool.</summary>
        public int TotalSlotCount => _totalSlotCount;

        /// <summary>Number of distinct asset buckets tracked by this pool.</summary>
        public int BucketCount => _buckets.Count;

        private readonly Dictionary<TKey, Bucket> _byKey = new(ReferenceKeyComparer.Instance);
        private readonly List<Bucket> _buckets = new();
        private int _generation = 1;
        private int _lentCount;
        private int _totalSlotCount;

        /// <summary>Whether at least one prepared slot exists for <paramref name="key" />.</summary>
        public bool ContainsKey(TKey key)
        {
            return !ReferenceEquals(key, null) && _byKey.TryGetValue(key, out Bucket bucket) && 0 < bucket.Slots.Count;
        }

        /// <summary>Total slots prepared for <paramref name="key" /> (lent and available).</summary>
        public int GetSlotCount(TKey key)
        {
            if (ReferenceEquals(key, null) || !_byKey.TryGetValue(key, out Bucket bucket))
            {
                return 0;
            }

            return bucket.Slots.Count;
        }

        /// <summary>
        /// Rents an available, non-busy slot for <paramref name="key" /> without allocating. Skips any released slot
        /// whose audio-thread block counter is still non-zero.
        /// </summary>
        public bool TryRent(TKey key, out TSlot slot)
        {
            if (key == null || !_byKey.TryGetValue(key, out Bucket bucket))
            {
                slot = null;
                return false;
            }

            foreach (TSlot candidate in bucket.Slots)
            {
                if (!candidate.IsLent && !candidate.IsBusy)
                {
                    candidate.IsLent = true;
                    ++_lentCount;
                    slot = candidate;
                    return true;
                }
            }

            slot = null;
            return false;
        }

        /// <summary>Registers a freshly prepared slot as idle and available for future plays.</summary>
        public void AddWarmed(TKey key, TSlot slot)
        {
            if (key == null || slot == null)
            {
                return;
            }

            Bucket bucket = GetOrCreateBucket(key);
            slot.IsLent = false;
            slot.PoolGeneration = _generation;
            bucket.Slots.Add(slot);
            ++_totalSlotCount;
        }

        /// <summary>Registers a freshly prepared slot as already leased to a voice.</summary>
        public void AddLent(TKey key, TSlot slot)
        {
            if (key == null || slot == null)
            {
                return;
            }

            Bucket bucket = GetOrCreateBucket(key);
            slot.IsLent = true;
            slot.PoolGeneration = _generation;
            bucket.Slots.Add(slot);
            ++_totalSlotCount;
            ++_lentCount;
        }

        /// <summary>Returns a leased slot to the pool in O(1) without allocating. Ignores null, idle, or stale slots.</summary>
        public void Return(TSlot slot)
        {
            if (slot != null && slot.IsLent && slot.PoolGeneration == _generation)
            {
                slot.IsLent = false;
                --_lentCount;
            }
        }

        /// <summary>Removes every slot retained for <paramref name="key" />, used when an asset is destroyed mid-setup.</summary>
        public void RemoveBucket(TKey key)
        {
            if (ReferenceEquals(key, null) || !_byKey.TryGetValue(key, out Bucket bucket))
            {
                return;
            }

            foreach (TSlot slot in bucket.Slots)
            {
                if (slot.IsLent && slot.PoolGeneration == _generation)
                {
                    --_lentCount;
                }

                slot.IsLent = false;
                slot.PoolGeneration = 0;
            }

            _totalSlotCount -= bucket.Slots.Count;
            _ = _byKey.Remove(key);
            _ = _buckets.Remove(bucket);
        }

        /// <summary>Drops every bucket and invalidates outstanding slot generations so stale returns are ignored.</summary>
        public void Clear()
        {
            foreach (Bucket bucket in _buckets)
            {
                foreach (TSlot slot in bucket.Slots)
                {
                    slot.IsLent = false;
                    slot.PoolGeneration = 0;
                }
            }

            _byKey.Clear();
            _buckets.Clear();
            _lentCount = 0;
            _totalSlotCount = 0;
            int nextGeneration = unchecked(_generation + 1);
            _generation = nextGeneration == 0 ? 1 : nextGeneration;
        }

        /// <summary>Appends each bucket key and slot count to <paramref name="destination" /> for device rebuilds.</summary>
        public void CopySnapshot(List<(TKey Key, int Count)> destination)
        {
            foreach (Bucket bucket in _buckets)
            {
                int slotCount = bucket.Slots.Count;
                if (0 < slotCount && !ReferenceEquals(bucket.Key, null))
                {
                    destination.Add((bucket.Key, slotCount));
                }
            }
        }

        /// <summary>Sums <paramref name="selector" /> across every retained slot for diagnostics and tests.</summary>
        public int Sum(Func<TSlot, int> selector)
        {
            int total = 0;
            foreach (Bucket bucket in _buckets)
            {
                foreach (TSlot slot in bucket.Slots)
                {
                    total += selector(slot);
                }
            }

            return total;
        }

        private Bucket GetOrCreateBucket(TKey key)
        {
            if (_byKey.TryGetValue(key, out Bucket existing))
            {
                return existing;
            }

            Bucket created = new(key);
            _byKey.Add(key, created);
            _buckets.Add(created);
            return created;
        }

        private sealed class Bucket
        {
            public readonly TKey Key;
            public readonly List<TSlot> Slots = new();

            public Bucket(TKey key)
            {
                Key = key;
            }
        }

        private sealed class ReferenceKeyComparer : IEqualityComparer<TKey>
        {
            public static readonly ReferenceKeyComparer Instance = new();

            public bool Equals(TKey x, TKey y)
            {
                return ReferenceEquals(x, y);
            }

            public int GetHashCode(TKey obj)
            {
                DxAudioHashCode hash = new();
                hash.AddReference(obj);
                return hash.ToHashCode();
            }
        }
    }
}
