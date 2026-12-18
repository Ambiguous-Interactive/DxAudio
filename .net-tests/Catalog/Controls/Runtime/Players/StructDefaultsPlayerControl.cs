namespace WallstopStudios.DxAudio.Controls
{
    using UnityEngine;

    // Most Unity types do not resolve in the source checks. A default of one fails, so an undeclared Unity struct cannot pass unseen.
    internal sealed class StructDefaultsPlayerControl : MonoBehaviour
    {
        private Vector3 _position = default; // flagged: default
        private Transform _anchor = default; // flagged: default
        private Vector3 _origin = new();

        private static TObject Unity<TObject>()
            where TObject : Object
        {
            return default; // flagged: default
        }

        private static TCollider Collider<TCollider>()
            where TCollider : Collider
        {
            return default; // flagged: default
        }

        private static TFirst Chained<TFirst, TSecond>()
            where TFirst : TSecond
            where TSecond : Collider
        {
            return default; // flagged: default
        }

        private static TMessage Message<TMessage>()
            where TMessage : IBroadcastMessage
        {
            return default; // flagged: default
        }

        private static TMessage Kept<TMessage>()
            where TMessage : struct, IBroadcastMessage
        {
            return default;
        }

        private StructDefaultsControl<int, int, string, int>.Length Read()
        {
            return default; // flagged: default
        }
    }
}
