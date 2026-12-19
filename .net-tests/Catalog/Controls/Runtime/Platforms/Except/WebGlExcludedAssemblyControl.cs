namespace WallstopStudios.DxAudio.Controls
{
    // Test data that nothing compiles or ships: run_checks.py checks that the source checks report each line marked "flagged: <rule>" for that rule, and no other.
    // run_checks.py writes an assembly definition beside this file that excludes WebGL players. An editor targeting WebGL still compiles it, but no configuration is that editor (#476).
    internal static class WebGlExcludedAssemblyControl
    {
        internal static float Gain()
        {
#if UNITY_WEBGL // flagged: unity-branch
            return 0f;
#else
            return 1f;
#endif
        }
    }
}
