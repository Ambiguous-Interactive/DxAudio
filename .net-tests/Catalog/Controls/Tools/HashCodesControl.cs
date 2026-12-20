namespace WallstopStudios.DxAudio.Controls
{
    using System;
    using System.Collections.Generic;
    using System.Runtime.CompilerServices;
    using Seeded = System.HashCode; // flagged: system-hashcode

    // Keep this control outside the package folders so a folder filter cannot silently exclude tools or tests.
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
            int guarded = (slots.Length * 397) ^ (first != null ? first.GetHashCode() : 0); // flagged: hash-combine
            guarded ^= second?.GetHashCode() ?? 0; // flagged: hash-combine
            int mixed = (first.GetHashCode() * 397) ^ second.GetHashCode(); // flagged: hash-combine
            mixed += RuntimeHelpers.GetHashCode(first); // flagged: hash-combine
            int shifted = unchecked((int)((uint)first.GetHashCode() >> 3)); // flagged: hash-combine
            int custom = NodeHash(first) * 31; // flagged: hash-combine
            int bucket = (first.GetHashCode() & int.MaxValue) % slots.Length;
            int scaled = second.GetHashCode() / 2;
            int offset = ((first.GetHashCode() & int.MaxValue) % slots.Length) + 1;
            string label = "hash " + first.GetHashCode();
            return mixed + shifted + custom + bucket + scaled + guarded + offset + label.Length;
        }

        internal static int HelperForms(object first, string second, float third)
        {
            DxAudioHashCode hash = new();
            hash.Add(first);
            hash.Add(second);
            hash.Add(third);
            hash.Add(first.GetHashCode());
            hash.Add((int)StringComparison.Ordinal);
            return hash.ToHashCode();
        }

        internal static int OwnHashForms(DxAudioHashCode hash, float level, double time, UnityEngine.ScriptableObject asset, UnknownUnityType unresolved)
        {
            float? maybeLevel = level;
            double? maybeTime = time;
            StringComparison? maybeKind = StringComparison.Ordinal;
            int optionalLevel = maybeLevel.GetHashCode(); // flagged: value-hash
            int optionalTime = maybeTime.GetHashCode(); // flagged: value-hash
            int optionalKind = maybeKind.GetHashCode(); // flagged: value-hash
            int lifted = maybeLevel?.GetHashCode() ?? 0; // flagged: value-hash
            int boxed = hash.GetHashCode(); // flagged: helper-hash
            int paired = (level, time).GetHashCode(); // flagged: system-hashcode
            int single = level.GetHashCode(); // flagged: value-hash
            int wide = time.GetHashCode(); // flagged: value-hash
            int kind = StringComparison.Ordinal.GetHashCode(); // flagged: value-hash
            int named = asset.name.GetHashCode(); // flagged: string-hash
            int unknown = unresolved.GetHashCode(); // flagged: unresolved-hash
            int[] all = { boxed, paired, single, wide, kind, named, unknown, optionalLevel, optionalTime, optionalKind, lifted };
            return all.Length;
        }

        private static int NodeHash(object node)
        {
            return node.GetHashCode();
        }

        private static int IdentityHash(object node)
        {
            return RuntimeHelpers.GetHashCode(node); // flagged: identity-hash
        }

        // A test can read the identity as an independent reference for the builder.
        private static void VerifyIdentityHashCode(object node)
        {
            _ = RuntimeHelpers.GetHashCode(node);
        }

        private static int IntegerForms(long id, ulong? seed)
        {
            int narrow = id.GetHashCode(); // flagged: value-hash
            int optional = seed.GetHashCode(); // flagged: value-hash
            return narrow + optional;
        }

        private static int VariationHash(bool flag, int count)
        {
            int hash = count;
            hash = (hash * 397) ^ (flag ? 1 : 0); // flagged: hash-combine
            return hash;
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
            hash = (hash * 397) ^ _level.GetHashCode(); // flagged: hash-combine, value-hash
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
