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
    /// and never allocate on either thread. Each segment carries its own immutable layout so <see cref="Close"/> or
    /// <see cref="TryOpen"/> never races with an in-flight <see cref="ReadBlock"/>. All cross-thread atomics use 32-bit
    /// values so 32-bit IL2CPP targets stay atomic without process-global locks.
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
        private const double OutputSmoothingSeconds = 0.005d;
        private const double SnapTolerance = 1e-5d;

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
        public int UnderrunCount
        {
            get
            {
                // Keep a late report from a previous device in its own pool.
                int count = 0;
                foreach (RingSegment segment in Volatile.Read(ref _segments))
                {
                    count = unchecked(count + Volatile.Read(ref segment.Underruns));
                }

                return count;
            }
        }

        internal int PlaybackVersion => Volatile.Read(ref _playbackVersion);

        /// <summary>Whether a flush has a free segment. The device only frees segments, so a flush right after this succeeds.</summary>
        internal bool CanFlush => _producerSegment != null && FindRetiredSegment() != null;

        private RingSegment[] _segments = Array.Empty<RingSegment>();
        private RingSegment _producerSegment;
        private RingSegment _consumerSegment;
        private RingSegment _readingSegment;
        private int _playbackVersion;
        private int _isOpen;
        private int _openGeneration;
        private int _consumerGeneration;
        private float _targetVolume = 1f;
        private float _targetPan;
        private double _currentVolume = 1d;
        private double _currentPan;
        private long _totalPushedFrames;

        internal static bool CanOpenVoice(int sampleRate, int channels, double targetLead, int chunkFrames)
        {
            double frames = Math.Ceiling(targetLead * sampleRate) - 1d + chunkFrames;
            return CanOpen(sampleRate, channels, frames);
        }

        private static bool CanOpen(int sampleRate, int channels, double requestedFrames)
        {
            return 0 < sampleRate && 1 <= channels && channels <= 2 && AudioMath.IsFinite(requestedFrames) && 1d <= requestedFrames && requestedFrames <= MaximumCapacityFrames;
        }

        private static int NextPowerOfTwo(int value)
        {
            int result = MinimumCapacityFrames;
            while (result < value && result < MaximumCapacityFrames)
            {
                result <<= 1;
            }

            return result;
        }

        private static void ComputePanGains(double pan, out double leftGain, out double rightGain)
        {
            // Linear balance preserving unity center (pan == 0 => 1, 1) so default output is bit-identical.
            leftGain = pan <= 0d ? 1d : 1d - pan;
            rightGain = 0d <= pan ? 1d : 1d + pan;
        }

        private static void CopyUnityFrames(RingSegment segment, int readCursor, float[] destination, int destFrameOffset, int frameCount)
        {
            int channels = segment.Channels;
            int startSlot = readCursor & segment.CapacityMask;
            int firstFrames = segment.CapacityFrames - startSlot;
            if (frameCount < firstFrames)
            {
                firstFrames = frameCount;
            }

            Array.Copy(segment.Samples, startSlot * channels, destination, destFrameOffset * channels, firstFrames * channels);
            int secondFrames = frameCount - firstFrames;
            if (0 < secondFrames)
            {
                Array.Copy(segment.Samples, 0, destination, (destFrameOffset + firstFrames) * channels, secondFrames * channels);
            }
        }

        /// <summary>Opens the ring sink for <paramref name="sampleRate"/> and <paramref name="channels"/>, pre-allocating its segment pool.</summary>
        public bool TryOpen(int sampleRate, int channels, double capacitySeconds = DefaultCapacitySeconds)
        {
            return Open(sampleRate, channels, Math.Ceiling(sampleRate * capacitySeconds), preserveOutput: false);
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

            int free = segment.CapacityFrames - used;
            if (free < frameCount)
            {
                bufferedSeconds = MeasureBufferedFrames() / (double)SampleRate;
                return false;
            }

            int channels = segment.Channels;
            int startSlot = write & segment.CapacityMask;
            int firstFrames = segment.CapacityFrames - startSlot;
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
        /// Enforces the <paramref name="keepSeconds"/> horizon across the entire queued segment chain from the playback
        /// cursor and switches future pushes to a retired segment so the audio thread stitches gaplessly with zero
        /// memory races.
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

            double keepFramesDouble = Math.Ceiling(keepSeconds * SampleRate);
            int remainingKeep;
            if (!AudioMath.IsFinite(keepFramesDouble) || int.MaxValue <= keepFramesDouble)
            {
                remainingKeep = int.MaxValue;
            }
            else if (keepFramesDouble <= 0d)
            {
                remainingKeep = 0;
            }
            else
            {
                remainingKeep = (int)keepFramesDouble;
            }

            // Only this producer changes links, so the snapshot reaches the same tail even as the reader advances.
            int totalDiscarded = 0;
            RingSegment cursor = Volatile.Read(ref _consumerSegment);
            for (int visited = 0; cursor != null && visited < SegmentPoolSize; ++visited)
            {
                RingSegment following = Volatile.Read(ref cursor.NextSegment);
                int read = Volatile.Read(ref cursor.ReadCursor);
                int available = cursor.AvailableFrames(read, following);
                int keep = available < remainingKeep ? available : remainingKeep;
                if (following == null || keep < available)
                {
                    Volatile.Write(ref cursor.CutCursor, unchecked(read + keep));
                }

                remainingKeep -= keep;
                totalDiscarded += available - keep;
                cursor = following;
            }

            _totalPushedFrames = totalDiscarded <= _totalPushedFrames ? _totalPushedFrames - totalDiscarded : 0L;

            next.ResetForReuse();
            Volatile.Write(ref current.NextSegment, next);
            _producerSegment = next;

            keptEndFrame = _totalPushedFrames;
            return true;
        }

        /// <summary>Clears the queue immediately, even if there is no callback between stops.</summary>
        public void Stop()
        {
            if (!IsOpen)
            {
                return;
            }

            // Detach the chain before checking the reader. Only its claimed segment can still be in use.
            DetachQueue();
            RingSegment reading = Volatile.Read(ref _readingSegment);
            foreach (RingSegment segment in _segments)
            {
                Volatile.Write(ref segment.Retired, 1);
            }

            RingSegment fresh = ReferenceEquals(reading, _segments[0]) ? _segments[1] : _segments[0];
            fresh.ResetForReuse();
            _producerSegment = fresh;
            _totalPushedFrames = 0L;
            Volatile.Write(ref _consumerSegment, fresh);
        }

        /// <summary>Closes the sink and releases its segment references without mutating in-flight segment layouts.</summary>
        public void Close()
        {
            Volatile.Write(ref _isOpen, 0);
            DetachQueue();
            Volatile.Write(ref _segments, Array.Empty<RingSegment>());
            _producerSegment = null;
            SampleRate = 0;
            Channels = 0;
            CapacityFrames = 0;
            _totalPushedFrames = 0L;
        }

        /// <summary>
        /// Reads <paramref name="frameCount"/> interleaved frames into <paramref name="destination"/> on the audio
        /// thread without allocating, locking, or logging. Zero-fills any shortfall. Stopping during a
        /// read can leave part of that block silent without recording an underrun.
        /// </summary>
        /// <returns>The number of frames supplied from queued audio (less than <paramref name="frameCount"/> on underrun).</returns>
        public int ReadBlock(float[] destination, int frameCount, int destinationChannels)
        {
            return ReadBlock(destination, frameCount, destinationChannels, PlaybackVersion);
        }

        internal int ReadBlock(float[] destination, int frameCount, int destinationChannels, int version)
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
            if (segment == null || !TryClaim(segment, version))
            {
                Volatile.Write(ref _readingSegment, null);
                Array.Clear(destination, 0, frameCount * destinationChannels);
                return 0;
            }

            if (_consumerGeneration != segment.Generation)
            {
                _consumerGeneration = segment.Generation;
                _currentVolume = Volatile.Read(ref _targetVolume);
                _currentPan = Volatile.Read(ref _targetPan);
            }

            float targetVolume = Volatile.Read(ref _targetVolume);
            float targetPan = Volatile.Read(ref _targetPan);
            bool unityPassThrough = destinationChannels == segment.Channels && targetVolume == 1f && _currentVolume == 1d && targetPan == 0f && _currentPan == 0d;

            int writtenFrames = 0;
            while (writtenFrames < frameCount)
            {
                RingSegment next = Volatile.Read(ref segment.NextSegment);
                int read = segment.ReadCursor;
                int available = segment.AvailableFrames(read, next);
                if (0 < available)
                {
                    int needed = frameCount - writtenFrames;
                    int take = available < needed ? available : needed;
                    if (unityPassThrough && destinationChannels == segment.Channels)
                    {
                        CopyUnityFrames(segment, read, destination, writtenFrames, take);
                    }
                    else if (segment.Channels == 2 && destinationChannels == 2)
                    {
                        CopyShapedStereoFrames(segment, read, destination, writtenFrames, take, targetVolume, targetPan);
                    }
                    else
                    {
                        CopyShapedFrames(segment, read, destination, writtenFrames, take, destinationChannels, targetVolume, targetPan);
                    }

                    read = unchecked(read + take);
                    Volatile.Write(ref segment.ReadCursor, read);
                    writtenFrames += take;
                }

                if (next != null && unchecked(Volatile.Read(ref segment.CutCursor) - read) <= 0)
                {
                    RingSegment previous = segment;
                    RingSegment observed = Interlocked.CompareExchange(ref _consumerSegment, next, previous);
                    if (!ReferenceEquals(observed, previous))
                    {
                        break;
                    }

                    Volatile.Write(ref previous.Retired, 1);
                    segment = next;
                    if (writtenFrames == frameCount || !TryClaim(segment, version))
                    {
                        break;
                    }

                    continue;
                }

                if (available <= 0)
                {
                    break;
                }
            }

            Volatile.Write(ref _readingSegment, null);
            if (writtenFrames < frameCount)
            {
                Array.Clear(destination, writtenFrames * destinationChannels, (frameCount - writtenFrames) * destinationChannels);
                if (ReferenceEquals(segment, Volatile.Read(ref _consumerSegment)) && version == Volatile.Read(ref _playbackVersion))
                {
                    Interlocked.Increment(ref segment.Underruns);
                }
            }

            return writtenFrames;
        }

        internal bool TryOpenVoice(int sampleRate, int channels, double targetLead, int chunkFrames, bool preserveOutput = false)
        {
            // The pump can push a whole chunk as soon as the lead falls short by even one frame.
            double frames = Math.Ceiling(targetLead * sampleRate) - 1d + chunkFrames;
            return Open(sampleRate, channels, frames, preserveOutput);
        }

        internal void ResetOutput()
        {
            Volatile.Write(ref _targetVolume, 1f);
            Volatile.Write(ref _targetPan, 0f);
        }

        internal void SuspendPlayback()
        {
            // Invalidates a callback that checked playback before a busy stop or device change.
            _ = Interlocked.Increment(ref _playbackVersion);
        }

        private bool Open(int sampleRate, int channels, double requestedFrames, bool preserveOutput)
        {
            Close();
            if (!CanOpen(sampleRate, channels, requestedFrames))
            {
                return false;
            }

            int capacityFrames = NextPowerOfTwo(AudioMath.TruncateToInt(requestedFrames, 1, MaximumCapacityFrames));
            double smoothingAlpha = AudioMath.OnePoleCoefficientDouble(OutputSmoothingSeconds, sampleRate);
            int generation = unchecked(_openGeneration + 1);
            _openGeneration = generation;

            RingSegment[] segments = new RingSegment[SegmentPoolSize];
            for (int index = 0; index < SegmentPoolSize; ++index)
            {
                segments[index] = new RingSegment(capacityFrames, channels, smoothingAlpha, generation);
                segments[index].Retired = index == 0 ? 0 : 1;
            }

            Volatile.Write(ref _segments, segments);
            _producerSegment = segments[0];
            Volatile.Write(ref _consumerSegment, segments[0]);
            SampleRate = sampleRate;
            Channels = channels;
            CapacityFrames = capacityFrames;
            // The consumer reads these targets on the first frame of a new generation.
            if (!preserveOutput)
            {
                ResetOutput();
            }

            _totalPushedFrames = 0L;
            Volatile.Write(ref _isOpen, 1);
            return true;
        }

        private void CopyShapedStereoFrames(RingSegment segment, int readCursor, float[] destination, int destFrameOffset, int frameCount, float targetVolume, float targetPan)
        {
            float[] source = segment.Samples;
            int mask = segment.CapacityMask;
            double alpha = segment.SmoothingAlpha;
            double volume = _currentVolume;
            double pan = _currentPan;
            double targetVolumeDouble = targetVolume;
            double targetPanDouble = targetPan;
            int dstIndex = destFrameOffset * 2;

            for (int frame = 0; frame < frameCount; ++frame)
            {
                volume += (targetVolumeDouble - volume) * alpha;
                if (Math.Abs(targetVolumeDouble - volume) <= SnapTolerance)
                {
                    volume = targetVolumeDouble;
                }

                pan += (targetPanDouble - pan) * alpha;
                if (Math.Abs(targetPanDouble - pan) <= SnapTolerance)
                {
                    pan = targetPanDouble;
                }

                double leftPan = pan <= 0d ? 1d : 1d - pan;
                double rightPan = 0d <= pan ? 1d : 1d + pan;
                float leftGain = (float)(volume * leftPan);
                float rightGain = (float)(volume * rightPan);
                int srcIndex = ((readCursor + frame) & mask) * 2;
                destination[dstIndex] = source[srcIndex] * leftGain;
                destination[dstIndex + 1] = source[srcIndex + 1] * rightGain;
                dstIndex += 2;
            }

            _currentVolume = volume;
            _currentPan = pan;
        }

        private void CopyShapedFrames(
            RingSegment segment,
            int readCursor,
            float[] destination,
            int destFrameOffset,
            int frameCount,
            int destinationChannels,
            float targetVolume,
            float targetPan
        )
        {
            float[] source = segment.Samples;
            int sourceChannels = segment.Channels;
            int mask = segment.CapacityMask;
            double alpha = segment.SmoothingAlpha;
            double volume = _currentVolume;
            double pan = _currentPan;
            double targetVolumeDouble = targetVolume;
            double targetPanDouble = targetPan;

            for (int frame = 0; frame < frameCount; ++frame)
            {
                volume += (targetVolumeDouble - volume) * alpha;
                if (Math.Abs(targetVolumeDouble - volume) <= SnapTolerance)
                {
                    volume = targetVolumeDouble;
                }

                pan += (targetPanDouble - pan) * alpha;
                if (Math.Abs(targetPanDouble - pan) <= SnapTolerance)
                {
                    pan = targetPanDouble;
                }

                ComputePanGains(pan, out double leftPan, out double rightPan);
                float leftGain = (float)(volume * leftPan);
                float rightGain = (float)(volume * rightPan);

                int slot = (readCursor + frame) & mask;
                int srcIndex = slot * sourceChannels;
                int dstIndex = (destFrameOffset + frame) * destinationChannels;

                if (sourceChannels == 1)
                {
                    float monoSource = source[srcIndex];
                    if (destinationChannels == 1)
                    {
                        destination[dstIndex] = monoSource * (float)volume;
                    }
                    else
                    {
                        destination[dstIndex] = monoSource * leftGain;
                        destination[dstIndex + 1] = monoSource * rightGain;
                        for (int ch = 2; ch < destinationChannels; ++ch)
                        {
                            destination[dstIndex + ch] = 0f;
                        }
                    }
                }
                else
                {
                    float left = source[srcIndex] * leftGain;
                    float right = source[srcIndex + 1] * rightGain;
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

        private void DetachQueue()
        {
            Interlocked.Exchange(ref _consumerSegment, null);
            Volatile.Write(ref _playbackVersion, unchecked(_playbackVersion + 1));
        }

        private bool TryClaim(RingSegment segment, int version)
        {
            // Announce the read before checking the cursor. The version catches Stop reusing the same segment.
            Interlocked.Exchange(ref _readingSegment, segment);
            return ReferenceEquals(segment, Volatile.Read(ref _consumerSegment)) && version == Volatile.Read(ref _playbackVersion);
        }

        private RingSegment FindRetiredSegment()
        {
            foreach (RingSegment candidate in _segments)
            {
                if (Volatile.Read(ref candidate.Retired) != 0 && !ReferenceEquals(candidate, Volatile.Read(ref _readingSegment)))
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
                total += segment.AvailableFrames(Volatile.Read(ref segment.ReadCursor), next);
                segment = next;
                ++visited;
            }

            return total;
        }

        private sealed class RingSegment
        {
            public readonly float[] Samples;
            public readonly int CapacityFrames;
            public readonly int CapacityMask;
            public readonly int Channels;
            public readonly double SmoothingAlpha;
            public readonly int Generation;
            public int ReadCursor;
            public int WriteCursor;
            public int CutCursor;
            public RingSegment NextSegment;
            public int Retired;
            public int Underruns;

            public RingSegment(int capacityFrames, int channels, double smoothingAlpha, int generation)
            {
                CapacityFrames = capacityFrames;
                CapacityMask = capacityFrames - 1;
                Channels = channels;
                SmoothingAlpha = smoothingAlpha;
                Generation = generation;
                Samples = new float[capacityFrames * channels];
            }

            public int AvailableFrames(int read, RingSegment next)
            {
                // A link publishes the cut. A concurrent copy can already have passed that cursor.
                int end = next == null ? Volatile.Read(ref WriteCursor) : Volatile.Read(ref CutCursor);
                int count = unchecked(end - read);
                return count < 0 ? 0 : count;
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
