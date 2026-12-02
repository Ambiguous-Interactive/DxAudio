namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>
    /// Drifting control generator combining an Ornstein-Uhlenbeck mean-reverting random walk with optional
    /// integer-lacunarity fractal smooth noise octaves that loop cleanly over <see cref="LoopPeriodSeconds"/>.
    /// </summary>
    public sealed class DspDrift : DspSource
    {
        public const float MinimumCenter = -1_000f;
        public const float MaximumCenter = 1_000f;
        public const float DefaultCenter = 0f;
        public const float MinimumSpeed = 0f;
        public const float MaximumSpeed = 100f;
        public const float DefaultSpeed = 1f;
        public const float MinimumMemorySeconds = 0.01f;
        public const float MaximumMemorySeconds = 60f;
        public const float DefaultMemorySeconds = 1f;
        public const int MinimumOctaves = 0;
        public const int MaximumOctaves = 8;
        public const int MinimumLacunarity = 1;
        public const int MaximumLacunarity = 8;
        public const int DefaultLacunarity = 2;
        public const float DefaultPersistence = 0.5f;
        public const float MinimumFractalAmount = 0f;
        public const float MaximumFractalAmount = 10f;
        public const float MinimumLoopPeriodSeconds = 0.01f;
        public const float MaximumLoopPeriodSeconds = 300f;
        public const float DefaultLoopPeriodSeconds = 4f;

        private const int BaseFractalCycles = 4;
        private const double TwoPi = 2d * Math.PI;
        private const double MinimumUniform = 1e-12d;
        private const double UniformScale = 1d / 9007199254740992d;

        public override string DisplayName => "Drift";

        public override DspPortKind OutputKind => DspPortKind.Control;

        /// <summary>Mean value the Ornstein-Uhlenbeck walk reverts toward.</summary>
        public float Center
        {
            get => _center;
            set => _center = AudioMath.ClampFinite(value, MinimumCenter, MaximumCenter, DefaultCenter);
        }

        /// <summary>Diffusion volatility (<c>sigma</c>) of the Ornstein-Uhlenbeck walk.</summary>
        public float Speed
        {
            get => _speed;
            set => _speed = AudioMath.ClampFinite(value, MinimumSpeed, MaximumSpeed, DefaultSpeed);
        }

        /// <summary>Correlation time (<c>1 / theta</c>) in seconds; larger values revert more slowly.</summary>
        public float MemorySeconds
        {
            get => _memorySeconds;
            set => _memorySeconds = AudioMath.ClampFinite(value, MinimumMemorySeconds, MaximumMemorySeconds, DefaultMemorySeconds);
        }

        /// <summary>Mean-reversion rate <c>theta = 1 / MemorySeconds</c> in inverse seconds.</summary>
        public float Theta => 1f / _memorySeconds;

        /// <summary>Theoretical stationary standard deviation <c>sigma / sqrt(2 * theta)</c> of the OU walk.</summary>
        public float StationarySpread => (float)(_speed / Math.Sqrt(2d * (1d / _memorySeconds)));

        /// <summary>Number of fractal smooth-noise octaves added on top of the OU walk (0 disables fractal octaves).</summary>
        public int Octaves
        {
            get => _octaves;
            set => _octaves = value < MinimumOctaves ? MinimumOctaves : (MaximumOctaves < value ? MaximumOctaves : value);
        }

        /// <summary>Integer frequency multiplier per fractal octave so octaves loop seamlessly over <see cref="LoopPeriodSeconds"/>.</summary>
        public int Lacunarity
        {
            get => _lacunarity;
            set => _lacunarity = value < MinimumLacunarity ? MinimumLacunarity : (MaximumLacunarity < value ? MaximumLacunarity : value);
        }

        /// <summary>Per-octave amplitude decay in [0, 1].</summary>
        public float Persistence
        {
            get => _persistence;
            set => _persistence = AudioMath.ClampFinite(value, 0f, 1f, DefaultPersistence);
        }

        /// <summary>Scale applied to the summed fractal octave signal.</summary>
        public float FractalAmount
        {
            get => _fractalAmount;
            set => _fractalAmount = AudioMath.ClampFinite(value, MinimumFractalAmount, MaximumFractalAmount, 0f);
        }

        /// <summary>Loop duration in seconds for the fractal octave layer.</summary>
        public float LoopPeriodSeconds
        {
            get => _loopPeriodSeconds;
            set => _loopPeriodSeconds = AudioMath.ClampFinite(value, MinimumLoopPeriodSeconds, MaximumLoopPeriodSeconds, DefaultLoopPeriodSeconds);
        }

        private float _center = DefaultCenter;
        private float _speed = DefaultSpeed;
        private float _memorySeconds = DefaultMemorySeconds;
        private int _octaves;
        private int _lacunarity = DefaultLacunarity;
        private float _persistence = DefaultPersistence;
        private float _fractalAmount;
        private float _loopPeriodSeconds = DefaultLoopPeriodSeconds;
        private SfxXoshiro256StarStar _rng;
        private bool _hasSpareGaussian;
        private double _spareGaussian;
        private double _state;
        private double _fractalPhase;
        private int _sampleRate;
        private int _channels;

        public DspDrift()
        {
            _rng = new SfxXoshiro256StarStar(Seed);
            RegisterParameter(
                new DspParameterDescriptor("center", "Center", MinimumCenter, MaximumCenter, DefaultCenter, DspParameterUnit.None, DspPortKind.Control),
                () => _center,
                value => Center = value
            );
            RegisterParameter(
                new DspParameterDescriptor("speed", "Speed", MinimumSpeed, MaximumSpeed, DefaultSpeed, DspParameterUnit.None, DspPortKind.Control),
                () => _speed,
                value => Speed = value
            );
            RegisterParameter(
                new DspParameterDescriptor(
                    "memorySeconds",
                    "Memory",
                    MinimumMemorySeconds,
                    MaximumMemorySeconds,
                    DefaultMemorySeconds,
                    DspParameterUnit.Seconds,
                    DspPortKind.Control
                ),
                () => _memorySeconds,
                value => MemorySeconds = value
            );
            RegisterParameter(
                new DspParameterDescriptor("octaves", "Octaves", MinimumOctaves, MaximumOctaves, 0f, DspParameterUnit.None, DspPortKind.Control),
                () => _octaves,
                value => Octaves = (int)Math.Round(AudioMath.ClampFinite(value, MinimumOctaves, MaximumOctaves, 0f))
            );
            RegisterParameter(
                new DspParameterDescriptor("lacunarity", "Lacunarity", MinimumLacunarity, MaximumLacunarity, DefaultLacunarity, DspParameterUnit.None, DspPortKind.Control),
                () => _lacunarity,
                value => Lacunarity = (int)Math.Round(AudioMath.ClampFinite(value, MinimumLacunarity, MaximumLacunarity, DefaultLacunarity))
            );
            RegisterParameter(
                new DspParameterDescriptor("persistence", "Persistence", 0f, 1f, DefaultPersistence, DspParameterUnit.None, DspPortKind.Control),
                () => _persistence,
                value => Persistence = value
            );
            RegisterParameter(
                new DspParameterDescriptor("fractalAmount", "Fractal Amount", MinimumFractalAmount, MaximumFractalAmount, 0f, DspParameterUnit.None, DspPortKind.Control),
                () => _fractalAmount,
                value => FractalAmount = value
            );
            RegisterParameter(
                new DspParameterDescriptor(
                    "loopPeriodSeconds",
                    "Loop Period",
                    MinimumLoopPeriodSeconds,
                    MaximumLoopPeriodSeconds,
                    DefaultLoopPeriodSeconds,
                    DspParameterUnit.Seconds,
                    DspPortKind.Control
                ),
                () => _loopPeriodSeconds,
                value => LoopPeriodSeconds = value
            );
        }

        private static double LatticeValue(ulong seed, int octave, int latticeIndex)
        {
            ulong hash = SfxRandomSeeds.Derive(seed, (ulong)octave, (ulong)latticeIndex);
            double u = (hash >> 11) * UniformScale;
            return (2d * u) - 1d;
        }

        private static double SmoothPeriodicNoise(ulong seed, int octave, double phase01, int period)
        {
            double scaled = phase01 * period;
            int k0 = (int)Math.Floor(scaled);
            double frac = scaled - k0;
            k0 %= period;
            if (k0 < 0)
            {
                k0 += period;
            }

            int k1 = k0 + 1;
            if (period <= k1)
            {
                k1 -= period;
            }

            double fade = frac * frac * frac * ((frac * ((6d * frac) - 15d)) + 10d);
            double v0 = LatticeValue(seed, octave, k0);
            double v1 = LatticeValue(seed, octave, k1);
            return v0 + ((v1 - v0) * fade);
        }

        public override void Reset()
        {
            _rng.Reset(Seed);
            _hasSpareGaussian = false;
            _spareGaussian = 0d;
            _state = _center;
            _fractalPhase = 0d;
        }

        public override void Process(float[] buffer, int offset, int count, int channels)
        {
            if (buffer == null || _sampleRate <= 0 || channels <= 0 || channels != _channels || offset < 0 || count <= 0 || count % channels != 0 || buffer.Length - count < offset)
            {
                return;
            }

            int frames = count / channels;
            double dt = 1d / _sampleRate;
            double center = _center;
            double theta = 1d / _memorySeconds;
            double sigma = _speed;

            // Exact discrete Ornstein-Uhlenbeck transition preserves stationary spread sigma / sqrt(2 * theta).
            double decay = Math.Exp(-theta * dt);
            double innovationScale = 0d < sigma ? (sigma / Math.Sqrt(2d * theta)) * Math.Sqrt(Math.Max(0d, 1d - (decay * decay))) : 0d;

            int octaves = _octaves;
            int lacunarity = _lacunarity;
            double persistence = _persistence;
            double fractalAmount = _fractalAmount;
            double fractalPhaseStep = dt / _loopPeriodSeconds;
            ulong seed = Seed;

            for (int frame = 0; frame < frames; ++frame)
            {
                if (0d < innovationScale)
                {
                    double gaussian = NextGaussian();
                    _state = center + ((_state - center) * decay) + (innovationScale * gaussian);
                }
                else
                {
                    _state = center + ((_state - center) * decay);
                }

                double output = _state;
                if (0 < octaves && 0d < fractalAmount)
                {
                    double phase01 = _fractalPhase;
                    double fractalSum = 0d;
                    double amplitude = 1d;
                    int period = BaseFractalCycles;
                    for (int octave = 0; octave < octaves; ++octave)
                    {
                        fractalSum += amplitude * SmoothPeriodicNoise(seed, octave, phase01, period);
                        amplitude *= persistence;
                        if (period <= int.MaxValue / lacunarity)
                        {
                            period *= lacunarity;
                        }
                    }

                    output += fractalAmount * fractalSum;
                }

                float sample = (float)output;
                int frameStart = offset + (frame * channels);
                for (int ch = 0; ch < channels; ++ch)
                {
                    buffer[frameStart + ch] = sample;
                }

                _fractalPhase += fractalPhaseStep;
                if (1d <= _fractalPhase)
                {
                    _fractalPhase -= Math.Floor(_fractalPhase);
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
            _hasSpareGaussian = false;
            _spareGaussian = 0d;
        }

        private double NextGaussian()
        {
            if (_hasSpareGaussian)
            {
                _hasSpareGaussian = false;
                return _spareGaussian;
            }

            double u1 = _rng.NextDouble();
            if (u1 < MinimumUniform)
            {
                u1 = MinimumUniform;
            }

            double u2 = _rng.NextDouble();
            double radius = Math.Sqrt(-2d * Math.Log(u1));
            double angle = TwoPi * u2;
            _spareGaussian = radius * Math.Sin(angle);
            _hasSpareGaussian = true;
            return radius * Math.Cos(angle);
        }
    }
}
