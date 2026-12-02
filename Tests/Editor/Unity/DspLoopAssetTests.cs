namespace WallstopStudios.DxAudio.Tests
{
    using System.Collections.Generic;
    using NUnit.Framework;
    using UnityEngine;

    public sealed class DspLoopAssetTests
    {
        private static void DestroyAll(List<Object> assets)
        {
            for (int index = assets.Count - 1; 0 <= index; --index)
            {
                Object asset = assets[index];
                if (asset != null)
                {
                    Object.DestroyImmediate(asset);
                }
            }
        }

        [Test]
        public void NewRhythmAndDrumSourceAssetsCreateExpectedSourcesAndDescriptions()
        {
            List<Object> created = new();
            try
            {
                DspClockAsset clockAsset = DspClockAsset.Create(128f, 3, 0.4f);
                created.Add(clockAsset);
                DspSource clockSource = clockAsset.CreateSource();
                Assert.That(clockSource is DspClock, Is.True);
                Assert.That(((DspClock)clockSource).Division, Is.EqualTo(2));
                Assert.That(string.IsNullOrWhiteSpace(clockAsset.Describe()), Is.False);

                DspStepSequencerAsset seqAsset = DspStepSequencerAsset.Create("1 0 0.5 0", DspStepSequencerOutputMode.Gate);
                created.Add(seqAsset);
                DspSource seqSource = seqAsset.CreateSource();
                Assert.That(seqSource is DspStepSequencer, Is.True);
                Assert.That(((DspStepSequencer)seqSource).StepCount, Is.EqualTo(4));
                Assert.That(string.IsNullOrWhiteSpace(seqAsset.Describe()), Is.False);

                DspKickDrumAsset kickAsset = DspKickDrumAsset.Create(52f, 170f, 0.05f, 0.3f, 0.2f, 0.3f, 0.9f);
                created.Add(kickAsset);
                Assert.That(kickAsset.CreateSource() is DspKickDrum, Is.True);
                Assert.That(string.IsNullOrWhiteSpace(kickAsset.Describe()), Is.False);

                DspSnareDrumAsset snareAsset = DspSnareDrumAsset.Create(190f, 0.2f, 0.8f, 0.6f, 0.85f);
                created.Add(snareAsset);
                Assert.That(snareAsset.CreateSource() is DspSnareDrum, Is.True);
                Assert.That(string.IsNullOrWhiteSpace(snareAsset.Describe()), Is.False);

                DspHiHatAsset hatAsset = DspHiHatAsset.Create(0.04f, 0.7f, 0.75f);
                created.Add(hatAsset);
                Assert.That(hatAsset.CreateSource() is DspHiHat, Is.True);
                Assert.That(string.IsNullOrWhiteSpace(hatAsset.Describe()), Is.False);
            }
            finally
            {
                DestroyAll(created);
            }
        }

        [Test]
        public void LoopedDrumGraphAssetRendersViaClipSinkWithoutFalseFrameZeroTriggers()
        {
            List<Object> created = new();
            try
            {
                DspClockAsset clock = DspClockAsset.Create(120f, 4, 0.5f);
                DspStepSequencerAsset snareSeq = DspStepSequencerAsset.Create("0 0 0 0 1 0 0 0 0 0 0 0 1 0 0 0", DspStepSequencerOutputMode.Gate);
                DspSnareDrumAsset snare = DspSnareDrumAsset.Create(185f, 0.16f, 0.6f, 0.5f, 0.8f);
                created.Add(clock);
                created.Add(snareSeq);
                created.Add(snare);

                DspGraphNode[] nodes = { new("clock", clock), new("snareSeq", snareSeq), new("snare", snare), new("out") };
                DspGraphEdge[] edges =
                {
                    DspGraphEdge.ForModulation("clock", "snareSeq", "trigger"),
                    DspGraphEdge.ForModulation("snareSeq", "snare", "trigger"),
                    new("snare", "out"),
                };

                DspLoopLength loopLength = DspLoopLength.FromBars(1, 120f, 4, 4);
                DspGraphAsset graph = DspGraphAsset.CreateSourceGraph(nodes, edges, "out", null, loopLength);
                created.Add(graph);

                IReadOnlyList<string> problems = graph.FindProblems();
                Assert.That(problems.Count, Is.EqualTo(0));

                SfxRenderRecipe recipe = new(graph, 77UL, 2f, null, 0f, 48_000, 1);
                Assert.That(DspClipSink.TryRenderPcm(recipe, out float[] pcm, out int frames, out int channels, out int sampleRate, out string error), Is.True, error);
                Assert.That(pcm != null, Is.True);
                Assert.That(frames, Is.EqualTo(96_000));
                Assert.That(channels, Is.EqualTo(1));
                Assert.That(sampleRate, Is.EqualTo(48_000));

                // Snare hits on step 4 (0.5 s) and step 12 (1.5 s), never on step 0: first 4,800 frames (100 ms) must stay quiet.
                AudioLevelSummary onsetWindow = AudioMeasure.MeasureLevel(pcm, 0, 4_800, 1);
                Assert.That(onsetWindow.Peak < 0.01f, Is.True, $"Expected quiet onset before beat 2, got peak {onsetWindow.Peak}.");

                AudioLevelSummary fullLevel = AudioMeasure.MeasureLevel(pcm, 1);
                Assert.That(0.01f < fullLevel.Rms, Is.True);
                Assert.That(AudioMeasure.TryMeasureLoopSeam(pcm, out AudioLoopSeam seam, 1), Is.True);
                Assert.That(seam.SeamStep <= seam.Percentile99Step, Is.True);
            }
            finally
            {
                DestroyAll(created);
            }
        }

        [Test]
        public void ParentGraphValidatesWholeMultipleOfLoopedChildModule()
        {
            List<Object> created = new();
            try
            {
                DspClockAsset clock = DspClockAsset.Create(120f, 4, 0.5f);
                DspKickDrumAsset kick = DspKickDrumAsset.Create();
                created.Add(clock);
                created.Add(kick);

                DspGraphAsset childTwoBars = DspGraphAsset.CreateSourceGraph(
                    new[] { new DspGraphNode("clock", clock), new DspGraphNode("kick", kick), new DspGraphNode("out") },
                    new[] { DspGraphEdge.ForModulation("clock", "kick", "trigger"), new DspGraphEdge("kick", "out") },
                    "out",
                    null,
                    DspLoopLength.FromBars(2, 120f, 4, 4)
                );
                created.Add(childTwoBars);

                DspGraphAsset validParent = DspGraphAsset.CreateSourceGraph(
                    new[] { new DspGraphNode("drums", childTwoBars), new DspGraphNode("out") },
                    new[] { new DspGraphEdge("drums", "out") },
                    "out",
                    null,
                    DspLoopLength.FromBars(4, 120f, 4, 4)
                );
                created.Add(validParent);
                Assert.That(validParent.FindProblems().Count, Is.EqualTo(0));

                DspGraphAsset mismatchParent = DspGraphAsset.CreateSourceGraph(
                    new[] { new DspGraphNode("drums", childTwoBars), new DspGraphNode("out") },
                    new[] { new DspGraphEdge("drums", "out") },
                    "out",
                    null,
                    DspLoopLength.FromBars(3, 120f, 4, 4)
                );
                created.Add(mismatchParent);
                Assert.That(0 < mismatchParent.FindProblems().Count, Is.True);

                DspGraphAsset unloopedParent = DspGraphAsset.CreateSourceGraph(
                    new[] { new DspGraphNode("drums", childTwoBars), new DspGraphNode("out") },
                    new[] { new DspGraphEdge("drums", "out") },
                    "out"
                );
                created.Add(unloopedParent);
                Assert.That(0 < unloopedParent.FindProblems().Count, Is.True);
            }
            finally
            {
                DestroyAll(created);
            }
        }
    }
}
