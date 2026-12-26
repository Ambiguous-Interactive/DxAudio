namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>What <c>DspReverbAsset.Create</c> builds an asset from.</summary>
    /// <remarks>
    /// <see cref="Default"/> and <c>new DspReverbOptions()</c> are the same value, with the defaults of <see cref="DspReverb"/>.
    /// Set any property, or chain <c>With*</c> methods, which each return a changed copy. A zero that you set replaces the default.
    /// </remarks>
    public struct DspReverbOptions : IEquatable<DspReverbOptions>
    {
        /// <summary>Options with every default, the same as <c>new DspReverbOptions()</c>.</summary>
        public static DspReverbOptions Default => new();

        /// <inheritdoc cref="DspReverb.DecaySeconds" path="/summary"/>
        public float DecaySeconds
        {
            readonly get => _decaySeconds ?? DspReverb.DefaultDecaySeconds;
            set => _decaySeconds = value;
        }

        /// <inheritdoc cref="DspReverb.HighDecayRatio" path="/summary"/>
        public float HighDecayRatio
        {
            readonly get => _highDecayRatio ?? DspReverb.DefaultHighDecayRatio;
            set => _highDecayRatio = value;
        }

        /// <inheritdoc cref="DspReverb.CrossoverHz" path="/summary"/>
        public float CrossoverHz
        {
            readonly get => _crossoverHz ?? DspReverb.DefaultCrossoverHz;
            set => _crossoverHz = value;
        }

        /// <inheritdoc cref="DspReverb.WetLevel" path="/summary"/>
        public float WetLevel
        {
            readonly get => _wetLevel ?? DspReverb.DefaultWetLevel;
            set => _wetLevel = value;
        }

        private float? _decaySeconds;
        private float? _highDecayRatio;
        private float? _crossoverHz;
        private float? _wetLevel;

        public readonly DspReverbOptions WithDecaySeconds(float decaySeconds)
        {
            DspReverbOptions copy = this;
            copy.DecaySeconds = decaySeconds;
            return copy;
        }

        public readonly DspReverbOptions WithHighDecayRatio(float highDecayRatio)
        {
            DspReverbOptions copy = this;
            copy.HighDecayRatio = highDecayRatio;
            return copy;
        }

        public readonly DspReverbOptions WithCrossoverHz(float crossoverHz)
        {
            DspReverbOptions copy = this;
            copy.CrossoverHz = crossoverHz;
            return copy;
        }

        public readonly DspReverbOptions WithWetLevel(float wetLevel)
        {
            DspReverbOptions copy = this;
            copy.WetLevel = wetLevel;
            return copy;
        }

        public readonly bool Equals(DspReverbOptions other)
        {
            return DecaySeconds.Equals(other.DecaySeconds)
                && HighDecayRatio.Equals(other.HighDecayRatio)
                && CrossoverHz.Equals(other.CrossoverHz)
                && WetLevel.Equals(other.WetLevel);
        }

        public override readonly bool Equals(object obj)
        {
            return obj is DspReverbOptions other && Equals(other);
        }

        public override readonly int GetHashCode()
        {
            DxAudioHashCode hash = new();
            hash.Add(DecaySeconds);
            hash.Add(HighDecayRatio);
            hash.Add(CrossoverHz);
            hash.Add(WetLevel);
            return hash.ToHashCode();
        }
    }
}
