namespace WallstopStudios.DxAudio.Tooling.Controls
{
    using System;

    // A file in a directory that no rule names is checked too: rule 18 holds in every file that git lists.
    internal static class StructDefaultsToolsControl
    {
        internal static TimeSpan Zero()
        {
            return default; // flagged: default
        }
    }
}
