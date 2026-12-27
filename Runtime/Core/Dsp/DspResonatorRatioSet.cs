namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>Built-in modal partial ratio sets for <see cref="DspResonatorBank"/> and <see cref="DspResonatorFilter"/>.</summary>
    public enum DspResonatorRatioSet
    {
        [Obsolete("A resonator bank must declare its ratio set; Unknown is the value an unset field holds.", true)]
        Unknown = 0,

        /// <summary>Integer harmonic series (1, 2, 3, ...).</summary>
        Harmonic = 1,

        /// <summary>Stiff-bar stretched inharmonic partials.</summary>
        Stretched = 2,

        /// <summary>Metallic plate and bell modal ratios.</summary>
        Metal = 3,

        /// <summary>Wood block and marimba bar modal ratios.</summary>
        Wood = 4,

        /// <summary>Glass vessel and chime modal ratios.</summary>
        Glass = 5,
    }
}
