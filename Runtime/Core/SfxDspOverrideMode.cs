namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>How a per-play DSP option combines with a cue's authored chain or graph.</summary>
    public enum SfxDspOverrideMode
    {
        [Obsolete("Use a specific SfxDspOverrideMode value instead of Unknown.", true)]
        Unknown = 0,

        /// <summary>Run the cue's authored chain or graph.</summary>
        UseCue = 1,

        /// <summary>Run the option's chain or graph instead of the cue's.</summary>
        ReplaceCue = 2,

        /// <summary>Run the cue's chain, then the option's play-chain insert before the graph and bus.</summary>
        AppendAfterCue = 3,

        /// <summary>Skip the cue's chain or graph for this play.</summary>
        BypassCue = 4,
    }
}
