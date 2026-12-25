namespace WallstopStudios.DxAudio
{
    using System;
    using System.Collections.Generic;
    using UnityEngine.Audio;

    /// <summary>What <see cref="SfxCue.Create(in SfxCueOptions)"/> builds a cue from.</summary>
    /// <remarks>
    /// <see cref="Default"/> and <c>new SfxCueOptions()</c> are the same value: Medium priority, a minimum interval of
    /// 0.05 seconds, a volume of one, and a falloff from 10 to 40 units. Every other property is null, false, zero or a
    /// new <see cref="SfxVariation"/>. Assign any property or chain a fluent <c>With*</c> method to change it. Every
    /// <c>With*</c> method returns a modified copy without mutating the source value.
    /// </remarks>
    public struct SfxCueOptions : IEquatable<SfxCueOptions>
    {
        /// <summary>Options with every default, the same as <c>new SfxCueOptions()</c>.</summary>
        public static SfxCueOptions Default => new();

        public IEnumerable<SfxVariant> Variants { readonly get; set; }

        public string Key { readonly get; set; }

        public SfxPriority Priority
        {
            readonly get => _priority ?? SfxPriority.Medium;
            set => _priority = value;
        }

        public float MinimumIntervalSeconds
        {
            readonly get => _minimumIntervalSeconds ?? SfxCue.DefaultMinimumIntervalSeconds;
            set => _minimumIntervalSeconds = value;
        }

        public bool Loop { readonly get; set; }

        public float Volume
        {
            readonly get => _volume ?? 1f;
            set => _volume = value;
        }

        public float PitchJitter { readonly get; set; }

        public SfxVariation Variation { readonly get; set; }

        public float SpatialBlend { readonly get; set; }

        public float FalloffStartUnits
        {
            readonly get => _falloffStartUnits ?? SfxCue.DefaultFalloffStartUnits;
            set => _falloffStartUnits = value;
        }

        public float FalloffEndUnits
        {
            readonly get => _falloffEndUnits ?? SfxCue.DefaultFalloffEndUnits;
            set => _falloffEndUnits = value;
        }

        public bool HeardCentred { readonly get; set; }

        public SfxCue FollowsTakeOf { readonly get; set; }

        public bool IgnoresListenerPause { readonly get; set; }

        public AudioMixerGroup MixerGroupOverride { readonly get; set; }

        public DspChainAsset Chain { readonly get; set; }

        public DspGraphAsset Graph { readonly get; set; }

        private SfxPriority? _priority;
        private float? _minimumIntervalSeconds;
        private float? _volume;
        private float? _falloffStartUnits;
        private float? _falloffEndUnits;

        /// <summary>Creates cue options pre-populated with <paramref name="variants"/> and default settings.</summary>
        public SfxCueOptions(IEnumerable<SfxVariant> variants)
        {
            this = new();
            Variants = variants;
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
                && Variation.Equals(other.Variation)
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
            DxAudioHashCode hash = new();
            hash.AddReference(Variants);
            hash.Add(Key);
            hash.Add((int)Priority);
            hash.Add(MinimumIntervalSeconds);
            hash.Add(Loop);
            hash.Add(Volume);
            hash.Add(PitchJitter);
            hash.Add(Variation.GetHashCode());
            hash.Add(SpatialBlend);
            hash.Add(FalloffStartUnits);
            hash.Add(FalloffEndUnits);
            hash.Add(HeardCentred);
            hash.Add(FollowsTakeOf);
            hash.Add(IgnoresListenerPause);
            hash.Add(MixerGroupOverride);
            hash.Add(Chain);
            hash.Add(Graph);
            return hash.ToHashCode();
        }
    }
}
