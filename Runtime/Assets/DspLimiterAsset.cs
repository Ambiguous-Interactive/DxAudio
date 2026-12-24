namespace WallstopStudios.DxAudio
{
    using UnityEngine;

    /// <summary>A limiter stage: a ceiling, the lookahead that lets it anticipate a peak, a release, and an optional true-peak mode.</summary>
    [CreateAssetMenu(fileName = "DspLimiter", menuName = "Wallstop Studios/DxAudio/DSP/Limiter")]
    public sealed class DspLimiterAsset : DspEffectAsset
    {
        /// <inheritdoc cref="DspLimiter.CeilingDecibels" path="/summary"/>
        public float CeilingDecibels => _ceilingDecibels;

        /// <inheritdoc cref="DspLimiter.LookaheadSeconds" path="/summary"/>
        public float LookaheadSeconds => _lookaheadSeconds;

        /// <inheritdoc cref="DspLimiter.ReleaseSeconds" path="/summary"/>
        public float ReleaseSeconds => _releaseSeconds;

        /// <inheritdoc cref="DspLimiter.TruePeak" path="/summary"/>
        public bool TruePeak => _truePeak;

        [Range(DspLimiter.MinimumCeilingDecibels, 0f)]
        [SerializeField]
        [Tooltip(
            "The loudest sample that leaves the limiter, in dBFS. With True Peak on, the loudest true peak, in dBTP. Without it, leave room under zero for inter-sample peaks."
        )]
        private float _ceilingDecibels = DspLimiter.DefaultCeilingDecibels;

        [Range(0f, DspLimiter.MaximumLookaheadSeconds)]
        [SerializeField]
        [Tooltip("How far ahead the gain comes down, so a peak is turned down before it arrives. A new value reaches the voices that have not met this chain yet.")]
        private float _lookaheadSeconds = DspLimiter.DefaultLookaheadSeconds;

        [Min(0f)]
        [SerializeField]
        [Tooltip("How quickly the gain returns after a peak. Too short pumps; too long stays quiet.")]
        private float _releaseSeconds = DspLimiter.DefaultReleaseSeconds;

        [SerializeField]
        [Tooltip(
            "Hold the peaks between samples under the ceiling too, as a true-peak (dBTP) meter reads them. Raises the delay to at least 48 samples (1 ms at 48 kHz) and costs more CPU."
        )]
        private bool _truePeak;

        /// <summary>Builds a limiter asset in code. A value out of range moves to the nearest limit, and an invalid one becomes the default.</summary>
        public static DspLimiterAsset Create(in DspLimiterOptions options)
        {
            // The effect owns the ranges, so its setters apply them.
            DspLimiter effect = new()
            {
                CeilingDecibels = options.CeilingDecibels,
                LookaheadSeconds = options.LookaheadSeconds,
                ReleaseSeconds = options.ReleaseSeconds,
                TruePeak = options.TruePeak,
            };
            return From(effect);
        }

        /// <summary>Builds an asset with the settings of <paramref name="effect"/>.</summary>
        internal static DspLimiterAsset From(DspLimiter effect)
        {
            DspLimiterAsset asset = CreateInstance<DspLimiterAsset>();
            asset._ceilingDecibels = effect.CeilingDecibels;
            asset._lookaheadSeconds = effect.LookaheadSeconds;
            asset._releaseSeconds = effect.ReleaseSeconds;
            asset._truePeak = effect.TruePeak;
            return asset;
        }

        public override string Describe()
        {
            string ceiling = _truePeak ? $"ceiling {_ceilingDecibels:0.#} dBTP" : $"ceiling {_ceilingDecibels:0.#} dB";
            return $"{ceiling}, lookahead {_lookaheadSeconds * 1000f:0.#} ms, release {_releaseSeconds * 1000f:0.#} ms";
        }

        public override DspEffect CreateEffect()
        {
            return new DspLimiter
            {
                CeilingDecibels = _ceilingDecibels,
                LookaheadSeconds = _lookaheadSeconds,
                ReleaseSeconds = _releaseSeconds,
                TruePeak = _truePeak,
            };
        }
    }
}
