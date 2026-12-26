namespace WallstopStudios.DxAudio.Tests.Editor
{
    using NUnit.Framework;
    using UnityEditor;
    using UnityEditor.UIElements;
    using UnityEngine;
    using UnityEngine.UIElements;
    using WallstopStudios.DxAudio.Editor;

    public sealed class StudioAuditionTests
    {
        [Test]
        public void TheScaleIsLinearInDecibelsAndOnlyFullScaleTriggersTheClipColor()
        {
            using MadeObjects made = new();
            SfxCue cue = made.Track(SfxCue.Create(new SfxCueOptions()));
            StudioAudition audition = new(cue, null, new StudioTakes(cue));
            VisualElement fill = audition.Q(className: "dxa-level");
            audition.ShowLevel(AudioMath.DecibelsToLinear(-24f));
            Assert.That(fill.style.width.value.value, Is.EqualTo(50f).Within(0.01f));
            Assert.That(audition.Q<Label>("studio-db").text, Is.EqualTo("-24 dBFS"));
            audition.ShowLevel(1f);
            Assert.That(fill.ClassListContains("dxa-clip"), Is.True);
            audition.ShowLevel(0.999f);
            Assert.That(fill.ClassListContains("dxa-clip"), Is.False);
            Assert.That(fill.ClassListContains("dxa-hot"), Is.True);
            audition.Stop();
            Assert.That(fill.style.width.value.value, Is.Zero);
            Assert.That(fill.ClassListContains("dxa-hot"), Is.False);
        }

        [Test]
        public void NextSkipsHolesAndWrapsWithoutAnImmediateRepeat()
        {
            using MadeObjects made = new();
            AudioClip first = made.Track(AudioClip.Create("First", 8000, 1, 8000, false));
            AudioClip second = made.Track(AudioClip.Create("Second", 8000, 1, 8000, false));
            SfxCue cue = made.Track(
                SfxCue.Create(
                    new SfxCueOptions(new[] { null, new SfxVariant(new(first) { StartTimeSeconds = 0.25f }), new SfxVariant(new()), new SfxVariant(second) }) { Volume = 0.5f }
                )
            );
            DxAudioStudio studio = new(new StudioSelection());
            studio.Load(new Object[] { cue });
            StudioTakes takes = studio.Q<StudioTakes>();
            StudioAudition audition = studio.Q<StudioAudition>();
            try
            {
                Assert.That(takes.SelectedIndex, Is.EqualTo(1));
                Assert.That(studio.TryTogglePreview(studio.Q<ToolbarSearchField>(), KeyCode.Space), Is.False);
                Assert.That(studio.TryTogglePreview(studio.Q<Button>("studio-next"), KeyCode.Space), Is.False);
                Button other = studio.Q<Button>("take-3");
                Assert.That(studio.TryTogglePreview(other, KeyCode.Space), Is.False);
                takes.Select(3);
                Assert.That(studio.TryTogglePreview(other, KeyCode.None), Is.False, "A trailing space character must not play the newly selected take.");
                Assert.That(audition.Source == null, Is.True);
                Assert.That(studio.TryTogglePreview(other, KeyCode.Space), Is.True);
                Assert.That(audition.Source.clip == second, Is.True);
                Assert.That(studio.TryTogglePreview(studio.Q<Button>(className: "dxa-selected"), KeyCode.Space), Is.True);
                Assert.That(audition.Source == null, Is.True);
                takes.Select(1);
                Assert.That(audition.NextIndex, Is.EqualTo(3));
                Playhead started = Playhead.Mark();
                AudioSource preview = audition.Play();
                Assert.That(preview != null, Is.True);
                Assert.That(preview.clip == first, Is.True);
                Assert.That(preview.volume, Is.EqualTo(0.5f));
                started.AssertFromSeconds(preview, 0.25d);
                Assert.That(preview.isPlaying, Is.True);
                Assert.That(audition.Q<Label>("studio-output").text, Does.Contain("Default"));

                foreach (int next in new[] { 3, 1, 3, 1 })
                {
                    Assert.That(audition.NextIndex, Is.EqualTo(next));
                    audition.PlayNext();
                    Assert.That(takes.SelectedIndex, Is.EqualTo(next));
                    Assert.That(audition.Source.clip == cue.Variants[next].Clip, Is.True);
                }
                audition.Stop();
                Assert.That(SfxAudition.IsPlaying(audition), Is.False);
                Assert.That(audition.Source == null, Is.True);

                // The asset changed, but this detached grid still has the empty slot.
                using SerializedObject asset = new(cue);
                asset.FindProperty("_variants").GetArrayElementAtIndex(2).FindPropertyRelative("_clip").objectReferenceValue = second;
                Assert.That(asset.ApplyModifiedProperties(), Is.True);
                Assert.That(audition.NextIndex, Is.EqualTo(2));
                audition.PlayNext();
                Assert.That(audition.Source == null, Is.True, "a pending refresh must not replay the previous take");
            }
            finally
            {
                SfxAudition.DestroyPreview();
            }
        }

        [Test]
        public void LeavingStudioPreservesANewerPreviewOfTheSameCue()
        {
            using MadeObjects made = new();
            AudioClip clip = made.Track(AudioClip.Create("Preview", 8000, 1, 8000, false));
            SfxCue cue = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(clip) })));
            StudioTakes takes = new(cue);
            StudioAudition audition = new(cue, null, takes);
            try
            {
                Assert.That(audition.NextIndex, Is.EqualTo(-1));
                Assert.That(audition.Q<Button>("studio-next").enabledSelf, Is.False);
                Assert.That(audition.Play() != null, Is.True);
                AudioSource source = SfxAudition.Play(cue, cue.Variants[0]);
                audition.Stop();
                Assert.That(source != null, Is.True);
                Assert.That(source.isPlaying, Is.True);
                Assert.That(SfxAudition.IsPlaying(cue), Is.True);
                Assert.That(source.outputAudioMixerGroup == null, Is.True);
            }
            finally
            {
                SfxAudition.DestroyPreview();
            }
        }

        [Test]
        public void AnEmptyCueHasNoPlayOrNextAction()
        {
            using MadeObjects made = new();
            SfxCue cue = made.Track(SfxCue.Create(new SfxCueOptions()));
            StudioAudition audition = new(cue, null, new StudioTakes(cue));
            Assert.That(audition.Q<Button>("studio-play").enabledSelf, Is.False);
            Assert.That(audition.Q<Button>("studio-next").enabledSelf, Is.False);
            Assert.That(audition.Play() == null, Is.True);
            Assert.That(audition.NextIndex, Is.EqualTo(-1));
        }
    }
}
