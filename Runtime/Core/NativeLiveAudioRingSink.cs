namespace WallstopStudios.DxAudio
{
    using System;
    using System.Threading;

    /// <summary>
    /// Lock-free, wait-free-consumer ring-buffer implementation of <see cref="ILiveAudioSink"/> for native live voices
    /// driven by <c>OnAudioFilterRead</c> (PLAN W2).
    /// </summary>
    /// <remarks>
    /// Single-producer (main thread calling <see cref="TryPush"/>, <see cref="TryFlushAfter"/>, and <see cref="Stop"/>)
    /// and single-consumer (audio thread calling <see cref="ReadBlock"/>). Pre-allocates a small fixed pool of ring
    /// segments at <see cref="TryOpen"/> so flush-ahead handoffs never overwrite in-flight PCM, never lock, never spin,
    /// and never allocate on either thread. All cross-thread atomics use 32-bit values so 32-bit IL2CPP targets stay
    /// atomic without process-global locks.
    /// </remarks>
    public sealed class NativeLiveAudioRingSink : ILiveAudioSink
    {
        /// <summary>Default capacity per ring segment in seconds.</summary>
        public const double DefaultCapacitySeconds = 0.500d;

        /// <summary>Minimum capacity per ring segment in frames.</summary>
        public const int MinimumCapacityFrames = 2_048;

        /// <summary>Maximum capacity per ring segment in frames.</summary>
        public const int MaximumCapacityFrames = 65_536;

        private const int SegmentPoolSize = 4;
        private const float OutputSmoothingSeconds = 0.005f;
        private const float SnapTolerance = 1e-5f;

        /// <summary>Whether <see cref="TryOpen"/> succeeded and the ring sink is accepting chunks.</summary>
        public bool IsOpen => Volatile.Read(ref _isOpen) != 0;

        /// <summary>Sample rate in hertz; zero until opened.</summary>
        public int SampleRate { get; private set; }

        /// <summary>Interleaved channel count (1 for mono, 2 for stereo); zero until opened.</summary>
        public int Channels { get; private set; }

        /// <summary>Frame capacity of each pre-allocated ring segment; zero until opened.</summary>
        public int CapacityFrames { get; private set; }

        /// <summary>Seconds of audio currently queued ahead of the consumer cursor, or negative when closed.</summary>
        public double BufferedSeconds
        {
            get
            {
                if (!IsOpen || SampleRate <= 0)
                {
                    return -1d;
                }

                return MeasureBufferedFrames() / (double)SampleRate;
            }
        }

        /// <summary>Total audio callbacks that ran out of buffered frames and emitted silence.</summary>
        public int UnderrunCount => Volatile.Read(ref _underrunCount);

        private RingSegment[] _segments = Array.Empty<RingSegment>();
        private RingSegment _producerSegment;
        private RingSegment _consumerSegment;
        private int _capacityMask;
        private int _isOpen;
        private int _underrunCount;
        private float _targetVolume = 1f;
        private float _targetPan;
        private float _currentVolume = 1f;
        private float _currentPan;
        private float _smoothingAlpha = 1f;
        private long _totalPushedFrames;

        private static int NextPowerOfTwo(int value)
        {
            int result = MinimumCapacityFrames;
            while (result < value && result < MaximumCapacityFrames)
            {
                result <<= 1;
            }

            return result;
        }

        private static void ComputePanGains(float pan, out float leftGain, out float rightGain)
        {
            // Linear balance preserving unity center (pan == 0 => 1, 1) so default output is bit-identical.
            leftGain = pan <= 0f ? 1f : 1f - pan;
            rightGain = 0f <= pan ? 1f : 1f + pan;
        }

        /// <summary>Opens the ring sink for <paramref name="sampleRate"/> and <paramref name="channels"/>, pre-allocating its segment pool.</summary>
        public bool TryOpen(int sampleRate, int channels, double capacitySeconds = DefaultCapacitySeconds)
        {
            Close();
            if (sampleRate <= 0 || channels < 1 || 2 < channels || !AudioMath.IsFinite(capacitySeconds) || capacitySeconds <= 0d)
            {
                return false;
            }

            double requestedFrames = Math.Ceiling(sampleRate * capacitySeconds);
            if (!AudioMath.IsFinite(requestedFrames) || MaximumCapacityFrames < requestedFrames)
            {
                return false;
            }

            int capacityFrames = NextPowerOfTwo((int)requestedFrames);
            RingSegment[] segments = new RingSegment[SegmentPoolSize];
            int sampleCapacity = capacityFrames * channels;
            for (int index = 0; index < SegmentPoolSize; ++index)
            {
                segments[index] = new RingSegment(sampleCapacity);
                segments[index].Retired = index == 0 ? 0 : 1;
            }

            _segments = segments;
            _producerSegment = segments[0];
            _consumerSegment = segments[0];
            _capacityMask = capacityFrames - 1;
            SampleRate = sampleRate;
            Channels = channels;
            CapacityFrames = capacityFrames;
            _smoothingAlpha = AudioMath.OnePoleCoefficient(OutputSmoothingSeconds, sampleRate);
            Volatile.Write(ref _targetVolume, 1f);
            Volatile.Write(ref _targetPan, 0f);
            _currentVolume = 1f;
            _currentPan = 0f;
            _totalPushedFrames = 0L;
            Volatile.Write(ref _underrunCount, 0);
            Volatile.Write(ref _isOpen, 1);
            return true;
        }

        /// <summary>Pushes one interleaved PCM block of <paramref name="frameCount"/> frames into the active ring segment.</summary>
        public bool TryPush(float[] interleavedBuffer, int frameCount, out double bufferedSeconds)
        {
            if (!IsOpen || interleavedBuffer == null || frameCount <= 0 || interleavedBuffer.Length / Channels < frameCount)
            {
                bufferedSeconds = -1d;
                return false;
            }

            RingSegment segment = _producerSegment;
            if (segment == null)
            {
                bufferedSeconds = -1d;
                return false;
            }

            int read = Volatile.Read(ref segment.ReadCursor);
            int write = segment.WriteCursor;
            int used = unchecked(write - read);
            if (used < 0)
            {
                used = 0;
            }

            int free = CapacityFrames - used;
            if (free < frameCount)
            {
                bufferedSeconds = MeasureBufferedFrames() / (double)SampleRate;
                return false;
            }

            int channels = Channels;
            int startSlot = write & _capacityMask;
            int firstFrames = CapacityFrames - startSlot;
            if (frameCount < firstFrames)
            {
                firstFrames = frameCount;
            }

            Array.Copy(interleavedBuffer, 0, segment.Samples, startSlot * channels, firstFrames * channels);
            int secondFrames = frameCount - firstFrames;
            if (0 < secondFrames)
            {
                Array.Copy(interleavedBuffer, firstFrames * channels, segment.Samples, 0, secondFrames * channels);
            }

            int nextWrite = unchecked(write + frameCount);
            Volatile.Write(ref segment.WriteCursor, nextWrite);
            _totalPushedFrames += frameCount;
            bufferedSeconds = MeasureBufferedFrames() / (double)SampleRate;
            return true;
        }

        /// <summary>Sets the output gain in [0, 1], smoothed on the audio thread.</summary>
        public bool TrySetVolume(float volume)
        {
            if (!IsOpen || !AudioMath.IsFinite(volume))
            {
                return false;
            }

            Volatile.Write(ref _targetVolume, AudioMath.Clamp01(volume));
            return true;
        }

        /// <summary>Sets the stereo pan in [-1, 1], smoothed on the audio thread.</summary>
        public bool TrySetPan(float pan)
        {
            if (!IsOpen || !AudioMath.IsFinite(pan))
            {
                return false;
            }

            Volatile.Write(ref _targetPan, AudioMath.Clamp(pan, -1f, 1f));
            return true;
        }

        /// <summary>
        /// Seals the current ring segment at <paramref name="keepSeconds"/> ahead of the consumer cursor and switches
        /// future pushes to a retired segment so the audio thread stitches gaplessly with zero memory races.
        /// </summary>
        public bool TryFlushAfter(double keepSeconds, out long keptEndFrame)
        {
            if (!IsOpen || !AudioMath.IsFinite(keepSeconds) || keepSeconds < 0d)
            {
                keptEndFrame = 0L;
                return false;
            }

            RingSegment current = _producerSegment;
            RingSegment next = FindRetiredSegment();
            if (current == null || next == null)
            {
                keptEndFrame = _totalPushedFrames;
                return false;
            }

            int read = Volatile.Read(ref current.ReadCursor);
            int write = current.WriteCursor;
            int buffered = unchecked(write - read);
            if (buffered < 0)
            {
                buffered = 0;
            }

            int keepFrames = (int)Math.Ceiling(keepSeconds * SampleRate);
            if (keepFrames < 0)
            {
                keepFrames = 0;
            }

            if (buffered < keepFrames)
            {
                keepFrames = buffered;
            }

            int cutCursor = unchecked(read + keepFrames);
            int discarded = buffered - keepFrames;
            _totalPushedFrames = discarded <= _totalPushedFrames ? _totalPushedFrames - discarded : 0L;

            next.ResetForReuse();
            current.CutCursor = cutCursor;
            Volatile.Write(ref current.NextSegment, next);
            _producerSegment = next;

            keptEndFrame = _totalPushedFrames;
            return true;
        }

        /// <summary>
        /// Silences playback immediately by sealing the active segment at its current read cursor and switching to a
        /// clean segment.
        /// </summary>
        public void Stop()
        {
            if (!IsOpen)
            {
                return;
            }

            RingSegment current = _producerSegment;
            RingSegment next = FindRetiredSegment();
            if (current != null && next != null)
            {
                int read = Volatile.Read(ref current.ReadCursor);
                next.ResetForReuse();
                current.CutCursor = read;
                Volatile.Write(ref current.NextSegment, next);
                _producerSegment = next;
            }
            else if (current != null)
            {
                // Fallback when all segments are still draining: seal at current read cursor.
                current.CutCursor = Volatile.Read(ref current.ReadCursor);
            }

            _totalPushedFrames = 0L;
        }

        /// <summary>Closes the sink and releases its segment references.</summary>
        public void Close()
        {
            Volatile.Write(ref _isOpen, 0);
            _segments = Array.Empty<RingSegment>();
            _producerSegment = null;
            _consumerSegment = null;
            _capacityMask = 0;
            SampleRate = 0;
            Channels = 0;
            CapacityFrames = 0;
            _totalPushedFrames = 0L;
            Volatile.Write(ref _underrunCount, 0);
        }

        /// <summary>
        /// Reads <paramref name="frameCount"/> interleaved frames into <paramref name="destination"/> on the audio
        /// thread without allocating, locking, or logging. Zero-fills any shortfall and records an underrun.
        /// </summary>
        /// <returns>The number of frames supplied from queued audio (less than <paramref name="frameCount"/> on underrun).</returns>
        public int ReadBlock(float[] destination, int frameCount, int destinationChannels)
        {
            if (destination == null || frameCount <= 0 || destinationChannels <= 0 || destination.Length / destinationChannels < frameCount)
            {
                return 0;
            }

            if (!IsOpen)
            {
                Array.Clear(destination, 0, frameCount * destinationChannels);
                return 0;
            }

            RingSegment segment = Volatile.Read(ref _consumerSegment);
            if (segment == null)
            {
                Array.Clear(destination, 0, frameCount * destinationChannels);
                return 0;
            }

            int sourceChannels = Channels;
            float targetVolume = Volatile.Read(ref _targetVolume);
            float targetPan = Volatile.Read(ref _targetPan);
            bool unityPassThrough = destinationChannels == sourceChannels && targetVolume == 1f && _currentVolume == 1f && targetPan == 0f && _currentPan == 0f;

            int writtenFrames = 0;
            while (writtenFrames < frameCount)
            {
                RingSegment next = Volatile.Read(ref segment.NextSegment);
                int write = Volatile.Read(ref segment.WriteCursor);
                int read = segment.ReadCursor;

                int available;
                if (next != null)
                {
                    int toCut = unchecked(segment.CutCursor - read);
                    int toWrite = unchecked(write - read);
                    available = toCut < toWrite ? toCut : toWrite;
                }
                else
                {
                    available = unchecked(write - read);
                }

                if (available < 0)
                {
                    available = 0;
                }

                if (0 < available)
                {
                    int needed = frameCount - writtenFrames;
                    int take = available < needed ? available : needed;
                    if (unityPassThrough)
                    {
                        CopyUnityFrames(segment.Samples, read, destination, writtenFrames, take, sourceChannels);
                    }
                    else
                    {
                        CopyShapedFrames(segment.Samples, read, destination, writtenFrames, take, sourceChannels, destinationChannels, targetVolume, targetPan);
                    }

                    read = unchecked(read + take);
                    Volatile.Write(ref segment.ReadCursor, read);
                    writtenFrames += take;
                }

                if (next != null && unchecked(segment.CutCursor - read) <= 0)
                {
                    Volatile.Write(ref segment.Retired, 1);
                    segment = next;
                    Volatile.Write(ref _consumerSegment, segment);
                    continue;
                }

                if (available <= 0)
                {
                    break;
                }
            }

            if (writtenFrames < frameCount)
            {
                Array.Clear(destination, writtenFrames * destinationChannels, (frameCount - writtenFrames) * destinationChannels);
                Interlocked.Increment(ref _underrunCount);
            }

            return writtenFrames;
        }

        private void CopyUnityFrames(float[] source, int readCursor, float[] destination, int destFrameOffset, int frameCount, int channels)
        {
            int startSlot = readCursor & _capacityMask;
            int firstFrames = CapacityFrames - startSlot;
            if (frameCount < firstFrames)
            {
                firstFrames = frameCount;
            }

            Array.Copy(source, startSlot * channels, destination, destFrameOffset * channels, firstFrames * channels);
            int secondFrames = frameCount - firstFrames;
            if (0 < secondFrames)
            {
                Array.Copy(source, 0, destination, (destFrameOffset + firstFrames) * channels, secondFrames * channels);
            }
        }

        private void CopyShapedFrames(
            float[] source,
            int readCursor,
            float[] destination,
            int destFrameOffset,
            int frameCount,
            int sourceChannels,
            int destinationChannels,
            float targetVolume,
            float targetPan
        )
        {
            float volume = _currentVolume;
            float pan = _currentPan;
            float alpha = _smoothingAlpha;
            int mask = _capacityMask;

            for (int frame = 0; frame < frameCount; ++frame)
            {
                volume += (targetVolume - volume) * alpha;
                if (Math.Abs(targetVolume - volume) <= SnapTolerance)
                {
                    volume = targetVolume;
                }

                pan += (targetPan - pan) * alpha;
                if (Math.Abs(targetPan - pan) <= SnapTolerance)
                {
                    pan = targetPan;
                }

                ComputePanGains(pan, out float leftPan, out float rightPan);

                int slot = (readCursor + frame) & mask;
                int srcIndex = slot * sourceChannels;
                int dstIndex = (destFrameOffset + frame) * destinationChannels;

                if (sourceChannels == 1)
                {
                    float mono = source[srcIndex] * volume;
                    if (destinationChannels == 1)
                    {
                        destination[dstIndex] = mono;
                    }
                    else
                    {
                        destination[dstIndex] = mono * leftPan;
                        destination[dstIndex + 1] = mono * rightPan;
                        for (int ch = 2; ch < destinationChannels; ++ch)
                        {
                            destination[dstIndex + ch] = 0f;
                        }
                    }
                }
                else
                {
                    float left = source[srcIndex] * volume * leftPan;
                    float right = source[srcIndex + 1] * volume * rightPan;
                    if (destinationChannels == 1)
                    {
                        destination[dstIndex] = 0.5f * (left + right);
                    }
                    else
                    {
                        destination[dstIndex] = left;
                        destination[dstIndex + 1] = right;
                        for (int ch = 2; ch < destinationChannels; ++ch)
                        {
                            destination[dstIndex + ch] = 0f;
                        }
                    }
                }
            }

            _currentVolume = volume;
            _currentPan = pan;
        }

        private RingSegment FindRetiredSegment()
        {
            foreach (RingSegment candidate in _segments)
            {
                if (!ReferenceEquals(candidate, _producerSegment) && Volatile.Read(ref candidate.Retired) != 0)
                {
                    return candidate;
                }
            }

            return null;
        }

        private int MeasureBufferedFrames()
        {
            RingSegment segment = Volatile.Read(ref _consumerSegment);
            int total = 0;
            int visited = 0;
            while (segment != null && visited < SegmentPoolSize)
            {
                RingSegment next = Volatile.Read(ref segment.NextSegment);
                int read = Volatile.Read(ref segment.ReadCursor);
                int write = Volatile.Read(ref segment.WriteCursor);
                int frames;
                if (next != null)
                {
                    int toCut = unchecked(segment.CutCursor - read);
                    int toWrite = unchecked(write - read);
                    frames = toCut < toWrite ? toCut : toWrite;
                }
                else
                {
                    frames = unchecked(write - read);
                }

                if (0 < frames)
                {
                    total += frames;
                }

                segment = next;
                ++visited;
            }

            return total;
        }

        private sealed class RingSegment
        {
            public readonly float[] Samples;
            public int ReadCursor;
            public int WriteCursor;
            public int CutCursor;
            public RingSegment NextSegment;
            public int Retired;

            public RingSegment(int sampleCapacity)
            {
                Samples = new float[sampleCapacity];
            }

            public void ResetForReuse()
            {
                ReadCursor = 0;
                WriteCursor = 0;
                CutCursor = 0;
                NextSegment = null;
                Retired = 0;
            }
        }
    }
}
