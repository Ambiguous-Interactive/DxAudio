namespace WallstopStudios.DxAudio
{
    using System;
    using System.Threading;
    using UnityEngine;

    /// <summary>
    /// Native live synthesis voice that renders a <see cref="DspGraphAsset"/> ahead on the main thread through
    /// <see cref="LiveAudioPump"/> and streams lock-free PCM into Unity's <see cref="OnAudioFilterRead"/> callback
    /// (PLAN W2).
    /// </summary>
    /// <remarks>
    /// Reuses the W1 <see cref="LiveAudioPump"/> / <see cref="ILiveAudioSink"/> contract with
    /// <see cref="NativeLiveAudioRingSink"/> and a bounded, latest-wins <see cref="DspLiveParameterChannel"/>. Parameter
    /// updates flush queued audio past <see cref="FlushKeepSeconds"/> so runtime control reaches output within two
    /// 60 fps frames while keeping the audio callback allocation-free, lock-free, and log-free.
    /// </remarks>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(AudioSource))]
    [Icon("Packages/com.wallstop-studios.dxaudio/Editor/Icons/DxAudio.png")]
    [AddComponentMenu("Wallstop Studios/DxAudio/DSP Live Voice")]
    public sealed class DspLiveVoice : MonoBehaviour
    {
        /// <summary>Upper bound on the parameter flush keep window to preserve the two-frame control latency contract.</summary>
        public const double MaximumFlushKeepSeconds = 2.0d / 60.0d;

        /// <summary>Whether the voice has a prepared graph, producer, pump, and ring sink.</summary>
        public bool IsPrepared => _producer.IsPrepared && _pump.IsPrepared && _sink.IsOpen;

        /// <summary>Whether the voice is actively supplying rendered audio in <see cref="ProcessBuffer"/>.</summary>
        public bool IsPlaying => Volatile.Read(ref _isPlaying) != 0;

        /// <summary>Whether any source node in the prepared graph still reports active output.</summary>
        public bool HasActiveSources => _producer.HasActiveSources;

        /// <summary>Prepared output sample rate in hertz; zero until prepared.</summary>
        public int SampleRate => _sink.SampleRate;

        /// <summary>Prepared interleaved channel count (1 or 2); zero until prepared.</summary>
        public int Channels => _sink.Channels;

        /// <summary>Seconds of audio currently queued ahead of the audio callback, or negative when closed.</summary>
        public double BufferedSeconds => _sink.BufferedSeconds;

        /// <summary>Total audio callbacks that ran out of buffered frames and emitted silence.</summary>
        public int UnderrunCount => _sink.UnderrunCount;

        /// <summary>Total parameter flush-ahead updates issued since preparation or reset.</summary>
        public int FlushCount => _pump.FlushCount;

        /// <summary>Wall time spent in the last <see cref="Pump"/> call, in milliseconds.</summary>
        public double LastPumpMilliseconds => _pump.LastPumpMilliseconds;

        /// <summary>Peak wall time spent in any <see cref="Pump"/> call since preparation or reset, in milliseconds.</summary>
        public double PeakPumpMilliseconds => _pump.PeakPumpMilliseconds;

        /// <summary>Total parameter writes coalesced by the latest-wins channel.</summary>
        public int CoalescedParameterCount => _channel != null ? _channel.CoalescedCount : 0;

        /// <summary>Total parameter writes dropped because the bounded channel was full.</summary>
        public int DroppedParameterCount => _channel != null ? _channel.DroppedCount : 0;

        /// <summary>Keep window on a parameter flush, in seconds.</summary>
        public double FlushKeepSeconds => _pump.FlushKeepSeconds;

        /// <summary>Target render-ahead lead in seconds.</summary>
        public double TargetLeadSeconds => _pump.TargetLeadSeconds;

        /// <summary>Graph asset prepared when the voice starts automatically or reloads on audio configuration changes.</summary>
        public DspGraphAsset GraphAsset => _graph;

        private bool IsBusy => _busy || _producer.IsBusy;
        private bool CanPost => IsPrepared && _channel != null && (_retryThread == 0 || _retryThread != Environment.CurrentManagedThreadId);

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
        [Tooltip("Maximum main-thread render budget per Update pump, in milliseconds.")]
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
        private DspLiveParameterChannel _channel;
        private DspGraph _preparedGraph;
        private AudioSource _audioSource;
        private long _preparedTotalFrames = long.MaxValue;
        private int _isPlaying;
        private bool _pendingFlush;
        private bool _startedAudioSource;
        private bool _busy;
        private bool _resume;
        private bool _rewindPending;
        private bool _reloadPending;

        // Ignore stale hits from the restore callback while workers continue posting.
        private int _retryThread;

        /// <summary>Prepares the live voice from a <see cref="DspGraphAsset"/> using the current device layout.</summary>
        public bool TryPrepare(DspGraphAsset asset, ulong seed, long totalFrames = long.MaxValue)
        {
            return TryPrepare(asset, seed, totalFrames, out _);
        }

        /// <summary>Prepares the live voice from <paramref name="asset"/> and names any refusal reason in <paramref name="error"/>.</summary>
        public bool TryPrepare(DspGraphAsset asset, ulong seed, long totalFrames, out string error)
        {
            if (IsBusy || !TryFinishRewind())
            {
                error = IsBusy ? DspGraph.BusyMessage : DspRenderer.ResetMessage;
                return false;
            }

            if (asset == null)
            {
                StopLive();
                error = "Graph asset must not be null.";
                return false;
            }

            if (!asset.TryCreateGraph(out DspGraph built, out DspModuleFlattenResult flatten))
            {
                StopLive();
                error = flatten != null && 0 < flatten.Problems.Count ? flatten.Problems[0] : "Failed to build DSP graph from asset.";
                return false;
            }

            bool preserveBindings = _graph != null && _graph == asset;
            _layout.Refresh();
            int sampleRate = _layout.SampleRate;
            int channels = _layout.Channels < 2 ? 1 : 2;
            _graph = asset;
            _seed = seed;
            return TryPrepareGraphCore(built, flatten.InputNode, flatten.OutputNode, sampleRate, channels, seed, totalFrames, preserveBindings, out error);
        }

        /// <summary>
        /// Prepares the live voice directly from a pre-built <see cref="DspGraph"/> with an explicit layout, useful for
        /// deterministic EditMode tests and runtime-constructed graphs.
        /// </summary>
        public bool TryPrepare(DspGraph graph, int sampleRate, int channels, ulong seed, long totalFrames, out string error)
        {
            if (IsBusy || graph?.IsBusy == true || !TryFinishRewind())
            {
                error = IsBusy || graph?.IsBusy == true ? DspGraph.BusyMessage : DspRenderer.ResetMessage;
                return false;
            }

            if (graph == null)
            {
                StopLive();
                error = "Graph must not be null.";
                return false;
            }

            int inputNode;
            int outputNode;
            if (graph.IsPrepared)
            {
                inputNode = graph.InputNode;
                outputNode = graph.OutputNode;
            }
            else if (graph.TryFindUniqueSink(out int sink))
            {
                inputNode = -1;
                outputNode = sink;
            }
            else
            {
                StopLive();
                error = "Graph is not prepared and has no unique output node.";
                return false;
            }

            bool preserveBindings = _graph == null && ReferenceEquals(graph, _preparedGraph);
            _graph = null;
            _seed = seed;
            return TryPrepareGraphCore(graph, inputNode, outputNode, sampleRate, channels, seed, totalFrames, preserveBindings, out error);
        }

        /// <summary>
        /// Binds <paramref name="nodePath"/> and <paramref name="parameterKey"/> to a fixed slot and warms its baseline
        /// so subsequent calls to <see cref="TrySetParameter(int, float)"/> allocate zero bytes.
        /// </summary>
        public bool TryBindParameter(string nodePath, string parameterKey, out int parameterSlot)
        {
            if (!TryResume() || _channel == null)
            {
                parameterSlot = -1;
                return false;
            }

            // Reading a baseline can call a getter that stops playback.
            _busy = true;
            try
            {
                if (!_producer.WarmParameter(nodePath, parameterKey))
                {
                    parameterSlot = -1;
                    return false;
                }

                return _channel.TryBind(nodePath, parameterKey, out parameterSlot);
            }
            finally
            {
                FinishUpdate();
            }
        }

        /// <summary>Enqueues a latest-wins parameter target by node path and parameter key.</summary>
        public bool TrySetParameter(string nodePath, string parameterKey, float value)
        {
            if (!CanPost)
            {
                return false;
            }

            return _channel.TryWrite(nodePath, parameterKey, value);
        }

        /// <summary>Enqueues a latest-wins parameter target into a pre-bound slot with O(1) cost and zero allocations.</summary>
        public bool TrySetParameter(int parameterSlot, float value)
        {
            if (!CanPost)
            {
                return false;
            }

            return _channel.TryWrite(parameterSlot, value);
        }

        /// <summary>Schedules a sample-accurate parameter event on the underlying renderer timeline.</summary>
        public bool TryScheduleParameter(long frame, string nodePath, string parameterKey, float value)
        {
            if (!TryResume())
            {
                return false;
            }

            _busy = true;
            try
            {
                return _producer.TryScheduleParameter(frame, nodePath, parameterKey, value);
            }
            finally
            {
                FinishUpdate();
            }
        }

        /// <summary>Sets the live output gain in [0, 1], smoothed on the audio thread.</summary>
        public bool TrySetVolume(float volume)
        {
            return _pump.TrySetVolume(_sink, volume);
        }

        /// <summary>Sets the live stereo pan in [-1, 1], smoothed on the audio thread.</summary>
        public bool TrySetPan(float pan)
        {
            return _pump.TrySetPan(_sink, pan);
        }

        /// <summary>Primes the render-ahead ring buffer to target lead and begins live playback.</summary>
        public bool StartLive()
        {
            if (!TryResume())
            {
                return false;
            }

            _resume = true;
            _ = Pump();
            if (_resume && IsPrepared)
            {
                BeginPlayback();
            }

            return IsPlaying;
        }

        /// <summary>Stops live playback and clears queued audio without releasing prepared buffers.</summary>
        public void StopLive()
        {
            Volatile.Write(ref _isPlaying, 0);
            _resume = false;
            _producer.Renderer.StopPending = true;
            _channel?.ClearPending();
            // A source can stop this voice while the pump still owns a block. Discard that block too.
            if (!_busy)
            {
                _busy = true;
                FinishUpdate();
            }
        }

        /// <summary>
        /// Drains pending latest-wins parameter targets, flushes queued audio past <see cref="FlushKeepSeconds"/> when
        /// any parameter changed, and tops up the ring sink within the configured frame budget.
        /// </summary>
        public int Pump()
        {
            if (!TryResume())
            {
                return 0;
            }

            _busy = true;
            try
            {
                return PumpCore();
            }
            finally
            {
                FinishUpdate();
            }
        }

        /// <summary>
        /// Fills <paramref name="data"/> from the lock-free ring sink without allocating, locking, or logging. Called
        /// by <see cref="OnAudioFilterRead"/> on the audio thread and directly by EditMode tests.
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

            // A stop or reopen after the playing check must leave the next note for its own callback.
            int version = _sink.PlaybackVersion;
            if (Volatile.Read(ref _isPlaying) == 0)
            {
                Array.Clear(data, 0, length);
                return;
            }

            _ = _sink.ReadBlock(data, length / channels, channels, version);
        }

        /// <summary>Unity audio-thread callback; delegates directly to <see cref="ProcessBuffer"/>.</summary>
        internal void OnAudioFilterRead(float[] data, int channels)
        {
            ProcessBuffer(data, channels);
        }

        /// <summary>Re-prepares the voice when the host audio device rate or speaker mode changes.</summary>
        internal void OnAudioConfigurationChanged(bool deviceChanged)
        {
            _layout.Invalidate();
            _reloadPending = true;
            if (TryResume() && IsPlaying)
            {
                _ = StartLive();
            }
        }

        internal void OnEnable()
        {
            AudioSettings.OnAudioConfigurationChanged += OnAudioConfigurationChanged;
            if (IsPrepared && !_layout.MatchesDevice())
            {
                OnAudioConfigurationChanged(deviceChanged: true);
            }

            if (_playOnEnable && _graph != null)
            {
                if (IsPrepared || TryPrepare(_graph, _seed, _preparedTotalFrames, out _))
                {
                    _ = StartLive();
                }
            }
        }

        internal void OnDisable()
        {
            AudioSettings.OnAudioConfigurationChanged -= OnAudioConfigurationChanged;
            StopLive();
        }

        private void Update()
        {
            if (IsPlaying)
            {
                _ = Pump();
            }
        }

        private bool TryPrepareDevice()
        {
            bool wasPlaying = IsPlaying;
            _layout.Refresh();
            int channels = _layout.Channels < 2 ? 1 : 2;
            _retryThread = Environment.CurrentManagedThreadId;
            try
            {
                bool prepared =
                    _graph != null
                        ? TryPrepare(_graph, _seed, _preparedTotalFrames, out _)
                        : _preparedGraph != null && TryPrepare(_preparedGraph, _layout.SampleRate, channels, _seed, _preparedTotalFrames, out _);
                _layout.Refresh();
                _reloadPending = !prepared || SampleRate != _layout.SampleRate || Channels != Math.Min(2, _layout.Channels);
                if (wasPlaying && !_rewindPending && !_reloadPending)
                {
                    Volatile.Write(ref _isPlaying, 1);
                }

                return !_rewindPending && !_reloadPending;
            }
            finally
            {
                _retryThread = 0;
            }
        }

        private bool TryResume()
        {
            return !IsBusy && TryFinishRewind() && (!_reloadPending || TryPrepareDevice()) && IsPrepared;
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
                FinishUpdate();
            }
        }

        private int PumpCore()
        {
            int applied = _producer.DrainParameters(_channel);
            if (_producer.Renderer.StopPending)
            {
                return 0;
            }

            if (0 < applied)
            {
                _pendingFlush = true;
            }

            if (_pendingFlush)
            {
                long beforeChunks = _pump.ChunksPushed;
                if (_pump.TryNotifyParameterChanged(_producer, _sink))
                {
                    _pendingFlush = false;
                    long delta = _pump.ChunksPushed - beforeChunks;
                    return 0L < delta ? (int)delta : 0;
                }
            }

            return _pump.Pump(_producer, _sink);
        }

        private void BeginPlayback()
        {
            _resume = false;
            Volatile.Write(ref _isPlaying, 1);
            if (_audioSource == null)
            {
                _audioSource = GetComponent<AudioSource>();
            }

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
                _pendingFlush = false;
                _sink.Stop();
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

        private void FinishUpdate()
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
            }
        }

        private bool TryPrepareGraphCore(
            DspGraph graph,
            int inputNode,
            int outputNode,
            int sampleRate,
            int channels,
            ulong seed,
            long totalFrames,
            bool preserveBindings,
            out string error
        )
        {
            Volatile.Write(ref _isPlaying, 0);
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

            _reloadPending = _retryThread != 0;
            if (!_producer.TryPrepare(graph, inputNode, outputNode, sampleRate, chunkFrames, channels, seed, totalFrames, out error))
            {
                _sink.Close();
                return false;
            }

            if (!_pump.TryPrepare(sampleRate, channels, chunkFrames, targetLead, frameBudget, flushKeep))
            {
                _sink.Close();
                error = "Failed to prepare live audio pump for the requested layout.";
                return false;
            }

            if (!_sink.TryOpenVoice(sampleRate, channels, targetLead, chunkFrames))
            {
                error = "The lead time and render chunk exceed the live audio buffer. Choose a shorter lead or smaller chunk.";
                return false;
            }

            int clampedCapacity = Math.Max(DspLiveParameterChannel.MinimumCapacity, Math.Min(DspLiveParameterChannel.MaximumCapacity, _parameterCapacity));
            if (_channel == null || !preserveBindings || _channel.Capacity != clampedCapacity)
            {
                _channel = new DspLiveParameterChannel(clampedCapacity);
            }
            else
            {
                if (_retryThread == 0)
                {
                    _channel.ClearPending();
                }

                int boundCount = _channel.BoundCount;
                for (int slot = 0; slot < boundCount; ++slot)
                {
                    if (_channel.TryGetBoundSlot(slot, out string boundPath, out string boundKey))
                    {
                        int previous = _retryThread;
                        _retryThread = Environment.CurrentManagedThreadId;
                        try
                        {
                            _ = _producer.WarmParameter(boundPath, boundKey);
                        }
                        finally
                        {
                            _retryThread = previous;
                        }
                    }
                }
            }

            _preparedGraph = graph;
            _preparedTotalFrames = totalFrames;
            error = string.Empty;
            return true;
        }
    }
}
