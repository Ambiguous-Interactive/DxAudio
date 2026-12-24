namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>What <c>DspSnareDrumAsset.Create</c> builds an asset from.</summary>
    /// <remarks>
    /// <see cref="Default"/> and <c>new DspSnareDrumOptions()</c> are the same value, with the defaults of <see cref="DspSnareDrum"/>.
    /// Set any property, or chain <c>With*</c> methods, which each return a changed copy. A zero that you set replaces the default.
    /// </remarks>
    public struct DspSnareDrumOptions : IEquatable<DspSnareDrumOptions>
    {
        /// <summary>Options with every default, the same as <c>new DspSnareDrumOptions()</c>.</summary>
        public static DspSnareDrumOptions Default => new();

        /// <inheritdoc cref="DspSnareDrum.FrequencyHz"/>
        public float FrequencyHz
        {
            readonly get => _frequencyHz ?? DspSnareDrum.DefaultFrequencyHz;
            set => _frequencyHz = value;
        }

        /// <inheritdoc cref="DspSnareDrum.DecaySeconds"/>
        public float DecaySeconds
        {
            readonly get => _decaySeconds ?? DspSnareDrum.DefaultDecaySeconds;
            set => _decaySeconds = value;
        }

        /// <inheritdoc cref="DspSnareDrum.Snappy"/>
        public float Snappy
        {
            readonly get => _snappy ?? DspSnareDrum.DefaultSnappy;
            set => _snappy = value;
        }

        /// <inheritdoc cref="DspSnareDrum.Tone"/>
        public float Tone
        {
            readonly get => _tone ?? DspSnareDrum.DefaultTone;
            set => _tone = value;
        }

        /// <inheritdoc cref="DspSnareDrum.Accent"/>
        public float Accent
        {
            readonly get => _accent ?? DspSnareDrum.DefaultAccent;
            set => _accent = value;
        }

        private float? _frequencyHz;
        private float? _decaySeconds;
        private float? _snappy;
        private float? _tone;
        private float? _accent;

        public readonly DspSnareDrumOptions WithFrequencyHz(float frequencyHz)
        {
            DspSnareDrumOptions copy = this;
            copy.FrequencyHz = frequencyHz;
            return copy;
        }

        public readonly DspSnareDrumOptions WithDecaySeconds(float decaySeconds)
        {
            DspSnareDrumOptions copy = this;
            copy.DecaySeconds = decaySeconds;
            return copy;
        }

        public readonly DspSnareDrumOptions WithSnappy(float snappy)
        {
            DspSnareDrumOptions copy = this;
            copy.Snappy = snappy;
            return copy;
        }

        public readonly DspSnareDrumOptions WithTone(float tone)
        {
            DspSnareDrumOptions copy = this;
            copy.Tone = tone;
            return copy;
        }

        public readonly DspSnareDrumOptions WithAccent(float accent)
        {
            DspSnareDrumOptions copy = this;
            copy.Accent = accent;
            return copy;
        }

        public readonly bool Equals(DspSnareDrumOptions other)
        {
            return FrequencyHz.Equals(other.FrequencyHz)
                && DecaySeconds.Equals(other.DecaySeconds)
                && Snappy.Equals(other.Snappy)
                && Tone.Equals(other.Tone)
                && Accent.Equals(other.Accent);
        }

        public override readonly bool Equals(object obj)
        {
            return obj is DspSnareDrumOptions other && Equals(other);
        }

        public override readonly int GetHashCode()
        {
            DxAudioHashCode hash = new();
            hash.Add(FrequencyHz);
            hash.Add(DecaySeconds);
            hash.Add(Snappy);
            hash.Add(Tone);
            hash.Add(Accent);
            return hash.ToHashCode();
        }
    }
}
