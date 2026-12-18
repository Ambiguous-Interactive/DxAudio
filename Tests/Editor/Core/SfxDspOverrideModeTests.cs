namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System;
    using System.Reflection;
    using NUnit.Framework;

    public sealed class SfxDspOverrideModeTests
    {
        [Test]
        public void OverrideModesHaveExplicitNonZeroValuesAndObsoleteUnknownDefault()
        {
            Assert.That((int)SfxDspOverrideMode.UseCue, Is.EqualTo(1));
            Assert.That((int)SfxDspOverrideMode.ReplaceCue, Is.EqualTo(2));
            Assert.That((int)SfxDspOverrideMode.AppendAfterCue, Is.EqualTo(3));
            Assert.That((int)SfxDspOverrideMode.BypassCue, Is.EqualTo(4));

            SfxDspOverrideMode unset = default;
            Assert.That((int)unset, Is.Zero);
            Assert.That(Enum.GetName(typeof(SfxDspOverrideMode), unset), Is.EqualTo("Unknown"));

            FieldInfo unknownField = typeof(SfxDspOverrideMode).GetField("Unknown", BindingFlags.Public | BindingFlags.Static);
            Assert.That(unknownField != null, Is.True);
            ObsoleteAttribute obsolete = unknownField.GetCustomAttribute<ObsoleteAttribute>();
            Assert.That(obsolete != null, Is.True);
            Assert.That(obsolete.IsError, Is.True);

            Array values = Enum.GetValues(typeof(SfxDspOverrideMode));
            Assert.That(values.Length, Is.EqualTo(5));
        }
    }
}
