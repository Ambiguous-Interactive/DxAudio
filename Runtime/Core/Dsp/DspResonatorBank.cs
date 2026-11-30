namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>Bank of damped second-order modal resonators for metallic, wooden, and glass impacts.</summary>
    /// <remarks>
    /// Each mode runs as a coupled-form complex resonator with exact frequency <c>BaseFrequencyHz * ratio[m]</c> and
    /// per-sample amplitude decay <c>exp(ln(0.001) / (t60_m * sampleRate))</c>. Strikes excite the bank with a
    /// velocity-filtered click or windowed noise burst, so harder strikes sound both louder and brighter. Once every
    /// mode decays below the silence floor (and no later than 3x the longest T60 after excitation ends), the bank
    /// zeroes its state and reports <see cref="IsActive"/> as <see langword="false"/>.
    /// </remarks>
    public sealed class DspResonatorBank : DspSource
    {
        public const int MinimumModeCount = 1;
        public const int MaximumModeCount = 16;
        public const int DefaultModeCount = 8;
        public const float MinimumBaseFrequencyHz = 20f;
        public const float MaximumBaseFrequencyHz = 8_000f;
        public const float DefaultBaseFrequencyHz = 220f;
        public const float MinimumDecaySeconds = 0.01f;
        public const float MaximumDecaySeconds = 10f;
        public const float DefaultDecaySeconds = 0.6f;
        public const float MinimumExcitationSeconds = 0.0005f;
        public const float MaximumExcitationSeconds = 0.05f;
        public const float DefaultExcitationSeconds = 0.004f;
        public const float DefaultDampingSpread = 0.35f;
        public const float DefaultVelocity = 1f;

        private const double StretchedInharmonicity = 0.015d;
        private const double SilenceEnergyThreshold = 1e-14d;
        private const double MinimumVelocityCutoffHz = 400d;
        private const double VelocityCutoffRatio = 25d;
        private static readonly double LogThousandth = Math.Log(0.001d);

        private static readonly float[] MetalRatios = { 1.00f, 1.59f, 2.14f, 2.30f, 2.65f, 2.92f, 3.16f, 3.50f, 3.60f, 4.06f, 4.15f, 4.60f, 4.90f, 5.13f, 5.45f, 5.82f };

        private static readonly float[] WoodRatios = { 1.00f, 1.47f, 2.09f, 2.56f, 3.18f, 3.84f, 4.52f, 5.21f, 5.95f, 6.72f, 7.51f, 8.33f, 9.18f, 10.05f, 10.94f, 11.86f };

        private static readonly float[] GlassRatios = { 1.00f, 2.00f, 2.81f, 3.89f, 4.98f, 6.12f, 7.34f, 8.61f, 9.92f, 11.28f, 12.69f, 14.14f, 15.63f, 17.17f, 18.75f, 20.38f };

        public override string DisplayName => "Resonator Bank";

        public override bool IsActive => _active || 0 <= _pendingTriggerFrames;

        /// <summary>Number of active resonant modes, in [1, 16].</summary>
        public int ModeCount
        {
            get => _modeCount;
            set
            {
                int clamped = value < MinimumModeCount ? MinimumModeCount : (MaximumModeCount < value ? MaximumModeCount : value);
                if (clamped != _modeCount)
                {
                    _modeCount = clamped;
                    _coefficientsDirty = true;
                }
            }
        }

        /// <summary>Fundamental mode frequency in hertz.</summary>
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

        /// <summary>Built-in partial ratio table used when custom ratios are not set.</summary>
        public DspResonatorRatioSet RatioSet
        {
            get => _ratioSet;
            set
            {
                if (
                    value == DspResonatorRatioSet.Harmonic
                    || value == DspResonatorRatioSet.Stretched
                    || value == DspResonatorRatioSet.Metal
                    || value == DspResonatorRatioSet.Wood
                    || value == DspResonatorRatioSet.Glass
                )
                {
                    _ratioSet = value;
                    _useCustomRatios = false;
                    _coefficientsDirty = true;
                }
            }
        }

        /// <summary>Longest mode T60 decay time in seconds.</summary>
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

        /// <summary>Spectral tilt across higher modes in [-1, 1]; negative is darker, positive is brighter.</summary>
        public float BrightnessTilt
        {
            get => _brightnessTilt;
            set
            {
                float clamped = AudioMath.ClampFinite(value, -1f, 1f, 0f);
                if (clamped != _brightnessTilt)
                {
                    _brightnessTilt = clamped;
                    _coefficientsDirty = true;
                }
            }
        }

        /// <summary>How much faster higher modes decay relative to the fundamental, in [0, 1].</summary>
        public float DampingSpread
        {
            get => _dampingSpread;
            set
            {
                float clamped = AudioMath.ClampFinite(value, 0f, 1f, DefaultDampingSpread);
                if (clamped != _dampingSpread)
                {
                    _dampingSpread = clamped;
                    _coefficientsDirty = true;
                }
            }
        }

        /// <summary>Excitation impulse shape used on each strike.</summary>
        public DspResonatorExcitation Excitation
        {
            get => _excitation;
            set
            {
                if (value == DspResonatorExcitation.NoiseBurst || value == DspResonatorExcitation.Click)
                {
                    _excitation = value;
                }
            }
        }

        /// <summary>Duration of the noise-burst excitation in seconds.</summary>
        public float ExcitationDurationSeconds
        {
            get => _excitationDurationSeconds;
            set => _excitationDurationSeconds = AudioMath.ClampFinite(value, MinimumExcitationSeconds, MaximumExcitationSeconds, DefaultExcitationSeconds);
        }

        /// <summary>Default strike velocity in [0, 1] used by <see cref="Trigger(int)"/>.</summary>
        public float Velocity
        {
            get => _velocity;
            set => _velocity = AudioMath.ClampFinite(value, 0f, 1f, DefaultVelocity);
        }

        private int _modeCount = DefaultModeCount;
        private float _baseFrequencyHz = DefaultBaseFrequencyHz;
        private DspResonatorRatioSet _ratioSet = DspResonatorRatioSet.Metal;
        private float _decaySeconds = DefaultDecaySeconds;
        private float _brightnessTilt;
        private float _dampingSpread = DefaultDampingSpread;
        private DspResonatorExcitation _excitation = DspResonatorExcitation.NoiseBurst;
        private float _excitationDurationSeconds = DefaultExcitationSeconds;
        private float _velocity = DefaultVelocity;

        private readonly float[] _customRatios = new float[MaximumModeCount];
        private int _customRatioCount;
        private bool _useCustomRatios;

        private readonly double[] _modeA = new double[MaximumModeCount];
        private readonly double[] _modeB = new double[MaximumModeCount];
        private readonly double[] _modeGain = new double[MaximumModeCount];
        private readonly double[] _modeEnergyScale = new double[MaximumModeCount];
        private readonly double[] _modeX = new double[MaximumModeCount];
        private readonly double[] _modeY = new double[MaximumModeCount];

        private SfxXoshiro256StarStar _rng;
        private int _sampleRate;
        private int _channels;
        private bool _coefficientsDirty = true;
        private bool _active;
        private int _pendingTriggerFrames = -1;
        private float _pendingVelocity = DefaultVelocity;
        private int _excitationTotalFrames;
        private int _excitationIndex;
        private DspResonatorExcitation _activeExcitation = DspResonatorExcitation.NoiseBurst;
        private double _excitationLevel;
        private double _excitationLpAlpha;
        private double _excitationLpState;

        public DspResonatorBank()
        {
            _rng = new SfxXoshiro256StarStar(0UL);
        }

        /// <summary>Installs custom positive partial ratios (1 to 16) and overrides <see cref="RatioSet"/>.</summary>
        /// <returns><see langword="false"/> when <paramref name="ratios"/> is empty, exceeds 16 entries, contains non-positive or non-finite values, or would extrapolate past <see cref="float.MaxValue"/>.</returns>
        public bool TrySetCustomRatios(float[] ratios)
        {
            if (ratios == null)
            {
                return false;
            }

            int count = ratios.Length;
            if (count == 0 || MaximumModeCount < count)
            {
                return false;
            }

            foreach (float ratio in ratios)
            {
                if (!AudioMath.IsFinite(ratio) || ratio <= 0f)
                {
                    return false;
                }
            }

            double maxExtrapolated = ratios[count - 1] * (1d + (0.25d * (MaximumModeCount - count)));
            if (float.MaxValue < maxExtrapolated)
            {
                return false;
            }

            Array.Copy(ratios, 0, _customRatios, 0, count);
            _customRatioCount = count;
            _useCustomRatios = true;
            _coefficientsDirty = true;
            return true;
        }

        /// <summary>Reverts from custom ratios back to the selected <see cref="RatioSet"/>.</summary>
        public void ClearCustomRatios()
        {
            _useCustomRatios = false;
            _coefficientsDirty = true;
        }

        /// <summary>Copies the active partial ratios into <paramref name="destination"/> and returns the number written.</summary>
        public int CopyModeRatios(float[] destination)
        {
            if (destination == null || destination.Length == 0)
            {
                return 0;
            }

            int count = Math.Min(_modeCount, destination.Length);
            for (int mode = 0; mode < count; ++mode)
            {
                destination[mode] = GetRatio(mode);
            }

            return count;
        }

        public override void Trigger(int sampleOffset)
        {
            Trigger(sampleOffset, _velocity);
        }

        /// <summary>Schedules a strike at <paramref name="sampleOffset"/> frames with explicit strike <paramref name="velocity"/> in [0, 1].</summary>
        public void Trigger(int sampleOffset, float velocity)
        {
            _pendingTriggerFrames = sampleOffset < 0 ? 0 : sampleOffset;
            _pendingVelocity = AudioMath.ClampFinite(velocity, 0f, 1f, DefaultVelocity);
        }

        public override void Process(float[] buffer, int offset, int count, int channels)
        {
            if (buffer == null || _sampleRate <= 0 || channels <= 0 || channels != _channels || offset < 0 || count <= 0 || count % channels != 0 || buffer.Length - count < offset)
            {
                return;
            }

            if (_coefficientsDirty)
            {
                RebuildCoefficients();
            }

            int frames = count / channels;
            if (!_active && _pendingTriggerFrames < 0)
            {
                Array.Clear(buffer, offset, count);
                return;
            }

            int modeCount = _modeCount;
            double[] modeA = _modeA;
            double[] modeB = _modeB;
            double[] modeGain = _modeGain;
            double[] modeEnergyScale = _modeEnergyScale;
            double[] modeX = _modeX;
            double[] modeY = _modeY;

            for (int frame = 0; frame < frames; ++frame)
            {
                if (_pendingTriggerFrames == 0)
                {
                    _pendingTriggerFrames = -1;
                    StartStrike(_pendingVelocity);
                }
                else if (0 < _pendingTriggerFrames)
                {
                    --_pendingTriggerFrames;
                }

                if (!_active)
                {
                    int silentOffset = offset + (frame * channels);
                    for (int channel = 0; channel < channels; ++channel)
                    {
                        buffer[silentOffset + channel] = 0f;
                    }

                    continue;
                }

                double rawExcitation = 0d;
                if (_excitationIndex < _excitationTotalFrames)
                {
                    if (_activeExcitation == DspResonatorExcitation.Click)
                    {
                        rawExcitation = _excitationIndex == 0 ? _excitationLevel : 0d;
                    }
                    else
                    {
                        double white = (2d * _rng.NextDouble()) - 1d;
                        double window = Math.Sin((Math.PI * (_excitationIndex + 0.5d)) / _excitationTotalFrames);
                        rawExcitation = white * window * _excitationLevel;
                    }

                    ++_excitationIndex;
                }

                // Velocity-tracked 1-pole low-pass shapes excitation brightness.
                _excitationLpState += _excitationLpAlpha * (rawExcitation - _excitationLpState);
                double exc = _excitationLpState;

                double sum = 0d;
                double maxEnergy = 0d;
                for (int mode = 0; mode < modeCount; ++mode)
                {
                    double x = modeX[mode];
                    double y = modeY[mode];
                    double a = modeA[mode];
                    double b = modeB[mode];
                    double nextX = (a * x) - (b * y) + (modeGain[mode] * exc);
                    double nextY = (b * x) + (a * y);
                    modeX[mode] = nextX;
                    modeY[mode] = nextY;

                    // First-difference output places an exact zero at DC without introducing a slow blocker pole.
                    sum += nextY - y;

                    double energy = ((nextX * nextX) + (nextY * nextY)) * modeEnergyScale[mode];
                    if (maxEnergy < energy)
                    {
                        maxEnergy = energy;
                    }
                }

                float sample = (float)sum;
                int frameOffset = offset + (frame * channels);
                for (int channel = 0; channel < channels; ++channel)
                {
                    buffer[frameOffset + channel] = sample;
                }

                if (_excitationTotalFrames <= _excitationIndex && maxEnergy < SilenceEnergyThreshold)
                {
                    SilenceResonators();
                }
            }
        }

        public override void Reset()
        {
            _rng.Reset(Seed);
            _pendingTriggerFrames = -1;
            _pendingVelocity = _velocity;
            SilenceResonators();
        }

        public override bool TrySetParameter(string parameterKey, float value)
        {
            if (string.IsNullOrEmpty(parameterKey) || !AudioMath.IsFinite(value))
            {
                return false;
            }

            if (string.Equals(parameterKey, "trigger", StringComparison.Ordinal))
            {
                if (0f < value)
                {
                    Trigger(0, value);
                }

                return true;
            }

            if (string.Equals(parameterKey, "baseFrequencyHz", StringComparison.Ordinal))
            {
                BaseFrequencyHz = value;
                return true;
            }

            if (string.Equals(parameterKey, "decaySeconds", StringComparison.Ordinal))
            {
                DecaySeconds = value;
                return true;
            }

            if (string.Equals(parameterKey, "brightnessTilt", StringComparison.Ordinal))
            {
                BrightnessTilt = value;
                return true;
            }

            if (string.Equals(parameterKey, "dampingSpread", StringComparison.Ordinal))
            {
                DampingSpread = value;
                return true;
            }

            if (string.Equals(parameterKey, "excitationDurationSeconds", StringComparison.Ordinal))
            {
                ExcitationDurationSeconds = value;
                return true;
            }

            if (string.Equals(parameterKey, "velocity", StringComparison.Ordinal))
            {
                Velocity = value;
                return true;
            }

            return base.TrySetParameter(parameterKey, value);
        }

        public override bool TryGetParameter(string parameterKey, out float value)
        {
            if (string.Equals(parameterKey, "baseFrequencyHz", StringComparison.Ordinal))
            {
                value = _baseFrequencyHz;
                return true;
            }

            if (string.Equals(parameterKey, "decaySeconds", StringComparison.Ordinal))
            {
                value = _decaySeconds;
                return true;
            }

            if (string.Equals(parameterKey, "brightnessTilt", StringComparison.Ordinal))
            {
                value = _brightnessTilt;
                return true;
            }

            if (string.Equals(parameterKey, "dampingSpread", StringComparison.Ordinal))
            {
                value = _dampingSpread;
                return true;
            }

            if (string.Equals(parameterKey, "excitationDurationSeconds", StringComparison.Ordinal))
            {
                value = _excitationDurationSeconds;
                return true;
            }

            if (string.Equals(parameterKey, "velocity", StringComparison.Ordinal))
            {
                value = _velocity;
                return true;
            }

            value = 0f;
            return false;
        }

        protected override void PrepareCore(int sampleRate, int maxBlockSize, int channels)
        {
            _sampleRate = sampleRate;
            _channels = channels;
            _coefficientsDirty = true;
            RebuildCoefficients();
            Reset();
        }

        protected override void OnSeedChanged(ulong seed)
        {
            _rng.Reset(seed);
        }

        private void StartStrike(float velocity)
        {
            if (velocity <= 0f)
            {
                return;
            }

            _active = true;
            _excitationIndex = 0;
            _activeExcitation = _excitation;

            double cutoffHz = MinimumVelocityCutoffHz * Math.Pow(VelocityCutoffRatio, velocity);
            double nyquistLimit = _sampleRate * 0.45d;
            if (nyquistLimit < cutoffHz)
            {
                cutoffHz = nyquistLimit;
            }

            _excitationLpAlpha = 1d - Math.Exp((-2d * Math.PI * cutoffHz) / _sampleRate);
            if (_activeExcitation == DspResonatorExcitation.Click)
            {
                _excitationTotalFrames = 1;
                _excitationLevel = velocity;
            }
            else
            {
                int burstFrames = Math.Max(1, (int)Math.Round((double)_excitationDurationSeconds * _sampleRate, MidpointRounding.AwayFromZero));
                _excitationTotalFrames = burstFrames;
                _excitationLevel = velocity / Math.Sqrt(burstFrames);
            }
        }

        private void SilenceResonators()
        {
            Array.Clear(_modeX, 0, MaximumModeCount);
            Array.Clear(_modeY, 0, MaximumModeCount);
            _excitationTotalFrames = 0;
            _excitationIndex = 0;
            _excitationLpState = 0d;
            _active = false;
        }

        private void RebuildCoefficients()
        {
            _coefficientsDirty = false;
            if (_sampleRate <= 0)
            {
                return;
            }

            int modeCount = _modeCount;
            double maxModeHz = _sampleRate * 0.45d;
            double weightSum = 0d;
            double tiltExponent = _brightnessTilt - 0.5d;
            double spreadDenominator = Math.Max(1, modeCount - 1);

            for (int mode = 0; mode < modeCount; ++mode)
            {
                double ratio = GetRatio(mode);
                double frequencyHz = _baseFrequencyHz * ratio;
                if (frequencyHz <= 0d || maxModeHz <= frequencyHz)
                {
                    _modeA[mode] = 0d;
                    _modeB[mode] = 0d;
                    _modeGain[mode] = 0d;
                    _modeEnergyScale[mode] = 0d;
                    _modeX[mode] = 0d;
                    _modeY[mode] = 0d;
                    continue;
                }

                double normalizedIndex = mode / spreadDenominator;
                double t60 = _decaySeconds / (1d + (3d * _dampingSpread * normalizedIndex));

                double decayCoeff = Math.Exp(LogThousandth / (t60 * _sampleRate));
                double omega = (2d * Math.PI * frequencyHz) / _sampleRate;
                _modeA[mode] = decayCoeff * Math.Cos(omega);
                _modeB[mode] = decayCoeff * Math.Sin(omega);

                // Normalize by |1 - exp(-j*omega)| = 2*sin(omega/2) so first-difference output preserves spectral tilt.
                double diffGain = 2d * Math.Sin(0.5d * omega);
                _modeEnergyScale[mode] = diffGain * diffGain;
                double weight = Math.Pow(ratio, tiltExponent);
                _modeGain[mode] = weight / diffGain;
                weightSum += weight;
            }

            if (0d < weightSum)
            {
                double scale = 0.85d / weightSum;
                for (int mode = 0; mode < modeCount; ++mode)
                {
                    _modeGain[mode] *= scale;
                }
            }

            for (int mode = modeCount; mode < MaximumModeCount; ++mode)
            {
                _modeA[mode] = 0d;
                _modeB[mode] = 0d;
                _modeGain[mode] = 0d;
                _modeEnergyScale[mode] = 0d;
                _modeX[mode] = 0d;
                _modeY[mode] = 0d;
            }
        }

        private float GetRatio(int mode)
        {
            if (_useCustomRatios)
            {
                if (mode < _customRatioCount)
                {
                    return _customRatios[mode];
                }

                return _customRatios[_customRatioCount - 1] * (1f + (0.25f * (mode - _customRatioCount + 1)));
            }

            switch (_ratioSet)
            {
                case DspResonatorRatioSet.Stretched:
                {
                    double k = mode + 1;
                    return (float)(k * Math.Sqrt(1d + (StretchedInharmonicity * ((k * k) - 1d))));
                }

                case DspResonatorRatioSet.Metal:
                {
                    return MetalRatios[mode];
                }

                case DspResonatorRatioSet.Wood:
                {
                    return WoodRatios[mode];
                }

                case DspResonatorRatioSet.Glass:
                {
                    return GlassRatios[mode];
                }

                default:
                {
                    return mode + 1;
                }
            }
        }
    }
}
