namespace WallstopStudios.DxAudio
{
    using System;
    using System.Collections.Generic;
    using UnityEngine;

    /// <summary>
    /// Plays music per context with fades, temporary overrides, and ducks that compose.
    /// </summary>
    /// <remarks>
    /// <list type="bullet">
    /// <item><see cref="PlayContext"/> or <see cref="Play"/> sets what a screen or level plays. The same music
    /// asked for again keeps playing; music still fading out is faded back in from where it is.</item>
    /// <item><see cref="Override"/> plays something else until its lease is released, then hands back.</item>
    /// <item><see cref="Duck"/> holds the music down for a reason until the lease is released. Every live duck
    /// composes into the most restrictive volume and filters, so systems never need to know about each other.</item>
    /// <item><see cref="Volume"/> and <see cref="Muted"/> are the game's music level and on/off settings.</item>
    /// </list>
    /// Everything runs on unscaled time, so a paused game still fades. Filters are Unity's low- and high-pass
    /// components on each voice, switched off while open, so no mixer setup is needed.
    /// </remarks>
    [DisallowMultipleComponent]
    [Icon("Packages/com.wallstop-studios.dxaudio/Editor/Icons/DxAudio.png")]
    [AddComponentMenu("Wallstop Studios/DxAudio/Music Player")]
    public sealed class MusicPlayer : MonoBehaviour
    {
        internal const int VoiceCount = 3;
        private const float SweptReleaseSeconds = 0.5f;
        private const float VolumeRampSeconds = 0.01f;

        /// <summary>Raised when the music that should sound changes to <c>track</c>. Additive.</summary>
        /// <remarks>
        /// The track is the selection the player now plays, which can be the context's music or an override. A
        /// selection that names the same music as the one already sounding is not a change and raises nothing.
        /// </remarks>
        public event Action<MusicTrack> TrackChanged;

        /// <summary>Raised when the music is stopped, finishes, or is silenced. Additive.</summary>
        public event Action Stopped;

        public MusicLibrary Library
        {
            get => _library;
            set => _library = value;
        }

        /// <summary>The chain every music voice runs after its track's own. Setting it reaches the voices already built.</summary>
        public DspChainAsset BusChain
        {
            get => _busChain;
            set
            {
                _busChain = value;
                foreach (Voice voice in _voices)
                {
                    if (voice != null && voice.host != null)
                    {
                        voice.host.BusChain = value;
                    }
                }
            }
        }

        /// <summary>The game's music on/off setting.</summary>
        public bool Muted
        {
            get => _muted;
            set
            {
                _muted = value;
                foreach (Voice voice in _voices)
                {
                    if (voice != null && voice.source != null)
                    {
                        voice.source.mute = value;
                    }
                }
            }
        }

        /// <summary>The game's target music level. It scales every voice and defaults to one.</summary>
        /// <remarks>Values clamp to [0, 1]. NaN leaves the level unchanged. Active voices ramp over 10 ms of update time.</remarks>
        public float Volume
        {
            get => _volumeRamp.to;
            set
            {
                float volume = AudioMath.Clamp01(value);
                if (float.IsNaN(volume) || _volumeRamp.to == volume)
                {
                    return;
                }

                foreach (Voice voice in _voices)
                {
                    if (voice != null && voice.source != null && voice.track != null)
                    {
                        _volumeRamp = _volumeRamp.Retarget(volume, VolumeRampSeconds, MusicEase.Linear);
                        return;
                    }
                }

                _volumeRamp = MusicRamp.At(volume);
            }
        }

        /// <summary>Whether every sounding voice is held at its playhead. State, fades and ducks are kept while paused.</summary>
        /// <remarks>
        /// A track started during the pause waits at its start. A voice that is paused may be reused by a track that
        /// starts during the pause, because neither is audible.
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
                Voice lost = null;
                foreach (Voice voice in _voices)
                {
                    if (voice == null || voice.source == null)
                    {
                        continue;
                    }

                    if (!value)
                    {
                        voice.source.UnPause();
                    }
                    else if (voice.track != null && VoiceClip.HasLostSound(voice.source))
                    {
                        if (voice == _current)
                        {
                            lost = voice;
                        }
                        else
                        {
                            Silence(voice);
                        }
                    }
                    else
                    {
                        voice.source.Pause();
                    }
                }

