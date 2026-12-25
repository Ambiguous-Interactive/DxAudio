namespace WallstopStudios.DxAudio
{
    using System;
    using UnityEngine;

    /// <summary>A resonant particle source asset driven by Poisson impulses and pitch hops.</summary>
    [CreateAssetMenu(fileName = "DspParticle", menuName = "Wallstop Studios/DxAudio/DSP/Sources/Particle")]
    public sealed class DspParticleAsset : DspSourceAsset
    {
        /// <summary>What is wrong with the <see cref="Scale"/>, or empty when it can play.</summary>
        public override string Problem => Scale.Problem;

        /// <summary>Mean Poisson impulse rate in events per second.</summary>
        public float DensityHz => _densityHz;

        /// <summary>Centre frequency around which the bandpass filter hops, in hertz.</summary>
        public float BaseFrequencyHz => _baseFrequencyHz;

        /// <summary>Maximum pitch hop distance on either side of <see cref="BaseFrequencyHz"/>, in semitones. A hop goes further only when the <see cref="Scale"/> has no note there.</summary>
        public float SpreadSemitones => _spreadSemitones;

        /// <summary>The notes that the centre frequency hops to, which each read makes from the numbers in the asset. With no notes, it hops to any pitch.</summary>
        public DspScale Scale => new(_scale);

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
        [Tooltip("Maximum random pitch spread in semitones. If the scale has no note there, the hop takes the nearest one.")]
        private float _spreadSemitones = DspParticle.DefaultSpreadSemitones;

        [SerializeField]
        [Tooltip("Notes to hop to, in semitones above the base frequency, such as 0, 2, 4, 7 and 9. They repeat in every octave. Leave the list empty to hop to any pitch.")]
        private float[] _scale = Array.Empty<float>();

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

        /// <summary>
        /// Builds a particle asset in code. A value out of range moves to the nearest limit, and an invalid one becomes the default.
        /// The asset saves the scale also when it is not valid, and <see cref="Problem"/> says why.
        /// </summary>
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
            DspParticleAsset asset = From(source);
            asset._scale = options.Scale.CopyNotes();
            return asset;
        }

        /// <summary>Builds an asset with the settings of <paramref name="source"/>.</summary>
        internal static DspParticleAsset From(DspParticle source)
        {
            DspParticleAsset asset = CreateInstance<DspParticleAsset>();
            asset._densityHz = source.DensityHz;
            asset._baseFrequencyHz = source.BaseFrequencyHz;
            asset._spreadSemitones = source.SpreadSemitones;
            asset._scale = source.Scale.CopyNotes();
            asset._randomRateHz = source.RandomRateHz;
            asset._resonance = source.Resonance;
            asset._gain = source.Gain;
            return asset;
        }

        public override string Describe()
        {
            string notes = Scale.ToString();
            string scale = notes.Length == 0 ? string.Empty : $" on {notes}";
            return $"particle {_baseFrequencyHz:0.#} Hz ±{_spreadSemitones:0.#} st{scale}, {_densityHz:0.#} Hz, Q {_resonance:0.#}";
        }

        public override DspSource CreateSource()
        {
            DspParticle particle = new()
            {
                DensityHz = _densityHz,
                BaseFrequencyHz = _baseFrequencyHz,
                SpreadSemitones = _spreadSemitones,
                RandomRateHz = _randomRateHz,
                Resonance = _resonance,
                Gain = _gain,
            };
            return particle.TrySetScale(Scale) ? particle : null;
        }
    }
}
