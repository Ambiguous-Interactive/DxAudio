namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System;
    using NUnit.Framework;
    using WallstopStudios.DxAudio.Integration;
    using WallstopStudios.UnityHelpers.Core.Random;

    public sealed class UnityHelpersRandomStreamTests
    {
        [Test]
        public void BothRandomInterfacesUseTheSuppliedGeneratorsCurrentPosition()
        {
            IRandom random = new PcgRandom(42L);
            _ = random.NextDouble();
            IRandom expected = random.Copy();
            IRandom callerPosition = random.Copy();
            UnityHelpersRandomStream adapter = new(random, 42UL);
            ISfxRandom cueRandom = adapter;
            ISfxRandomStream stream = adapter;

            Assert.That(stream.Seed, Is.EqualTo(42UL));
            Assert.That(cueRandom.NextDouble(), Is.EqualTo(expected.NextDouble()));
            Assert.That(stream.NextDouble(), Is.EqualTo(expected.NextDouble()));
            Assert.That(random.NextDouble(), Is.EqualTo(callerPosition.NextDouble()));
        }

        [Test]
        public void CheckpointsReplayUniformsAndPendingGaussianDraws()
        {
            IRandom random = new Xoshiro256StarStar(1UL, 2UL, 3UL, 4UL);
            ISfxRandomStream stream = new UnityHelpersRandomStream(random, 42UL);

            _ = stream.NextGaussian(0d, 1d);
            RandomStreamState saved = stream.Capture();
            RandomStreamState samePosition = stream.Capture();
            Assert.That(saved, Is.EqualTo(samePosition));
            Assert.That(saved.GetHashCode(), Is.EqualTo(samePosition.GetHashCode()));
            double expectedGaussian = stream.NextGaussian(10d, 2d);
            double expectedUniform = stream.NextDouble();

            for (int pass = 0; pass < 2; ++pass)
            {
                stream.Restore(saved);
                Assert.That(stream.Capture().SpareGaussian, Is.EqualTo(saved.SpareGaussian));
                Assert.That(stream.NextGaussian(10d, 2d), Is.EqualTo(expectedGaussian));
                Assert.That(stream.NextDouble(), Is.EqualTo(expectedUniform));
            }
        }

        [Test]
        public void TheAdapterRejectsGeneratorsThatShareUnitysGlobalRandomState()
        {
            IRandom shared = new UnityRandom();

            Assert.That(() => new UnityHelpersRandomStream(shared, 42UL), Throws.TypeOf<ArgumentException>().With.Property("ParamName").EqualTo("random"));
        }

        [Test]
        public void InvalidInputsAndEndpointProbabilitiesSpendNoDraw()
        {
            ISfxRandomStream stream = new UnityHelpersRandomStream(new PcgRandom(42L), 42UL);
            RandomStreamState saved = stream.Capture();

            Assert.That(stream.NextFloat(2f, -2f), Is.EqualTo(2f));
            Assert.That(stream.NextBoolSparing(0d), Is.False);
            Assert.That(stream.NextBoolSparing(1d), Is.True);
            Assert.That(stream.NextBoolSparing(double.NaN), Is.False);
            Assert.That(stream.NextExponential(0d), Is.NaN);
            Assert.That(stream.NextGaussian(2d, double.PositiveInfinity), Is.EqualTo(2d));
            Assert.That(stream.Capture(), Is.EqualTo(saved));
        }

        [Test]
        public void ForksUseTheCurrentPositionAndLeaveTheParentUnchanged()
        {
            ISfxRandomStream stream = new UnityHelpersRandomStream(new PcgRandom(42L), 42UL);
            _ = stream.NextGaussian(0d, 1d);
            RandomStreamState saved = stream.Capture();
            ISfxRandomStream first = stream.Fork();
            ISfxRandomStream second = stream.Fork();

            Assert.That(stream.Capture(), Is.EqualTo(saved));
            Assert.That(first.Seed, Is.EqualTo(second.Seed));
            Assert.That(first.NextDouble(), Is.EqualTo(second.NextDouble()));
            _ = stream.NextGaussian(0d, 1d);
            Assert.That(stream.Fork().Seed, Is.Not.EqualTo(first.Seed));
            _ = stream.NextDouble();
            Assert.That(first.NextDouble(), Is.EqualTo(second.NextDouble()));
        }

        [Test]
        public void RestoreIgnoresNativeAndIncompatibleCheckpoints()
        {
            ISfxRandomStream stream = new UnityHelpersRandomStream(new PcgRandom(42L), 42UL);
            RandomStreamState saved = stream.Capture();
            ISfxRandomStream native = new SfxRandomStream(42UL);
            RandomStreamState nativePosition = native.Capture();
            ISfxRandomStream other = new UnityHelpersRandomStream(new Xoshiro256StarStar(1UL, 2UL, 3UL, 4UL), 42UL);

            stream.Restore(nativePosition);
            stream.Restore(other.Capture());
            stream.Restore(new RandomStreamState());
            native.Restore(saved);

            Assert.That(stream.Capture(), Is.EqualTo(saved));
            Assert.That(native.Capture(), Is.EqualTo(nativePosition));
        }
    }
}
