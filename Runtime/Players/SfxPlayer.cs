namespace WallstopStudios.DxAudio
{
    using System;
    using System.Collections.Generic;
    using UnityEngine;

    /// <summary>A claim on one held voice, returned by <see cref="SfxPlayer.TryPlayLooping(SfxCue, out SfxLoopHandle)"/>.</summary>
    /// <remarks>
    /// The lease number makes stopping safe. A bare voice index would let an owner that stops twice, or stops
    /// after the voice was reused, silence whatever plays there now. The player advances the lease on every
    /// start and stop, so a stale handle matches nothing and stopping it does nothing.
    /// </remarks>
    public readonly struct SfxLoopHandle : IEquatable<SfxLoopHandle>
    {
        public readonly int voice;
        public readonly int lease;

        public SfxLoopHandle(int voice, int lease)
        {
            this.voice = voice;
            this.lease = lease;
        }

        public bool Equals(SfxLoopHandle other)
        {
            return voice == other.voice && lease == other.lease;
        }

        public override bool Equals(object obj)
        {
            return obj is SfxLoopHandle other && Equals(other);
        }

        public override int GetHashCode()
        {
            return (voice * 397) ^ lease;
        }
    }

    /// <summary>
    /// Plays sound effect cues on a fixed pool of voices, with priority, per-cue rate limits and no-repeat
    /// variant picks.
    /// </summary>
    /// <remarks>
    /// The voices are made once, as children, so playing a cue never allocates. A cue that finds no voice is
    /// dropped rather than queued: a late sound is a wrong sound. Wire a game's own events to
    /// <see cref="Play(SfxCue)"/>, and its sound settings to <see cref="Volume"/> and <see cref="Muted"/>.
    /// </remarks>
    [DisallowMultipleComponent]
    [AddComponentMenu("Wallstop Studios/DxAudio/Sfx Player")]
    public sealed class SfxPlayer : MonoBehaviour
    {
        /// <summary>Raised for every cue that did not play, and why.</summary>
        public event Action<SfxCue, SfxDropReason> CueDropped;

        /// <summary>The bank cues are looked up in, and the source of the voice count. Setting it rebuilds the voices.</summary>
        public SfxLibrary Library
        {
            get => _library;
            set
            {
                bool libraryChanged = !ReferenceEquals(_library, value);
                if (libraryChanged)
                {
                    _playback.ClearShuffleBags();
                }

                _library = value;
                BuildVoices(clearWarmClips: libraryChanged);
            }
        }

        /// <summary>Creates the random streams used to draw takes, pitch, and level.</summary>
        /// <remarks>
        /// Return a fresh, independently seeded generator for each seed. Set this before assigning the library,
        /// or change it to restart both streams without clearing take history or interrupting voices.
        /// A null factory, a null result, or a shared instance uses the default seeded generators instead.
        /// </remarks>
        public Func<int, ISfxRandom> RandomFactory
        {
            get => _randomFactory;
            set
            {
                if (0 < _voices.Length)
                {
                    _playback.SetSeed(PlaybackSeed(), value);
                }

                _randomFactory = value;
            }
        }

        /// <summary>The game's sound on/off setting. Muting keeps every voice's state, so loops resume on unmute.</summary>
        public bool Muted
        {
            get => _muted;
            set
            {
                _muted = value;
                foreach (AudioSource voice in _voices)
                {
                    if (voice != null)
                    {
                        voice.mute = value;
                    }
                }
            }
        }

        /// <summary>The game's sound level. It scales new and active voices and defaults to one.</summary>
        /// <remarks>Values clamp to the range [0, 1]. NaN leaves the level unchanged.</remarks>
        public float Volume
        {
            get => _volume;
            set
            {
                float volume = AudioMath.Clamp01(value);
                if (float.IsNaN(volume) || _volume == volume)
                {
                    return;
                }

                _volume = volume;
                ApplyVoiceVolumes();
            }
        }

        public AudioListener Listener
        {
            get => _listener;
            set => _listener = value;
        }

        /// <summary>The chain every voice runs after its cue's own. Setting it reaches the voices already built.</summary>
        public DspChainAsset BusChain
        {
            get => _busChain;
            set
            {
                _busChain = value;
                foreach (AudioFilterHost host in _hosts)
                {
                    if (host != null)
                    {
                        host.BusChain = value;
                    }
                }
            }
        }

        /// <summary>Whether every sounding voice is held at its playhead. Loops and leases are kept while paused.</summary>
        /// <remarks>
        /// A voice started during the pause waits at its start. A paused one-shot is not idle: a cue of equal or higher
        /// priority may reuse it, but a lower-priority cue is dropped instead, because the paused cue will resume.
        /// </remarks>
        public bool Paused
        {
            get => _paused;
            set
            {
                if (_paused == value)
                {
                    return;
                }

                _paused = value;
                for (int index = 0; index < _voices.Length; ++index)
                {
                    AudioSource voice = _voices[index];
                    if (voice == null)
                    {
                        continue;
                    }

                    if (value)
                    {
                        if (!voice.isPlaying)
                        {
                            continue;
                        }

                        voice.Pause();
                        _voicePaused[index] = true;
                    }
                    else
                    {
                        voice.UnPause();
                        _voicePaused[index] = false;
                    }
                }
            }
        }

        public int VoiceCount => _voices.Length;

        public int HeldVoiceCount => _heldCount;

        /// <summary>Every cue this player dropped, counted by reason. Reading it allocates nothing.</summary>
        public SfxDropCounts DropCounts => new(_droppedNotPlayable, _droppedThrottled, _droppedNoVoice, _droppedLoopLimit, _droppedWrongPlayMethod);

        /// <summary>Maximum PCM bytes retained by this player's warm synthetic clip cache.</summary>
        public long WarmClipCacheBudgetBytes
        {
            get => _playback.WarmClips.BudgetBytes;
            set => _playback.WarmClips.SetBudgetBytes(value);
        }

        /// <summary>Total PCM bytes currently retained by this player's warm synthetic clip cache.</summary>
        public long WarmClipCacheUsedBytes => _playback.WarmClips.UsedBytes;

        /// <summary>Number of rendered synthetic clips currently cached by this player.</summary>
        public int WarmClipCacheCount => _playback.WarmClips.Count;

        /// <summary>Number of evicted synthetic clips deferred from destruction while a live voice plays them.</summary>
        public int WarmClipCacheRetiredCount => _playback.WarmClips.RetiredCount;

        private float EffectiveVolume =>
#if UNITY_EDITOR
            _volume * _auditionGain;
#else
            _volume;
#endif

        [SerializeField]
        private SfxLibrary _library;

        [SerializeField]
        [Tooltip("Silences every voice while set. Cues still claim voices and rate limits, so loops resume on unmute.")]
        private bool _muted;

        [SerializeField]
        [Tooltip("The listener a centred cue is placed in front of. Empty uses the main camera's.")]
        private AudioListener _listener;

        [SerializeField]
        [Tooltip("A chain every voice runs after its cue's own, one voice at a time. It cannot hold the sum of the voices under a ceiling. Empty passes through.")]
        private DspChainAsset _busChain;

        private bool _paused;
        private Func<int, ISfxRandom> _randomFactory;

        private readonly SfxThrottle<SfxCue> _throttle = new();
        private readonly SfxPlaybackResolver _playback = new();

        private AudioSource[] _voices = Array.Empty<AudioSource>();
        private float[] _voiceGains = Array.Empty<float>();
        private float _volume = 1f;
        private AudioFilterHost[] _hosts = Array.Empty<AudioFilterHost>();
        private SfxVoiceState[] _states = Array.Empty<SfxVoiceState>();
        private SfxPriority[] _priorities = Array.Empty<SfxPriority>();
        private float[] _startedAt = Array.Empty<float>();
        private bool[] _held = Array.Empty<bool>();
        private bool[] _voicePaused = Array.Empty<bool>();
        private int[] _leases = Array.Empty<int>();
#if UNITY_EDITOR
        private float _auditionGain = 1f;
        private (int observed, int stolen)[] _observedPlays = Array.Empty<(int, int)>();
#endif
        private int _heldCount;
        private int _nextLease;
        private int _roundRobin;
        private int _droppedNotPlayable;
        private int _droppedThrottled;
        private int _droppedNoVoice;
        private int _droppedLoopLimit;
        private int _droppedWrongPlayMethod;
        private bool _subscribedLibraryUnload;
        private Func<AudioClip, bool> _clipInUsePredicate;

        private static void DestroyVoice(GameObject voice)
        {
            if (Application.isPlaying)
            {
                Destroy(voice);
            }
            else
            {
                DestroyImmediate(voice);
            }
        }

        /// <summary>What voice <paramref name="voice"/> is doing, for a diagnostic.</summary>
        /// <param name="lease">The loop lease when a looping cue holds the voice, otherwise zero.</param>
        /// <returns><see langword="false"/> when the pool has no such voice.</returns>
        public bool TryGetVoiceState(int voice, out SfxVoiceState state, out int lease)
        {
            return ReadVoiceState(voice, repairLostSound: true, out state, out lease);
        }

        /// <summary>Plays the cue the library lists under <paramref name="key"/>, flat.</summary>
        public bool Play(string key)
        {
#if UNITY_EDITOR
            using MixMonitorPerformanceCapture.PlayScope measurement = MixMonitorPerformanceCapture.MeasurePlay(this);
#endif
            return TryResolve(key, out SfxCue cue) && Play(cue);
        }

        /// <summary>Plays the cue the library lists under <paramref name="key"/>, at <paramref name="position"/>.</summary>
        public bool Play(string key, Vector3 position)
        {
#if UNITY_EDITOR
            using MixMonitorPerformanceCapture.PlayScope measurement = MixMonitorPerformanceCapture.MeasurePlay(this);
#endif
            return TryResolve(key, out SfxCue cue) && Play(cue, position);
        }

        /// <summary>Plays a one-shot cue, flat.</summary>
        /// <returns>Whether it started. <see cref="CueDropped"/> says why not.</returns>
        public bool Play(SfxCue cue)
        {
#if UNITY_EDITOR
            using MixMonitorPerformanceCapture.PlayScope measurement = MixMonitorPerformanceCapture.MeasurePlay(this);
#endif
            return TryStart(cue, looping: false, position: null, out _);
        }

        /// <summary>Plays a one-shot cue at <paramref name="position"/>. A cue with no spatial blend still plays flat.</summary>
        public bool Play(SfxCue cue, Vector3 position)
        {
#if UNITY_EDITOR
            using MixMonitorPerformanceCapture.PlayScope measurement = MixMonitorPerformanceCapture.MeasurePlay(this);
#endif
            return TryStart(cue, looping: false, position, out _);
        }

        /// <summary>Starts a looping cue that holds its voice until <see cref="StopLoop"/> is given the handle.</summary>
        public bool TryPlayLooping(SfxCue cue, out SfxLoopHandle handle)
        {
            return TryStart(cue, looping: true, position: null, out handle);
        }

        public bool TryPlayLooping(SfxCue cue, Vector3 position, out SfxLoopHandle handle)
        {
            return TryStart(cue, looping: true, position, out handle);
        }

        /// <summary>Stops the loop <paramref name="handle"/> holds. A stale handle stops nothing.</summary>
        /// <returns>Whether a loop was stopped.</returns>
        public bool StopLoop(in SfxLoopHandle handle)
        {
            int index = handle.voice;
            if (index < 0 || _voices.Length <= index || !_held[index] || _leases[index] != handle.lease)
            {
                return false;
            }

            Release(index);
            AudioSource voice = _voices[index];
            if (voice != null)
            {
                voice.Stop();
                voice.loop = false;
            }

            if (0 < _playback.WarmClips.RetiredCount)
            {
                _playback.FlushRetiredWarmClips();
            }

            return true;
        }

        /// <summary>Prepares shuffle storage, synthetic clips, and effects for a reference cue before it plays.</summary>
        /// <remarks>
        /// The pool prepares every cue its library lists. Call this for cues held by reference to move their first-use
        /// preparation out of the play call.
        /// </remarks>
        /// <returns><see langword="false" /> when the player has no voices to prepare or a synthetic take fails to render.</returns>
        public bool Warm(SfxCue cue)
        {
            if (cue == null || _voices.Length == 0)
            {
                return false;
            }

            bool warmed = _playback.Warm(cue);
            foreach (AudioFilterHost host in _hosts)
            {
                if (host != null)
                {
                    host.Warm(cue.Chain);
                    host.Warm(cue.Graph);
                }
            }

            return warmed;
        }

        /// <summary>Stops every voice, loops included, and forgets every rate limit and take.</summary>
        public void StopAll()
        {
            for (int index = 0; index < _voices.Length; ++index)
            {
                if (_held[index])
                {
                    Release(index);
                }

                AudioSource voice = _voices[index];
                if (voice != null)
                {
                    voice.Stop();
                    voice.loop = false;
                    _voicePaused[index] = false;
                }
            }

            _throttle.Clear();
            _playback.ClearHistory();
            if (0 < _playback.WarmClips.RetiredCount)
            {
                _playback.FlushRetiredWarmClips();
            }
        }

        /// <summary>Releases every hold whose voice or clip is gone, so it stops counting against the limit.</summary>
        /// <remarks>
        /// Unity clears a source's clip when that clip's asset is destroyed, and leaves the clip assigned when its audio
        /// data is unloaded. Both leave the source reporting playback with no sound. Without this sweep that voice stays
        /// held, and silent, for the rest of the session. It runs from <c>Update</c> and again before every play, so a
        /// released loop is freed within a frame.
        /// </remarks>
        internal void ReclaimLostHolds()
        {
            if (_heldCount == 0)
            {
                return;
            }

            for (int index = 0; index < _voices.Length; ++index)
            {
                if (!_held[index])
                {
                    continue;
                }

                AudioSource voice = _voices[index];
                if (!VoiceClip.HasLostSound(voice))
                {
                    continue;
                }

                Release(index);
                if (voice != null)
                {
                    voice.Stop();
                    voice.loop = false;
                    _voicePaused[index] = false;
                }
            }
        }

#if UNITY_EDITOR
        internal AudioSource GetMonitorSource(int index)
        {
            return _voices[index];
        }

        internal void SetAuditionGain(float gain)
        {
            if (_auditionGain == gain)
            {
                return;
            }

            _auditionGain = gain;
            ApplyVoiceVolumes();
        }

        internal bool TryObserveVoiceState(int voice, out SfxVoiceState state, out AudioClip clip, out float clipSeconds, out int playbackId, out int stolenPlaybackId)
        {
            bool found = ReadVoiceState(voice, repairLostSound: false, out state, out _);
            if (found && state.isUsable && !state.IsFree)
            {
                AudioSource source = _voices[voice];
                AudioClip current = source.clip;
                if (current != null)
                {
                    int currentPlaybackId = _leases[voice];
                    _observedPlays[voice].observed = currentPlaybackId;
                    clip = current;
                    clipSeconds = (float)source.timeSamples / current.frequency;
                    playbackId = currentPlaybackId;
                    stolenPlaybackId = _observedPlays[voice].stolen;
                    return true;
                }
            }

            clip = null;
            clipSeconds = 0f;
            playbackId = 0;
            stolenPlaybackId = found ? _observedPlays[voice].stolen : 0;
            return found;
        }
#endif

        private bool ReadVoiceState(int voice, bool repairLostSound, out SfxVoiceState state, out int lease)
        {
            if (voice < 0 || _voices.Length <= voice)
            {
                state = default;
                lease = 0;
                return false;
            }

            AudioSource source = _voices[voice];
            bool usable = source != null;
            if (repairLostSound && usable && VoiceClip.HasLostSound(source))
            {
                /*
                    A source whose clip was released, or whose data was unloaded while it played, reports playback
                    while it makes no sound. It is not busy, and it is silent, so stop it while the pool is being read
                    anyway.
                */
                source.Stop();
                _voicePaused[voice] = false;
            }

            state = new SfxVoiceState(usable, VoiceClip.IsSounding(source), _held[voice], _priorities[voice], _startedAt[voice], isPaused: usable && _voicePaused[voice]);
            lease = _held[voice] ? _leases[voice] : 0;
            return true;
        }

        private void Awake()
        {
            EnsureLibraryUnloadSubscription();
            if (_library != null && _voices.Length == 0)
            {
                BuildVoices();
            }
        }

        private void OnEnable()
        {
            EnsureLibraryUnloadSubscription();
        }

        private void OnDestroy()
        {
            if (_subscribedLibraryUnload)
            {
                SfxLibrary.LibraryUnloaded -= HandleLibraryUnloaded;
                _subscribedLibraryUnload = false;
            }

            CueDropped = null;
            DestroyVoices();
            _playback.SetClipInUsePredicate(null);
            _playback.ClearWarmClips();
        }

        private void Update()
        {
            ReclaimLostHolds();
            if (0 < _playback.WarmClips.RetiredCount)
            {
                _playback.FlushRetiredWarmClips();
            }
        }

        private bool TryResolve(string key, out SfxCue cue)
        {
            if (_library != null && _library.TryGetCue(key, out cue))
            {
                return true;
            }

            cue = null;
            return Drop(null, SfxDropReason.NotPlayable);
        }

        private bool TryStart(SfxCue cue, bool looping, Vector3? position, out SfxLoopHandle handle)
        {
            if (cue == null || !cue.IsPlayable)
            {
                handle = default;
                return Drop(cue, SfxDropReason.NotPlayable);
            }

            if (cue.IsLooping != looping)
            {
                handle = default;
                return Drop(cue, SfxDropReason.WrongPlayMethod);
            }

            if (_voices.Length == 0)
            {
                BuildVoices();
                if (_voices.Length == 0)
                {
                    handle = default;
                    return Drop(cue, SfxDropReason.NoVoice);
                }
            }

            /*
                A loop stands for a state, so it is never rate-limited: stopping and restarting one in a
                frame, or two owners starting the same hum together, must both get their loop.
            */
            double now = Time.unscaledTimeAsDouble;
            if (!looping && !_throttle.IsReady(cue, now, cue.MinimumIntervalSeconds))
            {
                handle = default;
                return Drop(cue, SfxDropReason.Throttled);
            }

            ReclaimLostHolds();

            int loopingLimit = _library != null ? _library.LoopingVoiceLimit : _voices.Length;
            if (looping && loopingLimit <= _heldCount)
            {
                handle = default;
                return Drop(cue, SfxDropReason.LoopLimit);
            }

            ReadStates();
            if (!SfxVoiceArbiter.TryChoose(_states, cue.Priority, _roundRobin, out int index, out bool interrupts))
            {
                handle = default;
                return Drop(cue, SfxDropReason.NoVoice);
            }

            if (!_playback.TryResolve(cue, out SfxPlayback play))
            {
                handle = default;
                return Drop(cue, SfxDropReason.NotPlayable);
            }

            if (!looping)
            {
                _ = _throttle.TryBegin(cue, now, cue.MinimumIntervalSeconds);
            }

            _roundRobin = index + 1;
            AudioSource voice = _voices[index];
            voice.Stop();
            Configure(index, cue, play, position);
            AudioFilterHost host = _hosts[index];
            if (host != null)
            {
                host.SetCueLowPass(play.LowPassHertz);
                /*
                    The chain is cleared here, not at stop: a voice is about to start a new play, and it must not
                    inherit the last one's delay line or envelope. The bus is cleared by the same assignment.
                    A cue the library does not list is built on this voice now, which is its first and only allocation;
                    a game that plays such a cue by reference can call Warm(cue) to move that cost off the play.
                */
                host.Chain = cue.Chain;
                host.Graph = cue.Graph;
            }
            _priorities[index] = cue.Priority;
            _startedAt[index] = (float)now;
#if UNITY_EDITOR
            // Keep the sampled victim even if more unobserved plays steal this slot before the next sample.
            if (interrupts && _observedPlays[index].observed == _leases[index])
            {
                _observedPlays[index].stolen = _leases[index];
            }
#endif
            _leases[index] = ++_nextLease;
            SfxLoopHandle started = default;
            if (looping)
            {
                _held[index] = true;
                ++_heldCount;
                started = new SfxLoopHandle(index, _leases[index]);
            }

            voice.Play();
            if (_paused)
            {
                voice.Pause();
                _voicePaused[index] = true;
            }

            handle = started;
            return true;
        }

        private void Configure(int index, SfxCue cue, SfxPlayback play, Vector3? position)
        {
            AudioSource voice = _voices[index];
            voice.clip = play.Clip;
            voice.time = play.StartSeconds;
            float gain = AudioMath.Clamp01(play.Volume);
            _voiceGains[index] = gain;
            voice.volume = gain * EffectiveVolume;
            voice.pitch = play.Pitch;
            voice.loop = cue.IsLooping;
            voice.mute = _muted;
            voice.ignoreListenerPause = cue.IgnoresListenerPause;
            voice.outputAudioMixerGroup =
                cue.MixerGroupOverride != null ? cue.MixerGroupOverride
                : _library != null ? _library.MixerGroup
                : null;

            bool placed = position.HasValue && cue.IsPositional;
            voice.spatialBlend = placed ? cue.SpatialBlend : 0f;
            if (!placed)
            {
                voice.transform.localPosition = Vector3.zero;
                return;
            }

            voice.minDistance = cue.FalloffStartUnits;
            voice.maxDistance = cue.FalloffEndUnits;
            voice.transform.position = cue.IsHeardCentred ? Centred(position.Value) : position.Value;
        }

        private void ApplyVoiceVolumes()
        {
            float volume = EffectiveVolume;
            int count = _voices.Length;
            for (int index = 0; index < count; ++index)
            {
                AudioSource voice = _voices[index];
                if (voice != null)
                {
                    voice.volume = _voiceGains[index] * volume;
                }
            }
        }

        /// <summary>The same distance from the listener as <paramref name="source"/>, straight ahead of it.</summary>
        private Vector3 Centred(Vector3 source)
        {
            AudioListener listener = _listener;
            if (listener == null)
            {
                Camera main = Camera.main;
                listener = main != null ? main.GetComponent<AudioListener>() : null;
            }

            if (listener == null)
            {
                return source;
            }

            Transform heardFrom = listener.transform;
            float distance = Vector3.Distance(source, heardFrom.position);
            return heardFrom.position + (heardFrom.forward * distance);
        }

        private void ReadStates()
        {
            for (int index = 0; index < _voices.Length; ++index)
            {
                _ = TryGetVoiceState(index, out _states[index], out _);
            }
        }

        private void Release(int index)
        {
            _held[index] = false;
            _voicePaused[index] = false;
            _heldCount--;
            _leases[index] = ++_nextLease;
        }

        private bool Drop(SfxCue cue, SfxDropReason reason)
        {
            CountDrop(reason);
            CueDropped?.Invoke(cue, reason);
            return false;
        }

        private void CountDrop(SfxDropReason reason)
        {
            switch (reason)
            {
                case SfxDropReason.NotPlayable:
                    ++_droppedNotPlayable;
                    break;
                case SfxDropReason.Throttled:
                    ++_droppedThrottled;
                    break;
                case SfxDropReason.NoVoice:
                    ++_droppedNoVoice;
                    break;
                case SfxDropReason.LoopLimit:
                    ++_droppedLoopLimit;
                    break;
                case SfxDropReason.WrongPlayMethod:
                    ++_droppedWrongPlayMethod;
                    break;
                default:
                    break;
            }
        }

        private void DestroyVoices()
        {
            foreach (AudioSource old in _voices)
            {
                if (old != null)
                {
                    DestroyVoice(old.gameObject);
                }
            }
        }

        private int PlaybackSeed()
        {
            return _library != null && _library.DrawSeed != 0 ? _library.DrawSeed : Environment.TickCount;
        }

        private void EnsureLibraryUnloadSubscription()
        {
            if (_clipInUsePredicate == null)
            {
                _clipInUsePredicate = IsClipBoundToLiveVoice;
                _playback.SetClipInUsePredicate(_clipInUsePredicate);
            }

            if (!_subscribedLibraryUnload)
            {
                SfxLibrary.LibraryUnloaded += HandleLibraryUnloaded;
                _subscribedLibraryUnload = true;
            }
        }

        private bool IsClipBoundToLiveVoice(AudioClip clip)
        {
            if (clip == null)
            {
                return false;
            }

            for (int index = 0; index < _voices.Length; ++index)
            {
                AudioSource voice = _voices[index];
                if (voice != null && voice.clip == clip && (voice.isPlaying || _held[index] || _voicePaused[index]))
                {
                    return true;
                }
            }

            return false;
        }

        private void HandleLibraryUnloaded(SfxLibrary unloaded)
        {
            if (ReferenceEquals(unloaded, _library))
            {
                _playback.ClearWarmClips(deferInUse: true);
            }
        }

        private void BuildVoices(bool clearWarmClips = false)
        {
            EnsureLibraryUnloadSubscription();
            DestroyVoices();
            if (clearWarmClips)
            {
                _playback.ClearWarmClips();
            }
            int count = _library != null ? _library.VoiceCount : 0;
            _voices = new AudioSource[count];
            _voiceGains = new float[count];
            _hosts = new AudioFilterHost[count];
            _states = new SfxVoiceState[count];
            _priorities = new SfxPriority[count];
            _startedAt = new float[count];
            _held = new bool[count];
            _voicePaused = new bool[count];
            _leases = new int[count];
#if UNITY_EDITOR
            _observedPlays = new (int, int)[count];
#endif
            _heldCount = 0;
            _roundRobin = 0;
            if (0 < count)
            {
                _playback.SetSeed(PlaybackSeed(), _randomFactory);
            }

            for (int index = 0; index < count; ++index)
            {
                /*
                    Never saved with a scene in edit mode. In Play mode the flag would hide the voices from
                    FindObjectsOfType, so a game's own pause-all could not reach them.
                */
                GameObject child = new($"Sfx Voice {index}") { hideFlags = Application.isPlaying ? HideFlags.None : HideFlags.DontSave };
                child.transform.SetParent(transform, worldPositionStays: false);
                AudioSource voice = child.AddComponent<AudioSource>();
                voice.playOnAwake = false;
                voice.rolloffMode = AudioRolloffMode.Linear;

                // A moving listener would otherwise pitch-bend every placed cue by its own speed.
                voice.dopplerLevel = 0f;
                voice.mute = _muted;
                _voices[index] = voice;

                // One host per voice, so a cue's chain shapes that source alone.
                AudioFilterHost host = child.AddComponent<AudioFilterHost>();
                host.BusChain = _busChain;
                host.PrepareCueLowPass();
                _hosts[index] = host;
            }

            WarmChains();
        }

        /// <summary>Prepares the bus and every listed cue's chain and graph on every voice, so a play of them allocates nothing.</summary>
        private void WarmChains()
        {
            IReadOnlyList<SfxCue> cues = _library != null ? _library.Cues : null;
            if (cues != null)
            {
                for (int index = 0; index < cues.Count; ++index)
                {
                    _playback.Warm(cues[index]);
                }
            }

            foreach (AudioFilterHost host in _hosts)
            {
                if (host == null)
                {
                    continue;
                }

                host.Warm(_busChain);
                if (cues == null)
                {
                    continue;
                }

                for (int cueIndex = 0; cueIndex < cues.Count; ++cueIndex)
                {
                    SfxCue cue = cues[cueIndex];
                    if (cue != null)
                    {
                        host.Warm(cue.Chain);
                        host.Warm(cue.Graph);
                    }
                }
            }
        }
    }
}
