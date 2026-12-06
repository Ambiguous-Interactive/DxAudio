namespace WallstopStudios.DxAudio.Tests.Editor.Controls
{
    using System;
    using NUnit.Framework;

    // Test files are in the default check's scope (run_checks.py). NUnit does not resolve there: a typed default in an assertion still fails, and an untyped one fails as unnamed.
    public sealed class StructDefaultsTestsControl
    {
        [Test]
        public void ATestMakesAStructWithNew()
        {
            TimeSpan span = default; // flagged: default
            Assert.That(span, Is.EqualTo(default(TimeSpan))); // flagged: default
            Assert.That(span, Is.EqualTo(default)); // flagged: unnamed-default
            (long Callback, long Drain) peaks = span.Ticks < 1L ? (1L, 2L) : default; // flagged: default
            Assert.That(peaks.Drain, Is.EqualTo(2L));

            // An assignment names the type that unresolved code hides: a primitive gets its literal and an enum keeps default. A nullable or object target, or a var, stays unnamed.
            double ratio;
            ratio = span.Ticks < 1L ? default : TestContext.CurrentContext.Random.NextDouble(); // flagged: default
            DayOfWeek day;
            day = span.Ticks < 1L ? default : TestContext.CurrentContext.Random.NextEnum<DayOfWeek>();
            double? maybe;
            maybe = span.Ticks < 1L ? default : TestContext.CurrentContext.Random.NextDouble(); // flagged: unnamed-default
            object boxed;
            boxed = span.Ticks < 1L ? default : TestContext.CurrentContext.Random.NextDouble(); // flagged: unnamed-default
            var (low, high) = TestContext.CurrentContext.Random.NextRange();
            low = default; // flagged: unnamed-default
            Assert.That(ratio + day + maybe + boxed + low + high, Is.Not.Null);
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
