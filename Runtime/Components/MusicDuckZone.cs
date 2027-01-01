namespace WallstopStudios.DxAudio.Components
{
    using UnityEngine;
    using Object = UnityEngine.Object;
#if DXAUDIO_PHYSICS_3D || DXAUDIO_PHYSICS_2D
    using System;
    using System.Collections.Generic;
#endif

    /// <summary>Collider trigger zone that holds a <see cref="MusicDuckLease"/> on a <see cref="MusicPlayer"/> while matching objects stay inside.</summary>
    /// <remarks>
    /// Tracks each entering collider so multi-collider objects hold one duck lease until the last matching collider exits,
    /// is disabled, or is destroyed. Disabling or destroying the zone immediately releases its duck lease.
    /// </remarks>
    [Icon("Packages/com.wallstop-studios.dxaudio/Editor/Icons/DxAudio.png")]
    [AddComponentMenu("Wallstop Studios/DxAudio/Music Duck Zone")]
    public sealed class MusicDuckZone : MonoBehaviour
    {
        /// <summary>The music player ducked while this zone is occupied.</summary>
        public MusicPlayer Player
        {
            get => _player;
            set => _player = value;
        }

        /// <summary>The duck asset held while matching objects stay inside this zone.</summary>
        public MusicDuck Duck
        {
            get => _duck;
            set => _duck = value;
        }

        /// <summary>Layers allowed to activate this zone.</summary>
        public LayerMask LayerMask
        {
            get => _layerMask;
            set => _layerMask = value;
        }

        /// <summary>Optional tag required on entering GameObjects. Empty matches any tag.</summary>
        public string RequiredTag
        {
            get => _requiredTag;
            set
            {
                _requiredTag = value ?? string.Empty;
                _checkedTag = null;
                _checkedTagValid = false;
            }
        }

        /// <summary>Whether at least one matching occupant is currently active inside this enabled zone.</summary>
        public bool IsOccupied => isActiveAndEnabled && _occupants.IsOccupied;

        /// <summary>Number of matching occupants currently active inside this enabled zone.</summary>
        public int OccupantCount => isActiveAndEnabled ? _occupants.Count : 0;

        /// <summary>The duck lease currently held by this zone, or <see cref="MusicDuckLease.None"/>.</summary>
        public MusicDuckLease ActiveLease => _duckLease;

        /// <summary>Whether this zone's duck lease is currently live on its player.</summary>
        public bool IsHoldingDuck => _duckOwner != null && _duckOwner.IsHeld(_duckLease);

        [Header("Target")]
        [SerializeField]
        [Tooltip("MusicPlayer ducked while this zone is occupied.")]
        private MusicPlayer _player;

        [SerializeField]
        [Tooltip("Duck asset held while a matching object is inside this zone.")]
        private MusicDuck _duck;

        [Header("Filter")]
        [SerializeField]
        [Tooltip("Layers allowed to trigger this zone.")]
        private LayerMask _layerMask = ~0;

        [SerializeField]
        [Tooltip("Optional tag required on entering GameObjects. Empty matches any tag.")]
        private string _requiredTag = string.Empty;

        private readonly TriggerZoneState<Object> _occupants = new();
#if DXAUDIO_PHYSICS_3D
        private readonly List<Collider> _zoneColliders3D = new(2);
        private readonly List<Collider> _trackedZoneColliders3D = new(2);
#endif
#if DXAUDIO_PHYSICS_2D
        private readonly List<Collider2D> _zoneColliders2D = new(2);
        private readonly List<Collider2D> _trackedZoneColliders2D = new(2);
#endif
#if DXAUDIO_PHYSICS_3D || DXAUDIO_PHYSICS_2D
        private Func<Object, int> _overlapCounter;
#endif
        private MusicPlayer _duckOwner;
        private MusicDuckLease _duckLease = MusicDuckLease.None;
        private string _checkedTag;
        private int _lifecycleGeneration;
        private bool _checkedTagValid;
        private bool _hadZoneTriggerCollider;

        /// <summary>Releases any active duck lease held by this zone.</summary>
        public void ReleaseDuck()
        {
            MusicPlayer owner = _duckOwner;
            MusicDuckLease lease = _duckLease;
            _duckLease = MusicDuckLease.None;
            _duckOwner = null;
            if (!lease.IsValid || owner == null)
            {
                return;
            }

            _ = owner.Release(lease);
        }

        internal void HandleEnable()
        {
            if (!isActiveAndEnabled || !_occupants.IsOccupied)
            {
                return;
            }

            if (_hadZoneTriggerCollider)
            {
                int activeTriggers = CollectActiveZoneTriggerColliders();
                if (activeTriggers == 0)
                {
                    ClearZoneTriggerTracking();
                    _ = _occupants.Clear();
                    return;
                }

                SnapshotZoneTriggerColliders();
#if DXAUDIO_PHYSICS_3D || DXAUDIO_PHYSICS_2D
                _overlapCounter ??= CountOverlappingActiveZoneTriggers;
                _ = _occupants.ReconcileOverlaps(_overlapCounter, out _);
#endif
            }
            else
            {
                _ = _occupants.PruneInactive(SceneTriggerFilter.IsOccupantActive, out _);
            }

            MusicPlayer player = _player;
            MusicDuck duck = _duck;
            if (_occupants.IsOccupied && player != null && duck != null)
            {
                AcquireDuck(player, duck);
            }
        }

        internal void HandleTriggerEnter(Object occupant, GameObject other)
        {
            if (occupant == null || other == null || !gameObject.activeInHierarchy)
            {
                return;
            }

            bool alreadyTracked = _occupants.Contains(occupant);
            if (!alreadyTracked && !SceneTriggerFilter.Matches(other, _layerMask, _requiredTag, ref _checkedTag, ref _checkedTagValid))
            {
                return;
            }

            if (_occupants.IsOccupied && _hadZoneTriggerCollider)
            {
                ReconcileZoneTriggerColliders();
            }

            if (!_occupants.TryEnter(occupant, out bool becameOccupied, out _))
            {
                return;
            }

            if (becameOccupied)
            {
                int activeTriggers = CollectActiveZoneTriggerColliders();
                _hadZoneTriggerCollider = 0 < activeTriggers;
                if (_hadZoneTriggerCollider)
                {
                    SnapshotZoneTriggerColliders();
                }
            }
            else if (_hadZoneTriggerCollider && alreadyTracked)
            {
                _ = CollectActiveZoneTriggerColliders();
#if DXAUDIO_PHYSICS_3D || DXAUDIO_PHYSICS_2D
                int maxOverlaps = CountOverlappingActiveZoneTriggers(occupant);
                if (0 < maxOverlaps)
                {
                    _occupants.CapOverlapCount(occupant, maxOverlaps);
                }
#endif
            }

            MusicPlayer player = _player;
            MusicDuck duck = _duck;
            if (!becameOccupied || !isActiveAndEnabled || player == null || duck == null)
            {
                return;
            }

            AcquireDuck(player, duck);
        }

        internal void HandleTriggerExit(Object occupant)
        {
            if (!_occupants.TryExit(occupant, out bool becameEmpty))
            {
                return;
            }

            if (becameEmpty)
            {
                ClearZoneTriggerTracking();
                ReleaseDuck();
                return;
            }

            if (_hadZoneTriggerCollider && _occupants.Contains(occupant))
            {
                _ = CollectActiveZoneTriggerColliders();
#if DXAUDIO_PHYSICS_3D || DXAUDIO_PHYSICS_2D
                _overlapCounter ??= CountOverlappingActiveZoneTriggers;
                if (_occupants.ReconcileOverlaps(_overlapCounter, out bool becameEmptyAfterExit) && becameEmptyAfterExit)
                {
                    ClearZoneTriggerTracking();
                    ReleaseDuck();
                }
#endif
            }
        }

        internal void Tick()
        {
            if (!_occupants.IsOccupied)
            {
                return;
            }

            if (_hadZoneTriggerCollider && ReconcileZoneTriggerColliders())
            {
                return;
            }

            if (_occupants.PruneInactive(SceneTriggerFilter.IsOccupantActive, out bool becameEmpty) && becameEmpty)
            {
                ClearZoneTriggerTracking();
                ReleaseDuck();
            }
        }

        internal void HandleDisable()
        {
            ++_lifecycleGeneration;
            if (!gameObject.activeInHierarchy || enabled)
            {
                ClearZoneTriggerTracking();
                _ = _occupants.Clear();
            }

            ReleaseDuck();
        }

        internal void HandleDestroy()
        {
            ++_lifecycleGeneration;
            ClearZoneTriggerTracking();
            _ = _occupants.Clear();
            ReleaseDuck();
        }

        private bool ReconcileZoneTriggerColliders()
        {
            int activeTriggers = CollectActiveZoneTriggerColliders();
            if (activeTriggers == 0)
            {
                ClearZoneTriggerTracking();
                _ = _occupants.Clear();
                ReleaseDuck();
                return true;
            }

            bool lostTrigger = HasLostTrackedZoneTrigger();
            SnapshotZoneTriggerColliders();
            if (!lostTrigger)
            {
                return false;
            }

#if DXAUDIO_PHYSICS_3D || DXAUDIO_PHYSICS_2D
            _overlapCounter ??= CountOverlappingActiveZoneTriggers;
            if (_occupants.ReconcileOverlaps(_overlapCounter, out bool becameEmptyAfterShrink) && becameEmptyAfterShrink)
            {
                ClearZoneTriggerTracking();
                ReleaseDuck();
                return true;
            }
#endif
            return false;
        }

        private void AcquireDuck(MusicPlayer player, MusicDuck duck)
        {
            ReleaseDuck();
            int generation = _lifecycleGeneration;
            MusicDuckLease lease = player.Duck(duck, this);
            if (!lease.IsValid)
            {
                return;
            }

            if (_lifecycleGeneration != generation || !_occupants.IsOccupied || !isActiveAndEnabled)
            {
                if (player != null)
                {
                    _ = player.Release(lease);
                }

                return;
            }

            _duckOwner = player;
            _duckLease = lease;
        }

        private int CollectActiveZoneTriggerColliders()
        {
            int total = 0;
#if DXAUDIO_PHYSICS_3D
            total += SceneTriggerFilter.CollectActiveTriggerColliders3D(gameObject, _zoneColliders3D);
#endif
#if DXAUDIO_PHYSICS_2D
            total += SceneTriggerFilter.CollectActiveTriggerColliders2D(gameObject, _zoneColliders2D);
#endif
            return total;
        }

        private void SnapshotZoneTriggerColliders()
        {
#if DXAUDIO_PHYSICS_3D
            SceneTriggerFilter.CopyColliders(_zoneColliders3D, _trackedZoneColliders3D);
#endif
#if DXAUDIO_PHYSICS_2D
            SceneTriggerFilter.CopyColliders(_zoneColliders2D, _trackedZoneColliders2D);
#endif
        }

        private bool HasLostTrackedZoneTrigger()
        {
#if DXAUDIO_PHYSICS_3D
            if (SceneTriggerFilter.HasLostAnyTrigger(_trackedZoneColliders3D, _zoneColliders3D))
            {
                return true;
            }
#endif
#if DXAUDIO_PHYSICS_2D
            if (SceneTriggerFilter.HasLostAnyTrigger(_trackedZoneColliders2D, _zoneColliders2D))
            {
                return true;
            }
#endif
            return false;
        }

        private void ClearZoneTriggerTracking()
        {
            _hadZoneTriggerCollider = false;
#if DXAUDIO_PHYSICS_3D
            _zoneColliders3D.Clear();
            _trackedZoneColliders3D.Clear();
#endif
#if DXAUDIO_PHYSICS_2D
            _zoneColliders2D.Clear();
            _trackedZoneColliders2D.Clear();
#endif
        }

#if DXAUDIO_PHYSICS_3D || DXAUDIO_PHYSICS_2D
        private int CountOverlappingActiveZoneTriggers(Object occupant)
        {
            if (!SceneTriggerFilter.IsOccupantActive(occupant))
            {
                return 0;
            }

            int overlaps = 0;
#if DXAUDIO_PHYSICS_3D
            if (occupant is Collider)
            {
                return SceneTriggerFilter.CountOverlappingTriggers3D(occupant, _zoneColliders3D);
            }

            overlaps += _zoneColliders3D.Count;
#endif
#if DXAUDIO_PHYSICS_2D
            if (occupant is Collider2D)
            {
                return SceneTriggerFilter.CountOverlappingTriggers2D(occupant, _zoneColliders2D);
            }

            overlaps += _zoneColliders2D.Count;
#endif
            return overlaps;
        }
#endif

        private void OnValidate()
        {
            _checkedTag = null;
            _checkedTagValid = false;
        }

        private void OnEnable()
        {
            HandleEnable();
        }

        private void Update()
        {
            Tick();
        }

        private void OnDisable()
        {
            HandleDisable();
        }

        private void OnDestroy()
        {
            HandleDestroy();
        }

#if DXAUDIO_PHYSICS_3D
        private void OnTriggerEnter(Collider other)
        {
            HandleTriggerEnter(other, other != null ? other.gameObject : null);
        }

        private void OnTriggerExit(Collider other)
        {
            HandleTriggerExit(other);
        }
#endif

#if DXAUDIO_PHYSICS_2D
        private void OnTriggerEnter2D(Collider2D other)
        {
            HandleTriggerEnter(other, other != null ? other.gameObject : null);
        }

        private void OnTriggerExit2D(Collider2D other)
        {
            HandleTriggerExit(other);
        }
#endif
    }
}
