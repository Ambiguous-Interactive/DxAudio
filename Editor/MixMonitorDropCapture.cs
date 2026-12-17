namespace WallstopStudios.DxAudio.Editor
{
    using System;
    using System.Collections.Generic;

    /// <summary>Drop counts and display filters on a Mix Monitor window. Filters leave the counts intact.</summary>
    public sealed class MixMonitorDropCapture
    {
        /// <summary>The reasons shown in the window, in display order.</summary>
        public static IReadOnlyList<SfxDropReason> Reasons { get; } =
            Array.AsReadOnly(Array.FindAll((SfxDropReason[])Enum.GetValues(typeof(SfxDropReason)), reason => (int)reason != 0));

        /// <summary>Whether history is frozen. Use the window to resume.</summary>
        public bool Paused { get; internal set; }

        /// <summary>Drop counts from the most recent sample.</summary>
        public SfxDropCounts Counts { get; private set; }

        /// <summary>Number of drops for reasons shown in the window.</summary>
        public int VisibleCount => Counts.Total - SilencedCount;

        /// <summary>Number of drops hidden by the current filters.</summary>
        public int SilencedCount
        {
            get
            {
                int count = 0;
                foreach (SfxDropReason reason in _silenced)
                {
                    count += Counts[reason];
                }

                return count;
            }
        }

        private readonly HashSet<SfxDropReason> _silenced = new() { SfxDropReason.Throttled };

        internal MixMonitorDropCapture() { }

        /// <summary>Whether the filter hides this reason.</summary>
        public bool IsSilenced(SfxDropReason reason)
        {
            return _silenced.Contains(reason);
        }

        /// <summary>Hide or show drops for this reason. Returns false for an unknown reason.</summary>
        public bool SetSilenced(SfxDropReason reason, bool silenced)
        {
            for (int i = 0; i < Reasons.Count; ++i)
            {
                if (reason != Reasons[i])
                {
                    continue;
                }

                if (silenced)
                {
                    _silenced.Add(reason);
                }
                else
                {
                    _silenced.Remove(reason);
                }
                return true;
            }
            return false;
        }

        internal void Sample(in SfxDropCounts counts)
        {
            if (!Paused)
            {
                Counts = counts;
            }
        }

        internal void Reset()
        {
            Paused = false;
            Counts = SfxDropCounts.None;
        }
    }
}
