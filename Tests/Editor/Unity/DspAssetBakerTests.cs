namespace WallstopStudios.DxAudio.Tests
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using NUnit.Framework;
    using UnityEditor;
    using UnityEngine;
    using WallstopStudios.DxAudio.Editor;

    public sealed class DspAssetBakerTests
    {
        private static string CreateTempAssetFolder()
        {
            string folderName = "DxAudioBakeTest_" + Guid.NewGuid().ToString("N");
            string guid = AssetDatabase.CreateFolder("Assets", folderName);
            string path = AssetDatabase.GUIDToAssetPath(guid);
            Assert.That(string.IsNullOrEmpty(path), Is.False);
            return path;
        }

        private static void DeleteTempAssetFolder(string folderPath)
        {
            if (!string.IsNullOrEmpty(folderPath) && AssetDatabase.IsValidFolder(folderPath))
            {
                AssetDatabase.DeleteAsset(folderPath);
                AssetDatabase.Refresh();
            }
        }

        private static string ToFullPath(string assetPath)
        {
            string projectRoot = Path.GetDirectoryName(Application.dataPath);
            return Path.GetFullPath(Path.Combine(projectRoot ?? string.Empty, assetPath));
        }

        private static DspGraphAsset CreateSavedSynthGraph(string folder, out DspFilterAsset filterAsset)
        {
            DspPolyBlepOscillatorAsset osc = DspPolyBlepOscillatorAsset.Create(DspWaveform.Saw, frequencyHz: 220f, pulseWidth: 0.5f, gain: 0.5f);
            AssetDatabase.CreateAsset(osc, $"{folder}/TestOsc.asset");

            filterAsset = DspFilterAsset.Create(DspFilterMode.LowPass, frequencyHz: 1_800f);
            AssetDatabase.CreateAsset(filterAsset, $"{folder}/TestFilter.asset");

            DspChainAsset chain = DspChainAsset.Create(new DspEffectAsset[] { filterAsset });
            AssetDatabase.CreateAsset(chain, $"{folder}/TestChain.asset");

            DspGraphAsset graph = DspGraphAsset.CreateSourceGraph(
                new[] { DspGraphNode.ForSource("osc", osc), new DspGraphNode("out", chain) },
                new[] { new DspGraphEdge("osc", "out") },
                "out"
            );
            AssetDatabase.CreateAsset(graph, $"{folder}/TestSynthGraph.asset");
            AssetDatabase.SaveAssets();
            return graph;
        }

        private static DspBakeLogEntry FindLogEntryForSource(IReadOnlyList<DspBakeLogEntry> log, string sourcePath)
        {
            if (log == null)
            {
                return default;
            }

            int count = log.Count;
            for (int index = 0; index < count; ++index)
            {
                if (string.Equals(log[index].SourceAssetPath, sourcePath, StringComparison.Ordinal))
                {
                    return log[index];
                }
            }

            return default;
        }

        [Test]
        public void BakesStandaloneGraphToWavNextToAssetAndSkipsWhenHashUnchanged()
        {
            string folder = CreateTempAssetFolder();
            try
            {
                DspGraphAsset graph = CreateSavedSynthGraph(folder, out DspFilterAsset filterAsset);

                bool firstOk = DspAssetBaker.TryBakeGraph(
                    graph,
                    out AudioClip firstClip,
                    out DspBakeLogEntry firstEntry,
                    out string firstError,
                    bitDepth: DspWavBitDepth.Pcm16,
                    seed: 7UL,
                    lengthSeconds: 0.25f,
                    sampleRate: 48_000,
                    channels: 1
                );
                Assert.That(firstOk, Is.True, firstError);
                Assert.That(firstClip != null, Is.True);
                Assert.That(firstEntry.Action, Is.EqualTo(DspBakeAction.Baked));
                Assert.That(firstEntry.OutputAssetPath, Is.EqualTo($"{folder}/TestSynthGraph.wav"));
                Assert.That(firstEntry.FrameCount, Is.EqualTo(12_000));
                Assert.That(firstEntry.SampleRate, Is.EqualTo(48_000));
                Assert.That(firstEntry.Channels, Is.EqualTo(1));
                Assert.That(firstEntry.HashHex.Length, Is.EqualTo(16));

                // Second bake with identical parameters skips rendering.
                bool secondOk = DspAssetBaker.TryBakeGraph(
                    graph,
                    out AudioClip secondClip,
                    out DspBakeLogEntry secondEntry,
                    out string secondError,
                    bitDepth: DspWavBitDepth.Pcm16,
                    seed: 7UL,
                    lengthSeconds: 0.25f,
                    sampleRate: 48_000,
                    channels: 1
                );
                Assert.That(secondOk, Is.True, secondError);
                Assert.That(secondClip == firstClip, Is.True);
                Assert.That(secondEntry.Action, Is.EqualTo(DspBakeAction.Skipped));
                Assert.That(secondEntry.HashHex, Is.EqualTo(firstEntry.HashHex));

                // Mutating a filter parameter invalidates the hash and triggers re-bake at the same bit depth.
                SerializedObject serializedFilter = new(filterAsset);
                serializedFilter.FindProperty("_frequencyHz").floatValue = 600f;
                serializedFilter.ApplyModifiedPropertiesWithoutUndo();
                EditorUtility.SetDirty(filterAsset);
                AssetDatabase.SaveAssets();

                bool thirdOk = DspAssetBaker.TryBakeGraph(
                    graph,
                    out AudioClip thirdClip,
                    out DspBakeLogEntry thirdEntry,
                    out string thirdError,
                    bitDepth: DspWavBitDepth.Pcm16,
                    seed: 7UL,
                    lengthSeconds: 0.25f,
                    sampleRate: 48_000,
                    channels: 1
                );
                Assert.That(thirdOk, Is.True, thirdError);
                Assert.That(thirdClip != null, Is.True);
                Assert.That(thirdEntry.Action, Is.EqualTo(DspBakeAction.Baked));
                Assert.That(thirdEntry.HashHex, Is.Not.EqualTo(firstEntry.HashHex));

                // Switching to 24-bit PCM also invalidates the hash and writes a 24-bit WAV.
                bool fourthOk = DspAssetBaker.TryBakeGraph(
                    graph,
                    out AudioClip fourthClip,
                    out DspBakeLogEntry fourthEntry,
                    out string fourthError,
                    bitDepth: DspWavBitDepth.Pcm24,
                    seed: 7UL,
                    lengthSeconds: 0.25f,
                    sampleRate: 48_000,
                    channels: 1
                );
                Assert.That(fourthOk, Is.True, fourthError);
                Assert.That(fourthClip != null, Is.True);
                Assert.That(fourthEntry.Action, Is.EqualTo(DspBakeAction.Baked));
                Assert.That(fourthEntry.HashHex, Is.Not.EqualTo(thirdEntry.HashHex));

                byte[] wavBytes = File.ReadAllBytes(ToFullPath(fourthEntry.OutputAssetPath));
                bool readOk = DspWavWriter.TryRead(wavBytes, out _, out int frames, out int channels, out int rate, out DspWavBitDepth depth, out string readError);
                Assert.That(readOk, Is.True, readError);
                Assert.That(frames, Is.EqualTo(12_000));
                Assert.That(channels, Is.EqualTo(1));
                Assert.That(rate, Is.EqualTo(48_000));
                Assert.That(depth, Is.EqualTo(DspWavBitDepth.Pcm24));
            }
            finally
            {
                DeleteTempAssetFolder(folder);
            }
        }

        [Test]
        public void PreprocessBuildBakesSyntheticVariantsAndSkipsUnchangedOnSecondRun()
        {
            string folder = CreateTempAssetFolder();
            try
            {
                DspGraphAsset graph = CreateSavedSynthGraph(folder, out _);
                SfxRenderRecipe recipe = new(graph, seed: 11UL, lengthSeconds: 0.2f, sampleRate: 48_000, channels: 1);
                SfxCue cue = SfxCue.Create(new[] { SfxVariant.FromRecipe(recipe) }, key: "bake-synth-test");
                string cuePath = $"{folder}/BakeSynthCue.asset";
                AssetDatabase.CreateAsset(cue, cuePath);
                AssetDatabase.SaveAssets();

                DxAudioBakeBuildPreprocessor.RunPreprocess(BuildTarget.StandaloneWindows64, folder);

                DspBakeLogEntry firstEntry = FindLogEntryForSource(DxAudioBakeBuildPreprocessor.LastBuildLog, cuePath);
                Assert.That(firstEntry.SourceAssetPath, Is.EqualTo(cuePath));
                Assert.That(firstEntry.Action, Is.EqualTo(DspBakeAction.Baked));
                Assert.That(cue.Variants[0].Clip != null, Is.True);

                DxAudioBakeBuildPreprocessor.RunPreprocess(BuildTarget.StandaloneWindows64, folder);

                DspBakeLogEntry secondEntry = FindLogEntryForSource(DxAudioBakeBuildPreprocessor.LastBuildLog, cuePath);
                Assert.That(secondEntry.SourceAssetPath, Is.EqualTo(cuePath));
                Assert.That(secondEntry.Action, Is.EqualTo(DspBakeAction.Skipped));
                Assert.That(secondEntry.HashHex, Is.EqualTo(firstEntry.HashHex));
            }
            finally
            {
                try
                {
                    DxAudioBakeBuildPreprocessor.RunPostprocess();
                }
                finally
                {
                    DeleteTempAssetFolder(folder);
                }
            }
        }

        [Test]
        public void WebBuildBakeMatchesNativeAudioFilterHostWithinZeroPointOneDecibelsRmsAndRestoresCue()
        {
            string folder = CreateTempAssetFolder();
            try
            {
                const int sampleRate = 48_000;
                const int channels = 1;
                const int frames = 12_000;
                const int blockFrames = 256;

                float[] drySamples = new float[frames];
                for (int index = 0; index < frames; ++index)
                {
                    float t = index / (float)sampleRate;
                    drySamples[index] = Mathf.Sin(2f * Mathf.PI * 880f * t) * 0.7f;
                }

                string dryWavPath = $"{folder}/DryTone.wav";
                Assert.That(
                    DspWavWriter.TryWriteBytes(drySamples, frames, channels, sampleRate, DspWavBitDepth.Pcm16, out byte[] dryWavBytes, out string dryWavError),
                    Is.True,
                    dryWavError
                );
                File.WriteAllBytes(ToFullPath(dryWavPath), dryWavBytes);
                AssetDatabase.ImportAsset(dryWavPath, ImportAssetOptions.ForceSynchronousImport);
                AudioClip dryClip = AssetDatabase.LoadAssetAtPath<AudioClip>(dryWavPath);
                Assert.That(dryClip != null, Is.True);

                DspFilterAsset chainFilter = DspFilterAsset.Create(DspFilterMode.LowPass, frequencyHz: 250f);
                DspDistortionAsset chainDistortion = DspDistortionAsset.Create(drive: 3f);
                AssetDatabase.CreateAsset(chainFilter, $"{folder}/WebChainFilter.asset");
                AssetDatabase.CreateAsset(chainDistortion, $"{folder}/WebChainDistortion.asset");
                DspChainAsset cueChain = DspChainAsset.Create(new DspEffectAsset[] { chainFilter, chainDistortion });
                AssetDatabase.CreateAsset(cueChain, $"{folder}/WebCueChain.asset");

                DspFilterAsset branchFilter = DspFilterAsset.Create(DspFilterMode.HighPass, frequencyHz: 200f);
                AssetDatabase.CreateAsset(branchFilter, $"{folder}/WebBranchFilter.asset");
                DspChainAsset branchChain = DspChainAsset.Create(new DspEffectAsset[] { branchFilter });
                AssetDatabase.CreateAsset(branchChain, $"{folder}/WebBranchChain.asset");
                DspGraphAsset cueGraph = DspGraphAsset.Create(
                    new[] { new DspGraphNode("in", null), new DspGraphNode("branch", branchChain), new DspGraphNode("out", null) },
                    new[] { new DspGraphEdge("in", "branch"), new DspGraphEdge("branch", "out") },
                    "in",
                    "out"
                );
                AssetDatabase.CreateAsset(cueGraph, $"{folder}/WebCueGraph.asset");

                SfxCue cue = SfxCue.CreateWithGraph(new[] { new SfxVariant(dryClip) }, cueGraph, key: "web-parity-test", chain: cueChain);
                string cuePath = $"{folder}/WebParityCue.asset";
                AssetDatabase.CreateAsset(cue, cuePath);
                AssetDatabase.SaveAssets();

                DxAudioBakeBuildPreprocessor.RunPreprocess(BuildTarget.WebGL, folder);

                DspBakeLogEntry webEntry = FindLogEntryForSource(DxAudioBakeBuildPreprocessor.LastBuildLog, cuePath);
                Assert.That(webEntry.SourceAssetPath, Is.EqualTo(cuePath));
                Assert.That(webEntry.Action, Is.EqualTo(DspBakeAction.Baked));
                Assert.That(webEntry.OutputAssetPath, Does.EndWith("_web.wav"));
                Assert.That(0 < webEntry.FrameCount, Is.True);
                Assert.That(0d < webEntry.DurationSeconds, Is.True);
                Assert.That(cue.Variants[0].Clip != null, Is.True);
                Assert.That(cue.Variants[0].Clip != dryClip, Is.True);

                // Read pre-import WAV directly from disk (WebGL imports AAC lossily).
                byte[] webWavBytes = File.ReadAllBytes(ToFullPath(webEntry.OutputAssetPath));
                Assert.That(
                    DspWavWriter.TryRead(webWavBytes, out float[] bakedWebPcm, out int bakedFrames, out int bakedChannels, out int bakedRate, out _, out string readError),
                    Is.True,
                    readError
                );
                Assert.That(bakedFrames, Is.EqualTo(dryClip.samples));
                Assert.That(bakedChannels, Is.EqualTo(dryClip.channels));
                Assert.That(bakedRate, Is.EqualTo(dryClip.frequency));

                // Run native chain + graph at the clip's exact format and compare RMS within 0.1 dB.
                float[] importedDryPcm = new float[dryClip.samples * dryClip.channels];
                Assert.That(dryClip.GetData(importedDryPcm, 0), Is.True);

                DspChain nativeChain = cueChain.CreateChain();
                Assert.That(nativeChain.TryPrepare(dryClip.frequency, blockFrames, dryClip.channels), Is.True);
                Assert.That(cueGraph.TryCreateGraph(out DspGraph nativeGraph, out int inNode, out int outNode), Is.True);
                Assert.That(nativeGraph.TryPrepare(dryClip.frequency, blockFrames, dryClip.channels, inNode, outNode), Is.True);

                float[] nativePcm = (float[])importedDryPcm.Clone();
                int nativeLength = nativePcm.Length;
                int samplesPerBlock = blockFrames * dryClip.channels;
                for (int offset = 0; offset < nativeLength; offset += samplesPerBlock)
                {
                    int remaining = nativeLength - offset;
                    int count = remaining < samplesPerBlock ? remaining : samplesPerBlock;
                    nativeChain.Process(nativePcm, offset, count, dryClip.channels);
                    nativeGraph.Process(nativePcm, offset, count, dryClip.channels);
                }

                double nativeRmsDb = AudioMeasure.MeasureLevel(nativePcm, dryClip.channels).RmsDecibels;
                double bakedWebRmsDb = AudioMeasure.MeasureLevel(bakedWebPcm, bakedChannels).RmsDecibels;
                double dryRmsDb = AudioMeasure.MeasureLevel(importedDryPcm, dryClip.channels).RmsDecibels;

                Assert.That(Math.Abs(bakedWebRmsDb - nativeRmsDb), Is.LessThanOrEqualTo(0.1d));
                Assert.That(Math.Abs(nativeRmsDb - dryRmsDb), Is.GreaterThan(1.0d));

                // Simulate domain reload / failed build recovery: clear in-memory swap list, then restore from persisted file.
                DxAudioBakeBuildPreprocessor.ResetInMemorySwapCache();
                DxAudioBakeBuildPreprocessor.RunPostprocess();
                Assert.That(cue.Variants[0].Clip == dryClip, Is.True);
            }
            finally
            {
                try
                {
                    DxAudioBakeBuildPreprocessor.RunPostprocess();
                }
                finally
                {
                    DeleteTempAssetFolder(folder);
                }
            }
        }
    }
}
