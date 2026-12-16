namespace WallstopStudios.DxAudio
{
    using System;
    using System.Collections.Generic;
    using UnityEngine;

    /// <summary>Runs a prepared chain on every block Unity hands this object's source.</summary>
    /// <remarks>
    /// Unity calls <see cref="OnAudioFilterRead" /> on the audio thread for each source on this object, and
    /// <see cref="ProcessBuffer" /> is that same path, so a test can drive a synthetic block with no audio device.
    ///
    /// A chain keeps delay lines and envelopes, so it belongs to the voice that plays. Every chain asset this host has
    /// met stays prepared for each block shape up to the output layout, because a filter block can arrive narrower than
    /// the device. A voice reads an asset once: it keeps the effect settings it built the first time it met that asset.
    /// A graph follows the same rule and runs its branches side by side, so it comes after the chain and before the bus.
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
        /// clear. The graph is assigned separately, so a game that drives a host itself sets both on every play.
        /// </remarks>
        public DspChainAsset Chain
        {
            get => _chain;
            set => SelectChain(value);
        }

        /// <summary>The chain run after <see cref="Chain" />, or null.</summary>
        public DspChainAsset BusChain
        {
            get => _busChain;
            set => SelectBus(value);
        }

        /// <summary>The graph run after <see cref="Chain" /> and before <see cref="BusChain" />, or null.</summary>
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
        public DspChain LiveChain => _running != null ? _running.For(ReadingChannels) : null;

        /// <summary>The graph running now. Null is a pass-through.</summary>
        public DspGraph LiveGraph => _runningGraph != null ? _runningGraph.For(ReadingChannels) : null;

        /// <summary>The bus running now. Null is a pass-through.</summary>
        public DspChain LiveBusChain => _bus != null ? _bus.For(ReadingChannels) : null;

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
                DspChain bus = LiveBusChain;
                float held = running != null ? running.GainReductionDecibels : 0f;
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
        [Tooltip("A chain this host runs after its own, on one voice at a time, so a player's bus reaches every voice.")]
        private DspChainAsset _busChain;

        [SerializeField]
        [Tooltip("A graph this host runs after its own chain. Its branches run in parallel, and it runs on one voice at a time.")]
        private DspGraphAsset _graph;

        private readonly AudioLayout _layout = new();
        private readonly List<Instance> _instances = new();
        private readonly List<GraphInstance> _graphInstances = new();
        private Instance _warmedBus;
        private AudioLayout.Selection<DspChainAsset> _chooseChain;
        private AudioLayout.Selection<DspGraphAsset> _chooseGraph;
        private AudioLayout.Selection<DspChainAsset> _chooseBus;

        // Written on the main thread, read on the audio thread. Volatile makes a swap visible to the next block.
        private volatile Instance _running;
        private volatile Instance _bus;
        private volatile GraphInstance _runningGraph;
        private volatile SfxLowPass _cueLowPass;
        private volatile int _restart;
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
                            Instance warmed = host.InstanceFor(bus, bus: true);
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
                    if (host._bus != null)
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

        /// <summary>Asks for <paramref name="instance" /> to be cleared before it next processes a block.</summary>
        /// <remarks>
        /// The request belongs to the instance, not to the host: a swap races the audio thread, and a host-wide flag
        /// could be spent on the chain the block is finishing instead of the one the next play selected.
        /// </remarks>
        private static void MarkCleared(Instance instance)
        {
            if (instance != null)
            {
                instance.slot.RequestClear();
            }
        }

        /// <summary>Asks for <paramref name="instance" /> to be cleared before it next processes a block.</summary>
        private static void MarkCleared(GraphInstance instance)
        {
            if (instance != null)
            {
                ++instance.ClearGeneration;
            }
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

        /// <summary>Runs <paramref name="buffer" /> through the chains in order, in place.</summary>
        /// <remarks>
        /// This is the entry point a test drives: it is what <see cref="OnAudioFilterRead" /> calls. A block no prepared
        /// chain matches passes through and counts in <see cref="SkippedBlocks" />, the same rule an effect keeps for a
        /// block of another shape.
        /// </remarks>
        public void ProcessBuffer(float[] buffer, int channels)
        {
            // Take one decision for every stage. A signal during Reset belongs to the following block.
            int requested = _restart;
            if (buffer == null)
            {
                return;
            }

#if UNITY_EDITOR
            using MixMonitorPerformanceCapture.DspScope measurement = MixMonitorPerformanceCapture.MeasureDsp();
#endif
            SfxLowPass lowPass = _cueLowPass;
            bool restart = requested != _lastRestart;
            if (restart)
            {
                _lastRestart = requested;
                lowPass?.ForgetHistory();
            }
            lowPass?.Process(buffer, channels);

            Instance runningInstance = _running;
            Instance busInstance = _bus;
            GraphInstance graphInstance = _runningGraph;
            DspChain running = runningInstance != null ? runningInstance.For(channels) : null;
            DspGraph graph = graphInstance != null ? graphInstance.For(channels) : null;
            if (graph != null && !graph.IsPrepared)
            {
                /*
                    A graph its asset cannot build or prepare runs nothing. Dropping it here makes a block that no stage
                    shaped count as skipped, rather than passing through invisibly.
                */
                graph = null;
            }

            DspChain bus = busInstance != null ? busInstance.For(channels) : null;
            if (running == null && graph == null && bus == null)
            {
                if (runningInstance != null || graphInstance != null || busInstance != null)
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
                _liveChannels = channels;
            }

            /*
                A new play can arrive at any block shape, so every shape this asset prepared is cleared, not only the one
                this block happens to use. Otherwise a later block of another width would run the last play's delay line.
            */
            if (runningInstance != null && (runningInstance.ClearBeforeNextBlock() || restart))
            {
                runningInstance.Reset();
            }

            if (graphInstance != null && (graphInstance.ClearBeforeNextBlock() || restart))
            {
                graphInstance.Reset();
            }

            if (busInstance != null && (busInstance.ClearBeforeNextBlock() || restart))
            {
                busInstance.Reset();
            }

            if (running != null)
            {
                running.Process(buffer, 0, buffer.Length, channels);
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

#if UNITY_EDITOR
        internal DspChain MeterChain(DspChainAsset asset)
        {
            return _running?.slot.ForMeter(asset, ReadingChannels);
        }

        internal DspChain MeterBusChain(DspChainAsset asset)
        {
            return _bus?.slot.ForMeter(asset, ReadingChannels);
        }
#endif

        // Keep the prepared effects and their settings. The audio thread clears history at the next block.
        internal void RestartEffects()
        {
            _restart = unchecked(_restart + 1);
        }

        internal void PrepareCueLowPass()
        {
            _layout.Refresh();
            // Source callbacks can use a clip's channel shape before downmixing to the output layout.
            SfxLowPass stage = new(_layout.SampleRate, _layout.BlockSize, Math.Max(8, _layout.Channels));
            stage.Begin(_cueLowPassHertz);
            _cueLowPass = stage;
        }

        internal void SetCueLowPass(float cutoffHertz)
        {
            if (cutoffHertz == 0f && _cueLowPassHertz == 0f)
            {
                return;
            }

            _cueLowPassHertz = cutoffHertz;
            _cueLowPass?.Begin(cutoffHertz);
        }

        /// <summary>Whether a chain for <paramref name="asset" /> is already prepared here, so it cannot allocate.</summary>
        internal bool IsPrepared(DspChainAsset asset)
        {
            if (asset == null)
            {
                return false;
            }

            foreach (Instance instance in _instances)
            {
                if (instance.asset == asset)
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

            foreach (GraphInstance instance in _graphInstances)
            {
                if (instance.asset == asset)
                {
                    return true;
                }
            }

            return false;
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
            try
            {
                _layout.Rebuild(Rebuild);
            }
            catch
            {
                _running = null;
                _instances.Clear();
                _graphInstances.Clear();
                _warmedBus = null;
                _bus = null;
                _runningGraph = null;
                throw;
            }
            finally
            {
                if (!_layout.Rebuilding && _cueLowPass != null)
                {
                    PrepareCueLowPass();
                }
            }
        }

        private void Rebuild()
        {
            _liveChannels = 0;
            _warmedBus = null;
            _instances.Clear();
            _graphInstances.Clear();
            _running = null;
            if (!_chooseChain.Selecting)
            {
                Chain = _chain;
            }
            _bus = null;
            if (!_chooseBus.Selecting)
            {
                BusChain = _busChain;
            }
            _runningGraph = null;
            if (!_chooseGraph.Selecting)
            {
                Graph = _graph;
            }
        }

        private void SelectChain(DspChainAsset asset, bool warm = false)
        {
            Instance cached = InstanceFor(asset, bus: false, prepare: false);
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
                _chooseChain.Run(this, asset, static (owner, value) => owner.InstanceFor(value, bus: false), static (owner, prepared) => owner.SetChain(prepared), warm);
            }
            finally
            {
                if (!warm && !_chooseChain.Active && _chain != null && _running == null && _chain != asset)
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

        private void SetChain(Instance prepared)
        {
            _chain = prepared?.asset;
            MarkCleared(prepared);
            _running = prepared;
            MarkCleared(_bus);
        }

        private void SelectBus(DspChainAsset asset)
        {
            Instance cached = InstanceFor(asset, bus: true, prepare: false);
            if (!_chooseBus.Active && (cached != null || asset == null))
            {
                SetBus(cached);
                return;
            }

            try
            {
                _chooseBus.Run(this, asset, static (owner, value) => owner.InstanceFor(value, bus: true), static (owner, prepared) => owner.SetBus(prepared));
            }
            finally
            {
                if (!_chooseBus.Active && _busChain != null && _bus == null && _busChain != asset)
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
            GraphInstance cached = GraphInstanceFor(asset, prepare: false);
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
                _chooseGraph.Run(this, asset, static (owner, value) => owner.GraphInstanceFor(value), static (owner, prepared) => owner.SetGraph(prepared), warm);
            }
            finally
            {
                if (!warm && !_chooseGraph.Active && _graph != null && _runningGraph == null && _graph != asset)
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

        private void SetGraph(GraphInstance prepared)
        {
            _graph = prepared?.asset;
            MarkCleared(prepared);
            _runningGraph = prepared;
        }

        private void SetBus(Instance prepared)
        {
            _busChain = prepared?.asset;
            MarkCleared(prepared);
            _bus = prepared;
        }

        private void Awake()
        {
            _layout.Refresh();
            Chain = _chain;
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

        private void OnDisable()
        {
            AudioSettings.OnAudioConfigurationChanged -= OnAudioConfigurationChanged;
        }

        /// <summary>The prepared chains for <paramref name="asset" /> in one slot, built the first time this voice meets it.</summary>
        private Instance InstanceFor(DspChainAsset asset, bool bus, bool prepare = true)
        {
            if (asset == null)
            {
                return null;
            }

            foreach (Instance met in _instances)
            {
                if (met.bus == bus && met.asset == asset)
                {
                    return met;
                }
            }

            if (!prepare)
            {
                return null;
            }

            Instance created = new(asset, bus);
            _layout.Prepare(created.slot);
            if (asset == null)
            {
                return null;
            }

            _instances.Add(created);
            return created;
        }

        /// <summary>The prepared graphs for <paramref name="asset" /> in one slot, built the first time this voice meets it.</summary>
        private GraphInstance GraphInstanceFor(DspGraphAsset asset, bool prepare = true)
        {
            if (asset == null)
            {
                return null;
            }

            foreach (GraphInstance met in _graphInstances)
            {
                if (met.asset == asset)
                {
                    return met;
                }
            }

            if (!prepare)
            {
                return null;
            }

            GraphInstance created = new(asset);
            _layout.Prepare(created);
            if (asset == null)
            {
                return null;
            }

            _graphInstances.Add(created);
            return created;
        }

        /// <summary>One asset's chains in one slot, one per block shape the output layout can produce.</summary>
        /// <remarks>
        /// Narrower shapes are prepared too, because a source's filter block can carry fewer channels than the device:
        /// a chain prepared only for the output layout would pass a mono block through and the cue would play
        /// unshaped, which is the one failure that is invisible by ear until the mix is compared.
        /// </remarks>
        private sealed class Instance
        {
            public readonly DspChainAsset asset;
            public readonly bool bus;
            public readonly DspChainSlot slot;

            public Instance(DspChainAsset asset, bool bus)
            {
                this.asset = asset;
                this.bus = bus;
                slot = new DspChainSlot(asset);
            }

            public bool ClearBeforeNextBlock()
            {
                return slot.ClearBeforeNextBlock();
            }

            /// <summary>The chain prepared for <paramref name="channels" />, or null when that shape is wider than the layout.</summary>
            public DspChain For(int channels)
            {
                return slot.For(channels);
            }

            public void Reset()
            {
                slot.Reset();
            }
        }

        /// <summary>One graph asset's graphs in one slot, one per block shape the output layout can produce.</summary>
        /// <remarks>
        /// A graph holds a buffer per node and a line per waiting edge, so it follows the same rule a chain does: it is
        /// built once per voice and block shape, and a voice that met the asset keeps what it built.
        /// </remarks>
        private sealed class GraphInstance : AudioLayout.IStage
        {
            public readonly DspGraphAsset asset;

            /// <summary>The play that last asked for a clear. Written on the main thread only.</summary>
            public int ClearGeneration;

            /// <summary>The generation this instance has already cleared for. Written on the audio thread only.</summary>
            public int ClearedGeneration;

            private DspGraph[] _graphs = Array.Empty<DspGraph>();

            public GraphInstance(DspGraphAsset asset)
            {
                this.asset = asset;
            }

            /// <summary>Whether a clear is owed to this instance, recording it as taken when one is.</summary>
            /// <remarks>
            /// A generation, not a flag: a block that reads a request must not spend a newer one that a swap wrote while
            /// the block was running. A flag would write zero over that newer request and the next play would start on
            /// the delay line the old one left.
            /// </remarks>
            public bool ClearBeforeNextBlock()
            {
                int requested = ClearGeneration;
                if (ClearedGeneration == requested)
                {
                    return false;
                }

                ClearedGeneration = requested;
                return true;
            }

            public void Prepare(int sampleRate, int blockSize, int shapes)
            {
                _graphs = new DspGraph[shapes];
                for (int index = 0; index < shapes; ++index)
                {
                    if (asset == null)
                    {
                        _graphs = Array.Empty<DspGraph>();
                        return;
                    }

                    /*
                        An asset that cannot be built leaves an unprepared graph, which passes every block through, the
                        same answer a chain that refuses its layout gives. The inspector reports why it was refused.
                    */
                    bool created = asset.TryCreateGraph(out DspGraph built, out int inputNode, out int outputNode);
                    DspGraph graph = created ? built : new DspGraph();
                    if (created)
                    {
                        _ = graph.TryPrepare(sampleRate, blockSize, index + 1, inputNode, outputNode);
                    }

                    _graphs[index] = graph;
                }
            }

            /// <summary>The graph prepared for <paramref name="channels" />, or null when that shape is wider than the layout.</summary>
            public DspGraph For(int channels)
            {
                if (channels <= 0 || _graphs.Length < channels)
                {
                    return null;
                }

                return _graphs[channels - 1];
            }

            /// <summary>Clears every block shape this asset prepared, so a reused voice starts silent at any width.</summary>
            public void Reset()
            {
                foreach (DspGraph graph in _graphs)
                {
                    graph.Reset();
                }
            }
        }
    }
}
