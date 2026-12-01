namespace WallstopStudios.DxAudio
{
    using System;
    using System.Collections.Generic;
    using System.Runtime.ExceptionServices;

    /// <summary>
    /// Engine-free, byte-budgeted least-recently-used cache whose hits allocate nothing and whose evictions reuse
    /// storage through an intrusive slot free-list.
    /// </summary>
    public sealed class DspWarmCache<TKey, TValue>
        where TKey : IEquatable<TKey>
        where TValue : class
    {
        /// <summary>Default byte budget for warmed audio clips (64 MiB).</summary>
        public const long DefaultBudgetBytes = 64L * 1024L * 1024L;

        private const int InitialSlotCapacity = 16;

        /// <summary>Maximum total bytes the cache may retain before evicting least-recently-used entries.</summary>
        public long BudgetBytes => _budgetBytes;

        /// <summary>Total bytes currently held by live entries in this cache.</summary>
        public long UsedBytes { get; private set; }

        /// <summary>Number of live entries currently stored in this cache.</summary>
        public int Count { get; private set; }

        /// <summary>Number of entries evicted due to budget pressure over this cache's lifetime.</summary>
        public int EvictionCount { get; private set; }

        private readonly Dictionary<TKey, int> _slots = new();
        private Entry[] _entries = Array.Empty<Entry>();
        private TValue[] _pendingCallbacks = Array.Empty<TValue>();
        private long _budgetBytes;
        private int _allocatedSlots;
        private int _freeHead = -1;
        private int _head = -1;
        private int _tail = -1;

        public DspWarmCache(long budgetBytes = DefaultBudgetBytes)
        {
            _budgetBytes = budgetBytes < 0L ? 0L : budgetBytes;
        }

        private static void DispatchCallbacks(TValue[] values, int count, Action<TValue> onEvict)
        {
            if (count <= 0)
            {
                return;
            }

            ExceptionDispatchInfo firstError = null;
            try
            {
                if (onEvict != null)
                {
                    for (int index = 0; index < count; ++index)
                    {
                        try
                        {
                            onEvict(values[index]);
                        }
                        catch (Exception ex)
                        {
                            if (firstError == null)
                            {
                                firstError = ExceptionDispatchInfo.Capture(ex);
                            }
                        }
                    }
                }
            }
            finally
            {
                Array.Clear(values, 0, count);
            }

            firstError?.Throw();
        }

        /// <summary>Looks up <paramref name="key"/> without allocating and promotes a hit to most-recently-used.</summary>
        public bool TryGet(in TKey key, out TValue value)
        {
            if (!_slots.TryGetValue(key, out int slot))
            {
                value = null;
                return false;
            }

            MoveToHead(slot);
            value = _entries[slot].Value;
            return true;
        }

        /// <summary>
        /// Inserts or replaces <paramref name="key"/>, evicting least-recently-used entries as needed to stay within
        /// <see cref="BudgetBytes"/>. Refuses negative sizes, null values, or entries larger than the total budget.
        /// State updates commit before any <paramref name="onEvict"/> callback runs.
        /// </summary>
        public bool TryPut(in TKey key, TValue value, long sizeBytes, Action<TValue> onEvict = null)
        {
            if (value == null || sizeBytes < 0L || _budgetBytes < sizeBytes)
            {
                return false;
            }

            int pendingCount = 0;
            if (_slots.TryGetValue(key, out int existingSlot))
            {
                TValue previous = _entries[existingSlot].Value;
                long previousSize = _entries[existingSlot].SizeBytes;
                Unlink(existingSlot);
                UsedBytes -= previousSize;
                --Count;

                pendingCount = CollectEvictions(sizeBytes, onEvict != null, 0);

                _entries[existingSlot].Key = key;
                _entries[existingSlot].Value = value;
                _entries[existingSlot].SizeBytes = sizeBytes;
                LinkAtHead(existingSlot);
                UsedBytes += sizeBytes;
                ++Count;

                if (onEvict != null && !ReferenceEquals(previous, value))
                {
                    pendingCount = AppendPendingCallback(previous, pendingCount);
                }

                DispatchCallbacks(_pendingCallbacks, pendingCount, onEvict);
                return true;
            }

            pendingCount = CollectEvictions(sizeBytes, onEvict != null, 0);

            int slot = AllocateSlot();
            _entries[slot].Key = key;
            _entries[slot].Value = value;
            _entries[slot].SizeBytes = sizeBytes;
            _slots.Add(key, slot);
            LinkAtHead(slot);
            UsedBytes += sizeBytes;
            ++Count;

            DispatchCallbacks(_pendingCallbacks, pendingCount, onEvict);
            return true;
        }

        /// <summary>Removes <paramref name="key"/> without incrementing <see cref="EvictionCount"/>.</summary>
        public bool Remove(in TKey key, Action<TValue> onEvict = null)
        {
            if (!_slots.TryGetValue(key, out int slot))
            {
                return false;
            }

            TValue removed = ReleaseSlot(slot);
            onEvict?.Invoke(removed);
            return true;
        }

        /// <summary>Updates <see cref="BudgetBytes"/> and evicts least-recently-used entries above the new limit.</summary>
        public void SetBudgetBytes(long budgetBytes, Action<TValue> onEvict = null)
        {
            _budgetBytes = budgetBytes < 0L ? 0L : budgetBytes;
            int pendingCount = CollectEvictions(0L, onEvict != null, 0);
            DispatchCallbacks(_pendingCallbacks, pendingCount, onEvict);
        }

        /// <summary>Removes every entry from the cache and invokes <paramref name="onEvict"/> for each released value.</summary>
        public void Clear(Action<TValue> onEvict = null)
        {
            int pendingCount = 0;
            bool collect = onEvict != null;
            while (0 <= _tail)
            {
                TValue released = ReleaseSlot(_tail);
                if (collect)
                {
                    pendingCount = AppendPendingCallback(released, pendingCount);
                }
            }

            DispatchCallbacks(_pendingCallbacks, pendingCount, onEvict);
        }

        private int CollectEvictions(long incomingBytes, bool collectCallbacks, int pendingCount)
        {
            while (0 <= _tail && _budgetBytes - UsedBytes < incomingBytes)
            {
                TValue evicted = ReleaseSlot(_tail);
                ++EvictionCount;
                if (collectCallbacks)
                {
                    pendingCount = AppendPendingCallback(evicted, pendingCount);
                }
            }

            return pendingCount;
        }

        private int AppendPendingCallback(TValue value, int count)
        {
            int currentLength = _pendingCallbacks.Length;
            if (currentLength <= count)
            {
                int nextCapacity = currentLength == 0 ? InitialSlotCapacity : currentLength * 2;
                TValue[] grown = new TValue[nextCapacity];
                if (0 < count)
                {
                    Array.Copy(_pendingCallbacks, 0, grown, 0, count);
                }

                _pendingCallbacks = grown;
            }

            _pendingCallbacks[count] = value;
            return count + 1;
        }

        private TValue ReleaseSlot(int slot)
        {
            Entry entry = _entries[slot];
            Unlink(slot);
            _ = _slots.Remove(entry.Key);
            UsedBytes -= entry.SizeBytes;
            --Count;

            _entries[slot].Key = default;
            _entries[slot].Value = null;
            _entries[slot].SizeBytes = 0L;
            _entries[slot].Prev = -1;
            _entries[slot].Next = _freeHead;
            _freeHead = slot;
            return entry.Value;
        }

        private int AllocateSlot()
        {
            if (0 <= _freeHead)
            {
                int reused = _freeHead;
                _freeHead = _entries[reused].Next;
                _entries[reused].Next = -1;
                _entries[reused].Prev = -1;
                return reused;
            }

            int currentLength = _entries.Length;
            if (_allocatedSlots == currentLength)
            {
                int nextCapacity = currentLength == 0 ? InitialSlotCapacity : currentLength * 2;
                Entry[] grown = new Entry[nextCapacity];
                if (0 < _allocatedSlots)
                {
                    Array.Copy(_entries, 0, grown, 0, _allocatedSlots);
                }

                _entries = grown;
            }

            int fresh = _allocatedSlots++;
            _entries[fresh].Prev = -1;
            _entries[fresh].Next = -1;
            return fresh;
        }

        private void MoveToHead(int slot)
        {
            if (slot == _head)
            {
                return;
            }

            Unlink(slot);
            LinkAtHead(slot);
        }

        private void LinkAtHead(int slot)
        {
            _entries[slot].Prev = -1;
            _entries[slot].Next = _head;
            if (0 <= _head)
            {
                _entries[_head].Prev = slot;
            }
            else
            {
                _tail = slot;
            }

            _head = slot;
        }

        private void Unlink(int slot)
        {
            int prev = _entries[slot].Prev;
            int next = _entries[slot].Next;
            if (0 <= prev)
            {
                _entries[prev].Next = next;
            }
            else
            {
                _head = next;
            }

            if (0 <= next)
            {
                _entries[next].Prev = prev;
            }
            else
            {
                _tail = prev;
            }

            _entries[slot].Prev = -1;
            _entries[slot].Next = -1;
        }

        private struct Entry
        {
            public TKey Key;
            public TValue Value;
            public long SizeBytes;
            public int Prev;
            public int Next;
        }
    }
}
