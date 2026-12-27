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

        private const double SilenceEnergyThreshold = 1e-14d;
        private const double MinimumVelocityCutoffHz = 400d;
        private const double VelocityCutoffRatio = 25d;

        public override string DisplayName => "Resonator Bank";

        public override bool IsActive => _active || 0 <= _pendingTriggerFrames;

        /// <summary>Number of active resonant modes, in [1, 16].</summary>
        public int ModeCount
        {
            get => _modes.ModeCount;
            set => _modes.ModeCount = value;
        }

        /// <summary>Fundamental mode frequency in hertz.</summary>
        public float BaseFrequencyHz
        {
            get => _modes.BaseFrequencyHz;
            set => _modes.BaseFrequencyHz = value;
        }

        /// <summary>Built-in partial ratio table used when custom ratios are not set.</summary>
        public DspResonatorRatioSet RatioSet
        {
            get => _modes.RatioSet;
            set => _modes.RatioSet = value;
        }

        /// <summary>Longest mode T60 decay time in seconds.</summary>
        public float DecaySeconds
        {
            get => _modes.DecaySeconds;
            set => _modes.DecaySeconds = value;
        }

        /// <summary>Spectral tilt across higher modes in [-1, 1]; negative is darker, positive is brighter.</summary>
        public float BrightnessTilt
        {
            get => _modes.BrightnessTilt;
            set => _modes.BrightnessTilt = value;
        }

        /// <summary>How much faster higher modes decay relative to the fundamental, in [0, 1].</summary>
        public float DampingSpread
        {
            get => _modes.DampingSpread;
            set => _modes.DampingSpread = value;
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

        internal DspModes Modes => _modes;

        private readonly DspModes _modes = new();
        private DspResonatorExcitation _excitation = DspResonatorExcitation.NoiseBurst;
        private float _excitationDurationSeconds = DefaultExcitationSeconds;
        private float _velocity = DefaultVelocity;

        private readonly double[] _modeA = new double[MaximumModeCount];
        private readonly double[] _modeB = new double[MaximumModeCount];
        private readonly double[] _modeGain = new double[MaximumModeCount];
        private readonly double[] _modeEnergyScale = new double[MaximumModeCount];
        private readonly double[] _modeX = new double[MaximumModeCount];
        private readonly double[] _modeY = new double[MaximumModeCount];

        private SfxXoshiro256StarStar _rng;
        private int _sampleRate;
        private int _channels;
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
            _rng = new SfxXoshiro256StarStar(Seed);
            _modes.RegisterParameters(RegisterParameter);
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
            RegisterWriteOnlyParameter(new DspParameterDescriptor("trigger", "Trigger", 0f, 1f, 0f, DspParameterUnit.None, DspPortKind.Control, true), HandleTriggerParameter);
        }

        /// <summary>Installs custom positive partial ratios (1 to 16) and overrides <see cref="RatioSet"/>.</summary>
        /// <returns><see langword="false"/> when <paramref name="ratios"/> is empty, exceeds 16 entries, contains non-positive or non-finite values, or would extrapolate past <see cref="float.MaxValue"/>.</returns>
        public bool TrySetCustomRatios(float[] ratios)
        {
            return _modes.TrySetCustomRatios(ratios);
        }

        /// <summary>Reverts from custom ratios back to the selected <see cref="RatioSet"/>.</summary>
        public void ClearCustomRatios()
        {
            _modes.ClearCustomRatios();
        }

        /// <summary>Copies the active partial ratios into <paramref name="destination"/> and returns the number written.</summary>
        public int CopyModeRatios(float[] destination)
        {
            return _modes.CopyRatios(destination);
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

            UpdateModes();
            int frames = count / channels;
            if (!_active && _pendingTriggerFrames < 0)
            {
                Array.Clear(buffer, offset, count);
                return;
            }

            int modeCount = _modes.ModeCount;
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

        protected override void PrepareCore(int sampleRate, int maxBlockSize, int channels)
        {
            _sampleRate = sampleRate;
            _channels = channels;
            UpdateModes();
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
                int burstFrames = AudioMath.RoundToInt((double)_excitationDurationSeconds * _sampleRate, 1, int.MaxValue, MidpointRounding.AwayFromZero);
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

        /// <summary>Turns the settings into the gains of the loop, after a change of a setting or the sample rate.</summary>
        private void UpdateModes()
        {
            if (!_modes.TryUpdate(_sampleRate, out DspModes.Mode[] modes))
            {
                return;
            }

            double weightSum = 0d;
            for (int index = 0; index < MaximumModeCount; ++index)
            {
                DspModes.Mode mode = modes[index];
                if (mode.Weight == 0d)
                {
                    _modeA[index] = 0d;
                    _modeB[index] = 0d;
                    _modeGain[index] = 0d;
                    _modeEnergyScale[index] = 0d;
                    _modeX[index] = 0d;
                    _modeY[index] = 0d;
                    continue;
                }

                double decayCoeff = Math.Exp(mode.LogDecay);
                _modeA[index] = decayCoeff * Math.Cos(mode.Turn);
                _modeB[index] = decayCoeff * Math.Sin(mode.Turn);

                // Normalize by |1 - exp(-j*omega)| = 2*sin(omega/2) so first-difference output preserves spectral tilt.
                double diffGain = 2d * Math.Sin(0.5d * mode.Turn);
                _modeEnergyScale[index] = diffGain * diffGain;
                _modeGain[index] = mode.Weight / diffGain;
                weightSum += mode.Weight;
            }

            if (0d < weightSum)
            {
                double scale = 0.85d / weightSum;
                for (int index = 0; index < MaximumModeCount; ++index)
                {
                    _modeGain[index] *= scale;
                }
            }
        }
    }
}
