namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>What <c>DspHiHatAsset.Create</c> builds an asset from.</summary>
    /// <remarks>
    /// <see cref="Default"/> and <c>new DspHiHatOptions()</c> are the same value, with the defaults of <see cref="DspHiHat"/>.
    /// Set any property, or chain <c>With*</c> methods, which each return a changed copy. A zero that you set replaces the default.
    /// </remarks>
    public struct DspHiHatOptions : IEquatable<DspHiHatOptions>
    {
        /// <summary>Options with every default, the same as <c>new DspHiHatOptions()</c>.</summary>
        public static DspHiHatOptions Default => new();

        /// <inheritdoc cref="DspHiHat.DecaySeconds"/>
        public float DecaySeconds
        {
            readonly get => _decaySeconds ?? DspHiHat.DefaultDecaySeconds;
            set => _decaySeconds = value;
        }

        /// <inheritdoc cref="DspHiHat.Tone"/>
        public float Tone
        {
            readonly get => _tone ?? DspHiHat.DefaultTone;
            set => _tone = value;
        }

        /// <inheritdoc cref="DspHiHat.Accent"/>
        public float Accent
        {
            readonly get => _accent ?? DspHiHat.DefaultAccent;
            set => _accent = value;
        }

        private float? _decaySeconds;
        private float? _tone;
        private float? _accent;

        public readonly DspHiHatOptions WithDecaySeconds(float decaySeconds)
        {
            DspHiHatOptions copy = this;
            copy.DecaySeconds = decaySeconds;
            return copy;
        }

        public readonly DspHiHatOptions WithTone(float tone)
        {
            DspHiHatOptions copy = this;
            copy.Tone = tone;
            return copy;
        }

        public readonly DspHiHatOptions WithAccent(float accent)
        {
            DspHiHatOptions copy = this;
            copy.Accent = accent;
            return copy;
        }

        public readonly bool Equals(DspHiHatOptions other)
        {
            return DecaySeconds.Equals(other.DecaySeconds) && Tone.Equals(other.Tone) && Accent.Equals(other.Accent);
        }

        public override readonly bool Equals(object obj)
        {
            return obj is DspHiHatOptions other && Equals(other);
        }

        public override readonly int GetHashCode()
        {
            DxAudioHashCode hash = new();
            hash.Add(DecaySeconds);
            hash.Add(Tone);
            hash.Add(Accent);
            return hash.ToHashCode();
        }
    }
}
