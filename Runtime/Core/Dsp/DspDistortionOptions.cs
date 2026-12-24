namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>What <c>DspDistortionAsset.Create</c> builds an asset from.</summary>
    /// <remarks>
    /// <see cref="Default"/> and <c>new DspDistortionOptions()</c> are the same value, with the defaults of <see cref="DspDistortion"/>.
    /// Set any property, or chain <c>With*</c> methods, which each return a changed copy. A zero that you set replaces the default.
    /// </remarks>
    public struct DspDistortionOptions : IEquatable<DspDistortionOptions>
    {
        /// <summary>Options with every default, the same as <c>new DspDistortionOptions()</c>.</summary>
        public static DspDistortionOptions Default => new();

        /// <inheritdoc cref="DspDistortion.Drive" path="/summary"/>
        public float Drive
        {
            readonly get => _drive ?? DspDistortion.DefaultDrive;
            set => _drive = value;
        }

        /// <inheritdoc cref="DspDistortion.ToneHz" path="/summary"/>
        public float ToneHz
        {
            readonly get => _toneHz ?? DspDistortion.OpenToneHz;
            set => _toneHz = value;
        }

        private float? _drive;
        private float? _toneHz;

        public readonly DspDistortionOptions WithDrive(float drive)
        {
            DspDistortionOptions copy = this;
            copy.Drive = drive;
            return copy;
        }

        public readonly DspDistortionOptions WithToneHz(float toneHz)
        {
            DspDistortionOptions copy = this;
            copy.ToneHz = toneHz;
            return copy;
        }

        public readonly bool Equals(DspDistortionOptions other)
        {
            return Drive.Equals(other.Drive) && ToneHz.Equals(other.ToneHz);
        }

        public override readonly bool Equals(object obj)
        {
            return obj is DspDistortionOptions other && Equals(other);
        }

        public override readonly int GetHashCode()
        {
            DxAudioHashCode hash = new();
            hash.Add(Drive);
            hash.Add(ToneHz);
            return hash.ToHashCode();
        }
    }
}
