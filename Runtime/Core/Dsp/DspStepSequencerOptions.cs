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

        /// <summary>The steps to play, "1 0 0 0" by default. The asset keeps a pattern that is not valid, so that you can see its <see cref="DspStepPattern.Problem"/>.</summary>
        public DspStepPattern Pattern
        {
            readonly get => _pattern ?? DspStepSequencer.DefaultPattern;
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

        private DspStepPattern? _pattern;
        private float? _maximumValue;
        private DspStepSequencerOutputMode? _outputMode;
        private int? _gatePulseFrames;

        public readonly DspStepSequencerOptions WithPattern(DspStepPattern pattern)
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
            return Pattern.Equals(other.Pattern)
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
            hash.Add(Pattern.GetHashCode());
            hash.Add(MinimumValue);
            hash.Add(MaximumValue);
            hash.Add((int)OutputMode);
            hash.Add(GatePulseFrames);
            return hash.ToHashCode();
        }
    }
}
