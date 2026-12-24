namespace WallstopStudios.DxAudio
{
    using UnityEngine;

    /// <summary>A chorus stage with adjustable modulation rate, depth, and mix.</summary>
    [CreateAssetMenu(fileName = "DspChorus", menuName = "Wallstop Studios/DxAudio/DSP/Chorus")]
    public sealed class DspChorusAsset : DspEffectAsset
    {
        /// <inheritdoc cref="DspChorus.RateHertz" path="/summary"/>
        public float RateHertz => _rateHertz;

        /// <inheritdoc cref="DspChorus.DepthSeconds" path="/summary"/>
        public float DepthSeconds => _depthSeconds;

        /// <inheritdoc cref="DspChorus.Mix" path="/summary"/>
        public float Mix => _mix;

        [Range(DspChorus.MinimumRateHertz, DspChorus.MaximumRateHertz)]
        [SerializeField]
        [Tooltip("Modulation cycles per second.")]
        private float _rateHertz = DspChorus.DefaultRateHertz;

        [Range(0f, DspChorus.MaximumDepthSeconds)]
        [SerializeField]
        [Tooltip("The maximum change from the center delay, in seconds.")]
        private float _depthSeconds = DspChorus.DefaultDepthSeconds;

        [Range(0f, 1f)]
        [SerializeField]
        [Tooltip("The fraction of the output from the delayed taps. Zero leaves the dry signal unchanged.")]
        private float _mix = DspChorus.DefaultMix;

        /// <summary>Builds a chorus asset in code. A value out of range moves to the nearest limit, and an invalid one becomes the default.</summary>
        public static DspChorusAsset Create(in DspChorusOptions options)
        {
            // The effect owns the ranges, so its setters apply them.
            DspChorus effect = new()
            {
                RateHertz = options.RateHertz,
                DepthSeconds = options.DepthSeconds,
                Mix = options.Mix,
            };
            return From(effect);
        }

        /// <summary>Builds an asset with the settings of <paramref name="effect"/>.</summary>
        internal static DspChorusAsset From(DspChorus effect)
        {
            DspChorusAsset asset = CreateInstance<DspChorusAsset>();
            asset._rateHertz = effect.RateHertz;
            asset._depthSeconds = effect.DepthSeconds;
            asset._mix = effect.Mix;
            return asset;
        }

        public override string Describe()
        {
            return $"{_rateHertz:0.##} Hz, depth {_depthSeconds * 1000f:0.##} ms, mix {_mix:P0}";
        }

        public override DspEffect CreateEffect()
        {
            return new DspChorus
            {
                RateHertz = _rateHertz,
                DepthSeconds = _depthSeconds,
                Mix = _mix,
            };
        }
    }
}
