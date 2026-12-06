namespace WallstopStudios.DxAudio.Tests.Editor.Controls
{
    using System;
    using NUnit.Framework;

    // NUnit does not resolve in the source checks: a typed default in an assertion still fails, and an untyped one fails as unnamed.
    public sealed class StructDefaultsTestsControl
    {
        // A type parameter keeps default only when the default itself names it.
        private static T Pick<T>(bool first)
        {
            T value;
            value = first ? default : TestContext.CurrentContext.Random.NextValue<T>(); // flagged: unnamed-default
            value = first ? default(T) : value;
            return value;
        }

        // A type parameter constrained to a struct is a value type, but not a struct the check can name.
        private static TStruct PickStruct<TStruct>(bool first)
            where TStruct : struct
        {
            TStruct value;
            value = first ? default : TestContext.CurrentContext.Random.NextValue<TStruct>(); // flagged: unnamed-default
            value = first ? default(TStruct) : value;
            return value;
        }

        [Test]
        public void ATestMakesAStructWithNew()
        {
            TimeSpan span = default; // flagged: default
            Assert.That(span, Is.EqualTo(default(TimeSpan))); // flagged: default
            Assert.That(span, Is.EqualTo(default)); // flagged: unnamed-default
            (long Callback, long Drain) peaks = span.Ticks < 1L ? (1L, 2L) : default; // flagged: default
            Assert.That(peaks.Drain, Is.EqualTo(2L));

            // An assignment names, for the finding, the struct that unresolved code hides: a primitive gets its literal. Any other target stays unnamed, so it never keeps a default.
            double ratio;
            ratio = span.Ticks < 1L ? default : TestContext.CurrentContext.Random.NextDouble(); // flagged: default
            DayOfWeek day;
            day = span.Ticks < 1L ? default : TestContext.CurrentContext.Random.NextEnum<DayOfWeek>(); // flagged: unnamed-default
            day = span.Ticks < 1L ? default(DayOfWeek) : day;
            double? maybe;
            maybe = span.Ticks < 1L ? default : TestContext.CurrentContext.Random.NextDouble(); // flagged: unnamed-default
            object boxed;
            boxed = span.Ticks < 1L ? default : TestContext.CurrentContext.Random.NextDouble(); // flagged: unnamed-default
            IComparable order;
            order = span.Ticks < 1L ? default : TestContext.CurrentContext.Random.NextDouble(); // flagged: unnamed-default
            ValueType value;
            value = span.Ticks < 1L ? default : TestContext.CurrentContext.Random.NextDouble(); // flagged: unnamed-default
            var (low, high) = TestContext.CurrentContext.Random.NextRange();
            low = default; // flagged: unnamed-default
            var (first, last) = span.Ticks < 1L ? default : TestContext.CurrentContext.Random.NextRange(); // flagged: unnamed-default
            Assert.That(ratio + day + maybe + boxed + order + value + low + high + first + last, Is.Not.Null);
        }

#if DEBUG && !UNITY_5_3_OR_NEWER
        private static TimeSpan DebugOnly()
        {
            return default; // flagged: default
        }
#endif

#if UNITY_EDITOR_WIN
        private static TimeSpan WindowsOnly()
        {
            return default; // flagged: default
        }
#endif
    }
}
