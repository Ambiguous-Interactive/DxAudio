namespace WallstopStudios.DxAudio.Integration
{
    using System;
    using DxMessaging.Core.Messages;

    /// <summary>The music a <see cref="MusicPlayerMessaging"/> now plays.</summary>
    /// <remarks>
    /// Broadcast from the player's GameObject, because a play request is untargeted and messages have no return value.
    /// The track is the selection the player announced, which can be the context's music or an override, so a listener
    /// that follows music follows every change rather than only the ones it asked for.
    /// Equality keeps the identity of the selected track even after Unity destroys it.
    /// </remarks>
    public readonly struct MusicTrackChangedMessage : IBroadcastMessage<MusicTrackChangedMessage>, IEquatable<MusicTrackChangedMessage>
    {
        /// <summary>The track the player now plays.</summary>
        public readonly MusicTrack track;

        /// <summary>Reports the track the player now plays.</summary>
        /// <param name="track">The track the player now plays.</param>
        public MusicTrackChangedMessage(MusicTrack track)
        {
            this.track = track;
        }

        public bool Equals(MusicTrackChangedMessage other)
        {
            return ReferenceEquals(track, other.track);
        }

        public override bool Equals(object obj)
        {
            return obj is MusicTrackChangedMessage other && Equals(other);
        }

        public override int GetHashCode()
        {
            DxAudioHashCode hash = new();
            hash.AddReference(track);
            return hash.ToHashCode();
        }
    }
}
