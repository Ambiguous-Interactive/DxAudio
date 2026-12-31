namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System.Reflection;
    using NUnit.Framework;

    public sealed class MusicPlayOptionsTests
    {
        [Test]
        public void DefaultAndNewOptionsLeaveAllOverridesUnset()
        {
            MusicPlayOptions fromDefault = MusicPlayOptions.Default;
            MusicPlayOptions fromNew = new();

            Assert.That(fromDefault, Is.EqualTo(fromNew));
            Assert.That(fromDefault.FadeInSeconds.HasValue, Is.False);
            Assert.That(fromDefault.FadeInEase.HasValue, Is.False);
            Assert.That(fromDefault.FadeOutSeconds.HasValue, Is.False);
            Assert.That(fromDefault.FadeOutEase.HasValue, Is.False);
            Assert.That(fromDefault.StartTimeSeconds.HasValue, Is.False);
        }

        [Test]
        public void ResolveFallsBackWhenUnsetAndAppliesExplicitOverrides()
        {
            MusicPlayOptions unset = MusicPlayOptions.Default;
            Assert.That(unset.ResolveFadeInSeconds(1.5f), Is.EqualTo(1.5f));
            Assert.That(unset.ResolveFadeInEase(MusicEase.OutSine), Is.EqualTo(MusicEase.OutSine));
            Assert.That(unset.ResolveFadeOutSeconds(1.2f), Is.EqualTo(1.2f));
            Assert.That(unset.ResolveFadeOutEase(MusicEase.InOutSine), Is.EqualTo(MusicEase.InOutSine));
            Assert.That(unset.ResolveStartTimeSeconds(0.4f), Is.EqualTo(0.4f));

            MusicPlayOptions hardCut = MusicPlayOptions
                .Default.WithFadeInSeconds(0f)
                .WithFadeInEase(MusicEase.InCubic)
                .WithFadeOutSeconds(0f)
                .WithFadeOutEase(MusicEase.OutQuad)
                .WithStartTimeSeconds(0f);

            Assert.That(hardCut.ResolveFadeInSeconds(1.5f), Is.Zero);
            Assert.That(hardCut.ResolveFadeInEase(MusicEase.OutSine), Is.EqualTo(MusicEase.InCubic));
            Assert.That(hardCut.ResolveFadeOutSeconds(1.2f), Is.Zero);
            Assert.That(hardCut.ResolveFadeOutEase(MusicEase.InOutSine), Is.EqualTo(MusicEase.OutQuad));
            Assert.That(hardCut.ResolveStartTimeSeconds(0.4f), Is.Zero);

            MusicPlayOptions slow = MusicPlayOptions.Default.WithFadeInSeconds(3.25f).WithFadeOutSeconds(2.5f).WithStartTimeSeconds(12.5f);
            Assert.That(slow.ResolveFadeInSeconds(1.5f), Is.EqualTo(3.25f));
            Assert.That(slow.ResolveFadeOutSeconds(1.2f), Is.EqualTo(2.5f));
            Assert.That(slow.ResolveStartTimeSeconds(0.4f), Is.EqualTo(12.5f));
        }

        [TestCase(-1f)]
        [TestCase(0f)]
        [TestCase(float.NaN)]
        [TestCase(float.PositiveInfinity)]
        [TestCase(float.NegativeInfinity)]
        public void ResolveSanitizesNonPositiveAndNonFiniteDurationsToZero(float raw)
        {
            MusicPlayOptions options = new MusicPlayOptions
            {
                FadeInSeconds = raw,
                FadeOutSeconds = raw,
                StartTimeSeconds = raw,
            };

            Assert.That(options.ResolveFadeInSeconds(2f), Is.Zero);
            Assert.That(options.ResolveFadeOutSeconds(2f), Is.Zero);
            Assert.That(options.ResolveStartTimeSeconds(2f), Is.Zero);

            MusicPlayOptions unset = MusicPlayOptions.Default;
            Assert.That(unset.ResolveFadeInSeconds(raw), Is.Zero);
            Assert.That(unset.ResolveFadeOutSeconds(raw), Is.Zero);
            Assert.That(unset.ResolveStartTimeSeconds(raw), Is.Zero);
        }

        [TestCase(0)]
        [TestCase(-1)]
        [TestCase(99)]
        public void ResolveSanitizesUnknownEaseToLinear(int rawEase)
        {
            MusicEase unknown = (MusicEase)rawEase;
            MusicPlayOptions options = MusicPlayOptions.Default.WithFadeInEase(unknown).WithFadeOutEase(unknown);

            Assert.That(options.ResolveFadeInEase(MusicEase.OutCubic), Is.EqualTo(MusicEase.Linear));
            Assert.That(options.ResolveFadeOutEase(MusicEase.InOutQuad), Is.EqualTo(MusicEase.Linear));
            Assert.That(MusicPlayOptions.Default.ResolveFadeInEase(unknown), Is.EqualTo(MusicEase.Linear));
            Assert.That(MusicPlayOptions.Default.ResolveFadeOutEase(unknown), Is.EqualTo(MusicEase.Linear));
        }

        [Test]
        public void FluentWithBuildersCanClearOverridesBackToUnsetWithoutMutatingSource()
        {
            MusicPlayOptions configured = MusicPlayOptions
                .Default.WithFadeInSeconds(0.5f)
                .WithFadeInEase(MusicEase.OutQuad)
                .WithFadeOutSeconds(0.25f)
                .WithFadeOutEase(MusicEase.InSine)
                .WithStartTimeSeconds(4f);

            MusicPlayOptions cleared = configured.WithFadeInSeconds(null).WithFadeInEase(null).WithFadeOutSeconds(null).WithFadeOutEase(null).WithStartTimeSeconds(null);

            Assert.That(cleared, Is.EqualTo(MusicPlayOptions.Default));
            Assert.That(configured.FadeInSeconds, Is.EqualTo(0.5f));
            Assert.That(configured.FadeInEase, Is.EqualTo(MusicEase.OutQuad));
            Assert.That(configured.FadeOutSeconds, Is.EqualTo(0.25f));
            Assert.That(configured.FadeOutEase, Is.EqualTo(MusicEase.InSine));
            Assert.That(configured.StartTimeSeconds, Is.EqualTo(4f));
        }

        [Test]
        public void HasNoImplicitConversions()
        {
            MethodInfo[] methods = typeof(MusicPlayOptions).GetMethods(BindingFlags.Public | BindingFlags.Static);
            foreach (MethodInfo method in methods)
            {
                Assert.That(method.Name, Is.Not.EqualTo("op_Implicit"));
            }
        }
    }
}
