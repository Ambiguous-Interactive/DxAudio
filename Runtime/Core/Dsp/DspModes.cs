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

        internal int TunedModeCount { get; private set; } = DspResonatorBank.DefaultModeCount;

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

        private readonly Mode[] _modes = new Mode[DspResonatorBank.MaximumModeCount];

        // Empty while the ratio set plays. A new list replaces the array, so the audio thread never reads half of one.
        private float[] _customRatios = Array.Empty<float>();
        private int _modeCount = DspResonatorBank.DefaultModeCount;
        private float _baseFrequencyHz = DspResonatorBank.DefaultBaseFrequencyHz;
        private DspResonatorRatioSet _ratioSet = DspResonatorRatioSet.Metal;
        private float _decaySeconds = DspResonatorBank.DefaultDecaySeconds;
        private float _brightnessTilt;
        private float _dampingSpread = DspResonatorBank.DefaultDampingSpread;
        private int _sampleRate;

        // One after a change. A setter raises it last and the audio thread lowers it first, so no change from another thread is lost.
        private int _isChanged = 1;

        /// <summary>The turn of a mode at 20 Hz. A slower one is not heard, so nothing holds it.</summary>
        internal static double LowestTurn(int sampleRate)
        {
            return (2d * Math.PI * DspResonatorBank.MinimumBaseFrequencyHz) / sampleRate;
        }

        /// <summary>Why the modes cannot play <paramref name="customRatios"/>, as one sentence, or empty when they can. With no ratios, the ratio set plays.</summary>
        internal static string FindProblem(float[] customRatios)
        {
            int count = customRatios?.Length ?? 0;
            if (count == 0)
            {
                return string.Empty;
            }

            if (DspResonatorBank.MaximumModeCount < count)
            {
                return $"A resonator has up to {DspResonatorBank.MaximumModeCount} custom ratios, not {count}.";
            }

            for (int index = 0; index < count; ++index)
            {
                float ratio = customRatios[index];
                if (!AudioMath.IsFinite(ratio) || ratio <= 0f)
                {
                    return FormattableString.Invariant($"Custom ratio {index + 1} of {count} needs a finite number above 0, not {ratio}.");
                }
            }

            // The modes after the last ratio continue from it, so the highest of them needs a ratio too.
            float last = customRatios[count - 1];
            return float.MaxValue < last * (1d + (0.25d * (DspResonatorBank.MaximumModeCount - count)))
                ? FormattableString.Invariant($"Custom ratio {count} of {count} is too large: {last}.")
                : string.Empty;
        }

        private static float GetRatio(float[] customRatios, DspResonatorRatioSet ratioSet, int mode)
        {
            int customRatioCount = customRatios.Length;
            if (mode < customRatioCount)
            {
                return customRatios[mode];
            }

            if (0 < customRatioCount)
            {
                return customRatios[customRatioCount - 1] * (1f + (0.25f * (mode - customRatioCount + 1)));
            }

            switch (ratioSet)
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
            if (ratios == null || ratios.Length == 0)
            {
                return false;
            }

            float[] customRatios = (float[])ratios.Clone();
            if (!string.IsNullOrEmpty(FindProblem(customRatios)))
            {
                return false;
            }

            Volatile.Write(ref _customRatios, customRatios);
            Volatile.Write(ref _isChanged, 1);
            return true;
        }

        /// <summary>The custom ratios, or an empty list while the ratio set plays.</summary>
        internal float[] CopyCustomRatios()
        {
            return (float[])Volatile.Read(ref _customRatios).Clone();
        }

        internal void ClearCustomRatios()
        {
            Volatile.Write(ref _customRatios, Array.Empty<float>());
            Volatile.Write(ref _isChanged, 1);
        }

        internal int CopyRatios(float[] destination)
        {
            if (destination == null || destination.Length == 0)
            {
                return 0;
            }

            int count = Math.Min(_modeCount, destination.Length);
            float[] customRatios = Volatile.Read(ref _customRatios);
            DspResonatorRatioSet ratioSet = _ratioSet;
            for (int mode = 0; mode < count; ++mode)
            {
                destination[mode] = GetRatio(customRatios, ratioSet, mode);
            }

            return count;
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

            // Another thread can set these at any time, so each is read once, for all modes.
            int modeCount = _modeCount;
            TunedModeCount = modeCount;
            double decaySeconds = _decaySeconds;
            double dampingSpread = _dampingSpread;
            double baseFrequencyHz = _baseFrequencyHz;
            float[] customRatios = Volatile.Read(ref _customRatios);
            DspResonatorRatioSet ratioSet = _ratioSet;
            double maxModeHz = sampleRate * 0.45d;
            double tiltExponent = _brightnessTilt - 0.5d;
            double spreadDenominator = Math.Max(1, modeCount - 1);
            for (int index = 0; index < DspResonatorBank.MaximumModeCount; ++index)
            {
                ref Mode mode = ref _modes[index];

                // A mode that was just taken away still rings, and fades as the last one does.
                double normalizedIndex = Math.Min(1d, index / spreadDenominator);
                double t60 = decaySeconds / (1d + (3d * dampingSpread * normalizedIndex));
                mode.LogDecay = LogThousandth / (t60 * sampleRate);
                mode.Weight = 0d;
                if (modeCount <= index)
                {
                    continue;
                }

                double ratio = GetRatio(customRatios, ratioSet, index);
                double frequencyHz = baseFrequencyHz * ratio;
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
