namespace WallstopStudios.DxAudio.Components
{
    using UnityEngine;
    using Object = UnityEngine.Object;
#if DXAUDIO_PHYSICS_3D || DXAUDIO_PHYSICS_2D
    using System;
    using System.Collections.Generic;
#endif

    /// <summary>Collider trigger zone that switches <see cref="MusicPlayer"/> context or holds a <see cref="MusicOverrideLease"/> while matching objects stay inside.</summary>
    /// <remarks>
    /// Tracks each entering collider so multi-collider objects hold one override until the last matching collider exits,
    /// is disabled, or is destroyed. Disabling or destroying the zone immediately releases its override lease.
    /// </remarks>
    [Icon("Packages/com.wallstop-studios.dxaudio/Editor/Icons/DxAudio.png")]
    [AddComponentMenu("Wallstop Studios/DxAudio/Music Trigger Zone")]
    public sealed class MusicTriggerZone : MonoBehaviour
    {
        /// <summary>The music player driven by this zone.</summary>
        public MusicPlayer Player
        {
            get => _player;
            set => _player = value;
        }

        /// <summary>Whether entering switches the context or holds a temporary override lease.</summary>
        public MusicTriggerZoneMode Mode
        {
            get => _mode;
            set => _mode = value;
        }

        /// <summary>Context name passed to <see cref="MusicPlayer.PlayContext(string, in MusicPlayOptions)"/>, or used to resolve a track when <see cref="OverrideTrack"/> is null.</summary>
        public string Context
        {
            get => _context;
            set => _context = value ?? string.Empty;
        }

        /// <summary>Track held while occupied in <see cref="MusicTriggerZoneMode.HoldOverride"/> mode.</summary>
        public MusicTrack OverrideTrack
        {
            get => _overrideTrack;
            set => _overrideTrack = value;
        }

        /// <summary>Optional fade-in duration override in seconds. Null uses the library's fade-in duration.</summary>
        public float? FadeInSeconds
        {
            get => _overrideFadeIn ? _fadeInSeconds : null;
            set
            {
                if (value.HasValue)
                {
                    _overrideFadeIn = true;
                    _fadeInSeconds = value.Value;
                }
                else
                {
                    _overrideFadeIn = false;
                }
            }
        }

        /// <summary>Optional fade-in ease override. Null uses the library's fade-in ease.</summary>
        public MusicEase? FadeInEase
        {
            get => _overrideFadeInEase ? _fadeInEase : null;
            set
            {
                if (value.HasValue)
                {
                    _overrideFadeInEase = true;
                    _fadeInEase = value.Value;
                }
                else
                {
                    _overrideFadeInEase = false;
                }
            }
        }

        /// <summary>Optional fade-out duration override in seconds. Null uses the library's fade-out duration.</summary>
        public float? FadeOutSeconds
        {
            get => _overrideFadeOut ? _fadeOutSeconds : null;
            set
            {
                if (value.HasValue)
                {
                    _overrideFadeOut = true;
                    _fadeOutSeconds = value.Value;
                }
                else
                {
                    _overrideFadeOut = false;
                }
            }
        }

        /// <summary>Optional fade-out ease override. Null uses the library's fade-out ease.</summary>
        public MusicEase? FadeOutEase
        {
            get => _overrideFadeOutEase ? _fadeOutEase : null;
            set
            {
                if (value.HasValue)
                {
                    _overrideFadeOutEase = true;
                    _fadeOutEase = value.Value;
                }
                else
                {
                    _overrideFadeOutEase = false;
                }
            }
        }

