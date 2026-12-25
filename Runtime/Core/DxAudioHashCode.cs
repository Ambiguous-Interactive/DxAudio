namespace WallstopStudios.DxAudio
{
    using System.Runtime.CompilerServices;

    /// <summary>Makes every hash code in DxAudio: FNV-1a over the bytes of each value added, with no seed that changes between runs.</summary>
    /// <remarks>
    /// <c>System.HashCode</c> takes a random seed in each process, so a hash, and the order of a set that it keys, changes from run to run.
    /// This builder takes its place and the place of hand-written combines, and the <c>HashCodes</c> source check refuses both (#490).
    /// FNV-1a 32 (Fowler, Noll and Vo; Eastlake and Jones) is reimplemented from the published specification: each byte goes into the
    /// state with an XOR, then a multiply by the FNV prime. Make one with <c>new()</c>, add each field that equality compares, and return
    /// <see cref="ToHashCode"/>.
    ///
    /// Each overload adds the bytes that its type's equality compares, so equal values hash alike. A <c>float</c> or <c>double</c> adds
    /// <see cref="AudioMath.CanonicalSingleBits"/> or <see cref="AudioMath.CanonicalDoubleBits"/>, so both zeros hash alike, as does every
    /// NaN, which is how <c>Equals</c> treats them. A string adds its length and its UTF-16 code units, which ordinal comparison reads, and
    /// never the string's own hash, which .NET seeds in each process. A reference adds 0 when it is null or a destroyed Unity object, which
    /// Unity's <c>==</c> treats as null, and its own hash code when it is not. <see cref="AddReference{T}"/> adds an identity hash instead,
    /// for a field that equality compares with <c>ReferenceEquals</c>. An enum has no overload, so cast it to its underlying type. A
    /// non-primitive struct adds its own <c>GetHashCode()</c>. No overload boxes or allocates.
    /// </remarks>
    internal struct DxAudioHashCode
    {
        private const uint OffsetBasis = 2166136261U;
        private const uint Prime = 16777619U;

        private readonly uint State => _fromBasis ^ OffsetBasis;

        // The state XOR the offset basis, so a value made with new() starts at the basis.
        private uint _fromBasis;

        private static uint AddUInt32(uint state, uint value)
        {
            state = AddByte(state, value & 0xFFU);
            state = AddByte(state, (value >> 8) & 0xFFU);
            state = AddByte(state, (value >> 16) & 0xFFU);
            return AddByte(state, value >> 24);
        }

        private static uint AddByte(uint state, uint octet)
        {
            return unchecked((state ^ octet) * Prime);
        }

        public void Add(bool value)
        {
            _fromBasis = AddByte(State, value ? 1U : 0U) ^ OffsetBasis;
        }

        public void Add(int value)
        {
            _fromBasis = AddUInt32(State, unchecked((uint)value)) ^ OffsetBasis;
        }

        public void Add(long value)
        {
            Add(unchecked((ulong)value));
        }

        public void Add(ulong value)
        {
            _fromBasis = AddUInt32(AddUInt32(State, unchecked((uint)value)), (uint)(value >> 32)) ^ OffsetBasis;
        }

        public void Add(float value)
        {
            Add(AudioMath.CanonicalSingleBits(value));
        }

        public void Add(double value)
        {
            Add(AudioMath.CanonicalDoubleBits(value));
        }

        /// <summary>Adds the length and the UTF-16 code units of <paramref name="value"/>, or a length of -1 for null.</summary>
        public void Add(string value)
        {
            if (value == null)
            {
                Add(-1);
                return;
            }

            AddFrom(value, 0);
        }

        /// <summary>Adds the text of <paramref name="value"/> from <paramref name="start"/>, as <see cref="Add(string)"/> adds a string that holds only that part.</summary>
        public void AddFrom(string value, int start)
        {
            int length = value.Length;
            uint state = AddUInt32(State, unchecked((uint)(length - start)));
            for (int index = start; index < length; ++index)
            {
                uint unit = value[index];
                state = AddByte(AddByte(state, unit & 0xFFU), unit >> 8);
            }

            _fromBasis = state ^ OffsetBasis;
        }

        /// <summary>Adds 0 for null or a destroyed Unity object, and else the hash code of <paramref name="value"/>.</summary>
        /// <remarks>Use it for a field that equality compares with <c>==</c>, <c>Equals</c> or a comparer.</remarks>
        public void Add<T>(T value)
            where T : class
        {
            Add(UnityObjects.IsGone(value) ? 0 : value.GetHashCode());
        }

        /// <summary>Adds the identity hash of <paramref name="value"/>, or 0 for null.</summary>
        /// <remarks>
        /// Use it for a field that equality compares with <c>ReferenceEquals</c>. A destroyed Unity object keeps its identity, so a key that
        /// holds one keeps its hash and can still be found and removed.
        /// </remarks>
        public void AddReference<T>(T value)
            where T : class
        {
            Add(RuntimeHelpers.GetHashCode(value));
        }

        public readonly int ToHashCode()
        {
            return unchecked((int)State);
        }
    }
}
