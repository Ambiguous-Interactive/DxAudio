namespace WallstopStudios.DxAudio.Editor.Controls
{
    using UnityEditor;
    using UnityEngine;

    // Most Unity types do not resolve in the check, so this file shows that a Unity-only file is still checked (run_checks.py).
    internal sealed class GenericNullTestsControl<T> : EditorWindow
    {
        private T _selection;
        private Object _target;

        private static TAsset Find<TAsset>(TAsset asset)
            where TAsset : ScriptableObject
        {
            return asset == null ? null : asset;
        }

        private static bool Windows<TInspector, TWindow>(TInspector inspector, TWindow window)
            where TInspector : UnityEditor.Editor
            where TWindow : EditorWindow
        {
            return inspector == null || window == null;
        }

        private void OnGUI()
        {
            if (_selection == null) // flagged: null-test
            {
                return;
            }

            if (_target == null || Find(_target as ScriptableObject) == null)
            {
                Close();
            }
        }
    }
}
