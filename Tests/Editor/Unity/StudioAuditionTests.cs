namespace WallstopStudios.DxAudio.Tests.Editor
{
    using NUnit.Framework;
    using UnityEditor;
    using UnityEngine;
    using UnityEngine.UIElements;
    using WallstopStudios.DxAudio.Editor;

    public sealed class StudioAuditionTests
    {
        [Test]
        public void NextSkipsHolesAndWrapsWithoutAnImmediateRepeat()
        {
            using MadeObjects made = new();
            AudioClip first = made.Track(AudioClip.Create("First", 8000, 1, 8000, false));
            AudioClip second = made.Track(AudioClip.Create("Second", 8000, 1, 8000, false));
            SfxCue cue = made.Track(SfxCue.Create(new[] { null, new SfxVariant(first, 0.25f), new SfxVariant(null), new SfxVariant(second) }, volume: 0.5f));
            StudioTakes takes = new(cue);
            StudioAudition audition = new(cue, null, takes);
            try
            {
                Assert.That(takes.SelectedIndex, Is.EqualTo(1));
                Assert.That(audition.NextIndex, Is.EqualTo(3));
                AudioSource preview = audition.Play();
                Assert.That(preview != null, Is.True);
                Assert.That(preview.clip == first, Is.True);
                Assert.That(preview.volume, Is.EqualTo(0.5f));
                Assert.That(preview.time, Is.EqualTo(0.25f).Within(0.001f));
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
            SfxCue cue = made.Track(SfxCue.Create(new[] { new SfxVariant(clip) }));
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
            SfxCue cue = made.Track(SfxCue.Create(null));
            StudioAudition audition = new(cue, null, new StudioTakes(cue));
            Assert.That(audition.Q<Button>("studio-play").enabledSelf, Is.False);
            Assert.That(audition.Q<Button>("studio-next").enabledSelf, Is.False);
            Assert.That(audition.Play() == null, Is.True);
            Assert.That(audition.NextIndex, Is.EqualTo(-1));
        }
    }
}
