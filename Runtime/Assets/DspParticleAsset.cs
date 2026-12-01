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

        /// <summary>Builds a particle asset in code.</summary>
        public static DspParticleAsset Create(
            float densityHz = DspParticle.DefaultDensityHz,
            float baseFrequencyHz = DspParticle.DefaultBaseFrequencyHz,
            float spreadSemitones = DspParticle.DefaultSpreadSemitones,
            float randomRateHz = DspParticle.DefaultRandomRateHz,
            float resonance = DspParticle.DefaultResonance,
            float gain = DspParticle.DefaultGain
        )
        {
            DspParticleAsset asset = CreateInstance<DspParticleAsset>();
            asset._densityHz = AudioMath.ClampFinite(densityHz, DspParticle.MinimumDensityHz, DspParticle.MaximumDensityHz, DspParticle.DefaultDensityHz);
            asset._baseFrequencyHz = AudioMath.ClampFinite(
                baseFrequencyHz,
                DspParticle.MinimumBaseFrequencyHz,
                DspParticle.MaximumBaseFrequencyHz,
                DspParticle.DefaultBaseFrequencyHz
            );
            asset._spreadSemitones = AudioMath.ClampFinite(
                spreadSemitones,
                DspParticle.MinimumSpreadSemitones,
                DspParticle.MaximumSpreadSemitones,
                DspParticle.DefaultSpreadSemitones
            );
            asset._randomRateHz = AudioMath.ClampFinite(randomRateHz, DspParticle.MinimumRandomRateHz, DspParticle.MaximumRandomRateHz, DspParticle.DefaultRandomRateHz);
            asset._resonance = AudioMath.ClampFinite(resonance, DspParticle.MinimumResonance, DspParticle.MaximumResonance, DspParticle.DefaultResonance);
            asset._gain = AudioMath.ClampFinite(gain, DspParticle.MinimumGain, DspParticle.MaximumGain, DspParticle.DefaultGain);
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
