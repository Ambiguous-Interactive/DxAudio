namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>Acoustic thresholds used to reject broken or unusable vibe candidates.</summary>
    [Serializable]
    public struct DspVibeQualityGate : IEquatable<DspVibeQualityGate>
    {
        /// <summary>Default quality gate: RMS in [-60, -1] dBFS, DC at most 0.01, peak at most 1.0, static crest floor 3 dB.</summary>
        public static DspVibeQualityGate Default => new(-60f, -1f, 0.01f, 1.0f, 3.0f, true);

        /// <summary>Whether all thresholds are finite and ordered.</summary>
        public bool IsValid =>
            AudioMath.IsFinite(MinimumRmsDecibels)
            && AudioMath.IsFinite(MaximumRmsDecibels)
            && MinimumRmsDecibels < MaximumRmsDecibels
            && AudioMath.IsFinite(MaximumDcOffset)
            && 0f <= MaximumDcOffset
            && AudioMath.IsFinite(MaximumPeak)
            && 0f < MaximumPeak
            && AudioMath.IsFinite(MinimumStaticCrestDecibels)
            && 0f <= MinimumStaticCrestDecibels;

        /// <summary>Lowest accepted RMS level in dBFS; anything quieter is rejected as silent.</summary>
        public float MinimumRmsDecibels;

        /// <summary>Highest accepted RMS level in dBFS; anything louder is rejected as over-loud.</summary>
        public float MaximumRmsDecibels;

        /// <summary>Maximum allowed absolute DC offset.</summary>
        public float MaximumDcOffset;

        /// <summary>Maximum allowed linear sample peak; anything higher is rejected as clipped.</summary>
        public float MaximumPeak;

        /// <summary>Minimum crest factor in decibels required when a signal shows no measurable T60 decay.</summary>
        public float MinimumStaticCrestDecibels;

        /// <summary>Whether to reject signals that have neither measurable T60 decay nor crest factor above <see cref="MinimumStaticCrestDecibels"/>.</summary>
        public bool RequireDecayOrCrest;

        public DspVibeQualityGate(
            float minimumRmsDecibels,
            float maximumRmsDecibels,
            float maximumDcOffset,
            float maximumPeak,
            float minimumStaticCrestDecibels,
            bool requireDecayOrCrest = true
        )
        {
            MinimumRmsDecibels = minimumRmsDecibels;
            MaximumRmsDecibels = maximumRmsDecibels;
            MaximumDcOffset = maximumDcOffset;
            MaximumPeak = maximumPeak;
            MinimumStaticCrestDecibels = minimumStaticCrestDecibels;
            RequireDecayOrCrest = requireDecayOrCrest;
        }

        public bool Equals(DspVibeQualityGate other)
        {
            return MinimumRmsDecibels.Equals(other.MinimumRmsDecibels)
                && MaximumRmsDecibels.Equals(other.MaximumRmsDecibels)
                && MaximumDcOffset.Equals(other.MaximumDcOffset)
                && MaximumPeak.Equals(other.MaximumPeak)
                && MinimumStaticCrestDecibels.Equals(other.MinimumStaticCrestDecibels)
                && RequireDecayOrCrest == other.RequireDecayOrCrest;
        }

        public override bool Equals(object obj)
        {
            return obj is DspVibeQualityGate other && Equals(other);
        }

        public override int GetHashCode()
        {
            DxAudioHashCode hash = new();
            hash.Add(MinimumRmsDecibels);
            hash.Add(MaximumRmsDecibels);
            hash.Add(MaximumDcOffset);
            hash.Add(MaximumPeak);
            hash.Add(MinimumStaticCrestDecibels);
            hash.Add(RequireDecayOrCrest);
            return hash.ToHashCode();
        }
    }
}
