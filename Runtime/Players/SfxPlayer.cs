namespace WallstopStudios.DxAudio
{
    using System;
    using System.Collections.Generic;
    using System.Runtime.CompilerServices;
    using UnityEngine;
    using UnityEngine.Audio;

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
    [Icon("Packages/com.wallstop-studios.dxaudio/Editor/Icons/DxAudio.png")]
    [AddComponentMenu("Wallstop Studios/DxAudio/Sfx Player")]
    public sealed class SfxPlayer : MonoBehaviour
    {
        private const int DefaultCuePrewarmSlots = 2;

        /// <summary>Reports why a cue did not play. Drops inside a handler still count but do not call it recursively.</summary>
        public event Action<SfxCue, SfxDropReason> CueDropped;

        /// <summary>Reports each play that ended, once, with its handle and its cue.</summary>
        /// <remarks>
        /// A play ends when its sound finishes or stops, or when another cue takes its voice. The player reports it in its next update, so a
        /// handler can play and stop sounds. An error in a handler is logged. It hides that end from the handlers
        /// after it, and the other ends still get their reports. A loop that fades out ends when it is silent, and a driven loop does not end
        /// between its passes. A GameObject that goes inactive ends its plays, and the player reports them when it is active again. A held driven
        /// loop does not end then, and <see cref="RestartLoop"/> plays it again.
        /// A destroyed player reports nothing more.
        /// </remarks>
        public event Action<SfxVoiceHandle, SfxCue> VoiceStopped;

        // Unity starts voices on the main thread. One sequence separates claims across players and pool rebuilds.
        private static long _nextLease;

        // Passed by reference, so a flat play copies no options.
        private static readonly SfxPlayOptions AsAuthored = new();

        /// <summary>The bank cues are looked up in, and the source of the voice count. Setting it rebuilds the voices.</summary>
        /// <remarks>
        /// A change during a draw or effect setup cancels the pending play. A change while building the
        /// voices discards the partial pool and builds the replacement. If that bank changes again, the next
        /// play prepares it. A factory exception reaches the caller and leaves no partial voices.
        /// In Edit mode, set the library to null before destroying the player to release the pool and its event handlers.
        /// </remarks>
        public SfxLibrary Library
        {
            get => _library;
            set
            {
                bool libraryChanged = !ReferenceEquals(_library, value);
                _library = value;
                if (_preparing)
                {
                    // Finish the current draw on its original streams before seeding the new bank.
                    _rebuildPending = true;
                    return;
                }
                BuildVoices(clearWarmClips: libraryChanged);
            }
        }

        /// <summary>Creates the random streams used to draw takes, pitch, and level.</summary>
        /// <remarks>
        /// Return a fresh, independently seeded generator for each seed. Set this before assigning the library,
        /// or change it to restart both streams without clearing take history or interrupting voices.
        /// Starting a sound on this player from inside a factory or draw reports <see cref="SfxDropReason.NoVoice"/>.
        /// Setting a new factory during setup leaves the current streams intact. The next play prepares the new
        /// streams before drawing a take. If that factory replaces itself again, the play reports NoVoice.
        /// A null factory, a null result, or a shared instance uses the default seeded generators instead.
        /// </remarks>
        public Func<int, ISfxRandom> RandomFactory
        {
            get => _randomFactory;
            set
            {
                if (_preparing || _voices.Length == 0)
                {
                    // A draw must finish on the streams it started with. Never call a factory recursively.
                    _randomFactory = value;
                    _seedPending = _preparing;
                    return;
                }

                SfxLibrary selected = _library;
                _preparing = true;
                try
                {
                    SeedStreams(value);
                }
                finally
                {
                    _ = FinishSetup(selected);
                }
            }
        }

        /// <summary>Whether to draw and discard a take before pitch when a cue follows its leader's take. Defaults to false.</summary>
        /// <remarks>
        /// Enable this to keep seeded take and pitch draws in pairs when <see cref="SfxCue.FollowsTakeOf"/> finds a match.
        /// An explicit <see cref="SfxPlayOptions.VariantIndex"/> still skips the take draw.
        /// </remarks>
        public bool ConsumeTakeDrawOnFollow
        {
            get => _playback.ConsumeTakeDrawOnFollow;
            set => _playback.ConsumeTakeDrawOnFollow = value;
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

        /// <summary>Scales the pitch and speed of new and active voices, such as 0.5 for slow motion. Defaults to one.</summary>
        /// <remarks>Values clamp as in <see cref="AudioPitchMath.ClampPitchScale"/>, and Unity limits the pitch of each voice to 3. NaN leaves the pitch unchanged.</remarks>
        public float Pitch
        {
            get => _pitch;
            set
            {
                if (float.IsNaN(value))
                {
                    return;
                }

                _pitch = AudioPitchMath.ClampPitchScale(value);
                for (int index = 0; index < _voices.Length; ++index)
                {
                    AudioSource voice = _voices[index];
                    if (voice != null)
                    {
                        voice.pitch = _plays[index].Pitch * _pitch;
                    }
                }
            }
        }

        public AudioListener Listener
        {
            get => _listener;
            set
            {
                _listener = value;
                _fallbackListener = null;
            }
        }

        /// <summary>The chain every voice runs after its cue's own. Setting it reaches the voices already built.</summary>
        /// <remarks>
        /// Every voice prepares a new bus before any switches. If a factory requests a different bus,
        /// the player prepares that one instead. A further change waits for the next play.
        /// A factory exception reaches the caller. Voices keep their current bus. The next play tries
        /// a replacement requested by the factory, but retrying the failed bus takes a new assignment.
        /// </remarks>
        public DspChainAsset BusChain
        {
            get => _busChain;
            set
            {
                _busChain = value;
                _busPending = true;
                if (!_preparing)
                {
                    _preparing = true;
                    _ = FinishSetup(_library);
                }
            }
        }

        /// <summary>Whether every sounding voice is held at its playhead. Loops and leases are kept while paused.</summary>
        /// <remarks>
        /// A voice started during the pause waits at its start. A paused one-shot is not idle: a cue of equal or higher
        /// priority may reuse it, but a lower-priority cue is dropped instead, because the paused cue will resume.
        /// A play that <see cref="TrySetPaused"/> holds stays paused when this ends.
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
                    PauseOrResume(index);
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

        internal DspVoicePool DspPool => _dspPool;

        /// <summary>How many voices fade, ramp or follow a target, so <c>Update</c> has per-voice work.</summary>
        internal int AnimatedVoiceCount => _animatedCount;

        internal int HistoryEntryCount => _throttle.Count + _playback.HistoryEntryCount;

        internal bool ObservesPoolChanges { get; private set; }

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
        private AudioListener _fallbackListener;

        private readonly SfxThrottle<SfxCue> _throttle = new();
        private readonly SfxPlaybackResolver _playback = new();
        private readonly DspVoicePool _dspPool = new();

        // Room for the ends of a busy update. It grows when more plays end before the next one, as while the player is disabled, and keeps that room.
        private readonly Queue<(SfxVoiceHandle handle, SfxCue cue)> _stoppedPlays = new(64);

        private AudioSource[] _voices = Array.Empty<AudioSource>();
        private VoicePlayback[] _plays = Array.Empty<VoicePlayback>();
        private float _volume = 1f;
        private float _pitch = 1f;
        private AudioFilterHost[] _hosts = Array.Empty<AudioFilterHost>();
        private DspChainSlot[] _voiceChainSlots = Array.Empty<DspChainSlot>();
        private DspChainSlot[] _voicePlayChainSlots = Array.Empty<DspChainSlot>();
        private DspGraphSlot[] _voiceGraphSlots = Array.Empty<DspGraphSlot>();
        private SfxVoiceState[] _states = Array.Empty<SfxVoiceState>();
#if UNITY_EDITOR
        private float _auditionGain = 1f;
        private (int current, int observed, int stolen)[] _observedPlays = Array.Empty<(int, int, int)>();
#endif
        private int[] _heldVoices = Array.Empty<int>();
        private int _heldCount;
        private int _animatedCount;
        private bool _preparing;
        private AudioClip _pendingClip;
        private bool _reportingDrop;
        private bool _rebuildPending;
        private bool _recoverVoicesPending;
        private bool _seedPending;
        private bool _busPending;
        private bool _warming;
        private int _roundRobin;
        private int _droppedNotPlayable;
        private int _droppedThrottled;
        private int _droppedNoVoice;
        private int _droppedLoopLimit;
        private int _droppedWrongPlayMethod;
        private Func<AudioClip, bool> _clipInUsePredicate;
        private Action<SfxCue> _cueDestroyedHandler;
        private Action<SfxLibrary> _libraryUnloadedHandler;
        private AudioSettings.AudioConfigurationChangeHandler _deviceChangedHandler;

        private static int ClampSamples(AudioClip clip, int samples)
        {
            if (clip == null)
            {
                return 0;
            }

            int length = clip.samples;
            if (length <= 0 || samples <= 0)
            {
                return 0;
            }

            return length <= samples ? length - 1 : samples;
        }

        private static bool IsUsable(AudioSource source)
        {
            return source != null && source.isActiveAndEnabled;
        }

        /// <summary>Whether a pause, or a clip that still loads, holds this voice at its playhead.</summary>
        private static bool IsHalted(AudioSource source, in VoicePlayback active)
        {
            return active.paused || (AudioListener.pause && !source.ignoreListenerPause) || (active.clip != null && active.clip.loadState == AudioDataLoadState.Loading);
        }

        /// <summary>Whether a source that is not playing sits where a sound that ran out leaves it, not where a pause holds one.</summary>
        /// <remarks>A clip that runs out reads its length in that frame, and then the last position that was set. <c>Stop</c> reads zero.</remarks>
        private static bool IsAtRest(AudioSource source, in VoicePlayback active)
        {
            AudioClip clip = source.clip;
            int playhead = source.timeSamples;
            return clip == null || playhead <= active.origin || clip.samples <= playhead;
        }

        private static bool RunsInPlace(SfxDspOverrideMode mode)
        {
            return mode == SfxDspOverrideMode.UseCue || mode == SfxDspOverrideMode.ReplaceCue || mode == SfxDspOverrideMode.BypassCue;
        }

        private static bool Holds(DspChainSlot slot, DspChainAsset asset)
        {
            return slot != null && asset != null && ReferenceEquals(slot.Asset, asset);
        }

        private static void AttachChain(AudioFilterHost host, DspChainSlot slot, bool insert)
        {
            if (insert)
            {
                host.AttachExternalPlayChain(slot);
            }
            else
            {
                host.AttachExternalChain(slot);
            }
        }

        // Reserve a zero generation and a zero lease for SfxVoiceHandle.Invalid and a free voice.
        private static long NextLease()
        {
            long next = unchecked(_nextLease + 1);
            if ((next >> 32) == 0)
            {
                next += 1L << 32;
            }
            _nextLease = unchecked((int)next) == 0 ? next + 1 : next;
            return _nextLease;
        }

        /// <summary>A play's positive cutoff, limited to the variation range, in place of the drawn one.</summary>
        private static float ChooseLowPassHertz(float requested, float drawn)
        {
            return 0f < requested ? AudioMath.Clamp(requested, SfxVariation.LowestLowPassHertz, SfxVariation.HighestLowPassHertz) : drawn;
        }

        /// <summary>Starts the sound now, after a delay, or at a DSP time, and records when it becomes audible.</summary>
        /// <remarks>Unity reports a waiting source as playing, so the pool treats it as busy. Both times are finite here.</remarks>
        private static void StartVoice(AudioSource voice, ref VoicePlayback active, float delaySeconds, double startDspTime)
        {
            float delay = 0f < delaySeconds ? delaySeconds : 0f;
            if (0d < startDspTime)
            {
                double startAt = startDspTime + delay;
                voice.PlayScheduled(startAt);
                // A time already past starts the sound now, so its fade counts from now.
                active.startsAt = Math.Max(startAt, AudioSettings.dspTime);
            }
            else if (0f < delay)
            {
                active.startsAt = AudioSettings.dspTime + delay;
                voice.PlayDelayed(delay);
            }
            else
            {
                active.startsAt = 0d;
                voice.Play();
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

        /// <summary>Plays the cue the library lists under <paramref name="key"/>, changed for this play by <paramref name="options"/>.</summary>
        public bool Play(string key, in SfxPlayOptions options)
        {
#if UNITY_EDITOR
            using MixMonitorPerformanceCapture.PlayScope measurement = MixMonitorPerformanceCapture.MeasurePlay(this);
#endif
            return TryResolve(key, out SfxCue cue) && Play(cue, options);
        }

        /// <summary>Plays a one-shot cue, flat.</summary>
        /// <returns>Whether it started. <see cref="CueDropped"/> says why not.</returns>
        public bool Play(SfxCue cue)
        {
#if UNITY_EDITOR
            using MixMonitorPerformanceCapture.PlayScope measurement = MixMonitorPerformanceCapture.MeasurePlay(this);
#endif
            return TryStart(cue, PlaybackMode.OneShot, AsAuthored, out _);
        }

        /// <summary>Plays a one-shot cue at <paramref name="position"/>. A cue with no spatial blend still plays flat.</summary>
        public bool Play(SfxCue cue, Vector3 position)
        {
#if UNITY_EDITOR
            using MixMonitorPerformanceCapture.PlayScope measurement = MixMonitorPerformanceCapture.MeasurePlay(this);
#endif
            return TryStart(cue, PlaybackMode.OneShot, new SfxPlayOptions { Position = position }, out _);
        }

        /// <summary>Plays a one-shot cue, changed for this play by <paramref name="options"/>.</summary>
        /// <returns>Whether it started. <see cref="CueDropped"/> says why not.</returns>
        public bool Play(SfxCue cue, in SfxPlayOptions options)
        {
#if UNITY_EDITOR
            using MixMonitorPerformanceCapture.PlayScope measurement = MixMonitorPerformanceCapture.MeasurePlay(this);
#endif
            return TryStart(cue, PlaybackMode.OneShot, options, out _);
        }

        /// <summary>Plays a one-shot by key. A failed play returns <see cref="SfxVoiceHandle.Invalid"/>.</summary>
        public bool TryPlay(string key, out SfxVoiceHandle handle)
        {
            return TryPlay(key, AsAuthored, out handle);
        }

        /// <summary>Plays a one-shot by key with changes for this play. The handle does not reserve the voice.</summary>
        public bool TryPlay(string key, in SfxPlayOptions options, out SfxVoiceHandle handle)
        {
#if UNITY_EDITOR
            using MixMonitorPerformanceCapture.PlayScope measurement = MixMonitorPerformanceCapture.MeasurePlay(this);
#endif
            return TryStart(key, PlaybackMode.OneShot, options, out handle);
        }

        /// <summary>Plays a one-shot by reference. A failed play returns <see cref="SfxVoiceHandle.Invalid"/>.</summary>
        public bool TryPlay(SfxCue cue, out SfxVoiceHandle handle)
        {
            return TryPlay(cue, AsAuthored, out handle);
        }

        /// <summary>Plays a one-shot by reference with changes for this play. The handle does not reserve the voice.</summary>
        public bool TryPlay(SfxCue cue, in SfxPlayOptions options, out SfxVoiceHandle handle)
        {
#if UNITY_EDITOR
            using MixMonitorPerformanceCapture.PlayScope measurement = MixMonitorPerformanceCapture.MeasurePlay(this);
#endif
            return TryStart(cue, PlaybackMode.OneShot, options, out handle);
        }

        /// <summary>Whether this exact play is running, including when muted.</summary>
        /// <remarks>
        /// A waiting or paused play and a driven loop between passes return false. A play that <see cref="Stop"/> fades out returns true until
        /// it is silent. Use <see cref="IsLoopHeld"/> to check a hold.
        /// </remarks>
        public bool IsPlaying(in SfxVoiceHandle handle)
        {
            return OwnsPlay(handle) && IsSounding(handle.voice);
        }

        /// <summary>Holds one play at its playhead, or lets it go on. A sound that waits for its start waits on.</summary>
        /// <remarks><see cref="Paused"/> is a pause of its own: the play goes on when both have ended. A cue of equal or higher priority may take the voice of a paused one-shot.</remarks>
        /// <returns>False for a play that has ended.</returns>
        public bool TrySetPaused(in SfxVoiceHandle handle, bool paused)
        {
            if (!IsLive(handle))
            {
                return false;
            }

            _plays[handle.voice].pausedByCaller = paused;
            PauseOrResume(handle.voice);
            return true;
        }

        /// <summary>Reads where a play is, in the seconds that <see cref="TrySeekFromStart"/> takes, so a seek can return there.</summary>
        /// <remarks>
        /// The time counts from the take's starting offset at the current pitch, also during a pause. A continuous loop counts from zero again
        /// in each pass. A float names each of the first 2^23 samples, which is 174 seconds at 48 kHz. Later a seek back can miss by a few.
        /// </remarks>
        /// <returns>False for a play that has ended and for a driven loop between passes, or paused before it played a sample from its start, a restart or a seek.</returns>
        public bool TryGetPlaybackTime(in SfxVoiceHandle handle, out float seconds)
        {
            if (IsLive(handle))
            {
                ref VoicePlayback active = ref _plays[handle.voice];
                AudioSource voice = _voices[handle.voice];
                if (active.mode != PlaybackMode.Driven || voice.isPlaying || (active.paused && active.recoveredMidPass) || !IsAtRest(voice, active))
                {
                    seconds = SfxVoiceSeek.ElapsedSeconds(voice.timeSamples, active.offset, voice.pitch, active.clip.frequency);
                    return true;
                }
            }

            seconds = 0f;
            return false;
        }

        /// <summary>Stops one play, or fades it out over <paramref name="fadeOutSeconds"/> first.</summary>
        /// <remarks>
        /// The handle stays valid until the sound is silent. For a loop, the hold ends at once, so a fading loop does not count toward
        /// the loop limit. A second stop can end a fade sooner but not later. A sound that is paused or waits for its start stops at once.
        /// A new cue takes the voice of a sound that fades out before any other busy voice. The fade moves in the player's update, so it
        /// holds during a pause and while the player is disabled.
        /// </remarks>
        /// <returns>False for a play that has ended.</returns>
        public bool Stop(in SfxVoiceHandle handle, float fadeOutSeconds = 0f, MusicEase ease = MusicEase.OutSine)
        {
            return OwnsPlay(handle) && EndPlay(handle.voice, fadeOutSeconds, ease);
        }

        /// <summary>Stops every play of a cue, loops included, or fades each one out as <see cref="Stop"/> does.</summary>
        /// <returns>How many plays it stopped.</returns>
        public int StopCue(SfxCue cue, float fadeOutSeconds = 0f, MusicEase ease = MusicEase.OutSine)
        {
            int stopped = 0;
            for (int index = 0; index < _plays.Length; ++index)
            {
                if (ReferenceEquals(_plays[index].cue, cue) && EndPlay(index, fadeOutSeconds, ease))
                {
                    ++stopped;
                }
            }

            return stopped;
        }

        /// <summary>Stops every play of the cue the library lists under <paramref name="key"/>.</summary>
        /// <returns>How many plays it stopped. An unknown key stops none.</returns>
        public int StopCue(string key, float fadeOutSeconds = 0f, MusicEase ease = MusicEase.OutSine)
        {
            return _library != null && _library.TryGetCue(key, out SfxCue cue) ? StopCue(cue, fadeOutSeconds, ease) : 0;
        }

        /// <summary>Places or moves one spatial play in world space and replaces its follow target.</summary>
        /// <remarks>
        /// Uses the blend, distance range and centering chosen at the start, also for a play that started without a position. Works during a
        /// pause, before a delayed start and between the passes of a driven loop. The take and the playhead stay.
        /// </remarks>
        /// <returns>False for a 2D cue, a nonfinite position or a play that has ended.</returns>
        public bool TrySetPosition(in SfxVoiceHandle handle, Vector3 position)
        {
            return IsLive(handle) && TryPlaceVoice(handle.voice, position);
        }

        /// <summary>Moves one spatial play with <paramref name="target"/> on each update, or stops it following when null.</summary>
        /// <remarks>
        /// A non-null target moves the play at once using the blend, distance range and centering chosen at the start, also for a
        /// spatial cue that started without a position. Passing null or a destroyed transform stops following and leaves the voice
        /// where it is. Works during a pause, before a delayed start and between the passes of a driven loop.
        /// </remarks>
        /// <returns>False for a 2D cue, a target with a nonfinite position or a play that has ended.</returns>
        public bool TrySetFollowTarget(in SfxVoiceHandle handle, Transform target)
        {
            if (!IsLive(handle))
            {
                return false;
            }

            int index = handle.voice;
            ref VoicePlayback active = ref _plays[index];
            if (!(0f < active.blend))
            {
                return false;
            }

            if (target == null)
            {
                active.follow = null;
                if (active.animated && !active.HasAnimation)
                {
                    EndAnimation(ref active);
                }

                return true;
            }

            if (!TryPosition(target.position, active.centred, out Vector3 location))
            {
                return false;
            }

            AudioSource voice = _voices[index];
            voice.transform.position = location;
            if (!active.placed)
            {
                active.placed = true;
                voice.spatialBlend = active.blend;
            }

            active.follow = target;
            Animate(ref active);
            return true;
        }

        /// <summary>Scales the level that one play chose at its start, immediately or over <paramref name="rampSeconds"/>.</summary>
        /// <remarks>
        /// Finite values clamp to zero through one. One restores the level at the start, with the take's trim and
        /// <see cref="SfxPlayOptions.VolumeScale"/>. Zero is silent, and the play goes on. A fade, <see cref="Volume"/> and <see cref="Muted"/> still apply.
        /// Nonpositive or nonfinite <paramref name="rampSeconds"/> apply immediately. A ramp moves in the player's update, waits for a delayed or
        /// scheduled start, holds during a pause and while the player is disabled, and starts from the current scale.
        /// </remarks>
        /// <returns>False for a nonfinite scale or a play that has ended.</returns>
        public bool TrySetVolume(in SfxVoiceHandle handle, float volumeScale, float rampSeconds = 0f, MusicEase ease = MusicEase.Linear)
        {
            if (!AudioMath.IsFinite(volumeScale) || !IsLive(handle))
            {
                return false;
            }

            ref VoicePlayback active = ref _plays[handle.voice];
            float bounded = AudioMath.Clamp01(volumeScale);
            float duration = MusicRamp.ClampDuration(rampSeconds);
            if (duration <= 0f || active.scale == bounded)
            {
                active.scaling = false;
                if (active.scale != bounded)
                {
                    // Preserve changes at zero player or audition volume for the next level change.
                    active.scale = bounded;
                    float volume = EffectiveVolume;
                    if (0f < volume && 0f < active.gain)
                    {
                        _voices[handle.voice].volume = active.Gain * volume;
                    }
                }

                if (active.animated && !active.HasAnimation)
                {
                    EndAnimation(ref active);
                }

                return true;
            }

            if (active.scaling && active.scaleRamp.to == bounded && active.scaleRamp.seconds == duration && active.scaleRamp.ease == ease)
            {
                return true;
            }

            active.scaleRamp = new MusicRamp(active.scale, bounded, duration, ease);
            if (!active.scaling)
            {
                active.scaleStartFrame = Time.frameCount;
                active.scaling = true;
            }

            Animate(ref active);
            return true;
        }

        /// <summary>Scales the pitch that one play chose at its start, immediately or over <paramref name="rampSeconds"/>.</summary>
        /// <remarks>
        /// Finite values clamp as in <see cref="AudioPitchMath.ClampPitchScale"/>, and Unity limits the final pitch of each voice to 3.
        /// One restores the pitch at the start, with the take's pitch and <see cref="SfxPlayOptions.PitchScale"/>. <see cref="Pitch"/> still applies.
        /// Nonpositive or nonfinite <paramref name="rampSeconds"/> apply immediately. A ramp moves in the player's update, waits for a delayed or
        /// scheduled start, holds during a pause and while the player is disabled, and starts from the current pitch scale.
        /// </remarks>
        /// <returns>False for a nonfinite scale or a play that has ended.</returns>
        public bool TrySetPitch(in SfxVoiceHandle handle, float pitchScale, float rampSeconds = 0f, MusicEase ease = MusicEase.Linear)
        {
            if (!AudioMath.IsFinite(pitchScale) || !IsLive(handle))
            {
                return false;
            }

            ref VoicePlayback active = ref _plays[handle.voice];
            float bounded = AudioPitchMath.ClampPitchScale(pitchScale);
            float duration = MusicRamp.ClampDuration(rampSeconds);
            if (duration <= 0f || active.pitchScale == bounded)
            {
                active.pitching = false;
                if (active.pitchScale != bounded)
                {
                    active.pitchScale = bounded;
                    _voices[handle.voice].pitch = active.Pitch * _pitch;
                }

                if (active.animated && !active.HasAnimation)
                {
                    EndAnimation(ref active);
                }

                return true;
            }

            if (active.pitching && active.pitchRamp.to == bounded && active.pitchRamp.seconds == duration && active.pitchRamp.ease == ease)
            {
                return true;
            }

            active.pitchRamp = new MusicRamp(active.pitchScale, bounded, duration, ease);
            if (!active.pitching)
            {
                active.pitchStartFrame = Time.frameCount;
                active.pitching = true;
            }

            Animate(ref active);
            return true;
        }

        /// <summary>Updates the per-voice low-pass cutoff in hertz for one live play, such as for occlusion.</summary>
        /// <remarks>
        /// Positive cutoffs clamp to [<see cref="SfxVariation.LowestLowPassHertz"/>, <see cref="SfxVariation.HighestLowPassHertz"/>] and glide
        /// smoothly without resetting filter history. Zero bypasses the low-pass filter. The next play on the voice restores its own cutoff.
        /// </remarks>
        /// <returns>False for a negative or nonfinite cutoff, a missing filter host or a play that has ended.</returns>
        public bool TrySetLowPass(in SfxVoiceHandle handle, float cutoffHertz)
        {
            if (!AudioMath.IsFinite(cutoffHertz) || cutoffHertz < 0f || !IsLive(handle))
            {
                return false;
            }

            AudioFilterHost host = _hosts[handle.voice];
            if (host == null)
            {
                return false;
            }

            float bounded = 0f < cutoffHertz ? AudioMath.Clamp(cutoffHertz, SfxVariation.LowestLowPassHertz, SfxVariation.HighestLowPassHertz) : 0f;
            host.SetCueLowPassLive(bounded);
            return true;
        }

        /// <summary>Sets <paramref name="parameterKey"/> on every effect in this play's chain (and any appended play chain) that accepts it.</summary>
        /// <remarks>Every prepared channel shape takes the value. The authored value returns when the voice is next assigned.</remarks>
        /// <returns>False for an invalid key, a nonfinite value, no matching effect or a play that has ended.</returns>
        public bool TrySetDspParameter(in SfxVoiceHandle handle, string parameterKey, float value)
        {
            if (!IsLive(handle))
            {
                return false;
            }

            AudioFilterHost host = _hosts[handle.voice];
            return host != null && host.TrySetVoiceChainParameter(parameterKey, value);
        }

        /// <summary>Sets <paramref name="parameterKey"/> on one effect of this play's chain, continuing into an appended play chain.</summary>
        /// <remarks>Every prepared channel shape takes the value. The authored value returns when the voice is next assigned.</remarks>
        /// <returns>False for an out-of-range effect, an invalid key, a nonfinite value or a play that has ended.</returns>
        public bool TrySetDspParameter(in SfxVoiceHandle handle, int effectIndex, string parameterKey, float value)
        {
            if (!IsLive(handle))
            {
                return false;
            }

            AudioFilterHost host = _hosts[handle.voice];
            return host != null && host.TrySetVoiceChainParameter(effectIndex, parameterKey, value);
        }

        /// <summary>Sets the parameter at <paramref name="address"/> on this play's DSP graph.</summary>
        /// <remarks>Every prepared channel shape takes the value. The authored value returns when the voice is next assigned.</remarks>
        /// <returns>False for an unknown address, a nonfinite value, no running graph or a play that has ended.</returns>
        public bool TrySetGraphParameter(in SfxVoiceHandle handle, in DspParameterAddress address, float value)
        {
            if (!IsLive(handle))
            {
                return false;
            }

            AudioFilterHost host = _hosts[handle.voice];
            return host != null && host.TrySetGraphParameter(address, value);
        }

        /// <summary>Seeks from this take's starting offset, scaling elapsed seconds by the current pitch.</summary>
        /// <remarks>
        /// Continuous loops wrap. A seek to or past the end stops a one-shot or ends one driven pass.
        /// Its loop stays held for <see cref="RestartLoop"/>. A seek leaves the take, gain, fade and rate limit alone.
        /// </remarks>
        /// <returns>True for a seek or an end. False for a negative or nonfinite time or a play that is not running.</returns>
        public bool TrySeekFromStart(in SfxVoiceHandle handle, float elapsedSeconds)
        {
            if (!IsPlaying(handle))
            {
                return false;
            }

            int index = handle.voice;
            ref VoicePlayback active = ref _plays[index];
            AudioSource voice = _voices[index];
            AudioClip clip = active.clip;
            bool continuous = active.mode == PlaybackMode.Continuous;
            if (!SfxVoiceSeek.TryResolve(elapsedSeconds, active.offset, voice.pitch, clip.frequency, clip.samples, continuous, out int sample, out bool ended))
            {
                return false;
            }

            if (!ended)
            {
                voice.timeSamples = sample;
                active.origin = continuous ? 0 : sample;
                active.lastSamples = sample;
            }
            else if (active.mode == PlaybackMode.Driven)
            {
                voice.Stop();
            }
            else
            {
                StopVoice(index);
            }
            return true;
        }

        /// <summary>Starts a looping cue that holds its voice until <see cref="Stop"/> is given the handle.</summary>
        public bool TryPlayLooping(SfxCue cue, out SfxVoiceHandle handle)
        {
            return TryStart(cue, PlaybackMode.Continuous, AsAuthored, out handle);
        }

        /// <summary>Starts a held loop at a world position. A 2D cue ignores the position.</summary>
        public bool TryPlayLooping(SfxCue cue, Vector3 position, out SfxVoiceHandle handle)
        {
            return TryStart(cue, PlaybackMode.Continuous, new SfxPlayOptions { Position = position }, out handle);
        }

        /// <summary>Starts a held loop changed for this play by <paramref name="options"/>.</summary>
        public bool TryPlayLooping(SfxCue cue, in SfxPlayOptions options, out SfxVoiceHandle handle)
        {
            return TryStart(cue, PlaybackMode.Continuous, options, out handle);
        }

        /// <summary>Starts the held loop the library lists under <paramref name="key"/>.</summary>
        public bool TryPlayLooping(string key, out SfxVoiceHandle handle)
        {
            return TryStart(key, PlaybackMode.Continuous, AsAuthored, out handle);
        }

        /// <summary>Starts the held loop the library lists under <paramref name="key"/> at a world position.</summary>
        public bool TryPlayLooping(string key, Vector3 position, out SfxVoiceHandle handle)
        {
            return TryStart(key, PlaybackMode.Continuous, new SfxPlayOptions { Position = position }, out handle);
        }

        /// <summary>Starts the held loop the library lists under <paramref name="key"/>, changed by <paramref name="options"/>.</summary>
        public bool TryPlayLooping(string key, in SfxPlayOptions options, out SfxVoiceHandle handle)
        {
            return TryStart(key, PlaybackMode.Continuous, options, out handle);
        }

        /// <summary>Starts one pass of a looping cue at the take's offset. Keeps its voice for the next signal.</summary>
        /// <remarks>
        /// Call <see cref="RestartLoop"/> at each animation or dialogue boundary, even if the previous pass is
        /// still sounding. Call <see cref="Stop"/> to release the voice. A gap still counts towards the loop limit.
        /// </remarks>
        public bool TryPlayDrivenLoop(SfxCue cue, out SfxVoiceHandle handle)
        {
            return TryStart(cue, PlaybackMode.Driven, AsAuthored, out handle);
        }

        /// <summary>Starts a driven loop at a world position. A 2D cue ignores the position.</summary>
        public bool TryPlayDrivenLoop(SfxCue cue, Vector3 position, out SfxVoiceHandle handle)
        {
            return TryStart(cue, PlaybackMode.Driven, new SfxPlayOptions { Position = position }, out handle);
        }

        /// <summary>Starts a driven loop changed by <paramref name="options"/>. Each restart keeps those changes.</summary>
        public bool TryPlayDrivenLoop(SfxCue cue, in SfxPlayOptions options, out SfxVoiceHandle handle)
        {
            return TryStart(cue, PlaybackMode.Driven, options, out handle);
        }

        /// <summary>Starts the driven loop the library lists under <paramref name="key"/>.</summary>
        public bool TryPlayDrivenLoop(string key, out SfxVoiceHandle handle)
        {
            return TryStart(key, PlaybackMode.Driven, AsAuthored, out handle);
        }

        /// <summary>Starts the driven loop the library lists under <paramref name="key"/> at a world position.</summary>
        public bool TryPlayDrivenLoop(string key, Vector3 position, out SfxVoiceHandle handle)
        {
            return TryStart(key, PlaybackMode.Driven, new SfxPlayOptions { Position = position }, out handle);
        }

        /// <summary>Starts the driven loop the library lists under <paramref name="key"/>, changed by <paramref name="options"/>.</summary>
        public bool TryPlayDrivenLoop(string key, in SfxPlayOptions options, out SfxVoiceHandle handle)
        {
            return TryStart(key, PlaybackMode.Driven, options, out handle);
        }

        /// <summary>Restarts the same take at its stored offset without drawing new variation or taking another voice.</summary>
        /// <returns>False for a missing or continuous loop or while a pause applies. Skipped signals are discarded.</returns>
        public bool RestartLoop(in SfxVoiceHandle handle)
        {
            if (_paused || !IsLoopHeld(handle) || _plays[handle.voice].pausedByCaller)
            {
                return false;
            }

            int index = handle.voice;
            ref VoicePlayback active = ref _plays[index];
            AudioSource voice = _voices[index];
            if (active.mode != PlaybackMode.Driven || (AudioListener.pause && !voice.ignoreListenerPause))
            {
                return false;
            }

            voice.Stop();
            AudioFilterHost host = _hosts[index];
            if (host != null)
            {
                host.RestartEffects();
            }
            _hosts[index].WentInactive = false;
            voice.time = active.offset;
            active.origin = voice.timeSamples;
            active.lastSamples = active.origin;
            active.recoveredMidPass = false;
            active.startedAt = (float)Time.unscaledTimeAsDouble;
#if UNITY_EDITOR
            _observedPlays[index].current = unchecked((int)NextLease());
#endif
            // A restart sounds now, even when the first pass still waits, and a fade carries on from its level.
            voice.Play();
            active.startsAt = 0d;
            return true;
        }

        /// <summary>Whether this player still holds the loop, including during silence or a pause.</summary>
        /// <remarks>A lost source or clip frees its voice and invalidates the handle. A loop that <see cref="Stop"/> fades out is no longer held.</remarks>
        /// <returns>False for a one-shot, too.</returns>
        public bool IsLoopHeld(in SfxVoiceHandle handle)
        {
            return IsLive(handle) && _plays[handle.voice].Held;
        }

        /// <summary>Makes a held spatial loop play flat and stops it following its target. <see cref="TrySetPosition"/> can place it again.</summary>
        /// <returns>False for a 2D cue, a one-shot or a loop the player no longer holds.</returns>
        public bool TryClearLoopPosition(in SfxVoiceHandle handle)
        {
            return IsLoopHeld(handle) && TryPlaceVoice(handle.voice, null);
        }

        /// <summary>Prepares shuffle storage, synthetic clips, and effects for a reference cue before it plays.</summary>
        /// <remarks>
        /// The pool prepares every cue its library lists. Call this for cues held by reference to move their first-use
        /// preparation out of the play call.
        /// </remarks>
        /// <returns><see langword="false" /> if no hosts are ready, warmup reenters, rendering fails or the bank changes.</returns>
        public bool Warm(SfxCue cue)
        {
            if (cue == null || _hosts.Length == 0 || _warming)
            {
                return false;
            }

            bool nested = _preparing;
            SfxLibrary selected = _library;
            _preparing = true;
            _warming = true;
            bool warmed;
            bool rebuilt;
            try
            {
                warmed = WarmCue(cue);
            }
            finally
            {
                _warming = false;
                rebuilt = nested ? _rebuildPending : FinishSetup(selected);
            }
            return warmed && !rebuilt;
        }

        /// <summary>Prepares pooled DSP slots for <paramref name="chain" /> before playback so dynamic chains allocate nothing.</summary>
        /// <param name="chain">The DSP chain asset to prepare in this player's shared DSP pool.</param>
        /// <param name="voiceCount">How many concurrent voice slots to prepare. Zero defaults to the player's live voice count.</param>
        /// <returns><see langword="false" /> when <paramref name="chain" /> is null, <paramref name="voiceCount" /> is negative, no voices are ready, warmup reenters, or the bank changes.</returns>
        public bool Warm(DspChainAsset chain, int voiceCount = 0)
        {
            if (chain == null || voiceCount < 0 || _hosts.Length == 0 || _warming)
            {
                return false;
            }

            int liveHosts = CountLiveHosts();
            if (liveHosts == 0)
            {
                return false;
            }

            int targetSlots = voiceCount == 0 ? liveHosts : voiceCount;
            bool nested = _preparing;
            SfxLibrary selected = _library;
            _preparing = true;
            _warming = true;
            bool warmed;
            bool rebuilt;
            try
            {
                warmed = _dspPool.WarmChain(chain, targetSlots);
            }
            finally
            {
                _warming = false;
                rebuilt = nested ? _rebuildPending : FinishSetup(selected);
            }

            return warmed && !rebuilt;
        }

        /// <summary>Prepares pooled DSP slots for <paramref name="graph" /> before playback so dynamic graphs allocate nothing.</summary>
        /// <param name="graph">The DSP graph asset to prepare in this player's shared DSP pool.</param>
        /// <param name="voiceCount">How many concurrent voice slots to prepare. Zero defaults to the player's live voice count.</param>
        /// <returns><see langword="false" /> when <paramref name="graph" /> is null, <paramref name="voiceCount" /> is negative, no voices are ready, warmup reenters, or the bank changes.</returns>
        public bool Warm(DspGraphAsset graph, int voiceCount = 0)
        {
            if (graph == null || voiceCount < 0 || _hosts.Length == 0 || _warming)
            {
                return false;
            }

            int liveHosts = CountLiveHosts();
            if (liveHosts == 0)
            {
                return false;
            }

            int targetSlots = voiceCount == 0 ? liveHosts : voiceCount;
            bool nested = _preparing;
            SfxLibrary selected = _library;
            _preparing = true;
            _warming = true;
            bool warmed;
            bool rebuilt;
            try
            {
                warmed = _dspPool.WarmGraph(graph, targetSlots);
            }
            finally
            {
                _warming = false;
                rebuilt = nested ? _rebuildPending : FinishSetup(selected);
            }

            return warmed && !rebuilt;
        }

        /// <summary>Stops every voice, loops included, and forgets every rate limit and take.</summary>
        public void StopAll()
        {
            StopAll(0f);
        }

        /// <summary>Fades every voice out as <see cref="Stop"/> does, loops included, and forgets every rate limit and take.</summary>
        public void StopAll(float fadeOutSeconds, MusicEase ease = MusicEase.OutSine)
        {
            for (int index = 0; index < _voices.Length; ++index)
            {
                if (!EndPlay(index, fadeOutSeconds, ease))
                {
                    StopVoice(index);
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
        /// data is unloaded. The source can keep reporting playback. Sweep just the held voices on each update
        /// and at the loop limit. Removing a hold moves the last one into its slot. Walking backwards visits
        /// every original hold once.
        /// </remarks>
        internal void ReclaimLostHolds()
        {
            for (int slot = _heldCount - 1; 0 <= slot; --slot)
            {
                int index = _heldVoices[slot];
                AudioSource source = _voices[index];
                if (!IsUsable(source))
                {
                    StopVoice(index);
                    continue;
                }

                bool playing = source.isPlaying;
                if (HasLostPlay(index, playing))
                {
                    StopVoice(index);
                }
                else if (playing && _plays[index].mode == PlaybackMode.Continuous)
                {
                    ref VoicePlayback held = ref _plays[index];
                    int currentSamples = source.timeSamples;
                    held.lastSamples = currentSamples;
                    if (!held.fading && !held.scaling && !held.pitching && 0d < held.startsAt && (currentSamples != held.origin || held.startsAt <= AudioSettings.dspTime))
                    {
                        held.startsAt = 0d;
                    }
                }
            }
        }

        /// <summary>Ticks as the next frame's update would, at the current DSP time.</summary>
        internal void Tick(float deltaSeconds)
        {
            Tick(deltaSeconds, unchecked(Time.frameCount + 1), AudioSettings.dspTime);
        }

        /// <summary>Frees lost holds and finished effects, and moves fades, live ramps and follows on by <paramref name="deltaSeconds"/>. Called each frame.</summary>
        /// <param name="deltaSeconds">The time since the last update.</param>
        /// <param name="frame">The frame this update runs in. A fade or ramp that started earlier in it does not move yet.</param>
        /// <param name="dspTime">The DSP time of this update, which tells when a delayed or scheduled sound starts.</param>
        /// <remarks>Beside one look at each active one-shot, a step costs nothing per voice when it has nothing to do: no hold, no fade, no ramp and no follow.</remarks>
        internal void Tick(float deltaSeconds, int frame, double dspTime)
        {
            ReclaimLostHolds();
            RetireFinishedPlays();
            if (0 < _animatedCount)
            {
                AnimateVoices(MusicRamp.ClampDuration(deltaSeconds), frame, dspTime);
            }

            if (0 < _playback.WarmClips.RetiredCount)
            {
                _playback.FlushRetiredWarmClips();
            }

            // Last, so that a handler finds the player at rest. What a handler stops is reported in the next update.
            for (int left = _stoppedPlays.Count; 0 < left && VoiceStopped != null && _stoppedPlays.TryDequeue(out (SfxVoiceHandle handle, SfxCue cue) play); --left)
            {
                try
                {
                    VoiceStopped.Invoke(play.handle, play.cue);
                }
                catch (Exception error)
                {
                    // Unity logs an error of an update in the same way, and the other plays still get their reports now.
                    Debug.LogException(error, this);
                }
            }

            if (VoiceStopped == null)
            {
                _stoppedPlays.Clear();
            }
        }

        /// <summary>Re-prepares every pooled and active DSP slot and recovers voices stopped by an audio configuration reset.</summary>
        internal void OnAudioConfigurationChanged(bool deviceChanged)
        {
            bool nested = _preparing;
            bool wasWarming = _warming;
            SfxLibrary selected = _library;
            _recoverVoicesPending = true;
            _preparing = true;
            _warming = true;
            try
            {
                _dspPool.Rebuild(_hosts, _voiceChainSlots, _voicePlayChainSlots, _voiceGraphSlots);
            }
            finally
            {
                _warming = wasWarming;
                if (!nested)
                {
                    _ = FinishSetup(selected);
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
                    int currentPlaybackId = _observedPlays[voice].current;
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
                state = new();
                lease = 0;
                return false;
            }

            state = ReadVoiceStateUnchecked(voice, repairLostSound);
            lease = unchecked((int)_plays[voice].LoopLease);
            return true;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private SfxVoiceState ReadVoiceStateUnchecked(int voice, bool repairLostSound)
        {
            AudioSource source = _voices[voice];
            ref VoicePlayback active = ref _plays[voice];
            bool usable = IsUsable(source);
            bool playing = usable && source.isPlaying;
            bool lost = (playing || active.paused || active.Held) && (!usable || HasLostPlay(voice, playing));
            // Stopping an unloaded source hides the lost data. Release its lease in the same operation.
            if (repairLostSound && lost)
            {
                StopVoice(voice);
            }

            return new SfxVoiceState(usable, playing && !lost, active.Held, active.priority, active.startedAt, isPaused: usable && active.paused, isFadingOut: active.ending);
        }

        private void Awake()
        {
            if (_library != null && _voices.Length == 0)
            {
                BuildVoices();
            }
        }

        private void OnEnable()
        {
            SetPoolSubscriptions(0 < _voices.Length);
            if (0 < _hosts.Length && !_dspPool.MatchesDevice())
            {
                OnAudioConfigurationChanged(deviceChanged: true);
            }
        }

        private void OnDestroy()
        {
            SetPoolSubscriptions(false);
            CueDropped = null;
            VoiceStopped = null;
            _fallbackListener = null;
            DetachAllExternalDspSlots();
            _dspPool.Clear();
            DestroyVoices();
            _playback.SetClipInUsePredicate(null);
            _playback.ClearWarmClips();
        }

        private void Update()
        {
            Tick(Time.unscaledDeltaTime, Time.frameCount, AudioSettings.dspTime);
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

        private bool TryStart(string key, PlaybackMode mode, in SfxPlayOptions options, out SfxVoiceHandle handle)
        {
            if (TryResolve(key, out SfxCue cue))
            {
                return TryStart(cue, mode, options, out handle);
            }

            handle = new();
            return false;
        }

        private bool TryStart(SfxCue cue, PlaybackMode mode, in SfxPlayOptions options, out SfxVoiceHandle handle)
        {
            bool looping = mode != PlaybackMode.OneShot;
            if (_preparing)
            {
                handle = new();
                return Drop(cue, SfxDropReason.NoVoice);
            }

            string context = options.Context;
            int? take = options.VariantIndex;
            bool playable =
                cue != null
                && (
                    take.HasValue ? SfxPlaybackResolver.TryGetTake(cue, take.GetValueOrDefault(), out _)
                    : context == null ? cue.IsPlayable
                    : cue.HasPlayableVariantFor(context)
                );
            if (!playable)
            {
                handle = new();
                return Drop(cue, SfxDropReason.NotPlayable);
            }

            if (cue.IsLooping != looping)
            {
                handle = new();
                return Drop(cue, SfxDropReason.WrongPlayMethod);
            }

            SfxPriority? requested = options.PriorityOverride;
            SfxPriority priority = requested.HasValue ? requested.GetValueOrDefault() : cue.Priority;
            if (requested.HasValue && priority != SfxPriority.Low && priority != SfxPriority.Medium && priority != SfxPriority.High)
            {
                handle = new();
                return Drop(cue, SfxDropReason.NotPlayable);
            }

            // A voice has one graph, so only a chain can follow the cue's own.
            SfxDspOverrideMode chainMode = options.ChainMode;
            SfxDspOverrideMode graphMode = options.GraphMode;
            if ((chainMode != SfxDspOverrideMode.AppendAfterCue && !RunsInPlace(chainMode)) || !RunsInPlace(graphMode))
            {
                handle = new();
                return Drop(cue, SfxDropReason.NotPlayable);
            }

            float delaySeconds = options.DelaySeconds;
            double startDspTime = options.StartDspTime;
            if (!AudioMath.IsFinite(delaySeconds) || !AudioMath.IsFinite(startDspTime))
            {
                handle = new();
                return Drop(cue, SfxDropReason.NotPlayable);
            }

            SfxLibrary selected = _library;
            if (_voices.Length == 0)
            {
                BuildVoices();
                if (_voices.Length == 0 || !ReferenceEquals(selected, _library))
                {
                    handle = new();
                    return Drop(cue, SfxDropReason.NoVoice);
                }
            }

            if (_busPending)
            {
                _preparing = true;
                if (FinishSetup(selected) || _busPending)
                {
                    handle = new();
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
                handle = new();
                return Drop(cue, SfxDropReason.Throttled);
            }

            int loopLimit = looping ? (_library != null ? _library.LoopingVoiceLimit : _voices.Length) : 0;
            if (looping && loopLimit <= 0)
            {
                handle = new();
                return Drop(cue, SfxDropReason.LoopLimit);
            }

            int index;
            bool interrupts;
            if (!looping && _heldCount == 0 && TryPickIdleRoundRobinVoice(out index))
            {
                interrupts = false;
            }
            else
            {
                RefreshVoiceStates();
                if (looping && loopLimit <= _heldCount)
                {
                    handle = new();
                    return Drop(cue, SfxDropReason.LoopLimit);
                }

                if (!SfxVoiceArbiter.TryChoose(_states, priority, _roundRobin, out index, out interrupts))
                {
                    handle = new();
                    return Drop(cue, SfxDropReason.NoVoice);
                }
            }

            Vector3? position = options.Position;
            Transform follow = options.FollowTarget;
            if (!cue.IsPositional || follow == null)
            {
                // A destroyed target counts as none, so the voice never holds a dead reference.
                follow = null;
            }
            else
            {
                position = follow.position;
            }

            if (position.HasValue && cue.IsPositional)
            {
                if (!TryPosition(position.GetValueOrDefault(), cue.IsHeardCentred, out Vector3 location))
                {
                    handle = new();
                    return Drop(cue, SfxDropReason.NotPlayable);
                }

                position = location;
            }

            // Both a random draw and a cold DSP factory can try to claim this slot or replace the bank.
            AudioSource voice = _voices[index];
            SfxPlayback play = new();
            bool seeded;
            bool resolved;
            bool effectsEntered = false;
            bool threw = false;
            bool rebuilt;
            _preparing = true;
            try
            {
                if (_seedPending)
                {
                    SeedStreams(_randomFactory);
                }

                seeded = !_seedPending && !_rebuildPending;
                resolved =
                    seeded
                    && (
                        take.HasValue
                            ? _playback.TryResolveTake(cue, take.GetValueOrDefault(), ref _pendingClip, out play)
                            : _playback.TryResolve(cue, context, ref _pendingClip, out play)
                    )
                    && cue != null
                    && VoiceClip.CanStart(play.Clip);
                if (resolved && !_rebuildPending && IsUsable(voice))
                {
                    // The sound that had this voice cannot resume, even if a cold effect cancels its replacement. No effect finds its play.
                    bool stops = interrupts || _plays[index].issued != 0;
                    ForgetPlay(index);
                    if (stops)
                    {
                        voice.Stop();
                    }

                    effectsEntered = true;
                    PrepareEffects(index, cue, options, ChooseLowPassHertz(options.LowPassHertz, play.LowPassHertz));
                }
            }
            catch
            {
                threw = true;
                throw;
            }
            finally
            {
                bool releaseOnFailure = threw && effectsEntered && !_rebuildPending;
                try
                {
                    rebuilt = FinishSetup(selected);
                }
                catch
                {
                    if (effectsEntered && !_rebuildPending)
                    {
                        ReleaseVoiceDspSlots(index);
                    }

                    throw;
                }

                if (releaseOnFailure && !rebuilt)
                {
                    ReleaseVoiceDspSlots(index);
                }
            }

            if (!seeded || rebuilt || _busPending || !IsUsable(voice))
            {
                if (effectsEntered && !rebuilt)
                {
                    ReleaseVoiceDspSlots(index);
                }

                handle = new();
                return Drop(cue, SfxDropReason.NoVoice);
            }

            if (!resolved || cue == null || !VoiceClip.CanStart(play.Clip))
            {
                if (effectsEntered && !rebuilt)
                {
                    ReleaseVoiceDspSlots(index);
                }

                handle = new();
                return Drop(cue, SfxDropReason.NotPlayable);
            }

            if (!looping)
            {
                _ = _throttle.TryBegin(cue, now, cue.MinimumIntervalSeconds);
            }

            _roundRobin = index + 1;
            // Publish the new play only after callbacks that can stop or replace a voice.
            Configure(index, cue, play, options, position, follow, mode);
            ref VoicePlayback active = ref _plays[index];
            active.priority = priority;
            active.startedAt = (float)now;
            active.issued = NextLease();
            _hosts[index].WentInactive = false;
            SfxVoiceHandle started = new(index, active.issued);
            if (looping)
            {
                active.slot = _heldCount;
                _heldVoices[_heldCount++] = index;
            }
#if UNITY_EDITOR
            // Keep the sampled victim even if more unobserved plays steal this slot before the next sample.
            ref (int current, int observed, int stolen) history = ref _observedPlays[index];
            if (interrupts && history.observed == history.current)
            {
                history.stolen = history.current;
            }
            history.current = started.lease;
#endif

            StartVoice(voice, ref active, delaySeconds, startDspTime);
            if (_paused)
            {
                voice.Pause();
                active.paused = true;
            }

            handle = started;
            return true;
        }

        private void Configure(int index, SfxCue cue, SfxPlayback play, in SfxPlayOptions options, Vector3? position, Transform follow, PlaybackMode mode)
        {
            AudioSource voice = _voices[index];
            voice.clip = play.Clip;
            ref VoicePlayback active = ref _plays[index];
            active.mode = mode;
            active.cue = cue;
            active.clip = play.Clip;
            active.offset = mode == PlaybackMode.Driven ? AudioClipStart.Clamped(play.Clip, play.Variant.StartTimeSeconds) : play.StartSeconds;
            voice.time = active.offset;
            active.origin = voice.timeSamples;
            active.lastSamples = active.origin;
            active.recoveredMidPass = false;
            // Scale the limited take level, as TrySetVolume does, so a cue authored above one still gets quieter.
            float volumeScale = options.VolumeScale;
            float gain = AudioMath.Clamp01(play.Volume) * (float.IsNaN(volumeScale) ? 1f : AudioMath.Clamp01(volumeScale));
            active.gain = gain;
            active.scale = 1f;
            active.scaling = false;
            active.scaleStartFrame = 0;

            // A fade starts from silence and rises in Tick.
            float fadeSeconds = MusicRamp.ClampDuration(options.FadeInSeconds);
            active.fading = 0f < fadeSeconds;
            active.level = 1f;
            active.startFrame = 0;
            if (active.fading)
            {
                active.fade = new MusicRamp(0f, 1f, fadeSeconds, options.FadeInEase);
                active.level = 0f;
                active.startFrame = Time.frameCount;
            }

            // A draw or effect callback may have destroyed the target since it placed the voice.
            active.follow = follow != null ? follow : null;
            if (active.fading || active.follow != null)
            {
                Animate(ref active);
            }

            voice.volume = active.Gain * EffectiveVolume;
            active.pitch = play.Pitch * AudioPitchMath.ClampPitchScale(options.PitchScale);
            active.pitchScale = 1f;
            active.pitching = false;
            active.pitchStartFrame = 0;
            voice.pitch = active.Pitch * _pitch;
            float pan = options.PanStereo;
            voice.panStereo = float.IsNaN(pan) ? 0f : AudioMath.Clamp(pan, -1f, 1f);
            voice.loop = mode == PlaybackMode.Continuous;
            voice.mute = _muted;
            voice.ignoreListenerPause = cue.IgnoresListenerPause;
            AudioMixerGroup group = options.MixerGroupOverride;
            voice.outputAudioMixerGroup =
                group != null ? group
                : cue.MixerGroupOverride != null ? cue.MixerGroupOverride
                : _library != null ? _library.MixerGroup
                : null;

            active.blend = cue.SpatialBlend;
            active.centred = cue.IsHeardCentred;
            active.placed = position.HasValue && cue.IsPositional;
            voice.spatialBlend = active.placed ? active.blend : 0f;
            if (cue.IsPositional)
            {
                if (voice.maxDistance < cue.FalloffStartUnits)
                {
                    voice.maxDistance = cue.FalloffEndUnits;
                    voice.minDistance = cue.FalloffStartUnits;
                }
                else
                {
                    voice.minDistance = cue.FalloffStartUnits;
                    voice.maxDistance = cue.FalloffEndUnits;
                }
            }

            if (active.placed)
            {
                voice.transform.position = position.Value;
            }
            else
            {
                voice.transform.localPosition = Vector3.zero;
            }
        }

        private int CountLiveHosts()
        {
            int live = 0;
            foreach (AudioFilterHost host in _hosts)
            {
                if (host != null)
                {
                    ++live;
                }
            }

            return live;
        }

        private bool WarmCue(SfxCue cue)
        {
            int liveHosts = CountLiveHosts();
            if (liveHosts == 0)
            {
                return false;
            }

            bool warmed = _playback.Warm(cue);
            int targetSlots = Math.Min(DefaultCuePrewarmSlots, liveHosts);
            bool chainWarmed = cue.Chain == null || _dspPool.WarmChain(cue.Chain, targetSlots);
            bool graphWarmed = cue.Graph == null || _dspPool.WarmGraph(cue.Graph, targetSlots);
            return warmed && chainWarmed && graphWarmed;
        }

        private void PrepareEffects(int index, SfxCue cue, in SfxPlayOptions options, float lowPassHertz)
        {
            AudioFilterHost host = _hosts[index];
            if (host == null)
            {
                ReleaseVoiceDspSlots(index);
                return;
            }

            // TryStart has refused any other mode.
            SfxDspOverrideMode chainMode = options.ChainMode;
            DspChainAsset chain =
                chainMode == SfxDspOverrideMode.ReplaceCue ? options.Chain
                : chainMode == SfxDspOverrideMode.BypassCue ? null
                : cue.Chain;
            DspChainAsset insert = chainMode == SfxDspOverrideMode.AppendAfterCue ? options.Chain : null;
            SfxDspOverrideMode graphMode = options.GraphMode;
            DspGraphAsset graph =
                graphMode == SfxDspOverrideMode.ReplaceCue ? options.Graph
                : graphMode == SfxDspOverrideMode.BypassCue ? null
                : cue.Graph;

            /*
                Assign every stage, even a missing one, to clear the previous sound and its bus history.
                Call Warm(cue) or Warm(chain/graph) before playing unlisted DSP assets to move cold setup off this path.
            */
            host.SetCueLowPass(lowPassHertz);
            KeepVoiceChains(index, host, chain, insert);
            AttachVoiceChain(index, host, chain, insert: false);
            if (host == null)
            {
                ReleaseVoiceDspSlots(index);
                return;
            }

            AttachVoiceChain(index, host, insert, insert: true);
            if (host == null)
            {
                ReleaseVoiceDspSlots(index);
                return;
            }

            AttachVoiceGraph(index, host, graph);
            if (host == null)
            {
                ReleaseVoiceDspSlots(index);
                return;
            }

            host.RestartEffects();
        }

        /// <summary>Gives each chain stage the slot the voice already holds for its asset, and returns the others to the pool.</summary>
        /// <remarks>
        /// A stolen voice can still be in an audio block, and the pool lends no busy slot. Only this voice's host can be running
        /// the slots it holds, so a slot moves to whichever of its stages now needs its asset without a trip through the pool.
        /// </remarks>
        private void KeepVoiceChains(int index, AudioFilterHost host, DspChainAsset chain, DspChainAsset insert)
        {
            DspChainSlot heldChain = _voiceChainSlots[index];
            DspChainSlot heldInsert = _voicePlayChainSlots[index];
            DspChainSlot keptChain =
                Holds(heldChain, chain) ? heldChain
                : Holds(heldInsert, chain) ? heldInsert
                : null;
            DspChainSlot keptInsert =
                !ReferenceEquals(heldInsert, keptChain) && Holds(heldInsert, insert) ? heldInsert
                : !ReferenceEquals(heldChain, keptChain) && Holds(heldChain, insert) ? heldChain
                : null;
            if (ReferenceEquals(keptChain, heldChain) && ReferenceEquals(keptInsert, heldInsert))
            {
                return;
            }

            host.AttachExternalPlayChain(null);
            host.AttachExternalChain(null);
            _voiceChainSlots[index] = keptChain;
            _voicePlayChainSlots[index] = keptInsert;
            if (heldChain != null && !ReferenceEquals(heldChain, keptChain) && !ReferenceEquals(heldChain, keptInsert))
            {
                _dspPool.ReturnChain(heldChain);
            }

            if (heldInsert != null && !ReferenceEquals(heldInsert, keptChain) && !ReferenceEquals(heldInsert, keptInsert))
            {
                _dspPool.ReturnChain(heldInsert);
            }
        }

        /// <summary>Attaches the slot <see cref="KeepVoiceChains" /> kept for this stage, or rents one for <paramref name="asset" />.</summary>
        private void AttachVoiceChain(int index, AudioFilterHost host, DspChainAsset asset, bool insert)
        {
            DspChainSlot current = (insert ? _voicePlayChainSlots : _voiceChainSlots)[index];
            if (current != null || asset == null)
            {
                AttachChain(host, current, insert);
                return;
            }

            if (!_dspPool.TryRentChain(asset, out DspChainSlot next))
            {
                ReclaimFinishedDspSlots(excludeVoice: index);
                if (!_dspPool.TryRentChain(asset, out next))
                {
                    next = _dspPool.CreateAndRentChain(asset);
                }
            }

            if (host == null)
            {
                _dspPool.ReturnChain(next);
                return;
            }

            (insert ? _voicePlayChainSlots : _voiceChainSlots)[index] = next;
            AttachChain(host, next, insert);
        }

        private void AttachVoiceGraph(int index, AudioFilterHost host, DspGraphAsset asset)
        {
            DspGraphSlot current = _voiceGraphSlots[index];
            if (asset == null)
            {
                host.AttachExternalGraph(null);
                if (current != null)
                {
                    _voiceGraphSlots[index] = null;
                    _dspPool.ReturnGraph(current);
                }

                return;
            }

            if (current != null && ReferenceEquals(current.Asset, asset))
            {
                host.AttachExternalGraph(current);
                return;
            }

            if (current != null)
            {
                host.AttachExternalGraph(null);
                _voiceGraphSlots[index] = null;
                _dspPool.ReturnGraph(current);
            }

            if (!_dspPool.TryRentGraph(asset, out DspGraphSlot next))
            {
                ReclaimFinishedDspSlots(excludeVoice: index);
                if (!_dspPool.TryRentGraph(asset, out next))
                {
                    next = _dspPool.CreateAndRentGraph(asset);
                }
            }

            if (host == null)
            {
                _dspPool.ReturnGraph(next);
                return;
            }

            _voiceGraphSlots[index] = next;
            host.AttachExternalGraph(next);
        }

        private void ReleaseVoiceDspSlots(int index)
        {
            if (index < 0 || _hosts.Length <= index)
            {
                return;
            }

            DspChainSlot chain = _voiceChainSlots[index];
            DspChainSlot insert = _voicePlayChainSlots[index];
            DspGraphSlot graph = _voiceGraphSlots[index];
            if (chain == null && insert == null && graph == null)
            {
                return;
            }

            AudioFilterHost host = _hosts[index];
            if (host != null)
            {
                host.DetachExternalSlots();
            }

            if (chain != null)
            {
                _voiceChainSlots[index] = null;
                _dspPool.ReturnChain(chain);
            }

            if (insert != null)
            {
                _voicePlayChainSlots[index] = null;
                _dspPool.ReturnChain(insert);
            }

            if (graph != null)
            {
                _voiceGraphSlots[index] = null;
                _dspPool.ReturnGraph(graph);
            }
        }

        private void ReclaimFinishedDspSlots(int excludeVoice)
        {
            int count = _hosts.Length;
            for (int index = 0; index < count; ++index)
            {
                if (index == excludeVoice)
                {
                    continue;
                }

                if (_voiceChainSlots[index] == null && _voicePlayChainSlots[index] == null && _voiceGraphSlots[index] == null)
                {
                    continue;
                }

                if (HasFinished(index))
                {
                    ReleaseVoiceDspSlots(index);
                }
            }
        }

        private void DetachAllExternalDspSlots()
        {
            int count = _hosts.Length;
            for (int index = 0; index < count; ++index)
            {
                AudioFilterHost host = _hosts[index];
                if (host != null)
                {
                    host.DetachExternalSlots();
                }

                if (index < _voiceChainSlots.Length)
                {
                    _voiceChainSlots[index] = null;
                }

                if (index < _voicePlayChainSlots.Length)
                {
                    _voicePlayChainSlots[index] = null;
                }

                if (index < _voiceGraphSlots.Length)
                {
                    _voiceGraphSlots[index] = null;
                }
            }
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
                    voice.volume = _plays[index].Gain * volume;
                }
            }
        }

        private bool TryPlaceVoice(int index, Vector3? position)
        {
            ref VoicePlayback active = ref _plays[index];
            if (!(0f < active.blend))
            {
                return false;
            }

            AudioSource voice = _voices[index];
            if (position.HasValue)
            {
                if (!TryPosition(position.Value, active.centred, out Vector3 location))
                {
                    return false;
                }

                voice.transform.position = location;
            }
            else
            {
                voice.transform.localPosition = Vector3.zero;
            }

            if (active.placed != position.HasValue)
            {
                active.placed = position.HasValue;
                voice.spatialBlend = active.placed ? active.blend : 0f;
            }

            // An explicit place replaces a follow target, so the next update does not move the voice back.
            active.follow = null;
            if (active.animated && !active.HasAnimation)
            {
                EndAnimation(ref active);
            }
            return true;
        }

        private bool TryPosition(Vector3 source, bool centred, out Vector3 location)
        {
            location = centred ? Centred(source) : source;
            return AudioMath.IsFinite(location.x) && AudioMath.IsFinite(location.y) && AudioMath.IsFinite(location.z);
        }

        /// <summary>The same distance from the listener as <paramref name="source"/>, straight ahead of it.</summary>
        private Vector3 Centred(Vector3 source)
        {
            AudioListener listener = _listener;
            if (listener == null)
            {
                listener = _fallbackListener;
                if (listener == null)
                {
                    Camera main = Camera.main;
                    if (main == null || !main.TryGetComponent(out listener))
                    {
                        _fallbackListener = null;
                        return source;
                    }

                    _fallbackListener = listener;
                }
            }

            Transform heardFrom = listener.transform;
            Vector3 origin = heardFrom.position;
            float distance = Vector3.Distance(source, origin);
            return origin + (heardFrom.forward * distance);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private bool TryPickIdleRoundRobinVoice(out int index)
        {
            int candidate = AudioMath.PositiveMod(_roundRobin, _voices.Length);
            AudioSource source = _voices[candidate];
            ref VoicePlayback active = ref _plays[candidate];
            if (IsUsable(source) && !active.Held && !active.paused && !source.isPlaying)
            {
                index = candidate;
                return true;
            }

            index = 0;
            return false;
        }

        /// <summary>Reclaims lost holds and snapshots every voice state in one pass over the pool.</summary>
        private void RefreshVoiceStates()
        {
            SfxVoiceState[] states = _states;
            int count = _voices.Length;
            for (int index = 0; index < count; ++index)
            {
                states[index] = ReadVoiceStateUnchecked(index, repairLostSound: true);
            }
        }

        /// <summary>Whether the sound of a play is gone: its clip, the data of its clip, or a source that Unity stopped because its object went inactive.</summary>
        /// <remarks>A held driven loop waits in silence for its next signal, so a stopped source ends only its pass.</remarks>
        private bool HasLostPlay(int index, bool playing)
        {
            AudioSource source = _voices[index];
            ref VoicePlayback active = ref _plays[index];
            if ((active.Held && source.clip != active.clip) || VoiceClip.HasLostSoundForSource(source, playing))
            {
                return true;
            }

            AudioFilterHost host = _hosts[index];
            if (playing)
            {
                // The game can start a source again that Unity stopped.
                host.WentInactive = false;
                return false;
            }

            if (active.Held && active.mode == PlaybackMode.Driven)
            {
                return false;
            }

            // Unity tells nothing to a host that the game disabled or removed, so the source of a loop has to show the stop.
            return host.WentInactive || (active.Held && (host == null || !host.isActiveAndEnabled) && !IsHalted(source, active) && IsAtRest(source, active));
        }

        private bool HasLostHold(int index)
        {
            AudioSource source = _voices[index];
            return !IsUsable(source) || HasLostPlay(index, source.isPlaying);
        }

        private bool OwnsPlay(in SfxVoiceHandle handle)
        {
            int index = handle.voice;
            return 0 <= index && index < _plays.Length && handle.Matches(_plays[index].issued);
        }

        /// <summary>Whether this play goes on, also while it is silent, paused or waits for its start. A held loop that lost its source or clip ends here.</summary>
        /// <remarks>A game can put a clip of its own on the source of a one-shot. No handle reaches that sound.</remarks>
        private bool IsLive(in SfxVoiceHandle handle)
        {
            if (!OwnsPlay(handle))
            {
                return false;
            }

            int index = handle.voice;
            if (_plays[index].Held && HasLostHold(index))
            {
                StopVoice(index);
                return false;
            }

            AudioSource voice = _voices[index];
            return !HasFinished(index) && IsUsable(voice) && voice.clip == _plays[index].clip;
        }

        private bool IsSounding(int index)
        {
            ref VoicePlayback active = ref _plays[index];
            AudioSource voice = _voices[index];
            return !_paused
                && IsUsable(voice)
                && !IsHalted(voice, active)
                && !(0d < active.startsAt && AudioSettings.dspTime < active.startsAt)
                && voice.isPlaying
                && active.clip != null
                && voice.clip == active.clip
                && active.clip.loadState == AudioDataLoadState.Loaded;
        }

        /// <summary>Whether the sound of a play has run out or lost its clip. A held loop has not.</summary>
        /// <remarks>
        /// Unity reports a source that waits for its start as playing, and one that the game pauses as stopped. A paused source keeps its
        /// playhead, so <see cref="IsAtRest"/> tells the two apart, except for a source that the game pauses before its first sample. That one
        /// looks finished: its play ends, but the sound goes on when it resumes.
        /// </remarks>
        private bool HasFinished(int index)
        {
            ref VoicePlayback active = ref _plays[index];
            if (active.issued == 0 || active.Held)
            {
                return false;
            }

            AudioSource voice = _voices[index];
            if (voice == null)
            {
                return true;
            }

            bool playing = voice.isPlaying;
            return HasLostPlay(index, playing) || (!playing && !IsHalted(voice, active) && IsAtRest(voice, active));
        }

        /// <summary>Ends the plays whose sound ran out or lost its clip, so that no later pause can make one look alive.</summary>
        private void RetireFinishedPlays()
        {
            for (int index = 0; index < _plays.Length; ++index)
            {
                if (!HasFinished(index))
                {
                    continue;
                }

                // A lost clip leaves its source playing. A silent source needs no stop, and one that the game paused can still go on, but not in a fade-out.
                AudioSource voice = _voices[index];
                if (voice != null && (_plays[index].ending || HasLostPlay(index, voice.isPlaying)))
                {
                    StopVoice(index);
                }
                else
                {
                    ForgetPlay(index);
                    ReleaseVoiceDspSlots(index);
                }
            }
        }

        /// <summary>Moves the source to the pause that the player and the caller ask for.</summary>
        private void PauseOrResume(int index)
        {
            AudioSource voice = _voices[index];
            ref VoicePlayback active = ref _plays[index];
            if (!_paused && !active.pausedByCaller)
            {
                if (voice != null)
                {
                    voice.UnPause();
                    active.paused = false;
                    active.recoveredMidPass = false;
                }

                return;
            }

            // Check even silent holds. Only playback distinguishes an unload from a pending start.
            bool usable = IsUsable(voice);
            bool playing = usable && voice.isPlaying;
            if ((playing || active.Held) && (!usable || HasLostPlay(index, playing)))
            {
                StopVoice(index);
            }
            else if (playing || (usable && active.issued != 0 && (!IsAtRest(voice, active) || IsHalted(voice, active))))
            {
                // Unity can report a source as stopped while the listener or the application pauses it, so hold that one as well.
                if (!active.paused)
                {
                    active.lastSamples = voice.timeSamples;
                }

                voice.Pause();
                active.paused = true;
            }
        }

        /// <summary>Restarts continuous loops and paused voices that Unity stopped during an audio configuration reset.</summary>
        /// <remarks>
        /// <see cref="AudioSettings.Reset"/> stops every active and paused source and zeros <c>timeSamples</c> before
        /// invoking <c>OnAudioConfigurationChanged</c>. Sources that are still playing are left untouched.
        /// </remarks>
        private void RecoverVoicesAfterConfigurationChange()
        {
            double now = AudioSettings.dspTime;
            int count = _voices.Length;
            for (int index = 0; index < count; ++index)
            {
                ref VoicePlayback active = ref _plays[index];
                if (active.issued == 0 || active.ending)
                {
                    continue;
                }

                AudioSource source = _voices[index];
                if (!IsUsable(source))
                {
                    if (active.Held)
                    {
                        StopVoice(index);
                    }

                    continue;
                }

                if (source.isPlaying)
                {
                    continue;
                }

                AudioFilterHost host = index < _hosts.Length ? _hosts[index] : null;
                if (host != null && host.WentInactive)
                {
                    continue;
                }

                if (active.clip == null || source.clip != active.clip || VoiceClip.HasLostSoundForSource(source, isPlaying: false))
                {
                    if (active.Held)
                    {
                        StopVoice(index);
                    }

                    continue;
                }

                bool continuous = active.mode == PlaybackMode.Continuous;
                bool keepPaused = _paused || active.paused || active.pausedByCaller;
                // Measure remaining wait on the DSP clock, which pauses with AudioListener.pause and stays monotonic across resets.
                double remainingDelay = 0d < active.startsAt ? active.startsAt - now : 0d;
                bool waitingFuture = 0d < remainingDelay;
                if (!continuous && !active.paused && !waitingFuture)
                {
                    continue;
                }

                int resumeSamples = ClampSamples(active.clip, active.lastSamples);
                int previousOrigin = active.origin;
                source.loop = continuous;
                source.timeSamples = resumeSamples;
                if (!continuous)
                {
                    // Unity returns a finished one-shot to the last sample written to timeSamples, so IsAtRest checks against origin.
                    active.origin = resumeSamples;
                    active.recoveredMidPass = active.mode == PlaybackMode.Driven && keepPaused && (active.recoveredMidPass || previousOrigin < resumeSamples);
                }

                if (waitingFuture)
                {
                    double rescheduled = now + remainingDelay;
                    active.startsAt = rescheduled;
                    source.PlayScheduled(rescheduled);
                }
                else
                {
                    active.startsAt = 0d;
                    source.Play();
                }

                if (keepPaused)
                {
                    source.Pause();
                    active.paused = true;
                }
            }
        }

        /// <summary>Ends one play. A sound that nobody hears stops at once, and any other can fade out first.</summary>
        /// <returns>False when the voice has no play left to end.</returns>
        private bool EndPlay(int index, float fadeOutSeconds, MusicEase ease)
        {
            ref VoicePlayback active = ref _plays[index];
            if (active.issued == 0 || HasFinished(index))
            {
                return false;
            }

            float seconds = MusicRamp.ClampDuration(fadeOutSeconds);
            if (seconds <= 0f || !IsSounding(index))
            {
                StopVoice(index);
                if (0 < _playback.WarmClips.RetiredCount)
                {
                    _playback.FlushRetiredWarmClips();
                }

                return true;
            }

            if (active.ending && active.fade.seconds - active.fade.ElapsedSeconds <= seconds)
            {
                return true;
            }

            ReleaseHold(index);
            active.ending = true;
            active.fade = new MusicRamp(active.level, 0f, seconds, ease);
            active.startFrame = Time.frameCount;
            active.startsAt = 0d;
            active.fading = true;
            Animate(ref active);
            return true;
        }

        private void ReleaseHold(int index)
        {
            if (_plays[index].Held)
            {
                int slot = _plays[index].slot;
                int moved = _heldVoices[--_heldCount];
                _heldVoices[slot] = moved;
                _plays[moved].slot = slot;
            }
        }

        private void Animate(ref VoicePlayback active)
        {
            if (!active.animated)
            {
                active.animated = true;
                ++_animatedCount;
            }
        }

        /// <summary>Moves every follow, fade and live ramp on by <paramref name="step"/> seconds, and stops ticking a voice with none left.</summary>
        /// <remarks>
        /// Fades and live ramps wait for a delayed or scheduled sound to start, and hold in each pause, also between the passes of a driven loop. A voice
        /// that keeps playing past its follow target's destruction stays where the target was.
        /// </remarks>
        private void AnimateVoices(float step, int frame, double now)
        {
            float volume = EffectiveVolume;
            int count = _voices.Length;
            for (int index = 0; index < count; ++index)
            {
                ref VoicePlayback active = ref _plays[index];
                if (!active.animated)
                {
                    continue;
                }

                AudioSource voice = _voices[index];
                if (active.ending && active.fade.IsFinished)
                {
                    StopVoice(index);
                    continue;
                }

                Transform target = active.follow;
                if (target == null)
                {
                    active.follow = null;
                }
                else if (TryPosition(target.position, active.centred, out Vector3 location))
                {
                    voice.transform.position = location;
                }

                if ((active.fading || active.scaling || active.pitching) && !_paused && !active.pausedByCaller && !IsHalted(voice, active))
                {
                    AdvanceRamps(voice, ref active, step, volume, frame, now);
                }

                if (!active.HasAnimation)
                {
                    EndAnimation(ref active);
                }
            }
        }

        private void AdvanceRamps(AudioSource voice, ref VoicePlayback active, float step, float volume, int frame, double now)
        {
            float advance = step;
            bool startedNow = false;
            if (0d < active.startsAt)
            {
                if (now < active.startsAt)
                {
                    return;
                }

                // Count only the part of this frame after the sound started.
                advance = Math.Min(step, (float)(now - active.startsAt));
                active.startsAt = 0d;
                startedNow = true;
            }

            bool volumeDirty = false;
            if (active.fading && (startedNow || active.startFrame != frame))
            {
                active.level = active.fade.Advance(advance);
                // A fade-out stays at zero for one update, so that its source stops in silence.
                if (active.fade.IsFinished && !active.ending)
                {
                    active.fading = false;
                    active.level = 1f;
                }

                volumeDirty = true;
            }

            if (active.scaling && active.scaleStartFrame != frame)
            {
                active.scale = active.scaleRamp.Advance(advance);
                if (active.scaleRamp.IsFinished)
                {
                    active.scaling = false;
                    active.scale = active.scaleRamp.to;
                }

                volumeDirty = true;
            }

            if (volumeDirty)
            {
                voice.volume = active.Gain * volume;
            }

            if (active.pitching && active.pitchStartFrame != frame)
            {
                active.pitchScale = active.pitchRamp.Advance(advance);
                if (active.pitchRamp.IsFinished)
                {
                    active.pitching = false;
                    active.pitchScale = active.pitchRamp.to;
                }

                voice.pitch = active.Pitch * _pitch;
            }
        }

        private void EndAnimation(ref VoicePlayback active)
        {
            if (active.animated)
            {
                active.animated = false;
                --_animatedCount;
            }

            active.follow = null;
            active.fading = false;
            active.scaling = false;
            active.pitching = false;
        }

        private void StopVoice(int index)
        {
            ForgetPlay(index);
            AudioSource source = _voices[index];
            if (source != null)
            {
                source.Stop();
                source.loop = false;
            }

            ReleaseVoiceDspSlots(index);
        }

        /// <summary>Ends the play on this voice, if it has one, and keeps its report. Its source and its effects stay as they are.</summary>
        private void ForgetPlay(int index)
        {
            ref VoicePlayback active = ref _plays[index];
            if (VoiceStopped != null && active.issued != 0)
            {
                _stoppedPlays.Enqueue((new SfxVoiceHandle(index, active.issued), active.cue));
            }

            ReleaseHold(index);
            EndAnimation(ref active);
            active.ResetTransient();
        }

        private bool Drop(SfxCue cue, SfxDropReason reason)
        {
            CountDrop(reason);
            if (!_reportingDrop && CueDropped != null)
            {
                _reportingDrop = true;
                try
                {
                    CueDropped.Invoke(cue, reason);
                }
                finally
                {
                    _reportingDrop = false;
                }
            }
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
                    UnityObjectLifetime.SmartDestroy(old.gameObject);
                }
            }
        }

        private int PlaybackSeed()
        {
            return _library != null && _library.DrawSeed != 0 ? _library.DrawSeed : Environment.TickCount;
        }

        private void SetPoolSubscriptions(bool listen)
        {
            if (listen == ObservesPoolChanges)
            {
                return;
            }

            if (listen)
            {
                if (_clipInUsePredicate == null)
                {
                    _clipInUsePredicate = IsClipBoundToLiveVoice;
                    _cueDestroyedHandler = HandleCueDestroyed;
                    _libraryUnloadedHandler = HandleLibraryUnloaded;
                    _deviceChangedHandler = OnAudioConfigurationChanged;
                    _playback.SetClipInUsePredicate(_clipInUsePredicate);
                }

                SfxCue.CueDestroyed += _cueDestroyedHandler;
                SfxLibrary.LibraryUnloaded += _libraryUnloadedHandler;
                AudioSettings.OnAudioConfigurationChanged += _deviceChangedHandler;
            }
            else
            {
                SfxCue.CueDestroyed -= _cueDestroyedHandler;
                SfxLibrary.LibraryUnloaded -= _libraryUnloadedHandler;
                AudioSettings.OnAudioConfigurationChanged -= _deviceChangedHandler;
                _throttle.Clear();
                _playback.ClearHistory(releaseBags: true);
            }

            ObservesPoolChanges = listen;
        }

        private bool IsClipBoundToLiveVoice(AudioClip clip)
        {
            if (clip == null)
            {
                return false;
            }
            if (ReferenceEquals(clip, _pendingClip))
            {
                return true;
            }

            for (int index = 0; index < _voices.Length; ++index)
            {
                AudioSource voice = _voices[index];
                if (voice != null && voice.clip == clip && (voice.isPlaying || _plays[index].Held || _plays[index].paused))
                {
                    return true;
                }
            }

            return false;
        }

        private void HandleCueDestroyed(SfxCue cue)
        {
            _throttle.Forget(cue);
            _playback.ForgetDestroyedCues(cue);
        }

        private void HandleLibraryUnloaded(SfxLibrary unloaded)
        {
            if (ReferenceEquals(unloaded, _library))
            {
                _playback.ClearWarmClips(deferInUse: true);
            }
        }

        private void SeedStreams(Func<int, ISfxRandom> factory)
        {
            bool pending = _seedPending;
            _seedPending = false;
            try
            {
                _playback.SetSeed(PlaybackSeed(), factory);
            }
            catch
            {
                _seedPending = _seedPending || pending;
                throw;
            }

            if (!_seedPending)
            {
                _randomFactory = factory;
            }

            // A replacement requested by this factory takes effect before the next draw.
            _seedPending = !ReferenceEquals(factory, _randomFactory);
        }

        private bool FinishSetup(SfxLibrary selected)
        {
            bool rebuilt;
            try
            {
                if (_busPending && !_rebuildPending)
                {
                    AudioFilterHost.ApplyBus(_hosts, ref _busChain, ref _busPending);
                }
            }
            finally
            {
                _pendingClip = null;
                _preparing = false;
                rebuilt = _rebuildPending;
                bool recoverVoices = _recoverVoicesPending;
                _recoverVoicesPending = false;
                if (rebuilt)
                {
                    _rebuildPending = false;
                    _playback.ClearHistory();
                    BuildVoices(clearWarmClips: !ReferenceEquals(selected, _library));
                }
                else if (recoverVoices && ReferenceEquals(selected, _library))
                {
                    RecoverVoicesAfterConfigurationChange();
                }
            }
            return rebuilt;
        }

        private void BuildVoices(bool clearWarmClips = false)
        {
            SfxLibrary selected = _library;
            try
            {
                PreparePool(selected, clearWarmClips);
            }
            finally
            {
                // Apply a replacement even on a factory error. A further change waits for the next play.
                if (!ReferenceEquals(selected, _library))
                {
                    PreparePool(_library, clearWarmClips: true);
                }
            }
        }

        private void ResetPool(int count, bool clearWarmClips)
        {
            // First, because a callback of the teardown can still ask for one of these plays.
            for (int index = 0; index < _plays.Length; ++index)
            {
                ForgetPlay(index);
            }

            DetachAllExternalDspSlots();
            _dspPool.Clear();
            DestroyVoices();
            if (clearWarmClips)
            {
                _playback.ClearShuffleBags();
                _playback.ClearWarmClips();
            }
            _voices = new AudioSource[count];
            _plays = new VoicePlayback[count];
            _hosts = new AudioFilterHost[count];
            _voiceChainSlots = new DspChainSlot[count];
            _voicePlayChainSlots = new DspChainSlot[count];
            _voiceGraphSlots = new DspGraphSlot[count];
            _states = new SfxVoiceState[count];
#if UNITY_EDITOR
            _observedPlays = new (int, int, int)[count];
#endif
            _heldVoices = new int[count];
            SetPoolSubscriptions(0 < count);
            _heldCount = 0;
            _animatedCount = 0;
            _roundRobin = 0;
        }

        private void PreparePool(SfxLibrary building, bool clearWarmClips)
        {
            _preparing = true;
            // Hierarchy callbacks can run during removal and after each child joins the pool.
            _warming = true;
            bool ready = false;
            try
            {
                int count = building != null ? building.VoiceCount : 0;
                ResetPool(count, clearWarmClips);
                if (0 < count && ReferenceEquals(building, _library))
                {
                    CreateVoices(building, count);
                }
                ready = ReferenceEquals(building, _library);
            }
            finally
            {
                if (!ready)
                {
                    ResetPool(0, clearWarmClips: true);
                }
                _warming = false;
                _preparing = false;
                _rebuildPending = false;
                _recoverVoicesPending = false;
            }
        }

        private void CreateVoices(SfxLibrary building, int count)
        {
            SeedStreams(_randomFactory);
            if (!ReferenceEquals(building, _library))
            {
                return;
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
                host.BindPool(_dspPool);
                host.PrepareCueLowPass();
                _hosts[index] = host;
            }

            IReadOnlyList<SfxCue> cues = building.Cues;
            for (int index = 0; index < cues.Count; ++index)
            {
                SfxCue cue = cues[index];
                if (cue != null)
                {
                    _ = WarmCue(cue);
                }
                if (!ReferenceEquals(building, _library))
                {
                    return;
                }
            }

            _busPending = true;
            AudioFilterHost.ApplyBus(_hosts, ref _busChain, ref _busPending);
        }

        private enum PlaybackMode
        {
            [Obsolete("Choose how to play the cue.", true)]
            Unknown = 0,
            OneShot = 1,
            Continuous = 2,
            Driven = 3,
        }

        private struct VoicePlayback
        {
            public readonly bool IsLoop => mode == PlaybackMode.Continuous || mode == PlaybackMode.Driven;
            public readonly bool Held => IsLoop && !ending;
            public readonly long LoopLease => Held ? issued : 0L;
            public readonly float Gain => gain * scale * level;
            public readonly float Pitch => pitch * pitchScale;
            public readonly bool HasAnimation => fading || scaling || pitching || follow != null;

            // Lease identity.
            public long issued;
            public PlaybackMode mode;
            public SfxCue cue;
            public AudioClip clip;

            // Motion, level and pitch over time. startsAt is the DSP time a delayed or scheduled sound starts, or zero.
            public Transform follow;
            public MusicRamp fade;
            public MusicRamp scaleRamp;
            public MusicRamp pitchRamp;
            public double startsAt;

            // The last sample the player moved this source to: its start or a seek. Zero for a continuous loop, which wraps past it.
            public int origin;

            // Last observed playhead sample for recovering continuous loops and paused voices after an audio configuration reset.
            public int lastSamples;

            // The frame an immediate fade or ramp started in, which its first update skips.
            public int startFrame;
            public int scaleStartFrame;
            public int pitchStartFrame;

            // Playback parameters and spatial state. level is the fade's share of the gain, and pitch excludes the player's.
            public float gain;
            public float scale;
            public float level;
            public float pitch;
            public float pitchScale;
            public float blend;
            public float offset;
            public float startedAt;
            public int slot;
            public SfxPriority priority;

            // Lifecycle and placement flags. ending is set while a stopped play fades out.
            public bool paused;
            public bool pausedByCaller;
            public bool recoveredMidPass;
            public bool ending;
            public bool centred;
            public bool placed;
            public bool fading;
            public bool scaling;
            public bool pitching;
            public bool animated;

            public void ResetTransient()
            {
                issued = 0;
                mode = default;
                cue = null;
                clip = null;
                paused = false;
                pausedByCaller = false;
                ending = false;
            }
        }
    }
}
