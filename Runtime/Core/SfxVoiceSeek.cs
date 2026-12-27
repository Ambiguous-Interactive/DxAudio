namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>Converts between a sample and the seconds from the start of a play, independent of where its playhead is now.</summary>
    internal static class SfxVoiceSeek
    {
        /// <summary>The seconds that <see cref="TryResolve"/> takes back to <paramref name="sample"/>.</summary>
        internal static float ElapsedSeconds(int sample, float offsetSeconds, float pitch, int frequency)
        {
            // Unity starts at a whole sample, which can be just under the offset.
            double position = sample - (double)offsetSeconds * frequency;
            return 0d < position && 0f < pitch && 0 < frequency ? (float)(position / frequency / pitch) : 0f;
        }

        internal static bool TryResolve(float elapsedSeconds, float offsetSeconds, float pitch, int frequency, int samples, bool continuous, out int sample, out bool ended)
        {
            if (
                !(0f <= elapsedSeconds && elapsedSeconds < float.PositiveInfinity)
                || !(0f <= offsetSeconds && offsetSeconds < float.PositiveInfinity)
                || !(0f < pitch && pitch < float.PositiveInfinity)
                || frequency <= 0
                || samples <= 0
            )
            {
                sample = 0;
                ended = false;
                return false;
            }

            // Even a finite elapsed time can overflow a float before the wrap.
            double position = (offsetSeconds + (double)elapsedSeconds * pitch) * frequency;
            // Compare at the precision callers can supply. For example, 0.7f at 8 kHz falls just short of sample 5600 in double.
            double pass = continuous ? Math.Max(1d, Math.Round(position / samples)) : 1d;
            float endSeconds = (float)((pass * samples / frequency - offsetSeconds) / pitch);
            if (continuous)
            {
                // A long-running loop can span several samples between adjacent float times. Keep its phase.
                bool boundary = elapsedSeconds == endSeconds && (pass == 1d || Math.Abs(position - pass * samples) < 0.5d);
                position = boundary ? 0d : position % samples;
            }
            else if (endSeconds <= elapsedSeconds)
            {
                sample = 0;
                ended = true;
                return true;
            }

            int nearest = AudioMath.RoundToInt(position, 0, continuous ? samples : samples - 1);
            sample = nearest == samples ? 0 : nearest;
            ended = false;
            return true;
        }
    }
}
