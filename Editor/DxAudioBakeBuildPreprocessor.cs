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
    /// into derived WAVs for WebGL builds, persisting pending swap records under <c>Library/</c> before each cue
    /// asset is saved so original cue references (including subasset identity) are restored even after a crash,
    /// failed build, or domain reload.
    /// </summary>
    [InitializeOnLoad]
    public sealed class DxAudioBakeBuildPreprocessor : IPreprocessBuildWithReport, IPostprocessBuildWithReport
    {
        private const string PendingSwapsRelativePath = "Library/DxAudioPendingWebSwaps.txt";

        /// <summary>Bake log entries recorded during the most recent build preprocess pass.</summary>
        public static IReadOnlyList<DspBakeLogEntry> LastBuildLog => LastLog;

        private static readonly List<DspBakeLogEntry> LastLog = new();
        private static readonly List<DspAssetBaker.WebClipSwap> PendingWebSwaps = new();

        /// <inheritdoc />
        public int callbackOrder => 0;

        static DxAudioBakeBuildPreprocessor()
        {
            EditorApplication.delayCall += RecoverPendingSwapsIfNotBuilding;
        }

        internal static void RunPreprocess(BuildTarget target, string searchFolder = null)
        {
            LastLog.Clear();
            RestoreAllPendingSwaps();

            try
            {
                if (
                    !DspAssetBaker.TryBakeProjectForBuild(
                        target,
                        LastLog,
                        PendingWebSwaps,
                        out string error,
                        beforeSwapSave: AppendPendingSwapToJournal,
                        searchFolder: searchFolder
                    )
                )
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

        internal static void ResetInMemorySwapCache()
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

        private static void AppendPendingSwapToJournal(DspAssetBaker.WebClipSwap swap)
        {
            string filePath = GetPendingSwapsFullPath();
            string directory = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
            {
                Directory.CreateDirectory(directory);
            }

            string globalId = swap.OriginalClip != null ? GlobalObjectId.GetGlobalObjectIdSlow(swap.OriginalClip).ToString() : string.Empty;
            string originalClipPath = swap.OriginalClip != null ? AssetDatabase.GetAssetPath(swap.OriginalClip) : string.Empty;
            string line = $"{swap.CueAssetPath}\t{swap.VariantIndex.ToString(CultureInfo.InvariantCulture)}\t{globalId}\t{originalClipPath}{Environment.NewLine}";
            File.AppendAllText(filePath, line);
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
                if (parts.Length < 3)
                {
                    continue;
                }

                if (!int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int variantIndex))
                {
                    continue;
                }

                AudioClip originalClip = null;
                if (4 <= parts.Length)
                {
                    if (!string.IsNullOrEmpty(parts[2]) && GlobalObjectId.TryParse(parts[2], out GlobalObjectId globalObjectId))
                    {
                        originalClip = GlobalObjectId.GlobalObjectIdentifierToObjectSlow(globalObjectId) as AudioClip;
                    }

                    if (originalClip == null && !string.IsNullOrEmpty(parts[3]))
                    {
                        originalClip = AssetDatabase.LoadAssetAtPath<AudioClip>(parts[3]);
                    }
                }
                else if (!string.IsNullOrEmpty(parts[2]))
                {
                    originalClip = AssetDatabase.LoadAssetAtPath<AudioClip>(parts[2]);
                }

                swaps.Add(new DspAssetBaker.WebClipSwap(parts[0], variantIndex, originalClip));
            }

            return swaps;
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
    }
}
