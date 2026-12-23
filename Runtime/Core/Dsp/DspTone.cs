namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>One sine tone of a <see cref="DspToneBank"/>.</summary>
    [Serializable]
    public struct DspTone : IEquatable<DspTone>
    {
        /// <summary>Whether the bank can use this tone: a finite <see cref="Ratio"/> above 0 and a finite <see cref="Amplitude"/> of at least 0.</summary>
        public readonly bool IsValid => AudioMath.IsFinite(Ratio) && 0f < Ratio && AudioMath.IsFinite(Amplitude) && 0f <= Amplitude;

        /// <summary>
        /// Frequency as a multiple of the bank's base frequency. 1.5 is a fifth above it. A tone below 1 Hz, or at 0.45
        /// of the sample rate or above, is silent.
        /// </summary>
        public float Ratio;

        /// <summary>Level relative to the other tones. The bank divides each level by their sum.</summary>
        public float Amplitude;

        public DspTone(float ratio, float amplitude)
        {
            Ratio = ratio;
            Amplitude = amplitude;
        }

        public bool Equals(DspTone other)
        {
            return Ratio.Equals(other.Ratio) && Amplitude.Equals(other.Amplitude);
        }

        public override bool Equals(object obj)
        {
            return obj is DspTone other && Equals(other);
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
