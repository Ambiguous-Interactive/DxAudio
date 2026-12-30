namespace WallstopStudios.DxAudio
{
    using System;
    using System.Threading;

    /// <summary>Runs a per-play filter with audio-thread-owned state for each supported channel shape.</summary>
    /// <remarks>
    /// A 32-bit seqlock publishes the cutoff and its reset generation as three ints. <c>Interlocked</c>
    /// on a <c>long</c> is atomic on a 32-bit player but takes a process-global lock, and the audio
    /// callback must never wait on one. Full fences on both sides of the data keep the seqlock correct
    /// on weakly ordered ARM. The writer is the main thread at cue start or during live cutoff updates; the reader retries only while
    /// those stores are in flight, then falls back to the latest whole cutoff word and the last
    /// generation and forces a reset, so a writer preempted on a single-core device cannot stall the
    /// callback and a same-cutoff restart cannot keep stale filter state. Only a preemption before the
    /// first cutoff store leaves one block dry.
    /// </remarks>
    internal sealed class SfxLowPass
    {
        private const int MaximumReadAttempts = 8;

        private readonly DspFilter[] _filters;
        private readonly long[] _applied;
        private int _sequence;
        private int _generation;
        private int _cutoffBits;
        private int _readGeneration;

        internal SfxLowPass(int sampleRate, int blockFrames, int maximumChannels)
        {
            _filters = new DspFilter[maximumChannels];
            _applied = new long[maximumChannels];
            for (int index = 0; index < maximumChannels; ++index)
            {
                DspFilter filter = new();
                _ = filter.TryPrepare(sampleRate, blockFrames, index + 1);
                _filters[index] = filter;
            }
        }

        internal void Begin(float cutoffHertz)
        {
            /*
                Mark the sequence odd before writing either value, so a reader never accepts a mixed
                pair. Volatile is a half fence; the full barrier keeps the data stores from becoming
                visible before the odd marker on a weakly ordered ARM. The cutoff and its reset
                generation publish together, even when the next play reuses the cutoff.
            */
            int sequence = Volatile.Read(ref _sequence);
            Volatile.Write(ref _sequence, sequence + 1);
            Thread.MemoryBarrier();
            Volatile.Write(ref _cutoffBits, BitConverter.SingleToInt32Bits(cutoffHertz));
            Volatile.Write(ref _generation, unchecked(++_generation));
            Volatile.Write(ref _sequence, sequence + 2);
        }

        /// <summary>Updates the cutoff for an active play without resetting the filter's delay state.</summary>
        internal void SetCutoff(float cutoffHertz)
        {
            int sequence = Volatile.Read(ref _sequence);
            Volatile.Write(ref _sequence, sequence + 1);
            Thread.MemoryBarrier();
            Volatile.Write(ref _cutoffBits, BitConverter.SingleToInt32Bits(cutoffHertz));
            if (cutoffHertz <= 0f)
            {
                Volatile.Write(ref _generation, unchecked(++_generation));
            }
            Volatile.Write(ref _sequence, sequence + 2);
        }

        // Audio thread only. A positive cutoff always has a nonzero request word.
        internal void ForgetHistory()
        {
            Array.Clear(_applied, 0, _applied.Length);
        }

        internal void Process(float[] buffer, int channels)
        {
            int cutoffBits = 0;
            int generation = 0;
            bool consistent = false;
            for (int attempt = 0; attempt < MaximumReadAttempts; ++attempt)
            {
                int sequence = Volatile.Read(ref _sequence);
                if ((sequence & 1) != 0)
                {
                    continue;
                }

                cutoffBits = Volatile.Read(ref _cutoffBits);
                generation = Volatile.Read(ref _generation);
                Thread.MemoryBarrier();
                if (sequence == Volatile.Read(ref _sequence))
                {
                    _readGeneration = generation;
                    consistent = true;
                    break;
                }
            }

            if (!consistent)
            {
                /*
                    A preempted writer may have stored the cutoff before its generation. The cutoff is a
                    whole 32-bit value, so use the latest one with the last whole generation and force a
                    reset; a same-cutoff restart must not keep the previous state.
                */
                cutoffBits = Volatile.Read(ref _cutoffBits);
                generation = _readGeneration;
            }

            float cutoff = BitConverter.Int32BitsToSingle(cutoffBits);
            if (channels <= 0 || _filters.Length < channels)
            {
                return;
            }

            int index = channels - 1;
            if (cutoff <= 0f)
            {
                _applied[index] = 0L;
                return;
            }

            long request = ((long)generation << 32) | (uint)cutoffBits;
            long previous = _applied[index];
            DspFilter filter = _filters[index];
            if (!consistent || previous != request)
            {
                filter.FrequencyHz = cutoff;
                if (!consistent || previous == 0L || unchecked((int)(previous >> 32)) != generation)
                {
                    filter.Reset();
                }
                _applied[index] = request;
            }

            filter.Process(buffer, 0, buffer.Length, channels);
        }
    }
}
