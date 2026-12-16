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
    internal sealed class DspAuditionPanel : VisualElement
    {
        private const double StartupSeconds = 1.25d;
        private const double SeriesGapSeconds = 0.15d;
        private const int SeriesLength = 8;
        private const int DefaultSeed = 81;
        private const string PeakCaption = "Peak before monitor";
        private static readonly HashSet<DspGraphAsset> GraphHashVisited = new();
        private static DspAuditionPanel _playing;

        internal DspGraphBudgetBar GraphBudgets { get; } = new();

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
            _play = new Button(Play) { text = "Play" };
            _stop = new Button(StopAudition) { text = "Stop" };
            _graphSoloStatus = new Button(() => SetGraphNodeSolo(_soloedGraphNode, false))
            {
                name = "graph-solo-status",
                tooltip = "Clear Solo and hear all paths in wet audition.",
            };
            _graphSoloStatus.style.display = DisplayStyle.None;
            _series = new Button(PlaySeries) { text = "Play Series", tooltip = "Play eight sequential draws, with a short gap between takes." };
            _replay = new Button(Replay) { text = "Replay Last", tooltip = "Play the last Cue or Series draw again." };
            _capture = new Button(CaptureBaseline) { text = "Capture A", tooltip = "Save the cue's current playback settings for comparison." };
            _playA = new Button(() => PlayComparison(useBaseline: true)) { text = "Play A", tooltip = "Play the captured settings from the preview seed." };
            _playB = new Button(() => PlayComparison(useBaseline: false)) { text = "Play B", tooltip = "Play current settings from the same preview seed." };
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

            _clip.RegisterValueChangedCallback(_ => Stop());
            _seed.RegisterValueChangedCallback(_ => ResetSeed());
            _loop.RegisterValueChangedCallback(change =>
            {
                if (_source != null)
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
            _playing?.Stop();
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
            int index = graph.IndexOfNode(nodeName);
            return 0 <= index && graph.Nodes[index].Chain != null;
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

        internal void SetTarget(Object asset)
        {
            if (_asset == asset)
            {
                return;
            }

            Stop();
            ReleaseWarmClips();
            _asset = asset is DspChainAsset or DspGraphAsset or SfxCue ? asset : null;
            _bypassedGraphNodes.Clear();
            _graphSoloToggle = null;
            SetGraphNodeSolo(_soloedGraphNode, false);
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
            bypass.RegisterValueChangedCallback(change => SetGraphNodeBypassed(nodeName, change.newValue));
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
            toggle.RegisterValueChangedCallback(change => SetGraphNodeSolo(nodeName, change.newValue));
            _graphSoloToggle = toggle;
            return toggle;
        }

        internal void SetGraphNodeSolo(string nodeName, bool solo)
        {
            bool matchesCurrent = string.Equals(nodeName, _soloedGraphNode, StringComparison.Ordinal);
            if (solo ? matchesCurrent || !CanSoloGraphNode(_asset as DspGraphAsset, nodeName) : !matchesCurrent || nodeName == null)
            {
                return;
            }

            _soloedGraphNode = solo ? nodeName : null;
            _graphSoloStatus.text = solo ? "Solo: " + nodeName : string.Empty;
            _graphSoloStatus.style.display = solo ? DisplayStyle.Flex : DisplayStyle.None;
            if (!solo)
            {
                _graphSoloToggle?.SetValueWithoutNotify(false);
            }
            _recheck = true;
        }

        internal void SetGraphNodeBypassed(string nodeName, bool bypassed)
        {
            if (_asset is DspGraphAsset graph && CanBypassGraphNode(graph, nodeName) && (bypassed ? _bypassedGraphNodes.Add(nodeName) : _bypassedGraphNodes.Remove(nodeName)))
            {
                _recheck = true;
                RefreshGraphAudition();
            }
        }

        internal DspGraphMeterTap GetGraphMeters(DspGraphAsset graph)
        {
            if (graph != _asset || _processor == null || _meterRevision == null || _dry.value || _recheck || _meterRevision.Number != _processor.ActiveRevision)
            {
                return null;
            }

            return _meterRevision.For(_processor.Channels)?.GraphMeters;
        }

        internal bool IsGraphNodeBypassed(string name)
        {
            return _bypassedGraphNodes.Contains(name);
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
                SetGraphNodeSolo(_soloedGraphNode, false);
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

        internal void Stop()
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

        private void StopAudition()
        {
            if (SfxAudition.IsPlaying(_asset))
            {
                SfxAudition.Stop();
            }
            Stop();
        }

        private void Subscribe()
        {
            AssemblyReloadEvents.beforeAssemblyReload += OnBeforeAssemblyReload;
            EditorApplication.playModeStateChanged += ModeChanged;
            EditorApplication.projectChanged += QueueRecheck;
            Undo.undoRedoPerformed += QueueRecheck;
            AudioSettings.OnAudioConfigurationChanged += DeviceChanged;
        }

        private void Unsubscribe()
        {
            AudioSettings.OnAudioConfigurationChanged -= DeviceChanged;
            Undo.undoRedoPerformed -= QueueRecheck;
            EditorApplication.projectChanged -= QueueRecheck;
            EditorApplication.playModeStateChanged -= ModeChanged;
            AssemblyReloadEvents.beforeAssemblyReload -= OnBeforeAssemblyReload;
            Stop();
            ReleaseWarmClips();
        }

        private void OnBeforeAssemblyReload()
        {
            Stop();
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
            Stop();
            if (change.IsExitingMode())
            {
                ReleaseWarmClips();
            }
        }

        private void DeviceChanged(bool deviceWasChanged)
        {
            if (_source != null)
            {
                Stop();
                _status.text = "The audio device changed. Press Play to audition on the new device.";
            }
        }

        private void QueueRecheck()
        {
            _recheck = true;
        }

        private void Play()
        {
            BeginTransport();
            if (_asset is SfxCue)
            {
                PlayNextTake();
                return;
            }

            StartClip(_clip.value as AudioClip, 0f, 1f, 1f, _loop.value);
        }

        private void PlaySeries()
        {
            BeginTransport();
            _seriesRemaining = SeriesLength;
            PlayNextTake();
        }

        private void CaptureBaseline()
        {
            if (_asset is SfxCue cue && cue != null && cue.IsPlayable)
            {
                _baseline = new Comparison(cue);
                _comparisonStatus.text = "A captured";
                UpdatePlayButton();
            }
        }

        private void PlayComparison(bool useBaseline)
        {
            ValidateComparison();
            if (_baseline == null || _asset is not SfxCue cue || cue == null)
            {
                return;
            }

            BeginTransport();
            _comparison = useBaseline ? _baseline : new Comparison(cue);
            _compareResolver.Reset(_seed.value);
            _seriesRemaining = SeriesLength;
            _comparisonStatus.text = useBaseline ? "Playing A" : "Playing B";
            PlayNextTake();
        }

        private void ValidateComparison()
        {
            if (_baseline != null && (_asset is not SfxCue cue || cue == null || !_baseline.Matches(cue)))
            {
                _baseline = null;
                if (_comparison != null)
                {
                    Stop();
                }
                _comparisonStatus.text = "Takes changed. Capture A again.";
                UpdatePlayButton();
            }
        }

        private void Replay()
        {
            BeginTransport();
            if (_asset is SfxCue cue && _lastClip != null)
            {
                PlayTake(cue, _lastClip, _lastTake, _lastLoop, _bypassVariation.value);
            }
        }

        private void ResetSeed()
        {
            Stop();
            _resolver.Reset(_seed.value);
            _lastTake = new();
            _lastClip = null;
            _shownClip = null;
            _take.text = "Take";
            _draw.text = string.Empty;
            UpdateControls();
        }

        private void BeginTransport()
        {
            if (_playing != this)
            {
                StopCurrent();
            }
            Stop();
            SfxAudition.Stop();
        }

        private void PlayNextTake()
        {
            if (_asset is not SfxCue cue || cue == null || !TryResolveTake(cue, out SfxPlayback playback))
            {
                Stop();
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
            _lowPassHertz = lowPassHertz;
            _layout.Invalidate();
            _layout.Refresh();
            _maximumChannels = Math.Max(_layout.Channels, clip != null ? clip.channels : 1);
            _lastRevision = 0;
            _observedHash = ContentHash();
            _recheck = false;
            if (!TryPrepare(out DspAuditionProcessor.Revision revision, out string problem))
            {
                Stop();
                _status.text = problem;
                return false;
            }

            if (!TryEnableSceneAudio(out SceneView enabled))
            {
                Stop();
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
                Stop();
                return;
            }

            if (_processor.ProcessedBlocks == 0 && StartupSeconds < EditorApplication.timeSinceStartup - _startedAt)
            {
                bool unsupported = 0 < _processor.UnsupportedChannels;
                bool failedEditMode = !unsupported && !EditorApplication.isPlaying;
                _editModeFailed = failedEditMode;
                Stop();
                _status.text =
                    unsupported ? "This layout exceeds the DSP audition budget. Try a clip with fewer channels."
                    : failedEditMode ? "Unity sent no Edit Mode audio. Enter Play Mode to audition."
                    : "Unity sent no audio. Check that the scene has an active Audio Listener and audio is enabled.";
                return;
            }

            if (0 < _processor.ProcessedBlocks && 0 < _processor.UnsupportedChannels)
            {
                Stop();
                _status.text = "The preview audio layout changed. Press Play to restart audition.";
                return;
            }

            if (0 < _processor.ProcessedBlocks && !_source.isPlaying && !EditorApplication.isPaused)
            {
                if (_seriesRemaining == 0)
                {
                    float peak = _asset is SfxCue ? _processor.PeakSinceStart : 0f;
                    Stop();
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
            bool active = _source != null || SfxAudition.IsPlaying(_asset);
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
            bool idle = _source == null && _seriesRemaining == 0;
            bool playable = cue != null && cue.IsPlayable;
            _play.text =
                cue != null ? "Play Cue"
                : needsSceneAudio ? "Play with Scene Audio"
                : "Play";
            _play.tooltip = needsSceneAudio ? "Enable Scene view audio until audition stops." : "Audition the selected asset.";
            _play.SetEnabled(_asset != null && idle && (cue == null || playable));
            _series.SetEnabled(idle && playable);
            _replay.SetEnabled(idle && _lastClip != null);
            _capture.SetEnabled(idle && playable);
            _playA.SetEnabled(idle && playable && _baseline != null);
            _playB.SetEnabled(idle && playable && _baseline != null);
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
