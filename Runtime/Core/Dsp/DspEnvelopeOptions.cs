namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>What <c>DspEnvelopeAsset.Create</c> builds an asset from.</summary>
    /// <remarks>
    /// <see cref="Default"/> and <c>new DspEnvelopeOptions()</c> are the same value, with the defaults of <see cref="DspEnvelope"/>.
    /// Set any property, or chain <c>With*</c> methods, which each return a changed copy. A zero that you set replaces the default.
    /// </remarks>
    public struct DspEnvelopeOptions : IEquatable<DspEnvelopeOptions>
    {
        /// <summary>Options with every default, the same as <c>new DspEnvelopeOptions()</c>.</summary>
        public static DspEnvelopeOptions Default => new();

        /// <summary>What the envelope gives: audio from a <see cref="DspEnvelope"/>, or control from a <see cref="DspControlEnvelope"/> for a parameter.</summary>
        public DspPortKind Output
        {
            readonly get => _output ?? DspPortKind.Audio;
            set => _output = value;
        }

        /// <inheritdoc cref="DspEnvelope.AttackSeconds"/>
        public float AttackSeconds
        {
            readonly get => _attackSeconds ?? DspEnvelope.DefaultAttackSeconds;
            set => _attackSeconds = value;
        }

        /// <inheritdoc cref="DspEnvelope.HoldSeconds"/>
        public float HoldSeconds
        {
            readonly get => _holdSeconds ?? DspEnvelope.DefaultHoldSeconds;
            set => _holdSeconds = value;
        }

        /// <inheritdoc cref="DspEnvelope.DecaySeconds"/>
        public float DecaySeconds
        {
            readonly get => _decaySeconds ?? DspEnvelope.DefaultDecaySeconds;
            set => _decaySeconds = value;
        }

        /// <inheritdoc cref="DspEnvelope.SustainLevel"/>
        public float SustainLevel
        {
            readonly get => _sustainLevel ?? DspEnvelope.DefaultSustainLevel;
            set => _sustainLevel = value;
        }

        /// <inheritdoc cref="DspEnvelope.ReleaseSeconds"/>
        public float ReleaseSeconds
        {
            readonly get => _releaseSeconds ?? DspEnvelope.DefaultReleaseSeconds;
            set => _releaseSeconds = value;
        }

        /// <inheritdoc cref="DspEnvelope.Curve"/>
        public DspEnvelopeCurve Curve
        {
            readonly get => _curve ?? DspEnvelope.DefaultCurve;
            set => _curve = value;
        }

        private DspPortKind? _output;
        private float? _attackSeconds;
        private float? _holdSeconds;
        private float? _decaySeconds;
        private float? _sustainLevel;
        private float? _releaseSeconds;
        private DspEnvelopeCurve? _curve;

        public readonly DspEnvelopeOptions WithOutput(DspPortKind output)
        {
            DspEnvelopeOptions copy = this;
            copy.Output = output;
            return copy;
        }

        public readonly DspEnvelopeOptions WithAttackSeconds(float attackSeconds)
        {
            DspEnvelopeOptions copy = this;
            copy.AttackSeconds = attackSeconds;
            return copy;
        }

        public readonly DspEnvelopeOptions WithHoldSeconds(float holdSeconds)
        {
            DspEnvelopeOptions copy = this;
            copy.HoldSeconds = holdSeconds;
            return copy;
        }

        public readonly DspEnvelopeOptions WithDecaySeconds(float decaySeconds)
        {
            DspEnvelopeOptions copy = this;
            copy.DecaySeconds = decaySeconds;
            return copy;
        }

        public readonly DspEnvelopeOptions WithSustainLevel(float sustainLevel)
        {
            DspEnvelopeOptions copy = this;
            copy.SustainLevel = sustainLevel;
            return copy;
        }

        public readonly DspEnvelopeOptions WithReleaseSeconds(float releaseSeconds)
        {
            DspEnvelopeOptions copy = this;
            copy.ReleaseSeconds = releaseSeconds;
            return copy;
        }

        public readonly DspEnvelopeOptions WithCurve(DspEnvelopeCurve curve)
        {
            DspEnvelopeOptions copy = this;
            copy.Curve = curve;
            return copy;
        }

        public readonly bool Equals(DspEnvelopeOptions other)
        {
            return Output == other.Output
                && AttackSeconds.Equals(other.AttackSeconds)
                && HoldSeconds.Equals(other.HoldSeconds)
                && DecaySeconds.Equals(other.DecaySeconds)
                && SustainLevel.Equals(other.SustainLevel)
                && ReleaseSeconds.Equals(other.ReleaseSeconds)
                && Curve == other.Curve;
        }

        public override readonly bool Equals(object obj)
        {
            return obj is DspEnvelopeOptions other && Equals(other);
        }

        public override readonly int GetHashCode()
        {
            DxAudioHashCode hash = new();
            hash.Add((int)Output);
            hash.Add(AttackSeconds);
            hash.Add(HoldSeconds);
            hash.Add(DecaySeconds);
            hash.Add(SustainLevel);
            hash.Add(ReleaseSeconds);
            hash.Add((int)Curve);
            return hash.ToHashCode();
        }
    }
}
