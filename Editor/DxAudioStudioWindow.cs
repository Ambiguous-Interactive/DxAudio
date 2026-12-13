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

    internal sealed class DxAudioStudioWindow : EditorWindow
    {
        [SerializeField]
        private StudioSelection _selection = new();

        private DxAudioStudio _studio;

        [MenuItem("Tools/Wallstop Studios/DxAudio/Studio")]
        private static void Open()
        {
            DxAudioStudioWindow window = GetWindow<DxAudioStudioWindow>();
            window.titleContent = new GUIContent("DxAudio Studio");
            window.minSize = new Vector2(680f, 400f);
            window.Show();
        }

        public void CreateGUI()
        {
            rootVisualElement.Clear();
            _studio = new DxAudioStudio(_selection);
            rootVisualElement.Add(_studio);
            _studio.Refresh();
        }

        private void OnEnable()
        {
            EditorApplication.projectChanged += Refresh;
            Undo.undoRedoPerformed += Refresh;
            DxAudioProblemSettings.Changed += Refresh;
        }

        private void OnDisable()
        {
            EditorApplication.projectChanged -= Refresh;
            Undo.undoRedoPerformed -= Refresh;
            DxAudioProblemSettings.Changed -= Refresh;
        }

        private void Refresh()
        {
            _studio?.Refresh();
        }
    }

    [Serializable]
    internal sealed class StudioSelection
    {
        public Object Library;
        public Object Target;
        public string Filter = string.Empty;
        public int Page;
    }

    internal sealed class DxAudioStudio : VisualElement
    {
        private static readonly string[] Pages = { "SFX", "Music", "Ducks", "Effects" };

        private readonly StudioSelection _selection;
        private IReadOnlyList<Object> _assets = Array.Empty<Object>();
        private readonly Dictionary<Object, List<Finding>> _findings = new();
        private readonly ToolbarSearchField _search = new() { tooltip = "Filter by key, clip, name or asset label" };
        private readonly ScrollView _tree = new();
        private readonly ScrollView _details = new();
        private readonly List<Button> _pages = new();
        private readonly List<Button> _rows = new();
        private bool _showInfo;

        internal DxAudioStudio(StudioSelection selection)
        {
            _selection = selection;
            _selection.Page = Mathf.Clamp(_selection.Page, 0, Pages.Length - 1);
            DxAudioEditorTheme.Apply(this);
            AddToClassList("dxa-studio");
            Toolbar toolbar = new();
            toolbar.Add(new ToolbarButton(() => DxAudioAuthoringWindow.NewAssetMenu(Created)) { text = "Create" });
            _search.SetValueWithoutNotify(_selection.Filter);
            _search.RegisterValueChangedCallback(change => Search(change.newValue));
            toolbar.Add(_search);
            for (int index = 0; index < Pages.Length; ++index)
            {
                int page = index;
                ToolbarButton button = new(() => SetPage(page)) { text = Pages[index] };
                _pages.Add(button);
                toolbar.Add(button);
            }
            toolbar.Add(new ToolbarSpacer());
            toolbar.Add(new ToolbarButton(Refresh) { text = "Refresh" });
            Add(toolbar);

            VisualElement body = new();
            body.AddToClassList("dxa-studio-body");
            Add(body);
            _tree.AddToClassList("dxa-studio-tree");
            body.Add(_tree);
            _details.AddToClassList("dxa-studio-details");
            body.Add(_details);
        }

        private static int PageOf(Object asset)
        {
            return asset switch
            {
                SfxCue or SfxLibrary => 0,
                MusicTrack or MusicLibrary => 1,
                MusicDuck => 2,
                _ => 3,
            };
        }

        private static bool Contains(string value, string query)
        {
            return value != null && 0 <= value.IndexOf(query, StringComparison.OrdinalIgnoreCase);
        }

        private static bool Matches(Object asset, string lookup, string query)
        {
            if (query.Length == 0 || Contains(lookup, query))
            {
                return true;
            }
            if (asset == null)
            {
                return false;
            }
            if (Contains(asset.name, query))
            {
                return true;
            }
            if (asset is SfxCue cue)
            {
                foreach (SfxVariant take in cue.Variants)
                {
                    if (take != null && take.Clip != null && Contains(take.Clip.name, query))
                    {
                        return true;
                    }
                }
            }
            if (asset is MusicTrack track && track.Clip != null && Contains(track.Clip.name, query))
            {
                return true;
            }
            if (AssetDatabase.Contains(asset))
            {
                foreach (string label in AssetDatabase.GetLabels(asset))
                {
                    if (Contains(label, query))
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        private static string Title(Object target)
        {
            string lookup = target switch
            {
                SfxCue cue => cue.Key,
                MusicTrack track => track.Context,
                _ => null,
            };
            return string.IsNullOrWhiteSpace(lookup) ? target.name : lookup;
        }

        internal void Refresh()
        {
            List<Object> assets = new();
            DxAudioAuthoringWindow.CollectAssets(assets);
            Load(assets);
        }

        internal void Search(string query)
        {
            _selection.Filter = query;
            _search.SetValueWithoutNotify(query);
            Filter();
        }

        internal void Load(IReadOnlyList<Object> assets)
        {
            _assets = assets;
            _findings.Clear();
            Filter();
        }

        internal void Select(Object library, Object target)
        {
            _selection.Library = library;
            _selection.Target = target;
            bool found = false;
            foreach (Button row in _rows)
            {
                Entry item = (Entry)row.userData;
                bool selected = !found && item.Library == library && item.Target == target;
                row.EnableInClassList("dxa-selected", selected);
                found = found || selected;
            }

            _details.Clear();
            if (target == null)
            {
                return;
            }

            VisualElement header = new();
            header.AddToClassList("dxa-studio-header");
            header.Add(new Label(Title(target)) { name = "studio-title" });
            string path = AssetDatabase.GetAssetPath(target);
            Label location = new($"{target.GetType().Name}  ·  {path}") { tooltip = path };
            location.AddToClassList("dxa-studio-meta");
            header.Add(location);
            header.Add(new Button(() => EditorGUIUtility.PingObject(target)) { text = "Ping" });
            header.Add(new Button(() => DxAudioAuthoringWindow.Open(target)) { text = "Open in Authoring" });
            _details.Add(header);
            if (target is SfxCue cue)
            {
                VisualElement workspace = new();
                workspace.AddToClassList("dxa-workspace");
                _details.Add(workspace);
                VisualElement work = new();
                work.AddToClassList("dxa-work");
                StudioTakes takes = new(cue);
                work.Add(takes);
                work.Add(new StudioVariation(cue));
                Foldout fields = new()
                {
                    text = "Cue settings",
                    name = "studio-fields",
                    value = false,
                };
                fields.Add(DxAudioAssetDetails.Build(target, DxAudioAuthoringWindow.Open));
                work.Add(fields);
                workspace.Add(work);
                VisualElement sidebar = new();
                sidebar.AddToClassList("dxa-sidebar");
                sidebar.Add(new StudioAudition(cue, library as SfxLibrary, takes));
                AddProblems(sidebar, target);
                workspace.Add(sidebar);
            }
            else if (DxAudioAssetDetails.Supports(target))
            {
                _details.Add(DxAudioAssetDetails.Build(target, DxAudioAuthoringWindow.Open));
            }
            else if (target is DspGraphAsset graph)
            {
                DxAudioInspectorUi.AddGraphRows(_details, graph);
            }
            else if (target is DspChainAsset chain)
            {
                DxAudioInspectorUi.AddChainRows(_details, chain);
            }

            if (target is not SfxCue)
            {
                AddProblems(_details, target);
            }
        }

        internal void RefreshProblems()
        {
            Object target = _selection.Target;
            VisualElement panel = _details.Q("studio-problems");
            if (target == null || panel == null)
            {
                return;
            }

            Label title = _details.Q<Label>("studio-title");
            title.text = Title(target);
            HashSet<Object> affected = new() { target };
            foreach (Button row in _rows)
            {
                Entry item = (Entry)row.userData;
                if (item.Target == target && item.Library != null)
                {
                    affected.Add(item.Library);
                }
            }
            // A filtered-out library can share the edited cue. Invalidate it before the next search.
            _findings.Clear();
            foreach (Button row in _rows)
            {
                Entry item = (Entry)row.userData;
                if (item.Target != null && (item.Target == target || affected.Contains(item.Library)))
                {
                    row.Clear();
                    ShowRow(row, item.Library, item.Target);
                }
            }
            DrawProblems(panel);
        }

        private void AddProblems(VisualElement host, Object target)
        {
            VisualElement problems = new() { name = "studio-problems" };
            host.Add(problems);
            DrawProblems(problems);
            problems.TrackSerializedObjectValue(new SerializedObject(target), _ => RefreshProblems());
        }

        private void DrawProblems(VisualElement panel)
        {
            panel.Clear();
            Object library = _selection.Library;
            Object target = _selection.Target;
            if (target == null)
            {
                return;
            }
            int problems = 0;
            int info = 0;
            List<Finding> shown = new();
            DxAudioProblemSettings settings = DxAudioProblemSettings.instance;
            foreach (Finding finding in Findings(library != null ? library : target))
            {
                if (settings.IsVisible(finding))
                {
                    if (settings.SeverityFor(finding.Rule) == Severity.Info)
                    {
                        ++info;
                        if (!_showInfo)
                        {
                            continue;
                        }
                    }
                    else
                    {
                        ++problems;
                    }
                }
                shown.Add(finding);
            }
            VisualElement heading = DxAudioInspectorUi.Row();
            Label count = DxAudioInspectorUi.AddText(heading, problems == 1 ? "1 problem" : $"{problems} problems");
            count.name = "studio-problem-count";
            count.AddToClassList("dxa-heading");
            if (0 < info)
            {
                heading.Add(
                    new Button(() =>
                    {
                        _showInfo = !_showInfo;
                        DrawProblems(panel);
                    })
                    {
                        text = _showInfo ? "Hide info" : $"Show info ({info})",
                    }
                );
            }
            panel.Add(heading);
            panel.Add(new DxAudioInspectorUi.ProblemList(shown, "No active problems.", index => () => Fix(shown[index])));
        }

        private void Fix(Finding finding)
        {
            if (finding.Asset == null)
            {
                Refresh();
                return;
            }
            if (finding.Asset is not SfxCue cue)
            {
                DxAudioAuthoringWindow.Open(finding.Asset);
                return;
            }
            if (_selection.Target != cue)
            {
                Object library = _selection.Target is SfxLibrary ? _selection.Target : _selection.Library;
                if (!string.IsNullOrEmpty(_selection.Filter))
                {
                    Search(string.Empty);
                }
                Select(library, cue);
            }
            Foldout fields = _details.Q<Foldout>("studio-fields");
            fields.value = true;
            fields.schedule.Execute(() => SfxCueEditor.FixFinding(finding, fields));
        }

        private void Created(Object asset)
        {
            _selection.Filter = string.Empty;
            _search.SetValueWithoutNotify(string.Empty);
            _selection.Page = PageOf(asset);
            _selection.Library = null;
            _selection.Target = asset;
            Refresh();
        }

        private void SetPage(int page)
        {
            _selection.Page = page;
            Filter();
        }

        private List<Finding> Findings(Object target)
        {
            if (!_findings.TryGetValue(target, out List<Finding> findings))
            {
                findings = FindAsset(target);
                _findings.Add(target, findings);
            }
            return findings;
        }

        private void Filter()
        {
            for (int index = 0; index < _pages.Count; ++index)
            {
                _pages[index].EnableInClassList("dxa-active", index == _selection.Page);
            }
            string query = _selection.Filter?.Trim() ?? string.Empty;
            _tree.Clear();
            _rows.Clear();
            HashSet<Object> assigned = new();
            List<DxAudioAssetDetails.Member> members = new();
            bool showLibrary = false;
            foreach (Object library in _assets)
            {
                if (library == null || library is not (SfxLibrary or MusicLibrary) || PageOf(library) != _selection.Page)
                {
                    continue;
                }

                DxAudioAssetDetails.CollectMembers(library, string.Empty, members);
                bool match = Matches(library, null, query);
                if (match && library == _selection.Target)
                {
                    showLibrary = true;
                }
                int before = _rows.Count;
                Foldout group = new() { text = $"{library.name}  ·  {members.Count}", value = true };
                foreach (DxAudioAssetDetails.Member member in members)
                {
                    assigned.Add(member.Asset);
                    if (match || Matches(member.Asset, member.Lookup, query))
                    {
                        AddRow(group, library, member.Asset, member.Slot);
                    }
                }
                if (match || before < _rows.Count)
                {
                    group.Add(new Button(() => Select(null, library)) { text = "Edit library" });
                    _tree.Add(group);
                }
            }

            Foldout loose = new() { text = _selection.Page < 2 ? "Outside libraries" : Pages[_selection.Page], value = true };
            foreach (Object asset in _assets)
            {
                if (asset == null || asset is SfxLibrary or MusicLibrary || PageOf(asset) != _selection.Page || assigned.Contains(asset))
                {
                    continue;
                }
                if (Matches(asset, Title(asset), query))
                {
                    AddRow(loose, null, asset, 0);
                }
            }
            if (0 < loose.childCount)
            {
                _tree.Add(loose);
            }

            Entry first = null;
            foreach (Button row in _rows)
            {
                Entry entry = (Entry)row.userData;
                if (entry.Target == null)
                {
                    continue;
                }
                first ??= entry;
                if (entry.Library == _selection.Library && entry.Target == _selection.Target)
                {
                    Select(entry.Library, entry.Target);
                    return;
                }
            }
            if (showLibrary)
            {
                Select(null, _selection.Target);
            }
            else if (first != null && (query.Length == 0 || _selection.Target == null))
            {
                Select(first.Library, first.Target);
            }
            else
            {
                _details.Clear();
                // A filter can hide the saved selection. Wait for a click before changing the edit target.
                string message =
                    query.Length == 0 ? "Create an asset or edit a library to get started."
                    : _tree.childCount == 0 ? "No matches. Try a different filter."
                    : "Select a result to edit it.";
                _details.Add(new Label(message) { name = "studio-empty" });
            }
        }

        private void AddRow(VisualElement group, Object library, Object asset, int slot)
        {
            Button row = new(() => Select(library, asset)) { userData = new Entry(library, asset) };
            row.AddToClassList("dxa-studio-item");
            group.Add(row);
            _rows.Add(row);
            if (asset == null)
            {
                row.text = $"Slot {slot}  ·  Missing asset";
                row.SetEnabled(false);
                return;
            }

            ShowRow(row, library, asset);
        }

        private void ShowRow(Button row, Object library, Object asset)
        {
            DxAudioProblemSettings settings = DxAudioProblemSettings.instance;
            Severity highest = Severity.Off;
            row.tooltip = AssetDatabase.GetAssetPath(asset);
            foreach (Finding finding in Findings(library != null ? library : asset))
            {
                if (finding.Asset == asset && settings.IsVisible(finding))
                {
                    Severity severity = settings.SeverityFor(finding.Rule);
                    if ((int)severity < (int)highest)
                    {
                        highest = severity;
                        row.tooltip = finding.Label;
                    }
                }
            }
            VisualElement dot = new();
            dot.AddToClassList("dxa-status");
            dot.EnableInClassList("dxa-error", highest == Severity.Error);
            dot.EnableInClassList("dxa-warn", highest == Severity.Warn);
            dot.EnableInClassList("dxa-info", highest == Severity.Info);
            row.Add(dot);
            Label title = new(Title(asset));
            title.AddToClassList("dxa-studio-meta");
            row.Add(title);
            if (asset is SfxCue cue)
            {
                int count = cue.Variants.Count;
                row.Add(new Label(count == 1 ? "1 take" : $"{count} takes"));
            }
        }

        private sealed class Entry
        {
            internal readonly Object Library;
            internal readonly Object Target;

            internal Entry(Object library, Object target)
            {
                Library = library;
                Target = target;
            }
        }
    }
}
