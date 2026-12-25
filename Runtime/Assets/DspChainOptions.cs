namespace WallstopStudios.DxAudio
{
    using System;
    using System.Collections.Generic;

    /// <summary>What <see cref="DspChainAsset.Create(in DspChainOptions)"/> builds a chain from, as in <c>DspChainAsset.Create(new(filter, delay))</c>.</summary>
    /// <remarks><see cref="Default"/> and <c>new DspChainOptions()</c> are the same value: a chain with no effects, which changes nothing.</remarks>
    public struct DspChainOptions : IEquatable<DspChainOptions>
    {
        /// <summary>Options with every default, the same as <c>new DspChainOptions()</c>.</summary>
        public static DspChainOptions Default => new();

        /// <summary>The effects in the order the signal meets them, which the asset copies. Null is an empty chain. Options compare this list by reference.</summary>
        public IEnumerable<DspEffectAsset> Effects { readonly get; set; }

        /// <summary>Creates options with <paramref name="effects"/>, in the order the signal meets them.</summary>
        public DspChainOptions(params DspEffectAsset[] effects)
        {
            Effects = effects;
        }

        /// <summary>Creates options with a list of <paramref name="effects"/>, in the order the signal meets them.</summary>
        public DspChainOptions(IEnumerable<DspEffectAsset> effects)
        {
            Effects = effects;
        }

        public readonly DspChainOptions WithEffects(IEnumerable<DspEffectAsset> effects)
        {
            DspChainOptions copy = this;
            copy.Effects = effects;
            return copy;
        }

        public readonly bool Equals(DspChainOptions other)
        {
            return ReferenceEquals(Effects, other.Effects);
        }

        public override readonly bool Equals(object obj)
        {
            return obj is DspChainOptions other && Equals(other);
        }

        public override readonly int GetHashCode()
        {
            DxAudioHashCode hash = new();
            hash.AddReference(Effects);
            return hash.ToHashCode();
        }
    }
}
