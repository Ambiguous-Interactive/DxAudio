namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>What <c>DspLimiterAsset.Create</c> builds an asset from.</summary>
    /// <remarks>
    /// <see cref="Default"/> and <c>new DspLimiterOptions()</c> are the same value, with the defaults of <see cref="DspLimiter"/>.
    /// Set any property, or chain <c>With*</c> methods, which each return a changed copy. A zero that you set replaces the default.
    /// </remarks>
    public struct DspLimiterOptions : IEquatable<DspLimiterOptions>
    {
        /// <summary>Options with every default, the same as <c>new DspLimiterOptions()</c>.</summary>
        public static DspLimiterOptions Default => new();

        /// <inheritdoc cref="DspLimiter.CeilingDecibels" path="/summary"/>
        public float CeilingDecibels
        {
            readonly get => _ceilingDecibels ?? DspLimiter.DefaultCeilingDecibels;
            set => _ceilingDecibels = value;
        }

        /// <inheritdoc cref="DspLimiter.LookaheadSeconds" path="/summary"/>
        public float LookaheadSeconds
        {
            readonly get => _lookaheadSeconds ?? DspLimiter.DefaultLookaheadSeconds;
            set => _lookaheadSeconds = value;
        }

        /// <inheritdoc cref="DspLimiter.ReleaseSeconds" path="/summary"/>
        public float ReleaseSeconds
        {
            readonly get => _releaseSeconds ?? DspLimiter.DefaultReleaseSeconds;
            set => _releaseSeconds = value;
        }

        /// <inheritdoc cref="DspLimiter.TruePeak" path="/summary"/>
        public bool TruePeak { readonly get; set; }

        private float? _ceilingDecibels;
        private float? _lookaheadSeconds;
        private float? _releaseSeconds;

        public readonly DspLimiterOptions WithCeilingDecibels(float ceilingDecibels)
        {
            DspLimiterOptions copy = this;
            copy.CeilingDecibels = ceilingDecibels;
            return copy;
        }

        public readonly DspLimiterOptions WithLookaheadSeconds(float lookaheadSeconds)
        {
            DspLimiterOptions copy = this;
            copy.LookaheadSeconds = lookaheadSeconds;
            return copy;
        }

        public readonly DspLimiterOptions WithReleaseSeconds(float releaseSeconds)
        {
            DspLimiterOptions copy = this;
            copy.ReleaseSeconds = releaseSeconds;
            return copy;
        }

        public readonly DspLimiterOptions WithTruePeak(bool truePeak = true)
        {
            DspLimiterOptions copy = this;
            copy.TruePeak = truePeak;
            return copy;
        }

        public readonly bool Equals(DspLimiterOptions other)
        {
            return CeilingDecibels.Equals(other.CeilingDecibels)
                && LookaheadSeconds.Equals(other.LookaheadSeconds)
                && ReleaseSeconds.Equals(other.ReleaseSeconds)
                && TruePeak == other.TruePeak;
        }

        public override readonly bool Equals(object obj)
        {
            return obj is DspLimiterOptions other && Equals(other);
        }

        public override readonly int GetHashCode()
        {
            DxAudioHashCode hash = new();
            hash.Add(CeilingDecibels);
            hash.Add(LookaheadSeconds);
            hash.Add(ReleaseSeconds);
            hash.Add(TruePeak);
            return hash.ToHashCode();
        }
    }
}
