namespace WallstopStudios.DxAudio
{
    using UnityEngine;

    /// <summary>A tremolo stage with adjustable rate and depth.</summary>
    [CreateAssetMenu(fileName = "DspTremolo", menuName = "Wallstop Studios/DxAudio/DSP/Tremolo")]
    public sealed class DspTremoloAsset : DspEffectAsset
    {
        /// <inheritdoc cref="DspTremolo.RateHertz" path="/summary"/>
        public float RateHertz => _rateHertz;

        /// <inheritdoc cref="DspTremolo.Depth" path="/summary"/>
        public float Depth => _depth;

        [Range(DspTremolo.MinimumRateHertz, DspTremolo.MaximumRateHertz)]
        [SerializeField]
        [Tooltip("Gain cycles per second.")]
        private float _rateHertz = DspTremolo.DefaultRateHertz;

        [Range(0f, 1f)]
        [SerializeField]
        [Tooltip("The largest drop from full gain. Zero leaves the signal unchanged.")]
        private float _depth = DspTremolo.DefaultDepth;

        /// <summary>Builds a tremolo asset in code. A value out of range moves to the nearest limit, and an invalid one becomes the default.</summary>
        public static DspTremoloAsset Create(in DspTremoloOptions options)
        {
            // The effect owns the ranges, so its setters apply them.
            DspTremolo effect = new() { RateHertz = options.RateHertz, Depth = options.Depth };
            return From(effect);
        }

        /// <summary>Builds an asset with the settings of <paramref name="effect"/>.</summary>
        internal static DspTremoloAsset From(DspTremolo effect)
        {
            DspTremoloAsset asset = CreateInstance<DspTremoloAsset>();
            asset._rateHertz = effect.RateHertz;
            asset._depth = effect.Depth;
            return asset;
        }

        public override string Describe()
        {
            return $"{_rateHertz:0.##} Hz, depth {_depth:P0}";
        }

        public override DspEffect CreateEffect()
        {
            return new DspTremolo { RateHertz = _rateHertz, Depth = _depth };
        }
    }
}
