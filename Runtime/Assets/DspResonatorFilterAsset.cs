namespace WallstopStudios.DxAudio
{
    using UnityEngine;

    /// <summary>A resonator that any sound can ring, with the modes of a glass, a bowl or a bell.</summary>
    [CreateAssetMenu(fileName = "DspResonatorFilter", menuName = "Wallstop Studios/DxAudio/DSP/Resonator")]
    public sealed class DspResonatorFilterAsset : DspEffectAsset
    {
        /// <inheritdoc cref="DspResonatorFilter.ModeCount"/>
        public int ModeCount => _modeCount;

        /// <inheritdoc cref="DspResonatorFilter.BaseFrequencyHz"/>
        public float BaseFrequencyHz => _baseFrequencyHz;

        /// <inheritdoc cref="DspResonatorFilter.RatioSet"/>
        public DspResonatorRatioSet RatioSet => _ratioSet;

        /// <inheritdoc cref="DspResonatorFilter.DecaySeconds"/>
        public float DecaySeconds => _decaySeconds;

        /// <inheritdoc cref="DspResonatorFilter.BrightnessTilt"/>
        public float BrightnessTilt => _brightnessTilt;

        /// <inheritdoc cref="DspResonatorFilter.DampingSpread"/>
        public float DampingSpread => _dampingSpread;

        /// <inheritdoc cref="DspResonatorFilter.Mix" path="/summary"/>
        public float Mix => _mix;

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

        [Range(0f, 1f)]
        [SerializeField]
        [Tooltip("The part of the output that comes from the modes. The rest is the sound that came in.")]
        private float _mix = DspResonatorFilter.DefaultMix;

        /// <summary>Builds a resonator asset in code. A value out of range moves to the nearest limit, and an invalid one becomes the default.</summary>
        public static DspResonatorFilterAsset Create(in DspResonatorFilterOptions options)
        {
            // The effect owns the ranges, so its setters apply them.
            DspResonatorFilter effect = new()
            {
                ModeCount = options.ModeCount,
                BaseFrequencyHz = options.BaseFrequencyHz,
                RatioSet = options.RatioSet,
                DecaySeconds = options.DecaySeconds,
                BrightnessTilt = options.BrightnessTilt,
                DampingSpread = options.DampingSpread,
                Mix = options.Mix,
            };
            return From(effect);
        }

        /// <summary>Builds an asset with the settings of <paramref name="effect"/>.</summary>
        internal static DspResonatorFilterAsset From(DspResonatorFilter effect)
        {
            DspResonatorFilterAsset asset = CreateInstance<DspResonatorFilterAsset>();
            asset._modeCount = effect.ModeCount;
            asset._baseFrequencyHz = effect.BaseFrequencyHz;
            asset._ratioSet = effect.RatioSet;
            asset._decaySeconds = effect.DecaySeconds;
            asset._brightnessTilt = effect.BrightnessTilt;
            asset._dampingSpread = effect.DampingSpread;
            asset._mix = effect.Mix;
            return asset;
        }

        public override string Describe()
        {
            return $"{DspResonatorBankAsset.DescribeRatioSet(_ratioSet)} {_modeCount} modes, {_baseFrequencyHz:0.#} Hz, T60 {_decaySeconds:0.##} s, mix {_mix:P0}";
        }

        public override DspEffect CreateEffect()
        {
            return new DspResonatorFilter
            {
                ModeCount = _modeCount,
                BaseFrequencyHz = _baseFrequencyHz,
                RatioSet = _ratioSet,
                DecaySeconds = _decaySeconds,
                BrightnessTilt = _brightnessTilt,
                DampingSpread = _dampingSpread,
                Mix = _mix,
            };
        }
    }
}
