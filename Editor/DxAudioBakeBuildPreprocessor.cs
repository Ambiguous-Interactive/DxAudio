namespace WallstopStudios.DxAudio.Editor
{
    using System.Collections.Generic;
    using UnityEditor;
    using UnityEditor.Build;
    using UnityEditor.Build.Reporting;
    using UnityEngine;

    /// <summary>
    /// Build pipeline hook that bakes synthetic DSP cue variants before every build and bakes clip chain/graph DSP
    /// into derived WAVs for WebGL builds, restoring original cue references after the build finishes.
    /// </summary>
    public sealed class DxAudioBakeBuildPreprocessor : IPreprocessBuildWithReport, IPostprocessBuildWithReport
    {
        private static readonly List<DspBakeLogEntry> LastLog = new();
        private static readonly List<DspAssetBaker.WebClipSwap> PendingWebSwaps = new();

        /// <summary>Bake log entries recorded during the most recent build preprocess pass.</summary>
        public static IReadOnlyList<DspBakeLogEntry> LastBuildLog => LastLog;

        /// <inheritdoc />
        public int callbackOrder => 0;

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
            if (0 < PendingWebSwaps.Count)
            {
                DspAssetBaker.RestoreWebSwaps(PendingWebSwaps);
                PendingWebSwaps.Clear();
            }

            if (!DspAssetBaker.TryBakeProjectForBuild(target, LastLog, PendingWebSwaps, out string error))
            {
                if (0 < PendingWebSwaps.Count)
                {
                    DspAssetBaker.RestoreWebSwaps(PendingWebSwaps);
                    PendingWebSwaps.Clear();
                }

                throw new BuildFailedException($"DxAudio build-time bake failed: {error}");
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
            if (0 < PendingWebSwaps.Count)
            {
                DspAssetBaker.RestoreWebSwaps(PendingWebSwaps);
                PendingWebSwaps.Clear();
            }
        }
    }
}
