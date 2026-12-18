namespace WallstopStudios.DxAudio.Controls
{
    // Test data that nothing compiles or ships: run_checks.py checks that the source checks report each line marked "flagged: <rule>" for that rule, and no other.
    // run_checks.py writes an Editor-only assembly definition beside this file, so Unity compiles only the first loop: no player compiles the assembly (#476).
    internal static class EditorOnlyAssemblyControl
    {
        internal static void Fill(float[] block)
        {
#if UNITY_EDITOR
            for (int index = 0; index < block.Length; ++index) // flagged: WUH019
            {
                block[index] = index;
            }
#else
            for (int index = 0; index < block.Length; ++index)
            {
                block[index] = -index;
            }
#endif
        }
    }
}
