namespace WallstopStudios.DxAudio.Controls
{
    using System;
    using System.Collections.Generic;

    // Test data that nothing compiles or ships: run_checks.py checks that the source checks report each line marked "flagged: <rule>" for that rule, and no other.
    internal sealed class GenericNullTestsControl<T>
    {
        private const string NoName = null;

        private readonly T _value;

        internal GenericNullTestsControl(T value)
        {
            _value = value;
        }

        internal static bool Interface<TKey>(TKey key)
            where TKey : IEquatable<TKey>
        {
            return key == null; // flagged: null-test
        }

        internal static bool UnresolvedInterface<TMessage>(TMessage message)
            where TMessage : IBroadcastMessage
        {
            return message == null; // flagged: null-test
        }

        internal static bool SameNameAsAUnityClass<TComponent>(TComponent component)
            where TComponent : Vendor.Component
        {
            return component == null; // flagged: null-test
        }

        internal static bool NotNull<TKey>(TKey key)
            where TKey : notnull
        {
            return key is null; // flagged: null-test
        }

        internal static bool Derived<TClass, TDerived>(TDerived key)
            where TClass : class
            where TDerived : TClass
        {
            return key is null; // flagged: null-test
        }

        internal static bool Allowed<TClass, TException, TStruct, TComponent, TBase, TDerived>(TClass a, TException b, TStruct? c, object d, TComponent e, TDerived f)
            where TClass : class
            where TException : Exception
            where TStruct : struct
            where TComponent : UnityEngine.Component
            where TBase : UnityEngine.Object
            where TDerived : TBase
        {
            return a == null || ReferenceEquals(a, null) || b == null || c == null || d is null || e == null || f is null; // flagged: WUH003
        }

        internal static bool UnityClasses<TBehaviour, TScript, TTransform, TGroup>(TBehaviour a, TScript b, TTransform c, TGroup d)
            where TBehaviour : UnityEngine.Behaviour
            where TScript : UnityEngine.MonoBehaviour
            where TTransform : UnityEngine.Transform
            where TGroup : UnityEngine.Audio.AudioMixerGroup
        {
            return a == null || b == null || c == null || d == null;
        }

#if UNITY_WEBGL && !UNITY_EDITOR
        internal static bool Web(T key)
        {
            return key == null; // flagged: null-test
        }
#elif UNITY_EDITOR
        internal static bool Editor(T key)
        {
            return key == null; // flagged: null-test
        }
#else
        internal static bool Plain(T key)
        {
            return key == null; // flagged: null-test
        }
#endif

#if UNITY_IOS // flagged: branch
        internal static bool Unseen(T key)
        {
            return key == null;
        }
#endif

        internal bool Forms(T key, KeyValuePair<T, int> pair, object item)
        {
            bool result = key == null; // flagged: null-test
            result = result || null != key; // flagged: null-test
            result = result || (key) == (null); // flagged: null-test
            result = result || (object)key == null; // flagged: null-test
            result = result || (T)item == null; // flagged: null-test
            result = result || (key as object) == null; // flagged: null-test
            result = result || key is null; // flagged: null-test
            result = result || key is not null; // flagged: null-test
            result = result || key is NoName; // flagged: null-test
            result = result || key is not NoName; // flagged: null-test
            result = result || (object)key is null; // flagged: null-test
            result = result || key is { }; // flagged: null-test
            result = result || key is not { }; // flagged: null-test
            result = result || key is object; // flagged: null-test
            result = result || key is object boxed; // flagged: null-test
            result = result || key is not object; // flagged: null-test
            result = result || pair is { Key: null }; // flagged: null-test
            result = result || ReferenceEquals(key, null); // flagged: null-test
            result = result || ReferenceEquals(key, (object)null); // flagged: null-test
            result = result || Equals(null, key); // flagged: null-test
            result = result || ReferenceEquals(key, null as object); // flagged: null-test
            result = result || ReferenceEquals(key, default(object)); // flagged: null-test, default
            result = result || ReferenceEquals(key, (object)(int?)null); // flagged: null-test
            result = result || Equals(key, default); // flagged: null-test, default
            result = result || _value == null; // flagged: null-test
            switch (key)
            {
                case null: // flagged: null-test
                    return result;
                default:
                    return !result;
            }
        }

        internal int Arms(T key)
        {
            int result = key switch
            {
                null => 0, // flagged: null-test
                _ => 1,
            };
            result += (object)key switch
            {
                { } => 0, // flagged: null-test
                _ => 1,
            };
            switch (key)
            {
                case NoName: // flagged: null-test
                    result += 2;
                    break;
            }

            switch ((object)key)
            {
                case { }: // flagged: null-test
                    return result;
                case null: // flagged: null-test
                    return -result;
            }

            return result;
        }

        internal bool Guards(T key, T other, bool ready, KeyValuePair<T, int> pair)
        {
            bool result = TypeTraits<T>.CanBeNull && key == null;
            result = result || TypeTraits<T>.CanBeNull && (key == null || other is null);
            result = result || ready && (TypeTraits<T>.CanBeNull) && !(key != null);
            result = result || (ready && TypeTraits<T>.CanBeNull) && key is { };
            result = result || TypeTraits<T>.CanBeNull && pair is { Key: null };
            result = result || TypeTraits<T>.CanBeNull && (key, other) is (null, _);
            result = result || TypeTraits<T>.CanBeNull && ReferenceEquals(key, null as object);
            result = result || !TypeTraits<T>.CanBeNull && key == null; // flagged: null-test
            result = result || TypeTraits<T>.CanBeNull || key == null; // flagged: null-test
            result = result || key == null && TypeTraits<T>.CanBeNull; // flagged: null-test
            result = result || key == null && TypeTraits<T>.CanBeNull && ready; // flagged: null-test
            result = result || TypeTraits<T>.IsReferenceType && key == null; // flagged: null-test
            result = result || TypeTraits<T>.IsReferenceType && pair is { Key: null }; // flagged: null-test
            return result;
        }

        internal bool OtherParameter<TOther>(T key)
        {
            return TypeTraits<TOther>.CanBeNull && key == null; // flagged: null-test
        }

        internal bool UserConversion(T key)
        {
            bool result = ReferenceEquals(key, (Sentinel)(string)null);
            result = result || ReferenceEquals(key, (Sentinel)null); // flagged: null-test
            return result;
        }

        private sealed class Sentinel
        {
            public static explicit operator Sentinel(string value)
            {
                return new Sentinel();
            }
        }
    }
}
