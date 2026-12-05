namespace WallstopStudios.DxAudio
{
    /// <summary>Takes the frames that <see cref="DspRenderStream"/> renders, one full chunk at a time.</summary>
    internal interface IDspFrameSink
    {
        /// <summary>Takes every sample in <paramref name="samples"/>: interleaved frames that start at output frame <paramref name="startFrame"/>.</summary>
        /// <returns><see langword="true"/> when it kept them all; otherwise <paramref name="error"/> says why it did not.</returns>
        bool TryWrite(float[] samples, int startFrame, out string error);
    }
}
