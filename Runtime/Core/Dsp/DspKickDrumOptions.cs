namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>What <c>DspKickDrumAsset.Create</c> builds an asset from.</summary>
    /// <remarks>
    /// <see cref="Default"/> and <c>new DspKickDrumOptions()</c> are the same value, with the defaults of <see cref="DspKickDrum"/>.
    /// Set any property, or chain <c>With*</c> methods, which each return a changed copy. A zero that you set replaces the default.
    /// </remarks>
    public struct DspKickDrumOptions : IEquatable<DspKickDrumOptions>
    {
        /// <summary>Options with every default, the same as <c>new DspKickDrumOptions()</c>.</summary>
        public static DspKickDrumOptions Default => new();

        /// <inheritdoc cref="DspKickDrum.FrequencyHz"/>
        public float FrequencyHz
        {
            readonly get => _frequencyHz ?? DspKickDrum.DefaultFrequencyHz;
            set => _frequencyHz = value;
        }

        /// <inheritdoc cref="DspKickDrum.StartFrequencyHz"/>
        public float StartFrequencyHz
        {
            readonly get => _startFrequencyHz ?? DspKickDrum.DefaultStartFrequencyHz;
            set => _startFrequencyHz = value;
        }

        /// <inheritdoc cref="DspKickDrum.PitchDecaySeconds"/>
        public float PitchDecaySeconds
        {
            readonly get => _pitchDecaySeconds ?? DspKickDrum.DefaultPitchDecaySeconds;
            set => _pitchDecaySeconds = value;
        }

        /// <inheritdoc cref="DspKickDrum.DecaySeconds"/>
        public float DecaySeconds
        {
            readonly get => _decaySeconds ?? DspKickDrum.DefaultDecaySeconds;
            set => _decaySeconds = value;
        }

        /// <inheritdoc cref="DspKickDrum.Tone"/>
        public float Tone
        {
            readonly get => _tone ?? DspKickDrum.DefaultTone;
            set => _tone = value;
        }

        /// <inheritdoc cref="DspKickDrum.Click"/>
        public float Click
        {
            readonly get => _click ?? DspKickDrum.DefaultClick;
            set => _click = value;
        }

        /// <inheritdoc cref="DspKickDrum.Accent"/>
        public float Accent
        {
            readonly get => _accent ?? DspKickDrum.DefaultAccent;
            set => _accent = value;
        }

        private float? _frequencyHz;
        private float? _startFrequencyHz;
        private float? _pitchDecaySeconds;
        private float? _decaySeconds;
        private float? _tone;
        private float? _click;
        private float? _accent;

        public readonly DspKickDrumOptions WithFrequencyHz(float frequencyHz)
        {
            DspKickDrumOptions copy = this;
            copy.FrequencyHz = frequencyHz;
            return copy;
        }

        public readonly DspKickDrumOptions WithStartFrequencyHz(float startFrequencyHz)
        {
            DspKickDrumOptions copy = this;
            copy.StartFrequencyHz = startFrequencyHz;
            return copy;
        }

        public readonly DspKickDrumOptions WithPitchDecaySeconds(float pitchDecaySeconds)
        {
            DspKickDrumOptions copy = this;
            copy.PitchDecaySeconds = pitchDecaySeconds;
            return copy;
        }

        public readonly DspKickDrumOptions WithDecaySeconds(float decaySeconds)
        {
            DspKickDrumOptions copy = this;
            copy.DecaySeconds = decaySeconds;
            return copy;
        }

        public readonly DspKickDrumOptions WithTone(float tone)
        {
            DspKickDrumOptions copy = this;
            copy.Tone = tone;
            return copy;
        }

        public readonly DspKickDrumOptions WithClick(float click)
        {
            DspKickDrumOptions copy = this;
            copy.Click = click;
            return copy;
        }

        public readonly DspKickDrumOptions WithAccent(float accent)
        {
            DspKickDrumOptions copy = this;
            copy.Accent = accent;
            return copy;
        }

        public readonly bool Equals(DspKickDrumOptions other)
        {
            return FrequencyHz.Equals(other.FrequencyHz)
                && StartFrequencyHz.Equals(other.StartFrequencyHz)
                && PitchDecaySeconds.Equals(other.PitchDecaySeconds)
                && DecaySeconds.Equals(other.DecaySeconds)
                && Tone.Equals(other.Tone)
                && Click.Equals(other.Click)
                && Accent.Equals(other.Accent);
        }

        public override readonly bool Equals(object obj)
        {
            return obj is DspKickDrumOptions other && Equals(other);
        }

        public override readonly int GetHashCode()
        {
            DxAudioHashCode hash = new();
            hash.Add(FrequencyHz);
            hash.Add(StartFrequencyHz);
            hash.Add(PitchDecaySeconds);
            hash.Add(DecaySeconds);
            hash.Add(Tone);
            hash.Add(Click);
            hash.Add(Accent);
            return hash.ToHashCode();
        }
    }
}
