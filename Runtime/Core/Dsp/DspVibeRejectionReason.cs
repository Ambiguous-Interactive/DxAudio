namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>Outcome of evaluating one rendered vibe candidate against the acoustic quality gate.</summary>
    public enum DspVibeRejectionReason
    {
        [Obsolete("A vibe rejection reason must be set explicitly; Unknown is the value an unset field holds.", true)]
        Unknown = 0,

        /// <summary>The candidate passed every quality filter.</summary>
        Accepted = 1,

        /// <summary>The candidate graph failed to prepare or render.</summary>
        RenderFailed = 2,

        /// <summary>The rendered PCM contained NaN or infinity.</summary>
        NonFinite = 3,

        /// <summary>The rendered RMS fell below the silence floor.</summary>
        Silent = 4,

        /// <summary>The rendered signal exceeded the allowed DC offset.</summary>
        DcOffset = 5,

        /// <summary>The rendered peak exceeded the allowed full-scale ceiling.</summary>
        Clipped = 6,

        /// <summary>The rendered RMS exceeded the over-loud ceiling.</summary>
        OverLoud = 7,

        /// <summary>The rendered signal showed no measurable decay and low crest factor.</summary>
        Static = 8,
    }
}
