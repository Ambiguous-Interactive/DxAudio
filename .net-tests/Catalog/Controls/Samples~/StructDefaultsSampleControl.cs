namespace WallstopStudios.DxAudio.Samples.Controls
{
    using System;

    // Sample scripts are checked like every file that git lists.
    internal static class StructDefaultsSampleControl
    {
        internal static TimeSpan Fade()
        {
            return default; // flagged: default
        }
    }
}
