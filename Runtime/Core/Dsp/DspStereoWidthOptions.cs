namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>What <c>DspStereoWidthAsset.Create</c> builds an asset from.</summary>
    /// <remarks>
    /// <see cref="Default"/> and <c>new DspStereoWidthOptions()</c> are the same value, with the defaults of <see cref="DspStereoWidth"/>.
    /// Set any property, or chain <c>With*</c> methods, which each return a changed copy. A zero that you set replaces the default.
    /// </remarks>
    public struct DspStereoWidthOptions : IEquatable<DspStereoWidthOptions>
    {
        /// <summary>Options with every default, the same as <c>new DspStereoWidthOptions()</c>.</summary>
        public static DspStereoWidthOptions Default => new();

        /// <inheritdoc cref="DspStereoWidth.Width" path="/summary"/>
        public float Width
        {
            readonly get => _width ?? DspStereoWidth.DefaultWidth;
            set => _width = value;
        }

        private float? _width;

        public readonly DspStereoWidthOptions WithWidth(float width)
        {
            DspStereoWidthOptions copy = this;
            copy.Width = width;
            return copy;
        }

        public readonly bool Equals(DspStereoWidthOptions other)
        {
            return Width.Equals(other.Width);
        }

        public override readonly bool Equals(object obj)
        {
            return obj is DspStereoWidthOptions other && Equals(other);
        }

        public override readonly int GetHashCode()
        {
            DxAudioHashCode hash = new();
            hash.Add(Width);
            return hash.ToHashCode();
        }
    }
}
