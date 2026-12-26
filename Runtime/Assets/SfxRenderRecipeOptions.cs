namespace WallstopStudios.DxAudio
{
    using System;
    using System.Collections.Generic;

    /// <summary>What <see cref="SfxRenderRecipe(in SfxRenderRecipeOptions)"/> builds a recipe from.</summary>
    /// <remarks>
    /// <see cref="Default"/> and <c>new SfxRenderRecipeOptions()</c> are the same value, which needs a <see cref="Graph"/> before it can render. A graph alone
    /// converts to options with every other default. Set any property, or chain <c>With*</c> methods, which each return a changed copy. A zero that you set
    /// replaces the default. The recipe copies the knobs, and options compare them by reference. <see cref="SfxRenderRecipe.HasValidFormat"/> reports a length,
    /// a sample rate or a channel count that cannot render.
    /// </remarks>
    public struct SfxRenderRecipeOptions : IEquatable<SfxRenderRecipeOptions>
    {
        /// <summary>Options with every default, the same as <c>new SfxRenderRecipeOptions()</c>.</summary>
        public static SfxRenderRecipeOptions Default => new();

        /// <inheritdoc cref="SfxRenderRecipe.Graph"/>
        public DspGraphAsset Graph { readonly get; set; }

        /// <summary>Fixes every random choice of the graph, so that the same seed renders the same take. The default is 1.</summary>
        public ulong Seed
        {
            readonly get => _seed ?? 1UL;
            set => _seed = value;
        }

        /// <inheritdoc cref="SfxRenderRecipe.LengthSeconds"/>
        public float LengthSeconds
        {
            readonly get => _lengthSeconds ?? SfxRenderRecipe.DefaultLengthSeconds;
            set => _lengthSeconds = value;
        }

        /// <inheritdoc cref="SfxRenderRecipe.SampleRate"/>
        public int SampleRate { readonly get; set; }

        /// <inheritdoc cref="SfxRenderRecipe.Channels"/>
        public int Channels { readonly get; set; }

        /// <inheritdoc cref="SfxRenderRecipe.AttenuationDecibels"/>
        public float AttenuationDecibels { readonly get; set; }

        /// <summary>The graph parameters to set before the first frame. Null is none.</summary>
        public IEnumerable<SfxRenderKnob> Knobs { readonly get; set; }

        private ulong? _seed;
        private float? _lengthSeconds;

        /// <summary>Creates options for <paramref name="graph"/> with every other default.</summary>
        public SfxRenderRecipeOptions(DspGraphAsset graph)
        {
            this = new();
            Graph = graph;
        }

        /// <summary>Makes <c>new SfxRenderRecipe(graph)</c> the recipe of <paramref name="graph"/> with every other default.</summary>
        public static implicit operator SfxRenderRecipeOptions(DspGraphAsset graph)
        {
            return new SfxRenderRecipeOptions(graph);
        }

        public readonly SfxRenderRecipeOptions WithGraph(DspGraphAsset graph)
        {
            SfxRenderRecipeOptions copy = this;
            copy.Graph = graph;
            return copy;
        }

        public readonly SfxRenderRecipeOptions WithSeed(ulong seed)
        {
            SfxRenderRecipeOptions copy = this;
            copy.Seed = seed;
            return copy;
        }

        public readonly SfxRenderRecipeOptions WithLengthSeconds(float lengthSeconds)
        {
            SfxRenderRecipeOptions copy = this;
            copy.LengthSeconds = lengthSeconds;
            return copy;
        }

        public readonly SfxRenderRecipeOptions WithSampleRate(int sampleRate)
        {
            SfxRenderRecipeOptions copy = this;
            copy.SampleRate = sampleRate;
            return copy;
        }

        public readonly SfxRenderRecipeOptions WithChannels(int channels)
        {
            SfxRenderRecipeOptions copy = this;
            copy.Channels = channels;
            return copy;
        }

        public readonly SfxRenderRecipeOptions WithAttenuationDecibels(float attenuationDecibels)
        {
            SfxRenderRecipeOptions copy = this;
            copy.AttenuationDecibels = attenuationDecibels;
            return copy;
        }

        public readonly SfxRenderRecipeOptions WithKnobs(IEnumerable<SfxRenderKnob> knobs)
        {
            SfxRenderRecipeOptions copy = this;
            copy.Knobs = knobs;
            return copy;
        }

        public readonly bool Equals(SfxRenderRecipeOptions other)
        {
            return Graph == other.Graph
                && Seed == other.Seed
                && LengthSeconds.Equals(other.LengthSeconds)
                && SampleRate == other.SampleRate
                && Channels == other.Channels
                && AttenuationDecibels.Equals(other.AttenuationDecibels)
                && ReferenceEquals(Knobs, other.Knobs);
        }

        public override readonly bool Equals(object obj)
        {
            return obj is SfxRenderRecipeOptions other && Equals(other);
        }

        public override readonly int GetHashCode()
        {
            DxAudioHashCode hash = new();
            hash.Add(Graph);
            hash.Add(Seed);
            hash.Add(LengthSeconds);
            hash.Add(SampleRate);
            hash.Add(Channels);
            hash.Add(AttenuationDecibels);
            hash.AddReference(Knobs);
            return hash.ToHashCode();
        }
    }
}
