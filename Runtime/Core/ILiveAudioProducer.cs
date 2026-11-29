namespace WallstopStudios.DxAudio
{
    /// <summary>Renders one interleaved PCM block for a live audio stream at a given sample cursor.</summary>
    public interface ILiveAudioProducer
    {
        /// <summary>
        /// Fills <paramref name="frameCount"/> frames across <paramref name="channels"/> starting at
        /// <paramref name="startFrame"/> into <paramref name="interleavedBuffer"/> without allocating.
        /// </summary>
        void Render(float[] interleavedBuffer, int frameCount, int channels, long startFrame);
    }
}
