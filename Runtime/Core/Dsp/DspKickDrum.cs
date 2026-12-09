namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>One-shot kick drum source: sine body with exponential pitch drop, soft saturation tone, attack click, and accent.</summary>
    public sealed class DspKickDrum : DspSource
    {
        public const float MinimumFrequencyHz = 25f;
        public const float MaximumFrequencyHz = 200f;
        public const float DefaultFrequencyHz = 50f;
        public const float MinimumStartFrequencyHz = 60f;
        public const float MaximumStartFrequencyHz = 600f;
        public const float DefaultStartFrequencyHz = 160f;
        public const float MinimumPitchDecaySeconds = 0.005f;
        public const float MaximumPitchDecaySeconds = 0.5f;
        public const float DefaultPitchDecaySeconds = 0.05f;
        public const float MinimumDecaySeconds = 0.03f;
        public const float MaximumDecaySeconds = 3f;
        public const float DefaultDecaySeconds = 0.35f;
        public const float DefaultTone = 0.25f;
        public const float DefaultClick = 0.25f;
        public const float DefaultAccent = 0.8f;

        private const double TwoPi = 2d * Math.PI;
        private const double SilenceThreshold = 1e-7d;
        private const double ClickDurationSeconds = 0.0025d;
        private static readonly double LogThousandth = Math.Log(0.001d);
        private static readonly double LogHundredth = Math.Log(0.01d);

        public override string DisplayName => "Kick Drum";

        public override bool IsActive => _active || 0 <= _pendingTriggerFrames;

        /// <summary>Resting body frequency in hertz.</summary>
        public float FrequencyHz
        {
            get => _frequencyHz;
            set => _frequencyHz = AudioMath.ClampFinite(value, MinimumFrequencyHz, MaximumFrequencyHz, DefaultFrequencyHz);
        }

        /// <summary>Initial pitch at strike onset in hertz.</summary>
        public float StartFrequencyHz
        {
            get => _startFrequencyHz;
            set => _startFrequencyHz = AudioMath.ClampFinite(value, MinimumStartFrequencyHz, MaximumStartFrequencyHz, DefaultStartFrequencyHz);
        }

        /// <summary>Pitch-envelope decay time in seconds.</summary>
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

        /// <summary>Harmonic warmth/saturation in [0, 1].</summary>
        public float Tone
        {
            get => _tone;
            set => _tone = AudioMath.ClampFinite(value, 0f, 1f, DefaultTone);
        }

        /// <summary>Attack click transient level in [0, 1].</summary>
        public float Click
        {
            get => _click;
            set => _click = AudioMath.ClampFinite(value, 0f, 1f, DefaultClick);
        }

        /// <summary>Default strike accent in [0, 1].</summary>
        public float Accent
        {
            get => _accent;
            set => _accent = AudioMath.ClampFinite(value, 0f, 1f, DefaultAccent);
        }

        private float _frequencyHz = DefaultFrequencyHz;
        private float _startFrequencyHz = DefaultStartFrequencyHz;
        private float _pitchDecaySeconds = DefaultPitchDecaySeconds;
        private float _decaySeconds = DefaultDecaySeconds;
        private float _tone = DefaultTone;
        private float _click = DefaultClick;
        private float _accent = DefaultAccent;

        private SfxXoshiro256StarStar _rng;
        private int _sampleRate;
        private int _channels;
        private double _pitchDecay;
        private double _amplitudeDecay;
        private double _clickHpAlpha;
        private bool _coefficientsDirty = true;

        private double _phase;
        private double _pitchOffsetHz;
        private double _amplitudeEnvelope;
        private double _strikeAccent;
        private double _clickLevel;
        private int _clickTotalFrames;
        private int _clickIndex;
        private double _clickHpPrevInput;
        private double _clickHpState;
        private bool _active;
        private int _pendingTriggerFrames = -1;
        private float _pendingVelocity = 1f;

        public DspKickDrum()
        {
            _rng = new SfxXoshiro256StarStar(Seed);
            RegisterParameter(
                new DspParameterDescriptor("frequency", "Frequency", MinimumFrequencyHz, MaximumFrequencyHz, DefaultFrequencyHz, DspParameterUnit.Hertz, DspPortKind.Control),
                () => _frequencyHz,
                value => FrequencyHz = value
            );
            RegisterParameter(
                new DspParameterDescriptor(
                    "startFrequency",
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
                    "pitchDecay",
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
                new DspParameterDescriptor("decay", "Decay", MinimumDecaySeconds, MaximumDecaySeconds, DefaultDecaySeconds, DspParameterUnit.Seconds, DspPortKind.Control),
                () => _decaySeconds,
                value => DecaySeconds = value
            );
            RegisterParameter(new DspParameterDescriptor("tone", "Tone", 0f, 1f, DefaultTone, DspParameterUnit.None, DspPortKind.Control), () => _tone, value => Tone = value);
            RegisterParameter(new DspParameterDescriptor("click", "Click", 0f, 1f, DefaultClick, DspParameterUnit.None, DspPortKind.Control), () => _click, value => Click = value);
            RegisterParameter(
                new DspParameterDescriptor("accent", "Accent", 0f, 1f, DefaultAccent, DspParameterUnit.None, DspPortKind.Control),
                () => _accent,
                value => Accent = value
            );
            RegisterWriteOnlyParameter(new DspParameterDescriptor("trigger", "Trigger", 0f, 1f, 0f, DspParameterUnit.None, DspPortKind.Control, true), HandleTriggerParameter);
        }

        public override void Trigger(int sampleOffset)
        {
            Trigger(sampleOffset, 1f);
        }

        /// <summary>Schedules a kick hit at <paramref name="sampleOffset"/> frames with explicit <paramref name="velocity"/> in [0, 1].</summary>
        public void Trigger(int sampleOffset, float velocity)
        {
            _pendingTriggerFrames = sampleOffset < 0 ? 0 : sampleOffset;
            _pendingVelocity = AudioMath.ClampFinite(velocity, 0f, 1f, 1f);
        }

        public override void Reset()
        {
            _phase = 0d;
            _pitchOffsetHz = 0d;
            _amplitudeEnvelope = 0d;
            _strikeAccent = 0d;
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
            double drive = 1d + (_tone * 2.5d);
            double driveNorm = 0f < _tone ? 1d / Math.Tanh(drive) : 1d;

            for (int frame = 0; frame < frames; ++frame)
            {
                if (0 <= _pendingTriggerFrames)
                {
                    if (_pendingTriggerFrames == 0)
                    {
                        StartHit(_pendingVelocity);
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

                    double sine = Math.Sin(_phase);
                    if (0f < _tone)
                    {
                        sine = Math.Tanh(sine * drive) * driveNorm;
                    }

                    double body = sine * _amplitudeEnvelope;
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
                        double attack = _clickIndex < 8 ? _clickIndex / 8d : 1d;
                        double fade = 1d - (_clickIndex / (double)_clickTotalFrames);
                        double raw = white * attack * fade * fade * _clickLevel;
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

                int frameStart = offset + (frame * channels);
                for (int ch = 0; ch < channels; ++ch)
                {
                    buffer[frameStart + ch] = output;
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

        private void StartHit(float velocity)
        {
            double strength = (double)velocity * (0.35d + (0.65d * _accent));
            if (strength <= 0d)
            {
                return;
            }

            _strikeAccent = strength;
            _phase = 0d;
            double startBoost = 1d + (0.15d * _accent);
            double effectiveStart = _startFrequencyHz * startBoost;
            _pitchOffsetHz = effectiveStart - _frequencyHz;
            _amplitudeEnvelope = _strikeAccent;
            _clickLevel = (double)_click * _strikeAccent * 0.6d;
            _clickIndex = 0;
            _clickTotalFrames = 0d < _clickLevel ? AudioMath.RoundToInt(ClickDurationSeconds * _sampleRate, 1, int.MaxValue) : 0;
            _clickHpPrevInput = 0d;
            _clickHpState = 0d;
            _rng.Reset(Seed);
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
            double hpOmega = (TwoPi * 1_500d) / _sampleRate;
            _clickHpAlpha = 1d / (1d + hpOmega);
            _coefficientsDirty = false;
        }
    }
}
