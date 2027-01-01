namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>Bank of damped second-order modal resonators for metallic, wooden, and glass impacts, or for a glass or a bowl that sings under a bow.</summary>
    /// <remarks>
    /// Each mode runs as a coupled-form complex resonator with exact frequency <c>BaseFrequencyHz * ratio[m]</c> and
    /// per-sample amplitude decay <c>exp(ln(0.001) / (t60_m * sampleRate))</c>. Strikes excite the bank with a
    /// velocity-filtered click or windowed noise burst, so harder strikes sound both louder and brighter. Once every
    /// mode decays below the silence floor (and no later than 3x the longest T60 after excitation ends), the bank
    /// zeroes its state and reports <see cref="IsActive"/> as <see langword="false"/>.
    ///
    /// A bow moves for as long as the gate is open: at 0.5 or above on the <c>gate</c> parameter, or through
    /// <see cref="SetGate"/>. It takes each mode to its own level and holds it there, and the modes fade in their own time
    /// when the gate closes. A strike sounds with the bow or without it. When a wire or a knob moves the gate, a clip does
    /// not strike the bank at its start.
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
        public const float DefaultBowPressure = 0.5f;
        public const float DefaultBowVelocity = 0.5f;

        private const double SilenceEnergyThreshold = 1e-14d;

        // The level of all modes together at the fastest bow, as the peak of one tone with the same power.
        private const double BowLevel = 0.5d;

        // The lightest bow takes 2 seconds to 90% of its level, and the hardest one a hundredth of that.
        private const double SlowestSwellSeconds = 2d;
        private const double FastestSwell = 0.01d;

        // The bow starts a silent mode at this part of its level, which is 60 dB below it.
        private const double FirstBowLevel = 0.001d;

        // Far below what can be heard. The bow holds no mode lower and counts none as lower, so it does not divide by zero.
        private const double FaintLevel = 1e-30d;

        // Far below the smallest float, so clearing a removed mode below this squared state changes no sample and avoids subnormals.
        private const double SilentStateSquared = 1e-200d;

        private const double MinimumVelocityCutoffHz = 400d;
        private const double VelocityCutoffRatio = 25d;

        private static readonly double LogTenth = Math.Log(0.1d);

        public override string DisplayName => "Resonator Bank";

        /// <summary>Whether a mode still rings, a strike is due or the gate is open.</summary>
        public override bool IsActive => _active || _isGateOpen || 0 <= _pendingTriggerFrames;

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

        /// <summary>How hard the bow presses, from 0 to 1. A harder bow starts faster and sounds brighter.</summary>
        /// <remarks>
        /// The sound reaches 90% of its level within 2 seconds at 0, 0.2 seconds at 0.5 and 0.02 seconds at 1. At 1 the modes
        /// have the balance of a strike, and at 0 each octave above the first mode is 12 dB quieter than that.
        /// </remarks>
        public float BowPressure
        {
            get => _bowPressure;
            set => _bowPressure = AudioMath.ClampFinite(value, 0f, 1f, DefaultBowPressure);
        }

        /// <summary>How fast the bow moves, from 0 to 1, which sets how loud the modes sing. A bow that stands still at 0 stops them.</summary>
        /// <remarks>
        /// At 1 the modes together have the loudness of a sine wave at half of full scale, for any pitch, ratio set and pressure, but many
        /// modes can have peaks above full scale. Modes that fade within a few cycles are quieter, because they swell for a moment when the
        /// gate closes. Modes with the same custom ratio can add up or cancel.
        /// </remarks>
        public float BowVelocity
        {
            get => _bowVelocity;
            set => _bowVelocity = AudioMath.ClampFinite(value, 0f, 1f, DefaultBowVelocity);
        }

        internal DspModes Modes => _modes;

        private readonly DspModes _modes = new();
        private DspResonatorExcitation _excitation = DspResonatorExcitation.NoiseBurst;
        private float _excitationDurationSeconds = DefaultExcitationSeconds;
        private float _velocity = DefaultVelocity;
        private float _bowPressure = DefaultBowPressure;
        private float _bowVelocity = DefaultBowVelocity;

        private readonly double[] _modeA = new double[MaximumModeCount];
        private readonly double[] _modeB = new double[MaximumModeCount];
        private readonly double[] _modeTurn = new double[MaximumModeCount];
        private readonly double[] _modeGain = new double[MaximumModeCount];
        private readonly double[] _modeEnergyScale = new double[MaximumModeCount];
        private readonly double[] _modeX = new double[MaximumModeCount];
        private readonly double[] _modeY = new double[MaximumModeCount];
        private int _activeMask;
        private int _activeModeCount;
        private bool _hasFadingModes;

        // What the bow adds to each mode in a frame, and _modeA and _modeB with that. The bow also makes every mode keep _bowKeep of its level.
        private readonly double[] _bowPush = new double[MaximumModeCount];
        private readonly double[] _bowedA = new double[MaximumModeCount];
        private readonly double[] _bowedB = new double[MaximumModeCount];
        private double _bowKeep;
        private float _heldPressure;
        private float _heldVelocity;
        private bool _isGateOpen;
        private bool _isBowed;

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
            RegisterParameter(new DspParameterDescriptor("bowPressure", "Bow Pressure", 0f, 1f, DefaultBowPressure), () => _bowPressure, value => BowPressure = value);
            RegisterParameter(new DspParameterDescriptor("bowVelocity", "Bow Velocity", 0f, 1f, DefaultBowVelocity), () => _bowVelocity, value => BowVelocity = value);
            RegisterWriteOnlyParameter(new DspParameterDescriptor("gate", "Gate", 0f, 1f, 0f, isGate: true), value => SetGate(0.5f <= value));
            RegisterWriteOnlyParameter(new DspParameterDescriptor("trigger", "Trigger", 0f, 1f, 0f, DspParameterUnit.None, DspPortKind.Control, true), HandleTriggerParameter);
        }

        /// <summary>The square of how loud a mode rings for its size, which is how far it moves in a frame with no bow and no strike.</summary>
        private static double RingLevelSquared(double a, double b)
        {
            return ((1d - a) * (1d - a)) + (b * b);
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

        /// <summary>Opens or closes the gate from the next frame. The bow moves while it is open, and the modes fade in their own time when it closes.</summary>
        public void SetGate(bool isOpen)
        {
            _isGateOpen = isOpen;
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

            bool isTuned = _modes.TryUpdate(_sampleRate, out DspModes.Mode[] modes);
            if (isTuned)
            {
                Tune(modes);
            }

            // Another thread can move the bow at any time, so each setting is read once.
            bool isBowed = _isGateOpen;
            float pressure = _bowPressure;
            float velocity = _bowVelocity;
            if (isBowed && (isTuned || !_isBowed || pressure != _heldPressure || velocity != _heldVelocity))
            {
                HoldBow(modes, pressure, velocity);
            }

            _isBowed = isBowed;
            int frames = count / channels;
            if (!_active && _pendingTriggerFrames < 0)
            {
                Array.Clear(buffer, offset, count);
                return;
            }

            int modeCount = _hasFadingModes ? CountModes() : _activeModeCount;
            double[] modeA = isBowed ? _bowedA : _modeA;
            double[] modeB = isBowed ? _bowedB : _modeB;
            double[] modeGain = _modeGain;
            double[] modeEnergyScale = _modeEnergyScale;
            double[] modeX = _modeX;
            double[] modeY = _modeY;
            bool isSinging = isBowed && 0f < velocity && _activeMask != 0;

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
                else if (_excitationLpState * _excitationLpState < FaintLevel * FaintLevel)
                {
                    // The strike is over, and math on ever smaller numbers is slow on some processors.
                    _excitationLpState = 0d;
                }

                // Velocity-tracked 1-pole low-pass shapes excitation brightness.
                _excitationLpState += _excitationLpAlpha * (rawExcitation - _excitationLpState);
                double exc = _excitationLpState;

                if (isBowed)
                {
                    PullModes(modeCount);
                }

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

                if (!isSinging && _excitationTotalFrames <= _excitationIndex && maxEnergy < SilenceEnergyThreshold)
                {
                    SilenceResonators();
                }
            }

            if (_hasFadingModes && _active)
            {
                ClearSilentFadingModes(modeCount);
            }
        }

        public override void Reset()
        {
            _rng.Reset(Seed);
            _pendingTriggerFrames = -1;
            _pendingVelocity = _velocity;
            _isGateOpen = false;
            _isBowed = false;
            SilenceResonators();
        }

        protected override void PrepareCore(int sampleRate, int maxBlockSize, int channels)
        {
            _sampleRate = sampleRate;
            _channels = channels;
            if (_modes.TryUpdate(sampleRate, out DspModes.Mode[] modes))
            {
                Array.Clear(_modeTurn, 0, MaximumModeCount);
                Tune(modes);
            }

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
            if (_hasFadingModes)
            {
                int activeMask = _activeMask;
                for (int mode = 0; mode < MaximumModeCount; ++mode)
                {
                    if ((activeMask & (1 << mode)) == 0)
                    {
                        _modeA[mode] = 0d;
                        _modeB[mode] = 0d;
                        _modeEnergyScale[mode] = 0d;
                    }
                }
            }

            _excitationTotalFrames = 0;
            _excitationIndex = 0;
            _excitationLpState = 0d;
            _hasFadingModes = false;
            _active = false;
        }

        private void ClearSilentFadingModes(int modeCount)
        {
            int activeMask = _activeMask;
            bool anyFading = false;
            for (int mode = 0; mode < modeCount; ++mode)
            {
                if ((activeMask & (1 << mode)) != 0)
                {
                    continue;
                }

                double x = _modeX[mode];
                double y = _modeY[mode];
                if ((x * x) + (y * y) < SilentStateSquared)
                {
                    _modeX[mode] = 0d;
                    _modeY[mode] = 0d;
                    _modeA[mode] = 0d;
                    _modeB[mode] = 0d;
                    _modeEnergyScale[mode] = 0d;
                }
                else
                {
                    anyFading = true;
                }
            }

            _hasFadingModes = anyFading;
        }

        /// <summary>Turns the settings into the gains of the loop, after a change of a setting or the sample rate.</summary>
        private void Tune(DspModes.Mode[] modes)
        {
            double weightSum = 0d;
            int activeMask = 0;
            int activeModeCount = 0;
            bool hasFadingModes = false;
            for (int index = 0; index < MaximumModeCount; ++index)
            {
                DspModes.Mode mode = modes[index];
                if (mode.Weight == 0d)
                {
                    _modeGain[index] = 0d;
                    double previousTurn = _modeTurn[index];
                    if (previousTurn == 0d || (_modeX[index] == 0d && _modeY[index] == 0d))
                    {
                        _modeA[index] = 0d;
                        _modeB[index] = 0d;
                        _modeEnergyScale[index] = 0d;
                        _modeX[index] = 0d;
                        _modeY[index] = 0d;
                        continue;
                    }

                    // A mode that is taken away keeps its pitch and fades at its decay (or the last mode's decay beyond ModeCount), without new strikes or bow.
                    hasFadingModes = true;
                    double fadingDecay = Math.Exp(mode.LogDecay);
                    double fadingA = fadingDecay * Math.Cos(previousTurn);
                    double fadingB = fadingDecay * Math.Sin(previousTurn);
                    double fadingDiffGain = 2d * Math.Sin(0.5d * previousTurn);
                    double fadingEnergyScale = fadingDiffGain * fadingDiffGain;
                    double fadingScale = Math.Sqrt(
                        Math.Min(_modeEnergyScale[index] / fadingEnergyScale, RingLevelSquared(_modeA[index], _modeB[index]) / RingLevelSquared(fadingA, fadingB))
                    );
                    _modeX[index] *= fadingScale;
                    _modeY[index] *= fadingScale;
                    _modeA[index] = fadingA;
                    _modeB[index] = fadingB;
                    _modeEnergyScale[index] = fadingEnergyScale;
                    continue;
                }

                activeMask |= 1 << index;
                activeModeCount = index + 1;
                double decayCoeff = Math.Exp(mode.LogDecay);
                double a = decayCoeff * Math.Cos(mode.Turn);
                double b = decayCoeff * Math.Sin(mode.Turn);

                // Normalize by |1 - exp(-j*omega)| = 2*sin(omega/2) so first-difference output preserves spectral tilt.
                double diffGain = 2d * Math.Sin(0.5d * mode.Turn);
                double energyScale = diffGain * diffGain;

                // A ringing mode is as loud at its new pitch as it was at the old one. A decay of less than a cycle would also make it louder, so that is taken off.
                double sameLevel = Math.Sqrt(Math.Min(_modeEnergyScale[index] / energyScale, RingLevelSquared(_modeA[index], _modeB[index]) / RingLevelSquared(a, b)));
                _modeX[index] *= sameLevel;
                _modeY[index] *= sameLevel;
                _modeTurn[index] = mode.Turn;
                _modeA[index] = a;
                _modeB[index] = b;
                _modeEnergyScale[index] = energyScale;
                _modeGain[index] = mode.Weight / diffGain;
                weightSum += mode.Weight;
            }

            _activeMask = activeMask;
            _activeModeCount = activeModeCount;
            _hasFadingModes = hasFadingModes;
            if (0d < weightSum)
            {
                double scale = 0.85d / weightSum;
                for (int index = 0; index < MaximumModeCount; ++index)
                {
                    _modeGain[index] *= scale;
                }
            }
        }

        /// <summary>Turns the settings of the bow into the level that it takes each mode to, and how fast.</summary>
        /// <remarks>
        /// In each frame, the distance of a mode from its level becomes <c>decay * _bowKeep</c> of what it was. The friction of a real
        /// bow does the same to one mode over many cycles, but its modes also push each other off their pitch and level.
        /// </remarks>
        private void HoldBow(DspModes.Mode[] modes, float pressure, float velocity)
        {
            _heldPressure = pressure;
            _heldVelocity = velocity;
            _bowKeep = Math.Exp(LogTenth / (SlowestSwellSeconds * Math.Pow(FastestSwell, pressure) * _sampleRate));
            double lowestTurn = DspModes.LowestTurn(_sampleRate);
            int modeCount = _modes.TunedModeCount;
            double power = 0d;
            for (int index = 0; index < MaximumModeCount; ++index)
            {
                DspModes.Mode mode = modes[index];
                double weight = mode.Weight == 0d || mode.Turn < lowestTurn ? 0d : mode.Weight * Math.Pow(mode.Turn, (2d * pressure) - 2d);
                _bowPush[index] = weight;
                power += weight * weight;
            }

            double scale = power == 0d ? 0d : (BowLevel * velocity) / Math.Sqrt(power);
            for (int index = 0; index < MaximumModeCount; ++index)
            {
                DspModes.Mode mode = modes[index];
                if (mode.Weight == 0d)
                {
                    _bowPush[index] = 0d;
                    _bowedA[index] = _modeA[index];
                    _bowedB[index] = _modeB[index];
                    continue;
                }

                double level = Math.Max(FaintLevel, (_bowPush[index] * scale) / Math.Sqrt(RingLevelSquared(_modeA[index], _modeB[index])));

                // At a few samples per second, a short decay leaves nothing at all of a mode after a frame.
                double decay = Math.Max(FaintLevel, Math.Exp(mode.LogDecay));
                _bowPush[index] = (level * (1d - (decay * _bowKeep))) / decay;

                double first = FirstBowLevel * level;
                if ((_modeX[index] * _modeX[index]) + (_modeY[index] * _modeY[index]) < first * first)
                {
                    // Each mode starts at its own point of the turn, so that the peaks of the modes do not all meet.
                    double turned = (Math.PI * index * index) / modeCount;
                    _modeX[index] = first * Math.Cos(turned);
                    _modeY[index] = first * Math.Sin(turned);
                }
            }

            _active = _active || (0f < velocity && _activeMask != 0);
        }

        /// <summary>Leaves out the trailing inactive modes that have already fallen silent.</summary>
        private int CountModes()
        {
            int count = MaximumModeCount;
            int activeMask = _activeMask;
            while (0 < count && (activeMask & (1 << (count - 1))) == 0 && _modeX[count - 1] == 0d && _modeY[count - 1] == 0d)
            {
                --count;
            }

            return count;
        }

        /// <summary>Finds how each mode moves in the next frame, so that the bow takes it nearer to its level.</summary>
        private void PullModes(int modeCount)
        {
            if (_hasFadingModes)
            {
                PullActiveModes(modeCount);
                return;
            }

            double[] modeX = _modeX;
            double[] modeY = _modeY;
            double[] modeA = _modeA;
            double[] modeB = _modeB;
            double[] bowPush = _bowPush;
            double[] bowedA = _bowedA;
            double[] bowedB = _bowedB;
            double bowKeep = _bowKeep;
            for (int mode = 0; mode < modeCount; ++mode)
            {
                double x = modeX[mode];
                double y = modeY[mode];
                double pull = bowKeep + (bowPush[mode] / Math.Sqrt((x * x) + (y * y) + (FaintLevel * FaintLevel)));
                bowedA[mode] = modeA[mode] * pull;
                bowedB[mode] = modeB[mode] * pull;
            }
        }

        private void PullActiveModes(int modeCount)
        {
            double[] modeX = _modeX;
            double[] modeY = _modeY;
            double[] modeA = _modeA;
            double[] modeB = _modeB;
            double[] bowPush = _bowPush;
            double[] bowedA = _bowedA;
            double[] bowedB = _bowedB;
            double bowKeep = _bowKeep;
            int activeMask = _activeMask;
            for (int mode = 0; mode < modeCount; ++mode)
            {
                if ((activeMask & (1 << mode)) == 0)
                {
                    continue;
                }

                double x = modeX[mode];
                double y = modeY[mode];
                double pull = bowKeep + (bowPush[mode] / Math.Sqrt((x * x) + (y * y) + (FaintLevel * FaintLevel)));
                bowedA[mode] = modeA[mode] * pull;
                bowedB[mode] = modeB[mode] * pull;
            }
        }
    }
}
