namespace WallstopStudios.DxAudio.Editor
{
    using System;
    using System.Collections.Generic;
    using UnityEditor;
    using UnityEditor.UIElements;
    using UnityEngine;
    using UnityEngine.UIElements;
    using Object = UnityEngine.Object;

    /// <summary>Controls a single temporary audition at the editor's output layout.</summary>
    /// <remarks>Get the current panel from <see cref="DxAudioAuthoringWindow.Audition"/>. Use the editor thread.</remarks>
    public sealed class DspAuditionPanel : VisualElement
    {
        private const double StartupSeconds = 1.25d;
        private const double SeriesGapSeconds = 0.15d;
        private const int SeriesLength = 8;
        private const int DefaultSeed = 81;
        private const string PeakCaption = "Peak before monitor";
        private static readonly HashSet<DspGraphAsset> GraphHashVisited = new();
        private static DspAuditionPanel _playing;

        /// <summary>The chain, graph or cue being auditioned, or null for other assets.</summary>
        public Object Target => _asset;

        /// <summary>Input for a graph or chain. Null uses the built-in test signal. Changing it stops playback.</summary>
        public AudioClip Clip
        {
            get => _clip.value as AudioClip;
            set => _clip.value = value;
        }

        /// <summary>Loop the test signal or input clip. Cue playback follows the cue's own setting.</summary>
        public bool Loop
        {
            get => _loop.value;
            set => _loop.value = value;
        }

        /// <summary>Bypass processing. Cue variation stays active.</summary>
        public bool Dry
        {
            get => _dry.value;
            set => _dry.value = value;
        }

        /// <summary>Linear audition gain after the meter, clamped to [0, 1].</summary>
        public float Monitor
        {
            get => _volume.value;
            set
            {
                if (!AudioMath.IsFinite(value))
                {
                    throw new ArgumentOutOfRangeException(nameof(value));
                }

                _volume.value = Mathf.Clamp01(value);
            }
        }

        /// <summary>Seed for cue draws and A/B comparisons. Changing it resets the sequence.</summary>
        public int Seed
        {
            get => _seed.value;
            set => _seed.value = value;
        }

        /// <summary>Disable the pitch, volume and low-pass variations on replay.</summary>
        public bool BypassVariationOnReplay
        {
            get => _bypassVariation.value;
            set => _bypassVariation.value = value;
        }

        /// <summary>Whether this panel owns the preview, including gaps between takes.</summary>
        public bool IsPlaying => _playing == this && _source != null;

        /// <summary>Whether Play can start a preview attempt. The device and graph are checked on play.</summary>
        public bool CanPlay => Idle && _asset != null && (_asset is not SfxCue || PlayableCue);

        /// <summary>Whether Stop can end the panel's playback or a take preview of its selected cue.</summary>
        public bool CanStop => _source != null || (!_detached && SfxAudition.IsPlaying(_asset));

        /// <summary>Whether the selected cue can start a series or capture A.</summary>
        public bool CanPlaySeries => Idle && PlayableCue;

        /// <summary>Whether a comparison is available for the current takes.</summary>
        public bool CanPlayComparison => CanPlaySeries && _baseline != null && _baseline.Matches((SfxCue)_asset);

        /// <summary>Whether there is a previous cue draw to replay now.</summary>
        public bool CanReplay => Idle && _lastClip != null && _asset is SfxCue cue && cue != null;

        /// <summary>How many draws remain after the current take in a series or comparison.</summary>
        public int SeriesRemaining => _seriesRemaining;

        /// <summary>The most recent successful cue draw, including comparisons and replay.</summary>
        public AudioClip ShownClip => _shownClip;

        /// <summary>The displayed take's pitch factor, including the replay setting.</summary>
        public float Pitch { get; private set; }

        /// <summary>The displayed take's linear level before monitor gain.</summary>
        public float Volume { get; private set; }

        /// <summary>Offset into the displayed take in seconds.</summary>
        public float StartSeconds { get; private set; }

        /// <summary>Low-pass cutoff in hertz for the current preview. Zero means off.</summary>
        public float LowPassHertz => _lowPassHertz;

        /// <summary>Latest displayed linear peak before monitor gain. Values above one indicate overload.</summary>
        public float Peak { get; private set; }

        /// <summary>The latest playback status or error shown in the panel.</summary>
        public string Status => _status.text;

        /// <summary>The current A/B status, including changes that invalidate a capture.</summary>
        public string ComparisonStatus => _comparisonStatus.text;

        /// <summary>The node heard in isolation in the wet graph, or null for the full graph.</summary>
        public string SoloedGraphNode => _soloedGraphNode;

        internal DspGraphBudgetBar GraphBudgets { get; } = new();

        private bool Idle => !_detached && _source == null && _seriesRemaining == 0;

        private bool PlayableCue => _asset is SfxCue cue && cue != null && cue.IsPlayable;

