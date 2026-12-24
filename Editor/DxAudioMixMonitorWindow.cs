namespace WallstopStudios.DxAudio.Editor
{
    using System;
    using System.Collections.Generic;
    using UnityEditor;
    using UnityEngine;
    using UnityEngine.UIElements;

    /// <summary>Capture player history, audition a mix and export diagnostics from the Unity editor thread.</summary>
    /// <remarks>Frame and voice indices start at zero. In the exported report voice slots start at one.</remarks>
    public sealed class DxAudioMixMonitorWindow : EditorWindow
    {
        private const int SamplesPerSecond = 20;
        private const double SampleIntervalSeconds = 1d / SamplesPerSecond;
        private const double MaxSampleGapSeconds = 2d * SampleIntervalSeconds;
        private const double HistorySeconds = MixMonitorTimeline<AudioClip, MusicTrack>.HistorySeconds;
        private const int HistoryCapacity = 1 + (int)(SamplesPerSecond * HistorySeconds);
        private const int DuckHoldCapacity = 32;
        private const float TrackLabelWidth = 200f;
        private const float VoiceHeight = 33f;
        private const float InspectorWidth = 288f;
        private const float TrackHeight = 19f;

        private static readonly CustomStyleProperty<Color> PlayingColorRole = new("--dxa-theme-accent");
        private static readonly CustomStyleProperty<Color> HeldColorRole = new("--dxa-theme-target");
        private static readonly CustomStyleProperty<Color> PausedColorRole = new("--dxa-theme-wire");
        private static readonly CustomStyleProperty<Color> DropColorRole = new("--dxa-theme-fit");
        private static readonly CustomStyleProperty<Color> CutColorRole = new("--dxa-theme-rejected");
        private static readonly CustomStyleProperty<Color> TrackColorRole = new("--dxa-theme-surface");
        private static readonly CustomStyleProperty<Color> CanvasColorRole = new("--dxa-theme-canvas");
        private static readonly CustomStyleProperty<Color> LoopColorRole = new("--dxa-theme-highlight");
        private static readonly CustomStyleProperty<Color> CursorColorRole = new("--dxa-theme-text");
        private static readonly GUIContent PlayerSoloLabel = new("Solo", "Silence the other player selected in this window.");
        private static readonly GUIContent PlayerPeakLabel = new(
            "Source peaks (dBFS)",
            "Shows short output windows from the selected player's voices. Peaks between reads can be missed."
        );
        private static readonly GUIContent FollowLabel = new("Follow", "Move the cursor to each new capture sample.");
        private static readonly GUIContent LoopLabel = new("Loop", "Replay the retained timeline while capture is paused.");
        private static readonly GUIContent PerformanceLabel = new("Measure", "Measure Play allocations and managed DxAudio DSP time during live capture.");
        private static DxAudioMixMonitorWindow _auditionOwner;

        /// <summary>Scene player whose voices and drop counts are recorded.</summary>
        public SfxPlayer Sfx => _player;

        /// <summary>Scene player whose decks and duck holds are recorded.</summary>
        public MusicPlayer Music => _music;

        /// <summary>Selected listener bus. Check MasterMeter.IsAttached before auditioning it.</summary>
        public AudioMixBus Master => _masterBus;

        /// <summary>Live effect peaks. The effects meter does not compute a spectrum.</summary>
        public MixMonitorPlayerMeter SfxMeter => _sfxMeter;

        /// <summary>Live music peaks and spectrum.</summary>
        public MixMonitorPlayerMeter MusicMeter => _musicMeter;

        /// <summary>Live listener readings and temporary fader.</summary>
        public MixMonitorMasterMeter MasterMeter => _masterMeter;

        /// <summary>Current preview settings for effects.</summary>
        public (float decibels, bool muted, bool solo) SfxAudition => _sfxAudition;

        /// <summary>Current preview settings for music.</summary>
        public (float decibels, bool muted, bool solo) MusicAudition => _musicAudition;

        /// <summary>Number of retained history frames, oldest first.</summary>
        public int FrameCount => Timeline.Count;

        /// <summary>Number of available effect voice slots per frame.</summary>
        public int VoiceCount => Timeline.VoiceCount;

        /// <summary>Number of music decks per frame.</summary>
        public int DeckCount => Timeline.DeckCount;

        /// <summary>Number of visible duck rows per frame.</summary>
        public int DuckCapacity => Timeline.DuckCapacity;

        /// <summary>Selected effect voice index, or -1 for no clip selection.</summary>
        public int SelectedVoice => _selectedVoice;

        /// <summary>First visible frame of the current play, or -1 without a selection.</summary>
        public int SelectedVoiceStart => _selectedVoice < 0 ? -1 : Timeline.VoiceStart(Cursor, _selectedVoice, MaxSampleGapSeconds);

        /// <summary>Whether history replay is available.</summary>
        public bool CanLoopHistory => Capture.Paused && 1 < Timeline.Count && Timeline.Time(0) < Timeline.Time(Timeline.Count - 1);

        /// <summary>Whether the monitor measures performance while recording.</summary>
        public bool MeasurePerformance => _measurePerformance;

        /// <summary>Expand the effect tracks.</summary>
        public bool ShowVoices { get; set; } = true;

        /// <summary>Include effect voices with no activity in the retained history.</summary>
        public bool ShowIdleVoices { get; set; }

        /// <summary>Expand the music deck tracks.</summary>
        public bool ShowMusic { get; set; } = true;

        /// <summary>Expand the duck tracks.</summary>
        public bool ShowDucks { get; set; } = true;

        /// <summary>Current pause state, drop counts and filters.</summary>
        public MixMonitorDropCapture Capture { get; } = new();

        /// <summary>Whether an audition solos one player.</summary>
        public bool HasPlayerSolo => _sfxAudition.solo || _musicAudition.solo;

        /// <summary>Whether new samples advance the cursor.</summary>
        public bool Follow { get; private set; } = true;

        /// <summary>Whether the cursor cycles through the paused history.</summary>
        public bool IsHistoryLooping => _loopOrigin.HasValue;

        /// <summary>Selected frame index or -1 for empty history.</summary>
        public int Cursor { get; private set; } = -1;

        /// <summary>Measured Play allocation events, or null if there is no measurement.</summary>
        public long? PlayAllocationEvents { get; private set; }

        /// <summary>Measured DSP time in milliseconds during the latest sample.</summary>
        public double DspMilliseconds { get; private set; }

        internal MixMonitorTimeline<AudioClip, MusicTrack> Timeline { get; } = new(HistoryCapacity, MusicPlayer.VoiceCount, DuckHoldCapacity);

        private int LiveDeckCount => _music == null ? MusicPlayer.VoiceCount : _music.DeckCount;
        private bool Wide => _content != null && 880f <= _content.contentRect.width;
        private bool HasSfx => _player != null || 0 < Timeline.VoiceCount || 0 < Capture.Counts.Total;

        [SerializeField]
        private SfxPlayer _player;

        [SerializeField]
        private MusicPlayer _music;

        [SerializeField]
        private AudioMixBus _masterBus;

        private readonly MixMonitorMasterMeter _masterMeter = new();
        private readonly float[] _meterSamples = new float[MixMonitorPlayerMeter.SampleCount];
        private readonly float[] _musicRightSamples = new float[MixMonitorPlayerMeter.SampleCount];
        private (AudioSource source, MusicMeterTap tap)[] _musicTaps = new (AudioSource, MusicMeterTap)[MusicPlayer.VoiceCount];
        private readonly MixMonitorPlayerMeter _sfxMeter = new();
        private readonly MixMonitorPlayerMeter _musicMeter = new(spectrum: true);
        private (float decibels, bool muted, bool solo) _sfxAudition;
        private (float decibels, bool muted, bool solo) _musicAudition;

        private readonly Vector3[] _line = new Vector3[HistoryCapacity];
        private readonly float[] _cutEdges = new float[HistoryCapacity];
        private readonly MixMonitorWaveforms _waveforms = new();
        private readonly IMusicDuckReason[] _duckReasons = new IMusicDuckReason[DuckHoldCapacity];
        private readonly object[] _duckHolders = new object[DuckHoldCapacity];
        private readonly long[] _duckIds = new long[DuckHoldCapacity];
        private MixMonitorPerformanceCapture _performanceCapture;
        private bool _measurePerformance;
        private double _nextSample;
        private double? _loopOrigin;
        private int _selectedVoice = -1;
        private GUIStyle _clipText;
        private Color _waveColor;
        private Color _canvasColor;
        private Color _loopColor;
        private Vector2 _scroll;
        private IMGUIContainer _content;
        private Color _playingColor;
        private Color _heldColor;
        private Color _pausedColor;
        private Color _dropColor;
        private Color _cutColor;
        private Color _trackColor;
        private Color _cursorColor;
        private bool _themeReady;

        /// <summary>Open or focus the Mix Monitor. Use SelectPlayers and SelectMaster to set its sources.</summary>
        public static DxAudioMixMonitorWindow ShowMonitor()
        {
            return GetWindow<DxAudioMixMonitorWindow>("Mix Monitor");
        }

        internal static string DuckName(IMusicDuckReason reason)
        {
            if (reason is MusicDuck asset && asset == null)
            {
                return "Destroyed duck";
            }

            string name = reason.ToString();
            return string.IsNullOrEmpty(name) ? "Unnamed duck" : name;
        }

        internal static void SampleSfxSource(AudioSource source, bool hasRightChannel, float[] buffer, MixMonitorPlayerMeter meter)
        {
            if (!VoiceClip.IsSounding(source) || source.mute || source.isVirtual || source.volume <= 0f)
            {
                return;
            }

            Array.Clear(buffer, 0, buffer.Length);
            source.GetOutputData(buffer, 0);
            meter.AddChannel(buffer, right: false);
            if (hasRightChannel)
            {
                Array.Clear(buffer, 0, buffer.Length);
                source.GetOutputData(buffer, 1);
                meter.AddChannel(buffer, right: true);
            }
        }

        internal static string BuildWebCapabilityWarning(SfxPlayer sfx, MusicPlayer music, AudioMixBus masterBus, bool targetIsWebGl)
        {
            if (DxAudioAudioCapabilities.SupportsPerBlockDspForPlatform(targetIsWebGl))
            {
                return string.Empty;
            }

            if (sfx != null)
            {
                if (sfx.BusChain != null)
                {
                    return DxAudioAudioCapabilities.FormatUnsupportedPerBlockDspMessage("SFX Player", sfx.name);
                }

                SfxLibrary library = sfx.Library;
                if (library != null)
                {
                    foreach (SfxCue cue in library.Cues.AsDxAudioEnumerable())
                    {
                        if (cue != null && (cue.Chain != null || cue.Graph != null))
                        {
                            string cueName = string.IsNullOrWhiteSpace(cue.name) ? cue.Key : cue.name;
                            return DxAudioAudioCapabilities.FormatUnsupportedPerBlockDspMessage("Cue", cueName);
                        }
                    }
                }
            }

            if (music != null)
            {
                if (music.BusChain != null)
                {
                    return DxAudioAudioCapabilities.FormatUnsupportedPerBlockDspMessage("Music Player", music.name);
                }

                MusicTrack current = music.Current;
                if (current != null && (current.Chain != null || current.Graph != null))
                {
                    string trackName = string.IsNullOrWhiteSpace(current.name) ? current.Context : current.name;
                    return DxAudioAudioCapabilities.FormatUnsupportedPerBlockDspMessage("Track", trackName);
                }

                MusicLibrary musicLibrary = music.Library;
                if (musicLibrary != null)
                {
                    foreach (MusicTrack track in musicLibrary.Tracks.AsDxAudioEnumerable())
                    {
                        if (track != null && (track.Chain != null || track.Graph != null))
                        {
                            string trackName = string.IsNullOrWhiteSpace(track.name) ? track.Context : track.name;
                            return DxAudioAudioCapabilities.FormatUnsupportedPerBlockDspMessage("Track", trackName);
                        }
                    }
                }
            }

            if (masterBus != null && masterBus.Chain != null)
            {
                return DxAudioAudioCapabilities.FormatUnsupportedPerBlockDspMessage("Listener Bus", masterBus.name);
            }

            return string.Empty;
        }

        [MenuItem("Tools/Wallstop Studios/DxAudio/Mix Monitor")]
        private static void Open()
        {
            DxAudioMixMonitorWindow window = ShowMonitor();
            GameObject selected = Selection.activeGameObject;
            if (selected != null)
            {
                if (window._masterBus == null)
                {
                    window.SelectMaster(selected.GetComponent<AudioMixBus>());
                }

                window.SelectPlayers(
                    window._player == null ? selected.GetComponent<SfxPlayer>() : window._player,
                    window._music == null ? selected.GetComponent<MusicPlayer>() : window._music
                );
            }
        }

        private static float TrackX(in Rect track, double start, double end, double time)
        {
            return Mathf.Lerp(track.x + 2f, track.xMax - 2f, (float)((time - start) / (end - start)));
        }

        private static GUIContent DropLabel(SfxDropReason reason)
        {
            return DxAudioValidation.TryFromDrop(null, reason, out DxAudioValidation.Finding finding)
                ? new GUIContent($"{reason} ({DxAudioValidation.Id(finding.Rule)})", DxAudioValidation.Description(finding.Rule))
                : new GUIContent(reason.ToString());
        }

        private static void DrawWaveform(in Rect rect, float[] peaks, float start, float end, Color color)
        {
            int columns = Mathf.Clamp(Mathf.CeilToInt(rect.width), 1, peaks.Length);
            float width = rect.width / columns;
            float center = rect.center.y;
            float amplitude = rect.height * 0.5f - 1f;
            for (int column = 0; column < columns; ++column)
            {
                float from = Mathf.Lerp(start, end, (float)column / columns);
                float to = Mathf.Lerp(start, end, (float)(column + 1) / columns);
                float height = Mathf.Max(0.5f, MixMonitorWaveforms.Peak(peaks, from, to) * amplitude);
                EditorGUI.DrawRect(new Rect(rect.x + column * width, center - height, width, 2f * height), color);
            }
        }

        private static string FormatLoudness(double? lufs)
        {
            if (!lufs.HasValue)
            {
                return "-";
            }

            return double.IsNegativeInfinity(lufs.Value) ? "-\u221e" : lufs.Value.ToString("0.0");
        }

        private static void DrawReading(string name, string value, string unit)
        {
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox, GUILayout.ExpandWidth(true)))
            {
                GUILayout.Label(name, EditorStyles.miniLabel);
                GUILayout.Label(value, EditorStyles.boldLabel);
                GUILayout.Label(unit, EditorStyles.miniLabel);
            }
        }

        private static void DrawMasterInserts(DspChain chain)
        {
            if (chain == null || chain.Count == 0)
            {
                EditorGUILayout.LabelField("Inserts", "None");
                return;
            }

            EditorGUILayout.LabelField("Inserts", EditorStyles.miniBoldLabel);
            using (new EditorGUI.IndentLevelScope())
            {
                foreach (DspEffect effect in chain)
                {
                    EditorGUILayout.LabelField(effect.DisplayName);
                }
            }
        }

        public void CreateGUI()
        {
            DxAudioEditorTheme.Apply(rootVisualElement);
            _content = new IMGUIContainer(DrawWindow);
            _content.style.flexGrow = 1f;
            rootVisualElement.RegisterCallback<CustomStyleResolvedEvent>(ResolveColors);
            rootVisualElement.Add(_content);
        }

        /// <summary>Select a scene listener bus, or pass null to release the current bus. Rejects persistent assets.</summary>
        public bool SelectMaster(AudioMixBus bus)
        {
            if (bus != null && EditorUtility.IsPersistent(bus))
            {
                return false;
            }

            if (bus != _masterBus)
            {
                _masterMeter.Clear();
                _masterBus = bus;
            }

            return true;
        }

        /// <summary>Refresh meters and sample the selected players immediately in Play Mode. Paused history stays frozen.</summary>
        public bool Sample()
        {
            if (!EditorApplication.isPlaying)
            {
                return false;
            }

            Sample(EditorApplication.timeSinceStartup);
            return true;
        }

        /// <summary>Freeze the current history or resume it with a new segment.</summary>
        public void SetPaused(bool paused)
        {
            if (Capture.Paused != paused)
            {
                ToggleCapture();
                Repaint();
            }
        }

        /// <summary>Loop through the paused frames without replaying sound. Returns false if there is no duration to replay.</summary>
        public bool SetHistoryLoop(bool loop)
        {
            if (loop != IsHistoryLooping)
            {
                SetHistoryLoop(loop, EditorApplication.timeSinceStartup);
            }

            return IsHistoryLooping == loop;
        }

        /// <summary>Export the same history, selection and filters as Copy JSON without changing the clipboard.</summary>
        /// <remarks>Frame indices start at zero. Slots and duck rows in the JSON start at one, as in the window.</remarks>
        public string ExportJson()
        {
            return JsonUtility.ToJson(new MixMonitorCaptureExport(Timeline, Capture, Cursor));
        }

        /// <summary>Read one retained sample, including time from the start of capture and omitted duck holds.</summary>
        public bool TryGetFrame(int frame, out (double seconds, bool startsSegment, SfxDropCounts drops, int voices, float? duckGain, int omittedDuckHolds) sample)
        {
            if (frame < 0 || FrameCount <= frame)
            {
                sample = (0d, false, SfxDropCounts.None, 0, null, 0);
                return false;
            }

            sample = (
                Timeline.ElapsedSeconds(frame),
                frame == 0 || Timeline.StartsSegment(frame),
                Timeline.Drops(frame),
                Timeline.OccupiedVoiceCount(frame),
                Timeline.DuckGain(frame),
                Timeline.OmittedDuckHolds(frame)
            );
            return true;
        }

        /// <summary>Read the state, clip position in seconds and cut edge of a recorded voice. Empty slots return false.</summary>
        /// <remarks>Continues links to the previous frame of the same play. Stolen marks its last frame before a voice steal.</remarks>
        public bool TryGetVoice(int frame, int voice, out (SfxVoiceState state, AudioClip clip, float seconds, bool continues, bool stolen) sample)
        {
            if (frame < 0 || FrameCount <= frame || voice < 0 || VoiceCount <= voice)
            {
                sample = (new SfxVoiceState(), null, 0f, false, false);
                return false;
            }

            ref readonly SfxVoiceState state = ref Timeline.Voice(frame, voice);
            if (!state.isUsable || state.IsFree)
            {
                sample = (new SfxVoiceState(), null, 0f, false, false);
                return false;
            }

            (AudioClip clip, float seconds) = Timeline.Clip(frame, voice);
            sample = (state, clip, seconds, Timeline.ContinuesVoice(frame, voice, MaxSampleGapSeconds), Timeline.VoiceWasStolen(frame, voice, MaxSampleGapSeconds));
            return true;
        }

        /// <summary>Read the music track and fade at a frame and deck index. Empty decks return false.</summary>
        public bool TryGetDeck(int frame, int deck, out (MusicTrack track, float fade) sample)
        {
            if (frame < 0 || FrameCount <= frame || deck < 0 || DeckCount <= deck)
            {
                sample = (null, 0f);
                return false;
            }

            sample = Timeline.Deck(frame, deck);
            return sample.track != null;
        }

        /// <summary>Read a duck hold by frame and row. Empty rows return false.</summary>
        public bool TryGetDuckHold(int frame, int row, out (IMusicDuckReason reason, long id) hold)
        {
            if (frame < 0 || FrameCount <= frame || row < 0 || DuckCapacity <= row)
            {
                hold = (null, 0L);
                return false;
            }

            hold = Timeline.DuckHold(frame, row);
            return hold.reason != null;
        }

        /// <summary>Ping the selected clip in Unity. Returns false when the clip is unavailable.</summary>
        public bool PingSelectedClip()
        {
            AudioClip clip = SelectedClip().clip;
            if (clip == null)
            {
                return false;
            }

            EditorGUIUtility.PingObject(clip);
            return true;
        }

        /// <summary>Read the selected voice's waveform until the next sample. Empty if no waveform is available.</summary>
        public ReadOnlySpan<float> SelectedWaveform()
        {
            if (_selectedVoice < 0)
            {
                return ReadOnlySpan<float>.Empty;
            }

            return Timeline.VoicePeaks(Cursor, _selectedVoice);
        }

        /// <summary>Set audition gain from -60 to 0 dB, mute and solo. Solo requires both players.</summary>
        /// <returns>False for a missing player, unavailable solo or nonfinite level. The prior settings remain active.</returns>
        public bool SetPlayerAudition(bool forSfx, float decibels, bool muted, bool solo)
        {
            if ((forSfx ? _player == null : _music == null) || !AudioMath.IsFinite(decibels) || (solo && (_player == null || _music == null)))
            {
                return false;
            }

            DxAudioMixMonitorWindow previous = _auditionOwner;
            if (previous != null && previous != this)
            {
                previous.ClearPlayerAudition();
                previous.Repaint();
            }

            _auditionOwner = this;
            decibels = Mathf.Clamp(decibels, MixMonitorMasterMeter.MinimumFaderDecibels, 0f);
            if (forSfx)
            {
                _sfxAudition = (decibels, muted, solo);
                _musicAudition.solo = _musicAudition.solo && !solo;
            }
            else
            {
                _musicAudition = (decibels, muted, solo);
                _sfxAudition.solo = _sfxAudition.solo && !solo;
            }

            ApplyPlayerAudition();
            return true;
        }

        /// <summary>Select scene players. Pass null for an unused player. A change starts a new history.</summary>
        /// <returns>False for a persistent asset or a change to a paused capture.</returns>
        public bool SelectPlayers(SfxPlayer sfx, MusicPlayer music)
        {
            if ((sfx != null && EditorUtility.IsPersistent(sfx)) || (music != null && EditorUtility.IsPersistent(music)))
            {
                return false;
            }

            if (sfx == _player && music == _music)
            {
                return true;
            }

            if (Capture.Paused)
            {
                return false;
            }

            ClearPlayerAudition();
            if (sfx != _player)
            {
                _sfxMeter.Clear();
            }
            if (music != _music)
            {
                ClearMusicTaps();
                _musicMeter.Clear();
            }

            bool restartMeasurement = sfx != _player && _measurePerformance;
            _player = sfx;
            if (restartMeasurement)
            {
                SetPerformanceCapture(true);
            }
            _music = music;
            _waveforms.Clear();
            ResetHistory(sfx == null ? 0 : sfx.VoiceCount);
            _scroll = Vector2.zero;
            SamplePlayer();
            return true;
        }

        /// <summary>Start or stop measuring Play allocations and DSP time. Recording cannot start while paused.</summary>
        public void SetPerformanceCapture(bool enabled)
        {
            if (enabled && Capture.Paused)
            {
                return;
            }

            _performanceCapture?.Detach();
            _performanceCapture = enabled ? MixMonitorPerformanceCapture.Attach(_player) : null;
            _measurePerformance = _performanceCapture != null;
            PlayAllocationEvents = null;
            DspMilliseconds = 0d;
        }

        /// <summary>Choose whether to follow the latest frame. Paused captures keep their current setting.</summary>
        public void SetFollow(bool follow)
        {
            if (Capture.Paused || follow == Follow)
            {
                return;
            }

            Follow = follow;
            if (follow)
            {
                Cursor = Timeline.Count - 1;
            }
        }

        /// <summary>Select a paused frame and clear the clip selection. Returns false while live or outside the history.</summary>
        public bool Scrub(int frame)
        {
            if (!Capture.Paused || frame < 0 || Timeline.Count <= frame)
            {
                return false;
            }

            _loopOrigin = null;
            Cursor = frame;
            _selectedVoice = -1;
            return true;
        }

        /// <summary>Pause on a recorded clip at a zero-based frame and voice. Returns false without changing state for an empty or invalid cell.</summary>
        public bool SelectClip(int frame, int voice)
        {
            if (frame < 0 || Timeline.Count <= frame || voice < 0 || Timeline.VoiceCount <= voice || Timeline.Clip(frame, voice).clip == null)
            {
                return false;
            }

            SetPaused(true);
            Scrub(frame);
            _selectedVoice = voice;
            Repaint();
            return true;
        }

        /// <summary>Read the selected clip and position in seconds. Returns a null clip when nothing is selected.</summary>
        public (AudioClip clip, float seconds) SelectedClip()
        {
            return 0 <= _selectedVoice ? Timeline.Clip(Cursor, _selectedVoice) : (null, 0f);
        }

        internal void RefreshPlayerAudition()
        {
            if (HasPlayerSolo && (_player == null || _music == null))
            {
                _sfxAudition.solo = false;
                _musicAudition.solo = false;
                ApplyPlayerAudition();
                _content?.MarkDirtyRepaint();
            }
        }

        internal GUIContent PlayerInsertLabel(bool forSfx)
        {
            DspChainAsset chain = forSfx ? (_player == null ? null : _player.BusChain) : (_music == null ? null : _music.BusChain);
            List<string> names = null;
            if (chain != null)
            {
                IReadOnlyList<DspEffectAsset> effects = chain.Effects;
                for (int index = 0; index < effects.Count; ++index)
                {
                    DspEffectAsset effect = effects[index];
                    if (effect != null)
                    {
                        names ??= new List<string>();
                        string name = effect.name;
                        names.Add(string.IsNullOrWhiteSpace(name) ? ObjectNames.NicifyVariableName(effect.GetType().Name) : name);
                    }
                }
            }

            string label = names == null ? "None" : string.Join(" > ", names);
            return new GUIContent(label, label);
        }

        internal void SamplePlayer()
        {
            SamplePlayer(EditorApplication.timeSinceStartup);
        }

        internal void SamplePlayer(double time)
        {
            if (Capture.Paused)
            {
                return;
            }

            if (_performanceCapture != null)
            {
                PlayAllocationEvents = _performanceCapture.PlayCalls == 0 ? null : _performanceCapture.PlayAllocationEvents;
                DspMilliseconds = _performanceCapture.ReadDspMilliseconds();
            }

            if (_player == null && _music == null)
            {
                ResetHistory(0);
                Capture.Sample(SfxDropCounts.None);
                return;
            }

            int voiceCount = _player == null ? 0 : _player.VoiceCount;
            if (Timeline.VoiceCount != voiceCount)
            {
                ResetHistory(voiceCount);
            }

            SfxDropCounts counts = _player == null ? SfxDropCounts.None : _player.DropCounts;
            Capture.Sample(counts);
            int evicted = Timeline.Sample(time, counts, _music == null ? (float?)null : _music.Attenuation.volumeScale);
            Cursor = Follow ? Timeline.Count - 1 : Math.Max(0, Cursor - evicted);
            bool canReadWaveform = true;
            for (int voice = 0; voice < Timeline.VoiceCount; ++voice)
            {
                if (_player.TryObserveVoiceState(voice, out SfxVoiceState state, out AudioClip clip, out float clipSeconds, out int playbackId, out int stolenPlaybackId))
                {
                    Timeline.SetVoice(voice, state, clip, clipSeconds, _waveforms.Observe(clip, ref canReadWaveform)?.Peaks, playbackId, stolenPlaybackId);
                }
            }

            if (_music != null)
            {
                Timeline.ResizeDecks(_music.DeckCount);
                int holds = _music.CopyDuckHolds(_duckReasons, _duckHolders, _duckIds);
                Timeline.SetDuckHolds(_duckReasons, _duckIds, holds);
                // Only the timeline should retain references, and holders do not belong to the history.
                int copied = Math.Min(holds, DuckHoldCapacity);
                Array.Clear(_duckReasons, 0, copied);
                Array.Clear(_duckHolders, 0, copied);

                for (int deck = 0; deck < Timeline.DeckCount; ++deck)
                {
                    if (_music.TryObserveDeck(deck, out MusicTrack track, out float fade))
                    {
                        Timeline.SetDeck(deck, track, fade);
                    }
                }
            }
        }

        internal void ToggleCapture()
        {
            ToggleCapture(EditorApplication.timeSinceStartup);
        }

        internal void ToggleCapture(double time)
        {
            Capture.Paused = !Capture.Paused;
            if (Capture.Paused)
            {
                Timeline.Interrupt();
                _performanceCapture?.Detach();
                _performanceCapture = null;
            }
            else
            {
                if (_measurePerformance)
                {
                    SetPerformanceCapture(true);
                }

                _loopOrigin = null;
                _selectedVoice = -1;
                SamplePlayer(time);
            }
        }

        internal void SetHistoryLoop(bool loop, double now)
        {
            if (!loop)
            {
                _loopOrigin = null;
                return;
            }

            int latest = Timeline.Count - 1;
            if (CanLoopHistory)
            {
                int startFrame = Cursor == latest ? 0 : Cursor;
                Scrub(startFrame);
                _loopOrigin = now - (Timeline.Time(startFrame) - Timeline.Time(0));
            }
        }

        internal void AdvanceHistoryLoop(double now)
        {
            if (_loopOrigin.HasValue)
            {
                double first = Timeline.Time(0);
                double end = Timeline.Time(Timeline.Count - 1);
                double duration = (Math.Floor(end) - Math.Floor(first)) + Math.Round(end % 1d, 9) - Math.Round(first % 1d, 9) + SampleIntervalSeconds;
                // A double subtraction can round an exact frame boundary back into the previous interval.
                double elapsed = Math.Max(0d, now - _loopOrigin.Value);
                Cursor = Timeline.FrameAt(first + (elapsed + MixMonitorTimeline<AudioClip, MusicTrack>.TimeTolerance) % duration);
            }
        }

        internal void CopyCapture()
        {
            EditorGUIUtility.systemCopyBuffer = ExportJson();
        }

        private void ResetHistory(int voiceCount)
        {
            Timeline.Reset(voiceCount);
            Timeline.ResizeDecks(LiveDeckCount);
            Cursor = -1;
            _loopOrigin = null;
            _selectedVoice = -1;
        }

        private Rect ReserveTrack(string name, float height = TrackHeight, Color? accent = null)
        {
            Rect row = EditorGUILayout.GetControlRect(false, height);
            float labels = Mathf.Min(TrackLabelWidth, row.width * 0.38f);
            Rect track = new(row.x + labels, row.y, Mathf.Max(1f, row.width - labels), row.height);
            if (_themeReady && Event.current.type == EventType.Repaint)
            {
                EditorGUI.DrawRect(row, _trackColor);
                EditorGUI.DrawRect(new Rect(row.x + 6f, row.y + 4f, 3f, row.height - 8f), accent ?? _heldColor);
                EditorGUI.DrawRect(new Rect(track.x - 1f, row.y, 1f, row.height), _canvasColor);
            }

            GUI.Label(new Rect(row.x + 16f, row.y, Mathf.Max(1f, labels - 20f), row.height), name, EditorStyles.miniLabel);
            return track;
        }

        private void DrawCursor(in Rect track, double start, double end, double cursor)
        {
            float x = TrackX(in track, start, end, cursor);
            EditorGUI.DrawRect(new Rect(x, track.y, 1f, track.height), _cursorColor);
        }

        private void ResolveColors(CustomStyleResolvedEvent evt)
        {
            ICustomStyle style = evt.customStyle;
            _themeReady =
                style.TryGetValue(PlayingColorRole, out _playingColor)
                && style.TryGetValue(HeldColorRole, out _heldColor)
                && style.TryGetValue(PausedColorRole, out _pausedColor)
                && style.TryGetValue(DropColorRole, out _dropColor)
                && style.TryGetValue(CutColorRole, out _cutColor)
                && style.TryGetValue(TrackColorRole, out _trackColor)
                && style.TryGetValue(CanvasColorRole, out _canvasColor)
                && style.TryGetValue(LoopColorRole, out _loopColor)
                && style.TryGetValue(CursorColorRole, out _cursorColor);
            if (_themeReady)
            {
                _clipText = null;
                _waveColor = _canvasColor;
                _waveColor.a = 0.64f;
                _content.style.backgroundColor = _canvasColor;
            }
            _content.MarkDirtyRepaint();
        }

        private void OnEnable()
        {
            minSize = new Vector2(380f, 280f);
            EditorApplication.playModeStateChanged += OnPlayModeChanged;
            EditorApplication.projectChanged += _waveforms.Clear;
        }

        private void OnDisable()
        {
            EditorApplication.playModeStateChanged -= OnPlayModeChanged;
            EditorApplication.projectChanged -= _waveforms.Clear;
            SetPerformanceCapture(false);
            ClearPlayerAudition();
            _masterMeter.Clear();
            ClearMusicTaps();
        }

        private void OnPlayModeChanged(PlayModeStateChange state)
        {
            ClearPlayerAudition();
            _masterMeter.Clear();
            _sfxMeter.Clear();
            ClearMusicTaps();
            _musicMeter.Clear();
            if (state == PlayModeStateChange.EnteredPlayMode || state == PlayModeStateChange.ExitingPlayMode)
            {
                SetPerformanceCapture(false);
                Capture.Reset();
                ResetHistory(0);
                _waveforms.Clear();
                _nextSample = 0d;
            }

            Repaint();
        }

        private void Update()
        {
            double now = EditorApplication.timeSinceStartup;
            if (!EditorApplication.isPlaying || now < _nextSample)
            {
                return;
            }

            Sample(now);
        }

        private void Sample(double now)
        {
            _nextSample = now + SampleIntervalSeconds;
            RefreshPlayerAudition();
            _masterMeter.Sample(_masterBus, now);
            SamplePlayerMeters(now);
            SamplePlayer(now);
            AdvanceHistoryLoop(now);
            _content?.MarkDirtyRepaint();
        }

        private void SamplePlayerMeters(double now)
        {
            if (_player != null)
            {
                int voiceCount = _player.VoiceCount;
                bool hasRightChannel = AudioSettings.speakerMode != AudioSpeakerMode.Mono;
                for (int index = 0; index < voiceCount; ++index)
                {
                    SampleSfxSource(_player.GetMonitorSource(index), hasRightChannel, _meterSamples, _sfxMeter);
                }
            }
            _sfxMeter.FinishSample(now);

            int deckCount = LiveDeckCount;
            if (_musicTaps.Length != deckCount)
            {
                ClearMusicTaps(deckCount);
                Array.Resize(ref _musicTaps, deckCount);
            }
            double dspTime = AudioSettings.dspTime;
            for (int index = 0; index < deckCount; ++index)
            {
                AudioSource source = _music == null ? null : _music.GetMonitorSource(index);
                SampleMusicSource(index, source, dspTime);
            }
            _musicMeter.FinishSample(now, AudioSettings.outputSampleRate);
        }

        private void SampleMusicSource(int index, AudioSource source, double dspTime)
        {
            if (source == null || _musicTaps[index].source != source)
            {
                ReleaseMusicTap(index);
            }
            if (!VoiceClip.IsSounding(source) || source.mute || source.isVirtual || source.volume <= 0f)
            {
                return;
            }

            MusicMeterTap tap = _musicTaps[index].tap;
            if (tap == null)
            {
                // The voice already has both native duck filters. Unity inserts this tap after them.
                tap = MusicMeterTap.Attach(source, MixMonitorPlayerMeter.SampleCount);
                _musicTaps[index] = (source, tap);
            }
            if (tap.TryRead(_meterSamples, _musicRightSamples, dspTime))
            {
                _musicMeter.AddChannel(_meterSamples, right: false);
                _musicMeter.AddChannel(_musicRightSamples, right: true);
            }
        }

        private void ClearMusicTaps(int firstDeck = 0)
        {
            for (int index = firstDeck; index < _musicTaps.Length; ++index)
            {
                ReleaseMusicTap(index);
            }
        }

        private void ReleaseMusicTap(int index)
        {
            MusicMeterTap tap = _musicTaps[index].tap;
            if (tap != null)
            {
                tap.Detach();
            }
            _musicTaps[index] = (null, null);
        }

        private void DrawWindow()
        {
            if (Wide)
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    DrawPlayerFields();
                }
            }
            else
            {
                DrawPlayerFields();
            }

            if (!EditorApplication.isPlaying && !(Capture.Paused && 0 < Timeline.Count))
            {
                EditorGUILayout.HelpBox("Enter Play Mode to capture audio activity.", MessageType.Info);
                return;
            }

            if (_player == null && _music == null && _masterBus == null && !Capture.Paused)
            {
                EditorGUILayout.HelpBox("Select an SFX or Music Player from the scene.", MessageType.Info);
            }

            string webWarning = BuildWebCapabilityWarning(
                _player,
                _music,
                _masterBus,
                EditorUserBuildSettings.activeBuildTarget == BuildTarget.WebGL || !DxAudioAudioCapabilities.SupportsPerBlockDsp
            );
            if (!string.IsNullOrEmpty(webWarning))
            {
                EditorGUILayout.HelpBox(webWarning, MessageType.Warning);
            }

            DrawTransport();

            using (EditorGUILayout.ScrollViewScope scroll = new(_scroll))
            {
                _scroll = scroll.scrollPosition;
                if (Wide && HasSfx)
                {
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        using (new EditorGUILayout.VerticalScope(GUILayout.ExpandWidth(true)))
                        {
                            if (0 < Timeline.Count)
                            {
                                DrawTimeline();
                            }
                        }

                        using (new EditorGUILayout.VerticalScope(GUILayout.Width(InspectorWidth)))
                        {
                            DrawInspector();
                        }
                    }
                }
                else
                {
                    if (0 < Timeline.Count)
                    {
                        DrawTimeline();
                    }

                    if (HasSfx)
                    {
                        DrawInspector();
                    }
                }

                DrawMixer();
            }
        }

        private void DrawPlayerFields()
        {
            using (new EditorGUI.DisabledScope(Capture.Paused))
            {
                SfxPlayer sfx = (SfxPlayer)EditorGUILayout.ObjectField("SFX Player", _player, typeof(SfxPlayer), allowSceneObjects: true);
                MusicPlayer music = (MusicPlayer)EditorGUILayout.ObjectField("Music Player", _music, typeof(MusicPlayer), allowSceneObjects: true);
                if (sfx != _player || music != _music)
                {
                    SelectPlayers(sfx, music);
                    GUIUtility.ExitGUI();
                }
            }

            AudioMixBus bus = (AudioMixBus)EditorGUILayout.ObjectField("Listener Bus", _masterBus, typeof(AudioMixBus), allowSceneObjects: true);
            if (bus != _masterBus && SelectMaster(bus))
            {
                GUIUtility.ExitGUI();
            }
        }

        private void DrawTransport()
        {
            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                if (GUILayout.Button(Capture.Paused ? "Resume" : "Pause", EditorStyles.toolbarButton, GUILayout.Width(65f)))
                {
                    SetPaused(!Capture.Paused);
                    GUIUtility.ExitGUI();
                }

                using (new EditorGUI.DisabledScope(Capture.Paused))
                {
                    SetFollow(GUILayout.Toggle(Follow, FollowLabel, EditorStyles.toolbarButton, GUILayout.Width(55f)));
                    bool measure = GUILayout.Toggle(_measurePerformance, PerformanceLabel, EditorStyles.toolbarButton, GUILayout.Width(64f));
                    if (measure != _measurePerformance)
                    {
                        SetPerformanceCapture(measure);
                    }
                }
                using (new EditorGUI.DisabledScope(!CanLoopHistory))
                {
                    bool loop = GUILayout.Toggle(IsHistoryLooping, LoopLabel, EditorStyles.toolbarButton, GUILayout.Width(50f));
                    if (loop != IsHistoryLooping)
                    {
                        SetHistoryLoop(loop);
                    }
                }
                if (Wide)
                {
                    GUILayout.Space(10f);
                    GUILayout.Label(Capture.Paused ? "Paused" : "Capturing", EditorStyles.miniBoldLabel);
                }
                GUILayout.FlexibleSpace();
                using (new EditorGUI.DisabledScope(Timeline.Count == 0))
                {
                    if (GUILayout.Button("Copy JSON", EditorStyles.toolbarButton, GUILayout.Width(74f)))
                    {
                        CopyCapture();
                    }
                }
            }

            using (new EditorGUILayout.HorizontalScope(EditorStyles.helpBox))
            {
                string clock = "--:--.---";
                if (0 <= Cursor)
                {
                    double seconds = Timeline.ElapsedSeconds(Cursor);
                    long millis = (long)Math.Round(seconds * 1000d);
                    clock = $"{millis / 60000:00}:{millis / 1000 % 60:00}.{millis % 1000:000}";
                }
                GUILayout.Label(clock, EditorStyles.boldLabel, GUILayout.Width(92f));
                if (Wide && 0 <= Cursor)
                {
                    GUILayout.Label($"Sample {Cursor + 1} of {Timeline.Count}", EditorStyles.miniLabel);
                }
                GUILayout.FlexibleSpace();
                if (HasSfx)
                {
                    int active = 0 <= Cursor ? Timeline.OccupiedVoiceCount(Cursor) : 0;
                    GUILayout.Label($"Voices {active}/{Timeline.VoiceCount}", EditorStyles.miniLabel);
                    GUILayout.Label($"Drops {Capture.VisibleCount}   +{Capture.SilencedCount} hidden", EditorStyles.miniLabel);
                }

                if (Wide && _measurePerformance)
                {
                    DrawPerformance();
                }
            }

            if (!Wide && _measurePerformance)
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    DrawPerformance();
                }
            }
        }

        private void DrawPerformance()
        {
            string allocations = PlayAllocationEvents switch
            {
                null => "No reading",
                0 => "0 B",
                1 => "1 event",
                long count => $"{count:N0} events",
            };
            GUILayout.Label(
                new GUIContent($"Play() {allocations}", "Managed allocation events in the selected SFX player's one-shot Play calls during capture."),
                EditorStyles.miniLabel
            );
            GUILayout.Label(new GUIContent($"DSP {DspMilliseconds:F3} ms", "Time spent in DxAudio voice and master filters since the previous sample."), EditorStyles.miniLabel);
        }

        private void DrawMixer()
        {
            bool live = _masterBus != null && MixMonitorMasterMeter.CanMonitor(_masterBus) && _masterMeter.IsAttached;
            using EditorGUILayout.HorizontalScope row = Wide ? new() : null;
            if (_player != null)
            {
                DrawStrip("SFX", true, _sfxAudition, _playingColor);
            }
            if (_music != null)
            {
                DrawStrip("Music", false, _musicAudition, _heldColor);
            }
            if (live)
            {
                DrawStrip("Master", null, (_masterMeter.FaderDecibels, _masterMeter.Muted, false), _loopColor);
            }

            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox, GUILayout.ExpandWidth(true)))
            {
                if (live)
                {
                    EditorGUILayout.LabelField(_masterMeter.HasSignal ? "Listener" : "Waiting for listener audio", EditorStyles.boldLabel);
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        DrawReading("Short-term", FormatLoudness(_masterMeter.ShortTermLufs), "LUFS");
                        DrawReading("Integrated", FormatLoudness(_masterMeter.IntegratedLufs), "LUFS");
                        float peak = _masterMeter.TruePeak.GetValueOrDefault();
                        string reading =
                            _masterMeter.TruePeakOverrun ? "Audio gap"
                            : 0f < peak ? (20f * Mathf.Log10(peak)).ToString("0.0")
                            : "-";
                        DrawReading("True peak", reading, "dBTP");
                    }
                }
                else
                {
                    string message =
                        _masterBus == null ? "Select the AudioMixBus on the active AudioListener."
                        : !MixMonitorMasterMeter.CanMonitor(_masterBus) ? "Use an active listener bus on an object without an AudioSource."
                        : "Waiting to connect to the listener bus.";
                    EditorGUILayout.HelpBox(message, MessageType.Info);
                }

                if (_music != null)
                {
                    DrawMusicSpectrum();
                }

                if (live)
                {
                    DrawMasterInserts(_masterBus.LiveChain);
                }
            }
        }

        private void DrawStrip(string title, bool? forSfx, (float decibels, bool muted, bool solo) audition, Color accent)
        {
            using EditorGUILayout.VerticalScope strip = new(EditorStyles.helpBox, Wide ? GUILayout.Width(148f) : GUILayout.ExpandWidth(true));
            Rect top = EditorGUILayout.GetControlRect(false, 3f);
            if (_themeReady && Event.current.type == EventType.Repaint)
            {
                EditorGUI.DrawRect(top, accent);
            }

            EditorGUILayout.LabelField(title, EditorStyles.boldLabel);
            if (forSfx.HasValue)
            {
                EditorGUILayout.LabelField(PlayerInsertLabel(forSfx.Value), EditorStyles.miniLabel);
            }
            else
            {
                EditorGUILayout.LabelField("AudioListener", EditorStyles.miniLabel);
            }

            EditorGUI.BeginChangeCheck();
            Rect panel = EditorGUILayout.GetControlRect(false, 108f);
            MixMonitorPlayerMeter meter = forSfx.GetValueOrDefault() ? _sfxMeter : _musicMeter;
            float fader = GUI.VerticalSlider(new Rect(panel.x + 8f, panel.y, 20f, panel.height), audition.decibels, 0f, MixMonitorMasterMeter.MinimumFaderDecibels);
            if (Event.current.type == EventType.Repaint)
            {
                DrawMeterChannel(panel, 0, "L", forSfx.HasValue ? meter.Left : _masterMeter.Left);
                DrawMeterChannel(panel, 1, "R", forSfx.HasValue ? meter.Right : _masterMeter.Right);
            }

            using (new EditorGUILayout.HorizontalScope())
            {
                fader = EditorGUILayout.DelayedFloatField(fader, GUILayout.Width(52f));
                GUILayout.Label("dB", EditorStyles.miniLabel);
            }

            using (new EditorGUILayout.HorizontalScope())
            {
                audition.muted = GUILayout.Toggle(audition.muted, "Mute", EditorStyles.miniButton);
                if (forSfx.HasValue)
                {
                    using (new EditorGUI.DisabledScope(_player == null || _music == null))
                    {
                        audition.solo = GUILayout.Toggle(audition.solo, PlayerSoloLabel, EditorStyles.miniButton);
                    }
                }
            }

            if (EditorGUI.EndChangeCheck())
            {
                if (forSfx.HasValue)
                {
                    SetPlayerAudition(forSfx.Value, fader, audition.muted, audition.solo);
                }
                else
                {
                    _masterMeter.SetAudition(fader, audition.muted);
                }
            }

            if (forSfx.HasValue)
            {
                EditorGUILayout.LabelField(PlayerPeakLabel, EditorStyles.miniLabel);
            }
            else
            {
                EditorGUILayout.LabelField("Live peaks (dBFS)", EditorStyles.miniLabel);
            }
        }

        private void ApplyPlayerAudition()
        {
            if (_player != null)
            {
                bool silent = _sfxAudition.muted || _musicAudition.solo;
                _player.SetAuditionGain(silent ? 0f : AudioMath.DecibelsToLinear(_sfxAudition.decibels));
            }

            if (_music != null)
            {
                bool silent = _musicAudition.muted || _sfxAudition.solo;
                _music.SetAuditionGain(silent ? 0f : AudioMath.DecibelsToLinear(_musicAudition.decibels));
            }
        }

        private void ClearPlayerAudition()
        {
            if (_auditionOwner != this)
            {
                return;
            }

            _auditionOwner = null;
            _sfxAudition = (0f, false, false);
            _musicAudition = (0f, false, false);
            ApplyPlayerAudition();
        }

        private void DrawMusicSpectrum()
        {
            EditorGUILayout.LabelField("Music spectrum", EditorStyles.boldLabel);
            Rect plot = GUILayoutUtility.GetRect(100f, 84f, GUILayout.ExpandWidth(true));
            int sampleRate = _musicMeter.SpectrumSampleRate;
            if (_themeReady && Event.current.type == EventType.Repaint)
            {
                EditorGUI.DrawRect(plot, _canvasColor);
                ReadOnlySpan<float> spectrum = _musicMeter.Spectrum;
                ReadOnlySpan<int> edges = MixMonitorPlayerMeter.SpectrumBandEdges;
                int bands = edges.Length - 1;
                float width = plot.width / bands;
                for (int band = 0; band < bands; ++band)
                {
                    float peak = 0f;
                    for (int bin = edges[band]; bin < edges[band + 1]; ++bin)
                    {
                        peak = Mathf.Max(peak, spectrum[bin]);
                    }
                    float height = plot.height * Mathf.InverseLerp(AudioMath.SilentDecibels, 0f, AudioMath.LinearToDecibels(peak));
                    Rect bar = new(plot.x + width * band, plot.yMax - height, Mathf.Max(1f, width - 1f), height);
                    EditorGUI.DrawRect(bar, _heldColor);
                }
            }

            if (sampleRate <= 0)
            {
                EditorGUILayout.LabelField("Waiting for music audio", EditorStyles.miniLabel);
                return;
            }

            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label($"{(float)sampleRate / MixMonitorPlayerMeter.SampleCount:0} Hz", EditorStyles.miniLabel);
                GUILayout.FlexibleSpace();
                GUILayout.Label($"{sampleRate / 2000f:0.#} kHz", EditorStyles.miniLabel);
            }
        }

        private void DrawMeterChannel(Rect panel, int index, string side, (float Level, float Held) channel)
        {
            float decibels = AudioMath.LinearToDecibels(channel.Level);
            float fraction = Mathf.InverseLerp(AudioMath.SilentDecibels, 0f, decibels);
            float hold = Mathf.InverseLerp(AudioMath.SilentDecibels, 0f, AudioMath.LinearToDecibels(channel.Held));
            float x = panel.x + 38f + (panel.width - 38f) * index * 0.5f;
            Rect well = new(x, panel.y, 12f, panel.height - 20f);
            if (_themeReady)
            {
                EditorGUI.DrawRect(well, _canvasColor);
                float height = well.height * fraction;
                EditorGUI.DrawRect(new Rect(x, well.yMax - height, well.width, height), 1f < channel.Level ? _cutColor : _playingColor);
                if (0f < hold)
                {
                    Color heldColor = 1f < channel.Held ? _cutColor : _cursorColor;
                    EditorGUI.DrawRect(new Rect(x, well.y + (well.height - 2f) * (1f - hold), well.width, 2f), heldColor);
                }
            }

            GUI.Label(new Rect(x + 16f, well.y, 16f, 18f), side, EditorStyles.miniBoldLabel);
            GUI.Label(new Rect(x, well.yMax + 2f, 46f, 18f), channel.Level == 0f ? "-" : decibels.ToString("0.0"), EditorStyles.miniLabel);
        }

        private void DrawInspector()
        {
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox, GUILayout.ExpandWidth(true)))
            {
                if (Capture.Paused && 0 <= _selectedVoice)
                {
                    DrawSelectedClip();
                }
                else
                {
                    EditorGUILayout.LabelField("Clip details", EditorStyles.boldLabel);
                    EditorGUILayout.HelpBox("Select a clip to pause and inspect its recorded position.", MessageType.Info);
                }

                GUILayout.Space(12f);
                EditorGUILayout.LabelField($"Drop warnings   {Capture.VisibleCount} visible", EditorStyles.boldLabel);
                foreach (SfxDropReason reason in MixMonitorDropCapture.Reasons)
                {
                    DrawDrop(reason);
                }

                if (0 < Timeline.Count)
                {
                    DrawEvents();
                }
            }
        }

        private void DrawSelectedClip()
        {
            (AudioClip clip, float seconds) = SelectedClip();
            if (clip == null)
            {
                EditorGUILayout.LabelField($"Voice {_selectedVoice + 1}", "Clip no longer available");
                return;
            }

            ref readonly SfxVoiceState voice = ref Timeline.Voice(Cursor, _selectedVoice);
            int first = SelectedVoiceStart;
            EditorGUILayout.LabelField(clip.name, EditorStyles.boldLabel);
            EditorGUILayout.LabelField($"Voice {_selectedVoice + 1:00}    {voice.priority} priority", EditorStyles.miniLabel);
            float[] peaks = Timeline.VoicePeaks(Cursor, _selectedVoice);
            if (peaks == null)
            {
                EditorGUILayout.HelpBox("Waveform unavailable for this clip.", MessageType.Info);
            }
            else
            {
                Rect preview = EditorGUILayout.GetControlRect(false, 56f);
                if (_themeReady && Event.current.type == EventType.Repaint)
                {
                    EditorGUI.DrawRect(preview, _canvasColor);
                    DrawWaveform(in preview, peaks, 0f, 1f, _playingColor);
                    float x = Mathf.Lerp(preview.x, preview.xMax - 1f, seconds / Mathf.Max(clip.length, float.Epsilon));
                    EditorGUI.DrawRect(new Rect(x, preview.y, 1f, preview.height), _cursorColor);
                }
            }

            EditorGUILayout.LabelField("Position", $"{seconds:F3} / {clip.length:F3} s");
            EditorGUILayout.LabelField("First seen", $"{Timeline.ElapsedSeconds(first):F3} s");
            EditorGUILayout.LabelField(
                "Playback",
                voice.isPaused ? "Paused"
                    : voice.isHeld ? "Held loop"
                    : "Playing"
            );
            if (0 < first && Timeline.VoiceWasStolen(first - 1, _selectedVoice, MaxSampleGapSeconds))
            {
                AudioClip previous = Timeline.Clip(first - 1, _selectedVoice).clip;
                string name = previous == null ? "the previous clip" : previous.name;
                EditorGUILayout.HelpBox($"Took this voice from {name}.", MessageType.Warning);
            }

            if (GUILayout.Button("Ping clip"))
            {
                PingSelectedClip();
            }
        }

        private void DrawEvents()
        {
            GUILayout.Space(10f);
            EditorGUILayout.LabelField("Recent drops", EditorStyles.boldLabel);
            int shown = 0;
            IReadOnlyList<SfxDropReason> reasons = MixMonitorDropCapture.Reasons;
            for (int frame = Timeline.Count - 1; 0 <= frame && shown < 5; --frame)
            {
                SfxDropCounts drops = Timeline.Drops(frame);
                if (drops.Total == 0)
                {
                    continue;
                }

                for (int index = 0; index < reasons.Count && shown < 5; ++index)
                {
                    SfxDropReason reason = reasons[index];
                    if (drops[reason] <= 0 || Capture.IsSilenced(reason))
                    {
                        continue;
                    }

                    ++shown;
                    if (GUILayout.Button($"{Timeline.ElapsedSeconds(frame):F2} s    {reason}    ×{drops[reason]}", EditorStyles.miniButton))
                    {
                        SetPaused(true);
                        Scrub(frame);
                        Repaint();
                        GUIUtility.ExitGUI();
                    }
                }
            }

            if (shown == 0)
            {
                EditorGUILayout.LabelField("No visible drops in history.", EditorStyles.miniLabel);
            }
        }

        private void DrawTimeline()
        {
            int latest = Timeline.Count - 1;
            double end = Timeline.Time(latest);
            double start = end - HistorySeconds;
            using (new EditorGUI.DisabledScope(!Capture.Paused || latest == 0))
            {
                int frame = EditorGUILayout.IntSlider("Sample", Cursor, 0, Math.Max(1, latest));
                if (frame != Cursor)
                {
                    Scrub(frame);
                }
            }

            double cursor = Timeline.Time(Cursor);
            Rect ruler = ReserveTrack(cursor == end ? "Tracks" : $"Tracks    {cursor - end:F2} s");
            int ticks = 510f <= ruler.width ? 10 : 5;
            if (Event.current.type == EventType.Repaint)
            {
                for (int tick = 0; tick <= ticks; ++tick)
                {
                    float x = Mathf.Lerp(ruler.x, ruler.xMax, (float)tick / ticks);
                    if (tick == ticks)
                    {
                        GUI.Label(new Rect(x - 27f, ruler.y, 27f, TrackHeight), "now", EditorStyles.miniLabel);
                    }
                    else
                    {
                        EditorGUI.DrawRect(new Rect(x, ruler.y, 1f, ruler.height), _canvasColor);
                        GUI.Label(new Rect(x + 4f, ruler.y, 42f, TrackHeight), $"{(tick - ticks) * HistorySeconds / ticks:0} s", EditorStyles.miniLabel);
                    }
                }

                DrawCursor(in ruler, start, end, cursor);
            }

            if (HasSfx)
            {
                DrawDropTrack(start, end, cursor);
                ShowVoices = EditorGUILayout.Foldout(ShowVoices, $"SFX voices    {Timeline.OccupiedVoiceCount(Cursor)} busy", toggleOnLabelClick: true);
                if (ShowVoices)
                {
                    int idle = 0;
                    for (int voice = 0; voice < Timeline.VoiceCount; ++voice)
                    {
                        if (!Timeline.HasRecordedVoice(voice))
                        {
                            ++idle;
                            if (!ShowIdleVoices)
                            {
                                continue;
                            }
                        }

                        DrawVoiceTrack(voice, start, end, cursor);
                    }
                    if (0 < idle)
                    {
                        ShowIdleVoices = EditorGUILayout.ToggleLeft($"Show {idle} idle voices", ShowIdleVoices, EditorStyles.miniLabel);
                    }
                }
            }

            if (_music != null || Timeline.DuckGain(latest).HasValue)
            {
                ShowMusic = EditorGUILayout.Foldout(ShowMusic, "Music", toggleOnLabelClick: true);
                if (ShowMusic)
                {
                    for (int deck = 0; deck < Timeline.DeckCount; ++deck)
                    {
                        (MusicTrack track, float fade) = Timeline.Deck(Cursor, deck);
                        string detail = track == null ? "Idle" : $"{fade:P0} {(string.IsNullOrEmpty(track.name) ? track.Context : track.name)}";
                        DrawMusicCurve($"Deck {deck + 1}  {detail}", deck, start, end, cursor, _heldColor);
                    }
                }

                ShowDucks = EditorGUILayout.Foldout(ShowDucks, "Ducks", toggleOnLabelClick: true);
                if (ShowDucks)
                {
                    DrawDuckHolds(start, end, cursor);
                    float? gain = Timeline.DuckGain(Cursor);
                    DrawMusicCurve(gain.HasValue ? $"Duck gain  {gain.Value:P0}" : "Duck gain", -1, start, end, cursor, _heldColor);
                }
            }
        }

        private void DrawDuckHolds(double start, double end, double cursor)
        {
            int omitted = Timeline.OmittedDuckHolds(Cursor);
            if (0 < omitted)
            {
                EditorGUILayout.LabelField($"{omitted} additional holds at this sample", EditorStyles.miniLabel);
            }

            for (int row = 0; row < Timeline.DuckCapacity; ++row)
            {
                int first = 0;
                while (first < Timeline.Count && Timeline.DuckHold(first, row).reason == null)
                {
                    ++first;
                }

                if (first == Timeline.Count)
                {
                    continue;
                }

                IMusicDuckReason selected = Timeline.DuckHold(Cursor, row).reason;
                Rect track = ReserveTrack(selected == null ? $"Hold {row + 1}" : DuckName(selected));
                for (int frame = first; frame < Timeline.Count; )
                {
                    (IMusicDuckReason reason, long id) = Timeline.DuckHold(frame, row);
                    if (reason == null)
                    {
                        ++frame;
                        continue;
                    }

                    double from = Timeline.Time(frame++);
                    while (frame < Timeline.Count && Timeline.CanJoin(frame, MaxSampleGapSeconds) && Timeline.DuckHold(frame, row).id == id)
                    {
                        ++frame;
                    }

                    int endFrame = frame < Timeline.Count && Timeline.CanJoin(frame, MaxSampleGapSeconds) ? frame : frame - 1;
                    float left = TrackX(in track, start, end, from);
                    float right = TrackX(in track, start, end, Timeline.Time(endFrame));
                    Rect bar = new(left, track.y + 2f, Mathf.Max(1f, right - left), track.height - 4f);
                    if (_themeReady && Event.current.type == EventType.Repaint)
                    {
                        Color fill = _heldColor;
                        fill.a *= 0.35f;
                        EditorGUI.DrawRect(bar, fill);
                        EditorGUI.DrawRect(new Rect(bar.x, bar.y, 1f, bar.height), _heldColor);
                        EditorGUI.DrawRect(new Rect(bar.x, bar.yMax - 1f, bar.width, 1f), _heldColor);
                    }

                    string name = DuckName(reason);
                    GUI.Label(bar, new GUIContent(name, $"{name} ({reason.Holders}, hold #{id})"), EditorStyles.miniLabel);
                }

                if (_themeReady && Event.current.type == EventType.Repaint)
                {
                    DrawCursor(in track, start, end, cursor);
                }
            }
        }

        private void DrawMusicCurve(string label, int deck, double start, double end, double cursor, Color color)
        {
            Rect row = ReserveTrack(label);
            if (!_themeReady || Event.current.type != EventType.Repaint)
            {
                return;
            }

            MusicTrack previousTrack = null;
            int points = 0;
            using (new Handles.DrawingScope(color))
            {
                for (int frame = 0; frame < Timeline.Count; ++frame)
                {
                    (MusicTrack track, float fade) = 0 <= deck ? Timeline.Deck(frame, deck) : (null, 0f);
                    float? value = 0 <= deck ? (track != null ? fade : (float?)null) : Timeline.DuckGain(frame);
                    if (!value.HasValue || previousTrack != track || !Timeline.CanJoin(frame, MaxSampleGapSeconds))
                    {
                        DrawCurveRun(points, color);
                        points = 0;
                    }

                    if (value.HasValue)
                    {
                        _line[points++] = new Vector3(TrackX(in row, start, end, Timeline.Time(frame)), Mathf.Lerp(row.yMax - 3f, row.y + 3f, value.Value));
                    }

                    previousTrack = track;
                }

                DrawCurveRun(points, color);
            }

            DrawCursor(in row, start, end, cursor);
        }

        private void DrawCurveRun(int points, Color color)
        {
            if (1 < points)
            {
                Handles.DrawAAPolyLine(2f, points, _line);
            }
            else if (points == 1)
            {
                EditorGUI.DrawRect(new Rect(_line[0].x - 1f, _line[0].y - 1f, 2f, 2f), color);
            }
        }

        private void DrawDropTrack(double start, double end, double cursor)
        {
            Rect track = ReserveTrack("Drop markers", TrackHeight, _dropColor);
            if (_themeReady && Event.current.type == EventType.Repaint)
            {
                IReadOnlyList<SfxDropReason> reasons = MixMonitorDropCapture.Reasons;
                for (int frame = 0; frame < Timeline.Count; ++frame)
                {
                    SfxDropCounts drops = Timeline.Drops(frame);
                    for (int reasonIndex = 0; reasonIndex < reasons.Count; ++reasonIndex)
                    {
                        SfxDropReason reason = reasons[reasonIndex];
                        if (0 < drops[reason] && !Capture.IsSilenced(reason))
                        {
                            float x = TrackX(in track, start, end, Timeline.Time(frame));
                            EditorGUI.DrawRect(new Rect(x - 2f, track.y + 3f, 4f, track.height - 6f), _dropColor);
                            break;
                        }
                    }
                }

                DrawCursor(in track, start, end, cursor);
            }
        }

        private void DrawVoiceTrack(int voice, double start, double end, double cursor)
        {
            ref readonly SfxVoiceState selected = ref Timeline.Voice(Cursor, voice);
            string status =
                selected.isPaused ? (selected.isHeld ? "Loop paused" : "Paused")
                : selected.isHeld ? "Held loop"
                : selected.isPlaying ? "Playing"
                : selected.isUsable ? "Idle"
                : "Unavailable";
            Rect track = ReserveTrack($"V{voice + 1:00}    {status}", VoiceHeight, _playingColor);
            Event evt = Event.current;
            bool draw = evt.type == EventType.Repaint;
            bool click = evt.type == EventType.MouseDown && evt.button == 0 && track.Contains(evt.mousePosition);
            if (!_themeReady || (!draw && !click))
            {
                return;
            }

            int hit = -1;
            int cuts = 0;
            int first = -1;
            float runLeft = 0f;
            for (int frame = 0; frame < Timeline.Count; ++frame)
            {
                ref readonly SfxVoiceState state = ref Timeline.Voice(frame, voice);
                if (!state.isUsable || state.IsFree)
                {
                    continue;
                }

                double time = Timeline.Time(frame);
                double until = time;
                if (frame + 1 < Timeline.Count && !Timeline.StartsSegment(frame + 1))
                {
                    until = Math.Min(Timeline.Time(frame + 1), time + MaxSampleGapSeconds);
                }

                float left = Mathf.Min(Mathf.Round(TrackX(in track, start, end, time)), track.xMax - 1f);
                float right = Mathf.Min(track.xMax, Mathf.Round(TrackX(in track, start, end, until)));
                Rect cell = new(left, track.y + 3f, Mathf.Max(1f, right - left), track.height - 6f);
                if (draw)
                {
                    if (first < 0)
                    {
                        first = frame;
                        runLeft = cell.x;
                    }

                    (AudioClip clip, float seconds) = Timeline.Clip(frame, voice);
                    Color color =
                        state.isPaused ? _pausedColor
                        : state.isHeld ? _loopColor
                        : _playingColor;
                    EditorGUI.DrawRect(cell, color);
                    float[] peaks = Timeline.VoicePeaks(frame, voice);
                    if (peaks != null && clip != null)
                    {
                        float duration = clip.length;
                        float untilSeconds = Timeline.VoiceClipEnd(frame, voice, duration, clip.frequency, MaxSampleGapSeconds);
                        if (seconds < untilSeconds)
                        {
                            Rect wave = new(cell.x, cell.y + 11f, cell.width, cell.height - 11f);
                            DrawWaveform(in wave, peaks, seconds / duration, untilSeconds / duration, _waveColor);
                        }
                    }

                    if (frame + 1 == Timeline.Count || !Timeline.ContinuesVoice(frame + 1, voice, MaxSampleGapSeconds))
                    {
                        Rect bounds = new(runLeft, cell.y, cell.xMax - runLeft, cell.height);
                        DrawTake(in bounds, clip, state.isHeld, voice == _selectedVoice && first <= Cursor && Cursor <= frame);
                        if (Timeline.VoiceWasStolen(frame, voice, MaxSampleGapSeconds))
                        {
                            _cutEdges[cuts++] = cell.xMax;
                        }

                        first = -1;
                    }
                }
                else if (cell.Contains(evt.mousePosition))
                {
                    hit = frame;
                }
            }

            if (draw)
            {
                DrawCursor(in track, start, end, cursor);
                for (int cut = 0; cut < cuts; ++cut)
                {
                    float left = Mathf.Max(track.x, _cutEdges[cut] - 3f);
                    EditorGUI.DrawRect(new Rect(left, track.y + 3f, _cutEdges[cut] - left, track.height - 6f), _cutColor);
                }
            }
            else if (0 <= hit && SelectClip(hit, voice))
            {
                evt.Use();
                GUIUtility.ExitGUI();
            }
        }

        private void DrawTake(in Rect bounds, AudioClip clip, bool loop, bool selected)
        {
            if (24f < bounds.width && clip != null)
            {
                _clipText ??= new GUIStyle(EditorStyles.miniBoldLabel)
                {
                    richText = false,
                    clipping = TextClipping.Clip,
                    wordWrap = false,
                    normal = { textColor = _canvasColor },
                };
                string title = loop ? $"{clip.name}  (loop)" : clip.name;
                GUI.Label(new Rect(bounds.x + 4f, bounds.y, bounds.width - 8f, 14f), title, _clipText);
            }

            if (selected)
            {
                float line = Mathf.Min(2f, bounds.width);
                EditorGUI.DrawRect(new Rect(bounds.x, bounds.y, bounds.width, line), _cursorColor);
                EditorGUI.DrawRect(new Rect(bounds.x, bounds.yMax - line, bounds.width, line), _cursorColor);
                EditorGUI.DrawRect(new Rect(bounds.x, bounds.y, line, bounds.height), _cursorColor);
                EditorGUI.DrawRect(new Rect(bounds.xMax - line, bounds.y, line, bounds.height), _cursorColor);
            }
        }

        private void DrawDrop(SfxDropReason reason)
        {
            bool silenced = Capture.IsSilenced(reason);
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label(DropLabel(reason), EditorStyles.miniLabel, GUILayout.ExpandWidth(true));
                GUILayout.Label(Capture.Counts[reason].ToString(), EditorStyles.miniLabel, GUILayout.Width(32f));
                if (GUILayout.Button(silenced ? "Show" : "Silence", GUILayout.Width(65f)))
                {
                    Capture.SetSilenced(reason, !silenced);
                }
            }
        }
    }
}
