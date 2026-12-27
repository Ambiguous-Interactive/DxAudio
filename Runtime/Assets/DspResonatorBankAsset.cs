namespace WallstopStudios.DxAudio
{
    using System;
    using System.Collections.Generic;
    using UnityEngine;

    /// <summary>A modal resonator bank source asset for metallic, wooden, and glass impacts.</summary>
    [CreateAssetMenu(fileName = "DspResonatorBank", menuName = "Wallstop Studios/DxAudio/DSP/Sources/Resonator Bank")]
    public sealed class DspResonatorBankAsset : DspSourceAsset
    {
        /// <summary>Why <see cref="CustomRatios"/> cannot play, or empty when they can: up to 16 of them, each a finite number above 0.</summary>
        public override string Problem => DspModes.FindProblem(_customRatios);

        /// <summary>Number of resonant modes, in [1, 16].</summary>
        public int ModeCount => _modeCount;

        /// <summary>Fundamental mode frequency in hertz.</summary>
        public float BaseFrequencyHz => _baseFrequencyHz;

        /// <summary>Built-in partial ratio table.</summary>
        public DspResonatorRatioSet RatioSet => _ratioSet;

        /// <summary>What to multiply the base frequency with for each mode, which replaces <see cref="RatioSet"/>. With none, the set plays.</summary>
        public IReadOnlyList<float> CustomRatios => _customRatios;

        /// <summary>Longest mode T60 decay time in seconds.</summary>
        public float DecaySeconds => _decaySeconds;

        /// <summary>Spectral tilt across higher modes in [-1, 1].</summary>
        public float BrightnessTilt => _brightnessTilt;

        /// <summary>How much faster higher modes decay relative to the fundamental, in [0, 1].</summary>
        public float DampingSpread => _dampingSpread;

        /// <summary>Excitation impulse shape used on each strike.</summary>
        public DspResonatorExcitation Excitation => _excitation;

        /// <summary>Duration of the noise-burst excitation in seconds.</summary>
        public float ExcitationDurationSeconds => _excitationDurationSeconds;

        /// <summary>Default strike velocity in [0, 1].</summary>
        public float Velocity => _velocity;

        /// <inheritdoc cref="DspResonatorBank.BowPressure" path="/summary"/>
        public float BowPressure => _bowPressure;

        /// <inheritdoc cref="DspResonatorBank.BowVelocity" path="/summary"/>
        public float BowVelocity => _bowVelocity;

        [Range(DspResonatorBank.MinimumModeCount, DspResonatorBank.MaximumModeCount)]
        [SerializeField]
        [Tooltip("Number of damped resonant modes.")]
        private int _modeCount = DspResonatorBank.DefaultModeCount;

        [Range(DspResonatorBank.MinimumBaseFrequencyHz, DspResonatorBank.MaximumBaseFrequencyHz)]
        [SerializeField]
        [Tooltip("Fundamental frequency in hertz.")]
        private float _baseFrequencyHz = DspResonatorBank.DefaultBaseFrequencyHz;

        [SerializeField]
        [Tooltip("Partial ratio table for the resonant modes.")]
        private DspResonatorRatioSet _ratioSet = DspResonatorRatioSet.Metal;

        [SerializeField]
        [Tooltip("Up to 16 numbers above 0 that each multiply the base frequency into the pitch of a mode. They replace the ratio set. With none, the set plays.")]
        private float[] _customRatios = Array.Empty<float>();

        [Range(DspResonatorBank.MinimumDecaySeconds, DspResonatorBank.MaximumDecaySeconds)]
        [SerializeField]
        [Tooltip("Longest mode T60 decay time in seconds.")]
        private float _decaySeconds = DspResonatorBank.DefaultDecaySeconds;

        [Range(-1f, 1f)]
        [SerializeField]
        [Tooltip("Spectral tilt across higher modes (-1 dark, +1 bright).")]
        private float _brightnessTilt;

        [Range(0f, 1f)]
        [SerializeField]
        [Tooltip("Additional damping applied to higher modes.")]
        private float _dampingSpread = DspResonatorBank.DefaultDampingSpread;

        [SerializeField]
        [Tooltip("Excitation shape applied on each strike.")]
        private DspResonatorExcitation _excitation = DspResonatorExcitation.NoiseBurst;

        [Range(DspResonatorBank.MinimumExcitationSeconds, DspResonatorBank.MaximumExcitationSeconds)]
        [SerializeField]
        [Tooltip("Duration of the noise-burst excitation in seconds.")]
        private float _excitationDurationSeconds = DspResonatorBank.DefaultExcitationSeconds;

        [Range(0f, 1f)]
        [SerializeField]
        [Tooltip("Default strike velocity.")]
        private float _velocity = DspResonatorBank.DefaultVelocity;

        [Range(0f, 1f)]
        [SerializeField]
        [Tooltip("How hard the bow presses while the gate is open. A harder bow starts faster and sounds brighter.")]
        private float _bowPressure = DspResonatorBank.DefaultBowPressure;

        [Range(0f, 1f)]
        [SerializeField]
        [Tooltip("How fast the bow moves while the gate is open, which sets how loud the modes sing.")]
        private float _bowVelocity = DspResonatorBank.DefaultBowVelocity;

        /// <summary>
        /// Builds a resonator bank asset in code. It copies the custom ratios, also when they cannot play, and <see cref="Problem"/>
        /// says why. Any other value out of range moves to the nearest limit, and an invalid one becomes the default.
        /// </summary>
        public static DspResonatorBankAsset Create(in DspResonatorBankOptions options)
        {
            // The source owns the ranges, so its setters apply them.
            DspResonatorBank source = new()
            {
                ModeCount = options.ModeCount,
                BaseFrequencyHz = options.BaseFrequencyHz,
                RatioSet = options.RatioSet,
                DecaySeconds = options.DecaySeconds,
                BrightnessTilt = options.BrightnessTilt,
                DampingSpread = options.DampingSpread,
                Excitation = options.Excitation,
                ExcitationDurationSeconds = options.ExcitationDurationSeconds,
                Velocity = options.Velocity,
                BowPressure = options.BowPressure,
                BowVelocity = options.BowVelocity,
            };
            DspResonatorBankAsset asset = From(source);
            asset._customRatios = CopyRatios(options.CustomRatios);
            return asset;
        }

        /// <summary>Builds an asset with the settings of <paramref name="source"/>.</summary>
        internal static DspResonatorBankAsset From(DspResonatorBank source)
        {
            DspResonatorBankAsset asset = CreateInstance<DspResonatorBankAsset>();
            asset._modeCount = source.ModeCount;
            asset._baseFrequencyHz = source.BaseFrequencyHz;
            asset._ratioSet = source.RatioSet;
            asset._customRatios = source.Modes.CopyCustomRatios();
            asset._decaySeconds = source.DecaySeconds;
            asset._brightnessTilt = source.BrightnessTilt;
            asset._dampingSpread = source.DampingSpread;
            asset._excitation = source.Excitation;
            asset._excitationDurationSeconds = source.ExcitationDurationSeconds;
            asset._velocity = source.Velocity;
            asset._bowPressure = source.BowPressure;
            asset._bowVelocity = source.BowVelocity;
            return asset;
        }

        internal static float[] CopyRatios(float[] customRatios)
        {
            return customRatios == null ? Array.Empty<float>() : (float[])customRatios.Clone();
        }

        internal static string DescribeRatios(DspResonatorRatioSet ratioSet, float[] customRatios)
        {
            if (0 < customRatios.Length)
            {
                return string.IsNullOrEmpty(DspModes.FindProblem(customRatios)) ? "custom" : "invalid custom";
            }

            switch (ratioSet)
            {
                case DspResonatorRatioSet.Harmonic:
                    return "harmonic";
                case DspResonatorRatioSet.Stretched:
                    return "stretched";
                case DspResonatorRatioSet.Metal:
                    return "metal";
                case DspResonatorRatioSet.Wood:
                    return "wood";
                case DspResonatorRatioSet.Glass:
                    return "glass";
                default:
                    return "unset";
            }
        }

        public override string Describe()
        {
            return $"{DescribeRatios(_ratioSet, _customRatios)} {_modeCount} modes, {_baseFrequencyHz:0.#} Hz, T60 {_decaySeconds:0.##} s";
        }

        public override DspSource CreateSource()
        {
            DspResonatorBank bank = new()
            {
                ModeCount = _modeCount,
                BaseFrequencyHz = _baseFrequencyHz,
                RatioSet = _ratioSet,
                DecaySeconds = _decaySeconds,
                BrightnessTilt = _brightnessTilt,
                DampingSpread = _dampingSpread,
                Excitation = _excitation,
                ExcitationDurationSeconds = _excitationDurationSeconds,
                Velocity = _velocity,
                BowPressure = _bowPressure,
                BowVelocity = _bowVelocity,
            };
            return _customRatios.Length == 0 || bank.TrySetCustomRatios(_customRatios) ? bank : null;
        }
    }
}
