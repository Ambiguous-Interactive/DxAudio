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
        private bool _bipolar = true;

        /// <summary>Builds a dust asset in code.</summary>
        public static DspDustAsset Create(float densityHz = DspDust.DefaultDensityHz, float gain = DspDust.DefaultGain, bool bipolar = true)
        {
            DspDustAsset asset = CreateInstance<DspDustAsset>();
            asset._densityHz = AudioMath.ClampFinite(densityHz, DspDust.MinimumDensityHz, DspDust.MaximumDensityHz, DspDust.DefaultDensityHz);
            asset._gain = AudioMath.ClampFinite(gain, DspDust.MinimumGain, DspDust.MaximumGain, DspDust.DefaultGain);
            asset._bipolar = bipolar;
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
