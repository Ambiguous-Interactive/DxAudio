namespace WallstopStudios.DxAudio.Tests.Editor
{
    using NUnit.Framework;
    using UnityEditor.UIElements;
    using UnityEngine;
    using UnityEngine.UIElements;
    using WallstopStudios.DxAudio.Editor;

    public sealed class StudioTests
    {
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
