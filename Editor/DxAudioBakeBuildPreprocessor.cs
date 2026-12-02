namespace WallstopStudios.DxAudio.Editor
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.IO;
    using UnityEditor;
    using UnityEditor.Build;
    using UnityEditor.Build.Reporting;
    using UnityEngine;

    /// <summary>
    /// Build pipeline hook that bakes synthetic DSP cue variants before every build and bakes clip chain/graph DSP
    /// into derived WAVs for WebGL builds, persisting pending swap records under <c>Library/</c> so original cue
    /// references are restored even after a failed build or domain reload.
    /// </summary>
    [InitializeOnLoad]
    public sealed class DxAudioBakeBuildPreprocessor : IPreprocessBuildWithReport, IPostprocessBuildWithReport
    {
        private const string PendingSwapsRelativePath = "Library/DxAudioPendingWebSwaps.txt";

        private static readonly List<DspBakeLogEntry> LastLog = new();
        private static readonly List<DspAssetBaker.WebClipSwap> PendingWebSwaps = new();

        /// <summary>Bake log entries recorded during the most recent build preprocess pass.</summary>
        public static IReadOnlyList<DspBakeLogEntry> LastBuildLog => LastLog;

        /// <inheritdoc />
        public int callbackOrder => 0;

        static DxAudioBakeBuildPreprocessor()
        {
            EditorApplication.delayCall += RecoverPendingSwapsIfNotBuilding;
        }

        /// <inheritdoc />
        public void OnPreprocessBuild(BuildReport report)
        {
            if (report == null)
            {
                return;
            }

            RunPreprocess(report.summary.platform);
        }

        /// <inheritdoc />
        public void OnPostprocessBuild(BuildReport report)
        {
            RunPostprocess();
        }

        internal static void RunPreprocess(BuildTarget target)
        {
            LastLog.Clear();
            RestoreAllPendingSwaps();

            try
            {
                if (!DspAssetBaker.TryBakeProjectForBuild(target, LastLog, PendingWebSwaps, out string error))
                {
                    RestoreAllPendingSwaps();
                    throw new BuildFailedException($"DxAudio build-time bake failed: {error}");
                }
            }
            catch
            {
                RestoreAllPendingSwaps();
                throw;
            }

            if (0 < PendingWebSwaps.Count)
            {
                PersistPendingSwaps(PendingWebSwaps);
                EditorApplication.delayCall += RecoverPendingSwapsIfNotBuilding;
            }

            int bakedCount = 0;
            int skippedCount = 0;
            int logCount = LastLog.Count;
            for (int index = 0; index < logCount; ++index)
            {
                if (LastLog[index].Action == DspBakeAction.Baked)
                {
                    ++bakedCount;
                }
                else
                {
                    ++skippedCount;
                }
            }

            if (0 < logCount)
            {
                Debug.Log($"DxAudio build bake ({target}): {bakedCount} baked, {skippedCount} skipped, {PendingWebSwaps.Count} Web swap(s).");
            }
        }

        internal static void RunPostprocess()
        {
            RestoreAllPendingSwaps();
        }

        internal static void ClearInMemoryPendingSwapsForTesting()
        {
            PendingWebSwaps.Clear();
        }

        private static void RecoverPendingSwapsIfNotBuilding()
        {
            if (BuildPipeline.isBuildingPlayer)
            {
                return;
            }

            RestoreAllPendingSwaps();
        }

        private static void RestoreAllPendingSwaps()
        {
            if (0 < PendingWebSwaps.Count)
            {
                DspAssetBaker.RestoreWebSwaps(PendingWebSwaps);
                PendingWebSwaps.Clear();
            }

            string filePath = GetPendingSwapsFullPath();
            if (File.Exists(filePath))
            {
                List<DspAssetBaker.WebClipSwap> persisted = LoadPersistedSwaps(filePath);
                if (0 < persisted.Count)
                {
                    DspAssetBaker.RestoreWebSwaps(persisted);
                }

                File.Delete(filePath);
            }
        }

        private static string GetPendingSwapsFullPath()
        {
            string projectRoot = Path.GetDirectoryName(Application.dataPath);
            return Path.GetFullPath(Path.Combine(projectRoot ?? string.Empty, PendingSwapsRelativePath));
        }

        private static void PersistPendingSwaps(IReadOnlyList<DspAssetBaker.WebClipSwap> swaps)
        {
            string filePath = GetPendingSwapsFullPath();
            string directory = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
            {
                Directory.CreateDirectory(directory);
            }

            int count = swaps.Count;
            string[] lines = new string[count];
            for (int index = 0; index < count; ++index)
            {
                DspAssetBaker.WebClipSwap swap = swaps[index];
                string originalClipPath = swap.OriginalClip != null ? AssetDatabase.GetAssetPath(swap.OriginalClip) : string.Empty;
                lines[index] = $"{swap.CueAssetPath}\t{swap.VariantIndex.ToString(CultureInfo.InvariantCulture)}\t{originalClipPath}";
            }

            File.WriteAllLines(filePath, lines);
        }

        private static List<DspAssetBaker.WebClipSwap> LoadPersistedSwaps(string filePath)
        {
            List<DspAssetBaker.WebClipSwap> swaps = new();
            string[] lines = File.ReadAllLines(filePath);
            int lineCount = lines.Length;
            for (int index = 0; index < lineCount; ++index)
            {
                string line = lines[index];
                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                string[] parts = line.Split('\t');
                if (parts.Length != 3)
                {
                    continue;
                }

                if (!int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int variantIndex))
                {
                    continue;
                }

                AudioClip originalClip = string.IsNullOrEmpty(parts[2]) ? null : AssetDatabase.LoadAssetAtPath<AudioClip>(parts[2]);
                swaps.Add(new DspAssetBaker.WebClipSwap(parts[0], variantIndex, originalClip));
            }

            return swaps;
        }
    }
}
