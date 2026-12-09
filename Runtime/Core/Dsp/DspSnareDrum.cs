namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>One-shot snare drum source: dual detuned tonal body layered with band-passed noise wires controlled by <see cref="Snappy"/>.</summary>
    public sealed class DspSnareDrum : DspSource
    {
        public const float MinimumFrequencyHz = 100f;
        public const float MaximumFrequencyHz = 400f;
        public const float DefaultFrequencyHz = 185f;
        public const float MinimumDecaySeconds = 0.03f;
        public const float MaximumDecaySeconds = 2f;
        public const float DefaultDecaySeconds = 0.22f;
        public const float DefaultSnappy = 0.7f;
        public const float DefaultTone = 0.5f;
        public const float DefaultAccent = 0.8f;

        private const double TwoPi = 2d * Math.PI;
        private const double UpperModeRatio = 1.81d;
        private const double SilenceThreshold = 1e-7d;
        private static readonly double LogThousandth = Math.Log(0.001d);

        public override string DisplayName => "Snare Drum";

        public override bool IsActive => _active || 0 <= _pendingTriggerFrames;

        /// <summary>Fundamental tonal body frequency in hertz.</summary>
        public float FrequencyHz
        {
            get => _frequencyHz;
            set => _frequencyHz = AudioMath.ClampFinite(value, MinimumFrequencyHz, MaximumFrequencyHz, DefaultFrequencyHz);
        }

        /// <summary>Snare wire noise T60 decay time in seconds.</summary>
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

        /// <summary>Noise wire mix in [0, 1] (0 = tonal body only, 1 = prominent band-passed snare noise).</summary>
        public float Snappy
        {
            get => _snappy;
            set => _snappy = AudioMath.ClampFinite(value, 0f, 1f, DefaultSnappy);
        }

        /// <summary>Brightness control in [0, 1] shifting the noise band-pass center frequency.</summary>
        public float Tone
        {
            get => _tone;
            set
            {
                float clamped = AudioMath.ClampFinite(value, 0f, 1f, DefaultTone);
                if (clamped != _tone)
                {
                    _tone = clamped;
                    _coefficientsDirty = true;
                }
            }
        }

        /// <summary>Default strike accent in [0, 1].</summary>
        public float Accent
        {
            get => _accent;
            set => _accent = AudioMath.ClampFinite(value, 0f, 1f, DefaultAccent);
        }

        private float _frequencyHz = DefaultFrequencyHz;
        private float _decaySeconds = DefaultDecaySeconds;
        private float _snappy = DefaultSnappy;
        private float _tone = DefaultTone;
        private float _accent = DefaultAccent;

        private SfxXoshiro256StarStar _rng;
        private int _sampleRate;
        private int _channels;
        private double _bodyDecay;
        private double _noiseDecay;
        private double _bpA1;
        private double _bpA2;
        private double _bpA3;
        private bool _coefficientsDirty = true;

        private double _phase1;
        private double _phase2;
        private double _bodyEnv;
        private double _noiseEnv;
        private int _attackIndex;
        private int _attackFrames = 1;
        private double _svfIc1Eq;
        private double _svfIc2Eq;
        private bool _active;
        private int _pendingTriggerFrames = -1;
        private float _pendingVelocity = 1f;

        public DspSnareDrum()
        {
            _rng = new SfxXoshiro256StarStar(Seed);
            RegisterParameter(
                new DspParameterDescriptor("frequency", "Frequency", MinimumFrequencyHz, MaximumFrequencyHz, DefaultFrequencyHz, DspParameterUnit.Hertz, DspPortKind.Control),
                () => _frequencyHz,
                value => FrequencyHz = value
            );
            RegisterParameter(
                new DspParameterDescriptor("decay", "Decay", MinimumDecaySeconds, MaximumDecaySeconds, DefaultDecaySeconds, DspParameterUnit.Seconds, DspPortKind.Control),
                () => _decaySeconds,
                value => DecaySeconds = value
            );
            RegisterParameter(
                new DspParameterDescriptor("snappy", "Snappy", 0f, 1f, DefaultSnappy, DspParameterUnit.None, DspPortKind.Control),
                () => _snappy,
                value => Snappy = value
            );
            RegisterParameter(new DspParameterDescriptor("tone", "Tone", 0f, 1f, DefaultTone, DspParameterUnit.None, DspPortKind.Control), () => _tone, value => Tone = value);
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

        /// <summary>Schedules a snare hit at <paramref name="sampleOffset"/> frames with explicit <paramref name="velocity"/> in [0, 1].</summary>
        public void Trigger(int sampleOffset, float velocity)
        {
            _pendingTriggerFrames = sampleOffset < 0 ? 0 : sampleOffset;
            _pendingVelocity = AudioMath.ClampFinite(velocity, 0f, 1f, 1f);
        }

        public override void Reset()
        {
            _phase1 = 0d;
            _phase2 = 0d;
            _bodyEnv = 0d;
            _noiseEnv = 0d;
            _attackIndex = 0;
            _svfIc1Eq = 0d;
            _svfIc2Eq = 0d;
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
            double inc1 = (TwoPi * _frequencyHz) / _sampleRate;
            double inc2 = (TwoPi * _frequencyHz * UpperModeRatio) / _sampleRate;
            double bodyGain = 0.65d * (1d - (0.35d * _snappy));
            double noiseGain = _snappy * 0.95d;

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
                    double body = ((Math.Sin(_phase1) * 0.68d) + (Math.Sin(_phase2) * 0.32d)) * _bodyEnv * bodyGain;
                    _phase1 += inc1;
                    if (TwoPi <= _phase1)
                    {
                        _phase1 -= TwoPi;
                    }

                    _phase2 += inc2;
                    if (TwoPi <= _phase2)
                    {
                        _phase2 -= TwoPi;
                    }

                    double white = (_rng.NextDouble() * 2d) - 1d;
                    double v3 = white - _svfIc2Eq;
                    double v1 = (_bpA1 * _svfIc1Eq) + (_bpA2 * v3);
                    double v2 = _svfIc2Eq + (_bpA2 * _svfIc1Eq) + (_bpA3 * v3);
                    _svfIc1Eq = (2d * v1) - _svfIc1Eq;
                    _svfIc2Eq = (2d * v2) - _svfIc2Eq;
                    double attackGain = _attackIndex < _attackFrames ? _attackIndex / (double)_attackFrames : 1d;
                    if (_attackIndex < _attackFrames)
                    {
                        ++_attackIndex;
                    }

                    double noise = v1 * _noiseEnv * attackGain * noiseGain;

                    _bodyEnv *= _bodyDecay;
                    _noiseEnv *= _noiseDecay;

                    output = (float)((body * attackGain) + noise);
                    if (_bodyEnv < SilenceThreshold && _noiseEnv < SilenceThreshold)
                    {
                        _bodyEnv = 0d;
                        _noiseEnv = 0d;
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

            _phase1 = 0d;
            _phase2 = 0d;
            _bodyEnv = strength;
            _noiseEnv = strength;
            _attackIndex = 0;
            _svfIc1Eq = 0d;
            _svfIc2Eq = 0d;
            _rng.Reset(Seed);
            _active = true;
        }

        private void UpdateCoefficients()
        {
            if (_sampleRate <= 0)
            {
                return;
            }

            double bodySeconds = Math.Max(0.025d, _decaySeconds * 0.42d);
            _bodyDecay = Math.Exp(LogThousandth / (bodySeconds * _sampleRate));
            _noiseDecay = Math.Exp(LogThousandth / (_decaySeconds * _sampleRate));
            _attackFrames = AudioMath.RoundToInt(0.0005d * _sampleRate, 1, int.MaxValue);

            double centerHz = 1_200d + (_tone * 3_300d);
            double nyquistCap = _sampleRate * 0.42d;
            if (nyquistCap < centerHz)
            {
                centerHz = nyquistCap;
            }

            double g = Math.Tan((Math.PI * centerHz) / _sampleRate);
            const double k = 1.1d;
            _bpA1 = 1d / (1d + (g * (g + k)));
            _bpA2 = g * _bpA1;
            _bpA3 = g * _bpA2;
            _coefficientsDirty = false;
        }
    }
}
