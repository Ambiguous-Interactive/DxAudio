namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>Poisson impulse generator driven by exponential inter-arrival times.</summary>
    /// <remarks>
    /// Draws inter-arrival intervals <c>-ln(1 - u) / DensityHz</c> from <see cref="SfxXoshiro256StarStar"/> so the
    /// expected event rate matches <see cref="DensityHz"/> deterministically from <see cref="DspSource.Seed"/>.
    /// </remarks>
    public sealed class DspDust : DspSource
    {
        public const float MinimumDensityHz = 0f;
        public const float MaximumDensityHz = 2_000f;
        public const float DefaultDensityHz = 10f;
        public const float MinimumGain = 0f;
        public const float MaximumGain = 2f;
        public const float DefaultGain = 1f;
        internal const bool DefaultBipolar = true;

        private const double MinimumUniform = 1e-12d;

        public override string DisplayName => "Dust";

        /// <summary>Mean Poisson impulse rate in events per second.</summary>
        public float DensityHz
        {
            get => _densityHz;
            set
            {
                float clamped = AudioMath.ClampFinite(value, MinimumDensityHz, MaximumDensityHz, DefaultDensityHz);
                if (clamped != _densityHz)
                {
                    _densityHz = clamped;
                    _scheduleDirty = true;
                }
            }
        }

        /// <summary>Impulse amplitude scale in [0, 2].</summary>
        public float Gain
        {
            get => _gain;
            set => _gain = AudioMath.ClampFinite(value, MinimumGain, MaximumGain, DefaultGain);
        }

        /// <summary>Whether impulses randomize polarity in <c>[-Gain, +Gain]</c> instead of staying positive.</summary>
        public bool Bipolar
        {
            get => _bipolar;
            set => _bipolar = value;
        }

        private float _densityHz = DefaultDensityHz;
        private float _gain = DefaultGain;
        private bool _bipolar = DefaultBipolar;

        private SfxXoshiro256StarStar _rng;
        private int _sampleRate;
        private int _channels;
        private double _samplesUntilNextEvent;
        private bool _scheduleDirty = true;

        public DspDust()
        {
            _rng = new SfxXoshiro256StarStar(Seed);
            RegisterParameter(
                new DspParameterDescriptor("densityHz", "Density", MinimumDensityHz, MaximumDensityHz, DefaultDensityHz, DspParameterUnit.Hertz, DspPortKind.Control),
                () => _densityHz,
                value => DensityHz = value
            );
            RegisterParameter(
                new DspParameterDescriptor("gain", "Gain", MinimumGain, MaximumGain, DefaultGain, DspParameterUnit.None, DspPortKind.Control),
                () => _gain,
                value => Gain = value
            );
            RegisterParameter(
                new DspParameterDescriptor("bipolar", "Bipolar", 0f, 1f, DefaultBipolar ? 1f : 0f, DspParameterUnit.None, DspPortKind.Control),
                () => _bipolar ? 1f : 0f,
                value => Bipolar = 0.5f <= value
            );
        }

        public override void Reset()
        {
            _rng.Reset(Seed);
            _samplesUntilNextEvent = 0d;
            _scheduleDirty = true;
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

            if (_densityHz <= 0f)
            {
                Array.Clear(buffer, offset, count);
                return;
            }

            if (_scheduleDirty)
            {
                _samplesUntilNextEvent = DrawIntervalSamples();
                _scheduleDirty = false;
            }

            int frames = count / channels;
            for (int frame = 0; frame < frames; ++frame)
            {
                _samplesUntilNextEvent -= 1d;
                float output = 0f;
                if (_samplesUntilNextEvent <= 0d)
                {
                    double accumulator = 0d;
                    while (_samplesUntilNextEvent <= 0d)
                    {
                        double sign = !_bipolar || 0.5d <= _rng.NextDouble() ? 1d : -1d;
                        accumulator += sign * _gain;
                        _samplesUntilNextEvent += DrawIntervalSamples();
                    }

                    output = (float)accumulator;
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
            Reset();
        }

        protected override void OnSeedChanged(ulong seed)
        {
            _rng.Reset(seed);
            _scheduleDirty = true;
        }

        private double DrawIntervalSamples()
        {
            double u = 1d - _rng.NextDouble();
            if (u < MinimumUniform)
            {
                u = MinimumUniform;
            }

            return (-Math.Log(u) / _densityHz) * _sampleRate;
        }
    }
}
