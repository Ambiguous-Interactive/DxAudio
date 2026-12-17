namespace WallstopStudios.DxAudio
{
    using System.Collections.Generic;
    using UnityEngine.Audio;

    /// <summary>Additive authoring options for <see cref="SfxCue.Create(in SfxCueOptions)"/>.</summary>
    /// <remarks>
    /// Both <see cref="Default"/> and an uninitialized <c>new SfxCueOptions()</c> match the default
    /// values of <c>SfxCue.Create</c>. Assign any property explicitly, including zero, to
    /// override its default.
    /// </remarks>
    public struct SfxCueOptions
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
    }
}
