namespace WallstopStudios.DxAudio.Tests.Editor.Controls
{
    using System.Collections.Generic;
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

        // The compiler of Unity 2021.3 gives analyzers no type for values[^1] of a list, and one of them throws on that (#589). An array is fine.
        [Test]
        public void AnAnalyzerThatThrowsIsNamedWithItsLine()
        {
            List<int> values = new() { 1, 2 };
            int[] copy = values.ToArray();
            Assert.That(copy[^1], Is.EqualTo(2));
            Assert.That(values[^1], Is.EqualTo(2)); // flagged: analyzer-exception, untyped-index
            int last = values[^1]; // flagged: untyped-index
            int? maybe = values?[^1]; // flagged: untyped-index
            Assert.That(maybe, Is.EqualTo(last));

            // Roslyn's report repeats this text, which looks like a place, before the real place.
            Assert.That("]@[0..1) (0,0)-("[^last], Is.EqualTo('(')); // flagged: analyzer-exception, untyped-index
        }
    }
}
