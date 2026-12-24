namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>What <c>DspAdEnvelopeAsset.Create</c> builds an asset from.</summary>
    /// <remarks>
    /// <see cref="Default"/> and <c>new DspAdEnvelopeOptions()</c> are the same value, with the defaults of <see cref="DspAdEnvelope"/>.
    /// Set any property, or chain <c>With*</c> methods, which each return a changed copy. A zero that you set replaces the default.
    /// </remarks>
    public struct DspAdEnvelopeOptions : IEquatable<DspAdEnvelopeOptions>
    {
        /// <summary>Options with every default, the same as <c>new DspAdEnvelopeOptions()</c>.</summary>
        public static DspAdEnvelopeOptions Default => new();

        /// <inheritdoc cref="DspAdEnvelope.AttackSeconds"/>
        public float AttackSeconds
        {
            readonly get => _attackSeconds ?? DspAdEnvelope.DefaultAttackSeconds;
            set => _attackSeconds = value;
        }

        /// <inheritdoc cref="DspAdEnvelope.DecaySeconds"/>
        public float DecaySeconds
        {
            readonly get => _decaySeconds ?? DspAdEnvelope.DefaultDecaySeconds;
            set => _decaySeconds = value;
        }

        /// <inheritdoc cref="DspAdEnvelope.Curve"/>
        public DspEnvelopeCurve Curve
        {
            readonly get => _curve ?? DspAdEnvelope.DefaultCurve;
            set => _curve = value;
        }

        private float? _attackSeconds;
        private float? _decaySeconds;
        private DspEnvelopeCurve? _curve;

        public readonly DspAdEnvelopeOptions WithAttackSeconds(float attackSeconds)
        {
            DspAdEnvelopeOptions copy = this;
            copy.AttackSeconds = attackSeconds;
            return copy;
        }

        public readonly DspAdEnvelopeOptions WithDecaySeconds(float decaySeconds)
        {
            DspAdEnvelopeOptions copy = this;
            copy.DecaySeconds = decaySeconds;
            return copy;
        }

        public readonly DspAdEnvelopeOptions WithCurve(DspEnvelopeCurve curve)
        {
            DspAdEnvelopeOptions copy = this;
            copy.Curve = curve;
            return copy;
        }

        public readonly bool Equals(DspAdEnvelopeOptions other)
        {
            return AttackSeconds.Equals(other.AttackSeconds) && DecaySeconds.Equals(other.DecaySeconds) && Curve == other.Curve;
        }

        public override readonly bool Equals(object obj)
        {
            return obj is DspAdEnvelopeOptions other && Equals(other);
        }

        public override readonly int GetHashCode()
        {
            DxAudioHashCode hash = new();
            hash.Add(AttackSeconds);
            hash.Add(DecaySeconds);
            hash.Add((int)Curve);
            return hash.ToHashCode();
        }
    }
}