        private readonly Label _graphName = new() { enableRichText = false };
        private readonly Label _graphState = new();
        private readonly SfxPlaybackResolver _resolver = new();
        private readonly SfxPlaybackResolver _compareResolver = new();
        private readonly IntegerField _seed = new("Preview seed") { value = DefaultSeed, isDelayed = true };
        private readonly Toggle _bypassVariation = new("Bypass variation on replay");
        private readonly VisualElement _cueControls = new();
        private readonly VisualElement _signalPath = new();
        private readonly Button _take;
        private readonly Label _draw = new();
        private readonly Button _series;
        private readonly Button _replay;
        private readonly Button _capture;
        private readonly Button _playA;
        private readonly Button _playB;
        private readonly Label _comparisonStatus = new() { pickingMode = PickingMode.Ignore };
        private readonly ObjectField _clip = new("Audition clip")
        {
            objectType = typeof(AudioClip),
            allowSceneObjects = false,
            tooltip = "Leave empty to use a test tone.",
        };
        private readonly Toggle _loop = new("Loop") { value = true };
        private readonly Toggle _dry = new("Dry") { tooltip = "Bypass the cue chain and graph. Playback variation stays active." };
        private readonly HashSet<string> _bypassedGraphNodes = new(StringComparer.Ordinal);
        private readonly Label _graphBypassStatus = new() { pickingMode = PickingMode.Ignore };
        private readonly Button _graphSoloStatus;
        private readonly Slider _volume = new("Monitor", 0f, 1f) { value = 0.25f };
        private readonly Label _status = new();
        private readonly ProgressBar _meter = new() { highValue = 1f, title = PeakCaption };
        private readonly Button _play;
        private readonly Button _stop;
        private readonly AudioLayout _layout = new();
        private readonly Action<Object> _openAsset;
        private readonly Action _showSettings;
        private Object _asset;
        private string _soloedGraphNode;
        private Toggle _graphSoloToggle;
        private Toggle _graphBypassToggle;
        private bool _detached;
        private SfxPlayback _lastTake;
        private AudioClip _lastClip;
        private AudioClip _shownClip;
        private bool _lastLoop;
        private Comparison _baseline;
        private Comparison _comparison;
        private int _seriesRemaining;
        private double _nextStrikeAt;
        private AudioSource _source;
        private DspAuditionFilter _filter;
        private SceneView _enabledSceneAudio;
        private AudioClip _tone;
        private DspAuditionProcessor _processor;
        private DspAuditionProcessor.Revision _meterRevision;
        private int _observedHash;
        private bool _recheck;
        private int _lastRevision;
        private int _maximumChannels;
        private float _lowPassHertz;
        private string _draftProblem;
        private double _startedAt;
        private bool _editModeFailed;

        internal DspAuditionPanel(Action<Object> openAsset, Action showSettings)
        {
            _openAsset = openAsset;
            _showSettings = showSettings;
            _resolver.Reset(DefaultSeed);
            _take = new Button(() =>
            {
                if (_shownClip != null)
                {
                    EditorGUIUtility.PingObject(_shownClip);
                }
            })
            {
                tooltip = "Locate the selected recording in the Project window.",
            };
            _play = new Button(() => TryPlay()) { text = "Play" };
            _stop = new Button(Stop) { text = "Stop" };
            _graphSoloStatus = new Button(() => TrySetGraphNodeSolo(_soloedGraphNode, false))
            {
                name = "graph-solo-status",
                tooltip = "Clear Solo and hear all paths in wet audition.",
            };
            _graphSoloStatus.style.display = DisplayStyle.None;
            _series = new Button(() => TryPlaySeries()) { text = "Play Series", tooltip = "Play eight sequential draws, with a short gap between takes." };
            _replay = new Button(() => TryReplay()) { text = "Replay Last", tooltip = "Play the last Cue or Series draw again." };
            _capture = new Button(() => TryCaptureBaseline()) { text = "Capture A", tooltip = "Save the cue's current playback settings for comparison." };
            _playA = new Button(() => TryPlayComparison(useBaseline: true)) { text = "Play A", tooltip = "Play the captured settings from the preview seed." };
            _playB = new Button(() => TryPlayComparison(useBaseline: false)) { text = "Play B", tooltip = "Play current settings from the same preview seed." };
            VisualElement transport = DxAudioInspectorUi.Row();
            transport.style.flexWrap = Wrap.Wrap;
            _play.AddToClassList("dxa-play");
            _stop.AddToClassList("dxa-stop");
            _graphName.AddToClassList("dxa-graph-heading");
            _graphState.AddToClassList("dxa-graph-state");
            _graphSoloStatus.enableRichText = false;
            _graphBypassStatus.enableRichText = false;
            transport.Add(_play);
            transport.Add(_series);
            transport.Add(_replay);
            transport.Add(_stop);
            transport.Add(_loop);
            transport.Add(_dry);
            transport.Add(_graphSoloStatus);
            transport.Add(_graphName);
            transport.Add(_graphState);
            VisualElement inputs = new();
            inputs.AddToClassList("dxa-audition-inputs");
            _clip.AddToClassList("dxa-graph-clip");
            inputs.Add(transport);
            inputs.Add(_clip);
            Add(inputs);
            _graphBypassStatus.style.whiteSpace = WhiteSpace.Normal;
            _graphBypassStatus.style.display = DisplayStyle.None;
            Add(_graphBypassStatus);
            VisualElement seedRow = DxAudioInspectorUi.Row();
            seedRow.style.flexWrap = Wrap.Wrap;
            seedRow.Add(_seed);
            seedRow.Add(new Button(ResetSeed) { text = "Reset Seed", tooltip = "Restart the sequence and clear the audition take history." });
            seedRow.Add(_bypassVariation);
            _cueControls.Add(seedRow);
            VisualElement compareRow = DxAudioInspectorUi.Row();
            compareRow.style.flexWrap = Wrap.Wrap;
            compareRow.Add(_capture);
            compareRow.Add(_playA);
            compareRow.Add(_playB);
            compareRow.Add(_comparisonStatus);
            _cueControls.Add(compareRow);
            _signalPath.style.flexDirection = FlexDirection.Row;
            _signalPath.style.flexWrap = Wrap.Wrap;
            _cueControls.Add(_signalPath);
            _cueControls.Add(_draw);
            _draw.style.whiteSpace = WhiteSpace.Normal;
            Add(_cueControls);
            VisualElement levels = new();
            levels.AddToClassList("dxa-audition-levels");
            _volume.AddToClassList("dxa-monitor-gain");
            _meter.AddToClassList("dxa-monitor-peak");
            levels.Add(_volume);
            levels.Add(_meter);
            levels.Add(GraphBudgets);
            Add(levels);
            Add(_status);
            _status.style.whiteSpace = WhiteSpace.Normal;

            _clip.RegisterValueChangedCallback(_ => StopOwnPreview());
            _seed.RegisterValueChangedCallback(_ => ResetSeed());
            _loop.RegisterValueChangedCallback(change =>
            {
                if (_source != null && (_asset is DspGraphAsset || _asset is DspChainAsset))
                {
                    _source.loop = change.newValue;
                }
            });
            _dry.RegisterValueChangedCallback(change => _processor?.SetDry(change.newValue));
            _volume.RegisterValueChangedCallback(change => _processor?.SetMonitor(change.newValue));
            RegisterCallback<AttachToPanelEvent>(_ => Subscribe());
            RegisterCallback<DetachFromPanelEvent>(_ => Unsubscribe());
            schedule.Execute(Tick).Every(75);
            style.display = DisplayStyle.None;
            UpdateControls();
        }

