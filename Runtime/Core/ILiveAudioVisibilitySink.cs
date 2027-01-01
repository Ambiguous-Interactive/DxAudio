namespace WallstopStudios.DxAudio
{
    /// <summary>Optional internal lifecycle hook for platform sinks that suspend when a browser tab hides.</summary>
    internal interface ILiveAudioVisibilitySink
    {
        /// <summary>Whether the host tab is currently hidden and the pump must stay paused.</summary>
        bool IsHidden { get; }

        /// <summary>Whether the stream was suspended while hidden and must flush, refill, and fade in before normal pumping.</summary>
        bool NeedsResume { get; }

        /// <summary>Clears any pre-hide sources, arms a click-free fade-in for the next pushed chunk, and clears <see cref="NeedsResume"/>.</summary>
        bool TryBeginResume();
    }
}
