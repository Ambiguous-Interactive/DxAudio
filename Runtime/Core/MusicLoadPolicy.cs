namespace WallstopStudios.DxAudio
{
    /// <summary>Chooses how a music clip is held, from the track's preference and the clip's length.</summary>
    /// <remarks>
    /// At 30 seconds, a 44.1 kHz stereo track held about 5 MiB decoded and 199 KiB streaming. On the Windows
    /// player the first block with music arrived in 52 ms decoded and 17 ms streaming. See the clip load
    /// measurements in the audio design reference.
    /// </remarks>
    internal static class MusicLoadPolicy
    {
        /// <summary>The shortest clip that Auto streams, in seconds.</summary>
        public const float StreamingThresholdSeconds = 30f;

        /// <summary>The load type for a clip of <paramref name="lengthSeconds" />, keeping an explicit choice.</summary>
        /// <remarks>An unset value follows the length rule, so a track serialized before it carried a type still plays.</remarks>
        public static MusicClipLoadType Resolve(float lengthSeconds, MusicClipLoadType requested)
        {
            return requested switch
            {
                MusicClipLoadType.DecompressOnLoad => MusicClipLoadType.DecompressOnLoad,
                MusicClipLoadType.CompressedInMemory => MusicClipLoadType.CompressedInMemory,
                MusicClipLoadType.Streaming => MusicClipLoadType.Streaming,
                _ => StreamingThresholdSeconds <= lengthSeconds ? MusicClipLoadType.Streaming : MusicClipLoadType.DecompressOnLoad,
            };
        }
    }
}
