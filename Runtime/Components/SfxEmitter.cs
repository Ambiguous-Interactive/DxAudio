namespace WallstopStudios.DxAudio.Components
{
    using UnityEngine;
    using UnityEngine.Audio;

    /// <summary>Plays a sound effect cue on an <see cref="SfxPlayer"/> from Unity lifecycle events, physics callbacks, or <see cref="Trigger()"/>.</summary>
    /// <remarks>
    /// Supports both one-shot and looping cues without per-trigger allocations. Assign <see cref="Cue"/> or
    /// <see cref="CueKey"/>, choose <see cref="TriggerEvent"/>, and configure <see cref="SfxPlayOptions"/> overrides
    /// in the Inspector. Looping cues release their held voice when stopped, disabled, destroyed, or re-triggered.
    /// </remarks>
    [Icon("Packages/com.wallstop-studios.dxaudio/Editor/Icons/DxAudio.png")]
    [AddComponentMenu("Wallstop Studios/DxAudio/Sfx Emitter")]
    public sealed class SfxEmitter : MonoBehaviour
    {
        /// <summary>The player that owns the voice pool this emitter plays on.</summary>
        public SfxPlayer Player
        {
            get => _player;
            set => _player = value;
        }

        /// <summary>The cue asset to play. When null, <see cref="CueKey"/> is looked up in the player's library.</summary>
        public SfxCue Cue
        {
            get => _cue;
            set => _cue = value;
        }

        /// <summary>The library key played when <see cref="Cue"/> is null.</summary>
        public string CueKey
        {
            get => _cueKey;
            set => _cueKey = value ?? string.Empty;
        }

        /// <summary>Which Unity event starts playback automatically.</summary>
        public SfxEmitterTrigger TriggerEvent
        {
            get => _triggerEvent;
            set => _triggerEvent = value;
        }

        /// <summary>When true, positional cues follow this GameObject's transform while playing instead of staying at the start position.</summary>
        public bool FollowTransform
        {
            get => _followTransform;
            set => _followTransform = value;
        }

        /// <summary>Multiplies the take's level for plays triggered by this emitter.</summary>
        public float VolumeScale
        {
            get => _volumeScale;
            set => _volumeScale = value;
        }

        /// <summary>Multiplies the take's pitch for plays triggered by this emitter.</summary>
        public float PitchScale
        {
            get => _pitchScale;
            set => _pitchScale = value;
        }

        /// <summary>Stereo pan from -1 (left) to 1 (right).</summary>
        public float PanStereo
        {
            get => _panStereo;
            set => _panStereo = value;
        }

        /// <summary>Optional low-pass cutoff in hertz. Zero keeps the cue's authored brightness.</summary>
        public float LowPassHertz
        {
            get => _lowPassHertz;
            set => _lowPassHertz = value;
        }

        /// <summary>Optional mixer group override for plays from this emitter.</summary>
        public AudioMixerGroup MixerGroupOverride
        {
            get => _mixerGroupOverride;
            set => _mixerGroupOverride = value;
        }

        /// <summary>Optional priority override for plays from this emitter. Null uses the cue's priority.</summary>
        public SfxPriority? PriorityOverride
        {
            get => _overridePriority ? _priorityOverride : null;
            set
            {
                if (value.HasValue)
                {
                    _overridePriority = true;
                    _priorityOverride = value.Value;
                }
                else
                {
                    _overridePriority = false;
                }
            }
        }

        /// <summary>Optional gameplay context tag filter. Null draws from every take; empty string selects untagged takes.</summary>
        public string Context
        {
            get => _filterByContext ? (_context ?? string.Empty) : null;
            set
            {
                if (value != null)
                {
                    _filterByContext = true;
                    _context = value;
                }
                else
                {
                    _filterByContext = false;
                    _context = string.Empty;
                }
            }
        }

        /// <summary>Seconds to wait before playback starts.</summary>
        public float DelaySeconds
        {
            get => _delaySeconds;
            set => _delaySeconds = value;
        }

        /// <summary>Seconds over which the level rises from silence when playback starts.</summary>
        public float FadeInSeconds
        {
            get => _fadeInSeconds;
            set => _fadeInSeconds = value;
        }

        /// <summary>Ease curve for the fade-in.</summary>
        public MusicEase FadeInEase
        {
            get => _fadeInEase;
            set => _fadeInEase = value;
        }

        /// <summary>Optional explicit take index in <see cref="SfxCue.Variants"/>. Null draws a take normally.</summary>
        public int? VariantIndex
        {
            get => _overrideVariantIndex ? _variantIndex : null;
            set
            {
                if (value.HasValue)
                {
                    _overrideVariantIndex = true;
                    _variantIndex = value.Value;
                }
                else
                {
                    _overrideVariantIndex = false;
                }
            }
        }

        /// <summary>Optional DSP chain used when <see cref="ChainMode"/> replaces or appends to the cue's chain.</summary>
        public DspChainAsset Chain
        {
            get => _chain;
            set => _chain = value;
        }

        /// <summary>How <see cref="Chain"/> combines with the cue's chain.</summary>
        public SfxDspOverrideMode ChainMode
        {
            get => _chainMode;
            set => _chainMode = value;
        }

        /// <summary>Optional DSP graph used when <see cref="GraphMode"/> replaces the cue's graph.</summary>
        public DspGraphAsset Graph
        {
            get => _graph;
            set => _graph = value;
        }

        /// <summary>How <see cref="Graph"/> combines with the cue's graph.</summary>
        public SfxDspOverrideMode GraphMode
        {
            get => _graphMode;
            set => _graphMode = value;
        }

        /// <summary>Layers allowed to fire <see cref="SfxEmitterTrigger.OnTriggerEnter"/> or <see cref="SfxEmitterTrigger.OnCollisionEnter"/>.</summary>
        public LayerMask LayerMask
        {
            get => _layerMask;
            set => _layerMask = value;
        }

        /// <summary>Optional tag required on entering or colliding GameObjects. Empty matches any tag.</summary>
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

        /// <summary>Whether <c>OnDisable</c> stops the emitter's active voice using <see cref="FadeOutSeconds"/> and <see cref="FadeOutEase"/>.</summary>
        public bool StopOnDisable
        {
            get => _stopOnDisable;
            set => _stopOnDisable = value;
        }

        /// <summary>Whether <c>OnDestroy</c> stops an active one-shot voice. Held loops always stop on destroy so voices are never leaked.</summary>
        public bool StopOnDestroy
        {
            get => _stopOnDestroy;
            set => _stopOnDestroy = value;
        }

        /// <summary>Fade-out duration in seconds when stopping via <see cref="Stop()"/>, <c>OnDisable</c>, or <c>OnDestroy</c>.</summary>
        public float FadeOutSeconds
        {
            get => _fadeOutSeconds;
            set => _fadeOutSeconds = value;
        }

        /// <summary>Ease curve for the fade-out.</summary>
        public MusicEase FadeOutEase
        {
            get => _fadeOutEase;
            set => _fadeOutEase = value;
        }

        /// <summary>The handle of the most recent voice started by this emitter.</summary>
        public SfxVoiceHandle ActiveHandle => _activeHandle;

        /// <summary>Whether this emitter's most recent voice is currently sounding.</summary>
        public bool IsPlaying => _activeOwner != null && _activeOwner.IsPlaying(_activeHandle);

        /// <summary>Whether this emitter currently holds a looping voice.</summary>
        public bool IsLoopHeld => _activeOwner != null && _activeOwner.IsLoopHeld(_activeHandle);

        [Header("Target")]
        [SerializeField]
        [Tooltip("Player that owns the voice pool this emitter plays on.")]
        private SfxPlayer _player;

        [SerializeField]
        [Tooltip("Cue asset to play. Leave empty to look up Cue Key in the player's library.")]
        private SfxCue _cue;

        [SerializeField]
        [Tooltip("Library key played when Cue is not assigned.")]
        private string _cueKey = string.Empty;

        [Header("Trigger")]
        [SerializeField]
        [Tooltip("Unity event that plays this emitter automatically.")]
        private SfxEmitterTrigger _triggerEvent = SfxEmitterTrigger.OnEnable;

        [SerializeField]
        [Tooltip("Layers that can fire OnTriggerEnter or OnCollisionEnter.")]
        private LayerMask _layerMask = ~0;

        [SerializeField]
        [Tooltip("Optional tag required on the other GameObject for trigger or collision events. Empty matches any tag.")]
        private string _requiredTag = string.Empty;

        [Header("Playback Options")]
        [SerializeField]
        [Tooltip("Follow this GameObject's transform while a positional cue plays instead of playing at its starting position.")]
        private bool _followTransform;

        [Range(0f, 1f)]
        [SerializeField]
        private float _volumeScale = 1f;

        [Range(0.125f, 3f)]
        [SerializeField]
        private float _pitchScale = 1f;

        [Range(-1f, 1f)]
        [SerializeField]
        private float _panStereo;

        [Min(0f)]
        [SerializeField]
        [Tooltip("Optional low-pass cutoff in Hz. Zero keeps the cue's authored brightness.")]
        private float _lowPassHertz;

        [SerializeField]
        private AudioMixerGroup _mixerGroupOverride;

        [SerializeField]
        private bool _overridePriority;

        [SerializeField]
        private SfxPriority _priorityOverride = SfxPriority.Medium;

        [SerializeField]
        private bool _filterByContext;

        [SerializeField]
        private string _context = string.Empty;

        [Min(0f)]
        [SerializeField]
        private float _delaySeconds;

        [Min(0f)]
        [SerializeField]
        private float _fadeInSeconds;

        [SerializeField]
        private MusicEase _fadeInEase = MusicEase.Linear;

        [SerializeField]
        private bool _overrideVariantIndex;

        [Min(0)]
        [SerializeField]
        private int _variantIndex;

        [SerializeField]
        private DspChainAsset _chain;

        [SerializeField]
        private SfxDspOverrideMode _chainMode = SfxDspOverrideMode.UseCue;

        [SerializeField]
        private DspGraphAsset _graph;

        [SerializeField]
        private SfxDspOverrideMode _graphMode = SfxDspOverrideMode.UseCue;

        [Header("Stop")]
        [SerializeField]
        [Tooltip("Stop the active voice when this component is disabled.")]
        private bool _stopOnDisable = true;

        [SerializeField]
        [Tooltip("Stop an active one-shot when this component is destroyed. Held loops always stop on destroy.")]
        private bool _stopOnDestroy = true;

        [Min(0f)]
        [SerializeField]
        [Tooltip("Fade-out seconds applied by Stop(), OnDisable, and OnDestroy.")]
        private float _fadeOutSeconds;

        [SerializeField]
        private MusicEase _fadeOutEase = MusicEase.OutSine;

        private SfxPlayer _activeOwner;
        private SfxVoiceHandle _activeHandle = SfxVoiceHandle.Invalid;
        private string _checkedTag;
        private int _lifecycleGeneration;
        private bool _checkedTagValid;
        private bool _destroyed;
        private bool _triggering;

        /// <summary>Builds <see cref="SfxPlayOptions"/> from this emitter's configured fields without allocating.</summary>
        public SfxPlayOptions BuildPlayOptions()
        {
            SfxPlayOptions options = new()
            {
                VolumeScale = _volumeScale,
                PitchScale = _pitchScale,
                PanStereo = _panStereo,
                LowPassHertz = _lowPassHertz,
                MixerGroupOverride = _mixerGroupOverride,
                PriorityOverride = _overridePriority ? _priorityOverride : null,
                Context = _filterByContext ? (_context ?? string.Empty) : null,
                DelaySeconds = _delaySeconds,
                FadeInSeconds = _fadeInSeconds,
                FadeInEase = _fadeInEase,
                VariantIndex = _overrideVariantIndex ? _variantIndex : null,
                Chain = _chain,
                ChainMode = _chainMode,
                Graph = _graph,
                GraphMode = _graphMode,
            };

            if (_followTransform)
            {
                options.FollowTarget = transform;
            }
            else
            {
                options.Position = transform.position;
            }

            return options;
        }

        /// <summary>Plays the configured cue or key using this emitter's play options. Bindable from a UnityEvent.</summary>
        public void Trigger()
        {
            _ = TryTrigger();
        }

        /// <summary>Plays the configured cue or key using this emitter's play options.</summary>
        /// <returns>Whether a voice started.</returns>
        public bool TryTrigger()
        {
            SfxPlayOptions options = BuildPlayOptions();
            return TryTrigger(options);
        }

        /// <summary>Plays the configured cue or key with caller-supplied <paramref name="options"/>.</summary>
        /// <returns>Whether a voice started.</returns>
        public bool TryTrigger(in SfxPlayOptions options)
        {
            if (_triggering || _destroyed || (_stopOnDisable && !isActiveAndEnabled))
            {
                return false;
            }

            SfxPlayer player = _player;
            if (player == null)
            {
                return false;
            }

            _triggering = true;
            try
            {
                SfxCue targetCue = ResolveCue(player, out bool hasKeyFallback);
                if (targetCue == null)
                {
                    if (hasKeyFallback)
                    {
                        // Report unresolved keys to the player without stopping an already-playing loop on this emitter.
                        _ = player.TryPlay(_cueKey, options, out _);
                    }

                    return false;
                }

                bool isLoop = targetCue.IsLooping;
                if (isLoop && !gameObject.activeInHierarchy)
                {
                    // Unity does not invoke OnDestroy on never-activated GameObjects, so refuse loops that could leak forever.
                    return false;
                }

                if (_activeOwner != null && _activeOwner.IsLoopHeld(_activeHandle))
                {
                    // Release any held loop before overwriting _activeHandle so cue switches and loop-limit re-triggers never leak voices.
                    _activeOwner.Stop(_activeHandle);
                    _activeHandle = SfxVoiceHandle.Invalid;
                    _activeOwner = null;
                }

                int generation = _lifecycleGeneration;
                SfxVoiceHandle handle;
                bool started = isLoop ? player.TryPlayLooping(targetCue, options, out handle) : player.TryPlay(targetCue, options, out handle);
                if (!started)
                {
                    return false;
                }

                if (_destroyed)
                {
                    if (_stopOnDestroy || player.IsLoopHeld(handle))
                    {
                        _ = player.Stop(handle, _fadeOutSeconds, _fadeOutEase);
                    }

                    return false;
                }

                if ((_lifecycleGeneration != generation || !isActiveAndEnabled) && _stopOnDisable)
                {
                    _ = player.Stop(handle, _fadeOutSeconds, _fadeOutEase);
                    return false;
                }

                _activeOwner = player;
                _activeHandle = handle;
                return true;
            }
            finally
            {
                _triggering = false;
            }
        }

        /// <summary>Stops this emitter's active voice using <see cref="FadeOutSeconds"/> and <see cref="FadeOutEase"/>. Bindable from a UnityEvent.</summary>
        public void Stop()
        {
            _ = TryStop();
        }

        /// <summary>Stops this emitter's active voice using <see cref="FadeOutSeconds"/> and <see cref="FadeOutEase"/>.</summary>
        /// <returns>Whether an active voice was stopped.</returns>
        public bool TryStop()
        {
            return TryStop(_fadeOutSeconds, _fadeOutEase);
        }

        /// <summary>Stops this emitter's active voice with the given fade duration and ease.</summary>
        /// <returns>Whether an active voice was stopped.</returns>
        public bool TryStop(float fadeOutSeconds, MusicEase ease = MusicEase.OutSine)
        {
            SfxPlayer owner = _activeOwner;
            SfxVoiceHandle handle = _activeHandle;
            if (owner == null)
            {
                _activeHandle = SfxVoiceHandle.Invalid;
                return false;
            }

            bool stopped = owner.Stop(handle, fadeOutSeconds, ease);
            if (ReferenceEquals(_activeOwner, owner) && _activeHandle.Equals(handle) && (!stopped || !owner.IsPlaying(handle)))
            {
                _activeHandle = SfxVoiceHandle.Invalid;
                _activeOwner = null;
            }

            return stopped;
        }

        internal void HandleEnable()
        {
            if (_triggerEvent == SfxEmitterTrigger.OnEnable)
            {
                _ = TryTrigger();
            }
        }

        internal void HandleStart()
        {
            if (_triggerEvent == SfxEmitterTrigger.Start)
            {
                _ = TryTrigger();
            }
        }

        internal void HandleTriggerEnter(GameObject other)
        {
            if (!isActiveAndEnabled || _triggerEvent != SfxEmitterTrigger.OnTriggerEnter)
            {
                return;
            }

            if (SceneTriggerFilter.Matches(other, _layerMask, _requiredTag, ref _checkedTag, ref _checkedTagValid))
            {
                _ = TryTrigger();
            }
        }

        internal void HandleCollisionEnter(GameObject other)
        {
            if (!isActiveAndEnabled || _triggerEvent != SfxEmitterTrigger.OnCollisionEnter)
            {
                return;
            }

            if (SceneTriggerFilter.Matches(other, _layerMask, _requiredTag, ref _checkedTag, ref _checkedTagValid))
            {
                _ = TryTrigger();
            }
        }

        internal void HandleDisable()
        {
            ++_lifecycleGeneration;
            if (_stopOnDisable)
            {
                _ = TryStop(_fadeOutSeconds, _fadeOutEase);
            }
        }

        internal void HandleDestroy()
        {
            _destroyed = true;
            ++_lifecycleGeneration;
            if (_stopOnDestroy)
            {
                _ = TryStop(_fadeOutSeconds, _fadeOutEase);
            }
            else if (_activeOwner != null && _activeOwner.IsLoopHeld(_activeHandle))
            {
                _ = _activeOwner.Stop(_activeHandle, _fadeOutSeconds, _fadeOutEase);
            }

            _activeHandle = SfxVoiceHandle.Invalid;
            _activeOwner = null;
        }

        private SfxCue ResolveCue(SfxPlayer player, out bool hasKeyFallback)
        {
            if (_cue != null)
            {
                hasKeyFallback = false;
                return _cue;
            }

            if (string.IsNullOrEmpty(_cueKey))
            {
                hasKeyFallback = false;
                return null;
            }

            SfxLibrary library = player.Library;
            if (library != null && library.TryGetCue(_cueKey, out SfxCue lookedUp))
            {
                hasKeyFallback = false;
                return lookedUp;
            }

            hasKeyFallback = true;
            return null;
        }

        private void OnValidate()
        {
            _checkedTag = null;
            _checkedTagValid = false;
        }

        private void OnEnable()
        {
            HandleEnable();
        }

        private void Start()
        {
            HandleStart();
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
            HandleTriggerEnter(other != null ? other.gameObject : null);
        }

        private void OnCollisionEnter(Collision collision)
        {
            HandleCollisionEnter(collision != null ? collision.gameObject : null);
        }
#endif

#if DXAUDIO_PHYSICS_2D
        private void OnTriggerEnter2D(Collider2D other)
        {
            HandleTriggerEnter(other != null ? other.gameObject : null);
        }

        private void OnCollisionEnter2D(Collision2D collision)
        {
            HandleCollisionEnter(collision != null ? collision.gameObject : null);
        }
#endif
    }
}
