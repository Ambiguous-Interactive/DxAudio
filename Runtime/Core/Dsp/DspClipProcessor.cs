namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>
    /// Engine-free offline processor that renders an existing clip's PCM through an optional <see cref="DspChain"/>
    /// followed by an optional <see cref="DspGraph"/> in native <c>AudioFilterHost</c> order.
    /// </summary>
    public static class DspClipProcessor
    {
        /// <summary>Default block size in frames used when baking clips offline.</summary>
        public const int DefaultBlockFrames = 256;

        /// <summary>Processes <paramref name="sourceSamples"/> through <paramref name="chain"/> then <paramref name="graph"/>.</summary>
        public static bool TryProcess(
            float[] sourceSamples,
            int frameCount,
            int channels,
            int sampleRate,
            DspChain chain,
            DspGraph graph,
            int blockFrames,
            out float[] processedSamples,
            out string error
        )
        {
            if (sourceSamples == null)
            {
                processedSamples = null;
                error = "Source sample buffer is null.";
                return false;
            }

            if (frameCount <= 0)
            {
                processedSamples = null;
                error = "Clip frame count must be positive.";
                return false;
            }

            if (channels <= 0)
            {
                processedSamples = null;
                error = "Clip channel count must be positive.";
                return false;
            }

            if (sampleRate <= 0)
            {
                processedSamples = null;
                error = "Clip sample rate must be positive.";
                return false;
            }

            if (blockFrames <= 0)
            {
                processedSamples = null;
                error = "Clip processing block size must be positive.";
                return false;
            }

            if (chain == null && graph == null)
            {
                processedSamples = null;
                error = "At least one of chain or graph must be supplied to process a clip.";
                return false;
            }

            long totalSamplesLong = (long)frameCount * channels;
            if (totalSamplesLong <= 0L || int.MaxValue < totalSamplesLong || sourceSamples.Length < totalSamplesLong)
            {
                processedSamples = null;
                error = $"Source sample buffer length ({sourceSamples.Length}) does not cover {frameCount} frames x {channels} channels.";
                return false;
            }

            long samplesPerBlockLong = (long)blockFrames * channels;
            if (samplesPerBlockLong <= 0L || int.MaxValue < samplesPerBlockLong)
            {
                processedSamples = null;
                error = $"Clip processing block sample count ({blockFrames} frames x {channels} channels) exceeds supported limits.";
                return false;
            }

            if (graph != null)
            {
                if (graph.IsBusy)
                {
                    processedSamples = null;
                    error = DspGraph.BusyMessage;
                    return false;
                }

                if (!graph.IsPrepared)
                {
                    processedSamples = null;
                    error = "DSP graph must be prepared before processing a clip.";
                    return false;
                }

                if (graph.SampleRate != sampleRate || graph.Channels != channels || graph.MaxBlockSize < blockFrames)
                {
                    processedSamples = null;
                    error =
                        $"Prepared DSP graph layout ({graph.SampleRate} Hz, {graph.Channels} ch, max {graph.MaxBlockSize} frames) "
                        + $"does not match clip layout ({sampleRate} Hz, {channels} ch, block {blockFrames} frames).";
                    return false;
                }
            }

            if (chain != null)
            {
                if (!chain.TryPrepare(sampleRate, blockFrames, channels))
                {
                    processedSamples = null;
                    error = $"Could not prepare DSP chain for {sampleRate} Hz, {channels} channel(s), {blockFrames} block frame(s).";
                    return false;
                }

                chain.Reset();
            }

            if (graph != null)
            {
                graph.Reset();
            }

            int totalSamples = (int)totalSamplesLong;
            float[] output = new float[totalSamples];
            Array.Copy(sourceSamples, 0, output, 0, totalSamples);

            int samplesPerBlock = (int)samplesPerBlockLong;
            for (int offset = 0; offset < totalSamples; offset += samplesPerBlock)
            {
                int remaining = totalSamples - offset;
                int count = remaining < samplesPerBlock ? remaining : samplesPerBlock;
                if (chain != null)
                {
                    chain.Process(output, offset, count, channels);
                }

                if (graph != null)
                {
                    graph.Process(output, offset, count, channels);
                }
            }

            processedSamples = output;
            error = string.Empty;
            return true;
        }
    }
}
