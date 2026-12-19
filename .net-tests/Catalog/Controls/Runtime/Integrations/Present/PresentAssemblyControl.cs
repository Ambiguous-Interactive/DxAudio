namespace WallstopStudios.DxAudio.Controls
{
    // Test data that nothing compiles or ships: run_checks.py checks that the source checks report each line marked "flagged: <rule>" for that rule, and no other.
    // run_checks.py writes an assembly definition beside this file that needs DxMessaging, which Unity CI's 2021.3 editor also installs (#476).
    internal static class PresentAssemblyControl
    {
        internal static void Fill(float[] block)
        {
#if UNITY_2022_3_OR_NEWER
            block[0] = 1f;
#else
            for (int index = 0; index < block.Length; ++index) // flagged: WUH019
            {
                block[index] = index;
            }
#endif
        }
    }
}
