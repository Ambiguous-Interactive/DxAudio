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
                _invalidTagCache = null;
            }
        }

        /// <summary>Whether at least one matching occupant is currently tracked inside this zone.</summary>
        public bool IsOccupied => _occupants.IsOccupied;

        /// <summary>Number of matching occupants currently tracked inside this zone.</summary>
        public int OccupantCount => _occupants.Count;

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
#endif
#if DXAUDIO_PHYSICS_2D
        private readonly List<Collider2D> _zoneColliders2D = new(2);
#endif
#if DXAUDIO_PHYSICS_3D || DXAUDIO_PHYSICS_2D
        private Func<Object, bool> _overlapCheck;
#endif
        private MusicPlayer _duckOwner;
        private MusicDuckLease _duckLease = MusicDuckLease.None;
        private string _invalidTagCache;
        private int _lifecycleGeneration;
        private int _activeZoneTriggerCount;
        private bool _hadZoneTriggerCollider;

        /// <summary>Releases any active duck lease held by this zone.</summary>
        public void ReleaseDuck()
        {
            if (!_duckLease.IsValid)
            {
                _duckOwner = null;
                return;
            }

            if (_duckOwner != null)
            {
                _ = _duckOwner.Release(_duckLease);
            }

            _duckLease = MusicDuckLease.None;
            _duckOwner = null;
        }

        internal void HandleTriggerEnter(Object occupant, GameObject other)
        {
            MusicPlayer player = _player;
            MusicDuck duck = _duck;
            if (!isActiveAndEnabled || occupant == null || other == null || player == null || duck == null)
            {
                return;
            }

            if (!SceneTriggerFilter.Matches(other, _layerMask, _requiredTag, ref _invalidTagCache))
            {
                return;
            }

            if (!_occupants.TryEnter(occupant, out bool becameOccupied, out _))
            {
                return;
            }

            if (!becameOccupied)
            {
                if (_hadZoneTriggerCollider)
                {
                    int currentTriggers = CountActiveZoneTriggerColliders();
                    if (_activeZoneTriggerCount < currentTriggers)
                    {
                        _activeZoneTriggerCount = currentTriggers;
                    }
                }

                return;
            }

            _activeZoneTriggerCount = CountActiveZoneTriggerColliders();
            _hadZoneTriggerCollider = 0 < _activeZoneTriggerCount;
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

        internal void HandleTriggerExit(Object occupant)
        {
            if (_occupants.TryExit(occupant, out bool becameEmpty) && becameEmpty)
            {
                _hadZoneTriggerCollider = false;
                _activeZoneTriggerCount = 0;
                ReleaseDuck();
            }
        }

        internal void Tick()
        {
            if (!_occupants.IsOccupied)
            {
                return;
            }

            if (_hadZoneTriggerCollider)
            {
                int activeTriggers = CountActiveZoneTriggerColliders();
                if (activeTriggers == 0)
                {
                    _hadZoneTriggerCollider = false;
                    _activeZoneTriggerCount = 0;
                    _ = _occupants.Clear();
                    ReleaseDuck();
                    return;
                }

                if (activeTriggers < _activeZoneTriggerCount)
                {
                    _activeZoneTriggerCount = activeTriggers;
                    _occupants.ClampOverlapCounts(activeTriggers);
#if DXAUDIO_PHYSICS_3D || DXAUDIO_PHYSICS_2D
                    _overlapCheck ??= IsStillOverlappingActiveZoneTrigger;
                    if (_occupants.PruneInactive(_overlapCheck, out bool becameEmptyAfterShrink) && becameEmptyAfterShrink)
                    {
                        _hadZoneTriggerCollider = false;
                        _activeZoneTriggerCount = 0;
                        ReleaseDuck();
                        return;
                    }
#endif
                }
                else
                {
                    _activeZoneTriggerCount = activeTriggers;
                }
            }

            if (_occupants.PruneInactive(SceneTriggerFilter.IsOccupantActive, out bool becameEmpty) && becameEmpty)
            {
                _hadZoneTriggerCollider = false;
                _activeZoneTriggerCount = 0;
                ReleaseDuck();
            }
        }

        internal void HandleDisable()
        {
            ++_lifecycleGeneration;
            _hadZoneTriggerCollider = false;
            _activeZoneTriggerCount = 0;
            _ = _occupants.Clear();
            ReleaseDuck();
        }

        internal void HandleDestroy()
        {
            ++_lifecycleGeneration;
            _hadZoneTriggerCollider = false;
            _activeZoneTriggerCount = 0;
            _ = _occupants.Clear();
            ReleaseDuck();
        }

        private int CountActiveZoneTriggerColliders()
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

#if DXAUDIO_PHYSICS_3D || DXAUDIO_PHYSICS_2D
        private bool IsStillOverlappingActiveZoneTrigger(Object occupant)
        {
            if (!SceneTriggerFilter.IsOccupantActive(occupant))
            {
                return false;
            }

#if DXAUDIO_PHYSICS_3D
            if (!SceneTriggerFilter.OverlapsAnyTrigger3D(occupant, _zoneColliders3D))
            {
                return false;
            }
#endif
#if DXAUDIO_PHYSICS_2D
            if (!SceneTriggerFilter.OverlapsAnyTrigger2D(occupant, _zoneColliders2D))
            {
                return false;
            }
#endif
            return true;
        }
#endif

        private void OnValidate()
        {
            _invalidTagCache = null;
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
