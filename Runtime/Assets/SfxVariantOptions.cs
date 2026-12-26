namespace WallstopStudios.DxAudio
{
    using System;
    using UnityEngine;

    /// <summary>What <see cref="SfxVariant(in SfxVariantOptions)"/> builds a take from.</summary>
    /// <remarks>
    /// <see cref="Default"/> and <c>new SfxVariantOptions()</c> are the same value, which makes an empty slot that a cue skips. A clip or a recipe alone converts
    /// to options with every other default. Set any property, or chain <c>With*</c> methods, which each return a changed copy. With both a
    /// <see cref="Clip"/> and a <see cref="Recipe"/>, the clip plays. Options compare the recipe by reference.
    /// </remarks>
    public struct SfxVariantOptions : IEquatable<SfxVariantOptions>
    {
        /// <summary>Options with every default, the same as <c>new SfxVariantOptions()</c>.</summary>
        public static SfxVariantOptions Default => new();

        /// <summary>The recording that plays, or null to play the <see cref="Recipe"/>.</summary>
        public AudioClip Clip { readonly get; set; }

        /// <inheritdoc cref="SfxVariant.Recipe"/>
        public SfxRenderRecipe Recipe { readonly get; set; }

        /// <summary>Where playback begins, in seconds. It skips the silence at the start of a recording.</summary>
        public float StartTimeSeconds { readonly get; set; }

        /// <inheritdoc cref="SfxVariant.AttenuationDecibels"/>
        public float AttenuationDecibels { readonly get; set; }

        /// <inheritdoc cref="SfxVariant.Context"/>
        public string Context { readonly get; set; }

        /// <summary>Creates options for <paramref name="clip"/> with every other default.</summary>
        public SfxVariantOptions(AudioClip clip)
        {
            this = new();
            Clip = clip;
        }

        /// <summary>Creates options for <paramref name="recipe"/> with every other default.</summary>
        public SfxVariantOptions(SfxRenderRecipe recipe)
        {
            this = new();
            Recipe = recipe;
        }

        /// <summary>Makes <c>new SfxVariant(clip)</c> the take of <paramref name="clip"/> with every other default.</summary>
        public static implicit operator SfxVariantOptions(AudioClip clip)
        {
            return new SfxVariantOptions(clip);
        }

        /// <summary>Makes <c>new SfxVariant(recipe)</c> the take of <paramref name="recipe"/> with every other default.</summary>
        public static implicit operator SfxVariantOptions(SfxRenderRecipe recipe)
        {
            return new SfxVariantOptions(recipe);
        }

        public readonly SfxVariantOptions WithClip(AudioClip clip)
        {
            SfxVariantOptions copy = this;
            copy.Clip = clip;
            return copy;
        }

        public readonly SfxVariantOptions WithRecipe(SfxRenderRecipe recipe)
        {
            SfxVariantOptions copy = this;
            copy.Recipe = recipe;
            return copy;
        }

        public readonly SfxVariantOptions WithStartTimeSeconds(float startTimeSeconds)
        {
            SfxVariantOptions copy = this;
            copy.StartTimeSeconds = startTimeSeconds;
            return copy;
        }

        public readonly SfxVariantOptions WithAttenuationDecibels(float attenuationDecibels)
        {
            SfxVariantOptions copy = this;
            copy.AttenuationDecibels = attenuationDecibels;
            return copy;
        }

        public readonly SfxVariantOptions WithContext(string context)
        {
            SfxVariantOptions copy = this;
            copy.Context = context;
            return copy;
        }

        public readonly bool Equals(SfxVariantOptions other)
        {
            return Clip == other.Clip
                && ReferenceEquals(Recipe, other.Recipe)
                && StartTimeSeconds.Equals(other.StartTimeSeconds)
                && AttenuationDecibels.Equals(other.AttenuationDecibels)
                && string.Equals(Context, other.Context, StringComparison.Ordinal);
        }

        public override readonly bool Equals(object obj)
        {
            return obj is SfxVariantOptions other && Equals(other);
        }

        public override readonly int GetHashCode()
        {
            DxAudioHashCode hash = new();
            hash.Add(Clip);
            hash.AddReference(Recipe);
            hash.Add(StartTimeSeconds);
            hash.Add(AttenuationDecibels);
            hash.Add(Context);
            return hash.ToHashCode();
        }
    }
}
