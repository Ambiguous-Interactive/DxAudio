namespace WallstopStudios.DxAudio.Tests
{
    using System;
    using NUnit.Framework;
    using AllocationCounter = WallstopStudios.DxAudio.Tests.Editor.AllocationCounter;

    /// <summary>
    /// The random foundation draws on the audio thread once a graph is prepared, so warmed draws must not move the
    /// managed heap (PLAN R1, design contract 4).
    /// </summary>
    public sealed class SfxRandomStreamAllocationTests
    {
        private const int Draws = 1_000_000;
        private const int WarmupDraws = 64;

        /// <summary>Warms every draw path, then reseeds, so the window measures from the first draw again.</summary>
        private static void AssertWarmedDrawsAllocateNothing(Action draw, Action reset, int draws, string what)
        {
            for (int warmup = 0; warmup < WarmupDraws; ++warmup)
            {
                draw();
            }

            reset();
            AllocationCounter.AssertNoAllocations(draw, draws, what);
        }

        [Test]
        public void AMillionStreamDrawsAllocateNothing()
        {
            SfxRandomStream stream = new(42UL);
            double sink = 0d;

            AssertWarmedDrawsAllocateNothing(() => sink += stream.NextDouble(), stream.Reset, Draws, "A stream draw");
        }

        [Test]
        public void AMillionStructDrawsAllocateNothing()
        {
            SfxXoshiro256StarStar generator = new(42UL);
            ulong sink = 0UL;

            AssertWarmedDrawsAllocateNothing(() => sink += generator.NextUInt64(), () => generator.Reset(), Draws, "A struct draw");
        }

        [Test]
        public void DistributedDrawsThroughBothInterfacesAllocateNothing()
        {
            SfxRandomStream stream = new(7UL);
            ISfxRandom plain = stream;
            double sink = 0d;
            Action draw = () =>
            {
                sink += stream.NextFloat(-1f, 1f);
                sink += stream.NextBoolSparing(0.3d) ? 1d : 0d;
                sink += stream.NextExponential(2d);
                sink += stream.NextGaussian(0d, 1d);
                sink += plain.NextDouble();
            };

            AssertWarmedDrawsAllocateNothing(draw, stream.Reset, 200_000, "A distributed draw through both interfaces");
        }
    }
}
