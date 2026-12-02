namespace WallstopStudios.DxAudio
{
    using System;
    using System.Collections.Generic;

    /// <summary>Full outcome of one <see cref="DspVibeGenerator.TryGenerate"/> roll, including selected, accepted, and rejected candidates.</summary>
    public sealed class DspVibeBatchResult
    {
        /// <summary>Root seed passed to the generator.</summary>
        public ulong RootSeed { get; }

        /// <summary>Randomization amount used for this batch.</summary>
        public DspVibeAmount Amount { get; }

        /// <summary>Total candidates rendered and evaluated (accepted plus rejected).</summary>
        public int TotalEvaluated { get; }

        /// <summary>Number of candidates that passed the acoustic quality gate.</summary>
        public int AcceptedCount => Accepted.Count;

        /// <summary>Number of candidates rejected by the acoustic quality gate.</summary>
        public int RejectedCount => Rejected.Count;

        /// <summary>Diverse subset selected from the quality-diversity grid via farthest-point sampling.</summary>
        public IReadOnlyList<DspVibeCandidate> Selected { get; }

        /// <summary>All candidates that passed the acoustic quality gate, in evaluation order.</summary>
        public IReadOnlyList<DspVibeCandidate> Accepted { get; }

        /// <summary>All candidates rejected by the quality gate, recorded explicitly without silent retry.</summary>
        public IReadOnlyList<DspVibeCandidate> Rejected { get; }

        public DspVibeBatchResult(
            ulong rootSeed,
            DspVibeAmount amount,
            IReadOnlyList<DspVibeCandidate> selected,
            IReadOnlyList<DspVibeCandidate> accepted,
            IReadOnlyList<DspVibeCandidate> rejected
        )
        {
            RootSeed = rootSeed;
            Amount = amount;
            Selected = selected ?? Array.Empty<DspVibeCandidate>();
            Accepted = accepted ?? Array.Empty<DspVibeCandidate>();
            Rejected = rejected ?? Array.Empty<DspVibeCandidate>();
            TotalEvaluated = Accepted.Count + Rejected.Count;
        }
    }
}
