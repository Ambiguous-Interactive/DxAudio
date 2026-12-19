namespace WallstopStudios.DxAudio.Controls
{
    // Test data that nothing compiles or ships: run_checks.py checks that the source checks report each line marked "flagged: <rule>" for that rule, and no other.
    // prepare-package.py copies the validation script of this name into Tests/Editor, an Editor-only assembly here too, so no player compiles the second loop (#476).
    internal static class EditModeRun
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
