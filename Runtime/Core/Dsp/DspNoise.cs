namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>Deterministic white and pink noise source backed by <see cref="SfxXoshiro256StarStar"/>.</summary>
    /// <remarks>
    /// White noise draws uniformly from the struct RNG with zero heap allocation. Pink noise shapes white noise
    /// through Paul Kellet's published 7-stage first-order cascade followed by a 10 Hz DC blocker so the spectrum
    /// tracks -3 dB/octave from 100 Hz to 10 kHz while keeping DC below 0.01 and peaks strictly under 1.
    /// </remarks>
    public sealed class DspNoise : DspSource
    {
        public const float DefaultGain = 1f;

        // Per-channel state slots: 7 Kellet pinking stages + 2 DC-blocker state values (xPrev, yPrev).
        private const int StateStride = 9;
        private const double PinkScale = 0.11d;
        private const double PinkPeakLimit = 0.999d;
        private const double DcBlockerCutoffHz = 10d;

        public override string DisplayName => "Noise";

        /// <summary>Whether this generator outputs white or pink noise.</summary>
        public DspNoiseColor Color
        {
            get => _color;
            set
            {
                if (value == DspNoiseColor.White || value == DspNoiseColor.Pink)
                {
                    _color = value;
                }
            }
        }

        /// <summary>Linear output level in [0, 1].</summary>
        public float Gain
        {
            get => _gain;
            set => _gain = AudioMath.ClampFinite(value, 0f, 1f, DefaultGain);
        }

        private DspNoiseColor _color = DspNoiseColor.White;
        private float _gain = DefaultGain;
        private SfxXoshiro256StarStar _rng;
        private double[] _state = Array.Empty<double>();
        private double _dcBlockerPole;
        private int _channels;

        public DspNoise()
        {
            _rng = new SfxXoshiro256StarStar(0UL);
        }

        public override void Process(float[] buffer, int offset, int count, int channels)
        {
            if (buffer == null || channels <= 0 || channels != _channels || offset < 0 || count <= 0 || count % channels != 0 || buffer.Length - count < offset)
            {
                return;
            }

            float gain = _gain;
            int frames = count / channels;
            if (_color == DspNoiseColor.White)
            {
                for (int sample = 0; sample < count; ++sample)
                {
                    double white = (2d * _rng.NextDouble()) - 1d;
                    buffer[offset + sample] = (float)(white * gain);
                }

                return;
            }

            double[] state = _state;
            double dcPole = _dcBlockerPole;
            for (int frame = 0; frame < frames; ++frame)
            {
                int frameOffset = offset + (frame * channels);
                for (int channel = 0; channel < channels; ++channel)
                {
                    double white = (2d * _rng.NextDouble()) - 1d;
                    int slot = channel * StateStride;
                    double b0 = (0.99886d * state[slot]) + (white * 0.0555179d);
                    double b1 = (0.99332d * state[slot + 1]) + (white * 0.0750759d);
                    double b2 = (0.96900d * state[slot + 2]) + (white * 0.1538520d);
                    double b3 = (0.86650d * state[slot + 3]) + (white * 0.3104856d);
                    double b4 = (0.55000d * state[slot + 4]) + (white * 0.5329522d);
                    double b5 = (-0.7616d * state[slot + 5]) - (white * 0.0168980d);
                    double b6 = state[slot + 6];
                    double pink = (b0 + b1 + b2 + b3 + b4 + b5 + b6 + (white * 0.5362d)) * PinkScale;
                    state[slot] = b0;
                    state[slot + 1] = b1;
                    state[slot + 2] = b2;
                    state[slot + 3] = b3;
                    state[slot + 4] = b4;
                    state[slot + 5] = b5;
                    state[slot + 6] = white * 0.115926d;

                    double dcBlocked = pink - state[slot + 7] + (dcPole * state[slot + 8]);
                    state[slot + 7] = pink;
                    state[slot + 8] = dcBlocked;

                    double clamped = dcBlocked < -PinkPeakLimit ? -PinkPeakLimit : (PinkPeakLimit < dcBlocked ? PinkPeakLimit : dcBlocked);
                    buffer[frameOffset + channel] = (float)(clamped * gain);
                }
            }
        }

        public override void Reset()
        {
            _rng.Reset(Seed);
            int stateLength = _state.Length;
            if (0 < stateLength)
            {
                Array.Clear(_state, 0, stateLength);
            }
        }

        public override bool TrySetParameter(string parameterKey, float value)
        {
            if (string.IsNullOrEmpty(parameterKey) || !AudioMath.IsFinite(value))
            {
                return false;
            }

            if (string.Equals(parameterKey, "gain", StringComparison.Ordinal))
            {
                Gain = value;
                return true;
            }

            return base.TrySetParameter(parameterKey, value);
        }

        public override bool TryGetParameter(string parameterKey, out float value)
        {
            if (string.Equals(parameterKey, "gain", StringComparison.Ordinal))
            {
                value = _gain;
                return true;
            }

            value = 0f;
            return false;
        }

        protected override void PrepareCore(int sampleRate, int maxBlockSize, int channels)
        {
            _channels = channels;
            _dcBlockerPole = Math.Exp((-2d * Math.PI * DcBlockerCutoffHz) / sampleRate);
            int requiredState = checked(channels * StateStride);
            if (_state.Length != requiredState)
            {
                _state = new double[requiredState];
            }

            Reset();
        }

        protected override void OnSeedChanged(ulong seed)
        {
            _rng.Reset(seed);
        }
    }
}
