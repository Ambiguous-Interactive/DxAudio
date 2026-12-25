namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>The curve shape that the stages of a <see cref="DspEnvelope"/> or a <see cref="DspAdEnvelope"/> follow.</summary>
    public enum DspEnvelopeCurve
    {
        [Obsolete("An envelope must declare its curve; Unknown is the value an unset field holds.", true)]
        Unknown = 0,

        /// <summary>Straight-line ramp during attack and decay.</summary>
        Linear = 1,

        /// <summary>Analog-style RC charge on attack and exponential T60 decay.</summary>
        Exponential = 2,
    }
}
