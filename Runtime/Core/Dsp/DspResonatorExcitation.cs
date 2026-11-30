namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>Excitation impulse type that strikes a <see cref="DspResonatorBank"/>.</summary>
    public enum DspResonatorExcitation
    {
        [Obsolete("A resonator bank must declare its excitation; Unknown is the value an unset field holds.", true)]
        Unknown = 0,

        /// <summary>Half-sine-windowed noise burst filtered by strike velocity.</summary>
        NoiseBurst = 1,

        /// <summary>Single-sample impulse filtered by strike velocity.</summary>
        Click = 2,
    }
}
