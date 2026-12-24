namespace WallstopStudios.DxAudio
{
    using UnityEngine;

    /// <summary>A filter stage: the band it shapes, where its corner sits, how narrow the band is and how far it lifts.</summary>
    [CreateAssetMenu(fileName = "DspFilter", menuName = "Wallstop Studios/DxAudio/DSP/Filter")]
    public sealed class DspFilterAsset : DspEffectAsset
    {
        /// <inheritdoc cref="DspFilter.Mode" path="/summary"/>
        public DspFilterMode Mode => _mode;

        /// <inheritdoc cref="DspFilter.FrequencyHz" path="/summary"/>
        public float FrequencyHz => DspFilter.LimitFrequencyHz(_frequencyHz);

        /// <inheritdoc cref="DspFilter.Quality" path="/summary"/>
        public float Quality => DspFilter.LimitQuality(_quality);

        /// <inheritdoc cref="DspFilter.PeakDecibels" path="/summary"/>
        public float PeakDecibels => DspFilter.LimitPeakDecibels(_peakDecibels);

        [SerializeField]
        [Tooltip("Which part of the spectrum the stage keeps. The default, Low Pass, muffles the sound above the corner.")]
        private DspFilterMode _mode = DspFilter.DefaultMode;

        [Range(DspFilter.MinimumFrequencyHz, DspFilter.MaximumFrequencyHz)]
        [SerializeField]
        [Tooltip("The corner of the band, in hertz. The prepared rate caps it below the Nyquist frequency.")]
        private float _frequencyHz = DspFilter.DefaultFrequencyHz;

        [Range(DspFilter.MinimumQuality, DspFilter.MaximumQuality)]
        [SerializeField]
        [Tooltip("How narrow the band is. A higher value narrows it and lifts the corner of a low or high pass; 0.71 is flat.")]
        private float _quality = DspFilter.DefaultQuality;

        [Range(DspFilter.MinimumPeakDecibels, DspFilter.MaximumPeakDecibels)]
        [SerializeField]
        [Tooltip("How far the Peak or Bell mode moves its band, in decibels. Every other mode ignores it.")]
        private float _peakDecibels;

        /// <summary>Builds a filter asset in code. A value out of range moves to the nearest limit, and an invalid one becomes the default.</summary>
        public static DspFilterAsset Create(in DspFilterOptions options)
        {
            // The effect owns the ranges, so its setters apply them.
            DspFilter effect = new()
            {
                Mode = options.Mode,
                FrequencyHz = options.FrequencyHz,
                Quality = options.Quality,
                PeakDecibels = options.PeakDecibels,
            };
            return From(effect);
        }

        /// <summary>Builds an asset with the settings of <paramref name="effect"/>.</summary>
        internal static DspFilterAsset From(DspFilter effect)
        {
            DspFilterAsset asset = CreateInstance<DspFilterAsset>();
            asset._mode = effect.Mode;
            asset._frequencyHz = effect.FrequencyHz;
            asset._quality = effect.Quality;
            asset._peakDecibels = effect.PeakDecibels;
            return asset;
        }

        private static string DescribeMode(DspFilterMode mode)
        {
            switch (mode)
            {
                case DspFilterMode.LowPass:
                    return "low pass";
                case DspFilterMode.HighPass:
                    return "high pass";
                case DspFilterMode.BandPass:
                    return "band pass";
                case DspFilterMode.Notch:
                    return "notch";
                case DspFilterMode.Peak:
                    return "peak";
                case DspFilterMode.Bell:
                    return "bell";
                default:
                    return "unset";
            }
        }

        public override string Describe()
        {
            string corner = $"{DescribeMode(_mode)} {FrequencyHz:0.#} Hz, Q {Quality:0.##}";
            return _mode == DspFilterMode.Peak || _mode == DspFilterMode.Bell ? $"{corner}, {PeakDecibels:+0.#;-0.#;0} dB" : corner;
        }

        public override DspEffect CreateEffect()
        {
            return new DspFilter
            {
                Mode = _mode,
                FrequencyHz = _frequencyHz,
                Quality = _quality,
                PeakDecibels = _peakDecibels,
            };
        }
    }
}
