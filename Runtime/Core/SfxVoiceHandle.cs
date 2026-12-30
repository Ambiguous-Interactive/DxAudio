namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>Identifies one play of a loop or a one-shot on a pooled voice.</summary>
    /// <remarks>
    /// A loop holds its voice until its handle stops it. A one-shot can still lose its voice to a higher priority, or to an equal one
    /// while paused. Keep the handle the player returns: it works until the play ends, across driven restarts and through a fade-out.
    /// Equality also checks the generation, so a reused lease identifies a different play.
    /// </remarks>
    public readonly struct SfxVoiceHandle : IEquatable<SfxVoiceHandle>
    {
        /// <summary>The empty handle returned when no voice starts.</summary>
        public static readonly SfxVoiceHandle Invalid = new();

        /// <summary>The slot in the issuing player's voice pool.</summary>
        public readonly int voice;

        /// <summary>The public part of the play's identity. Any nonzero value, including a negative one, can be issued.</summary>
        public readonly int lease;

        private readonly int _generation;

        internal SfxVoiceHandle(int voice, long issued)
        {
            this.voice = voice;
            lease = unchecked((int)issued);
            _generation = unchecked((int)(issued >> 32));
        }

        public bool Equals(SfxVoiceHandle other)
        {
            return voice == other.voice && lease == other.lease && _generation == other._generation;
        }

        public override bool Equals(object obj)
        {
            return obj is SfxVoiceHandle other && Equals(other);
        }

        public override int GetHashCode()
        {
            DxAudioHashCode hash = new();
            hash.Add(voice);
            hash.Add(lease);
            hash.Add(_generation);
            return hash.ToHashCode();
        }

        internal bool Matches(long issued)
        {
            return lease != 0 && _generation != 0 && lease == unchecked((int)issued) && _generation == unchecked((int)(issued >> 32));
        }
    }
}
