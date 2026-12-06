namespace WallstopStudios.DxAudio
{
    using System;
    using System.Collections.Generic;

    /// <summary>Engine-free definition of a constrained randomization vibe over a template <see cref="DspModuleDefinition"/>.</summary>
    public sealed class DspVibeDefinition
    {
        /// <summary>Default audition render length per candidate, in seconds.</summary>
        public const float DefaultRenderSeconds = 0.5f;

        /// <summary>Default sample rate used for offline candidate evaluation, in hertz.</summary>
        public const int DefaultSampleRate = 24_000;

        /// <summary>Default channel count used for offline candidate evaluation.</summary>
        public const int DefaultChannels = 1;

        /// <summary>Default number of candidates rendered per roll.</summary>
        public const int DefaultCandidateCount = 24;

        /// <summary>Maximum number of candidates evaluated in a single batch.</summary>
        public const int MaximumCandidateCount = 256;

        /// <summary>Default number of buckets along each feature-grid axis.</summary>
        public const int DefaultGridResolution = 4;

        /// <summary>Maximum number of buckets along each feature-grid axis.</summary>
        public const int MaximumGridResolution = 16;

        /// <summary>Human-readable vibe name.</summary>
        public string Name { get; }

        /// <summary>Source-rooted template graph whose exposed knobs are randomized.</summary>
        public DspModuleDefinition Template { get; }

        /// <summary>Allowed knob ranges and sampling shapes.</summary>
        public IReadOnlyList<DspKnobRange> Ranges { get; }

        /// <summary>Locked knobs that stay fixed across every generated candidate.</summary>
        public IReadOnlyList<DspKnobLock> Locks { get; }

        /// <summary>Offline render duration per candidate, in seconds.</summary>
        public float RenderSeconds { get; }

        /// <summary>Sample rate used for candidate rendering, in hertz.</summary>
        public int SampleRate { get; }

        /// <summary>Channel count used for candidate rendering (1 or 2).</summary>
        public int Channels { get; }

        /// <summary>Number of candidates rendered and measured per roll.</summary>
        public int CandidateCount { get; }

        /// <summary>First acoustic feature axis used for the 2D quality-diversity grid.</summary>
        public DspVibeFeatureAxis GridAxisX { get; }

        /// <summary>Second acoustic feature axis used for the 2D quality-diversity grid.</summary>
        public DspVibeFeatureAxis GridAxisY { get; }

        /// <summary>Number of grid buckets along each axis.</summary>
        public int GridResolution { get; }

        /// <summary>Acoustic thresholds that reject broken candidates.</summary>
        public DspVibeQualityGate QualityGate { get; }

        /// <summary>Whether <see cref="ReferenceFeatures"/> is set to score candidates by similarity.</summary>
        public bool HasReferenceFeatures { get; }

        /// <summary>Optional target acoustic features used to rank candidates inside each grid cell.</summary>
        public DspVibeFeatures ReferenceFeatures { get; }

        public DspVibeDefinition(
            string name,
            DspModuleDefinition template,
            IReadOnlyList<DspKnobRange> ranges,
            IReadOnlyList<DspKnobLock> locks = null,
            float renderSeconds = DefaultRenderSeconds,
            int sampleRate = DefaultSampleRate,
            int channels = DefaultChannels,
            int candidateCount = DefaultCandidateCount,
            DspVibeFeatureAxis gridAxisX = DspVibeFeatureAxis.CentroidHz,
            DspVibeFeatureAxis gridAxisY = DspVibeFeatureAxis.T60Seconds,
            int gridResolution = DefaultGridResolution,
            DspVibeQualityGate? qualityGate = null,
            DspVibeFeatures? referenceFeatures = null
        )
        {
            Name = string.IsNullOrWhiteSpace(name) ? "Vibe" : name;
            Template = template;
            Ranges = ranges ?? Array.Empty<DspKnobRange>();
            Locks = locks ?? Array.Empty<DspKnobLock>();
            RenderSeconds = renderSeconds;
            SampleRate = sampleRate;
            Channels = channels;
            CandidateCount = candidateCount;
            GridAxisX = gridAxisX;
            GridAxisY = gridAxisY;
            GridResolution = gridResolution;
            QualityGate = qualityGate ?? DspVibeQualityGate.Default;
            HasReferenceFeatures = referenceFeatures.HasValue;
            ReferenceFeatures = referenceFeatures ?? new DspVibeFeatures();
        }
    }
}
