namespace WallstopStudios.DxAudio.Editor.Controls
{
    using UnityEditor;
    using UnityEngine;

    // Editor files are in the default check's scope (run_checks.py). A Unity struct that does not resolve still fails, and a type parameter that can be a struct keeps default.
    internal sealed class StructDefaultsEditorControl<TClip> : EditorWindow
    {
        private (Object clip, float seconds) _take = default; // flagged: default
        private Band _best = default; // flagged: default
        private TClip _clip = default;
        private Rect _bounds = new();

        private static bool TryFit(Rect graph, out Vector2 origin, out float scale)
        {
            if (graph.width <= 0f)
            {
                origin = default; // flagged: default
                scale = default; // flagged: default
                return false;
            }

            if (graph.height <= 0f)
            {
                origin = 0f < graph.width ? default : default; // flagged: default
                scale = 0f;
                return false;
            }

            origin = new();
            scale = 1f;
            return true;
        }

        private void OnGUI()
        {
            Rect bounds = default; // flagged: default
            Rect frame = 0f < bounds.width ? default : bounds; // flagged: default
            _bounds = frame == default ? bounds : frame; // flagged: unnamed-default
            object boxed;

            // A chained assignment stops at its first type that does not resolve.
            boxed = bounds = default; // flagged: default
            _take = (boxed as Object, 0f);
            _best = new Band(1f);
        }

        private readonly struct Band
        {
            internal float Gain { get; }

            internal Band(float gain)
            {
                Gain = gain;
            }
        }
    }
}
