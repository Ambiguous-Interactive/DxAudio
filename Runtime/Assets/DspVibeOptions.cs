namespace WallstopStudios.DxAudio
{
    using System;
    using System.Collections.Generic;

    /// <summary>What <see cref="DspVibeAsset.Create(in DspVibeOptions)"/> builds a vibe from.</summary>
    /// <remarks>
    /// <see cref="Default"/> and <c>new DspVibeOptions()</c> are the same value, which needs a <see cref="Template"/> before it can roll.
    /// Set any property, or chain <c>With*</c> methods, which each return a changed copy. A zero that you set replaces the default.
    /// The asset copies each list, and options compare a list by reference. <see cref="DspVibeAsset.FindProblems"/> names a setting that is out of range.
    /// </remarks>
    public struct DspVibeOptions : IEquatable<DspVibeOptions>
    {
        /// <summary>Options with every default, the same as <c>new DspVibeOptions()</c>.</summary>
        public static DspVibeOptions Default => new();

        /// <inheritdoc cref="DspVibeAsset.Template"/>
        public DspGraphAsset Template { readonly get; set; }

        /// <summary>The knobs that each roll changes, with the range of each. Null is none.</summary>
        public IEnumerable<DspKnobRange> Ranges { readonly get; set; }

        /// <summary>The knobs that keep one value in every roll. Null is none.</summary>
        public IEnumerable<DspKnobLock> Locks { readonly get; set; }

        /// <inheritdoc cref="DspVibeAsset.RenderSeconds"/>
        public float RenderSeconds
        {
            readonly get => _renderSeconds ?? DspVibeDefinition.DefaultRenderSeconds;
            set => _renderSeconds = value;
        }

        /// <inheritdoc cref="DspVibeAsset.Candidates"/>
        public int Candidates
        {
            readonly get => _candidates ?? DspVibeDefinition.DefaultCandidateCount;
            set => _candidates = value;
        }

        /// <inheritdoc cref="DspVibeAsset.GridAxisX"/>
        public DspVibeFeatureAxis GridAxisX
        {
            readonly get => _gridAxisX ?? DspVibeFeatureAxis.CentroidHz;
            set => _gridAxisX = value;
        }

        /// <inheritdoc cref="DspVibeAsset.GridAxisY"/>
        public DspVibeFeatureAxis GridAxisY
        {
            readonly get => _gridAxisY ?? DspVibeFeatureAxis.T60Seconds;
            set => _gridAxisY = value;
        }

        /// <inheritdoc cref="DspVibeAsset.GridResolution"/>
        public int GridResolution
        {
            readonly get => _gridResolution ?? DspVibeDefinition.DefaultGridResolution;
            set => _gridResolution = value;
        }

        /// <inheritdoc cref="DspVibeAsset.QualityGate"/>
        public DspVibeQualityGate QualityGate
        {
            readonly get => _qualityGate ?? DspVibeQualityGate.Default;
            set => _qualityGate = value;
        }

        private float? _renderSeconds;
        private int? _candidates;
        private DspVibeFeatureAxis? _gridAxisX;
        private DspVibeFeatureAxis? _gridAxisY;
        private int? _gridResolution;
        private DspVibeQualityGate? _qualityGate;

        public readonly DspVibeOptions WithTemplate(DspGraphAsset template)
        {
            DspVibeOptions copy = this;
            copy.Template = template;
            return copy;
        }

        public readonly DspVibeOptions WithRanges(IEnumerable<DspKnobRange> ranges)
        {
            DspVibeOptions copy = this;
            copy.Ranges = ranges;
            return copy;
        }

        public readonly DspVibeOptions WithLocks(IEnumerable<DspKnobLock> locks)
        {
            DspVibeOptions copy = this;
            copy.Locks = locks;
            return copy;
        }

        public readonly DspVibeOptions WithRenderSeconds(float renderSeconds)
        {
            DspVibeOptions copy = this;
            copy.RenderSeconds = renderSeconds;
            return copy;
        }

        public readonly DspVibeOptions WithCandidates(int candidates)
        {
            DspVibeOptions copy = this;
            copy.Candidates = candidates;
            return copy;
        }

        public readonly DspVibeOptions WithGridAxisX(DspVibeFeatureAxis gridAxisX)
        {
            DspVibeOptions copy = this;
            copy.GridAxisX = gridAxisX;
            return copy;
        }

        public readonly DspVibeOptions WithGridAxisY(DspVibeFeatureAxis gridAxisY)
        {
            DspVibeOptions copy = this;
            copy.GridAxisY = gridAxisY;
            return copy;
        }

        public readonly DspVibeOptions WithGridResolution(int gridResolution)
        {
            DspVibeOptions copy = this;
            copy.GridResolution = gridResolution;
            return copy;
        }

        public readonly DspVibeOptions WithQualityGate(DspVibeQualityGate qualityGate)
        {
            DspVibeOptions copy = this;
            copy.QualityGate = qualityGate;
            return copy;
        }

        public readonly bool Equals(DspVibeOptions other)
        {
            return Template == other.Template
                && ReferenceEquals(Ranges, other.Ranges)
                && ReferenceEquals(Locks, other.Locks)
                && RenderSeconds.Equals(other.RenderSeconds)
                && Candidates == other.Candidates
                && GridAxisX == other.GridAxisX
                && GridAxisY == other.GridAxisY
                && GridResolution == other.GridResolution
                && QualityGate.Equals(other.QualityGate);
        }

        public override readonly bool Equals(object obj)
        {
            return obj is DspVibeOptions other && Equals(other);
        }

        public override readonly int GetHashCode()
        {
            DxAudioHashCode hash = new();
            hash.Add(Template);
            hash.AddReference(Ranges);
            hash.AddReference(Locks);
            hash.Add(RenderSeconds);
            hash.Add(Candidates);
            hash.Add((int)GridAxisX);
            hash.Add((int)GridAxisY);
            hash.Add(GridResolution);
            hash.Add(QualityGate.GetHashCode());
            return hash.ToHashCode();
        }
    }
}
