namespace WallstopStudios.DxAudio.Editor
{
    using System;
    using System.Collections.Generic;
    using UnityEditor;
    using UnityEngine;
    using UnityEngine.Audio;
    using Object = UnityEngine.Object;

    /// <summary>A draft of one cue. Edit the list and settings, then apply them together with Undo.</summary>
    /// <remarks>
    /// Start from the current cue. To add an empty slot use <c>new SfxVariant()</c>. To reorder
    /// or replace a take, edit <see cref="Takes"/>. Read a fresh draft after applying or undoing.
    /// </remarks>
    public sealed class SfxCueEdit
    {
        public readonly SfxCue Target;
        public readonly List<SfxVariant> Takes;
        public string Key;
        public float Volume;
        public float PitchJitter;
        public SfxVariation Variation;
        public float MinimumIntervalSeconds;
        public SfxPriority Priority;
        public bool IsLooping;
        public bool IgnoresListenerPause;
        public AudioMixerGroup MixerGroupOverride;
        public float SpatialBlend;
        public float FalloffStartUnits;
        public float FalloffEndUnits;
        public bool IsHeardCentred;
        public SfxCue FollowsTakeOf;
        public DspChainAsset Chain;
        public DspGraphAsset Graph;

        private readonly int _revision;
        private readonly string _snapshot;

        /// <summary>Copies the authored settings of a live cue. Leaves the asset untouched.</summary>
        public SfxCueEdit(SfxCue cue)
        {
            if (cue == null)
            {
                throw new ArgumentNullException(nameof(cue));
            }

            Target = cue;
            _revision = cue.TakeRevision;
            _snapshot = EditorJsonUtility.ToJson(cue);
            Takes = new List<SfxVariant>(cue.Variants);
            Key = cue.Key;
            Volume = cue.Volume;
            PitchJitter = cue.PitchJitter;
            Variation = cue.Variation;
            MinimumIntervalSeconds = cue.MinimumIntervalSeconds;
            Priority = cue.Priority;
            IsLooping = cue.IsLooping;
            IgnoresListenerPause = cue.IgnoresListenerPause;
            MixerGroupOverride = cue.MixerGroupOverride;
            SpatialBlend = cue.SpatialBlend;
            FalloffStartUnits = cue.FalloffStartUnits;
            FalloffEndUnits = cue.AuthoredFalloffEndUnits;
            IsHeardCentred = cue.IsHeardCentred;
            FollowsTakeOf = cue.FollowsTakeOf;
            Chain = cue.Chain;
            Graph = cue.Graph;
        }

        private static bool InRange(float value, float maximum)
        {
            return 0f <= value && value <= maximum;
        }

        /// <summary>Read Studio's linear 3D falloff before spatial blending, using the draft distances.</summary>
        /// <returns>False for a 2D cue, invalid range or invalid distance.</returns>
        public bool TryGetSpatialGain(float distance, out float gain)
        {
            if (
                !(
                    0f < SpatialBlend
                    && SpatialBlend <= 1f
                    && 0f <= distance
                    && AudioMath.IsFinite(distance)
                    && 0f <= FalloffStartUnits
                    && FalloffStartUnits < FalloffEndUnits
                    && AudioMath.IsFinite(FalloffEndUnits)
                )
            )
            {
                gain = 0f;
                return false;
            }

            gain = StudioVariation.SpatialGain(FalloffStartUnits, FalloffEndUnits, distance);
            return true;
        }

        /// <summary>Appends clips in order at full gain, including repeats. Skips missing clips.</summary>
        public void AddClips(IReadOnlyList<AudioClip> clips)
        {
            SfxCue.AppendClips(Takes, clips);
        }

        /// <summary>
        /// Applies the draft in the current Undo group. A missing or changed target or an invalid
        /// setting returns false and an explanation. Save the asset separately when ready.
        /// </summary>
        public bool TryApply(out string error)
        {
            if (Target == null || Target.TakeRevision != _revision || !string.Equals(EditorJsonUtility.ToJson(Target), _snapshot, StringComparison.Ordinal))
            {
                error = "The cue has changed or was removed. Start with a fresh draft.";
                return false;
            }
            if (Variation.HasInvalidBounds || !InRange(PitchJitter, 0.5f))
            {
                error = "Use ordered variation ranges within their limits and pitch jitter from 0 to 0.5.";
                return false;
            }
            if (!InRange(Volume, 1f) || !InRange(SpatialBlend, 1f))
            {
                error = "Use volume and spatial blend from 0 to 1.";
                return false;
            }
            if (!InRange(MinimumIntervalSeconds, float.MaxValue))
            {
                error = "Set MinimumIntervalSeconds to a finite, nonnegative number.";
                return false;
            }
            if (!InRange(FalloffStartUnits, FalloffEndUnits) || !AudioMath.IsFinite(FalloffEndUnits))
            {
                error = "Use finite, nonnegative distances. FalloffEndUnits must be at least FalloffStartUnits.";
                return false;
            }
            if (Priority is not (SfxPriority.Low or SfxPriority.Medium or SfxPriority.High) || FollowsTakeOf == Target)
            {
                error = "Use a known priority and only follow another cue.";
                return false;
            }
            for (int index = 0; index < Takes.Count; ++index)
            {
                SfxVariant take = Takes[index];
                if (take == null || !InRange(take.StartTimeSeconds, float.MaxValue))
                {
                    error = $"Take {index + 1} needs a variant and a finite, nonnegative start time.";
                    return false;
                }
            }

            SfxCue draft = SfxCue.CreateWithVariation(
                Takes,
                Variation,
                Key,
                Priority,
                MinimumIntervalSeconds,
                IsLooping,
                Volume,
                PitchJitter,
                SpatialBlend,
                FalloffStartUnits,
                FalloffEndUnits,
                IsHeardCentred,
                FollowsTakeOf,
                IgnoresListenerPause,
                MixerGroupOverride,
                Chain,
                Graph
            );
            try
            {
                using SerializedObject asset = new(Target);
                using SerializedObject source = new(draft);
                SerializedProperty field = source.GetIterator();
                bool enterChildren = true;
                while (field.NextVisible(enterChildren))
                {
                    enterChildren = false;
                    if (field.name.StartsWith("_", StringComparison.Ordinal))
                    {
                        asset.CopyFromSerializedProperty(field);
                    }
                }
                Undo.SetCurrentGroupName("Edit SFX cue");
                asset.ApplyModifiedProperties();
                error = null;
                return true;
            }
            finally
            {
                Object.DestroyImmediate(draft);
            }
        }
    }
}