        internal static void StopCurrent()
        {
            _playing?.StopOwnPreview();
        }

        internal static bool TryEnableSceneAudio(out SceneView enabled)
        {
            if (EditorApplication.isPlaying || HasSceneAudio())
            {
                enabled = null;
                return true;
            }

            SceneView active = SceneView.lastActiveSceneView;
            if (active == null)
            {
                enabled = active;
                return false;
            }

            active.audioPlay = true;
            enabled = active;
            return true;
        }

        private static int GraphHash(DspGraphAsset graph)
        {
            if (graph == null)
            {
                return 0;
            }

            HashCode hash = new();
            try
            {
                AddGraphHash(graph, GraphHashVisited, ref hash);
            }
            finally
            {
                GraphHashVisited.Clear();
            }

            return hash.ToHashCode();
        }

        private static void AddGraphHash(DspGraphAsset graph, HashSet<DspGraphAsset> visited, ref HashCode hash)
        {
            if (graph == null)
            {
                return;
            }

            hash.Add(graph.GetHashCode());
            if (!visited.Add(graph))
            {
                return;
            }

            hash.Add(graph.InputNode ?? string.Empty, StringComparer.Ordinal);
            hash.Add(graph.OutputNode ?? string.Empty, StringComparer.Ordinal);

            IReadOnlyList<DspGraphNode> nodes = graph.Nodes;
            int nodeCount = nodes.Count;
            hash.Add(nodeCount);
            for (int index = 0; index < nodeCount; ++index)
            {
                DspGraphNode node = nodes[index];
                if (node == null)
                {
                    hash.Add(0);
                    continue;
                }

                hash.Add(node.Name ?? string.Empty, StringComparer.Ordinal);
                AddChainHash(node.Chain, ref hash);
                if (node.Source != null)
                {
                    hash.Add(node.Source.GetHashCode());
                    hash.Add(EditorUtility.GetDirtyCount(node.Source));
                }

                if (node.Module != null)
                {
                    AddGraphHash(node.Module, visited, ref hash);
                }

                IReadOnlyList<DspKnobValue> knobs = node.KnobValues;
                int knobCount = knobs.Count;
                hash.Add(knobCount);
                for (int knobIndex = 0; knobIndex < knobCount; ++knobIndex)
                {
                    hash.Add(knobs[knobIndex]);
                }
            }

            IReadOnlyList<SfxRenderKnob> initial = graph.InitialParameters;
            hash.Add(initial.Count);
            for (int index = 0; index < initial.Count; ++index)
            {
                hash.Add(initial[index]);
            }

            IReadOnlyList<DspExposedKnob> exposedKnobs = graph.ExposedKnobs;
            int exposedCount = exposedKnobs.Count;
            hash.Add(exposedCount);
            for (int index = 0; index < exposedCount; ++index)
            {
                hash.Add(exposedKnobs[index]);
            }

            IReadOnlyList<DspGraphEdge> edges = graph.Edges;
            int edgeCount = edges.Count;
            hash.Add(edgeCount);
            for (int index = 0; index < edgeCount; ++index)
            {
                DspGraphEdge edge = edges[index];
                hash.Add(edge?.From ?? string.Empty, StringComparer.Ordinal);
                hash.Add(edge?.To ?? string.Empty, StringComparer.Ordinal);
            }
        }

        private static int ChainHash(DspChainAsset chain)
        {
            if (chain == null)
            {
                return 0;
            }

            HashCode hash = new();
            AddChainHash(chain, ref hash);
            return hash.ToHashCode();
        }

        private static void AddChainHash(DspChainAsset chain, ref HashCode hash)
        {
            if (chain == null)
            {
                hash.Add(0);
                return;
            }

            hash.Add(chain.GetHashCode());
            IReadOnlyList<DspEffectAsset> effects = chain.Effects;
            int effectCount = effects.Count;
            hash.Add(effectCount);
            for (int index = 0; index < effectCount; ++index)
            {
                DspEffectAsset effect = effects[index];
                if (effect != null)
                {
                    hash.Add(effect.GetHashCode());
                    hash.Add(EditorUtility.GetDirtyCount(effect));
                }
            }
        }

        private static bool HasSceneAudio()
        {
            foreach (SceneView view in SceneView.sceneViews)
            {
                if (view != null && view.audioPlay)
                {
                    return true;
                }
            }

            return false;
        }

        private static AudioClip CreateTone(int sampleRate)
        {
            const float ToneHertz = 220f;
            float[] samples = new float[sampleRate];
            for (int index = 0, samplesLength = samples.Length; index < samplesLength; ++index)
            {
                double phase = 2d * Math.PI * ToneHertz * index / sampleRate;
                samples[index] = (float)(0.15d * Math.Sin(phase) + 0.05d * Math.Sin(3d * phase));
            }

            AudioClip tone = AudioClip.Create("DxAudio test tone", samples.Length, 1, sampleRate, false);
            tone.hideFlags = HideFlags.HideAndDontSave;
            tone.SetData(samples, 0);
            return tone;
        }

        private static bool CanBypassGraphNode(DspGraphAsset graph, string nodeName)
        {
            int index = graph != null ? graph.IndexOfNode(nodeName) : -1;
            return 0 <= index && graph.Nodes[index]?.Chain != null;
        }

        private static bool CanSoloGraphNode(DspGraphAsset graph, string nodeName)
        {
            if (graph == null)
            {
                return false;
            }

            int index = graph.IndexOfNode(nodeName);
            return 0 <= index
                && graph.Nodes[index] != null
                && !graph.Nodes[index].IsModule
                && !string.Equals(nodeName, graph.InputNode, StringComparison.Ordinal)
                && !string.Equals(nodeName, graph.OutputNode, StringComparison.Ordinal);
        }

