namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>One sine partial of a <see cref="DspPartialBank"/>.</summary>
    [Serializable]
    public struct DspPartial : IEquatable<DspPartial>
    {
        /// <summary>Whether the bank can use this partial: a finite <see cref="Ratio"/> above 0 and a finite <see cref="Amplitude"/> of at least 0.</summary>
        public readonly bool IsValid => AudioMath.IsFinite(Ratio) && 0f < Ratio && AudioMath.IsFinite(Amplitude) && 0f <= Amplitude;

        /// <summary>
        /// Frequency as a multiple of the bank's base frequency. 1.5 is a fifth above it. A partial below 1 Hz, or at 0.45
        /// of the sample rate or above, is silent.
        /// </summary>
        public float Ratio;

        /// <summary>Level relative to the other partials. The bank divides each level by their sum.</summary>
        public float Amplitude;

        public DspPartial(float ratio, float amplitude)
        {
            Ratio = ratio;
            Amplitude = amplitude;
        }

        public bool Equals(DspPartial other)
        {
            return Ratio.Equals(other.Ratio) && Amplitude.Equals(other.Amplitude);
        }

        public override bool Equals(object obj)
        {
            return obj is DspPartial other && Equals(other);
        }

        public override int GetHashCode()
        {
            DxAudioHashCode hash = new();
            hash.Add(Ratio);
            hash.Add(Amplitude);
            return hash.ToHashCode();
        }
    }
}
