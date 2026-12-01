namespace WallstopStudios.DxAudio
{
    using System;
    using System.Collections.Generic;
    using UnityEngine;

    /// <summary>Describes how to synthesize an <see cref="AudioClip"/> from a <see cref="DspGraphAsset"/> at warm-up.</summary>
    /// <remarks>
    /// Stored optionally on <see cref="SfxVariant"/>. Legacy clip-only variants deserialize with <see cref="IsConfigured"/>
    /// set to <see langword="false"/> so published assets stay unchanged.
    /// </remarks>
    [Serializable]
    public sealed class SfxRenderRecipe
    {
        /// <summary>Default clip duration in seconds when creating a recipe in code.</summary>
        public const float DefaultLengthSeconds = 0.5f;

        /// <summary>Shortest render length accepted for a warm-up clip, in seconds.</summary>
        public const float MinimumLengthSeconds = 0.001f;

        /// <summary>Longest render length accepted for a warm-up clip, in seconds.</summary>
        public const float MaximumLengthSeconds = 60f;

        /// <summary>Default sample rate in hertz used when <see cref="SampleRate"/> is zero.</summary>
        public const int DefaultSampleRate = DspGraphAsset.ReferenceSampleRate;

        /// <summary>Lowest explicit sample rate accepted for a recipe, in hertz.</summary>
        public const int MinimumSampleRate = 8_000;

        /// <summary>Highest explicit sample rate accepted for a recipe, in hertz.</summary>
        public const int MaximumSampleRate = 192_000;

        /// <summary>Default channel count used when <see cref="Channels"/> is zero.</summary>
        public const int DefaultChannels = 1;

        /// <summary>Highest channel count accepted for a recipe.</summary>
        public const int MaximumChannels = 2;

        /// <summary>Whether this recipe was explicitly enabled on its variant.</summary>
        public bool IsEnabled => _enabled;

        /// <summary>Whether this recipe carries authored synthesis intent.</summary>
        public bool IsConfigured => _enabled;

        /// <summary>Source-rooted graph asset rendered into the clip.</summary>
        public DspGraphAsset Graph => _graph;

        /// <summary>Deterministic root seed passed to <see cref="DspRenderer"/>.</summary>
        public ulong Seed => _seed;

        /// <summary>Clip duration to render, in seconds.</summary>
        public float LengthSeconds => _lengthSeconds;

        /// <summary>Authored sample rate in hertz, or zero to use <see cref="DefaultSampleRate"/>.</summary>
        public int SampleRate => _sampleRate;

        /// <summary>Effective sample rate in hertz used during rendering.</summary>
        public int ResolvedSampleRate => _sampleRate == 0 ? DefaultSampleRate : _sampleRate;

        /// <summary>Authored channel count, or zero to use <see cref="DefaultChannels"/>.</summary>
        public int Channels => _channels;

        /// <summary>Effective channel count used during rendering.</summary>
        public int ResolvedChannels => _channels == 0 ? DefaultChannels : _channels;

        /// <summary>Level reduction baked into the rendered clip PCM, in decibels.</summary>
        public float AttenuationDecibels => SafeAttenuation(_attenuationDecibels);

        /// <summary>Static frame-zero parameter overrides applied before rendering.</summary>
        public IReadOnlyList<SfxRenderKnob> Knobs => _knobs;

        /// <summary>Whether the authored length, sample rate, and channel count fall inside supported bounds.</summary>
        public bool HasValidFormat
        {
            get
            {
                int rate = ResolvedSampleRate;
                int channels = ResolvedChannels;
                return AudioMath.IsFinite(_lengthSeconds)
                    && MinimumLengthSeconds <= _lengthSeconds
                    && _lengthSeconds <= MaximumLengthSeconds
                    && MinimumSampleRate <= rate
                    && rate <= MaximumSampleRate
                    && 1 <= channels
                    && channels <= MaximumChannels;
            }
        }

        /// <summary>Fast, allocation-free check for whether this recipe is enabled, has a graph, and has valid format bounds.</summary>
        public bool CanRender => _enabled && _graph != null && HasValidFormat;

        /// <summary>Number of frames produced when rendering this recipe, or zero when the format is invalid.</summary>
        public int TotalFrames
        {
            get
            {
                if (!HasValidFormat)
                {
                    return 0;
                }

                long frames = (long)Math.Round((double)_lengthSeconds * ResolvedSampleRate, MidpointRounding.AwayFromZero);
                if (frames < 1L)
                {
                    return 1;
                }

                long maxFrames = int.MaxValue / ResolvedChannels;
                return maxFrames < frames ? (int)maxFrames : (int)frames;
            }
        }

        /// <summary>Estimated 32-bit float PCM footprint of the rendered clip, in bytes.</summary>
        public long EstimatedPcmBytes => (long)TotalFrames * ResolvedChannels * sizeof(float);

        internal List<SfxRenderKnob> KnobsList => _knobs;

        [SerializeField]
        [Tooltip("Enable procedural clip synthesis for this take when no pre-baked AudioClip is assigned.")]
        private bool _enabled;

        [SerializeField]
        [Tooltip("Source-rooted DSP graph rendered into an AudioClip during warm-up.")]
        private DspGraphAsset _graph;

        [SerializeField]
        [Tooltip("Deterministic root seed for all stochastic sources in the graph.")]
        private ulong _seed;

        [Min(0f)]
        [SerializeField]
        [Tooltip("Rendered clip duration in seconds.")]
        private float _lengthSeconds = DefaultLengthSeconds;

        [Min(0)]
        [SerializeField]
        [Tooltip("Rendered sample rate in hertz. Zero uses the 48,000 Hz deterministic default.")]
        private int _sampleRate;

        [Range(0, MaximumChannels)]
        [SerializeField]
        [Tooltip("Rendered channel count. Zero uses mono (1 channel).")]
        private int _channels;

        [Range(SfxVariation.MinimumLevelDecibels, 0f)]
        [SerializeField]
        [Tooltip("Level reduction applied to the rendered clip PCM.")]
        private float _attenuationDecibels;

        [SerializeField]
        [Tooltip("Optional parameter overrides applied at frame zero before rendering.")]
        private List<SfxRenderKnob> _knobs = new();

        public SfxRenderRecipe() { }

        public SfxRenderRecipe(
            DspGraphAsset graph,
            ulong seed = 1UL,
            float lengthSeconds = DefaultLengthSeconds,
            IEnumerable<SfxRenderKnob> knobs = null,
            float attenuationDecibels = 0f,
            int sampleRate = 0,
            int channels = 0
        )
        {
            _enabled = true;
            _graph = graph;
            _seed = seed;
            _lengthSeconds = lengthSeconds;
            _sampleRate = sampleRate;
            _channels = channels;
            _attenuationDecibels = SafeAttenuation(attenuationDecibels);
            _knobs = knobs == null ? new List<SfxRenderKnob>() : new List<SfxRenderKnob>(knobs);
        }

        internal static SfxRenderRecipe CreateWithOwnedKnobs(
            DspGraphAsset graph,
            ulong seed,
            float lengthSeconds,
            List<SfxRenderKnob> ownedKnobs,
            float attenuationDecibels,
            int sampleRate,
            int channels
        )
        {
            return new SfxRenderRecipe
            {
                _enabled = true,
                _graph = graph,
                _seed = seed,
                _lengthSeconds = lengthSeconds,
                _sampleRate = sampleRate,
                _channels = channels,
                _attenuationDecibels = SafeAttenuation(attenuationDecibels),
                _knobs = ownedKnobs ?? new List<SfxRenderKnob>(),
            };
        }

        private static float SafeAttenuation(float decibels)
        {
            return AudioMath.IsFinite(decibels) ? AudioMath.Clamp(decibels, SfxVariation.MinimumLevelDecibels, 0f) : 0f;
        }
    }
}
