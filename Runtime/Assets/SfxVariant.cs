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
        public float AttenuationDecibels => SafeLevel(_attenuationDecibels);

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

        public SfxVariant() { }

        public SfxVariant(AudioClip clip, float startTimeSeconds = 0f)
            : this(clip, startTimeSeconds, 0f) { }

        public SfxVariant(AudioClip clip, float startTimeSeconds, float attenuationDecibels)
        {
            _clip = clip;
            _startTimeSeconds = startTimeSeconds;
            _attenuationDecibels = SafeLevel(attenuationDecibels);
        }

        /// <summary>Builds a synthetic take driven by <paramref name="recipe"/>.</summary>
        public static SfxVariant FromRecipe(SfxRenderRecipe recipe, float startTimeSeconds = 0f, float attenuationDecibels = 0f)
        {
            return new SfxVariant
            {
                _recipe = recipe,
                _startTimeSeconds = startTimeSeconds,
                _attenuationDecibels = SafeLevel(attenuationDecibels),
            };
        }

        /// <summary>
        /// Derives <paramref name="variantCount"/> deterministic synthetic takes from <paramref name="baseRecipe"/> by
        /// sampling each valid entry in <paramref name="variationRanges"/> with an independent per-variant, per-parameter
        /// seed.
        /// </summary>
        public static SfxVariant[] FromRecipeVariations(
            SfxRenderRecipe baseRecipe,
            int variantCount,
            IReadOnlyList<SfxRenderKnobRange> variationRanges = null,
            float startTimeSeconds = 0f,
            float attenuationDecibels = 0f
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

            for (int variantIndex = 0; variantIndex < variantCount; ++variantIndex)
            {
                ulong variantSeed = SfxRandomSeeds.Derive(baseRecipe.Seed, variantTag, (ulong)variantIndex);
                List<SfxRenderKnob> knobs = new(baseKnobCount);
                if (baseKnobs != null)
                {
                    foreach (SfxRenderKnob knob in baseKnobs)
                    {
                        knobs.Add(knob);
                    }
                }

                if (variationRanges != null)
                {
                    foreach (SfxRenderKnobRange range in variationRanges.AsDxAudioEnumerable())
                    {
                        if (!range.IsValid)
                        {
                            continue;
                        }

                        ulong rangeSeed = SfxRandomSeeds.Derive(variantSeed, SfxRandomSeeds.Fnv1a64(range.NodePath), SfxRandomSeeds.Fnv1a64(range.ParameterKey));
                        SfxXoshiro256StarStar rng = new(rangeSeed);
                        float sampled = range.Sample((float)rng.NextDouble());
                        UpsertKnob(knobs, new SfxRenderKnob(range.NodePath, range.ParameterKey, sampled));
                    }
                }

                SfxRenderRecipe derived = new(
                    baseRecipe.Graph,
                    variantSeed,
                    baseRecipe.LengthSeconds,
                    knobs,
                    baseRecipe.AttenuationDecibels,
                    baseRecipe.SampleRate,
                    baseRecipe.Channels
                );
                variants[variantIndex] = FromRecipe(derived, startTimeSeconds, attenuationDecibels);
            }

            return variants;
        }

        private static void UpsertKnob(List<SfxRenderKnob> knobs, SfxRenderKnob updated)
        {
            bool replaced = false;
            for (int index = 0; index < knobs.Count; )
            {
                SfxRenderKnob existing = knobs[index];
                if (
                    string.Equals(existing.NodePath, updated.NodePath, StringComparison.Ordinal)
                    && string.Equals(existing.ParameterKey, updated.ParameterKey, StringComparison.Ordinal)
                )
                {
                    if (!replaced)
                    {
                        knobs[index] = updated;
                        replaced = true;
                        ++index;
                    }
                    else
                    {
                        knobs.RemoveAt(index);
                    }
                }
                else
                {
                    ++index;
                }
            }

            if (!replaced)
            {
                knobs.Add(updated);
            }
        }

        private static float SafeLevel(float decibels)
        {
            return AudioMath.IsFinite(decibels) ? AudioMath.Clamp(decibels, SfxVariation.MinimumLevelDecibels, 0f) : 0f;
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

        public static float Clamped(float clipLengthSeconds, float authoredSeconds)
        {
            if (authoredSeconds <= 0f)
            {
                return 0f;
            }

            float latestStart = Mathf.Max(0f, clipLengthSeconds - MinimumAudibleSeconds);
            return Mathf.Clamp(authoredSeconds, 0f, latestStart);
        }
    }
}
