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
    using static WallstopStudios.DxAudio.Editor.DxAudioValidation;

    public sealed class AuthoringTests
    {
        /// <summary>Whether <paramref name="parts" /> appear in <paramref name="text" /> in the order given, each once.</summary>
        private static bool Order(string text, params string[] parts)
        {
            int from = 0;
            foreach (string part in parts)
            {
                int at = text.IndexOf(part, from, System.StringComparison.Ordinal);
                if (at < 0)
                {
                    return false;
                }

                from = at + part.Length;
            }

            return true;
        }

        private static void AssertRules(IReadOnlyList<Finding> findings, params Rule[] expected)
        {
            List<Rule> actual = new();
            foreach (Finding finding in findings)
            {
                actual.Add(finding.Rule);
            }

            Assert.That(actual, Is.EqualTo(expected));
        }

        private static List<string> Labels(VisualElement view)
        {
            List<string> texts = new();
            foreach (Label label in view.Query<Label>().ToList())
            {
                texts.Add(label.text);
            }

            return texts;
        }

        private static string Joined(List<string> findings)
        {
            return string.Join(" | ", findings);
        }

        private static SfxVariant Variant(MadeObjects made)
        {
            return new SfxVariant(Clip(made));
        }

        private static AudioClip Clip(MadeObjects made, float seconds = 0.5f)
        {
            const int Frequency = 8_000;
            int samples = Mathf.Max(1, (int)(seconds * Frequency));
            return made.Track(AudioClip.Create("test clip", samples, 1, Frequency, stream: false));
        }

        [Test]
        public void GraphAndDrawnEqAttachTheSameImportedTheme()
        {
            using MadeObjects made = new();
            DspGraphAsset graph = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[] { new DspGraphNode("Input", null) },
                        InputNode = "Input",
                        OutputNode = "Input",
                    }
                )
            );
            DspChainAsset chain = made.Track(DspChainAsset.Create(new()));
            DspGraphCanvas canvas = new(graph, new DspGraphEdits(graph), new DspAuditionPanel(null, null), null, null, null, null);
            DspEqCurveAuthoring equalizer = new(chain);

            Assert.That(canvas.styleSheets.count, Is.EqualTo(1));
            StyleSheet theme = canvas.styleSheets[0];
            Assert.That(theme != null, Is.True);
            Assert.That(AssetDatabase.GetAssetPath(theme), Does.EndWith("/Editor/DxAudio.uss"));
            Assert.That(equalizer.styleSheets.Contains(theme), Is.True);
            Assert.That(canvas.ClassListContains("dxaudio--light"), Is.EqualTo(!EditorGUIUtility.isProSkin));
            Assert.That(equalizer.ClassListContains("dxaudio--light"), Is.EqualTo(!EditorGUIUtility.isProSkin));
        }

        [Test]
        public void AModuleProblemBadgeLeavesItsKnobControlsInPlace()
        {
            using MadeObjects made = new();
            DspGraphAsset module = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[] { new DspGraphNode("Filter", null) },
                        InputNode = "Filter",
                        OutputNode = "Filter",
                        ExposedKnobs = new[] { new DspExposedKnob("Cutoff", new("Filter", "0.frequencyHz"), 440f, 100f, 800f) },
                    }
                )
            );
            DspGraphAsset graph = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[] { DspGraphNode.ForModule("Voice", module) },
                        InputNode = "Voice",
                        OutputNode = "Voice",
                    }
                )
            );
            DspGraphCanvas canvas = new(graph, new DspGraphEdits(graph), new DspAuditionPanel(null, null), null, null, null, null);
            VisualElement card = canvas.Q<VisualElement>(className: "dxaudio-graph-card");
            FloatField knob = card.Q<FloatField>();

            Assert.That(knob != null, Is.True);
            canvas.MarkProblem(0, Severity.Warn);
            Image warning = card.Q<Image>();
            Assert.That(warning != null, Is.True);
            Assert.That(warning.ClassListContains("dxa-warning"), Is.True);
            Assert.That(warning.pickingMode, Is.EqualTo(PickingMode.Ignore));
            Assert.That(card.Q<FloatField>(), Is.SameAs(knob));

            canvas.MarkProblem(0, Severity.Error);
            Assert.That(card.Q<FloatField>(), Is.SameAs(knob));
            Assert.That(warning.parent == null, Is.True);
            Assert.That(card.Q<Image>(className: "dxa-critical") != null, Is.True);
            canvas.MarkProblem(0, Severity.Info);
            Assert.That(card.Q<Image>(className: "dxa-critical") != null, Is.True);
            Assert.That(card.Query<Image>(className: "dxa-marker").ToList(), Has.Count.EqualTo(1));
        }

        [Test]
        public void AnSfxLibraryCheckNamesEveryCueThePlayersCannotReach()
        {
            using MadeObjects made = new();
            SfxCue step = made.Track(SfxCue.Create(new SfxCueOptions(new[] { Variant(made) }) { Key = "step" }));
            SfxCue repeated = made.Track(SfxCue.Create(new SfxCueOptions(new[] { Variant(made) }) { Key = "step" }));
            SfxCue silent = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(new()) }) { Key = "silent" }));
            SfxCue anonymous = made.Track(SfxCue.Create(new SfxCueOptions(new[] { Variant(made) }) { Key = "  " }));
            SfxLibrary library = made.Track(SfxLibrary.Create(new(step, repeated, silent, anonymous, null)));

            List<string> findings = DxAudioValidation.Validate(library);
            string messages = Joined(findings);

            AssertRules(DxAudioValidation.Find(library), Rule.DuplicateKey, Rule.NoPlayableTake, Rule.NoLookup, Rule.EmptyLibrarySlot);
            Assert.That(findings, Has.Count.EqualTo(4));
            Assert.That(messages, Does.Contain("shares the key 'step'"));
            Assert.That(messages, Does.Contain("has no playable take"));
            Assert.That(messages, Does.Contain("has no key"));
            Assert.That(messages, Does.Contain("Slot 5 is empty"));
        }

        [Test]
        public void AnSfxLibraryCheckFollowsTheRuntimePastASilentDuplicateKey()
        {
            using MadeObjects made = new();
            SfxCue silent = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(new()) }) { Key = "step" }));
            SfxCue step = made.Track(SfxCue.Create(new SfxCueOptions(new[] { Variant(made) }) { Key = "step" }));
            SfxLibrary library = made.Track(SfxLibrary.Create(new(silent, step)));

            List<string> findings = DxAudioValidation.Validate(library);

            Assert.That(Joined(findings), Does.Not.Contain("shares the key"));
            Assert.That(findings, Has.Count.EqualTo(1), "only the silent cue is a problem");
        }

        [Test]
        public void AnSfxLibraryCheckPassesALibraryEveryCueCanAnswer()
        {
            using MadeObjects made = new();
            SfxCue step = made.Track(SfxCue.Create(new SfxCueOptions(new[] { Variant(made) }) { Key = "step" }));
            SfxLibrary library = made.Track(SfxLibrary.Create(new(step)));

            Assert.That(DxAudioValidation.Validate(library), Is.Empty);
        }

        [Test]
        public void AMusicLibraryCheckNamesEveryTrackNoContextReaches()
        {
            using MadeObjects made = new();
            MusicTrack town = made.Track(MusicTrack.Create(new MusicTrackOptions(Clip(made)) { Context = "town" }));
            MusicTrack alsoTown = made.Track(MusicTrack.Create(new MusicTrackOptions(Clip(made)) { Context = "town" }));
            MusicTrack nowhere = made.Track(MusicTrack.Create(new MusicTrackOptions(Clip(made))));
            MusicTrack silent = made.Track(MusicTrack.Create(new MusicTrackOptions(null) { Context = "cave" }));
            MusicLibrary library = made.Track(MusicLibrary.Create(new(town, alsoTown, nowhere, silent, null)));

            List<string> findings = DxAudioValidation.Validate(library);
            string messages = Joined(findings);

            AssertRules(DxAudioValidation.Find(library), Rule.DuplicateContext, Rule.NoLookup, Rule.NoTrackClip, Rule.EmptyLibrarySlot);
            Assert.That(findings, Has.Count.EqualTo(4));
            Assert.That(messages, Does.Contain("shares the context 'town'"));
            Assert.That(messages, Does.Contain("names no context"));
            Assert.That(messages, Does.Contain("has no clip"));
            Assert.That(messages, Does.Contain("Slot 5 is empty"));
        }

        [Test]
        public void AMusicLibraryCheckFollowsTheRuntimePastASilentDuplicateContext()
        {
            using MadeObjects made = new();
            MusicTrack silent = made.Track(MusicTrack.Create(new MusicTrackOptions(null) { Context = "town" }));
            MusicTrack town = made.Track(MusicTrack.Create(new MusicTrackOptions(Clip(made)) { Context = "town" }));
            MusicLibrary library = made.Track(MusicLibrary.Create(new(silent, town)));

            List<string> findings = DxAudioValidation.Validate(library);

            Assert.That(Joined(findings), Does.Not.Contain("shares the context"));
            Assert.That(findings, Has.Count.EqualTo(1), "only the track with no clip is a problem");
        }

        [Test]
        public void AMusicLibraryCheckPassesALibraryEveryContextReaches()
        {
            using MadeObjects made = new();
            MusicTrack town = made.Track(MusicTrack.Create(new MusicTrackOptions(Clip(made)) { Context = "town" }));
            MusicLibrary library = made.Track(MusicLibrary.Create(new(town)));

            Assert.That(DxAudioValidation.Validate(library), Is.Empty);
        }

        [Test]
        public void AMusicLibraryCheckReportsAClipThatIgnoresTheTrackLoadType()
        {
            using MadeObjects made = new();
            MusicTrack boss = made.Track(MusicTrack.Create(new MusicTrackOptions(Clip(made, 40f)) { Context = "boss" }));
            MusicLibrary library = made.Track(MusicLibrary.Create(new(boss)));

            List<string> findings = DxAudioValidation.Validate(library);
            string messages = Joined(findings);

            Assert.That(findings, Has.Count.EqualTo(1));
            Assert.That(messages, Does.Contain("asks for a Streaming clip"));
            Assert.That(messages, Does.Contain("imported as DecompressOnLoad"));
            AssertRules(DxAudioValidation.Find(library), Rule.ClipLoadType);
        }

        [Test]
        public void AMusicTrackResolvesAutoFromTheClipLength()
        {
            using MadeObjects made = new();
            AudioClip fortySeconds = Clip(made, 40f);
            MusicTrack longTrack = made.Track(MusicTrack.Create(new MusicTrackOptions(fortySeconds)));
            MusicTrack shortTrack = made.Track(MusicTrack.Create(new MusicTrackOptions(Clip(made, 20f))));
            MusicTrack forced = made.Track(MusicTrack.Create(new MusicTrackOptions(fortySeconds) { ClipLoadType = MusicClipLoadType.DecompressOnLoad }));

            Assert.That(longTrack.ResolvedClipLoadType, Is.EqualTo(MusicClipLoadType.Streaming));
            Assert.That(shortTrack.ResolvedClipLoadType, Is.EqualTo(MusicClipLoadType.DecompressOnLoad));
            Assert.That(forced.ResolvedClipLoadType, Is.EqualTo(MusicClipLoadType.DecompressOnLoad), "explicit wins");
            Assert.That(MusicClipImport.Matches(forced), Is.True, "the clip holds the asked-for type");
            Assert.That(MusicClipImport.Matches(longTrack), Is.False, "a decompressed clip does not follow a track that wants streaming");
        }

        [Test]
        public void ApplyingALoadTypeWritesTheClipImportSettings()
        {
            const string SourceGuid = "5081b21fa3e1420dbfaac900a77b4b24";
            string source = AssetDatabase.GUIDToAssetPath(SourceGuid);
            string projectRoot = System.IO.Path.GetDirectoryName(Application.dataPath);

            using MadeObjects made = new();
            // A name collision makes Unity create a suffixed folder, so the returned GUID is the folder this test owns.
            string folder = AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder("Assets", "DxAudioLoadTypeTest"));
            string destination = folder + "/TestTone.wav";
            try
            {
                Assert.That(source.Length, Is.Not.Zero, "the fixture clip is missing");
                // A copy gets its own GUID, so changing its importer cannot touch the committed fixture.
                System.IO.File.Copy(System.IO.Path.Combine(projectRoot, source), System.IO.Path.Combine(projectRoot, destination), overwrite: true);
                AssetDatabase.ImportAsset(destination, ImportAssetOptions.ForceUpdate);

                AudioClip clip = AssetDatabase.LoadAssetAtPath<AudioClip>(destination);
                Assert.That(MusicClipImport.TryApply(clip, MusicClipLoadType.Streaming), Is.True);
                AudioClip streamed = AssetDatabase.LoadAssetAtPath<AudioClip>(destination);
                Assert.That(MusicClipImport.TryGetAppliedLoadType(streamed, out MusicClipLoadType applied), Is.True);
                Assert.That(applied, Is.EqualTo(MusicClipLoadType.Streaming), "the importer took the write");
                Assert.That(MusicClipImport.Matches(made.Track(MusicTrack.Create(new MusicTrackOptions(streamed) { ClipLoadType = MusicClipLoadType.Streaming }))), Is.True);

                Assert.That(MusicClipImport.TryApply(streamed, MusicClipLoadType.Auto), Is.False, "Auto names no concrete type");
                AudioClip generated = made.Track(AudioClip.Create("generated", 800, 1, 8_000, false));
                Assert.That(MusicClipImport.TryApply(generated, MusicClipLoadType.Streaming), Is.False, "a generated clip has no importer");
            }
            finally
            {
                AssetDatabase.DeleteAsset(folder);
            }
        }

        [Test]
        public void StoredMusicDurationsLeaveFiniteValuesAlone()
        {
            using MadeObjects made = new();
            MusicLibrary library = made.Track(MusicLibrary.Create(new() { FadeInSeconds = 1f, FadeOutSeconds = 2f }));
            MusicDuck duck = made.Track(
                MusicDuck.Create(
                    new(MusicDuckHolders.One)
                    {
                        VolumeScale = 0.5f,
                        ApplySeconds = 3f,
                        ReleaseSeconds = 4f,
                    }
                )
            );
            using SerializedObject storedLibrary = new(library);
            storedLibrary.FindProperty("_fadeOutSeconds").floatValue = float.NaN;
            _ = storedLibrary.ApplyModifiedPropertiesWithoutUndo();
            using SerializedObject storedDuck = new(duck);
            storedDuck.FindProperty("_applySeconds").floatValue = float.NaN;
            _ = storedDuck.ApplyModifiedPropertiesWithoutUndo();
            library.OnAfterDeserialize();
            duck.OnAfterDeserialize();

            Assert.That(library.FadeInSeconds, Is.EqualTo(1f));
            Assert.That(library.FadeOutSeconds, Is.Zero);
            Assert.That(duck.ApplySeconds, Is.Zero);
            Assert.That(duck.ReleaseSeconds, Is.EqualTo(4f));
        }

        [Test]
        public void AnEaseStoredBeforeTheSentinelKeepsItsCurve()
        {
            using MadeObjects made = new();
            MusicLibrary library = made.Track(MusicLibrary.Create(new()));
            MusicDuck duck = made.Track(MusicDuck.Create(new(MusicDuckHolders.One) { VolumeScale = 0.5f }));

            // A 0.3.0 asset stored InOutSine as 6 and carried no version field.
            SerializedObject storedLibrary = new(library);
            storedLibrary.FindProperty("_fadeInEase").enumValueIndex = 6;
            storedLibrary.FindProperty("_fadeOutEase").enumValueIndex = 0;
            storedLibrary.FindProperty("_easeVersion").intValue = 0;
            storedLibrary.ApplyModifiedPropertiesWithoutUndo();

            SerializedObject storedDuck = new(duck);
            storedDuck.FindProperty("_applyEase").enumValueIndex = 0;
            storedDuck.FindProperty("_releaseEase").enumValueIndex = 6;
            storedDuck.FindProperty("_easeVersion").intValue = 0;
            storedDuck.ApplyModifiedPropertiesWithoutUndo();

            library.OnAfterDeserialize();
            duck.OnAfterDeserialize();

            Assert.That(library.FadeInEase, Is.EqualTo(MusicEase.InOutSine), "the stored 6 is still InOutSine");
            Assert.That(library.FadeOutEase, Is.EqualTo(MusicEase.Linear), "the stored 0 is still Linear");
            Assert.That(duck.ApplyEase, Is.EqualTo(MusicEase.Linear), "the stored 0 is still Linear");
            Assert.That(duck.ReleaseEase, Is.EqualTo(MusicEase.InOutSine), "the stored 6 is still InOutSine");
        }

        [Test]
        public void ACueCheckExplainsWhichLoopUsesTheTakeOffset()
        {
            using MadeObjects made = new();
            SfxVariant variant = new(new(Clip(made)) { StartTimeSeconds = 0.2f });
            SfxCue loop = made.Track(SfxCue.Create(new SfxCueOptions(new[] { variant }) { Loop = true }));
            SfxCue oneShot = made.Track(SfxCue.Create(new SfxCueOptions(new[] { variant })));

            AssertRules(DxAudioValidation.Find(loop), Rule.LoopOffset);
            string message = Joined(DxAudioValidation.Validate(loop));
            Assert.That(message, Does.Contain(nameof(SfxPlayer.TryPlayLooping)));
            Assert.That(message, Does.Contain(nameof(SfxPlayer.TryPlayDrivenLoop)));
            Assert.That(DxAudioValidation.Validate(oneShot), Is.Empty);
        }

        [Test]
        public void ACueCheckWarnsWhenItFollowsItsOwnTakeNumber()
        {
            using MadeObjects made = new();
            SfxCue cue = made.Track(SfxCue.Create(new SfxCueOptions(new[] { Variant(made) }) { Key = "step" }));
            SerializedObject serialized = new(cue);
            serialized.FindProperty("_followsTakeOf").objectReferenceValue = cue;
            serialized.ApplyModifiedPropertiesWithoutUndo();

            List<string> findings = DxAudioValidation.Validate(cue);

            Assert.That(findings, Has.Count.EqualTo(1));
            Assert.That(Joined(findings), Does.Contain("follows its own take number"));
            AssertRules(DxAudioValidation.Find(cue), Rule.SelfFollow);
        }

        [Test]
        public void ADuckPreviewComposesTheMostRestrictiveOfEveryHeldDuck()
        {
            using MadeObjects made = new();
            MusicDuck first = made.Track(MusicDuck.Create(new(MusicDuckHolders.One) { VolumeScale = 0.5f }));
            MusicDuck permissive = made.Track(MusicDuck.Create(new(MusicDuckHolders.One) { VolumeScale = 1f }));
            MusicDuck filtered = made.Track(
                MusicDuck.Create(
                    new(MusicDuckHolders.Many)
                    {
                        VolumeScale = 0.8f,
                        LowPassCutoffHz = 4_000f,
                        HighPassCutoffHz = 300f,
                    }
                )
            );
            MusicDuck quietest = made.Track(MusicDuck.Create(new(MusicDuckHolders.One) { VolumeScale = 0.4f }));

            MusicAttenuation composed = MusicDuckEditor.Compose(first, new[] { permissive, filtered, quietest, null, first });

            Assert.That(composed.volumeScale, Is.EqualTo(0.4f).Within(0.0001f));
            Assert.That(composed.lowPassCutoffHz, Is.EqualTo(4_000f).Within(0.5f));
            Assert.That(composed.highPassCutoffHz, Is.EqualTo(300f).Within(0.5f));
            Assert.That(MusicDuckEditor.Compose(null, null).Equals(MusicAttenuation.Unattenuated), Is.True);
        }

        [Test]
        public void ACueInspectorOffersOneAuditionForEachTake()
        {
            using MadeObjects made = new();
            SfxCue cue = made.Track(SfxCue.Create(new SfxCueOptions(new[] { Variant(made), Variant(made) }) { Key = "step" }));
            SfxCue empty = made.Track(SfxCue.Create(new SfxCueOptions(new SfxVariant[0])));

            List<Button> auditions = SfxCueEditor.BuildTakes(cue).Query<Button>("DxAudioAudition").ToList();

            Assert.That(auditions, Has.Count.EqualTo(2));
            Assert.That(auditions[0].text, Is.EqualTo("Audition"));
            Assert.That(SfxCueEditor.BuildTakes(empty).Q<Label>().text, Is.EqualTo("No takes yet. Add one above."));
        }

        [Test]
        public void AuditioningATakePlaysItFromTheCuesStart()
        {
            using MadeObjects made = new();
            SfxVariant variant = new(new(Clip(made, 1f)) { StartTimeSeconds = 0.25f });
            SfxCue cue = made.Track(SfxCue.Create(new SfxCueOptions(new[] { variant })));

            Playhead started = Playhead.Mark();
            AudioSource source = SfxAudition.Play(cue, variant);
            try
            {
                Assert.That(source != null, Is.True);
                Assert.That(source.isPlaying, Is.True, "the preview starts");
                Assert.That(source.clip == variant.Clip, Is.True, "the preview plays the take's clip");
                Assert.That(source.loop, Is.False);
                Assert.That(source.volume, Is.EqualTo(cue.Volume).Within(0.0001f));
                started.AssertFromSeconds(source, cue.PlaybackStartSecondsFor(variant));

                SfxAudition.Stop();
                Assert.That(source.isPlaying, Is.False);
            }
            finally
            {
                SfxAudition.DestroyPreview();
            }

            Assert.That(SfxAudition.Play(cue, new SfxVariant(new())) == null, Is.True, "a take with no clip has nothing to audition");
        }

        [Test]
        public void ADuckInspectorShowsWhatItsPreviewSetComposesTo()
        {
            using MadeObjects made = new();
            MusicDuck first = made.Track(MusicDuck.Create(new(MusicDuckHolders.One) { VolumeScale = 0.5f }));
            MusicDuck quietest = made.Track(MusicDuck.Create(new(MusicDuckHolders.One) { VolumeScale = 0.4f }));
            List<MusicDuck> preview = new() { first, quietest };

            VisualElement view = MusicDuckEditor.BuildComposedPreview(first, preview);
            Label composed = view.Q<Label>("DxAudioComposed");

            Assert.That(composed != null, Is.True);
            Assert.That(composed.text, Does.Contain("volume x0.4"), "the most restrictive volume wins");
            Assert.That(view.Query<ObjectField>().ToList(), Has.Count.EqualTo(2), "one row per held duck");
        }

        [Test]
        public void ChainMeterReadsBothPassesAndKeepsEmptySlots()
        {
            using MadeObjects made = new();
            SfxVariant variant = new(Clip(made, 2f));
            SfxCue cue = made.Track(SfxCue.Create(new SfxCueOptions(new[] { variant })));
            AudioSource source = SfxAudition.Play(cue, variant);
            try
            {
                Assert.That(source != null, Is.True);
                source.Stop();
                AudioFilterHost host = source.gameObject.AddComponent<AudioFilterHost>();
                MeterStage first = made.Track(ScriptableObject.CreateInstance<MeterStage>());
                MeterStage last = made.Track(ScriptableObject.CreateInstance<MeterStage>());
                DspChainAsset chain = made.Track(DspChainAsset.Create(new(first, null, last)));

                // Use fixed readings so a real audio callback cannot change them between assertions.
                first.reading = -2f;
                last.reading = -9f;
                host.Chain = chain;
                first.reading = -5f;
                last.reading = -11f;
                host.PlayChain = chain;
                first.reading = -7f;
                last.reading = -3f;
                host.BusChain = chain;

                AudioFilterHost[] hosts = { null, host };
                float[] readings = { 1f, 1f, 1f, 1f };
                source.Play();
                Assert.That(source.isPlaying, Is.True);
                Assert.That(DspChainMeter.TryRead(chain, hosts, null, new float[2]), Is.False);
                Assert.That(DspChainMeter.TryRead(chain, hosts, null, readings), Is.True);
                Assert.That(readings[0], Is.EqualTo(-7f));
                Assert.That(readings[1], Is.Zero);
                Assert.That(readings[2], Is.EqualTo(-11f));
                Assert.That(readings[3], Is.EqualTo(1f));
                source.Stop();
                Assert.That(DspChainMeter.TryRead(chain, hosts, null, readings), Is.False);
            }
            finally
            {
                SfxAudition.DestroyPreview();
            }
        }

        [Test]
        public void ChainMeterSkipsReorderedStagesUntilTheyMatchAgain()
        {
            using MadeObjects made = new();
            DspNoiseGateAsset gate = made.Track(
                DspNoiseGateAsset.Create(
                    new DspNoiseGateOptions
                    {
                        ThresholdDecibels = -6f,
                        AttackSeconds = 0f,
                        ReleaseSeconds = 0f,
                    }
                )
            );
            DspLimiterAsset limiter = made.Track(DspLimiterAsset.Create(new DspLimiterOptions { CeilingDecibels = -18f, LookaheadSeconds = 0f }));
            DspChainAsset chain = made.Track(DspChainAsset.Create(new(gate, limiter)));
            AudioMixBus bus = made.Track(new GameObject("Meter bus")).AddComponent<AudioMixBus>();
            bus.Chain = chain;
            AudioMixBus[] buses = { bus };
            float[] readings = new float[2];
            const int Frames = 128;
            float[] block = new float[Frames];
            for (int frame = 0; frame < Frames; ++frame)
            {
                block[frame] = 1f;
            }

            bus.ProcessBuffer(block, 1);
            Assert.That(DspChainMeter.TryRead(chain, null, buses, readings), Is.True);
            Assert.That(readings[0], Is.Zero);
            Assert.That(readings[1], Is.LessThan(-17f));

            SerializedObject serialized = new(chain);
            SerializedProperty effects = serialized.FindProperty("_effects");
            _ = effects.MoveArrayElement(0, 1);
            _ = serialized.ApplyModifiedPropertiesWithoutUndo();
            Assert.That(DspChainMeter.TryRead(chain, null, buses, readings), Is.False);

            _ = effects.MoveArrayElement(1, 0);
            _ = serialized.ApplyModifiedPropertiesWithoutUndo();
            Assert.That(DspChainMeter.TryRead(chain, null, buses, readings), Is.True);
            Assert.That(readings[1], Is.LessThan(-17f));
            DspChain live = bus.LiveChain;
            Assert.That(live.Remove(live[0]), Is.True);
            live.Add(gate.CreateEffect());
            Assert.That(DspChainMeter.TryRead(chain, null, buses, readings), Is.False);
            bus.OnAudioConfigurationChanged(deviceChanged: true);
            Assert.That(DspChainMeter.TryRead(chain, null, buses, readings), Is.True);
            bus.enabled = false;
            Assert.That(DspChainMeter.TryRead(chain, null, buses, readings), Is.False);
        }

        [Test]
        public void TheMixBusInspectorWarnsWhenASourceTakesTheListenerCallback()
        {
            using MadeObjects made = new();
            GameObject rig = made.Track(new GameObject("Listener"));
            rig.SetActive(false);
            rig.AddComponent<AudioListener>();
            rig.AddComponent<AudioSource>();
            AudioMixBus bus = rig.AddComponent<AudioMixBus>();
            UnityEditor.Editor editor = made.Track(UnityEditor.Editor.CreateEditor(bus, typeof(AudioMixBusEditor)));
            HelpBox warning = editor.CreateInspectorGUI().Q<HelpBox>();
            Assert.That(warning != null, Is.True);
            Assert.That(warning.text, Does.Contain("Move the AudioSource"));
            Assert.That(warning.text, Does.Contain("only that source"));
        }

        [Test]
        public void AMusicTrackInspectorOffersTheLoadTypeWrite()
        {
            const string FixtureGuid = "5081b21fa3e1420dbfaac900a77b4b24";
            AudioClip fixture = AssetDatabase.LoadAssetAtPath<AudioClip>(AssetDatabase.GUIDToAssetPath(FixtureGuid));
            Assert.That(fixture != null, Is.True, "the fixture clip is missing");

            using MadeObjects made = new();
            MusicTrack mismatch = made.Track(MusicTrack.Create(new MusicTrackOptions(fixture) { Context = "boss", ClipLoadType = MusicClipLoadType.Streaming }));
            MusicTrack matched = made.Track(MusicTrack.Create(new MusicTrackOptions(Clip(made, 20f)) { Context = "town" }));

            UnityEditor.Editor mismatchEditor = null;
            UnityEditor.Editor matchedEditor = null;
            try
            {
                mismatchEditor = UnityEditor.Editor.CreateEditor(mismatch, typeof(MusicTrackEditor));
                matchedEditor = UnityEditor.Editor.CreateEditor(matched, typeof(MusicTrackEditor));
                VisualElement view = mismatchEditor.CreateInspectorGUI();
                VisualElement settled = matchedEditor.CreateInspectorGUI();
                Button apply = view.Q<Button>("DxAudioApplyClipImport");

                Assert.That(view.Q<Label>("DxAudioClipImportStatus").text, Does.Contain("the track asks for Streaming"));
                Assert.That(apply != null, Is.True);
                Assert.That(apply.text, Does.Contain("Streaming"));
                Assert.That(settled.Q<Button>("DxAudioApplyClipImport") == null, Is.True, "a clip that follows its track needs no write");
            }
            finally
            {
                if (mismatchEditor != null)
                {
                    Object.DestroyImmediate(mismatchEditor);
                }

                if (matchedEditor != null)
                {
                    Object.DestroyImmediate(matchedEditor);
                }
            }
        }

        [Test]
        public void AMusicTrackInspectorShowsIntroPreviewAndIntroImportStatus()
        {
            const string FixtureGuid = "5081b21fa3e1420dbfaac900a77b4b24";
            AudioClip fixture = AssetDatabase.LoadAssetAtPath<AudioClip>(AssetDatabase.GUIDToAssetPath(FixtureGuid));
            Assert.That(fixture != null, Is.True, "the fixture clip is missing");

            using MadeObjects made = new();
            AudioClip loopClip = Clip(made, 20f);
            MusicTrack withIntro = made.Track(
                MusicTrack.Create(
                    new MusicTrackOptions(loopClip)
                    {
                        IntroClip = fixture,
                        Context = "boss",
                        ClipLoadType = MusicClipLoadType.Streaming,
                    }
                )
            );
            UnityEditor.Editor editor = null;
            try
            {
                editor = UnityEditor.Editor.CreateEditor(withIntro, typeof(MusicTrackEditor));
                VisualElement view = editor.CreateInspectorGUI();
                Label introStatus = view.Q<Label>("DxAudioIntroClipImportStatus");
                Button applyIntro = view.Q<Button>("DxAudioApplyIntroClipImport");

                Assert.That(introStatus != null, Is.True);
                Assert.That(introStatus.text, Does.Contain("intro clip"));
                Assert.That(introStatus.text, Does.Contain("the track asks for Streaming"));
                Assert.That(applyIntro != null, Is.True);
                Assert.That(applyIntro.text, Does.Contain("Apply Streaming to the intro clip"));
                Assert.That(MusicClipImport.Matches(withIntro), Is.False);
                Assert.That(DxAudioValidation.FindAsset(withIntro), Has.Count.EqualTo(1));
            }
            finally
            {
                if (editor != null)
                {
                    Object.DestroyImmediate(editor);
                }
            }

            // SfxAudition.Play(MusicTrack) auditions IntroClip when StartTimeSeconds is inside it, and Clip when past it.
            AudioClip intro = Clip(made, 2f);
            AudioClip body = Clip(made, 4f);
            MusicTrack inIntro = made.Track(MusicTrack.Create(new MusicTrackOptions(body) { IntroClip = intro, StartTimeSeconds = 0.5f }));
            MusicTrack pastIntro = made.Track(MusicTrack.Create(new MusicTrackOptions(body) { IntroClip = intro, StartTimeSeconds = 3f }));
            try
            {
                AudioSource first = SfxAudition.Play(inIntro);
                Assert.That(first != null, Is.True);
                Assert.That(first.clip == intro, Is.True);
                Assert.That(first.time, Is.EqualTo(0.5f).Within(0.05f));

                AudioSource second = SfxAudition.Play(pastIntro);
                Assert.That(second != null, Is.True);
                Assert.That(second.clip == body, Is.True);
                Assert.That(second.time, Is.EqualTo(1f).Within(0.05f));
            }
            finally
            {
                SfxAudition.DestroyPreview();
            }
        }

        [Test]
        public void ALibraryWindowReportNamesEveryProblem()
        {
            using MadeObjects made = new();
            SfxCue silent = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(new()) }) { Key = "step" }));
            SfxLibrary library = made.Track(SfxLibrary.Create(new(silent, null)));
            List<Object> libraries = new() { library };
            List<List<Finding>> findings = new() { DxAudioValidation.Find(library) };

            DxAudioProblemSettings settings = DxAudioProblemSettings.instance;
            Severity takeSeverity = settings.SeverityFor(Rule.NoPlayableTake);
            Severity slotSeverity = settings.SeverityFor(Rule.EmptyLibrarySlot);
            bool takeHidden = DxAudioProblemSettings.IsPersonalSilence(Rule.NoPlayableTake);
            bool slotHidden = DxAudioProblemSettings.IsPersonalSilence(Rule.EmptyLibrarySlot);
            try
            {
                settings.SetSeverity(Rule.NoPlayableTake, Severity.Error);
                settings.SetSeverity(Rule.EmptyLibrarySlot, Severity.Warn);
                DxAudioProblemSettings.SetPersonalSilence(Rule.NoPlayableTake, false, notify: false);
                DxAudioProblemSettings.SetPersonalSilence(Rule.EmptyLibrarySlot, false, notify: false);

                VisualElement report = DxAudioLibraryWindow.BuildProblemReport(libraries, findings);

                Assert.That(report.Q<Label>().text, Is.EqualTo("1 library, 2 problems"));
                HelpBox failure = report.Q<HelpBox>("DxAudioValidationFailed");
                Assert.That(failure.style.display.value, Is.EqualTo(DisplayStyle.Flex));
                Assert.That(failure.text, Is.EqualTo("Validation failed. One error needs a fix or a shared silence."));
                List<HelpBox> boxes = report.Q<DxAudioInspectorUi.ProblemList>().Query<HelpBox>().ToList();
                Assert.That(boxes, Has.Count.EqualTo(2));
                Assert.That(boxes[0].text, Does.StartWith("DXA101 "));
                Assert.That(boxes[0].messageType, Is.EqualTo(HelpBoxMessageType.Error));
                Assert.That(boxes[1].text, Does.StartWith("DXA107 "));
                Assert.That(boxes[1].messageType, Is.EqualTo(HelpBoxMessageType.Warning));

                settings.SetSeverity(Rule.NoPlayableTake, Severity.Warn);
                VisualElement warnings = DxAudioLibraryWindow.BuildProblemReport(libraries, findings);
                Assert.That(warnings.Q<HelpBox>("DxAudioValidationFailed").style.display.value, Is.EqualTo(DisplayStyle.None));
            }
            finally
            {
                settings.SetSeverity(Rule.NoPlayableTake, takeSeverity);
                settings.SetSeverity(Rule.EmptyLibrarySlot, slotSeverity);
                DxAudioProblemSettings.SetPersonalSilence(Rule.NoPlayableTake, takeHidden, notify: false);
                DxAudioProblemSettings.SetPersonalSilence(Rule.EmptyLibrarySlot, slotHidden, notify: false);
            }

            VisualElement empty = DxAudioLibraryWindow.BuildReport(new List<Object>(), new List<List<string>>());
            Assert.That(empty.Q<Label>().text, Is.EqualTo("0 libraries, 0 problems"));
            Assert.That(empty.Q<HelpBox>() != null, Is.True, "an empty project says so");
        }

        [Test]
        public void AProjectLibraryErrorNeedsAReasonedSharedSilenceToPassValidation()
        {
            using MadeObjects made = new();
            DxAudioProblemSettings settings = DxAudioProblemSettings.instance;
            Severity original = settings.SeverityFor(Rule.NoPlayableTake);
            bool personal = DxAudioProblemSettings.IsPersonalSilence(Rule.NoPlayableTake);
            SfxCue broken = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(new()) }) { Key = "broken" }));
            SfxCue other = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(new()) }) { Key = "other" }));
            SfxLibrary library = made.Track(SfxLibrary.Create(new()));
            string path = AssetDatabase.GenerateUniqueAssetPath("Assets/DxAudioProblemFixture.asset");
            string guid = string.Empty;
            long brokenId = 0;
            try
            {
                AssetDatabase.CreateAsset(library, path);
                AssetDatabase.AddObjectToAsset(broken, library);
                AssetDatabase.AddObjectToAsset(other, library);
                using (SerializedObject serialized = new(library))
                {
                    SerializedProperty cues = serialized.FindProperty("_cues");
                    cues.arraySize = 2;
                    cues.GetArrayElementAtIndex(0).objectReferenceValue = broken;
                    cues.GetArrayElementAtIndex(1).objectReferenceValue = other;
                    serialized.ApplyModifiedPropertiesWithoutUndo();
                }

                AssetDatabase.SaveAssetIfDirty(library);
                Finding finding = new(Rule.NoPlayableTake, broken, "No playable take.");
                Finding sibling = new(Rule.NoPlayableTake, other, "No playable take.");
                Assert.That(DxAudioProblemSettings.TryAssetId(finding, out guid, out brokenId), Is.True);
                Assert.That(DxAudioProblemSettings.TryAssetId(sibling, out string siblingGuid, out long siblingId), Is.True);
                Assert.That(siblingGuid, Is.EqualTo(guid));
                Assert.That(siblingId, Is.Not.EqualTo(brokenId));

                settings.SetSeverity(finding.Rule, Severity.Error);
                DxAudioProblemSettings.SetPersonalSilence(finding.Rule, true, notify: false);
                Assert.That(DxAudioLibraryWindow.FindProjectErrors().Exists(error => error.Asset == broken && error.Rule == finding.Rule), Is.True);
                Assert.That(Assert.Throws<System.InvalidOperationException>(DxAudioValidation.ValidateProjectLibraries).Message, Does.Contain("DXA101"));
                DxAudioInspectorUi.ProblemList list = new(new[] { finding });
                Assert.That(list.Q<HelpBox>() == null, Is.True);
                Assert.That(list.Q<Button>().text, Is.EqualTo("Show"));

                Assert.That(settings.TrySilence(finding, " "), Is.False);
                Assert.That(settings.BlocksValidation(finding), Is.True);
                Assert.That(settings.TrySilence(finding, "  Fixture <b>with markup</b>.  "), Is.True);
                DxAudioProblemSettings.SetPersonalSilence(finding.Rule, false, notify: false);
                Assert.That(settings.IsVisible(finding), Is.False);
                Assert.That(settings.IsVisible(sibling), Is.True);
                Finding[] pair = { finding, sibling };
                list.SetFindings(pair, null);
                AssetDetailsTests.Press(list, "Show");
                Label reason = list.Q<Label>(className: "dxa-reason");
                Assert.That(reason.enableRichText, Is.False);
                Assert.That(reason.text, Is.EqualTo("Fixture <b>with markup</b>."));
                Assert.That(finding.SharedReason, Is.EqualTo(reason.text));
                Assert.That(finding.IsVisible || finding.BlocksValidation, Is.False);
                Assert.That(sibling.SharedReason, Is.Empty);
                Assert.That(sibling.IsVisible && sibling.BlocksValidation, Is.True);
                IReadOnlyList<SharedSilence> saved = GetSharedSilences();
                int matches = 0;
                foreach (SharedSilence entry in saved)
                {
                    if (
                        entry.Rule == finding.Rule
                        && string.Equals(entry.Guid, guid, System.StringComparison.Ordinal)
                        && entry.LocalId == brokenId
                        && string.Equals(entry.Reason, reason.text, System.StringComparison.Ordinal)
                    )
                    {
                        ++matches;
                    }
                }
                Assert.That(matches, Is.EqualTo(1));
                Assert.That(reason.parent.Q<HelpBox>().text, Does.Contain("shared silence"));
                Assert.That(list.Query<Label>(className: "dxa-reason").ToList(), Has.Count.EqualTo(1));
                List<Finding> remaining = DxAudioLibraryWindow.FindProjectErrors();
                Assert.That(remaining.Exists(error => error.Asset == broken && error.Rule == finding.Rule), Is.False);
                Assert.That(remaining.Exists(error => error.Asset == other && error.Rule == finding.Rule), Is.True);

                settings.RemoveSilence(finding.Rule, guid, brokenId);
                Assert.That(finding.SharedReason, Is.Empty);
                Assert.That(finding.IsVisible && finding.BlocksValidation, Is.True);
                Assert.That(saved.Count, Is.EqualTo(GetSharedSilences().Count + 1));
                list.SetFindings(pair, null);
                Assert.That(list.Q<Label>(className: "dxa-reason") == null, Is.True);
                settings.SetSeverity(finding.Rule, Severity.Info);
                Assert.That(settings.IsVisible(finding), Is.True);
                Assert.That(settings.BlocksValidation(finding), Is.False);
                settings.SetSeverity(finding.Rule, Severity.Off);
                Assert.That(settings.IsVisible(finding), Is.False);
            }
            finally
            {
                settings.RemoveSilence(Rule.NoPlayableTake, guid, brokenId);
                settings.SetSeverity(Rule.NoPlayableTake, original);
                DxAudioProblemSettings.SetPersonalSilence(Rule.NoPlayableTake, personal, notify: false);
                AssetDatabase.DeleteAsset(path);
            }
        }

        [Test]
        public void ProjectLibrariesHaveNoUnsilencedErrors()
        {
            Assert.DoesNotThrow(DxAudioValidation.ValidateProjectLibraries);
        }

        [Test]
        public void StructuredFindingsPreserveTheLocationsWhenALibraryOwnsTheGraph()
        {
            using MadeObjects made = new();
            DspChainAsset chain = made.Track(DspChainAsset.Create(new(made.Track(DspLimiterAsset.Create(DspLimiterOptions.Default)), null)));
            DspGraphAsset graph = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[] { new DspGraphNode("Input", chain) },
                        InputNode = "Input",
                        OutputNode = "Input",
                    }
                )
            );
            SfxCue cue = made.Track(SfxCue.Create(new SfxCueOptions(new[] { Variant(made) }) { Graph = graph, Key = "Gate" }));
            SfxLibrary library = made.Track(SfxLibrary.Create(new(cue, cue, null)));
            List<Finding> native = FindAsset(library, BuildTarget.StandaloneWindows64);
            AssertRules(native, Rule.MissingChainEffect, Rule.MissingChainEffect, Rule.DuplicateKey, Rule.EmptyLibrarySlot);
            Assert.That(native[0].Asset == chain, Is.True);
            Assert.That(native[0].Slot, Is.EqualTo(1));
            Assert.That(native[0].Node, Is.Zero);
            Assert.That(native[0].Edge, Is.EqualTo(-1));
            Assert.That(native[3].Asset == library, Is.True);
            Assert.That(native[3].Slot, Is.EqualTo(2));
            Assert.That(native[0].PropertyPath, Is.EqualTo("_effects"));
            Assert.That(native[2].PropertyPath, Is.EqualTo("_key"));
            Assert.That(native[3].PropertyPath, Is.EqualTo("_cues"));
            foreach (Finding finding in native)
            {
                using SerializedObject serialized = new(finding.Asset);
                Assert.That(serialized.FindProperty(finding.PropertyPath) != null, Is.True, finding.Label);
            }
            Assert.That(new Finding().PropertyPath, Is.Empty);
            List<Finding> web = FindAsset(library, BuildTarget.WebGL);
            Assert.That(web.FindAll(item => item.Rule == Rule.WebUnsupportedDsp).Count, Is.EqualTo(2));
            Assert.That(Validate(library, BuildTarget.WebGL), Is.EqualTo(web.ConvertAll(item => item.Message)));
            Assert.That(FindAsset(null), Is.Empty);
            Assert.That(FindAsset(cue, BuildTarget.StandaloneWindows64)[0].TrySilence("Temporary chain"), Is.False);
        }

        [Test]
        public void InvalidRulesCannotWriteToSharedOrPersonalSettings()
        {
            Assert.That(Rules.Count, Is.EqualTo(17));
            HashSet<string> ids = new();
            foreach (Rule rule in Rules)
            {
                Assert.That(ids.Add(Id(rule)), Is.True);
                Assert.That(Description(rule), Is.Not.Empty);
                Assert.That(GetSeverity(rule), Is.EqualTo(DxAudioProblemSettings.instance.SeverityFor(rule)));
                Assert.That(IsPersonalSilence(rule), Is.EqualTo(DxAudioProblemSettings.IsPersonalSilence(rule)));
            }
            Assert.Throws<System.ArgumentOutOfRangeException>(() => SetSeverity((Rule)300, Severity.Info));
            Assert.Throws<System.ArgumentOutOfRangeException>(() => SetSeverity(Rule.NoPlayableTake, (Severity)5));
            Assert.Throws<System.ArgumentOutOfRangeException>(() => SetPersonalSilence((Rule)0, true));
            Assert.That(TryFromDrop(null, SfxDropReason.LoopLimit, out Finding capacity), Is.True);
            Assert.That(capacity.Rule, Is.EqualTo(Rule.CapacityDrop));
            Assert.That(TryFromDrop(null, (SfxDropReason)0, out Finding missing), Is.False);
            Assert.That(missing.IsVisible || missing.BlocksValidation, Is.False);
            Assert.That(missing.TrySilence("No target"), Is.False);
        }

        [Test]
        public void TheCatalogReportsInvalidVariationAndMissingChainEffects()
        {
            using MadeObjects made = new();
            DspChainAsset chain = made.Track(DspChainAsset.Create(new((DspEffectAsset)null)));
            SfxVariation variation = new(true, 90f, -90f, 0f, 0f);
            SfxCue cue = made.Track(
                SfxCue.Create(
                    new SfxCueOptions(new[] { Variant(made) })
                    {
                        Variation = variation,
                        Key = "broken",
                        Chain = chain,
                    }
                )
            );
            SfxLibrary library = made.Track(SfxLibrary.Create(new(cue)));
            AssertRules(DxAudioValidation.Find(library), Rule.InvalidVariation, Rule.MissingChainEffect);

            DspGraphAsset graph = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[] { new DspGraphNode("Input", chain) },
                        InputNode = "Input",
                        OutputNode = "Input",
                    }
                )
            );
            List<Finding> graphFindings = new();
            DxAudioValidation.CollectGraph(graph, (node, _, finding) =>
            {
                Assert.That(node, Is.Zero);
                graphFindings.Add(finding);
            });
            AssertRules(graphFindings, Rule.MissingChainEffect);
            Assert.That(graphFindings[0].Label, Does.Contain("DXA201").And.Contain("Node 'Input'").And.Contain("slot 1"));
            Assert.That(graphFindings[0].Asset == chain, Is.True, "graph context retains the shared chain silence identity");
        }

        [Test]
        public void AStudioFindingMarksTheNodeWithABadPatternAndNamesTheStep()
        {
            using MadeObjects made = new();
            DspClockAsset clock = made.Track(DspClockAsset.Create(DspClockOptions.Default));
            DspStepSequencerAsset sequencer = made.Track(DspStepSequencerAsset.Create(new DspStepSequencerOptions { Pattern = "1 0 O 0" }));
            DspGraphAsset graph = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions { Nodes = new[] { DspGraphNode.ForSource("clock", clock), DspGraphNode.ForSource("seq", sequencer) }, OutputNode = "clock" }
                )
            );

            List<Finding> findings = new();
            DxAudioValidation.CollectGraph(graph, (node, _, finding) =>
            {
                Assert.That(node, Is.EqualTo(1));
                findings.Add(finding);
            });

            AssertRules(findings, Rule.InvalidGraph);
            Assert.That(findings[0].Message, Is.EqualTo("Source node \"seq\" failed to create a source instance. Step 3 of 4, \"O\", is not a finite number."));
        }

        [Test]
        public void TheGraphProblemsStripKeepsSilencedFindingsVisibleAcrossRefresh()
        {
            const Rule RuleToHide = Rule.MissingChainEffect;
            bool personal = DxAudioProblemSettings.IsPersonalSilence(RuleToHide);
            DxAudioProblemSettings settings = DxAudioProblemSettings.instance;
            Severity severity = settings.SeverityFor(RuleToHide);
            try
            {
                DxAudioProblemSettings.SetPersonalSilence(RuleToHide, true, notify: false);
                settings.SetSeverity(RuleToHide, Severity.Error);
                Finding[] findings = { new Finding(RuleToHide, null, "Missing slot.") };
                DxAudioInspectorUi.ProblemList strip = new(findings, actionLabel: "Show in Graph");
                Assert.That(strip.Q<HelpBox>() == null, Is.True);
                Button show = strip.Q<Button>();
                Assert.That(show.text, Is.EqualTo("Show"));
                MethodInfo invoke = typeof(Clickable).GetMethod("Invoke", BindingFlags.Instance | BindingFlags.NonPublic);
                Assert.That(invoke != null, Is.True);
                invoke.Invoke(show.clickable, new object[] { null });

                bool selected = false;
                strip.SetFindings(findings, _ => () => selected = true);
                Assert.That(strip.Q<HelpBox>().text, Does.Contain("DXA201"));
                Button locate = strip.Q<Button>();
                Assert.That(locate.text, Is.EqualTo("Show in Graph"));
                invoke.Invoke(locate.clickable, new object[] { null });
                Assert.That(selected, Is.True);
            }
            finally
            {
                settings.SetSeverity(RuleToHide, severity);
                DxAudioProblemSettings.SetPersonalSilence(RuleToHide, personal, notify: false);
            }
        }

        [Test]
        public void TheMinimapFitsDistantNodesAndMapsClicksBackToTheGraph()
        {
            Rect graph = new(-600f, -220f, 1_200f, 400f);
            Rect map = new(6f, 22f, 148f, 68f);
            Assert.That(DspGraphMinimap.TryFit(graph, map, out Vector2 origin, out float scale), Is.True);
            Vector2 graphPoint = new(240f, -180f);
            Vector2 mapPoint = origin + graphPoint * scale;

            Assert.That(map.Contains(mapPoint), Is.True);
            Vector2 recovered = (mapPoint - origin) / scale;
            Assert.That(recovered.x, Is.EqualTo(graphPoint.x).Within(0.001f));
            Assert.That(recovered.y, Is.EqualTo(graphPoint.y).Within(0.001f));
            Assert.That((origin + graph.center * scale).x, Is.EqualTo(map.center.x).Within(0.001f));
            Assert.That((origin + graph.center * scale).y, Is.EqualTo(map.center.y).Within(0.001f));
            Assert.That(DspGraphMinimap.TryFit(graph, Rect.zero, out _, out _), Is.False);
        }

        [Test]
        public void GraphTitlesKeepMarkupLiteralAndFollowTheirEndpoints()
        {
            using MadeObjects made = new();
            const string Stage = "<i>Dry</i>";
            DspGraphAsset graph = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[] { new DspGraphNode("Output", null), new DspGraphNode(Stage, null), new DspGraphNode("Input", null) },
                        Edges = new[] { new DspGraphEdge("Input", Stage), new DspGraphEdge(Stage, "Output") },
                        InputNode = "Input",
                        OutputNode = "Output",
                    }
                )
            );
            DspGraphEdits edits = new(graph);
            DspGraphCanvas canvas = new(graph, edits, new DspAuditionPanel(null, null), _ => { }, null, null, null);
            VisualElement cards = canvas.Q<VisualElement>(className: "dxaudio-graph-card").parent;
            Assert.That(cards[0].ClassListContains("dxa-output"), Is.True);
            Assert.That(cards[1].ClassListContains("dxa-stage"), Is.True);
            Assert.That(cards[2].ClassListContains("dxa-input"), Is.True);
            Label text = cards[1].Q<Label>(className: "dxaudio-graph-title");
            Assert.That(text.text, Is.EqualTo(Stage));
            Assert.That(text.enableRichText, Is.False);
            canvas.SelectNode(1);
            Assert.That(cards[1].ClassListContains("dxaudio-selected"), Is.True);
            Assert.That(cards[1].ClassListContains("dxa-stage"), Is.True);
            Assert.That(edits.TrySetEndpoint(true, -1, out string error), Is.True, error);
            canvas.Refresh();
            Assert.That(cards[2].ClassListContains("dxa-input"), Is.False);
            Assert.That(cards[2].ClassListContains("dxa-stage"), Is.True);
            Assert.That(cards[0].ClassListContains("dxa-output"), Is.True);
        }

        [Test]
        public void GraphAuditionUsesTheSameControlsAfterChangingTargets()
        {
            using MadeObjects made = new();
            DspGraphAsset graph = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[] { new DspGraphNode("Voice", null) },
                        InputNode = "Voice",
                        OutputNode = "Voice",
                    }
                )
            );
            DspChainAsset chain = made.Track(DspChainAsset.Create(new()));
            graph.name = "<b>Bus</b>";
            DspAuditionPanel panel = new(null, null);
            panel.SetTarget(graph);
            Label name = panel.Q<Label>(className: "dxa-graph-heading");
            Button play = panel.Q<Button>(className: "dxa-play");
            Assert.That(name.enableRichText, Is.False);
            Assert.That(name.text, Is.EqualTo(graph.name));
            Assert.That(panel.GraphBudgets.style.display.value, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(panel.ClassListContains("dxa-graph-transport"), Is.True);
            Assert.That(panel.Q<Label>(className: "dxa-graph-state").text, Is.EqualTo("Ready"));
            graph.name = "Envelope";
            panel.RefreshGraphAudition();
            Assert.That(name.text, Is.EqualTo(graph.name));
            Assert.That(name.tooltip, Is.EqualTo(graph.name));
            panel.SetTarget(chain);
            Assert.That(panel.GraphBudgets.style.display.value, Is.EqualTo(DisplayStyle.None));
            Assert.That(panel.ClassListContains("dxa-graph-transport"), Is.False);
            Assert.That(panel.Q<Button>(className: "dxa-play"), Is.SameAs(play));
            panel.SetTarget(graph);
            Assert.That(panel.Q<Button>(className: "dxa-play"), Is.SameAs(play));
            Assert.That(panel.GraphBudgets.style.display.value, Is.EqualTo(DisplayStyle.Flex));
        }

        [Test]
        public void GraphCardsAndRackIdentifyTheSameStagesAndKeepTheHighestSeverity()
        {
            using MadeObjects made = new();
            DspEffectAsset effect = made.Track(DspBitCrusherAsset.Create(new DspBitCrusherOptions { Bits = 6 }));
            effect.name = string.Empty;
            DspChainAsset chain = made.Track(DspChainAsset.Create(new(effect, null)));
            DspGraphAsset graph = made.Track(DspGraphAsset.Create(new DspGraphOptions { Nodes = new[] { new DspGraphNode("Crunch", chain) } }));
            DspGraphCanvas canvas = new(graph, new DspGraphEdits(graph), new DspAuditionPanel(null, null), null, null, null, null);
            DspChainRack rack = new(chain);
            string rows = Joined(Labels(canvas));
            Assert.That(rows, Does.Contain("1. Bit Crusher"));
            Assert.That(rows, Does.Contain("2. Empty stage"));
            Assert.That(rack.Q(className: "dxa-chain-stage").Q<Foldout>().text, Is.EqualTo("1. Bit Crusher"));
            Assert.That(Joined(Labels(rack)), Does.Contain("6 bit"));

            canvas.MarkProblem(0, Severity.Warn, "Warning");
            canvas.MarkProblem(0, Severity.Error, "First error");
            canvas.MarkProblem(0, Severity.Warn, "Minor warning");
            VisualElement card = canvas.Q(className: "dxaudio-graph-card");
            Assert.That(card.tooltip, Is.EqualTo("First error"));
            Assert.That(card.ClassListContains("dxa-critical"), Is.True);
            Assert.That(card.ClassListContains("dxa-warning"), Is.False);
        }

        [Test]
        public void GraphBudgetCountsEndpointsAndClearsStaleMemoryOnInvalidDrafts()
        {
            using MadeObjects made = new();
            DspGraphAsset graph = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[] { new DspGraphNode("Source", null), new DspGraphNode("Output", null) },
                        Edges = new[] { new DspGraphEdge("Source", "Output") },
                        InputNode = "Source",
                        OutputNode = "Output",
                    }
                )
            );
            DspGraph prepared = DxAudioValidation.CollectGraph(graph, (_, _, _) => { });
            DspGraphBudgetBar budget = new();
            budget.Refresh(graph, prepared);
            Label memory = budget.Q<Label>("DxAudioGraphMemoryBudget");

            Assert.That(budget.Q<Label>("DxAudioGraphNodeBudget").text, Is.EqualTo($"Nodes 2/{DspGraph.MaximumNodes}"));
            Assert.That(budget.Q<Label>("DxAudioGraphEdgeBudget").text, Is.EqualTo($"Edges 1/{DspGraph.MaximumEdges}"));
            Assert.That(memory.text, Does.Contain("16"));
            Assert.That(memory.tooltip, Does.Contain("48 kHz"));

            budget.Refresh(graph, null);
            Assert.That(memory.text, Is.EqualTo("Graph buffers unavailable"));
        }

        [Test]
        public void AGraphWithAProblemStillShowsItsAuthoredNodesAndEdges()
        {
            using MadeObjects made = new();
            DspGraphAsset graph = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[] { new DspGraphNode("Input", null), new DspGraphNode("Output", null), new DspGraphNode("Spare", null) },
                        Edges = new[] { new DspGraphEdge("Input", "Output") },
                        InputNode = "Input",
                        OutputNode = "Output",
                    }
                )
            );
            VisualElement view = new();
            DxAudioInspectorUi.AddGraphRows(view, graph);
            string labels = Joined(Labels(view));

            Assert.That(labels, Does.Contain("Node \"Spare\"").And.Contain("\"Input\" -> \"Output\""));
            Assert.That(labels, Does.Not.Contain("The graph delays the signal"));
            AssertRules(DxAudioValidation.FindAsset(graph), Rule.InvalidGraph);
            Assert.That(DefaultSeverity(Rule.InvalidGraph), Is.EqualTo(Severity.Warn));
        }

        [TestCase(SfxDropReason.NotPlayable, "DXA301", TestName = "AnUnplayableDropReportsDXA301")]
        [TestCase(SfxDropReason.WrongPlayMethod, "DXA301", TestName = "AWrongPlayMethodDropReportsDXA301")]
        [TestCase(SfxDropReason.NoVoice, "DXA302", TestName = "ANoVoiceDropReportsDXA302")]
        [TestCase(SfxDropReason.LoopLimit, "DXA302", TestName = "ALoopLimitDropReportsDXA302")]
        [TestCase(SfxDropReason.Throttled, "DXA303", TestName = "AThrottledDropReportsDXA303")]
        public void APlaybackDropHasAStableRuleId(SfxDropReason reason, string id)
        {
            Assert.That(TryFromDrop(null, reason, out Finding finding), Is.True);
            Assert.That(Id(finding.Rule), Is.EqualTo(id));
            Assert.That(finding.Message, Does.Contain(reason.ToString()));
        }

        [Test]
        public void ALibraryWindowOffersARecheckButtonBesideItsSummary()
        {
            VisualElement content = DxAudioLibraryWindow.BuildWindowContent(() => { });
            Button checkAgain = content.Q<Button>();
            Label summary = content.Q<Label>();

            Assert.That(checkAgain != null, Is.True);
            Assert.That(checkAgain.text, Is.EqualTo("Check Again"));
            Assert.That(summary != null, Is.True);
            Assert.That(summary.text, Does.Match(@"^\d+ librar(y|ies), \d+ problems?$"));
        }

        [Test]
        public void ACueInspectorListsItsChainStagesInSignalOrder()
        {
            using MadeObjects made = new();
            DspChainAsset chain = made.Track(
                DspChainAsset.Create(
                    new(
                        made.Track(DspBitCrusherAsset.Create(new DspBitCrusherOptions { Bits = 6 })),
                        made.Track(DspLimiterAsset.Create(new DspLimiterOptions { CeilingDecibels = -3f }))
                    )
                )
            );
            SfxCue cue = made.Track(SfxCue.Create(new SfxCueOptions(new[] { Variant(made) }) { Chain = chain }));

            UnityEditor.Editor cueEditor = null;
            UnityEditor.Editor chainEditor = null;
            try
            {
                cueEditor = UnityEditor.Editor.CreateEditor(cue, typeof(SfxCueEditor));
                chainEditor = UnityEditor.Editor.CreateEditor(chain, typeof(DspChainAssetEditor));
                List<string> cueRows = Labels(cueEditor.CreateInspectorGUI());
                List<string> chainRows = Labels(chainEditor.CreateInspectorGUI());

                Assert.That(Joined(cueRows), Does.Contain("1. ").And.Contain("6 bit, every 1 frame"));
                Assert.That(Joined(cueRows), Does.Contain("2. ").And.Contain("ceiling -3 dB"));
                Assert.That(Order(Joined(cueRows), "1. ", "6 bit", "2. ", "ceiling -3 dB"), Is.True, "the rows follow the authored order");
                Assert.That(Joined(chainRows), Does.Contain("ceiling -3 dB"), "the chain's own inspector draws the same rows");
                Assert.That(Joined(cueRows), Does.Contain("A running voice shows its live gain reduction"), "no voice runs in edit mode");
            }
            finally
            {
                if (cueEditor != null)
                {
                    Object.DestroyImmediate(cueEditor);
                }

                if (chainEditor != null)
                {
                    Object.DestroyImmediate(chainEditor);
                }
            }
        }

        [Test]
        public void AChainInspectorNumbersAroundAnEmptySlot()
        {
            using MadeObjects made = new();
            DspChainAsset chain = made.Track(
                DspChainAsset.Create(
                    new(made.Track(DspBitCrusherAsset.Create(new DspBitCrusherOptions { Bits = 6 })), null, made.Track(DspLimiterAsset.Create(DspLimiterOptions.Default)))
                )
            );
            UnityEditor.Editor editor = null;
            try
            {
                editor = UnityEditor.Editor.CreateEditor(chain, typeof(DspChainAssetEditor));
                string rows = Joined(Labels(editor.CreateInspectorGUI()));

                Assert.That(Order(rows, "1. ", "6 bit", "Stage 2: empty", "3. ", "DspLimiterAsset"), Is.True, "an empty slot keeps its own row");

                List<Finding> findings = DxAudioValidation.Find(chain);
                AssertRules(findings, Rule.MissingChainEffect);
                DspChainRack rack = new(chain);
                Foldout empty = rack.Query<Foldout>().Where(stage => string.Equals(stage.text, "2. Empty stage", System.StringComparison.Ordinal)).First();
                Assert.That(empty.value, Is.False);
                rack.RevealStage(findings[0].Slot);
                Assert.That(empty.value, Is.True);
            }
            finally
            {
                if (editor != null)
                {
                    Object.DestroyImmediate(editor);
                }
            }
        }

        private sealed class MeterStage : DspEffectAsset
        {
            internal float reading;

            public override string Describe()
            {
                return "Meter test";
            }

            public override DspEffect CreateEffect()
            {
                return new FixedMeter(reading);
            }
        }

        private sealed class FixedMeter : DspEffect
        {
            public override string DisplayName => "Meter";

            public override float GainReductionDecibels { get; }

            public FixedMeter(float reading)
            {
                GainReductionDecibels = reading;
            }

            public override void Process(float[] buffer, int offset, int count, int channels) { }

            protected override void PrepareCore(int sampleRate, int maxBlockSize, int channels) { }
        }
    }
}
