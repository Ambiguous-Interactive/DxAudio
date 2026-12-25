namespace WallstopStudios.DxAudio
{
    using System;
    using System.Collections.Generic;
    using UnityEngine.Audio;

    /// <summary>What <see cref="MusicLibrary.Create(in MusicLibraryOptions)"/> builds a library from, as in <c>MusicLibrary.Create(new(town, cave))</c>.</summary>
    /// <remarks>
    /// <see cref="Default"/> and <c>new MusicLibraryOptions()</c> are the same value: a library with no tracks.
    /// Set any property, or chain <c>With*</c> methods, which each return a changed copy. A zero that you set replaces the default.
    /// </remarks>
    public struct MusicLibraryOptions : IEquatable<MusicLibraryOptions>
    {
        /// <summary>Options with every default, the same as <c>new MusicLibraryOptions()</c>.</summary>
        public static MusicLibraryOptions Default => new();

        /// <summary>The tracks, which the library copies. Null is none. Options compare this list by reference.</summary>
        public IEnumerable<MusicTrack> Tracks { readonly get; set; }

        /// <summary>How long a track takes to come in, in seconds. The default is 1.5.</summary>
        public float FadeInSeconds
        {
            readonly get => _fadeInSeconds ?? 1.5f;
            set => _fadeInSeconds = value;
        }

        /// <summary>The shape of the way in. The default is <see cref="MusicEase.OutSine"/>.</summary>
        public MusicEase FadeInEase
        {
            readonly get => _fadeInEase ?? MusicEase.OutSine;
            set => _fadeInEase = value;
        }

        /// <summary>How long a track that stops or changes takes to go out, in seconds. The default is 1.2.</summary>
        public float FadeOutSeconds
        {
            readonly get => _fadeOutSeconds ?? 1.2f;
            set => _fadeOutSeconds = value;
        }

        /// <summary>The shape of the way out. The default is <see cref="MusicEase.InOutSine"/>.</summary>
        public MusicEase FadeOutEase
        {
            readonly get => _fadeOutEase ?? MusicEase.InOutSine;
            set => _fadeOutEase = value;
        }

        /// <summary>The mixer group that the music plays through. Null plays it unrouted.</summary>
        public AudioMixerGroup MixerGroup { readonly get; set; }

        private float? _fadeInSeconds;
        private MusicEase? _fadeInEase;
        private float? _fadeOutSeconds;
        private MusicEase? _fadeOutEase;

        /// <summary>Creates options with <paramref name="tracks"/>, one by one.</summary>
        public MusicLibraryOptions(params MusicTrack[] tracks)
        {
            this = new();
            Tracks = tracks;
        }

        /// <summary>Creates options with a list of <paramref name="tracks"/>.</summary>
        public MusicLibraryOptions(IEnumerable<MusicTrack> tracks)
        {
            this = new();
            Tracks = tracks;
        }

        public readonly MusicLibraryOptions WithTracks(IEnumerable<MusicTrack> tracks)
        {
            MusicLibraryOptions copy = this;
            copy.Tracks = tracks;
            return copy;
        }

        public readonly MusicLibraryOptions WithFadeInSeconds(float fadeInSeconds)
        {
            MusicLibraryOptions copy = this;
            copy.FadeInSeconds = fadeInSeconds;
            return copy;
        }

        public readonly MusicLibraryOptions WithFadeInEase(MusicEase fadeInEase)
        {
            MusicLibraryOptions copy = this;
            copy.FadeInEase = fadeInEase;
            return copy;
        }

        public readonly MusicLibraryOptions WithFadeOutSeconds(float fadeOutSeconds)
        {
            MusicLibraryOptions copy = this;
            copy.FadeOutSeconds = fadeOutSeconds;
            return copy;
        }

        public readonly MusicLibraryOptions WithFadeOutEase(MusicEase fadeOutEase)
        {
            MusicLibraryOptions copy = this;
            copy.FadeOutEase = fadeOutEase;
            return copy;
        }

        public readonly MusicLibraryOptions WithMixerGroup(AudioMixerGroup mixerGroup)
        {
            MusicLibraryOptions copy = this;
            copy.MixerGroup = mixerGroup;
            return copy;
        }

        public readonly bool Equals(MusicLibraryOptions other)
        {
            return ReferenceEquals(Tracks, other.Tracks)
                && FadeInSeconds.Equals(other.FadeInSeconds)
                && FadeInEase == other.FadeInEase
                && FadeOutSeconds.Equals(other.FadeOutSeconds)
                && FadeOutEase == other.FadeOutEase
                && MixerGroup == other.MixerGroup;
        }

        public override readonly bool Equals(object obj)
        {
            return obj is MusicLibraryOptions other && Equals(other);
        }

        public override readonly int GetHashCode()
        {
            DxAudioHashCode hash = new();
            hash.AddReference(Tracks);
            hash.Add(FadeInSeconds);
            hash.Add((int)FadeInEase);
            hash.Add(FadeOutSeconds);
            hash.Add((int)FadeOutEase);
            hash.Add(MixerGroup);
            return hash.ToHashCode();
        }
    }
}
