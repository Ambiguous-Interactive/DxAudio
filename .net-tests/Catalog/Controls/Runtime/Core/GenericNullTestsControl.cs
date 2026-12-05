namespace WallstopStudios.DxAudio.Controls
{
    using System;

    // The generic null-test check must report each line that ends in "flagged" and no other line (run_checks.py).
    internal sealed class GenericNullTestsControl<T>
    {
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

        internal static bool Allowed<TClass, TException, TStruct>(TClass a, TException b, TStruct? c, object d)
            where TClass : class
            where TException : Exception
            where TStruct : struct
        {
            return a == null || b == null || c == null || d is null;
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

        internal bool Forms(T key)
        {
            bool result = key == null; // flagged
            result |= null != key; // flagged
            result |= (key) == (null); // flagged
            result |= key is null; // flagged
            result |= key is not null; // flagged
            result |= _value == null; // flagged
            switch (key)
            {
                case null: // flagged
                    return result;
                default:
                    return !result;
            }
        }

        internal bool Guards(T key, T other, bool ready)
        {
            bool result = TypeTraits<T>.CanBeNull && key == null;
            result |= TypeTraits<T>.CanBeNull && (key == null || other is null);
            result |= ready && (TypeTraits<T>.CanBeNull) && !(key != null);
            result |= !TypeTraits<T>.CanBeNull && key == null; // flagged
            result |= TypeTraits<T>.CanBeNull || key == null; // flagged
            result |= key == null && TypeTraits<T>.CanBeNull; // flagged
            result |= TypeTraits<T>.IsReferenceType && key == null; // flagged
            return result;
        }

        internal bool OtherParameter<TOther>(T key)
        {
            return TypeTraits<TOther>.CanBeNull && key == null; // flagged
        }
    }
}
