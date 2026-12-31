namespace WallstopStudios.DxAudio.Editor
{
    using System;
    using System.Collections.Generic;
    using UnityEditor;
    using UnityEditor.UIElements;
    using UnityEngine;
    using UnityEngine.UIElements;

    /// <summary>Shows the load type a clip's import settings hold beside the one a track asks for.</summary>
    /// <remarks>
    /// The default fields still author every value. The clip holds one load type, so this shows the resolved choice
    /// next to the imported one and offers the write that makes them agree. A blocked write keeps its explanation
    /// across the rebuild that its own reimport triggers.
    /// </remarks>
    [CanEditMultipleObjects]
    [CustomEditor(typeof(MusicTrack))]
    public sealed class MusicTrackEditor : UnityEditor.Editor
    {
        private const string StatusName = "DxAudioClipImportStatus";
        private const string IntroStatusName = "DxAudioIntroClipImportStatus";
        private const string ApplyButtonName = "DxAudioApplyClipImport";
        private const string ApplyIntroButtonName = "DxAudioApplyIntroClipImport";
        private const string BlockedMessage = "The clip's type did not change; a per-platform override or a read-only file may block it.";

        private string _warning;
        private AudioClip _blockedClip;

        public override VisualElement CreateInspectorGUI()
        {
            VisualElement root = new VisualElement();
            InspectorElement.FillDefaultInspector(root, serializedObject, this);

            // The load type is one clip's setting, so a mixed selection only edits fields.
            if (targets.Length != 1)
            {
                return root;
            }

            MusicTrack track = (MusicTrack)target;
            DxAudioAssetDetails.AddWorkspaceButton(root, track);
            VisualElement import = new VisualElement();
            root.Add(import);
            Rebuild(import, track);
            // IMGUI redrew this section on every repaint; a serialized change rebuilds it the same way.
            import.TrackSerializedObjectValue(serializedObject, _ => Rebuild(import, track));
            return root;
        }

        private void Rebuild(VisualElement container, MusicTrack track)
        {
            Rebuild(container, track, track == null ? null : track.Clip, track == null ? null : track.IntroClip);
        }

        private void Rebuild(VisualElement container, MusicTrack track, AudioClip clip, AudioClip introClip)
        {
            container.Clear();
            if (track == null)
            {
                return;
            }

            VisualElement problems = DxAudioInspectorUi.AddSection(container, "Problems");
            IReadOnlyList<DxAudioValidation.Finding> findings = DxAudioValidation.Find(track, clip);
            problems.Add(new DxAudioInspectorUi.ProblemList(findings, "No active problems.", index => FindFix(findings[index], container, track, clip, introClip)));
            VisualElement effects = DxAudioInspectorUi.AddSection(container, "Effects");
            VisualElement rows = new VisualElement();
            effects.Add(rows);
            DxAudioInspectorUi.AddChainRows(rows, track.Chain);
            DxAudioInspectorUi.RefreshWhilePlaying(rows, track.Chain);
            if (clip == null)
            {
                container.Add(new HelpBox("Assign a clip to audition this track.", HelpBoxMessageType.Info));
                return;
            }

            VisualElement transport = DxAudioInspectorUi.AddSection(container, "Clip Preview");
            if (introClip != null)
            {
                string bodyKind = track.Loop ? "loop" : "clip";
                transport.Add(new Label($"Intro {introClip.length:0.###}s into {clip.length:0.###}s {bodyKind}; starts at {track.StartTimeSeconds:0.###}s."));
            }
            else
            {
                transport.Add(new Label($"Starts at {track.StartTimeSeconds:0.###}s of {clip.length:0.###}s."));
            }
            VisualElement controls = DxAudioInspectorUi.Row();
            void Preview(bool play)
            {
                DxAudioStudio studio = controls.GetFirstAncestorOfType<DxAudioStudio>();
                if (studio != null && studio.SelectedAsset == track)
                {
                    if (play)
                    {
                        studio.Play();
                    }
                    else
                    {
                        studio.Stop();
                    }
                    return;
                }

                if (play)
                {
                    SfxAudition.Play(track);
                }
                else
                {
                    SfxAudition.DestroyPreview(track);
                }
            }

            controls.Add(new Button(() => Preview(true)) { text = "Audition Clip" });
            controls.Add(new Button(() => Preview(false)) { text = "Stop" });
            transport.Add(controls);

            VisualElement section = DxAudioInspectorUi.AddSection(container, "Clip Import");
            section.Add(BuildClipImport(track, clip, introClip, clip, container, track.ResolvedClipLoadType, "clip", StatusName, ApplyButtonName));
            if (introClip != null && introClip != clip)
            {
                MusicClipLoadType resolvedIntro = MusicLoadPolicy.Resolve(introClip.length, track.ClipLoadType);
                section.Add(BuildClipImport(track, clip, introClip, introClip, container, resolvedIntro, "intro clip", IntroStatusName, ApplyIntroButtonName));
            }
            if (_warning != null)
            {
                section.Add(new HelpBox(_warning, HelpBoxMessageType.Warning));
            }
        }

        private Action FindFix(DxAudioValidation.Finding finding, VisualElement container, MusicTrack track, AudioClip clip, AudioClip introClip)
        {
            if (finding.Rule == DxAudioValidation.Rule.NoTrackClip)
            {
                return () => DxAudioInspectorUi.FocusProperty(container.parent, finding.PropertyPath);
            }

            if (finding.Rule == DxAudioValidation.Rule.ClipLoadType)
            {
                bool mainMismatch = MusicClipImport.TryGetAppliedLoadType(clip, out MusicClipLoadType mainApplied) && mainApplied != track.ResolvedClipLoadType;
                if (mainMismatch)
                {
                    return MusicClipImport.CanApply(clip) ? () => Write(track, clip, introClip, clip, track.ResolvedClipLoadType, container) : null;
                }

                if (introClip != null && introClip != clip)
                {
                    MusicClipLoadType resolvedIntro = MusicLoadPolicy.Resolve(introClip.length, track.ClipLoadType);
                    return MusicClipImport.CanApply(introClip) ? () => Write(track, clip, introClip, introClip, resolvedIntro, container) : null;
                }

                return null;
            }

            return () => DxAudioAuthoringWindow.Open(finding.Asset);
        }

        private VisualElement BuildClipImport(
            MusicTrack track,
            AudioClip mainClip,
            AudioClip introClip,
            AudioClip clip,
            VisualElement container,
            MusicClipLoadType resolved,
            string label,
            string statusName,
            string applyName
        )
        {
            VisualElement view = new VisualElement();
            if (!MusicClipImport.TryGetAppliedLoadType(clip, out MusicClipLoadType applied))
            {
                view.Add(new HelpBox($"The {label}'s import type cannot be read.", HelpBoxMessageType.Warning));
                return view;
            }

            if (applied == resolved)
            {
                // Settling the mismatch on the blocked clip clears the warning without masking another clip's warning.
                if (_blockedClip == null || _blockedClip == clip)
                {
                    _warning = null;
                    _blockedClip = null;
                }
                view.Add(new Label($"{clip.length:0.#}s {label}, imported as {applied}.") { name = statusName });
                return view;
            }

            view.Add(new Label($"{clip.length:0.#}s {label}, imported as {applied}; the track asks for {resolved}.") { name = statusName });
            if (!MusicClipImport.CanApply(clip))
            {
                view.Add(new HelpBox($"The {label} has no editable importer, so its import type cannot be applied.", HelpBoxMessageType.Warning));
                return view;
            }

            Button apply = new Button(() => Write(track, mainClip, introClip, clip, resolved, container)) { text = $"Apply {resolved} to the {label}", name = applyName };
            view.Add(apply);
            return view;
        }

        private void OnDisable()
        {
            SfxAudition.DestroyPreview(target);
        }

        private void Write(MusicTrack track, AudioClip mainClip, AudioClip introClip, AudioClip targetClip, MusicClipLoadType resolved, VisualElement container)
        {
            // A reimport can replace the loaded clip, so rebuild from the clip the asset database loads by path.
            string path = AssetDatabase.GetAssetPath(targetClip);
            bool applied = MusicClipImport.TryApply(targetClip, resolved);
            AudioClip fresh = string.IsNullOrEmpty(path) ? targetClip : AssetDatabase.LoadAssetAtPath<AudioClip>(path);
            _warning = applied ? null : BlockedMessage;
            _blockedClip = applied ? null : fresh;
            AudioClip updatedMain = targetClip == mainClip ? fresh : mainClip;
            AudioClip updatedIntro = targetClip == introClip ? fresh : introClip;
            Rebuild(container, track, updatedMain, updatedIntro);
        }
    }
}
