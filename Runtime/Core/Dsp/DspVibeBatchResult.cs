namespace WallstopStudios.DxAudio
{
    using System;
    using System.Collections.Generic;
    using System.Collections.ObjectModel;

    /// <summary>Full outcome of one <see cref="DspVibeGenerator.TryGenerate"/> roll, including selected, accepted, and rejected candidates.</summary>
    public sealed class DspVibeBatchResult
    {
        /// <summary>Root seed passed to the generator.</summary>
        public ulong RootSeed { get; }

        /// <summary>Randomization amount used for this batch.</summary>
        public DspVibeAmount Amount { get; }

        /// <summary>Total candidates attempted and evaluated (accepted plus all rejected candidates, including render failures).</summary>
        public int TotalEvaluated { get; }

        /// <summary>Number of candidates that passed the acoustic quality gate.</summary>
        public int AcceptedCount => Accepted.Count;

        /// <summary>Number of candidates rejected by the quality gate or render failure.</summary>
        public int RejectedCount => Rejected.Count;

        /// <summary>Diverse subset selected from the quality-diversity grid elites via farthest-point sampling.</summary>
        public IReadOnlyList<DspVibeCandidate> Selected { get; }

        /// <summary>All candidates that passed the acoustic quality gate, in evaluation order.</summary>
        public IReadOnlyList<DspVibeCandidate> Accepted { get; }

        /// <summary>All candidates rejected by the quality gate or render failure, recorded explicitly without silent retry.</summary>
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
            Selected = Snapshot(selected);
            Accepted = Snapshot(accepted);
            Rejected = Snapshot(rejected);
            TotalEvaluated = Accepted.Count + Rejected.Count;
        }

        private static IReadOnlyList<DspVibeCandidate> Snapshot(IReadOnlyList<DspVibeCandidate> source)
        {
            if (source == null || source.Count == 0)
            {
                return Array.Empty<DspVibeCandidate>();
            }

            int count = source.Count;
            DspVibeCandidate[] copy = new DspVibeCandidate[count];
            for (int index = 0; index < count; ++index)
            {
                copy[index] = source[index];
            }

            return new ReadOnlyCollection<DspVibeCandidate>(copy);
        }
    }
}
