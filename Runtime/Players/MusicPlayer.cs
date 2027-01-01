namespace WallstopStudios.DxAudio
{
    using System;
    using System.Collections.Generic;
    using System.Runtime.ExceptionServices;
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
    /// <item><see cref="TryUseExternalMix"/> lets the caller drive the selected voice and mix the ducks.</item>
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
        private const double HandOffCleanupMarginSeconds = 0.15d;

        /// <summary>Raised when the music that should sound changes to <c>track</c>. Additive.</summary>
        /// <remarks>
        /// The track is the selection the player now plays, which can be the context's music or an override. A
        /// selection that names the same music as the one already sounding is not a change and raises nothing.
        /// </remarks>
        public event Action<MusicTrack> TrackChanged;

        /// <summary>Raised when the music is stopped, finishes, or is silenced. Additive.</summary>
        public event Action Stopped;

        private static readonly MusicPlayOptions AsAuthored = new();

        public MusicLibrary Library
        {
            get => _library;
            set => _library = value;
        }

        /// <summary>The chain every music voice runs after its track's own. Setting it reaches the voices already built.</summary>
        /// <remarks>
        /// A change inside an effect factory waits until it returns. If the replacement also changes,
        /// a later play or bus assignment can finish the switch. A failed bus leaves the previous one playing
        /// unless its factory requested a replacement. That request can take effect before the error reaches the caller.
        /// </remarks>
        public DspChainAsset BusChain
        {
            get => _busChain;
            set
            {
                _busChain = value;
                _busPending = true;
                if (_voices[0] != null)
                {
                    PrepareVoices();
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
                    if (voice == null)
                    {
                        continue;
                    }

                    if (voice.source != null)
                    {
                        voice.source.mute = value;
                    }

                    if (voice.introSource != null)
                    {
                        voice.introSource.mute = value;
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
                    if (voice != null && InUse(voice) && voice.source != null)
                    {
                        _volumeRamp = _volumeRamp.Retarget(volume, VolumeRampSeconds, MusicEase.Linear);
                        return;
                    }
                }

                _volumeRamp = MusicRamp.At(volume);
            }
        }

        /// <summary>The game's target pitch and playback speed for every music voice. Defaults to one.</summary>
        /// <remarks>
        /// Values clamp as in <see cref="AudioPitchMath.ClampPitchScale"/>. NaN leaves the pitch unchanged.
        /// Assigning this property applies at once and cancels any active pitch ramp.
        /// </remarks>
        public float Pitch
        {
            get => _pitchRamp.to;
            set
            {
                if (float.IsNaN(value))
                {
                    return;
                }

                float pitch = AudioPitchMath.ClampPitchScale(value);
                _pitchRamp = MusicRamp.At(pitch);
                ApplyPitch(pitch, AudioSettings.dspTime);
            }
        }

        /// <summary>Whether every sounding voice is held at its playhead. State, fades and ducks are kept while paused.</summary>
        /// <remarks>
        /// A track started during the pause waits at its start. Paused tracks keep their voices until their
        /// fades finish or the player needs the quietest outgoing voice for another track.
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
                double dspNow = AudioSettings.dspTime;
                Voice lost = null;
                foreach (Voice voice in _voices)
                {
                    if (voice == null || voice.source == null || !InUse(voice))
                    {
                        continue;
                    }

                    // The listener pause may have ended since the request, before Tick could check it.
                    bool replay = voice == _current && _checkOnResume;
                    if (voice.hasPendingIntro)
                    {
                        if (!value)
                        {
                            if (InUse(voice))
                            {
                                if (HasLostSound(voice))
                                {
                                    if (voice == _current)
                                    {
                                        lost = voice;
                                    }
                                    else
                                    {
                                        Silence(voice);
                                    }
                                    continue;
                                }

                                if (WaitingForPlayback(voice))
                                {
                                    voice.introSuspended = true;
                                    voice.waitingToPlay = true;
                                }
                                else
                                {
                                    voice.introSuspended = false;
                                    ResumePendingIntro(voice, _pitchRamp.Value, dspNow);
                                    if (replay && (voice.source.isPlaying || (voice.introSource != null && voice.introSource.isPlaying)))
                                    {
                                        _checkOnResume = false;
                                    }
                                }
                            }
                            continue;
                        }

                        if (HasHandedOffToMain(voice, dspNow))
                        {
                            CompleteIntroHandOff(voice);
                        }
                        else if (InUse(voice) && (HasLostSound(voice) || (!replay && Finished(voice, out _) && AreClipsLoaded(voice))))
                        {
                            if (voice == _current)
                            {
                                lost = voice;
                            }
                            else
                            {
                                Silence(voice);
                            }
                            continue;
                        }
                        else if (IsIntroHandOffComplete(voice, dspNow))
                        {
                            CompleteIntroHandOff(voice);
                        }
                        else
                        {
                            PausePendingIntro(voice);
                            if (replay)
                            {
                                _checkOnResume = false;
                            }
                            continue;
                        }
                    }

                    if (!value)
                    {
                        voice.source.UnPause();
                    }
                    else if (
                        InUse(voice) && (VoiceClip.HasLostSound(voice.source) || (!replay && Finished(voice, out _) && voice.source.clip.loadState == AudioDataLoadState.Loaded))
                    )
                    {
                        if (voice == _current)
                        {
                            lost = voice;
                        }
                        else
                        {
                            Silence(voice);
                        }
                        continue;
                    }

                    // A running voice before Pause or after UnPause has already answered the request.
                    if (voice.source.isPlaying)
                    {
                        voice.waitingToPlay = value;
                        if (replay)
                        {
                            _checkOnResume = false;
                        }
                    }
                    if (value)
                    {
                        if (voice.source.clip != null)
                        {
                            voice.lastSamples = voice.source.timeSamples;
                        }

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
        public bool IsPlaying =>
            _current != null
            && !HasLostSound(_current, requireData: true)
            && (_current.source.isPlaying || (_current.hasPendingIntro && _current.introSource != null && _current.introSource.isPlaying));

        /// <summary>The gain of the externally mixed voice before track trim, player volume, mute and audition.</summary>
        /// <remarks>
        /// A new track starts at zero. A track reclaimed during its fade keeps its gain. Finite writes clamp to
        /// [0, 1] and apply at once. Without a selected external voice the value is zero and writes do nothing.
        /// </remarks>
        public float CurrentVoiceGain
        {
            get => CanMixCurrent ? _current.fade.Value : 0f;
            set
            {
                if (!AudioMath.IsFinite(value) || !CanMixCurrent)
                {
                    return;
                }
                _current.fade = MusicRamp.At(AudioMath.Clamp01(value));
                ApplyVolume(_current, _current.fade.Value, _volumeRamp.Value);
            }
        }

        internal int DeckCount => _voices.Length;

        // A factory can run after selection changes and before the new voice starts.
        private bool CanMixCurrent => _externalMix && _current != null && _current.track != null && ReferenceEquals(_current.track, Current) && !HasLostSound(_current);

        // A chain factory can destroy the active bus and throw before any of the voices switch.
        private bool BusNeedsUpdate => _busPending || (!ReferenceEquals(_busChain, null) && _busChain == null);

        private MusicOverride<MusicTrack> Selection =>
            _selection ??= new MusicOverride<MusicTrack>(OnSelectionChanged, new SameMusicComparer(this), IsPlayable)
            {
                OnEquivalentTrack = KeepVoice,
                OnSelectionReleased = ClearTransitionOptions,
            };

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
        private Voice[] _voices = new Voice[VoiceCount];
        private AudioFilterHost[] _hosts = new AudioFilterHost[VoiceCount * 2];
        private MusicOverride<MusicTrack> _selection;
        private bool _preparing;
        private bool _checkOnResume;
        private bool _busPending;
        private bool _selectionPending;
        private Voice _current;
        private Voice _stopping;
        private bool _externalMix;
        private MusicAttenuation _rampFrom = MusicAttenuation.Unattenuated;
        private MusicAttenuation _rampTo = MusicAttenuation.Unattenuated;
        private MusicRamp _duckProgress = MusicRamp.At(1f);
        private MusicRamp _volumeRamp = MusicRamp.At(1f);
        private MusicRamp _pitchRamp = MusicRamp.At(1f);
        private MusicPlayOptions _transitionOptions = new();
        private bool _shortenOutgoingFades;
        private AudioSettings.AudioConfigurationChangeHandler _deviceChangedHandler;
        private bool _observesDeviceChanges;
#if UNITY_EDITOR
        private float _auditionGain = 1f;
#endif

        private static int MainHostIndex(int voiceIndex)
        {
            return voiceIndex * 2;
        }

        private static int IntroHostIndex(int voiceIndex)
        {
            return (voiceIndex * 2) + 1;
        }

        private static bool CanStartTrack(MusicTrack track)
        {
            return track != null && VoiceClip.CanStart(track.Clip) && (track.IntroClip == null || VoiceClip.CanStart(track.IntroClip));
        }

        private static bool HasLostSound(Voice voice, bool requireData = false)
        {
            if (voice == null || VoiceClip.HasLostSound(voice.source, requireData))
            {
                return true;
            }

            return voice.hasPendingIntro && VoiceClip.HasLostSound(voice.introSource, requireData);
        }

        private static bool HoldsSound(Voice voice)
        {
            return !HasLostSound(voice, requireData: true);
        }

        private static bool AreClipsLoaded(Voice voice)
        {
            if (voice == null || voice.source == null || voice.source.clip == null || voice.source.clip.loadState != AudioDataLoadState.Loaded)
            {
                return false;
            }

            if (!voice.hasPendingIntro)
            {
                return true;
            }

            return voice.introSource != null && voice.introSource.clip != null && voice.introSource.clip.loadState == AudioDataLoadState.Loaded;
        }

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

        // A source waiting on the listener or a clip load can still have the right music queued.
        private static bool WaitingForPlayback(AudioSource source)
        {
            AudioClip clip = source.clip;
            return (!source.ignoreListenerPause && AudioListener.pause) || (clip != null && clip.loadState == AudioDataLoadState.Loading);
        }

        private static bool WaitingForPlayback(Voice voice)
        {
            if (WaitingForPlayback(voice.source))
            {
                return true;
            }

            return voice.hasPendingIntro && voice.introSource != null && WaitingForPlayback(voice.introSource);
        }

        private static bool HasHandedOffToMain(Voice voice, double dspTime)
        {
            if (voice == null || !voice.hasPendingIntro || voice.introSuspended || WaitingForPlayback(voice.source) || !VoiceClip.IsSounding(voice.source))
            {
                return false;
            }

            AudioSource intro = voice.introSource;
            if (intro != null && (intro.isPlaying || !VoiceClip.IsAtRest(intro, voice.introOriginSamples)))
            {
                return false;
            }

            return (voice.source.clip != null && 0 < voice.source.timeSamples) || (0d < voice.mainStartDspTime && voice.mainStartDspTime <= dspTime);
        }

        private static bool IsIntroHandOffComplete(Voice voice, double dspTime)
        {
            if (voice.introSuspended || WaitingForPlayback(voice) || !voice.source.isPlaying)
            {
                return false;
            }

            AudioSource intro = voice.introSource;
            if (intro != null && !intro.isPlaying && !VoiceClip.IsAtRest(intro, voice.introOriginSamples))
            {
                return false;
            }

            bool introAtRest = intro == null || (!intro.isPlaying && VoiceClip.IsAtRest(intro, voice.introOriginSamples));
            if (introAtRest && ((0d < voice.mainStartDspTime && voice.mainStartDspTime <= dspTime) || (voice.source.clip != null && 0 < voice.source.timeSamples)))
            {
                return true;
            }

            return 0d < voice.mainStartDspTime && voice.mainStartDspTime + HandOffCleanupMarginSeconds <= dspTime;
        }

        private static void CompleteIntroHandOff(Voice voice)
        {
            voice.hasPendingIntro = false;
            voice.introSuspended = false;
            voice.introStartDspTime = 0d;
            voice.mainStartDspTime = 0d;
            voice.introOriginSamples = 0;
            voice.introLastSamples = 0;
            if (voice.introSource != null)
            {
                voice.introSource.Stop();
                voice.introSource.clip = null;
            }
        }

        private static void PausePendingIntro(Voice voice)
        {
            AudioSource intro = voice.introSource;
            if (intro != null)
            {
                if (intro.clip != null)
                {
                    if (intro.isPlaying || !VoiceClip.IsAtRest(intro, voice.introOriginSamples))
                    {
                        voice.introLastSamples = ClampSamples(intro.clip, intro.timeSamples);
                    }

                    intro.Stop();
                    intro.timeSamples = voice.introLastSamples;
                }
                else
                {
                    intro.Stop();
                }
            }

            voice.source.Stop();
            if (voice.source.clip != null)
            {
                voice.source.timeSamples = 0;
            }

            voice.introStartDspTime = 0d;
            voice.mainStartDspTime = 0d;
            voice.waitingToPlay = true;
        }

        private static void ConfigureHost(AudioFilterHost host, MusicTrack track)
        {
            if (host != null)
            {
                host.Chain = track.Chain;
                host.Graph = track.Graph;
                host.PlayChain = null;
                host.RestartEffects();
            }
        }

        private static void DestroyChildObject(GameObject child)
        {
            if (Application.isPlaying)
            {
                Destroy(child);
            }
            else
            {
                DestroyImmediate(child);
            }
        }

        private static void ReschedulePendingIntroForPitch(Voice voice, float pitch, double dspNow)
        {
            AudioSource intro = voice.introSource;
            AudioClip introClip = intro != null ? intro.clip : null;
            if (intro == null || introClip == null || (0d < voice.mainStartDspTime && voice.mainStartDspTime <= dspNow))
            {
                voice.scheduledPitch = pitch;
                return;
            }

            // Do not stamp scheduledPitch on transient pauses or waiting states so playback reschedules once it resumes.
            if (voice.introSuspended || WaitingForPlayback(voice) || !intro.isPlaying)
            {
                return;
            }

            if (
                MusicIntroSchedule.TryRescheduleMainStart(
                    introClip.samples,
                    introClip.frequency,
                    voice.introOriginSamples,
                    intro.timeSamples,
                    voice.introStartDspTime,
                    pitch,
                    dspNow,
                    out double newMainStartDsp
                )
            )
            {
                voice.mainStartDspTime = newMainStartDsp;
                intro.SetScheduledEndTime(newMainStartDsp);
                voice.source.Stop();
                if (voice.source.clip != null)
                {
                    voice.source.timeSamples = 0;
                    voice.source.PlayScheduled(newMainStartDsp);
                }
            }

            voice.scheduledPitch = pitch;
        }

        private static bool Finished(Voice voice, out bool checkOnResume, bool paused = false)
        {
            AudioSource source = voice.source;
            if (voice.hasPendingIntro)
            {
                if (paused)
                {
                    checkOnResume = !voice.waitingToPlay;
                    return false;
                }

                AudioSource intro = voice.introSource;
                bool introPlaying = intro != null && intro.isPlaying;
                bool mainPlaying = source.isPlaying;
                if (introPlaying || mainPlaying)
                {
                    voice.waitingToPlay = false;
                    checkOnResume = false;
                    return false;
                }

                if (voice.introSuspended || WaitingForPlayback(source) || (intro != null && WaitingForPlayback(intro)))
                {
                    checkOnResume = !voice.waitingToPlay;
                    return false;
                }

                voice.waitingToPlay = false;
                if ((intro != null && intro.isPlaying) || source.isPlaying)
                {
                    checkOnResume = false;
                    return false;
                }

                bool atRest = (intro == null || VoiceClip.IsAtRest(intro, voice.introOriginSamples)) && VoiceClip.IsAtRest(source, voice.originSamples);
                checkOnResume = false;
                return atRest;
            }

            bool playing = source.isPlaying;
            if (!playing && (paused || WaitingForPlayback(source)))
            {
                checkOnResume = !voice.waitingToPlay;
                return false;
            }

            // The clip could have finished loading and started playback between those two reads.
            voice.waitingToPlay = false;
            checkOnResume = false;
            return !playing && !source.isPlaying && VoiceClip.IsAtRest(source, voice.originSamples);
        }

        /// <summary>Lets the caller control the selected voice with <see cref="CurrentVoiceGain"/> before playback begins.</summary>
        /// <remarks>
        /// Call once before choosing any music. Returns false during or after voice preparation.
        /// Duck leases still compose into <see cref="TargetAttenuation"/>. The caller applies that target,
        /// including the filters. <see cref="Attenuation"/> stays neutral. Reuse a track instance to continue it.
        /// Departing voices fade independently. If all three are busy, the player creates and keeps an extra
        /// voice for each new peak in simultaneous tracks.
        /// </remarks>
        public bool TryUseExternalMix()
        {
            if (_preparing || _voices[0] != null)
            {
                return false;
            }
            _externalMix = true;
            Attenuation = MusicAttenuation.Unattenuated;
            return true;
        }

        /// <summary>Moves every music voice's pitch and playback speed to <paramref name="pitch"/> over <paramref name="rampSeconds"/>.</summary>
        /// <remarks>
        /// Values clamp as in <see cref="AudioPitchMath.ClampPitchScale"/>. NaN leaves the pitch unchanged.
        /// Zero, negative, and non-finite durations apply immediately. Unknown ease values evaluate as <see cref="MusicEase.Linear"/>.
        /// </remarks>
        public void SetPitch(float pitch, float rampSeconds = 0f, MusicEase ease = MusicEase.Linear)
        {
            if (float.IsNaN(pitch))
            {
                return;
            }

            float bounded = AudioPitchMath.ClampPitchScale(pitch);
            float duration = MusicRamp.ClampDuration(rampSeconds);
            double dspNow = AudioSettings.dspTime;
            if (duration <= 0f)
            {
                _pitchRamp = MusicRamp.At(bounded);
                ApplyPitch(bounded, dspNow);
                return;
            }

            if (_pitchRamp.Value == bounded && _pitchRamp.to == bounded)
            {
                _pitchRamp = MusicRamp.At(bounded);
                ApplyPitch(bounded, dspNow);
                return;
            }

            MusicEase sanitizedEase = MusicPlayOptions.SanitizeEase(ease);
            if (!_pitchRamp.IsFinished && _pitchRamp.to == bounded && _pitchRamp.seconds == duration && _pitchRamp.ease == sanitizedEase)
            {
                return;
            }

            _pitchRamp = _pitchRamp.Retarget(bounded, duration, sanitizedEase);
            ApplyPitch(_pitchRamp.Value, dspNow);
        }

        /// <summary>Plays the track the library lists for <paramref name="context"/>.</summary>
        /// <returns><see langword="false"/>, changing nothing, when the library lists none.</returns>
        public bool PlayContext(string context)
        {
            return PlayContext(context, AsAuthored);
        }

        /// <summary>Plays the track the library lists for <paramref name="context"/> with per-call transition options.</summary>
        /// <returns><see langword="false"/>, changing nothing, when the library lists none.</returns>
        public bool PlayContext(string context, in MusicPlayOptions options)
        {
            if (_library == null || !_library.TryGetTrack(context, out MusicTrack track))
            {
                return false;
            }

            Play(track, options);
            return true;
        }

        /// <summary>Sets the context's music, clearing any override. Null fades to silence.</summary>
        public void Play(MusicTrack track)
        {
            Play(track, AsAuthored);
        }

        /// <summary>Sets the context's music with per-call transition options, clearing any override. Null fades to silence.</summary>
        public void Play(MusicTrack track, in MusicPlayOptions options)
        {
            MusicTrack requested = track != null && IsPlayable(track) ? track : null;
            _transitionOptions = options;
            _shortenOutgoingFades = false;
            try
            {
                if (!Selection.SetContextTrack(requested) || BusNeedsUpdate || _selectionPending)
                {
                    if (!_preparing && ReferenceEquals(Selection.Current, requested))
                    {
                        _transitionOptions = options;
                    }

                    Resume();
                }
            }
            finally
            {
                if (!_preparing && !_selectionPending)
                {
                    ClearTransitionOptions();
                }
            }
        }

        /// <summary>Fades the music out and clears any override.</summary>
        public void Stop()
        {
            ClearTransitionOptions();
            try
            {
                _ = Selection.SetContextTrack(null);
            }
            finally
            {
                if (!_preparing && !_selectionPending)
                {
                    ClearTransitionOptions();
                }
            }
        }

        /// <summary>Fades the music out over <paramref name="fadeOutSeconds"/> with <paramref name="ease"/> and clears any override.</summary>
        /// <remarks>
        /// Zero, negative, and non-finite durations cut playback immediately. Unknown ease values evaluate as
        /// <see cref="MusicEase.Linear"/>. Any voice already fading out whose remaining fade exceeds
        /// <paramref name="fadeOutSeconds"/> is shortened to match.
        /// </remarks>
        public void Stop(float fadeOutSeconds, MusicEase ease = MusicEase.InOutSine)
        {
            float clamped = MusicRamp.ClampDuration(fadeOutSeconds);
            MusicEase sanitized = MusicPlayOptions.SanitizeEase(ease);
            _transitionOptions = new MusicPlayOptions { FadeOutSeconds = clamped, FadeOutEase = sanitized };
            _shortenOutgoingFades = true;
            try
            {
                if (!Selection.SetContextTrack(null))
                {
                    if (_preparing)
                    {
                        _selectionPending = true;
                    }
                    else
                    {
                        ShortenOutgoingFades(clamped, sanitized);
                    }
                }
            }
            finally
            {
                if (!_preparing && !_selectionPending)
                {
                    ClearTransitionOptions();
                }
            }
        }

        /// <summary>Plays <paramref name="track"/> over the context's music and earlier overrides until the lease is released or disposed.</summary>
        public MusicOverrideLease Override(MusicTrack track)
        {
            return Override(track, AsAuthored);
        }

        /// <summary>Plays <paramref name="track"/> over the context's music and earlier overrides with per-call transition options.</summary>
        public MusicOverrideLease Override(MusicTrack track, in MusicPlayOptions options)
        {
            if (track == null || !IsPlayable(track))
            {
                return MusicOverrideLease.None;
            }

            _transitionOptions = options;
            _shortenOutgoingFades = false;
            try
            {
                MusicOverrideLease lease = Selection.Take(track, out bool changed);
                if (lease.IsValid && (!changed || _selectionPending))
                {
                    try
                    {
                        if (!_preparing && ReferenceEquals(Selection.Current, track))
                        {
                            _transitionOptions = options;
                        }

                        Resume();
                    }
                    catch
                    {
                        // Restarting lost audio can throw even when the selected track stayed the same.
                        lease.Dispose();
                        throw;
                    }
                }

                return lease;
            }
            finally
            {
                if (!_preparing && !_selectionPending)
                {
                    ClearTransitionOptions();
                }
            }
        }

        public bool ReleaseOverride(in MusicOverrideLease lease)
        {
            return Selection.Release(lease);
        }

        /// <summary>Whether <paramref name="lease"/> is still a live override in this player's stack.</summary>
        public bool IsHeld(in MusicOverrideLease lease)
        {
            return _selection != null && _selection.IsHeld(lease);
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
                if (voice != null && voice.track != null && HoldsSound(voice))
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
            Voice voice = _voices[index];
            if (voice == null)
            {
                return null;
            }

            return voice.hasPendingIntro && voice.introSource != null ? voice.introSource : voice.source;
        }

        internal AudioSource GetMainMonitorSource(int index)
        {
            return _voices[index]?.source;
        }

        internal AudioSource GetIntroMonitorSource(int index)
        {
            return _voices[index]?.introSource;
        }

        internal bool TryGetIntroSchedule(int index, out double introStartDspTime, out double mainStartDspTime)
        {
            if (0 <= index && index < _voices.Length)
            {
                Voice voice = _voices[index];
                if (voice != null && voice.hasPendingIntro)
                {
                    introStartDspTime = voice.introStartDspTime;
                    mainStartDspTime = voice.mainStartDspTime;
                    return true;
                }
            }

            introStartDspTime = 0d;
            mainStartDspTime = 0d;
            return false;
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
            Tick(deltaSeconds, AudioSettings.dspTime);
        }

        /// <summary>Moves fades, ducks, pitch, and intro-to-loop hand-offs using <paramref name="dspTime"/>.</summary>
        internal void Tick(float deltaSeconds, double dspTime)
        {
            float step = MusicRamp.ClampDuration(deltaSeconds);
            if (_ducks.SweepAbandoned(out _))
            {
                RampTowardDucks(SweptReleaseSeconds, MusicEase.InOutSine);
            }

            if (!_externalMix)
            {
                Attenuation = MusicAttenuation.Lerp(_rampFrom, _rampTo, _duckProgress.Advance(step));
            }
            float volume = _volumeRamp.IsFinished ? _volumeRamp.to : _volumeRamp.Advance(step);
            float pitch = _pitchRamp.IsFinished ? _pitchRamp.to : _pitchRamp.Advance(step);
            bool ended = false;
            bool replay = false;
            foreach (Voice voice in _voices)
            {
                if (voice == null || !InUse(voice) || voice.source == null)
                {
                    continue;
                }

                if (!_paused && HasHandedOffToMain(voice, dspTime))
                {
                    CompleteIntroHandOff(voice);
                }

                if (HasLostSound(voice))
                {
                    if (voice == _current)
                    {
                        ended = true;
                    }
                    else
                    {
                        Silence(voice);
                    }
                    continue;
                }

                if (voice.hasPendingIntro)
                {
                    AudioSource intro = voice.introSource;
                    if (!voice.introSuspended && intro != null && intro.clip != null && (intro.isPlaying || !VoiceClip.IsAtRest(intro, voice.introOriginSamples)))
                    {
                        voice.introLastSamples = intro.timeSamples;
                    }

                    if (!_paused)
                    {
                        bool mainAlreadyAdvanced =
                            !voice.introSuspended
                            && intro != null
                            && !intro.isPlaying
                            && VoiceClip.IsAtRest(intro, voice.introOriginSamples)
                            && voice.source.clip != null
                            && 0 < voice.source.timeSamples;
                        if (mainAlreadyAdvanced)
                        {
                            CompleteIntroHandOff(voice);
                        }
                        else if (WaitingForPlayback(voice))
                        {
                            if (!voice.introSuspended)
                            {
                                PausePendingIntro(voice);
                                voice.introSuspended = true;
                            }
                        }
                        else if (voice.introSuspended)
                        {
                            voice.introSuspended = false;
                            ResumePendingIntro(voice, pitch, dspTime);
                        }
                        else if (IsIntroHandOffComplete(voice, dspTime))
                        {
                            CompleteIntroHandOff(voice);
                        }
                    }
                }

                if (!voice.hasPendingIntro && voice.source.clip != null && (voice.source.isPlaying || !VoiceClip.IsAtRest(voice.source, voice.originSamples)))
                {
                    voice.lastSamples = voice.source.timeSamples;
                }

                if (voice.waitingToPlay && !_paused && !WaitingForPlayback(voice))
                {
                    voice.waitingToPlay = false;
                }
                if (voice == _current && !_paused && (_checkOnResume || voice.hasPendingIntro || !voice.source.loop))
                {
                    // A pause or background load can hide the end of a one-shot.
                    ended = Finished(voice, out bool waiting);
                    replay = ended && _checkOnResume && (_externalMix ? ReferenceEquals(voice.track, Current) : MusicTrack.SameMusic(voice.track, Current)) && HoldsSound(voice);
                    _checkOnResume = _checkOnResume && waiting;
                    if (ended)
                    {
                        continue;
                    }
                }

                float fade = voice.fade.Advance(step);
                if (voice.fadingOut && voice.fade.IsFinished)
                {
                    Silence(voice);
                    continue;
                }

                Apply(voice, fade, volume, pitch);
                if (voice.hasPendingIntro && !_paused && !voice.introSuspended && voice.scheduledPitch != pitch)
                {
                    ReschedulePendingIntroForPitch(voice, pitch, dspTime);
                }
            }

            // Finish every fade before a listener can throw or replace a voice.
            if (replay)
            {
                OnSelectionChanged(Current);
            }
            else if (ended)
            {
                Silence(_current);
            }
        }

        /// <summary>Recovers active and paused music decks that Unity stopped during an audio configuration reset.</summary>
        internal void OnAudioConfigurationChanged(bool deviceChanged)
        {
            double dspNow = AudioSettings.dspTime;
            Voice lostCurrent = null;
            foreach (Voice voice in _voices)
            {
                if (voice == null || !InUse(voice) || voice.source == null)
                {
                    continue;
                }

                AudioSource source = voice.source;
                if (voice.hasPendingIntro)
                {
                    AudioSource intro = voice.introSource;
                    bool alreadyHandedOff =
                        IsIntroHandOffComplete(voice, dspNow)
                        || (
                            !_paused
                            && !voice.introSuspended
                            && !WaitingForPlayback(voice)
                            && (intro == null || !intro.isPlaying)
                            && ((0d < voice.mainStartDspTime && voice.mainStartDspTime <= dspNow) || (source.clip != null && 0 < source.timeSamples))
                        );
                    if (alreadyHandedOff)
                    {
                        CompleteIntroHandOff(voice);
                    }
                    else
                    {
                        if (intro != null && intro.isPlaying && source.isPlaying)
                        {
                            continue;
                        }

                        if (!HoldsSound(voice) || !source.isActiveAndEnabled || intro == null || !intro.isActiveAndEnabled)
                        {
                            if (voice == _current)
                            {
                                lostCurrent = voice;
                            }
                            else
                            {
                                Silence(voice);
                            }

                            continue;
                        }

                        int resumeIntroSamples = ClampSamples(intro.clip, voice.introLastSamples);
                        voice.introLastSamples = resumeIntroSamples;
                        if (_paused || voice.introSuspended || WaitingForPlayback(voice))
                        {
                            intro.Stop();
                            intro.timeSamples = resumeIntroSamples;
                            source.Stop();
                            source.timeSamples = 0;
                            voice.introStartDspTime = 0d;
                            voice.mainStartDspTime = 0d;
                            voice.introSuspended = !_paused;
                            voice.waitingToPlay = true;
                        }
                        else
                        {
                            ResumePendingIntro(voice, _pitchRamp.Value, dspNow);
                        }

                        continue;
                    }
                }

                if (source.isPlaying)
                {
                    continue;
                }

                if (!VoiceClip.HoldsSound(source) || !source.isActiveAndEnabled)
                {
                    if (voice == _current)
                    {
                        lostCurrent = voice;
                    }
                    else
                    {
                        Silence(voice);
                    }

                    continue;
                }

                int resumeSamples = ClampSamples(source.clip, voice.lastSamples);
                source.timeSamples = resumeSamples;
                voice.originSamples = source.loop ? 0 : resumeSamples;
                source.pitch = _pitchRamp.Value;
                source.Play();
                if (_paused)
                {
                    source.Pause();
                    voice.waitingToPlay = true;
                }
                else
                {
                    voice.waitingToPlay = WaitingForPlayback(source);
                }
            }

            if (lostCurrent != null)
            {
                try
                {
                    Silence(lostCurrent);
                }
                catch (Exception error)
                {
                    Debug.LogException(error, this);
                }
            }
        }

        private void OnEnable()
        {
            SetDeviceSubscription(true);
        }

        private void Update()
        {
            Tick(Time.unscaledDeltaTime);
        }

        private void OnDestroy()
        {
            SetDeviceSubscription(false);
            foreach (Voice voice in _voices)
            {
                if (voice == null)
                {
                    continue;
                }

                if (voice.source != null)
                {
                    /*
                        OnDestroy runs only in Play mode for this component, and Destroy is deferred, so a voice
                        already going down with the hierarchy is not destroyed twice.
                    */
                    Destroy(voice.source.gameObject);
                }

                if (voice.introSource != null)
                {
                    Destroy(voice.introSource.gameObject);
                }
            }
        }

        private bool IsPlayable(MusicTrack track)
        {
            return track.IsPlayable && (!_externalMix || CanStartTrack(track));
        }

        private bool MatchesTrack(Voice voice, MusicTrack track)
        {
            if (_externalMix)
            {
                return voice != null && track != null && ReferenceEquals(voice.track, track);
            }
            return voice != null && (MusicTrack.SameMusic(voice.track, track) || (voice.track == null && voice.identity.Matches(track)));
        }

        private void KeepVoice(MusicTrack previous, MusicTrack next)
        {
            // The owner may destroy the previous asset as soon as the selection changes.
            KeepPreparedVoices(next);
        }

        private void OnSelectionChanged(MusicTrack next)
        {
            _selectionPending = true;
            PrepareVoices();
        }

        private void KeepPreparedVoices(MusicTrack next)
        {
            if (next == null)
            {
                return;
            }

            // Keep the playhead even if a callback retires the old asset before returning.
            foreach (Voice voice in _voices)
            {
                if (MatchesTrack(voice, next))
                {
                    voice.track = next;
                    voice.identity = PlaybackIdentity.From(next);
                }
            }
        }

        private void PrepareVoices()
        {
            if (_preparing)
            {
                if (_selectionPending)
                {
                    KeepPreparedVoices(Current);
                }
                return;
            }
            Voice prepared = null;
            ExceptionDispatchInfo firstError = null;
            _preparing = true;
            try
            {
                /*
                    Each effect can select another track. Settle a finite chain without nesting calls.
                    Bound work even when a factory always creates another track. A later request can retry.
                */
                for (int pass = 0; pass < 8; ++pass)
                {
                    bool select = _selectionPending;
                    try
                    {
                        if (select)
                        {
                            prepared = PrepareSelection();
                            _selectionPending = true;
                        }
                        else
                        {
                            AudioFilterHost.ApplyBus(_hosts, ref _busChain, ref _busPending);
                            if (!_selectionPending && firstError == null)
                            {
                                ClearTransitionOptions();
                                return;
                            }
                        }
                    }
                    catch (Exception error)
                    {
                        firstError ??= ExceptionDispatchInfo.Capture(error);
                        // Honor a new request and finish a stop. A failed track needs another play.
                        _selectionPending = _selectionPending || (select && Current == null);
                        if (select && BusNeedsUpdate)
                        {
                            continue;
                        }
                    }
                    if (prepared != null || !_selectionPending || Current == null)
                    {
                        break;
                    }
                }
            }
            finally
            {
                _preparing = false;
            }

            // Stopping needs no new effects, even if the last preparation threw.
            if (_selectionPending && (Current == null || (prepared != null && !BusNeedsUpdate)))
            {
                _selectionPending = false;
                StartSelection(Current, prepared);
            }
            else if (_current != null && !IsSelectedOrStacked(_current))
            {
                // A failed or deferred request can keep its context or a stacked override, but a superseded override must fade.
                MusicPlayOptions deferredOptions = _transitionOptions;
                bool deferredShorten = _shortenOutgoingFades;
                StartSelection(null, null);
                if (_selectionPending)
                {
                    _transitionOptions = deferredOptions;
                    _shortenOutgoingFades = deferredShorten;
                }
            }
            else if (!_selectionPending)
            {
                ClearTransitionOptions();
            }
            firstError?.Throw();
        }

        private Voice PrepareSelection()
        {
            /*
                The outgoing source can stop just before a new request. The Stopped listener may change
                the request or claim that same voice. Finish the callback before choosing a voice to warm.
            */
            if (!_paused && _current != null && _current.source != null && Finished(_current, out _))
            {
                Silence(_current);
            }
            // Keep the request pending through Stopped. Later failures need a fresh request.
            _selectionPending = false;
            Voice voice = null;
            AudioFilterHost host = null;
            AudioFilterHost introHost = null;
            int configuration = 0;
            int introConfiguration = 0;
            MusicTrack requested = Current;
            if (requested != null && (!_externalMix || CanStartTrack(requested)))
            {
                EnsureVoices();
                if (!ReferenceEquals(requested, Current))
                {
                    return null;
                }
                // Keep the same voice through preparation and playback. A fade can end inside a factory.
                voice = CanContinue(_current, requested, out _) ? _current : FindFadingOut(requested) ?? FreeVoice();
                if (requested.IntroClip != null)
                {
                    introHost = EnsureIntroVoice(voice);
                    if (!ReferenceEquals(requested, Current))
                    {
                        return null;
                    }
                }
                else
                {
                    introHost = _hosts[IntroHostIndex(voice.index)];
                }

                if (!BusNeedsUpdate)
                {
                    if (VoiceCount <= voice.index)
                    {
                        // Adding a deck must not reset live parameters or clear delay lines on the other decks.
                        AudioFilterHost added = _hosts[MainHostIndex(voice.index)];
                        if (added != null && !ReferenceEquals(added.BusChain, _busChain))
                        {
                            added.BusChain = _busChain;
                        }
                    }

                    if (introHost != null && !ReferenceEquals(introHost.BusChain, _busChain))
                    {
                        introHost.BusChain = _busChain;
                    }
                }
                if (requested.Chain != null || requested.Graph != null)
                {
                    host = _hosts[MainHostIndex(voice.index)];
                    if (host != null)
                    {
                        configuration = host.ConfigurationVersion;
                        host.Warm(requested.Chain);
                        host.Warm(requested.Graph);
                    }

                    if (requested.IntroClip != null && introHost != null)
                    {
                        introConfiguration = introHost.ConfigurationVersion;
                        introHost.Warm(requested.Chain);
                        introHost.Warm(requested.Graph);
                    }
                }
            }
            if (BusNeedsUpdate)
            {
                AudioFilterHost.ApplyBus(_hosts, ref _busChain, ref _busPending);
            }
            // A graph or bus factory can refresh the device and discard this voice's prepared effects.
            bool hostValid = host == null || configuration == host.ConfigurationVersion;
            bool introHostValid =
                requested == null
                || requested.IntroClip == null
                || (requested.Chain == null && requested.Graph == null)
                || introHost == null
                || introConfiguration == introHost.ConfigurationVersion;
            return ReferenceEquals(requested, Current) && hostValid && introHostValid ? voice : null;
        }

        private void StartSelection(MusicTrack next, Voice voice)
        {
            MusicPlayOptions options = _transitionOptions;
            bool shortenOutgoing = _shortenOutgoingFades;
            ClearTransitionOptions();

            float libraryFadeOut = _library != null ? _library.FadeOutSeconds : 0f;
            MusicEase libraryFadeOutEase = _library != null ? _library.FadeOutEase : MusicEase.Linear;
            float fadeOut = options.ResolveFadeOutSeconds(libraryFadeOut);
            MusicEase fadeOutEase = options.ResolveFadeOutEase(libraryFadeOutEase);

            // A factory may ask for the original track again while it is paused.
            bool reuse = CanContinue(voice, next, out _checkOnResume);
            if (reuse)
            {
                voice.track = next;
                voice.identity = PlaybackIdentity.From(next);
            }
            bool sameAsSounding = reuse && voice == _current;
            bool reclaim = reuse && voice.fadingOut;
            if (!CanStartTrack(next))
            {
                if (shortenOutgoing)
                {
                    ShortenOutgoingFades(fadeOut, fadeOutEase);
                }

                if (_current != null)
                {
                    FadeOut(_current, fadeOut, fadeOutEase);
                    if (_externalMix && _current.fadingOut)
                    {
                        _stopping = _current;
                    }
                    _current = null;
                    Stopped?.Invoke();
                }

                return;
            }

            if (_stopping != null)
            {
                if (_stopping != voice)
                {
                    _stopping.fadingOut = false;
                    FadeOut(_stopping, fadeOut, fadeOutEase);
                }
                _stopping = null;
            }

            float libraryFadeIn = _library != null ? _library.FadeInSeconds : 0f;
            MusicEase libraryFadeInEase = _library != null ? _library.FadeInEase : MusicEase.Linear;
            float fadeIn = options.ResolveFadeInSeconds(libraryFadeIn);
            MusicEase fadeInEase = options.ResolveFadeInEase(libraryFadeInEase);
            switch (MusicHandOff.Decide(sameAsSounding, sameAsSounding || IsPlaying, reclaim))
            {
                case MusicHandOffKind.KeepSounding:
                    return;
                case MusicHandOffKind.ReclaimOutgoing:
                    FadeOut(_current, fadeOut, fadeOutEase);
                    voice.fadingOut = false;
                    voice.fade = _externalMix ? MusicRamp.At(voice.fade.Value) : voice.fade.Retarget(1f, fadeIn, fadeInEase);
                    break;
                default:
                    FadeOut(_current, fadeOut, fadeOutEase);
                    float requestedStart = options.ResolveStartTimeSeconds(next.StartTimeSeconds);
                    StartVoice(voice, next, fadeIn, fadeInEase, requestedStart);
                    break;
            }
            _current = voice;
            TrackChanged?.Invoke(next);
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
            if (_preparing)
            {
                // A factory can ask for the same one-shot after its voice has already ended.
                _selectionPending = true;
                return;
            }
            if (BusNeedsUpdate || _selectionPending)
            {
                OnSelectionChanged(Current);
                return;
            }
            MusicTrack track = Selection.Current;
            if (track == null || !track.IsPlayable)
            {
                return;
            }

            if (!CanContinue(_current, track, out _checkOnResume))
            {
                OnSelectionChanged(track);
            }
        }

        private void StartVoice(Voice voice, MusicTrack track, float fadeIn, MusicEase fadeInEase, float requestedStartSeconds)
        {
            AudioSource source = voice.source;
            source.Stop();
            if (voice.introSource != null)
            {
                voice.introSource.Stop();
                voice.introSource.clip = null;
            }

            float pitch = _pitchRamp.Value;
            UnityEngine.Audio.AudioMixerGroup mixerGroup = _library != null ? _library.MixerGroup : null;
            AudioClip introClip = track.IntroClip;
            AudioFilterHost mainHost = _hosts[MainHostIndex(voice.index)];

            if (introClip != null)
            {
                double dspNow = AudioSettings.dspTime;
                MusicIntroSchedule.Plan plan = MusicIntroSchedule.PlanStart(
                    introClip.samples,
                    introClip.frequency,
                    track.Clip.samples,
                    track.Clip.frequency,
                    requestedStartSeconds,
                    pitch,
                    dspNow
                );
                if (plan.playsIntro)
                {
                    AudioFilterHost introHost = EnsureIntroVoice(voice);
                    AudioSource introSource = voice.introSource;
                    introSource.Stop();
                    introSource.clip = introClip;
                    introSource.loop = false;
                    introSource.timeSamples = plan.introStartSamples;
                    introSource.mute = _muted;
                    introSource.pitch = pitch;
                    introSource.ignoreListenerPause = _playsWhilePaused;
                    introSource.outputAudioMixerGroup = mixerGroup;

                    source.clip = track.Clip;
                    source.loop = track.Loop;
                    source.timeSamples = 0;
                    source.mute = _muted;
                    source.pitch = pitch;
                    source.ignoreListenerPause = _playsWhilePaused;
                    source.outputAudioMixerGroup = mixerGroup;

                    ConfigureHost(mainHost, track);
                    ConfigureHost(introHost, track);

                    voice.track = track;
                    voice.identity = PlaybackIdentity.From(track);
                    voice.originSamples = 0;
                    voice.lastSamples = 0;
                    voice.introOriginSamples = plan.introStartSamples;
                    voice.introLastSamples = plan.introStartSamples;
                    voice.hasPendingIntro = true;
                    voice.introSuspended = false;
                    voice.scheduledPitch = pitch;
                    voice.fadingOut = false;
                    voice.fade = _externalMix ? MusicRamp.At(0f) : new MusicRamp(0f, 1f, fadeIn, fadeInEase);
                    Apply(voice, voice.fade.Value, _volumeRamp.Value, pitch);

                    if (_paused || WaitingForPlayback(introSource) || WaitingForPlayback(source))
                    {
                        voice.introStartDspTime = 0d;
                        voice.mainStartDspTime = 0d;
                        voice.introSuspended = !_paused;
                        voice.waitingToPlay = true;
                    }
                    else
                    {
                        voice.introStartDspTime = plan.introStartDspTime;
                        voice.mainStartDspTime = plan.mainStartDspTime;
                        introSource.PlayScheduled(plan.introStartDspTime);
                        introSource.SetScheduledEndTime(plan.mainStartDspTime);
                        source.PlayScheduled(plan.mainStartDspTime);
                        voice.waitingToPlay = false;
                    }

                    return;
                }

                // Start offset landed at or past the end of the intro clip: begin directly in the main clip.
                source.clip = track.Clip;
                source.loop = track.Loop;
                source.timeSamples = plan.mainStartSamples;
                int skippedStartSamples = source.timeSamples;
                StartMainOnlyVoice(voice, track, mainHost, mixerGroup, fadeIn, fadeInEase, pitch, skippedStartSamples);
                return;
            }

            float startTimeSeconds = AudioClipStart.Clamped(track.Clip, requestedStartSeconds);
            source.clip = track.Clip;
            source.loop = track.Loop;
            source.time = startTimeSeconds;
            int startSamples = source.timeSamples;
            StartMainOnlyVoice(voice, track, mainHost, mixerGroup, fadeIn, fadeInEase, pitch, startSamples);
        }

        private void StartMainOnlyVoice(
            Voice voice,
            MusicTrack track,
            AudioFilterHost host,
            UnityEngine.Audio.AudioMixerGroup mixerGroup,
            float fadeIn,
            MusicEase fadeInEase,
            float pitch,
            int startSamples
        )
        {
            AudioSource source = voice.source;
            voice.hasPendingIntro = false;
            voice.introSuspended = false;
            voice.introStartDspTime = 0d;
            voice.mainStartDspTime = 0d;
            voice.introOriginSamples = 0;
            voice.introLastSamples = 0;
            voice.scheduledPitch = pitch;
            voice.originSamples = track.Loop ? 0 : startSamples;
            voice.lastSamples = startSamples;
            source.mute = _muted;
            source.pitch = pitch;
            source.ignoreListenerPause = _playsWhilePaused;
            source.outputAudioMixerGroup = mixerGroup;
            ConfigureHost(host, track);

            voice.track = track;
            voice.identity = PlaybackIdentity.From(track);
            voice.fadingOut = false;
            voice.fade = _externalMix ? MusicRamp.At(0f) : new MusicRamp(0f, 1f, fadeIn, fadeInEase);
            Apply(voice, voice.fade.Value, _volumeRamp.Value, pitch);
            source.Play();
            voice.waitingToPlay = _paused || WaitingForPlayback(source);
            if (_paused)
            {
                source.Pause();
            }
        }

        private void ResumePendingIntro(Voice voice, float pitch, double dspNow)
        {
            AudioSource intro = voice.introSource;
            AudioClip introClip = intro != null ? intro.clip : null;
            if (
                intro == null
                || introClip == null
                || !MusicIntroSchedule.TryPlanResume(
                    introClip.samples,
                    introClip.frequency,
                    voice.introLastSamples,
                    pitch,
                    dspNow,
                    MusicIntroSchedule.DefaultLeadInSeconds,
                    out double introStartDsp,
                    out double mainStartDsp
                )
            )
            {
                CompleteIntroHandOff(voice);
                if (voice.source.clip != null)
                {
                    voice.source.timeSamples = 0;
                }

                voice.originSamples = 0;
                voice.lastSamples = 0;
                voice.source.mute = _muted;
                Apply(voice, voice.fade.Value, _volumeRamp.Value, pitch);
                voice.source.Play();
                voice.waitingToPlay = WaitingForPlayback(voice.source);
                return;
            }

            int resumeSample = ClampSamples(introClip, voice.introLastSamples);
            intro.Stop();
            intro.timeSamples = resumeSample;
            intro.pitch = pitch;
            intro.mute = _muted;
            voice.source.Stop();
            if (voice.source.clip != null)
            {
                voice.source.timeSamples = 0;
            }
            voice.source.pitch = pitch;
            voice.source.mute = _muted;
            voice.introOriginSamples = resumeSample;
            voice.introLastSamples = resumeSample;
            voice.introStartDspTime = introStartDsp;
            voice.mainStartDspTime = mainStartDsp;
            voice.scheduledPitch = pitch;
            Apply(voice, voice.fade.Value, _volumeRamp.Value, pitch);
            intro.PlayScheduled(introStartDsp);
            intro.SetScheduledEndTime(mainStartDsp);
            voice.source.PlayScheduled(mainStartDsp);
            voice.waitingToPlay = WaitingForPlayback(intro) || WaitingForPlayback(voice.source);
        }

        private void FadeOut(Voice voice, float fadeOutSeconds, MusicEase fadeOutEase)
        {
            if (voice == null || voice.fadingOut || voice.source == null)
            {
                return;
            }

            // Fades advance during a pause, so their completion also releases paused voices.
            voice.fadingOut = true;
            voice.fade = voice.fade.Retarget(0f, fadeOutSeconds, fadeOutEase);
            if (voice.fade.IsFinished)
            {
                Retire(voice);
            }
        }

        private void ClearTransitionOptions()
        {
            _transitionOptions = new();
            _shortenOutgoingFades = false;
        }

        private void ShortenOutgoingFades(float fadeOutSeconds, MusicEase ease)
        {
            foreach (Voice voice in _voices)
            {
                if (voice == null || !voice.fadingOut || voice.source == null)
                {
                    continue;
                }

                float remaining = voice.fade.seconds - voice.fade.ElapsedSeconds;
                if (remaining <= fadeOutSeconds)
                {
                    continue;
                }

                voice.fade = voice.fade.Retarget(0f, fadeOutSeconds, ease);
                if (voice.fade.IsFinished)
                {
                    Retire(voice);
                }
            }
        }

        private bool IsSelectedOrStacked(Voice voice)
        {
            if (MatchesTrack(voice, Current) || MatchesTrack(voice, Selection.ContextTrack))
            {
                return true;
            }

            int depth = Selection.Depth;
            for (int index = 0; index < depth; ++index)
            {
                if (MatchesTrack(voice, Selection.GetEntryTrack(index)))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>Stops <paramref name="voice"/> and forgets what it played, so it is free for the next track.</summary>
        private void Retire(Voice voice)
        {
            voice.source.Stop();
            voice.source.volume = 0f;
            if (voice.introSource != null)
            {
                voice.introSource.Stop();
                voice.introSource.volume = 0f;
                voice.introSource.clip = null;
            }
            if (_externalMix)
            {
                voice.source.clip = null;
                if (_stopping == voice)
                {
                    _stopping = null;
                }
            }
            voice.track = null;
            voice.identity = new();
            voice.originSamples = 0;
            voice.lastSamples = 0;
            voice.hasPendingIntro = false;
            voice.introSuspended = false;
            voice.introStartDspTime = 0d;
            voice.mainStartDspTime = 0d;
            voice.introOriginSamples = 0;
            voice.introLastSamples = 0;
            voice.scheduledPitch = 1f;
            voice.waitingToPlay = false;
            voice.fadingOut = false;
            voice.fade = MusicRamp.At(0f);
        }

        private void Silence(Voice voice)
        {
            Retire(voice);
            if (voice == _current)
            {
                _current = null;
                Stopped?.Invoke();
            }
        }

        private bool InUse(Voice voice)
        {
            return voice == _current || voice.fadingOut;
        }

        // The source might finish or lose its clip just before a request, before Tick can retire it.
        private bool CanContinue(Voice voice, MusicTrack track, out bool checkOnResume)
        {
            checkOnResume = false;
            return MatchesTrack(voice, track) && HasPlayback(voice, out checkOnResume);
        }

        private bool HasPlayback(Voice voice, out bool checkOnResume)
        {
            checkOnResume = false;
            return HoldsSound(voice) && !Finished(voice, out checkOnResume, _paused);
        }

        private Voice FindFadingOut(MusicTrack track)
        {
            foreach (Voice voice in _voices)
            {
                if (voice != null && voice.fadingOut && CanContinue(voice, track, out _))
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

                if (!voice.fadingOut || !HasPlayback(voice, out _))
                {
                    return voice;
                }

                if (quietest == null || voice.fade.Value < quietest.fade.Value)
                {
                    quietest = voice;
                }
            }

            if (!_externalMix)
            {
                return quietest;
            }
            int next = _voices.Length;
            Array.Resize(ref _voices, next + 1);
            Array.Resize(ref _hosts, (next + 1) * 2);
            EnsureVoices();
            return _voices[next];
        }

        private void RampTowardDucks(float seconds, MusicEase ease)
        {
            if (_externalMix)
            {
                return;
            }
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

        private void Apply(Voice voice, float fade, float volume, float pitch)
        {
            MusicAttenuation attenuation = Attenuation;
            ApplyVolume(voice, fade, volume);
            voice.source.pitch = pitch;
            bool lowPassEnabled = attenuation.lowPassCutoffHz < MusicAttenuation.OpenLowPassCutoffHz;
            bool highPassEnabled = MusicAttenuation.OpenHighPassCutoffHz < attenuation.highPassCutoffHz;
            voice.lowPass.cutoffFrequency = attenuation.lowPassCutoffHz;
            voice.lowPass.enabled = lowPassEnabled;
            voice.highPass.cutoffFrequency = attenuation.highPassCutoffHz;
            voice.highPass.enabled = highPassEnabled;
            if (voice.hasPendingIntro && voice.introSource != null)
            {
                voice.introSource.pitch = pitch;
                voice.introLowPass.cutoffFrequency = attenuation.lowPassCutoffHz;
                voice.introLowPass.enabled = lowPassEnabled;
                voice.introHighPass.cutoffFrequency = attenuation.highPassCutoffHz;
                voice.introHighPass.enabled = highPassEnabled;
            }
        }

        private void ApplyPitch(float pitch, double dspNow)
        {
            foreach (Voice voice in _voices)
            {
                if (voice == null)
                {
                    continue;
                }

                if (voice.source != null)
                {
                    voice.source.pitch = pitch;
                }

                if (voice.hasPendingIntro && voice.introSource != null)
                {
                    if (!_paused && IsIntroHandOffComplete(voice, dspNow))
                    {
                        CompleteIntroHandOff(voice);
                        continue;
                    }

                    voice.introSource.pitch = pitch;
                    if (!_paused && !voice.introSuspended && voice.scheduledPitch != pitch)
                    {
                        ReschedulePendingIntroForPitch(voice, pitch, dspNow);
                    }
                }
            }
        }

        private void ApplyVolume(Voice voice, float fade, float volume)
        {
            // The track asset can be gone while its clip is still fading out.
            if (voice.track != null)
            {
                voice.trim = voice.track.VolumeScale;
            }
            float gain = voice.trim * fade * Attenuation.volumeScale * volume;
#if UNITY_EDITOR
            gain *= _auditionGain;
#endif
            voice.source.volume = gain;
            if (voice.hasPendingIntro && voice.introSource != null)
            {
                voice.introSource.volume = gain;
            }
        }

        private void EnsureVoices()
        {
            SetDeviceSubscription(true);
            bool prewarmIntro = LibraryHasIntroClip();
            for (int index = 0; index < _voices.Length; ++index)
            {
                if (_voices[index] != null && _voices[index].source != null)
                {
                    if (prewarmIntro)
                    {
                        _ = EnsureIntroVoice(_voices[index]);
                    }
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
                source.pitch = _pitchRamp.Value;
                AudioFilterHost host = child.AddComponent<AudioFilterHost>();
                Voice voice = new(source, child.AddComponent<AudioLowPassFilter>(), child.AddComponent<AudioHighPassFilter>(), index);
                /*
                    Registered before the warm pass, so a chain that throws while preparing cannot leave an untracked
                    child behind and make the next attempt create another.
                */
                _voices[index] = voice;
                _hosts[MainHostIndex(index)] = host;
                _busPending = _busPending || index < VoiceCount;
                WarmChains(host);
                if (prewarmIntro)
                {
                    _ = EnsureIntroVoice(voice);
                }
            }
        }

        private AudioFilterHost EnsureIntroVoice(Voice voice)
        {
            int slot = IntroHostIndex(voice.index);
            if (voice.introSource != null && _hosts[slot] != null)
            {
                return _hosts[slot];
            }

            if (voice.introSource != null)
            {
                DestroyChildObject(voice.introSource.gameObject);
            }
            else if (_hosts[slot] != null)
            {
                DestroyChildObject(_hosts[slot].gameObject);
            }

            GameObject child = new($"Music Voice {voice.index} Intro") { hideFlags = Application.isPlaying ? HideFlags.None : HideFlags.DontSave };
            child.transform.SetParent(transform, worldPositionStays: false);
            AudioSource source = child.AddComponent<AudioSource>();
            source.playOnAwake = false;
            source.spatialBlend = 0f;
            source.loop = false;
            source.mute = _muted;
            source.pitch = _pitchRamp.Value;
            AudioFilterHost host = child.AddComponent<AudioFilterHost>();
            AudioLowPassFilter lowPass = child.AddComponent<AudioLowPassFilter>();
            AudioHighPassFilter highPass = child.AddComponent<AudioHighPassFilter>();
            lowPass.enabled = false;
            highPass.enabled = false;
            voice.introSource = source;
            voice.introLowPass = lowPass;
            voice.introHighPass = highPass;
            _hosts[slot] = host;
            WarmChains(host);
            if (!BusNeedsUpdate && _busChain != null && !ReferenceEquals(host.BusChain, _busChain))
            {
                host.BusChain = _busChain;
            }
            return host;
        }

        private bool LibraryHasIntroClip()
        {
            if (_library == null)
            {
                return false;
            }

            IReadOnlyList<MusicTrack> tracks = _library.Tracks;
            for (int index = 0; index < tracks.Count; ++index)
            {
                MusicTrack track = tracks[index];
                if (track != null && track.IntroClip != null)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>Prepares every listed track's chain and graph on <paramref name="host" />, so a play of them allocates nothing.</summary>
        private void WarmChains(AudioFilterHost host)
        {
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

        private void SetDeviceSubscription(bool listen)
        {
            if (listen == _observesDeviceChanges)
            {
                return;
            }

            if (listen)
            {
                _deviceChangedHandler ??= OnAudioConfigurationChanged;
                AudioSettings.OnAudioConfigurationChanged += _deviceChangedHandler;
            }
            else if (_deviceChangedHandler != null)
            {
                AudioSettings.OnAudioConfigurationChanged -= _deviceChangedHandler;
            }

            _observesDeviceChanges = listen;
        }

        private sealed class Voice
        {
            public readonly AudioSource source;
            public readonly AudioLowPassFilter lowPass;
            public readonly AudioHighPassFilter highPass;
            public readonly int index;
            public AudioSource introSource;
            public AudioLowPassFilter introLowPass;
            public AudioHighPassFilter introHighPass;
            public MusicTrack track;
            public PlaybackIdentity identity;
            public float trim;
            public int originSamples;
            public int lastSamples;
            public bool hasPendingIntro;
            public bool introSuspended;
            public double introStartDspTime;
            public double mainStartDspTime;
            public int introOriginSamples;
            public int introLastSamples;
            public float scheduledPitch = 1f;
            public MusicRamp fade = MusicRamp.At(0f);
            public bool fadingOut;

            // The player paused a live voice or started it while playback was deferred.
            public bool waitingToPlay;

            public Voice(AudioSource source, AudioLowPassFilter lowPass, AudioHighPassFilter highPass, int index)
            {
                this.source = source;
                this.lowPass = lowPass;
                this.highPass = highPass;
                this.index = index;
                lowPass.enabled = false;
                highPass.enabled = false;
            }
        }

        private readonly struct PlaybackIdentity
        {
            private readonly AudioClip _clip;
            private readonly AudioClip _introClip;
            private readonly bool _loop;
            private readonly float _volumeScale;
            private readonly float _startTimeSeconds;
            private readonly DspChainAsset _chain;
            private readonly DspGraphAsset _graph;
            private readonly bool _hasIdentity;

            private PlaybackIdentity(AudioClip clip, AudioClip introClip, bool loop, float volumeScale, float startTimeSeconds, DspChainAsset chain, DspGraphAsset graph)
            {
                _clip = clip;
                _introClip = introClip;
                _loop = loop;
                _volumeScale = volumeScale;
                _startTimeSeconds = startTimeSeconds;
                _chain = chain;
                _graph = graph;
                _hasIdentity = true;
            }

            public static PlaybackIdentity From(MusicTrack track)
            {
                return track == null ? new() : new PlaybackIdentity(track.Clip, track.IntroClip, track.Loop, track.VolumeScale, track.StartTimeSeconds, track.Chain, track.Graph);
            }

            public bool Matches(MusicTrack other)
            {
                return _hasIdentity
                    && other != null
                    && _clip == other.Clip
                    && _introClip == other.IntroClip
                    && _loop == other.Loop
                    && Mathf.Approximately(_volumeScale, other.VolumeScale)
                    && Mathf.Approximately(_startTimeSeconds, other.StartTimeSeconds)
                    && _chain == other.Chain
                    && _graph == other.Graph;
            }
        }

        private sealed class SameMusicComparer : System.Collections.Generic.IEqualityComparer<MusicTrack>
        {
            private readonly MusicPlayer _player;

            public SameMusicComparer(MusicPlayer player)
            {
                _player = player;
            }

            public bool Equals(MusicTrack first, MusicTrack second)
            {
                if (_player._externalMix)
                {
                    return ReferenceEquals(first, second);
                }
                if (MusicTrack.SameMusic(first, second))
                {
                    return true;
                }

                Voice current = _player._current;
                return first == null && second != null && current != null && ReferenceEquals(current.track, first) && current.identity.Matches(second);
            }

            public int GetHashCode(MusicTrack track)
            {
                DxAudioHashCode hash = new();
                hash.Add(track == null ? null : track.Clip);
                hash.Add(track == null ? null : track.IntroClip);
                return hash.ToHashCode();
            }
        }
    }
}
