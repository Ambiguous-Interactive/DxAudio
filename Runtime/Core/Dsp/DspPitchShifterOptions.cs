namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>What <c>DspPitchShifterAsset.Create</c> builds an asset from.</summary>
    /// <remarks>
    /// <see cref="Default"/> and <c>new DspPitchShifterOptions()</c> are the same value, with the defaults of <see cref="DspPitchShifter"/>.
    /// Set any property, or chain <c>With*</c> methods, which each return a changed copy. A zero that you set replaces the default.
    /// </remarks>
    public struct DspPitchShifterOptions : IEquatable<DspPitchShifterOptions>
    {
        /// <summary>Options with every default, the same as <c>new DspPitchShifterOptions()</c>.</summary>
        public static DspPitchShifterOptions Default => new();

        /// <inheritdoc cref="DspPitchShifter.Semitones" path="/summary"/>
        public float Semitones { readonly get; set; }

        /// <inheritdoc cref="DspPitchShifter.WindowSeconds" path="/summary"/>
        public float WindowSeconds
        {
            readonly get => _windowSeconds ?? DspPitchShifter.DefaultWindowSeconds;
            set => _windowSeconds = value;
        }

        private float? _windowSeconds;

        public readonly DspPitchShifterOptions WithSemitones(float semitones)
        {
            DspPitchShifterOptions copy = this;
            copy.Semitones = semitones;
            return copy;
        }

        public readonly DspPitchShifterOptions WithWindowSeconds(float windowSeconds)
        {
            DspPitchShifterOptions copy = this;
            copy.WindowSeconds = windowSeconds;
            return copy;
        }

        public readonly bool Equals(DspPitchShifterOptions other)
        {
            return Semitones.Equals(other.Semitones) && WindowSeconds.Equals(other.WindowSeconds);
        }

        public override readonly bool Equals(object obj)
        {
            return obj is DspPitchShifterOptions other && Equals(other);
        }

        public override readonly int GetHashCode()
        {
            DxAudioHashCode hash = new();
            hash.Add(Semitones);
            hash.Add(WindowSeconds);
            return hash.ToHashCode();
        }
    }
}