                // The Stopped callback can resume or replace the music. Finish pausing its neighbors first.
                if (lost != null)
                {
                    Silence(lost);
                }
            }
        }

        /// <summary>The music wanted now: an override when there is one, otherwise the context's.</summary>
        public MusicTrack Current => Selection.Current;

        public bool IsOverridden => Selection.IsOverridden;

        /// <summary>The attenuation applied this frame, partway through a duck's ramp or settled.</summary>
        public MusicAttenuation Attenuation { get; private set; } = MusicAttenuation.Unattenuated;

        /// <summary>What the live ducks compose to, which <see cref="Attenuation"/> is moving toward.</summary>
        public MusicAttenuation TargetAttenuation => _ducks.Current;

        /// <summary>Whether the current music is audible, rather than stopped or on its way out.</summary>
        public bool IsPlaying => _current != null && VoiceClip.IsSounding(_current.source);

        private MusicOverride<MusicTrack> Selection => _selection ??= new MusicOverride<MusicTrack>(OnSelectionChanged, SameMusicComparer.Instance, IsPlayable);

        [SerializeField]
        private MusicLibrary _library;

        [SerializeField]
        [Tooltip("Silences the music while set. It keeps playing underneath, so unmuting resumes in time.")]
        private bool _muted;

        [SerializeField]
        [Tooltip("Keeps the music playing while AudioListener.pause is set, so a pause menu is not silent.")]
        private bool _playsWhilePaused = true;

        [SerializeField]
        [Tooltip("A chain every music voice runs after its track's own, one voice at a time. It cannot hold the sum of the voices under a ceiling. Empty passes through.")]
        private DspChainAsset _busChain;

        private readonly MusicDuckStack _ducks = new();
        private bool _paused;
        private readonly Voice[] _voices = new Voice[VoiceCount];
        private MusicOverride<MusicTrack> _selection;
        private Voice _current;
        private MusicAttenuation _rampFrom = MusicAttenuation.Unattenuated;
        private MusicAttenuation _rampTo = MusicAttenuation.Unattenuated;
        private MusicRamp _duckProgress = MusicRamp.At(1f);
        private MusicRamp _volumeRamp = MusicRamp.At(1f);
#if UNITY_EDITOR
        private float _auditionGain = 1f;
#endif
        private float _clock;

        private static bool IsPlayable(MusicTrack track)
        {
            return track.IsPlayable;
        }

        /// <summary>Plays the track the library lists for <paramref name="context"/>.</summary>
        /// <returns><see langword="false"/>, changing nothing, when the library lists none.</returns>
        public bool PlayContext(string context)
        {
            if (_library == null || !_library.TryGetTrack(context, out MusicTrack track))
            {
                return false;
            }

            Play(track);
            return true;
        }

        /// <summary>Sets the context's music, clearing any override. Null fades to silence.</summary>
        public void Play(MusicTrack track)
        {
            _ = Selection.SetContextTrack(track != null && track.IsPlayable ? track : null);
            Resume();
        }

        /// <summary>Fades the music out and clears any override.</summary>
        public void Stop()
        {
            _ = Selection.SetContextTrack(null);
        }

        /// <summary>Plays <paramref name="track"/> over the context's music until the lease is released or disposed.</summary>
        public MusicOverrideLease Override(MusicTrack track)
        {
            MusicOverrideLease lease = Selection.Take(track);
            if (lease.IsValid)
            {
                Resume();
            }

            return lease;
        }

        public bool ReleaseOverride(in MusicOverrideLease lease)
        {
            return Selection.Release(lease);
        }

        /// <summary>Holds the music down for <paramref name="duck"/> until the lease is released.</summary>
        /// <param name="holder">
        /// Who holds a <see cref="MusicDuckHolders.Many"/> duck. A holder destroyed without releasing is
        /// released for it on the next frame.
        /// </param>
        public MusicDuckLease Duck(MusicDuck duck, UnityEngine.Object holder = null)
        {
            if (duck == null)
            {
                return MusicDuckLease.None;
            }

            MusicAttenuation before = _ducks.Current;
            MusicDuckLease lease = _ducks.Take(duck, duck.Attenuation, holder);
            if (!before.Equals(_ducks.Current))
            {
                RampTowardDucks(duck.ApplySeconds, duck.ApplyEase);
            }

            return lease;
        }

        /// <summary>Gives up exactly the duck <paramref name="lease"/> holds.</summary>
        /// <returns>Whether the music's target changed.</returns>
        public bool Release(in MusicDuckLease lease)
        {
            if (!_ducks.Release(lease))
            {
                return false;
            }

            ReleaseRamp(lease.reason as MusicDuck);
            return true;
        }

        /// <summary>Releases <paramref name="duck"/>, or <paramref name="holder"/>'s hold on a shared one.</summary>
        public bool Unduck(MusicDuck duck, UnityEngine.Object holder = null)
        {
            if (!_ducks.Release(duck, holder))
            {
                return false;
            }

            ReleaseRamp(duck);
            return true;
        }

        public bool IsDucked(MusicDuck duck)
        {
            return _ducks.IsActive(duck);
        }

        /// <summary>Whether <paramref name="lease"/> is still a live hold, rather than released or swept.</summary>
        public bool IsHeld(in MusicDuckLease lease)
        {
            return _ducks.IsHeld(lease);
        }

        /// <summary>Every live duck and who holds it, for a diagnostic.</summary>
        public string DescribeDucks()
        {
            return _ducks.DescribeHolds();
        }

        /// <summary>
        /// Copies every live duck hold into the given arrays, one entry per holder, for an overlay.
        /// </summary>
        /// <returns>The number of live holds, which can exceed the entries written when an array is shorter.</returns>
        public int CopyDuckHolds(IMusicDuckReason[] reasons, object[] holders, long[] ids)
        {
            return _ducks.CopyHolds(reasons, holders, ids);
        }

        internal bool TryObserveDeck(int index, out MusicTrack track, out float fade)
        {
            if (0 <= index && index < _voices.Length)
            {
                Voice voice = _voices[index];
                if (voice != null && voice.track != null && VoiceClip.HoldsSound(voice.source))
                {
                    track = voice.track;
                    fade = voice.fade.Value;
                    return true;
                }
            }

            track = null;
            fade = 0f;
            return false;
        }

