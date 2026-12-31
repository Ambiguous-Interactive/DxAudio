namespace WallstopStudios.DxAudio.Components
{
    using System;
    using UnityEngine;
    using Object = UnityEngine.Object;

    /// <summary>Shared zero-allocation layer, tag, and liveness checks for scene trigger components.</summary>
    internal static class SceneTriggerFilter
    {
        public static readonly Func<Object, bool> IsOccupantActive = CheckOccupantActive;

        public static bool Matches(GameObject other, LayerMask layerMask, string requiredTag)
        {
            if (other == null)
            {
                return false;
            }

            if (!TriggerZoneState<Object>.MatchesLayer(other.layer, layerMask.value))
            {
                return false;
            }

            if (string.IsNullOrEmpty(requiredTag))
            {
                return true;
            }

            return other.CompareTag(requiredTag);
        }

        private static bool CheckOccupantActive(Object occupant)
        {
            if (occupant == null)
            {
                return false;
            }

#if DXAUDIO_PHYSICS_3D
            if (occupant is Collider collider)
            {
                return collider.enabled && collider.gameObject.activeInHierarchy;
            }
#endif
#if DXAUDIO_PHYSICS_2D
            if (occupant is Collider2D collider2D)
            {
                return collider2D.enabled && collider2D.gameObject.activeInHierarchy;
            }
#endif
            if (occupant is GameObject gameObject)
            {
                return gameObject.activeInHierarchy;
            }

            if (occupant is Behaviour behaviour)
            {
                return behaviour.isActiveAndEnabled;
            }

            if (occupant is Component component)
            {
                return component.gameObject.activeInHierarchy;
            }

            return true;
        }
    }
}
