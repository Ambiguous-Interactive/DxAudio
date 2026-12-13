namespace WallstopStudios.DxAudio.Editor
{
    using UnityEditor;
    using UnityEditor.UIElements;
    using UnityEngine;
    using UnityEngine.UIElements;

    /// <summary>Shows the mix bus's chain, and says when the object Unity hands the mix to is not this one.</summary>
    /// <remarks>
    /// Keep sources on other objects. A local AudioSource can route just its own samples to the filter,
    /// leaving the rest of the mix outside the chain.
    /// </remarks>
    [CanEditMultipleObjects]
    [CustomEditor(typeof(AudioMixBus))]
    public sealed class AudioMixBusEditor : UnityEditor.Editor
    {
        public override VisualElement CreateInspectorGUI()
        {
            VisualElement root = new VisualElement();
            InspectorElement.FillDefaultInspector(root, serializedObject, this);

            // The live reading is one running bus's, so a mixed selection only edits fields.
            if (targets.Length != 1)
            {
                return root;
            }

            AudioMixBus bus = (AudioMixBus)target;
            DxAudioAssetDetails.AddWorkspaceButton(root, bus);
            if (!bus.IsOnListener)
            {
                root.Insert(0, new HelpBox("Place this bus on the active AudioListener's object. Keep AudioSource components on separate objects.", HelpBoxMessageType.Warning));
            }
            else if (bus.TryGetComponent<AudioSource>(out _))
            {
                root.Insert(
                    0,
                    new HelpBox(
                        "Move the AudioSource to another object. On this object the filter can receive only that source, leaving other voices outside the mix bus.",
                        HelpBoxMessageType.Warning
                    )
                );
            }

            VisualElement section = DxAudioInspectorUi.AddSection(root, "Mix Path");
            VisualElement rows = new VisualElement();
            section.Add(rows);
            DxAudioInspectorUi.AddChainRows(rows, bus.Chain, mix: true);
            rows.TrackSerializedObjectValue(serializedObject, _ =>
            {
                rows.Clear();
                DxAudioInspectorUi.AddChainRows(rows, bus.Chain, mix: true);
            });
            DxAudioInspectorUi.RefreshWhilePlaying(rows, bus.Chain, mix: true);
            return root;
        }
    }
}
