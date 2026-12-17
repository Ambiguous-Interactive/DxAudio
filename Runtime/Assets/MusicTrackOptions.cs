namespace WallstopStudios.DxAudio
{
    using System;
    using UnityEngine;

    /// <summary>Additive authoring options for <see cref="MusicTrack.Create(in MusicTrackOptions)"/>.</summary>
    /// <remarks>
    /// Both <see cref="Default"/> and an uninitialized <c>new MusicTrackOptions()</c> match the default
    /// values of <c>MusicTrack.Create</c>. Assign any property explicitly, including false or
    /// zero, to override its default.
    /// </remarks>
    public struct MusicTrackOptions : IEquatable<MusicTrackOptions>
    {
        /// <summary>Options matching the default parameters of <c>MusicTrack.Create</c>.</summary>
        public static MusicTrackOptions Default => new();

        public AudioClip Clip
        {
            readonly get => _clip;
            set => _clip = value;
        }

        public string Context
        {
            readonly get => _context;
            set => _context = value;
        }

        public bool Loop
        {
            readonly get => _hasLoop ? _loop : true;
            set
            {
                _loop = value;
                _hasLoop = true;
            }
        }

        public float VolumeScale
        {
            readonly get => _hasVolumeScale ? _volumeScale : 1f;
            set
            {
                _volumeScale = value;
                _hasVolumeScale = true;
            }
        }

        public float StartTimeSeconds
        {
            readonly get => _startTimeSeconds;
            set => _startTimeSeconds = value;
        }

        public MusicClipLoadType ClipLoadType
        {
            readonly get => _hasClipLoadType ? _clipLoadType : MusicClipLoadType.Auto;
            set
            {
                _clipLoadType = value;
                _hasClipLoadType = true;
            }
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

        private AudioClip _clip;
        private string _context;
        private float _volumeScale;
        private float _startTimeSeconds;
        private MusicClipLoadType _clipLoadType;
        private DspChainAsset _chain;
        private DspGraphAsset _graph;
        private bool _loop;
        private bool _hasLoop;
        private bool _hasVolumeScale;
        private bool _hasClipLoadType;

        /// <summary>Creates track options pre-populated with <paramref name="clip"/> and default settings.</summary>
        public MusicTrackOptions(AudioClip clip)
        {
            this = new();
            _clip = clip;
        }

        public static bool operator ==(MusicTrackOptions left, MusicTrackOptions right)
        {
            return left.Equals(right);
        }

        public static bool operator !=(MusicTrackOptions left, MusicTrackOptions right)
        {
            return !left.Equals(right);
        }

        public readonly bool Equals(MusicTrackOptions other)
        {
            return Clip == other.Clip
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
            unchecked
            {
                int hash = Clip != null ? Clip.GetHashCode() : 0;
                hash = (hash * 397) ^ (Context != null ? StringComparer.Ordinal.GetHashCode(Context) : 0);
                hash = (hash * 397) ^ Loop.GetHashCode();
                hash = (hash * 397) ^ VolumeScale.GetHashCode();
                hash = (hash * 397) ^ StartTimeSeconds.GetHashCode();
                hash = (hash * 397) ^ (int)ClipLoadType;
                hash = (hash * 397) ^ (Chain != null ? Chain.GetHashCode() : 0);
                return (hash * 397) ^ (Graph != null ? Graph.GetHashCode() : 0);
            }
        }
    }
}
