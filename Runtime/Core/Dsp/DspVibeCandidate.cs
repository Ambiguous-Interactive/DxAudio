namespace WallstopStudios.DxAudio
{
    using System;
    using System.Collections.Generic;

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

        public DspVibeCandidate(
            int candidateIndex,
            ulong seed,
            IReadOnlyList<DspKnobValue> knobValues,
            DspVibeFeatures features,
            DspVibeRejectionReason rejection,
            float qualityScore,
            int gridCellX = -1,
            int gridCellY = -1
        )
        {
            CandidateIndex = candidateIndex;
            Seed = seed;
            KnobValues = knobValues ?? Array.Empty<DspKnobValue>();
            Features = features;
            Rejection = rejection;
            QualityScore = qualityScore;
            GridCellX = gridCellX;
            GridCellY = gridCellY;
        }

        internal DspVibeCandidate WithGridCell(int cellX, int cellY)
        {
            return new DspVibeCandidate(CandidateIndex, Seed, KnobValues, Features, Rejection, QualityScore, cellX, cellY);
        }
    }
}