        /// <summary>Audition the selected cue, graph or chain. Check Status if the preview cannot start.</summary>
        public bool TryPlay()
        {
            if (!CanPlay)
            {
                return false;
            }

            BeginTransport();
            if (_asset is SfxCue)
            {
                PlayNextTake();
                return IsPlaying;
            }

            return StartClip(Clip, 0f, 1f, 1f, Loop);
        }

        /// <summary>Play eight sequential cue draws with a short gap between them.</summary>
        public bool TryPlaySeries()
        {
            if (!CanPlaySeries)
            {
                return false;
            }

            BeginTransport();
            _seriesRemaining = SeriesLength;
            PlayNextTake();
            return IsPlaying;
        }

        /// <summary>Capture the cue's settings as A without consuming a draw.</summary>
        public bool TryCaptureBaseline()
        {
            if (!CanPlaySeries)
            {
                return false;
            }

            _baseline = new Comparison((SfxCue)_asset);
            _comparisonStatus.text = "A captured";
            UpdatePlayButton();
            return true;
        }

        /// <summary>Start eight draws from the preview seed using captured settings (A) or current settings (B).</summary>
        public bool TryPlayComparison(bool useBaseline)
        {
            ValidateComparison();
            if (!CanPlaySeries || _baseline == null)
            {
                return false;
            }

            BeginTransport();
            _comparison = useBaseline ? _baseline : new Comparison((SfxCue)_asset);
            _compareResolver.Reset(Seed);
            _seriesRemaining = SeriesLength;
            _comparisonStatus.text = useBaseline ? "Playing A" : "Playing B";
            PlayNextTake();
            return IsPlaying;
        }

        /// <summary>Repeat the most recent cue or series draw without advancing the sequence.</summary>
        public bool TryReplay()
        {
            if (!CanReplay)
            {
                return false;
            }

            BeginTransport();
            return PlayTake((SfxCue)_asset, _lastClip, _lastTake, _lastLoop, BypassVariationOnReplay);
        }

        /// <summary>Stop playback, rewind the cue sequence to Seed and clear replay history.</summary>
        public void ResetSeed()
        {
            StopOwnPreview();
            _resolver.Reset(Seed);
            _lastTake = new();
            _lastClip = null;
            _shownClip = null;
            _take.text = "Take";
            _draw.text = string.Empty;
            UpdateControls();
        }

        /// <summary>Isolate a node in wet playback. Input, output and module nodes cannot be soloed.</summary>
        public bool TrySetGraphNodeSolo(string nodeName, bool solo)
        {
            bool matches = string.Equals(nodeName, _soloedGraphNode, StringComparison.Ordinal);
            if (string.IsNullOrEmpty(nodeName) || (solo ? !CanSoloGraphNode(_asset as DspGraphAsset, nodeName) : !matches))
            {
                return false;
            }

            if (!matches || !solo)
            {
                _soloedGraphNode = solo ? nodeName : null;
                _graphSoloStatus.text = solo ? "Solo: " + nodeName : string.Empty;
                _graphSoloStatus.style.display = solo ? DisplayStyle.Flex : DisplayStyle.None;
                if (_graphSoloToggle != null)
                {
                    _graphSoloToggle.SetValueWithoutNotify(solo && string.Equals(nodeName, _graphSoloToggle.userData as string, StringComparison.Ordinal));
                }

                _recheck = true;
            }
            return true;
        }

        /// <summary>Pass the input through one chain node in wet playback. The graph asset stays unchanged.</summary>
        public bool TrySetGraphNodeBypassed(string nodeName, bool bypassed)
        {
            if (string.IsNullOrEmpty(nodeName) || !CanBypassGraphNode(_asset as DspGraphAsset, nodeName))
            {
                return false;
            }

            if (bypassed ? _bypassedGraphNodes.Add(nodeName) : _bypassedGraphNodes.Remove(nodeName))
            {
                if (_graphBypassToggle != null && string.Equals(nodeName, _graphBypassToggle.userData as string, StringComparison.Ordinal))
                {
                    _graphBypassToggle.SetValueWithoutNotify(bypassed);
                }
                _recheck = true;
                RefreshGraphAudition();
            }
            return true;
        }

        /// <summary>Whether this panel bypasses the named node during wet playback.</summary>
        public bool IsGraphNodeBypassed(string name)
        {
            return _bypassedGraphNodes.Contains(name);
        }

        /// <summary>Stop this panel or the selected cue's take preview, as the Stop button does. Keep replay and A/B history.</summary>
        public void Stop()
        {
            if (!_detached && SfxAudition.IsPlaying(_asset))
            {
                SfxAudition.Stop();
            }
            StopOwnPreview();
        }

        // Closing the window or changing selection must leave previews started elsewhere alone.
        internal void StopOwnPreview()
        {
            _seriesRemaining = 0;
            if (_comparison != null)
            {
                _comparison = null;
                _comparisonStatus.text = "A captured";
            }
            if (_source != null)
            {
                _source.Stop();
            }

            if (_filter != null)
            {
                _filter.SetProcessor(null);
                Object.DestroyImmediate(_filter.gameObject);
            }
            else if (_source != null)
            {
                Object.DestroyImmediate(_source.gameObject);
            }

            if (_tone != null)
            {
                Object.DestroyImmediate(_tone);
            }

            if (_enabledSceneAudio != null)
            {
                _enabledSceneAudio.audioPlay = false;
                _enabledSceneAudio = null;
            }

            if (_playing == this)
            {
                _playing = null;
            }

            _source = null;
            _filter = null;
            _tone = null;
            _processor = null;
            _meterRevision = null;
            _take.style.unityFontStyleAndWeight = FontStyle.Normal;
            ShowPeak(0f);
            _status.text = string.Empty;
            UpdateControls();
        }

