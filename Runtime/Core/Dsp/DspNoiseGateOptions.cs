namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>What <c>DspNoiseGateAsset.Create</c> builds an asset from.</summary>
    /// <remarks>
    /// <see cref="Default"/> and <c>new DspNoiseGateOptions()</c> are the same value, with the defaults of <see cref="DspNoiseGate"/>.
    /// Set any property, or chain <c>With*</c> methods, which each return a changed copy. A zero that you set replaces the default.
    /// </remarks>
    public struct DspNoiseGateOptions : IEquatable<DspNoiseGateOptions>
    {
        /// <summary>Options with every default, the same as <c>new DspNoiseGateOptions()</c>.</summary>
        public static DspNoiseGateOptions Default => new();

        /// <inheritdoc cref="DspNoiseGate.ThresholdDecibels" path="/summary"/>
        public float ThresholdDecibels
        {
            readonly get => _thresholdDecibels ?? DspNoiseGate.DefaultThresholdDecibels;
            set => _thresholdDecibels = value;
        }

        /// <inheritdoc cref="DspNoiseGate.AttackSeconds" path="/summary"/>
        public float AttackSeconds
        {
            readonly get => _attackSeconds ?? DspNoiseGate.DefaultAttackSeconds;
            set => _attackSeconds = value;
        }

        /// <inheritdoc cref="DspNoiseGate.ReleaseSeconds" path="/summary"/>
        public float ReleaseSeconds
        {
            readonly get => _releaseSeconds ?? DspNoiseGate.DefaultReleaseSeconds;
            set => _releaseSeconds = value;
        }

        private float? _thresholdDecibels;
        private float? _attackSeconds;
        private float? _releaseSeconds;

        public readonly DspNoiseGateOptions WithThresholdDecibels(float thresholdDecibels)
        {
            DspNoiseGateOptions copy = this;
            copy.ThresholdDecibels = thresholdDecibels;
            return copy;
        }

        public readonly DspNoiseGateOptions WithAttackSeconds(float attackSeconds)
        {
            DspNoiseGateOptions copy = this;
            copy.AttackSeconds = attackSeconds;
            return copy;
        }

        public readonly DspNoiseGateOptions WithReleaseSeconds(float releaseSeconds)
        {
            DspNoiseGateOptions copy = this;
            copy.ReleaseSeconds = releaseSeconds;
            return copy;
        }

        public readonly bool Equals(DspNoiseGateOptions other)
        {
            return ThresholdDecibels.Equals(other.ThresholdDecibels) && AttackSeconds.Equals(other.AttackSeconds) && ReleaseSeconds.Equals(other.ReleaseSeconds);
        }

        public override readonly bool Equals(object obj)
        {
            return obj is DspNoiseGateOptions other && Equals(other);
        }

        public override readonly int GetHashCode()
        {
            DxAudioHashCode hash = new();
            hash.Add(ThresholdDecibels);
            hash.Add(AttackSeconds);
            hash.Add(ReleaseSeconds);
            return hash.ToHashCode();
        }
    }
}
