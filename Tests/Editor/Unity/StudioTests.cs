namespace WallstopStudios.DxAudio.Tests.Editor
{
    using NUnit.Framework;
    using UnityEditor;
    using UnityEditor.UIElements;
    using UnityEngine;
    using UnityEngine.UIElements;
    using WallstopStudios.DxAudio.Editor;

    public sealed class StudioTests
    {
        [Test]
        public void SpacePreviewsTheSelectionWithoutStealingInputFromOtherControls()
        {
            using MadeObjects made = new();
            AudioClip clip = made.Track(AudioClip.Create("Plank", 8000, 1, 8000, false));
            SfxCue cue = made.Track(SfxCue.Create(new[] { new SfxVariant(clip), new SfxVariant(clip) }, "Step"));
            DxAudioStudio studio = new(new StudioSelection());
            studio.Load(new Object[] { cue });
            StudioAudition audition = studio.Q<StudioAudition>();
            try
            {
                Assert.That(studio.TryTogglePreview(studio.Q<ToolbarSearchField>()), Is.False);
                Assert.That(studio.TryTogglePreview(studio.Q<Button>("studio-next")), Is.False);
                Assert.That(studio.TryTogglePreview(studio.Q<Button>("take-1")), Is.False);
                Assert.That(audition.Source == null, Is.True);
                Assert.That(studio.TryTogglePreview(studio.Q<Button>("take-0")), Is.True);
                Assert.That(audition.Source != null, Is.True);
                Assert.That(audition.Source.clip == clip, Is.True);
                Assert.That(studio.TryTogglePreview(studio.Q<Button>(className: "dxa-selected")), Is.True);
                Assert.That(audition.Source == null, Is.True);
                studio.Search("nothing");
                Assert.That(studio.TryTogglePreview(studio), Is.False);
            }
            finally
            {
                audition.Stop();
            }
        }

        [Test]
        public void FilteringAnAssetOutClearsTheToolbarCountAndRestoresTheSearchHint()
        {
            using MadeObjects made = new();
            SfxCue cue = made.Track(SfxCue.Create(null, "Door"));
            DxAudioStudio studio = new(new StudioSelection());
            studio.Load(new Object[] { cue });
            Button badge = studio.Q<Button>("studio-jump");
            Label hint = studio.Q<Label>("studio-hint");
            Assert.That(badge.enabledSelf, Is.True);
            Assert.That(badge.Q<Label>().text, Is.EqualTo(studio.Q<Label>("studio-problem-count").text));
            Assert.That(hint.style.display.value, Is.EqualTo(DisplayStyle.Flex));
            studio.Search("missing");
            Assert.That(badge.enabledSelf, Is.False);
            Assert.That(hint.style.display.value, Is.EqualTo(DisplayStyle.None));
            studio.Search(string.Empty);
            Assert.That(badge.enabledSelf, Is.True);
            Assert.That(hint.style.display.value, Is.EqualTo(DisplayStyle.Flex));
        }

        [Test]
        public void AClipDroppedAfterASyntheticTakeDoesNotInheritItsRecipe()
        {
            using MadeObjects made = new();
            AudioClip clip = made.Track(AudioClip.Create("New take", 2400, 1, 48000, false));
            DspNoiseAsset noise = made.Track(DspNoiseAsset.Create());
            DspGraphAsset graph = made.Track(DspGraphAsset.CreateSourceGraph(new[] { DspGraphNode.ForSource("noise", noise) }, null, "noise"));
            SfxVariant synthetic = SfxVariant.FromRecipe(new SfxRenderRecipe(graph, seed: 41UL, lengthSeconds: 0.3f));
            SfxCue cue = made.Track(SfxCue.Create(new[] { synthetic }));
            using SerializedObject asset = new(cue);
            Assert.That(SfxCueEditor.AppendTakes(asset, new Object[] { clip }), Is.True);
            Assert.That(cue.Variants[0].Recipe.Graph == graph, Is.True);
            Assert.That(cue.Variants[0].Recipe.Seed, Is.EqualTo(41UL));
            Assert.That(cue.Variants[1].Clip == clip, Is.True);
            Assert.That(cue.Variants[1].HasRecipe, Is.False);
            asset.FindProperty("_variants").GetArrayElementAtIndex(1).FindPropertyRelative("_clip").objectReferenceValue = null;
            Assert.That(asset.ApplyModifiedProperties(), Is.True);
            Assert.That(cue.Variants[1].IsPlayable, Is.False);
        }

        [Test]
        public void TakeCardsIncludeTheLastChannelAndFrameAndTrackSelection()
        {
            using MadeObjects made = new();
            AudioClip clip = made.Track(AudioClip.Create("Tail", 4097, 2, 8000, false));
            float[] pcm = new float[clip.samples * clip.channels];
            pcm[pcm.Length - 1] = -0.5f;
            Assert.That(clip.SetData(pcm, 0), Is.True);
            SfxCue cue = made.Track(SfxCue.Create(new[] { null, new SfxVariant(clip), new SfxVariant(clip) }));
            StudioTakes takes = new(cue);
            Assert.That(takes.SelectedIndex, Is.EqualTo(1));
            Assert.That(takes.Q<Label>(className: "dxa-heading").text, Does.Contain("random"));
            Assert.That(takes.Q<Button>("take-0").enabledSelf, Is.False);
            Assert.That(takes.Q<Label>("peak-1").text, Is.EqualTo("-6.0 dBFS"));
            Assert.That(takes.Q<Label>("length-1").text, Is.EqualTo("0.51 s"));
            takes.Select(2);
            Assert.That(takes.SelectedIndex, Is.EqualTo(2));
            takes.Select(-1);
            takes.Select(0);
            takes.Select(3);
            // A second Inspector cleared this clip before the grid refreshed.
            using SerializedObject asset = new(cue);
            asset.FindProperty("_variants").GetArrayElementAtIndex(1).FindPropertyRelative("_clip").objectReferenceValue = null;
            Assert.That(asset.ApplyModifiedProperties(), Is.True);
            Assert.That(cue.Variants[1].IsPlayable, Is.False);
            takes.Select(1);
            Assert.That(takes.SelectedIndex, Is.EqualTo(2));
            Assert.That(takes.Q<Button>("take-2").ClassListContains("dxa-chosen"), Is.True);
            Assert.That(takes.Query<Button>(className: "dxa-chosen").ToList().Count, Is.EqualTo(1));
        }

        [Test]
        public void TheHeaderDistinguishesShufflingFromRandomDraws()
        {
            using MadeObjects made = new();
            AudioClip clip = made.Track(AudioClip.Create("Take", 400, 1, 8000, false));
            SfxVariant[] variants = { new(clip), new(clip) };
            SfxCue shuffle = made.Track(SfxCue.CreateWithVariation(variants, new SfxVariation { UseShuffle = true }));
            StudioTakes takes = new(shuffle);
            Assert.That(takes.Q<Label>(className: "dxa-heading").text, Does.Contain("shuffle cycle"));
        }

        [Test]
        public void EmptyAndSilentTakesHaveDifferentReadouts()
        {
            using MadeObjects made = new();
            StudioTakes empty = new(made.Track(SfxCue.Create(null)));
            Assert.That(empty.SelectedIndex, Is.EqualTo(-1));
            AudioClip silence = made.Track(AudioClip.Create("Rest", 800, 1, 8000, false));
            StudioTakes takes = new(made.Track(SfxCue.Create(new[] { new SfxVariant(null), new SfxVariant(silence) })));
            Assert.That(takes.Q<Label>("peak-0").text, Is.EqualTo("No clip"));
            Assert.That(takes.Q<Label>("peak-1").text, Is.EqualTo("Silent"));
        }

        [Test]
        public void RequestingASyntheticWaveformUsesTheRecipe()
        {
            using MadeObjects made = new();
            DspNoiseAsset noise = made.Track(DspNoiseAsset.Create());
            DspGraphAsset graph = made.Track(DspGraphAsset.CreateSourceGraph(new[] { DspGraphNode.ForSource("noise", noise) }, null, "noise"));
            SfxVariant take = SfxVariant.FromRecipe(new SfxRenderRecipe(graph, seed: 4UL, lengthSeconds: 0.2f));
            StudioTakes takes = new(made.Track(SfxCue.Create(new[] { take })));
            Assert.That(takes.Q<Label>("peak-0").text, Is.EqualTo("Click to render"));
            takes.Select(0);
            Assert.That(takes.Q<Label>("peak-0").text, Does.EndWith("dBFS"));
            Assert.That(take.Clip == null, Is.True);
        }

        [Test]
        public void AnOversizedClipStillHasADurationAndCanBeSelected()
        {
            using MadeObjects made = new();
            AudioClip longClip = made.Track(AudioClip.Create("Long", MixMonitorWaveforms.MaxSamples + 1, 1, 48000, false));
            StudioTakes takes = new(made.Track(SfxCue.Create(new[] { new SfxVariant(longClip) })));
            Assert.That(takes.SelectedIndex, Is.Zero);
            Assert.That(takes.Q<Label>("peak-0").text, Is.EqualTo("No waveform"));
            Assert.That(takes.Q<Label>("length-0").text, Is.EqualTo("41.67 s"));
        }

        [Test]
        public void FilterFindsTheClipAndKeyAndKeepsTheRightLibrary()
        {
            using MadeObjects made = new();
            AudioClip clip = made.Track(AudioClip.Create("Plank", 512, 1, 48000, false));
            SfxCue cue = made.Track(SfxCue.Create(new[] { new SfxVariant(clip) }, "Footstep"));
            cue.name = "Timber";
            SfxCue other = made.Track(SfxCue.Create(null, "Door"));
            SfxLibrary first = made.Track(SfxLibrary.Create(new[] { cue, other }));
            SfxLibrary second = made.Track(SfxLibrary.Create(new[] { cue }));
            StudioSelection selection = new() { Library = second, Target = cue };
            DxAudioStudio studio = new(selection);
            studio.Load(new Object[] { first, second, cue, other });

            foreach (string query in new[] { " plank ", "FOOT", "timber" })
            {
                studio.Search(query);
                Assert.That(studio.Query<Button>(className: "dxa-studio-item").ToList().Count, Is.EqualTo(2));
                Assert.That(studio.Query<Button>(className: "dxa-selected").ToList().Count, Is.EqualTo(1));
                Assert.That(studio.Q<Label>("studio-title").text, Is.EqualTo("Footstep"));
                Assert.That(selection.Library == second, Is.True);
            }

            studio.Search("missing");
            Assert.That(studio.Q<Label>("studio-title") == null, Is.True);
            Assert.That(studio.Q<Label>("studio-empty").text, Does.Contain("No matches"));
            studio.Search(string.Empty);
            Assert.That(studio.Q<Label>("studio-title").text, Is.EqualTo("Footstep"));
            Assert.That(selection.Library == second, Is.True);

            studio.Search("Door");
            Assert.That(selection.Target == cue, Is.True);
            Assert.That(studio.Q<Button>(className: "dxa-selected") == null, Is.True);
            Assert.That(studio.Q<Label>("studio-empty").text, Does.Contain("Select"));
            studio.Search(string.Empty);
            Assert.That(studio.Q<Label>("studio-title").text, Is.EqualTo("Footstep"));
            Assert.That(selection.Library == second, Is.True);

            studio.Search("Door");
            studio.Select(first, other);
            studio.Search(string.Empty);
            Assert.That(studio.Q<Label>("studio-title").text, Is.EqualTo("Door"));
            Assert.That(selection.Library == first, Is.True);
            studio.Load(new Object[] { second, cue });
            Assert.That(studio.Q<Label>("studio-title").text, Is.EqualTo("Footstep"));
            Assert.That(selection.Library == second, Is.True);
        }

        [Test]
        public void LibraryShowsTheErrorOnTheEmptyCueAndKeepsMissingSlots()
        {
            using MadeObjects made = new();
            SfxCue broken = made.Track(SfxCue.Create(null, "Slam"));
            SfxLibrary library = made.Track(SfxLibrary.Create(new[] { null, broken }));
            DxAudioStudio studio = new(new StudioSelection());
            studio.Load(new Object[] { library, broken });
            Assert.That(studio.Query<Button>(className: "dxa-studio-item").ToList().Count, Is.EqualTo(2));
            Button row = studio.Q<Button>(className: "dxa-selected");
            Assert.That(row.Q(className: "dxa-error") != null, Is.True);
            Assert.That(row.tooltip, Does.Contain("DXA"));
            Assert.That(string.IsNullOrEmpty(row.Q<Label>(className: "dxa-studio-meta").tooltip), Is.True);
            Assert.That(studio.Q<Label>("studio-title").text, Is.EqualTo("Slam"));
        }

        [Test]
        public void RestoredSearchCanFindAnUnassignedCue()
        {
            using MadeObjects made = new();
            SfxCue cue = made.Track(SfxCue.Create(null, "Unbound"));
            StudioSelection selection = new() { Filter = "bound" };
            DxAudioStudio studio = new(selection);
            studio.Load(new Object[] { cue });
            Assert.That(selection.Target == cue, Is.True);
            Assert.That(selection.Library == null, Is.True);
            Assert.That(studio.Q<ToolbarSearchField>().value, Is.EqualTo("bound"));
            studio.Load(System.Array.Empty<Object>());
            Assert.That(studio.Q<Label>("studio-title") == null, Is.True);
        }
    }
}