        internal void SetTarget(Object asset)
        {
            if (_asset == asset)
            {
                return;
            }

            StopOwnPreview();
            ReleaseWarmClips();
            _asset = asset is DspChainAsset or DspGraphAsset or SfxCue ? asset : null;
            _bypassedGraphNodes.Clear();
            _graphSoloToggle = null;
            _graphBypassToggle = null;
            _ = TrySetGraphNodeSolo(_soloedGraphNode, false);
            RefreshGraphAudition();
            _compareResolver.ClearShuffleBags();
            _lastTake = new();
            _lastClip = null;
            _shownClip = null;
            _baseline = null;
            _comparisonStatus.text = string.Empty;
            _draw.text = string.Empty;
            style.display = _asset != null ? DisplayStyle.Flex : DisplayStyle.None;
            bool graphMode = _asset is DspGraphAsset;
            EnableInClassList("dxa-graph-transport", graphMode);
            _graphName.style.display = graphMode ? DisplayStyle.Flex : DisplayStyle.None;
            _graphState.style.display = _graphName.style.display;
            GraphBudgets.style.display = _graphName.style.display;
            bool cueMode = _asset is SfxCue;
            _clip.style.display = cueMode ? DisplayStyle.None : DisplayStyle.Flex;
            _loop.style.display = cueMode ? DisplayStyle.None : DisplayStyle.Flex;
            _series.style.display = cueMode ? DisplayStyle.Flex : DisplayStyle.None;
            _replay.style.display = cueMode ? DisplayStyle.Flex : DisplayStyle.None;
            _cueControls.style.display = cueMode ? DisplayStyle.Flex : DisplayStyle.None;
            _cueControls.Unbind();
            if (_asset is SfxCue cue)
            {
                UpdateCuePath(cue);
                _cueControls.TrackSerializedObjectValue(new SerializedObject(cue), _ =>
                {
                    if (cue != null && _asset == cue)
                    {
                        ValidateComparison();
                        UpdateCuePath(cue);
                        UpdatePlayButton();
                    }
                });
            }
            UpdateControls();
        }

        internal Toggle CreateGraphNodeBypassToggle(DspGraphNode node)
        {
            string nodeName = node.Name;
            Toggle bypass = new("Bypass") { value = _bypassedGraphNodes.Contains(nodeName), tooltip = "Pass this node's input through during wet graph audition." };
            bypass.SetEnabled(_asset is DspGraphAsset graph && CanBypassGraphNode(graph, nodeName));
            bypass.RegisterValueChangedCallback(change => TrySetGraphNodeBypassed(nodeName, change.newValue));
            bypass.userData = nodeName;
            _graphBypassToggle = bypass;
            return bypass;
        }

        internal Toggle CreateGraphNodeSoloToggle(DspGraphNode node)
        {
            string nodeName = node.Name;
            Toggle toggle = new("Solo")
            {
                value = string.Equals(_soloedGraphNode, nodeName, StringComparison.Ordinal),
                tooltip = "Hear only paths through this node in wet audition.",
            };
            toggle.SetEnabled(CanSoloGraphNode(_asset as DspGraphAsset, nodeName));
            toggle.RegisterValueChangedCallback(change => TrySetGraphNodeSolo(nodeName, change.newValue));
            toggle.userData = nodeName;
            _graphSoloToggle = toggle;
            return toggle;
        }

        internal DspGraphMeterTap GetGraphMeters(DspGraphAsset graph)
        {
            if (graph != _asset || _processor == null || _meterRevision == null || _dry.value || _recheck || _meterRevision.Number != _processor.ActiveRevision)
            {
                return null;
            }

            return _meterRevision.For(_processor.Channels)?.GraphMeters;
        }

        internal void RefreshGraphAudition()
        {
            _graphName.text = _asset is DspGraphAsset && _asset != null ? _asset.name : string.Empty;
            _graphName.tooltip = _graphName.text;

            if (_meterRevision != null && ContentHash() != _observedHash)
            {
                _meterRevision = null;
            }

            if (_soloedGraphNode != null && !CanSoloGraphNode(_asset as DspGraphAsset, _soloedGraphNode))
            {
                _ = TrySetGraphNodeSolo(_soloedGraphNode, false);
            }

            if (_asset is DspGraphAsset graph && 0 < _bypassedGraphNodes.Count)
            {
                bool pruned = 0 < _bypassedGraphNodes.RemoveWhere(nodeName => !CanBypassGraphNode(graph, nodeName));
                _recheck = _recheck || pruned;
                List<string> names = new(_bypassedGraphNodes.Count);
                foreach (DspGraphNode node in graph.Nodes)
                {
                    if (_bypassedGraphNodes.Contains(node?.Name))
                    {
                        names.Add(node.Name);
                    }
                }
                _graphBypassStatus.text = "Bypassed in audition: " + string.Join(", ", names);
            }
            _graphBypassStatus.style.display = 0 < _bypassedGraphNodes.Count ? DisplayStyle.Flex : DisplayStyle.None;
        }

        internal bool TryCreateAuditionGraph(DspGraphAsset graph, out DspGraph built, out int input, out int output, DspGraphMeterTap meters = null)
        {
            bool directAudition = graph == _asset;
            if (!graph.TryCreateGraph(directAudition ? _bypassedGraphNodes : null, out DspGraph candidate, out DspModuleFlattenResult flatten))
            {
                built = null;
                input = -1;
                output = -1;
                return false;
            }

            if (meters != null)
            {
                meters.Layout = candidate.Layout;
            }

            int start = flatten.InputNode;
            int end = flatten.OutputNode;
            if (directAudition && _soloedGraphNode != null)
            {
                if (!flatten.TryResolvePath(_soloedGraphNode, out int soloNode) || !candidate.TrySolo(start, end, soloNode, out start, out end, meters))
                {
                    built = null;
                    input = -1;
                    output = -1;
                    return false;
                }
            }

            built = candidate;
            input = start;
            output = end;
            return true;
        }

        private void Subscribe()
        {
            _detached = false;
            AssemblyReloadEvents.beforeAssemblyReload += OnBeforeAssemblyReload;
            EditorApplication.playModeStateChanged += ModeChanged;
            EditorApplication.projectChanged += QueueRecheck;
            Undo.undoRedoPerformed += QueueRecheck;
            AudioSettings.OnAudioConfigurationChanged += DeviceChanged;
        }

