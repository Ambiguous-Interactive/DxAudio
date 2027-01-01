namespace WallstopStudios.DxAudio
{
    using System;
    using System.Diagnostics;

    /// <summary>
    /// Budgeted render-ahead pump for live audio streams: tops up an <see cref="ILiveAudioSink"/> until its target
    /// lead is restored or the per-frame CPU budget is spent, without allocating on the hot path.
    /// </summary>
    /// <remarks>Prepare and reset between calls. A nested pump or flush leaves the active buffer and counters intact.</remarks>
    public sealed class LiveAudioPump
    {
        /// <summary>Minimum chunk length in sample frames.</summary>
        public const int MinimumChunkFrames = 64;

        /// <summary>Maximum chunk length in sample frames.</summary>
        public const int MaximumChunkFrames = 4096;

        /// <summary>Default chunk length in sample frames (~11.6 ms at 44.1 kHz).</summary>
        public const int DefaultChunkFrames = 512;

        /// <summary>Minimum allowed target lead in seconds.</summary>
        public const double MinimumLeadSeconds = 0.010d;

        /// <summary>Default fill-until target lead in seconds (peaks near 111.6 ms with default chunks, under 150 ms).</summary>
        public const double DefaultTargetLeadSeconds = 0.100d;

        /// <summary>Maximum steady-state lead accepted by the W1 live-control latency contract, in seconds.</summary>
        public const double MaximumLeadSeconds = 0.150d;

        /// <summary>Hard upper ceiling accepted by <see cref="TryPrepare"/> for custom lead experiments.</summary>
        public const double MaximumPreparedLeadSeconds = 0.500d;

        /// <summary>Default CPU time budget per pump call that tops up a stream, in milliseconds.</summary>
        public const double DefaultFrameBudgetMilliseconds = 4.0d;

        /// <summary>Minimum keep window when flushing queued chunks on a parameter change, in seconds.</summary>
        public const double MinimumFlushKeepSeconds = 0.008d;

        /// <summary>Default keep window on a parameter change so new audio arrives within two 60 fps frames.</summary>
        public const double DefaultFlushKeepSeconds = 0.015d;

        // The end of the keep window, where a flush crossfades to the point that the graph has reached.
        private const double SpliceSeconds = 0.005d;

        /// <summary>Whether <see cref="TryPrepare"/> accepted a layout and allocated the reusable chunk buffer.</summary>
        public bool IsPrepared { get; private set; }

        /// <summary>Prepared sample rate in hertz; zero until prepared.</summary>
        public int SampleRate { get; private set; }

        /// <summary>Prepared interleaved channel count; zero until prepared.</summary>
        public int Channels { get; private set; }

        /// <summary>Prepared chunk length in frames; zero until prepared.</summary>
        public int ChunkFrames { get; private set; }

        /// <summary>Prepared fill-until lead target in seconds; steady-state lead reaches up to one chunk above this.</summary>
        public double TargetLeadSeconds { get; private set; }

        /// <summary>
        /// Prepared CPU budget per frame in milliseconds. It stops a pump that started with at least half of
        /// <see cref="TargetLeadSeconds"/> queued. A pump that started with less keeps filling past it, up to its chunk cap.
        /// </summary>
        public double FrameBudgetMilliseconds { get; private set; }

        /// <summary>Prepared keep window for parameter flushes, in seconds.</summary>
        public double FlushKeepSeconds { get; private set; }

        /// <summary>Total frames queued on the sink since preparation or the last reset.</summary>
        public long FrameCursor { get; private set; }

        /// <summary>Total chunks pushed since preparation or the last reset.</summary>
        public long ChunksPushed { get; private set; }

        /// <summary>Number of flush-ahead parameter updates issued since preparation or the last reset.</summary>
        public int FlushCount { get; private set; }

        /// <summary>Most recent buffered lead reported by the sink, in seconds.</summary>
        public double LastBufferedSeconds { get; private set; }

        /// <summary>Highest buffered lead observed since preparation or the last reset, in seconds.</summary>
        public double PeakBufferedSeconds { get; private set; }

        /// <summary>Wall time spent in the last <see cref="Pump(ILiveAudioProducer, ILiveAudioSink)"/> call, in ms.</summary>
        public double LastPumpMilliseconds { get; private set; }

        /// <summary>Peak wall time spent in any pump call since preparation or the last reset, in ms.</summary>
        public double PeakPumpMilliseconds { get; private set; }

        private float[] _chunkBuffer = Array.Empty<float>();

        // A ring with the newest frames that went to the sink, at their frame cursors.
        private float[] _queue = Array.Empty<float>();
        private float[] _splice = Array.Empty<float>();
        private int _queueFrames;
        private int _spliceFrames;
        private int _maxChunksPerPump;
        private bool _pumping;

        /// <summary>Validates the stream layout and allocates the single reusable chunk buffer.</summary>
        public bool TryPrepare(
            int sampleRate,
            int channels,
            int chunkFrames = DefaultChunkFrames,
            double targetLeadSeconds = DefaultTargetLeadSeconds,
            double frameBudgetMilliseconds = DefaultFrameBudgetMilliseconds,
            double flushKeepSeconds = DefaultFlushKeepSeconds
        )
        {
            if (_pumping)
            {
                return false;
            }

            Invalidate();
            if (sampleRate <= 0 || channels < 1 || 2 < channels)
            {
                return false;
            }

            if (chunkFrames < MinimumChunkFrames || MaximumChunkFrames < chunkFrames)
            {
                return false;
            }

            if (!AudioMath.IsFinite(targetLeadSeconds) || targetLeadSeconds < MinimumLeadSeconds || MaximumPreparedLeadSeconds < targetLeadSeconds)
            {
                return false;
            }

            if (!AudioMath.IsFinite(frameBudgetMilliseconds) || frameBudgetMilliseconds <= 0d)
            {
                return false;
            }

            if (!AudioMath.IsFinite(flushKeepSeconds) || flushKeepSeconds < MinimumFlushKeepSeconds || targetLeadSeconds <= flushKeepSeconds)
            {
                return false;
            }

            double chunkSeconds = chunkFrames / (double)sampleRate;
            _maxChunksPerPump = AudioMath.CeilingToInt(targetLeadSeconds / chunkSeconds, 0, int.MaxValue - 2) + 2;
            _queueFrames = AudioMath.CeilingToInt(targetLeadSeconds * sampleRate, 1, NativeLiveAudioRingSink.MaximumCapacityFrames) + chunkFrames;
            _spliceFrames = AudioMath.TruncateToInt(SpliceSeconds * sampleRate, 0, _queueFrames);
            _queue = new float[_queueFrames * channels];
            _splice = new float[_spliceFrames * channels];
            _chunkBuffer = new float[chunkFrames * channels];
            SampleRate = sampleRate;
            Channels = channels;
            ChunkFrames = chunkFrames;
            TargetLeadSeconds = targetLeadSeconds;
            FrameBudgetMilliseconds = frameBudgetMilliseconds;
            FlushKeepSeconds = flushKeepSeconds;
            IsPrepared = true;
            return true;
        }

        /// <summary>
        /// Renders and pushes chunks until <paramref name="sink"/> reaches <see cref="TargetLeadSeconds"/> or the per-pump
        /// chunk cap, or until <see cref="FrameBudgetMilliseconds"/> elapses in a pump that started with at least half the
        /// target queued. Allocates zero bytes once prepared.
        /// </summary>
        public int Pump(ILiveAudioProducer producer, ILiveAudioSink sink)
        {
            return Pump(producer, sink, null);
        }

        /// <summary>
        /// Flushes future chunks beyond <see cref="FlushKeepSeconds"/>, rewinds <see cref="FrameCursor"/> to the
        /// exact kept sample boundary, and immediately refills the sink with freshly rendered chunks.
        /// </summary>
        /// <remarks>
        /// A <see cref="DspLiveGraphProducer"/> cannot go back to that boundary, because its new audio follows the end of the old
        /// queue. The last 5 ms of the keep window crossfade to it, so the cut does not click. A trigger or a gate starts after
        /// them, and so does a level that changes together with it.
        /// </remarks>
        public bool TryNotifyParameterChanged(ILiveAudioProducer producer, ILiveAudioSink sink)
        {
            return TryNotifyParameterChanged(producer, sink, null);
        }

        /// <summary>Clamps a finite linear gain to [0, 1] and applies it on <paramref name="sink"/>.</summary>
        public bool TrySetVolume(ILiveAudioSink sink, float volume)
        {
            if (sink == null || !sink.IsOpen || !AudioMath.IsFinite(volume))
            {
                return false;
            }

            return sink.TrySetVolume(AudioMath.Clamp01(volume));
        }

        /// <summary>Clamps a finite stereo pan to [-1, 1] and applies it on <paramref name="sink"/>.</summary>
        public bool TrySetPan(ILiveAudioSink sink, float pan)
        {
            if (sink == null || !sink.IsOpen || !AudioMath.IsFinite(pan))
            {
                return false;
            }

            return sink.TrySetPan(AudioMath.Clamp(pan, -1f, 1f));
        }

        /// <summary>Clears the chunk buffer and resets stream counters while preserving the prepared layout.</summary>
        public void Reset()
        {
            if (_pumping)
            {
                return;
            }

            int length = _chunkBuffer.Length;
            if (0 < length)
            {
                Array.Clear(_chunkBuffer, 0, length);
            }

            FrameCursor = 0L;
            ChunksPushed = 0L;
            FlushCount = 0;
            LastBufferedSeconds = 0d;
            PeakBufferedSeconds = 0d;
            LastPumpMilliseconds = 0d;
            PeakPumpMilliseconds = 0d;
        }

        /// <summary>Clears the queued audio ring and resets <see cref="FrameCursor"/> while keeping cumulative counters.</summary>
        internal void ResetQueue()
        {
            if (_pumping)
            {
                return;
            }

            int chunkLength = _chunkBuffer.Length;
            if (0 < chunkLength)
            {
                Array.Clear(_chunkBuffer, 0, chunkLength);
            }

            int queueLength = _queue.Length;
            if (0 < queueLength)
            {
                Array.Clear(_queue, 0, queueLength);
            }

            FrameCursor = 0L;
            LastBufferedSeconds = 0d;
        }

        internal int Pump(ILiveAudioProducer producer, ILiveAudioSink sink, Func<double> readElapsedMilliseconds)
        {
            return TryPump(producer, sink, readElapsedMilliseconds, false, out int pushed) ? pushed : 0;
        }

        internal bool TryNotifyParameterChanged(ILiveAudioProducer producer, ILiveAudioSink sink, Func<double> readElapsedMilliseconds)
        {
            return TryPump(producer, sink, readElapsedMilliseconds, true, out _);
        }

        private bool TryPump(ILiveAudioProducer producer, ILiveAudioSink sink, Func<double> readElapsedMilliseconds, bool flush, out int pushed)
        {
            if (_pumping)
            {
                pushed = 0;
                return false;
            }

            _pumping = true;
            try
            {
                DspLiveGraphProducer graph = producer as DspLiveGraphProducer;
                if (!IsCompatible(producer, sink) || (graph != null && (!graph.IsPrepared || !graph.Renderer.CanResumePlayback())))
                {
                    pushed = 0;
                    return false;
                }

                long startTimestamp = readElapsedMilliseconds == null ? Stopwatch.GetTimestamp() : 0L;
                bool rendered = false;
                if (flush)
                {
                    double keepSeconds = FlushKeepSeconds;
                    bool hit = false;
                    if (graph != null)
                    {
                        keepSeconds -= _spliceFrames / (double)SampleRate;
                        if (sink is NativeLiveAudioRingSink ring)
                        {
                            // A graph cannot render the same frames again, so ask first.
                            if (!ring.CanFlush)
                            {
                                pushed = 0;
                                return false;
                            }

                            // Render before the cut, so that a device that reads meanwhile still finds the whole queue.
                            hit = RenderChunk(graph);
                            rendered = true;
                        }
                    }

                    if (!sink.TryFlushAfter(keepSeconds, out long keptEndFrame))
                    {
                        pushed = 0;
                        return false;
                    }

                    long queueEnd = FrameCursor;
                    FrameCursor = keptEndFrame < 0L ? 0L : keptEndFrame;
                    ++FlushCount;
                    if (!IsCompatible(producer, sink))
                    {
                        pushed = 0;
                        return true;
                    }

                    if (graph != null && FrameCursor < queueEnd)
                    {
                        hit = rendered ? hit : RenderChunk(graph);
                        rendered = true;
                        Splice(sink, queueEnd, hit);
                    }
                }

                pushed = PumpCore(producer, sink, readElapsedMilliseconds, startTimestamp, rendered);
                return true;
            }
            finally
            {
                _pumping = false;
            }
        }

        /// <summary>Renders the next chunk. Returns whether a trigger or a gate of a graph starts in it.</summary>
        private bool RenderChunk(ILiveAudioProducer producer)
        {
            producer.Render(_chunkBuffer, ChunkFrames, Channels, FrameCursor);
            return producer is DspLiveGraphProducer graph && graph.Renderer.TakeHit();
        }

        /// <summary>Joins the audio before the cut to the chunk that the graph just rendered.</summary>
        private void Splice(ILiveAudioSink sink, long queueEnd, bool hit)
        {
            int frames = (int)Math.Min(queueEnd - FrameCursor, _spliceFrames);
            if (hit)
            {
                // Fade to the end of the old queue instead, so that the attack of the hit after it stays sharp.
                int start = (int)((queueEnd - frames) % _queueFrames);
                int first = Math.Min(frames, _queueFrames - start);
                Array.Copy(_queue, start * Channels, _splice, 0, first * Channels);
                Array.Copy(_queue, 0, _splice, first * Channels, (frames - first) * Channels);
                CrossfadeInto(_splice, frames);
                if (sink.TryPush(_splice, frames, out _))
                {
                    Remember(_splice, frames);
                    return;
                }
            }

            CrossfadeInto(_chunkBuffer, Math.Min(frames, ChunkFrames));
        }

        /// <summary>Fades the first frames of <paramref name="next"/> in over the old audio at the cursor.</summary>
        private void CrossfadeInto(float[] next, int frames)
        {
            int channels = Channels;
            int cut = (int)(FrameCursor % _queueFrames);
            for (int frame = 0; frame < frames; ++frame)
            {
                float share = (frame + 1f) / (frames + 1f);
                int from = ((cut + frame) % _queueFrames) * channels;
                int to = frame * channels;
                for (int channel = 0; channel < channels; ++channel)
                {
                    float old = _queue[from + channel];
                    next[to + channel] = old + ((next[to + channel] - old) * share);
                }
            }
        }

        /// <summary>Keeps the frames that the sink took, and moves the cursor past them.</summary>
        private void Remember(float[] pushed, int frames)
        {
            int start = (int)(FrameCursor % _queueFrames);
            int first = Math.Min(frames, _queueFrames - start);
            Array.Copy(pushed, 0, _queue, start * Channels, first * Channels);
            Array.Copy(pushed, first * Channels, _queue, 0, (frames - first) * Channels);
            FrameCursor += frames;
        }

        // The first chunk can be rendered already. It goes to the sink whatever is queued, because the graph has moved past it.
        private int PumpCore(ILiveAudioProducer producer, ILiveAudioSink sink, Func<double> readElapsedMilliseconds, long startTimestamp, bool rendered)
        {
            double buffered = sink.BufferedSeconds;
            if (!AudioMath.IsFinite(buffered) || buffered < 0d)
            {
                return 0;
            }

            int pushed = 0;
            double elapsedMs = 0d;
            bool failedPush = false;
            // A start, an underrun or a flush leaves the stream thin, and one slow frame would empty it (#502).
            bool topUp = TargetLeadSeconds * 0.5d <= buffered;
            while ((rendered || buffered < TargetLeadSeconds) && pushed < _maxChunksPerPump)
            {
                if (topUp && 0 < pushed && FrameBudgetMilliseconds <= elapsedMs)
                {
                    break;
                }

                if (!rendered)
                {
                    _ = RenderChunk(producer);
                }

                rendered = false;
                if (!sink.TryPush(_chunkBuffer, ChunkFrames, out double nextBuffered))
                {
                    failedPush = true;
                    break;
                }

                Remember(_chunkBuffer, ChunkFrames);
                ++ChunksPushed;
                ++pushed;
                elapsedMs = readElapsedMilliseconds == null ? AudioMath.ElapsedMilliseconds(startTimestamp) : readElapsedMilliseconds();
                if (!AudioMath.IsFinite(nextBuffered) || nextBuffered < 0d)
                {
                    break;
                }

                buffered = nextBuffered;
            }

            if (pushed == 0 || failedPush)
            {
                elapsedMs = readElapsedMilliseconds == null ? AudioMath.ElapsedMilliseconds(startTimestamp) : readElapsedMilliseconds();
            }

            LastBufferedSeconds = buffered;
            if (PeakBufferedSeconds < buffered)
            {
                PeakBufferedSeconds = buffered;
            }

            LastPumpMilliseconds = elapsedMs;
            if (PeakPumpMilliseconds < elapsedMs)
            {
                PeakPumpMilliseconds = elapsedMs;
            }

            return pushed;
        }

        private bool IsCompatible(ILiveAudioProducer producer, ILiveAudioSink sink)
        {
            return IsPrepared
                && producer != null
                && producer is not DspLiveGraphProducer { IsBusy: true }
                && sink != null
                && sink.IsOpen
                && sink.SampleRate == SampleRate
                && sink.Channels == Channels;
        }

        private void Invalidate()
        {
            IsPrepared = false;
            SampleRate = 0;
            Channels = 0;
            ChunkFrames = 0;
            TargetLeadSeconds = 0d;
            FrameBudgetMilliseconds = 0d;
            FlushKeepSeconds = 0d;
            _maxChunksPerPump = 0;
            _queueFrames = 0;
            _spliceFrames = 0;
            _queue = Array.Empty<float>();
            _splice = Array.Empty<float>();
            _chunkBuffer = Array.Empty<float>();
            Reset();
        }
    }
}
