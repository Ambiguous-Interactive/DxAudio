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
            _ = ((object)maybe)?.Equals(other); // flagged: struct-equality
            _ = ((ValueType)other)?.GetHashCode(); // flagged: struct-equality
            _ = base.Equals(other); // flagged: struct-equality
            _ = base.GetHashCode(); // flagged: struct-equality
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

        internal void Branches(bool flag, object unknown, HashCodesControl key)
        {
            _ = (flag ? (object)this : null)?.Equals(unknown); // flagged: struct-equality
            _ = (flag ? this : unknown).GetHashCode(); // flagged: struct-equality
            _ = (unknown = this).GetHashCode(); // flagged: struct-equality
            _ = (unknown ??= this).GetHashCode(); // flagged: struct-equality
            _ = object.Equals(flag ? (object)key : this, unknown); // flagged: struct-equality
            _ = (unknown ?? this).GetHashCode(); // flagged: struct-equality
            _ = (
                flag switch
                {
                    true => unknown,
                    false => this,
                }
            ).GetHashCode(); // flagged: struct-equality

            _ = (flag ? (object)key : null)?.Equals(unknown);
            _ = (unknown ?? key).GetHashCode();
            _ = (unknown = key).GetHashCode();
            _ = (unknown ??= key).GetHashCode();
            _ = (
                flag switch
                {
                    true => key,
                    false => unknown,
                }
            ).GetHashCode();
            _ = nameof(EqualityComparer<StructEqualityControl>.Default);
            _ = nameof(Keys.Default.Equals);
        }

        internal void Lookups(
            StructEqualityControl[] array,
            List<StructEqualityControl> list,
            Dictionary<int, StructEqualityControl> values,
            IEqualityComparer<StructEqualityControl> comparer
        )
        {
            HashSet<StructEqualityControl> set = new(); // flagged: struct-equality
            _ = new HashSet<StructEqualityControl?>(capacity: 1, comparer: null); // flagged: struct-equality
            _ = new Dictionary<StructEqualityControl, int>(3); // flagged: struct-equality
            _ = values.ContainsValue(this); // flagged: struct-equality
            _ = list.Contains(this); // flagged: struct-equality
            _ = new System.Collections.ObjectModel.Collection<StructEqualityControl>().Contains(this); // flagged: struct-equality
            _ = list.AsReadOnly().Contains(this); // flagged: struct-equality
            _ = new Queue<StructEqualityControl>().Contains(this); // flagged: struct-equality
            _ = new Stack<StructEqualityControl>().Contains(this); // flagged: struct-equality
            _ = new LinkedList<StructEqualityControl>().Contains(this); // flagged: struct-equality
            _ = new LinkedList<StructEqualityControl>().Find(this); // flagged: struct-equality
            _ = new LinkedList<StructEqualityControl>().FindLast(this); // flagged: struct-equality
            _ = new LinkedList<StructEqualityControl>().Remove(this); // flagged: struct-equality
            _ = list.IndexOf(this); // flagged: struct-equality
            _ = list.LastIndexOf(this); // flagged: struct-equality
            _ = list.Remove(this); // flagged: struct-equality
            _ = Array.IndexOf(array, this); // flagged: struct-equality
            _ = Array.IndexOf((Array)array, this); // flagged: struct-equality
            _ = Array.LastIndexOf(array, this); // flagged: struct-equality

            _ = new HashSet<StructEqualityControl>(comparer); // flagged: struct-equality
            _ = new Dictionary<StructEqualityControl, int>(comparer: comparer, capacity: 1); // flagged: struct-equality
            _ = new Dictionary<int, StructEqualityControl>();
            _ = new List<StructEqualityControl>();
            _ = new List<HashCodesControl>().Contains(new HashCodesControl());
            _ = new HashSet<HashCodesControl>();
            _ = Array.Find(array, item => true);
            _ = Array.FindLast(array, item => false);
            _ = list.Find(item => true);
            _ = list.FindLast(item => false);
            _ = Array.IndexOf(new object[] { new object() }, this);
            _ = new Queue<HashCodesControl>().Contains(new HashCodesControl());
            _ = new Stack<HashCodesControl>().Contains(new HashCodesControl());
            new LinkedList<StructEqualityControl>().Remove(new LinkedListNode<StructEqualityControl>(this));
        }

        internal void Keep(HashCodesControl key, HashCodesControl? maybe, string text)
        {
            _ = key.Equals(key);
            _ = key.GetHashCode();
            _ = object.Equals(key, key);
            _ = maybe?.Equals(key);
            _ = ((object)maybe)?.Equals(key);
            _ = ((ValueType)key)?.GetHashCode();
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

        private void Comparers(bool flag, IEqualityComparer<StructEqualityControl> comparer, KeyComparer alternative, object unknown)
        {
            _ = new HashSet<StructEqualityControl>(flag ? null : comparer); // flagged: struct-equality
            _ = new HashSet<StructEqualityControl>(comparer ?? null); // flagged: struct-equality
            _ = new Dictionary<StructEqualityControl, int>(comparer: flag ? comparer : null, capacity: 2); // flagged: struct-equality
            _ = new Dictionary<StructEqualityControl, int>( // flagged: struct-equality
                flag switch
                {
                    true => comparer,
                    false => null,
                }
            );

            IEqualityComparer<StructEqualityControl> cached = null;
            _ = new HashSet<StructEqualityControl>(cached); // flagged: struct-equality
            _ = new Dictionary<StructEqualityControl, int>(comparer: cached, capacity: 2); // flagged: struct-equality
            _ = new HashSet<StructEqualityControl>(unknown as IEqualityComparer<StructEqualityControl>); // flagged: struct-equality
            _ = new HashSet<StructEqualityControl>(new object() as IEqualityComparer<StructEqualityControl>); // flagged: struct-equality
            _ = new HashSet<StructEqualityControl>(flag ? comparer : alternative); // flagged: struct-equality
            _ = new HashSet<StructEqualityControl>(comparer ?? cached); // flagged: struct-equality
            _ = new HashSet<StructEqualityControl>(cached ??= flag ? comparer : null); // flagged: struct-equality
            _ = new Dictionary<StructEqualityControl, int>(cached = flag ? null : comparer); // flagged: struct-equality

            IEqualityComparer<StructEqualityControl> changed = new Custom();
            if (flag)
            {
                changed = null;
            }
            _ = new Dictionary<StructEqualityControl, int>(changed); // flagged: struct-equality
            Custom captured = new() { Reset = () => captured = null };
            captured.Reset();
            _ = new HashSet<StructEqualityControl>(captured); // flagged: struct-equality

            IEqualityComparer<StructEqualityControl> redirected = new Custom();
            ref IEqualityComparer<StructEqualityControl> alias = ref redirected;
            alias = null;
            _ = new HashSet<StructEqualityControl>(redirected); // flagged: struct-equality

            IEqualityComparer<StructEqualityControl> empty = new KeyComparer?();
            _ = new HashSet<StructEqualityControl>(empty); // flagged: struct-equality
            _ = new HashSet<StructEqualityControl>(new KeyComparer?()); // flagged: struct-equality

            IEqualityComparer<StructEqualityControl> stable = new Custom();
            _ = new HashSet<StructEqualityControl>(stable);
            _ = new HashSet<StructEqualityControl>(comparer ?? stable);
            _ = new HashSet<StructEqualityControl>(cached ??= alternative);
            _ = new Dictionary<StructEqualityControl, int>(cached = comparer ?? alternative);
            _ = new HashSet<StructEqualityControl>(comparer ?? alternative);
            _ = new Dictionary<StructEqualityControl, int>((flag ? null : comparer) ?? alternative);
            _ = new Dictionary<StructEqualityControl, int>(flag ? new KeyComparer() : alternative);
            _ = new HashSet<StructEqualityControl>(comparer ?? throw new ArgumentNullException(nameof(comparer)));
            _ = new HashSet<StructEqualityControl>(new Custom());
            _ = new Dictionary<StructEqualityControl, int>(comparer ?? new Custom());
        }

        private void GenericComparers<TComparer, T>(IEqualityComparer<StructEqualityControl> comparer)
            where TComparer : IEqualityComparer<StructEqualityControl>, new()
            where T : new()
        {
            TComparer guaranteed = new();
            _ = new HashSet<StructEqualityControl>(guaranteed);
            _ = new HashSet<StructEqualityControl>(comparer ?? new TComparer());
            object maybeNull = new T();
            _ = new HashSet<StructEqualityControl>((IEqualityComparer<StructEqualityControl>)maybeNull); // flagged: struct-equality
            _ = new HashSet<StructEqualityControl>((IEqualityComparer<StructEqualityControl>)(object)new T()); // flagged: struct-equality
        }

        private void IndirectComparers<TBase, TComparer, TParent, T>()
            where TBase : IEqualityComparer<StructEqualityControl>
            where TComparer : TBase, new()
            where TParent : class
            where T : TParent, new()
        {
            TComparer local = new();
            _ = new HashSet<StructEqualityControl>(local);
            _ = new Dictionary<StructEqualityControl, int>(new TComparer());

            // TParent can be object and T can be a nullable value.
            object boxed = new T();
            _ = new HashSet<StructEqualityControl>((IEqualityComparer<StructEqualityControl>)boxed); // flagged: struct-equality
            _ = new HashSet<StructEqualityControl>((IEqualityComparer<StructEqualityControl>)(object)new T()); // flagged: struct-equality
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

        // Even a complete interface and both overrides can call ValueType directly.
        private readonly struct DelegatesToBase : IEquatable<DelegatesToBase>
        {
            public bool Equals(DelegatesToBase other)
            {
                return true;
            }

            public override bool Equals(object obj)
            {
                return base.Equals(obj); // flagged: struct-equality
            }

            public override int GetHashCode()
            {
                return base.GetHashCode(); // flagged: struct-equality
            }
        }

        private readonly struct KeyComparer : IEqualityComparer<StructEqualityControl>
        {
            public bool Equals(StructEqualityControl left, StructEqualityControl right)
            {
                return true;
            }

            public int GetHashCode(StructEqualityControl key)
            {
                return 0;
            }
        }

        private sealed class Custom : EqualityComparer<StructEqualityControl>
        {
            public Action Reset;

            public override bool Equals(StructEqualityControl left, StructEqualityControl right)
            {
                return true;
            }

            public override int GetHashCode(StructEqualityControl key)
            {
                return 0;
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
