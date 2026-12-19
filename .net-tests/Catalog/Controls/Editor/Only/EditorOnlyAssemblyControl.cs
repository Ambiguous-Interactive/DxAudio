namespace WallstopStudios.DxAudio.Controls
{
    // Test data that nothing compiles or ships: run_checks.py checks that the source checks report each line marked "flagged: <rule>" for that rule, and no other.
    // run_checks.py writes an Editor-only assembly definition beside this file, so no player compiles it, while each editor version compiles its own branch (#476).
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

        // Only the 2021.3 editor configuration takes the second branch.
        internal static void Version(float[] block)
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

        // An editor targeting Android compiles this branch, but no configuration is that editor.
        internal static void Target(float[] block)
        {
#if UNITY_ANDROID // flagged: unity-branch
            block[0] = 2f;
#endif
        }

        // An editor without the test framework compiles this branch, but every editor configuration has the tests.
        internal static void Tests(float[] block)
        {
#if !UNITY_INCLUDE_TESTS // flagged: unity-branch
            block[0] = 3f;
#endif
        }
    }
}
