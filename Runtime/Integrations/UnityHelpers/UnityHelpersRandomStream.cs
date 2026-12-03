namespace WallstopStudios.DxAudio.Integration
{
    using System;
    using System.Collections.Generic;
    using WallstopStudios.UnityHelpers.Core.Random;

    /// <summary>Adapts a Unity Helpers generator for cue selection and main-thread procedural audio.</summary>
    public sealed class UnityHelpersRandomStream : ISfxRandomStream, ISfxRandom
    {
        public ulong Seed { get; }

        private IRandom _random;
        private double _spareGaussian = double.NaN;

        /// <summary>Copies the supplied generator at its current position. The seed describes its origin.</summary>
        /// <exception cref="ArgumentNullException">The generator is null.</exception>
        /// <exception cref="ArgumentException"><paramref name="random"/> is a <see cref="UnityRandom"/>.</exception>
        public UnityHelpersRandomStream(IRandom random, ulong seed)
        {
            if (random == null)
            {
                throw new ArgumentNullException(nameof(random));
            }

            if (random is UnityRandom)
            {
                throw new ArgumentException("Use a generator with independent state, such as PcgRandom.", nameof(random));
            }

            _random = random.Copy();
            Seed = seed;
        }

        private static ulong DoubleBits(double value)
        {
            return unchecked((ulong)BitConverter.DoubleToInt64Bits(value + 0d));
        }

        public double NextDouble()
        {
            return _random.NextDouble();
        }

        public float NextFloat(float min, float max)
        {
            return SfxRandomMath.NextFloat(this, min, max);
        }

        public bool NextBoolSparing(double probability)
        {
            return SfxRandomMath.NextBoolSparing(this, probability);
        }

        public double NextExponential(double rate)
        {
            return SfxRandomMath.NextExponential(this, rate);
        }

        public double NextGaussian(double mean, double standardDeviation)
        {
            return SfxRandomMath.NextGaussian(this, mean, standardDeviation, ref _spareGaussian);
        }

        /// <summary>Derives an independent DxAudio stream from the generator position and the Gaussian spare.</summary>
        public ISfxRandomStream Fork()
        {
            RandomState state = _random.InternalState;
            ulong hash = SfxRandomSeeds.Derive(SfxRandomSeeds.Fnv1a64(_random.GetType().FullName), state.State1, state.State2);
            hash = SfxRandomSeeds.Fold(hash, ((ulong)state.BitBuffer << 32) | (uint)state.BitCount);
            hash = SfxRandomSeeds.Fold(hash, ((ulong)state.ByteBuffer << 32) | (uint)state.ByteCount);
            hash = SfxRandomSeeds.Fold(hash, DoubleBits(state.Gaussian ?? double.NaN));
            hash = SfxRandomSeeds.Fold(hash, DoubleBits(_spareGaussian));
            IReadOnlyList<byte> payload = state.PayloadBytes;
            if (payload != null)
            {
                for (int index = 0; index < payload.Count; ++index)
                {
                    hash = SfxRandomSeeds.Fold(hash, payload[index]);
                }
            }

            return new SfxRandomStream(hash);
        }

        public RandomStreamState Capture()
        {
            return new RandomStreamState(new Checkpoint(_random.Copy()), _spareGaussian);
        }

        public void Restore(in RandomStreamState state)
        {
            if (state.AdapterPosition is Checkpoint checkpoint && checkpoint.Random.GetType() == _random.GetType())
            {
                _random = checkpoint.Random.Copy();
                _spareGaussian = state.SpareGaussian;
            }
        }

        private sealed class Checkpoint
        {
            internal readonly IRandom Random;

            internal Checkpoint(IRandom random)
            {
                Random = random;
            }

            public override bool Equals(object obj)
            {
                return obj is Checkpoint other && Random.GetType() == other.Random.GetType() && Random.InternalState.Equals(other.Random.InternalState);
            }

            public override int GetHashCode()
            {
                return Random.InternalState.GetHashCode();
            }
        }
    }
}
