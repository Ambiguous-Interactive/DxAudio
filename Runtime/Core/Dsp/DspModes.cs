namespace WallstopStudios.DxAudio
{
    using System;
    using System.Threading;

    /// <summary>The settings of the modes that ring in a <see cref="DspResonatorBank"/> or a <see cref="DspResonatorFilter"/>, and what each mode does in a frame.</summary>
    internal sealed class DspModes
    {
        private const double StretchedInharmonicity = 0.015d;

        /// <summary>Registers one parameter of the node that owns the modes.</summary>
        internal delegate void ParameterRegistrar(in DspParameterDescriptor descriptor, Func<float> getter, Action<float> setter);

        private static readonly double LogThousandth = Math.Log(0.001d);

        private static readonly float[] MetalRatios = { 1.00f, 1.59f, 2.14f, 2.30f, 2.65f, 2.92f, 3.16f, 3.50f, 3.60f, 4.06f, 4.15f, 4.60f, 4.90f, 5.13f, 5.45f, 5.82f };

        private static readonly float[] WoodRatios = { 1.00f, 1.47f, 2.09f, 2.56f, 3.18f, 3.84f, 4.52f, 5.21f, 5.95f, 6.72f, 7.51f, 8.33f, 9.18f, 10.05f, 10.94f, 11.86f };

        private static readonly float[] GlassRatios = { 1.00f, 2.00f, 2.81f, 3.89f, 4.98f, 6.12f, 7.34f, 8.61f, 9.92f, 11.28f, 12.69f, 14.14f, 15.63f, 17.17f, 18.75f, 20.38f };

        internal int ModeCount
        {
            get => _modeCount;
            set => Set(ref _modeCount, Math.Max(DspResonatorBank.MinimumModeCount, Math.Min(value, DspResonatorBank.MaximumModeCount)));
        }

        internal float BaseFrequencyHz
        {
            get => _baseFrequencyHz;
            set =>
                Set(
                    ref _baseFrequencyHz,
                    AudioMath.ClampFinite(value, DspResonatorBank.MinimumBaseFrequencyHz, DspResonatorBank.MaximumBaseFrequencyHz, DspResonatorBank.DefaultBaseFrequencyHz)
                );
        }

        internal DspResonatorRatioSet RatioSet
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
                    ClearCustomRatios();
                }
            }
        }

        internal float DecaySeconds
        {
            get => _decaySeconds;
            set =>
                Set(
                    ref _decaySeconds,
                    AudioMath.ClampFinite(value, DspResonatorBank.MinimumDecaySeconds, DspResonatorBank.MaximumDecaySeconds, DspResonatorBank.DefaultDecaySeconds)
                );
        }

        internal float BrightnessTilt
        {
            get => _brightnessTilt;
            set => Set(ref _brightnessTilt, AudioMath.ClampFinite(value, -1f, 1f, 0f));
        }

        internal float DampingSpread
        {
            get => _dampingSpread;
            set => Set(ref _dampingSpread, AudioMath.ClampFinite(value, 0f, 1f, DspResonatorBank.DefaultDampingSpread));
        }

        /// <summary>How many custom ratios replace the ratio set, or zero while the set plays.</summary>
        internal int CustomRatioCount => Volatile.Read(ref _customRatioCount);

        private readonly Mode[] _modes = new Mode[DspResonatorBank.MaximumModeCount];
        private readonly float[] _customRatios = new float[DspResonatorBank.MaximumModeCount];
        private int _customRatioCount;
        private int _modeCount = DspResonatorBank.DefaultModeCount;
        private float _baseFrequencyHz = DspResonatorBank.DefaultBaseFrequencyHz;
        private DspResonatorRatioSet _ratioSet = DspResonatorRatioSet.Metal;
        private float _decaySeconds = DspResonatorBank.DefaultDecaySeconds;
        private float _brightnessTilt;
        private float _dampingSpread = DspResonatorBank.DefaultDampingSpread;
        private int _sampleRate;

        // One after a change. A setter raises it last and the audio thread lowers it first, so no change from another thread is lost.
        private int _isChanged = 1;

        /// <summary>Registers the settings that a wire, a knob or a live voice can move.</summary>
        internal void RegisterParameters(ParameterRegistrar register)
        {
            register(
                new(
                    "baseFrequencyHz",
                    "Base Frequency",
                    DspResonatorBank.MinimumBaseFrequencyHz,
                    DspResonatorBank.MaximumBaseFrequencyHz,
                    DspResonatorBank.DefaultBaseFrequencyHz,
                    DspParameterUnit.Hertz
                ),
                () => BaseFrequencyHz,
                value => BaseFrequencyHz = value
            );
            register(
                new(
                    "decaySeconds",
                    "Decay",
                    DspResonatorBank.MinimumDecaySeconds,
                    DspResonatorBank.MaximumDecaySeconds,
                    DspResonatorBank.DefaultDecaySeconds,
                    DspParameterUnit.Seconds
                ),
                () => DecaySeconds,
                value => DecaySeconds = value
            );
            register(new("brightnessTilt", "Brightness Tilt", -1f, 1f, 0f), () => BrightnessTilt, value => BrightnessTilt = value);
            register(new("dampingSpread", "Damping Spread", 0f, 1f, DspResonatorBank.DefaultDampingSpread), () => DampingSpread, value => DampingSpread = value);
        }

        internal bool TrySetCustomRatios(float[] ratios)
        {
            if (ratios == null)
            {
                return false;
            }

            int count = ratios.Length;
            if (count == 0 || DspResonatorBank.MaximumModeCount < count)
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

            double maxExtrapolated = ratios[count - 1] * (1d + (0.25d * (DspResonatorBank.MaximumModeCount - count)));
            if (float.MaxValue < maxExtrapolated)
            {
                return false;
            }

            Array.Copy(ratios, 0, _customRatios, 0, count);
            Volatile.Write(ref _customRatioCount, count);
            Volatile.Write(ref _isChanged, 1);
            return true;
        }

        internal void ClearCustomRatios()
        {
            Volatile.Write(ref _customRatioCount, 0);
            Volatile.Write(ref _isChanged, 1);
        }

        internal int CopyRatios(float[] destination)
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

        internal float GetRatio(int mode)
        {
            int customRatioCount = CustomRatioCount;
            if (mode < customRatioCount)
            {
                return _customRatios[mode];
            }

            if (0 < customRatioCount)
            {
                return _customRatios[customRatioCount - 1] * (1f + (0.25f * (mode - customRatioCount + 1)));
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

        /// <summary>Gives the modes as the settings have them now, all <see cref="DspResonatorBank.MaximumModeCount"/> of them.</summary>
        /// <returns><see langword="false"/> when nothing changed since the last call, so the gains of the node still fit.</returns>
        internal bool TryUpdate(int sampleRate, out Mode[] modes)
        {
            if (Interlocked.Exchange(ref _isChanged, 0) == 0 && sampleRate == _sampleRate)
            {
                modes = _modes;
                return false;
            }

            _sampleRate = sampleRate;
            int modeCount = _modeCount;
            double maxModeHz = sampleRate * 0.45d;
            double tiltExponent = _brightnessTilt - 0.5d;
            double spreadDenominator = Math.Max(1, modeCount - 1);
            for (int index = 0; index < DspResonatorBank.MaximumModeCount; ++index)
            {
                ref Mode mode = ref _modes[index];

                // A mode that was just taken away still rings, and fades as the last one does.
                double normalizedIndex = Math.Min(1d, index / spreadDenominator);
                double t60 = _decaySeconds / (1d + (3d * _dampingSpread * normalizedIndex));
                mode.LogDecay = LogThousandth / (t60 * sampleRate);
                mode.Weight = 0d;
                if (modeCount <= index)
                {
                    continue;
                }

                double ratio = GetRatio(index);
                double frequencyHz = _baseFrequencyHz * ratio;
                if (maxModeHz <= frequencyHz)
                {
                    continue;
                }

                mode.Turn = (2d * Math.PI * frequencyHz) / sampleRate;
                mode.Weight = Math.Pow(ratio, tiltExponent);
            }

            modes = _modes;
            return true;
        }

        private void Set<T>(ref T setting, T value)
            where T : struct, IEquatable<T>
        {
            if (!value.Equals(setting))
            {
                setting = value;
                Volatile.Write(ref _isChanged, 1);
            }
        }

        internal struct Mode
        {
            /// <summary>The level of the mode next to the others. A mode with a weight of zero gets no sound, and has no <see cref="Turn"/>.</summary>
            public double Weight;

            /// <summary>How far the mode turns in a frame, in radians.</summary>
            public double Turn;

            /// <summary>The natural logarithm of the part of its level that the mode keeps after a frame, so it is below zero.</summary>
            public double LogDecay;
        }
    }
}
