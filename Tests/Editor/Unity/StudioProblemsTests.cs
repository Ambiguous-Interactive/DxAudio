namespace WallstopStudios.DxAudio.Tests.Editor
{
    using NUnit.Framework;
    using UnityEditor;
    using UnityEngine;
    using UnityEngine.UIElements;
    using WallstopStudios.DxAudio.Editor;
    using static WallstopStudios.DxAudio.Editor.DxAudioValidation;

    public sealed class StudioProblemsTests
    {
        private Severity _previous;
        private bool _hidden;
        private Severity _duplicate;
        private bool _keyHidden;

        [SetUp]
        public void SetUp()
        {
            _duplicate = DxAudioProblemSettings.instance.SeverityFor(Rule.DuplicateKey);
            _keyHidden = DxAudioProblemSettings.IsPersonalSilence(Rule.DuplicateKey);
            DxAudioProblemSettings.instance.SetSeverity(Rule.DuplicateKey, Severity.Warn);
            DxAudioProblemSettings.SetPersonalSilence(Rule.DuplicateKey, false, notify: false);
            _previous = DxAudioProblemSettings.instance.SeverityFor(Rule.NoPlayableTake);
            _hidden = DxAudioProblemSettings.IsPersonalSilence(Rule.NoPlayableTake);
            DxAudioProblemSettings.instance.SetSeverity(Rule.NoPlayableTake, Severity.Error);
            DxAudioProblemSettings.SetPersonalSilence(Rule.NoPlayableTake, false, notify: false);
        }

        [TearDown]
        public void TearDown()
        {
            DxAudioProblemSettings.instance.SetSeverity(Rule.DuplicateKey, _duplicate);
            DxAudioProblemSettings.SetPersonalSilence(Rule.DuplicateKey, _keyHidden, notify: false);
            DxAudioProblemSettings.instance.SetSeverity(Rule.NoPlayableTake, _previous);
            DxAudioProblemSettings.SetPersonalSilence(Rule.NoPlayableTake, _hidden, notify: false);
        }

        [Test]
        public void FixOpensTheOtherCueAndAddingATakeClearsItsLibraryFinding()
        {
            using MadeObjects made = new();
            AudioClip clip = made.Track(AudioClip.Create("Step", 8000, 1, 8000, false));
            SfxCue good = made.Track(SfxCue.Create(new[] { new SfxVariant(clip) }, "Footstep"));
            SfxCue empty = made.Track(SfxCue.Create(null, "Slam"));
            SfxLibrary library = made.Track(SfxLibrary.Create(new[] { good, empty }));
            StudioSelection selection = new() { Target = good, Library = library };
            DxAudioStudio studio = new(selection);
            Object[] assets = { library, good, empty };
            studio.Load(assets);

            Assert.That(studio.Q<Label>("studio-problem-count").text, Does.Contain("1 problem"));
            VisualElement problems = studio.Q("studio-problems");
            AssetDetailsTests.Press(problems, "Fix");
            Assert.That(selection.Target == empty, Is.True);
            Assert.That(selection.Library == library, Is.True);
            Assert.That(studio.Q<Foldout>("studio-fields").value, Is.True);
            using SerializedObject asset = new(empty);
            Assert.That(SfxCueEditor.AppendTakes(asset, new Object[] { clip }), Is.True);
            studio.RefreshProblems();
            Assert.That(studio.Q<Label>("studio-problem-count").text, Does.Contain("0 problems"));
            Assert.That(studio.Q(className: "dxa-error") == null, Is.True);
        }

        [Test]
        public void RenamingADuplicateRefreshesTheWarningOnTheOtherCue()
        {
            using MadeObjects made = new();
            AudioClip clip = made.Track(AudioClip.Create("Click", 8000, 1, 8000, false));
            SfxCue first = made.Track(SfxCue.Create(new[] { new SfxVariant(clip) }, "Click"));
            SfxCue second = made.Track(SfxCue.Create(new[] { new SfxVariant(clip) }, "Click"));
            SfxLibrary library = made.Track(SfxLibrary.Create(new[] { first, second }));
            DxAudioStudio studio = new(new StudioSelection());
            studio.Load(new Object[] { library, first, second });
            Assert.That(studio.Q(className: "dxa-warn") != null, Is.True);
            using SerializedObject edit = new(first);
            edit.FindProperty("_key").stringValue = "Tap";
            edit.ApplyModifiedProperties();
            studio.RefreshProblems();
            Assert.That(studio.Q(className: "dxa-warn") == null, Is.True);
            Assert.That(studio.Q<Label>("studio-title").text, Is.EqualTo("Tap"));
        }

        [Test]
        public void APersonalSilenceChangesTheCountButLeavesTheAssetAlone()
        {
            using MadeObjects made = new();
            SfxCue broken = made.Track(SfxCue.Create(null, "Silent"));
            DxAudioStudio studio = new(new StudioSelection());
            DxAudioProblemSettings.SetPersonalSilence(Rule.NoPlayableTake, true, notify: false);
            studio.Load(new Object[] { broken });
            VisualElement problems = studio.Q("studio-problems");
            Assert.That(problems.Query<Label>().Where(label => string.Equals(label.text, "1 silenced", System.StringComparison.Ordinal)).First() != null, Is.True);
            AssetDetailsTests.Press(problems, "Show");
            Assert.That(problems.Q<HelpBox>().text, Does.Contain("personal silence"));
            Assert.That(broken.Variants.Count, Is.Zero);
        }
    }
}
