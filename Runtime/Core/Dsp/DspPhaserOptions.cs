namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>What <c>DspPhaserAsset.Create</c> builds an asset from.</summary>
    /// <remarks>
    /// <see cref="Default"/> and <c>new DspPhaserOptions()</c> are the same value, with the defaults of <see cref="DspPhaser"/>.
    /// Set any property, or chain <c>With*</c> methods, which each return a changed copy. A zero that you set replaces the default.
    /// </remarks>
    public struct DspPhaserOptions : IEquatable<DspPhaserOptions>
    {
        /// <summary>Options with every default, the same as <c>new DspPhaserOptions()</c>.</summary>
        public static DspPhaserOptions Default => new();

        /// <inheritdoc cref="DspPhaser.RateHertz" path="/summary"/>
        public float RateHertz
        {
            readonly get => _rateHertz ?? DspPhaser.DefaultRateHertz;
            set => _rateHertz = value;
        }

        /// <inheritdoc cref="DspPhaser.Depth" path="/summary"/>
        public float Depth
        {
            readonly get => _depth ?? DspPhaser.DefaultDepth;
            set => _depth = value;
        }

        private float? _rateHertz;
        private float? _depth;

        public readonly DspPhaserOptions WithRateHertz(float rateHertz)
        {
            DspPhaserOptions copy = this;
            copy.RateHertz = rateHertz;
            return copy;
        }

        public readonly DspPhaserOptions WithDepth(float depth)
        {
            DspPhaserOptions copy = this;
            copy.Depth = depth;
            return copy;
        }

        public readonly bool Equals(DspPhaserOptions other)
        {
            return RateHertz.Equals(other.RateHertz) && Depth.Equals(other.Depth);
        }

        public override readonly bool Equals(object obj)
        {
            return obj is DspPhaserOptions other && Equals(other);
        }

        public override readonly int GetHashCode()
        {
            DxAudioHashCode hash = new();
            hash.Add(RateHertz);
            hash.Add(Depth);
            return hash.ToHashCode();
        }
    }
}
