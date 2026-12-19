namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>Acoustic features measured by <see cref="AudioMeasure"/> for one rendered vibe candidate.</summary>
    public readonly struct DspVibeFeatures : IEquatable<DspVibeFeatures>
    {
        /// <summary>Time-domain level, peak, DC offset, crest factor, and non-finite summary.</summary>
        public readonly AudioLevelSummary Level;

        /// <summary>Spectral centroid in hertz when <see cref="HasSpectralCentroid"/> is true; otherwise zero.</summary>
        public readonly float SpectralCentroidHz;

        /// <summary>Whether spectral centroid measurement succeeded.</summary>
        public readonly bool HasSpectralCentroid;

        /// <summary>Spectral flatness in [0, 1] when <see cref="HasSpectralFlatness"/> is true; otherwise zero.</summary>
        public readonly float SpectralFlatness;

        /// <summary>Whether spectral flatness measurement succeeded.</summary>
        public readonly bool HasSpectralFlatness;

        /// <summary>T60 decay time in seconds when <see cref="HasT60"/> is true; otherwise zero.</summary>
        public readonly float T60Seconds;

        /// <summary>Whether T60 decay measurement succeeded.</summary>
        public readonly bool HasT60;

        /// <summary>Attack time in seconds when <see cref="HasAttack"/> is true; otherwise zero.</summary>
        public readonly float AttackSeconds;

        /// <summary>Whether attack time measurement succeeded.</summary>
        public readonly bool HasAttack;

        public DspVibeFeatures(
            AudioLevelSummary level,
            float spectralCentroidHz,
            bool hasSpectralCentroid,
            float spectralFlatness,
            bool hasSpectralFlatness,
            float t60Seconds,
            bool hasT60,
            float attackSeconds,
            bool hasAttack
        )
        {
            Level = level;
            SpectralCentroidHz = spectralCentroidHz;
            HasSpectralCentroid = hasSpectralCentroid;
            SpectralFlatness = spectralFlatness;
            HasSpectralFlatness = hasSpectralFlatness;
            T60Seconds = t60Seconds;
            HasT60 = hasT60;
            AttackSeconds = attackSeconds;
            HasAttack = hasAttack;
        }

        /// <summary>Returns the finite scalar value for <paramref name="axis"/> used for grid bucketing and diversity spacing.</summary>
        public float GetAxisValue(DspVibeFeatureAxis axis)
        {
            switch (axis)
            {
                case DspVibeFeatureAxis.CentroidHz:
                    return HasSpectralCentroid && AudioMath.IsFinite(SpectralCentroidHz) ? SpectralCentroidHz : 0f;
                case DspVibeFeatureAxis.T60Seconds:
                    return HasT60 && AudioMath.IsFinite(T60Seconds) ? T60Seconds : 0f;
                case DspVibeFeatureAxis.SpectralFlatness:
                    return HasSpectralFlatness && AudioMath.IsFinite(SpectralFlatness) ? SpectralFlatness : 0f;
                case DspVibeFeatureAxis.CrestDecibels:
                    return AudioMath.IsFinite(Level.CrestDecibels) ? Level.CrestDecibels : 0f;
                case DspVibeFeatureAxis.AttackSeconds:
                    return HasAttack && AudioMath.IsFinite(AttackSeconds) ? AttackSeconds : 0f;
                case DspVibeFeatureAxis.RmsDecibels:
                    return AudioMath.IsFinite(Level.RmsDecibels) ? Level.RmsDecibels : -120f;
                default:
                    return 0f;
            }
        }

        public bool Equals(DspVibeFeatures other)
        {
            return Level.Equals(other.Level)
                && SpectralCentroidHz.Equals(other.SpectralCentroidHz)
                && HasSpectralCentroid == other.HasSpectralCentroid
                && SpectralFlatness.Equals(other.SpectralFlatness)
                && HasSpectralFlatness == other.HasSpectralFlatness
                && T60Seconds.Equals(other.T60Seconds)
                && HasT60 == other.HasT60
                && AttackSeconds.Equals(other.AttackSeconds)
                && HasAttack == other.HasAttack;
        }

        public override bool Equals(object obj)
        {
            return obj is DspVibeFeatures other && Equals(other);
        }

        public override int GetHashCode()
        {
            DxAudioHashCode hash = new();
            hash.Add(Level.GetHashCode());
            hash.Add(SpectralCentroidHz);
            hash.Add(HasSpectralCentroid);
            hash.Add(SpectralFlatness);
            hash.Add(HasSpectralFlatness);
            hash.Add(T60Seconds);
            hash.Add(HasT60);
            hash.Add(AttackSeconds);
            hash.Add(HasAttack);
            return hash.ToHashCode();
        }
    }
}
