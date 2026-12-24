namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>What <c>DspKarplusStringAsset.Create</c> builds an asset from.</summary>
    /// <remarks>
    /// <see cref="Default"/> and <c>new DspKarplusStringOptions()</c> are the same value, with the defaults of <see cref="DspKarplusString"/>.
    /// Set any property, or chain <c>With*</c> methods, which each return a changed copy. A zero that you set replaces the default.
    /// </remarks>
    public struct DspKarplusStringOptions : IEquatable<DspKarplusStringOptions>
    {
        /// <summary>Options with every default, the same as <c>new DspKarplusStringOptions()</c>.</summary>
        public static DspKarplusStringOptions Default => new();

        /// <inheritdoc cref="DspKarplusString.FrequencyHz"/>
        public float FrequencyHz
        {
            readonly get => _frequencyHz ?? DspKarplusString.DefaultFrequencyHz;
            set => _frequencyHz = value;
        }

        /// <inheritdoc cref="DspKarplusString.DecaySeconds"/>
        public float DecaySeconds
        {
            readonly get => _decaySeconds ?? DspKarplusString.DefaultDecaySeconds;
            set => _decaySeconds = value;
        }

        /// <inheritdoc cref="DspKarplusString.Brightness"/>
        public float Brightness
        {
            readonly get => _brightness ?? DspKarplusString.DefaultBrightness;
            set => _brightness = value;
        }

        /// <inheritdoc cref="DspKarplusString.Damping"/>
        public float Damping
        {
            readonly get => _damping ?? DspKarplusString.DefaultDamping;
            set => _damping = value;
        }

        /// <inheritdoc cref="DspKarplusString.ExcitationDurationSeconds"/>
        public float ExcitationDurationSeconds
        {
            readonly get => _excitationDurationSeconds ?? DspKarplusString.DefaultExcitationSeconds;
            set => _excitationDurationSeconds = value;
        }

        /// <inheritdoc cref="DspKarplusString.Velocity"/>
        public float Velocity
        {
            readonly get => _velocity ?? DspKarplusString.DefaultVelocity;
            set => _velocity = value;
        }

        /// <inheritdoc cref="DspKarplusString.Feedback"/>
        public float Feedback
        {
            readonly get => _feedback ?? DspKarplusString.DefaultFeedback;
            set => _feedback = value;
        }

        private float? _frequencyHz;
        private float? _decaySeconds;
        private float? _brightness;
        private float? _damping;
        private float? _excitationDurationSeconds;
        private float? _velocity;
        private float? _feedback;

        public readonly DspKarplusStringOptions WithFrequencyHz(float frequencyHz)
        {
            DspKarplusStringOptions copy = this;
            copy.FrequencyHz = frequencyHz;
            return copy;
        }

        public readonly DspKarplusStringOptions WithDecaySeconds(float decaySeconds)
        {
            DspKarplusStringOptions copy = this;
            copy.DecaySeconds = decaySeconds;
            return copy;
        }

        public readonly DspKarplusStringOptions WithBrightness(float brightness)
        {
            DspKarplusStringOptions copy = this;
            copy.Brightness = brightness;
            return copy;
        }

        public readonly DspKarplusStringOptions WithDamping(float damping)
        {
            DspKarplusStringOptions copy = this;
            copy.Damping = damping;
            return copy;
        }

        public readonly DspKarplusStringOptions WithExcitationDurationSeconds(float excitationDurationSeconds)
        {
            DspKarplusStringOptions copy = this;
            copy.ExcitationDurationSeconds = excitationDurationSeconds;
            return copy;
        }

        public readonly DspKarplusStringOptions WithVelocity(float velocity)
        {
            DspKarplusStringOptions copy = this;
            copy.Velocity = velocity;
            return copy;
        }

        public readonly DspKarplusStringOptions WithFeedback(float feedback)
        {
            DspKarplusStringOptions copy = this;
            copy.Feedback = feedback;
            return copy;
        }

        public readonly bool Equals(DspKarplusStringOptions other)
        {
            return FrequencyHz.Equals(other.FrequencyHz)
                && DecaySeconds.Equals(other.DecaySeconds)
                && Brightness.Equals(other.Brightness)
                && Damping.Equals(other.Damping)
                && ExcitationDurationSeconds.Equals(other.ExcitationDurationSeconds)
                && Velocity.Equals(other.Velocity)
                && Feedback.Equals(other.Feedback);
        }

        public override readonly bool Equals(object obj)
        {
            return obj is DspKarplusStringOptions other && Equals(other);
        }

        public override readonly int GetHashCode()
        {
            DxAudioHashCode hash = new();
            hash.Add(FrequencyHz);
            hash.Add(DecaySeconds);
            hash.Add(Brightness);
            hash.Add(Damping);
            hash.Add(ExcitationDurationSeconds);
            hash.Add(Velocity);
            hash.Add(Feedback);
            return hash.ToHashCode();
        }
    }
}
