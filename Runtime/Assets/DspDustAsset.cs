namespace WallstopStudios.DxAudio
{
    using UnityEngine;

    /// <summary>A Poisson impulse dust source asset.</summary>
    [CreateAssetMenu(fileName = "DspDust", menuName = "Wallstop Studios/DxAudio/DSP/Sources/Dust")]
    public sealed class DspDustAsset : DspSourceAsset
    {
        /// <summary>Mean Poisson impulse rate in events per second.</summary>
        public float DensityHz => _densityHz;

        /// <summary>Impulse amplitude scale in [0, 2].</summary>
        public float Gain => _gain;

        /// <summary>Whether impulses randomize polarity in <c>[-Gain, +Gain]</c>.</summary>
        public bool Bipolar => _bipolar;

        [Range(DspDust.MinimumDensityHz, DspDust.MaximumDensityHz)]
        [SerializeField]
        [Tooltip("Mean Poisson impulse rate in events per second.")]
        private float _densityHz = DspDust.DefaultDensityHz;

        [Range(DspDust.MinimumGain, DspDust.MaximumGain)]
        [SerializeField]
        [Tooltip("Impulse amplitude scale.")]
        private float _gain = DspDust.DefaultGain;

        [SerializeField]
        [Tooltip("Randomize impulse sign between negative and positive.")]
        private bool _bipolar = DspDust.DefaultBipolar;

        /// <summary>Builds a dust asset in code. A value out of range moves to the nearest limit, and an invalid one becomes the default.</summary>
        public static DspDustAsset Create(in DspDustOptions options)
        {
            // The source owns the ranges, so its setters apply them.
            DspDust source = new()
            {
                DensityHz = options.DensityHz,
                Gain = options.Gain,
                Bipolar = options.Bipolar,
            };
            return From(source);
        }

        /// <summary>Builds an asset with the settings of <paramref name="source"/>.</summary>
        internal static DspDustAsset From(DspDust source)
        {
            DspDustAsset asset = CreateInstance<DspDustAsset>();
            asset._densityHz = source.DensityHz;
            asset._gain = source.Gain;
            asset._bipolar = source.Bipolar;
            return asset;
        }

        public override string Describe()
        {
            string polarity = _bipolar ? "bipolar" : "unipolar";
            return $"dust {_densityHz:0.#} Hz, {polarity}, gain {_gain:0.##}";
        }

        public override DspSource CreateSource()
        {
            return new DspDust
            {
                DensityHz = _densityHz,
                Gain = _gain,
                Bipolar = _bipolar,
            };
        }
    }
}
