namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System;
    using System.Collections.Generic;
    using NUnit.Framework;

    /// <summary>Every DSP value builds its hash with <c>DxAudioHashCode</c>: the same in every process, alike for equal values, and with no allocation (#491).</summary>
    public sealed class DspHashCodeTests
    {
        private static int _sink;

        // System.HashCode, which these values used before #491, takes a random seed in each process, so a pin fails in a new process.
        public static IEnumerable<TestCaseData> PinnedHashes()
        {
            yield return Pin(nameof(AudioLevelSummary), static () => Level().GetHashCode(), -1263888140);
            yield return Pin(nameof(AudioLoopSeam), static () => new AudioLoopSeam(0.1f, 0.05f, 0.08f, 1.25f).GetHashCode(), -686366181);
            yield return Pin(
                nameof(DspBakeLogEntry),
                static () => new DspBakeLogEntry("Assets/Sfx/zap.json", "Assets/Sfx/zap.wav", "0123abcd", 48_000, 48_000, 2, DspBakeAction.Baked).GetHashCode(),
                -1241562837
            );
            yield return Pin(nameof(DspExposedKnob), static () => new DspExposedKnob("Brightness", new("osc/filter", "cutoff"), 1_000f, 200f, 8_000f).GetHashCode(), 971263729);
            yield return Pin(
                nameof(DspBakeHash),
                static () =>
                {
                    DspBakeHash bake = DspBakeHash.Create();
                    bake.AddString("zap");
                    return bake.GetHashCode();
                },
                1562073484
            );
            yield return Pin(nameof(DspGraphJsonError), static () => new DspGraphJsonError("osc", "Unknown node type.").GetHashCode(), -750377363);
            yield return Pin(nameof(DspKnobLock), static () => new DspKnobLock("osc", "frequency", 440f).GetHashCode(), -1947213319);
            yield return Pin(nameof(DspKnobRange), static () => new DspKnobRange("osc", "frequency", 220f, 880f, DspKnobRangeShape.Centered).GetHashCode(), 1779421035);
            yield return Pin(nameof(DspKnobValue), static () => new DspKnobValue("frequency", 440f).GetHashCode(), -1531476507);
            yield return Pin(
                nameof(DspLoopLength),
                static () =>
                    new DspLoopLength
                    {
                        Bars = 2,
                        BeatsPerBar = 4,
                        StepsPerBeat = 4,
                        Bpm = 120f,
                    }.GetHashCode(),
                1301865005
            );
            yield return Pin(nameof(DspModulationSocket), static () => new DspModulationSocket(Descriptor(), 0.5f, 3, 0.25f, 0.1f).GetHashCode(), 1286405271);
            yield return Pin(nameof(DspParameterDescriptor), static () => Descriptor().GetHashCode(), -1587722086);
            yield return Pin(nameof(DspNodePath), static () => ((DspNodePath)"kick/body").GetHashCode(), 377789297);
            yield return Pin(nameof(DspParameterAddress), static () => new DspParameterAddress("osc", "frequency", 1).GetHashCode(), 1086488781);
            yield return Pin(nameof(DspVibeFeatures), static () => new DspVibeFeatures(Level(), 1_500f, true, 0.2f, true, 0.8f, true, 0.005f, true).GetHashCode(), 1654599930);
            yield return Pin(nameof(DspVibeQualityGate), static () => new DspVibeQualityGate(-40f, -6f, 0.05f, 0.99f, 6f).GetHashCode(), -1934683948);
        }

        // Equals reads a null name or path as empty in the knob types, and compares floats with float.Equals.
        public static IEnumerable<TestCaseData> EqualValues()
        {
            yield return Pair(
                "A knob with null names and one with empty names",
                new DspExposedKnob { DefaultValue = 1f, MaximumValue = 2f },
                new DspExposedKnob(string.Empty, new(string.Empty, string.Empty), 1f, 0f, 2f)
            );
            yield return Pair("A lock with null names and one with empty names", new DspKnobLock { Value = 1f }, new DspKnobLock(string.Empty, string.Empty, 1f));
            yield return Pair(
                "A range with null names and one with empty names",
                new DspKnobRange { MaximumValue = 1f, Shape = DspKnobRangeShape.Uniform },
                new DspKnobRange(string.Empty, string.Empty, 0f, 1f, DspKnobRangeShape.Uniform)
            );
            yield return Pair("A value with a null knob and one with an empty knob", new DspKnobValue { Value = 1f }, new DspKnobValue(string.Empty, 1f));
            yield return Pair("Two values at both float zeros", new DspKnobValue("gain", 0f), new DspKnobValue("gain", -0f));
            yield return Pair(
                "Two seams with different NaN payloads",
                new AudioLoopSeam(float.NaN, 0f, 0f, 1f),
                new AudioLoopSeam(BitConverter.Int32BitsToSingle(0x7F800001), 0f, 0f, 1f)
            );
            yield return Pair(
                "Two features whose levels differ only in the sign of a zero",
                new DspVibeFeatures(new AudioLevelSummary(1, 1, false, 0f, 0f, 0f, 0f, 0f, 0f, 0f), 0f, false, 0f, false, 0f, false, 0f, false),
                new DspVibeFeatures(new AudioLevelSummary(1, 1, false, 0f, 0f, 0f, 0f, -0f, 0f, 0f), 0f, false, 0f, false, 0f, false, 0f, false)
            );
        }

        private static AudioLevelSummary Level()
        {
            return new AudioLevelSummary(480, 2, false, 0.25f, -12f, 0.5f, -6f, 0.01f, 2f, 6f);
        }

        private static DspParameterDescriptor Descriptor()
        {
            return new DspParameterDescriptor("cutoff", "Cutoff", 20f, 20_000f, 1_000f, DspParameterUnit.Hertz);
        }

        private static TestCaseData Pin(string type, Func<int> hash, int expected)
        {
            return new TestCaseData(hash, expected).SetName($"{type} hashes to the same value in every process");
        }

        private static TestCaseData Pair<T>(string what, T first, T second)
            where T : struct, IEquatable<T>
        {
            return new TestCaseData(first.Equals(second), first.GetHashCode(), second.GetHashCode()).SetName($"{what} are equal and hash alike");
        }

        [TestCaseSource(nameof(PinnedHashes))]
        public void EachValueHashesToItsPinnedValue(Func<int> hash, int expected)
        {
            Assert.That(hash(), Is.EqualTo(expected));
        }

        [TestCaseSource(nameof(EqualValues))]
        public void ValuesThatEqualityTreatsAsEqualHashAlike(bool equal, int first, int second)
        {
            Assert.That(equal, Is.True, "the pair must be equal for its hashes to have to match");
            Assert.That(first, Is.EqualTo(second));
        }

        [Test]
        public void HashingEachValueDoesNotAllocate()
        {
            List<Func<int>> hashes = new();
            foreach (TestCaseData data in PinnedHashes())
            {
                hashes.Add((Func<int>)data.Arguments[0]);
            }

            DspChain chain = new();
            chain.Add(new DspLimiter());
            DspChain.Enumerator walk = chain.GetEnumerator();
            Action hashAll = () =>
            {
                foreach (Func<int> hash in hashes)
                {
                    _sink = hash();
                }

                _sink = walk.GetHashCode();
            };
            hashAll();

            Assert.That(hashes.Count, Is.EqualTo(16), "one hash for each converted public value");
            AllocationCounter.AssertNoAllocations(hashAll, 10_000, "a hash of each DSP value");
        }
    }
}
