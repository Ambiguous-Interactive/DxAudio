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

        [TestCase(false, false)]
        [TestCase(true, false)]
        [TestCase(false, true)]
        [TestCase(true, true)]
        public void FixOpensTheOtherCueAndAddingATakeClearsItsLibraryFinding(bool editLibrary, bool useApi)
        {
            using MadeObjects made = new();
            AudioClip clip = made.Track(AudioClip.Create("Step", 8000, 1, 8000, false));
            SfxCue good = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(clip) }) { Key = "Footstep" }));
            SfxCue empty = made.Track(SfxCue.Create(new SfxCueOptions { Key = "Slam" }));
            SfxLibrary library = made.Track(SfxLibrary.Create(new[] { good, empty }));
            StudioSelection selection = new() { Target = good, Library = library };
            DxAudioStudio studio = new(selection);
            Object[] assets = { library, good, empty };
            studio.Load(assets);
            if (editLibrary)
            {
                AssetDetailsTests.Press(studio, "Edit library");
                Assert.That(selection.Target == library, Is.True);
            }
            Assert.That(studio.Q<Label>("studio-problem-count").text, Does.Contain("1 problem"));
            Assert.That(studio.DisplayedFindings.Count, Is.EqualTo(1));
            Finding finding = studio.DisplayedFindings[0];
            Assert.That(finding.Asset, Is.SameAs(empty));
            if (useApi)
            {
                Assert.That(studio.TryRevealFinding(finding), Is.True);
            }
            else
            {
                AssetDetailsTests.Press(studio.Q("studio-problems"), "Fix");
            }
            Assert.That(selection.Target == empty, Is.True);
            Assert.That(selection.Library == library, Is.True);
            Assert.That(studio.Q<Foldout>("studio-fields").value, Is.True);
            using SerializedObject asset = new(empty);
            Assert.That(SfxCueEditor.AppendTakes(asset, new Object[] { clip }), Is.True);
            studio.RefreshProblems();
            Assert.That(studio.Q<Label>("studio-problem-count").text, Does.Contain("0 problems"));
            Assert.That(studio.Q(className: "dxa-error") == null, Is.True);
            Assert.That(studio.DisplayedFindings, Is.Empty);
            Assert.That(studio.TryRevealFinding(finding), Is.False);
        }

        [Test]
        public void FixingASharedCueClearsFindingsInTheFilteredOutLibrary()
        {
            using MadeObjects made = new();
            AudioClip clip = made.Track(AudioClip.Create("Door", 8000, 1, 8000, false));
            SfxCue empty = made.Track(SfxCue.Create(new SfxCueOptions { Key = "Slam" }));
            SfxLibrary inside = made.Track(SfxLibrary.Create(new[] { empty }));
            inside.name = "Inside";
            SfxLibrary outside = made.Track(SfxLibrary.Create(new[] { empty }));
            outside.name = "Outside";
            DxAudioStudio studio = new(new StudioSelection());
            studio.Load(new Object[] { inside, outside, empty });
            Assert.That(studio.Query(className: "dxa-error").ToList().Count, Is.EqualTo(2));
            studio.Search("Inside");
            Assert.That(studio.Query(className: "dxa-error").ToList().Count, Is.EqualTo(1));
            using SerializedObject asset = new(empty);
            Assert.That(SfxCueEditor.AppendTakes(asset, new Object[] { clip }), Is.True);
            studio.RefreshProblems();
            studio.Search(string.Empty);
            Assert.That(studio.Query<Button>(className: "dxa-studio-item").ToList().Count, Is.EqualTo(2));
            Assert.That(studio.Q(className: "dxa-error") == null, Is.True);
        }

        [Test]
        public void RenamingADuplicateRefreshesTheWarningOnTheOtherCue()
        {
            using MadeObjects made = new();
            AudioClip clip = made.Track(AudioClip.Create("Click", 8000, 1, 8000, false));
            SfxCue first = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(clip) }) { Key = "Click" }));
            SfxCue second = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(clip) }) { Key = "Click" }));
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
        public void TheMessageMarkerAndActionsStayTogetherAsSeverityChanges()
        {
            using MadeObjects made = new();
            SfxCue broken = made.Track(SfxCue.Create(new SfxCueOptions { Key = "Door" }));
            DxAudioStudio studio = new(new StudioSelection());
            studio.Load(new Object[] { broken });
            VisualElement panel = studio.Q("studio-problems");
            StudioAudition audition = studio.Q<StudioAudition>();
            Assert.That(audition != null, Is.True);
            foreach (
                (Severity severity, string role, HelpBoxMessageType icon) in new[]
                {
                    (Severity.Error, "dxa-critical", HelpBoxMessageType.Error),
                    (Severity.Warn, "dxa-warning", HelpBoxMessageType.Warning),
                    (Severity.Info, "dxa-notice", HelpBoxMessageType.Info),
                }
            )
            {
                DxAudioProblemSettings.instance.SetSeverity(Rule.NoPlayableTake, severity);
                studio.RefreshProblems();
                if (severity == Severity.Info)
                {
                    Assert.That(panel.Q(className: "dxa-finding") == null, Is.True);
                    AssetDetailsTests.Press(panel, "Show info (1)");
                }

                VisualElement card = panel.Q(className: "dxa-finding");
                Assert.That(card.ClassListContains(role), Is.True);
                Assert.That(card.Q<Image>(className: "dxa-marker").ClassListContains(role), Is.True);
                Assert.That(card.Q<HelpBox>().messageType, Is.EqualTo(icon));
                Assert.That(card.Q<HelpBox>().text, Does.Contain("DXA101"));
                Assert.That(card.Q<HelpBox>().Q<Label>().enableRichText, Is.False);
                Button fix = card.Q<Button>(className: "dxa-fix");
                Assert.That(fix.text, Is.EqualTo("Fix"));
                Assert.That(fix.parent.Q<Foldout>().text, Is.EqualTo("Silence"));
            }

            Assert.That(studio.ShowInfo, Is.True);
            Assert.That(studio.DisplayedFindings.Count, Is.EqualTo(1));
            Finding info = studio.DisplayedFindings[0];
            AssetDetailsTests.Press(panel, "Hide info");
            Assert.That(studio.ShowInfo, Is.False);
            Assert.That(studio.TryRevealFinding(info), Is.False);
            studio.ShowInfo = true;
            Assert.That(panel.Q(className: "dxa-finding") != null, Is.True);
            studio.ShowInfo = false;
            Assert.That(studio.DisplayedFindings, Is.Empty);
            Assert.That(panel.Q(className: "dxa-finding") == null, Is.True);
            Assert.That(studio.Q<StudioAudition>(), Is.SameAs(audition));
        }

        [Test]
        public void APersonalSilenceChangesTheCountButLeavesTheAssetAlone()
        {
            using MadeObjects made = new();
            SfxCue broken = made.Track(SfxCue.Create(new SfxCueOptions { Key = "Silent" }));
            DxAudioStudio studio = new(new StudioSelection());
            DxAudioProblemSettings.SetPersonalSilence(Rule.NoPlayableTake, true, notify: false);
            studio.Load(new Object[] { broken });
            VisualElement problems = studio.Q("studio-problems");
            Assert.That(problems.Query<Label>().Where(label => string.Equals(label.text, "1 silenced", System.StringComparison.Ordinal)).First() != null, Is.True);
            Assert.That(studio.ShowSilenced, Is.False);
            Assert.That(studio.DisplayedFindings, Is.Empty);
            AssetDetailsTests.Press(problems, "Show");
            Assert.That(studio.ShowSilenced, Is.True);
            Assert.That(studio.DisplayedFindings.Count, Is.EqualTo(1));
            Finding finding = studio.DisplayedFindings[0];
            Assert.That(problems.Q<HelpBox>().text, Does.Contain("personal silence"));
            studio.RefreshProblems();
            Assert.That(problems.Q<HelpBox>().text, Does.Contain("personal silence"));
            Assert.That(studio.Q<Label>("studio-problem-count").text, Is.EqualTo("0 problems"));
            AssetDetailsTests.Press(problems, "Hide");
            Assert.That(studio.ShowSilenced, Is.False);
            Assert.That(studio.TryRevealFinding(finding), Is.False);
            Assert.That(problems.Q<HelpBox>() == null, Is.True);
            studio.ShowSilenced = true;
            Assert.That(studio.DisplayedFindings[0], Is.EqualTo(finding));
            Assert.That(DxAudioProblemSettings.IsPersonalSilence(Rule.NoPlayableTake), Is.True);
            studio.Search("missing-asset");
            Assert.That(studio.DisplayedFindings, Is.Empty);
            Assert.That(studio.TryRevealFinding(finding), Is.False);
            Assert.That(broken.Variants.Count, Is.Zero);
        }
    }
}
