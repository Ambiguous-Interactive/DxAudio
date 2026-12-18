namespace WallstopStudios.DxAudio.Controls
{
    // Test data that nothing compiles or ships: run_checks.py checks that the source checks report each line marked "flagged: <rule>" for that rule, and no other.
    // prepare-package.py copies the validation script of this name into Tests/Editor, where Unity's analyzers check it with the tests (#476).
    internal static class EditModeRun
    {
        internal static void Fill(float[] block)
        {
            for (int index = 0; index < block.Length; ++index) // flagged: WUH019
            {
                block[index] = index;
            }
        }
    }
}
