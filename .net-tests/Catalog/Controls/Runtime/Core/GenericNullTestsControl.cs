namespace WallstopStudios.DxAudio.Controls
{
    using System;
    using System.Collections.Generic;

    // Test data that nothing compiles or ships: run_checks.py checks that the check reports each line ending in "flagged" and no other.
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
            return key == null; // flagged
        }

        internal static bool UnresolvedInterface<TMessage>(TMessage message)
            where TMessage : IBroadcastMessage
        {
            return message == null; // flagged
        }

        internal static bool SameNameAsAUnityClass<TComponent>(TComponent component)
            where TComponent : Vendor.Component
        {
            return component == null; // flagged
        }

        internal static bool NotNull<TKey>(TKey key)
            where TKey : notnull
        {
            return key is null; // flagged
        }

        internal static bool Derived<TClass, TDerived>(TDerived key)
            where TClass : class
            where TDerived : TClass
        {
            return key is null; // flagged
        }

        internal static bool Allowed<TClass, TException, TStruct, TComponent, TBase, TDerived>(TClass a, TException b, TStruct? c, object d, TComponent e, TDerived f)
            where TClass : class
            where TException : Exception
            where TStruct : struct
            where TComponent : UnityEngine.Component
            where TBase : UnityEngine.Object
            where TDerived : TBase
        {
            return a == null || ReferenceEquals(a, null) || b == null || c == null || d is null || e == null || f is null;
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
            return key == null; // flagged
        }
#elif UNITY_EDITOR
        internal static bool Editor(T key)
        {
            return key == null; // flagged
        }
#else
        internal static bool Plain(T key)
        {
            return key == null; // flagged
        }
#endif

#if UNITY_IOS // flagged
        internal static bool Unseen(T key)
        {
            return key == null;
        }
#endif

        internal bool Forms(T key, KeyValuePair<T, int> pair, object item)
        {
            bool result = key == null; // flagged
            result |= null != key; // flagged
            result |= (key) == (null); // flagged
            result |= (object)key == null; // flagged
            result |= (T)item == null; // flagged
            result |= (key as object) == null; // flagged
            result |= key is null; // flagged
            result |= key is not null; // flagged
            result |= key is NoName; // flagged
            result |= key is not NoName; // flagged
            result |= (object)key is null; // flagged
            result |= key is { }; // flagged
            result |= key is not { }; // flagged
            result |= key is object; // flagged
            result |= key is object boxed; // flagged
            result |= key is not object; // flagged
            result |= pair is { Key: null }; // flagged
            result |= ReferenceEquals(key, null); // flagged
            result |= ReferenceEquals(key, (object)null); // flagged
            result |= Equals(null, key); // flagged
            result |= ReferenceEquals(key, null as object); // flagged
            result |= ReferenceEquals(key, default(object)); // flagged
            result |= ReferenceEquals(key, (object)(int?)null); // flagged
            result |= Equals(key, default); // flagged
            result |= _value == null; // flagged
            switch (key)
            {
                case null: // flagged
                    return result;
                default:
                    return !result;
            }
        }

        internal int Arms(T key)
        {
            int result = key switch
            {
                null => 0, // flagged
                _ => 1,
            };
            result += (object)key switch
            {
                { } => 0, // flagged
                _ => 1,
            };
            switch (key)
            {
                case NoName: // flagged
                    result += 2;
                    break;
            }

            switch ((object)key)
            {
                case { }: // flagged
                    return result;
                case null: // flagged
                    return -result;
            }

            return result;
        }

        internal bool Guards(T key, T other, bool ready, KeyValuePair<T, int> pair)
        {
            bool result = TypeTraits<T>.CanBeNull && key == null;
            result |= TypeTraits<T>.CanBeNull && (key == null || other is null);
            result |= ready && (TypeTraits<T>.CanBeNull) && !(key != null);
            result |= (ready && TypeTraits<T>.CanBeNull) && key is { };
            result |= TypeTraits<T>.CanBeNull && pair is { Key: null };
            result |= TypeTraits<T>.CanBeNull && (key, other) is (null, _);
            result |= TypeTraits<T>.CanBeNull && ReferenceEquals(key, null as object);
            result |= !TypeTraits<T>.CanBeNull && key == null; // flagged
            result |= TypeTraits<T>.CanBeNull || key == null; // flagged
            result |= key == null && TypeTraits<T>.CanBeNull; // flagged
            result |= key == null && TypeTraits<T>.CanBeNull && ready; // flagged
            result |= TypeTraits<T>.IsReferenceType && key == null; // flagged
            result |= TypeTraits<T>.IsReferenceType && pair is { Key: null }; // flagged
            return result;
        }

        internal bool OtherParameter<TOther>(T key)
        {
            return TypeTraits<TOther>.CanBeNull && key == null; // flagged
        }

        internal bool UserConversion(T key)
        {
            bool result = ReferenceEquals(key, (Sentinel)(string)null);
            result |= ReferenceEquals(key, (Sentinel)null); // flagged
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
