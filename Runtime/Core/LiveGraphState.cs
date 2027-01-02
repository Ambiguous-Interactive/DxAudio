namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>How far a platform is with a graph that it renders itself.</summary>
    internal enum LiveGraphState
    {
        [Obsolete("Use a specific state instead.")]
        Unknown = 0,

        /// <summary>The platform still loads what it needs, and plays nothing.</summary>
        Loading = 1,

        /// <summary>The platform renders the graph.</summary>
        Ready = 2,

        /// <summary>The platform cannot render the graph, so the main thread must.</summary>
        Failed = 3,
    }
}
