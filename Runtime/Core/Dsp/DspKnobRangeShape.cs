namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>Probability distribution shape used when a vibe samples a knob inside its allowed range.</summary>
    public enum DspKnobRangeShape
    {
        [Obsolete("A knob range shape must be chosen explicitly; Unknown is the value an unset field holds.", true)]
        Unknown = 0,

        /// <summary>Equal probability density across the full range.</summary>
        Uniform = 1,

        /// <summary>Bell-shaped density concentrated near the midpoint of the range.</summary>
        Centered = 2,

        /// <summary>Quadratic bias favoring lower values toward the minimum of the range.</summary>
        LowBiased = 3,
    }
}
