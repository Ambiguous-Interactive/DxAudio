namespace WallstopStudios.DxAudio
{
    /// <summary>A platform sink that cannot play at times, such as in a browser tab that is hidden or had no input yet.</summary>
    internal interface IPausableLiveAudioSink
    {
        /// <summary>Whether a pump must wait, so that it does not render audio that no one hears.</summary>
        bool IsPaused { get; }
    }
}
