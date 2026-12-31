namespace WallstopStudios.DxAudio
{
    using System;
    using UnityEngine;

    /// <summary>What <see cref="MusicTrack.Create(in MusicTrackOptions)"/> builds a track from.</summary>
    /// <remarks>
    /// <see cref="Default"/> and <c>new MusicTrackOptions()</c> are the same value: no clip, intro clip, or context,
    /// looping, a volume scale of one, a start at zero, the Auto load type, and no chain or graph. Assign any property
    /// or chain a fluent <c>With*</c> method, including false or zero, to change it. Every <c>With*</c> method
    /// returns a modified copy without mutating the source value.
    /// </remarks>
    public struct MusicTrackOptions : IEquatable<MusicTrackOptions>
    {
        /// <summary>Options with every default, the same as <c>new MusicTrackOptions()</c>.</summary>
        public static MusicTrackOptions Default => new();

        public AudioClip Clip { readonly get; set; }

        /// <summary>Optional non-looping intro clip that plays once before <see cref="Clip"/> begins seamlessly.</summary>
        public AudioClip IntroClip { readonly get; set; }

        public string Context { readonly get; set; }

        public bool Loop
        {
            readonly get => _loop ?? true;
            set => _loop = value;
        }

        public float VolumeScale
        {
            readonly get => _volumeScale ?? 1f;
            set => _volumeScale = value;
        }

        public float StartTimeSeconds { readonly get; set; }

        public MusicClipLoadType ClipLoadType
        {
            readonly get => _clipLoadType ?? MusicClipLoadType.Auto;
            set => _clipLoadType = value;
        }

        public DspChainAsset Chain { readonly get; set; }

        public DspGraphAsset Graph { readonly get; set; }

        private float? _volumeScale;
        private MusicClipLoadType? _clipLoadType;
        private bool? _loop;

        /// <summary>Creates track options pre-populated with <paramref name="clip"/> and default settings.</summary>
        public MusicTrackOptions(AudioClip clip)
        {
            this = new();
            Clip = clip;
        }

        public readonly MusicTrackOptions WithClip(AudioClip clip)
        {
            MusicTrackOptions copy = this;
            copy.Clip = clip;
            return copy;
        }

        public readonly MusicTrackOptions WithIntroClip(AudioClip introClip)
        {
            MusicTrackOptions copy = this;
            copy.IntroClip = introClip;
            return copy;
        }

        public readonly MusicTrackOptions WithContext(string context)
        {
            MusicTrackOptions copy = this;
            copy.Context = context;
            return copy;
        }

        public readonly MusicTrackOptions WithLoop(bool loop = true)
        {
            MusicTrackOptions copy = this;
            copy.Loop = loop;
            return copy;
        }

        public readonly MusicTrackOptions WithVolumeScale(float volumeScale)
        {
            MusicTrackOptions copy = this;
            copy.VolumeScale = volumeScale;
            return copy;
        }

        public readonly MusicTrackOptions WithStartTimeSeconds(float startTimeSeconds)
        {
            MusicTrackOptions copy = this;
            copy.StartTimeSeconds = startTimeSeconds;
            return copy;
        }

        public readonly MusicTrackOptions WithClipLoadType(MusicClipLoadType clipLoadType)
        {
            MusicTrackOptions copy = this;
            copy.ClipLoadType = clipLoadType;
            return copy;
        }

        public readonly MusicTrackOptions WithChain(DspChainAsset chain)
        {
            MusicTrackOptions copy = this;
            copy.Chain = chain;
            return copy;
        }

        public readonly MusicTrackOptions WithGraph(DspGraphAsset graph)
        {
            MusicTrackOptions copy = this;
            copy.Graph = graph;
            return copy;
        }

        public readonly bool Equals(MusicTrackOptions other)
        {
            return Clip == other.Clip
                && IntroClip == other.IntroClip
                && string.Equals(Context, other.Context, StringComparison.Ordinal)
                && Loop == other.Loop
                && VolumeScale.Equals(other.VolumeScale)
                && StartTimeSeconds.Equals(other.StartTimeSeconds)
                && ClipLoadType == other.ClipLoadType
                && Chain == other.Chain
                && Graph == other.Graph;
        }

        public override readonly bool Equals(object obj)
        {
            return obj is MusicTrackOptions other && Equals(other);
        }

        public override readonly int GetHashCode()
        {
            DxAudioHashCode hash = new();
            hash.Add(Clip);
            hash.Add(IntroClip);
            hash.Add(Context);
            hash.Add(Loop);
            hash.Add(VolumeScale);
            hash.Add(StartTimeSeconds);
            hash.Add((int)ClipLoadType);
            hash.Add(Chain);
            hash.Add(Graph);
            return hash.ToHashCode();
        }
    }
}
