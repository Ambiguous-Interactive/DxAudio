namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>What <c>DspCompressorAsset.Create</c> builds an asset from.</summary>
    /// <remarks>
    /// <see cref="Default"/> and <c>new DspCompressorOptions()</c> are the same value, with the defaults of <see cref="DspCompressor"/>.
    /// Set any property, or chain <c>With*</c> methods, which each return a changed copy. A zero that you set replaces the default.
    /// </remarks>
    public struct DspCompressorOptions : IEquatable<DspCompressorOptions>
    {
        /// <summary>Options with every default, the same as <c>new DspCompressorOptions()</c>.</summary>
        public static DspCompressorOptions Default => new();

        /// <inheritdoc cref="DspCompressor.ThresholdDecibels" path="/summary"/>
        public float ThresholdDecibels
        {
            readonly get => _thresholdDecibels ?? DspCompressor.DefaultThresholdDecibels;
            set => _thresholdDecibels = value;
        }

        /// <inheritdoc cref="DspCompressor.Ratio" path="/summary"/>
        public float Ratio
        {
            readonly get => _ratio ?? DspCompressor.DefaultRatio;
            set => _ratio = value;
        }

        /// <inheritdoc cref="DspCompressor.AttackSeconds" path="/summary"/>
        public float AttackSeconds
        {
            readonly get => _attackSeconds ?? DspCompressor.DefaultAttackSeconds;
            set => _attackSeconds = value;
        }

        /// <inheritdoc cref="DspCompressor.ReleaseSeconds" path="/summary"/>
        public float ReleaseSeconds
        {
            readonly get => _releaseSeconds ?? DspCompressor.DefaultReleaseSeconds;
            set => _releaseSeconds = value;
        }

        /// <inheritdoc cref="DspCompressor.MakeupDecibels" path="/summary"/>
        public float MakeupDecibels { readonly get; set; }

        private float? _thresholdDecibels;
        private float? _ratio;
        private float? _attackSeconds;
        private float? _releaseSeconds;

        public readonly DspCompressorOptions WithThresholdDecibels(float thresholdDecibels)
        {
            DspCompressorOptions copy = this;
            copy.ThresholdDecibels = thresholdDecibels;
            return copy;
        }

        public readonly DspCompressorOptions WithRatio(float ratio)
        {
            DspCompressorOptions copy = this;
            copy.Ratio = ratio;
            return copy;
        }

        public readonly DspCompressorOptions WithAttackSeconds(float attackSeconds)
        {
            DspCompressorOptions copy = this;
            copy.AttackSeconds = attackSeconds;
            return copy;
        }

        public readonly DspCompressorOptions WithReleaseSeconds(float releaseSeconds)
        {
            DspCompressorOptions copy = this;
            copy.ReleaseSeconds = releaseSeconds;
            return copy;
        }

        public readonly DspCompressorOptions WithMakeupDecibels(float makeupDecibels)
        {
            DspCompressorOptions copy = this;
            copy.MakeupDecibels = makeupDecibels;
            return copy;
        }

        public readonly bool Equals(DspCompressorOptions other)
        {
            return ThresholdDecibels.Equals(other.ThresholdDecibels)
                && Ratio.Equals(other.Ratio)
                && AttackSeconds.Equals(other.AttackSeconds)
                && ReleaseSeconds.Equals(other.ReleaseSeconds)
                && MakeupDecibels.Equals(other.MakeupDecibels);
        }

        public override readonly bool Equals(object obj)
        {
            return obj is DspCompressorOptions other && Equals(other);
        }

        public override readonly int GetHashCode()
        {
            DxAudioHashCode hash = new();
            hash.Add(ThresholdDecibels);
            hash.Add(Ratio);
            hash.Add(AttackSeconds);
            hash.Add(ReleaseSeconds);
            hash.Add(MakeupDecibels);
            return hash.ToHashCode();
        }
    }
}
