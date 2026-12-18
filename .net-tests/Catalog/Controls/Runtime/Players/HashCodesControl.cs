namespace WallstopStudios.DxAudio.Controls
{
    using System;
    using System.Collections.Generic;
    using System.Runtime.CompilerServices;
    using Seeded = System.HashCode; // flagged: system-hashcode

    // Test data that nothing compiles or ships: run_checks.py checks that the source checks report each line marked "flagged: <rule>" for that rule, and no other.
    internal readonly struct HashCodesControl : IEquatable<HashCodesControl>
    {
        private readonly int _count;
        private readonly float _level;
        private readonly string _name;
        private readonly object _owner;

        internal static int SeededForms(int first, string second)
        {
            HashCode hash = new(); // flagged: system-hashcode
            hash.Add(first);
            var copy = hash; // flagged: system-hashcode
            System.HashCode qualified = new(); // flagged: system-hashcode
            Seeded aliased = new(); // flagged: system-hashcode
            int combined = HashCode.Combine(first, second); // flagged: system-hashcode
            return copy.ToHashCode() + qualified.ToHashCode() + aliased.ToHashCode() + combined; // flagged: hash-combine
        }

        internal static int StringForms(string text, IEqualityComparer<string> comparer)
        {
            int own = text.GetHashCode(); // flagged: string-hash
            int ordinal = StringComparer.Ordinal.GetHashCode(text); // flagged: string-hash
            int through = comparer.GetHashCode(text); // flagged: string-hash
            int shared = EqualityComparer<string>.Default.GetHashCode(text); // flagged: string-hash
            return own + ordinal + through + shared;
        }

        internal static int CombineForms(object first, object second, int[] slots)
        {
            int mixed = (first.GetHashCode() * 397) ^ second.GetHashCode(); // flagged: hash-combine
            mixed += RuntimeHelpers.GetHashCode(first); // flagged: hash-combine
            int shifted = unchecked((int)((uint)first.GetHashCode() >> 3)); // flagged: hash-combine
            int custom = NodeHash(first) * 31; // flagged: hash-combine
            int bucket = (first.GetHashCode() & int.MaxValue) % slots.Length;
            int scaled = second.GetHashCode() / 2;
            return mixed + shifted + custom + bucket + scaled;
        }

        internal static int HelperForms(object first, string second, float third)
        {
            DxAudioHashCode hash = new();
            hash.Add(first);
            hash.Add(second);
            hash.Add(third);
            hash.Add(first.GetHashCode());
            return hash.ToHashCode();
        }

        private static int NodeHash(object node)
        {
            return node.GetHashCode();
        }

        public bool Equals(HashCodesControl other)
        {
            return _count == other._count && _level.Equals(other._level) && string.Equals(_name, other._name, StringComparison.Ordinal) && _owner == other._owner;
        }

        public override bool Equals(object obj)
        {
            return obj is HashCodesControl other && Equals(other);
        }

        public override int GetHashCode()
        {
            int hash = _count;
            hash = (hash * 397) ^ _level.GetHashCode(); // flagged: hash-combine
            hash ^= _owner.GetHashCode(); // flagged: hash-combine
            hash = (hash * 397) ^ StringComparer.Ordinal.GetHashCode(_name); // flagged: hash-combine, string-hash
            hash = unchecked((int)((uint)hash % 7U)); // flagged: hash-combine
            return unchecked(hash + 1); // flagged: hash-combine
        }

        private sealed class Comparer : IEqualityComparer<HashCodesControl>
        {
            public bool Equals(HashCodesControl first, HashCodesControl second)
            {
                return first.Equals(second);
            }

            public int GetHashCode(HashCodesControl value)
            {
                return value._count * 31; // flagged: hash-combine
            }
        }
    }
}
