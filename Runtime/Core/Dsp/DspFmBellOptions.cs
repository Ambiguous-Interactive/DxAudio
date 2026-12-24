namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>What <c>DspFmBellAsset.Create</c> builds an asset from.</summary>
    /// <remarks>
    /// <see cref="Default"/> and <c>new DspFmBellOptions()</c> are the same value, with the defaults of <see cref="DspFmBell"/>.
    /// Set any property, or chain <c>With*</c> methods, which each return a changed copy. A zero that you set replaces the default.
    /// </remarks>
    public struct DspFmBellOptions : IEquatable<DspFmBellOptions>
    {
        /// <summary>Options with every default, the same as <c>new DspFmBellOptions()</c>.</summary>
        public static DspFmBellOptions Default => new();

        /// <inheritdoc cref="DspFmBell.BaseFrequencyHz"/>
        public float BaseFrequencyHz
        {
            readonly get => _baseFrequencyHz ?? DspFmBell.DefaultBaseFrequencyHz;
            set => _baseFrequencyHz = value;
        }

        /// <inheritdoc cref="DspFmBell.ModulatorRatio"/>
        public float ModulatorRatio
        {
            readonly get => _modulatorRatio ?? DspFmBell.DefaultModulatorRatio;
            set => _modulatorRatio = value;
        }

        /// <inheritdoc cref="DspFmBell.ModulationIndex"/>
        public float ModulationIndex
        {
            readonly get => _modulationIndex ?? DspFmBell.DefaultModulationIndex;
            set => _modulationIndex = value;
        }

        /// <inheritdoc cref="DspFmBell.DecaySeconds"/>
        public float DecaySeconds
        {
            readonly get => _decaySeconds ?? DspFmBell.DefaultDecaySeconds;
            set => _decaySeconds = value;
        }

        /// <inheritdoc cref="DspFmBell.IndexDecaySeconds"/>
        public float IndexDecaySeconds
        {
            readonly get => _indexDecaySeconds ?? DspFmBell.DefaultIndexDecaySeconds;
            set => _indexDecaySeconds = value;
        }

        /// <inheritdoc cref="DspFmBell.Velocity"/>
        public float Velocity
        {
            readonly get => _velocity ?? DspFmBell.DefaultVelocity;
            set => _velocity = value;
        }

        private float? _baseFrequencyHz;
        private float? _modulatorRatio;
        private float? _modulationIndex;
        private float? _decaySeconds;
        private float? _indexDecaySeconds;
        private float? _velocity;

        public readonly DspFmBellOptions WithBaseFrequencyHz(float baseFrequencyHz)
        {
            DspFmBellOptions copy = this;
            copy.BaseFrequencyHz = baseFrequencyHz;
            return copy;
        }

        public readonly DspFmBellOptions WithModulatorRatio(float modulatorRatio)
        {
            DspFmBellOptions copy = this;
            copy.ModulatorRatio = modulatorRatio;
            return copy;
        }

        public readonly DspFmBellOptions WithModulationIndex(float modulationIndex)
        {
            DspFmBellOptions copy = this;
            copy.ModulationIndex = modulationIndex;
            return copy;
        }

        public readonly DspFmBellOptions WithDecaySeconds(float decaySeconds)
        {
            DspFmBellOptions copy = this;
            copy.DecaySeconds = decaySeconds;
            return copy;
        }

        public readonly DspFmBellOptions WithIndexDecaySeconds(float indexDecaySeconds)
        {
            DspFmBellOptions copy = this;
            copy.IndexDecaySeconds = indexDecaySeconds;
            return copy;
        }

        public readonly DspFmBellOptions WithVelocity(float velocity)
        {
            DspFmBellOptions copy = this;
            copy.Velocity = velocity;
            return copy;
        }

        public readonly bool Equals(DspFmBellOptions other)
        {
            return BaseFrequencyHz.Equals(other.BaseFrequencyHz)
                && ModulatorRatio.Equals(other.ModulatorRatio)
                && ModulationIndex.Equals(other.ModulationIndex)
                && DecaySeconds.Equals(other.DecaySeconds)
                && IndexDecaySeconds.Equals(other.IndexDecaySeconds)
                && Velocity.Equals(other.Velocity);
        }

        public override readonly bool Equals(object obj)
        {
            return obj is DspFmBellOptions other && Equals(other);
        }

        public override readonly int GetHashCode()
        {
            DxAudioHashCode hash = new();
            hash.Add(BaseFrequencyHz);
            hash.Add(ModulatorRatio);
            hash.Add(ModulationIndex);
            hash.Add(DecaySeconds);
            hash.Add(IndexDecaySeconds);
            hash.Add(Velocity);
            return hash.ToHashCode();
        }
    }
}
