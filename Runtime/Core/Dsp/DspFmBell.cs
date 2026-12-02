namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>Two-operator FM bell generator with independent carrier and modulation-index decays.</summary>
    /// <remarks>
    /// A sine modulator at <c>ModulatorRatio * BaseFrequencyHz</c> phase-modulates a sine carrier at
    /// <see cref="BaseFrequencyHz"/> with depth <see cref="ModulationIndex"/> (radians). Independent exponential T60
    /// decays on the carrier amplitude and modulation index yield bright inharmonic strikes that mellow into a pure
    /// tail.
    /// </remarks>
    public sealed class DspFmBell : DspSource
    {
        public const float MinimumBaseFrequencyHz = 20f;
        public const float MaximumBaseFrequencyHz = 8_000f;
        public const float DefaultBaseFrequencyHz = 440f;
        public const float MinimumModulatorRatio = 0.05f;
        public const float MaximumModulatorRatio = 16f;
        public const float DefaultModulatorRatio = 1.4f;
        public const float MinimumModulationIndex = 0f;
        public const float MaximumModulationIndex = 20f;
        public const float DefaultModulationIndex = 4f;
        public const float MinimumDecaySeconds = 0.01f;
        public const float MaximumDecaySeconds = 20f;
        public const float DefaultDecaySeconds = 1.5f;
        public const float MinimumIndexDecaySeconds = 0.005f;
        public const float MaximumIndexDecaySeconds = 20f;
        public const float DefaultIndexDecaySeconds = 0.45f;
        public const float DefaultVelocity = 1f;

        private const double TwoPi = 2d * Math.PI;
        private const double SilenceThreshold = 1e-7d;
        private static readonly double LogThousandth = Math.Log(0.001d);

        public override string DisplayName => "FM Bell";

        public override bool IsActive => _active || 0 <= _pendingTriggerFrames;

        /// <summary>Carrier frequency in hertz.</summary>
        public float BaseFrequencyHz
        {
            get => _baseFrequencyHz;
            set
            {
                float clamped = AudioMath.ClampFinite(value, MinimumBaseFrequencyHz, MaximumBaseFrequencyHz, DefaultBaseFrequencyHz);
                if (clamped != _baseFrequencyHz)
                {
                    _baseFrequencyHz = clamped;
                    _coefficientsDirty = true;
                }
            }
        }

        /// <summary>Modulator-to-carrier frequency ratio (modulator frequency is capped at <c>0.48 * sampleRate</c>).</summary>
        public float ModulatorRatio
        {
            get => _modulatorRatio;
            set
            {
                float clamped = AudioMath.ClampFinite(value, MinimumModulatorRatio, MaximumModulatorRatio, DefaultModulatorRatio);
                if (clamped != _modulatorRatio)
                {
                    _modulatorRatio = clamped;
                    _coefficientsDirty = true;
                }
            }
        }

        /// <summary>Initial modulation index in radians at full velocity.</summary>
        public float ModulationIndex
        {
            get => _modulationIndex;
            set => _modulationIndex = AudioMath.ClampFinite(value, MinimumModulationIndex, MaximumModulationIndex, DefaultModulationIndex);
        }

        /// <summary>Carrier amplitude T60 decay time in seconds.</summary>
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

        /// <summary>Modulation index T60 decay time in seconds.</summary>
        public float IndexDecaySeconds
        {
            get => _indexDecaySeconds;
            set
            {
                float clamped = AudioMath.ClampFinite(value, MinimumIndexDecaySeconds, MaximumIndexDecaySeconds, DefaultIndexDecaySeconds);
                if (clamped != _indexDecaySeconds)
                {
                    _indexDecaySeconds = clamped;
                    _coefficientsDirty = true;
                }
            }
        }

        /// <summary>Default strike velocity in [0, 1] used by <see cref="Trigger(int)"/>.</summary>
        public float Velocity
        {
            get => _velocity;
            set => _velocity = AudioMath.ClampFinite(value, 0f, 1f, DefaultVelocity);
        }

        private float _baseFrequencyHz = DefaultBaseFrequencyHz;
        private float _modulatorRatio = DefaultModulatorRatio;
        private float _modulationIndex = DefaultModulationIndex;
        private float _decaySeconds = DefaultDecaySeconds;
        private float _indexDecaySeconds = DefaultIndexDecaySeconds;
        private float _velocity = DefaultVelocity;

        private int _sampleRate;
        private int _channels;
        private double _carrierIncrement;
        private double _modulatorIncrement;
        private double _carrierDecay;
        private double _indexDecay;
        private double _carrierPhase;
        private double _modulatorPhase;
        private double _carrierEnvelope;
        private double _indexEnvelope;
        private bool _coefficientsDirty = true;
        private bool _active;
        private int _pendingTriggerFrames = -1;
        private float _pendingVelocity = DefaultVelocity;

        public DspFmBell()
        {
            RegisterParameter(
                new DspParameterDescriptor(
                    "baseFrequencyHz",
                    "Base Frequency",
                    MinimumBaseFrequencyHz,
                    MaximumBaseFrequencyHz,
                    DefaultBaseFrequencyHz,
                    DspParameterUnit.Hertz,
                    DspPortKind.Control
                ),
                () => _baseFrequencyHz,
                value => BaseFrequencyHz = value
            );
            RegisterParameter(
                new DspParameterDescriptor(
                    "modulatorRatio",
                    "Modulator Ratio",
                    MinimumModulatorRatio,
                    MaximumModulatorRatio,
                    DefaultModulatorRatio,
                    DspParameterUnit.None,
                    DspPortKind.Control
                ),
                () => _modulatorRatio,
                value => ModulatorRatio = value
            );
            RegisterParameter(
                new DspParameterDescriptor(
                    "modulationIndex",
                    "Modulation Index",
                    MinimumModulationIndex,
                    MaximumModulationIndex,
                    DefaultModulationIndex,
                    DspParameterUnit.Radians,
                    DspPortKind.Control
                ),
                () => _modulationIndex,
                value => ModulationIndex = value
            );
            RegisterParameter(
                new DspParameterDescriptor("decaySeconds", "Decay", MinimumDecaySeconds, MaximumDecaySeconds, DefaultDecaySeconds, DspParameterUnit.Seconds, DspPortKind.Control),
                () => _decaySeconds,
                value => DecaySeconds = value
            );
            RegisterParameter(
                new DspParameterDescriptor(
                    "indexDecaySeconds",
                    "Index Decay",
                    MinimumIndexDecaySeconds,
                    MaximumIndexDecaySeconds,
                    DefaultIndexDecaySeconds,
                    DspParameterUnit.Seconds,
                    DspPortKind.Control
                ),
                () => _indexDecaySeconds,
                value => IndexDecaySeconds = value
            );
            RegisterParameter(
                new DspParameterDescriptor("velocity", "Velocity", 0f, 1f, DefaultVelocity, DspParameterUnit.None, DspPortKind.Control),
                () => _velocity,
                value => Velocity = value
            );
            RegisterWriteOnlyParameter(new DspParameterDescriptor("trigger", "Trigger", 0f, 1f, 0f, DspParameterUnit.None, DspPortKind.Control, true), HandleTriggerParameter);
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
            _carrierPhase = 0d;
            _modulatorPhase = 0d;
            _carrierEnvelope = 0d;
            _indexEnvelope = 0d;
            _active = false;
            _pendingTriggerFrames = -1;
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
                    double modulator = Math.Sin(_modulatorPhase);
                    output = (float)(Math.Sin(_carrierPhase + (_indexEnvelope * modulator)) * _carrierEnvelope);

                    _carrierPhase += _carrierIncrement;
                    if (TwoPi <= _carrierPhase)
                    {
                        _carrierPhase -= TwoPi * Math.Floor(_carrierPhase / TwoPi);
                    }

                    _modulatorPhase += _modulatorIncrement;
                    if (TwoPi <= _modulatorPhase)
                    {
                        _modulatorPhase -= TwoPi * Math.Floor(_modulatorPhase / TwoPi);
                    }

                    _carrierEnvelope *= _carrierDecay;
                    _indexEnvelope *= _indexDecay;
                    if (_carrierEnvelope < SilenceThreshold)
                    {
                        _carrierEnvelope = 0d;
                        _indexEnvelope = 0d;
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

            _carrierPhase = 0d;
            _modulatorPhase = 0d;
            _carrierEnvelope = velocity;
            _indexEnvelope = _modulationIndex * (0.25d + (0.75d * velocity));
            _active = true;
        }

        private void UpdateCoefficients()
        {
            if (_sampleRate <= 0)
            {
                return;
            }

            double nyquistCap = _sampleRate * 0.48d;
            double carrierHz = Math.Min(_baseFrequencyHz, nyquistCap);
            double modulatorHz = Math.Min(carrierHz * _modulatorRatio, nyquistCap);
            _carrierIncrement = (TwoPi * carrierHz) / _sampleRate;
            _modulatorIncrement = (TwoPi * modulatorHz) / _sampleRate;
            _carrierDecay = Math.Exp(LogThousandth / (_decaySeconds * _sampleRate));
            _indexDecay = Math.Exp(LogThousandth / (_indexDecaySeconds * _sampleRate));
            _coefficientsDirty = false;
        }
    }
}