        /// <summary>Optional start offset override in seconds. Null uses the track's authored start time.</summary>
        public float? StartTimeSeconds
        {
            get => _overrideStartTime ? _startTimeSeconds : null;
            set
            {
                if (value.HasValue)
                {
                    _overrideStartTime = true;
                    _startTimeSeconds = value.Value;
                }
                else
                {
                    _overrideStartTime = false;
                }
            }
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

        /// <summary>The override lease currently held by this zone, or <see cref="MusicOverrideLease.None"/>.</summary>
        public MusicOverrideLease ActiveLease => _overrideLease;

        /// <summary>Whether this zone currently holds a live override lease on its player.</summary>
        public bool IsHoldingOverride => _overrideOwner != null && _overrideOwner.IsHeld(_overrideLease);

        [Header("Target")]
        [SerializeField]
        [Tooltip("MusicPlayer driven by this zone.")]
        private MusicPlayer _player;

        [SerializeField]
        [Tooltip("SwitchContext changes the player's context on entry; HoldOverride holds an override lease while occupied.")]
        private MusicTriggerZoneMode _mode = MusicTriggerZoneMode.SwitchContext;

        [SerializeField]
        [Tooltip("Context name for SwitchContext, or fallback library lookup for HoldOverride when Override Track is empty.")]
        private string _context = string.Empty;

        [SerializeField]
        [Tooltip("Track held in HoldOverride mode.")]
        private MusicTrack _overrideTrack;

        [Header("Filter")]
        [SerializeField]
        [Tooltip("Layers allowed to trigger this zone.")]
        private LayerMask _layerMask = ~0;

        [SerializeField]
        [Tooltip("Optional tag required on entering GameObjects. Empty matches any tag.")]
        private string _requiredTag = string.Empty;

        [Header("Transition Options")]
        [SerializeField]
        private bool _overrideFadeIn;

        [Min(0f)]
        [SerializeField]
        private float _fadeInSeconds;

        [SerializeField]
        private bool _overrideFadeInEase;

        [SerializeField]
        private MusicEase _fadeInEase = MusicEase.Linear;

        [SerializeField]
        private bool _overrideFadeOut;

        [Min(0f)]
        [SerializeField]
        private float _fadeOutSeconds;

        [SerializeField]
        private bool _overrideFadeOutEase;

        [SerializeField]
        private MusicEase _fadeOutEase = MusicEase.Linear;

        [SerializeField]
        private bool _overrideStartTime;

        [Min(0f)]
        [SerializeField]
        private float _startTimeSeconds;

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
        private MusicPlayer _overrideOwner;
        private MusicOverrideLease _overrideLease = MusicOverrideLease.None;
        private string _checkedTag;
        private int _lifecycleGeneration;
        private bool _checkedTagValid;
        private bool _hadZoneTriggerCollider;

        /// <summary>Builds <see cref="MusicPlayOptions"/> from this zone's configured transition overrides without allocating.</summary>
        public MusicPlayOptions BuildPlayOptions()
        {
            return new MusicPlayOptions
            {
                FadeInSeconds = _overrideFadeIn ? _fadeInSeconds : null,
                FadeInEase = _overrideFadeInEase ? _fadeInEase : null,
                FadeOutSeconds = _overrideFadeOut ? _fadeOutSeconds : null,
                FadeOutEase = _overrideFadeOutEase ? _fadeOutEase : null,
                StartTimeSeconds = _overrideStartTime ? _startTimeSeconds : null,
            };
        }

        /// <summary>Releases any active override lease held by this zone.</summary>
        public void ReleaseOverride()
        {
            MusicPlayer owner = _overrideOwner;
            MusicOverrideLease lease = _overrideLease;
            _overrideLease = MusicOverrideLease.None;
            _overrideOwner = null;
            if (!lease.IsValid || owner == null)
            {
                return;
            }

            _ = owner.ReleaseOverride(lease);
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
            if (_occupants.IsOccupied && player != null)
            {
                ApplyEntry(player, becameOccupied: true, isNewOccupant: true);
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

            if (!_occupants.TryEnter(occupant, out bool becameOccupied, out bool isNewOccupant))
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
            else if (_hadZoneTriggerCollider && !isNewOccupant)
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
            if (!isActiveAndEnabled || player == null)
            {
                return;
            }

            ApplyEntry(player, becameOccupied, isNewOccupant);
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
                ReleaseOverride();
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
                    ReleaseOverride();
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
                ReleaseOverride();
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

            ReleaseOverride();
        }

        internal void HandleDestroy()
        {
            ++_lifecycleGeneration;
            ClearZoneTriggerTracking();
            _ = _occupants.Clear();
            ReleaseOverride();
        }

        private bool ReconcileZoneTriggerColliders()
        {
            int activeTriggers = CollectActiveZoneTriggerColliders();
            if (activeTriggers == 0)
            {
                ClearZoneTriggerTracking();
                _ = _occupants.Clear();
                ReleaseOverride();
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
                ReleaseOverride();
                return true;
            }
#endif
            return false;
        }

        private void ApplyEntry(MusicPlayer player, bool becameOccupied, bool isNewOccupant)
        {
            MusicPlayOptions options = BuildPlayOptions();
            if (_mode == MusicTriggerZoneMode.SwitchContext)
            {
                if (isNewOccupant && !string.IsNullOrEmpty(_context))
                {
                    _ = player.PlayContext(_context, options);
                }

                return;
            }

            if (_mode != MusicTriggerZoneMode.HoldOverride || !becameOccupied)
            {
                return;
            }

            MusicTrack track = ResolveOverrideTrack(player);
            if (track == null)
            {
                return;
            }

            ReleaseOverride();
            int generation = _lifecycleGeneration;
            MusicOverrideLease lease = player.Override(track, options);
            if (!lease.IsValid)
            {
                return;
            }

            if (_lifecycleGeneration != generation || !_occupants.IsOccupied || !isActiveAndEnabled)
            {
                if (player != null)
                {
                    _ = player.ReleaseOverride(lease);
                }

                return;
            }

            _overrideOwner = player;
            _overrideLease = lease;
        }

        private MusicTrack ResolveOverrideTrack(MusicPlayer player)
        {
            if (_overrideTrack != null)
            {
                return _overrideTrack;
            }

            if (string.IsNullOrEmpty(_context))
            {
                return null;
            }

            MusicLibrary library = player.Library;
            if (library != null && library.TryGetTrack(_context, out MusicTrack track))
            {
                return track;
            }

            return null;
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
