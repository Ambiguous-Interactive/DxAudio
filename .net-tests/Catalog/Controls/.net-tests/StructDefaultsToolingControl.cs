namespace WallstopStudios.DxAudio.Tooling.Controls
{
    using System.Collections.Generic;

    // .net-tests files are in the default check's scope (run_checks.py). The package run skips build output and the control tree (SourceChecks.cs).
    internal static class StructDefaultsToolingControl
    {
        internal static KeyValuePair<string, int> First()
        {
            return default; // flagged: default
        }

#if DXMESSAGING_PRESENT
        internal static KeyValuePair<string, int> Integration()
        {
            return default; // flagged: default
        }
#endif
    }
}
