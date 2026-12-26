namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System.Collections.Generic;
    using System.Reflection;
    using NUnit.Framework;
    using UnityEditor;
    using UnityEditor.UIElements;
    using UnityEngine;
    using UnityEngine.UIElements;
    using WallstopStudios.DxAudio.Editor;

    public sealed class AssetDetailsTests
    {
        internal static void Press(VisualElement panel, string title)
        {
            Button button = FindButton(panel, title);
            Assert.That(button.enabledSelf, Is.True, title);

            // Use the registered click handler without an EditorWindow or event loop.
            MethodInfo invoke = typeof(Clickable).GetMethod("Invoke", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(invoke != null, Is.True);
            invoke.Invoke(button.clickable, new object[] { null });
        }

        private static AudioClip ConstantTake(MadeObjects made, float amplitude, int leadIn = 0)
        {
            AudioClip clip = made.Track(AudioClip.Create("Level fixture", 1_600, 1, 8_000, false));
            float[] samples = new float[clip.samples];
            for (int index = leadIn, samplesLength = samples.Length; index < samplesLength; ++index)
            {
                samples[index] = amplitude;
            }
            Assert.That(clip.SetData(samples, 0), Is.True);
            return clip;
        }

        private static SceneView FindOrCreateSceneView(MadeObjects made)
        {
            SceneView view = SceneView.lastActiveSceneView;
            return view != null ? view : made.Track(ScriptableObject.CreateInstance<SceneView>());
        }

        private static Button FindButton(VisualElement panel, string title)
        {
            Button button = panel.Query<Button>().Where(candidate => string.Equals(candidate.text, title, System.StringComparison.Ordinal)).First();
            Assert.That(button != null, Is.True, title);
            return button;
        }

        private static AudioSource FindPreviewSource(AudioClip clip)
        {
            AudioSource[] sources = Resources.FindObjectsOfTypeAll<AudioSource>();
            foreach (AudioSource source in sources)
            {
                if (source.clip == clip && source.TryGetComponent<DspAuditionFilter>(out _))
                {
                    return source;
                }
            }

            Assert.Fail($"No cue audition source was configured for {clip.name}.");
            return null;
        }

        private static void AssertPreview(SfxPlayback draw)
        {
            AudioSource source = FindPreviewSource(draw.Variant.Clip);
            Assert.That(source.pitch, Is.EqualTo(draw.Pitch).Within(0.0001f));
            Assert.That(source.volume, Is.EqualTo(draw.Volume).Within(0.0001f));
        }

        [Test]
        public void LibrarySearchMatchesKeysAndNamesAndKeepsMembershipOrder()
        {
            using MadeObjects made = new();
            SfxCue first = made.Track(SfxCue.Create(new SfxCueOptions { Key = "impact.iron" }));
            first.name = "Hit";
            SfxCue second = made.Track(SfxCue.Create(new SfxCueOptions { Key = "footstep" }));
            second.name = "Iron Boot";
            SfxLibrary library = made.Track(SfxLibrary.Create(new(first, null, second)));

            List<DxAudioAssetDetails.Member> members = new();
            DxAudioAssetDetails.CollectMembers(library, " iron ", members);
            Assert.That(members.Count, Is.EqualTo(2));
            Assert.That(members[0].Asset, Is.SameAs(first));
            Assert.That(members[1].Asset, Is.SameAs(second));
            Assert.That(members[1].Slot, Is.EqualTo(3));
            DxAudioAssetDetails.CollectMembers(library, string.Empty, members);
            Assert.That(members.Count, Is.EqualTo(3));
            Assert.That(members[1].Asset == null, Is.True);
        }

        [Test]
        public void LibrarySearchMatchesMusicContexts()
        {
            using MadeObjects made = new();
            MusicTrack track = made.Track(MusicTrack.Create(new MusicTrackOptions(null) { Context = "Battle" }));
            MusicLibrary library = made.Track(MusicLibrary.Create(new(track)));
            List<DxAudioAssetDetails.Member> members = new();

            DxAudioAssetDetails.CollectMembers(library, "battle", members);

            Assert.That(members.Count, Is.EqualTo(1));
            Assert.That(members[0].Asset, Is.SameAs(track));
        }

        [Test]
        public void TrackAuditionUsesTheAuthoredOffsetAndTrim()
        {
            using MadeObjects made = new();
            AudioClip clip = made.Track(AudioClip.Create("Track", 48_000, 1, 48_000, false));
            MusicTrack track = made.Track(MusicTrack.Create(new MusicTrackOptions(clip) { VolumeScale = 0.4f, StartTimeSeconds = 0.25f }));
            try
            {
                Playhead started = Playhead.Mark();
                AudioSource source = SfxAudition.Play(track);
                Assert.That(source.clip, Is.SameAs(clip));
                Assert.That(source.volume, Is.EqualTo(0.4f));
                Assert.That(source.loop, Is.False);
                started.AssertFromSeconds(source, track.StartTimeSeconds);
            }
            finally
            {
                SfxAudition.DestroyPreview();
            }
        }

        [TestCase(false, TestName = "Stop releases a cue audition source")]
        [TestCase(true, TestName = "Switching assets releases a cue series source")]
        public void CueTransportReturnsTheSourceAndSceneAudioToTheirIdleState(bool switchAsset)
        {
            using MadeObjects made = new();
            SceneView view = FindOrCreateSceneView(made);
            bool sceneAudio = view.audioPlay;
            AudioClip clip = made.Track(AudioClip.Create("Audition take", 48_000, 1, 48_000, false));
            SfxCue cue = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(clip) })));
            DspAuditionPanel panel = new(_ => { }, () => { });
            panel.SetTarget(cue);

            try
            {
                Press(panel, switchAsset ? "Play Series" : "Play Cue");
                AudioSource source = FindPreviewSource(clip);

                if (switchAsset)
                {
                    panel.SetTarget(made.Track(SfxCue.Create(new SfxCueOptions())));
                    Assert.That(FindButton(panel, "Replay Last").enabledSelf, Is.False);
                }
                else
                {
                    Press(panel, "Stop");
                    Assert.That(FindButton(panel, "Replay Last").enabledSelf, Is.True);
                }

                Assert.That(source == null, Is.True);
                Assert.That(view.audioPlay, Is.EqualTo(sceneAudio));
            }
            finally
            {
                panel.Stop();
                view.audioPlay = sceneAudio;
            }
        }

        [Test]
        public void AToolCanSelectAndInspectAGraphWithoutChangingTheAsset()
        {
            using MadeObjects made = new();
            DspChainAsset chain = made.Track(DspChainAsset.Create(new(made.Track(DspBitCrusherAsset.Create(new DspBitCrusherOptions { Bits = 1 })))));
            DspGraphAsset graph = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[] { new DspGraphNode("in", null), new DspGraphNode("fx", chain), new DspGraphNode("out", null) },
                        Edges = new[] { new DspGraphEdge("in", "fx"), new DspGraphEdge("fx", "out") },
                        InputNode = "in",
                        OutputNode = "out",
                    }
                )
            );
            string before = EditorJsonUtility.ToJson(graph);
            DxAudioAuthoringWindow window = made.Track(ScriptableObject.CreateInstance<DxAudioAuthoringWindow>());
            window.CreateGUI();
            Assert.That(window.TrySelect(graph), Is.True);
            Assert.That(window.TryShowPlaybackSettings(), Is.False);
            window.Search("no matching asset");
            Assert.That(window.Results, Is.Empty);
            Assert.That(window.SelectedAsset == graph, Is.True);
            Assert.That(window.TrySelectNode("fx"), Is.True);
            Assert.That(window.TrySelectNode(2, add: true), Is.True);
            Assert.That(window.IsNodeSelected(1), Is.True);
            Assert.That(window.SelectedNode, Is.EqualTo(2));
            Assert.That(window.TrySelectNode("bad"), Is.False);
            Assert.That(window.TrySelectEdge(2), Is.False);
            Assert.That(window.SelectedNode, Is.EqualTo(2));
            Assert.That(window.TrySelectEdge(1), Is.True);
            Assert.That(window.IsNodeSelected(1), Is.False);
            Assert.That(window.SelectedEdge, Is.EqualTo(1));
            Assert.That(window.TrySelectNextWire(1, output: false), Is.True);
            Assert.That(window.SelectedEdge, Is.Zero);
            Assert.That(window.TrySelectNextWire(-1, output: true), Is.False);
            Assert.That(window.SelectedEdge, Is.Zero);
            Assert.That(window.TrySelectNextWire(1, output: true), Is.True);
            Assert.That(window.SelectedEdge, Is.EqualTo(1));
            window.ClearGraphSelection();
            Assert.That(window.SelectedEdge, Is.EqualTo(-1));
            Assert.That(window.SelectedNode, Is.EqualTo(-1));
            Assert.That(window.TrySelectNode(1), Is.True);
            window.ClearGraphSelection();
            Assert.That(window.IsNodeSelected(1), Is.False);
            Vector2 pan = new(50f, 60f);
            Assert.That(window.TrySetView(pan, 0.75f), Is.True);
            Assert.That(window.TrySetView(new Vector2(float.NaN, 2f), 1f), Is.False);
            Assert.That(window.TrySetView(Vector2.zero, 0f), Is.False);
            Assert.That(window.Pan, Is.EqualTo(pan));
            Assert.That(window.Zoom, Is.EqualTo(0.75f));
            Assert.That(window.TrySelectNode(1), Is.True);
            DspAuditionPanel panel = window.Audition;
            Assert.That(panel.Target == graph, Is.True);
            Assert.That(panel.TryPlaySeries(), Is.False);
            Assert.That(panel.TrySetGraphNodeSolo("in", true), Is.False);
            Assert.That(panel.TrySetGraphNodeSolo("fx", true), Is.True);
            Assert.That(panel.SoloedGraphNode, Is.EqualTo("fx"));
            Assert.That(panel.TrySetGraphNodeBypassed("out", true), Is.False);
            Assert.That(panel.TrySetGraphNodeBypassed("fx", true), Is.True);
            Assert.That(panel.IsGraphNodeBypassed("fx"), Is.True);
            panel.Dry = true;
            panel.Loop = false;
            panel.Monitor = 2f;
            Assert.That(panel.Monitor, Is.EqualTo(1f));
            Assert.Throws<System.ArgumentOutOfRangeException>(() => panel.Monitor = float.NaN);
            Assert.That(EditorJsonUtility.ToJson(graph), Is.EqualTo(before));
            DspGraphEdits externalEdits = new(graph);
            Assert.That(externalEdits.TryAdd("extra", null, Vector2.zero, out string addError), Is.True, addError);
            Assert.That(window.TrySelectNode(3), Is.True);
            Assert.That(window.IsNodeSelected(3), Is.True);
            Assert.DoesNotThrow(window.Arrange);
            Assert.That(window.TrySelect(chain), Is.True);
            Assert.That(panel.IsGraphNodeBypassed("fx"), Is.False);
            Assert.That(panel.SoloedGraphNode == null, Is.True);
            Assert.That(window.TrySelectNode(0), Is.False);
            Assert.That(window.SelectedEdge, Is.EqualTo(-1));
        }

        [TestCase(-127)]
        [TestCase(81)]
        public void AuditionCommandsUseOneSeedAndCleanUpTheirOwnPlayback(int seed)
        {
            using MadeObjects made = new();
            SceneView view = FindOrCreateSceneView(made);
            bool sceneAudio = view.audioPlay;
            AudioClip clip = made.Track(AudioClip.Create("Preview", 48_000, 1, 48_000, false));
            SfxVariation variation = new(true, 600f, 1_200f, -6f, -3f);
            SfxCue cue = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(clip) }) { Variation = variation, Volume = 0.5f }));
            DxAudioAuthoringWindow window = made.Track(ScriptableObject.CreateInstance<DxAudioAuthoringWindow>());
            window.CreateGUI();
            Assert.That(window.TrySelect(cue), Is.True);
            DspAuditionPanel panel = window.Audition;
            panel.Seed = seed;
            panel.ResetSeed();
            SfxPlaybackResolver expected = new();
            expected.Reset(seed);
            Assert.That(expected.TryResolve(cue, out SfxPlayback first), Is.True);
            Assert.That(expected.TryResolve(cue, out SfxPlayback second), Is.True);
            try
            {
                Assert.That(panel.CanPlay, Is.True);
                Assert.That(panel.CanPlaySeries, Is.True);
                Assert.That(panel.CanPlayComparison, Is.False);
                Assert.That(panel.CanReplay, Is.False);
                Assert.That(panel.TryPlayComparison(useBaseline: false), Is.False);
                Assert.That(panel.TryReplay(), Is.False);
                Assert.That(panel.TryCaptureBaseline(), Is.True);
                Assert.That(panel.CanPlayComparison, Is.True);
                Assert.That(panel.TryPlaySeries(), Is.True, panel.Status);
                Assert.That(panel.CanPlay, Is.False);
                Assert.That(panel.CanStop, Is.True);
                Assert.That(panel.IsPlaying, Is.True);
                Assert.That(panel.ShownClip == clip, Is.True);
                Assert.That(panel.SeriesRemaining, Is.EqualTo(7));
                Assert.That(panel.Volume, Is.EqualTo(first.Volume));
                Assert.That(panel.Pitch, Is.EqualTo(first.Pitch));
                Assert.That(panel.LowPassHertz, Is.EqualTo(first.LowPassHertz));
                Assert.That(panel.TryPlay(), Is.False);
                Assert.That(panel.TryCaptureBaseline(), Is.False);
                AudioSource playing = FindPreviewSource(clip);
                panel.Loop = true;
                Assert.That(playing.loop, Is.False);
                panel.Loop = false;
                panel.Stop();
                Assert.That(panel.CanStop, Is.False);
                Assert.That(panel.CanReplay, Is.True);
                Assert.That(playing == null, Is.True);
                Assert.That(view.audioPlay, Is.EqualTo(sceneAudio));
                panel.BypassVariationOnReplay = true;
                Assert.That(panel.TryReplay(), Is.True);
                Assert.That(panel.Volume, Is.EqualTo(cue.Volume));
                Assert.That(panel.Pitch, Is.EqualTo(1f));
                panel.Stop();
                Assert.That(panel.TryPlayComparison(useBaseline: true), Is.True);
                AssertPreview(first);
                panel.Stop();
                Assert.That(panel.TryPlayComparison(useBaseline: false), Is.True);
                AssertPreview(first);
                panel.Stop();
                Assert.That(panel.TryPlay(), Is.True);
                AssertPreview(second);
                panel.ResetSeed();
                Assert.That(panel.IsPlaying, Is.False);
                Assert.That(panel.TryReplay(), Is.False);
                Assert.That(panel.TryPlay(), Is.True);
                AssertPreview(first);
                Assert.That(window.TrySelect(null), Is.False);
                Assert.That(panel.IsPlaying, Is.True);
                Assert.That(window.TrySelect(made.Track(SfxCue.Create(new SfxCueOptions()))), Is.True);
                Assert.That(panel.IsPlaying, Is.False);
                Assert.That(panel.TryPlay(), Is.False);
                Assert.That(view.audioPlay, Is.EqualTo(sceneAudio));
            }
            finally
            {
                panel.Stop();
                view.audioPlay = sceneAudio;
            }
        }

        [Test]
        public void CueReplayCanBypassVariationAndLeavesTheSeededSequenceInPlace()
        {
            using MadeObjects made = new();
            SceneView view = FindOrCreateSceneView(made);
            bool sceneAudio = view.audioPlay;
            AudioClip first = made.Track(AudioClip.Create("First take", 48_000, 1, 48_000, false));
            AudioClip second = made.Track(AudioClip.Create("Second take", 48_000, 1, 48_000, false));
            SfxVariation variation = new(true, 600f, 1_200f, -6f, -3f);
            SfxCue cue = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(first), new SfxVariant(second) }) { Variation = variation, Volume = 0.5f }));
            DspAuditionPanel panel = new(_ => { }, () => { });
            panel.SetTarget(cue);
            SfxPlaybackResolver expected = new();
            expected.Reset(panel.Q<IntegerField>().value);
            Assert.That(expected.TryResolve(cue, out SfxPlayback firstDraw), Is.True);
            Assert.That(expected.TryResolve(cue, out SfxPlayback secondDraw), Is.True);

            try
            {
                Press(panel, "Play Cue");
                AssertPreview(firstDraw);
                Press(panel, "Stop");
                panel
                    .Query<Toggle>()
                    .Where(toggle => string.Equals(toggle.label, "Bypass variation on replay", System.StringComparison.Ordinal))
                    .First()
                    .SetValueWithoutNotify(true);
                Press(panel, "Replay Last");
                AudioSource replay = FindPreviewSource(firstDraw.Variant.Clip);
                Assert.That(replay.pitch, Is.EqualTo(1f));
                Assert.That(replay.volume, Is.EqualTo(cue.Volume));
                Press(panel, "Stop");

                Press(panel, "Play Cue");
                AssertPreview(secondDraw);
                Press(panel, "Reset Seed");
                Assert.That(FindButton(panel, "Replay Last").enabledSelf, Is.False);
                Press(panel, "Play Cue");
                AssertPreview(firstDraw);
            }
            finally
            {
                panel.Stop();
                view.audioPlay = sceneAudio;
            }
        }

        [Test]
        public void ComparisonReplaysTheCapturedSettingsAndKeepsTheLiveSequenceInPlace()
        {
            using MadeObjects made = new();
            SceneView view = FindOrCreateSceneView(made);
            bool sceneAudio = view.audioPlay;
            AudioClip first = made.Track(AudioClip.Create("First comparison take", 48_000, 1, 48_000, false));
            AudioClip second = made.Track(AudioClip.Create("Second comparison take", 48_000, 1, 48_000, false));
            SfxCue cue = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(first), new SfxVariant(second) })));
            DspAuditionPanel panel = new(_ => { }, () => { });
            panel.SetTarget(cue);
            SfxPlaybackResolver expected = new();
            expected.Reset(panel.Q<IntegerField>().value);
            Assert.That(expected.TryResolve(cue, out SfxPlayback firstDraw), Is.True);
            Assert.That(expected.TryResolve(cue, out SfxPlayback secondDraw), Is.True);

            try
            {
                Press(panel, "Play Cue");
                Press(panel, "Stop");
                Press(panel, "Capture A");
                SerializedObject edit = new(cue);
                SerializedProperty variation = edit.FindProperty("_variation");
                variation.FindPropertyRelative(nameof(SfxVariation.UsePitchCents)).boolValue = true;
                variation.FindPropertyRelative(nameof(SfxVariation.MinimumPitchCents)).floatValue = 1200f;
                variation.FindPropertyRelative(nameof(SfxVariation.MaximumPitchCents)).floatValue = 1200f;
                edit.ApplyModifiedPropertiesWithoutUndo();

                Press(panel, "Play A");
                AssertPreview(firstDraw);
                Press(panel, "Stop");
                Press(panel, "Play B");
                Assert.That(FindPreviewSource(firstDraw.Variant.Clip).pitch, Is.EqualTo(2f));
                Press(panel, "Stop");
                Press(panel, "Replay Last");
                AssertPreview(firstDraw);
                Press(panel, "Stop");
                Press(panel, "Play Cue");
                Assert.That(FindPreviewSource(secondDraw.Variant.Clip).pitch, Is.EqualTo(2f));
            }
            finally
            {
                panel.Stop();
                view.audioPlay = sceneAudio;
            }
        }

        [Test]
        public void EditingVolumeDuringAComparisonDoesNotRestartTheShuffleCycle()
        {
            using MadeObjects made = new();
            SceneView view = FindOrCreateSceneView(made);
            bool sceneAudio = view.audioPlay;
            AudioClip[] clips = { ConstantTake(made, 0.2f), ConstantTake(made, 0.3f), ConstantTake(made, 0.4f) };
            SfxCue cue = made.Track(SfxCueCreation.Build(clips));
            DspAuditionPanel panel = new(_ => { }, () => { });
            panel.SetTarget(cue);
            const int Seed = 2;
            panel.Q<IntegerField>().value = Seed;
            SfxPlaybackResolver expected = new();
            expected.Reset(Seed);
            Assert.That(expected.TryResolve(cue, out _), Is.True);
            Assert.That(expected.TryResolve(cue, out _), Is.True);
            Assert.That(expected.TryResolve(cue, out SfxPlayback third), Is.True);

            MethodInfo next = typeof(DspAuditionPanel).GetMethod("PlayNextTake", BindingFlags.Instance | BindingFlags.NonPublic);
            try
            {
                Press(panel, "Capture A");
                Press(panel, "Play A");
                next.Invoke(panel, null);

                int revision = cue.TakeRevision;
                using SerializedObject edit = new(cue);
                edit.FindProperty("_volume").floatValue = 0.5f;
                edit.ApplyModifiedPropertiesWithoutUndo();
                Assert.That(cue.TakeRevision, Is.Not.EqualTo(revision));

                next.Invoke(panel, null);
                AssertPreview(third);
            }
            finally
            {
                panel.Stop();
                view.audioPlay = sceneAudio;
            }
        }

        [Test]
        public void OrderedAndBalancedClipListsServeDifferentSelections()
        {
            using MadeObjects made = new();
            AudioClip quiet = ConstantTake(made, 0.25f);
            AudioClip loud = ConstantTake(made, 0.5f);
            AudioClip lost = ConstantTake(made, 0.6f);
            made.DestroyNow(lost);
            quiet.name = "A";
            loud.name = "B";
            AudioClip[] selection = { loud, lost, null, quiet, loud };

            SfxCue raw = made.Track(
                SfxCue.Create(
                    new SfxCueOptions
                    {
                        Key = "tap",
                        Volume = 0.6f,
                        PitchJitter = 0.08f,
                    }
                )
            );
            SfxCueEdit ordered = new(raw);
            ordered.AddClips(null);
            Assert.That(ordered.Takes, Is.Empty);
            Assert.That(raw.IsPlayable, Is.False);
            ordered.AddClips(selection);
            Assert.That(ordered.TryApply(out string error), Is.True, error);
            Assert.That(raw.Key, Is.EqualTo("tap"));
            Assert.That(raw.Volume, Is.EqualTo(0.6f));
            Assert.That(raw.PitchJitter, Is.EqualTo(0.08f));
            Assert.That(raw.Variants.Count, Is.EqualTo(3));
            Assert.That(raw.Variants[0].Clip == loud, Is.True);
            Assert.That(raw.Variants[1].Clip == quiet, Is.True);
            Assert.That(raw.Variants[2].Clip == loud, Is.True);
            Assert.That(raw.Variants[0].AttenuationDecibels, Is.Zero);
            Assert.That(raw.Variation.UseShuffle, Is.False);

            float[] levels = SfxCueClipDefaults.AttenuationsFor(selection, out SfxCueClipDefaults.LevelStatus[] status);
            Assert.That(SfxCueClipDefaults.AttenuationsFor(selection), Is.EqualTo(levels));
            Assert.That(
                status,
                Is.EqualTo(
                    new[]
                    {
                        SfxCueClipDefaults.LevelStatus.Measured,
                        SfxCueClipDefaults.LevelStatus.Missing,
                        SfxCueClipDefaults.LevelStatus.Missing,
                        SfxCueClipDefaults.LevelStatus.Measured,
                        SfxCueClipDefaults.LevelStatus.Measured,
                    }
                )
            );
            Assert.That(levels, Is.EqualTo(new[] { -6f, 0f, 0f, 0f, -6f }).Within(0.001f));
            Assert.That(SfxCueClipDefaults.AttenuationsFor(null), Is.Empty);
            SfxCue balanced = made.Track(SfxCueCreation.Build(selection, "step"));
            Assert.That(balanced.Key, Is.EqualTo("step"));
            Assert.That(balanced.Variation.UseShuffle, Is.True);
            Assert.That(balanced.Variants.Count, Is.EqualTo(2));
            Assert.That(balanced.Variants[0].Clip == quiet, Is.True);
            Assert.That(balanced.Variants[1].Clip == loud, Is.True);
            Assert.That(balanced.Variants[1].AttenuationDecibels, Is.EqualTo(levels[0]));
            Assert.That(SfxCueCreation.Build(new[] { lost, null }) == null, Is.True);
        }

        [Test]
        public void AWholeCueEditRefreshesTwoLibraryIndexesAndUndoesTogether()
        {
            using MadeObjects made = new();
            AudioClip clip = ConstantTake(made, 0.25f);
            AudioClip extra = ConstantTake(made, 0.45f);
            DspNoiseAsset noise = made.Track(DspNoiseAsset.Create(DspNoiseOptions.Default));
            DspGraphAsset graph = made.Track(DspGraphAsset.Create(new DspGraphOptions { Nodes = new[] { DspGraphNode.ForSource("noise", noise) }, OutputNode = "noise" }));
            SfxRenderRecipe recipe = new(new(graph) { Seed = 41UL, LengthSeconds = 0.3f });
            SfxCue other = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(extra) })));
            SfxCue cue = made.Track(
                SfxCue.Create(
                    new SfxCueOptions(new[] { new SfxVariant(new(clip) { StartTimeSeconds = 0.03f, AttenuationDecibels = -2f }) }) { Key = "before", FollowsTakeOf = other }
                )
            );
            cue.name = "Kept";
            SfxLibrary[] libraries = { made.Track(SfxLibrary.Create(new(cue))), made.Track(SfxLibrary.Create(new(cue))) };
            foreach (SfxLibrary library in libraries)
            {
                Assert.That(library.TryGetCue("before", out SfxCue original) && original == cue, Is.True);
            }

            SfxCueEdit stale = new(cue);
            SfxCueEdit edit = new(cue)
            {
                Key = "after",
                Volume = 0.6f,
                Priority = SfxPriority.High,
                IgnoresListenerPause = true,
            };
            edit.Takes.Insert(
                0,
                new SfxVariant(
                    new(extra)
                    {
                        Recipe = recipe,
                        StartTimeSeconds = 0.05f,
                        AttenuationDecibels = -1f,
                    }
                )
            );
            edit.Takes.Add(new SfxVariant(new(recipe) { StartTimeSeconds = 0.01f }));
            edit.AddClips(new[] { extra, null, extra });
            edit.Variation = new SfxVariation(true, -30f, 60f, -3f, -1f) { UseShuffle = true };
            Assert.That(cue.Variants.Count, Is.EqualTo(1));
            Undo.IncrementCurrentGroup();
            Assert.That(edit.TryApply(out string error), Is.True, error);
            Undo.FlushUndoRecordObjects();

            Assert.That(cue.name, Is.EqualTo("Kept"));
            Assert.That(cue.FollowsTakeOf == other, Is.True);
            Assert.That(cue.Volume, Is.EqualTo(0.6f));
            Assert.That(cue.Priority, Is.EqualTo(SfxPriority.High));
            Assert.That(cue.IgnoresListenerPause, Is.True);
            Assert.That(cue.Variation, Is.EqualTo(edit.Variation));
            Assert.That(cue.Variants.Count, Is.EqualTo(5));
            Assert.That(cue.Variants[0].Clip == extra, Is.True);
            Assert.That(cue.Variants[0].Recipe.Graph == graph, Is.True);
            Assert.That(cue.Variants[0].StartTimeSeconds, Is.EqualTo(0.05f));
            Assert.That(cue.Variants[1].AttenuationDecibels, Is.EqualTo(-2f));
            Assert.That(cue.Variants[2].Recipe.Seed, Is.EqualTo(41UL));
            Assert.That(cue.Variants[2].PlaybackStartSeconds, Is.EqualTo(0.01f));
            Assert.That(cue.Variants[3].HasRecipe, Is.False);
            Assert.That(cue.Variants[4].Clip == extra, Is.True);
            Assert.That(stale.TryApply(out error), Is.False);
            Assert.That(error, Is.Not.Empty);
            foreach (SfxLibrary library in libraries)
            {
                Assert.That(library.TryGetCue("after", out SfxCue changed) && changed == cue, Is.True);
                Assert.That(library.TryGetCue("before", out _), Is.False);
            }

            Undo.PerformUndo();
            Assert.That(cue.Volume, Is.EqualTo(1f));
            Assert.That(cue.Variants.Count, Is.EqualTo(1));
            Assert.That(cue.Variants[0].Clip == clip, Is.True);
            Assert.That(cue.Variants[0].StartTimeSeconds, Is.EqualTo(0.03f));
            foreach (SfxLibrary library in libraries)
            {
                Assert.That(library.TryGetCue("before", out SfxCue restored) && restored == cue, Is.True);
                Assert.That(library.TryGetCue("after", out _), Is.False);
            }
            Undo.PerformRedo();
            Assert.That(cue.Key, Is.EqualTo("after"));
            Assert.That(cue.Variants[0].Recipe.Seed, Is.EqualTo(41UL));
        }

        [Test]
        public void ADraftPreservesTheAuthoredFalloffUntilTheRangeIsCorrected()
        {
            using MadeObjects made = new();
            SfxCue cue = made.Track(
                SfxCue.Create(
                    new SfxCueOptions
                    {
                        Key = "same",
                        SpatialBlend = 1f,
                        FalloffStartUnits = 5f,
                        FalloffEndUnits = 2f,
                    }
                )
            );
            Assert.That(cue.FalloffEndUnits, Is.EqualTo(5f));
            SfxCueEdit edit = new(cue) { Key = "new" };
            Assert.That(edit.FalloffEndUnits, Is.EqualTo(2f));
            Assert.That(edit.TryApply(out string error), Is.False);
            Assert.That(error, Does.Contain(nameof(SfxCueEdit.FalloffEndUnits)));
            Assert.That(cue.Key, Is.EqualTo("same"));
            edit.FalloffStartUnits = 1f;
            Assert.That(edit.TryApply(out error), Is.True, error);
            Assert.That(cue.FalloffEndUnits, Is.EqualTo(2f));
            Assert.That(cue.Key, Is.EqualTo("new"));
        }

        [Test]
        public void AStaleCueDraftRejectsOverwritingANewerNonTakeSetting()
        {
            using MadeObjects made = new();
            SfxCue cue = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(new()) }) { Key = "keep", Volume = 0.5f }));
            SfxCueEdit stale = new(cue) { Key = "overwrite" };
            using (SerializedObject serialized = new(cue))
            {
                serialized.FindProperty("_volume").floatValue = 0.25f;
                serialized.ApplyModifiedPropertiesWithoutUndo();
            }

            Assert.That(stale.TryApply(out string error), Is.False);
            Assert.That(error, Is.Not.Empty);
            Assert.That(cue.Volume, Is.EqualTo(0.25f));
            Assert.That(cue.Key, Is.EqualTo("keep"));
        }

        [Test]
        public void RejectedCueDraftsLeaveEarlierFieldsAndTakesAlone()
        {
            using MadeObjects made = new();
            SfxCue cue = made.Track(SfxCue.Create(new SfxCueOptions { Key = "keep" }));
            System.Action<SfxCueEdit>[] changes =
            {
                edit => edit.Takes.Add(null),
                edit => edit.Takes.Add(new SfxVariant(new() { StartTimeSeconds = float.NaN })),
                edit => edit.PitchJitter = 0.51f,
                edit => edit.FalloffEndUnits = float.PositiveInfinity,
                edit => edit.FalloffStartUnits = edit.FalloffEndUnits + 1f,
                edit => edit.FollowsTakeOf = cue,
                edit => edit.Volume = -0.1f,
                edit => edit.Variation.MinimumAttenuationDecibels = 1f,
            };
            int revision = cue.TakeRevision;
            foreach (System.Action<SfxCueEdit> change in changes)
            {
                SfxCueEdit draft = new(cue) { Key = "lose" };
                change(draft);
                Assert.That(draft.TryApply(out string error), Is.False);
                Assert.That(error, Is.Not.Empty);
                Assert.That(cue.Key, Is.EqualTo("keep"));
                Assert.That(cue.Variants, Is.Empty);
                Assert.That(cue.TakeRevision, Is.EqualTo(revision));
            }
            SfxCueEdit removed = new(cue) { FollowsTakeOf = made.Track(SfxCue.Create(new SfxCueOptions { Key = "other" })) };
            made.DestroyNow(cue);
            Assert.That(removed.TryApply(out string reason), Is.False);
            Assert.That(reason, Is.Not.Empty);
        }

        [Test]
        public void AddingSeveralClipsStartsEachTakeWithNeutralSettings()
        {
            using MadeObjects made = new();
            AudioClip existing = made.Track(AudioClip.Create("Existing", 48_000, 1, 48_000, false));
            AudioClip first = made.Track(AudioClip.Create("First addition", 48_000, 1, 48_000, false));
            AudioClip second = made.Track(AudioClip.Create("Second addition", 48_000, 1, 48_000, false));
            SfxCue cue = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(new(existing) { StartTimeSeconds = 0.2f, AttenuationDecibels = -6f }) })));

            Assert.That(SfxCueEditor.AppendTakes(new SerializedObject(cue), new Object[] { first, cue, second }), Is.True);
            Assert.That(cue.Variants.Count, Is.EqualTo(3));
            Assert.That(cue.Variants[0].AttenuationDecibels, Is.EqualTo(-6f));
            Assert.That(cue.Variants[1].Clip == first, Is.True);
            Assert.That(cue.Variants[2].Clip == second, Is.True);
            for (int index = 1; index < cue.Variants.Count; ++index)
            {
                Assert.That(cue.Variants[index].StartTimeSeconds, Is.Zero);
                Assert.That(cue.Variants[index].AttenuationDecibels, Is.Zero);
            }
        }

        [TestCase("Pitch Stable", SfxCueEdit.Preset.PitchStable, 0f, 0f)]
        [TestCase("Subtle", SfxCueEdit.Preset.Subtle, 50f, -1.5f)]
        public void ApplyingAPresetCanBeUndoneAndLeavesShuffleAndCutoffAlone(string preset, SfxCueEdit.Preset selection, float pitch, float level)
        {
            using MadeObjects made = new();
            SfxVariation original = new(false, 12f, 24f, -7f, -3f)
            {
                UseShuffle = true,
                UseLowPass = true,
                MinimumLowPassHertz = 4_000f,
                MaximumLowPassHertz = 8_000f,
            };
            SfxCue cue = made.Track(SfxCue.Create(new SfxCueOptions { Variation = original }));
            SerializedObject asset = new(cue);
            VisualElement view = new SfxVariationDrawer().CreatePropertyGUI(asset.FindProperty("_variation"));
            Undo.IncrementCurrentGroup();
            SfxCueEdit draft = new(cue);
            Assert.That(draft.TryApplyPreset(default), Is.False);
            Assert.That(draft.Variation, Is.EqualTo(original));
            Assert.That(draft.TryApplyPreset(selection), Is.True);
            Press(view, preset);
            Undo.FlushUndoRecordObjects();
            Assert.That(cue.Variation, Is.EqualTo(draft.Variation));

            Assert.That(cue.Variation.UsePitchCents, Is.True);
            Assert.That(cue.Variation.MinimumPitchCents, Is.EqualTo(-pitch));
            Assert.That(cue.Variation.MaximumPitchCents, Is.EqualTo(pitch));
            Assert.That(cue.Variation.MinimumAttenuationDecibels, Is.EqualTo(level));
            Assert.That(cue.Variation.MaximumAttenuationDecibels, Is.Zero);
            Assert.That(cue.Variation.UseShuffle, Is.True);
            Assert.That(cue.Variation.UseLowPass, Is.True);
            Assert.That(cue.Variation.MinimumLowPassHertz, Is.EqualTo(4_000f));
            Assert.That(cue.Variation.MaximumLowPassHertz, Is.EqualTo(8_000f));

            Undo.PerformUndo();
            Assert.That(cue.Variation, Is.EqualTo(original));
        }

        [Test]
        public void EnablingLowPassOnSeveralCuesKeepsAuthoredCutoffs()
        {
            using MadeObjects made = new();
            SfxVariation variation = new() { MinimumLowPassHertz = 4_000f, MaximumLowPassHertz = 12_000f };
            SfxCue authored = made.Track(SfxCue.Create(new SfxCueOptions { Variation = variation }));
            SfxCue untouched = made.Track(SfxCue.Create(new SfxCueOptions()));
            SerializedObject edit = new(new Object[] { authored, untouched });
            Undo.IncrementCurrentGroup();
            SfxCueEdit first = new(authored);
            SfxCueEdit second = new(untouched);
            first.SetLowPass(false);
            second.SetLowPass(false);
            Assert.That(second.Variation, Is.EqualTo(new SfxVariation()));
            first.SetLowPass(true);
            second.SetLowPass(true);
            SfxVariationDrawer.SetLowPass(edit, "_variation", true);
            Assert.That(first.Variation, Is.EqualTo(authored.Variation));
            Assert.That(second.Variation, Is.EqualTo(untouched.Variation));

            Assert.That(authored.Variation.UseLowPass, Is.True);
            Assert.That(authored.Variation.MinimumLowPassHertz, Is.EqualTo(4_000f));
            Assert.That(authored.Variation.MaximumLowPassHertz, Is.EqualTo(12_000f));
            Assert.That(untouched.Variation.UseLowPass, Is.True);
            Assert.That(untouched.Variation.MinimumLowPassHertz, Is.EqualTo(8_000f));
            Assert.That(untouched.Variation.MaximumLowPassHertz, Is.EqualTo(16_000f));

            Undo.PerformUndo();
            Assert.That(authored.Variation, Is.EqualTo(variation));
            Assert.That(untouched.Variation, Is.EqualTo(new SfxVariation()));
        }

        [Test]
        public void ClipDefaultsBalanceReadableTakesAndIgnoreSilence()
        {
            using MadeObjects made = new();
            AudioClip loud = ConstantTake(made, 0.5f);
            AudioClip quiet = ConstantTake(made, 0.25f);
            AudioClip quietWithLeadIn = ConstantTake(made, 0.25f, leadIn: 800);
            AudioClip silent = ConstantTake(made, 0f);
            float[] levels = SfxCueClipDefaults.AttenuationsFor(new[] { loud, quiet, quietWithLeadIn, silent }, out SfxCueClipDefaults.LevelStatus[] status);
            Assert.That(
                status,
                Is.EqualTo(
                    new[]
                    {
                        SfxCueClipDefaults.LevelStatus.Measured,
                        SfxCueClipDefaults.LevelStatus.Measured,
                        SfxCueClipDefaults.LevelStatus.Measured,
                        SfxCueClipDefaults.LevelStatus.BelowThreshold,
                    }
                )
            );

            Assert.That(levels, Is.EqualTo(new[] { -6f, 0f, 0f, 0f }).Within(0.001f));
        }

        [TestCase(8_000, 2, 0)]
        [TestCase(44_100, 3, 20_000)]
        [TestCase(48_000, 6, 10_000)]
        [TestCase(48_000, 1, 65_000)]
        public void CueCreationBalancesWholeFramesAcrossChannelsAndReads(int rate, int channels, int lead)
        {
            using MadeObjects made = new();
            int last = lead + rate / 20;
            int frames = last + 1;
            int firstChannel = lead * channels;
            int lastChannel = (lead + 1) * channels - 1;
            AudioClip single = Take("A", firstChannel, firstChannel);
            AudioClip pair = Take("B", lastChannel, last * channels);
            AudioClip swapped = Take("C", firstChannel, frames * channels - 1);
            AudioClip closer = Take("D", lastChannel, (last - 1) * channels);

            // Exactly 50 ms apart, only one impulse fits. One frame closer, the window has twice the power.
            SfxCue cue = made.Track(SfxCueCreation.Build(new[] { pair, single, closer, swapped }));
            Assert.That(cue.Variants[0].AttenuationDecibels, Is.Zero.Within(0.0001f));
            Assert.That(cue.Variants[1].AttenuationDecibels, Is.Zero.Within(0.0001f));
            Assert.That(cue.Variants[2].AttenuationDecibels, Is.Zero.Within(0.0001f));
            Assert.That(cue.Variants[3].AttenuationDecibels, Is.EqualTo(-3.0103f).Within(0.0001f));

            AudioClip Take(string name, int first, int second)
            {
                AudioClip clip = made.Track(AudioClip.Create(name, frames, channels, rate, false));
                float[] samples = new float[frames * channels];
                samples[first] = 0.5f;
                samples[second] = 0.5f;
                Assert.That(clip.SetData(samples, 0), Is.True);
                return clip;
            }
        }

        [Test]
        public void ClipDefaultsIgnoreWrappedSamplesOnTakesShorterThanOneWindow()
        {
            using MadeObjects made = new();
            AudioClip first = made.Track(AudioClip.Create("First frame", 7, 2, 8_000, false));
            AudioClip last = made.Track(AudioClip.Create("Last frame", 7, 2, 8_000, false));
            AudioClip both = made.Track(AudioClip.Create("Both frames", 7, 2, 8_000, false));
            float[] pulse = { 0.5f, 0f };
            Assert.That(first.SetData(pulse, 0), Is.True);
            Assert.That(last.SetData(pulse, 6), Is.True);
            Assert.That(both.SetData(pulse, 0), Is.True);
            Assert.That(both.SetData(pulse, 6), Is.True);

            float[] levels = SfxCueClipDefaults.AttenuationsFor(new[] { first, last, both });
            Assert.That(levels, Is.EqualTo(new[] { 0f, 0f, -3.0103f }).Within(0.0001f));
        }

        [Test]
        public void ClipDefaultsLeaveHeadroomWithoutRequiringEveryClipToBeReadable()
        {
            using MadeObjects made = new();
            AudioClip loud = ConstantTake(made, 0.9f);
            AudioClip longClip = made.Track(AudioClip.Create("Long take", 88_000, 1, 8_000, false));
            float[] levels = SfxCueClipDefaults.AttenuationsFor(new[] { loud, longClip }, out SfxCueClipDefaults.LevelStatus[] status);
            Assert.That(status, Is.EqualTo(new[] { SfxCueClipDefaults.LevelStatus.Measured, SfxCueClipDefaults.LevelStatus.TooLarge }));

            Assert.That(levels[0], Is.EqualTo(-2.08485f).Within(0.001f));
            Assert.That(levels[1], Is.Zero);
        }

        [Test]
        public void ClipDefaultsBalanceAgainstTheTakeAfterPeakReduction()
        {
            using MadeObjects made = new();
            AudioClip transient = ConstantTake(made, 0.2f);
            Assert.That(transient.SetData(new[] { 1f }, 0), Is.True);
            AudioClip steady = ConstantTake(made, 0.25f);
            float[] levels = SfxCueClipDefaults.AttenuationsFor(new[] { transient, steady });
            Assert.That(levels[0], Is.EqualTo(-3f).Within(0.001f));
            Assert.That(levels[1], Is.EqualTo(-4.685f).Within(0.001f));
        }

        [Test]
        public void CreatingACueFromClipsUsesStablePitchAndUniqueOrderedTakes()
        {
            using MadeObjects made = new();
            AudioClip loud = ConstantTake(made, 0.5f);
            AudioClip quiet = ConstantTake(made, 0.25f);
            quiet.name = "A";
            loud.name = "B";
            SfxCue cue = made.Track(SfxCueCreation.Build(new[] { loud, quiet, loud, null }));
            Assert.That(cue.Variants.Count, Is.EqualTo(2));
            Assert.That(cue.Variants[0].Clip == quiet, Is.True);
            Assert.That(cue.Variants[1].AttenuationDecibels, Is.EqualTo(-6f).Within(0.001f));
            Assert.That(cue.Variation.UseShuffle, Is.True);
            Assert.That(cue.Variation.UseLowPass, Is.False);
            Assert.That(cue.PitchFor(0f), Is.EqualTo(1f));
            Assert.That(cue.PitchFor(1f), Is.EqualTo(1f));

            SfxCue one = made.Track(SfxCueCreation.Build(new[] { quiet }));
            Assert.That(one.Variation.UseShuffle, Is.False);
        }

        [Test]
        public void AnAuditionNamesTheStepThatStopsTheGraphOfACue()
        {
            using MadeObjects made = new();
            AudioClip clip = made.Track(AudioClip.Create("Audition reason", 4_800, 1, 48_000, false));
            DspStepSequencerAsset sequencer = made.Track(DspStepSequencerAsset.Create(new DspStepSequencerOptions { Pattern = "1 0 O 0" }));
            DspGraphAsset graph = made.Track(DspGraphAsset.Create(new DspGraphOptions { Nodes = new[] { DspGraphNode.ForSource("seq", sequencer) }, OutputNode = "seq" }));
            SfxCue cue = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(clip) }) { Graph = graph }));
            DspAuditionPanel panel = new(_ => { }, () => { });
            panel.SetTarget(cue);

            Press(panel, "Play Cue");

            Assert.That(panel.IsPlaying, Is.False);
            Assert.That(panel.Status, Is.EqualTo("Source node \"seq\" failed to create a source instance. Step 3 of 4, \"O\", is not a finite number."));
        }

        [Test]
        public void EditingATrimInvalidatesTheCapturedComparison()
        {
            using MadeObjects made = new();
            AudioClip clip = made.Track(AudioClip.Create("Comparison trim", 48_000, 1, 48_000, false));
            SfxCue cue = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(clip) })));
            DspAuditionPanel panel = new(_ => { }, () => { });
            panel.SetTarget(cue);
            Press(panel, "Capture A");

            SerializedObject edit = new(cue);
            edit.FindProperty("_variants").GetArrayElementAtIndex(0).FindPropertyRelative("_startTimeSeconds").floatValue = 0.1f;
            edit.ApplyModifiedPropertiesWithoutUndo();
            Press(panel, "Play A");

            Assert.That(FindButton(panel, "Play A").enabledSelf, Is.False);
            Assert.That(FindButton(panel, "Play B").enabledSelf, Is.False);
            Assert.That(FindButton(panel, "Capture A").enabledSelf, Is.True);
        }

        [Test]
        public void RawTakeAuditionKeepsSceneAudioThroughACuePreviewHandoff()
        {
            using MadeObjects made = new();
            SceneView active = FindOrCreateSceneView(made);
            List<SceneView> enabledViews = new();
            foreach (SceneView view in SceneView.sceneViews)
            {
                if (view != null && view.audioPlay)
                {
                    enabledViews.Add(view);
                    view.audioPlay = false;
                }
            }

            AudioClip clip = made.Track(AudioClip.Create("Audition take", 48_000, 1, 48_000, false));
            SfxVariant take = new(clip);
            SfxCue cue = made.Track(SfxCue.Create(new SfxCueOptions(new[] { take })));
            DspAuditionPanel panel = new(_ => { }, () => { });
            panel.SetTarget(cue);
            try
            {
                Press(panel, "Play Cue");
                Assert.That(active.audioPlay, Is.True);
                AudioSource cuePreview = FindPreviewSource(clip);

                AudioSource quickPreview = SfxAudition.Play(cue, take);
                Assert.That(cuePreview == null, Is.True);
                Assert.That(quickPreview != null, Is.True);
                Assert.That(active.audioPlay, Is.True);
                Assert.That(panel.IsPlaying, Is.False);
                Assert.That(panel.CanStop, Is.True);
                panel.Stop();
                Assert.That(quickPreview.isPlaying, Is.False);
                Assert.That(active.audioPlay, Is.False);

                SfxCue other = made.Track(SfxCue.Create(new SfxCueOptions(new[] { take })));
                AudioSource independent = SfxAudition.Play(other, take);
                Assert.That(panel.CanStop, Is.False);
                panel.Stop();
                Assert.That(independent.isPlaying, Is.True);
                Assert.That(active.audioPlay, Is.True);
            }
            finally
            {
                panel.Stop();
                SfxAudition.DestroyPreview();
                foreach (SceneView view in enabledViews)
                {
                    view.audioPlay = true;
                }
            }
        }
    }
}
