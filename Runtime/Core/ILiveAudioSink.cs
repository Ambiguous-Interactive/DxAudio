namespace WallstopStudios.DxAudio
{
    /// <summary>Platform output sink that schedules rendered PCM chunks on a live audio clock.</summary>
    public interface ILiveAudioSink
    {
        /// <summary>Whether the underlying audio stream is open and accepting chunks.</summary>
        bool IsOpen { get; }

        /// <summary>Sample rate the sink renders at, in hertz.</summary>
        int SampleRate { get; }

        /// <summary>Interleaved channel count the sink expects (1 for mono, 2 for stereo).</summary>
        int Channels { get; }

        /// <summary>Seconds of audio currently queued ahead of the playback clock, or negative when unavailable.</summary>
        double BufferedSeconds { get; }

        /// <summary>Count of scheduled chunks that arrived behind the playback clock.</summary>
        int UnderrunCount { get; }

        /// <summary>Pushes one interleaved block of <paramref name="frameCount"/> frames onto the live clock.</summary>
        bool TryPush(float[] interleavedBuffer, int frameCount, out double bufferedSeconds);

        /// <summary>Applies an immediate output gain in [0, 1] on the sink's output stage.</summary>
        bool TrySetVolume(float volume);

        /// <summary>Applies an immediate stereo pan in [-1, 1] on the sink's output stage.</summary>
        bool TrySetPan(float pan);

        /// <summary>
        /// Cancels queued chunks starting at or after <paramref name="keepSeconds"/> ahead of playback and returns
        /// the exact frame cursor where the next pushed chunk will stitch gaplessly.
        /// </summary>
        bool TryFlushAfter(double keepSeconds, out long keptEndFrame);

        /// <summary>Stops playback and clears every queued chunk.</summary>
        void Stop();
    }
}
