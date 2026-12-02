namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>Acoustic feature axis used to partition accepted vibe candidates into a quality-diversity grid.</summary>
    public enum DspVibeFeatureAxis
    {
        [Obsolete("A vibe feature axis must be chosen explicitly; Unknown is the value an unset field holds.", true)]
        Unknown = 0,

        /// <summary>Spectral centroid in hertz.</summary>
        CentroidHz = 1,

        /// <summary>Reverberation / decay time T60 in seconds.</summary>
        T60Seconds = 2,

        /// <summary>Spectral flatness (0 tonal to 1 noise-like).</summary>
        SpectralFlatness = 3,

        /// <summary>Crest factor in decibels.</summary>
        CrestDecibels = 4,

        /// <summary>Attack time in seconds.</summary>
        AttackSeconds = 5,

        /// <summary>Root-mean-square level in decibels full scale.</summary>
        RmsDecibels = 6,
    }
}
