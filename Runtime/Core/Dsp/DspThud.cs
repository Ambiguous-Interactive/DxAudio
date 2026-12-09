namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>Pitch-envelope sine body with optional attack click for kicks and low impacts.</summary>
    /// <remarks>
    /// Sweeps instantaneous frequency exponentially from <see cref="StartFrequencyHz"/> down to <see cref="FrequencyHz"/>
    /// over <see cref="PitchDecaySeconds"/> (reaching 99% of the drop at <see cref="PitchDecaySeconds"/>), layered with
    /// an optional deterministic noise-click transient and scaled by strike velocity.
    /// </remarks>
    public sealed class DspThud : DspSource
    {
        public const float MinimumFrequencyHz = 20f;
        public const float MaximumFrequencyHz = 2_000f;
        public const float DefaultFrequencyHz = 55f;
        public const float MinimumStartFrequencyHz = 20f;
        public const float MaximumStartFrequencyHz = 4_000f;
        public const float DefaultStartFrequencyHz = 220f;
        public const float MinimumPitchDecaySeconds = 0.002f;
        public const float MaximumPitchDecaySeconds = 2f;
        public const float DefaultPitchDecaySeconds = 0.06f;
        public const float MinimumDecaySeconds = 0.01f;
        public const float MaximumDecaySeconds = 10f;
        public const float DefaultDecaySeconds = 0.35f;
        public const float DefaultClickAmount = 0.25f;
        public const float MinimumClickDurationSeconds = 0.0005f;
        public const float MaximumClickDurationSeconds = 0.02f;
        public const float DefaultClickDurationSeconds = 0.003f;
        public const float DefaultVelocity = 1f;

        private const double TwoPi = 2d * Math.PI;
        private const double SilenceThreshold = 1e-7d;
        private static readonly double LogThousandth = Math.Log(0.001d);
        private static readonly double LogHundredth = Math.Log(0.01d);

        public override string DisplayName => "Thud";

        public override bool IsActive => _active || 0 <= _pendingTriggerFrames;

        /// <summary>Resting body frequency in hertz.</summary>
        public float FrequencyHz
        {
            get => _frequencyHz;
            set
            {
                float clamped = AudioMath.ClampFinite(value, MinimumFrequencyHz, MaximumFrequencyHz, DefaultFrequencyHz);
                if (clamped != _frequencyHz)
                {
                    _frequencyHz = clamped;
                }
            }
        }

        /// <summary>Initial pitch at strike onset in hertz.</summary>
        public float StartFrequencyHz
        {
            get => _startFrequencyHz;
            set => _startFrequencyHz = AudioMath.ClampFinite(value, MinimumStartFrequencyHz, MaximumStartFrequencyHz, DefaultStartFrequencyHz);
        }

        /// <summary>Time in seconds for pitch to fall 99% of the way from <see cref="StartFrequencyHz"/> to <see cref="FrequencyHz"/>.</summary>
        public float PitchDecaySeconds
        {
            get => _pitchDecaySeconds;
            set
            {
                float clamped = AudioMath.ClampFinite(value, MinimumPitchDecaySeconds, MaximumPitchDecaySeconds, DefaultPitchDecaySeconds);
                if (clamped != _pitchDecaySeconds)
                {
                    _pitchDecaySeconds = clamped;
                    _coefficientsDirty = true;
                }
            }
        }

        /// <summary>Body amplitude T60 decay time in seconds.</summary>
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

        /// <summary>Optional attack-click level in [0, 1].</summary>
        public float ClickAmount
        {
            get => _clickAmount;
            set => _clickAmount = AudioMath.ClampFinite(value, 0f, 1f, DefaultClickAmount);
        }

        /// <summary>Attack-click burst length in seconds.</summary>
        public float ClickDurationSeconds
        {
            get => _clickDurationSeconds;
            set => _clickDurationSeconds = AudioMath.ClampFinite(value, MinimumClickDurationSeconds, MaximumClickDurationSeconds, DefaultClickDurationSeconds);
        }

        /// <summary>Default strike velocity in [0, 1] used by <see cref="Trigger(int)"/>.</summary>
        public float Velocity
        {
            get => _velocity;
            set => _velocity = AudioMath.ClampFinite(value, 0f, 1f, DefaultVelocity);
        }

        private float _frequencyHz = DefaultFrequencyHz;
        private float _startFrequencyHz = DefaultStartFrequencyHz;
        private float _pitchDecaySeconds = DefaultPitchDecaySeconds;
        private float _decaySeconds = DefaultDecaySeconds;
        private float _clickAmount = DefaultClickAmount;
        private float _clickDurationSeconds = DefaultClickDurationSeconds;
        private float _velocity = DefaultVelocity;

        private SfxXoshiro256StarStar _rng;
        private int _sampleRate;
        private int _channels;
        private double _pitchDecay;
        private double _amplitudeDecay;
        private double _phase;
        private double _pitchOffsetHz;
        private double _amplitudeEnvelope;
        private double _clickLevel;
        private int _clickTotalFrames;
        private int _clickIndex;
        private double _clickHpPrevInput;
        private double _clickHpState;
        private double _clickHpAlpha;
        private bool _coefficientsDirty = true;
        private bool _active;
        private int _pendingTriggerFrames = -1;
        private float _pendingVelocity = DefaultVelocity;

        public DspThud()
        {
            _rng = new SfxXoshiro256StarStar(Seed);
            RegisterParameter(
                new DspParameterDescriptor("frequencyHz", "Frequency", MinimumFrequencyHz, MaximumFrequencyHz, DefaultFrequencyHz, DspParameterUnit.Hertz, DspPortKind.Control),
                () => _frequencyHz,
                value => FrequencyHz = value
            );
            RegisterParameter(
                new DspParameterDescriptor(
                    "startFrequencyHz",
                    "Start Frequency",
                    MinimumStartFrequencyHz,
                    MaximumStartFrequencyHz,
                    DefaultStartFrequencyHz,
                    DspParameterUnit.Hertz,
                    DspPortKind.Control
                ),
                () => _startFrequencyHz,
                value => StartFrequencyHz = value
            );
            RegisterParameter(
                new DspParameterDescriptor(
                    "pitchDecaySeconds",
                    "Pitch Decay",
                    MinimumPitchDecaySeconds,
                    MaximumPitchDecaySeconds,
                    DefaultPitchDecaySeconds,
                    DspParameterUnit.Seconds,
                    DspPortKind.Control
                ),
                () => _pitchDecaySeconds,
                value => PitchDecaySeconds = value
            );
            RegisterParameter(
                new DspParameterDescriptor("decaySeconds", "Decay", MinimumDecaySeconds, MaximumDecaySeconds, DefaultDecaySeconds, DspParameterUnit.Seconds, DspPortKind.Control),
                () => _decaySeconds,
                value => DecaySeconds = value
            );
            RegisterParameter(
                new DspParameterDescriptor("clickAmount", "Click Amount", 0f, 1f, DefaultClickAmount, DspParameterUnit.None, DspPortKind.Control),
                () => _clickAmount,
                value => ClickAmount = value
            );
            RegisterParameter(
                new DspParameterDescriptor(
                    "clickDurationSeconds",
                    "Click Duration",
                    MinimumClickDurationSeconds,
                    MaximumClickDurationSeconds,
                    DefaultClickDurationSeconds,
                    DspParameterUnit.Seconds,
                    DspPortKind.Control
                ),
                () => _clickDurationSeconds,
                value => ClickDurationSeconds = value
            );
            RegisterParameter(
                new DspParameterDescriptor("velocity", "Velocity", 0f, 1f, DefaultVelocity, DspParameterUnit.None, DspPortKind.Control),
                () => _velocity,
                value => Velocity = value
            );
            RegisterWriteOnlyParameter(new DspParameterDescriptor("trigger", "Trigger", 0f, 1f, 0f, DspParameterUnit.None, DspPortKind.Control, true), HandleTriggerParameter);
        }

        /// <summary>Evaluates the authored instantaneous body frequency at <paramref name="timeSeconds"/> after trigger.</summary>
        public float EvaluateFrequencyAt(float timeSeconds)
        {
            if (!AudioMath.IsFinite(timeSeconds) || timeSeconds <= 0f)
            {
                return _startFrequencyHz;
            }

            double factor = Math.Exp((LogHundredth * timeSeconds) / _pitchDecaySeconds);
            return (float)(_frequencyHz + ((_startFrequencyHz - _frequencyHz) * factor));
        }

        public override void Trigger(int sampleOffset)
        {
            Trigger(sampleOffset, _velocity);
        }

        /// <summary>Schedules a strike at <paramref name="sampleOffset"/> frames with explicit <paramref name="velocity"/> in [0, 1].</summary>
        public void Trigger(int sampleOffset, float velocity)
        {
            _pendingTriggerFrames = sampleOffset < 0 ? 0 : sampleOffset;
            _pendingVelocity = AudioMath.ClampFinite(velocity, 0f, 1f, _velocity);
        }

        public override void Reset()
        {
            _phase = 0d;
            _pitchOffsetHz = 0d;
            _amplitudeEnvelope = 0d;
            _clickLevel = 0d;
            _clickTotalFrames = 0;
            _clickIndex = 0;
            _clickHpPrevInput = 0d;
            _clickHpState = 0d;
            _active = false;
            _pendingTriggerFrames = -1;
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
            double nyquistCap = _sampleRate * 0.45d;
            for (int frame = 0; frame < frames; ++frame)
            {
                if (0 <= _pendingTriggerFrames)
                {
                    if (_pendingTriggerFrames == 0)
                    {
                        StartStrike(_pendingVelocity);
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
                    double instantHz = _frequencyHz + _pitchOffsetHz;
                    if (instantHz < MinimumFrequencyHz)
                    {
                        instantHz = MinimumFrequencyHz;
                    }
                    else if (nyquistCap < instantHz)
                    {
                        instantHz = nyquistCap;
                    }

                    double body = Math.Sin(_phase) * _amplitudeEnvelope;
                    _phase += (TwoPi * instantHz) / _sampleRate;
                    if (TwoPi <= _phase)
                    {
                        _phase -= TwoPi * Math.Floor(_phase / TwoPi);
                    }

                    _pitchOffsetHz *= _pitchDecay;
                    _amplitudeEnvelope *= _amplitudeDecay;

                    double click = 0d;
                    if (_clickIndex < _clickTotalFrames && 0d < _clickLevel)
                    {
                        double white = (_rng.NextDouble() * 2d) - 1d;
                        double fade = 1d - (_clickIndex / (double)_clickTotalFrames);
                        double raw = white * fade * fade * _clickLevel;
                        _clickHpState = _clickHpAlpha * (_clickHpState + raw - _clickHpPrevInput);
                        _clickHpPrevInput = raw;
                        click = _clickHpState;
                        ++_clickIndex;
                    }

                    output = (float)(body + click);
                    if (_amplitudeEnvelope < SilenceThreshold && _clickTotalFrames <= _clickIndex)
                    {
                        _amplitudeEnvelope = 0d;
                        _active = false;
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

        private void StartStrike(float velocity)
        {
            if (velocity <= 0f)
            {
                return;
            }

            _phase = 0d;
            _pitchOffsetHz = _startFrequencyHz - _frequencyHz;
            _amplitudeEnvelope = velocity;
            _clickLevel = (double)_clickAmount * velocity;
            _clickIndex = 0;
            _clickTotalFrames = 0d < _clickLevel ? AudioMath.RoundToInt(_clickDurationSeconds * _sampleRate, 1, int.MaxValue) : 0;
            _clickHpPrevInput = 0d;
            _clickHpState = 0d;
            _active = true;
        }

        private void UpdateCoefficients()
        {
            if (_sampleRate <= 0)
            {
                return;
            }

            _pitchDecay = Math.Exp(LogHundredth / (_pitchDecaySeconds * _sampleRate));
            _amplitudeDecay = Math.Exp(LogThousandth / (_decaySeconds * _sampleRate));
            double hpOmega = (2d * Math.PI * 1_200d) / _sampleRate;
            _clickHpAlpha = 1d / (1d + hpOmega);
            _coefficientsDirty = false;
        }
    }
}
