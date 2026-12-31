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
        public static int CollectActiveTriggerColliders3D(GameObject host, List<Collider> activeTriggers)
        {
            activeTriggers.Clear();
            if (host == null)
            {
                return 0;
            }

            host.GetComponentsInChildren(includeInactive: false, activeTriggers);
            for (int index = activeTriggers.Count - 1; 0 <= index; --index)
            {
                Collider collider = activeTriggers[index];
                if (collider == null || !collider.enabled || !collider.isTrigger || !collider.gameObject.activeInHierarchy)
                {
                    int last = activeTriggers.Count - 1;
                    activeTriggers[index] = activeTriggers[last];
                    activeTriggers.RemoveAt(last);
                }
            }

            return activeTriggers.Count;
        }

        public static int CountOverlappingTriggers3D(Object occupant, List<Collider> activeTriggers)
        {
            if (occupant is not Collider actor || actor == null)
            {
                return activeTriggers.Count;
            }

            Bounds actorBounds = actor.bounds;
            int overlaps = 0;
            foreach (Collider trigger in activeTriggers)
            {
                if (trigger != null && trigger.bounds.Intersects(actorBounds))
                {
                    ++overlaps;
                }
            }

            return overlaps;
        }
#endif

#if DXAUDIO_PHYSICS_2D
        public static int CollectActiveTriggerColliders2D(GameObject host, List<Collider2D> activeTriggers)
        {
            activeTriggers.Clear();
            if (host == null)
            {
                return 0;
            }

            host.GetComponentsInChildren(includeInactive: false, activeTriggers);
            for (int index = activeTriggers.Count - 1; 0 <= index; --index)
            {
                Collider2D collider = activeTriggers[index];
                if (collider == null || !collider.enabled || !collider.isTrigger || !collider.gameObject.activeInHierarchy)
                {
                    int last = activeTriggers.Count - 1;
                    activeTriggers[index] = activeTriggers[last];
                    activeTriggers.RemoveAt(last);
                }
            }

            return activeTriggers.Count;
        }

        public static int CountOverlappingTriggers2D(Object occupant, List<Collider2D> activeTriggers)
        {
            if (occupant is not Collider2D actor || actor == null)
            {
                return activeTriggers.Count;
            }

            Bounds actorBounds = actor.bounds;
            int overlaps = 0;
            foreach (Collider2D trigger in activeTriggers)
            {
                if (trigger != null && trigger.bounds.Intersects(actorBounds))
                {
                    ++overlaps;
                }
            }

            return overlaps;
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
