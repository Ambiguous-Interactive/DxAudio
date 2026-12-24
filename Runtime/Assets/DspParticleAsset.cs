namespace WallstopStudios.DxAudio
{
    using UnityEngine;

    /// <summary>A resonant particle source asset driven by Poisson impulses and pitch hops.</summary>
    [CreateAssetMenu(fileName = "DspParticle", menuName = "Wallstop Studios/DxAudio/DSP/Sources/Particle")]
    public sealed class DspParticleAsset : DspSourceAsset
    {
        /// <summary>Mean Poisson impulse rate in events per second.</summary>
        public float DensityHz => _densityHz;

        /// <summary>Centre frequency around which the bandpass filter hops, in hertz.</summary>
        public float BaseFrequencyHz => _baseFrequencyHz;

        /// <summary>Maximum pitch hop distance on either side of <see cref="BaseFrequencyHz"/>, in semitones.</summary>
        public float SpreadSemitones => _spreadSemitones;

        /// <summary>Rate at which the bandpass centre frequency hops, in hertz.</summary>
        public float RandomRateHz => _randomRateHz;

        /// <summary>Bandpass resonance Q factor in [1, 40].</summary>
        public float Resonance => _resonance;

        /// <summary>Output gain scale in [0, 2].</summary>
        public float Gain => _gain;

        [Range(DspParticle.MinimumDensityHz, DspParticle.MaximumDensityHz)]
        [SerializeField]
        [Tooltip("Mean Poisson impulse rate in events per second.")]
        private float _densityHz = DspParticle.DefaultDensityHz;

        [Range(DspParticle.MinimumBaseFrequencyHz, DspParticle.MaximumBaseFrequencyHz)]
        [SerializeField]
        [Tooltip("Centre frequency around which the bandpass hops, in hertz.")]
        private float _baseFrequencyHz = DspParticle.DefaultBaseFrequencyHz;

        [Range(DspParticle.MinimumSpreadSemitones, DspParticle.MaximumSpreadSemitones)]
        [SerializeField]
        [Tooltip("Maximum random pitch spread in semitones.")]
        private float _spreadSemitones = DspParticle.DefaultSpreadSemitones;

        [Range(DspParticle.MinimumRandomRateHz, DspParticle.MaximumRandomRateHz)]
        [SerializeField]
        [Tooltip("Rate at which the bandpass centre frequency jumps, in hertz.")]
        private float _randomRateHz = DspParticle.DefaultRandomRateHz;

        [Range(DspParticle.MinimumResonance, DspParticle.MaximumResonance)]
        [SerializeField]
        [Tooltip("Bandpass resonance Q factor.")]
        private float _resonance = DspParticle.DefaultResonance;

        [Range(DspParticle.MinimumGain, DspParticle.MaximumGain)]
        [SerializeField]
        [Tooltip("Output gain scale.")]
        private float _gain = DspParticle.DefaultGain;

        /// <summary>Builds a particle asset in code. A value out of range moves to the nearest limit, and an invalid one becomes the default.</summary>
        public static DspParticleAsset Create(in DspParticleOptions options)
        {
            // The source owns the ranges, so its setters apply them.
            DspParticle source = new()
            {
                DensityHz = options.DensityHz,
                BaseFrequencyHz = options.BaseFrequencyHz,
                SpreadSemitones = options.SpreadSemitones,
                RandomRateHz = options.RandomRateHz,
                Resonance = options.Resonance,
                Gain = options.Gain,
            };
            return From(source);
        }

        /// <summary>Builds an asset with the settings of <paramref name="source"/>.</summary>
        internal static DspParticleAsset From(DspParticle source)
        {
            DspParticleAsset asset = CreateInstance<DspParticleAsset>();
            asset._densityHz = source.DensityHz;
            asset._baseFrequencyHz = source.BaseFrequencyHz;
            asset._spreadSemitones = source.SpreadSemitones;
            asset._randomRateHz = source.RandomRateHz;
            asset._resonance = source.Resonance;
            asset._gain = source.Gain;
            return asset;
        }

        public override string Describe()
        {
            return $"particle {_baseFrequencyHz:0.#} Hz ±{_spreadSemitones:0.#} st, {_densityHz:0.#} Hz, Q {_resonance:0.#}";
        }

        public override DspSource CreateSource()
        {
            return new DspParticle
            {
                DensityHz = _densityHz,
                BaseFrequencyHz = _baseFrequencyHz,
                SpreadSemitones = _spreadSemitones,
                RandomRateHz = _randomRateHz,
                Resonance = _resonance,
                Gain = _gain,
            };
        }
    }
}
