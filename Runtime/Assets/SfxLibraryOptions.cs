namespace WallstopStudios.DxAudio
{
    using System;
    using System.Collections.Generic;
    using UnityEngine.Audio;

    /// <summary>What <see cref="SfxLibrary.Create(in SfxLibraryOptions)"/> builds a library from, as in <c>SfxLibrary.Create(new(blip, hum) { VoiceCount = 8 })</c>.</summary>
    /// <remarks>
    /// <see cref="Default"/> and <c>new SfxLibraryOptions()</c> are the same value: a library with no cues, 16 voices and at most 6 loops.
    /// Set any property, or chain <c>With*</c> methods, which each return a changed copy. A zero that you set replaces the default.
    /// </remarks>
    public struct SfxLibraryOptions : IEquatable<SfxLibraryOptions>
    {
        /// <summary>Options with every default, the same as <c>new SfxLibraryOptions()</c>.</summary>
        public static SfxLibraryOptions Default => new();

        /// <summary>The cues, which the library copies. Null is none. Options compare this list by reference.</summary>
        public IEnumerable<SfxCue> Cues { readonly get; set; }

        /// <summary>How many voices one-shots and loops share, at least 1. The default is 16.</summary>
        public int VoiceCount
        {
            readonly get => _voiceCount ?? 16;
            set => _voiceCount = value;
        }

        /// <summary>How many of the voices looping cues can hold at once. The rest stay free for one-shots. The default is 6.</summary>
        public int LoopingVoiceLimit
        {
            readonly get => _loopingVoiceLimit ?? 6;
            set => _loopingVoiceLimit = value;
        }

        /// <summary>Seeds the variant and pitch draws, so that they repeat. The default, 0, seeds from the clock.</summary>
        public int DrawSeed { readonly get; set; }

        /// <summary>The mixer group that every cue plays through, unless the cue names its own. Null plays them unrouted.</summary>
        public AudioMixerGroup MixerGroup { readonly get; set; }

        private int? _voiceCount;
        private int? _loopingVoiceLimit;

        /// <summary>Creates options with <paramref name="cues"/>, one by one.</summary>
        public SfxLibraryOptions(params SfxCue[] cues)
        {
            this = new();
            Cues = cues;
        }

        /// <summary>Creates options with a list of <paramref name="cues"/>.</summary>
        public SfxLibraryOptions(IEnumerable<SfxCue> cues)
        {
            this = new();
            Cues = cues;
        }

        public readonly SfxLibraryOptions WithCues(IEnumerable<SfxCue> cues)
        {
            SfxLibraryOptions copy = this;
            copy.Cues = cues;
            return copy;
        }

        public readonly SfxLibraryOptions WithVoiceCount(int voiceCount)
        {
            SfxLibraryOptions copy = this;
            copy.VoiceCount = voiceCount;
            return copy;
        }

        public readonly SfxLibraryOptions WithLoopingVoiceLimit(int loopingVoiceLimit)
        {
            SfxLibraryOptions copy = this;
            copy.LoopingVoiceLimit = loopingVoiceLimit;
            return copy;
        }

        public readonly SfxLibraryOptions WithDrawSeed(int drawSeed)
        {
            SfxLibraryOptions copy = this;
            copy.DrawSeed = drawSeed;
            return copy;
        }

        public readonly SfxLibraryOptions WithMixerGroup(AudioMixerGroup mixerGroup)
        {
            SfxLibraryOptions copy = this;
            copy.MixerGroup = mixerGroup;
            return copy;
        }

        public readonly bool Equals(SfxLibraryOptions other)
        {
            return ReferenceEquals(Cues, other.Cues)
                && VoiceCount == other.VoiceCount
                && LoopingVoiceLimit == other.LoopingVoiceLimit
                && DrawSeed == other.DrawSeed
                && MixerGroup == other.MixerGroup;
        }

        public override readonly bool Equals(object obj)
        {
            return obj is SfxLibraryOptions other && Equals(other);
        }

        public override readonly int GetHashCode()
        {
            DxAudioHashCode hash = new();
            hash.AddReference(Cues);
            hash.Add(VoiceCount);
            hash.Add(LoopingVoiceLimit);
            hash.Add(DrawSeed);
            hash.Add(MixerGroup);
            return hash.ToHashCode();
        }
    }
}
