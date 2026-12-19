namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>
    /// Time-domain level, DC offset, crest factor, and finite-sample summary for an interleaved audio buffer.
    /// </summary>
    public readonly struct AudioLevelSummary : IEquatable<AudioLevelSummary>
    {
        public readonly int FrameCount;
        public readonly int Channels;
        public readonly bool HasNonFinite;
        public readonly float Rms;
        public readonly float RmsDecibels;
        public readonly float Peak;
        public readonly float PeakDecibels;
        public readonly float DcOffset;
        public readonly float CrestFactor;
        public readonly float CrestDecibels;

        public AudioLevelSummary(
            int frameCount,
            int channels,
            bool hasNonFinite,
            float rms,
            float rmsDecibels,
            float peak,
            float peakDecibels,
            float dcOffset,
            float crestFactor,
            float crestDecibels
        )
        {
            FrameCount = frameCount;
            Channels = channels;
            HasNonFinite = hasNonFinite;
            Rms = rms;
            RmsDecibels = rmsDecibels;
            Peak = peak;
            PeakDecibels = peakDecibels;
            DcOffset = dcOffset;
            CrestFactor = crestFactor;
            CrestDecibels = crestDecibels;
        }

        public bool Equals(AudioLevelSummary other)
        {
            return FrameCount == other.FrameCount
                && Channels == other.Channels
                && HasNonFinite == other.HasNonFinite
                && Rms.Equals(other.Rms)
                && RmsDecibels.Equals(other.RmsDecibels)
                && Peak.Equals(other.Peak)
                && PeakDecibels.Equals(other.PeakDecibels)
                && DcOffset.Equals(other.DcOffset)
                && CrestFactor.Equals(other.CrestFactor)
                && CrestDecibels.Equals(other.CrestDecibels);
        }

        public override bool Equals(object other)
        {
            return other is AudioLevelSummary summary && Equals(summary);
        }

        public override int GetHashCode()
        {
            DxAudioHashCode hash = new();
            hash.Add(FrameCount);
            hash.Add(Channels);
            hash.Add(HasNonFinite);
            hash.Add(Rms);
            hash.Add(RmsDecibels);
            hash.Add(Peak);
            hash.Add(PeakDecibels);
            hash.Add(DcOffset);
            hash.Add(CrestFactor);
            hash.Add(CrestDecibels);
            return hash.ToHashCode();
        }
    }
}
