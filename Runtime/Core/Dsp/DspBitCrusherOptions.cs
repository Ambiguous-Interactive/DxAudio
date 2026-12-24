namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>What <c>DspBitCrusherAsset.Create</c> builds an asset from.</summary>
    /// <remarks>
    /// <see cref="Default"/> and <c>new DspBitCrusherOptions()</c> are the same value, with the defaults of <see cref="DspBitCrusher"/>.
    /// Set any property, or chain <c>With*</c> methods, which each return a changed copy. A zero that you set replaces the default.
    /// </remarks>
    public struct DspBitCrusherOptions : IEquatable<DspBitCrusherOptions>
    {
        /// <summary>Options with every default, the same as <c>new DspBitCrusherOptions()</c>.</summary>
        public static DspBitCrusherOptions Default => new();

        /// <inheritdoc cref="DspBitCrusher.Bits" path="/summary"/>
        public int Bits
        {
            readonly get => _bits ?? DspBitCrusher.DefaultBits;
            set => _bits = value;
        }

        /// <inheritdoc cref="DspBitCrusher.RateReduction" path="/summary"/>
        public int RateReduction
        {
            readonly get => _rateReduction ?? DspBitCrusher.DefaultRateReduction;
            set => _rateReduction = value;
        }

        private int? _bits;
        private int? _rateReduction;

        public readonly DspBitCrusherOptions WithBits(int bits)
        {
            DspBitCrusherOptions copy = this;
            copy.Bits = bits;
            return copy;
        }

        public readonly DspBitCrusherOptions WithRateReduction(int rateReduction)
        {
            DspBitCrusherOptions copy = this;
            copy.RateReduction = rateReduction;
            return copy;
        }

        public readonly bool Equals(DspBitCrusherOptions other)
        {
            return Bits == other.Bits && RateReduction == other.RateReduction;
        }

        public override readonly bool Equals(object obj)
        {
            return obj is DspBitCrusherOptions other && Equals(other);
        }

        public override readonly int GetHashCode()
        {
            DxAudioHashCode hash = new();
            hash.Add(Bits);
            hash.Add(RateReduction);
            return hash.ToHashCode();
        }
    }
}
