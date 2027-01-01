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

        public static bool Matches(GameObject other, LayerMask layerMask, string requiredTag, ref string checkedTag, ref bool checkedTagValid)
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

            if (!string.Equals(requiredTag, checkedTag, StringComparison.Ordinal))
            {
                checkedTag = requiredTag;
#if UNITY_EDITOR
                checkedTagValid = IsDefinedEditorTag(requiredTag);
#else
                checkedTagValid = true;
#endif
            }

            if (!checkedTagValid)
            {
                return false;
            }

            try
            {
                return other.CompareTag(requiredTag);
            }
            catch (UnityException)
            {
                checkedTagValid = false;
                return false;
            }
        }

#if DXAUDIO_PHYSICS_3D || DXAUDIO_PHYSICS_2D
        public static bool HasLostAnyTrigger<TCollider>(List<TCollider> previous, List<TCollider> current)
            where TCollider : Object
        {
            foreach (TCollider prior in previous)
            {
                if (prior == null)
                {
                    return true;
                }

                bool stillPresent = false;
                foreach (TCollider active in current)
                {
                    if (ReferenceEquals(prior, active))
                    {
                        stillPresent = true;
                        break;
                    }
                }

                if (!stillPresent)
                {
                    return true;
                }
            }

            return false;
        }

        public static void CopyColliders<TCollider>(List<TCollider> source, List<TCollider> destination)
            where TCollider : Object
        {
            destination.Clear();
            foreach (TCollider collider in source)
            {
                destination.Add(collider);
            }
        }
#endif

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

            Transform actorTransform = actor.transform;
            Vector3 actorPosition = actorTransform.position;
            Quaternion actorRotation = actorTransform.rotation;
            Bounds actorBounds = actor.bounds;
            int actorLayer = actor.gameObject.layer;
            bool actorSupportsPenetration = SupportsComputePenetration(actor);
            int overlaps = 0;
            foreach (Collider trigger in activeTriggers)
            {
                if (trigger == null || Physics.GetIgnoreLayerCollision(trigger.gameObject.layer, actorLayer) || Physics.GetIgnoreCollision(trigger, actor))
                {
                    continue;
                }

                if (actorSupportsPenetration && SupportsComputePenetration(trigger))
                {
                    Transform triggerTransform = trigger.transform;
                    if (Physics.ComputePenetration(trigger, triggerTransform.position, triggerTransform.rotation, actor, actorPosition, actorRotation, out _, out _))
                    {
                        ++overlaps;
                    }
                }
                else if (trigger.bounds.Intersects(actorBounds))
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
            int actorLayer = actor.gameObject.layer;
            int overlaps = 0;
            foreach (Collider2D trigger in activeTriggers)
            {
                if (trigger == null || Physics2D.GetIgnoreLayerCollision(trigger.gameObject.layer, actorLayer) || Physics2D.GetIgnoreCollision(trigger, actor))
                {
                    continue;
                }

                ColliderDistance2D distance = trigger.Distance(actor);
                if (distance.isValid)
                {
                    if (distance.isOverlapped)
                    {
                        ++overlaps;
                    }

                    continue;
                }

                Bounds triggerBounds = trigger.bounds;
                if (
                    triggerBounds.min.x <= actorBounds.max.x
                    && actorBounds.min.x <= triggerBounds.max.x
                    && triggerBounds.min.y <= actorBounds.max.y
                    && actorBounds.min.y <= triggerBounds.max.y
                )
                {
                    ++overlaps;
                }
            }

            return overlaps;
        }
#endif

#if UNITY_EDITOR
        private static bool IsDefinedEditorTag(string tag)
        {
            string[] tags = UnityEditorInternal.InternalEditorUtility.tags;
            if (tags == null)
            {
                return false;
            }

            foreach (string defined in tags)
            {
                if (string.Equals(defined, tag, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }
#endif

#if DXAUDIO_PHYSICS_3D
        private static bool SupportsComputePenetration(Collider collider)
        {
            return collider is BoxCollider or SphereCollider or CapsuleCollider || (collider is MeshCollider mesh && mesh.convex);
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
