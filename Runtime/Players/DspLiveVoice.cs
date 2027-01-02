namespace WallstopStudios.DxAudio
{
    using System;
    using System.Collections.Generic;
    using System.Runtime.CompilerServices;
    using System.Threading;
    using UnityEngine;

    /// <summary>
    /// Live synthesis voice that renders a <see cref="DspGraphAsset"/> ahead on the main thread through
    /// <see cref="LiveAudioPump"/>. Native players hear it through Unity's <c>OnAudioFilterRead</c> callback, and WebGL
    /// players through Web Audio.
    /// </summary>
    /// <remarks>
    /// A WebGL player renders a voice with a graph asset on the browser's audio thread when it can, so that a slow frame does not
    /// interrupt the sound. <see cref="RendersOnAudioThread"/> tells. There a change sounds with the next block, and no audio waits
    /// in a queue. A <see cref="DspGraph"/> from code stays on the main thread, because the code can change its nodes at any time.
    /// <para/>
    /// A bounded, latest-wins <see cref="DspLiveParameterChannel"/> carries parameter changes. Each change replaces the queued
    /// audio past <see cref="FlushKeepSeconds"/>, so it reaches the output within two 60 fps frames and allocates nothing.
    /// Web Audio replaces whole chunks, so a render chunk over 1024 frames adds its own length there.
    /// </remarks>
    [DisallowMultipleComponent]
    [DefaultExecutionOrder(100)]
    [RequireComponent(typeof(AudioSource))]
    [Icon("Packages/com.wallstop-studios.dxaudio/Editor/Icons/DxAudio.png")]
    [AddComponentMenu("Wallstop Studios/DxAudio/DSP Live Voice")]
    public sealed class DspLiveVoice : MonoBehaviour
    {
        /// <summary>Upper bound on the parameter flush keep window to preserve the two-frame control latency contract.</summary>
        public const double MaximumFlushKeepSeconds = 2.0d / 60.0d;

        private const int Playing = 1;
        private const int WaitingForDevice = 2;

        /// <summary>Whether the voice has a prepared graph, producer, pump, and output sink.</summary>
        public bool IsPrepared
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => _producer.IsPrepared && _pump.IsPrepared && ActiveSink.IsOpen;
        }

        /// <summary>Whether playback is active. A pending device change outputs silence until the new layout is ready.</summary>
        public bool IsPlaying => Volatile.Read(ref _isPlaying) != 0;

        /// <summary>Whether the browser's audio thread renders this voice. False in a native player, and until a WebGL player has loaded its module.</summary>
        public bool RendersOnAudioThread => _link.IsReady;

        /// <summary>Whether any source node in the prepared graph still reports active output.</summary>
        public bool HasActiveSources => IsPrepared && _link.HasActiveSources(_producer, _channel);

        /// <summary>Prepared output sample rate in hertz; zero until prepared.</summary>
        public int SampleRate => ActiveSink.SampleRate;

        /// <summary>Prepared interleaved channel count (1 or 2); zero until prepared.</summary>
        public int Channels => ActiveSink.Channels;

        /// <summary>Seconds of audio currently queued ahead of playback, or negative when closed. Zero when the audio thread renders.</summary>
        public double BufferedSeconds => ActiveSink.BufferedSeconds;

        /// <summary>First graph frame beyond the render lead, or zero before preparation. Read on the main thread.</summary>
        /// <remarks>Call <see cref="TryScheduleParameter"/> between updates. A device change starts a new timeline.</remarks>
        public long NextSchedulableFrame => IsPrepared ? _link.NextSchedulableFrame(_producer) : 0L;

        /// <summary>Total callbacks or scheduled chunks that ran out of buffered frames, or gaps that the browser's audio thread heard.</summary>
        public int UnderrunCount => ActiveSink.UnderrunCount;

        /// <summary>Total parameter flush-ahead updates issued since preparation or reset. The audio thread needs none.</summary>
        public int FlushCount => _pump.FlushCount;

        /// <summary>Wall time spent in the last <see cref="Pump"/> call, in milliseconds.</summary>
        public double LastPumpMilliseconds => _link.IsReady ? _link.LastPumpMilliseconds : _pump.LastPumpMilliseconds;

        /// <summary>Peak wall time spent in any <see cref="Pump"/> call since preparation or reset, in milliseconds.</summary>
        public double PeakPumpMilliseconds => _link.IsReady ? _link.PeakPumpMilliseconds : _pump.PeakPumpMilliseconds;

        /// <summary>Total parameter writes coalesced by the latest-wins channel.</summary>
        public int CoalescedParameterCount => Volatile.Read(ref _channel)?.CoalescedCount ?? 0;

        /// <summary>Total parameter writes dropped because the bounded channel was full.</summary>
        public int DroppedParameterCount => Volatile.Read(ref _channel)?.DroppedCount ?? 0;

        /// <summary>Keep window on a parameter flush, in seconds.</summary>
        public double FlushKeepSeconds => _pump.FlushKeepSeconds;

        /// <summary>Target render-ahead lead in seconds.</summary>
        public double TargetLeadSeconds => _pump.TargetLeadSeconds;

        /// <summary>Graph asset prepared when the voice starts automatically or reloads on audio configuration changes.</summary>
        public DspGraphAsset GraphAsset => _graph;

        private bool IsBusy => _busy || _producer.IsBusy;

        private ILiveAudioSink ActiveSink
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => Volatile.Read(ref _platformSink) ?? _sink;
        }

        private DspLiveParameterChannel PostingChannel
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get
            {
                // An explicit graph change can replace the channel while a worker posts to it.
                DspLiveParameterChannel channel = Volatile.Read(ref _channel);
                return channel != null && IsPrepared && (_retryThread == 0 || _retryThread != Environment.CurrentManagedThreadId) ? channel : null;
            }
        }

        [SerializeField]
        [Tooltip("Source-rooted graph asset synthesized live by this voice.")]
        private DspGraphAsset _graph;

        [SerializeField]
        [Tooltip("Deterministic root seed passed to the graph renderer.")]
        private ulong _seed = 1UL;

        [SerializeField]
        [Tooltip("Chunk length in sample frames pushed per render step.")]
        private int _chunkFrames = LiveAudioPump.DefaultChunkFrames;

        [SerializeField]
        [Tooltip("Target render-ahead lead in seconds (kept under 150 ms).")]
        private float _targetLeadSeconds = (float)LiveAudioPump.DefaultTargetLeadSeconds;

        [SerializeField]
        [Tooltip("Kept audio window on parameter flush so changes land within two frames, in seconds.")]
        private float _flushKeepSeconds = (float)LiveAudioPump.DefaultFlushKeepSeconds;

        [SerializeField]
        [Tooltip("Main-thread render budget per Update pump, in milliseconds. A pump that starts under half the target lead ignores it.")]
        private float _frameBudgetMilliseconds = (float)LiveAudioPump.DefaultFrameBudgetMilliseconds;

        [SerializeField]
        [Tooltip("Fixed capacity of the bounded, latest-wins parameter channel.")]
        private int _parameterCapacity = DspLiveParameterChannel.DefaultCapacity;

        [SerializeField]
        [Tooltip("Start rendering automatically in OnEnable when a graph asset is assigned.")]
        private bool _playOnEnable;

        private readonly AudioLayout _layout = new();
        private readonly LiveAudioPump _pump = new();
        private readonly NativeLiveAudioRingSink _sink = new();
        private readonly DspLiveGraphProducer _producer = new();
        private readonly LiveGraphLink _link = new();
        private ILiveAudioSink _platformSink;
        private DspLiveParameterChannel _channel;
        private float _volume = 1f;
        private float _pan;
        private float _listenerVolume = 1f;

        // A failed replacement can be retried without giving it the last successful graph's slots.
        private (object owner, DspLiveParameterChannel channel) _bindings;
        private DspGraph _preparedGraph;
        private AudioSource _audioSource;
        private long _preparedTotalFrames = long.MaxValue;
        private int _isPlaying;
        private bool _pendingFlush;
        private bool _startedAudioSource;
        private bool _busy;
        private bool _deviceChanged;
        private int _deviceRevision;
        private bool _resume;
        private bool _rewindPending;

        // Ignore stale hits from the restore callback while workers continue posting.
        private int _retryThread;
        private bool _hasRequest;
        private bool _retryLayout;
        private List<(bool isLevel, int gates)?> _boundRoles;
        private List<(string path, int effect, string key, float value, bool isGate)> _controls;

        private static string OutputError(DspGraph graph)
        {
            return graph == null ? "Graph must not be null." : "Graph is not prepared and has no unique output node.";
        }

        /// <summary>Prepares the live voice from a <see cref="DspGraphAsset"/> using the current device layout.</summary>
        public bool TryPrepare(DspGraphAsset asset, ulong seed, long totalFrames = long.MaxValue)
        {
            return TryPrepare(asset, seed, totalFrames, out _);
        }

        /// <summary>Prepares the live voice from <paramref name="asset"/> and names any refusal reason in <paramref name="error"/>.</summary>
        public bool TryPrepare(DspGraphAsset asset, ulong seed, long totalFrames, out string error)
        {
            if (asset != null)
            {
                return Prepare(asset, null, 0, 0, seed, totalFrames, false, out error);
            }

            if (IsBusy || !TryFinishRewind())
            {
                error = IsBusy ? DspGraph.BusyMessage : DspRenderer.ResetMessage;
                return false;
            }

            StopLive();
            error = "Graph asset must not be null.";
            return false;
        }

        /// <summary>
        /// Prepares the live voice directly from a pre-built <see cref="DspGraph"/> with an explicit layout, useful for
        /// deterministic EditMode tests and runtime-constructed graphs.
        /// </summary>
        public bool TryPrepare(DspGraph graph, int sampleRate, int channels, ulong seed, long totalFrames, out string error)
        {
            return Prepare(null, graph, sampleRate, channels, seed, totalFrames, false, out error);
        }

        /// <summary>
        /// Binds <paramref name="address"/> to a fixed slot and warms its baseline so subsequent calls to <see cref="TrySetBoundParameter"/> allocate zero bytes.
        /// </summary>
        public bool TryBindParameter(in DspParameterAddress address, out int parameterSlot)
        {
            if (!TryResume() || _channel == null)
            {
                parameterSlot = -1;
                return false;
            }

            // A failed getter must reach its caller before any pending device change can replay it.
            bool completed = false;
            _busy = true;
            try
            {
                bool warmed = _producer.WarmParameter(address);
                completed = true;
                if (!warmed)
                {
                    parameterSlot = -1;
                    return false;
                }

                return _channel.TryBind(address, out parameterSlot);
            }
            finally
            {
                FinishUpdate(completed);
            }
        }

        /// <summary>Enqueues a latest-wins target for the parameter at <paramref name="address"/>. A gate hears both of its edges.</summary>
        /// <remarks>
        /// The change sounds after <see cref="FlushKeepSeconds"/>, and a crossfade of 5 ms replaces the queued audio. When
        /// <see cref="RendersOnAudioThread"/> is true, the audio thread can still have to play an earlier scheduled change of this
        /// parameter. A gate then waits for it, and a level sounds at once and again after it. Use
        /// <see cref="TryScheduleParameter"/> for a change on an exact frame.
        /// </remarks>
        public bool TrySetParameter(in DspParameterAddress address, float value)
        {
            DspLiveParameterChannel channel = PostingChannel;
            return channel != null && channel.TryWrite(address, value) && ReferenceEquals(Volatile.Read(ref _channel), channel);
        }

        /// <summary>Enqueues a latest-wins parameter target into a pre-bound slot with O(1) cost and zero allocations.</summary>
        public bool TrySetBoundParameter(int parameterSlot, float value)
        {
            DspLiveParameterChannel channel = PostingChannel;
            return channel != null && channel.TryWriteBound(parameterSlot, value) && ReferenceEquals(Volatile.Read(ref _channel), channel);
        }

        /// <summary>Schedules a sample-accurate parameter event on the underlying renderer timeline.</summary>
        /// <remarks>
        /// When <see cref="RendersOnAudioThread"/> is true, the sound goes on while your code runs. If the rest of the frame takes
        /// longer than <see cref="TargetLeadSeconds"/>, a change for <see cref="NextSchedulableFrame"/> sounds late.
        /// </remarks>
        public bool TryScheduleParameter(long frame, in DspParameterAddress address, float value)
        {
            if (!TryResume())
            {
                return false;
            }

            bool completed = false;
            bool scheduled = false;
            int revision = _deviceRevision;
            _busy = true;
            try
            {
                scheduled =
                    (_link.IsOpen ? _link.TrySchedule(_producer, frame, address, value) : _producer.TryScheduleParameter(frame, address, value)) && !_producer.Renderer.StopPending;
                completed = true;
            }
            finally
            {
                FinishUpdate(completed);
            }

            return scheduled && revision == _deviceRevision;
        }

        /// <summary>Sets the live output gain in [0, 1], smoothed on the audio output stage.</summary>
        public bool TrySetVolume(float volume)
        {
            if (!AudioMath.IsFinite(volume) || !_pump.TrySetVolume(ActiveSink, AudioMath.Clamp01(volume) * _listenerVolume))
            {
                return false;
            }

            _volume = AudioMath.Clamp01(volume);
            return true;
        }

        /// <summary>Sets the live stereo pan in [-1, 1], smoothed on the audio output stage.</summary>
        public bool TrySetPan(float pan)
        {
            if (!_pump.TrySetPan(ActiveSink, pan))
            {
                return false;
            }

            _pan = AudioMath.Clamp(pan, -1f, 1f);
            return true;
        }

        /// <summary>Primes the render-ahead ring buffer to target lead and begins live playback.</summary>
        public bool StartLive()
        {
            if (IsBusy)
            {
                return false;
            }

            bool playing = false;
            try
            {
                if (!TryResume())
                {
                    return false;
                }

                FollowListener();
                _ = PumpPrepared(starting: true);
                if (_resume && IsPrepared)
                {
                    BeginPlayback();
                }

                playing = IsPlaying;
                return playing;
            }
            finally
            {
                // Even a repeated start can fail while applying pending levels.
                _resume = false;
                if (!playing)
                {
                    Volatile.Write(ref _isPlaying, 0);
                }
            }
        }

        /// <summary>Stops live playback and clears queued audio without releasing prepared buffers.</summary>
        public void StopLive()
        {
            Volatile.Write(ref _isPlaying, 0);
            _sink.SuspendPlayback();
            _resume = false;
            _producer.Renderer.StopPending = true;
            _channel?.ClearPending();
            // A source can stop this voice while the pump still owns a block. Discard that block too.
            if (!_busy)
            {
                _busy = true;
                FinishUpdate(reload: true);
            }
        }

        /// <summary>
        /// Drains pending latest-wins parameter targets, flushes queued audio past <see cref="FlushKeepSeconds"/> when
        /// any parameter changed, and tops up the ring sink within the configured frame budget.
        /// </summary>
        public int Pump()
        {
            // A platform sink plays what it gets, so a stopped voice must not fill it.
            return TryResume() && (IsPlaying || Volatile.Read(ref _platformSink) == null) ? PumpPrepared(starting: false) : 0;
        }

        /// <summary>
        /// Fills <paramref name="data"/> from the lock-free ring sink without allocating, locking, or logging. Called
        /// by <c>OnAudioFilterRead</c> on the audio thread and directly by EditMode tests.
        /// </summary>
        public void ProcessBuffer(float[] data, int channels)
        {
            if (data == null || channels <= 0)
            {
                return;
            }

            int length = data.Length;
            if (length == 0 || (length % channels) != 0)
            {
                return;
            }

            if (Volatile.Read(ref _platformSink) != null)
            {
                Array.Clear(data, 0, length);
                return;
            }

            // A stop or reopen after the playing check must leave the next note for its own callback.
            int version = _sink.PlaybackVersion;
            if (Volatile.Read(ref _isPlaying) != Playing)
            {
                Array.Clear(data, 0, length);
                return;
            }

            _ = _sink.ReadBlock(data, length / channels, channels, version);
            if (_sink.PlaybackVersion != version)
            {
                Array.Clear(data, 0, length);
            }
        }

        /// <summary>Unity audio-thread callback; delegates directly to <see cref="ProcessBuffer"/>.</summary>
        internal void OnAudioFilterRead(float[] data, int channels)
        {
            ProcessBuffer(data, channels);
        }

        /// <summary>Re-prepares the voice when the host audio device rate or speaker mode changes.</summary>
        internal void OnAudioConfigurationChanged(bool deviceChanged)
        {
            // Stop the callback reading old audio even while a getter or setter holds the graph.
            _ = Interlocked.CompareExchange(ref _isPlaying, WaitingForDevice, Playing);
            _sink.SuspendPlayback();
            _layout.Invalidate();
            _deviceRevision = unchecked(_deviceRevision + 1);
            _deviceChanged = true;
            if (!_busy)
            {
                // A fresh notification is a retry request even if a graph read defers it.
                _retryLayout = false;
            }

            if (_channel?.IsDraining == true)
            {
                _channel.Interrupted = Interrupted();
            }
            else if (!IsBusy)
            {
                _ = Reload();
            }
        }

        internal void OnEnable()
        {
            AudioSettings.OnAudioConfigurationChanged += OnAudioConfigurationChanged;
            try
            {
                bool play = _playOnEnable && _graph != null;
                if (_hasRequest && (!IsPrepared || !_layout.MatchesDevice()))
                {
                    _resume = play;
                    OnAudioConfigurationChanged(deviceChanged: true);
                    return;
                }

                if (play && IsPrepared)
                {
                    _ = StartLive();
                }
                else if (play)
                {
                    _resume = true;
                    OnAudioConfigurationChanged(deviceChanged: true);
                }
            }
            finally
            {
                // A failed automatic start is not permission to play on a later notification.
                if (!IsBusy)
                {
                    _resume = false;
                }
            }
        }

        internal void OnDisable()
        {
            AudioSettings.OnAudioConfigurationChanged -= OnAudioConfigurationChanged;
            StopLive();
        }

        internal void OnDestroy()
        {
            AudioSettings.OnAudioConfigurationChanged -= OnAudioConfigurationChanged;
            try
            {
                StopLive();
            }
            finally
            {
                CloseOutput();
            }
        }

        internal void Update()
        {
            if (_deviceChanged && !_retryLayout && !IsBusy)
            {
                _ = Reload();
            }

            if (IsPlaying)
            {
                FollowListener();
                _ = Pump();
            }
        }

        private bool Interrupted()
        {
            // During priming the ring is already new. During playback even the same layout needs a fresh ring.
            return _producer.Renderer.StopPending || (_deviceChanged && (!_resume || NeedsNewLayout()));
        }

        private bool TryResume()
        {
            if (IsBusy)
            {
                return false;
            }

            // Retry on an explicit bind, schedule, pump or start without resuming a failed start.
            if (_retryLayout)
            {
                _resume = false;
                return Reload();
            }

            return TryFinishRewind() && (!_deviceChanged || Reload()) && IsPrepared;
        }

        private bool TryFinishRewind()
        {
            if (!_rewindPending && !_producer.Renderer.NeedsReset)
            {
                return true;
            }

            // Retry a delayed or interrupted reset before consuming any new posts.
            _busy = true;
            _retryThread = Environment.CurrentManagedThreadId;
            try
            {
                if (!_producer.Renderer.TryFinishReset())
                {
                    return false;
                }

                _rewindPending = false;
                return !_producer.Renderer.StopPending;
            }
            finally
            {
                _retryThread = 0;
                FinishUpdate(reload: false);
            }
        }

        private int PumpPrepared(bool starting)
        {
            bool completed = false;
            _busy = true;
            try
            {
                int pushed = PumpCore();
                completed = true;
                // A notification inside the first block can reload in FinishUpdate.
                if (starting && !_producer.Renderer.StopPending)
                {
                    _resume = true;
                }

                return pushed;
            }
            finally
            {
                FinishUpdate(completed);
            }
        }

        private int PumpCore()
        {
            if (_link.IsOpen)
            {
                if (!_link.HasFailed)
                {
                    _link.Pump(_producer, _channel);
                    return 0;
                }

                bool played = _link.HasPlayed;
                _link.Close();
                if (played)
                {
                    // The copy took each hit but did not render it, so go on with a new graph, as after a device change.
                    _deviceChanged = true;
                    return 0;
                }
            }

            int applied = _producer.DrainParameters(_channel);
            if (Interrupted())
            {
                return 0;
            }

            _pendingFlush = _pendingFlush || 0 < applied;
            if (_pendingFlush)
            {
                long beforeChunks = _pump.ChunksPushed;
                if (_pump.TryNotifyParameterChanged(_producer, ActiveSink))
                {
                    _pendingFlush = false;
                    long delta = _pump.ChunksPushed - beforeChunks;
                    return 0L < delta ? (int)delta : 0;
                }
            }

            return _pump.Pump(_producer, ActiveSink);
        }

        private void BeginPlayback()
        {
            _resume = false;
            Volatile.Write(ref _isPlaying, Playing);
            if (Volatile.Read(ref _platformSink) != null)
            {
                _link.Start(_producer);
                return;
            }

            FindAudioSource();
            if (_audioSource != null && !_audioSource.isPlaying && _audioSource.enabled && _audioSource.gameObject.activeInHierarchy)
            {
                _audioSource.Play();
                _startedAudioSource = true;
            }
        }

        private void ResetPlayback()
        {
            try
            {
                if (_startedAudioSource && _audioSource != null)
                {
                    _audioSource.Stop();
                }

                _startedAudioSource = false;
                _controls = null;
                _pendingFlush = false;
                ActiveSink.Stop();
                _link.Rewind();
                _pump.Reset();
                // A second stop can follow a graph edit that invalidated the old buffers.
                _rewindPending = _rewindPending || _producer.IsBusy;
                if (!_rewindPending)
                {
                    _producer.Reset();
                }
            }
            finally
            {
                // A baseline setter can post another hit before it returns or throws.
                _channel?.ClearPending();
                _producer.Renderer.StopPending = false;
            }
        }

        private void FinishUpdate(bool reload)
        {
            try
            {
                if (_producer.Renderer.StopPending)
                {
                    ResetPlayback();
                }
            }
            finally
            {
                _busy = false;
                if (_deviceChanged && _producer.Renderer.NeedsReset)
                {
                    // A setter interrupted the rewind. Wait for a request before trying it again.
                    _retryLayout = true;
                }
            }

            if (_deviceChanged)
            {
                if (reload && !_retryLayout && !IsBusy)
                {
                    _ = Reload();
                }
                else if (IsPlaying)
                {
                    // A callback threw. Silence stale audio until the pending layout can be applied.
                    _resume = true;
                    Volatile.Write(ref _isPlaying, 0);
                }
            }
        }

        private bool NeedsNewLayout()
        {
            if (!_deviceChanged)
            {
                return false;
            }

            _layout.Refresh();
            _deviceChanged = !IsPrepared || SampleRate != _layout.SampleRate || Channels != Math.Min(2, _layout.Channels);
            return _deviceChanged;
        }

        private bool Reload()
        {
            if (_graph == null && _preparedGraph == null)
            {
                _deviceChanged = false;
                return false;
            }

            // An interrupted rewind must wait for another request, even if a setter throws.
            _retryLayout = true;
            _resume = _resume || IsPlaying;
            return Prepare(_graph, _preparedGraph, 0, 0, _seed, _preparedTotalFrames, true, out _);
        }

        private bool TryRestoreControls()
        {
            using DspGraph.ControlScope controls = _producer.Renderer.EnterControls();
            foreach ((string path, int effect, string key, float value, bool isGate) in _controls)
            {
                if (_producer.Renderer.StopPending || !_preparedGraph.TryFindNode(path, out int node))
                {
                    continue;
                }

                bool readable;
                bool known;
                bool supported;
                DspParameterDescriptor descriptor;
                if (effect < 0 && _preparedGraph.TryGetSource(node, out DspSource source))
                {
                    readable = source.TryGetParameter(key, out _);
                    known = source.TryGetParameterDescriptor(key, out descriptor);
                    supported = readable || known || source.SupportsParameter(key);
                }
                else if (0 <= effect && _preparedGraph.TryGetChain(node, out DspChain chain))
                {
                    readable = chain.TryGetParameter(effect, key, out _);
                    known = chain.TryGetParameterDescriptor(effect, key, out descriptor);
                    supported = readable || known || chain.SupportsParameter(effect, key);
                }
                else
                {
                    continue;
                }

                // Never turn an old level into a trigger or a gate on an edited graph, or a gate into anything else.
                bool writes = isGate ? !readable && known && descriptor.IsGate : readable;
                bool hidden = !isGate && !readable && supported && !(known && descriptor.IsWriteOnly);
                DspParameterAddress address = new(path, key, effect < 0 ? null : effect);
                if (hidden || (writes && !_producer.TryApplyParameter(address, value)))
                {
                    return false;
                }

                if (writes)
                {
                    _link.Restore(_producer, address, value);
                }
            }

            return true;
        }

        private bool Prepare(DspGraphAsset asset, DspGraph graph, int sampleRate, int channels, ulong seed, long totalFrames, bool preserveOutput, out string error)
        {
            if (IsBusy || graph?.IsBusy == true)
            {
                error = DspGraph.BusyMessage;
                return false;
            }

            int revision = _deviceRevision;
            if (!TryFinishRewind())
            {
                error = DspRenderer.ResetMessage;
                return false;
            }

            // Check the caller's arguments before a notification can substitute the device layout.
            if (!preserveOutput && (totalFrames < 0L || (asset == null && (sampleRate <= 0 || channels < 1 || 2 < channels))))
            {
                StopLive();
                error = "Use a positive sample rate, one or two channels and a nonnegative frame count.";
                return false;
            }

            // Keep the previous bindings when a new graph has no usable output.
            int sink = -1;
            if (!preserveOutput && asset == null && (graph == null || (!graph.IsPrepared && !graph.TryFindUniqueSink(out sink))))
            {
                StopLive();
                error = OutputError(graph);
                return false;
            }

            _busy = true;
            Volatile.Write(ref _isPlaying, 0);
            bool ready = false;
            bool accepted = preserveOutput;
            bool stopped = false;
            try
            {
                /*
                    A source can change the audio settings in its factory, setup, reset or first render.
                    Combine notifications and limit retries if a callback keeps changing the device.
                */
                for (int attempt = 0; attempt < 3; ++attempt)
                {
                    // A reset before explicit preparation can also change the device.
                    if (accepted || (asset == null && revision != _deviceRevision))
                    {
                        _layout.Refresh();
                        sampleRate = _layout.SampleRate;
                        channels = Math.Min(2, _layout.Channels);
                        if (accepted)
                        {
                            _deviceChanged = false;
                        }
                    }

                    _retryThread = Environment.CurrentManagedThreadId;
                    if (preserveOutput && _channel != null && _producer.IsPrepared && _preparedGraph != null)
                    {
                        if (_controls == null && !_producer.Renderer.TryCaptureParameterChanges(out _controls))
                        {
                            error = "A live level is unavailable during the device change.";
                            return false;
                        }

                        if (asset == null && !_producer.Renderer.RestoreBaselines(appliedOnly: true))
                        {
                            error = "A live level refused its initial value during the device change.";
                            return false;
                        }

                        SnapshotBoundRoles();
                    }

                    DspModuleFlattenResult flatten = null;
                    if (asset != null && !asset.TryCreateGraph(out graph, out flatten))
                    {
                        if (accepted && NeedsNewLayout())
                        {
                            continue;
                        }

                        error = flatten != null && 0 < flatten.Problems.Count ? flatten.Problems[0] : "Failed to build DSP graph from asset.";
                        return false;
                    }

                    if (preserveOutput)
                    {
                        SnapshotBoundRoles();
                    }

                    if (!accepted)
                    {
                        _layout.Invalidate();
                    }

                    bool configured = Configure(graph, flatten, sampleRate, channels, seed, totalFrames, attempt == 0 ? sink : -1, out string layoutError);
                    if (!accepted)
                    {
                        if (!configured)
                        {
                            error = layoutError;
                            return false;
                        }

                        // Only valid requests can replace the graph. A shorter lead may still be needed on this device.
                        accepted = true;
                        if (revision == _deviceRevision)
                        {
                            _deviceChanged = false;
                        }

                        object owner = asset != null ? (object)asset : graph;
                        Volatile.Write(ref _channel, ReferenceEquals(_bindings.owner, owner) ? _bindings.channel : null);
                        _channel?.ClearPending();
                        _resume = false;
                        _controls = null;
                        _boundRoles = null;
                        _graph = asset;
                        _preparedGraph = graph;
                        _seed = seed;
                        _preparedTotalFrames = totalFrames;
                    }

                    _hasRequest = true;
                    bool prepared = configured && OpenOutput(graph, preserveOutput, out layoutError);
                    if (prepared && _controls != null)
                    {
                        if (TryRestoreControls())
                        {
                            _controls = null;
                        }
                        else
                        {
                            prepared = false;
                            layoutError = "A live level could not be restored after the device changed.";
                        }
                    }

                    if (prepared && _resume && !NeedsNewLayout())
                    {
                        _retryThread = 0;
                        _ = PumpCore();
                    }

                    if (_producer.Renderer.StopPending)
                    {
                        stopped = true;
                        ResetPlayback();
                    }

                    if (NeedsNewLayout())
                    {
                        continue;
                    }

                    // A getter or setter can edit the graph while warming bindings or priming.
                    ready = prepared && IsPrepared;
                    if (ready && _resume)
                    {
                        BeginPlayback();
                    }

                    error = prepared && !ready ? "The graph changed during preparation. Prepare it again." : layoutError;
                    return ready && (!preserveOutput || !stopped);
                }

                error = "The audio device changed repeatedly while preparing the live voice.";
                return false;
            }
            finally
            {
                if (!accepted)
                {
                    // Keep the last valid request, its bindings and output targets.
                    StopLive();
                    if (_hasRequest && revision != _deviceRevision && !IsPrepared)
                    {
                        _retryLayout = true;
                    }
                }
                else
                {
                    _retryLayout = !ready && (preserveOutput || revision != _deviceRevision);
                    if (!ready)
                    {
                        CloseOutput();
                        if (!preserveOutput)
                        {
                            _volume = 1f;
                            _pan = 0f;
                            _sink.ResetOutput();
                        }
                    }
                    _deviceChanged = false;
                }

                _retryThread = 0;
                // A reset after a failed factory may notify us again. Keep retries out of cleanup.
                FinishUpdate(reload: false);
            }
        }

        private void SnapshotBoundRoles()
        {
            if (_channel == null || !_producer.IsPrepared || _preparedGraph == null)
            {
                return;
            }

            // Capture the old graph's role for every slot, including keys a worker binds during asset creation.
            _boundRoles ??= new(_channel.BoundCount);
            for (int slot = _boundRoles.Count; slot < _channel.BoundCount; ++slot)
            {
                _boundRoles.Add(_channel.TryGetBoundSlot(slot, out DspParameterAddress address) ? InspectRole(slot, address) : null);
            }
        }

        private (bool isLevel, int gates)? InspectRole(int slot, in DspParameterAddress address)
        {
            DspRenderer renderer = _producer.Renderer;
            using DspGraph.ControlScope controls = renderer.EnterControls();
            try
            {
                (int node, int effect, string resolved, LiveParameterKind kind, _) = renderer.ResolveLiveTarget(slot, address, inspectOnly: true);
                return resolved == null ? null : (kind is not (LiveParameterKind.Hit or LiveParameterKind.Mixed), renderer.CountGates(node, effect, resolved));
            }
            finally
            {
                // Inspecting a new stage during a failed reload must not bind it to an old event.
                renderer.DiscardPreviews();
            }
        }

        private bool Configure(DspGraph graph, DspModuleFlattenResult flatten, int sampleRate, int channels, ulong seed, long totalFrames, int sink, out string error)
        {
            int inputNode;
            int outputNode;
            if (flatten != null)
            {
                inputNode = flatten.InputNode;
                outputNode = flatten.OutputNode;
                _layout.Refresh();
                sampleRate = _layout.SampleRate;
                channels = Math.Min(2, _layout.Channels);
            }
            else if (graph?.IsPrepared == true)
            {
                inputNode = graph.InputNode;
                outputNode = graph.OutputNode;
            }
            else if (0 <= sink || (graph != null && graph.TryFindUniqueSink(out sink)))
            {
                inputNode = graph.ReusableInput;
                outputNode = sink;
            }
            else
            {
                error = OutputError(graph);
                return false;
            }

            _pendingFlush = false;
            int chunkFrames = _chunkFrames;
            if (chunkFrames < LiveAudioPump.MinimumChunkFrames || LiveAudioPump.MaximumChunkFrames < chunkFrames)
            {
                chunkFrames = LiveAudioPump.DefaultChunkFrames;
            }

            // The nearest float to 10 ms is just below the double minimum.
            double targetLead = _targetLeadSeconds == (float)LiveAudioPump.MinimumLeadSeconds ? LiveAudioPump.MinimumLeadSeconds : _targetLeadSeconds;
            if (!AudioMath.IsFinite(targetLead) || targetLead < LiveAudioPump.MinimumLeadSeconds || LiveAudioPump.MaximumPreparedLeadSeconds < targetLead)
            {
                targetLead = LiveAudioPump.DefaultTargetLeadSeconds;
            }

            double flushKeep = _flushKeepSeconds;
            double maxFlushKeep = Math.Min(MaximumFlushKeepSeconds, targetLead * 0.5d);
            if (maxFlushKeep < LiveAudioPump.MinimumFlushKeepSeconds)
            {
                maxFlushKeep = LiveAudioPump.MinimumFlushKeepSeconds;
            }

            if (!AudioMath.IsFinite(flushKeep) || flushKeep < LiveAudioPump.MinimumFlushKeepSeconds || maxFlushKeep < flushKeep)
            {
                flushKeep = Math.Min(LiveAudioPump.DefaultFlushKeepSeconds, maxFlushKeep);
                if (flushKeep < LiveAudioPump.MinimumFlushKeepSeconds)
                {
                    flushKeep = LiveAudioPump.MinimumFlushKeepSeconds;
                }
            }

            double frameBudget = _frameBudgetMilliseconds;
            if (!AudioMath.IsFinite(frameBudget) || frameBudget <= 0d)
            {
                frameBudget = LiveAudioPump.DefaultFrameBudgetMilliseconds;
            }

            if (!LiveAudioSinks.HasFactory && !NativeLiveAudioRingSink.CanOpenVoice(sampleRate, channels, targetLead, chunkFrames))
            {
                error = "The lead time and render chunk exceed the live audio buffer. Choose a shorter lead or smaller chunk.";
                return false;
            }

            // Validate a replacement before the renderer discards the old graph's rewind state.
            if (_producer.IsPrepared && !graph.TryPrepareForRender(sampleRate, chunkFrames, channels, inputNode, outputNode, out error))
            {
                return false;
            }

            if (!_producer.TryPrepare(graph, inputNode, outputNode, sampleRate, chunkFrames, channels, seed, totalFrames, out error))
            {
                return false;
            }

            if (!_pump.TryPrepare(sampleRate, channels, chunkFrames, targetLead, frameBudget, flushKeep))
            {
                error = "Failed to prepare live audio pump for the requested layout.";
                return false;
            }

            return true;
        }

        private void FindAudioSource()
        {
            if (_audioSource == null)
            {
                _audioSource = GetComponent<AudioSource>();
            }
        }

        // A platform sink plays beside Unity's mixer, which would apply the listener's volume and pause.
        private void FollowListener()
        {
            if (Volatile.Read(ref _platformSink) == null)
            {
                return;
            }

            float volume = ReadListenerVolume();
            if (!volume.Equals(_listenerVolume) && _pump.TrySetVolume(ActiveSink, _volume * volume))
            {
                _listenerVolume = volume;
            }
        }

        private float ReadListenerVolume()
        {
            FindAudioSource();
            bool found = _audioSource != null;
            if (AudioListener.pause && !(found && _audioSource.ignoreListenerPause))
            {
                return 0f;
            }

            return found && _audioSource.ignoreListenerVolume ? 1f : AudioListener.volume;
        }

        private void CloseOutput()
        {
            ILiveAudioSink platformSink = Volatile.Read(ref _platformSink);
            Volatile.Write(ref _platformSink, null);
            _link.Close();
            _listenerVolume = 1f;
            if (platformSink != null)
            {
                platformSink.Stop();
                if (platformSink is IDisposable disposable)
                {
                    disposable.Dispose();
                }
            }

            _sink.Close();
        }

        private bool OpenOutput(DspGraph graph, bool preserveOutput, out string error)
        {
            CloseOutput();
            if (!preserveOutput)
            {
                _volume = 1f;
                _pan = 0f;
            }

            int clampedCapacity = Math.Max(DspLiveParameterChannel.MinimumCapacity, Math.Min(DspLiveParameterChannel.MaximumCapacity, _parameterCapacity));
            if (LiveAudioSinks.HasFactory)
            {
                if (!LiveAudioSinks.TryCreate(_pump.SampleRate, _pump.Channels, _pump.TargetLeadSeconds, out ILiveAudioSink platformSink))
                {
                    error = "Failed to open the platform live audio sink for the requested layout.";
                    return false;
                }

                Volatile.Write(ref _platformSink, platformSink);
                _listenerVolume = ReadListenerVolume();
                _ = _pump.TrySetVolume(platformSink, _volume * _listenerVolume);
                _ = _pump.TrySetPan(platformSink, _pan);
                if (_graph != null && _graph.HasOnlyPackageNodes)
                {
                    _ = _link.TryOpen(platformSink, graph, _seed, _preparedTotalFrames, clampedCapacity, _pump.TargetLeadSeconds);
                }
            }
            else if (!_sink.TryOpenVoice(_pump.SampleRate, _pump.Channels, _pump.TargetLeadSeconds, _pump.ChunkFrames, preserveOutput))
            {
                error = "The lead time and render chunk exceed the live audio buffer. Choose a shorter lead or smaller chunk.";
                return false;
            }

            if (_channel == null || _channel.Capacity != clampedCapacity)
            {
                _bindings = (_graph != null ? (object)_graph : graph, new DspLiveParameterChannel(clampedCapacity));
                Volatile.Write(ref _channel, _bindings.channel);
            }
            else
            {
                int boundCount = _channel.BoundCount;
                for (int slot = 0; slot < boundCount; ++slot)
                {
                    if (_channel.TryGetBoundSlot(slot, out DspParameterAddress address))
                    {
                        _ = _producer.WarmParameter(address);
                        // An asset edit can change a level to a trigger or a gate, or either of them to another role.
                        if (_boundRoles != null)
                        {
                            (bool isLevel, int gates)? role = InspectRole(slot, address);
                            if (!role.HasValue || _boundRoles.Count <= slot || _boundRoles[slot] != role)
                            {
                                _channel.DiscardPending(slot);
                            }
                        }
                    }
                }
            }

            _rewindPending = false;
            _boundRoles = null;
            _preparedGraph = graph;
            error = string.Empty;
            return true;
        }
    }
}