#if UNITY_EDITOR
        internal AudioSource GetMonitorSource(int index)
        {
            return _voices[index]?.source;
        }

        internal void SetAuditionGain(float gain)
        {
            if (_auditionGain == gain)
            {
                return;
            }

            _auditionGain = gain;
            float volume = _volumeRamp.Value;
            foreach (Voice voice in _voices)
            {
                if (voice != null && voice.source != null)
                {
                    ApplyVolume(voice, voice.fade.Value, volume);
                }
            }
        }
#endif

        /// <summary>Moves fades, ducks, and player volume on by <paramref name="deltaSeconds"/>. Called each frame.</summary>
        internal void Tick(float deltaSeconds)
        {
            // A non-finite step would poison the clock for every later stop.
            float step = MusicRamp.ClampDuration(deltaSeconds);
            _clock += step;
            if (_ducks.SweepAbandoned(out _))
            {
                RampTowardDucks(SweptReleaseSeconds, MusicEase.InOutSine);
            }

            Attenuation = MusicAttenuation.Lerp(_rampFrom, _rampTo, _duckProgress.Advance(step));
            float volume = _volumeRamp.IsFinished ? _volumeRamp.to : _volumeRamp.Advance(step);
            foreach (Voice voice in _voices)
            {
                if (voice == null || voice.source == null)
                {
                    continue;
                }

                if (voice.track != null && VoiceClip.HasLostSound(voice.source))
                {
                    /*
                        Unity clears the source's clip when the track's clip asset is destroyed, and keeps the source
                        reporting playback with no sound when its audio data is unloaded. Music asked for again starts
                        once a clip with data is back.
                    */
                    Silence(voice);
                    continue;
                }

                if (voice == _current && !_paused && voice.track != null && !voice.source.loop && !voice.source.isPlaying)
                {
                    /*
                        A one-shot track ended on its own. Clear it, so a listener hears the stop and the same context
                        can start again.
                    */
                    Silence(voice);
                    continue;
                }

                float fade = voice.fade.Advance(step);
                if (voice.stop.TryFinish(_clock))
                {
                    Silence(voice);
                    continue;
                }

                Apply(voice, fade, volume);
            }
        }

        private void Update()
        {
            Tick(Time.unscaledDeltaTime);
        }

        private void OnDestroy()
        {
            foreach (Voice voice in _voices)
            {
                if (voice != null && voice.source != null)
                {
                    /*
                        OnDestroy runs only in Play mode for this component, and Destroy is deferred, so a voice
                        already going down with the hierarchy is not destroyed twice.
                    */
                    Destroy(voice.source.gameObject);
                }
            }
        }

        private void OnSelectionChanged(MusicTrack next)
        {
            EnsureVoices();
            float fadeIn = _library != null ? _library.FadeInSeconds : 0f;
            MusicEase fadeInEase = _library != null ? _library.FadeInEase : MusicEase.Linear;
            if (next == null)
            {
                if (_current != null)
                {
                    FadeOut(_current);
                    if (_current != null)
                    {
                        _current = null;
                        Stopped?.Invoke();
                    }
                }

                return;
            }

            bool soundingIsAudible = IsPlaying;
            bool sameAsSounding = _current != null && MusicTrack.SameMusic(_current.track, next);
            Voice reclaimable = FindFadingOut(next);
            switch (MusicHandOff.Decide(sameAsSounding, soundingIsAudible, reclaimable != null))
            {
                case MusicHandOffKind.KeepSounding:
                    return;
                case MusicHandOffKind.ReclaimOutgoing:
                    FadeOut(_current);
                    reclaimable.stop.Cancel();
                    reclaimable.fadingOut = false;
                    reclaimable.fade = reclaimable.fade.Retarget(1f, fadeIn, fadeInEase);
                    _current = reclaimable;
                    TrackChanged?.Invoke(next);
                    return;
                default:
                    FadeOut(_current);
                    _current = StartVoice(next, fadeIn, fadeInEase);
                    TrackChanged?.Invoke(next);
                    return;
            }
        }

        /// <summary>Starts the wanted music again when no voice is playing it, even though the selection did not change.</summary>
        /// <remarks>
        /// A released clip stops the voice and clears what it played, but the announced selection still names that
        /// music. Asking for it again is then not a change, so without this second look the request would play nothing.
        /// The voice counts only while its source still has a clip with its audio data, so a request in the same frame as
        /// a clip comes back is not mistaken for music that is already sounding.
        /// </remarks>
        private void Resume()
        {
            MusicTrack track = Selection.Current;
            if (track == null || !track.IsPlayable)
            {
                return;
            }

            if (_current != null && VoiceClip.HoldsSound(_current.source) && MusicTrack.SameMusic(_current.track, track))
            {
                return;
            }

            OnSelectionChanged(track);
        }

        private Voice StartVoice(MusicTrack track, float fadeIn, MusicEase fadeInEase)
        {
            Voice voice = FreeVoice();
            AudioSource source = voice.source;
            source.Stop();
            source.clip = track.Clip;
            source.loop = track.Loop;
            source.time = track.StartTimeSeconds;
            source.mute = _muted;
            source.ignoreListenerPause = _playsWhilePaused;
            source.outputAudioMixerGroup = _library != null ? _library.MixerGroup : null;
            if (voice.host != null)
            {
                // The chain, the graph and the bus are cleared by the assignment: this voice is starting a new play.
                voice.host.Chain = track.Chain;
                voice.host.Graph = track.Graph;
            }

            voice.track = track;
            voice.fadingOut = false;
            voice.stop.Cancel();
            voice.fade = new MusicRamp(0f, 1f, fadeIn, fadeInEase);
            Apply(voice, voice.fade.Value, _volumeRamp.Value);
            source.Play();
            if (_paused)
            {
                source.Pause();
            }

            return voice;
        }

        private void FadeOut(Voice voice)
        {
            if (voice == null || voice.fadingOut || voice.source == null)
            {
                return;
            }

            /*
                A voice not reporting playback (a clip still loading, a paused listener, a paused player) is stopped
                outright, so it cannot resume later under the music that replaced it. A paused voice is kept: the
                player is holding it on purpose, and its own stop schedule silences it while the pause lasts.
            */
            if (!voice.source.isPlaying && !_paused)
            {
                Silence(voice);
                return;
            }

            float fadeOut = _library != null ? _library.FadeOutSeconds : 0f;
            MusicEase fadeOutEase = _library != null ? _library.FadeOutEase : MusicEase.Linear;
            voice.fadingOut = true;
            voice.fade = voice.fade.Retarget(0f, fadeOut, fadeOutEase);
            voice.stop.Arm(_clock, fadeOut);
        }

        /// <summary>Stops <paramref name="voice"/> and forgets what it played, so it is free for the next track.</summary>
        private void Silence(Voice voice)
        {
            voice.source.Stop();
            voice.track = null;
            voice.fadingOut = false;
            voice.stop.Cancel();
            voice.fade = MusicRamp.At(0f);
            if (voice == _current)
            {
                _current = null;
                Stopped?.Invoke();
            }
        }

        private Voice FindFadingOut(MusicTrack track)
        {
            foreach (Voice voice in _voices)
            {
                if (voice != null && voice.fadingOut && MusicTrack.SameMusic(voice.track, track))
                {
                    return voice;
                }
            }

            return null;
        }

        /// <summary>A silent voice, or else the quietest one fading out, cut short.</summary>
        private Voice FreeVoice()
        {
            Voice quietest = null;
            foreach (Voice voice in _voices)
            {
                if (voice == _current)
                {
                    continue;
                }

                if (!voice.source.isPlaying)
                {
                    return voice;
                }

                if (quietest == null || voice.fade.Value < quietest.fade.Value)
                {
                    quietest = voice;
                }
            }

            return quietest;
        }

        private void RampTowardDucks(float seconds, MusicEase ease)
        {
            _rampFrom = Attenuation;
            _rampTo = _ducks.Current;
            _duckProgress = new MusicRamp(0f, 1f, seconds, ease);
            Attenuation = MusicAttenuation.Lerp(_rampFrom, _rampTo, _duckProgress.Value);
        }

        private void ReleaseRamp(MusicDuck released)
        {
            float seconds = released != null ? released.ReleaseSeconds : SweptReleaseSeconds;
            MusicEase ease = released != null ? released.ReleaseEase : MusicEase.InOutSine;
            RampTowardDucks(seconds, ease);
        }

        private void Apply(Voice voice, float fade, float volume)
        {
            MusicAttenuation attenuation = Attenuation;
            ApplyVolume(voice, fade, volume);
            voice.lowPass.cutoffFrequency = attenuation.lowPassCutoffHz;
            voice.lowPass.enabled = attenuation.lowPassCutoffHz < MusicAttenuation.OpenLowPassCutoffHz;
            voice.highPass.cutoffFrequency = attenuation.highPassCutoffHz;
            voice.highPass.enabled = MusicAttenuation.OpenHighPassCutoffHz < attenuation.highPassCutoffHz;
        }

        private void ApplyVolume(Voice voice, float fade, float volume)
        {
            float trim = voice.track != null ? voice.track.VolumeScale : 1f;
            float gain = trim * fade * Attenuation.volumeScale * volume;
#if UNITY_EDITOR
            gain *= _auditionGain;
#endif
            voice.source.volume = gain;
        }

        private void EnsureVoices()
        {
            for (int index = 0; index < VoiceCount; ++index)
            {
                if (_voices[index] != null && _voices[index].source != null)
                {
                    continue;
                }

                /*
                    Never saved with a scene in edit mode. In Play mode the flag would hide the voices from
                    FindObjectsOfType, so a game's own pause-all could not reach them.
                */
                GameObject child = new($"Music Voice {index}") { hideFlags = Application.isPlaying ? HideFlags.None : HideFlags.DontSave };
                child.transform.SetParent(transform, worldPositionStays: false);
                AudioSource source = child.AddComponent<AudioSource>();
                source.playOnAwake = false;
                source.spatialBlend = 0f;
                source.mute = _muted;
                AudioFilterHost host = child.AddComponent<AudioFilterHost>();
                Voice voice = new(source, child.AddComponent<AudioLowPassFilter>(), child.AddComponent<AudioHighPassFilter>(), host);
                /*
                    Registered before the warm pass, so a chain that throws while preparing cannot leave an untracked
                    child behind and make the next attempt create another.
                */
                _voices[index] = voice;
                host.BusChain = _busChain;
                WarmChains(host);
            }
        }

        /// <summary>Prepares the bus and every listed track's chain and graph on <paramref name="host" />, so a play of them allocates nothing.</summary>
        private void WarmChains(AudioFilterHost host)
        {
            host.Warm(_busChain);
            if (_library == null)
            {
                return;
            }

            IReadOnlyList<MusicTrack> tracks = _library.Tracks;
            for (int index = 0; index < tracks.Count; ++index)
            {
                MusicTrack track = tracks[index];
                if (track != null)
                {
                    host.Warm(track.Chain);
                    host.Warm(track.Graph);
                }
            }
        }

        private sealed class Voice
        {
            public readonly AudioSource source;
            public readonly AudioLowPassFilter lowPass;
            public readonly AudioHighPassFilter highPass;
            public readonly AudioFilterHost host;
            public readonly MusicStopSchedule stop = new();
            public MusicTrack track;
            public MusicRamp fade = MusicRamp.At(0f);
            public bool fadingOut;

            public Voice(AudioSource source, AudioLowPassFilter lowPass, AudioHighPassFilter highPass, AudioFilterHost host)
            {
                this.source = source;
                this.lowPass = lowPass;
                this.highPass = highPass;
                this.host = host;
                lowPass.enabled = false;
                highPass.enabled = false;
            }
        }

        private sealed class SameMusicComparer : System.Collections.Generic.IEqualityComparer<MusicTrack>
        {
            public static readonly SameMusicComparer Instance = new();

            public bool Equals(MusicTrack first, MusicTrack second)
            {
                return MusicTrack.SameMusic(first, second);
            }

            public int GetHashCode(MusicTrack track)
            {
                return track == null || track.Clip == null ? 0 : track.Clip.GetHashCode();
            }
        }
    }
}
