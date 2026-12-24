namespace WallstopStudios.DxAudio
{
    using UnityEngine;

    /// <summary>A phaser stage with adjustable sweep rate and depth.</summary>
    [CreateAssetMenu(fileName = "DspPhaser", menuName = "Wallstop Studios/DxAudio/DSP/Phaser")]
    public sealed class DspPhaserAsset : DspEffectAsset
    {
        /// <inheritdoc cref="DspPhaser.RateHertz" path="/summary"/>
        public float RateHertz => _rateHertz;

        /// <inheritdoc cref="DspPhaser.Depth" path="/summary"/>
        public float Depth => _depth;

        [Range(DspPhaser.MinimumRateHertz, DspPhaser.MaximumRateHertz)]
        [SerializeField]
        [Tooltip("Sweep cycles per second.")]
        private float _rateHertz = DspPhaser.DefaultRateHertz;

        [Range(0f, 1f)]
        [SerializeField]
        [Tooltip("Zero leaves the signal dry. One gives the strongest notches.")]
        private float _depth = DspPhaser.DefaultDepth;

        /// <summary>Builds a phaser asset in code. A value out of range moves to the nearest limit, and an invalid one becomes the default.</summary>
        public static DspPhaserAsset Create(in DspPhaserOptions options)
        {
            // The effect owns the ranges, so its setters apply them.
            DspPhaser effect = new() { RateHertz = options.RateHertz, Depth = options.Depth };
            return From(effect);
        }

        /// <summary>Builds an asset with the settings of <paramref name="effect"/>.</summary>
        internal static DspPhaserAsset From(DspPhaser effect)
        {
            DspPhaserAsset asset = CreateInstance<DspPhaserAsset>();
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
            return new DspPhaser { RateHertz = _rateHertz, Depth = _depth };
        }
    }
}
