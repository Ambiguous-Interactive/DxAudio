namespace WallstopStudios.DxAudio.Controls
{
    using UnityEngine;

    // Most Unity types do not resolve in the source checks. A default of one fails, so an undeclared Unity struct cannot pass unseen.
    internal sealed class StructDefaultsPlayerControl : MonoBehaviour
    {
        private Vector3 _position = default; // flagged: default
        private Transform _anchor = default; // flagged: default
        private Vector3 _origin = new();

        private StructDefaultsControl<int, int, string, int>.Length Read()
        {
            return default; // flagged: default
        }
    }
}
