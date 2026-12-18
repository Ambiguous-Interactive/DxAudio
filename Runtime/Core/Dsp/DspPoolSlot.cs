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
    /// A live parameter change is remembered with the authored value it replaced, on the main thread, so the next play
    /// that is handed this slot starts from the asset's settings. The audio thread never reads that record. The record
    /// names each parameter by its effect and node index, so once a shape gains or loses an effect or node, the slot
    /// stops recording and puts nothing back until it is prepared again: an index could then name another stage.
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

        internal int PoolGeneration { get; set; }

        // Keeps its capacity when cleared, so a warmed slot remembers the same parameters without allocating.
        private readonly List<ChangedParameter> _changed = new();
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

        /// <summary>Puts every parameter a live change moved back to its authored value, in every prepared block shape.</summary>
        /// <remarks>Main thread only. A host calls it when it hands this slot a new play.</remarks>
        public void RestoreAuthoredParameters()
        {
            if (ReadStructure() == _preparedStructure)
            {
                foreach (ChangedParameter changed in _changed)
                {
                    ParameterAddress address = changed.Address;
                    _ = WriteEveryShape(address.Node, address.Effect, address.Key, changed.Authored);
                }
            }

            _changed.Clear();
        }

        /// <summary>Sets one parameter in every prepared block shape, keeping its authored value the first time it moves.</summary>
        /// <remarks>
        /// Main thread only. The authored value is read before the first change since the slot was last assigned: a value
        /// read after a change would be a tweak. A parameter that <see cref="TryReadFirstShape" /> cannot read takes the
        /// change and is not put back, because there is nothing to restore it to.
        /// </remarks>
        /// <param name="node">The graph node, or -1 for a slot that holds a chain.</param>
        /// <param name="effect">The effect index in the chain, or -1 for a graph source node.</param>
        protected bool SetEveryShape(int node, int effect, string parameterKey, float value)
        {
            ParameterAddress address = new(node, effect, parameterKey);
            float authored = 0f;
            bool remember = ReadStructure() == _preparedStructure && !IsChanged(in address) && TryReadFirstShape(node, effect, parameterKey, out authored);

            // Recorded before the write, so a shape that throws after another took the value still leaves the way back.
            if (remember)
            {
                _changed.Add(new ChangedParameter(address, authored));
            }

            if (WriteEveryShape(node, effect, parameterKey, value))
            {
                return true;
            }

            if (remember)
            {
                _changed.RemoveAt(_changed.Count - 1);
            }

            return false;
        }

        /// <summary>Forgets every remembered change, for a slot whose freshly built shapes carry the authored values.</summary>
        protected void ForgetChanges()
        {
            _changed.Clear();
        }

        /// <summary>Makes room to remember <paramref name="parameters" /> changes, so the first change of each allocates nothing.</summary>
        /// <remarks>Prepare work. A parameter that an effect handles without registering it can still grow the record once.</remarks>
        protected void ReserveChanges(int parameters)
        {
            if (_changed.Capacity < parameters)
            {
                _changed.Capacity = parameters;
            }
        }

        /// <summary>Notes the stages of the shapes just built, so a later edit that adds or removes one can be seen.</summary>
        /// <remarks>Prepare work, after every shape is built.</remarks>
        protected void NoteStructure()
        {
            _preparedStructure = ReadStructure();
        }

        /// <summary>Reads one parameter's finite value from the first prepared shape, which holds the value every shape shares.</summary>
        /// <returns><see langword="false" /> when the shape has no such parameter or its value is not finite.</returns>
        protected abstract bool TryReadFirstShape(int node, int effect, string parameterKey, out float value);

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
                HashCode hash = new();
                hash.Add(Node);
                hash.Add(Effect);
                hash.Add(Key ?? string.Empty, StringComparer.Ordinal);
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
