namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>
    /// Skips the warm-up frames of a prepared <see cref="DspRenderer"/>, then renders its output scaled by a gain and
    /// hands it to a sink in full chunks. Allocates nothing.
    /// </summary>
    /// <remarks>
    /// Every chunk is full, and the last one ends on the last frame: it overlaps the chunk before it instead of running
    /// short. So a sink that writes a whole array at a frame offset, as Unity's <c>AudioClip.SetData</c> does, never
    /// writes past the end, where Unity would wrap the write to the start of the clip. The renderer buffers its own
    /// blocks, so the chunk size does not change a sample.
    /// </remarks>
    internal static class DspRenderStream
    {
        /// <summary>Skips <paramref name="skipFrames"/>, then fills all of <paramref name="destination"/> scaled by <paramref name="gain"/>.</summary>
        internal static bool TryFill(DspRenderer renderer, long skipFrames, float gain, float[] destination, out string error)
        {
            int channels = renderer == null ? 0 : renderer.Channels;
            int frames = destination == null || channels < 1 ? 0 : destination.Length / channels;
            KeepInPlace sink = default;
            return TryStream(renderer, skipFrames, frames, gain, destination, ref sink, out error);
        }

        /// <summary>
        /// Skips <paramref name="skipFrames"/>, then renders <paramref name="frameCount"/> frames scaled by
        /// <paramref name="gain"/> through <paramref name="chunk"/> into <paramref name="sink"/>.
        /// </summary>
        /// <param name="renderer">A prepared renderer with at least <paramref name="skipFrames"/> plus <paramref name="frameCount"/> frames left.</param>
        /// <param name="skipFrames">Frames to render and discard first, such as a loop's warm-up pass.</param>
        /// <param name="frameCount">Frames to deliver to <paramref name="sink"/>.</param>
        /// <param name="gain">Linear gain applied to every delivered sample; 1 leaves the samples untouched.</param>
        /// <param name="chunk">Interleaved scratch of whole frames, no longer than <paramref name="frameCount"/>. The sink gets all of it on each write.</param>
        /// <param name="sink">Receives each full chunk with its start frame.</param>
        /// <param name="error">Why the stream stopped, or empty on success.</param>
        internal static bool TryStream<TSink>(DspRenderer renderer, long skipFrames, int frameCount, float gain, float[] chunk, ref TSink sink, out string error)
            where TSink : struct, IDspFrameSink
        {
            int channels = renderer == null || !renderer.IsPrepared ? 0 : renderer.Channels;
            int chunkFrames = chunk == null || channels < 1 ? 0 : chunk.Length / channels;
            if (chunkFrames < 1 || frameCount < chunkFrames || chunk.Length != chunkFrames * channels || skipFrames < 0L)
            {
                error = "The render stream needs a prepared renderer, a chunk of whole frames no longer than the output, and a skip of zero or more frames.";
                return false;
            }

            long skipped = 0L;
            while (skipped < skipFrames)
            {
                long remainingSkip = skipFrames - skipped;
                int step = remainingSkip < chunkFrames ? (int)remainingSkip : chunkFrames;
                int wrote = renderer.Render(step, chunk, 0);
                if (wrote <= 0)
                {
                    error = "DSP renderer stalled during the warm-up pass.";
                    return false;
                }

                skipped += wrote;
            }

            int written = 0;
            while (written < frameCount)
            {
                int start = frameCount - written < chunkFrames ? frameCount - chunkFrames : written;
                int keptFrames = written - start;
                if (0 < keptFrames)
                {
                    Array.Copy(chunk, (chunkFrames - keptFrames) * channels, chunk, 0, keptFrames * channels);
                }

                int renderFrames = chunkFrames - keptFrames;
                if (renderer.Render(renderFrames, chunk, keptFrames * channels) != renderFrames)
                {
                    error = "DSP renderer stalled before finishing the output.";
                    return false;
                }

                if (gain != 1f)
                {
                    for (int index = keptFrames * channels, length = chunk.Length; index < length; ++index)
                    {
                        chunk[index] *= gain;
                    }
                }

                if (!sink.TryWrite(chunk, start, out string sinkError))
                {
                    error = sinkError;
                    return false;
                }

                written = start + chunkFrames;
            }

            error = string.Empty;
            return true;
        }

        private readonly struct KeepInPlace : IDspFrameSink
        {
            public bool TryWrite(float[] samples, int startFrame, out string error)
            {
                error = string.Empty;
                return true;
            }
        }
    }
}
