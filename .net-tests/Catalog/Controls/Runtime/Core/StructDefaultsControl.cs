namespace WallstopStudios.DxAudio.Controls
{
    using System;
    using System.Collections.Generic;

    // Test data that nothing compiles or ships: run_checks.py checks that the source checks report each line marked "flagged: <rule>" for that rule, and no other.
    internal sealed class StructDefaultsControl<T, TStruct, TClass, TKey>
        where TStruct : struct
        where TClass : class
        where TKey : notnull
    {
        private const int Count = default; // flagged: default

        private T _value = default;
        private Length _length = default; // flagged: default
        private Mode _mode = default;

        internal static Length Optional(Length length = default) // flagged: default
        {
            return length;
        }

        internal static bool TryFind(int key, out Length length, out int index, out Mode mode)
        {
            length = default; // flagged: default
            index = default; // flagged: default
            mode = default;
            return false;
        }

        internal static Length Forms(bool flag, Length? maybe, Length other)
        {
            Length local = default; // flagged: default
            local = default(Length); // flagged: default
            local = flag ? default : other; // flagged: default
            local = maybe ?? default; // flagged: default
            local = Optional(default); // flagged: default
            TimeSpan time = default; // flagged: default
            KeyValuePair<int, Length> pair = default; // flagged: default
            (bool Active, float Left) tuple = default; // flagged: default
            return flag ? local : default; // flagged: default
        }

        internal static void Primitives()
        {
            bool flag = default; // flagged: default
            char letter = default; // flagged: default
            byte small = default; // flagged: default
            int count = default; // flagged: default
            uint bits = default; // flagged: default
            long ticks = default; // flagged: default
            ulong mask = default; // flagged: default
            float gain = default; // flagged: default
            double seconds = default; // flagged: default
            decimal price = default; // flagged: default
        }

        internal static void References()
        {
            int? nullable = default; // flagged: default
            Mode? unset = default; // flagged: default
            string name = default; // flagged: default
            object item = default(object); // flagged: default
            IDisposable owner = default; // flagged: default
            int[] samples = default; // flagged: default
            Action callback = default; // flagged: default
            TClass reference = default; // flagged: default
        }

        internal static void Kept()
        {
            Mode mode = default;
            mode = default(Mode);
            T value = default;
            TStruct structure = default;
            TKey key = default;
            Mode? set = Mode.On;
            Length made = new(1);
            int literal = 0;
            string text = "default";
            switch (literal)
            {
                case 1:
                    return;
                default:
                    return;
            }
        }

        internal static TBase Based<TBase>()
            where TBase : Exception
        {
            return default; // flagged: default
        }

        [System.ComponentModel.DefaultValue(default(int))] // flagged: default
        internal static Length Nested(bool flag)
        {
            Func<Length> make = () => default; // flagged: default
            int arm = flag switch
            {
                true => 1,
                _ => default, // flagged: default
            };
            string forgiven = default!; // flagged: default
            nint native = default; // flagged: default
            return Local();

            Length Local()
            {
                return default; // flagged: default
            }
        }

#if UNITY_EDITOR
        internal static Length Editor()
        {
            return default; // flagged: default
        }
#else
        internal static Length Plain()
        {
            return default; // flagged: default
        }
#endif

        internal enum Mode
        {
            [Obsolete("Unset default.", true)]
            Unknown = 0,
            On = 1,
        }

        internal readonly struct Length
        {
            public static Length Zero => default; // flagged: default

            public static readonly Length None = default; // flagged: default
            public static readonly Length Empty = new();

            public readonly int Value;

            public Length(int value)
            {
                Value = value;
            }
        }
    }
}
