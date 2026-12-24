namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>What <c>DspStepSequencerAsset.Create</c> builds an asset from.</summary>
    /// <remarks>
    /// <see cref="Default"/> and <c>new DspStepSequencerOptions()</c> are the same value, with the defaults of <see cref="DspStepSequencer"/>.
    /// Set any property, or chain <c>With*</c> methods, which each return a changed copy. A zero that you set replaces the default.
    /// </remarks>
    public struct DspStepSequencerOptions : IEquatable<DspStepSequencerOptions>
    {
        /// <summary>Options with every default, the same as <c>new DspStepSequencerOptions()</c>.</summary>
        public static DspStepSequencerOptions Default => new();

        /// <summary>Up to <see cref="DspStepSequencer.MaximumSteps"/> space-separated step values in [0, 1]. Blank text is the default pattern, "1 0 0 0".</summary>
        public string Pattern
        {
            readonly get => string.IsNullOrWhiteSpace(_pattern) ? DspStepSequencer.DefaultPattern : _pattern;
            set => _pattern = value;
        }

        /// <inheritdoc cref="DspStepSequencer.MinimumValue"/>
        public float MinimumValue { readonly get; set; }

        /// <inheritdoc cref="DspStepSequencer.MaximumValue"/>
        public float MaximumValue
        {
            readonly get => _maximumValue ?? DspStepSequencer.DefaultMaximumValue;
            set => _maximumValue = value;
        }

        /// <inheritdoc cref="DspStepSequencer.OutputMode"/>
        public DspStepSequencerOutputMode OutputMode
        {
            readonly get => _outputMode ?? DspStepSequencer.DefaultOutputMode;
            set => _outputMode = value;
        }

        /// <inheritdoc cref="DspStepSequencer.GatePulseFrames"/>
        public int GatePulseFrames
        {
            readonly get => _gatePulseFrames ?? DspStepSequencer.DefaultGatePulseFrames;
            set => _gatePulseFrames = value;
        }

        private string _pattern;
        private float? _maximumValue;
        private DspStepSequencerOutputMode? _outputMode;
        private int? _gatePulseFrames;

        public readonly DspStepSequencerOptions WithPattern(string pattern)
        {
            DspStepSequencerOptions copy = this;
            copy.Pattern = pattern;
            return copy;
        }

        public readonly DspStepSequencerOptions WithMinimumValue(float minimumValue)
        {
            DspStepSequencerOptions copy = this;
            copy.MinimumValue = minimumValue;
            return copy;
        }

        public readonly DspStepSequencerOptions WithMaximumValue(float maximumValue)
        {
            DspStepSequencerOptions copy = this;
            copy.MaximumValue = maximumValue;
            return copy;
        }

        public readonly DspStepSequencerOptions WithOutputMode(DspStepSequencerOutputMode outputMode)
        {
            DspStepSequencerOptions copy = this;
            copy.OutputMode = outputMode;
            return copy;
        }

        public readonly DspStepSequencerOptions WithGatePulseFrames(int gatePulseFrames)
        {
            DspStepSequencerOptions copy = this;
            copy.GatePulseFrames = gatePulseFrames;
            return copy;
        }

        public readonly bool Equals(DspStepSequencerOptions other)
        {
            return string.Equals(Pattern, other.Pattern, StringComparison.Ordinal)
                && MinimumValue.Equals(other.MinimumValue)
                && MaximumValue.Equals(other.MaximumValue)
                && OutputMode == other.OutputMode
                && GatePulseFrames == other.GatePulseFrames;
        }

        public override readonly bool Equals(object obj)
        {
            return obj is DspStepSequencerOptions other && Equals(other);
        }

        public override readonly int GetHashCode()
        {
            DxAudioHashCode hash = new();
            hash.Add(Pattern);
            hash.Add(MinimumValue);
            hash.Add(MaximumValue);
            hash.Add((int)OutputMode);
            hash.Add(GatePulseFrames);
            return hash.ToHashCode();
        }
    }
}
