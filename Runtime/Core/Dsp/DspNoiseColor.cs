namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>The spectral color a <see cref="DspNoise"/> generator produces.</summary>
    public enum DspNoiseColor
    {
        [Obsolete("A noise generator must declare its color; Unknown is the value an unset field holds.", true)]
        Unknown = 0,

        /// <summary>Flat spectrum across all frequencies.</summary>
        White = 1,

        /// <summary>Equal energy per octave (-3 dB per octave slope).</summary>
        Pink = 2,
    }
}
