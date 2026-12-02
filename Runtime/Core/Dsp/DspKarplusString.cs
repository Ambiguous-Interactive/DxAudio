namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>Karplus-Strong plucked string with first-order allpass fractional delay and in-loop damping.</summary>
    /// <remarks>
    /// Excites a fractional-length circular delay line with a zero-mean, brightness-filtered noise burst. A first-order
    /// allpass filter (<c>C = (1 - fraction) / (1 + fraction)</c>) compensates the non-integer remainder after subtracting
    /// the in-loop one-pole low-pass phase delay so tuning stays accurate up to 2 kHz and beyond. Loop feedback is
    /// calibrated against the low-pass magnitude at the fundamental so T60 tracks <see cref="DecaySeconds"/>.
    /// </remarks>
    public sealed class DspKarplusString : DspSource
    {
        public const float MinimumFrequencyHz = 20f;
        public const float MaximumFrequencyHz = 4_000f;
        public const float DefaultFrequencyHz = 220f;
        public const float MinimumDecaySeconds = 0.02f;
        public const float MaximumDecaySeconds = 20f;
        public const float DefaultDecaySeconds = 1.2f;
        public const float DefaultBrightness = 0.75f;
        public const float DefaultDamping = 0.25f;
        public const float MinimumExcitationSeconds = 0.0005f;
        public const float MaximumExcitationSeconds = 0.05f;
        public const float DefaultExcitationSeconds = 0.004f;
        public const float DefaultVelocity = 1f;
        public const float DefaultFeedback = 1f;

        private const double SilenceThreshold = 1e-7d;
        private const double MaximumLoopGain = 0.99999d;
        private const double MinimumAllpassFraction = 0.1d;
        private const double MinimumExcitationCutoffHz = 500d;
        private const double ExcitationCutoffRatio = 30d;
        private static readonly double LogThousandth = Math.Log(0.001d);

        public override string DisplayName => "Karplus-Strong String";

        public override bool IsActive => _active || 0 <= _pendingTriggerFrames;

        /// <summary>Fundamental string pitch in hertz.</summary>
        public float FrequencyHz
        {
            get => _frequencyHz;
            set
            {
                float clamped = AudioMath.ClampFinite(value, MinimumFrequencyHz, MaximumFrequencyHz, DefaultFrequencyHz);
                if (clamped != _frequencyHz)
                {
                    _frequencyHz = clamped;
                    _coefficientsDirty = true;
                }
            }
        }

        /// <summary>Target fundamental T60 decay time in seconds.</summary>
        public float DecaySeconds
        {
            get => _decaySeconds;
            set
            {
                float clamped = AudioMath.ClampFinite(value, MinimumDecaySeconds, MaximumDecaySeconds, DefaultDecaySeconds);
                if (clamped != _decaySeconds)
                {
                    _decaySeconds = clamped;
                    _coefficientsDirty = true;
                }
            }
        }

        /// <summary>Excitation low-pass brightness in [0, 1]; higher values inject more high-frequency pluck energy.</summary>
        public float Brightness
        {
            get => _brightness;
            set
            {
                float clamped = AudioMath.ClampFinite(value, 0f, 1f, DefaultBrightness);
                if (clamped != _brightness)
                {
                    _brightness = clamped;
                    _coefficientsDirty = true;
                }
            }
        }

        /// <summary>In-loop low-pass damping in [0, 1]; higher values mute upper partials faster.</summary>
        public float Damping
        {
            get => _damping;
            set
            {
                float clamped = AudioMath.ClampFinite(value, 0f, 1f, DefaultDamping);
                if (clamped != _damping)
                {
                    _damping = clamped;
                    _coefficientsDirty = true;
                }
            }
        }

        /// <summary>Duration of the initial noise-burst excitation in seconds.</summary>
        public float ExcitationDurationSeconds
        {
            get => _excitationDurationSeconds;
            set => _excitationDurationSeconds = AudioMath.ClampFinite(value, MinimumExcitationSeconds, MaximumExcitationSeconds, DefaultExcitationSeconds);
        }

        /// <summary>Default pluck velocity in [0, 1] used by <see cref="Trigger(int)"/>.</summary>
        public float Velocity
        {
            get => _velocity;
            set => _velocity = AudioMath.ClampFinite(value, 0f, 1f, DefaultVelocity);
        }

        /// <summary>Loop feedback scale in [0, 1]. Zero lets the excitation burst drain cleanly without sustaining.</summary>
        public float Feedback
        {
            get => _feedback;
            set
            {
                float clamped = AudioMath.ClampFinite(value, 0f, 1f, DefaultFeedback);
                if (clamped != _feedback)
                {
                    _feedback = clamped;
                    _coefficientsDirty = true;
                }
            }
        }

        private float _frequencyHz = DefaultFrequencyHz;
        private float _decaySeconds = DefaultDecaySeconds;
        private float _brightness = DefaultBrightness;
        private float _damping = DefaultDamping;
        private float _excitationDurationSeconds = DefaultExcitationSeconds;
        private float _velocity = DefaultVelocity;
        private float _feedback = DefaultFeedback;

        private SfxXoshiro256StarStar _rng;
        private double[] _delayLine = Array.Empty<double>();
        private int _sampleRate;
        private int _channels;
        private int _writeIndex;
        private int _integerDelay = 1;
        private double _allpassCoefficient;
        private double _allpassPrevInput;
        private double _allpassPrevOutput;
        private double _loopLpAlpha;
        private double _loopLpState;
        private double _loopGain;
        private double _excitationLpAlpha;
        private double _excitationLpState;
        private double _excitationHpPrevInput;
        private double _excitationHpState;
        private double _excitationHpAlpha;
        private bool _coefficientsDirty = true;
        private bool _active;
        private int _pendingTriggerFrames = -1;
        private float _pendingVelocity = DefaultVelocity;
        private int _excitationTotalFrames;
        private int _excitationIndex;
        private double _excitationLevel;
        private int _silentFrames;

        public DspKarplusString()
        {
            _rng = new SfxXoshiro256StarStar(Seed);
            RegisterParameter(
                new DspParameterDescriptor("frequencyHz", "Frequency", MinimumFrequencyHz, MaximumFrequencyHz, DefaultFrequencyHz, DspParameterUnit.Hertz, DspPortKind.Control),
                () => _frequencyHz,
                value => FrequencyHz = value
            );
            RegisterParameter(
                new DspParameterDescriptor("decaySeconds", "Decay", MinimumDecaySeconds, MaximumDecaySeconds, DefaultDecaySeconds, DspParameterUnit.Seconds, DspPortKind.Control),
                () => _decaySeconds,
                value => DecaySeconds = value
            );
            RegisterParameter(
                new DspParameterDescriptor("brightness", "Brightness", 0f, 1f, DefaultBrightness, DspParameterUnit.None, DspPortKind.Control),
                () => _brightness,
                value => Brightness = value
            );
            RegisterParameter(
                new DspParameterDescriptor("damping", "Damping", 0f, 1f, DefaultDamping, DspParameterUnit.None, DspPortKind.Control),
                () => _damping,
                value => Damping = value
            );
            RegisterParameter(
                new DspParameterDescriptor(
                    "excitationDurationSeconds",
                    "Excitation Duration",
                    MinimumExcitationSeconds,
                    MaximumExcitationSeconds,
                    DefaultExcitationSeconds,
                    DspParameterUnit.Seconds,
                    DspPortKind.Control
                ),
                () => _excitationDurationSeconds,
                value => ExcitationDurationSeconds = value
            );
            RegisterParameter(
                new DspParameterDescriptor("velocity", "Velocity", 0f, 1f, DefaultVelocity, DspParameterUnit.None, DspPortKind.Control),
                () => _velocity,
                value => Velocity = value
            );
            RegisterParameter(
                new DspParameterDescriptor("feedback", "Feedback", 0f, 1f, DefaultFeedback, DspParameterUnit.None, DspPortKind.Control),
                () => _feedback,
                value => Feedback = value
            );
            RegisterWriteOnlyParameter(new DspParameterDescriptor("trigger", "Trigger", 0f, 1f, 0f, DspParameterUnit.None, DspPortKind.Control, true), HandleTriggerParameter);
        }

        private static double LowPassMagnitude(double alpha, double cosOmega)
        {
            double denominator = Math.Sqrt(Math.Max(1e-12d, 1d - (2d * alpha * cosOmega) + (alpha * alpha)));
            return (1d - alpha) / denominator;
        }

        public override void Trigger(int sampleOffset)
        {
            Trigger(sampleOffset, _velocity);
        }

        /// <summary>Schedules a pluck at <paramref name="sampleOffset"/> frames with explicit <paramref name="velocity"/> in [0, 1].</summary>
        public void Trigger(int sampleOffset, float velocity)
        {
            _pendingTriggerFrames = sampleOffset < 0 ? 0 : sampleOffset;
            _pendingVelocity = AudioMath.ClampFinite(velocity, 0f, 1f, _velocity);
        }

        public override void Reset()
        {
            int delayLength = _delayLine.Length;
            if (0 < delayLength)
            {
                Array.Clear(_delayLine, 0, delayLength);
            }

            _writeIndex = 0;
            _allpassPrevInput = 0d;
            _allpassPrevOutput = 0d;
            _loopLpState = 0d;
            _excitationLpState = 0d;
            _excitationHpPrevInput = 0d;
            _excitationHpState = 0d;
            _active = false;
            _pendingTriggerFrames = -1;
            _excitationTotalFrames = 0;
            _excitationIndex = 0;
            _excitationLevel = 0d;
            _silentFrames = 0;
            _rng.Reset(Seed);
        }

        public override void Process(float[] buffer, int offset, int count, int channels)
        {
            if (buffer == null || count <= 0 || channels <= 0 || channels != _channels || _sampleRate <= 0)
            {
                return;
            }

            int bufferLength = buffer.Length;
            if (offset < 0 || bufferLength < offset || bufferLength - offset < count || count % channels != 0)
            {
                return;
            }

            if (_coefficientsDirty)
            {
                UpdateCoefficients();
            }

            int frames = count / channels;
            int delayLength = _delayLine.Length;
            if (delayLength <= 0)
            {
                Array.Clear(buffer, offset, count);
                return;
            }

            int silenceLimit = _integerDelay + 64;
            for (int frame = 0; frame < frames; ++frame)
            {
                if (0 <= _pendingTriggerFrames)
                {
                    if (_pendingTriggerFrames == 0)
                    {
                        StartPluck(_pendingVelocity);
                        _pendingTriggerFrames = -1;
                    }
                    else
                    {
                        --_pendingTriggerFrames;
                    }
                }

                float output = 0f;
                if (_active)
                {
                    double excitation = 0d;
                    if (_excitationIndex < _excitationTotalFrames)
                    {
                        double white = (_rng.NextDouble() * 2d) - 1d;
                        double window = 0.5d * (1d - Math.Cos((2d * Math.PI * (_excitationIndex + 0.5d)) / _excitationTotalFrames));
                        double raw = white * window * _excitationLevel;
                        _excitationLpState += _excitationLpAlpha * (raw - _excitationLpState);
                        _excitationHpState = _excitationHpAlpha * (_excitationHpState + _excitationLpState - _excitationHpPrevInput);
                        _excitationHpPrevInput = _excitationLpState;
                        excitation = _excitationHpState;
                        ++_excitationIndex;
                    }

                    int readIndex = _writeIndex - _integerDelay;
                    if (readIndex < 0)
                    {
                        readIndex += delayLength;
                    }

                    double delayed = _delayLine[readIndex];

                    // First-order allpass fractional delay: y[n] = C * x[n] + x[n - 1] - C * y[n - 1].
                    double fractional = (_allpassCoefficient * delayed) + _allpassPrevInput - (_allpassCoefficient * _allpassPrevOutput);
                    _allpassPrevInput = delayed;
                    _allpassPrevOutput = fractional;

                    // One-pole damping low-pass inside the loop.
                    double filtered = ((1d - _loopLpAlpha) * fractional) + (_loopLpAlpha * _loopLpState);
                    _loopLpState = filtered;

                    double loopSample = excitation + (filtered * _loopGain);
                    _delayLine[_writeIndex] = loopSample;
                    ++_writeIndex;
                    if (delayLength <= _writeIndex)
                    {
                        _writeIndex = 0;
                    }

                    output = (float)loopSample;
                    if (_excitationTotalFrames <= _excitationIndex)
                    {
                        if (Math.Abs(loopSample) < SilenceThreshold)
                        {
                            ++_silentFrames;
                            if (silenceLimit <= _silentFrames)
                            {
                                ClearLoopState();
                                _active = false;
                                output = 0f;
                            }
                        }
                        else
                        {
                            _silentFrames = 0;
                        }
                    }
                }

                int frameOffset = offset + (frame * channels);
                for (int channel = 0; channel < channels; ++channel)
                {
                    buffer[frameOffset + channel] = output;
                }
            }
        }

        protected override void PrepareCore(int sampleRate, int maxBlockSize, int channels)
        {
            _sampleRate = sampleRate;
            _channels = channels;
            int requiredLength = (int)Math.Ceiling(sampleRate / (double)MinimumFrequencyHz) + 16;
            if (_delayLine.Length < requiredLength)
            {
                _delayLine = new double[requiredLength];
            }

            _coefficientsDirty = true;
            UpdateCoefficients();
            Reset();
        }

        protected override void OnSeedChanged(ulong seed)
        {
            _rng.Reset(seed);
        }

        private void HandleTriggerParameter(float value)
        {
            if (0f < value)
            {
                Trigger(0, value);
            }
        }

        private void StartPluck(float velocity)
        {
            if (velocity <= 0f)
            {
                return;
            }

            ClearLoopState();
            _active = true;
            _silentFrames = 0;
            _excitationLevel = velocity;
            _excitationIndex = 0;
            _excitationTotalFrames = Math.Max(1, (int)Math.Round(_excitationDurationSeconds * _sampleRate));
            UpdateExcitationFilter(velocity);
        }

        private void ClearLoopState()
        {
            int delayLength = _delayLine.Length;
            if (0 < delayLength)
            {
                Array.Clear(_delayLine, 0, delayLength);
            }

            _writeIndex = 0;
            _allpassPrevInput = 0d;
            _allpassPrevOutput = 0d;
            _loopLpState = 0d;
            _excitationLpState = 0d;
            _excitationHpPrevInput = 0d;
            _excitationHpState = 0d;
        }

        private void UpdateCoefficients()
        {
            if (_sampleRate <= 0)
            {
                return;
            }

            double clampedFrequency = Math.Min(_frequencyHz, _sampleRate * 0.45d);
            double omega = (2d * Math.PI * clampedFrequency) / _sampleRate;

            // In-loop 1-pole low-pass capped at 15% of the per-period loss budget so fundamental T60 holds even at 4 kHz with full damping.
            double cosOmega = Math.Cos(omega);
            double sinOmega = Math.Sin(omega);
            double targetPerPeriod = Math.Exp(LogThousandth / (_decaySeconds * clampedFrequency));
            double minimumLpMagnitude = Math.Pow(targetPerPeriod, 0.15d);
            double requestedAlpha = _damping * 0.5d;
            double alpha = requestedAlpha;
            double lpMagnitude = LowPassMagnitude(alpha, cosOmega);
            if (lpMagnitude < minimumLpMagnitude && 0d < alpha)
            {
                double lo = 0d;
                double hi = alpha;
                for (int step = 0; step < 16; ++step)
                {
                    double mid = 0.5d * (lo + hi);
                    if (minimumLpMagnitude <= LowPassMagnitude(mid, cosOmega))
                    {
                        lo = mid;
                    }
                    else
                    {
                        hi = mid;
                    }
                }

                alpha = lo;
                lpMagnitude = LowPassMagnitude(alpha, cosOmega);
            }

            _loopLpAlpha = alpha;
            double lpPhaseDelay = 0d < _loopLpAlpha ? Math.Atan2(_loopLpAlpha * sinOmega, 1d - (_loopLpAlpha * cosOmega)) / omega : 0d;

            double periodSamples = _sampleRate / clampedFrequency;
            double remainingDelay = periodSamples - lpPhaseDelay;
            if (remainingDelay < 1d + MinimumAllpassFraction)
            {
                remainingDelay = 1d + MinimumAllpassFraction;
            }

            int maxIntegerDelay = Math.Max(1, _delayLine.Length - 2);
            int integerDelay = (int)Math.Floor(remainingDelay - MinimumAllpassFraction);
            if (integerDelay < 1)
            {
                integerDelay = 1;
            }
            else if (maxIntegerDelay < integerDelay)
            {
                integerDelay = maxIntegerDelay;
            }

            double fraction = remainingDelay - integerDelay;
            if (fraction < MinimumAllpassFraction)
            {
                fraction = MinimumAllpassFraction;
            }
            else if (1.5d < fraction)
            {
                fraction = 1.5d;
            }

            _integerDelay = integerDelay;
            _allpassCoefficient = (1d - fraction) / (1d + fraction);

            // Calibrate loop gain so the fundamental decays by 60 dB in DecaySeconds.
            double compensated = lpMagnitude < 1e-6d ? 0d : targetPerPeriod / lpMagnitude;
            if (MaximumLoopGain < compensated)
            {
                compensated = MaximumLoopGain;
            }

            _loopGain = _feedback * compensated;

            // High-pass the excitation below the string fundamental so no DC enters the delay loop.
            double excitationHpHz = Math.Min(400d, clampedFrequency * 0.5d);
            double hpOmega = (2d * Math.PI * excitationHpHz) / _sampleRate;
            _excitationHpAlpha = 1d / (1d + hpOmega);
            UpdateExcitationFilter(_active ? (float)_excitationLevel : _velocity);
            _coefficientsDirty = false;
        }

        private void UpdateExcitationFilter(float velocity)
        {
            double brightnessScale = 0.25d + (0.75d * _brightness * (0.4d + (0.6d * velocity)));
            double cutoffHz = Math.Min(_sampleRate * 0.45d, MinimumExcitationCutoffHz * Math.Pow(ExcitationCutoffRatio, brightnessScale));
            _excitationLpAlpha = 1d - Math.Exp((-2d * Math.PI * cutoffHz) / _sampleRate);
        }
    }
}
