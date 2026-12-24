namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>What <c>DspDustAsset.Create</c> builds an asset from.</summary>
    /// <remarks>
    /// <see cref="Default"/> and <c>new DspDustOptions()</c> are the same value, with the defaults of <see cref="DspDust"/>.
    /// Set any property, or chain <c>With*</c> methods, which each return a changed copy. A zero or <c>false</c> that you set replaces the default.
    /// </remarks>
    public struct DspDustOptions : IEquatable<DspDustOptions>
    {
        /// <summary>Options with every default, the same as <c>new DspDustOptions()</c>.</summary>
        public static DspDustOptions Default => new();

        /// <inheritdoc cref="DspDust.DensityHz"/>
        public float DensityHz
        {
            readonly get => _densityHz ?? DspDust.DefaultDensityHz;
            set => _densityHz = value;
        }

        /// <inheritdoc cref="DspDust.Gain"/>
        public float Gain
        {
            readonly get => _gain ?? DspDust.DefaultGain;
            set => _gain = value;
        }

        /// <inheritdoc cref="DspDust.Bipolar"/>
        public bool Bipolar
        {
            readonly get => _bipolar ?? DspDust.DefaultBipolar;
            set => _bipolar = value;
        }

        private float? _densityHz;
        private float? _gain;
        private bool? _bipolar;

        public readonly DspDustOptions WithDensityHz(float densityHz)
        {
            DspDustOptions copy = this;
            copy.DensityHz = densityHz;
            return copy;
        }

        public readonly DspDustOptions WithGain(float gain)
        {
            DspDustOptions copy = this;
            copy.Gain = gain;
            return copy;
        }

        public readonly DspDustOptions WithBipolar(bool bipolar = true)
        {
            DspDustOptions copy = this;
            copy.Bipolar = bipolar;
            return copy;
        }

        public readonly bool Equals(DspDustOptions other)
        {
            return DensityHz.Equals(other.DensityHz) && Gain.Equals(other.Gain) && Bipolar == other.Bipolar;
        }

        public override readonly bool Equals(object obj)
        {
            return obj is DspDustOptions other && Equals(other);
        }

        public override readonly int GetHashCode()
        {
            DxAudioHashCode hash = new();
            hash.Add(DensityHz);
            hash.Add(Gain);
            hash.Add(Bipolar);
            return hash.ToHashCode();
        }
    }
}
