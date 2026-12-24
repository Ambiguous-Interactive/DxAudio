namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>What <c>DspTremoloAsset.Create</c> builds an asset from.</summary>
    /// <remarks>
    /// <see cref="Default"/> and <c>new DspTremoloOptions()</c> are the same value, with the defaults of <see cref="DspTremolo"/>.
    /// Set any property, or chain <c>With*</c> methods, which each return a changed copy. A zero that you set replaces the default.
    /// </remarks>
    public struct DspTremoloOptions : IEquatable<DspTremoloOptions>
    {
        /// <summary>Options with every default, the same as <c>new DspTremoloOptions()</c>.</summary>
        public static DspTremoloOptions Default => new();

        /// <inheritdoc cref="DspTremolo.RateHertz" path="/summary"/>
        public float RateHertz
        {
            readonly get => _rateHertz ?? DspTremolo.DefaultRateHertz;
            set => _rateHertz = value;
        }

        /// <inheritdoc cref="DspTremolo.Depth" path="/summary"/>
        public float Depth
        {
            readonly get => _depth ?? DspTremolo.DefaultDepth;
            set => _depth = value;
        }

        private float? _rateHertz;
        private float? _depth;

        public readonly DspTremoloOptions WithRateHertz(float rateHertz)
        {
            DspTremoloOptions copy = this;
            copy.RateHertz = rateHertz;
            return copy;
        }

        public readonly DspTremoloOptions WithDepth(float depth)
        {
            DspTremoloOptions copy = this;
            copy.Depth = depth;
            return copy;
        }

        public readonly bool Equals(DspTremoloOptions other)
        {
            return RateHertz.Equals(other.RateHertz) && Depth.Equals(other.Depth);
        }

        public override readonly bool Equals(object obj)
        {
            return obj is DspTremoloOptions other && Equals(other);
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
