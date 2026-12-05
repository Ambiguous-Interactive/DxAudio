namespace WallstopStudios.DxAudio
{
    /// <summary>Reports audio capabilities supported on the current runtime or on a specified build target.</summary>
    public static class DxAudioAudioCapabilities
    {
        /// <summary>
        /// Whether per-block managed DSP callbacks (<c>OnAudioFilterRead</c>) run on the current runtime.
        /// Always <see langword="false"/> on WebGL players, where Unity does not invoke managed filter callbacks.
        /// </summary>
        public static bool SupportsPerBlockDsp
        {
            get
            {
#if UNITY_WEBGL && !UNITY_EDITOR
                return false;
#else
                return true;
#endif
            }
        }

        /// <summary>
        /// Whether <c>AudioClip.SetData</c> writes at its frame offset on the current runtime. <see langword="false"/> on WebGL
        /// players: Unity's Web manual (2020.3) says Web only replaces a clip's contents and ignores the offset, and later manuals
        /// do not say that changed.
        /// </summary>
        internal static bool SupportsClipWriteOffsets
        {
            get
            {
#if UNITY_WEBGL && !UNITY_EDITOR
                return false;
#else
                return true;
#endif
            }
        }

        /// <summary>Whether per-block managed DSP callbacks run on a target platform described by <paramref name="isWebGlBuild"/>.</summary>
        public static bool SupportsPerBlockDspForPlatform(bool isWebGlBuild)
        {
            return !isWebGlBuild;
        }

        /// <summary>Formats the diagnostic message when an asset relies on per-block DSP that does not run on Web builds.</summary>
        public static string FormatUnsupportedPerBlockDspMessage(string assetKind, string assetName)
        {
            string kind = string.IsNullOrWhiteSpace(assetKind) ? "Asset" : assetKind;
            string label = string.IsNullOrWhiteSpace(assetName) ? kind : $"{kind} '{assetName}'";
            return $"{label} has a chain or graph that does not run on Web builds. Bake it or it plays unshaped.";
        }
    }
}
