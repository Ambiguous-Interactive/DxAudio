namespace WallstopStudios.DxAudio
{
    using System;
    using System.Collections.Generic;
    using UnityEngine;

    /// <summary>
    /// Constrained randomization recipe over a <see cref="DspGraphAsset"/> template's exposed knobs.
    /// </summary>
    /// <remarks>
    /// Holds per-knob allowed ranges, distribution shapes, and locks, and delegates candidate generation, acoustic
    /// measurement, quality filtering, 2D feature gridding, and farthest-point diversity selection to
    /// <see cref="DspVibeGenerator"/>.
    /// </remarks>
    [CreateAssetMenu(fileName = "DspVibe", menuName = "Wallstop Studios/DxAudio/DSP/Vibe")]
    public sealed class DspVibeAsset : ScriptableObject
    {
        /// <summary>The template graph randomized by this vibe.</summary>
        public DspGraphAsset Template => _template;

        /// <summary>Allowed knob ranges and sampling shapes.</summary>
        public IReadOnlyList<DspKnobRange> Ranges => _ranges;

        /// <summary>Locked knobs pinned across every roll.</summary>
        public IReadOnlyList<DspKnobLock> Locks => _locks;

        /// <summary>Offline audition render length per candidate, in seconds.</summary>
        public float RenderSeconds => _renderSeconds;

        /// <summary>Number of candidates rendered and measured per roll.</summary>
        public int Candidates => _candidates;

        /// <summary>First acoustic feature axis for the quality-diversity grid.</summary>
        public DspVibeFeatureAxis GridAxisX => _gridAxisX;

        /// <summary>Second acoustic feature axis for the quality-diversity grid.</summary>
        public DspVibeFeatureAxis GridAxisY => _gridAxisY;

        /// <summary>Number of grid buckets along each axis.</summary>
        public int GridResolution => _gridResolution;

        /// <summary>Acoustic thresholds used to reject broken candidates.</summary>
        public DspVibeQualityGate QualityGate => _qualityGate;

        [SerializeField]
        [Tooltip("The source-rooted graph template whose exposed knobs this vibe randomizes.")]
        private DspGraphAsset _template;

        [SerializeField]
        [Tooltip("Allowed ranges and sampling shapes for exposed knobs on the template graph.")]
        private List<DspKnobRange> _ranges = new();

        [SerializeField]
        [Tooltip("Knobs pinned to fixed values so every generated sound stays in the same family.")]
        private List<DspKnobLock> _locks = new();

        [SerializeField]
        [Tooltip("Offline render duration per candidate when evaluating and scoring a batch, in seconds.")]
        private float _renderSeconds = DspVibeDefinition.DefaultRenderSeconds;

        [SerializeField]
        [Tooltip("How many candidates to render and measure per roll.")]
        private int _candidates = DspVibeDefinition.DefaultCandidateCount;

        [SerializeField]
        [Tooltip("First acoustic feature axis used to bucket accepted candidates.")]
        private DspVibeFeatureAxis _gridAxisX = DspVibeFeatureAxis.CentroidHz;

        [SerializeField]
        [Tooltip("Second acoustic feature axis used to bucket accepted candidates.")]
        private DspVibeFeatureAxis _gridAxisY = DspVibeFeatureAxis.T60Seconds;

        [SerializeField]
        [Tooltip("Number of buckets along each axis of the 2D quality-diversity grid.")]
        private int _gridResolution = DspVibeDefinition.DefaultGridResolution;

        [SerializeField]
        [Tooltip("Acoustic thresholds that reject silent, clipped, DC-biased, over-loud, or static renders.")]
        private DspVibeQualityGate _qualityGate = DspVibeQualityGate.Default;

        /// <summary>Builds a vibe asset in code, for tests and runtime or editor tooling.</summary>
        public static DspVibeAsset Create(
            DspGraphAsset template,
            IEnumerable<DspKnobRange> ranges,
            IEnumerable<DspKnobLock> locks = null,
            float renderSeconds = DspVibeDefinition.DefaultRenderSeconds,
            int candidates = DspVibeDefinition.DefaultCandidateCount,
            DspVibeFeatureAxis gridAxisX = DspVibeFeatureAxis.CentroidHz,
            DspVibeFeatureAxis gridAxisY = DspVibeFeatureAxis.T60Seconds,
            int gridResolution = DspVibeDefinition.DefaultGridResolution,
            DspVibeQualityGate? qualityGate = null
        )
        {
            DspVibeAsset asset = CreateInstance<DspVibeAsset>();
            asset._template = template;
            asset._ranges = ranges == null ? new List<DspKnobRange>() : new List<DspKnobRange>(ranges);
            asset._locks = locks == null ? new List<DspKnobLock>() : new List<DspKnobLock>(locks);
            asset._renderSeconds = renderSeconds;
            asset._candidates = candidates;
            asset._gridAxisX = gridAxisX;
            asset._gridAxisY = gridAxisY;
            asset._gridResolution = gridResolution;
            asset._qualityGate = qualityGate ?? DspVibeQualityGate.Default;
            return asset;
        }

        /// <summary>Converts this asset into an engine-free <see cref="DspVibeDefinition"/>.</summary>
        public bool TryCreateDefinition(
            out DspVibeDefinition definition,
            out string error,
            int sampleRate = DspVibeDefinition.DefaultSampleRate,
            int channels = DspVibeDefinition.DefaultChannels,
            DspVibeFeatures? referenceFeatures = null
        )
        {
            if (_template == null)
            {
                definition = null;
                error = "Vibe has no template graph assigned.";
                return false;
            }

            DspModuleDefinition templateDefinition = _template.ToModuleDefinition();
            DspVibeDefinition built = new(
                name,
                templateDefinition,
                _ranges,
                _locks,
                _renderSeconds,
                sampleRate,
                channels,
                _candidates,
                _gridAxisX,
                _gridAxisY,
                _gridResolution,
                _qualityGate,
                referenceFeatures
            );

            if (!DspVibeGenerator.TryValidate(built, out string validationError))
            {
                definition = null;
                error = validationError;
                return false;
            }

            definition = built;
            error = string.Empty;
            return true;
        }

        /// <summary>Generates a filtered, diverse candidate batch from this vibe asset.</summary>
        public bool TryGenerate(
            DspVibeAmount amount,
            ulong seed,
            int selectCount,
            out DspVibeBatchResult result,
            out string error,
            IReadOnlyList<DspKnobValue> currentValues = null,
            int sampleRate = DspVibeDefinition.DefaultSampleRate,
            int channels = DspVibeDefinition.DefaultChannels,
            DspVibeFeatures? referenceFeatures = null
        )
        {
            if (!TryCreateDefinition(out DspVibeDefinition definition, out string definitionError, sampleRate, channels, referenceFeatures))
            {
                result = null;
                error = definitionError;
                return false;
            }

            return DspVibeGenerator.TryGenerate(definition, amount, seed, selectCount, out result, out error, currentValues);
        }

        /// <summary>Captures one accepted <paramref name="candidate"/> as a deterministic <see cref="SfxVariant"/> backed by an <see cref="SfxRenderRecipe"/>.</summary>
        /// <remarks>
        /// When <paramref name="sampleRate"/> or <paramref name="channels"/> is zero, the values recorded on
        /// <paramref name="candidate"/> during generation are preserved so the captured recipe reproduces the exact
        /// measured candidate. The candidate's evaluated <see cref="DspVibeCandidate.RenderSeconds"/> is likewise preserved.
        /// </remarks>
        public bool TryCaptureVariant(DspVibeCandidate candidate, out SfxVariant variant, out string error, int sampleRate = 0, int channels = 0)
        {
            if (_template == null)
            {
                variant = null;
                error = "Vibe has no template graph assigned.";
                return false;
            }

            if (candidate == null)
            {
                variant = null;
                error = "Candidate must not be null.";
                return false;
            }

            if (!candidate.IsAccepted)
            {
                variant = null;
                error = $"Cannot capture rejected candidate (reason: {candidate.Rejection}).";
                return false;
            }

            Dictionary<string, DspExposedKnob> exposedByName = new(StringComparer.Ordinal);
            IReadOnlyList<DspExposedKnob> exposedKnobs = _template.ExposedKnobs;
            int exposedCount = exposedKnobs.Count;
            for (int index = 0; index < exposedCount; ++index)
            {
                DspExposedKnob exposed = exposedKnobs[index];
                if (!string.IsNullOrWhiteSpace(exposed.Name))
                {
                    exposedByName[exposed.Name] = exposed;
                }
            }

            IReadOnlyList<DspKnobValue> candidateKnobs = candidate.KnobValues;
            int knobCount = candidateKnobs.Count;
            List<SfxRenderKnob> renderKnobs = new(knobCount);
            for (int index = 0; index < knobCount; ++index)
            {
                DspKnobValue knobValue = candidateKnobs[index];
                if (!exposedByName.TryGetValue(knobValue.Knob, out DspExposedKnob exposed))
                {
                    variant = null;
                    error = $"Candidate knob \"{knobValue.Knob}\" is not exposed by template graph \"{_template.name}\".";
                    return false;
                }

                renderKnobs.Add(new SfxRenderKnob(exposed.NodePath, exposed.ParameterKey, knobValue.Value));
            }

            int resolvedSampleRate = 0 < sampleRate ? sampleRate : (0 < candidate.SampleRate ? candidate.SampleRate : DspVibeDefinition.DefaultSampleRate);
            int resolvedChannels = 0 < channels ? channels : (0 < candidate.Channels ? candidate.Channels : DspVibeDefinition.DefaultChannels);
            float resolvedSeconds = 0f < candidate.RenderSeconds ? candidate.RenderSeconds : _renderSeconds;

            SfxRenderRecipe recipe = SfxRenderRecipe.CreateWithOwnedKnobs(_template, candidate.Seed, resolvedSeconds, renderKnobs, 0f, resolvedSampleRate, resolvedChannels);
            if (!DspClipSink.TryValidate(recipe, out string recipeError))
            {
                variant = null;
                error = recipeError;
                return false;
            }

            variant = SfxVariant.FromRecipe(recipe);
            error = string.Empty;
            return true;
        }

        /// <summary>Returns every structural or configuration problem on this vibe asset; empty means ready to roll.</summary>
        public IReadOnlyList<string> FindProblems()
        {
            List<string> problems = new();
            if (_template == null)
            {
                problems.Add("Vibe has no template graph assigned.");
                return problems;
            }

            if (!TryCreateDefinition(out _, out string definitionError))
            {
                problems.Add(definitionError);
            }

            IReadOnlyList<string> graphProblems = _template.FindProblems();
            int graphProblemCount = graphProblems.Count;
            for (int index = 0; index < graphProblemCount; ++index)
            {
                problems.Add($"Template graph: {graphProblems[index]}");
            }

            if (!_template.HasSourceNodes)
            {
                problems.Add("Template graph must contain at least one source node.");
            }

            return problems;
        }
    }
}