        private void Unsubscribe()
        {
            _detached = true;
            AudioSettings.OnAudioConfigurationChanged -= DeviceChanged;
            Undo.undoRedoPerformed -= QueueRecheck;
            EditorApplication.projectChanged -= QueueRecheck;
            EditorApplication.playModeStateChanged -= ModeChanged;
            AssemblyReloadEvents.beforeAssemblyReload -= OnBeforeAssemblyReload;
            StopOwnPreview();
            ReleaseWarmClips();
        }

        private void OnBeforeAssemblyReload()
        {
            StopOwnPreview();
            ReleaseWarmClips();
        }

        private void ReleaseWarmClips()
        {
            _resolver.ClearWarmClips();
            _compareResolver.ClearWarmClips();
            _lastClip = null;
            _shownClip = null;
        }

        private void ModeChanged(PlayModeStateChange change)
        {
            StopOwnPreview();
            if (change.IsExitingMode())
            {
                ReleaseWarmClips();
            }
        }

        private void DeviceChanged(bool deviceWasChanged)
        {
            if (_source != null)
            {
                StopOwnPreview();
                _status.text = "The audio device changed. Press Play to audition on the new device.";
            }
        }

        private void QueueRecheck()
        {
            _recheck = true;
        }

        private void ValidateComparison()
        {
            if (_baseline != null && (_asset is not SfxCue cue || cue == null || !_baseline.Matches(cue)))
            {
                _baseline = null;
                if (_comparison != null)
                {
                    StopOwnPreview();
                }
                _comparisonStatus.text = "Takes changed. Capture A again.";
                UpdatePlayButton();
            }
        }

        private void BeginTransport()
        {
            if (_playing != this)
            {
                StopCurrent();
            }
            StopOwnPreview();
            SfxAudition.Stop();
        }

        private void PlayNextTake()
        {
            if (_asset is not SfxCue cue || cue == null || !TryResolveTake(cue, out SfxPlayback playback))
            {
                StopOwnPreview();
                _status.text = "Add a playable take to audition this cue.";
                return;
            }

            bool loop = _seriesRemaining == 0 && cue.IsLooping;
            if (0 < _seriesRemaining)
            {
                --_seriesRemaining;
            }

            AudioClip clip = playback.Clip;
            if (PlayTake(cue, clip, playback, loop, bypass: false) && _comparison == null)
            {
                _lastClip = clip;
                _lastTake = playback;
                _lastLoop = loop;
            }
        }

        private bool TryResolveTake(SfxCue cue, out SfxPlayback playback)
        {
            Comparison settings = _comparison;
            return settings == null
                ? _resolver.TryResolve(cue, out playback)
                : _compareResolver.TryResolve(cue, settings.TakeRevision, settings.Variation, settings.PitchJitter, settings.Volume, settings.Gains, out playback);
        }

        private bool PlayTake(SfxCue cue, AudioClip clip, SfxPlayback playback, bool loop, bool bypass)
        {
            float pitch = bypass ? 1f : playback.Pitch;
            float volume = bypass ? playback.BaseVolume : playback.Volume;
            float cutoff = bypass ? 0f : playback.LowPassHertz;
            if (!StartClip(clip, playback.StartSeconds, pitch, volume, loop, cutoff))
            {
                return false;
            }

            _shownClip = clip;
            Pitch = pitch;
            Volume = volume;
            StartSeconds = playback.StartSeconds;
            _take.text = clip.name;
            _take.SetEnabled(true);
            _take.style.unityFontStyleAndWeight = FontStyle.Bold;
            double cents = 0f < pitch ? 1200d * Math.Log(pitch, 2d) : 0d;
            string level = 0f < volume ? $"{20d * Math.Log10(volume):+0.##;-0.##;0} dB" : "Muted";
            string filter = 0f < cutoff ? $"{cutoff:0} Hz" : "Off";
            _draw.text = $"Trim {playback.StartSeconds:0.###} s · Pitch {cents:+0.##;-0.##;0} cents · Voice level {level} · Low-pass {filter}";
            if (bypass)
            {
                _draw.text += " · Variation bypassed";
            }
            if (cue.FollowsTakeOf != null && !playback.FollowedTake)
            {
                _draw.text += " · No matching leader take in this preview. Drew from this cue.";
            }
            return true;
        }

        private bool StartClip(AudioClip clip, float trim, float pitch, float volume, bool loop, float lowPassHertz = 0f)
        {
            try
            {
                return BeginClip(clip, trim, pitch, volume, loop, lowPassHertz);
            }
            catch
            {
                StopOwnPreview();
                throw;
            }
        }

        private bool BeginClip(AudioClip clip, float trim, float pitch, float volume, bool loop, float lowPassHertz)
        {
            _lowPassHertz = lowPassHertz;
            _layout.Invalidate();
            _layout.Refresh();
            _maximumChannels = Math.Max(_layout.Channels, clip != null ? clip.channels : 1);
            _lastRevision = 0;
            _observedHash = ContentHash();
            _recheck = false;
            if (!TryPrepare(out DspAuditionProcessor.Revision revision, out string problem))
            {
                StopOwnPreview();
                _status.text = problem;
                return false;
            }

            if (!TryEnableSceneAudio(out SceneView enabled))
            {
                StopOwnPreview();
                _status.text = "Open a Scene view or enter Play Mode to audition.";
                return false;
            }

            if (enabled != null)
            {
                _enabledSceneAudio = enabled;
            }

            if (clip == null)
            {
                clip = CreateTone(_layout.SampleRate);
                _tone = clip;
            }

            if (_source == null)
            {
                GameObject host = EditorUtility.CreateGameObjectWithHideFlags("DxAudio DSP Audition", HideFlags.HideAndDontSave, typeof(AudioSource), typeof(DspAuditionFilter));
                _source = host.GetComponent<AudioSource>();
                _filter = host.GetComponent<DspAuditionFilter>();
                _source.playOnAwake = false;
                _source.spatialBlend = 0f;
                _source.bypassListenerEffects = true;
                _source.bypassReverbZones = true;
            }

            _source.loop = loop;
            _source.volume = volume;
            _source.pitch = pitch;
            _source.clip = clip;
            _source.time = trim;
            _processor = new DspAuditionProcessor(_layout.SampleRate, _layout.BlockSize, _maximumChannels);
            _processor.SetDry(_dry.value);
            _processor.SetMonitor(_volume.value);
            _processor.Publish(revision);
            _meterRevision = _asset is DspGraphAsset ? revision : null;
            _filter.SetProcessor(_processor.Process);
            _draftProblem = null;
            _playing = this;
            _startedAt = EditorApplication.timeSinceStartup;
            ShowPeak(0f);
            _status.text = "Starting audition…";
            _source.Play();
            EditorApplication.QueuePlayerLoopUpdate();
            UpdateControls();
            return true;
        }

