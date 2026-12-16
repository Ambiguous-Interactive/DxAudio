namespace WallstopStudios.DxAudio.Editor
{
    using System;

    /// <summary>The four asset groups in DxAudio Studio.</summary>
    public enum StudioPage
    {
        [Obsolete("Choose a Studio page.", true)]
        Unknown = 0,
        Sfx = 1,
        Music = 2,
        Ducks = 3,
        Effects = 4,
    }
}
