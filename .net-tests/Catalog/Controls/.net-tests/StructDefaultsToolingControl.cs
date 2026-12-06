namespace WallstopStudios.DxAudio.Tooling.Controls
{
    using System.Collections.Generic;

    // Tooling is checked like every file that git lists. The package run leaves out only this control tree, which run_checks.py checks on its own.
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
