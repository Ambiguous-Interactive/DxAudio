namespace WallstopStudios.DxAudio.Tests.Editor.Controls
{
    using NUnit.Framework;
    using UnityEngine;

    // Test data that nothing compiles or ships: run_checks.py checks that the source checks report each line marked "flagged: <rule>" for that rule, and no other.
    // Unity runs its analyzers on tests that the .NET projects never compile (#476).
    public sealed class UnityAnalyzersTestsControl
    {
        // PR #475 lost a licensed run to this loop: Unity reported WUH019 before the editor started.
        [Test]
        public void ALoopReadsItsBoundOnEachPass()
        {
            int channels = 2;
            float[] block = new float[128 * channels];
            for (int index = 0; index < block.Length; ++index) // flagged: WUH019
            {
                block[index] = ((index / channels) & 1) == 0 ? 1f : -1f;
            }

            Assert.That(block[1], Is.EqualTo(block[1])); // flagged: NUnit2009
        }

        [Test]
        public void ANullAssertionPassesOverADestroyedObject()
        {
            GameObject owner = null;
            Assert.IsNull(owner); // flagged: WUH004
        }
    }
}
