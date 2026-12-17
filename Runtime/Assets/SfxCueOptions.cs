namespace WallstopStudios.DxAudio
{
    using System;
    using System.Collections.Generic;
    using System.Runtime.CompilerServices;
    using UnityEngine.Audio;

    /// <summary>Additive authoring options for <see cref="SfxCue.Create(in SfxCueOptions)"/>.</summary>
    /// <remarks>
    /// Both <see cref="Default"/> and an uninitialized <c>new SfxCueOptions()</c> match the default
    /// values of <c>SfxCue.Create</c>. Assign any property explicitly or chain a fluent <c>With*</c>
    /// method, including false or zero, to override its default. Every <c>With*</c> method returns a
    /// modified copy without mutating the source value.
    /// </remarks>
    public struct SfxCueOptions : IEquatable<SfxCueOptions>
    {
        /// <summary>Options matching the default parameters of <c>SfxCue.Create</c>.</summary>
        public static SfxCueOptions Default => new();

        public IEnumerable<SfxVariant> Variants
        {
            readonly get => _variants;
            set => _variants = value;
        }

        public string Key
        {
            readonly get => _key;
            set => _key = value;
        }

        public SfxPriority Priority
        {
            readonly get => _hasPriority ? _priority : SfxPriority.Medium;
            set
            {
                _priority = value;
                _hasPriority = true;
            }
        }

        public float MinimumIntervalSeconds
        {
            readonly get => _hasMinimumIntervalSeconds ? _minimumIntervalSeconds : SfxCue.DefaultMinimumIntervalSeconds;
            set
            {
                _minimumIntervalSeconds = value;
                _hasMinimumIntervalSeconds = true;
            }
        }

        public bool Loop
        {
            readonly get => _loop;
            set => _loop = value;
        }

        public float Volume
        {
            readonly get => _hasVolume ? _volume : 1f;
            set
            {
                _volume = value;
                _hasVolume = true;
            }
        }

        public float PitchJitter
        {
            readonly get => _pitchJitter;
            set => _pitchJitter = value;
        }

        public SfxVariation Variation
        {
            readonly get => _variation;
            set => _variation = value;
        }

        public float SpatialBlend
        {
            readonly get => _spatialBlend;
            set => _spatialBlend = value;
        }

        public float FalloffStartUnits
        {
            readonly get => _hasFalloffStartUnits ? _falloffStartUnits : SfxCue.DefaultFalloffStartUnits;
            set
            {
                _falloffStartUnits = value;
                _hasFalloffStartUnits = true;
            }
        }

        public float FalloffEndUnits
        {
            readonly get => _hasFalloffEndUnits ? _falloffEndUnits : SfxCue.DefaultFalloffEndUnits;
            set
            {
                _falloffEndUnits = value;
                _hasFalloffEndUnits = true;
            }
        }

        public bool HeardCentred
        {
            readonly get => _heardCentred;
            set => _heardCentred = value;
        }

        public SfxCue FollowsTakeOf
        {
            readonly get => _followsTakeOf;
            set => _followsTakeOf = value;
        }

        public bool IgnoresListenerPause
        {
            readonly get => _ignoresListenerPause;
            set => _ignoresListenerPause = value;
        }

        public AudioMixerGroup MixerGroupOverride
        {
            readonly get => _mixerGroupOverride;
            set => _mixerGroupOverride = value;
        }

        public DspChainAsset Chain
        {
            readonly get => _chain;
            set => _chain = value;
        }

        public DspGraphAsset Graph
        {
            readonly get => _graph;
            set => _graph = value;
        }

        private IEnumerable<SfxVariant> _variants;
        private string _key;
        private SfxPriority _priority;
        private float _minimumIntervalSeconds;
        private float _volume;
        private float _pitchJitter;
        private SfxVariation _variation;
        private float _spatialBlend;
        private float _falloffStartUnits;
        private float _falloffEndUnits;
        private SfxCue _followsTakeOf;
        private AudioMixerGroup _mixerGroupOverride;
        private DspChainAsset _chain;
        private DspGraphAsset _graph;
        private bool _loop;
        private bool _heardCentred;
        private bool _ignoresListenerPause;
        private bool _hasPriority;
        private bool _hasMinimumIntervalSeconds;
        private bool _hasVolume;
        private bool _hasFalloffStartUnits;
        private bool _hasFalloffEndUnits;

        /// <summary>Creates cue options pre-populated with <paramref name="variants"/> and default settings.</summary>
        public SfxCueOptions(IEnumerable<SfxVariant> variants)
        {
            this = new();
            _variants = variants;
        }

        private static bool VariationEquals(in SfxVariation left, in SfxVariation right)
        {
            return left.UsePitchCents == right.UsePitchCents
                && left.MinimumPitchCents.Equals(right.MinimumPitchCents)
                && left.MaximumPitchCents.Equals(right.MaximumPitchCents)
                && left.MinimumAttenuationDecibels.Equals(right.MinimumAttenuationDecibels)
                && left.MaximumAttenuationDecibels.Equals(right.MaximumAttenuationDecibels)
                && left.UseShuffle == right.UseShuffle
                && left.UseLowPass == right.UseLowPass
                && left.MinimumLowPassHertz.Equals(right.MinimumLowPassHertz)
                && left.MaximumLowPassHertz.Equals(right.MaximumLowPassHertz);
        }

        private static int VariationHashCode(in SfxVariation variation)
        {
            unchecked
            {
                int hash = variation.UsePitchCents.GetHashCode();
                hash = (hash * 397) ^ variation.MinimumPitchCents.GetHashCode();
                hash = (hash * 397) ^ variation.MaximumPitchCents.GetHashCode();
                hash = (hash * 397) ^ variation.MinimumAttenuationDecibels.GetHashCode();
                hash = (hash * 397) ^ variation.MaximumAttenuationDecibels.GetHashCode();
                hash = (hash * 397) ^ variation.UseShuffle.GetHashCode();
                hash = (hash * 397) ^ variation.UseLowPass.GetHashCode();
                hash = (hash * 397) ^ variation.MinimumLowPassHertz.GetHashCode();
                return (hash * 397) ^ variation.MaximumLowPassHertz.GetHashCode();
            }
        }

        public readonly SfxCueOptions WithVariants(IEnumerable<SfxVariant> variants)
        {
            SfxCueOptions copy = this;
            copy.Variants = variants;
            return copy;
        }

        public readonly SfxCueOptions WithKey(string key)
        {
            SfxCueOptions copy = this;
            copy.Key = key;
            return copy;
        }

        public readonly SfxCueOptions WithPriority(SfxPriority priority)
        {
            SfxCueOptions copy = this;
            copy.Priority = priority;
            return copy;
        }

        public readonly SfxCueOptions WithMinimumIntervalSeconds(float minimumIntervalSeconds)
        {
            SfxCueOptions copy = this;
            copy.MinimumIntervalSeconds = minimumIntervalSeconds;
            return copy;
        }

        public readonly SfxCueOptions WithLoop(bool loop = true)
        {
            SfxCueOptions copy = this;
            copy.Loop = loop;
            return copy;
        }

        public readonly SfxCueOptions WithVolume(float volume)
        {
            SfxCueOptions copy = this;
            copy.Volume = volume;
            return copy;
        }

        public readonly SfxCueOptions WithPitchJitter(float pitchJitter)
        {
            SfxCueOptions copy = this;
            copy.PitchJitter = pitchJitter;
            return copy;
        }

        public readonly SfxCueOptions WithVariation(in SfxVariation variation)
        {
            SfxCueOptions copy = this;
            copy.Variation = variation;
            return copy;
        }

        public readonly SfxCueOptions WithSpatialBlend(float spatialBlend)
        {
            SfxCueOptions copy = this;
            copy.SpatialBlend = spatialBlend;
            return copy;
        }

        public readonly SfxCueOptions WithFalloffStartUnits(float falloffStartUnits)
        {
            SfxCueOptions copy = this;
            copy.FalloffStartUnits = falloffStartUnits;
            return copy;
        }

        public readonly SfxCueOptions WithFalloffEndUnits(float falloffEndUnits)
        {
            SfxCueOptions copy = this;
            copy.FalloffEndUnits = falloffEndUnits;
            return copy;
        }

        public readonly SfxCueOptions WithHeardCentred(bool heardCentred = true)
        {
            SfxCueOptions copy = this;
            copy.HeardCentred = heardCentred;
            return copy;
        }

        public readonly SfxCueOptions WithFollowsTakeOf(SfxCue followsTakeOf)
        {
            SfxCueOptions copy = this;
            copy.FollowsTakeOf = followsTakeOf;
            return copy;
        }

        public readonly SfxCueOptions WithIgnoresListenerPause(bool ignoresListenerPause = true)
        {
            SfxCueOptions copy = this;
            copy.IgnoresListenerPause = ignoresListenerPause;
            return copy;
        }

        public readonly SfxCueOptions WithMixerGroupOverride(AudioMixerGroup mixerGroupOverride)
        {
            SfxCueOptions copy = this;
            copy.MixerGroupOverride = mixerGroupOverride;
            return copy;
        }

        public readonly SfxCueOptions WithChain(DspChainAsset chain)
        {
            SfxCueOptions copy = this;
            copy.Chain = chain;
            return copy;
        }

        public readonly SfxCueOptions WithGraph(DspGraphAsset graph)
        {
            SfxCueOptions copy = this;
            copy.Graph = graph;
            return copy;
        }

        public readonly bool Equals(SfxCueOptions other)
        {
            return ReferenceEquals(Variants, other.Variants)
                && string.Equals(Key, other.Key, StringComparison.Ordinal)
                && Priority == other.Priority
                && MinimumIntervalSeconds.Equals(other.MinimumIntervalSeconds)
                && Loop == other.Loop
                && Volume.Equals(other.Volume)
                && PitchJitter.Equals(other.PitchJitter)
                && VariationEquals(Variation, other.Variation)
                && SpatialBlend.Equals(other.SpatialBlend)
                && FalloffStartUnits.Equals(other.FalloffStartUnits)
                && FalloffEndUnits.Equals(other.FalloffEndUnits)
                && HeardCentred == other.HeardCentred
                && FollowsTakeOf == other.FollowsTakeOf
                && IgnoresListenerPause == other.IgnoresListenerPause
                && MixerGroupOverride == other.MixerGroupOverride
                && Chain == other.Chain
                && Graph == other.Graph;
        }

        public override readonly bool Equals(object obj)
        {
            return obj is SfxCueOptions other && Equals(other);
        }

        public override readonly int GetHashCode()
        {
            unchecked
            {
                int hash = Variants != null ? RuntimeHelpers.GetHashCode(Variants) : 0;
                hash = (hash * 397) ^ (Key != null ? StringComparer.Ordinal.GetHashCode(Key) : 0);
                hash = (hash * 397) ^ (int)Priority;
                hash = (hash * 397) ^ MinimumIntervalSeconds.GetHashCode();
                hash = (hash * 397) ^ Loop.GetHashCode();
                hash = (hash * 397) ^ Volume.GetHashCode();
                hash = (hash * 397) ^ PitchJitter.GetHashCode();
                hash = (hash * 397) ^ VariationHashCode(Variation);
                hash = (hash * 397) ^ SpatialBlend.GetHashCode();
                hash = (hash * 397) ^ FalloffStartUnits.GetHashCode();
                hash = (hash * 397) ^ FalloffEndUnits.GetHashCode();
                hash = (hash * 397) ^ HeardCentred.GetHashCode();
                hash = (hash * 397) ^ (FollowsTakeOf != null ? FollowsTakeOf.GetHashCode() : 0);
                hash = (hash * 397) ^ IgnoresListenerPause.GetHashCode();
                hash = (hash * 397) ^ (MixerGroupOverride != null ? MixerGroupOverride.GetHashCode() : 0);
                hash = (hash * 397) ^ (Chain != null ? Chain.GetHashCode() : 0);
                return (hash * 397) ^ (Graph != null ? Graph.GetHashCode() : 0);
            }
        }
    }
}
