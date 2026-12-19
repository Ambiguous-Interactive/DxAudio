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
            DxAudioHashCode hash = new();
            hash.Add(variation.UsePitchCents);
            hash.Add(variation.MinimumPitchCents);
            hash.Add(variation.MaximumPitchCents);
            hash.Add(variation.MinimumAttenuationDecibels);
            hash.Add(variation.MaximumAttenuationDecibels);
            hash.Add(variation.UseShuffle);
            hash.Add(variation.UseLowPass);
            hash.Add(variation.MinimumLowPassHertz);
            hash.Add(variation.MaximumLowPassHertz);
            return hash.ToHashCode();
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
            DxAudioHashCode hash = new();
            hash.AddReference(Variants);
            hash.Add(Key);
            hash.Add((int)Priority);
            hash.Add(MinimumIntervalSeconds);
            hash.Add(Loop);
            hash.Add(Volume);
            hash.Add(PitchJitter);
            hash.Add(VariationHashCode(Variation));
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
