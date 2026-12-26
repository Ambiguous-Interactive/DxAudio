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
        public void BrowseATemporaryBankAndAuditionTheSelectedLibraryThroughThePublicApi()
        {
            using MadeObjects made = new();
            AudioClip step = made.Track(AudioClip.Create("Stone", 16_000, 1, 8_000, false));
            AudioClip boot = made.Track(AudioClip.Create("Boot", 16_000, 1, 8_000, false));
            float[] pcm = new float[boot.samples];
            pcm[pcm.Length - 1] = -0.75f;
            Assert.That(boot.SetData(pcm, 0), Is.True);
            SfxCue cue = made.Track(
                SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(step), null, new SfxVariant(new(boot) { StartTimeSeconds = 0.25f }) }) { Key = "Walk" })
            );
            SfxLibrary inside = made.Track(SfxLibrary.Create(new(null, cue)));
            SfxLibrary outside = made.Track(SfxLibrary.Create(new(cue)));
            outside.name = "Courtyard";
            DxAudioStudio studio = new();
            studio.Load(new Object[] { inside, outside, cue });
            Assert.That(studio.Page, Is.EqualTo(StudioPage.Sfx));
            Assert.That(studio.Libraries.Count, Is.EqualTo(2));
            Assert.That(studio.Results.Count, Is.EqualTo(3));
            Assert.That(studio.Results[0].Target == null, Is.True);
            Assert.That(studio.Results[1].Slot, Is.EqualTo(2));
            Assert.That(studio.Results[1].Library == inside && studio.Results[1].Target == cue, Is.True);
            Assert.That(studio.TrySelect(outside), Is.True);
            Assert.That(studio.TrySelect(cue), Is.False);
            Assert.That(studio.SelectedAsset == outside, Is.True);
            Assert.That(studio.TrySelect(cue, outside), Is.True);
            Assert.That(studio.SelectedTake, Is.Zero);
            Assert.That(studio.NextTake, Is.EqualTo(2));
            Assert.That(studio.TrySelectTake(1), Is.False);
            Assert.That(studio.TrySelectTake(2), Is.True);
            Assert.That(studio.Waveform[studio.Waveform.Length - 1], Is.EqualTo(0.75f));
            try
            {
                Playhead started = Playhead.Mark();
                AudioSource source = studio.Play();
                Assert.That(source != null && source.clip == boot && studio.IsPlaying, Is.True);
                started.AssertFromSeconds(source, 0.25d);
                Assert.That(studio.Output == null && source.outputAudioMixerGroup == null, Is.True);
                studio.Search("  courtyard ");
                Assert.That(studio.FilterText, Is.EqualTo("  courtyard "));
                Assert.That(studio.Results.Count, Is.EqualTo(1));
                Assert.That(studio.SelectedLibrary == outside && studio.SelectedAsset == cue, Is.True);
                Assert.That(studio.TrySelect(cue, inside), Is.False);
                Assert.That(studio.TrySelect(cue, outside), Is.True);
                Assert.That(studio.SelectedTake, Is.EqualTo(2));
                Assert.That(studio.TrySelectTake(2), Is.True);
                Assert.That(source != null && source.clip == boot, Is.True);
                Assert.That(studio.IsPlaying, Is.True);
                Assert.That(studio.PlayNext().clip == step, Is.True);
                Assert.That(studio.SelectedTake, Is.Zero);
                studio.Search("missing");
                Assert.That(studio.SelectedAsset == null && studio.SelectedLibrary == null, Is.True);
                Assert.That(studio.NextTake, Is.EqualTo(-1));
                Assert.That(studio.Waveform.Length, Is.Zero);
                Assert.That(studio.TrySamplePeak(out float level), Is.False);
                Assert.That(level, Is.Zero);
                studio.Search(null);
                Assert.That(studio.SelectedLibrary == outside, Is.True);
                studio.Load(null);
                Assert.That(studio.Results.Count, Is.Zero);
                Assert.That(studio.Libraries.Count, Is.Zero);
            }
            finally
            {
                studio.Stop();
            }
        }

        [Test]
        public void TwoStudiosPreviewingTheSameTrackCannotStopEachOther()
        {
            using MadeObjects made = new();
            MusicTrack song = made.Track(
                MusicTrack.Create(
                    new MusicTrackOptions(made.Track(AudioClip.Create("Waves", 16_000, 1, 8_000, false)))
                    {
                        Context = "Sea",
                        VolumeScale = 0.75f,
                        StartTimeSeconds = 0.5f,
                    }
                )
            );
            MusicLibrary music = made.Track(MusicLibrary.Create(new(song)));
            DxAudioStudio first = new() { Page = StudioPage.Music };
            DxAudioStudio second = new() { Page = StudioPage.Music };
            try
            {
                foreach (DxAudioStudio studio in new[] { first, second })
                {
                    studio.Load(new Object[] { music });
                    studio.Search("sea");
                    Assert.That(studio.TrySelect(song, music), Is.True);
                    Assert.That(studio.SelectedTake, Is.EqualTo(-1));
                    studio.CueSettingsExpanded = true;
                    Assert.That(studio.CueSettingsExpanded, Is.False);
                    Assert.That(studio.TrySelectTake(0), Is.False);
                    Assert.That(studio.PlayNext() == null, Is.True);
                    Playhead started = Playhead.Mark();
                    AudioSource source = studio.Play();
                    Assert.That(source != null && source.clip == song.Clip, Is.True);
                    started.AssertFromSeconds(source, 0.5d);
                    Assert.That(source.volume, Is.EqualTo(0.75f));
                    studio.Search(" SEA ");
                    Assert.That(studio.TrySelect(song, music), Is.True);
                    Assert.That(source != null && source.clip == song.Clip, Is.True);
                    Assert.That(studio.IsPlaying, Is.True);
                }
                first.Stop();
                Assert.That(first.TrySamplePeak(out _), Is.False);
                Assert.That(second.IsPlaying, Is.True);
                Assert.That(second.TrySamplePeak(out float peak), Is.True);
                Assert.That(peak, Is.Zero);
                second.Page = StudioPage.Sfx;
                Assert.That(second.IsPlaying, Is.False);
                Assert.That(second.Play() == null, Is.True);
                Assert.Throws<System.ArgumentOutOfRangeException>(() => second.Page = (StudioPage)5);
                Assert.Throws<System.ArgumentNullException>(() => DxAudioStudio.OpenInAuthoring(null));
                Assert.Throws<System.ArgumentOutOfRangeException>(() => DxAudioStudio.OpenInAuthoring(song, 0));
            }
            finally
            {
                first.Stop();
                second.Stop();
            }
        }

        [Test]
        public void AClipDroppedAfterASyntheticTakeDoesNotInheritItsRecipe()
        {
            using MadeObjects made = new();
            AudioClip clip = made.Track(AudioClip.Create("New take", 2400, 1, 48000, false));
            DspNoiseAsset noise = made.Track(DspNoiseAsset.Create(DspNoiseOptions.Default));
            DspGraphAsset graph = made.Track(DspGraphAsset.Create(new DspGraphOptions { Nodes = new[] { DspGraphNode.ForSource("noise", noise) }, OutputNode = "noise" }));
            SfxVariant synthetic = new SfxVariant(new SfxRenderRecipe(new(graph) { Seed = 41UL, LengthSeconds = 0.3f }));
            SfxCue cue = made.Track(SfxCue.Create(new SfxCueOptions(new[] { synthetic })));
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
            SfxCue cue = made.Track(SfxCue.Create(new SfxCueOptions(new[] { null, new SfxVariant(clip), new SfxVariant(clip) })));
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

        [TestCase(1f, "-6.0 dBFS")]
        [TestCase(0f, "-6.0 dBFS")]
        [TestCase(-0.5f, "-10 dB in mono")]
        [TestCase(-1f, "Silent in mono")]
        public void ATakeWhoseChannelsCancelSaysSo(float right, string expected)
        {
            using MadeObjects made = new();
            const int frames = 5_000;
            float[] pcm = new float[frames * 2];
            for (int frame = 0; frame < frames; ++frame)
            {
                pcm[frame * 2] = frame % 2 == 0 ? 0.5f : -0.5f;
                pcm[(frame * 2) + 1] = pcm[frame * 2] * right;
            }

            AudioClip clip = made.Track(AudioClip.Create("Wide", frames, 2, 8_000, false));
            Assert.That(clip.SetData(pcm, 0), Is.True);
            StudioTakes takes = new(made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(clip) }))));
            Label level = takes.Q<Label>("peak-0");
            Assert.That(level.text, Is.EqualTo(expected));
            Assert.That(level.ClassListContains("dxa-take-warning"), Is.EqualTo(right < 0f));
            Assert.That(level.tooltip.Contains("-6.0 dBFS"), Is.EqualTo(right < 0f), "the warning takes the place of the peak");
        }

        [Test]
        public void ASoundInOneOfFourChannelsDoesNotCancel()
        {
            using MadeObjects made = new();
            AudioClip clip = made.Track(AudioClip.Create("Surround", 2, 4, 8_000, false));
            Assert.That(clip.SetData(new[] { 0.5f, 0f, 0f, 0f, -0.5f, 0f, 0f, 0f }, 0), Is.True);
            StudioTakes takes = new(made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(clip) }))));
            Assert.That(takes.Q<Label>("peak-0").text, Is.EqualTo("-6.0 dBFS"), "one of four channels loses 6 dB in mono, as unrelated ones do");
        }

        [Test]
        public void TheHeaderDistinguishesShufflingFromRandomDraws()
        {
            using MadeObjects made = new();
            AudioClip clip = made.Track(AudioClip.Create("Take", 400, 1, 8000, false));
            SfxVariant[] variants = { new(clip), new(clip) };
            SfxCue shuffle = made.Track(SfxCue.Create(new SfxCueOptions(variants) { Variation = new SfxVariation { UseShuffle = true } }));
            StudioTakes takes = new(shuffle);
            Assert.That(takes.Q<Label>(className: "dxa-heading").text, Does.Contain("shuffle cycle"));
        }

        [Test]
        public void EmptyAndSilentTakesHaveDifferentReadouts()
        {
            using MadeObjects made = new();
            StudioTakes empty = new(made.Track(SfxCue.Create(new SfxCueOptions())));
            Assert.That(empty.SelectedIndex, Is.EqualTo(-1));
            AudioClip silence = made.Track(AudioClip.Create("Rest", 800, 1, 8000, false));
            StudioTakes takes = new(made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(new()), new SfxVariant(silence) }))));
            Assert.That(takes.Q<Label>("peak-0").text, Is.EqualTo("No clip"));
            Assert.That(takes.Q<Label>("peak-1").text, Is.EqualTo("Silent"));
        }

        [Test]
        public void RequestingASyntheticWaveformUsesTheRecipe()
        {
            using MadeObjects made = new();
            DspNoiseAsset noise = made.Track(DspNoiseAsset.Create(DspNoiseOptions.Default));
            DspGraphAsset graph = made.Track(DspGraphAsset.Create(new DspGraphOptions { Nodes = new[] { DspGraphNode.ForSource("noise", noise) }, OutputNode = "noise" }));
            SfxVariant take = new SfxVariant(new SfxRenderRecipe(new(graph) { Seed = 4UL, LengthSeconds = 0.2f }));
            StudioTakes takes = new(made.Track(SfxCue.Create(new SfxCueOptions(new[] { take }))));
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
            StudioTakes takes = new(made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(longClip) }))));
            Assert.That(takes.SelectedIndex, Is.Zero);
            Assert.That(takes.Q<Label>("peak-0").text, Is.EqualTo("No waveform"));
            Assert.That(takes.Q<Label>("length-0").text, Is.EqualTo("41.67 s"));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void MatchingSearchKeepsTheTakeWaveformAndPreviewUntilTheCueIsHiddenOrReloaded(bool loose)
        {
            using MadeObjects made = new();
            AudioClip first = made.Track(AudioClip.Create("Pine", 16_000, 1, 8_000, false));
            AudioClip second = made.Track(AudioClip.Create("Oak", 16_000, 1, 8_000, false));
            SfxCue cue = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(first), new SfxVariant(second) }) { Key = "Walk" }));
            cue.name = "Step";
            SfxLibrary a = made.Track(SfxLibrary.Create(new(cue)));
            SfxLibrary b = made.Track(SfxLibrary.Create(new(cue)));
            b.name = "Garden";
            Object[] assets = loose ? new Object[] { cue } : new Object[] { a, b, cue };
            StudioSelection state = new() { Target = cue, Library = loose ? null : b };
            DxAudioStudio studio = new(state);
            studio.Load(assets);
            StudioTakes takes = studio.Q<StudioTakes>();
            StudioAudition audition = studio.Q<StudioAudition>();
            takes.Select(1);
            Foldout fields = studio.Q<Foldout>("studio-fields");
            Assert.That(studio.CueSettingsExpanded, Is.False);
            fields.value = true;
            Assert.That(studio.CueSettingsExpanded, Is.True);
            studio.CueSettingsExpanded = false;
            Assert.That(fields.value, Is.False);
            studio.CueSettingsExpanded = true;
            object peaks = takes.Q<Button>("take-1").Q("waveform").userData;
            Assert.That(peaks, Is.InstanceOf<float[]>());
            try
            {
                AudioSource source = audition.Play();
                Assert.That(source != null && source.clip == second, Is.True);
                Playhead sought = Playhead.Mark();
                source.timeSamples = 1_024;
                foreach (string query in new[] { " wAL ", "step", "pin", "OAK", loose ? "Walk" : "Garden", string.Empty })
                {
                    studio.Search(query);
                    Assert.That(studio.Q<StudioTakes>(), Is.SameAs(takes));
                    Assert.That(takes.SelectedIndex, Is.EqualTo(1));
                    Assert.That(takes.Q<Button>("take-1").Q("waveform").userData, Is.SameAs(peaks));
                    Assert.That(studio.Q<StudioAudition>(), Is.SameAs(audition));
                    Assert.That(audition.Source == source && source != null, Is.True);
                    sought.AssertFrom(source, 1_024);
                    Assert.That(studio.Q<Foldout>("studio-fields").value, Is.True);
                    Assert.That(studio.Query<Button>(className: "dxa-selected").ToList().Count, Is.EqualTo(1));
                    Assert.That(state.Library == (loose ? null : b), Is.True);
                }

                studio.Search("missing");
                Assert.That(studio.Q<StudioTakes>() == null, Is.True);
                Assert.That(audition.Source == null, Is.True);
                studio.Search("Walk");
                StudioTakes restored = studio.Q<StudioTakes>();
                Assert.That(restored != null, Is.True);
                Assert.That(restored, Is.Not.SameAs(takes));
                Assert.That(restored.SelectedIndex, Is.Zero);
                studio.Load(assets);
                Assert.That(studio.Q<StudioTakes>(), Is.Not.SameAs(restored), "Undo and project changes must refresh the details.");
            }
            finally
            {
                audition.Stop();
            }
        }

        [Test]
        public void FilterFindsTheClipAndKeyAndKeepsTheRightLibrary()
        {
            using MadeObjects made = new();
            AudioClip clip = made.Track(AudioClip.Create("Plank", 512, 1, 48000, false));
            SfxCue cue = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(clip) }) { Key = "Footstep" }));
            cue.name = "Timber";
            SfxCue other = made.Track(SfxCue.Create(new SfxCueOptions { Key = "Door" }));
            SfxLibrary first = made.Track(SfxLibrary.Create(new(cue, other)));
            SfxLibrary second = made.Track(SfxLibrary.Create(new(cue)));
            StudioSelection selection = new() { Library = second, Target = cue };
            DxAudioStudio studio = new(selection);
            studio.Load(new Object[] { first, second, cue, other });
            Button badge = studio.Q<Button>("studio-jump");
            Label hint = studio.Q<Label>("studio-hint");
            Assert.That(badge.enabledSelf, Is.True);
            Assert.That(badge.Q<Label>().text, Is.EqualTo(studio.Q<Label>("studio-problem-count").text));
            Assert.That(hint.style.display.value, Is.EqualTo(DisplayStyle.Flex));

            foreach (string query in new[] { " plank ", "FOOT", "timber" })
            {
                studio.Search(query);
                Assert.That(studio.Query<Button>(className: "dxa-studio-item").ToList().Count, Is.EqualTo(2));
                Assert.That(studio.Query<Button>(className: "dxa-selected").ToList().Count, Is.EqualTo(1));
                Assert.That(studio.Q<Label>("studio-title").text, Is.EqualTo("Footstep"));
                Assert.That(selection.Library == second, Is.True);
            }

            Button selected = studio.Q<Button>(className: "dxa-selected");
            studio.Search("missing");
            Assert.That(studio.TryTogglePreview(selected, KeyCode.Space), Is.False);
            Assert.That(badge.enabledSelf, Is.False);
            Assert.That(hint.style.display.value, Is.EqualTo(DisplayStyle.None));
            Assert.That(studio.Q<Label>("studio-title") == null, Is.True);
            Assert.That(studio.Q<Label>("studio-empty").text, Does.Contain("No matches"));
            studio.Search(string.Empty);
            Assert.That(badge.enabledSelf, Is.True);
            Assert.That(hint.style.display.value, Is.EqualTo(DisplayStyle.Flex));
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
            SfxCue broken = made.Track(SfxCue.Create(new SfxCueOptions { Key = "Slam" }));
            SfxLibrary library = made.Track(SfxLibrary.Create(new(null, broken)));
            DxAudioStudio studio = new(new StudioSelection());
            studio.Load(new Object[] { library, broken });
            Assert.That(studio.Query<Button>(className: "dxa-studio-item").ToList().Count, Is.EqualTo(2));
            Button row = studio.Q<Button>(className: "dxa-selected");
            Assert.That(row.Q(className: "dxa-error") != null, Is.True);
            Assert.That(row.tooltip, Does.Contain("DXA"));
            Assert.That(row.Q<Label>(className: "dxa-studio-meta").displayTooltipWhenElided, Is.False);
            Assert.That(row.tooltip, Does.Contain("Slam"));
            Assert.That(studio.Q<Label>("studio-title").text, Is.EqualTo("Slam"));
        }

        [Test]
        public void RestoredSearchCanFindAnUnassignedCue()
        {
            using MadeObjects made = new();
            SfxCue cue = made.Track(SfxCue.Create(new SfxCueOptions { Key = "Unbound" }));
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
