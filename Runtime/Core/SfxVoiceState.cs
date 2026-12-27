namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>What one pooled voice is doing, as much of it as choosing the next voice needs.</summary>
    /// <remarks>
    /// Deliberately not an <c>AudioSource</c>: the interesting part of a pool is its policy, and a policy
    /// that takes engine objects can only be tested by building a scene. <c>SfxPlayer</c> fills these
    /// in from its sources and chooses the next voice from them.
    ///
    /// <see langword="default"/> is deliberately <b>not</b> usable, so a slot nobody described is never
    /// chosen. Handing out a voice the pool knows nothing about plays nothing and hides the failure.
    /// </remarks>
    public readonly struct SfxVoiceState : IEquatable<SfxVoiceState>
    {
        public static readonly SfxVoiceState Idle = new(isUsable: true, isPlaying: false, isHeld: false, SfxPriority.Medium, startedAtUnscaledTime: 0f);

        public bool IsFree => isUsable && !isPlaying && !isHeld && !isPaused;

        /// <summary>Whether this voice may be taken from at all, before priority is considered.</summary>
        public bool CanBeTakenFrom => isUsable && !isHeld;

        /// <summary>
        /// Whether the voice still exists. A destroyed <c>AudioSource</c> reports that it is not playing, so
        /// without this it would read as the freest voice in the pool and swallow every cue.
        /// </summary>
        public readonly bool isUsable;

        public readonly bool isPlaying;

        /// <summary>Whether a looping cue holds this voice until its handle is released.</summary>
        /// <remarks>
        /// Separate from <see cref="isPlaying"/>: a loop is occupied for as long as the state it stands for
        /// lasts, whatever the engine reports this frame. A stolen one-shot is a sound cut short; a stolen
        /// loop is silence for the rest of that state, so a held voice is never taken.
        /// </remarks>
        public readonly bool isHeld;

        /// <summary>Whether the player is holding this voice at its playhead.</summary>
        /// <remarks>
        /// A paused voice reports no playback, but it is not idle: it will resume, so a lower-priority cue must not
        /// take it. An equal or higher cue may, because nothing is audible while the pause lasts.
        /// </remarks>
        public readonly bool isPaused;

        /// <summary>Whether the game stopped this voice and it fades out. It is the first voice that a new cue takes.</summary>
        public readonly bool isFadingOut;

        public readonly SfxPriority priority;

        public readonly float startedAtUnscaledTime;

        public SfxVoiceState(bool isUsable, bool isPlaying, bool isHeld, SfxPriority priority, float startedAtUnscaledTime, bool isPaused = false, bool isFadingOut = false)
        {
            this.isUsable = isUsable;
            this.isPlaying = isPlaying;
            this.isHeld = isHeld;
            this.priority = priority;
            this.startedAtUnscaledTime = startedAtUnscaledTime;
            this.isPaused = isPaused;
            this.isFadingOut = isFadingOut;
        }

        public bool Equals(SfxVoiceState other)
        {
            return isUsable == other.isUsable
                && isPlaying == other.isPlaying
                && isHeld == other.isHeld
                && isPaused == other.isPaused
                && isFadingOut == other.isFadingOut
                && priority == other.priority
                && startedAtUnscaledTime.Equals(other.startedAtUnscaledTime);
        }

        public override bool Equals(object obj)
        {
            return obj is SfxVoiceState other && Equals(other);
        }

        public override int GetHashCode()
        {
            DxAudioHashCode hash = new();
            hash.Add(isUsable);
            hash.Add(isPlaying);
            hash.Add(isHeld);
            hash.Add(isPaused);
            hash.Add(isFadingOut);
            hash.Add((int)priority);
            hash.Add(startedAtUnscaledTime);
            return hash.ToHashCode();
        }
    }
}
