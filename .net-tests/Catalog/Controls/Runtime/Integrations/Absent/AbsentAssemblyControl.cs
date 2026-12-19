namespace WallstopStudios.DxAudio.Controls // flagged: unity-unchecked
{
    // Test data that nothing compiles or ships: run_checks.py checks that the source checks report each line marked "flagged: <rule>" for that rule, and no other.
    // run_checks.py writes an assembly definition beside this file whose define constraint no configuration defines, so the analyzers never see this loop (#476).
    internal static class AbsentAssemblyControl
    {
        internal static void Fill(float[] block)
        {
            for (int index = 0; index < block.Length; ++index)
            {
                block[index] = index;
            }
        }
    }
}
