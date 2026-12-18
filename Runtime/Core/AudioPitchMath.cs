namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>Turns musical pitch offsets into a playback pitch scale that every player plays forward.</summary>
    /// <remarks>
    /// A scale multiplies a voice's playback rate: 2 is an octave up and 0.5 is an octave down. Unity limits a clip's
    /// pitch to [-3, 3], and a zero or negative pitch stalls or reverses a clip. So every result here is finite and lies
    /// in [<see cref="MinimumPitchScale"/>, <see cref="MaximumPitchScale"/>]. NaN means no change and gives one.
    /// </remarks>
    public static class AudioPitchMath
    {
        /// <summary>Three octaves down, the lowest scale these helpers return.</summary>
        public const float MinimumPitchScale = 0.125f;

        /// <summary>Unity's highest clip pitch, about 19 semitones up.</summary>
        public const float MaximumPitchScale = 3f;

        private const double SemitonesPerOctave = 12d;
        private const double CentsPerOctave = 1_200d;

        /// <summary>The bounded pitch scale that moves a sound by <paramref name="semitones"/>.</summary>
        public static float SemitonesToPitchScale(float semitones)
        {
            return ClampPitchScale((float)Math.Pow(2d, semitones / SemitonesPerOctave));
        }

        /// <summary>The bounded pitch scale that moves a sound by <paramref name="cents"/>.</summary>
        public static float CentsToPitchScale(float cents)
        {
            return ClampPitchScale((float)Math.Pow(2d, cents / CentsPerOctave));
        }

        /// <summary><paramref name="pitchScale"/> limited to [<see cref="MinimumPitchScale"/>, <see cref="MaximumPitchScale"/>], or one for NaN.</summary>
        public static float ClampPitchScale(float pitchScale)
        {
            return float.IsNaN(pitchScale) ? 1f : AudioMath.Clamp(pitchScale, MinimumPitchScale, MaximumPitchScale);
        }
    }
}
