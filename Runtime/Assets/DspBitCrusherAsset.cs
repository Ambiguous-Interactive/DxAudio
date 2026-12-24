namespace WallstopStudios.DxAudio
{
    using UnityEngine;

    /// <summary>A bit crusher stage: the bit depth a sample keeps, and how many frames each kept sample lasts.</summary>
    [CreateAssetMenu(fileName = "DspBitCrusher", menuName = "Wallstop Studios/DxAudio/DSP/Bit Crusher")]
    public sealed class DspBitCrusherAsset : DspEffectAsset
    {
        /// <inheritdoc cref="DspBitCrusher.Bits" path="/summary"/>
        public int Bits => _bits;

        /// <inheritdoc cref="DspBitCrusher.RateReduction" path="/summary"/>
        public int RateReduction => _rateReduction;

        [Range(DspBitCrusher.MinimumBits, DspBitCrusher.MaximumBits)]
        [SerializeField]
        [Tooltip("How many bits each sample keeps. Eight is audible grit; one keeps only the two ends of the range.")]
        private int _bits = DspBitCrusher.DefaultBits;

        [Min(DspBitCrusher.MinimumRateReduction)]
        [SerializeField]
        [Tooltip("How many frames each kept sample lasts. One rewrites every frame; four is a rough, lower sample rate.")]
        private int _rateReduction = DspBitCrusher.DefaultRateReduction;

        /// <summary>Builds a bit crusher asset in code. A value out of range moves to the nearest limit, and an invalid one becomes the default.</summary>
        public static DspBitCrusherAsset Create(in DspBitCrusherOptions options)
        {
            // The effect owns the ranges, so its setters apply them.
            DspBitCrusher effect = new() { Bits = options.Bits, RateReduction = options.RateReduction };
            return From(effect);
        }

        /// <summary>Builds an asset with the settings of <paramref name="effect"/>.</summary>
        internal static DspBitCrusherAsset From(DspBitCrusher effect)
        {
            DspBitCrusherAsset asset = CreateInstance<DspBitCrusherAsset>();
            asset._bits = effect.Bits;
            asset._rateReduction = effect.RateReduction;
            return asset;
        }

        public override string Describe()
        {
            return $"{_bits} bit, every {_rateReduction} frame{(_rateReduction == 1 ? string.Empty : "s")}";
        }

        public override DspEffect CreateEffect()
        {
            return new DspBitCrusher { Bits = _bits, RateReduction = _rateReduction };
        }
    }
}
