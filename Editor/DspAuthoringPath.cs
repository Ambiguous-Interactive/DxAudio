namespace WallstopStudios.DxAudio.Editor
{
    using System;
    using System.IO;
    using UnityEditor;

    internal static class DspAuthoringPath
    {
        private static readonly char[] InvalidCharacters = { '\\', ':', '*', '?', '"', '<', '>', '|' };

        internal static bool TryGetNewAssetName(string path, out string name, out string error)
        {
            if (
                string.IsNullOrEmpty(path)
                || !path.StartsWith("Assets/", StringComparison.Ordinal)
                || !path.EndsWith(".asset", StringComparison.OrdinalIgnoreCase)
                || path.StartsWith("Assets/StreamingAssets/", StringComparison.OrdinalIgnoreCase)
                || path.Contains("//")
                || path.Contains("/.")
                || 0 <= path.IndexOfAny(InvalidCharacters)
            )
            {
                name = string.Empty;
                error = "Choose a visible .asset file under Assets, outside StreamingAssets.";
                return false;
            }

            int length = path.Length;
            for (int index = 0; index < length; ++index)
            {
                if (path[index] < ' ')
                {
                    name = string.Empty;
                    error = "Remove control characters from the asset path.";
                    return false;
                }
            }

            string file = Path.GetFileNameWithoutExtension(path);
            if (string.IsNullOrWhiteSpace(file) || !AssetDatabase.IsValidFolder(path.Substring(0, path.LastIndexOf('/'))))
            {
                name = string.Empty;
                error = "Give the asset a name in an existing project folder.";
                return false;
            }

            if (File.Exists(path) || Directory.Exists(path) || AssetDatabase.LoadMainAssetAtPath(path) != null)
            {
                name = string.Empty;
                error = $"Choose a new name. {path} is already in use.";
                return false;
            }

            name = file;
            error = string.Empty;
            return true;
        }
    }
}