        private void Tick()
        {
            ValidateComparison();
            if (_processor == null)
            {
                if (0 < _seriesRemaining && _nextStrikeAt <= EditorApplication.timeSinceStartup && !EditorApplication.isPaused)
                {
                    PlayNextTake();
                }
                UpdatePlayButton();
                UpdateStopButton();
                return;
            }

            if (_asset == null || _source == null || _source.clip == null)
            {
                StopOwnPreview();
                return;
            }

            if (_processor.ProcessedBlocks == 0 && StartupSeconds < EditorApplication.timeSinceStartup - _startedAt)
            {
                bool unsupported = 0 < _processor.UnsupportedChannels;
                bool failedEditMode = !unsupported && !EditorApplication.isPlaying;
                _editModeFailed = failedEditMode;
                StopOwnPreview();
                _status.text =
                    unsupported ? "This layout exceeds the DSP audition budget. Try a clip with fewer channels."
                    : failedEditMode ? "Unity sent no Edit Mode audio. Enter Play Mode to audition."
                    : "Unity sent no audio. Check that the scene has an active Audio Listener and audio is enabled.";
                return;
            }

            if (0 < _processor.ProcessedBlocks && 0 < _processor.UnsupportedChannels)
            {
                StopOwnPreview();
                _status.text = "The preview audio layout changed. Press Play to restart audition.";
                return;
            }

            if (0 < _processor.ProcessedBlocks && !_source.isPlaying && !EditorApplication.isPaused)
            {
                if (_seriesRemaining == 0)
                {
                    float peak = _asset is SfxCue ? _processor.PeakSinceStart : 0f;
                    StopOwnPreview();
                    ShowPeak(peak);
                }
                else
                {
                    ShowPeak(_processor.PeakSinceStart);
                    _filter.SetProcessor(null);
                    _processor = null;
                    _nextStrikeAt = EditorApplication.timeSinceStartup + SeriesGapSeconds;
                    _status.text = "Waiting for the next take…";
                    _take.style.unityFontStyleAndWeight = FontStyle.Normal;
                }
                return;
            }

            int hash = ContentHash();
            if (_recheck || hash != _observedHash)
            {
                _recheck = false;
                _observedHash = hash;
                bool prepared = TryPrepare(out DspAuditionProcessor.Revision revision, out _draftProblem);
                _processor.Publish(prepared ? revision : null);
                _meterRevision = prepared && _asset is DspGraphAsset ? revision : null;
            }

            int active = _processor.ActiveRevision;
            if (0 < active)
            {
                string mode = _dry.value ? "Dry" : "Wet";
                string text = _asset is SfxCue ? mode : $"{mode} · Playing revision {active}";
                if (_draftProblem != null)
                {
                    text += $". Draft pending. {_draftProblem}";
                }
                else if (active != _lastRevision)
                {
                    text += $". Applying revision {_lastRevision}…";
                }

                _status.text = text;
            }

            ShowPeak(_asset is SfxCue ? _processor.PeakSinceStart : _processor.Peak);
        }

        private void ShowPeak(float peak)
        {
            Peak = peak;
            _meter.value = Math.Min(1f, peak);
            _meter.title = 1f < peak ? PeakCaption + " · Above 0 dBFS" : PeakCaption;
        }

        private bool TryPrepare(out DspAuditionProcessor.Revision revision, out string problem)
        {
            SfxCue cue = _asset as SfxCue;
            DspGraphAsset graphAsset = cue != null ? cue.Graph : _asset as DspGraphAsset;
            DspChainAsset chainAsset = cue != null ? cue.Chain : _asset as DspChainAsset;
            DspAuditionProcessor.Path[] paths = new DspAuditionProcessor.Path[_maximumChannels];
            bool prepared = false;
            for (int channels = 1; channels <= _maximumChannels; ++channels)
            {
                DspGraph graph = null;
                DspChain chain = null;
                DspGraphMeterTap meters = null;
                if (graphAsset != null)
                {
                    if (graphAsset == _asset)
                    {
                        meters = new DspGraphMeterTap(_layout.SampleRate, new DspGraphSpectrumTap(_layout.SampleRate, MixMonitorPlayerMeter.SampleCount));
                    }

                    if (
                        !TryCreateAuditionGraph(graphAsset, out graph, out int input, out int output, meters)
                        || !graph.TryPrepare(_layout.SampleRate, _layout.BlockSize, channels, input, output)
                    )
                    {
                        continue;
                    }
                }

                if (chainAsset != null)
                {
                    chain = chainAsset.CreateChain();
                    if (!chain.TryPrepare(_layout.SampleRate, _layout.BlockSize, channels))
                    {
                        continue;
                    }
                }

                long latency = (long)(graph?.LatencySamples ?? 0) + (chain?.LatencySamples ?? 0);
                if (latency < 0 || DspGraph.MaximumPreparedBytes < latency * channels * sizeof(float))
                {
                    continue;
                }

                DspFilter lowPass = null;
                if (0f < _lowPassHertz)
                {
                    lowPass = new DspFilter { FrequencyHz = _lowPassHertz };
                    if (!lowPass.TryPrepare(_layout.SampleRate, _layout.BlockSize, channels))
                    {
                        continue;
                    }
                }

                paths[channels - 1] = new DspAuditionProcessor.Path(_layout.BlockSize, channels, chain, graph, lowPass, meters);
                prepared = true;
            }

            int currentChannels = _processor?.Channels ?? 0;
            if (!prepared || (0 < currentChannels && paths[currentChannels - 1] == null))
            {
                problem = "The current draft cannot play on this audio layout. Check the signal path and DSP budget.";
                revision = null;
                return false;
            }

            ++_lastRevision;
            problem = null;
            revision = new DspAuditionProcessor.Revision(_lastRevision, paths);
            return true;
        }

