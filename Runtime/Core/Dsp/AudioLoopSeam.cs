namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>
    /// Loop-boundary continuity summary comparing the wrap-around step against ordinary sample-to-sample steps.
    /// </summary>
    public readonly struct AudioLoopSeam : IEquatable<AudioLoopSeam>
    {
        /// <summary>Absolute sample jump across the loop boundary, <c>|x[last] - x[first]|</c>.</summary>
        public readonly float SeamStep;

        /// <summary>99th percentile of ordinary interior steps <c>|x[i] - x[i - 1]|</c>.</summary>
        public readonly float Percentile99Step;

        /// <summary>Largest interior step <c>|x[i] - x[i - 1]|</c> observed in the channel.</summary>
        public readonly float MaxOrdinaryStep;

        /// <summary>Ratio of <see cref="SeamStep"/> to <see cref="Percentile99Step"/>; zero when both are zero.</summary>
        public readonly float Ratio;

        public AudioLoopSeam(float seamStep, float percentile99Step, float maxOrdinaryStep, float ratio)
        {
            SeamStep = seamStep;
            Percentile99Step = percentile99Step;
            MaxOrdinaryStep = maxOrdinaryStep;
            Ratio = ratio;
        }

        public bool Equals(AudioLoopSeam other)
        {
            return SeamStep.Equals(other.SeamStep) && Percentile99Step.Equals(other.Percentile99Step) && MaxOrdinaryStep.Equals(other.MaxOrdinaryStep) && Ratio.Equals(other.Ratio);
        }

        public override bool Equals(object other)
        {
            return other is AudioLoopSeam seam && Equals(seam);
        }

        public override int GetHashCode()
        {
            DxAudioHashCode hash = new();
            hash.Add(SeamStep);
            hash.Add(Percentile99Step);
            hash.Add(MaxOrdinaryStep);
            hash.Add(Ratio);
            return hash.ToHashCode();
        }
    }
}
