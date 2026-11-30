namespace WallstopStudios.DxAudio
{
    using UnityEngine;

    /// <summary>A modal resonator bank source asset for metallic, wooden, and glass impacts.</summary>
    [CreateAssetMenu(fileName = "DspResonatorBank", menuName = "Wallstop Studios/DxAudio/DSP/Sources/Resonator Bank")]
    public sealed class DspResonatorBankAsset : DspSourceAsset
    {
        /// <summary>Number of resonant modes, in [1, 16].</summary>
        public int ModeCount => _modeCount;

        /// <summary>Fundamental mode frequency in hertz.</summary>
        public float BaseFrequencyHz => _baseFrequencyHz;

        /// <summary>Built-in partial ratio table.</summary>
        public DspResonatorRatioSet RatioSet => _ratioSet;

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

        /// <summary>Builds a resonator bank asset in code.</summary>
        public static DspResonatorBankAsset Create(
            int modeCount = DspResonatorBank.DefaultModeCount,
            float baseFrequencyHz = DspResonatorBank.DefaultBaseFrequencyHz,
            DspResonatorRatioSet ratioSet = DspResonatorRatioSet.Metal,
            float decaySeconds = DspResonatorBank.DefaultDecaySeconds,
            float brightnessTilt = 0f,
            float dampingSpread = DspResonatorBank.DefaultDampingSpread,
            DspResonatorExcitation excitation = DspResonatorExcitation.NoiseBurst,
            float excitationDurationSeconds = DspResonatorBank.DefaultExcitationSeconds,
            float velocity = DspResonatorBank.DefaultVelocity
        )
        {
            DspResonatorBankAsset asset = CreateInstance<DspResonatorBankAsset>();
            asset._modeCount = Mathf.Clamp(modeCount, DspResonatorBank.MinimumModeCount, DspResonatorBank.MaximumModeCount);
            asset._baseFrequencyHz = AudioMath.ClampFinite(
                baseFrequencyHz,
                DspResonatorBank.MinimumBaseFrequencyHz,
                DspResonatorBank.MaximumBaseFrequencyHz,
                DspResonatorBank.DefaultBaseFrequencyHz
            );
            asset._ratioSet =
                ratioSet == DspResonatorRatioSet.Harmonic
                || ratioSet == DspResonatorRatioSet.Stretched
                || ratioSet == DspResonatorRatioSet.Metal
                || ratioSet == DspResonatorRatioSet.Wood
                || ratioSet == DspResonatorRatioSet.Glass
                    ? ratioSet
                    : DspResonatorRatioSet.Metal;
            asset._decaySeconds = AudioMath.ClampFinite(
                decaySeconds,
                DspResonatorBank.MinimumDecaySeconds,
                DspResonatorBank.MaximumDecaySeconds,
                DspResonatorBank.DefaultDecaySeconds
            );
            asset._brightnessTilt = AudioMath.ClampFinite(brightnessTilt, -1f, 1f, 0f);
            asset._dampingSpread = AudioMath.ClampFinite(dampingSpread, 0f, 1f, DspResonatorBank.DefaultDampingSpread);
            asset._excitation = excitation == DspResonatorExcitation.Click || excitation == DspResonatorExcitation.NoiseBurst ? excitation : DspResonatorExcitation.NoiseBurst;
            asset._excitationDurationSeconds = AudioMath.ClampFinite(
                excitationDurationSeconds,
                DspResonatorBank.MinimumExcitationSeconds,
                DspResonatorBank.MaximumExcitationSeconds,
                DspResonatorBank.DefaultExcitationSeconds
            );
            asset._velocity = AudioMath.ClampFinite(velocity, 0f, 1f, DspResonatorBank.DefaultVelocity);
            return asset;
        }

        private static string DescribeRatioSet(DspResonatorRatioSet ratioSet)
        {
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
                    return "metal";
            }
        }

        public override string Describe()
        {
            return $"{DescribeRatioSet(_ratioSet)} {_modeCount} modes, {_baseFrequencyHz:0.#} Hz, T60 {_decaySeconds:0.##} s";
        }

        public override DspSource CreateSource()
        {
            return new DspResonatorBank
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
            };
        }
    }
}
