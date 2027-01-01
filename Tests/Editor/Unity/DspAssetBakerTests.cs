namespace WallstopStudios.DxAudio.Tests
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using NUnit.Framework;
    using UnityEditor;
    using UnityEngine;
    using WallstopStudios.DxAudio.Editor;
    using AllocationCounter = WallstopStudios.DxAudio.Tests.Editor.AllocationCounter;
    using MadeObjects = WallstopStudios.DxAudio.Tests.Editor.MadeObjects;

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
            DspPolyBlepOscillatorAsset osc = DspPolyBlepOscillatorAsset.Create(new DspPolyBlepOscillatorOptions { FrequencyHz = 220f, Gain = 0.5f });
            AssetDatabase.CreateAsset(osc, $"{folder}/TestOsc.asset");

            filterAsset = DspFilterAsset.Create(new DspFilterOptions { FrequencyHz = 1_800f });
            AssetDatabase.CreateAsset(filterAsset, $"{folder}/TestFilter.asset");

            DspChainAsset chain = DspChainAsset.Create(new(filterAsset));
            AssetDatabase.CreateAsset(chain, $"{folder}/TestChain.asset");

            DspGraphAsset graph = DspGraphAsset.Create(
                new DspGraphOptions
                {
                    Nodes = new[] { DspGraphNode.ForSource("osc", osc), new DspGraphNode("out", chain) },
                    Edges = new[] { new DspGraphEdge("osc", "out") },
                    OutputNode = "out",
                }
            );
            AssetDatabase.CreateAsset(graph, $"{folder}/TestSynthGraph.asset");
            AssetDatabase.SaveAssets();
            return graph;
        }

        /// <summary>Builds a graph that fills every list the bake hash walks, with no leaf asset, so no Unity JSON enters its hash.</summary>
        private static DspGraphAsset CreateLeafFreeGraph(MadeObjects made, out DspChainAsset chain, out DspGraphAsset module)
        {
            module = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[] { new DspGraphNode("in", null), new DspGraphNode("mix", null) },
                        Edges = new[] { new DspGraphEdge("in", "mix") },
                        InputNode = "in",
                        OutputNode = "mix",
                        ExposedKnobs = new[] { new DspExposedKnob("Level", new("mix", "gain"), 0.5f, 0f, 1f) },
                    }
                )
            );
            chain = made.Track(DspChainAsset.Create(new(null, null, null)));
            DspGraphAsset graph = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[]
                        {
                            new DspGraphNode("in", chain),
                            null,
                            DspGraphNode.ForModule("mod", module, new[] { new DspKnobValue("Level", 0.25f), new DspKnobValue("Tone", -3f) }),
                            new DspGraphNode("out", null),
                        },
                        Edges = new[]
                        {
                            new DspGraphEdge("in", "mod"),
                            null,
                            DspGraphEdge.ForModulation("in", new("out", "1.cutoff", 1), 0.5f, 0.125f),
                            new DspGraphEdge("mod", "out"),
                        },
                        InputNode = "in",
                        OutputNode = "out",
                        ExposedKnobs = new[] { new DspExposedKnob("Drive", new("in", "0.drive"), 0.2f, 0f, 1f), new DspExposedKnob("Mix", new("out", "mix"), 1f, 0f, 1f) },
                        LoopLength = new DspLoopLength
                        {
                            Bars = 2,
                            BeatsPerBar = 3,
                            StepsPerBeat = 4,
                            Bpm = 96f,
                        },
                    }
                )
            );
            graph.SetInitialParameters(new List<SfxRenderKnob> { new(new("in", "0.drive"), 0.3f), new(new("mod/mix", "gain"), 0.75f) });
            return graph;
        }

        private static DspBakeLogEntry FindLogEntryForSource(IReadOnlyList<DspBakeLogEntry> log, string sourcePath)
        {
            if (log == null)
            {
                return new();
            }

            int count = log.Count;
            for (int index = 0; index < count; ++index)
            {
                if (string.Equals(log[index].SourceAssetPath, sourcePath, StringComparison.Ordinal))
                {
                    return log[index];
                }
            }

            return new();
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
        public void AGraphBakeRendersEachSettingOfTheCall()
        {
            string folder = CreateTempAssetFolder();
            try
            {
                DspGraphAsset graph = CreateSavedSynthGraph(folder, out _);

                // Every value differs from its default, so a setting that the bake drops changes the hash.
                bool isBaked = DspAssetBaker.TryBakeGraph(
                    graph,
                    out _,
                    out DspBakeLogEntry entry,
                    out string error,
                    bitDepth: DspWavBitDepth.Pcm24,
                    seed: 7UL,
                    lengthSeconds: 0.25f,
                    sampleRate: 16_000,
                    channels: 2
                );

                Assert.That(isBaked, Is.True, error);
                Assert.That(entry.FrameCount, Is.EqualTo(4_000));
                Assert.That(entry.SampleRate, Is.EqualTo(16_000));
                Assert.That(entry.Channels, Is.EqualTo(2));
                SfxRenderRecipe recipe = new(
                    new(graph)
                    {
                        Seed = 7UL,
                        LengthSeconds = 0.25f,
                        SampleRate = 16_000,
                        Channels = 2,
                    }
                );
                Assert.That(entry.HashHex, Is.EqualTo(DspBakeHash.FormatHex(DspAssetBaker.ComputeRecipeHash(recipe, DspWavBitDepth.Pcm24))));
            }
            finally
            {
                DeleteTempAssetFolder(folder);
            }
        }

        [Test]
        public void ACueBakeSaysWhichToneCannotPlay()
        {
            string folder = CreateTempAssetFolder();
            try
            {
                DspToneBankAsset pad = DspToneBankAsset.Create(new DspToneBankOptions(new DspTone[] { new DspTone(1f, 1f), new DspTone(0f, 0.5f) }));
                AssetDatabase.CreateAsset(pad, $"{folder}/Pad.asset");
                DspGraphAsset graph = DspGraphAsset.Create(new DspGraphOptions { Nodes = new[] { DspGraphNode.ForSource("pad", pad) }, OutputNode = "pad" });
                AssetDatabase.CreateAsset(graph, $"{folder}/PadGraph.asset");
                SfxRenderRecipe recipe = new(
                    new(graph)
                    {
                        Seed = 11UL,
                        LengthSeconds = 0.2f,
                        SampleRate = 48_000,
                        Channels = 1,
                    }
                );
                SfxCue cue = SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(recipe) }) { Key = "bake-bad-tone" });
                AssetDatabase.CreateAsset(cue, $"{folder}/PadCue.asset");

                Assert.That(DspAssetBaker.TryBakeCueSyntheticVariants(cue, null, out string error), Is.False);
                Assert.That(
                    error,
                    Does.EndWith(
                        "Source node \"pad\" failed to create a source instance. Tone 2 of 2 needs a finite ratio above 0 and a finite amplitude of at least 0, not 0 and 0.5."
                    )
                );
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
                SfxRenderRecipe recipe = new(
                    new(graph)
                    {
                        Seed = 11UL,
                        LengthSeconds = 0.2f,
                        SampleRate = 48_000,
                        Channels = 1,
                    }
                );
                SfxCue cue = SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(recipe) }) { Key = "bake-synth-test" });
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

                DspFilterAsset chainFilter = DspFilterAsset.Create(new DspFilterOptions { FrequencyHz = 250f });
                DspDistortionAsset chainDistortion = DspDistortionAsset.Create(new DspDistortionOptions { Drive = 3f });
                AssetDatabase.CreateAsset(chainFilter, $"{folder}/WebChainFilter.asset");
                AssetDatabase.CreateAsset(chainDistortion, $"{folder}/WebChainDistortion.asset");
                DspChainAsset cueChain = DspChainAsset.Create(new(chainFilter, chainDistortion));
                AssetDatabase.CreateAsset(cueChain, $"{folder}/WebCueChain.asset");

                DspFilterAsset branchFilter = DspFilterAsset.Create(new DspFilterOptions { Mode = DspFilterMode.HighPass, FrequencyHz = 200f });
                AssetDatabase.CreateAsset(branchFilter, $"{folder}/WebBranchFilter.asset");
                DspChainAsset branchChain = DspChainAsset.Create(new(branchFilter));
                AssetDatabase.CreateAsset(branchChain, $"{folder}/WebBranchChain.asset");
                DspGraphAsset cueGraph = DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[] { new DspGraphNode("in", null), new DspGraphNode("branch", branchChain), new DspGraphNode("out", null) },
                        Edges = new[] { new DspGraphEdge("in", "branch"), new DspGraphEdge("branch", "out") },
                        InputNode = "in",
                        OutputNode = "out",
                    }
                );
                AssetDatabase.CreateAsset(cueGraph, $"{folder}/WebCueGraph.asset");

                SfxCue cue = SfxCue.Create(
                    new SfxCueOptions(new[] { new SfxVariant(dryClip) })
                    {
                        Graph = cueGraph,
                        Key = "web-parity-test",
                        Chain = cueChain,
                    }
                );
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

        [Test]
        public void BakeHashesKeepTheirValuesSoStoredBakeTagsStillMatch()
        {
            using MadeObjects made = new();
            DspGraphAsset graph = CreateLeafFreeGraph(made, out DspChainAsset chain, out _);
            SfxRenderRecipe recipe = new(
                new(graph)
                {
                    Seed = 42UL,
                    LengthSeconds = 1.5f,
                    SampleRate = 44_100,
                    Channels = 2,
                    AttenuationDecibels = -6f,
                    Knobs = new[] { new SfxRenderKnob(new("in", "0.drive"), 0.6f), new SfxRenderKnob(new("out", "mix"), 0.9f) },
                }
            );

            // A new value re-bakes every stored WAV: change one only with a HashFormatVersion or DspRenderer.RenderVersion bump.
            Assert.That(DspBakeHash.FormatHex(DspAssetBaker.ComputeGraphHash(graph)), Is.EqualTo("ee8ee136ae07a16b"));
            Assert.That(DspBakeHash.FormatHex(DspAssetBaker.ComputeChainHash(chain)), Is.EqualTo("07f653c56049da82"));
            Assert.That(DspBakeHash.FormatHex(DspAssetBaker.ComputeRecipeHash(recipe, DspWavBitDepth.Pcm24)), Is.EqualTo("be86a9cbf52b02ce"));
            Assert.That(
                DspBakeHash.FormatHex(DspAssetBaker.ComputeWebClipHash(new[] { 0.5f, -0.25f, 0f, 1f }, 2, 48_000, chain, graph, DspWavBitDepth.Pcm16)),
                Is.EqualTo("4cefca53a533361a")
            );
        }

        [Test]
        public void ARaisedRenderVersionBakesEachAssetOnceAndThenSkips()
        {
            string folder = CreateTempAssetFolder();
            List<DspAssetBaker.WebClipSwap> swaps = new();
            try
            {
                DspGraphAsset graph = CreateSavedSynthGraph(folder, out _);
                SfxRenderRecipe recipe = new(
                    new(graph)
                    {
                        Seed = 19UL,
                        LengthSeconds = 0.2f,
                        SampleRate = 48_000,
                        Channels = 1,
                    }
                );
                SfxCue synthCue = SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(recipe) }) { Key = "render-version-synth" });
                AssetDatabase.CreateAsset(synthCue, $"{folder}/RenderVersionSynthCue.asset");

                const int DryFrames = 2_400;
                float[] drySamples = new float[DryFrames];
                for (int index = 0; index < DryFrames; ++index)
                {
                    drySamples[index] = Mathf.Sin((2f * Mathf.PI * 440f * index) / 48_000f) * 0.5f;
                }

                string dryWavPath = $"{folder}/RenderVersionDry.wav";
                Assert.That(DspWavWriter.TryWriteBytes(drySamples, DryFrames, 1, 48_000, DspWavBitDepth.Pcm16, out byte[] dryWavBytes, out string dryError), Is.True, dryError);
                File.WriteAllBytes(ToFullPath(dryWavPath), dryWavBytes);
                AssetDatabase.ImportAsset(dryWavPath, ImportAssetOptions.ForceSynchronousImport);
                AudioClip dryClip = AssetDatabase.LoadAssetAtPath<AudioClip>(dryWavPath);
                Assert.That(dryClip != null, Is.True);

                DspFilterAsset webFilter = DspFilterAsset.Create(new DspFilterOptions { FrequencyHz = 800f });
                AssetDatabase.CreateAsset(webFilter, $"{folder}/RenderVersionWebFilter.asset");
                DspChainAsset webChain = DspChainAsset.Create(new(webFilter));
                AssetDatabase.CreateAsset(webChain, $"{folder}/RenderVersionWebChain.asset");
                SfxCue webCue = SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(dryClip) }) { Key = "render-version-web", Chain = webChain });
                AssetDatabase.CreateAsset(webCue, $"{folder}/RenderVersionWebCue.asset");
                AssetDatabase.SaveAssets();

                ulong graphHashBefore = DspAssetBaker.ComputeGraphHash(graph);
                ulong chainHashBefore = DspAssetBaker.ComputeChainHash(webChain);
                ulong recipeHashBefore = DspAssetBaker.ComputeRecipeHash(recipe, DspWavBitDepth.Pcm16);
                ulong webHashBefore = DspAssetBaker.ComputeWebClipHash(drySamples, 1, 48_000, webChain, null, DspWavBitDepth.Pcm16);

                Assert.That(DspAssetBaker.TryBakeGraph(graph, out _, out DspBakeLogEntry graphFirst, out string error, lengthSeconds: 0.2f), Is.True, error);
                Assert.That(graphFirst.Action, Is.EqualTo(DspBakeAction.Baked));
                Assert.That(DspAssetBaker.TryBakeGraph(graph, out _, out DspBakeLogEntry graphSkip, out error, lengthSeconds: 0.2f), Is.True, error);
                Assert.That(graphSkip.Action, Is.EqualTo(DspBakeAction.Skipped));

                List<DspBakeLogEntry> log = new();
                Assert.That(DspAssetBaker.TryBakeCueSyntheticVariants(synthCue, log, out error), Is.True, error);
                Assert.That(log[0].Action, Is.EqualTo(DspBakeAction.Baked));
                log.Clear();
                Assert.That(DspAssetBaker.TryBakeCueSyntheticVariants(synthCue, log, out error), Is.True, error);
                Assert.That(log[0].Action, Is.EqualTo(DspBakeAction.Skipped));

                log.Clear();
                Assert.That(DspAssetBaker.TryBakeCueForWeb(webCue, log, swaps, out error), Is.True, error);
                Assert.That(log[0].Action, Is.EqualTo(DspBakeAction.Baked));
                DspAssetBaker.RestoreWebSwaps(swaps);
                swaps.Clear();
                log.Clear();
                Assert.That(DspAssetBaker.TryBakeCueForWeb(webCue, log, swaps, out error), Is.True, error);
                Assert.That(log[0].Action, Is.EqualTo(DspBakeAction.Skipped));
                DspAssetBaker.RestoreWebSwaps(swaps);
                swaps.Clear();

                DspAssetBaker.CurrentRenderVersion = DspRenderer.RenderVersion + 1;
                Assert.That(DspAssetBaker.ComputeGraphHash(graph), Is.Not.EqualTo(graphHashBefore));
                Assert.That(DspAssetBaker.ComputeChainHash(webChain), Is.Not.EqualTo(chainHashBefore));
                Assert.That(DspAssetBaker.ComputeRecipeHash(recipe, DspWavBitDepth.Pcm16), Is.Not.EqualTo(recipeHashBefore));
                Assert.That(DspAssetBaker.ComputeWebClipHash(drySamples, 1, 48_000, webChain, null, DspWavBitDepth.Pcm16), Is.Not.EqualTo(webHashBefore));

                // Raising RenderVersion bakes each asset once, and the next call skips it.
                Assert.That(DspAssetBaker.TryBakeGraph(graph, out _, out DspBakeLogEntry graphRebaked, out error, lengthSeconds: 0.2f), Is.True, error);
                Assert.That(graphRebaked.Action, Is.EqualTo(DspBakeAction.Baked));
                Assert.That(graphRebaked.HashHex, Is.Not.EqualTo(graphFirst.HashHex));
                Assert.That(DspAssetBaker.TryBakeGraph(graph, out _, out DspBakeLogEntry graphReSkip, out error, lengthSeconds: 0.2f), Is.True, error);
                Assert.That(graphReSkip.Action, Is.EqualTo(DspBakeAction.Skipped));
                Assert.That(graphReSkip.HashHex, Is.EqualTo(graphRebaked.HashHex));

                log.Clear();
                Assert.That(DspAssetBaker.TryBakeCueSyntheticVariants(synthCue, log, out error), Is.True, error);
                Assert.That(log[0].Action, Is.EqualTo(DspBakeAction.Baked));
                string synthRebakedHash = log[0].HashHex;
                log.Clear();
                Assert.That(DspAssetBaker.TryBakeCueSyntheticVariants(synthCue, log, out error), Is.True, error);
                Assert.That(log[0].Action, Is.EqualTo(DspBakeAction.Skipped));
                Assert.That(log[0].HashHex, Is.EqualTo(synthRebakedHash));

                log.Clear();
                Assert.That(DspAssetBaker.TryBakeCueForWeb(webCue, log, swaps, out error), Is.True, error);
                Assert.That(log[0].Action, Is.EqualTo(DspBakeAction.Baked));
                string webRebakedHash = log[0].HashHex;
                DspAssetBaker.RestoreWebSwaps(swaps);
                swaps.Clear();
                log.Clear();
                Assert.That(DspAssetBaker.TryBakeCueForWeb(webCue, log, swaps, out error), Is.True, error);
                Assert.That(log[0].Action, Is.EqualTo(DspBakeAction.Skipped));
                Assert.That(log[0].HashHex, Is.EqualTo(webRebakedHash));
                DspAssetBaker.RestoreWebSwaps(swaps);
                swaps.Clear();
            }
            finally
            {
                DspAssetBaker.CurrentRenderVersion = DspRenderer.RenderVersion;
                DspAssetBaker.RestoreWebSwaps(swaps);
                DeleteTempAssetFolder(folder);
            }
        }

        [Test]
        public void HashingAGraphAllocatesOnlyItsVisitedSet()
        {
            const int Calls = 64;
            using MadeObjects made = new();
            DspGraphAsset graph = CreateLeafFreeGraph(made, out _, out DspGraphAsset module);

            void Hash()
            {
                _ = DspAssetBaker.ComputeGraphHash(graph);
            }

            void VisitedSetOnly()
            {
                HashSet<DspGraphAsset> visited = new();
                _ = visited.Add(graph);
                _ = visited.Add(module);
                _ = visited.Remove(module);
                _ = visited.Remove(graph);
            }

            Hash();
            VisitedSetOnly();
            long hashed = AllocationCounter.Count(Hash, Calls);
            long visitedOnly = AllocationCounter.Count(VisitedSetOnly, Calls);

            Assert.That(hashed, Is.EqualTo(visitedOnly), $"{Calls} graph hashes allocated {hashed} {AllocationCounter.Unit}; their visited sets alone allocate {visitedOnly}.");
        }
    }
}
