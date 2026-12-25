namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>What <c>DspParticleAsset.Create</c> builds an asset from.</summary>
    /// <remarks>
    /// <see cref="Default"/> and <c>new DspParticleOptions()</c> are the same value, with the defaults of <see cref="DspParticle"/>.
    /// Set any property, or chain <c>With*</c> methods, which each return a changed copy. A zero that you set replaces the default.
    /// </remarks>
    public struct DspParticleOptions : IEquatable<DspParticleOptions>
    {
        /// <summary>Options with every default, the same as <c>new DspParticleOptions()</c>.</summary>
        public static DspParticleOptions Default => new();

        /// <inheritdoc cref="DspParticle.DensityHz"/>
        public float DensityHz
        {
            readonly get => _densityHz ?? DspParticle.DefaultDensityHz;
            set => _densityHz = value;
        }

        /// <inheritdoc cref="DspParticle.BaseFrequencyHz"/>
        public float BaseFrequencyHz
        {
            readonly get => _baseFrequencyHz ?? DspParticle.DefaultBaseFrequencyHz;
            set => _baseFrequencyHz = value;
        }

        /// <inheritdoc cref="DspParticle.SpreadSemitones"/>
        public float SpreadSemitones
        {
            readonly get => _spreadSemitones ?? DspParticle.DefaultSpreadSemitones;
            set => _spreadSemitones = value;
        }

        /// <inheritdoc cref="DspParticle.Scale"/>
        public DspScale Scale { readonly get; set; }

        /// <inheritdoc cref="DspParticle.RandomRateHz"/>
        public float RandomRateHz
        {
            readonly get => _randomRateHz ?? DspParticle.DefaultRandomRateHz;
            set => _randomRateHz = value;
        }

        /// <inheritdoc cref="DspParticle.Resonance"/>
        public float Resonance
        {
            readonly get => _resonance ?? DspParticle.DefaultResonance;
            set => _resonance = value;
        }

        /// <inheritdoc cref="DspParticle.Gain"/>
        public float Gain
        {
            readonly get => _gain ?? DspParticle.DefaultGain;
            set => _gain = value;
        }

        private float? _densityHz;
        private float? _baseFrequencyHz;
        private float? _spreadSemitones;
        private float? _randomRateHz;
        private float? _resonance;
        private float? _gain;

        public readonly DspParticleOptions WithDensityHz(float densityHz)
        {
            DspParticleOptions copy = this;
            copy.DensityHz = densityHz;
            return copy;
        }

        public readonly DspParticleOptions WithBaseFrequencyHz(float baseFrequencyHz)
        {
            DspParticleOptions copy = this;
            copy.BaseFrequencyHz = baseFrequencyHz;
            return copy;
        }

        public readonly DspParticleOptions WithSpreadSemitones(float spreadSemitones)
        {
            DspParticleOptions copy = this;
            copy.SpreadSemitones = spreadSemitones;
            return copy;
        }

        public readonly DspParticleOptions WithScale(DspScale scale)
        {
            DspParticleOptions copy = this;
            copy.Scale = scale;
            return copy;
        }

        public readonly DspParticleOptions WithRandomRateHz(float randomRateHz)
        {
            DspParticleOptions copy = this;
            copy.RandomRateHz = randomRateHz;
            return copy;
        }

        public readonly DspParticleOptions WithResonance(float resonance)
        {
            DspParticleOptions copy = this;
            copy.Resonance = resonance;
            return copy;
        }

        public readonly DspParticleOptions WithGain(float gain)
        {
            DspParticleOptions copy = this;
            copy.Gain = gain;
            return copy;
        }

        public readonly bool Equals(DspParticleOptions other)
        {
            return DensityHz.Equals(other.DensityHz)
                && BaseFrequencyHz.Equals(other.BaseFrequencyHz)
                && SpreadSemitones.Equals(other.SpreadSemitones)
                && Scale.Equals(other.Scale)
                && RandomRateHz.Equals(other.RandomRateHz)
                && Resonance.Equals(other.Resonance)
                && Gain.Equals(other.Gain);
        }

        public override readonly bool Equals(object obj)
        {
            return obj is DspParticleOptions other && Equals(other);
        }

        public override readonly int GetHashCode()
        {
            DxAudioHashCode hash = new();
            hash.Add(DensityHz);
            hash.Add(BaseFrequencyHz);
            hash.Add(SpreadSemitones);
            hash.Add(Scale.GetHashCode());
            hash.Add(RandomRateHz);
            hash.Add(Resonance);
            hash.Add(Gain);
            return hash.ToHashCode();
        }
    }
}
