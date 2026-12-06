namespace WallstopStudios.DxAudio.Samples.Controls
{
    using System;

    // Sample scripts are in the default check's scope (run_checks.py).
    internal static class StructDefaultsSampleControl
    {
        internal static TimeSpan Fade()
        {
            return default; // flagged: default
        }
    }
}
