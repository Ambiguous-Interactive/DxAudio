namespace WallstopStudios.DxAudio.Controls
{
    using System;
    using System.Collections.Generic;
    using Keys = System.Collections.Generic.EqualityComparer<WallstopStudios.DxAudio.Controls.StructEqualityControl>;

    // Outside Runtime, so a folder filter cannot give tools and tests a pass.
    internal readonly struct StructEqualityControl
    {
        internal void Compare(StructEqualityControl other, StructEqualityControl? maybe)
        {
            _ = Equals(other); // flagged: struct-equality
            _ = other.Equals(this); // flagged: struct-equality
            _ = maybe?.Equals(other); // flagged: struct-equality
            _ = maybe.Equals(this); // flagged: struct-equality
            _ = object.Equals(this, other); // flagged: struct-equality
            _ = object.Equals(objB: new object(), objA: other); // flagged: struct-equality
            _ = Equals(other, this); // flagged: struct-equality
            _ = ((object)other).Equals(this); // flagged: struct-equality
            _ = ((ValueType)this).Equals(other); // flagged: struct-equality
            _ = Nullable.Equals(maybe, other); // flagged: struct-equality
            Func<StructEqualityControl?, StructEqualityControl?, bool> lifted = Nullable.Equals<StructEqualityControl>; // flagged: struct-equality
            _ = other.GetHashCode(); // flagged: struct-equality
            Func<object, bool> compare = other.Equals; // flagged: struct-equality
            Func<int> hash = GetHashCode; // flagged: struct-equality
            _ = Keys.Default; // flagged: struct-equality
            _ = EqualityComparer<StructEqualityControl?>.Default.Equals(maybe, other); // flagged: struct-equality
            _ = new Wrong().Equals(new Wrong()); // flagged: struct-equality
            _ = new Incomplete().Equals(new Incomplete()); // flagged: struct-equality
            _ = new Incomplete().GetHashCode(); // flagged: struct-equality
            _ = new Wrapper<int>().Equals(new Wrapper<int>()); // flagged: struct-equality
        }

        internal void Keep(HashCodesControl key, HashCodesControl? maybe, string text)
        {
            _ = key.Equals(key);
            _ = key.GetHashCode();
            _ = object.Equals(key, key);
            _ = maybe?.Equals(key);
            _ = Nullable.Equals(maybe, key);
            _ = EqualityComparer<HashCodesControl>.Default.Equals(key, key);
            _ = text.Equals(text);
            _ = (1, 2).Equals((1, 2));
            _ = nameof(Equals);
            _ = EqualityComparer<DateTime>.Default;
            _ = new Wrapper<int>();
            _ = object.Equals(objA: key, objB: this);
            _ = new Numbers().Equals(1, 2);
            _ = new Numbers().GetHashCode(1);
            _ = new Numbers().Default();
            _ = new Wrong().Equals(1);
            _ = new StackOnly().Equals(new StackOnly());
            _ = new UnityEngine.Rect().Equals(new UnityEngine.Rect());
        }

        // C# 9 cannot put an interface on a ref struct.
        private readonly ref struct StackOnly
        {
            public bool Equals(StackOnly other)
            {
                return true;
            }
        }

        private readonly struct Incomplete : IEquatable<Incomplete>
        {
            bool IEquatable<Incomplete>.Equals(Incomplete other)
            {
                return true;
            }
        }

        // This comparer operates on integers.
        private readonly struct Numbers : IEqualityComparer<int>
        {
            public bool Equals(int left, int right)
            {
                return left == right;
            }

            public int GetHashCode(int key)
            {
                return key;
            }

            public int Default()
            {
                return 0;
            }
        }

        private readonly struct Wrapper<T> { }

        private readonly struct Wrong : IEquatable<int>
        {
            public bool Equals(int other)
            {
                return false;
            }

            public override bool Equals(object obj)
            {
                return obj is Wrong;
            }

            public override int GetHashCode()
            {
                return 0;
            }
        }
    }
}
