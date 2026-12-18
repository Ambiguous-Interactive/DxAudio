namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System;
    using System.Collections.Generic;
    using System.Runtime.CompilerServices;
    using NUnit.Framework;

    /// <summary>The one hash code builder: published FNV-1a bytes, equal hashes for values that equality treats as equal, and no allocation (#490).</summary>
    public sealed class DxAudioHashCodeTests
    {
        private const uint OffsetBasis = 0x811C9DC5U;
        private const uint Prime = 0x01000193U;

        private delegate void Adder(ref DxAudioHashCode hash);

        private static int _sink;

        public static IEnumerable<TestCaseData> PublishedVectors()
        {
            yield return new TestCaseData(string.Empty, 0x811C9DC5U).SetName("The reference hashes no bytes to the offset basis");
            yield return new TestCaseData("a", 0xE40C292CU).SetName("The reference hashes \"a\" to the published FNV-1a value");
            yield return new TestCaseData("foobar", 0xBF9CF968U).SetName("The reference hashes \"foobar\" to the published FNV-1a value");
        }

        public static IEnumerable<TestCaseData> AddedBytes()
        {
            yield return Case("nothing", static (ref DxAudioHashCode hash) => { }, Array.Empty<byte>());
            yield return Case("true", static (ref DxAudioHashCode hash) => hash.Add(true), new byte[] { 1 });
            yield return Case("false", static (ref DxAudioHashCode hash) => hash.Add(false), new byte[] { 0 });
            yield return Case("an int", static (ref DxAudioHashCode hash) => hash.Add(0x04030201), new byte[] { 1, 2, 3, 4 });
            yield return Case("a negative int", static (ref DxAudioHashCode hash) => hash.Add(-2), new byte[] { 0xFE, 0xFF, 0xFF, 0xFF });
            yield return Case("a long", static (ref DxAudioHashCode hash) => hash.Add(0x0807060504030201L), new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 });
            yield return Case("a ulong", static (ref DxAudioHashCode hash) => hash.Add(0xF807060504030201UL), new byte[] { 1, 2, 3, 4, 5, 6, 7, 0xF8 });
            yield return Case("a float", static (ref DxAudioHashCode hash) => hash.Add(1f), new byte[] { 0x00, 0x00, 0x80, 0x3F });
            yield return Case("a double", static (ref DxAudioHashCode hash) => hash.Add(1d), new byte[] { 0, 0, 0, 0, 0, 0, 0xF0, 0x3F });
            yield return Case("a string", static (ref DxAudioHashCode hash) => hash.Add("ab"), new byte[] { 2, 0, 0, 0, 0x61, 0x00, 0x62, 0x00 });
            yield return Case("a string above Latin-1", static (ref DxAudioHashCode hash) => hash.Add("\u20AC"), new byte[] { 1, 0, 0, 0, 0xAC, 0x20 });
            yield return Case("a null string", static (ref DxAudioHashCode hash) => hash.Add((string)null), new byte[] { 0xFF, 0xFF, 0xFF, 0xFF });
            yield return Case("a null reference", static (ref DxAudioHashCode hash) => hash.Add((object)null), new byte[] { 0, 0, 0, 0 });
            yield return Case("a null identity", static (ref DxAudioHashCode hash) => hash.AddReference((object)null), new byte[] { 0, 0, 0, 0 });
            yield return Case(
                "values in order",
                static (ref DxAudioHashCode hash) =>
                {
                    hash.Add(7);
                    hash.Add(true);
                },
                new byte[] { 7, 0, 0, 0, 1 }
            );
        }

        public static IEnumerable<TestCaseData> EqualValues()
        {
            yield return Pair("Both float zeros", static (ref DxAudioHashCode hash) => hash.Add(0f), static (ref DxAudioHashCode hash) => hash.Add(-0f));
            yield return Pair("Both double zeros", static (ref DxAudioHashCode hash) => hash.Add(0d), static (ref DxAudioHashCode hash) => hash.Add(-0d));
            yield return Pair(
                "Float NaN payloads",
                static (ref DxAudioHashCode hash) => hash.Add(float.NaN),
                static (ref DxAudioHashCode hash) => hash.Add(BitConverter.Int32BitsToSingle(0x7F800001))
            );
            yield return Pair(
                "A positive and a negative float NaN",
                static (ref DxAudioHashCode hash) => hash.Add(BitConverter.Int32BitsToSingle(0x7FC00000)),
                static (ref DxAudioHashCode hash) => hash.Add(BitConverter.Int32BitsToSingle(unchecked((int)0xFFC00000U)))
            );
            yield return Pair(
                "Double NaN payloads",
                static (ref DxAudioHashCode hash) => hash.Add(double.NaN),
                static (ref DxAudioHashCode hash) => hash.Add(BitConverter.Int64BitsToDouble(0x7FF0000000000001L))
            );
            yield return Pair(
                "A positive and a negative double NaN",
                static (ref DxAudioHashCode hash) => hash.Add(BitConverter.Int64BitsToDouble(0x7FF8000000000000L)),
                static (ref DxAudioHashCode hash) => hash.Add(BitConverter.Int64BitsToDouble(unchecked((long)0xFFF8000000000000UL)))
            );
            yield return Pair(
                "A string and an equal copy",
                static (ref DxAudioHashCode hash) => hash.Add("knob"),
                static (ref DxAudioHashCode hash) => hash.Add(new string("knob".ToCharArray()))
            );
        }

        private static TestCaseData Case(string what, Adder add, byte[] bytes)
        {
            return new TestCaseData((Func<int>)(() => Run(add)), bytes).SetName($"Adding {what} feeds its bytes to FNV-1a");
        }

        private static TestCaseData Pair(string what, Adder first, Adder second)
        {
            return new TestCaseData((Func<int>)(() => Run(first)), (Func<int>)(() => Run(second))).SetName($"{what} hash alike");
        }

        private static int Run(Adder add)
        {
            DxAudioHashCode hash = new();
            add(ref hash);
            return hash.ToHashCode();
        }

        private static byte[] LittleEndian(int value)
        {
            return new[] { (byte)value, (byte)(value >> 8), (byte)(value >> 16), (byte)(value >> 24) };
        }

        // FNV-1a 32 over bytes, written from the published specification. The vector test checks it.
        private static int Reference(byte[] bytes)
        {
            uint state = OffsetBasis;
            foreach (byte octet in bytes)
            {
                state = unchecked((state ^ octet) * Prime);
            }

            return unchecked((int)state);
        }

        [TestCaseSource(nameof(PublishedVectors))]
        public void TheTestReferenceMatchesThePublishedFnv1aVectors(string text, uint expected)
        {
            int length = text.Length;
            byte[] bytes = new byte[length];
            for (int index = 0; index < length; ++index)
            {
                bytes[index] = (byte)text[index];
            }

            Assert.That(Reference(bytes), Is.EqualTo(unchecked((int)expected)));
        }

        [TestCaseSource(nameof(AddedBytes))]
        public void EachValueAddsItsLittleEndianBytes(Func<int> hash, byte[] bytes)
        {
            Assert.That(hash(), Is.EqualTo(Reference(bytes)));
        }

        [TestCaseSource(nameof(EqualValues))]
        public void ValuesThatEqualityTreatsAsEqualHashAlike(Func<int> first, Func<int> second)
        {
            Assert.That(second(), Is.EqualTo(first()));
        }

        [Test]
        public void ANullStringAndAnEmptyOneHashApart()
        {
            DxAudioHashCode empty = new();
            empty.Add(string.Empty);
            DxAudioHashCode missing = new();
            missing.Add((string)null);

            Assert.That(missing.ToHashCode(), Is.Not.EqualTo(empty.ToHashCode()), "a null string adds a length of -1");
        }

        [Test]
        public void AReferenceAddsItsOwnHashCode()
        {
            Keyed value = new(0x04030201);
            DxAudioHashCode hash = new();
            hash.Add(value);

            Assert.That(hash.ToHashCode(), Is.EqualTo(Reference(new byte[] { 1, 2, 3, 4 })));
        }

        [Test]
        public void AddReferenceAddsTheIdentityHashNotTheOwnHashCode()
        {
            Keyed value = new(0x04030201);
            int identity = RuntimeHelpers.GetHashCode(value);
            DxAudioHashCode hash = new();
            hash.AddReference(value);

            Assert.That(hash.ToHashCode(), Is.EqualTo(Reference(LittleEndian(identity))));
        }

        [Test]
        public void HashingDoesNotAllocate()
        {
            Keyed reference = new(3);
            string text = "node/knob";
            Action hashAll = () =>
            {
                DxAudioHashCode hash = new();
                hash.Add(true);
                hash.Add(1);
                hash.Add(2L);
                hash.Add(3UL);
                hash.Add(4f);
                hash.Add(5d);
                hash.Add(text);
                hash.Add(reference);
                hash.AddReference(reference);
                _sink += hash.ToHashCode();
            };
            hashAll();

            AllocationCounter.AssertNoAllocations(hashAll, 10_000, "a hash of each kind of value");
        }

        private sealed class Keyed
        {
            private readonly int _hash;

            internal Keyed(int hash)
            {
                _hash = hash;
            }

            public override int GetHashCode()
            {
                return _hash;
            }

            public override bool Equals(object obj)
            {
                return obj is Keyed other && other._hash == _hash;
            }
        }
    }
}
