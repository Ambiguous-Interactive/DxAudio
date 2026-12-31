namespace WallstopStudios.DxAudio
{
    using System;
    using System.Collections.Generic;
    using System.Threading;

    /// <summary>
    /// Base state for one prepared DSP stage slot shared across <see cref="DspSlotPool{TKey, TSlot}" /> voices.
    /// </summary>
    /// <remarks>
    /// Audio-thread concurrency uses a 32-bit <see cref="Interlocked" /> active-block counter so ARMv7 and wasm32
    /// player paths stay lock-free without 64-bit atomics. Clear requests use a generation counter so a block reading an
    /// earlier request never discards a newer swap written while it ran.
    ///
    /// A live parameter change is remembered with the authored value it replaced and the target effect or source
    /// instance in each prepared shape, on the main thread, so the next play that is handed this slot starts from the
    /// asset's settings. The audio thread never reads that record. Restoring by instance puts the authored value back
    /// wherever that stage sits after a structural edit and skips any shape that no longer holds it, without touching
    /// another stage.
    /// </remarks>
    internal abstract class DspPoolSlot
    {
        private const int MaxAcquireAttempts = 8;

        /// <summary>How many audio blocks are currently executing against this slot.</summary>
        public int ActiveBlocks => Interlocked.CompareExchange(ref _activeBlocks, 0, 0);

        /// <summary>Whether at least one audio block is currently executing against this slot.</summary>
        public bool IsBusy => Interlocked.CompareExchange(ref _activeBlocks, 0, 0) != 0;

        /// <summary>Whether a voice currently holds a lease on this slot from its pool. Main thread only.</summary>
        public bool IsLent { get; internal set; }

        /// <summary>How many parameters a live change moved off their authored value since this slot was last assigned. Main thread only.</summary>
        public int ChangedParameterCount => _changed.Count;

        /// <summary>How many channel block shapes this slot holds.</summary>
        protected abstract int ShapeCount { get; }

        internal int PoolGeneration { get; set; }

        /// <summary>Monotonic counter incremented on the main thread whenever a live parameter change or restore completes.</summary>
        internal int ChangeVersion => _changeVersion;

        // Keeps its capacity when cleared, so a warmed slot remembers the same parameters without allocating.
        private readonly List<ChangedParameter> _changed = new();

        // Flat [entry * _shapeCount + shape] table of the exact DspEffect or DspSource instance recorded per shape.
        private object[] _targets = Array.Empty<object>();

        // Prepare-time [stage * _shapeCount + shape] table so CopyLiveChangesTo maps shifted stages back to authored slots.
        private object[] _authoredTargets = Array.Empty<object>();

        // Optional [stage * 2] (node, effect) pairs for graphs; chains leave this empty and use (-1, stage).
        private int[] _authoredAddresses = Array.Empty<int>();
        private int _authoredStageCount;
        private int _shapeCount;
        private int _changeVersion;
        private long _preparedStructure;
        private int _activeBlocks;
        private int _clearGeneration;
        private int _clearedGeneration;

        /// <summary>
        /// Acquires the slot published in <paramref name="field" /> for one audio block, verifying it stays attached
        /// after incrementing <see cref="ActiveBlocks" /> so the pool cannot lend it to another voice concurrently.
        /// </summary>
        public static TSlot Acquire<TSlot>(ref TSlot field, out bool contended)
            where TSlot : DspPoolSlot
        {
            for (int attempt = 0; attempt < MaxAcquireAttempts; ++attempt)
            {
                TSlot candidate = Volatile.Read(ref field);
                if (candidate == null)
                {
                    contended = false;
                    return null;
                }

                candidate.BeginAudioBlock();
                if (ReferenceEquals(Volatile.Read(ref field), candidate))
                {
                    contended = false;
                    return candidate;
                }

                candidate.EndAudioBlock();
            }

            contended = true;
            return null;
        }

        /// <summary>Marks this slot as entered by an audio block. Pair with <see cref="EndAudioBlock" /> in a finally block.</summary>
        public void BeginAudioBlock()
        {
            _ = Interlocked.Increment(ref _activeBlocks);
        }

        /// <summary>Marks an audio block as finished against this slot.</summary>
        public void EndAudioBlock()
        {
            _ = Interlocked.Decrement(ref _activeBlocks);
        }

        /// <summary>Asks for this slot to be cleared before it next processes a block.</summary>
        public void RequestClear()
        {
            _ = Interlocked.Increment(ref _clearGeneration);
        }

        /// <summary>Whether a clear is owed to this slot, recording it as taken when one is.</summary>
        public bool ClearBeforeNextBlock()
        {
            int requested = Volatile.Read(ref _clearGeneration);
            if (_clearedGeneration == requested)
            {
                return false;
            }

            _clearedGeneration = requested;
            return true;
        }

        /// <summary>Clears every block shape this slot prepared so a reused voice starts silent at any width.</summary>
        public abstract void Reset();

        /// <summary>Puts every parameter a live change moved back to its authored value, on every prepared shape that still holds that stage.</summary>
        /// <remarks>Main thread only. A host calls it when it hands this slot a new play.</remarks>
        public void RestoreAuthoredParameters()
        {
            int count = _changed.Count;
            int shapes = _shapeCount;
            for (int index = 0; index < count; ++index)
            {
                ChangedParameter changed = _changed[index];
                ParameterAddress address = changed.Address;
                int row = index * shapes;
                for (int shape = 0; shape < shapes; ++shape)
                {
                    object target = _targets[row + shape];
                    if (target != null)
                    {
                        _ = TryWriteTarget(shape, address.Node, address.Effect, target, address.Key, changed.Authored);
                    }
                }
            }

            ClearRecordedChanges();
            if (0 < count)
            {
                _changeVersion = unchecked(_changeVersion + 1);
            }
        }

        /// <summary>Replays every live parameter change recorded on this slot onto <paramref name="destination" />.</summary>
        /// <remarks>
        /// Main thread only, during a device-change rebuild. Reads each changed parameter's live knob value from the
        /// first prepared shape that still holds its recorded stage (under any graph modulation wire) and applies it
        /// through <see cref="SetEveryShape" />, so <paramref name="destination" /> remembers its own freshly built
        /// authored value for the next assignment's restore.
        /// </remarks>
        public void CopyLiveChangesTo(DspPoolSlot destination)
        {
            if (destination == null || ReferenceEquals(this, destination) || _changed.Count == 0 || _shapeCount <= 0)
            {
                return;
            }

            int count = _changed.Count;
            int shapes = _shapeCount;
            if (ReadStructure() == _preparedStructure)
            {
                for (int index = 0; index < count; ++index)
                {
                    ParameterAddress address = _changed[index].Address;
                    if (destination.IsChanged(in address))
                    {
                        continue;
                    }

                    if (TryReadLiveValue(index, address.Node, address.Effect, address.Key, shapes, out float live))
                    {
                        _ = destination.SetEveryShape(address.Node, address.Effect, address.Key, live);
                    }
                }

                return;
            }

            // A structural edit may have shifted or added stages; map each surviving target back to its prepare-time slot.
            for (int index = 0; index < count; ++index)
            {
                ParameterAddress address = _changed[index].Address;
                int row = index * shapes;
                for (int shape = 0; shape < shapes; ++shape)
                {
                    object target = _targets[row + shape];
                    if (target == null || !TryFindAuthoredAddress(shape, target, out int authoredNode, out int authoredEffect))
                    {
                        continue;
                    }

                    ParameterAddress authoredAddress = new(authoredNode, authoredEffect, address.Key);
                    if (destination.IsChanged(in authoredAddress))
                    {
                        continue;
                    }

                    if (TryReadTarget(shape, address.Node, address.Effect, target, address.Key, out float live) && AudioMath.IsFinite(live))
                    {
                        _ = destination.SetEveryShape(authoredNode, authoredEffect, address.Key, live);
                    }
                }
            }
        }

        /// <summary>Sets one parameter in every prepared block shape, keeping its authored value the first time it moves.</summary>
        /// <remarks>
        /// Main thread only. The authored value is read before the first change since the slot was last assigned: a value
        /// read after a change would be a tweak. A parameter that <see cref="TryReadShape" /> cannot read takes the
        /// change and is not put back, because there is nothing to restore it to.
        /// </remarks>
        /// <param name="node">The graph node, or -1 for a slot that holds a chain.</param>
        /// <param name="effect">The effect index in the chain, or -1 for a graph source node.</param>
        protected bool SetEveryShape(int node, int effect, string parameterKey, float value)
        {
            ParameterAddress address = new(node, effect, parameterKey);
            int shapes = _shapeCount;
            int added = 0;
            if (0 < shapes)
            {
                // Recorded before the write, so a shape that throws after another took the value still leaves the way back.
                if (ReadStructure() == _preparedStructure)
                {
                    if (!IsChanged(in address))
                    {
                        object firstTarget = ResolveTarget(0, node, effect);
                        if (firstTarget != null && !HasRecordedTarget(0, firstTarget, parameterKey) && TryReadShape(0, node, effect, parameterKey, out float authored))
                        {
                            int entry = AppendChange(in address, authored);
                            int row = entry * shapes;
                            _targets[row] = firstTarget;
                            for (int shape = 1; shape < shapes; ++shape)
                            {
                                _targets[row + shape] = ResolveTarget(shape, node, effect);
                            }

                            added = 1;
                        }
                    }
                }
                else
                {
                    added = RecordEditedTargets(in address, shapes);
                }
            }

            if (WriteEveryShape(node, effect, parameterKey, value))
            {
                _changeVersion = unchecked(_changeVersion + 1);
                return true;
            }

            if (0 < added)
            {
                RollbackChanges(added);
            }

            return false;
        }

        /// <summary>Forgets every remembered change, for a slot whose freshly built shapes carry the authored values.</summary>
        protected void ForgetChanges()
        {
            ClearRecordedChanges();
            _authoredTargets = Array.Empty<object>();
            _authoredAddresses = Array.Empty<int>();
            _authoredStageCount = 0;
            _shapeCount = 0;
        }

        /// <summary>Makes room to remember <paramref name="parameters" /> changes, so the first change of each allocates nothing.</summary>
        /// <remarks>Prepare work. A parameter that an effect handles without registering it can still grow the record once.</remarks>
        protected void ReserveChanges(int parameters)
        {
            int shapes = Math.Max(0, ShapeCount);
            _shapeCount = shapes;
            int needed = Math.Max(0, parameters);
            if (_changed.Capacity < needed)
            {
                _changed.Capacity = needed;
            }

            int targetCapacity = needed * shapes;
            if (_targets.Length < targetCapacity)
            {
                _targets = new object[targetCapacity];
            }
        }

        /// <summary>Notes the stages of the shapes just built, so a later edit that adds or removes one can be seen.</summary>
        /// <remarks>Prepare work, after every shape is built.</remarks>
        protected void NoteStructure()
        {
            _shapeCount = Math.Max(0, ShapeCount);
            _preparedStructure = ReadStructure();
            CaptureAuthoredStages();
        }

        /// <summary>Allocates prepare-time storage for <paramref name="stageCount" /> authored stages across all prepared shapes.</summary>
        protected void BeginAuthoredStages(int stageCount, bool hasNodes)
        {
            int count = Math.Max(0, stageCount);
            int shapes = _shapeCount;
            _authoredStageCount = count;
            if (count == 0 || shapes <= 0)
            {
                _authoredTargets = Array.Empty<object>();
                _authoredAddresses = Array.Empty<int>();
                return;
            }

            int totalTargets = count * shapes;
            if (_authoredTargets.Length != totalTargets)
            {
                _authoredTargets = new object[totalTargets];
            }
            else
            {
                Array.Clear(_authoredTargets, 0, totalTargets);
            }

            if (hasNodes)
            {
                int addressLength = count * 2;
                if (_authoredAddresses.Length != addressLength)
                {
                    _authoredAddresses = new int[addressLength];
                }
            }
            else
            {
                _authoredAddresses = Array.Empty<int>();
            }
        }

        /// <summary>Records the prepare-time target instances for authored stage <paramref name="stage" /> at (<paramref name="node" />, <paramref name="effect" />).</summary>
        protected void RecordAuthoredStage(int stage, int node, int effect)
        {
            if (stage < 0 || _authoredStageCount <= stage || _shapeCount <= 0)
            {
                return;
            }

            if (0 < _authoredAddresses.Length)
            {
                int addressOffset = stage * 2;
                _authoredAddresses[addressOffset] = node;
                _authoredAddresses[addressOffset + 1] = effect;
            }

            int shapes = _shapeCount;
            int row = stage * shapes;
            for (int shape = 0; shape < shapes; ++shape)
            {
                _authoredTargets[row + shape] = ResolveTarget(shape, node, effect);
            }
        }

        /// <summary>Captures the prepare-time stage instances and authored coordinates via <see cref="BeginAuthoredStages" /> and <see cref="RecordAuthoredStage" />.</summary>
        protected abstract void CaptureAuthoredStages();

        /// <summary>Returns the effect or source instance currently at (<paramref name="node" />, <paramref name="effect" />) in <paramref name="shape" />, or null.</summary>
        protected abstract object ResolveTarget(int shape, int node, int effect);

        /// <summary>Reads one parameter's finite value from <paramref name="shape" />.</summary>
        /// <returns><see langword="false" /> when the shape has no such parameter or its value is not finite.</returns>
        protected abstract bool TryReadShape(int shape, int node, int effect, string parameterKey, out float value);

        /// <summary>Reads one parameter's finite live knob value from the recorded <paramref name="target" /> in <paramref name="shape" />, if that shape still holds it.</summary>
        protected abstract bool TryReadTarget(int shape, int node, int effect, object target, string parameterKey, out float value);

        /// <summary>Writes one parameter to the recorded <paramref name="target" /> in <paramref name="shape" />, if that shape still holds it.</summary>
        protected abstract bool TryWriteTarget(int shape, int node, int effect, object target, string parameterKey, float value);

        /// <summary>Writes one parameter to every prepared shape, answering whether any shape took it.</summary>
        protected abstract bool WriteEveryShape(int node, int effect, string parameterKey, float value);

        /// <summary>Reads a stamp that changes whenever any prepared shape gains or loses an effect or node.</summary>
        protected abstract long ReadStructure();

        private bool IsChanged(in ParameterAddress address)
        {
            foreach (ChangedParameter changed in _changed)
            {
                if (changed.Address.Equals(address))
                {
                    return true;
                }
            }

            return false;
        }

        private bool HasRecordedTarget(int shape, object target, string parameterKey)
        {
            int count = _changed.Count;
            int shapes = _shapeCount;
            for (int index = 0; index < count; ++index)
            {
                if (ReferenceEquals(_targets[(index * shapes) + shape], target) && string.Equals(_changed[index].Address.Key, parameterKey, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        private int RecordEditedTargets(in ParameterAddress address, int shapes)
        {
            int added = 0;
            int batchEntry = -1;
            for (int shape = 0; shape < shapes; ++shape)
            {
                object target = ResolveTarget(shape, address.Node, address.Effect);
                if (target == null || HasRecordedTarget(shape, target, address.Key))
                {
                    continue;
                }

                if (!TryReadShape(shape, address.Node, address.Effect, address.Key, out float authored))
                {
                    continue;
                }

                if (0 <= batchEntry && _changed[batchEntry].Authored == authored && _targets[(batchEntry * shapes) + shape] == null)
                {
                    _targets[(batchEntry * shapes) + shape] = target;
                    continue;
                }

                int entry = AppendChange(in address, authored);
                _targets[(entry * shapes) + shape] = target;
                if (batchEntry < 0)
                {
                    batchEntry = entry;
                }

                ++added;
            }

            return added;
        }

        private bool TryFindAuthoredAddress(int shape, object target, out int node, out int effect)
        {
            int stages = _authoredStageCount;
            int shapes = _shapeCount;
            if (shape < 0 || shapes <= shape || stages <= 0)
            {
                node = -1;
                effect = -1;
                return false;
            }

            for (int stage = 0; stage < stages; ++stage)
            {
                if (ReferenceEquals(_authoredTargets[(stage * shapes) + shape], target))
                {
                    if (0 < _authoredAddresses.Length)
                    {
                        int offset = stage * 2;
                        node = _authoredAddresses[offset];
                        effect = _authoredAddresses[offset + 1];
                        return true;
                    }

                    node = -1;
                    effect = stage;
                    return true;
                }
            }

            node = -1;
            effect = -1;
            return false;
        }

        private bool TryReadLiveValue(int entryIndex, int node, int effect, string parameterKey, int shapes, out float value)
        {
            int row = entryIndex * shapes;
            for (int shape = 0; shape < shapes; ++shape)
            {
                object target = _targets[row + shape];
                if (target != null && TryReadTarget(shape, node, effect, target, parameterKey, out float live) && AudioMath.IsFinite(live))
                {
                    value = live;
                    return true;
                }
            }

            value = 0f;
            return false;
        }

        private int AppendChange(in ParameterAddress address, float authored)
        {
            int entry = _changed.Count;
            _changed.Add(new ChangedParameter(address, authored));
            EnsureTargetCapacity(entry + 1);
            int row = entry * _shapeCount;
            Array.Clear(_targets, row, _shapeCount);
            return entry;
        }

        private void EnsureTargetCapacity(int entries)
        {
            if (_shapeCount <= 0)
            {
                return;
            }

            int required = entries * _shapeCount;
            if (_targets.Length < required)
            {
                int nextEntries = Math.Max(entries, Math.Max(4, _changed.Capacity));
                Array.Resize(ref _targets, nextEntries * _shapeCount);
            }
        }

        private void RollbackChanges(int added)
        {
            int count = _changed.Count;
            int keep = count - added;
            if (0 < _shapeCount)
            {
                int start = keep * _shapeCount;
                int clearCount = Math.Min(_targets.Length - start, added * _shapeCount);
                if (0 < clearCount)
                {
                    Array.Clear(_targets, start, clearCount);
                }
            }

            for (int index = count - 1; keep <= index; --index)
            {
                _changed.RemoveAt(index);
            }
        }

        private void ClearRecordedChanges()
        {
            int count = _changed.Count;
            if (0 < count && 0 < _shapeCount)
            {
                int clearCount = Math.Min(_targets.Length, count * _shapeCount);
                Array.Clear(_targets, 0, clearCount);
            }

            _changed.Clear();
        }

        /// <summary>Names one parameter of a prepared shape by its node, its effect and its key.</summary>
        private readonly struct ParameterAddress : IEquatable<ParameterAddress>
        {
            public readonly int Node;
            public readonly int Effect;
            public readonly string Key;

            public ParameterAddress(int node, int effect, string key)
            {
                Node = node;
                Effect = effect;
                Key = key;
            }

            public bool Equals(ParameterAddress other)
            {
                return Node == other.Node && Effect == other.Effect && string.Equals(Key, other.Key, StringComparison.Ordinal);
            }

            public override bool Equals(object obj)
            {
                return obj is ParameterAddress other && Equals(other);
            }

            public override int GetHashCode()
            {
                DxAudioHashCode hash = new();
                hash.Add(Node);
                hash.Add(Effect);
                hash.Add(Key);
                return hash.ToHashCode();
            }
        }

        /// <summary>One parameter a live change moved, with the authored value it had before.</summary>
        private readonly struct ChangedParameter
        {
            public readonly ParameterAddress Address;
            public readonly float Authored;

            public ChangedParameter(ParameterAddress address, float authored)
            {
                Address = address;
                Authored = authored;
            }
        }
    }
}
