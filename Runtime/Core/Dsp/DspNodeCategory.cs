namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>Broad functional group of a node type registered in <see cref="DspNodeRegistry"/>.</summary>
    public enum DspNodeCategory
    {
        /// <summary>Unset default; pick an explicit category.</summary>
        [Obsolete("Unset default; pick an explicit DspNodeCategory value.", true)]
        Unknown = 0,

        /// <summary>Structural graph node: junction, chain container, or module reference.</summary>
        Structural = 1,

        /// <summary>Audio-rate signal generator (<see cref="DspSource"/> with <see cref="DspPortKind.Audio"/> output).</summary>
        AudioSource = 2,

        /// <summary>Control-rate modulation or timing source (<see cref="DspSource"/> with <see cref="DspPortKind.Control"/> output).</summary>
        ControlSource = 3,

        /// <summary>Audio effect stage placed inside a <see cref="DspChain"/> (<see cref="DspEffect"/>).</summary>
        Effect = 4,
    }
}
