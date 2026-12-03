namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>PCM sample bit depth written by <see cref="DspWavWriter"/>.</summary>
    public enum DspWavBitDepth
    {
        [Obsolete("Unset bit depth. Pick Pcm16 or Pcm24 explicitly.", error: true)]
        Unknown = 0,

        /// <summary>Signed 16-bit little-endian linear PCM.</summary>
        Pcm16 = 16,

        /// <summary>Signed 24-bit little-endian linear PCM.</summary>
        Pcm24 = 24,
    }
}
