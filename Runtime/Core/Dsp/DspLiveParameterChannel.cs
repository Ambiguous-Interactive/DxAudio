namespace WallstopStudios.DxAudio
{
    using System;
    using System.Threading;

    /// <summary>
    /// Bounded, latest-wins parameter event channel for live synthesis voices.
    /// </summary>
    /// <remarks>
    /// Pre-allocates a fixed number of slots at construction so runtime <see cref="TryWrite(int, float)"/>,
    /// <see cref="TryWrite(string, string, float)"/>, and <see cref="TryReadNext"/> allocate zero bytes and never take
    /// a lock. Once a slot is assigned to a <c>(nodePath, parameterKey)</c> pair (either via <see cref="TryBind"/> or
    /// first write), its identity stays immutable so bound slot handles can never be hijacked and concurrent
    /// single-producer / single-consumer reads never observe a torn tuple. Multiple writes to the same parameter before
    /// draining overwrite the slot's target value in place. A concurrent write either replaces the value being read
    /// or stays pending for the next read. Each write can be delivered at most once. Distinct keys beyond
    /// <see cref="Capacity"/> are refused and counted in <see cref="DroppedCount"/>.
    /// </remarks>
    public sealed class DspLiveParameterChannel
    {
        /// <summary>Default slot capacity when constructing a channel without an explicit bound.</summary>
        public const int DefaultCapacity = 64;

        /// <summary>Minimum accepted slot capacity.</summary>
        public const int MinimumCapacity = 1;

        /// <summary>Maximum accepted slot capacity.</summary>
        public const int MaximumCapacity = 256;
        internal const int WordsPerSlot = (DspRenderer.MaximumParameterBaselines + 31) / 32;

        // A writer can only publish finite bits. Even a same-value replacement discards the reader's progress.
        private const int Empty = 0x7FC00000;
        private const int Cleared = Empty | 1;
        private const int Partial = Empty | 2;
        private const int Repeated = Empty | 3;

        /// <summary>Fixed upper bound on distinct parameters tracked simultaneously.</summary>
        public int Capacity { get; }

        /// <summary>Number of distinct parameter slots currently bound in this channel.</summary>
        public int BoundCount => Volatile.Read(ref _boundCount);

        /// <summary>Number of slots currently carrying an unread parameter target.</summary>
        public int PendingCount
        {
            get
            {
                int pending = 0;
                int limit = Volatile.Read(ref _boundCount);
                for (int index = 0; index < limit; ++index)
                {
                    if (HasValue(Volatile.Read(ref _pending[index])))
                    {
                        ++pending;
                    }
                }

                return pending;
            }
        }

        /// <summary>Total writes that overwrote an already-pending value for the same parameter.</summary>
        public int CoalescedCount => Volatile.Read(ref _coalescedCount);

        /// <summary>Total distinct parameter writes refused because all <see cref="Capacity"/> slots are bound to other keys.</summary>
        public int DroppedCount => Volatile.Read(ref _droppedCount);

        // A device change pauses this pass without discarding unsent levels or hits.
        internal bool Interrupted { get; set; }

        internal bool IsDraining => _drainThread != 0;

        internal bool Cancelled => Volatile.Read(ref _cancelled) != 0;

        private readonly string[] _nodePaths;
        private readonly string[] _parameterKeys;
        private readonly int[] _pending;
        private readonly int[] _targetHints;
        private readonly DspRenderer.Broadcast[] _partials;
        private readonly bool[] _feedback;
        private readonly uint[] _refused;
        private int _boundCount;
        private int _readCursor;
        private int _drainThread;
        private bool _followUp;
        private int _clearing;
        private int _cancelled;
        private int _coalescedCount;
        private int _droppedCount;

        /// <summary>Creates a bounded latest-wins channel with <paramref name="capacity"/> pre-allocated slots.</summary>
        public DspLiveParameterChannel(int capacity = DefaultCapacity)
        {
            int clamped = capacity;
            if (clamped < MinimumCapacity)
            {
                clamped = MinimumCapacity;
            }
            else if (MaximumCapacity < clamped)
            {
                clamped = MaximumCapacity;
            }

            Capacity = clamped;
            _nodePaths = new string[clamped];
            _parameterKeys = new string[clamped];
            _pending = new int[clamped];
            _targetHints = new int[clamped];
            _partials = new DspRenderer.Broadcast[clamped];
            _feedback = new bool[clamped];
            _refused = new uint[clamped * WordsPerSlot];
        }

        private static bool HasValue(int bits)
        {
            return (bits & ~1) != Empty;
        }

        /// <summary>
        /// Binds <paramref name="nodePath"/> and <paramref name="parameterKey"/> to a fixed, immutable slot index for
        /// O(1), zero-string-compare updates via <see cref="TryWrite(int, float)"/>.
        /// </summary>
        public bool TryBind(string nodePath, string parameterKey, out int slotIndex)
        {
            if (string.IsNullOrWhiteSpace(nodePath) || string.IsNullOrWhiteSpace(parameterKey))
            {
                slotIndex = -1;
                return false;
            }

            int bound = _boundCount;
            for (int index = 0; index < bound; ++index)
            {
                if (string.Equals(_nodePaths[index], nodePath, StringComparison.Ordinal) && string.Equals(_parameterKeys[index], parameterKey, StringComparison.Ordinal))
                {
                    slotIndex = index;
                    return true;
                }
            }

            if (Capacity <= bound)
            {
                slotIndex = -1;
                return false;
            }

            _nodePaths[bound] = nodePath;
            _parameterKeys[bound] = parameterKey;
            _pending[bound] = Empty;
            Volatile.Write(ref _boundCount, bound + 1);
            slotIndex = bound;
            return true;
        }

        /// <summary>Publishes <paramref name="value"/> to a pre-bound <paramref name="slotIndex"/> (latest-wins).</summary>
        public bool TryWrite(int slotIndex, float value)
        {
            if (slotIndex < 0 || Volatile.Read(ref _boundCount) <= slotIndex || !AudioMath.IsFinite(value))
            {
                return false;
            }

            Publish(slotIndex, value);
            return true;
        }

        /// <summary>
        /// Publishes <paramref name="value"/> for <paramref name="nodePath"/> and <paramref name="parameterKey"/>.
        /// Coalesces in place when already bound; allocates a new immutable slot while under <see cref="Capacity"/>;
        /// drops and counts overflow keys once all slots are bound.
        /// </summary>
        public bool TryWrite(string nodePath, string parameterKey, float value)
        {
            if (string.IsNullOrWhiteSpace(nodePath) || string.IsNullOrWhiteSpace(parameterKey) || !AudioMath.IsFinite(value))
            {
                return false;
            }

            int bound = _boundCount;
            for (int index = 0; index < bound; ++index)
            {
                if (string.Equals(_nodePaths[index], nodePath, StringComparison.Ordinal) && string.Equals(_parameterKeys[index], parameterKey, StringComparison.Ordinal))
                {
                    Publish(index, value);
                    return true;
                }
            }

            if (bound < Capacity)
            {
                _nodePaths[bound] = nodePath;
                _parameterKeys[bound] = parameterKey;
                _pending[bound] = BitConverter.SingleToInt32Bits(value);
                Volatile.Write(ref _boundCount, bound + 1);
                NoteWrite(bound);
                return true;
            }

            Interlocked.Increment(ref _droppedCount);
            return false;
        }

        /// <summary>Consumes the next pending target. Returns false while draining or clearing, or when empty.</summary>
        public bool TryReadNext(out string nodePath, out string parameterKey, out float value)
        {
            int bound = Volatile.Read(ref _boundCount);
            if (_drainThread != 0 || bound <= 0 || Volatile.Read(ref _clearing) != 0)
            {
                nodePath = string.Empty;
                parameterKey = string.Empty;
                value = 0f;
                return false;
            }

            int start = Volatile.Read(ref _readCursor);
            if (bound <= start)
            {
                start = 0;
            }

            for (int offset = 0; offset < bound; ++offset)
            {
                int index = start + offset;
                if (bound <= index)
                {
                    index -= bound;
                }

                int bits = Consume(index);
                if (bits != Empty)
                {
                    Volatile.Write(ref _readCursor, index + 1 < bound ? index + 1 : 0);
                    nodePath = _nodePaths[index];
                    parameterKey = _parameterKeys[index];
                    value = BitConverter.Int32BitsToSingle(ReadUpdate(index, bits).Bits);
                    return true;
                }
            }

            nodePath = string.Empty;
            parameterKey = string.Empty;
            value = 0f;
            return false;
        }

        /// <summary>Reads the immutable <c>(nodePath, parameterKey)</c> identity bound at <paramref name="slotIndex"/>.</summary>
        public bool TryGetBoundSlot(int slotIndex, out string nodePath, out string parameterKey)
        {
            if (slotIndex < 0 || Volatile.Read(ref _boundCount) <= slotIndex)
            {
                nodePath = string.Empty;
                parameterKey = string.Empty;
                return false;
            }

            nodePath = _nodePaths[slotIndex];
            parameterKey = _parameterKeys[slotIndex];
            return true;
        }

        /// <summary>Clears all pending targets and resets diagnostic counters without releasing bound slots.</summary>
        /// <remarks>
        /// Cancels unsent changes in a running drain. A change already committed to a setter can finish.
        /// Write after this call returns to keep a new target for the next drain.
        /// </remarks>
        public void ClearPending()
        {
            Interlocked.Increment(ref _clearing);
            Interlocked.Exchange(ref _cancelled, 1);
            int bound = Volatile.Read(ref _boundCount);
            for (int index = 0; index < bound; ++index)
            {
                Volatile.Write(ref _pending[index], Cleared);
            }

            Volatile.Write(ref _readCursor, 0);
            Volatile.Write(ref _coalescedCount, 0);
            Volatile.Write(ref _droppedCount, 0);
            Interlocked.Decrement(ref _clearing);
        }

        internal Span<uint> RefusedLevels(int slot)
        {
            return new Span<uint>(_refused, slot * WordsPerSlot, WordsPerSlot);
        }

        internal void DiscardPending(int slot)
        {
            _ = Consume(slot);
            _partials[slot] = new();
            RefusedLevels(slot).Clear();
        }

        internal int Drain(DspRenderer renderer)
        {
            if (_drainThread != 0 || BoundCount == 0)
            {
                return 0;
            }

            // Arm once per drain. A follow-up pass must not undo a worker's cancellation.
            if (Interlocked.Exchange(ref _cancelled, 0) != 0)
            {
                Array.Clear(_partials, 0, _partials.Length);
            }

            if (Volatile.Read(ref _clearing) != 0)
            {
                return 0;
            }

            _drainThread = Environment.CurrentManagedThreadId;
            try
            {
                Span<(int slot, int bits, int index)> hits = stackalloc (int, int, int)[MaximumCapacity];
                Span<int> levels = stackalloc int[MaximumCapacity];
                int applied = 0;
                for (int pass = 0; pass < 3; ++pass)
                {
                    _followUp = false;
                    applied += DrainPass(renderer, hits, levels, pass != 0);
                    if (!_followUp || Cancelled || !renderer.IsPrepared || Interrupted)
                    {
                        break;
                    }
                }

                return applied;
            }
            finally
            {
                renderer.DiscardPreviews();
                Interrupted = false;
                _drainThread = 0;
            }
        }

        private int DrainPass(DspRenderer renderer, Span<(int slot, int bits, int index)> hits, Span<int> levels, bool retry)
        {
            int applied = 0;
            Span<LiveParameterKind> kind = stackalloc LiveParameterKind[MaximumCapacity];
            kind.Clear();
            int nextHit = 0;
            int hitCount = 0;
            int mixedCount = 0;
            int freshCount = 0;
            int limit = BoundCount;
            int start = Volatile.Read(ref _readCursor);
            try
            {
                // Take hits first so a newer hit cannot overtake a mute posted by the same worker.
                for (int offset = 0; offset < limit; ++offset)
                {
                    int slot = start + offset;
                    if (limit <= slot)
                    {
                        slot -= limit;
                    }

                    int pending = Volatile.Read(ref _pending[slot]);
                    if (!HasValue(pending))
                    {
                        continue;
                    }

                    if (!retry && pending == Partial)
                    {
                        _partials[slot].Counted = false;
                    }

                    // Use the warmed key as a hint and check access after preceding setters.
                    (_, _, _, LiveParameterKind access, int target) = Resolve(renderer, slot, ref pending, retry);
                    if (access is not (LiveParameterKind.Hit or LiveParameterKind.Mixed))
                    {
                        kind[slot] = access;
                    }
                    else
                    {
                        if (!renderer.IsPrepared || Cancelled || Interrupted)
                        {
                            return applied;
                        }

                        _feedback[slot] = false;
                        int bits = Consume(slot, pending);
                        if (bits != Empty)
                        {
                            kind[slot] = access;
                            int position = hitCount;
                            if (bits != Repeated)
                            {
                                position = freshCount++;
                                if (access == LiveParameterKind.Mixed)
                                {
                                    position = mixedCount++;
                                }

                                for (int later = hitCount; position < later; --later)
                                {
                                    hits[later] = hits[later - 1];
                                }
                            }

                            hits[position] = (slot, bits, target);
                            ++hitCount;
                        }
                    }
                }

                // Freeze the set of levels before invoking any setter.
                int count = 0;
                int levelLimit = BoundCount;
                for (int slot = 0; slot < levelLimit; ++slot)
                {
                    // A newer write to a captured slot must outlive any retry of the old value.
                    if (kind[slot] is not (LiveParameterKind.Hit or LiveParameterKind.Mixed) && HasValue(Volatile.Read(ref _pending[slot])))
                    {
                        levels[count++] = slot;
                    }
                }

                int candidates = hitCount;
                for (int index = 0; index < count; ++index)
                {
                    int slot = levels[index];
                    int pending = Volatile.Read(ref _pending[slot]);
                    (int node, int effect, string key, LiveParameterKind access, int target) = Resolve(renderer, slot, ref pending);
                    if (!renderer.IsPrepared || Cancelled || Interrupted)
                    {
                        return applied;
                    }

                    if (access != LiveParameterKind.Level)
                    {
                        // A later setter may enable this control. Watch it without taking the worker's value.
                        hits[candidates++] = (slot, Empty, target);
                        if (access == LiveParameterKind.Waiting || (access is LiveParameterKind.Hit or LiveParameterKind.Mixed && kind[slot] != default && key != null))
                        {
                            // Keep hits on this rack pending until every matching stage can take the level.
                            kind[slot] = access;
                            NoteWrite(slot);
                        }

                        continue;
                    }

                    // A later write from a worker is independent of the change we just took.
                    _feedback[slot] = false;
                    int bits = Consume(slot, pending);
                    DspRenderer.Broadcast update = ReadUpdate(slot, bits);
                    try
                    {
                        if (bits == Empty)
                        {
                            continue;
                        }

                        if (Cancelled)
                        {
                            Restore(slot, bits);
                            return applied;
                        }

                        bool retryLevel = true;
                        if (renderer.TryApplyLive(node, effect, key, ref update, target, this, LiveParameterKind.Level, ref retryLevel))
                        {
                            ++applied;
                        }

                        // A refused level delays hits on this node. Other nodes can still play.
                        if (retryLevel)
                        {
                            RestoreUpdate(slot, update);
                            NoteWrite(slot);
                        }
                    }
                    catch
                    {
                        RestoreUpdate(slot, update);
                        throw;
                    }
                }

                // Multiple shared hits must settle their leading levels before any trigger fires.
                if (1 < mixedCount)
                {
                    for (int index = 0; index < mixedCount; ++index)
                    {
                        int slot = hits[index].slot;
                        (int node, int effect, string key, LiveParameterKind access, int target) = Resolve(renderer, slot, ref hits[index].bits);
                        if (!renderer.IsPrepared || Cancelled || Interrupted)
                        {
                            return applied;
                        }

                        if (access != LiveParameterKind.Mixed || (_followUp && WaitingForChanges(_nodePaths[slot])))
                        {
                            continue;
                        }

                        ref DspRenderer.Broadcast update = ref _partials[slot];
                        update = ReadUpdate(slot, hits[index].bits);
                        hits[index].bits = Partial;
                        bool retryLevel = true;
                        if (renderer.TryApplyLive(node, effect, key, ref update, target, this, LiveParameterKind.Mixed, ref retryLevel))
                        {
                            ++applied;
                        }

                        if (update.WaitingForLevel)
                        {
                            NoteWrite(slot);
                        }
                    }
                }

                // A hit can enable a bypassed stage. Reclassify the remaining batch together.
                while (true)
                {
                    // The final hit may have made a hidden level readable even if no hit follows it.
                    for (int later = nextHit < hitCount ? nextHit + 1 : hitCount; later < candidates; ++later)
                    {
                        int other = hits[later].slot;
                        if (renderer.CouldBeLevel(hits[later].index, kind[other] == LiveParameterKind.Mixed))
                        {
                            // A reset can turn a partial update back into a value. Keep it for cleanup.
                            if (hitCount <= later)
                            {
                                hits[later].bits = Volatile.Read(ref _pending[other]);
                            }

                            LiveParameterKind current = Resolve(renderer, other, ref hits[later].bits).kind;
                            // A later setter may have made the next trigger another level in front of a hit.
                            bool newLevel = current == LiveParameterKind.Mixed && hits[later].bits == Partial && !_partials[other].WaitingForLevel;
                            bool changed =
                                newLevel || current == LiveParameterKind.Level || (current is LiveParameterKind.Waiting or LiveParameterKind.Mixed && kind[other] != current);
                            if (changed && !(_followUp && WaitingForChanges(_nodePaths[other])))
                            {
                                NoteWrite(other);
                                return applied;
                            }
                        }

                        if (!renderer.IsPrepared || Cancelled || Interrupted)
                        {
                            return applied;
                        }
                    }

                    if (nextHit == hitCount)
                    {
                        return applied;
                    }

                    int slot = hits[nextHit].slot;
                    ref int bits = ref hits[nextHit].bits;
                    (int node, int effect, string key, LiveParameterKind access, int target) = Resolve(renderer, slot, ref bits);
                    if (access is not (LiveParameterKind.Hit or LiveParameterKind.Mixed))
                    {
                        NoteWrite(slot);
                        return applied;
                    }

                    if (!renderer.IsPrepared || Cancelled || Interrupted)
                    {
                        return applied;
                    }

                    if (_followUp && WaitingForChanges(_nodePaths[slot], bits == Partial ? slot : -1))
                    {
                        ++nextHit;
                        Restore(slot, bits);
                        continue;
                    }

                    if (Cancelled)
                    {
                        return applied;
                    }

                    Volatile.Write(ref _readCursor, slot + 1 < limit ? slot + 1 : 0);
                    bool retryHit = true;
                    DspRenderer.Broadcast update = ReadUpdate(slot, bits);
                    ++nextHit;
                    try
                    {
                        if (renderer.TryApplyLive(node, effect, key, ref update, target, this, LiveParameterKind.Hit, ref retryHit))
                        {
                            ++applied;
                        }
                    }
                    finally
                    {
                        // A mixed broadcast can apply levels before the first trigger.
                        if (retryHit)
                        {
                            RestoreUpdate(slot, update);
                        }
                    }

                    if (retryHit)
                    {
                        NoteWrite(slot);
                    }
                    else if (_feedback[slot])
                    {
                        // A repost waits behind fresh hits, even when it crosses into the next pump.
                        int posted = Volatile.Read(ref _pending[slot]);
                        if (HasValue(posted))
                        {
                            _partials[slot] = new DspRenderer.Broadcast { Bits = posted };
                            if (Interlocked.CompareExchange(ref _pending[slot], Repeated, posted) == posted && Cancelled)
                            {
                                // A worker can clear and post the same bits again. Its value must outlive our saved progress.
                                Interlocked.CompareExchange(ref _pending[slot], posted, Repeated);
                            }
                        }
                    }
                }
            }
            finally
            {
                for (int index = nextHit; index < hitCount; ++index)
                {
                    Restore(hits[index].slot, hits[index].bits);
                }
            }
        }

        private (int node, int effect, string key, LiveParameterKind kind, int index) Resolve(DspRenderer renderer, int slot, ref int pending, bool checkAccess = true)
        {
            string key = _parameterKeys[slot];
            if (pending == Partial || _partials[slot].RequiredStage != 0)
            {
                // A lookup may leave a value waiting. Keep the original destination until delivery.
                DspRenderer.Broadcast update = _partials[slot];
                bool resume = renderer.CanResume(update);
                if (!resume && update.RequiredStage != 0)
                {
                    if (!renderer.TryRebind(ref update, _nodePaths[slot], RefusedLevels(slot)))
                    {
                        return (-1, -1, null, LiveParameterKind.Waiting, -1);
                    }
                }

                if (resume || update.RequiredStage != 0)
                {
                    if (update.RequiredStage < 0)
                    {
                        (int node, int effect, string key, LiveParameterKind kind, int index) target = ResolveSlot(renderer, slot, checkAccess);
                        if (target.kind != LiveParameterKind.Level)
                        {
                            target.kind = LiveParameterKind.Waiting;
                        }

                        return target;
                    }

                    // A replacement starts at the first stage and still needs the refused level.
                    LiveParameterKind kind = renderer.RemainingStages(update, _nodePaths[slot], key, pending != Partial);
                    return (update.Node, -1, key, kind, -1);
                }

                // A new graph, reset or chain edit invalidates all the old stage numbers.
                if (pending == Partial)
                {
                    pending = update.Bits;
                    Interlocked.CompareExchange(ref _pending[slot], pending, Partial);
                }

                _partials[slot] = new();
            }

            return ResolveSlot(renderer, slot, checkAccess);
        }

        private (int node, int effect, string key, LiveParameterKind kind, int index) ResolveSlot(DspRenderer renderer, int slot, bool checkAccess)
        {
            // Zero means no hint. The renderer verifies both strings even after a graph change.
            int hint = _targetHints[slot];
            (int node, int effect, string key, LiveParameterKind kind, int index) result = renderer.ResolveLiveTarget(
                hint == 0 ? slot : hint - 1,
                _nodePaths[slot],
                _parameterKeys[slot],
                checkAccess
            );
            _targetHints[slot] = result.index + 1;
            return result;
        }

        private DspRenderer.Broadcast ReadUpdate(int slot, int bits)
        {
            ref DspRenderer.Broadcast previous = ref _partials[slot];
            DspRenderer.Broadcast update = bits is Partial or Repeated
                ? previous
                : new DspRenderer.Broadcast
                {
                    Bits = bits,
                    RequiredStage = previous.RequiredStage,
                    RefusedSlot = previous.RefusedSlot,
                    RefusedRack = previous.RefusedRack,
                    RefusedControls = previous.RefusedControls,
                    RefusedIndices = previous.RefusedIndices,
                };
            if (bits != Empty)
            {
                previous = new();
            }

            update.Slot = slot;
            return update;
        }

        private void RestoreUpdate(int slot, in DspRenderer.Broadcast update)
        {
            _partials[slot] = update;
            Restore(slot, Partial);
        }

        private void Restore(int slot, int bits)
        {
            int previous = Interlocked.CompareExchange(ref _pending[slot], bits, Empty);
            if (HasValue(previous) && !Cancelled)
            {
                Interlocked.Increment(ref _coalescedCount);
            }
        }

        private bool WaitingForChanges(string path, int? continuing = null)
        {
            // A repost can delay other hits. Only a refused level should delay other levels.
            int bound = BoundCount;
            for (int index = 0; index < bound; ++index)
            {
                if (
                    _feedback[index]
                    && (_partials[index].WaitingForLevel || (continuing.HasValue && index != continuing.Value && HasValue(Volatile.Read(ref _pending[index]))))
                    && string.Equals(path, _nodePaths[index], StringComparison.Ordinal)
                )
                {
                    return true;
                }
            }

            return false;
        }

        private void NoteWrite(int slot)
        {
            // Settle changes from the setter first. An independent writer must not starve triggers.
            if (_drainThread != 0 && _drainThread == Environment.CurrentManagedThreadId)
            {
                if (!_followUp)
                {
                    Array.Clear(_feedback, 0, _feedback.Length);
                    _followUp = true;
                }

                _feedback[slot] = true;
            }
        }

        private void Publish(int slot, float value)
        {
            NoteWrite(slot);
            if (HasValue(Interlocked.Exchange(ref _pending[slot], BitConverter.SingleToInt32Bits(value))))
            {
                Interlocked.Increment(ref _coalescedCount);
            }
        }

        private int Consume(int slot, int pending = Empty)
        {
            if (pending is Partial or Repeated)
            {
                if (Interlocked.CompareExchange(ref _pending[slot], Empty, pending) == pending)
                {
                    return pending;
                }

                // The newer value must go to every stage, even if only the final stage was a trigger.
                NoteWrite(slot);
                return Empty;
            }

            if (!HasValue(Volatile.Read(ref _pending[slot])))
            {
                return Empty;
            }

            int bits = Interlocked.Exchange(ref _pending[slot], Empty);
            return HasValue(bits) ? bits : Empty;
        }
    }
}
