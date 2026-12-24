namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>What <c>DspNoiseAsset.Create</c> builds an asset from.</summary>
    /// <remarks>
    /// <see cref="Default"/> and <c>new DspNoiseOptions()</c> are the same value, with the defaults of <see cref="DspNoise"/>.
    /// Set any property, or chain <c>With*</c> methods, which each return a changed copy. A zero that you set replaces the default.
    /// </remarks>
    public struct DspNoiseOptions : IEquatable<DspNoiseOptions>
    {
        /// <summary>Options with every default, the same as <c>new DspNoiseOptions()</c>.</summary>
        public static DspNoiseOptions Default => new();

        /// <inheritdoc cref="DspNoise.Color"/>
        public DspNoiseColor Color
        {
            readonly get => _color ?? DspNoise.DefaultColor;
            set => _color = value;
        }

        /// <inheritdoc cref="DspNoise.Gain"/>
        public float Gain
        {
            readonly get => _gain ?? DspNoise.DefaultGain;
            set => _gain = value;
        }

        private DspNoiseColor? _color;
        private float? _gain;

        public readonly DspNoiseOptions WithColor(DspNoiseColor color)
        {
            DspNoiseOptions copy = this;
            copy.Color = color;
            return copy;
        }

        public readonly DspNoiseOptions WithGain(float gain)
        {
            DspNoiseOptions copy = this;
            copy.Gain = gain;
            return copy;
        }

        public readonly bool Equals(DspNoiseOptions other)
        {
            return Color == other.Color && Gain.Equals(other.Gain);
        }

        public override readonly bool Equals(object obj)
        {
            return obj is DspNoiseOptions other && Equals(other);
        }

        public override readonly int GetHashCode()
        {
            DxAudioHashCode hash = new();
            hash.Add((int)Color);
            hash.Add(Gain);
            return hash.ToHashCode();
        }
    }
}
