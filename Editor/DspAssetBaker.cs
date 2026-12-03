namespace WallstopStudios.DxAudio.Editor
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Threading;
    using UnityEditor;
    using UnityEngine;

    /// <summary>
    /// Deterministic editor and build-time baker that renders synthetic <see cref="DspGraphAsset"/> recipes and WebGL
    /// cue chain/graph combinations into PCM WAV assets with hash-based skip detection.
    /// </summary>
    public static class DspAssetBaker
    {
        /// <summary>Default bit depth for editor and build-time baked WAV assets.</summary>
        public const DspWavBitDepth DefaultBitDepth = DspWavBitDepth.Pcm16;

        /// <summary>Default sample rate in hertz for standalone graph bakes.</summary>
        public const int DefaultSampleRate = DspGraphAsset.ReferenceSampleRate;

        /// <summary>Default duration in seconds when baking a non-looped standalone graph.</summary>
        public const float DefaultGraphBakeSeconds = SfxRenderRecipe.DefaultLengthSeconds;

        private const int HashFormatVersion = 1;

        /// <summary>Computes a deterministic content hash for <paramref name="graph"/>, including referenced chains, sources, and modules.</summary>
        public static ulong ComputeGraphHash(DspGraphAsset graph)
        {
            DspBakeHash hash = DspBakeHash.Create();
            hash.AddInt32(HashFormatVersion);
            HashSet<DspGraphAsset> visited = new();
            HashGraph(graph, visited, ref hash);
            return hash.Value;
        }

        /// <summary>Computes a deterministic content hash for <paramref name="chain"/> and every effect stage it contains.</summary>
        public static ulong ComputeChainHash(DspChainAsset chain)
        {
            DspBakeHash hash = DspBakeHash.Create();
            hash.AddInt32(HashFormatVersion);
            HashChain(chain, ref hash);
            return hash.Value;
        }

        /// <summary>Computes a deterministic content hash for a synthetic <paramref name="recipe"/> and target <paramref name="bitDepth"/>.</summary>
        public static ulong ComputeRecipeHash(SfxRenderRecipe recipe, DspWavBitDepth bitDepth)
        {
            DspBakeHash hash = DspBakeHash.Create();
            hash.AddInt32(HashFormatVersion);
            hash.AddInt32((int)bitDepth);
            if (recipe == null)
            {
                hash.AddBool(false);
                return hash.Value;
            }

            hash.AddBool(true);
            hash.AddBool(recipe.IsEnabled);
            hash.AddUInt64(recipe.Seed);
            hash.AddSingle(recipe.LengthSeconds);
            hash.AddInt32(recipe.ResolvedSampleRate);
            hash.AddInt32(recipe.ResolvedChannels);
            hash.AddSingle(recipe.AttenuationDecibels);

            IReadOnlyList<SfxRenderKnob> knobs = recipe.Knobs;
            int knobCount = knobs != null ? knobs.Count : 0;
            hash.AddInt32(knobCount);
            for (int index = 0; index < knobCount; ++index)
            {
                SfxRenderKnob knob = knobs[index];
                hash.AddString(knob.NodePath);
                hash.AddString(knob.ParameterKey);
                hash.AddSingle(knob.Value);
            }

            HashSet<DspGraphAsset> visited = new();
            HashGraph(recipe.Graph, visited, ref hash);
            return hash.Value;
        }

        /// <summary>Computes a deterministic content hash for a WebGL clip + chain/graph parity bake.</summary>
        public static ulong ComputeWebClipHash(float[] sourceSamples, int channels, int sampleRate, DspChainAsset chain, DspGraphAsset graph, DspWavBitDepth bitDepth)
        {
            DspBakeHash hash = DspBakeHash.Create();
            hash.AddInt32(HashFormatVersion);
            hash.AddInt32((int)bitDepth);
            hash.AddInt32(sampleRate);
            hash.AddInt32(channels);
            hash.AddSamples(sourceSamples);
            HashChain(chain, ref hash);
            HashSet<DspGraphAsset> visited = new();
            HashGraph(graph, visited, ref hash);
            return hash.Value;
        }

        /// <summary>
        /// Renders a standalone <paramref name="graph"/> to a WAV file next to the asset (or skips when unchanged),
        /// imports it with default settings, and records the outcome in <paramref name="entry"/>.
        /// </summary>
        public static bool TryBakeGraph(
            DspGraphAsset graph,
            out AudioClip bakedClip,
            out DspBakeLogEntry entry,
            out string error,
            DspWavBitDepth bitDepth = DefaultBitDepth,
            ulong seed = 1UL,
            float lengthSeconds = 0f,
            int sampleRate = DefaultSampleRate,
            int channels = 1,
            bool forceRebake = false
        )
        {
            if (graph == null)
            {
                bakedClip = null;
                entry = default;
                error = "Graph asset is null.";
                return false;
            }

            string graphAssetPath = AssetDatabase.GetAssetPath(graph);
            if (string.IsNullOrEmpty(graphAssetPath))
            {
                bakedClip = null;
                entry = default;
                error = $"Graph asset '{graph.name}' must be saved on disk before baking to WAV.";
                return false;
            }

            float resolvedSeconds = ResolveGraphDuration(graph, lengthSeconds, sampleRate);
            SfxRenderRecipe recipe = new(graph, seed, resolvedSeconds, knobs: null, attenuationDecibels: 0f, sampleRate: sampleRate, channels: channels);
            string wavAssetPath = BuildSiblingWavPath(graphAssetPath, graph.name, string.Empty);

            if (!TryBakeRecipeToPath(graphAssetPath, recipe, wavAssetPath, bitDepth, forceRebake, out AudioClip clip, out DspBakeLogEntry logEntry, out string bakeError))
            {
                bakedClip = null;
                entry = default;
                error = bakeError;
                return false;
            }

            bakedClip = clip;
            entry = logEntry;
            error = string.Empty;
            return true;
        }

        /// <summary>
        /// Bakes every configured synthetic variant on <paramref name="cue"/> to a WAV file next to the cue asset,
        /// assigns each imported clip to its variant, and appends entries to <paramref name="log"/>.
        /// </summary>
        public static bool TryBakeCueSyntheticVariants(SfxCue cue, List<DspBakeLogEntry> log, out string error, DspWavBitDepth bitDepth = DefaultBitDepth, bool forceRebake = false)
        {
            if (cue == null)
            {
                error = "SfxCue asset is null.";
                return false;
            }

            string cueAssetPath = AssetDatabase.GetAssetPath(cue);
            if (string.IsNullOrEmpty(cueAssetPath))
            {
                error = $"SfxCue '{cue.name}' must be saved on disk before baking synthetic variants.";
                return false;
            }

            IReadOnlyList<SfxVariant> variants = cue.Variants;
            int variantCount = variants != null ? variants.Count : 0;
            bool modifiedCue = false;
            SerializedObject serializedCue = null;
            SerializedProperty variantsProperty = null;

            for (int index = 0; index < variantCount; ++index)
            {
                SfxVariant variant = variants[index];
                if (variant == null || !variant.HasRecipe)
                {
                    continue;
                }

                SfxRenderRecipe recipe = variant.Recipe;
                if (recipe == null || !recipe.CanRender)
                {
                    error = $"SfxCue '{cue.name}' variant {index} has an invalid render recipe.";
                    return false;
                }

                string suffix = $"_variant{index}";
                string wavAssetPath = BuildSiblingWavPath(cueAssetPath, cue.name, suffix);
                if (!TryBakeRecipeToPath(cueAssetPath, recipe, wavAssetPath, bitDepth, forceRebake, out AudioClip clip, out DspBakeLogEntry entry, out string bakeError))
                {
                    error = bakeError;
                    return false;
                }

                log?.Add(entry);

                if (variant.Clip != clip)
                {
                    serializedCue ??= new SerializedObject(cue);
                    variantsProperty ??= serializedCue.FindProperty("_variants");
                    if (variantsProperty != null && index < variantsProperty.arraySize)
                    {
                        SerializedProperty clipProperty = variantsProperty.GetArrayElementAtIndex(index).FindPropertyRelative("_clip");
                        if (clipProperty != null)
                        {
                            clipProperty.objectReferenceValue = clip;
                            modifiedCue = true;
                        }
                    }
                }
            }

            if (modifiedCue && serializedCue != null)
            {
                serializedCue.ApplyModifiedPropertiesWithoutUndo();
                EditorUtility.SetDirty(cue);
                AssetDatabase.SaveAssets();
            }

            error = string.Empty;
            return true;
        }

        /// <summary>
        /// For WebGL builds: renders every clip variant on <paramref name="cue"/> through <see cref="SfxCue.Chain"/>
        /// then <see cref="SfxCue.Graph"/> into a derived WAV next to the cue, swaps the variant's clip reference for
        /// the build, and appends restoration records to <paramref name="swaps"/>.
        /// </summary>
        public static bool TryBakeCueForWeb(
            SfxCue cue,
            List<DspBakeLogEntry> log,
            List<WebClipSwap> swaps,
            out string error,
            DspWavBitDepth bitDepth = DefaultBitDepth,
            bool forceRebake = false,
            Action<WebClipSwap> beforeSwapSave = null
        )
        {
            if (cue == null)
            {
                error = "SfxCue asset is null.";
                return false;
            }

            if (swaps == null)
            {
                error = "A non-null WebClipSwap list is required to track and restore WebGL clip swaps.";
                return false;
            }

            if (cue.Chain == null && cue.Graph == null)
            {
                error = string.Empty;
                return true;
            }

            string cueAssetPath = AssetDatabase.GetAssetPath(cue);
            if (string.IsNullOrEmpty(cueAssetPath))
            {
                error = $"SfxCue '{cue.name}' must be saved on disk before baking for Web.";
                return false;
            }

            IReadOnlyList<SfxVariant> variants = cue.Variants;
            int variantCount = variants != null ? variants.Count : 0;
            bool modifiedCue = false;
            SerializedObject serializedCue = null;
            SerializedProperty variantsProperty = null;

            for (int index = 0; index < variantCount; ++index)
            {
                SfxVariant variant = variants[index];
                if (variant == null || variant.Clip == null)
                {
                    continue;
                }

                AudioClip sourceClip = variant.Clip;
                if (!TryReadClipSamples(sourceClip, out float[] sourcePcm, out int frames, out int channels, out int sampleRate, out string readError))
                {
                    error = $"SfxCue '{cue.name}' variant {index}: {readError}";
                    return false;
                }

                ulong hash = ComputeWebClipHash(sourcePcm, channels, sampleRate, cue.Chain, cue.Graph, bitDepth);
                string hashHex = DspBakeHash.FormatHex(hash);
                string wavAssetPath = BuildSiblingWavPath(cueAssetPath, cue.name, $"_variant{index}_web");
                string fullWavPath = ToFullPath(wavAssetPath);

                AudioClip bakedClip;
                DspBakeAction action;
                if (!forceRebake && TryLoadMatchingClip(wavAssetPath, fullWavPath, hash, out AudioClip existingClip))
                {
                    bakedClip = existingClip;
                    action = DspBakeAction.Skipped;
                }
                else
                {
                    DspChain chain = cue.Chain != null ? cue.Chain.CreateChain() : null;
                    DspGraph graph = null;
                    if (cue.Graph != null)
                    {
                        if (!cue.Graph.TryCreateGraph(out DspGraph builtGraph, out int inputNode, out int outputNode))
                        {
                            IReadOnlyList<string> problems = cue.Graph.FindProblems();
                            string detail = 0 < problems.Count ? problems[0] : "Graph asset cannot be built.";
                            error = $"SfxCue '{cue.name}' graph failed to build: {detail}";
                            return false;
                        }

                        if (!builtGraph.TryPrepare(sampleRate, DspClipProcessor.DefaultBlockFrames, channels, inputNode, outputNode, out string prepareError))
                        {
                            error = $"SfxCue '{cue.name}' graph failed to prepare: {prepareError}";
                            return false;
                        }

                        graph = builtGraph;
                    }

                    if (
                        !DspClipProcessor.TryProcess(
                            sourcePcm,
                            frames,
                            channels,
                            sampleRate,
                            chain,
                            graph,
                            DspClipProcessor.DefaultBlockFrames,
                            out float[] processedPcm,
                            out string processError
                        )
                    )
                    {
                        error = $"SfxCue '{cue.name}' variant {index}: {processError}";
                        return false;
                    }

                    if (
                        !TryWriteAndImportWav(
                            wavAssetPath,
                            fullWavPath,
                            processedPcm,
                            frames,
                            channels,
                            sampleRate,
                            bitDepth,
                            hash,
                            out AudioClip importedClip,
                            out string writeError
                        )
                    )
                    {
                        error = writeError;
                        return false;
                    }

                    bakedClip = importedClip;
                    action = DspBakeAction.Baked;
                }

                log?.Add(new DspBakeLogEntry(cueAssetPath, wavAssetPath, hashHex, frames, sampleRate, channels, action));

                if (sourceClip != bakedClip)
                {
                    serializedCue ??= new SerializedObject(cue);
                    variantsProperty ??= serializedCue.FindProperty("_variants");
                    if (variantsProperty != null && index < variantsProperty.arraySize)
                    {
                        SerializedProperty clipProperty = variantsProperty.GetArrayElementAtIndex(index).FindPropertyRelative("_clip");
                        if (clipProperty != null)
                        {
                            WebClipSwap swap = new(cueAssetPath, index, sourceClip);
                            beforeSwapSave?.Invoke(swap);
                            swaps.Add(swap);
                            clipProperty.objectReferenceValue = bakedClip;
                            modifiedCue = true;
                        }
                    }
                }
            }

            if (modifiedCue && serializedCue != null)
            {
                serializedCue.ApplyModifiedPropertiesWithoutUndo();
                EditorUtility.SetDirty(cue);
                AssetDatabase.SaveAssets();
            }

            error = string.Empty;
            return true;
        }

        /// <summary>Restores original clip references swapped during a WebGL preprocess build pass.</summary>
        public static void RestoreWebSwaps(IReadOnlyList<WebClipSwap> swaps)
        {
            if (swaps == null || swaps.Count == 0)
            {
                return;
            }

            bool restoredAny = false;
            int swapCount = swaps.Count;
            for (int index = swapCount - 1; 0 <= index; --index)
            {
                WebClipSwap swap = swaps[index];
                SfxCue cue = AssetDatabase.LoadAssetAtPath<SfxCue>(swap.CueAssetPath);
                if (cue == null)
                {
                    continue;
                }

                SerializedObject serializedCue = new(cue);
                SerializedProperty variantsProperty = serializedCue.FindProperty("_variants");
                if (variantsProperty != null && 0 <= swap.VariantIndex && swap.VariantIndex < variantsProperty.arraySize)
                {
                    SerializedProperty clipProperty = variantsProperty.GetArrayElementAtIndex(swap.VariantIndex).FindPropertyRelative("_clip");
                    if (clipProperty != null)
                    {
                        clipProperty.objectReferenceValue = swap.OriginalClip;
                        serializedCue.ApplyModifiedPropertiesWithoutUndo();
                        EditorUtility.SetDirty(cue);
                        restoredAny = true;
                    }
                }
            }

            if (restoredAny)
            {
                AssetDatabase.SaveAssets();
            }
        }

        /// <summary>Bakes synthetic variants for every <see cref="SfxCue"/> asset in the project (or under <paramref name="searchFolder"/>).</summary>
        public static bool TryBakeProjectSyntheticCues(
            List<DspBakeLogEntry> log,
            out string error,
            DspWavBitDepth bitDepth = DefaultBitDepth,
            bool forceRebake = false,
            string searchFolder = null
        )
        {
            string[] cueGuids = string.IsNullOrEmpty(searchFolder) ? AssetDatabase.FindAssets("t:SfxCue") : AssetDatabase.FindAssets("t:SfxCue", new[] { searchFolder });
            Array.Sort(cueGuids, StringComparer.Ordinal);
            foreach (string guid in cueGuids)
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (string.IsNullOrEmpty(path) || !path.StartsWith("Assets/", StringComparison.Ordinal))
                {
                    continue;
                }

                SfxCue cue = AssetDatabase.LoadAssetAtPath<SfxCue>(path);
                if (cue == null)
                {
                    continue;
                }

                if (!TryBakeCueSyntheticVariants(cue, log, out string synthError, bitDepth, forceRebake))
                {
                    error = synthError;
                    return false;
                }
            }

            error = string.Empty;
            return true;
        }

        /// <summary>
        /// Runs the full build-time bake over all <see cref="SfxCue"/> assets in the project (or under <paramref name="searchFolder"/>)
        /// for <paramref name="target"/>: synthetic variants on all platforms, plus clip chain/graph parity bakes on
        /// <see cref="BuildTarget.WebGL"/>.
        /// </summary>
        public static bool TryBakeProjectForBuild(
            BuildTarget target,
            List<DspBakeLogEntry> log,
            List<WebClipSwap> webSwaps,
            out string error,
            DspWavBitDepth bitDepth = DefaultBitDepth,
            bool forceRebake = false,
            Action<WebClipSwap> beforeSwapSave = null,
            string searchFolder = null
        )
        {
            bool isWebGl = target == BuildTarget.WebGL;
            if (isWebGl && webSwaps == null)
            {
                error = "A non-null WebClipSwap list is required when baking a WebGL build.";
                return false;
            }

            string[] cueGuids = string.IsNullOrEmpty(searchFolder) ? AssetDatabase.FindAssets("t:SfxCue") : AssetDatabase.FindAssets("t:SfxCue", new[] { searchFolder });
            Array.Sort(cueGuids, StringComparer.Ordinal);
            foreach (string guid in cueGuids)
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (string.IsNullOrEmpty(path) || !path.StartsWith("Assets/", StringComparison.Ordinal))
                {
                    continue;
                }

                SfxCue cue = AssetDatabase.LoadAssetAtPath<SfxCue>(path);
                if (cue == null)
                {
                    continue;
                }

                if (!TryBakeCueSyntheticVariants(cue, log, out string synthError, bitDepth, forceRebake))
                {
                    error = synthError;
                    return false;
                }

                if (isWebGl && (cue.Chain != null || cue.Graph != null))
                {
                    if (!TryBakeCueForWeb(cue, log, webSwaps, out string webError, bitDepth, forceRebake, beforeSwapSave))
                    {
                        error = webError;
                        return false;
                    }
                }
            }

            error = string.Empty;
            return true;
        }

        [MenuItem("CONTEXT/DspGraphAsset/Bake to WAV (16-bit 48 kHz)")]
        private static void BakeSelectedGraph16Bit(MenuCommand command)
        {
            BakeGraphFromMenu(command.context as DspGraphAsset, DspWavBitDepth.Pcm16);
        }

        [MenuItem("CONTEXT/DspGraphAsset/Bake to WAV (24-bit 48 kHz)")]
        private static void BakeSelectedGraph24Bit(MenuCommand command)
        {
            BakeGraphFromMenu(command.context as DspGraphAsset, DspWavBitDepth.Pcm24);
        }

        [MenuItem("CONTEXT/SfxCue/Bake Synthetic Variants to WAV")]
        private static void BakeSelectedCueMenu(MenuCommand command)
        {
            SfxCue cue = command.context as SfxCue;
            if (cue == null)
            {
                return;
            }

            List<DspBakeLogEntry> log = new();
            if (!TryBakeCueSyntheticVariants(cue, log, out string error))
            {
                Debug.LogError($"DxAudio bake failed for '{cue.name}': {error}", cue);
                return;
            }

            Debug.Log($"DxAudio baked {log.Count} synthetic variant(s) for '{cue.name}'.", cue);
        }

        [MenuItem("Tools/Wallstop Studios/DxAudio/Bake All Synthetic Cues")]
        private static void BakeAllSyntheticCuesMenu()
        {
            List<DspBakeLogEntry> log = new();
            if (!TryBakeProjectSyntheticCues(log, out string error))
            {
                Debug.LogError($"DxAudio project bake failed: {error}");
                return;
            }

            Debug.Log($"DxAudio project bake completed with {log.Count} entry/entries.");
        }

        private static void BakeGraphFromMenu(DspGraphAsset graph, DspWavBitDepth bitDepth)
        {
            if (graph == null)
            {
                return;
            }

            if (!TryBakeGraph(graph, out AudioClip clip, out DspBakeLogEntry entry, out string error, bitDepth))
            {
                Debug.LogError($"DxAudio bake failed for '{graph.name}': {error}", graph);
                return;
            }

            Debug.Log($"DxAudio {entry.Action} '{entry.OutputAssetPath}' ({entry.FrameCount} frames, hash {entry.HashHex}).", clip);
        }

        private static float ResolveGraphDuration(DspGraphAsset graph, float requestedSeconds, int sampleRate)
        {
            if (0f < requestedSeconds && AudioMath.IsFinite(requestedSeconds))
            {
                return requestedSeconds;
            }

            if (graph.LoopLength.IsLooped && graph.LoopLength.TryGetLoopFrames(sampleRate, out long loopFrames) && 0L < loopFrames)
            {
                return (float)(loopFrames / (double)sampleRate);
            }

            return DefaultGraphBakeSeconds;
        }

        private static bool TryBakeRecipeToPath(
            string sourceAssetPath,
            SfxRenderRecipe recipe,
            string wavAssetPath,
            DspWavBitDepth bitDepth,
            bool forceRebake,
            out AudioClip bakedClip,
            out DspBakeLogEntry entry,
            out string error
        )
        {
            ulong hash = ComputeRecipeHash(recipe, bitDepth);
            string hashHex = DspBakeHash.FormatHex(hash);
            string fullWavPath = ToFullPath(wavAssetPath);

            if (!forceRebake && TryLoadMatchingClip(wavAssetPath, fullWavPath, hash, out AudioClip existingClip))
            {
                bakedClip = existingClip;
                entry = new DspBakeLogEntry(sourceAssetPath, wavAssetPath, hashHex, existingClip.samples, existingClip.frequency, existingClip.channels, DspBakeAction.Skipped);
                error = string.Empty;
                return true;
            }

            if (!DspClipSink.TryRenderPcm(recipe, out float[] pcm, out int frames, out int channels, out int sampleRate, out string renderError))
            {
                bakedClip = null;
                entry = default;
                error = renderError;
                return false;
            }

            if (!TryWriteAndImportWav(wavAssetPath, fullWavPath, pcm, frames, channels, sampleRate, bitDepth, hash, out AudioClip importedClip, out string writeError))
            {
                bakedClip = null;
                entry = default;
                error = writeError;
                return false;
            }

            bakedClip = importedClip;
            entry = new DspBakeLogEntry(sourceAssetPath, wavAssetPath, hashHex, frames, sampleRate, channels, DspBakeAction.Baked);
            error = string.Empty;
            return true;
        }

        private static bool TryLoadMatchingClip(string wavAssetPath, string fullWavPath, ulong expectedHash, out AudioClip clip)
        {
            if (!File.Exists(fullWavPath))
            {
                clip = null;
                return false;
            }

            AssetImporter importer = AssetImporter.GetAtPath(wavAssetPath);
            if (importer == null || !DspBakeHash.TryParseTag(importer.userData, out ulong storedHash) || storedHash != expectedHash)
            {
                clip = null;
                return false;
            }

            if (!DspBakeHash.TryParseTag(importer.userData, DspBakeHash.OutputTagPrefix, out ulong storedOutputHash))
            {
                clip = null;
                return false;
            }

            ulong actualOutputHash = DspBakeHash.ComputeBytes(File.ReadAllBytes(fullWavPath));
            if (actualOutputHash != storedOutputHash)
            {
                clip = null;
                return false;
            }

            AudioClip existing = AssetDatabase.LoadAssetAtPath<AudioClip>(wavAssetPath);
            if (existing == null)
            {
                clip = null;
                return false;
            }

            clip = existing;
            return true;
        }

        private static bool TryWriteAndImportWav(
            string wavAssetPath,
            string fullWavPath,
            float[] pcm,
            int frames,
            int channels,
            int sampleRate,
            DspWavBitDepth bitDepth,
            ulong hash,
            out AudioClip importedClip,
            out string error
        )
        {
            if (File.Exists(fullWavPath))
            {
                AssetImporter existingImporter = AssetImporter.GetAtPath(wavAssetPath);
                if (existingImporter == null || !DspBakeHash.TryParseTag(existingImporter.userData, out _))
                {
                    importedClip = null;
                    error = $"Refusing to overwrite existing unowned WAV '{wavAssetPath}' (missing DxAudio bake hash tag).";
                    return false;
                }
            }

            if (!DspWavWriter.TryWriteBytes(pcm, frames, channels, sampleRate, bitDepth, out byte[] wavBytes, out string writeError))
            {
                importedClip = null;
                error = writeError;
                return false;
            }

            string directory = Path.GetDirectoryName(fullWavPath);
            if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllBytes(fullWavPath, wavBytes);
            ulong outputHash = DspBakeHash.ComputeBytes(wavBytes);

            AssetDatabase.ImportAsset(wavAssetPath, ImportAssetOptions.ForceSynchronousImport);
            AssetImporter importer = AssetImporter.GetAtPath(wavAssetPath);
            if (importer != null)
            {
                string updatedUserData = DspBakeHash.UpsertTag(importer.userData, DspBakeHash.TagPrefix, hash);
                updatedUserData = DspBakeHash.UpsertTag(updatedUserData, DspBakeHash.OutputTagPrefix, outputHash);
                if (!string.Equals(importer.userData, updatedUserData, StringComparison.Ordinal))
                {
                    importer.userData = updatedUserData;
                    importer.SaveAndReimport();
                }
            }

            AudioClip loaded = AssetDatabase.LoadAssetAtPath<AudioClip>(wavAssetPath);
            if (loaded == null)
            {
                importedClip = null;
                error = $"Unity did not import baked WAV at '{wavAssetPath}'.";
                return false;
            }

            importedClip = loaded;
            error = string.Empty;
            return true;
        }

        private static bool TryReadClipSamples(AudioClip clip, out float[] samples, out int frames, out int channels, out int sampleRate, out string error)
        {
            if (clip == null)
            {
                samples = null;
                frames = 0;
                channels = 0;
                sampleRate = 0;
                error = "AudioClip is null.";
                return false;
            }

            if (clip.loadType == AudioClipLoadType.Streaming)
            {
                samples = null;
                frames = 0;
                channels = 0;
                sampleRate = 0;
                error = $"AudioClip '{clip.name}' uses Streaming load type; switch to DecompressOnLoad to bake DSP for WebGL.";
                return false;
            }

            if (clip.loadState != AudioDataLoadState.Loaded)
            {
                clip.LoadAudioData();
                int waitSteps = 0;
                while (clip.loadState == AudioDataLoadState.Loading && waitSteps < 400)
                {
                    Thread.Sleep(5);
                    ++waitSteps;
                }

                if (clip.loadState != AudioDataLoadState.Loaded)
                {
                    samples = null;
                    frames = 0;
                    channels = 0;
                    sampleRate = 0;
                    error = $"Could not load PCM data for AudioClip '{clip.name}' (state: {clip.loadState}, loadInBackground: {clip.loadInBackground}).";
                    return false;
                }
            }

            int clipFrames = clip.samples;
            int clipChannels = clip.channels;
            int clipRate = clip.frequency;
            long totalSamplesLong = (long)clipFrames * clipChannels;
            if (clipFrames <= 0 || clipChannels <= 0 || clipRate <= 0 || int.MaxValue < totalSamplesLong)
            {
                samples = null;
                frames = 0;
                channels = 0;
                sampleRate = 0;
                error = $"AudioClip '{clip.name}' has invalid or oversized format ({clipFrames} frames, {clipChannels} ch, {clipRate} Hz).";
                return false;
            }

            float[] buffer = new float[(int)totalSamplesLong];
            if (!clip.GetData(buffer, 0))
            {
                samples = null;
                frames = 0;
                channels = 0;
                sampleRate = 0;
                error = $"AudioClip.GetData failed for '{clip.name}'.";
                return false;
            }

            samples = buffer;
            frames = clipFrames;
            channels = clipChannels;
            sampleRate = clipRate;
            error = string.Empty;
            return true;
        }

        private static string BuildSiblingWavPath(string sourceAssetPath, string assetName, string suffix)
        {
            int lastSlash = sourceAssetPath.LastIndexOf('/');
            string normalizedDir = 0 < lastSlash ? sourceAssetPath.Substring(0, lastSlash) : "Assets";
            string baseName = string.IsNullOrWhiteSpace(assetName) ? Path.GetFileNameWithoutExtension(sourceAssetPath) : assetName;
            return $"{normalizedDir}/{baseName}{suffix}.wav";
        }

        private static string ToFullPath(string assetPath)
        {
            string projectRoot = Path.GetDirectoryName(Application.dataPath);
            return Path.GetFullPath(Path.Combine(projectRoot ?? string.Empty, assetPath));
        }

        private static void HashChain(DspChainAsset chain, ref DspBakeHash hash)
        {
            if (chain == null)
            {
                hash.AddBool(false);
                return;
            }

            hash.AddBool(true);
            IReadOnlyList<DspEffectAsset> effects = chain.Effects;
            int effectCount = effects != null ? effects.Count : 0;
            hash.AddInt32(effectCount);
            for (int index = 0; index < effectCount; ++index)
            {
                HashLeafAsset(effects[index], ref hash);
            }
        }

        private static void HashLeafAsset(ScriptableObject asset, ref DspBakeHash hash)
        {
            if (asset == null)
            {
                hash.AddBool(false);
                return;
            }

            hash.AddBool(true);
            hash.AddString(asset.GetType().FullName);
            hash.AddString(EditorJsonUtility.ToJson(asset, false));
        }

        private static void HashGraph(DspGraphAsset graph, HashSet<DspGraphAsset> visited, ref DspBakeHash hash)
        {
            if (graph == null)
            {
                hash.AddBool(false);
                return;
            }

            hash.AddBool(true);
            if (!visited.Add(graph))
            {
                hash.AddString("<cycle>");
                return;
            }

            hash.AddString(graph.InputNode);
            hash.AddString(graph.OutputNode);

            DspLoopLength loop = graph.LoopLength;
            hash.AddInt32(loop.Bars);
            hash.AddInt32(loop.BeatsPerBar);
            hash.AddInt32(loop.StepsPerBeat);
            hash.AddSingle(loop.Bpm);
            hash.AddSingle(loop.LoopSeconds);

            IReadOnlyList<SfxRenderKnob> initial = graph.InitialParameters;
            if (initial.Count != 0)
            {
                hash.AddString("initial parameters");
                hash.AddInt32(initial.Count);
                for (int index = 0; index < initial.Count; ++index)
                {
                    SfxRenderKnob knob = initial[index];
                    hash.AddString(knob.NodePath);
                    hash.AddString(knob.ParameterKey);
                    hash.AddSingle(knob.Value);
                }
            }

            IReadOnlyList<DspExposedKnob> exposedKnobs = graph.ExposedKnobs;
            int exposedCount = exposedKnobs != null ? exposedKnobs.Count : 0;
            hash.AddInt32(exposedCount);
            for (int index = 0; index < exposedCount; ++index)
            {
                DspExposedKnob knob = exposedKnobs[index];
                hash.AddString(knob.Name);
                hash.AddString(knob.NodePath);
                hash.AddString(knob.ParameterKey);
                hash.AddSingle(knob.DefaultValue);
                hash.AddSingle(knob.MinimumValue);
                hash.AddSingle(knob.MaximumValue);
            }

            IReadOnlyList<DspGraphEdge> edges = graph.Edges;
            int edgeCount = edges != null ? edges.Count : 0;
            hash.AddInt32(edgeCount);
            for (int index = 0; index < edgeCount; ++index)
            {
                DspGraphEdge edge = edges[index];
                if (edge == null)
                {
                    hash.AddBool(false);
                    continue;
                }

                hash.AddBool(true);
                hash.AddString(edge.From);
                hash.AddString(edge.To);
                hash.AddBool(edge.IsModulation);
                hash.AddString(edge.ParameterKey);
                hash.AddSingle(edge.Attenuator);
                hash.AddSingle(edge.Offset);
                hash.AddInt32(edge.TargetEffectIndex);
            }

            IReadOnlyList<DspGraphNode> nodes = graph.Nodes;
            int nodeCount = nodes != null ? nodes.Count : 0;
            hash.AddInt32(nodeCount);
            for (int index = 0; index < nodeCount; ++index)
            {
                DspGraphNode node = nodes[index];
                if (node == null)
                {
                    hash.AddBool(false);
                    continue;
                }

                hash.AddBool(true);
                hash.AddString(node.Name);
                HashChain(node.Chain, ref hash);
                HashLeafAsset(node.Source, ref hash);
                HashGraph(node.Module, visited, ref hash);

                IReadOnlyList<DspKnobValue> knobValues = node.KnobValues;
                int valueCount = knobValues != null ? knobValues.Count : 0;
                hash.AddInt32(valueCount);
                for (int valueIndex = 0; valueIndex < valueCount; ++valueIndex)
                {
                    DspKnobValue kv = knobValues[valueIndex];
                    hash.AddString(kv.Knob);
                    hash.AddSingle(kv.Value);
                }
            }

            visited.Remove(graph);
        }

        /// <summary>Tracks an original clip reference swapped during a WebGL build so postprocess can restore it.</summary>
        public readonly struct WebClipSwap : IEquatable<WebClipSwap>
        {
            public string CueAssetPath { get; }

            public int VariantIndex { get; }

            public AudioClip OriginalClip { get; }

            public WebClipSwap(string cueAssetPath, int variantIndex, AudioClip originalClip)
            {
                CueAssetPath = cueAssetPath ?? string.Empty;
                VariantIndex = variantIndex;
                OriginalClip = originalClip;
            }

            public bool Equals(WebClipSwap other)
            {
                return string.Equals(CueAssetPath, other.CueAssetPath, StringComparison.Ordinal) && VariantIndex == other.VariantIndex && OriginalClip == other.OriginalClip;
            }

            public override bool Equals(object obj)
            {
                return obj is WebClipSwap other && Equals(other);
            }

            public override int GetHashCode()
            {
                HashCode hash = new();
                hash.Add(CueAssetPath, StringComparer.Ordinal);
                hash.Add(VariantIndex);
                hash.Add(OriginalClip != null ? OriginalClip.GetHashCode() : 0);
                return hash.ToHashCode();
            }
        }
    }
}
