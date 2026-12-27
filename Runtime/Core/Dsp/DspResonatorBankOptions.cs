namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>What <c>DspResonatorBankAsset.Create</c> builds an asset from.</summary>
    /// <remarks>
    /// <see cref="Default"/> and <c>new DspResonatorBankOptions()</c> are the same value, with the defaults of <see cref="DspResonatorBank"/>.
    /// Set any property, or chain <c>With*</c> methods, which each return a changed copy. A zero that you set replaces the default.
    /// </remarks>
    public struct DspResonatorBankOptions : IEquatable<DspResonatorBankOptions>
    {
        /// <summary>Options with every default, the same as <c>new DspResonatorBankOptions()</c>.</summary>
        public static DspResonatorBankOptions Default => new();

        /// <inheritdoc cref="DspResonatorBank.ModeCount"/>
        public int ModeCount
        {
            readonly get => _modeCount ?? DspResonatorBank.DefaultModeCount;
            set => _modeCount = value;
        }

        /// <inheritdoc cref="DspResonatorBank.BaseFrequencyHz"/>
        public float BaseFrequencyHz
        {
            readonly get => _baseFrequencyHz ?? DspResonatorBank.DefaultBaseFrequencyHz;
            set => _baseFrequencyHz = value;
        }

        /// <summary>Table of frequency ratios for the modes.</summary>
        public DspResonatorRatioSet RatioSet
        {
            readonly get => _ratioSet ?? DspResonatorRatioSet.Metal;
            set => _ratioSet = value;
        }

        /// <summary>Up to 16 finite numbers above 0 that each multiply the base frequency into the pitch of a mode. They replace <see cref="RatioSet"/>, and null plays the set. The asset copies them. Options compare this array by reference.</summary>
        public float[] CustomRatios { readonly get; set; }

        /// <inheritdoc cref="DspResonatorBank.DecaySeconds"/>
        public float DecaySeconds
        {
            readonly get => _decaySeconds ?? DspResonatorBank.DefaultDecaySeconds;
            set => _decaySeconds = value;
        }

        /// <inheritdoc cref="DspResonatorBank.BrightnessTilt"/>
        public float BrightnessTilt { readonly get; set; }

        /// <inheritdoc cref="DspResonatorBank.DampingSpread"/>
        public float DampingSpread
        {
            readonly get => _dampingSpread ?? DspResonatorBank.DefaultDampingSpread;
            set => _dampingSpread = value;
        }

        /// <inheritdoc cref="DspResonatorBank.Excitation"/>
        public DspResonatorExcitation Excitation
        {
            readonly get => _excitation ?? DspResonatorExcitation.NoiseBurst;
            set => _excitation = value;
        }

        /// <inheritdoc cref="DspResonatorBank.ExcitationDurationSeconds"/>
        public float ExcitationDurationSeconds
        {
            readonly get => _excitationDurationSeconds ?? DspResonatorBank.DefaultExcitationSeconds;
            set => _excitationDurationSeconds = value;
        }

        /// <inheritdoc cref="DspResonatorBank.Velocity"/>
        public float Velocity
        {
            readonly get => _velocity ?? DspResonatorBank.DefaultVelocity;
            set => _velocity = value;
        }

        /// <inheritdoc cref="DspResonatorBank.BowPressure"/>
        public float BowPressure
        {
            readonly get => _bowPressure ?? DspResonatorBank.DefaultBowPressure;
            set => _bowPressure = value;
        }

        /// <inheritdoc cref="DspResonatorBank.BowVelocity"/>
        public float BowVelocity
        {
            readonly get => _bowVelocity ?? DspResonatorBank.DefaultBowVelocity;
            set => _bowVelocity = value;
        }

        private int? _modeCount;
        private float? _baseFrequencyHz;
        private DspResonatorRatioSet? _ratioSet;
        private float? _decaySeconds;
        private float? _dampingSpread;
        private DspResonatorExcitation? _excitation;
        private float? _excitationDurationSeconds;
        private float? _velocity;
        private float? _bowPressure;
        private float? _bowVelocity;

        public readonly DspResonatorBankOptions WithModeCount(int modeCount)
        {
            DspResonatorBankOptions copy = this;
            copy.ModeCount = modeCount;
            return copy;
        }

        public readonly DspResonatorBankOptions WithBaseFrequencyHz(float baseFrequencyHz)
        {
            DspResonatorBankOptions copy = this;
            copy.BaseFrequencyHz = baseFrequencyHz;
            return copy;
        }

        public readonly DspResonatorBankOptions WithRatioSet(DspResonatorRatioSet ratioSet)
        {
            DspResonatorBankOptions copy = this;
            copy.RatioSet = ratioSet;
            return copy;
        }

        public readonly DspResonatorBankOptions WithCustomRatios(params float[] customRatios)
        {
            DspResonatorBankOptions copy = this;
            copy.CustomRatios = customRatios;
            return copy;
        }

        public readonly DspResonatorBankOptions WithDecaySeconds(float decaySeconds)
        {
            DspResonatorBankOptions copy = this;
            copy.DecaySeconds = decaySeconds;
            return copy;
        }

        public readonly DspResonatorBankOptions WithBrightnessTilt(float brightnessTilt)
        {
            DspResonatorBankOptions copy = this;
            copy.BrightnessTilt = brightnessTilt;
            return copy;
        }

        public readonly DspResonatorBankOptions WithDampingSpread(float dampingSpread)
        {
            DspResonatorBankOptions copy = this;
            copy.DampingSpread = dampingSpread;
            return copy;
        }

        public readonly DspResonatorBankOptions WithExcitation(DspResonatorExcitation excitation)
        {
            DspResonatorBankOptions copy = this;
            copy.Excitation = excitation;
            return copy;
        }

        public readonly DspResonatorBankOptions WithExcitationDurationSeconds(float excitationDurationSeconds)
        {
            DspResonatorBankOptions copy = this;
            copy.ExcitationDurationSeconds = excitationDurationSeconds;
            return copy;
        }

        public readonly DspResonatorBankOptions WithVelocity(float velocity)
        {
            DspResonatorBankOptions copy = this;
            copy.Velocity = velocity;
            return copy;
        }

        public readonly DspResonatorBankOptions WithBowPressure(float bowPressure)
        {
            DspResonatorBankOptions copy = this;
            copy.BowPressure = bowPressure;
            return copy;
        }

        public readonly DspResonatorBankOptions WithBowVelocity(float bowVelocity)
        {
            DspResonatorBankOptions copy = this;
            copy.BowVelocity = bowVelocity;
            return copy;
        }

        public readonly bool Equals(DspResonatorBankOptions other)
        {
            return ModeCount == other.ModeCount
                && BaseFrequencyHz.Equals(other.BaseFrequencyHz)
                && RatioSet == other.RatioSet
                && ReferenceEquals(CustomRatios, other.CustomRatios)
                && DecaySeconds.Equals(other.DecaySeconds)
                && BrightnessTilt.Equals(other.BrightnessTilt)
                && DampingSpread.Equals(other.DampingSpread)
                && Excitation == other.Excitation
                && ExcitationDurationSeconds.Equals(other.ExcitationDurationSeconds)
                && Velocity.Equals(other.Velocity)
                && BowPressure.Equals(other.BowPressure)
                && BowVelocity.Equals(other.BowVelocity);
        }

        public override readonly bool Equals(object obj)
        {
            return obj is DspResonatorBankOptions other && Equals(other);
        }

        public override readonly int GetHashCode()
        {
            DxAudioHashCode hash = new();
            hash.Add(ModeCount);
            hash.Add(BaseFrequencyHz);
            hash.Add((int)RatioSet);
            hash.AddReference(CustomRatios);
            hash.Add(DecaySeconds);
            hash.Add(BrightnessTilt);
            hash.Add(DampingSpread);
            hash.Add((int)Excitation);
            hash.Add(ExcitationDurationSeconds);
            hash.Add(Velocity);
            hash.Add(BowPressure);
            hash.Add(BowVelocity);
            return hash.ToHashCode();
        }
    }
}
