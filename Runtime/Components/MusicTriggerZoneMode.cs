namespace WallstopStudios.DxAudio.Components
{
    using System;

    /// <summary>How <see cref="MusicTriggerZone"/> drives <see cref="MusicPlayer"/> when a matching object enters.</summary>
    public enum MusicTriggerZoneMode
    {
        [Obsolete("Choose SwitchContext or HoldOverride; Unknown is the value an unset field holds.", true)]
        Unknown = 0,

        /// <summary>Switch the player's context to the configured context name on entry.</summary>
        SwitchContext = 1,

        /// <summary>Hold a <see cref="MusicOverrideLease"/> while any matching object is inside and release it on exit, disable or destroy.</summary>
        HoldOverride = 2,
    }
}
