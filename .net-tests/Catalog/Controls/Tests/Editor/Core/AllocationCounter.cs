namespace WallstopStudios.DxAudio.Tests.Editor.Controls
{
    // Test data that nothing compiles or ships: run_checks.py checks that the source checks report each line marked "flagged: <rule>" for that rule, and no other.
    // The IL2CPP allocation lane builds the test of this name into a standalone player, so Unity's analyzers check its player branch too (#476).
    internal static class AllocationCounter
    {
        internal static void Fill(float[] block)
        {
#if UNITY_EDITOR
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
