namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>What <c>DspFilterAsset.Create</c> builds an asset from.</summary>
    /// <remarks>
    /// <see cref="Default"/> and <c>new DspFilterOptions()</c> are the same value, with the defaults of <see cref="DspFilter"/>.
    /// Set any property, or chain <c>With*</c> methods, which each return a changed copy. A zero that you set replaces the default.
    /// </remarks>
    public struct DspFilterOptions : IEquatable<DspFilterOptions>
    {
        /// <summary>Options with every default, the same as <c>new DspFilterOptions()</c>.</summary>
        public static DspFilterOptions Default => new();

        /// <inheritdoc cref="DspFilter.Mode" path="/summary"/>
        public DspFilterMode Mode
        {
            readonly get => _mode ?? DspFilter.DefaultMode;
            set => _mode = value;
        }

        /// <inheritdoc cref="DspFilter.FrequencyHz" path="/summary"/>
        public float FrequencyHz
        {
            readonly get => _frequencyHz ?? DspFilter.DefaultFrequencyHz;
            set => _frequencyHz = value;
        }

        /// <inheritdoc cref="DspFilter.Quality" path="/summary"/>
        public float Quality
        {
            readonly get => _quality ?? DspFilter.DefaultQuality;
            set => _quality = value;
        }

        /// <inheritdoc cref="DspFilter.PeakDecibels" path="/summary"/>
        public float PeakDecibels { readonly get; set; }

        private DspFilterMode? _mode;
        private float? _frequencyHz;
        private float? _quality;

        public readonly DspFilterOptions WithMode(DspFilterMode mode)
        {
            DspFilterOptions copy = this;
            copy.Mode = mode;
            return copy;
        }

        public readonly DspFilterOptions WithFrequencyHz(float frequencyHz)
        {
            DspFilterOptions copy = this;
            copy.FrequencyHz = frequencyHz;
            return copy;
        }

        public readonly DspFilterOptions WithQuality(float quality)
        {
            DspFilterOptions copy = this;
            copy.Quality = quality;
            return copy;
        }

        public readonly DspFilterOptions WithPeakDecibels(float peakDecibels)
        {
            DspFilterOptions copy = this;
            copy.PeakDecibels = peakDecibels;
            return copy;
        }

        public readonly bool Equals(DspFilterOptions other)
        {
            return Mode == other.Mode && FrequencyHz.Equals(other.FrequencyHz) && Quality.Equals(other.Quality) && PeakDecibels.Equals(other.PeakDecibels);
        }

        public override readonly bool Equals(object obj)
        {
            return obj is DspFilterOptions other && Equals(other);
        }

        public override readonly int GetHashCode()
        {
            DxAudioHashCode hash = new();
            hash.Add((int)Mode);
            hash.Add(FrequencyHz);
            hash.Add(Quality);
            hash.Add(PeakDecibels);
            return hash.ToHashCode();
        }
    }
}
