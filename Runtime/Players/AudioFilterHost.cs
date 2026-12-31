namespace WallstopStudios.DxAudio
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using UnityEngine;

    /// <summary>Runs a prepared chain on every block Unity hands this object's source.</summary>
    /// <remarks>
    /// Unity calls <c>OnAudioFilterRead</c> on the audio thread for each source on this object, and
    /// <see cref="ProcessBuffer" /> is that same path, so a test can drive a synthetic block with no audio device.
    ///
    /// A chain keeps delay lines and envelopes, so it belongs to the voice that plays. Every chain asset this host has
    /// met stays prepared for each block shape up to the output layout, because a filter block can arrive narrower than
    /// the device. A voice reads an asset once: it keeps the effect settings it built the first time it met that asset.
    /// A graph follows the same rule and runs its branches side by side, so it comes after the chain and before the bus.
    /// A play chain inserts one play's extra effects between the chain and the graph.
    ///
    /// The bus runs after the voice's chain and graph, on each voice separately. Unity gives a script no way to sum one
    /// source into another, so every bus effect in this package acts on one voice at a time and never on the mixed
    /// output: two voices that each fit under a ceiling can still sum above it. A ceiling over the sum belongs to
    /// <see cref="AudioMixBus" />, which runs on the object that carries the listener.
    /// </remarks>
    [DisallowMultipleComponent]
    [Icon("Packages/com.wallstop-studios.dxaudio/Editor/Icons/DxAudio.png")]
    [AddComponentMenu("Wallstop Studios/DxAudio/Audio Filter Host")]
    public sealed class AudioFilterHost : MonoBehaviour
    {
        /// <summary>The chain this host runs, or null when it passes the block through.</summary>
        /// <remarks>
        /// Assigning starts a new play. The chain and the bus are cleared at the next block that runs them, never here:
        /// the audio thread may be inside a block that is still playing, and a swap must not spend another chain's
        /// clear. The graph is assigned separately, so a game that drives a host itself sets both on every play. A change
        /// made with <see cref="TrySetChainParameter(string, float)" /> returns to the authored value on assignment.
        /// </remarks>
        public DspChainAsset Chain
        {
            get => _chain;
            set => SelectChain(value);
        }

        /// <summary>A chain run after <see cref="Chain" /> and before <see cref="Graph" /> for one play, or null.</summary>
        /// <remarks>
        /// It adds an effect, such as a muffle or a radio band, to one play without editing the cue's chain or the bus that
        /// every voice shares. Assigning starts a new play of it: like <see cref="Chain" />, it is cleared at its next
        /// block, never here, but the bus keeps its history. A player sets it on every play, to the chain an
        /// <see cref="SfxDspOverrideMode.AppendAfterCue" /> play option names, or to none.
        /// </remarks>
        public DspChainAsset PlayChain
        {
            get => _playChain;
            set => SelectPlayChain(value);
        }

        /// <summary>The chain run after <see cref="Chain" />, <see cref="PlayChain" />, and <see cref="Graph" />, or null.</summary>
        public DspChainAsset BusChain
        {
            get => _busChain;
            set => SelectBus(value);
        }

        /// <summary>The graph run after <see cref="Chain" /> and <see cref="PlayChain" />, and before <see cref="BusChain" />, or null.</summary>
        /// <remarks>
        /// A graph runs its branches side by side, so it is the one stage that can follow two paths and sum them. A cue
        /// or track names it, and a player sets it on every play, so a reused voice never inherits the last play's
        /// graph. Assigning clears this graph at its next block, never here.
        /// </remarks>
        public DspGraphAsset Graph
        {
            get => _graph;
            set => SelectGraph(value);
        }

        /// <summary>The chain running now, for a test or an inspector reading a stage. Null is a pass-through.</summary>
        /// <remarks>
        /// This is the chain for one block shape. To change a parameter, call
        /// <see cref="TrySetChainParameter(string, float)" />, which reaches every shape and ends with the play.
        /// </remarks>
        public DspChain LiveChain
        {
            get
            {
                DspChainSlot running = Volatile.Read(ref _running);
                return running != null ? running.For(ReadingChannels) : null;
            }
        }

        /// <summary>The per-play insert chain running now, for a test or an inspector reading a stage. Null is a pass-through.</summary>
        public DspChain LivePlayChain
        {
            get
            {
                DspChainSlot playChain = Volatile.Read(ref _runningPlayChain);
                return playChain != null ? playChain.For(ReadingChannels) : null;
            }
        }

        /// <summary>The graph running now. Null is a pass-through.</summary>
        public DspGraph LiveGraph
        {
            get
            {
                DspGraphSlot graph = Volatile.Read(ref _runningGraph);
                return graph != null ? graph.For(ReadingChannels) : null;
            }
        }

        /// <summary>The bus running now. Null is a pass-through.</summary>
        public DspChain LiveBusChain
        {
            get
            {
                DspChainSlot bus = Volatile.Read(ref _bus);
                return bus != null ? bus.For(ReadingChannels) : null;
            }
        }

        /// <summary>The delay the running stages add together, in samples.</summary>
        public int LatencySamples
        {
            get
            {
                int latency = 0;
                DspChain running = LiveChain;
                if (running != null)
                {
                    latency += running.LatencySamples;
                }

                DspChain playChain = LivePlayChain;
                if (playChain != null)
                {
                    latency += playChain.LatencySamples;
                }

                DspGraph graph = LiveGraph;
                if (graph != null)
                {
                    latency += graph.LatencySamples;
                }

                DspChain bus = LiveBusChain;
                if (bus != null)
                {
                    latency += bus.LatencySamples;
                }

                return latency;
            }
        }

        /// <summary>How far the running chains hold the signal down now, in decibels; zero is untouched.</summary>
        public float GainReductionDecibels
        {
            get
            {
                DspChain running = LiveChain;
                DspChain playChain = LivePlayChain;
                DspChain bus = LiveBusChain;
                float held = running != null ? running.GainReductionDecibels : 0f;
                if (playChain != null)
                {
                    held += playChain.GainReductionDecibels;
                }

                if (bus != null)
                {
                    held += bus.GainReductionDecibels;
                }

                return held;
            }
        }

        /// <summary>The output channel count this host prepares for; every narrower block also runs.</summary>
        public int ChannelCount => _layout.Channels;

        /// <summary>How many blocks no prepared chain or graph ran. A diagnostic; zero is healthy.</summary>
        public int SkippedBlocks => _skippedBlocks;

        /// <summary>Whether the source on this object reports playback now, so a live reading belongs to it.</summary>
        public bool IsSounding
        {
            get
            {
                AudioSource source = Source;
                return source != null && source.isPlaying;
            }
        }

        internal int ConfigurationVersion => _layout.Version;

        /// <summary>Whether this object went inactive since the player last cleared this. Unity stops the source of such an object, and does not start it again.</summary>
        internal bool WentInactive { get; set; }

        /// <summary>The cue low-pass cutoff the latest play set, in hertz. Zero leaves the sound open.</summary>
        internal float CueLowPassHertz => _cueLowPassHertz;

        private AudioSource Source
        {
            get
            {
                if (_source == null)
                {
                    _source = GetComponent<AudioSource>();
                }

                return _source;
            }
        }

        /// <summary>The block shape a reading describes: the last block run, or the output layout before any block.</summary>
        private int ReadingChannels => 0 < _liveChannels ? _liveChannels : _layout.Channels;

        [SerializeField]
        [Tooltip("The chain this host runs on its source, when a game drives the host itself. A player sets this per play.")]
        private DspChainAsset _chain;

        [SerializeField]
        [Tooltip("A chain this host runs after its own and before its graph, for one play. A game that drives the host itself sets it.")]
        private DspChainAsset _playChain;

        [SerializeField]
        [Tooltip("A chain this host runs after its own, on one voice at a time, so a player's bus reaches every voice.")]
        private DspChainAsset _busChain;

        [SerializeField]
        [Tooltip("A graph this host runs after its own chain. Its branches run in parallel, and it runs on one voice at a time.")]
        private DspGraphAsset _graph;

        private readonly AudioLayout _layout = new();
        private readonly List<DspChainSlot> _chainSlots = new();
        private readonly List<DspChainSlot> _playChainSlots = new();
        private readonly List<DspChainSlot> _busSlots = new();
        private readonly List<DspGraphSlot> _graphSlots = new();
        private DspChainSlot _warmedBus;
        private DspChainSlot _rebuildingChain;
        private DspChainSlot _rebuildingPlayChain;
        private DspChainSlot _rebuildingBus;
        private DspGraphSlot _rebuildingGraph;
        private DspChainSlot _carryChain;
        private DspChainSlot _carryPlayChain;
        private DspChainSlot _carryBus;
        private DspGraphSlot _carryGraph;
        private DspVoicePool _pool;
        private bool _externalChain;
        private bool _externalPlayChain;
        private bool _externalGraph;
        private AudioLayout.Selection<DspChainAsset> _chooseChain;
        private AudioLayout.Selection<DspChainAsset> _choosePlayChain;
        private AudioLayout.Selection<DspGraphAsset> _chooseGraph;
        private AudioLayout.Selection<DspChainAsset> _chooseBus;

        // Written on the main thread, read on the audio thread via lock-free acquire/exchange.
        private DspChainSlot _running;
        private DspChainSlot _runningPlayChain;
        private DspChainSlot _bus;
        private DspGraphSlot _runningGraph;
        private SfxLowPass _cueLowPass;
        private int _restart;
        private int _lastRestart;
        private float _cueLowPassHertz;
        private AudioSource _source;
        private int _liveChannels;
        private int _skippedBlocks;

        internal static void ApplyBus(AudioFilterHost[] hosts, ref DspChainAsset requested, ref bool pending)
        {
            // An effect factory can replace this bus or trigger a device refresh. Bound each separately.
            int replacements = 0;
            int refreshes = 0;
            while (replacements < 2 && refreshes < 4)
            {
                DspChainAsset bus = requested;
                foreach (AudioFilterHost host in hosts)
                {
                    if (host != null)
                    {
                        int configuration = host.ConfigurationVersion;
                        try
                        {
                            DspChainSlot warmed = host.SlotFor(bus, host._busSlots);
                            host._warmedBus = configuration == host.ConfigurationVersion ? warmed : null;
                        }
                        catch
                        {
                            if (ReferenceEquals(bus, requested))
                            {
                                RestoreBus(hosts, ref requested, ref pending);
                            }
                            throw;
                        }
                    }
                    if (!ReferenceEquals(bus, requested))
                    {
                        break;
                    }
                }
                if (!ReferenceEquals(bus, requested))
                {
                    ++replacements;
                    continue;
                }

                // A factory can destroy the asset after one or more voices finished warming it.
                bool clear = bus == null;
                if (clear)
                {
                    requested = null;
                }
                else if (!IsBusReady(hosts))
                {
                    ++refreshes;
                    continue;
                }
                foreach (AudioFilterHost host in hosts)
                {
                    if (host != null)
                    {
                        host.SetBus(clear ? null : host._warmedBus);
                    }
                }
                pending = false;
                return;
            }
        }

        // A failed track can leave only some voices built. New voices still need the old bus.
        private static void RestoreBus(AudioFilterHost[] hosts, ref DspChainAsset requested, ref bool pending)
        {
            requested = null;
            bool missing = false;
            bool destroyed = false;
            foreach (AudioFilterHost host in hosts)
            {
                if (host == null)
                {
                    continue;
                }
                if (host.BusChain == null)
                {
                    missing = true;
                    if (Volatile.Read(ref host._bus) != null)
                    {
                        destroyed = true;
                    }
                }
                else
                {
                    requested = host.BusChain;
                }
            }
            pending = destroyed || (missing && requested != null);
        }

        // A later factory may have reset an earlier host when the audio device changed.
        private static bool IsBusReady(AudioFilterHost[] hosts)
        {
            foreach (AudioFilterHost host in hosts)
            {
                if (host != null && host._warmedBus == null)
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>Prepares <paramref name="asset" />'s chain for this voice now, so the first play of it allocates nothing.</summary>
        public void Warm(DspChainAsset asset)
        {
            SelectChain(asset, warm: true);
        }

        /// <summary>Prepares <paramref name="asset" />'s graph for this voice now, so the first play of it allocates nothing.</summary>
        public void Warm(DspGraphAsset asset)
        {
            SelectGraph(asset, warm: true);
        }

        /// <summary>Sets <paramref name="parameterKey" /> on every effect of the running <see cref="Chain" /> that accepts it.</summary>
        /// <remarks>
        /// Every prepared block shape takes the value, so a narrower block sounds the same. The change lasts until the stage
        /// is next assigned, which a player does on every play, and then the authored value comes back. A change of audio
        /// configuration, such as a new device, rebuilds the stage from its asset and carries the live change into every
        /// new shape while keeping the authored value for the next assignment. Main thread only.
        /// </remarks>
        /// <returns><see langword="false" /> when no chain runs, no effect accepts the key, or the value is not finite.</returns>
        public bool TrySetChainParameter(string parameterKey, float value)
        {
            DspChainSlot running = Volatile.Read(ref _running);
            return running != null && running.TrySetParameter(parameterKey, value);
        }

        /// <summary>Sets <paramref name="parameterKey" /> on the effect at <paramref name="effectIndex" /> of the running <see cref="Chain" />.</summary>
        /// <remarks>Works as <see cref="TrySetChainParameter(string, float)" /> does, on one effect.</remarks>
        public bool TrySetChainParameter(int effectIndex, string parameterKey, float value)
        {
            DspChainSlot running = Volatile.Read(ref _running);
            return running != null && running.TrySetParameter(effectIndex, parameterKey, value);
        }

        /// <summary>Sets <paramref name="parameterKey" /> on every effect of the running <see cref="PlayChain" /> that accepts it.</summary>
        /// <remarks>Works as <see cref="TrySetChainParameter(string, float)" /> does, on the play chain.</remarks>
        public bool TrySetPlayChainParameter(string parameterKey, float value)
        {
            DspChainSlot playChain = Volatile.Read(ref _runningPlayChain);
            return playChain != null && playChain.TrySetParameter(parameterKey, value);
        }

        /// <summary>Sets <paramref name="parameterKey" /> on the effect at <paramref name="effectIndex" /> of the running <see cref="PlayChain" />.</summary>
        /// <remarks>Works as <see cref="TrySetChainParameter(string, float)" /> does, on one effect of the play chain.</remarks>
        public bool TrySetPlayChainParameter(int effectIndex, string parameterKey, float value)
        {
            DspChainSlot playChain = Volatile.Read(ref _runningPlayChain);
            return playChain != null && playChain.TrySetParameter(effectIndex, parameterKey, value);
        }

        /// <summary>Sets <paramref name="parameterKey" /> on every effect of this voice's running <see cref="BusChain" /> that accepts it.</summary>
        /// <remarks>
        /// Works as <see cref="TrySetChainParameter(string, float)" /> does, except that a player assigns the bus once rather
        /// than on every play, so the change lasts until <see cref="BusChain" /> is assigned again.
        /// </remarks>
        public bool TrySetBusParameter(string parameterKey, float value)
        {
            DspChainSlot bus = Volatile.Read(ref _bus);
            return bus != null && bus.TrySetParameter(parameterKey, value);
        }

        /// <summary>Sets <paramref name="parameterKey" /> on the effect at <paramref name="effectIndex" /> of this voice's running <see cref="BusChain" />.</summary>
        /// <remarks>Works as <see cref="TrySetBusParameter(string, float)" /> does, on one effect.</remarks>
        public bool TrySetBusParameter(int effectIndex, string parameterKey, float value)
        {
            DspChainSlot bus = Volatile.Read(ref _bus);
            return bus != null && bus.TrySetParameter(effectIndex, parameterKey, value);
        }

        /// <summary>Sets the parameter at <paramref name="address" /> in the running <see cref="Graph" />.</summary>
        /// <remarks>
        /// In a chain, an address with no effect sets every effect that accepts the key. An address from text such as
        /// <c>1.gain</c> makes a string in each call; one from an index does not. Works as
        /// <see cref="TrySetChainParameter(string, float)" /> does otherwise.
        /// </remarks>
        public bool TrySetGraphParameter(in DspParameterAddress address, float value)
        {
            DspGraphSlot graph = Volatile.Read(ref _runningGraph);
            return graph != null && graph.TrySetParameter(address, value);
        }

        /// <summary>Runs <paramref name="buffer" /> through the chains in order, in place.</summary>
        /// <remarks>
        /// This is the entry point a test drives: it is what <c>OnAudioFilterRead</c> calls. A block no prepared
        /// chain matches passes through and counts in <see cref="SkippedBlocks" />, the same rule an effect keeps for a
        /// block of another shape.
        /// </remarks>
        public void ProcessBuffer(float[] buffer, int channels)
        {
            // Take one decision for every stage. A signal during Reset belongs to the following block.
            int requested = Volatile.Read(ref _restart);
            if (buffer == null)
            {
                return;
            }

#if UNITY_EDITOR
            using MixMonitorPerformanceCapture.DspScope measurement = MixMonitorPerformanceCapture.MeasureDsp();
#endif
            SfxLowPass lowPass = Volatile.Read(ref _cueLowPass);
            bool restart = requested != _lastRestart;
            if (restart)
            {
                _lastRestart = requested;
                lowPass?.ForgetHistory();
            }
            lowPass?.Process(buffer, channels);

            DspChainSlot runningSlot = DspPoolSlot.Acquire(ref _running, out bool chainContended);
            DspChainSlot playChainSlot = null;
            DspGraphSlot graphSlot = null;
            DspChainSlot busSlot = null;
            try
            {
                playChainSlot = DspPoolSlot.Acquire(ref _runningPlayChain, out bool playChainContended);
                graphSlot = DspPoolSlot.Acquire(ref _runningGraph, out bool graphContended);
                busSlot = DspPoolSlot.Acquire(ref _bus, out bool busContended);
                bool skipped = chainContended || playChainContended || graphContended || busContended;

                DspChain running = runningSlot != null ? runningSlot.For(channels) : null;
                DspChain playChain = playChainSlot != null ? playChainSlot.For(channels) : null;
                DspGraph graph = graphSlot != null ? graphSlot.For(channels) : null;
                if (graph != null && !graph.IsPrepared)
                {
                    /*
                        A graph its asset cannot build or prepare runs nothing. Dropping it here makes a block that no stage
                        shaped count as skipped, rather than passing through invisibly.
                    */
                    graph = null;
                }

                DspChain bus = busSlot != null ? busSlot.For(channels) : null;
                if (running == null && playChain == null && graph == null && bus == null)
                {
                    if (skipped || runningSlot != null || playChainSlot != null || graphSlot != null || busSlot != null)
                    {
                        ++_skippedBlocks;
                    }

                    if (!restart)
                    {
                        return;
                    }
                }
                else
                {
                    if (skipped)
                    {
                        ++_skippedBlocks;
                    }

                    _liveChannels = channels;
                }

                /*
                    A new play can arrive at any block shape, so every shape this asset prepared is cleared, not only the one
                    this block happens to use. Otherwise a later block of another width would run the last play's delay line.
                */
                if (runningSlot != null && (runningSlot.ClearBeforeNextBlock() || restart))
                {
                    runningSlot.Reset();
                }

                if (playChainSlot != null && (playChainSlot.ClearBeforeNextBlock() || restart))
                {
                    playChainSlot.Reset();
                }

                if (graphSlot != null && (graphSlot.ClearBeforeNextBlock() || restart))
                {
                    graphSlot.Reset();
                }

                if (busSlot != null && (busSlot.ClearBeforeNextBlock() || restart))
                {
                    busSlot.Reset();
                }

                if (running != null)
                {
                    running.Process(buffer, 0, buffer.Length, channels);
                }

                if (playChain != null)
                {
                    playChain.Process(buffer, 0, buffer.Length, channels);
                }

                if (graph != null)
                {
                    graph.Process(buffer, 0, buffer.Length, channels);
                }

                if (bus != null)
                {
                    bus.Process(buffer, 0, buffer.Length, channels);
                }
            }
            finally
            {
                busSlot?.EndAudioBlock();
                graphSlot?.EndAudioBlock();
                playChainSlot?.EndAudioBlock();
                runningSlot?.EndAudioBlock();
            }
        }

#if UNITY_EDITOR
        internal DspChain MeterChain(DspChainAsset asset)
        {
            return Volatile.Read(ref _running)?.ForMeter(asset, ReadingChannels);
        }

        internal DspChain MeterPlayChain(DspChainAsset asset)
        {
            return Volatile.Read(ref _runningPlayChain)?.ForMeter(asset, ReadingChannels);
        }

        internal DspChain MeterBusChain(DspChainAsset asset)
        {
            return Volatile.Read(ref _bus)?.ForMeter(asset, ReadingChannels);
        }
#endif

        // Keep the prepared effects and their settings. The audio thread clears history at the next block.
        internal void RestartEffects()
        {
            _ = Interlocked.Increment(ref _restart);
        }

        internal void BindPool(DspVoicePool pool)
        {
            _pool = pool;
        }

        internal void AttachExternalChain(DspChainSlot slot)
        {
            slot?.RestoreAuthoredParameters();
            _externalChain = slot != null;
            _chain = slot?.Asset;
            slot?.RequestClear();
            _ = Interlocked.Exchange(ref _running, slot);
            Volatile.Read(ref _bus)?.RequestClear();
        }

        internal void AttachExternalPlayChain(DspChainSlot slot)
        {
            slot?.RestoreAuthoredParameters();
            _externalPlayChain = slot != null;
            _playChain = slot?.Asset;
            slot?.RequestClear();
            _ = Interlocked.Exchange(ref _runningPlayChain, slot);
        }

        internal void AttachExternalGraph(DspGraphSlot slot)
        {
            slot?.RestoreAuthoredParameters();
            _externalGraph = slot != null;
            _graph = slot?.Asset;
            slot?.RequestClear();
            _ = Interlocked.Exchange(ref _runningGraph, slot);
        }

        internal void DetachExternalSlots()
        {
            if (_externalChain)
            {
                _externalChain = false;
                _chain = null;
                _ = Interlocked.Exchange(ref _running, null);
            }

            if (_externalPlayChain)
            {
                SetPlayChain(null);
            }

            if (_externalGraph)
            {
                _externalGraph = false;
                _graph = null;
                _ = Interlocked.Exchange(ref _runningGraph, null);
            }
        }

        internal void ReplaceExternalSlots(DspChainSlot chain, DspChainSlot playChain, DspGraphSlot graph)
        {
            _liveChannels = 0;
            _externalChain = chain != null;
            _chain = chain?.Asset;
            chain?.RequestClear();
            _ = Interlocked.Exchange(ref _running, chain);

            // A chain the game set on the host since the play started stays, and the player keeps its lease until the voice stops.
            if (_externalPlayChain)
            {
                _externalPlayChain = playChain != null;
                _playChain = playChain?.Asset;
                playChain?.RequestClear();
                _ = Interlocked.Exchange(ref _runningPlayChain, playChain);
            }

            _externalGraph = graph != null;
            _graph = graph?.Asset;
            graph?.RequestClear();
            _ = Interlocked.Exchange(ref _runningGraph, graph);
        }

        internal void PrepareCueLowPass()
        {
            _layout.Refresh();
            // Source callbacks can use a clip's channel shape before downmixing to the output layout.
            SfxLowPass stage = new(_layout.SampleRate, _layout.BlockSize, Math.Max(8, _layout.Channels));
            stage.Begin(_cueLowPassHertz);
            _ = Interlocked.Exchange(ref _cueLowPass, stage);
        }

        internal void SetCueLowPass(float cutoffHertz)
        {
            if (cutoffHertz == 0f && _cueLowPassHertz == 0f)
            {
                return;
            }

            _cueLowPassHertz = cutoffHertz;
            Volatile.Read(ref _cueLowPass)?.Begin(cutoffHertz);
        }

        internal void SetCueLowPassLive(float cutoffHertz)
        {
            if (cutoffHertz == _cueLowPassHertz)
            {
                return;
            }

            _cueLowPassHertz = cutoffHertz;
            Volatile.Read(ref _cueLowPass)?.SetCutoff(cutoffHertz);
        }

        internal bool TrySetVoiceChainParameter(string parameterKey, float value)
        {
            DspChainSlot running = Volatile.Read(ref _running);
            DspChainSlot playChain = Volatile.Read(ref _runningPlayChain);
            bool updated = running != null && running.TrySetParameter(parameterKey, value);
            if (playChain != null && playChain.TrySetParameter(parameterKey, value))
            {
                updated = true;
            }

            return updated;
        }

        internal bool TrySetVoiceChainParameter(int effectIndex, string parameterKey, float value)
        {
            if (effectIndex < 0)
            {
                return false;
            }

            DspChainSlot running = Volatile.Read(ref _running);
            if (running != null)
            {
                int runningCount = running.EffectCount;
                if (effectIndex < runningCount)
                {
                    return running.TrySetParameter(effectIndex, parameterKey, value);
                }

                effectIndex -= runningCount;
            }

            DspChainSlot playChain = Volatile.Read(ref _runningPlayChain);
            return playChain != null && playChain.TrySetParameter(effectIndex, parameterKey, value);
        }

        /// <summary>Whether a chain for <paramref name="asset" /> is already prepared here, so it cannot allocate.</summary>
        internal bool IsPrepared(DspChainAsset asset)
        {
            if (asset == null)
            {
                return false;
            }

            if (_pool != null)
            {
                return _pool.IsPrepared(asset);
            }

            foreach (DspChainSlot slot in _chainSlots)
            {
                if (slot.Asset == asset)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>Whether a graph for <paramref name="asset" /> is already prepared here, so it cannot allocate.</summary>
        internal bool IsPrepared(DspGraphAsset asset)
        {
            if (asset == null)
            {
                return false;
            }

            if (_pool != null)
            {
                return _pool.IsPrepared(asset);
            }

            foreach (DspGraphSlot slot in _graphSlots)
            {
                if (slot.Asset == asset)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>Notes that the object goes inactive. A host that is only disabled leaves its source on.</summary>
        internal void OnDisable()
        {
            AudioSettings.OnAudioConfigurationChanged -= OnAudioConfigurationChanged;
            if (!gameObject.activeInHierarchy)
            {
                WentInactive = true;
            }
        }

        /// <summary>Runs the block the engine hands this host. Unity calls it on the audio thread.</summary>
        internal void OnAudioFilterRead(float[] data, int channels)
        {
            ProcessBuffer(data, channels);
        }

        /// <summary>Re-prepares the selected chains for a new output rate or layout. Runs on the main thread.</summary>
        /// <remarks>
        /// A chain's delay lines are sized from the sample rate, so a device change leaves every prepared chain wrong
        /// until this runs. The old instances stay alive for the block in flight and are dropped after it.
        /// </remarks>
        internal void OnAudioConfigurationChanged(bool deviceChanged)
        {
            bool outer = !_layout.Rebuilding;
            if (outer)
            {
                _rebuildingChain = _pool == null && !_externalChain ? Volatile.Read(ref _running) : null;
                _rebuildingPlayChain = !_externalPlayChain ? Volatile.Read(ref _runningPlayChain) : null;
                _rebuildingBus = Volatile.Read(ref _bus);
                _rebuildingGraph = _pool == null && !_externalGraph ? Volatile.Read(ref _runningGraph) : null;
            }

            try
            {
                _layout.Rebuild(Rebuild);
            }
            catch
            {
                if (_pool == null && !_externalChain)
                {
                    _ = Interlocked.Exchange(ref _running, null);
                }

                if (!_externalPlayChain)
                {
                    _ = Interlocked.Exchange(ref _runningPlayChain, null);
                }

                _chainSlots.Clear();
                _playChainSlots.Clear();
                _busSlots.Clear();
                _graphSlots.Clear();
                _warmedBus = null;
                _ = Interlocked.Exchange(ref _bus, null);
                if (_pool == null && !_externalGraph)
                {
                    _ = Interlocked.Exchange(ref _runningGraph, null);
                }

                throw;
            }
            finally
            {
                if (outer)
                {
                    _rebuildingChain = null;
                    _rebuildingPlayChain = null;
                    _rebuildingBus = null;
                    _rebuildingGraph = null;
                }

                if (!_layout.Rebuilding && Volatile.Read(ref _cueLowPass) != null)
                {
                    PrepareCueLowPass();
                }
            }
        }

        private void Rebuild()
        {
            _liveChannels = 0;
            _warmedBus = null;
            _chainSlots.Clear();
            _playChainSlots.Clear();
            _busSlots.Clear();
            _graphSlots.Clear();
            if (_pool == null && !_externalChain)
            {
                _ = Interlocked.Exchange(ref _running, null);
                if (!_chooseChain.Selecting)
                {
                    _carryChain = _rebuildingChain;
                    try
                    {
                        Chain = _chain;
                    }
                    finally
                    {
                        if (!_chooseChain.Active)
                        {
                            _carryChain = null;
                        }
                    }
                }
            }

            // A player's pool rebuilds the insert it lent, as it does the chain and graph.
            if (!_externalPlayChain)
            {
                _ = Interlocked.Exchange(ref _runningPlayChain, null);
                if (!_choosePlayChain.Selecting)
                {
                    _carryPlayChain = _rebuildingPlayChain;
                    try
                    {
                        PlayChain = _playChain;
                    }
                    finally
                    {
                        if (!_choosePlayChain.Active)
                        {
                            _carryPlayChain = null;
                        }
                    }
                }
            }

            _ = Interlocked.Exchange(ref _bus, null);
            if (!_chooseBus.Selecting)
            {
                _carryBus = _rebuildingBus;
                try
                {
                    BusChain = _busChain;
                }
                finally
                {
                    if (!_chooseBus.Active)
                    {
                        _carryBus = null;
                    }
                }
            }

            if (_pool == null && !_externalGraph)
            {
                _ = Interlocked.Exchange(ref _runningGraph, null);
                if (!_chooseGraph.Selecting)
                {
                    _carryGraph = _rebuildingGraph;
                    try
                    {
                        Graph = _graph;
                    }
                    finally
                    {
                        if (!_chooseGraph.Active)
                        {
                            _carryGraph = null;
                        }
                    }
                }
            }
        }

        private void SelectChain(DspChainAsset asset, bool warm = false)
        {
            if (!warm && !_layout.Rebuilding)
            {
                _carryChain = null;
            }

            DspChainSlot cached = SlotFor(asset, _chainSlots, prepare: false);
            if (!_chooseChain.Active && (cached != null || asset == null))
            {
                if (!warm)
                {
                    SetChain(cached);
                }
                return;
            }

            try
            {
                _chooseChain.Run(this, asset, static (owner, value) => owner.SlotFor(value, owner._chainSlots), static (owner, prepared) => owner.SetChain(prepared), warm);
            }
            finally
            {
                if (!_chooseChain.Active)
                {
                    _carryChain = null;
                }

                if (!warm && !_chooseChain.Active && _chain != null && Volatile.Read(ref _running) == null && _chain != asset)
                {
                    try
                    {
                        SelectChain(_chain);
                    }
                    catch
                    {
                        // Keep the original replacement exception while leaving the host safe.
                    }
                }
            }
        }

        private void SetChain(DspChainSlot prepared)
        {
            DspChainSlot carry = _carryChain;
            _carryChain = null;
            if (prepared != null)
            {
                prepared.RestoreAuthoredParameters();
                if (carry != null && carry.Asset != null && carry.Asset == prepared.Asset)
                {
                    carry.CopyLiveChangesTo(prepared);
                }
            }

            _externalChain = false;
            _chain = prepared?.Asset;
            prepared?.RequestClear();
            _ = Interlocked.Exchange(ref _running, prepared);
            Volatile.Read(ref _bus)?.RequestClear();
        }

        private void SelectPlayChain(DspChainAsset asset, bool warm = false)
        {
            if (!warm && !_layout.Rebuilding)
            {
                _carryPlayChain = null;
            }

            DspChainSlot cached = SlotFor(asset, _playChainSlots, prepare: false);
            if (!_choosePlayChain.Active && (cached != null || asset == null))
            {
                if (!warm)
                {
                    SetPlayChain(cached);
                }
                return;
            }

            try
            {
                _choosePlayChain.Run(
                    this,
                    asset,
                    static (owner, value) => owner.SlotFor(value, owner._playChainSlots),
                    static (owner, prepared) => owner.SetPlayChain(prepared),
                    warm
                );
            }
            finally
            {
                if (!_choosePlayChain.Active)
                {
                    _carryPlayChain = null;
                }

                if (!warm && !_choosePlayChain.Active && _playChain != null && Volatile.Read(ref _runningPlayChain) == null && _playChain != asset)
                {
                    try
                    {
                        SelectPlayChain(_playChain);
                    }
                    catch
                    {
                        // Keep the original replacement exception while leaving the host safe.
                    }
                }
            }
        }

        private void SetPlayChain(DspChainSlot prepared)
        {
            // Unlike Chain, a play chain can change during a play, so the bus keeps its history.
            DspChainSlot carry = _carryPlayChain;
            _carryPlayChain = null;
            if (prepared != null)
            {
                prepared.RestoreAuthoredParameters();
                if (carry != null && carry.Asset != null && carry.Asset == prepared.Asset)
                {
                    carry.CopyLiveChangesTo(prepared);
                }
            }

            _externalPlayChain = false;
            _playChain = prepared?.Asset;
            prepared?.RequestClear();
            _ = Interlocked.Exchange(ref _runningPlayChain, prepared);
        }

        private void SelectBus(DspChainAsset asset)
        {
            if (!_layout.Rebuilding)
            {
                _carryBus = null;
            }

            DspChainSlot cached = SlotFor(asset, _busSlots, prepare: false);
            if (!_chooseBus.Active && (cached != null || asset == null))
            {
                SetBus(cached);
                return;
            }

            try
            {
                _chooseBus.Run(this, asset, static (owner, value) => owner.SlotFor(value, owner._busSlots), static (owner, prepared) => owner.SetBus(prepared));
            }
            finally
            {
                if (!_chooseBus.Active)
                {
                    _carryBus = null;
                }

                if (!_chooseBus.Active && _busChain != null && Volatile.Read(ref _bus) == null && _busChain != asset)
                {
                    try
                    {
                        SelectBus(_busChain);
                    }
                    catch
                    {
                        // Keep the original replacement exception while leaving the host safe.
                    }
                }
            }
        }

        private void SelectGraph(DspGraphAsset asset, bool warm = false)
        {
            if (!warm && !_layout.Rebuilding)
            {
                _carryGraph = null;
            }

            DspGraphSlot cached = GraphSlotFor(asset, prepare: false);
            if (!_chooseGraph.Active && (cached != null || asset == null))
            {
                if (!warm)
                {
                    SetGraph(cached);
                }
                return;
            }

            try
            {
                _chooseGraph.Run(this, asset, static (owner, value) => owner.GraphSlotFor(value), static (owner, prepared) => owner.SetGraph(prepared), warm);
            }
            finally
            {
                if (!_chooseGraph.Active)
                {
                    _carryGraph = null;
                }

                if (!warm && !_chooseGraph.Active && _graph != null && Volatile.Read(ref _runningGraph) == null && _graph != asset)
                {
                    try
                    {
                        SelectGraph(_graph);
                    }
                    catch
                    {
                        // Keep the original replacement exception while leaving the host safe.
                    }
                }
            }
        }

        private void SetGraph(DspGraphSlot prepared)
        {
            DspGraphSlot carry = _carryGraph;
            _carryGraph = null;
            if (prepared != null)
            {
                prepared.RestoreAuthoredParameters();
                if (carry != null && carry.Asset != null && carry.Asset == prepared.Asset)
                {
                    carry.CopyLiveChangesTo(prepared);
                }
            }

            _externalGraph = false;
            _graph = prepared?.Asset;
            prepared?.RequestClear();
            _ = Interlocked.Exchange(ref _runningGraph, prepared);
        }

        private void SetBus(DspChainSlot prepared)
        {
            DspChainSlot carry = _carryBus;
            _carryBus = null;
            if (prepared != null)
            {
                prepared.RestoreAuthoredParameters();
                if (carry != null && carry.Asset != null && carry.Asset == prepared.Asset)
                {
                    carry.CopyLiveChangesTo(prepared);
                }
            }

            _busChain = prepared?.Asset;
            prepared?.RequestClear();
            _ = Interlocked.Exchange(ref _bus, prepared);
        }

        private void Awake()
        {
            _layout.Refresh();
            Chain = _chain;
            PlayChain = _playChain;
            Graph = _graph;
            BusChain = _busChain;
        }

        private void OnEnable()
        {
            AudioSettings.OnAudioConfigurationChanged += OnAudioConfigurationChanged;
            /*
                A device change while this host was disabled never reached the handler. An unchanged layout leaves a
                running release alone, so a plain enable does not restart it.
            */
            if (!_layout.MatchesDevice())
            {
                OnAudioConfigurationChanged(deviceChanged: true);
            }
        }

        /// <summary>The prepared chains for <paramref name="asset" /> in one slot, built the first time this voice meets it.</summary>
        private DspChainSlot SlotFor(DspChainAsset asset, List<DspChainSlot> slots, bool prepare = true)
        {
            if (asset == null)
            {
                return null;
            }

            foreach (DspChainSlot met in slots)
            {
                if (met.Asset == asset)
                {
                    return met;
                }
            }

            if (!prepare)
            {
                return null;
            }

            DspChainSlot created = new(asset);
            _layout.Prepare(created);
            if (asset == null)
            {
                return null;
            }

            slots.Add(created);
            return created;
        }

        /// <summary>The prepared graphs for <paramref name="asset" /> in one slot, built the first time this voice meets it.</summary>
        private DspGraphSlot GraphSlotFor(DspGraphAsset asset, bool prepare = true)
        {
            if (asset == null)
            {
                return null;
            }

            foreach (DspGraphSlot met in _graphSlots)
            {
                if (met.Asset == asset)
                {
                    return met;
                }
            }

            if (!prepare)
            {
                return null;
            }

            DspGraphSlot created = new(asset);
            _layout.Prepare(created);
            if (asset == null)
            {
                return null;
            }

            _graphSlots.Add(created);
            return created;
        }
    }
}
