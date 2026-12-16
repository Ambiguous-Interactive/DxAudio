namespace WallstopStudios.DxAudio.Editor
{
    using System;
    using UnityEditor;

    /// <summary>Edits the ordered effect slots of one DSP chain. Each change is a single Unity Undo operation.</summary>
    public sealed class DspChainEdits
    {
        private readonly DspChainAsset _chain;

        public DspChainEdits(DspChainAsset chain)
        {
            _chain = chain;
        }

        /// <summary>Insert a stage before a zero-based slot. Use the chain count to append a stage.</summary>
        public bool TryInsert(int slot, DspEffectAsset effect, out string error)
        {
            if (!CheckSlot(slot, true, out error) || !CheckEffect(effect, out error))
            {
                return false;
            }

            Edit("Add DSP Effect", effects =>
            {
                int last = effects.arraySize;
                ++effects.arraySize;
                effects.GetArrayElementAtIndex(last).objectReferenceValue = effect;
                if (slot != last)
                {
                    effects.MoveArrayElement(last, slot);
                }
            });
            return true;
        }

        /// <summary>Change one stage without modifying the effect shared by other chains.</summary>
        public bool TryReplace(int slot, DspEffectAsset effect, out string error)
        {
            if (!CheckSlot(slot, false, out error) || !CheckEffect(effect, out error))
            {
                return false;
            }
            if (_chain.Effects[slot] != effect)
            {
                Edit("Replace DSP Effect", effects => effects.GetArrayElementAtIndex(slot).objectReferenceValue = effect);
            }
            return true;
        }

        /// <summary>Move a stage to a new final index. Both indices count empty slots.</summary>
        public bool TryMove(int from, int to, out string error)
        {
            if (!CheckSlot(from, false, out error) || !CheckSlot(to, false, out error))
            {
                return false;
            }
            if (from != to)
            {
                Edit("Reorder DSP Effect", effects => effects.MoveArrayElement(from, to));
            }
            return true;
        }

        /// <summary>Remove a slot and keep the referenced asset.</summary>
        public bool TryRemove(int slot, out string error)
        {
            if (!CheckSlot(slot, false, out error))
            {
                return false;
            }

            Edit("Remove DSP Effect", effects =>
            {
                int before = effects.arraySize;
                effects.DeleteArrayElementAtIndex(slot);
                if (effects.arraySize == before)
                {
                    effects.DeleteArrayElementAtIndex(slot);
                }
            });
            return true;
        }

        private bool CheckSlot(int slot, bool allowAppend, out string error)
        {
            if (_chain == null || (AssetDatabase.Contains(_chain) && !AssetDatabase.IsOpenForEdit(_chain)))
            {
                error = "Choose an editable chain.";
                return false;
            }
            if (slot < 0 || _chain.Count < slot || (!allowAppend && slot == _chain.Count))
            {
                error = "Choose a valid chain slot.";
                return false;
            }
            error = string.Empty;
            return true;
        }

        private bool CheckEffect(DspEffectAsset effect, out string error)
        {
            if (effect == null || (AssetDatabase.Contains(_chain) && !AssetDatabase.Contains(effect)))
            {
                error = "Choose an existing effect asset. Save the effect before adding it to a saved chain.";
                return false;
            }
            error = string.Empty;
            return true;
        }

        private void Edit(string label, Action<SerializedProperty> edit)
        {
            using SerializedObject serialized = new(_chain);
            edit(serialized.FindProperty("_effects"));
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName(label);
            serialized.ApplyModifiedProperties();
            Undo.CollapseUndoOperations(group);
            Undo.IncrementCurrentGroup();
        }
    }
}
