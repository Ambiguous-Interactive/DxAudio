namespace WallstopStudios.DxAudio.Editor
{
    using System;
    using System.Collections.Generic;
    using UnityEditor;
    using UnityEditor.UIElements;
    using UnityEngine;
    using UnityEngine.UIElements;

    internal sealed class DspGraphCanvas : VisualElement
    {
        internal const float VerticalSpacing = 52f;
        internal const float PortRadius = 4f;
        internal const float TargetPortRadius = 6f;
        private const float ColumnPitch = 244f;
        private const float NodeWidth = 170f;
        private const float NodeHeight = 68f;
        private const float KnobRowHeight = 28f;
        private const float ModuleControlsPadding = 20f;
        private const string KnobsClass = "dxaudio-graph-knobs";
        private const string KnobRowClass = "dxaudio-graph-knob-row";
        private const string ProblemBadgeName = "DxAudioGraphProblemBadge";
        private const float CompactZoom = 0.27f;
        private const float MinimumZoom = 0.12f;
        private const float MaximumZoom = 1.8f;
        private static readonly CustomStyleProperty<Color> AccentColor = new("--dxa-theme-accent");
        private static readonly CustomStyleProperty<Color>[] WireColors = { new("--dxa-theme-wire"), new("--dxa-theme-target"), new("--dxa-theme-fit"), new("--dxa-theme-text") };
        private static readonly CustomStyleProperty<Color> RejectedColor = new("--dxa-theme-rejected");
        private static readonly CustomStyleProperty<float> MarqueeOpacity = new("--dxa-marquee-opacity");
        internal Action ChainChanged { get; set; }

        internal Vector2 Pan => _pan;
        internal float ViewZoom => _zoom;
        internal bool IsStale =>
            _asset != null && (_assetDirtyCount != EditorUtility.GetDirtyCount(_asset) || _positions.Length != _asset.NodeCount || _wires.Length != _asset.EdgeCount);

        private readonly DspGraphAsset _asset;
        private readonly DspGraphEdits _edits;
        private readonly DspAuditionPanel _audition;
        private readonly Action<int> _selectNode;
        private readonly Action<int> _selectEdge;
        private readonly Action<string> _report;
        private readonly Action<DspGraphAsset> _openModule;
        private readonly DspGraphMinimap _minimap;
        private readonly HashSet<int> _selection = new();
        private readonly VisualElement _graphLayer = new() { pickingMode = PickingMode.Ignore, usageHints = UsageHints.GroupTransform };
        private readonly VisualElement _levelLabels = new() { pickingMode = PickingMode.Ignore };
        private readonly VisualElement _cards = new() { pickingMode = PickingMode.Ignore };
        private readonly Label _empty = new("Right-click or choose Add Node to start a signal path.") { pickingMode = PickingMode.Ignore };
        private readonly Label _connectionFeedback = new() { enableRichText = false, pickingMode = PickingMode.Ignore };
        private Color _accent;
        private readonly Color[] _wireColors = new Color[WireColors.Length];
        private Color _rejected;
        private Color _marquee;
        private bool _colorsResolved;
        private readonly string _viewKey;
        private Vector2[] _positions = Array.Empty<Vector2>();
        private Vector2[] _requested = Array.Empty<Vector2>();
        private Vector2[] _dragPositions = Array.Empty<Vector2>();
        private int[] _order = Array.Empty<int>();
        private float[] _nodeHeights = Array.Empty<float>();
        private bool[] _acceptsInput = Array.Empty<bool>();
        private DspGraphWireRouter _router;
        private Rect[] _wireCards = Array.Empty<Rect>();
        private Wire[] _wires = Array.Empty<Wire>();
        private List<Vector2> _preview;
        private DspGraphNodeMeter[] _nodeMeters = Array.Empty<DspGraphNodeMeter>();
        private bool _showMeters;
        private bool _externalMeters;
        private Vector2 _pan = new(38f, 48f);
        private float _zoom = 1f;
        private int _assetDirtyCount = -1;
        private int _input = -1;
        private int _output = -1;
        private int _edge = -1;
        private int _pointerId = -1;
        private int _source = -1;
        private int _target = -1;
        private bool _validTarget;
        private bool _panning;
        private bool _draggingNodes;
        private bool _boxing;
        private Vector2 _down;
        private Vector2 _pointer;
        private Vector2 _initialPan;
        private VisualElement _picker;

        internal DspGraphCanvas(
            DspGraphAsset asset,
            DspGraphEdits edits,
            DspAuditionPanel audition,
            Action<int> selectNode,
            Action<int> selectEdge,
            Action<string> report,
            Action<DspGraphAsset> openModule
        )
        {
            _asset = asset;
            _edits = edits;
            _audition = audition;
            _selectNode = selectNode;
            _selectEdge = selectEdge;
            _report = report;
            _openModule = openModule;
            DxAudioEditorTheme.Apply(this);
            AddToClassList("dxaudio-graph");
            RegisterCallback<CustomStyleResolvedEvent>(ResolveColors);
            focusable = true;
            tooltip =
                "Click a port to cycle through its wires. Drag from an output to connect. Middle-drag to pan. Scroll to zoom. Drop a graph to add a module. Right-click for commands.";
            if (AssetDatabase.TryGetGUIDAndLocalFileIdentifier(asset, out string guid, out long localId))
            {
                _viewKey = AssetDatabase.IsMainAsset(asset) ? $"DxAudio.GraphView.{guid}" : $"DxAudio.GraphView.{guid}.{localId}";
            }
            Vector3 view = _viewKey == null ? Vector3.zero : SessionState.GetVector3(_viewKey, Vector3.zero);
            if (0f < view.z)
            {
                _pan = new Vector2(view.x, view.y);
                _zoom = Mathf.Clamp(view.z, MinimumZoom, MaximumZoom);
            }
            else
            {
                RegisterCallback<GeometryChangedEvent>(FrameOnOpen);
            }

            _graphLayer.StretchToParentSize();
            _graphLayer.generateVisualContent += Draw;
            _graphLayer.Add(_levelLabels);
            _graphLayer.Add(_cards);
            Add(_graphLayer);
            _empty.AddToClassList("dxaudio-graph-empty");
            _empty.AddToClassList("dxaudio-graph-text");
            Add(_empty);
            _connectionFeedback.AddToClassList("dxaudio-graph-feedback");
            _connectionFeedback.AddToClassList("dxaudio-graph-text");
            _connectionFeedback.style.display = DisplayStyle.None;
            Add(_connectionFeedback);
            _minimap = new DspGraphMinimap(GraphCardRect, CenterGraph);
            Add(_minimap);
            RegisterCallback<GeometryChangedEvent>(_ => RefreshMinimap());
            RegisterCallback<PointerDownEvent>(PointerDown);
            RegisterCallback<PointerMoveEvent>(PointerMove);
            RegisterCallback<PointerUpEvent>(PointerUp);
            RegisterCallback<PointerCaptureOutEvent>(_ => CancelGesture());
            RegisterCallback<WheelEvent>(Zoom);
            RegisterCallback<KeyDownEvent>(KeyDown);
            RegisterCallback<DragUpdatedEvent>(DragUpdated);
            RegisterCallback<DragPerformEvent>(DragPerformed);
            Refresh();
            schedule.Execute(UpdateMeters).Every(50);
        }

        internal static float CardHeight(DspGraphNode node)
        {
            DspGraphAsset module = node?.Module;
            if (module == null)
            {
                return NodeHeight;
            }

            int rows = module.ExposedKnobs.Count;
            foreach (DspKnobValue saved in node.KnobValues)
            {
                if (!DspGraphEdits.TryFindExposedKnob(module, saved.Knob, out _))
                {
                    ++rows;
                }
            }

            return NodeHeight + (0 < rows ? ModuleControlsPadding + KnobRowHeight * rows : 0f);
        }

        // Compact cards have no text or controls. Return the empty rows to the wires.
        internal static float DisplayHeight(float height, float zoom)
        {
            return zoom < CompactZoom ? NodeHeight : height;
        }

        internal static Vector2 PortPosition(Rect rect, bool output, float zoom)
        {
            float offset = 6f * PortScale(zoom);
            return new Vector2(output ? rect.xMax + offset : rect.xMin - offset, rect.yMin + NodeHeight * zoom * 0.5f);
        }

        // Below half zoom, keep the port hit areas from swallowing short wires.
        internal static float PortScale(float zoom)
        {
            return Mathf.Min(1f, zoom * 2f);
        }

        internal static void Quad(MeshWriteData mesh, Vector2 a, Vector2 b, Vector2 c, Vector2 d, Color color, ushort index)
        {
            WriteVertex(mesh, a, color);
            WriteVertex(mesh, b, color);
            WriteVertex(mesh, c, color);
            WriteVertex(mesh, d, color);
            mesh.SetNextIndex(index);
            mesh.SetNextIndex((ushort)(index + 1));
            mesh.SetNextIndex((ushort)(index + 2));
            mesh.SetNextIndex(index);
            mesh.SetNextIndex((ushort)(index + 2));
            mesh.SetNextIndex((ushort)(index + 3));
        }

        internal static void WriteRect(MeshWriteData mesh, Rect rect, Color color, ushort first)
        {
            Quad(mesh, rect.min, new Vector2(rect.xMax, rect.yMin), rect.max, new Vector2(rect.xMin, rect.yMax), color, first);
        }

        /*
         * Pair wires of the same color at each port. A wire can have one partner per end.
         * The pairs form paths or even cycles because inputs and outputs alternate.
         * Split each pair between two colors. Two passes balance all four colors at both ends.
         */
        internal static void AssignWireColors(Wire[] wires, int nodes)
        {
            int count = wires.Length;
            for (int index = 0; index < count; ++index)
            {
                wires[index].ColorIndex = 0;
            }

            if (count < 2)
            {
                return;
            }

            for (int colors = 1; colors < WireColors.Length; colors *= 2)
            {
                int[] inputs = Partners(wires, nodes, colors, output: false);
                int[] outputs = Partners(wires, nodes, colors, output: true);
                bool[] visited = new bool[count];
                for (int index = 0; index < count; ++index)
                {
                    if (!visited[index])
                    {
                        visited[index] = true;
                        Alternate(index, inputs, outputs);
                        Alternate(index, outputs, inputs);
                    }
                }

                void Alternate(int current, int[] first, int[] second)
                {
                    int next = first[current];
                    bool change = true;
                    while (0 <= next && !visited[next])
                    {
                        visited[next] = true;
                        if (change)
                        {
                            wires[next].ColorIndex += colors;
                        }

                        next = change ? second[next] : first[next];
                        change = !change;
                    }
                }
            }
        }

        internal static void SpacePositions(Vector2[] positions, float[] heights, int[] order)
        {
            int count = positions.Length;

            // Give neighboring cards room for their ports, even if their tops don't quite line up.
            SortPositions(positions, order, 0);
            for (int right = 1; right < count; ++right)
            {
                ref Vector2 card = ref positions[order[right]];
                for (int left = 0; left < right; ++left)
                {
                    Vector2 other = positions[order[left]];
                    if (Mathf.Abs(card.y - other.y) < NodeHeight * 0.5f)
                    {
                        card.x = Mathf.Max(card.x, other.x + ColumnPitch);
                    }
                }
            }

            // Keep each row aligned. Only cards in the same horizontal space need clearance.
            SortPositions(positions, order, 1);
            int start = 0;
            while (start < count)
            {
                float top = positions[order[start]].y;
                float next = top;
                int end = start;
                while (end < count && positions[order[end]].y == top)
                {
                    float x = positions[order[end]].x;
                    for (int earlier = 0; earlier < start; ++earlier)
                    {
                        int index = order[earlier];
                        Vector2 above = positions[index];
                        if (Mathf.Max(x, above.x) < Mathf.Min(x, above.x) + ColumnPitch)
                        {
                            next = Mathf.Max(next, above.y + heights[index] + VerticalSpacing);
                        }
                    }

                    ++end;
                }

                for (; start < end; ++start)
                {
                    positions[order[start]].y = next;
                }
            }
        }

        // Preserve node order on ties and reuse the same scratch space throughout a drag.
        private static void SortPositions(Vector2[] positions, int[] order, int axis)
        {
            for (int index = 0, count = positions.Length; index < count; ++index)
            {
                int slot = index;
                while (0 < slot && positions[index][axis] < positions[order[slot - 1]][axis])
                {
                    order[slot] = order[slot - 1];
                    --slot;
                }
                order[slot] = index;
            }
        }

        private static int[] Partners(Wire[] wires, int nodes, int colors, bool output)
        {
            int[] unpaired = new int[nodes * colors];
            int[] partners = new int[wires.Length];
            Array.Fill(unpaired, -1);
            Array.Fill(partners, -1);
            for (int index = 0, count = wires.Length; index < count; ++index)
            {
                ref Wire wire = ref wires[index];
                if (wire.FromNode < 0 || wire.ToNode < 0)
                {
                    continue;
                }

                int port = output ? wire.FromNode : wire.ToNode;
                ref int waiting = ref unpaired[port * colors + wire.ColorIndex];
                if (waiting < 0)
                {
                    waiting = index;
                }
                else
                {
                    partners[index] = waiting;
                    partners[waiting] = index;
                    waiting = -1;
                }
            }

            return partners;
        }

        private static Rect Box(Vector2 a, Vector2 b)
        {
            return Rect.MinMaxRect(Mathf.Min(a.x, b.x), Mathf.Min(a.y, b.y), Mathf.Max(a.x, b.x), Mathf.Max(a.y, b.y));
        }

        private static void DrawWire(MeshGenerationContext context, List<Vector2> path, Color color, float width)
        {
            if (path == null || path.Count < 2)
            {
                return;
            }

            int segments = path.Count - 1;
            MeshWriteData mesh = context.Allocate(segments * 4, segments * 6);
            float radius = width * 0.5f;
            for (int segment = 1; segment <= segments; ++segment)
            {
                Vector2 a = path[segment - 1];
                Vector2 b = path[segment];
                Vector2 cap = (b - a).normalized * radius;
                Vector2 offset = Vector2.Perpendicular(cap);
                // Overlap internal ends so a bend shorter than the stroke stays solid at minimum zoom.
                if (1 < segment)
                {
                    a -= cap;
                }
                if (segment < segments)
                {
                    b += cap;
                }

                Quad(mesh, a - offset, b - offset, b + offset, a + offset, color, (ushort)((segment - 1) * 4));
            }
        }

        private static void DrawRect(MeshGenerationContext context, Rect rect, Color color)
        {
            MeshWriteData mesh = context.Allocate(4, 6);
            WriteRect(mesh, rect, color, 0);
        }

        private static void WriteVertex(MeshWriteData mesh, Vector2 point, Color color)
        {
            mesh.SetNextVertex(new Vertex { position = new Vector3(point.x, point.y, Vertex.nearZ), tint = color });
        }

        private static VisualElement MakeCard(string title, string subtitle, string ports)
        {
            VisualElement card = new() { tooltip = $"{title}\n{subtitle}\n{ports}", usageHints = UsageHints.DynamicTransform };
            card.AddToClassList("dxaudio-graph-card");
            foreach (string text in new[] { title, subtitle, ports })
            {
                Label label = new(text) { pickingMode = PickingMode.Ignore, enableRichText = false };
                label.AddToClassList("dxaudio-graph-text");
                label.EnableInClassList("dxaudio-graph-title", card.childCount == 0);
                card.Add(label);
            }

            return card;
        }

        private static DspGraphAsset DraggedModule()
        {
            UnityEngine.Object[] items = DragAndDrop.objectReferences;
            return items.Length == 1 ? items[0] as DspGraphAsset : null;
        }

        internal void Refresh()
        {
            VisualElement focusedRow = null;
            bool focusedValue = false;
            for (VisualElement focused = focusController?.focusedElement as VisualElement; focused != null && focused != this; focused = focused.parent)
            {
                if (focused.ClassListContains(KnobRowClass) && _cards.Contains(focused))
                {
                    focusedRow = focused;
                    break;
                }

                focusedValue = focusedValue || focused is FloatField;
            }

            CancelGesture();
            ClosePicker();
            _selection.RemoveWhere(index => _asset.NodeCount <= index);
            if (_asset.EdgeCount <= _edge)
            {
                _edge = -1;
            }

            _wires = new Wire[_asset.EdgeCount];
            _router = new DspGraphWireRouter(_asset.NodeCount, _wires.Length);
            _wireCards = new Rect[_asset.NodeCount];
            _preview = new List<Vector2>(_router.PathCapacity);
            _levelLabels.Clear();
            _levelLabels.style.display = DisplayStyle.None;
            _showMeters = false;
            int[] incoming = new int[_asset.NodeCount];
            for (int index = 0; index < _wires.Length; ++index)
            {
                DspGraphEdge edge = _asset.Edges[index];
                ref Wire wire = ref _wires[index];
                wire.FromNode = _edits.Resolve(edge?.From);
                wire.ToNode = _edits.Resolve(edge?.To);
                if (0 <= wire.FromNode && 0 <= wire.ToNode)
                {
                    ++incoming[wire.ToNode];
                    wire.Path = new List<Vector2>(_router.PathCapacity);
                    Label label = new()
                    {
                        name = "DxAudioGraphEdgeMeter",
                        pickingMode = PickingMode.Ignore,
                        usageHints = UsageHints.DynamicTransform,
                    };
                    label.AddToClassList("dxaudio-graph-edge-meter");
                    wire.Label = label;
                    wire.SourceName = edge.From;
                    wire.Decibels = int.MinValue;
                    _levelLabels.Add(label);
                }
            }

            AssignWireColors(_wires, _asset.NodeCount);
            _nodeHeights = new float[_asset.NodeCount];
            _acceptsInput = new bool[_asset.NodeCount];
            for (int index = 0; index < _asset.NodeCount; ++index)
            {
                DspGraphNode node = _asset.Nodes[index];
                DspGraphAsset module = node?.Module;
                _nodeHeights[index] = CardHeight(node);
                _acceptsInput[index] = module == null || !string.IsNullOrWhiteSpace(module.InputNode);
            }

            _requested = AutomaticPositions();
            _nodeMeters = new DspGraphNodeMeter[_requested.Length];
            _cards.Clear();
            HashSet<DspChainAsset> tracked = new();
            _empty.style.display = _asset.NodeCount == 0 ? DisplayStyle.Flex : DisplayStyle.None;
            _input = _edits.Resolve(_asset.InputNode);
            _output = _edits.Resolve(_asset.OutputNode);
            for (int index = 0; index < _asset.NodeCount; ++index)
            {
                DspGraphNode node = _asset.Nodes[index];
                if (
                    node != null
                    && node.HasEditorPosition
                    && !float.IsNaN(node.EditorPosition.x)
                    && !float.IsInfinity(node.EditorPosition.x)
                    && !float.IsNaN(node.EditorPosition.y)
                    && !float.IsInfinity(node.EditorPosition.y)
                )
                {
                    _requested[index] = node.EditorPosition;
                }

                string title = string.IsNullOrWhiteSpace(node?.Name) ? $"Unnamed node {index + 1}" : node.Name;
                DspChainAsset chain = node?.Chain;
                DspGraphAsset module = node?.Module;
                string subtitle =
                    module != null ? $"Module {module.name}"
                    : node != null && node.IsSource ? $"Source · {node.Source.name}"
                    : chain != null ? chain.name
                    : "Junction";
                string ports = (index == _input ? "Input     " : "") + (index == _output ? "Output     " : "");
                if (1 < incoming[index])
                {
                    ports += $"Sum {incoming[index]} inputs";
                }

                if (chain != null && module == null && !node.IsSource && 0 < chain.Count)
                {
                    subtitle = DxAudioInspectorUi.StageTitle(0, chain.Effects[0]);
                    if (ports.Length == 0)
                    {
                        ports = chain.Count switch
                        {
                            1 => chain.name,
                            2 => DxAudioInspectorUi.StageTitle(1, chain.Effects[1]),
                            _ => $"+ {chain.Count - 1} more effects",
                        };
                    }
                }
                VisualElement card = MakeCard(title, subtitle, ports);
                card.AddToClassList(
                    index == _input ? "dxa-input"
                    : index == _output ? "dxa-output"
                    : "dxa-stage"
                );
                DspGraphNodeMeter meter = new();
                _nodeMeters[index] = meter;
                card.Add(meter);
                if (ChainChanged != null && chain != null && tracked.Add(chain))
                {
                    card.TrackSerializedObjectValue(new SerializedObject(chain), _ => ChainChanged?.Invoke());
                }
                if (module != null && NodeHeight < _nodeHeights[index])
                {
                    AddModuleKnobs(card, node, index, module);
                }

                _cards.Add(card);
            }

            // Open a passage for every port without writing to the asset.
            _order = new int[_requested.Length];
            _dragPositions = new Vector2[_requested.Length];
            _positions = (Vector2[])_requested.Clone();
            _assetDirtyCount = EditorUtility.GetDirtyCount(_asset);
            SpacePositions(_positions, _nodeHeights, _order);
            UpdateCards();
            if (focusedRow?.userData is string focusedName)
            {
                int index = _edits.Resolve(focusedName);
                if (0 <= index)
                {
                    VisualElement row = _cards[index].Q<VisualElement>(focusedRow.name, KnobRowClass);
                    VisualElement control = focusedValue ? row?.Q<FloatField>() : row?.Q<Toggle>();
                    control?.Focus();
                }
            }
        }

        internal void DisplayMeters(DspGraphMeterTap tap)
        {
            _externalMeters = tap != null && !ReferenceEquals(tap, _audition.GetGraphMeters(_asset));
            if (_showMeters != (tap != null))
            {
                _showMeters = tap != null;
                DisplayStyle display = _showMeters ? DisplayStyle.Flex : DisplayStyle.None;
                _levelLabels.style.display = display;
                foreach (DspGraphNodeMeter meter in _nodeMeters)
                {
                    meter.style.display = display;
                }
            }

            if (tap == null)
            {
                return;
            }

            for (int node = 0, count = _nodeMeters.Length; node < count; ++node)
            {
                _nodeMeters[node].Update(tap.ReadNode(node));
            }

            for (int edge = 0, count = _wires.Length; edge < count; ++edge)
            {
                ref Wire view = ref _wires[edge];
                if (view.Label == null)
                {
                    continue;
                }

                (bool active, float left, float right) = tap.ReadEdge(edge);
                string status = !active ? DspGraphNodeMeter.MutedBySolo : (_audition.IsGraphNodeBypassed(view.SourceName) ? "Bypassed" : string.Empty);
                int decibels = DspGraphNodeMeter.PeakDb(Mathf.Max(left, right));
                if (!string.Equals(view.Status, status, StringComparison.Ordinal) || (status.Length == 0 && view.Decibels != decibels))
                {
                    view.Status = status;
                    view.Decibels = decibels;
                    view.Label.text = status.Length == 0 ? DspGraphNodeMeter.FormatDb(decibels) : status;
                }
            }
        }

        internal void MarkProblem(int node, DxAudioValidation.Severity severity, string message = null)
        {
            VisualElement card = _cards[node];
            if (card.userData is DxAudioValidation.Severity current && (int)current <= (int)severity)
            {
                return;
            }

            if (card.userData is DxAudioValidation.Severity prior)
            {
                card.RemoveFromClassList(DxAudioInspectorUi.ProblemList.Role(prior));
                card.Q<Image>(ProblemBadgeName)?.RemoveFromHierarchy();
            }
            card.AddToClassList(DxAudioInspectorUi.ProblemList.Role(severity));
            card.AddToClassList("dxa-graph-finding");
            card.tooltip = message ?? severity.ToString();

            Image badge = DxAudioInspectorUi.ProblemList.Badge(severity);
            badge.name = ProblemBadgeName;
            badge.style.position = Position.Absolute;
            badge.style.right = 2f;
            badge.style.top = 2f;
            card.Add(badge);
            card.userData = severity;
        }

        internal bool IsNodeSelected(int index)
        {
            return _selection.Contains(index);
        }

        internal bool TrySetView(Vector2 pan, float zoom)
        {
            if (!AudioMath.IsFinite(pan.x) || !AudioMath.IsFinite(pan.y) || !AudioMath.IsFinite(zoom) || zoom < MinimumZoom || MaximumZoom < zoom)
            {
                return false;
            }

            UnregisterCallback<GeometryChangedEvent>(FrameOnOpen);
            _pan = pan;
            _zoom = zoom;
            SaveView();
            UpdateCards();
            return true;
        }

        internal void SelectNode(int index)
        {
            SelectNode(index, add: false);
        }

        internal void SelectNode(int index, bool add)
        {
            if (!add)
            {
                _selection.Clear();
            }
            _edge = -1;
            if (0 <= index && index < _positions.Length)
            {
                _selection.Add(index);
            }

            UpdateCards();
            _selectNode(index);
        }

        internal int EdgeAtGraphPoint(Vector2 point)
        {
            const float RadiusSquared = 64f;
            int result = -1;
            float best = RadiusSquared;
            float selected = float.PositiveInfinity;
            for (int index = 0; index < _wires.Length; ++index)
            {
                if (_wires[index].Path == null)
                {
                    continue;
                }

                float distance = DspGraphWireRouter.DistanceSquared(_wires[index].Path, point);
                if (index == _edge)
                {
                    selected = distance;
                }
                if (distance <= best)
                {
                    best = distance;
                    result = index;
                }
            }

            // Keep the selected wire on top when two projections coincide within rounding error.
            return selected <= RadiusSquared && selected <= best + 0.001f ? _edge : result;
        }

        internal bool SelectNextWire(int node, bool output)
        {
            int index = _edge;
            for (int remaining = _wires.Length; 0 < remaining; --remaining)
            {
                index = (index + 1) % _wires.Length;
                ref Wire wire = ref _wires[index];
                if (wire.Path != null && (output ? wire.FromNode : wire.ToNode) == node)
                {
                    SelectEdge(index);
                    return true;
                }
            }

            return false;
        }

        internal void SelectEdge(int index)
        {
            _selection.Clear();
            _edge = index;
            UpdateCards();
            _selectEdge(index);
        }

        internal void FrameSelection()
        {
            Rect bounds = new();
            bool hasBounds = false;
            for (int index = 0; index < _positions.Length; ++index)
            {
                bool endpoint = 0 <= _edge && _edge < _wires.Length && (_wires[_edge].FromNode == index || _wires[_edge].ToNode == index);
                if (0 < _selection.Count && !_selection.Contains(index) || _selection.Count == 0 && 0 <= _edge && !endpoint)
                {
                    continue;
                }

                Rect card = new(_positions[index], new Vector2(NodeWidth, _nodeHeights[index]));
                bounds = hasBounds
                    ? Rect.MinMaxRect(Mathf.Min(bounds.xMin, card.xMin), Mathf.Min(bounds.yMin, card.yMin), Mathf.Max(bounds.xMax, card.xMax), Mathf.Max(bounds.yMax, card.yMax))
                    : card;
                hasBounds = true;
            }

            if (!hasBounds || contentRect.width <= 0f || contentRect.height <= 0f)
            {
                return;
            }

            _zoom = Mathf.Clamp(Mathf.Min((contentRect.width - 64f) / bounds.width, (contentRect.height - 64f) / bounds.height), MinimumZoom, 1.15f);
            _pan = contentRect.center - bounds.center * _zoom;
            // Keep the selected card and its ports clear of the minimap without losing rows to a lower zoom.
            if (_selection.Count == 1)
            {
                Rect map = _minimap.layout;
                Vector2 middle = contentRect.center;
                float halfWidth = bounds.width * _zoom * 0.5f + 10f * PortScale(_zoom);
                float halfHeight = DisplayHeight(bounds.height, _zoom) * _zoom * 0.5f;
                float bottom = _pan.y + bounds.yMin * _zoom + 2f * halfHeight;
                if (0f < map.width && 0f < map.height && map.xMin < middle.x + halfWidth && map.yMin < bottom)
                {
                    if (2f * halfWidth + 8f <= map.xMin)
                    {
                        _pan.x -= middle.x + halfWidth - map.xMin + 4f;
                    }
                    else if (2f * halfHeight + 8f <= map.yMin)
                    {
                        _pan.y -= bottom - map.yMin + 4f;
                    }
                    else
                    {
                        _minimap.EnableInClassList("dxa-short-map", true);
                        _pan.y = contentRect.yMin + 4f - bounds.yMin * _zoom;
                    }
                }
            }
            SaveView();
            UpdateCards();
        }

        internal void Arrange()
        {
            ApplyLayout(AutomaticPositions());
        }

        internal void SpaceNodes()
        {
            ApplyLayout(_positions);
        }

        internal void MoveSelection(Vector2 delta)
        {
            PreviewMove(delta);
            for (int index = 0, count = _positions.Length; index < count; ++index)
            {
                if (!_dragPositions[index].Equals(_positions[index]))
                {
                    ApplyLayout(_dragPositions, drag: true);
                    return;
                }
            }
        }

        internal void AddNode()
        {
            ShowPicker(contentRect.center, -1, -1);
        }

        internal void FindNode()
        {
            OpenPicker(contentRect.center, "Find node", (query, result) =>
            {
                for (int index = 0; index < _asset.NodeCount; ++index)
                {
                    DspGraphNode node = _asset.Nodes[index];
                    string title = string.IsNullOrWhiteSpace(node?.Name) ? $"Unnamed node {index + 1}" : node.Name;
                    DspChainAsset chain = node?.Chain;
                    string chainName = chain == null ? "Junction" : chain.name;
                    if (title.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0 && chainName.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        continue;
                    }

                    int row = index;
                    result(title, chainName, () =>
                    {
                        SelectNode(row);
                        FrameSelection();
                    });
                }
            });
        }

        private void ApplyLayout(Vector2[] positions, bool drag = false)
        {
            Dictionary<int, Vector2> changes = new();
            for (int index = 0; index < positions.Length; ++index)
            {
                DspGraphNode node = _asset.Nodes[index];
                if (node == null)
                {
                    continue;
                }

                // Leave automatic nodes automatic unless the move displaced them.
                bool changed = drag ? !_requested[index].Equals(positions[index]) : !node.HasEditorPosition || !node.EditorPosition.Equals(positions[index]);
                if (changed)
                {
                    changes.Add(index, positions[index]);
                }
            }

            if (0 < changes.Count && !_edits.TryMove(changes, out string error))
            {
                _report(error);
            }
            else if (!drag)
            {
                SelectNode(-1);
                FrameSelection();
            }
        }

        private void FrameOnOpen(GeometryChangedEvent evt)
        {
            if (0f < evt.newRect.width && 0f < evt.newRect.height)
            {
                UnregisterCallback<GeometryChangedEvent>(FrameOnOpen);
                FrameSelection();
            }
        }

        private Vector2[] AutomaticPositions()
        {
            int count = _asset.NodeCount;
            int[] incoming = new int[count];
            int[] depth = new int[count];
            Queue<int> ready = new();
            foreach (Wire wire in _wires)
            {
                if (wire.Path != null)
                {
                    ++incoming[wire.ToNode];
                }
            }

            for (int index = 0; index < count; ++index)
            {
                if (incoming[index] == 0)
                {
                    ready.Enqueue(index);
                }
            }

            while (ready.TryDequeue(out int node))
            {
                foreach (Wire wire in _wires)
                {
                    if (wire.FromNode != node || wire.ToNode < 0)
                    {
                        continue;
                    }

                    int to = wire.ToNode;
                    depth[to] = Mathf.Max(depth[to], depth[node] + 1);
                    if (--incoming[to] == 0)
                    {
                        ready.Enqueue(to);
                    }
                }
            }

            float[] nextY = new float[count];
            Vector2[] positions = new Vector2[count];
            for (int index = 0; index < count; ++index)
            {
                int column = depth[index];
                positions[index] = new Vector2(column * ColumnPitch, nextY[column]);
                nextY[column] += _nodeHeights[index] + VerticalSpacing;
            }

            return positions;
        }

        private void AddModuleKnobs(VisualElement card, DspGraphNode node, int index, DspGraphAsset module)
        {
            VisualElement knobs = new();
            knobs.AddToClassList(KnobsClass);
            foreach (DspExposedKnob knob in module.ExposedKnobs)
            {
                float value = knob.DefaultValue;
                bool overridden = false;
                foreach (DspKnobValue entry in node.KnobValues)
                {
                    if (string.Equals(knob.Name, entry.Knob, StringComparison.Ordinal))
                    {
                        value = entry.Value;
                        overridden = true;
                        break;
                    }
                }

                VisualElement row = new() { name = knob.Name, userData = node.Name };
                row.AddToClassList(KnobRowClass);
                row.style.flexDirection = FlexDirection.Row;
                Toggle active = new() { value = overridden, tooltip = "Override the module's authored value" };
                FloatField field = new(knob.Name)
                {
                    value = value,
                    isDelayed = true,
                    tooltip = $"Range: {knob.MinimumValue} to {knob.MaximumValue}",
                };
                field.style.flexGrow = 1;
                field.labelElement.style.minWidth = 48;
                field.SetEnabled(overridden && knob.HasValidBounds);
                active.SetEnabled(knob.HasValidBounds);
                active.RegisterValueChangedCallback(evt =>
                {
                    if (!_edits.TrySetModuleKnob(index, knob.Name, evt.newValue ? field.value : null, out string error))
                    {
                        active.SetValueWithoutNotify(evt.previousValue);
                        _report(error);
                    }
                });
                field.RegisterValueChangedCallback(evt =>
                {
                    if (!_edits.TrySetModuleKnob(index, knob.Name, evt.newValue, out string error))
                    {
                        field.SetValueWithoutNotify(evt.previousValue);
                        _report(error);
                    }
                });
                row.Add(active);
                row.Add(field);
                knobs.Add(row);
            }

            foreach (DspKnobValue saved in node.KnobValues)
            {
                if (DspGraphEdits.TryFindExposedKnob(module, saved.Knob, out _))
                {
                    continue;
                }

                knobs.Add(
                    new Button(() =>
                    {
                        if (!_edits.TrySetModuleKnob(index, saved.Knob, null, out string error))
                        {
                            _report(error);
                        }
                    })
                    {
                        text = string.IsNullOrWhiteSpace(saved.Knob) ? "Remove override" : $"Remove {saved.Knob}",
                        tooltip = "The module no longer exposes this knob.",
                    }
                );
            }

            card.Add(knobs);
        }

        private bool IsInsideKnobs(EventBase evt)
        {
            for (VisualElement element = evt.target as VisualElement; element != null && element != this; element = element.parent)
            {
                if (element.ClassListContains(KnobsClass))
                {
                    return true;
                }
            }

            return false;
        }

        private void DragUpdated(DragUpdatedEvent evt)
        {
            DspGraphAsset module = DraggedModule();
            if (module != null)
            {
                DragAndDrop.visualMode = _edits.CanAddModule(module, out _) ? DragAndDropVisualMode.Link : DragAndDropVisualMode.Rejected;
                evt.StopPropagation();
            }
        }

        private void DragPerformed(DragPerformEvent evt)
        {
            DspGraphAsset module = DraggedModule();
            if (module == null)
            {
                return;
            }

            Vector2 position = (this.WorldToLocal(evt.mousePosition) - _pan) / _zoom;
            if (_edits.TryAddModule(module, position, out string error))
            {
                DragAndDrop.AcceptDrag();
                SelectNode(_asset.NodeCount - 1);
            }
            else
            {
                _report(error);
            }

            evt.StopPropagation();
        }

        private void PreviewMove(Vector2 delta)
        {
            // Every node starts where the user sees it, even if several were saved on the same spot.
            Array.Copy(_positions, _dragPositions, _positions.Length);
            if (9f < delta.sqrMagnitude)
            {
                foreach (int index in _selection)
                {
                    _dragPositions[index] += delta / _zoom;
                }
                SpacePositions(_dragPositions, _nodeHeights, _order);
            }
        }

        private void UpdateCards()
        {
            if (_draggingNodes)
            {
                PreviewMove(_pointer - _down);
            }

            bool layoutChanged = false;
            bool compact = _zoom < CompactZoom;
            for (int index = 0; index < _positions.Length && index < _cards.childCount; ++index)
            {
                Rect rect = CardRect(index);
                if (_wireCards[index] != rect)
                {
                    layoutChanged = true;
                    _wireCards[index] = rect;
                }

                VisualElement card = _cards[index];
                card.style.left = rect.x;
                card.style.top = rect.y;
                card.style.width = rect.width;
                card.style.height = rect.height;
                card.style.fontSize = Mathf.Clamp(13f * _zoom, 8f, 19f);
                card.EnableInClassList("dxaudio-selected", _selection.Contains(index));
                // Title padding alone can exceed the width of a card at minimum zoom.
                card.EnableInClassList("dxaudio-graph-compact", compact);
                card[0].style.display = compact ? DisplayStyle.None : DisplayStyle.Flex;
                card[1].style.display = _zoom < 0.58f ? DisplayStyle.None : DisplayStyle.Flex;
                card[2].style.display = _zoom < 0.75f ? DisplayStyle.None : DisplayStyle.Flex;
                if (4 < card.childCount && card[4].ClassListContains(KnobsClass))
                {
                    card[4].style.display = _zoom < 0.75f ? DisplayStyle.None : DisplayStyle.Flex;
                }
            }

            if (layoutChanged)
            {
                _router.Layout(_wireCards, _zoom);
                for (int index = 0; index < _wires.Length; ++index)
                {
                    ref Wire wire = ref _wires[index];
                    if (wire.Path == null)
                    {
                        continue;
                    }

                    _router.Route(Port(wire.FromNode, output: true), Port(wire.ToNode, output: false), wire.Path);
                    Vector2 point = DspGraphWireRouter.Midpoint(wire.Path);
                    Label label = wire.Label;
                    label.style.left = point.x;
                    label.style.top = point.y;
                }
            }

            if (0 <= _source)
            {
                Vector2 end = 0 <= _target ? Port(_target, output: false) : _pointer - _pan;
                _router.Route(Port(_source, output: true), end, _preview, preview: true);
            }

            TranslateGraph();
            RefreshMinimap();
            _graphLayer.MarkDirtyRepaint();
        }

        private void TranslateGraph()
        {
            _graphLayer.style.translate = new Translate(_pan.x, _pan.y);
        }

        private Rect GraphViewport()
        {
            Rect rect = contentRect;
            return new Rect((rect.position - _pan) / _zoom, rect.size / _zoom);
        }

        private void RefreshMinimap()
        {
            if (_selection.Count != 1)
            {
                _minimap.EnableInClassList("dxa-short-map", false);
            }
            _minimap.Refresh(_positions.Length, GraphViewport(), _input, _output);
        }

        private void CenterGraph(Vector2 point)
        {
            if (_pointerId == -1)
            {
                ClosePicker();
                Focus();
                _pan = contentRect.center - point * _zoom;
                SaveView();
                TranslateGraph();
                _minimap.MoveViewport(GraphViewport());
            }
        }

        private void UpdateMeters()
        {
            DspGraphMeterTap live = _zoom < 0.58f ? null : _audition.GetGraphMeters(_asset);
            if (_externalMeters && live == null)
            {
                return;
            }

            DisplayMeters(live);
        }

        private Rect CardRect(int index)
        {
            Rect card = GraphCardRect(index);
            return new Rect(card.position * _zoom, card.size * _zoom);
        }

        private Rect GraphCardRect(int index)
        {
            Vector2 position = _draggingNodes ? _dragPositions[index] : _positions[index];
            return new Rect(position, new Vector2(NodeWidth, DisplayHeight(_nodeHeights[index], _zoom)));
        }

        private Vector2 Port(int index, bool output)
        {
            return PortPosition(CardRect(index), output, _zoom);
        }

        private void PointerDown(PointerDownEvent evt)
        {
            if (IsInsideKnobs(evt))
            {
                return;
            }

            if (_picker != null && evt.target is VisualElement target && (target == _picker || _picker.Contains(target)))
            {
                return;
            }

            ClosePicker();
            if (_pointerId != -1)
            {
                return;
            }

            Vector2 point = this.WorldToLocal(evt.position);
            int node = HitNode(point);
            int edge = node < 0 ? EdgeAtGraphPoint(point - _pan) : -1;
            if (evt.button == 0 && evt.clickCount == 2 && 0 <= node)
            {
                DspGraphAsset module = _asset.Nodes[node]?.Module;
                if (module != null)
                {
                    _openModule(module);
                    evt.StopPropagation();
                    return;
                }
            }

            if (evt.button == 1)
            {
                if (node < 0)
                {
                    ShowPicker(point, -1, edge);
                }
                else
                {
                    ShowNodeMenu(node);
                }

                evt.StopPropagation();
                return;
            }

            if (evt.button != 0 && evt.button != 2)
            {
                return;
            }

            Focus();
            _pointerId = evt.pointerId;
            _down = point;
            _pointer = point;
            _initialPan = _pan;
            _panning = evt.button == 2;
            if (!_panning)
            {
                _source = HitPort(point, output: true);
                if (_source < 0)
                {
                    int input = node < 0 ? HitPort(point, output: false) : -1;
                    if (0 <= node)
                    {
                        if (!evt.shiftKey && !_selection.Contains(node))
                        {
                            _selection.Clear();
                        }

                        _selection.Add(node);
                        _edge = -1;
                        _draggingNodes = true;
                        _selectNode(node);
                    }
                    else if (input < 0 || !SelectNextWire(input, output: false))
                    {
                        _selection.Clear();
                        _edge = edge;
                        _boxing = edge < 0;
                        if (_boxing)
                        {
                            _selectNode(-1);
                        }
                        else
                        {
                            SelectEdge(edge);
                        }
                    }
                }
            }

            this.CapturePointer(evt.pointerId);
            UpdateCards();
            evt.StopPropagation();
        }

        private void PointerMove(PointerMoveEvent evt)
        {
            if (evt.pointerId != _pointerId)
            {
                return;
            }

            _pointer = this.WorldToLocal(evt.position);
            if (_panning)
            {
                _pan = _initialPan + _pointer - _down;
                TranslateGraph();
                _minimap.MoveViewport(GraphViewport());
                evt.StopPropagation();
                return;
            }

            if (0 <= _source)
            {
                int target = HitPort(_pointer, output: false);
                if (target != _target)
                {
                    _target = target;
                    string reason = string.Empty;
                    _validTarget = 0 <= target && _edits.CanConnect(_source, target, out reason);
                    _connectionFeedback.text = _validTarget ? "Release to connect" : reason;
                    _connectionFeedback.style.display = 0 <= target ? DisplayStyle.Flex : DisplayStyle.None;
                }
            }

            UpdateCards();
            evt.StopPropagation();
        }

        private void PointerUp(PointerUpEvent evt)
        {
            if (evt.pointerId != _pointerId)
            {
                return;
            }

            Vector2 point = this.WorldToLocal(evt.position);
            Vector2 delta = point - _down;
            int source = _source;
            bool showPicker = false;
            if (_panning)
            {
                SaveView();
            }
            else if (0 <= source && delta.sqrMagnitude <= 9f && HitPort(point, output: true) == source)
            {
                SelectNextWire(source, output: true);
            }
            else if (0 <= source)
            {
                int to = HitPort(point, output: false);
                if (0 <= to)
                {
                    if (!_edits.TryConnect(source, to, out string error))
                    {
                        _report(error);
                    }
                }
                else if (HitNode(point) < 0 && 25f < delta.sqrMagnitude && contentRect.Contains(point))
                {
                    showPicker = true;
                }
            }
            else if (_draggingNodes)
            {
                MoveSelection(delta);
            }
            else if (_boxing && 9f < delta.sqrMagnitude)
            {
                Rect box = Box(_down - _pan, point - _pan);
                int first = -1;
                for (int index = 0; index < _positions.Length; ++index)
                {
                    if (box.Overlaps(CardRect(index)))
                    {
                        _selection.Add(index);
                        if (first < 0)
                        {
                            first = index;
                        }
                    }
                }

                _selectNode(first);
            }

            CancelGesture();
            if (showPicker)
            {
                ShowPicker(point, source, -1);
            }

            evt.StopPropagation();
        }

        private void CancelGesture()
        {
            int previous = _pointerId;
            _pointerId = -1;
            _panning = false;
            _draggingNodes = false;
            _boxing = false;
            _source = -1;
            _target = -1;
            _validTarget = false;
            _connectionFeedback.style.display = DisplayStyle.None;
            if (0 <= previous && this.HasPointerCapture(previous))
            {
                this.ReleasePointer(previous);
            }

            UpdateCards();
        }

        private void Zoom(WheelEvent evt)
        {
            if (_picker != null || _pointerId != -1)
            {
                return;
            }

            Vector2 point = this.WorldToLocal(evt.mousePosition);
            float zoom = Mathf.Clamp(_zoom * Mathf.Pow(1.1f, -evt.delta.y / 3f), MinimumZoom, MaximumZoom);
            _pan = point - (point - _pan) * (zoom / _zoom);
            _zoom = zoom;
            SaveView();
            UpdateCards();
            evt.StopPropagation();
        }

        private void SaveView()
        {
            if (_viewKey != null)
            {
                SessionState.SetVector3(_viewKey, new Vector3(_pan.x, _pan.y, _zoom));
            }
        }

        private void KeyDown(KeyDownEvent evt)
        {
            if (IsInsideKnobs(evt))
            {
                return;
            }

            if (evt.keyCode == KeyCode.Escape)
            {
                ClosePicker();
                CancelGesture();
                Focus();
            }
            else if (_picker == null && evt.keyCode == KeyCode.Home)
            {
                FrameSelection();
            }
            else if (_picker == null && evt.keyCode == KeyCode.F && evt.actionKey)
            {
                FindNode();
            }
            else if (_picker == null && evt.keyCode == KeyCode.A && !evt.actionKey)
            {
                AddNode();
            }
            else if (_picker == null && (evt.keyCode == KeyCode.Delete || evt.keyCode == KeyCode.Backspace))
            {
                if (!_edits.TryDelete(_selection, 0 <= _edge ? new[] { _edge } : Array.Empty<int>(), out string error))
                {
                    _report(error);
                }
                else
                {
                    _selection.Clear();
                    _edge = -1;
                    _selectNode(-1);
                    UpdateCards();
                }
            }
            else
            {
                return;
            }

            evt.StopPropagation();
        }

        private void ShowNodeMenu(int node)
        {
            if (!_selection.Contains(node))
            {
                SelectNode(node);
            }

            GenericMenu menu = new();
            menu.AddItem(new GUIContent("Encapsulate Selection"), false, EncapsulateSelection);
            DspGraphAsset module = _asset.Nodes[node]?.Module;
            if (module != null && _selection.Count == 1)
            {
                menu.AddItem(new GUIContent("Open Module"), false, () => _openModule(module));
                menu.AddItem(new GUIContent("Unpack Module"), false, () =>
                {
                    if (_edits.TryUnpack(node, _positions[node], out string error))
                    {
                        SelectNode(node);
                    }
                    else
                    {
                        _report(error);
                    }
                });
            }

            menu.ShowAsContext();
        }

        private void EncapsulateSelection()
        {
            string path = EditorUtility.SaveFilePanelInProject("Create DSP Module", "DSP Module", "asset", "Choose where to save the module.");
            if (string.IsNullOrEmpty(path))
            {
                return;
            }

            Vector2 center = Vector2.zero;
            foreach (int index in _selection)
            {
                center += _positions[index];
            }

            if (_edits.TryEncapsulate(_selection, path, center / _selection.Count, out int node, out string error))
            {
                SelectNode(node);
            }
            else
            {
                _report(error);
            }
        }

        private void ShowPicker(Vector2 point, int source, int edge)
        {
            Vector2 position = (point - _pan) / _zoom;
            string[] guids = AssetDatabase.FindAssets("t:DspChainAsset");
            List<string> paths = new(guids.Length);
            foreach (string guid in guids)
            {
                paths.Add(AssetDatabase.GUIDToAssetPath(guid));
            }

            paths.Sort(StringComparer.OrdinalIgnoreCase);
            OpenPicker(point, 0 <= edge ? "Insert node on wire" : "Add node", (query, result) =>
            {
                void AddResult(string title, DspChainAsset chain, string path)
                {
                    result(title, path, () => CreateNode(title, chain, position, source, edge));
                }

                if (
                    DspNodeRegistry.TryGetByTypeId(DspNodeRegistry.JunctionTypeId, out DspNodeDescriptor junctionDescriptor)
                    && 0 <= junctionDescriptor.DisplayName.IndexOf(query, StringComparison.OrdinalIgnoreCase)
                )
                {
                    AddResult(junctionDescriptor.DisplayName, null, junctionDescriptor.TypeId);
                }

                if (edge < 0 && source < 0)
                {
                    IReadOnlyList<DspNodeDescriptor> sourceDescriptors = DspNodeRegistry.SourceNodes;
                    for (int index = 0; index < sourceDescriptors.Count; ++index)
                    {
                        DspNodeDescriptor descriptor = sourceDescriptors[index];
                        if (
                            descriptor.DisplayName.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0
                            && descriptor.TypeId.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0
                        )
                        {
                            continue;
                        }

                        if (!DspGraphJsonEditor.HasSourceAsset(descriptor.TypeId))
                        {
                            continue;
                        }

                        DspNodeDescriptor captured = descriptor;
                        result(captured.DisplayName, captured.TypeId, () => CreateRegisteredSourceNode(captured, position));
                    }
                }

                int visible = 0;
                foreach (string path in paths)
                {
                    if (path.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        continue;
                    }

                    DspChainAsset chain = AssetDatabase.LoadAssetAtPath<DspChainAsset>(path);
                    if (chain != null)
                    {
                        AddResult(chain.name, chain, path);
                        if (60 <= ++visible)
                        {
                            break;
                        }
                    }
                }
            });
        }

        private void CreateRegisteredSourceNode(DspNodeDescriptor descriptor, Vector2 position)
        {
            if (!DspGraphJsonEditor.TryCreateSourceAsset(descriptor.TypeId, out DspSourceAsset sourceAsset))
            {
                _report($"Cannot create source asset for \"{descriptor.TypeId}\".");
                return;
            }

            string name = _edits.NextName(descriptor.DisplayName.Trim());
            if (_edits.TryAddSource(name, sourceAsset, position, out string error))
            {
                SelectNode(_edits.Resolve(name));
            }
            else
            {
                UnityEngine.Object.DestroyImmediate(sourceAsset);
                _report(error);
            }
        }

        private void CreateNode(string title, DspChainAsset chain, Vector2 position, int source, int edge)
        {
            string name = _edits.NextName(title.Trim());
            bool changed;
            string error;
            if (0 <= edge)
            {
                changed = _edits.TryInsert(edge, name, chain, position, out error);
            }
            else if (0 <= source)
            {
                changed = _edits.TryAddConnected(source, name, chain, position, out error);
            }
            else
            {
                changed = _edits.TryAdd(name, chain, position, out error);
            }

            if (changed)
            {
                int selected = _edits.Resolve(name);
                SelectNode(selected);
            }
            else
            {
                _report(error);
            }
        }

        private void OpenPicker(Vector2 point, string title, Action<string, Action<string, string, Action>> populate)
        {
            ClosePicker();
            _picker = new VisualElement();
            _picker.AddToClassList("dxaudio-graph-picker");
            _picker.style.left = Mathf.Clamp(point.x, 0f, Mathf.Max(0f, contentRect.width - 245f));
            _picker.style.top = Mathf.Clamp(point.y, 0f, Mathf.Max(0f, contentRect.height - 215f));
            _picker.style.width = Mathf.Min(240f, contentRect.width);
            _picker.style.height = Mathf.Min(210f, contentRect.height);
            TextField search = new() { tooltip = "Type to filter. Use Up and Down to select, Enter to confirm, and Escape to close." };
            ScrollView results = new();
            results.style.flexGrow = 1f;
            results.style.minHeight = 0f;
            Label heading = new(title);
            heading.AddToClassList("dxaudio-graph-text");
            _picker.Add(heading);
            _picker.Add(search);
            _picker.Add(results);
            Add(_picker);
            List<Action> choices = new();
            int selected = -1;
            void SelectResult(int index, bool scroll)
            {
                if (0 <= selected)
                {
                    results.contentContainer[selected].RemoveFromClassList("dxaudio-selected");
                }

                selected = index;
                VisualElement row = results.contentContainer[selected];
                row.AddToClassList("dxaudio-selected");
                if (scroll)
                {
                    results.ScrollTo(row);
                }
            }

            void Rebuild(string query)
            {
                results.Clear();
                choices.Clear();
                selected = -1;
                populate(query.Trim(), (name, details, choose) =>
                {
                    void Finish()
                    {
                        ClosePicker();
                        choose();
                        Focus();
                    }

                    choices.Add(Finish);
                    Button result = new(Finish) { text = name, tooltip = details };
                    result.AddToClassList("dxaudio-graph-result");
                    results.Add(result);
                });

                if (choices.Count == 0)
                {
                    Label empty = new("No matching nodes.");
                    empty.AddToClassList("dxaudio-graph-text");
                    results.Add(empty);
                }
                else
                {
                    results.scrollOffset = Vector2.zero;
                    SelectResult(0, scroll: false);
                }
            }

            search.RegisterValueChangedCallback(evt => Rebuild(evt.newValue));
            _picker.RegisterCallback<KeyDownEvent>(
                evt =>
                {
                    if (evt.keyCode == KeyCode.Escape)
                    {
                        ClosePicker();
                        Focus();
                        evt.StopImmediatePropagation();
                    }
                },
                TrickleDown.TrickleDown
            );
            search.RegisterCallback<KeyDownEvent>(
                evt =>
                {
                    if (evt.keyCode == KeyCode.Return || evt.keyCode == KeyCode.KeypadEnter)
                    {
                        if (0 <= selected)
                        {
                            choices[selected]();
                        }

                        evt.StopImmediatePropagation();
                    }
                    else if (evt.keyCode == KeyCode.UpArrow || evt.keyCode == KeyCode.DownArrow)
                    {
                        if (0 <= selected)
                        {
                            int direction = evt.keyCode == KeyCode.UpArrow ? -1 : 1;
                            SelectResult(Mathf.Clamp(selected + direction, 0, choices.Count - 1), scroll: true);
                        }

                        evt.StopImmediatePropagation();
                    }
                },
                TrickleDown.TrickleDown
            );
            Rebuild(string.Empty);
            search.Focus();
        }

        private void ClosePicker()
        {
            if (_picker != null)
            {
                _picker.RemoveFromHierarchy();
                _picker = null;
            }
        }

        private int HitNode(Vector2 point)
        {
            point -= _pan;
            for (int index = _positions.Length - 1; 0 <= index; index--)
            {
                if (CardRect(index).Contains(point))
                {
                    return index;
                }
            }

            return -1;
        }

        private int HitPort(Vector2 point, bool output)
        {
            point -= _pan;
            float radius = 11f * PortScale(_zoom);
            for (int index = _positions.Length - 1; 0 <= index; index--)
            {
                if ((output || _acceptsInput[index]) && (Port(index, output) - point).sqrMagnitude <= radius * radius)
                {
                    return index;
                }
            }

            return -1;
        }

        private void ResolveColors(CustomStyleResolvedEvent evt)
        {
            ICustomStyle style = evt.customStyle;
            bool hasOpacity = style.TryGetValue(MarqueeOpacity, out float opacity);
            _colorsResolved =
                style.TryGetValue(AccentColor, out _accent)
                && style.TryGetValue(WireColors[0], out _wireColors[0])
                && style.TryGetValue(RejectedColor, out _rejected)
                && hasOpacity;
            _marquee = _accent;
            _marquee.a = opacity;
            if (_colorsResolved)
            {
                for (int index = 1; index < WireColors.Length; ++index)
                {
                    if (!style.TryGetValue(WireColors[index], out _wireColors[index]))
                    {
                        _wireColors[index] = _wireColors[0];
                    }
                }

                _minimap.SetColors(_accent, _wireColors[2], _wireColors[1], _wireColors[3]);
            }

            _graphLayer.MarkDirtyRepaint();
        }

        private void Draw(MeshGenerationContext context)
        {
            if (!_colorsResolved)
            {
                return;
            }

            float scale = PortScale(_zoom);
            float stroke = _router.StrokeWidth;
            for (int index = 0; index < _wires.Length; ++index)
            {
                if (index != _edge)
                {
                    ref Wire wire = ref _wires[index];
                    DrawWire(context, wire.Path, _wireColors[wire.ColorIndex], stroke);
                }
            }

            // Keep the whole selection visible through crossings and shared passages.
            if (0 <= _edge && _edge < _wires.Length)
            {
                DrawWire(context, _wires[_edge].Path, _accent, _router.SelectedWidth);
            }

            if (0 <= _source)
            {
                Color candidate = 0 <= _target && !_validTarget ? _rejected : _accent;
                DrawWire(context, _preview, candidate, 1.5f * stroke);
            }

            for (int index = 0; index < _positions.Length; ++index)
            {
                float inputRadius = (index == _target ? TargetPortRadius : PortRadius) * scale;
                Color inputColor = index == _target ? (_validTarget ? _accent : _rejected) : _wireColors[0];
                if (_acceptsInput[index])
                {
                    DrawRect(context, new Rect(Port(index, output: false) - Vector2.one * inputRadius, Vector2.one * (2f * inputRadius)), inputColor);
                }

                float outputRadius = PortRadius * scale;
                DrawRect(context, new Rect(Port(index, output: true) - Vector2.one * outputRadius, Vector2.one * (2f * outputRadius)), _accent);
            }

            if (_boxing)
            {
                DrawRect(context, Box(_down - _pan, _pointer - _pan), _marquee);
            }
        }

        internal struct Wire
        {
            internal int ColorIndex;
            internal int FromNode;
            internal int ToNode;
            internal List<Vector2> Path;
            internal Label Label;
            internal string SourceName;
            internal int Decibels;
            internal string Status;
        }
    }
}
