namespace WallstopStudios.DxAudio
{
    /// <summary>A platform sink whose queue ends when its browser tab hides.</summary>
    internal interface ILiveAudioVisibilitySink
    {
        /// <summary>Whether the tab hid since the last resume, so that the queue is gone.</summary>
        bool NeedsResume { get; }

        /// <summary>Starts an empty queue that fades in. Returns false while the tab is hidden.</summary>
        bool TryBeginResume();
    }
}
