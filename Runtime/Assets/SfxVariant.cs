namespace WallstopStudios.DxAudio
{
    using System;
    using System.Collections.Generic;
    using UnityEngine;

    /// <summary>One of the interchangeable takes a cue may play, and where in it playback begins.</summary>
    /// <remarks>
    /// The offset lives with the clip rather than on <see cref="SfxCue"/>, because a lead-in belongs to the
    /// recording, not to the beat. Pairing them in one object makes a clip without its offset impossible to
    /// author; two parallel lists agree only while every edit remembers to change both.
    /// </remarks>
    [Serializable]
    public sealed class SfxVariant
    {
        public AudioClip Clip => _clip;

        /// <summary>Optional procedural render recipe used when <see cref="Clip"/> is not assigned.</summary>
        public SfxRenderRecipe Recipe => _recipe;

        /// <summary>Whether this take carries a configured procedural render recipe.</summary>
        public bool HasRecipe => _recipe != null && _recipe.IsConfigured;

        /// <summary>The authored offset, before it is clamped against the clip.</summary>
        public float StartTimeSeconds => _startTimeSeconds;

        /// <summary>Level reduction applied before per-play variation, in decibels.</summary>
        public float AttenuationDecibels => AudioMath.ClampFinite(_attenuationDecibels, SfxVariation.MinimumLevelDecibels, 0f, 0f);

        /// <summary>Optional gameplay context group for this take, such as a surface or speed.</summary>
        public string Context => _context ?? string.Empty;

        /// <summary>Whether this slot holds a clip or a renderable recipe. An empty inspector slot does not.</summary>
        public bool IsPlayable => _clip != null || (_recipe != null && _recipe.CanRender);

        /// <summary>Where playback begins, clamped so it never starts at or past the clip's end.</summary>
        public float PlaybackStartSeconds =>
            _clip != null
                ? AudioClipStart.Clamped(_clip, _startTimeSeconds)
                : (_recipe != null && _recipe.CanRender ? AudioClipStart.Clamped(_recipe.LengthSeconds, _startTimeSeconds) : 0f);

        internal float Gain
        {
            get
            {
                float level = AttenuationDecibels;
                return level == 0f ? 1f : AudioMath.DecibelsToLinear(level);
            }
        }

        [SerializeField]
        private AudioClip _clip;

        [Min(0f)]
        [SerializeField]
        [Tooltip(
            "Where in this clip playback begins. Skips the clip's own lead-in so the sound lands on the frame "
                + "its beat does. Ignored by an engine-looped cue, which always restarts at zero."
        )]
        private float _startTimeSeconds;

        [Range(SfxVariation.MinimumLevelDecibels, 0f)]
        [SerializeField]
        [Tooltip("Level reduction for this recording before cue variation.")]
        private float _attenuationDecibels;

        [SerializeField]
        [Tooltip("Optional render recipe used to synthesize this take into a warm-up AudioClip when Clip is empty.")]
        private SfxRenderRecipe _recipe;

        [SerializeField]
        [Tooltip("Optional gameplay context group for this take, such as a surface or speed (for example wood/walk). Empty matches untagged context queries.")]
        private string _context;

        /// <summary>Builds a take. A clip or a recipe alone is enough, as in <c>new SfxVariant(clip)</c>.</summary>
        public SfxVariant(in SfxVariantOptions options)
        {
            _clip = options.Clip;
            _recipe = options.Recipe;
            _startTimeSeconds = options.StartTimeSeconds;
            _attenuationDecibels = AudioMath.ClampFinite(options.AttenuationDecibels, SfxVariation.MinimumLevelDecibels, 0f, 0f);
            _context = options.Context;
        }

        /// <summary>Unity makes a saved take with this constructor.</summary>
        private SfxVariant() { }

        /// <summary>Makes <paramref name="variantCount"/> takes that each render <paramref name="baseRecipe"/> with another seed and other knobs.</summary>
        /// <remarks>
        /// Each valid entry of <paramref name="variationRanges"/> gives its parameter one value in each take. The same recipe and ranges give the same takes.
        /// Every take has the start time, attenuation and context of <paramref name="options"/>, whose clip and recipe are not used. No recipe gives no takes.
        /// </remarks>
        public static SfxVariant[] FromRecipeVariations(
            SfxRenderRecipe baseRecipe,
            int variantCount,
            IReadOnlyList<SfxRenderKnobRange> variationRanges = null,
            in SfxVariantOptions options = new()
        )
        {
            if (baseRecipe == null || variantCount <= 0)
            {
                return Array.Empty<SfxVariant>();
            }

            SfxVariant[] variants = new SfxVariant[variantCount];
            ulong variantTag = SfxRandomSeeds.Fnv1a64("variant");
            List<SfxRenderKnob> baseKnobs = baseRecipe.KnobsList;
            int baseKnobCount = baseKnobs != null ? baseKnobs.Count : 0;

            // Precompute range hashes and deduplicated knob layout once across all variants in O(B + R).
            int variationRangeCount = variationRanges != null ? variationRanges.Count : 0;
            Dictionary<DspParameterAddress, int> rangeSlotByKey = null;
            List<RangePlan> rangePlans = null;
            if (0 < variationRangeCount)
            {
                rangeSlotByKey = new Dictionary<DspParameterAddress, int>(variationRangeCount);
                rangePlans = new List<RangePlan>(variationRangeCount);
                foreach (SfxRenderKnobRange range in variationRanges.AsDxAudioEnumerable())
                {
                    if (!range.IsValid)
                    {
                        continue;
                    }

                    DspParameterAddress key = range.Address;
                    if (rangeSlotByKey.TryGetValue(key, out int existingIndex))
                    {
                        RangePlan existing = rangePlans[existingIndex];
                        rangePlans[existingIndex] = new RangePlan(range, existing.NodeHash, existing.ParamHash);
                    }
                    else
                    {
                        rangeSlotByKey.Add(key, rangePlans.Count);
                        rangePlans.Add(new RangePlan(range, SfxRandomSeeds.Fnv1a64(range.NodePath), SfxRandomSeeds.Fnv1a64(range.ParameterKey)));
                    }
                }
            }

            int rangeCount = rangePlans != null ? rangePlans.Count : 0;
            List<SfxRenderKnob> staticKnobs = null;
            if (0 < baseKnobCount)
            {
                staticKnobs = new List<SfxRenderKnob>(baseKnobCount);
                foreach (SfxRenderKnob knob in baseKnobs)
                {
                    if (rangeSlotByKey != null && rangeSlotByKey.ContainsKey(knob.Address))
                    {
                        continue;
                    }

                    staticKnobs.Add(knob);
                }
            }

            int staticCount = staticKnobs != null ? staticKnobs.Count : 0;
            List<SfxRenderKnob> knobs = new(staticCount + rangeCount);
            SfxVariantOptions take = options.WithClip(null);

            for (int variantIndex = 0; variantIndex < variantCount; ++variantIndex)
            {
                ulong variantSeed = SfxRandomSeeds.Derive(baseRecipe.Seed, variantTag, (ulong)variantIndex);
                knobs.Clear();
                for (int index = 0; index < staticCount; ++index)
                {
                    knobs.Add(staticKnobs[index]);
                }

                for (int index = 0; index < rangeCount; ++index)
                {
                    RangePlan plan = rangePlans[index];
                    ulong rangeSeed = SfxRandomSeeds.Derive(variantSeed, plan.NodeHash, plan.ParamHash);
                    SfxXoshiro256StarStar rng = new(rangeSeed);
                    float sampled = plan.Range.Sample((float)rng.NextDouble());
                    knobs.Add(new SfxRenderKnob(plan.Range.Address, sampled));
                }

                take.Recipe = new SfxRenderRecipe(
                    new(baseRecipe.Graph)
                    {
                        Seed = variantSeed,
                        LengthSeconds = baseRecipe.LengthSeconds,
                        SampleRate = baseRecipe.SampleRate,
                        Channels = baseRecipe.Channels,
                        AttenuationDecibels = baseRecipe.AttenuationDecibels,
                        Knobs = knobs,
                    }
                );
                variants[variantIndex] = new SfxVariant(take);
            }

            return variants;
        }

        internal bool MatchesContext(string context)
        {
            return string.Equals(_context ?? string.Empty, context ?? string.Empty, StringComparison.Ordinal);
        }

        private readonly struct RangePlan
        {
            public readonly SfxRenderKnobRange Range;
            public readonly ulong NodeHash;
            public readonly ulong ParamHash;

            public RangePlan(SfxRenderKnobRange range, ulong nodeHash, ulong paramHash)
            {
                Range = range;
                NodeHash = nodeHash;
                ParamHash = paramHash;
            }
        }
    }

    /// <summary>Where playback of a clip begins, given what was authored for it.</summary>
    /// <remarks>
    /// <c>AudioSource.time</c> past the end of a clip starts a source that is already finished, which sounds
    /// exactly like a cue that never fired. Clamping in one place keeps sound effects and music agreeing.
    /// </remarks>
    public static class AudioClipStart
    {
        /// <summary>How far short of a clip's end playback may start.</summary>
        public const float MinimumAudibleSeconds = 0.01f;

        public static float Clamped(AudioClip clip, float authoredSeconds)
        {
            return clip == null ? 0f : Clamped(clip.length, authoredSeconds);
        }

        /// <summary>A non-finite offset or clip length starts playback at zero.</summary>
        public static float Clamped(float clipLengthSeconds, float authoredSeconds)
        {
            if (authoredSeconds <= 0f || !AudioMath.IsFinite(authoredSeconds) || !AudioMath.IsFinite(clipLengthSeconds))
            {
                return 0f;
            }

            float latestStart = Mathf.Max(0f, clipLengthSeconds - MinimumAudibleSeconds);
            return Mathf.Clamp(authoredSeconds, 0f, latestStart);
        }
    }
}
