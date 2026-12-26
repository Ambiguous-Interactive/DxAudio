namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System.Collections.Generic;
    using NUnit.Framework;
    using UnityEngine;

    public sealed class DspLoopAssetTests
    {
        [Test]
        public void NewRhythmAndDrumSourceAssetsCreateExpectedSourcesAndDescriptions()
        {
            using MadeObjects made = new();

            DspClockAsset clockAsset = made.Track(
                DspClockAsset.Create(
                    new DspClockOptions
                    {
                        Bpm = 128f,
                        Division = 3,
                        PulseWidth = 0.4f,
                    }
                )
            );
            DspSource clockSource = clockAsset.CreateSource();
            Assert.That(clockSource is DspClock, Is.True);
            Assert.That(((DspClock)clockSource).Division, Is.EqualTo(2));
            Assert.That(string.IsNullOrWhiteSpace(clockAsset.Describe()), Is.False);

            DspStepSequencerAsset seqAsset = made.Track(DspStepSequencerAsset.Create(new DspStepSequencerOptions { Pattern = "1 0 0.5 0" }));
            Assert.That(seqAsset.Pattern, Is.EqualTo(new DspStepPattern(1f, 0f, 0.5f, 0f)));
            DspSource seqSource = seqAsset.CreateSource();
            Assert.That(seqSource is DspStepSequencer, Is.True);
            Assert.That(((DspStepSequencer)seqSource).StepCount, Is.EqualTo(4));
            Assert.That(string.IsNullOrWhiteSpace(seqAsset.Describe()), Is.False);

            DspStepSequencerAsset invalidSeqAsset = made.Track(DspStepSequencerAsset.Create(new DspStepSequencerOptions { Pattern = "1 nope 0" }));
            Assert.That(invalidSeqAsset.Pattern.Problem, Is.EqualTo("Step 2 of 3, \"nope\", is not a finite number."));
            Assert.That(invalidSeqAsset.CreateSource() == null, Is.True);

            DspKickDrumAsset kickAsset = made.Track(
                DspKickDrumAsset.Create(
                    new DspKickDrumOptions
                    {
                        FrequencyHz = 52f,
                        StartFrequencyHz = 170f,
                        PitchDecaySeconds = 0.05f,
                        DecaySeconds = 0.3f,
                        Tone = 0.2f,
                        Click = 0.3f,
                        Accent = 0.9f,
                    }
                )
            );
            Assert.That(kickAsset.CreateSource() is DspKickDrum, Is.True);
            Assert.That(string.IsNullOrWhiteSpace(kickAsset.Describe()), Is.False);

            DspSnareDrumAsset snareAsset = made.Track(
                DspSnareDrumAsset.Create(
                    new DspSnareDrumOptions
                    {
                        FrequencyHz = 190f,
                        DecaySeconds = 0.2f,
                        Snappy = 0.8f,
                        Tone = 0.6f,
                        Accent = 0.85f,
                    }
                )
            );
            Assert.That(snareAsset.CreateSource() is DspSnareDrum, Is.True);
            Assert.That(string.IsNullOrWhiteSpace(snareAsset.Describe()), Is.False);

            DspHiHatAsset hatAsset = made.Track(
                DspHiHatAsset.Create(
                    new DspHiHatOptions
                    {
                        DecaySeconds = 0.04f,
                        Tone = 0.7f,
                        Accent = 0.75f,
                    }
                )
            );
            Assert.That(hatAsset.CreateSource() is DspHiHat, Is.True);
            Assert.That(string.IsNullOrWhiteSpace(hatAsset.Describe()), Is.False);
        }

        [TestCase(" .5\t2  -1 ", true)]
        [TestCase("1 nope 0", false)]
        [TestCase("", false)]
        [TestCase("1 0 1 0 1 0 1 0 1 0 1 0 1 0 1 0 1", false)]
        public void AStepSequencerAssetKeepsThePatternTextItIsGiven(string pattern, bool isValid)
        {
            using MadeObjects made = new();
            DspStepSequencerAsset asset = made.Track(DspStepSequencerAsset.Create(new DspStepSequencerOptions { Pattern = pattern }));
            Assert.That(asset.Pattern.ToString(), Is.EqualTo(pattern));
            Assert.That(asset.Pattern.IsValid, Is.EqualTo(isValid));
            Assert.That(asset.CreateSource() != null, Is.EqualTo(isValid));
        }

        [Test]
        public void LoopedDrumGraphAssetRendersViaClipSinkWithoutFalseFrameZeroTriggers()
        {
            using MadeObjects made = new();

            DspClockAsset clock = made.Track(DspClockAsset.Create(new DspClockOptions { Bpm = 120f, Division = 4 }));
            DspStepSequencerAsset snareSeq = made.Track(DspStepSequencerAsset.Create(new DspStepSequencerOptions { Pattern = "0 0 0 0 1 0 0 0 0 0 0 0 1 0 0 0" }));
            DspSnareDrumAsset snare = made.Track(DspSnareDrumAsset.Create(new DspSnareDrumOptions { DecaySeconds = 0.16f, Snappy = 0.6f }));

            DspGraphNode[] nodes =
            {
                DspGraphNode.ForSource("clock", clock),
                DspGraphNode.ForSource("snareSeq", snareSeq),
                DspGraphNode.ForSource("snare", snare),
                new("out", null),
            };
            DspGraphEdge[] edges =
            {
                DspGraphEdge.ForModulation("clock", new("snareSeq", "trigger")),
                DspGraphEdge.ForModulation("snareSeq", new("snare", "trigger")),
                new("snare", "out"),
            };

            DspLoopLength loopLength = DspLoopLength.FromBars(1, 120f, 4, 4);
            DspGraphAsset graph = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = nodes,
                        Edges = edges,
                        OutputNode = "out",
                        LoopLength = loopLength,
                    }
                )
            );

            IReadOnlyList<string> problems = graph.FindProblems();
            Assert.That(problems.Count, Is.EqualTo(0));

            SfxRenderRecipe recipe = new(
                new(graph)
                {
                    Seed = 77UL,
                    LengthSeconds = 2f,
                    SampleRate = 48_000,
                    Channels = 1,
                }
            );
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

            // The clip path skips the same warm-up loop and streams the same samples in chunks.
            Assert.That(DspClipSink.TryRender(recipe, out AudioClip clip, out string clipError), Is.True, clipError);
            made.Track(clip);
            float[] clipSamples = new float[pcm.Length];
            Assert.That(clip.GetData(clipSamples, 0), Is.True);
            Assert.That(clipSamples, Is.EqualTo(pcm).Within(1e-4f));
        }

        [Test]
        public void ParentGraphValidatesWholeMultipleOfLoopedChildModule()
        {
            using MadeObjects made = new();

            DspClockAsset clock = made.Track(DspClockAsset.Create(new DspClockOptions { Bpm = 120f, Division = 4 }));
            DspKickDrumAsset kick = made.Track(DspKickDrumAsset.Create(DspKickDrumOptions.Default));

            DspGraphAsset childTwoBars = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[] { DspGraphNode.ForSource("clock", clock), DspGraphNode.ForSource("kick", kick), new DspGraphNode("out", null) },
                        Edges = new[] { DspGraphEdge.ForModulation("clock", new("kick", "trigger")), new DspGraphEdge("kick", "out") },
                        OutputNode = "out",
                        LoopLength = DspLoopLength.FromBars(2, 120f, 4, 4),
                    }
                )
            );

            DspGraphAsset validParent = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[] { DspGraphNode.ForModule("drums", childTwoBars), new DspGraphNode("out", null) },
                        Edges = new[] { new DspGraphEdge("drums", "out") },
                        OutputNode = "out",
                        LoopLength = DspLoopLength.FromBars(4, 120f, 4, 4),
                    }
                )
            );
            Assert.That(validParent.FindProblems().Count, Is.EqualTo(0));

            DspGraphAsset mismatchParent = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[] { DspGraphNode.ForModule("drums", childTwoBars), new DspGraphNode("out", null) },
                        Edges = new[] { new DspGraphEdge("drums", "out") },
                        OutputNode = "out",
                        LoopLength = DspLoopLength.FromBars(3, 120f, 4, 4),
                    }
                )
            );
            Assert.That(0 < mismatchParent.FindProblems().Count, Is.True);

            DspGraphAsset unloopedParent = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[] { DspGraphNode.ForModule("drums", childTwoBars), new DspGraphNode("out", null) },
                        Edges = new[] { new DspGraphEdge("drums", "out") },
                        OutputNode = "out",
                    }
                )
            );
            Assert.That(0 < unloopedParent.FindProblems().Count, Is.True);
        }
    }
}
