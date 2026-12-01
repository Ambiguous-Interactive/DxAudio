namespace WallstopStudios.DxAudio.Editor
{
    using UnityEditor;

    /// <summary>Helper predicates over <see cref="PlayModeStateChange"/> transitions.</summary>
    internal static class PlayModeStateChangeExtensions
    {
        /// <summary>True when Unity is leaving either Edit Mode or Play Mode and transient preview state should be torn down.</summary>
        internal static bool IsExitingMode(this PlayModeStateChange change)
        {
            return change == PlayModeStateChange.ExitingEditMode || change == PlayModeStateChange.ExitingPlayMode;
        }
    }
}
