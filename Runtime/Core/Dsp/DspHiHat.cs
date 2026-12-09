namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>One-shot hi-hat source: six inharmonic metallic square oscillators and subtle noise through a high-pass filter.</summary>
    /// <remarks>Short <see cref="DecaySeconds"/> produces a closed hat; longer values produce an open hat.</remarks>
    public sealed class DspHiHat : DspSource
    {
        public const float MinimumDecaySeconds = 0.015f;
        public const float MaximumDecaySeconds = 1.5f;
        public const float DefaultDecaySeconds = 0.045f;
        public const float DefaultTone = 0.5f;
        public const float DefaultAccent = 0.8f;

        private const int OscillatorCount = 6;
        private const double SilenceThreshold = 1e-7d;
        private static readonly double LogThousandth = Math.Log(0.001d);
        private static readonly double[] MetallicBaseHz = { 205.3d, 304.4d, 369.6d, 522.7d, 540.0d, 800.0d };

        public override string DisplayName => "Hi-Hat";

        public override bool IsActive => _active || 0 <= _pendingTriggerFrames;

        /// <summary>Amplitude T60 decay time in seconds (short for closed hat, long for open hat).</summary>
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

        /// <summary>Brightness control in [0, 1] tuning the metallic oscillator cluster and high-pass cutoff above 5 kHz.</summary>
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

        private readonly double[] _phases = new double[OscillatorCount];
        private readonly double[] _seedPhases = new double[OscillatorCount];
        private readonly double[] _increments = new double[OscillatorCount];
        private float _decaySeconds = DefaultDecaySeconds;
        private float _tone = DefaultTone;
        private float _accent = DefaultAccent;

        private SfxXoshiro256StarStar _rng;
        private int _sampleRate;
        private int _channels;
        private double _amplitudeDecay;
        private double _hpA1;
        private double _hpA2;
        private double _hpA3;
        private double _hpK;
        private bool _coefficientsDirty = true;

        private double _envelope;
        private int _attackIndex;
        private int _attackFrames = 1;
        private double _svfIc1Eq;
        private double _svfIc2Eq;
        private bool _active;
        private int _pendingTriggerFrames = -1;
        private float _pendingVelocity = 1f;

        public DspHiHat()
        {
            _rng = new SfxXoshiro256StarStar(Seed);
            RegisterParameter(
                new DspParameterDescriptor("decay", "Decay", MinimumDecaySeconds, MaximumDecaySeconds, DefaultDecaySeconds, DspParameterUnit.Seconds, DspPortKind.Control),
                () => _decaySeconds,
                value => DecaySeconds = value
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

        /// <summary>Schedules a hi-hat strike at <paramref name="sampleOffset"/> frames with explicit <paramref name="velocity"/> in [0, 1].</summary>
        public void Trigger(int sampleOffset, float velocity)
        {
            _pendingTriggerFrames = sampleOffset < 0 ? 0 : sampleOffset;
            _pendingVelocity = AudioMath.ClampFinite(velocity, 0f, 1f, 1f);
        }

        public override void Reset()
        {
            RefreshSeedPhases(Seed, true);
            _envelope = 0d;
            _attackIndex = 0;
            _svfIc1Eq = 0d;
            _svfIc2Eq = 0d;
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
                    double sum = 0d;
                    double ring = 1d;
                    for (int osc = 0; osc < OscillatorCount; ++osc)
                    {
                        double phase = _phases[osc] + _increments[osc];
                        if (1d <= phase)
                        {
                            phase -= Math.Floor(phase);
                        }

                        _phases[osc] = phase;
                        double sq = phase < 0.5d ? 1d : -1d;
                        sum += sq;
                        ring *= sq;
                    }

                    double raw = ((sum * (1d / OscillatorCount)) * 0.55d) + (ring * 0.45d);

                    double v3 = raw - _svfIc2Eq;
                    double v1 = (_hpA1 * _svfIc1Eq) + (_hpA2 * v3);
                    double v2 = _svfIc2Eq + (_hpA2 * _svfIc1Eq) + (_hpA3 * v3);
                    _svfIc1Eq = (2d * v1) - _svfIc1Eq;
                    _svfIc2Eq = (2d * v2) - _svfIc2Eq;
                    double highPass = raw - (_hpK * v1) - v2;
                    double attackGain = _attackIndex < _attackFrames ? _attackIndex / (double)_attackFrames : 1d;
                    if (_attackIndex < _attackFrames)
                    {
                        ++_attackIndex;
                    }

                    output = (float)(highPass * _envelope * attackGain * 0.75d);
                    _envelope *= _amplitudeDecay;

                    if (_envelope < SilenceThreshold)
                    {
                        _envelope = 0d;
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
            RefreshSeedPhases(seed, !_active);
        }

        private void RefreshSeedPhases(ulong seed, bool syncActivePhases)
        {
            _rng.Reset(seed);
            for (int osc = 0; osc < OscillatorCount; ++osc)
            {
                double initial = _rng.NextDouble();
                _seedPhases[osc] = initial;
                if (syncActivePhases)
                {
                    _phases[osc] = initial;
                }
            }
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

            for (int osc = 0; osc < OscillatorCount; ++osc)
            {
                _phases[osc] = _seedPhases[osc];
            }

            if (!_active)
            {
                _svfIc1Eq = 0d;
                _svfIc2Eq = 0d;
            }

            _envelope = strength;
            _attackIndex = 0;
            _active = true;
        }

        private void UpdateCoefficients()
        {
            if (_sampleRate <= 0)
            {
                return;
            }

            _amplitudeDecay = Math.Exp(LogThousandth / (_decaySeconds * _sampleRate));
            _attackFrames = AudioMath.RoundToInt(0.0005d * _sampleRate, 1, int.MaxValue);
            double scale = 0.85d + (0.35d * _tone);
            for (int osc = 0; osc < OscillatorCount; ++osc)
            {
                _increments[osc] = (MetallicBaseHz[osc] * scale) / _sampleRate;
            }

            double cutoffHz = 6_800d + (_tone * 3_200d);
            double nyquistCap = _sampleRate * 0.44d;
            if (nyquistCap < cutoffHz)
            {
                cutoffHz = nyquistCap;
            }

            double g = Math.Tan((Math.PI * cutoffHz) / _sampleRate);
            _hpK = 1.2d;
            _hpA1 = 1d / (1d + (g * (g + _hpK)));
            _hpA2 = g * _hpA1;
            _hpA3 = g * _hpA2;
            _coefficientsDirty = false;
        }
    }
}
