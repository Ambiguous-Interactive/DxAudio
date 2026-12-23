namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>What <c>DspPartialBankAsset.Create</c> builds an asset from.</summary>
    /// <remarks>
    /// <see cref="Default"/> and <c>new DspPartialBankOptions()</c> are the same value, with the defaults of
    /// <see cref="DspPartialBank"/>. Assign any property or chain a fluent <c>With*</c> method, including zero, to
    /// change it. Every <c>With*</c> method returns a modified copy without mutating the source value.
    /// </remarks>
    public struct DspPartialBankOptions : IEquatable<DspPartialBankOptions>
    {
        /// <summary>Options with every default, the same as <c>new DspPartialBankOptions()</c>.</summary>
        public static DspPartialBankOptions Default => new();

        /// <summary>The partials to play, which the asset copies. Null plays the default tonic, fifth and ninth. Options compare this array by reference.</summary>
        public DspPartial[] Partials
        {
            readonly get => _partials;
            set => _partials = value;
        }

        /// <inheritdoc cref="DspPartialBank.BaseFrequencyHz"/>
        public float BaseFrequencyHz
        {
            readonly get => _hasBaseFrequencyHz ? _baseFrequencyHz : DspPartialBank.DefaultBaseFrequencyHz;
            set
            {
                _baseFrequencyHz = value;
                _hasBaseFrequencyHz = true;
            }
        }

        /// <inheritdoc cref="DspPartialBank.Gain"/>
        public float Gain
        {
            readonly get => _hasGain ? _gain : DspPartialBank.DefaultGain;
            set
            {
                _gain = value;
                _hasGain = true;
            }
        }

        /// <inheritdoc cref="DspPartialBank.DetuneCents"/>
        public float DetuneCents
        {
            readonly get => _detuneCents;
            set => _detuneCents = value;
        }

        /// <inheritdoc cref="DspPartialBank.DriftDepth"/>
        public float DriftDepth
        {
            readonly get => _driftDepth;
            set => _driftDepth = value;
        }

        /// <inheritdoc cref="DspPartialBank.DriftSeconds"/>
        public float DriftSeconds
        {
            readonly get => _hasDriftSeconds ? _driftSeconds : DspPartialBank.DefaultDriftSeconds;
            set
            {
                _driftSeconds = value;
                _hasDriftSeconds = true;
            }
        }

        private DspPartial[] _partials;
        private float _baseFrequencyHz;
        private float _gain;
        private float _detuneCents;
        private float _driftDepth;
        private float _driftSeconds;
        private bool _hasBaseFrequencyHz;
        private bool _hasGain;
        private bool _hasDriftSeconds;

        /// <summary>Creates options with <paramref name="partials"/> and default settings.</summary>
        public DspPartialBankOptions(DspPartial[] partials)
        {
            this = new();
            _partials = partials;
        }

        public readonly DspPartialBankOptions WithPartials(params DspPartial[] partials)
        {
            DspPartialBankOptions copy = this;
            copy.Partials = partials;
            return copy;
        }

        public readonly DspPartialBankOptions WithBaseFrequencyHz(float baseFrequencyHz)
        {
            DspPartialBankOptions copy = this;
            copy.BaseFrequencyHz = baseFrequencyHz;
            return copy;
        }

        public readonly DspPartialBankOptions WithGain(float gain)
        {
            DspPartialBankOptions copy = this;
            copy.Gain = gain;
            return copy;
        }

        public readonly DspPartialBankOptions WithDetuneCents(float detuneCents)
        {
            DspPartialBankOptions copy = this;
            copy.DetuneCents = detuneCents;
            return copy;
        }

        public readonly DspPartialBankOptions WithDriftDepth(float driftDepth)
        {
            DspPartialBankOptions copy = this;
            copy.DriftDepth = driftDepth;
            return copy;
        }

        public readonly DspPartialBankOptions WithDriftSeconds(float driftSeconds)
        {
            DspPartialBankOptions copy = this;
            copy.DriftSeconds = driftSeconds;
            return copy;
        }

        public readonly bool Equals(DspPartialBankOptions other)
        {
            return ReferenceEquals(Partials, other.Partials)
                && BaseFrequencyHz.Equals(other.BaseFrequencyHz)
                && Gain.Equals(other.Gain)
                && DetuneCents.Equals(other.DetuneCents)
                && DriftDepth.Equals(other.DriftDepth)
                && DriftSeconds.Equals(other.DriftSeconds);
        }

        public override readonly bool Equals(object obj)
        {
            return obj is DspPartialBankOptions other && Equals(other);
        }

        public override readonly int GetHashCode()
        {
            DxAudioHashCode hash = new();
            hash.AddReference(Partials);
            hash.Add(BaseFrequencyHz);
            hash.Add(Gain);
            hash.Add(DetuneCents);
            hash.Add(DriftDepth);
            hash.Add(DriftSeconds);
            return hash.ToHashCode();
        }
    }
}
