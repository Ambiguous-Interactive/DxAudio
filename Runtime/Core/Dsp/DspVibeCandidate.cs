namespace WallstopStudios.DxAudio
{
    using System;
    using System.Collections.Generic;
    using System.Collections.ObjectModel;

    /// <summary>One rendered and measured candidate produced by <see cref="DspVibeGenerator"/>.</summary>
    public sealed class DspVibeCandidate
    {
        /// <summary>Zero-based index of this candidate within the evaluated batch.</summary>
        public int CandidateIndex { get; }

        /// <summary>Deterministic render seed used to synthesize this candidate.</summary>
        public ulong Seed { get; }

        /// <summary>Resolved knob values applied to the template graph for this candidate.</summary>
        public IReadOnlyList<DspKnobValue> KnobValues { get; }

        /// <summary>Acoustic features measured from the candidate's offline render.</summary>
        public DspVibeFeatures Features { get; }

        /// <summary>Quality gate outcome; <see cref="DspVibeRejectionReason.Accepted"/> means the candidate passed.</summary>
        public DspVibeRejectionReason Rejection { get; }

        /// <summary>Whether this candidate passed every quality filter.</summary>
        public bool IsAccepted => Rejection == DspVibeRejectionReason.Accepted;

        /// <summary>Quality score used to pick the best candidate inside a feature grid cell (higher is better).</summary>
        public float QualityScore { get; }

        /// <summary>Assigned X bucket in the quality-diversity feature grid, or -1 if rejected.</summary>
        public int GridCellX { get; }

        /// <summary>Assigned Y bucket in the quality-diversity feature grid, or -1 if rejected.</summary>
        public int GridCellY { get; }

        /// <summary>Offline render duration used to evaluate this candidate, in seconds.</summary>
        public float RenderSeconds { get; }

        /// <summary>Sample rate used to evaluate this candidate, in hertz.</summary>
        public int SampleRate { get; }

        /// <summary>Channel count used to evaluate this candidate.</summary>
        public int Channels { get; }

        public DspVibeCandidate(
            int candidateIndex,
            ulong seed,
            IReadOnlyList<DspKnobValue> knobValues,
            DspVibeFeatures features,
            DspVibeRejectionReason rejection,
            float qualityScore,
            int gridCellX = -1,
            int gridCellY = -1,
            float renderSeconds = DspVibeDefinition.DefaultRenderSeconds,
            int sampleRate = DspVibeDefinition.DefaultSampleRate,
            int channels = DspVibeDefinition.DefaultChannels
        )
        {
            CandidateIndex = candidateIndex;
            Seed = seed;
            KnobValues = SnapshotKnobs(knobValues);
            Features = features;
            Rejection = rejection;
            QualityScore = qualityScore;
            GridCellX = gridCellX;
            GridCellY = gridCellY;
            RenderSeconds = renderSeconds;
            SampleRate = sampleRate;
            Channels = channels;
        }

        private DspVibeCandidate(
            int candidateIndex,
            ulong seed,
            IReadOnlyList<DspKnobValue> snapshotKnobs,
            DspVibeFeatures features,
            DspVibeRejectionReason rejection,
            float qualityScore,
            int gridCellX,
            int gridCellY,
            float renderSeconds,
            int sampleRate,
            int channels,
            bool alreadySnapshotted
        )
        {
            CandidateIndex = candidateIndex;
            Seed = seed;
            KnobValues = alreadySnapshotted ? snapshotKnobs : SnapshotKnobs(snapshotKnobs);
            Features = features;
            Rejection = rejection;
            QualityScore = qualityScore;
            GridCellX = gridCellX;
            GridCellY = gridCellY;
            RenderSeconds = renderSeconds;
            SampleRate = sampleRate;
            Channels = channels;
        }

        private static IReadOnlyList<DspKnobValue> SnapshotKnobs(IReadOnlyList<DspKnobValue> source)
        {
            if (source == null || source.Count == 0)
            {
                return Array.Empty<DspKnobValue>();
            }

            int count = source.Count;
            DspKnobValue[] copy = new DspKnobValue[count];
            for (int index = 0; index < count; ++index)
            {
                copy[index] = source[index];
            }

            return new ReadOnlyCollection<DspKnobValue>(copy);
        }

        internal DspVibeCandidate WithGridCell(int cellX, int cellY)
        {
            return new DspVibeCandidate(CandidateIndex, Seed, KnobValues, Features, Rejection, QualityScore, cellX, cellY, RenderSeconds, SampleRate, Channels, true);
        }
    }
}
