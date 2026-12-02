namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>
    /// Sample-accurate control-rate clock source that emits a 0/1 gate stream driven strictly by a sample counter,
    /// guaranteeing identical tick sample indices across all block sizes.
    /// </summary>
    public sealed class DspClock : DspSource
    {
        public const float MinimumBpm = 1f;
        public const float MaximumBpm = 600f;
        public const float DefaultBpm = 120f;
        public const float MinimumSecondsPerPulse = 0f;
        public const float MaximumSecondsPerPulse = 60f;
        public const int MinimumDivision = 1;
        public const int MaximumDivision = 32;
        public const int DefaultDivision = 4;
        public const float MinimumPulseWidth = 0.01f;
        public const float MaximumPulseWidth = 0.99f;
        public const float DefaultPulseWidth = 0.5f;

        public override string DisplayName => "Clock";

        public override DspPortKind OutputKind => DspPortKind.Control;

        /// <summary>Tempo in beats per minute, clamped to [<see cref="MinimumBpm"/>, <see cref="MaximumBpm"/>].</summary>
        public float Bpm
        {
            get => _bpm;
            set => _bpm = AudioMath.ClampFinite(value, MinimumBpm, MaximumBpm, DefaultBpm);
        }

        /// <summary>Optional fixed interval in seconds per pulse; zero derives the interval from <see cref="Bpm"/> and <see cref="Division"/>.</summary>
        public float SecondsPerPulse
        {
            get => _secondsPerPulse;
            set => _secondsPerPulse = AudioMath.ClampFinite(value, MinimumSecondsPerPulse, MaximumSecondsPerPulse, 0f);
        }

        /// <summary>Pulses per beat (1, 2, 4, 8, 16, or 32), snapped to the nearest power of two.</summary>
        public int Division
        {
            get => _division;
            set => _division = SnapDivision(value);
        }

        /// <summary>Gate high duration as a fraction of the tick interval, clamped to [<see cref="MinimumPulseWidth"/>, <see cref="MaximumPulseWidth"/>].</summary>
        public float PulseWidth
        {
            get => _pulseWidth;
            set => _pulseWidth = AudioMath.ClampFinite(value, MinimumPulseWidth, MaximumPulseWidth, DefaultPulseWidth);
        }

        /// <summary>Total frames processed since the last <see cref="Reset"/>.</summary>
        public long SampleCounter => _sampleCounter;

        /// <summary>Total ticks emitted since the last <see cref="Reset"/>.</summary>
        public long TickCount => _tickCount;

        /// <summary>Current beat index derived from emitted ticks and <see cref="Division"/>.</summary>
        public float Beat => _beat;

        /// <summary>Whether the gate was high on the most recently rendered frame.</summary>
        public bool IsGateHigh => _isGateHigh;

        private float _bpm = DefaultBpm;
        private float _secondsPerPulse;
        private int _division = DefaultDivision;
        private float _pulseWidth = DefaultPulseWidth;
        private int _sampleRate;
        private int _channels;
        private long _sampleCounter;
        private double _nextTickSample;
        private long _currentTickStart = -1L;
        private long _currentTickEnd = -1L;
        private long _tickCount;
        private float _beat;
        private bool _isGateHigh;

        public DspClock()
        {
            RegisterParameter(
                new DspParameterDescriptor("bpm", "BPM", MinimumBpm, MaximumBpm, DefaultBpm, DspParameterUnit.None, DspPortKind.Control),
                () => _bpm,
                value => Bpm = value
            );
            RegisterParameter(
                new DspParameterDescriptor(
                    "secondsPerPulse",
                    "Seconds Per Pulse",
                    MinimumSecondsPerPulse,
                    MaximumSecondsPerPulse,
                    0f,
                    DspParameterUnit.Seconds,
                    DspPortKind.Control
                ),
                () => _secondsPerPulse,
                value => SecondsPerPulse = value
            );
            RegisterParameter(
                new DspParameterDescriptor("division", "Division", MinimumDivision, MaximumDivision, DefaultDivision, DspParameterUnit.None, DspPortKind.Control),
                () => _division,
                value => Division = (int)Math.Round(AudioMath.ClampFinite(value, MinimumDivision, MaximumDivision, DefaultDivision))
            );
            RegisterParameter(
                new DspParameterDescriptor("pulseWidth", "Pulse Width", MinimumPulseWidth, MaximumPulseWidth, DefaultPulseWidth, DspParameterUnit.None, DspPortKind.Control),
                () => _pulseWidth,
                value => PulseWidth = value
            );
        }

        /// <summary>Snaps <paramref name="division"/> to the nearest power of two in [<see cref="MinimumDivision"/>, <see cref="MaximumDivision"/>].</summary>
        public static int SnapDivision(int division)
        {
            if (division <= 1)
            {
                return 1;
            }

            if (MaximumDivision <= division)
            {
                return MaximumDivision;
            }

            int best = 1;
            int bestDistance = Math.Abs(division - 1);
            for (int candidate = 2; candidate <= MaximumDivision; candidate <<= 1)
            {
                int distance = Math.Abs(division - candidate);
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    best = candidate;
                }
            }

            return best;
        }

        public override void Reset()
        {
            _sampleCounter = 0L;
            _nextTickSample = 0d;
            _currentTickStart = -1L;
            _currentTickEnd = -1L;
            _tickCount = 0L;
            _beat = 0f;
            _isGateHigh = false;
        }

        public override void Process(float[] buffer, int offset, int count, int channels)
        {
            if (buffer == null || _sampleRate <= 0 || channels <= 0 || channels != _channels || offset < 0 || count <= 0 || count % channels != 0 || buffer.Length - count < offset)
            {
                return;
            }

            int frames = count / channels;
            double intervalSamples = ComputeIntervalSamples();

            for (int frame = 0; frame < frames; ++frame)
            {
                long scheduledSample = (long)Math.Round(_nextTickSample);
                if (scheduledSample <= _sampleCounter)
                {
                    _currentTickStart = _sampleCounter;
                    _nextTickSample += intervalSamples;
                    long nextStart = (long)Math.Round(_nextTickSample);
                    long span = nextStart - _currentTickStart;
                    if (span < 1L)
                    {
                        span = 1L;
                    }

                    long pulseFrames = (long)Math.Round(span * (double)_pulseWidth);
                    if (pulseFrames < 1L)
                    {
                        pulseFrames = 1L;
                    }

                    if (2L <= span && span <= pulseFrames)
                    {
                        pulseFrames = span - 1L;
                    }

                    _currentTickEnd = _currentTickStart + pulseFrames;
                    ++_tickCount;
                    _beat = (float)((_tickCount - 1L) / (double)_division);
                }

                bool high = _currentTickStart <= _sampleCounter && _sampleCounter < _currentTickEnd;
                _isGateHigh = high;
                float sample = high ? 1f : 0f;

                int frameStart = offset + (frame * channels);
                for (int ch = 0; ch < channels; ++ch)
                {
                    buffer[frameStart + ch] = sample;
                }

                ++_sampleCounter;
            }
        }

        protected override void PrepareCore(int sampleRate, int maxBlockSize, int channels)
        {
            _sampleRate = sampleRate;
            _channels = channels;
            Reset();
        }

        private double ComputeIntervalSamples()
        {
            double interval = 0f < _secondsPerPulse ? _sampleRate * (double)_secondsPerPulse : (_sampleRate * 60d) / ((double)_bpm * _division);
            return interval < 2d ? 2d : interval;
        }
    }
}
