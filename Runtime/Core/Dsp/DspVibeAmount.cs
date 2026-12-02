namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>How broadly a vibe randomizes exposed knobs relative to current values and ranges.</summary>
    public enum DspVibeAmount
    {
        [Obsolete("A vibe amount must be chosen explicitly; Unknown is the value an unset field holds.", true)]
        Unknown = 0,

        /// <summary>Perturbs current knob values by up to 15% of each range span.</summary>
        Mutate = 1,

        /// <summary>Samples uniformly across each configured knob range.</summary>
        Explore = 2,

        /// <summary>Draws fresh per-candidate seeds and samples full ranges using each range's authored shape.</summary>
        Roll = 3,
    }
}
