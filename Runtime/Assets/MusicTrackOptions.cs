namespace WallstopStudios.DxAudio
{
    using System;
    using UnityEngine;

    /// <summary>What <see cref="MusicTrack.Create(in MusicTrackOptions)"/> builds a track from.</summary>
    /// <remarks>
    /// <see cref="Default"/> and <c>new MusicTrackOptions()</c> are the same value: no clip or context, looping,
    /// a volume scale of one, a start at zero, the Auto load type, and no chain or graph. Assign any property or
    /// chain a fluent <c>With*</c> method, including false or zero, to change it. Every <c>With*</c> method
    /// returns a modified copy without mutating the source value.
    /// </remarks>
    public struct MusicTrackOptions : IEquatable<MusicTrackOptions>
    {
        /// <summary>Options with every default, the same as <c>new MusicTrackOptions()</c>.</summary>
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

        public readonly MusicTrackOptions WithClip(AudioClip clip)
        {
            MusicTrackOptions copy = this;
            copy.Clip = clip;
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
