namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>What <c>DspThudAsset.Create</c> builds an asset from.</summary>
    /// <remarks>
    /// <see cref="Default"/> and <c>new DspThudOptions()</c> are the same value, with the defaults of <see cref="DspThud"/>.
    /// Set any property, or chain <c>With*</c> methods, which each return a changed copy. A zero that you set replaces the default.
    /// </remarks>
    public struct DspThudOptions : IEquatable<DspThudOptions>
    {
        /// <summary>Options with every default, the same as <c>new DspThudOptions()</c>.</summary>
        public static DspThudOptions Default => new();

        /// <inheritdoc cref="DspThud.FrequencyHz"/>
        public float FrequencyHz
        {
            readonly get => _frequencyHz ?? DspThud.DefaultFrequencyHz;
            set => _frequencyHz = value;
        }

        /// <inheritdoc cref="DspThud.StartFrequencyHz"/>
        public float StartFrequencyHz
        {
            readonly get => _startFrequencyHz ?? DspThud.DefaultStartFrequencyHz;
            set => _startFrequencyHz = value;
        }

        /// <inheritdoc cref="DspThud.PitchDecaySeconds"/>
        public float PitchDecaySeconds
        {
            readonly get => _pitchDecaySeconds ?? DspThud.DefaultPitchDecaySeconds;
            set => _pitchDecaySeconds = value;
        }

        /// <inheritdoc cref="DspThud.DecaySeconds"/>
        public float DecaySeconds
        {
            readonly get => _decaySeconds ?? DspThud.DefaultDecaySeconds;
            set => _decaySeconds = value;
        }

        /// <inheritdoc cref="DspThud.ClickAmount"/>
        public float ClickAmount
        {
            readonly get => _clickAmount ?? DspThud.DefaultClickAmount;
            set => _clickAmount = value;
        }

        /// <inheritdoc cref="DspThud.ClickDurationSeconds"/>
        public float ClickDurationSeconds
        {
            readonly get => _clickDurationSeconds ?? DspThud.DefaultClickDurationSeconds;
            set => _clickDurationSeconds = value;
        }

        /// <inheritdoc cref="DspThud.Velocity"/>
        public float Velocity
        {
            readonly get => _velocity ?? DspThud.DefaultVelocity;
            set => _velocity = value;
        }

        private float? _frequencyHz;
        private float? _startFrequencyHz;
        private float? _pitchDecaySeconds;
        private float? _decaySeconds;
        private float? _clickAmount;
        private float? _clickDurationSeconds;
        private float? _velocity;

        public readonly DspThudOptions WithFrequencyHz(float frequencyHz)
        {
            DspThudOptions copy = this;
            copy.FrequencyHz = frequencyHz;
            return copy;
        }

        public readonly DspThudOptions WithStartFrequencyHz(float startFrequencyHz)
        {
            DspThudOptions copy = this;
            copy.StartFrequencyHz = startFrequencyHz;
            return copy;
        }

        public readonly DspThudOptions WithPitchDecaySeconds(float pitchDecaySeconds)
        {
            DspThudOptions copy = this;
            copy.PitchDecaySeconds = pitchDecaySeconds;
            return copy;
        }

        public readonly DspThudOptions WithDecaySeconds(float decaySeconds)
        {
            DspThudOptions copy = this;
            copy.DecaySeconds = decaySeconds;
            return copy;
        }

        public readonly DspThudOptions WithClickAmount(float clickAmount)
        {
            DspThudOptions copy = this;
            copy.ClickAmount = clickAmount;
            return copy;
        }

        public readonly DspThudOptions WithClickDurationSeconds(float clickDurationSeconds)
        {
            DspThudOptions copy = this;
            copy.ClickDurationSeconds = clickDurationSeconds;
            return copy;
        }

        public readonly DspThudOptions WithVelocity(float velocity)
        {
            DspThudOptions copy = this;
            copy.Velocity = velocity;
            return copy;
        }

        public readonly bool Equals(DspThudOptions other)
        {
            return FrequencyHz.Equals(other.FrequencyHz)
                && StartFrequencyHz.Equals(other.StartFrequencyHz)
                && PitchDecaySeconds.Equals(other.PitchDecaySeconds)
                && DecaySeconds.Equals(other.DecaySeconds)
                && ClickAmount.Equals(other.ClickAmount)
                && ClickDurationSeconds.Equals(other.ClickDurationSeconds)
                && Velocity.Equals(other.Velocity);
        }

        public override readonly bool Equals(object obj)
        {
            return obj is DspThudOptions other && Equals(other);
        }

        public override readonly int GetHashCode()
        {
            DxAudioHashCode hash = new();
            hash.Add(FrequencyHz);
            hash.Add(StartFrequencyHz);
            hash.Add(PitchDecaySeconds);
            hash.Add(DecaySeconds);
            hash.Add(ClickAmount);
            hash.Add(ClickDurationSeconds);
            hash.Add(Velocity);
            return hash.ToHashCode();
        }
    }
}
