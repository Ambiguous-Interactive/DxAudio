namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>The kind of signal carried by a DSP node port, edge, or parameter socket.</summary>
    public enum DspPortKind
    {
        [Obsolete("A DSP port must declare its kind; Unknown is the value an unset field holds.", true)]
        Unknown = 0,

        /// <summary>Interleaved audio waveform samples.</summary>
        Audio = 1,

        /// <summary>Scalar or control-rate modulation stream.</summary>
        Control = 2,
    }
}
