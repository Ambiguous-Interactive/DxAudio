namespace WallstopStudios.DxAudio
{
    using System.Threading;

    /// <summary>
    /// Base state for one prepared DSP stage slot shared across <see cref="DspSlotPool{TKey, TSlot}" /> voices.
    /// </summary>
    /// <remarks>
    /// Audio-thread concurrency uses a 32-bit <see cref="Interlocked" /> active-block counter so ARMv7 and wasm32
    /// player paths stay lock-free without 64-bit atomics. Clear requests use a generation counter so a block reading an
    /// earlier request never discards a newer swap written while it ran.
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

        internal int PoolGeneration { get; set; }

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
    }
}