        private int ContentHash()
        {
            unchecked
            {
                if (_asset is DspChainAsset chain)
                {
                    return ChainHash(chain);
                }

                if (_asset is SfxCue cue)
                {
                    return ChainHash(cue.Chain) * 397 ^ GraphHash(cue.Graph);
                }
                return GraphHash(_asset as DspGraphAsset);
            }
        }

        private void UpdateControls()
        {
            bool needsPlayMode = _editModeFailed && !EditorApplication.isPlaying;
            if (needsPlayMode)
            {
                _status.text = "Edit Mode audio was unavailable. Try again or enter Play Mode.";
            }

            UpdatePlayButton();
            UpdateStopButton();
        }

        private void UpdateStopButton()
        {
            bool active = CanStop;
            _stop.SetEnabled(active);
            if (_asset is DspGraphAsset)
            {
                _graphState.text = active ? "Auditioning" : "Ready";
                _graphState.EnableInClassList("dxa-auditioning", active);
                _stop.EnableInClassList("dxa-auditioning", active);
            }
        }

        private void UpdatePlayButton()
        {
            bool needsSceneAudio = _source == null && !EditorApplication.isPlaying && !HasSceneAudio();
            SfxCue cue = _asset as SfxCue;
            bool play = CanPlay;
            bool series = play && cue != null;
            _play.text =
                cue != null ? "Play Cue"
                : needsSceneAudio ? "Play with Scene Audio"
                : "Play";
            _play.tooltip = needsSceneAudio ? "Enable Scene view audio until audition stops." : "Audition the selected asset.";
            _play.SetEnabled(play);
            _series.SetEnabled(series);
            _replay.SetEnabled(CanReplay);
            _capture.SetEnabled(series);
            _playA.SetEnabled(series && _baseline != null);
            _playB.SetEnabled(series && _baseline != null);
            _take.SetEnabled(_shownClip != null);
        }

        private void UpdateCuePath(SfxCue cue)
        {
            _signalPath.Clear();
            _take.text = _shownClip != null ? _shownClip.name : "Take";
            _signalPath.Add(_take);
            if (_showSettings != null)
            {
                AddPathStage(new Button(_showSettings) { text = "Playback settings" });
            }
            if (cue.Chain != null)
            {
                AddPathStage(new Button(() => _openAsset(cue.Chain)) { text = cue.Chain.name, tooltip = "Open the cue chain" });
            }
            if (cue.Graph != null)
            {
                AddPathStage(new Button(() => _openAsset(cue.Graph)) { text = cue.Graph.name, tooltip = "Open the cue graph" });
            }
            AddPathStage(new Label("Isolated preview output") { tooltip = "Player and scene mixer routing are bypassed." });
        }

        private void AddPathStage(VisualElement stage)
        {
            _signalPath.Add(new Label("→") { pickingMode = PickingMode.Ignore });
            _signalPath.Add(stage);
        }

        private sealed class Comparison
        {
            internal readonly SfxVariation Variation;
            internal readonly int TakeRevision;
            internal readonly float PitchJitter;
            internal readonly float Volume;
            internal readonly float[] Gains;

            private readonly AudioClip[] _clips;
            private readonly float[] _trims;
            private readonly int[] _recipeHashes;
            private readonly bool _loop;

            internal Comparison(SfxCue cue)
            {
                Variation = cue.Variation;
                TakeRevision = cue.TakeRevision;
                PitchJitter = cue.PitchJitter;
                Volume = cue.Volume;
                _loop = cue.IsLooping;
                _clips = new AudioClip[cue.Variants.Count];
                _trims = new float[_clips.Length];
                _recipeHashes = new int[_clips.Length];
                Gains = new float[cue.PlayableVariantCount];
                int playable = 0;
                for (int index = 0; index < _clips.Length; ++index)
                {
                    SfxVariant take = cue.Variants[index];
                    _clips[index] = take?.Clip;
                    _trims[index] = take?.StartTimeSeconds ?? 0f;
                    _recipeHashes[index] = RecipeHash(take?.Recipe);
                    if (take != null && take.IsPlayable)
                    {
                        Gains[playable++] = take.Gain;
                    }
                }
            }

            private static int RecipeHash(SfxRenderRecipe recipe)
            {
                if (recipe == null || !recipe.IsConfigured)
                {
                    return 0;
                }

                DspGraphAsset graph = recipe.Graph;
                HashCode hash = new();
                hash.Add(recipe.IsEnabled);
                hash.Add(graph != null ? graph.GetHashCode() : 0);
                hash.Add(DspWarmClipCache.ComputeGraphContentVersion(graph));
                hash.Add(recipe.Seed);
                hash.Add(recipe.LengthSeconds);
                hash.Add(recipe.ResolvedSampleRate);
                hash.Add(recipe.ResolvedChannels);
                hash.Add(recipe.AttenuationDecibels);
                IReadOnlyList<SfxRenderKnob> knobs = recipe.Knobs;
                int count = knobs != null ? knobs.Count : 0;
                hash.Add(count);
                for (int index = 0; index < count; ++index)
                {
                    hash.Add(knobs[index]);
                }

                return hash.ToHashCode();
            }

            internal bool Matches(SfxCue cue)
            {
                if (cue.Variants.Count != _clips.Length || cue.IsLooping != _loop || cue.PlayableVariantCount != Gains.Length)
                {
                    return false;
                }

                for (int index = 0; index < _clips.Length; ++index)
                {
                    SfxVariant take = cue.Variants[index];
                    if (_clips[index] != take?.Clip || !_trims[index].Equals(take?.StartTimeSeconds ?? 0f) || _recipeHashes[index] != RecipeHash(take?.Recipe))
                    {
                        return false;
                    }
                }

                return true;
            }
        }
    }
}
