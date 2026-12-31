namespace WallstopStudios.DxAudio.Components
{
    using System;
    using UnityEngine;
    using Object = UnityEngine.Object;
#if DXAUDIO_PHYSICS_3D || DXAUDIO_PHYSICS_2D
    using System.Collections.Generic;
#endif

    /// <summary>Shared zero-allocation layer, tag, collider, and liveness checks for scene trigger components.</summary>
    internal static class SceneTriggerFilter
    {
        public static readonly Func<Object, bool> IsOccupantActive = CheckOccupantActive;

        public static bool Matches(GameObject other, LayerMask layerMask, string requiredTag, ref string invalidTagCache)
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

            if (string.Equals(requiredTag, invalidTagCache, StringComparison.Ordinal))
            {
                return false;
            }

            try
            {
                return other.CompareTag(requiredTag);
            }
            catch (UnityException)
            {
                invalidTagCache = requiredTag;
                return false;
            }
        }

#if DXAUDIO_PHYSICS_3D
        public static bool HasActiveTriggerCollider3D(GameObject host, List<Collider> scratch)
        {
            if (host == null)
            {
                return false;
            }

            scratch.Clear();
            host.GetComponentsInChildren(includeInactive: false, scratch);
            int count = scratch.Count;
            bool active = false;
            for (int index = 0; index < count; ++index)
            {
                Collider collider = scratch[index];
                if (collider != null && collider.enabled && collider.isTrigger && collider.gameObject.activeInHierarchy)
                {
                    active = true;
                    break;
                }
            }

            scratch.Clear();
            return active;
        }
#endif

#if DXAUDIO_PHYSICS_2D
        public static bool HasActiveTriggerCollider2D(GameObject host, List<Collider2D> scratch)
        {
            if (host == null)
            {
                return false;
            }

            scratch.Clear();
            host.GetComponentsInChildren(includeInactive: false, scratch);
            int count = scratch.Count;
            bool active = false;
            for (int index = 0; index < count; ++index)
            {
                Collider2D collider = scratch[index];
                if (collider != null && collider.enabled && collider.isTrigger && collider.gameObject.activeInHierarchy)
                {
                    active = true;
                    break;
                }
            }

            scratch.Clear();
            return active;
        }
#endif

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
