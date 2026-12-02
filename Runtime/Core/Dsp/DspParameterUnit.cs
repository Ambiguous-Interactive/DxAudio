namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>Physical or musical unit for a <see cref="DspParameterDescriptor"/>.</summary>
    public enum DspParameterUnit
    {
        [Obsolete("A parameter descriptor must declare its unit; Unknown is the value an unset field holds.", true)]
        Unknown = 0,

        /// <summary>Dimensionless scalar, ratio, normalized 0..1 knob, boolean flag, or integer count.</summary>
        None = 1,

        /// <summary>Frequency in hertz (Hz).</summary>
        Hertz = 2,

        /// <summary>Duration or time constant in seconds (s).</summary>
        Seconds = 3,

        /// <summary>Logarithmic gain or level in decibels (dB).</summary>
        Decibels = 4,

        /// <summary>Phase or modulation depth in radians (rad).</summary>
        Radians = 5,

        /// <summary>Pitch interval in semitones (st).</summary>
        Semitones = 6,

        /// <summary>Musical tempo in beats per minute (BPM).</summary>
        BeatsPerMinute = 7,

        /// <summary>Musical cycle length in beats.</summary>
        Beats = 8,

        /// <summary>User-defined unit supplied via <see cref="DspParameterDescriptor.CustomUnit"/>.</summary>
        Custom = 9,
    }
}
