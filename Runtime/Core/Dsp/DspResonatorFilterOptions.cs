namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>What <c>DspResonatorFilterAsset.Create</c> builds an asset from.</summary>
    /// <remarks>
    /// <see cref="Default"/> and <c>new DspResonatorFilterOptions()</c> are the same value, with the defaults of <see cref="DspResonatorFilter"/>.
    /// Set any property, or chain <c>With*</c> methods, which each return a changed copy. A zero that you set replaces the default.
    /// </remarks>
    public struct DspResonatorFilterOptions : IEquatable<DspResonatorFilterOptions>
    {
        /// <summary>Options with every default, the same as <c>new DspResonatorFilterOptions()</c>.</summary>
        public static DspResonatorFilterOptions Default => new();

        /// <inheritdoc cref="DspResonatorFilter.ModeCount"/>
        public int ModeCount
        {
            readonly get => _modeCount ?? DspResonatorBank.DefaultModeCount;
            set => _modeCount = value;
        }

        /// <inheritdoc cref="DspResonatorFilter.BaseFrequencyHz"/>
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

        /// <inheritdoc cref="DspResonatorFilter.DecaySeconds"/>
        public float DecaySeconds
        {
            readonly get => _decaySeconds ?? DspResonatorBank.DefaultDecaySeconds;
            set => _decaySeconds = value;
        }

        /// <inheritdoc cref="DspResonatorFilter.BrightnessTilt"/>
        public float BrightnessTilt { readonly get; set; }

        /// <inheritdoc cref="DspResonatorFilter.DampingSpread"/>
        public float DampingSpread
        {
            readonly get => _dampingSpread ?? DspResonatorBank.DefaultDampingSpread;
            set => _dampingSpread = value;
        }

        /// <inheritdoc cref="DspResonatorFilter.Mix" path="/summary"/>
        public float Mix
        {
            readonly get => _mix ?? DspResonatorFilter.DefaultMix;
            set => _mix = value;
        }

        private int? _modeCount;
        private float? _baseFrequencyHz;
        private DspResonatorRatioSet? _ratioSet;
        private float? _decaySeconds;
        private float? _dampingSpread;
        private float? _mix;

        public readonly DspResonatorFilterOptions WithModeCount(int modeCount)
        {
            DspResonatorFilterOptions copy = this;
            copy.ModeCount = modeCount;
            return copy;
        }

        public readonly DspResonatorFilterOptions WithBaseFrequencyHz(float baseFrequencyHz)
        {
            DspResonatorFilterOptions copy = this;
            copy.BaseFrequencyHz = baseFrequencyHz;
            return copy;
        }

        public readonly DspResonatorFilterOptions WithRatioSet(DspResonatorRatioSet ratioSet)
        {
            DspResonatorFilterOptions copy = this;
            copy.RatioSet = ratioSet;
            return copy;
        }

        public readonly DspResonatorFilterOptions WithCustomRatios(params float[] customRatios)
        {
            DspResonatorFilterOptions copy = this;
            copy.CustomRatios = customRatios;
            return copy;
        }

        public readonly DspResonatorFilterOptions WithDecaySeconds(float decaySeconds)
        {
            DspResonatorFilterOptions copy = this;
            copy.DecaySeconds = decaySeconds;
            return copy;
        }

        public readonly DspResonatorFilterOptions WithBrightnessTilt(float brightnessTilt)
        {
            DspResonatorFilterOptions copy = this;
            copy.BrightnessTilt = brightnessTilt;
            return copy;
        }

        public readonly DspResonatorFilterOptions WithDampingSpread(float dampingSpread)
        {
            DspResonatorFilterOptions copy = this;
            copy.DampingSpread = dampingSpread;
            return copy;
        }

        public readonly DspResonatorFilterOptions WithMix(float mix)
        {
            DspResonatorFilterOptions copy = this;
            copy.Mix = mix;
            return copy;
        }

        public readonly bool Equals(DspResonatorFilterOptions other)
        {
            return ModeCount == other.ModeCount
                && BaseFrequencyHz.Equals(other.BaseFrequencyHz)
                && RatioSet == other.RatioSet
                && ReferenceEquals(CustomRatios, other.CustomRatios)
                && DecaySeconds.Equals(other.DecaySeconds)
                && BrightnessTilt.Equals(other.BrightnessTilt)
                && DampingSpread.Equals(other.DampingSpread)
                && Mix.Equals(other.Mix);
        }

        public override readonly bool Equals(object obj)
        {
            return obj is DspResonatorFilterOptions other && Equals(other);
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
            hash.Add(Mix);
            return hash.ToHashCode();
        }
    }
}
