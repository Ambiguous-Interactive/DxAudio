namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>
    /// A captured <see cref="ISfxRandomStream"/> position. Native streams use the four xoshiro256** words.
    /// Adapters can store their own position. The spare Gaussian is NaN when none is stored.
    /// </summary>
    public readonly struct RandomStreamState : IEquatable<RandomStreamState>
    {
        public readonly ulong S0;
        public readonly ulong S1;
        public readonly ulong S2;
        public readonly ulong S3;

        /// <summary>The stored spare standard normal, or NaN when none is stored.</summary>
        public readonly double SpareGaussian;

        internal readonly object AdapterPosition;

        public RandomStreamState(ulong s0, ulong s1, ulong s2, ulong s3, double spareGaussian)
        {
            S0 = s0;
            S1 = s1;
            S2 = s2;
            S3 = s3;
            SpareGaussian = spareGaussian;
            AdapterPosition = null;
        }

        internal RandomStreamState(object adapterPosition, double spareGaussian)
            : this(0UL, 0UL, 0UL, 0UL, spareGaussian)
        {
            AdapterPosition = adapterPosition;
        }

        public bool Equals(RandomStreamState other)
        {
            return S0 == other.S0
                && S1 == other.S1
                && S2 == other.S2
                && S3 == other.S3
                && SpareGaussian.Equals(other.SpareGaussian)
                && Equals(AdapterPosition, other.AdapterPosition);
        }

        public override bool Equals(object other)
        {
            return other is RandomStreamState state && Equals(state);
        }

        public override int GetHashCode()
        {
            DxAudioHashCode hash = new();
            hash.Add(S0);
            hash.Add(S1);
            hash.Add(S2);
            hash.Add(S3);
            hash.Add(SpareGaussian);
            hash.Add(AdapterPosition);
            return hash.ToHashCode();
        }
    }
}
