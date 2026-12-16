namespace WallstopStudios.DxAudio.Editor
{
    using System;
    using System.Collections.Generic;
    using UnityEditor;
    using UnityEditor.UIElements;
    using UnityEngine;
    using UnityEngine.UIElements;
    using static DxAudioValidation;
    using Object = UnityEngine.Object;

    /// <summary>Browse and audition DxAudio assets and edit the current signal graph in the Unity editor.</summary>
    public sealed class DxAudioAuthoringWindow : EditorWindow
    {
        private static readonly Type[] AssetTypes =
        {
            typeof(DspGraphAsset),
            typeof(DspChainAsset),
            typeof(DspEffectAsset),
            typeof(SfxCue),
            typeof(MusicTrack),
            typeof(MusicDuck),
            typeof(SfxLibrary),
            typeof(MusicLibrary),
        };

        /// <summary>Asset shown in the work area, including an unsaved asset or scene mix bus.</summary>
        public Object SelectedAsset => _target;

        /// <summary>Matching project assets in display order. This view updates with the search.</summary>
        public IReadOnlyList<Object> Results { get; private set; }

        /// <summary>Current search text.</summary>
        public string FilterText => _search?.value ?? string.Empty;

        /// <summary>Audition controls for the asset in the work area.</summary>
        public DspAuditionPanel Audition => _audition;

        /// <summary>Index of the graph node shown in the inspector, or -1.</summary>
        public int SelectedNode => _selectedNode;

        /// <summary>Index of the graph wire shown in the inspector, or -1.</summary>
        public int SelectedEdge => _selectedEdge;

        /// <summary>Translation of the graph canvas in panel points.</summary>
        public Vector2 Pan => _canvas != null ? _canvas.Pan : Vector2.zero;

        /// <summary>View scale of the current graph, or zero outside the graph view.</summary>
        public float Zoom => _canvas != null ? _canvas.ViewZoom : 0f;

        /// <summary>Number of steps back to the root graph.</summary>
        public int ModuleDepth => _modulePath.Count;

        /// <summary>The latest feedback from a graph operation.</summary>
        public string Status => _status?.text ?? string.Empty;

        [SerializeField]
        private Object _target;

        private readonly List<Object> _assets = new();
        private readonly List<Object> _matches = new();
        private readonly Dictionary<Object, List<Finding>> _browserProblems = new();
        private readonly List<DspGraphAsset> _modulePath = new();
        private readonly Dictionary<DspGraphAsset, int> _moduleUsage = new();
        private ToolbarSearchField _search;
        private ListView _list;
        private VisualElement _work;
        private ScrollView _details;
        private DxAudioInspectorUi.ProblemList _graphProblems;
        private Label _status;
        private Label _problemCount;
        private Label _moduleUsageLabel;
        private DspAuditionPanel _audition;
        private DspGraphAsset _graph;
        private DspGraphEdits _edits;
        private DspGraphCanvas _canvas;
        private DspGraphSpectrumView _spectrum;
        private DspGraph _prepared;
        private int _selectedNode = -1;
        private int _selectedEdge = -1;

        /// <summary>Show an asset in the shared Authoring window. Pass a zero-based chain slot to reveal that stage.</summary>
        /// <remarks>With no argument, keep the existing selection. Call this on the editor thread.</remarks>
        public static DxAudioAuthoringWindow ShowAsset(Object asset = null, int chainSlot = -1)
        {
            if (!ReferenceEquals(asset, null) && !CanShow(asset))
            {
                throw new ArgumentException("Choose a DxAudio asset or scene mix bus.", nameof(asset));
            }
            if (chainSlot < -1 || (0 <= chainSlot && (asset is not DspChainAsset chain || chain.Count <= chainSlot)))
            {
                throw new ArgumentOutOfRangeException(nameof(chainSlot));
            }

            DxAudioAuthoringWindow window = GetWindow<DxAudioAuthoringWindow>();
            window.titleContent = new GUIContent("DxAudio Authoring");
            window.minSize = new Vector2(680, 400);
            window.Show();
            if (window._work == null)
            {
                window.CreateGUI();
            }
            if (asset != null)
            {
                window.SetTarget(asset);
                if (0 <= chainSlot)
                {
                    window.rootVisualElement.schedule.Execute(() =>
                    {
                        if (window != null && asset != null && window._target == asset)
                        {
                            window._work.Q<DspChainRack>()?.RevealStage(chainSlot);
                        }
                    });
                }
            }
            return window;
        }

        internal static void Open(Object asset)
        {
            _ = ShowAsset(asset);
        }

        internal static void CollectAssets(List<Object> assets)
        {
            assets.Clear();
            HashSet<Object> seen = new();
            foreach (Type type in AssetTypes)
            {
                foreach (string guid in AssetDatabase.FindAssets($"t:{type.Name}"))
                {
                    string path = AssetDatabase.GUIDToAssetPath(guid);
                    foreach (Object item in AssetDatabase.LoadAllAssetsAtPath(path))
                    {
                        if (item != null && type.IsInstanceOfType(item) && seen.Add(item))
                        {
                            assets.Add(item);
                        }
                    }
                }
            }

            assets.Sort(
                (left, right) =>
                {
                    int byName = StringComparer.OrdinalIgnoreCase.Compare(left.name, right.name);
                    return byName == 0 ? StringComparer.Ordinal.Compare(AssetDatabase.GetAssetPath(left), AssetDatabase.GetAssetPath(right)) : byName;
                }
            );
        }

        internal static void NewAssetMenu(Action<Object> select)
        {
            void CreateAsset<T>(string name)
                where T : ScriptableObject
            {
                string path = EditorUtility.SaveFilePanelInProject($"Create {name}", name, "asset", string.Empty);
                if (string.IsNullOrEmpty(path))
                {
                    return;
                }

                T asset = CreateInstance<T>();
                AssetDatabase.CreateAsset(asset, AssetDatabase.GenerateUniqueAssetPath(path));
                select(asset);
            }

            GenericMenu menu = new();
            menu.AddItem(new GUIContent("DSP Graph"), false, () => CreateAsset<DspGraphAsset>("DSP Graph"));
            menu.AddItem(new GUIContent("DSP Chain"), false, () => CreateAsset<DspChainAsset>("DSP Chain"));
            menu.AddItem(new GUIContent("DSP Effect/Bit Crusher"), false, () => CreateAsset<DspBitCrusherAsset>("Bit Crusher"));
            menu.AddItem(new GUIContent("DSP Effect/Compressor"), false, () => CreateAsset<DspCompressorAsset>("Compressor"));
            menu.AddItem(new GUIContent("DSP Effect/Distortion"), false, () => CreateAsset<DspDistortionAsset>("Distortion"));
            menu.AddItem(new GUIContent("DSP Effect/Filter"), false, () => CreateAsset<DspFilterAsset>("Filter"));
            menu.AddItem(new GUIContent("DSP Effect/Limiter"), false, () => CreateAsset<DspLimiterAsset>("Limiter"));
            menu.AddItem(new GUIContent("DSP Effect/Pitch Shifter"), false, () => CreateAsset<DspPitchShifterAsset>("Pitch Shifter"));
            menu.AddSeparator(string.Empty);
            menu.AddItem(new GUIContent("SFX Cue"), false, () => CreateAsset<SfxCue>("SFX Cue"));
            menu.AddItem(new GUIContent("SFX Library"), false, () => CreateAsset<SfxLibrary>("SFX Library"));
            menu.AddItem(new GUIContent("Music Track"), false, () => CreateAsset<MusicTrack>("Music Track"));
            menu.AddItem(new GUIContent("Music Library"), false, () => CreateAsset<MusicLibrary>("Music Library"));
            menu.AddItem(new GUIContent("Music Duck"), false, () => CreateAsset<MusicDuck>("Music Duck"));
            menu.ShowAsContext();
        }

        [MenuItem("Tools/Wallstop Studios/DxAudio/Authoring")]
        private static void OpenWindow()
        {
            Object selected = Selection.activeObject;
            if (selected is GameObject gameObject && gameObject != null)
            {
                selected = gameObject.GetComponent<AudioMixBus>();
            }

            Open(CanShow(selected) ? selected : null);
        }

        private static bool CanShow(Object asset)
        {
            return asset != null && (asset is DspGraphAsset or DspChainAsset || DxAudioAssetDetails.Supports(asset));
        }

        private static string TypeLabel(Object asset)
        {
            if (asset == null)
            {
                return string.Empty;
            }

            return ObjectNames.NicifyVariableName(asset.GetType().Name).Replace(" Asset", string.Empty);
        }

        private static string DisplayNodeName(string name)
        {
            return string.IsNullOrEmpty(name) ? "Unassigned" : name;
        }

        private static PopupField<string> NodeSelector(string label, List<string> names, string current)
        {
            PopupField<string> field = new(label, names, Mathf.Max(0, names.IndexOf(current)), DisplayNodeName, DisplayNodeName);
            // In the default 260 px pane, the standard label width clips the digits in names like "Branch 03".
            field.labelElement.style.minWidth = 72;
            field.tooltip = DisplayNodeName(field.value);
            field.RegisterValueChangedCallback(evt => field.tooltip = DisplayNodeName(evt.newValue));
            return field;
        }

        /// <summary>Filter the browser by name or type. The work area keeps its current asset.</summary>
        public void Search(string query)
        {
            _search.SetValueWithoutNotify(query ?? string.Empty);
            Filter();
        }

        /// <summary>Show a project asset, an unsaved asset or a scene mix bus. A rejected selection leaves playback alone.</summary>
        public bool TrySelect(Object target)
        {
            if (!CanShow(target))
            {
                return false;
            }

            SetTarget(target);
            return true;
        }

        /// <summary>Select a node by its exact name and show it in the inspector.</summary>
        public bool TrySelectNode(string nodeName)
        {
            return _graph != null && _edits != null && TrySelectNode(_edits.Resolve(nodeName));
        }

        /// <summary>Select a node by index. Pass add to extend the current selection.</summary>
        public bool TrySelectNode(int index, bool add = false)
        {
            EnsureGraphCurrent();
            if (_graph == null || _canvas == null || index < 0 || _graph.NodeCount <= index || _graph.Nodes[index] == null)
            {
                return false;
            }

            _canvas.SelectNode(index, add);
            return true;
        }

        /// <summary>Test whether a node is part of the current selection.</summary>
        public bool IsNodeSelected(int index)
        {
            EnsureGraphCurrent();
            return _graph != null && _canvas != null && _canvas.IsNodeSelected(index);
        }

        /// <summary>Select a connection by its index in the graph.</summary>
        public bool TrySelectEdge(int index)
        {
            EnsureGraphCurrent();
            if (_graph == null || _canvas == null || index < 0 || _graph.EdgeCount <= index || _graph.Edges[index] == null)
            {
                return false;
            }

            _canvas.SelectEdge(index);
            return true;
        }

        /// <summary>Select the next wire on a port, cycling through its visible connections.</summary>
        public bool TrySelectNextWire(int node, bool output)
        {
            EnsureGraphCurrent();
            return _graph != null && _canvas != null && 0 <= node && node < _graph.NodeCount && _canvas.SelectNextWire(node, output);
        }

        /// <summary>Clear graph selection. FrameSelection then fits the whole graph.</summary>
        public void ClearGraphSelection()
        {
            EnsureGraphCurrent();
            if (_graph != null)
            {
                _canvas?.SelectNode(-1);
            }
        }

        /// <summary>Set the canvas position in panel points and the scale within the zoom limits.</summary>
        public bool TrySetView(Vector2 pan, float zoom)
        {
            return _graph != null && _canvas != null && _canvas.TrySetView(pan, zoom);
        }

        /// <summary>Frame the selected nodes or wire. With no selection, fit the graph.</summary>
        public void FrameSelection()
        {
            EnsureGraphCurrent();
            _canvas?.FrameSelection();
        }

        /// <summary>Arrange nodes by their connections. Undo restores the previous positions.</summary>
        public void Arrange()
        {
            EnsureGraphCurrent();
            _canvas?.Arrange();
        }

        /// <summary>Separate overlapping nodes in the current graph.</summary>
        public void SpaceNodes()
        {
            EnsureGraphCurrent();
            _canvas?.SpaceNodes();
        }

        /// <summary>Enter a module in the current graph and keep the breadcrumb path.</summary>
        public bool TryOpenModule(int index)
        {
            if (_graph == null || index < 0 || _graph.NodeCount <= index)
            {
                return false;
            }

            DspGraphAsset module = _graph.Nodes[index]?.Module;
            if (module == null || module == _graph)
            {
                return false;
            }

            OpenModule(module);
            return true;
        }

        /// <summary>Follow a graph breadcrumb. Zero returns to the root.</summary>
        public bool TryReturnToGraph(int depth)
        {
            if (depth < 0 || _modulePath.Count <= depth || _modulePath[depth] == null)
            {
                return false;
            }

            BackToModule(depth);
            return true;
        }

        /// <summary>Scroll to the selected cue's playback variation and focus its first field.</summary>
        /// <returns>False if the target is not a cue or its inspector has not finished binding.</returns>
        public bool TryShowPlaybackSettings()
        {
            if (_target is not SfxCue cue || cue == null || _work == null)
            {
                return false;
            }

            VisualElement variation = _work.Q<VisualElement>("DxAudioSfxVariation");
            VisualElement field = variation?.Q<VisualElement>(className: "unity-base-field");
            ScrollView scroll = variation?.GetFirstAncestorOfType<ScrollView>();
            if (field == null || scroll == null || scroll.panel == null)
            {
                return false;
            }

            scroll.ScrollTo(variation);
            field.Focus();
            return true;
        }

        /// <summary>Build the editor window. Unity invokes this when the window opens.</summary>
        public void CreateGUI()
        {
            if (_work != null && _work.parent != null && _work.panel != null)
            {
                return;
            }

            Results = _matches.AsReadOnly();
            VisualElement root = rootVisualElement;
            root.Clear();
            DxAudioEditorTheme.Apply(root);

            Toolbar toolbar = new();
            toolbar.Add(new ToolbarButton(NewAssetMenu) { text = "Create" });
            toolbar.Add(
                new ToolbarButton(() =>
                {
                    if (_target != null)
                    {
                        EditorGUIUtility.PingObject(_target);
                    }
                })
                {
                    text = "Ping Asset",
                }
            );
            toolbar.Add(
                new ToolbarButton(() =>
                {
                    if (_target != null && AssetDatabase.Contains(_target))
                    {
                        AssetDatabase.SaveAssetIfDirty(_target);
                    }
                })
                {
                    text = "Save Asset",
                }
            );
            _problemCount = new Label() { tooltip = "Visible problems on the selected asset" };
            toolbar.Add(_problemCount);
            root.Add(toolbar);

            TwoPaneSplitView body = new(0, 210, TwoPaneSplitViewOrientation.Horizontal);
            body.style.flexGrow = 1;
            body.style.minHeight = 0;
            root.Add(body);

            VisualElement browser = new();
            browser.style.minWidth = 145;
            browser.AddToClassList("dxa-authoring-browser");
            _search = new ToolbarSearchField { tooltip = "Search DxAudio assets by name or type" };
            _search.style.marginTop = 4;
            _search.style.marginBottom = 4;
            _search.RegisterValueChangedCallback(_ => Filter());
            browser.Add(_search);
            _list = new ListView
            {
                itemsSource = _matches,
                fixedItemHeight = 24f,
                makeItem = () => DxAudioInspectorUi.Row(),
                bindItem = BindAsset,
            };
            _list.AddToClassList("dxaudio-assets");
            _list.style.flexGrow = 1;
#if UNITY_2022_3_OR_NEWER
            _list.selectionChanged += OnAssetSelected;
#else
            _list.onSelectionChange += OnAssetSelected;
#endif
            browser.Add(_list);
            body.Add(browser);

            VisualElement content = new();
            content.style.minWidth = 0;
            _work = new VisualElement();
            _work.style.flexGrow = 1;
            _work.style.minHeight = 0;
            content.Add(_work);
            _status = new Label();
            _status.style.whiteSpace = WhiteSpace.Normal;
            content.Add(_status);
            _audition = new DspAuditionPanel(SetTarget, () => TryShowPlaybackSettings());
            content.Add(_audition);
            body.Add(content);

            RefreshAssets();
            if (_target != null)
            {
                ShowTarget();
            }
        }

        private void OnEnable()
        {
            EditorApplication.projectChanged += RefreshAssets;
            Undo.undoRedoPerformed += GraphChanged;
            DxAudioProblemSettings.Changed += RefreshGraph;
        }

        private void OnDisable()
        {
            EditorApplication.projectChanged -= RefreshAssets;
            Undo.undoRedoPerformed -= GraphChanged;
            DxAudioProblemSettings.Changed -= RefreshGraph;
            if (_edits != null)
            {
                _edits.Changed -= GraphChanged;
            }

            _audition?.StopOwnPreview();
        }

        private void BindAsset(VisualElement row, int index)
        {
            row.Clear();
            Object asset = _matches[index];
            string type = TypeLabel(asset);
            if (asset == null)
            {
                DxAudioInspectorUi.AddText(row, "Deleted asset");
                return;
            }

            row.style.paddingLeft = 6;
            row.tooltip = AssetDatabase.GetAssetPath(asset);
            Severity highest = Severity.Off;
            DxAudioProblemSettings settings = DxAudioProblemSettings.instance;
            foreach (Finding finding in AssetProblems(asset))
            {
                Severity severity = settings.SeverityFor(finding.Rule);
                if ((int)severity < (int)highest && settings.IsVisible(finding))
                {
                    highest = severity;
                }
            }

            if (highest != Severity.Off)
            {
                row.Add(DxAudioInspectorUi.ProblemList.Badge(highest));
            }

            Label entry = DxAudioInspectorUi.AddText(row, $"{asset.name}  ·  {type}");
            entry.enableRichText = false;
            entry.AddToClassList("dxa-authoring-entry");
        }

        private List<Finding> AssetProblems(Object asset)
        {
            if (!_browserProblems.TryGetValue(asset, out List<Finding> findings))
            {
                findings = DxAudioValidation.FindAsset(asset);
                _browserProblems[asset] = findings;
            }

            return findings;
        }

        private void UpdateProblemCount()
        {
            if (_problemCount == null)
            {
                return;
            }

            int visible = _target == null ? 0 : AssetProblems(_target).FindAll(DxAudioProblemSettings.instance.IsVisible).Count;
            _problemCount.text = visible == 1 ? "1 problem" : $"{visible} problems";
            _problemCount.style.display = visible == 0 ? DisplayStyle.None : DisplayStyle.Flex;
        }

        private void RefreshAssets()
        {
            if (_list == null)
            {
                return;
            }

            _browserProblems.Clear();
            _moduleUsage.Clear();
            CollectAssets(_assets);
            Filter();
            if (_target == null)
            {
                ShowTarget();
            }
            else
            {
                UpdateProblemCount();
                RefreshModuleUsage();
                _audition?.RefreshGraphAudition();
            }
        }

        private void Filter()
        {
            string query = _search.value.Trim();
            _matches.Clear();
            foreach (Object asset in _assets)
            {
                if (
                    asset != null
                    && (0 <= asset.name.IndexOf(query, StringComparison.OrdinalIgnoreCase) || 0 <= TypeLabel(asset).IndexOf(query, StringComparison.OrdinalIgnoreCase))
                )
                {
                    _matches.Add(asset);
                }
            }

            _list.Rebuild();
            UpdateBrowserSelection();
        }

        private void UpdateBrowserSelection()
        {
            _list.SetSelectionWithoutNotify(_target == null || !_matches.Contains(_target) ? Array.Empty<int>() : new[] { _matches.IndexOf(_target) });
        }

        private void OnAssetSelected(IEnumerable<object> selected)
        {
            foreach (object item in selected)
            {
                if (item is Object asset && asset != null)
                {
                    SetTarget(asset);
                    break;
                }
            }
        }

        private void SetTarget(Object asset)
        {
            SetTarget(asset, keepModulePath: false);
        }

        private void SetTarget(Object asset, bool keepModulePath)
        {
            if (_target == asset)
            {
                return;
            }

            if (!keepModulePath)
            {
                _modulePath.Clear();
            }

            _target = asset;
            if (_work != null)
            {
                UpdateBrowserSelection();
                ShowTarget();
            }
        }

        private void ShowTarget()
        {
            if (_edits != null)
            {
                _edits.Changed -= GraphChanged;
            }

            _selectedNode = -1;
            _selectedEdge = -1;
            _canvas = null;
            _spectrum = null;
            _graph = _target as DspGraphAsset;
            _edits = null;
            _work.Unbind();
            _work.Clear();
            _graphProblems = null;
            _moduleUsageLabel = null;
            Report(string.Empty);
            _work.parent.EnableInClassList("dxa-graph-workspace", _graph != null);
            _audition.SetTarget(_target);
            if (_graph == null)
            {
                UpdateProblemCount();
            }

            if (_target == null)
            {
                _work.Add(new HelpBox("Select an audio asset or create a DSP graph or chain.", HelpBoxMessageType.Info));
                return;
            }

            if (_graph != null)
            {
                ShowGraph();
                return;
            }

            ScrollView scroll = new();
            scroll.style.flexGrow = 1;
            _work.Add(scroll);
            _work.TrackSerializedObjectValue(new SerializedObject(_target), _ => RefreshGraph());
            if (_target is DspChainAsset chain)
            {
                scroll.Add(new DspChainRack(chain));
            }
            else
            {
                scroll.Add(DxAudioAssetDetails.Build(_target, SetTarget));
            }
        }

        private void OpenModule(DspGraphAsset module)
        {
            if (module == null || module == _graph)
            {
                return;
            }

            int ancestor = _modulePath.IndexOf(module);
            if (0 <= ancestor)
            {
                BackToModule(ancestor);
                return;
            }

            _modulePath.Add(_graph);
            SetTarget(module, keepModulePath: true);
        }

        private void BackToModule(int index)
        {
            DspGraphAsset graph = _modulePath[index];
            _modulePath.RemoveRange(index, _modulePath.Count - index);
            SetTarget(graph, keepModulePath: true);
        }

        private int ModuleUsage(DspGraphAsset module)
        {
            if (_moduleUsage.TryGetValue(module, out int count))
            {
                return count;
            }

            foreach (Object asset in _assets)
            {
                if (!(asset is DspGraphAsset graph) || graph == null || graph == module)
                {
                    continue;
                }

                foreach (DspGraphNode node in graph.Nodes)
                {
                    if (node != null && node.Module == module)
                    {
                        ++count;
                        break;
                    }
                }
            }

            _moduleUsage.Add(module, count);
            return count;
        }

        private void RefreshModuleUsage()
        {
            if (_moduleUsageLabel != null)
            {
                int count = ModuleUsage(_graph);
                _moduleUsageLabel.text = count == 1 ? "Used by 1 graph" : $"Used by {count} graphs";
            }
        }

        private void GraphChanged()
        {
            _moduleUsage.Clear();
            RefreshGraph();
        }

        private void ShowGraph()
        {
            if (_modulePath.Count != 0)
            {
                Toolbar breadcrumbs = new() { name = "DxAudioModuleBreadcrumbs" };
                for (int index = 0; index < _modulePath.Count; ++index)
                {
                    DspGraphAsset graph = _modulePath[index];
                    if (graph != null)
                    {
                        int parent = index;
                        breadcrumbs.Add(new ToolbarButton(() => BackToModule(parent)) { text = graph.name });
                    }
                }

                breadcrumbs.Add(new Label(_graph.name));
                breadcrumbs.Add(new ToolbarSpacer { flex = true });
                _moduleUsageLabel = new Label();
                breadcrumbs.Add(_moduleUsageLabel);
                _work.Add(breadcrumbs);
            }

            _edits = new DspGraphEdits(_graph);
            _edits.Changed += GraphChanged;
            TwoPaneSplitView split = new(1, 260, TwoPaneSplitViewOrientation.Horizontal);
            split.style.flexGrow = 1;
            split.style.minHeight = 0;
            _work.Add(split);

            VisualElement graphArea = new();
            graphArea.style.minWidth = 160;
            graphArea.style.minHeight = 0;
            _canvas = new DspGraphCanvas(_graph, _edits, _audition, SelectNode, SelectEdge, Report, OpenModule);
            _canvas.ChainChanged = RefreshGraph;
            graphArea.Add(_canvas);

            VisualElement strip = new() { name = "DxAudioGraphProblems" };
            strip.AddToClassList("dxaudio-graph-problems");
            Label title = new("Problems");
            title.AddToClassList("dxaudio-graph-title");
            strip.Add(title);
            ScrollView problems = new();
            problems.style.maxHeight = 116f;
            _graphProblems = new DxAudioInspectorUi.ProblemList(Array.Empty<Finding>(), "No active problems.", actionLabel: "Show in Graph");
            problems.Add(_graphProblems);
            strip.Add(problems);
            graphArea.Add(strip);
            split.Add(graphArea);
            _details = new ScrollView();
            _details.AddToClassList("dxa-graph-inspector");
            _details.style.minWidth = 200;
            _details.contentContainer.style.paddingLeft = 8;
            _details.contentContainer.style.paddingRight = 8;
            _details.contentContainer.style.paddingTop = 8;
            split.Add(_details);

            _work.TrackSerializedObjectValue(new SerializedObject(_graph), _ => RefreshGraph());
            RefreshGraph();
        }

        private void SelectNode(int index)
        {
            _selectedNode = index;
            _selectedEdge = -1;
            BuildGraphDetails();
        }

        private void SelectEdge(int index)
        {
            _selectedNode = -1;
            _selectedEdge = index;
            BuildGraphDetails();
        }

        private void EnsureGraphCurrent()
        {
            if (_graph != null && _canvas != null && _canvas.IsStale)
            {
                RefreshGraph();
            }
        }

        private void RefreshGraph()
        {
            _browserProblems.Clear();
            if (_graph == null || _canvas == null)
            {
                RefreshProblemBadges();
                return;
            }

            if (_graph.NodeCount <= _selectedNode)
            {
                _selectedNode = -1;
            }

            if (_graph.EdgeCount <= _selectedEdge)
            {
                _selectedEdge = -1;
            }

            _audition.RefreshGraphAudition();
            _canvas.Refresh();
            RefreshModuleUsage();
            List<DxAudioValidation.Finding> findings = new();
            List<Action> fixes = new();
            DxAudioProblemSettings settings = DxAudioProblemSettings.instance;
            _prepared = DxAudioValidation.CollectGraph(_graph, (node, edge, finding) =>
            {
                findings.Add(finding);
                fixes.Add(0 <= node || 0 <= edge ? () => FocusFinding(node, edge) : null);
                if (0 <= node && settings.IsVisible(finding))
                {
                    _canvas.MarkProblem(node, settings.SeverityFor(finding.Rule), finding.Label);
                }
            });
            _browserProblems[_graph] = findings;
            RefreshProblemBadges();
            _audition.GraphBudgets.Refresh(_graph, _prepared);
            _graphProblems.SetFindings(findings, index => fixes[index]);
            BuildGraphDetails();
        }

        private void RefreshProblemBadges()
        {
            _list?.RefreshItems();
            UpdateProblemCount();
        }

        private void FocusFinding(int node, int edge)
        {
            if (0 <= node)
            {
                _canvas.SelectNode(node);
            }
            else
            {
                _canvas.SelectEdge(edge);
            }

            _canvas.FrameSelection();
        }

        private void BuildGraphDetails()
        {
            _details.Clear();
            string heading = "Signal routing";
            if (0 <= _selectedNode && _selectedNode < _graph.NodeCount)
            {
                heading = _graph.Nodes[_selectedNode]?.Name ?? "Missing node";
            }
            else if (0 <= _selectedEdge && _selectedEdge < _graph.EdgeCount)
            {
                DspGraphEdge edge = _graph.Edges[_selectedEdge];
                heading = edge != null ? $"{edge.From} → {edge.To}" : "Missing connection";
            }
            Label title = new(heading) { enableRichText = false };
            title.AddToClassList("dxa-graph-heading");
            title.style.unityFontStyleAndWeight = FontStyle.Bold;
            title.style.marginBottom = 6;
            title.style.whiteSpace = WhiteSpace.Normal;
            _details.Add(title);
            if (0 <= _selectedNode && _selectedNode < _graph.NodeCount && _graph.Nodes[_selectedNode] != null)
            {
                AddAuditionDetails(_graph.Nodes[_selectedNode]);
            }

            VisualElement actions = new();
            actions.style.flexDirection = FlexDirection.Row;
            actions.style.flexWrap = Wrap.Wrap;
            actions.style.marginBottom = 6;
            actions.AddToClassList("dxa-graph-actions");
            actions.Add(new Button(() => _canvas.AddNode()) { text = "Add Node…" });
            actions.Add(new Button(() => _canvas.FindNode()) { text = "Find Node…" });
            actions.Add(new Button(FrameSelection) { text = "Frame Selection" });
            actions.Add(new Button(Arrange) { text = "Arrange Nodes", tooltip = "Lay out nodes in signal order." });
            actions.Add(new Button(SpaceNodes) { text = "Space Nodes", tooltip = "Save the spacing shown on the canvas. Undo restores the saved positions." });
            _details.Add(actions);

            List<string> uniqueNames = new() { string.Empty };
            for (int index = 0; index < _graph.NodeCount; ++index)
            {
                DspGraphNode node = _graph.Nodes[index];
                if (node != null && _edits.Resolve(node.Name) == index)
                {
                    uniqueNames.Add(node.Name);
                }
            }

            AddEndpoint("Input", _graph.InputNode, uniqueNames, true);
            AddEndpoint("Output", _graph.OutputNode, uniqueNames, false);
            if (0 <= _selectedNode && _selectedNode < _graph.NodeCount)
            {
                BuildNodeDetails(_selectedNode, uniqueNames);
            }

            if (0 <= _selectedEdge && _selectedEdge < _graph.EdgeCount)
            {
                BuildConnectionDetails(uniqueNames);
            }

            Foldout nodes = new() { text = $"Nodes ({_graph.NodeCount})", value = false };
            for (int index = 0; index < _graph.NodeCount; ++index)
            {
                int row = index;
                string name = _graph.Nodes[index]?.Name;
                nodes.Add(new Button(() => FocusFinding(row, -1)) { enableRichText = false, text = string.IsNullOrWhiteSpace(name) ? $"Unnamed node {row + 1}" : name });
            }

            _details.Add(nodes);
            Foldout connections = new() { text = $"Connections ({_graph.EdgeCount})", value = false };
            for (int index = 0; index < _graph.EdgeCount; ++index)
            {
                int row = index;
                DspGraphEdge edge = _graph.Edges[index];
                connections.Add(
                    new Button(() => FocusFinding(-1, row)) { enableRichText = false, text = edge == null ? $"Empty connection {row + 1}" : $"{edge.From} → {edge.To}" }
                );
            }

            _details.Add(connections);
            if (_prepared != null)
            {
                _details.Add(new Label($"{_prepared.LatencySamples} samples of latency"));
                Label reference = new($"Reference layout · {DspGraphAsset.ReferenceSampleRate / 1000} kHz · stereo · {DspGraphAsset.ReferenceBlockFrames:N0} frames");
                reference.style.whiteSpace = WhiteSpace.Normal;
                _details.Add(reference);
                if (_prepared.TryGetAuthoredLatency(_selectedNode, out int nodeLatency))
                {
                    _details.Add(new Label($"Selected branch · {nodeLatency} samples"));
                }
            }
        }

        private void AddAuditionDetails(DspGraphNode node)
        {
            VisualElement listen = new();
            listen.AddToClassList("dxa-graph-listen");
            listen.Add(_audition.CreateGraphNodeSoloToggle(node));
            DspChainAsset chain = node.Chain;
            if (chain != null)
            {
                listen.Add(_audition.CreateGraphNodeBypassToggle(node));
                listen.Add(new Button(() => SetTarget(chain)) { text = "Open Chain" });
            }

            _details.Add(listen);
            _spectrum ??= new DspGraphSpectrumView(_graph, _audition);
            _details.Add(_spectrum);
            _spectrum.Select(_selectedNode);
            if (chain != null)
            {
                Foldout effects = new() { text = $"Chain Effects ({chain.Count})", value = chain.Count <= 3 };
                effects.Add(new DspChainRack(chain, showTitle: false));
                _details.Add(effects);
            }

            Label hint = new("Solo and Bypass affect only this audition. Peak markers and CLIP stay lit for two seconds.");
            hint.AddToClassList("dxa-graph-hint");
            _details.Add(hint);
        }

        private void AddEndpoint(string label, string current, List<string> names, bool input)
        {
            PopupField<string> selector = NodeSelector(label, names, current);
            selector.RegisterValueChangedCallback(evt =>
            {
                if (!_edits.TrySetEndpoint(input, selector.index == 0 ? -1 : _edits.Resolve(evt.newValue), out string error))
                {
                    selector.SetValueWithoutNotify(evt.previousValue);
                    Report(error);
                }
            });
            _details.Add(selector);
            if (!string.IsNullOrEmpty(current) && _edits.Resolve(current) < 0)
            {
                _details.Add(
                    new Button(() =>
                    {
                        if (!_edits.TrySetEndpoint(input, -1, out string error))
                        {
                            Report(error);
                        }
                    })
                    {
                        text = $"Clear {label} Reference",
                    }
                );
            }
        }

        private void BuildNodeDetails(int index, List<string> names)
        {
            DspGraphNode node = _graph.Nodes[index];
            if (node == null)
            {
                return;
            }

            TextField name = new("Name") { value = node.Name, isDelayed = true };
            name.RegisterValueChangedCallback(evt =>
            {
                if (!_edits.TryRename(index, evt.newValue, out string error))
                {
                    name.SetValueWithoutNotify(evt.previousValue);
                    Report(error);
                }
            });
            _details.Add(name);
            DspGraphAsset module = node.Module;
            if (module != null)
            {
                _details.Add(new Button(() => OpenModule(module)) { text = $"Open {module.name}" });
            }
            else if (!node.IsSource)
            {
                ObjectField chain = new("Chain")
                {
                    objectType = typeof(DspChainAsset),
                    value = node.Chain,
                    allowSceneObjects = false,
                };
                chain.RegisterValueChangedCallback(evt =>
                {
                    if (!_edits.TrySetChain(index, evt.newValue as DspChainAsset, out string error))
                    {
                        chain.SetValueWithoutNotify(evt.previousValue);
                        Report(error);
                    }
                });
                _details.Add(chain);
            }

            if (_edits.Resolve(node.Name) == index)
            {
                PopupField<string> destination = NodeSelector("Connect To", names, string.Empty);
                _details.Add(destination);
                Button connect = new(() =>
                {
                    if (!_edits.TryConnect(index, _edits.Resolve(destination.value), out string error))
                    {
                        Report(error);
                    }
                })
                {
                    text = "Connect",
                };
                connect.SetEnabled(false);
                destination.RegisterValueChangedCallback(_ => connect.SetEnabled(0 < destination.index));
                _details.Add(connect);
            }

            _details.Add(
                new Button(() =>
                {
                    if (_edits.TryDelete(new[] { index }, Array.Empty<int>(), out string error))
                    {
                        ClearGraphSelection();
                    }
                    else
                    {
                        Report(error);
                    }
                })
                {
                    text = "Remove Node",
                }
            );
        }

        private void BuildConnectionDetails(List<string> names)
        {
            int edgeIndex = _selectedEdge;
            DspGraphEdge edge = _graph.Edges[edgeIndex];
            PopupField<string> from = NodeSelector("From", names, edge?.From);
            PopupField<string> to = NodeSelector("To", names, edge?.To);
            _details.Add(from);
            _details.Add(to);
            _details.Add(
                new Button(() =>
                {
                    if (!_edits.TrySetEdge(edgeIndex, from.index == 0 ? -1 : _edits.Resolve(from.value), to.index == 0 ? -1 : _edits.Resolve(to.value), out string error))
                    {
                        Report(error);
                    }
                })
                {
                    text = "Apply Connection",
                }
            );
            _details.Add(
                new Button(() =>
                {
                    _selectedEdge = -1;
                    if (!_edits.TryDelete(Array.Empty<int>(), new[] { edgeIndex }, out string error))
                    {
                        Report(error);
                    }
                })
                {
                    text = "Remove Connection",
                }
            );
        }

        private void Report(string message)
        {
            _status.text = message;
            _status.style.display = string.IsNullOrEmpty(message) ? DisplayStyle.None : DisplayStyle.Flex;
        }

        private void NewAssetMenu()
        {
            NewAssetMenu(asset =>
            {
                RefreshAssets();
                SetTarget(asset);
            });
        }
    }
}
