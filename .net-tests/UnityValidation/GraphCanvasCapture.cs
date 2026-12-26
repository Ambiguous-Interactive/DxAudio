namespace WallstopStudios.DxAudio.Validation
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.IO;
    using System.Reflection;
    using UnityEditor;
    using UnityEditor.UIElements;
    using UnityEngine;
    using UnityEngine.Rendering;
    using UnityEngine.UIElements;
    using Object = UnityEngine.Object;

    internal static class GraphCanvasCapture
    {
        private const int Width = 1920;
        private const int Height = 1080;
        private const int Frames = 300;
        private const BindingFlags InstanceMethods = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private static readonly Vector2 FirstPanPosition = new(493f, 232f);
        private static readonly Vector2 SecondPanPosition = new(499f, 232f);

        public static void Run()
        {
            string output = Environment.GetEnvironmentVariable("DXAUDIO_CANVAS_CAPTURE");
            if (string.IsNullOrWhiteSpace(output) || SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
            {
                throw new InvalidOperationException("Graph capture needs an output directory and a graphics device.");
            }

            Directory.CreateDirectory(output);
            DspGraphAsset graph = CreateFixture(out DspGraphAsset module);
            Type windowType = Type.GetType("WallstopStudios.DxAudio.Editor.DxAudioAuthoringWindow, WallstopStudios.DxAudio.Editor", true);
            EditorWindow window = (EditorWindow)ScriptableObject.CreateInstance(windowType);
            PanelSettings settings = ScriptableObject.CreateInstance<PanelSettings>();
            RenderTexture target = new(Width, Height, 24, RenderTextureFormat.ARGB32);
            GameObject host = new("DxAudio Canvas Capture");
            host.SetActive(false);
            RenderTexture previous = RenderTexture.active;
            try
            {
                if (!target.Create())
                {
                    throw new InvalidOperationException("Unity could not create the graph capture render target.");
                }

                settings.targetTexture = target;
                settings.scaleMode = PanelScaleMode.ConstantPixelSize;
                settings.scale = 1f;
                settings.themeStyleSheet = AssetDatabase.LoadAssetAtPath<ThemeStyleSheet>("Assets/DxAudioCaptureTheme.tss");
                if (settings.themeStyleSheet == null)
                {
                    throw new InvalidOperationException("Unity did not import the capture theme.");
                }

                UIDocument document = host.AddComponent<UIDocument>();
                document.panelSettings = settings;
                host.SetActive(true);
                VisualElement view = window.rootVisualElement;
                document.rootVisualElement.Add(view);
                view.StretchToParentSize();
                Required(windowType, "CreateGUI").Invoke(window, null);
                MethodInfo setTarget = Required(windowType, "SetTarget", typeof(Object));
                setTarget.Invoke(window, new object[] { graph });

                IPanel panel = view.panel ?? throw new InvalidOperationException("The graph view has no offscreen panel.");
                Action<Event> repaint = (Action<Event>)Required(panel.GetType(), "Repaint", typeof(Event)).CreateDelegate(typeof(Action<Event>), panel);
                Action render = (Action)Required(panel.GetType(), "Render").CreateDelegate(typeof(Action), panel);
                Event redraw = new() { type = EventType.Repaint };
                RenderTexture.active = target;
                VisualElement canvas = GetCanvas(view);
                Action frame = (Action)Required(canvas.GetType(), "FrameSelection").CreateDelegate(typeof(Action), canvas);
                for (int index = 0; index < 3; ++index)
                {
                    Paint(canvas, repaint, render, redraw);
                }

                frame();
                Action<Vector2> center = (Action<Vector2>)Required(canvas.GetType(), "CenterGraph", typeof(Vector2)).CreateDelegate(typeof(Action<Vector2>), canvas);
                VerifyPan(canvas, center, repaint, render, redraw);
                for (int index = 0; index < 60; ++index)
                {
                    center((index & 1) == 0 ? FirstPanPosition : SecondPanPosition);
                    Paint(canvas, repaint, render, redraw);
                }

                if (canvas.layout.width < 900f || canvas.layout.height < 500f)
                {
                    throw new InvalidOperationException($"Graph canvas has an unexpected size of {canvas.layout.size}.");
                }

                frame();
                Paint(canvas, repaint, render, redraw);
                Sample stationary = Measure(canvas, repaint, render, redraw, null);
                Sample moving = Measure(canvas, repaint, render, redraw, center);
                frame();
                // Measure both revisions on the saved layout before trying Space Nodes on versions that support it.
                WritePng(target, Path.Combine(output, "saved-layout.png"), canvas, repaint, render, redraw);
                MethodInfo space = canvas.GetType().GetMethod("SpaceNodes", InstanceMethods, null, Type.EmptyTypes, null);
                if (space != null)
                {
                    space.Invoke(canvas, null);
                    Paint(canvas, repaint, render, redraw);
                    frame();
                }

                WritePng(target, Path.Combine(output, "overview.png"), canvas, repaint, render, redraw);
                bool light = canvas.ClassListContains("dxaudio--light");
                view.EnableInClassList("dxaudio--light", !light);
                canvas.EnableInClassList("dxaudio--light", !light);
                Paint(canvas, repaint, render, redraw);
                WritePng(target, Path.Combine(output, "alternate-theme.png"), canvas, repaint, render, redraw);
                view.EnableInClassList("dxaudio--light", light);
                canvas.EnableInClassList("dxaudio--light", light);
                Paint(canvas, repaint, render, redraw);

                // The first return wire crosses the full width of the graph between the two closest rows.
                Required(canvas.GetType(), "SelectEdge", typeof(int)).Invoke(canvas, new object[] { 3 });
                WritePng(target, Path.Combine(output, "selected-wire.png"), canvas, repaint, render, redraw);
                Required(canvas.GetType(), "SelectNode", typeof(int)).Invoke(canvas, new object[] { -1 });

                // Check the actual card width when title padding would otherwise cover the output port.
                FieldInfo zoom = canvas.GetType().GetField("_zoom", InstanceMethods) ?? throw new InvalidOperationException("The graph has no zoom field.");
                zoom.SetValue(canvas, 0.12f);
                Required(canvas.GetType(), "UpdateCards").Invoke(canvas, null);
                center(FirstPanPosition);
                WritePng(target, Path.Combine(output, "minimum-zoom.png"), canvas, repaint, render, redraw);
                float compactWidth = canvas.Q<VisualElement>(className: "dxaudio-graph-card").layout.width;
                frame();
                Paint(canvas, repaint, render, redraw);

                MethodInfo openModule = windowType.GetMethod("OpenModule", InstanceMethods, null, new[] { typeof(DspGraphAsset) }, null);
                if (openModule == null)
                {
                    setTarget.Invoke(window, new object[] { module });
                }
                else
                {
                    VerifyKnobFocus(canvas, windowType, window);
                    openModule.Invoke(window, new object[] { module });
                }

                canvas = GetCanvas(view);
                for (int index = 0; index < 3; ++index)
                {
                    Paint(canvas, repaint, render, redraw);
                }

                Required(canvas.GetType(), "FrameSelection").Invoke(canvas, null);
                WritePng(target, Path.Combine(output, "module.png"), canvas, repaint, render, redraw);

                int moduleCount = 0;
                foreach (DspGraphNode node in graph.Nodes)
                {
                    if (node.IsModule)
                    {
                        ++moduleCount;
                    }
                }

                Report result = new()
                {
                    unity = Application.unityVersion,
                    graphicsApi = SystemInfo.graphicsDeviceType.ToString(),
                    graphicsDevice = SystemInfo.graphicsDeviceName,
                    processor = SystemInfo.processorType,
                    skin = EditorGUIUtility.isProSkin ? "dark" : "light",
                    revision = Environment.GetEnvironmentVariable("DXAUDIO_CANVAS_REVISION"),
                    width = Width,
                    height = Height,
                    nodes = graph.NodeCount,
                    edges = graph.EdgeCount,
                    modules = moduleCount,
                    minimumZoomCardWidth = compactWidth,
                    stationary = stationary,
                    moving = moving,
                };
                File.WriteAllText(Path.Combine(output, "report.json"), JsonUtility.ToJson(result, true));
                CaptureSharedPorts(output, window, target, repaint, render, redraw);
                CaptureSignalGraph(output, window, graph, target, repaint, render, redraw);
                CaptureCue(output, document, target, repaint, render, redraw);
                CaptureMonitor(output, target);
                UnityEngine.Debug.Log("DxAudio graph canvas capture passed.");
            }
            finally
            {
                RenderTexture.active = previous;
                Object.DestroyImmediate(host);
                Object.DestroyImmediate(window);
                Object.DestroyImmediate(settings);
                target.Release();
                Object.DestroyImmediate(target);
            }
        }

        private static void CaptureSignalGraph(string output, EditorWindow window, DspGraphAsset graph, RenderTexture target, Action<Event> repaint, Action render, Event redraw)
        {
            VisualElement view = window.rootVisualElement;
            Required(window.GetType(), "SetTarget", typeof(Object)).Invoke(window, new object[] { graph });
            // Older baselines do not have the graph transport.
            if (view.Q(className: "dxa-graph-transport") == null)
            {
                return;
            }

            VisualElement canvas = GetCanvas(view);
            Required(canvas.GetType(), "SelectNode", typeof(int)).Invoke(canvas, new object[] { 1 });
            using StreamWriter layout = File.CreateText(Path.Combine(output, "graph-bounds.csv"));
            layout.WriteLine("image,control,left,top,right,bottom");

            void Capture(int width, int height)
            {
                view.style.right = Width - width;
                view.style.bottom = Height - height;
                for (int pass = 0; pass < 6; ++pass)
                {
                    Paint(canvas, repaint, render, redraw);
                }
                Required(canvas.GetType(), "FrameSelection").Invoke(canvas, null);
                Paint(canvas, repaint, render, redraw);
                string image = $"graph-{width}.png";
                WritePng(target, Path.Combine(output, image), canvas, repaint, render, redraw, width, height);
                void Record(string key, VisualElement item)
                {
                    if (item == null)
                    {
                        throw new InvalidOperationException($"Signal Graph has no {key} at {width} x {height}.");
                    }
                    Rect bounds = item.worldBound;
                    layout.WriteLine(FormattableString.Invariant($"{image},{key},{bounds.xMin},{bounds.yMin},{bounds.xMax},{bounds.yMax}"));
                }
                Record("area", canvas);
                Record("problems", view.Q("DxAudioGraphProblems"));
                Record("budgets", view.Q("DxAudioGraphBudgets"));
                Record("browser", view.Q(className: "dxaudio-assets"));
                Record("inspector", view.Q(className: "dxa-graph-inspector"));
                VisualElement controls = view.Q(className: "dxa-graph-transport");
                Record("controls", controls);
                foreach (string key in new[] { "dxa-monitor-gain", "dxa-monitor-peak", "dxa-graph-state", "dxa-graph-clip", "dxa-graph-heading", "dxa-play", "dxa-stop" })
                {
                    Record(key, controls.Q(className: key));
                }
                Record("minimap", canvas.Q("DxAudioGraphMinimap"));
                Record("selected", canvas.Q(className: "dxaudio-selected"));
            }

            Capture(1440, 860);
            Capture(1280, 720);
            Capture(760, 620);
            Capture(680, 400);

            Type fixture = Type.GetType("WallstopStudios.DxAudio.Tests.Editor.GraphSignalFixture, WallstopStudios.DxAudio.Tests.Editor");
            if (fixture == null)
            {
                return;
            }

            MethodInfo run = fixture.GetMethod("Capture", BindingFlags.Public | BindingFlags.Static) ?? throw new MissingMethodException(fixture.FullName, "Capture");
            run.Invoke(null, new object[] { view, (Action<DspGraphAsset>)Show, (Action)Save });

            void Show(DspGraphAsset example)
            {
                view.style.right = Width - 1440;
                view.style.bottom = Height - 860;
                Required(window.GetType(), "SetTarget", typeof(Object)).Invoke(window, new object[] { example });
                canvas = GetCanvas(view);
                for (int pass = 0; pass < 6; ++pass)
                {
                    Paint(canvas, repaint, render, redraw);
                }
            }

            void Save()
            {
                for (int pass = 0; pass < 6; ++pass)
                {
                    Paint(canvas, repaint, render, redraw);
                }

                VisualElement spectrum = view.Q(className: "dxaudio-graph-spectrum");
                if (spectrum == null || spectrum.resolvedStyle.display == DisplayStyle.None || !(0f < spectrum.layout.height))
                {
                    throw new InvalidOperationException("The selected stage has no visible spectrum.");
                }

                WritePng(target, Path.Combine(output, "signal-graph.png"), canvas, repaint, render, redraw, 1440, 860);
            }
        }

        private static void CaptureSharedPorts(string output, EditorWindow window, RenderTexture target, Action<Event> repaint, Action render, Event redraw)
        {
            DspGraphNode[] nodes = { new("Input", null), new("Drums", null), new("Bass", null), new("Voice", null), new("Keys", null), new("Strings", null), new("Output", null) };
            DspGraphEdge[] edges = new DspGraphEdge[10];
            for (int index = 0; index < 5; ++index)
            {
                string name = nodes[index + 1].Name;
                edges[index * 2] = new DspGraphEdge("Input", name);
                edges[index * 2 + 1] = new DspGraphEdge(name, "Output");
            }

            DspGraphAsset graph = DspGraphAsset.Create(
                new DspGraphOptions
                {
                    Nodes = nodes,
                    Edges = edges,
                    InputNode = "Input",
                    OutputNode = "Output",
                }
            );
            AssetDatabase.CreateAsset(graph, "Assets/Shared Ports.asset");
            // The first four cards enclose the output of Input. Keys covers Bass.
            SetPositions(graph, new Vector2[] { new(0f, 90f), new(100f, 32f), new(222f, 90f), new(100f, 148f), new(222f, 90f), new(222f, 260f), new(540f, 90f) });
            string original = EditorJsonUtility.ToJson(graph);
            Required(window.GetType(), "SetTarget", typeof(Object)).Invoke(window, new object[] { graph });
            VisualElement canvas = GetCanvas(window.rootVisualElement);
            for (int index = 0; index < 3; ++index)
            {
                Paint(canvas, repaint, render, redraw);
            }
            Required(canvas.GetType(), "FrameSelection").Invoke(canvas, null);
            WritePng(target, Path.Combine(output, "enclosed.png"), canvas, repaint, render, redraw);

            VisualElement cards = canvas.Q<VisualElement>(className: "dxaudio-graph-card").parent;
            Rect source = cards[0].worldBound;
            Rect sink = cards[6].worldBound;
            Vector2 from = new(source.xMax + 6f, source.center.y);
            Vector2 to = new(sink.xMin - 6f, sink.center.y);
            FieldInfo selected = window.GetType().GetField("_selectedEdge", InstanceMethods);
            bool cycles = canvas.GetType().GetMethod("SelectNextWire", InstanceMethods) != null;
            for (int port = 0; port < 2; ++port)
            {
                Vector2 point = port == 0 ? from : to;
                Required(canvas.GetType(), "SelectNode", typeof(int)).Invoke(canvas, new object[] { -1 });
                for (int step = 0; step <= 5; ++step)
                {
                    Gesture(canvas, point, point);
                    int expected = step % 5 * 2 + port;
                    if (cycles && (int)selected.GetValue(window) != expected)
                    {
                        throw new InvalidOperationException($"Click {step + 1} at port {port} did not select edge {expected}.");
                    }

                    if (port == 0 && step == 4)
                    {
                        WritePng(target, Path.Combine(output, "shared-port.png"), canvas, repaint, render, redraw);
                    }
                }
            }

            if (EditorJsonUtility.ToJson(graph) != original)
            {
                throw new InvalidOperationException("Opening the graph or clicking a port edited the asset.");
            }

            if (cycles)
            {
                Vector2 empty = new(source.xMin - 6f, source.center.y);
                Gesture(canvas, empty, empty);
                bool cleared = (int)selected.GetValue(window) == -1;
                Gesture(canvas, empty, source.max);
                if (!cleared || (int)window.GetType().GetField("_selectedNode", InstanceMethods).GetValue(window) != 0)
                {
                    throw new InvalidOperationException("An empty input must clear the selected wire and allow a marquee around Input.");
                }

                Gesture(canvas, from, to);
                if (graph.EdgeCount != 11)
                {
                    throw new InvalidOperationException("Dragging from an output to an input did not connect them.");
                }
                Undo.PerformUndo();
                Required(window.GetType(), "RefreshGraph").Invoke(window, null);
                Paint(canvas, repaint, render, redraw);
                Gesture(canvas, sink.center, source.center);
                using SerializedObject moved = new(graph);
                if (moved.FindProperty("_nodes").GetArrayElementAtIndex(6).FindPropertyRelative("_editorPosition").vector2Value == new Vector2(540f, 90f))
                {
                    throw new InvalidOperationException("Dragging the last node did not move it.");
                }
                Undo.PerformUndo();
                if (EditorJsonUtility.ToJson(graph) != original)
                {
                    throw new InvalidOperationException("Undo did not restore the connections and saved layout.");
                }
            }
        }

        private static void Gesture(VisualElement canvas, Vector2 start, Vector2 end)
        {
            VisualElement root = canvas.panel.visualTree;
            Event mouse = new()
            {
                type = EventType.MouseDown,
                button = 0,
                clickCount = 1,
                mousePosition = start,
            };
            using (PointerDownEvent down = PointerDownEvent.GetPooled(mouse))
            {
                root.SendEvent(down);
            }

            if (start != end)
            {
                mouse.mousePosition = end;
                mouse.type = EventType.MouseDrag;
                using PointerMoveEvent move = PointerMoveEvent.GetPooled(mouse);
                root.SendEvent(move);
            }

            mouse.type = EventType.MouseUp;
            using PointerUpEvent up = PointerUpEvent.GetPooled(mouse);
            root.SendEvent(up);
        }

        private static SfxVariant ImportTake(string name, float[] samples, int channels)
        {
            if (!DspWavWriter.TryWriteBytes(samples, samples.Length / channels, channels, 48000, DspWavBitDepth.Pcm24, out byte[] bytes, out string error))
            {
                throw new InvalidOperationException(error);
            }
            string audioPath = $"Assets/{name}.wav";
            File.WriteAllBytes(audioPath, bytes);
            AssetDatabase.ImportAsset(audioPath, ImportAssetOptions.ForceSynchronousImport);
            AudioClip clip = AssetDatabase.LoadAssetAtPath<AudioClip>(audioPath);
            if (clip == null)
            {
                throw new InvalidOperationException("Missing fixture clip.");
            }
            clip.LoadAudioData();
            return new SfxVariant(clip);
        }

        private static void CaptureCue(string output, UIDocument document, RenderTexture target, Action<Event> repaint, Action render, Event redraw)
        {
            Type studio = Type.GetType("WallstopStudios.DxAudio.Editor.DxAudioStudioWindow, WallstopStudios.DxAudio.Editor", false);
            if (studio == null || Type.GetType("WallstopStudios.DxAudio.Editor.StudioTakes, WallstopStudios.DxAudio.Editor", false) == null)
            {
                // A comparison baseline may predate the take grid.
                return;
            }

            SfxVariant[] variants = new SfxVariant[5];
            for (int take = 0, takes = variants.Length; take < takes; ++take)
            {
                float[] samples = new float[14400 + 240 * take];
                for (int index = 0, frames = samples.Length; index < frames; ++index)
                {
                    float seconds = index / 48000f;
                    samples[index] = 0.8f * Mathf.Sin((800 + 200 * take) * seconds) * Mathf.Exp(-seconds * (13f + 3f * take));
                }
                variants[take] = ImportTake($"wood_0{take + 1}", samples, 1);
            }

            SfxCue steps = SfxCue.Create(
                new SfxCueOptions(variants)
                {
                    Key = "footstep_wood",
                    MinimumIntervalSeconds = 0.06f,
                    Volume = 0.5f,
                    PitchJitter = 0.04f,
                    SpatialBlend = 1f,
                    FalloffStartUnits = 2f,
                    FalloffEndUnits = 18f,
                }
            );
            SfxCue slam = SfxCue.Create(new SfxCueOptions { Key = "door_slam" });
            SfxCue open = SfxCue.Create(new SfxCueOptions(new[] { variants[0], variants[1], variants[2] }) { Key = "door_open" });
            AssetDatabase.CreateAsset(steps, "Assets/Footstep_wood.asset");
            AssetDatabase.CreateAsset(open, "Assets/Door_open.asset");
            AssetDatabase.CreateAsset(slam, "Assets/Door_slam.asset");
            SfxLibrary library = SfxLibrary.Create(new(open, slam, steps));
            AssetDatabase.CreateAsset(library, "Assets/Gameplay.asset");
            AssetDatabase.SaveAssets();

            EditorWindow window = (EditorWindow)ScriptableObject.CreateInstance(studio);
            try
            {
                VisualElement view = window.rootVisualElement;
                document.rootVisualElement.Clear();
                VisualElement frame = new();
                document.rootVisualElement.Add(frame);
                frame.Add(view);
                view.StretchToParentSize();
                Required(studio, "CreateGUI").Invoke(window, null);
                VisualElement browser = view.ElementAt(0);
                Required(browser.GetType(), "Select", typeof(Object), typeof(Object)).Invoke(browser, new object[] { library, steps });
                bool hasAudition = Type.GetType("WallstopStudios.DxAudio.Editor.StudioAudition, WallstopStudios.DxAudio.Editor", false) != null;
                using StreamWriter layout = File.CreateText(Path.Combine(output, "studio-bounds.csv"));
                layout.WriteLine("image,control,left,top,right,bottom");

                void Capture(string name, int width, int height)
                {
                    frame.style.width = width;
                    frame.style.height = height;
                    for (int pass = 0; pass < 6; ++pass)
                    {
                        Paint(frame, repaint, render, redraw);
                    }
                    if (
                        !string.Equals(view.Q<Label>("studio-title")?.text, steps.Key, StringComparison.Ordinal)
                        || view.Query<Button>(className: "dxa-take").ToList().Count != variants.Length
                        || (hasAudition && (view.Q("studio-problems") == null || view.Q("studio-play") == null))
                    )
                    {
                        throw new InvalidOperationException($"Studio did not show the footstep and its controls at {width} x {height}.");
                    }
                    void Record(VisualElement item, string key)
                    {
                        if (item != null)
                        {
                            Rect bounds = item.worldBound;
                            layout.WriteLine(FormattableString.Invariant($"{name},{key},{bounds.xMin},{bounds.yMin},{bounds.xMax},{bounds.yMax}"));
                        }
                    }

                    ScrollView details = view.Q<ScrollView>(className: "dxa-studio-details");
                    Record(details?.contentViewport, "viewport");
                    Record(details?.contentContainer, "content");
                    Record(details?.horizontalScroller, "horizontal");
                    ToolbarSearchField search = view.Q<ToolbarSearchField>();
                    Record(search, "search");
                    foreach (Button button in search.parent.Query<Button>().ToList())
                    {
                        if (!string.IsNullOrEmpty(button.text) && button.name != "studio-jump")
                        {
                            Record(button, $"toolbar-{button.text}");
                        }
                    }
                    Record(view.Q(className: "dxa-tabs"), "tabs");
                    Record(view.Q(className: "dxa-settings"), "settings");
                    for (int index = 0; index < variants.Length; ++index)
                    {
                        Record(view.Q($"take-{index}"), $"take-{index}");
                    }
                    foreach (string key in new[] { "studio-title", "studio-jump", "studio-play", "studio-next", "studio-problem-count", "studio-problems" })
                    {
                        Record(view.Q(key), key);
                    }
                    WritePng(target, Path.Combine(output, name), frame, repaint, render, redraw, width, height);
                }

                Capture("cue-authoring.png", Width, Height);
                Capture("studio.png", 1440, 940);
                view.Q<Button>(className: "dxa-selected")?.Focus();
                Capture("cue-focus.png", 1440, 940);
                view.Q("take-0")?.Focus();
                Capture("take-focus.png", 1440, 940);
                view.Q("take-0")?.Blur();
                Capture("laptop.png", 1280, 720);
                Capture("narrow.png", 760, 620);
                Button jump = view.Q<Button>("studio-jump");
                if (jump != null)
                {
                    Gesture(view, jump.worldBound.center, jump.worldBound.center);
                    Capture("problems.png", 760, 620);
                    VisualElement take = view.Q("take-0");
                    take.Focus();
                    using KeyDownEvent down = KeyDownEvent.GetPooled(new Event { type = EventType.KeyDown, keyCode = KeyCode.Space });
                    using KeyDownEvent character = KeyDownEvent.GetPooled(new Event { type = EventType.KeyDown, character = ' ' });
                    using KeyUpEvent up = KeyUpEvent.GetPooled(new Event { type = EventType.KeyUp, keyCode = KeyCode.Space });
                    take.SendEvent(down);
                    take.SendEvent(character);
                    take.SendEvent(up);
                    if (!view.Q("studio-play").ClassListContains("dxa-playing"))
                    {
                        throw new InvalidOperationException("Space did not leave the selected take playing.");
                    }
                    MethodInfo reloadSelect = browser.GetType().GetMethod("Select", InstanceMethods, null, new[] { typeof(Object), typeof(Object), typeof(bool) }, null);
                    if (reloadSelect != null)
                    {
                        reloadSelect.Invoke(browser, new object[] { library, steps, true });
                    }
                    else
                    {
                        Required(browser.GetType(), "Select", typeof(Object), typeof(Object)).Invoke(browser, new object[] { library, steps });
                    }
                }
                Capture("minimum.png", 680, 400);
                ToolbarSearchField filter = view.Q<ToolbarSearchField>();
                filter.value = "wood";
                Capture("filtered.png", 1440, 940);
                filter.value = string.Empty;
                browser.ToggleInClassList("dxaudio--light");
                Capture("studio-alternate.png", 1440, 940);
                if (view.Q<FloatField>("studio-level-min") != null)
                {
                    // The historical renderer can run against a version without numeric endpoints.
                    view.Q<FloatField>("studio-level-min").value = -8.125f;
                    view.Q<FloatField>("studio-level-max").value = -1.75f;
                    view.Q<MinMaxSlider>("studio-pitch").value = new Vector2(-100f, 100f);
                    view.Q<FloatField>("studio-pitch-min").value = -107.5f;
                    view.Q<FloatField>("studio-pitch-max").value = 91.25f;
                    using StreamWriter ranges = File.CreateText(Path.Combine(output, "variation-bounds.csv"));
                    ranges.WriteLine("image,control,left,top,right,bottom");
                    foreach (string palette in new[] { "native", "alternate" })
                    {
                        browser.ToggleInClassList("dxaudio--light");
                        foreach (int width in new[] { 1280, 1440 })
                        {
                            int height = width == 1280 ? 720 : 940;
                            frame.style.width = width;
                            frame.style.height = height;
                            for (int pass = 0; pass < 6; ++pass)
                            {
                                Paint(frame, repaint, render, redraw);
                            }

                            SfxVariation variation = steps.Variation;
                            if (
                                !variation.UsePitchCents
                                || variation.MinimumPitchCents != -107.5f
                                || variation.MaximumPitchCents != 91.25f
                                || variation.MinimumAttenuationDecibels != -8.125f
                                || variation.MaximumAttenuationDecibels != -1.75f
                            )
                            {
                                throw new InvalidOperationException("The Studio range fields did not edit the selected cue.");
                            }

                            string image = $"variation-{palette}-{width}.png";
                            foreach (
                                string control in new[]
                                {
                                    "level-min",
                                    "level-max",
                                    "level",
                                    "volume-summary",
                                    "pitch-min",
                                    "pitch-max",
                                    "pitch",
                                    "pitch-summary",
                                    "rate",
                                    "falloff",
                                    "distance",
                                }
                            )
                            {
                                Rect rect = view.Q("studio-" + control).worldBound;
                                ranges.WriteLine(FormattableString.Invariant($"{image},{control},{rect.xMin},{rect.yMin},{rect.xMax},{rect.yMax}"));
                            }
                            WritePng(target, Path.Combine(output, image), frame, repaint, render, redraw, width, height);
                        }
                    }
                }
                if (hasAudition)
                {
                    // Add a duplicate key and a looping take with a trim only after capturing the usual fixture.
                    SfxCue extra = SfxCue.Create(new SfxCueOptions(new[] { variants[1] }) { Key = open.Key });
                    SfxCue motor = SfxCue.Create(
                        new SfxCueOptions(new[] { new SfxVariant(new(variants[2].Clip) { StartTimeSeconds = 0.05f }) }) { Key = "motor_hum", Loop = true }
                    );
                    AssetDatabase.CreateAsset(extra, "Assets/Second_door.asset");
                    AssetDatabase.CreateAsset(motor, "Assets/Motor.asset");
                    using (SerializedObject bank = new(library))
                    {
                        SerializedProperty cues = bank.FindProperty("_cues");
                        int first = cues.arraySize;
                        cues.arraySize = first + 2;
                        cues.GetArrayElementAtIndex(first).objectReferenceValue = extra;
                        cues.GetArrayElementAtIndex(first + 1).objectReferenceValue = motor;
                        bank.ApplyModifiedPropertiesWithoutUndo();
                    }
                    AssetDatabase.SaveAssets();
                    Required(browser.GetType(), "Refresh").Invoke(browser, null);
                    frame.style.height = Height;
                    CaptureFindings();
                    CaptureCancelingTakes();
                }

                void CaptureCancelingTakes()
                {
                    float[] rightLevels = { 1f, -0.7f, -1f };
                    SfxVariant[] wide = new SfxVariant[rightLevels.Length];
                    for (int take = 0, takes = wide.Length; take < takes; ++take)
                    {
                        const int Frames = 24000;
                        float[] samples = new float[Frames * 2];
                        for (int index = 0; index < Frames; ++index)
                        {
                            float seconds = index / 48000f;
                            samples[index * 2] = 0.5f * Mathf.Sin(700f * seconds) * Mathf.Sin(Mathf.PI * 2f * seconds);
                            samples[(index * 2) + 1] = rightLevels[take] * samples[index * 2];
                        }
                        wide[take] = ImportTake($"wind_0{take + 1}", samples, 2);
                    }

                    SfxCue wind = SfxCue.Create(new SfxCueOptions(wide) { Key = "wind_wide", SpatialBlend = 1f });
                    AssetDatabase.CreateAsset(wind, "Assets/Wind_wide.asset");
                    using (SerializedObject bank = new(library))
                    {
                        SerializedProperty cues = bank.FindProperty("_cues");
                        cues.arraySize += 1;
                        cues.GetArrayElementAtIndex(cues.arraySize - 1).objectReferenceValue = wind;
                        bank.ApplyModifiedPropertiesWithoutUndo();
                    }
                    AssetDatabase.SaveAssets();
                    Required(browser.GetType(), "Refresh").Invoke(browser, null);
                    Required(browser.GetType(), "Select", typeof(Object), typeof(Object)).Invoke(browser, new object[] { library, wind });
                    for (int skin = 0; skin < 2; ++skin)
                    {
                        browser.ToggleInClassList("dxaudio--light");
                        for (int pass = 0; pass < 6; ++pass)
                        {
                            Paint(frame, repaint, render, redraw);
                        }
                        string name = browser.ClassListContains("dxaudio--light") ? "mono-loss-light.png" : "mono-loss-dark.png";
                        WritePng(target, Path.Combine(output, name), frame, repaint, render, redraw, 1440, Height);
                    }
                }

                void CaptureFindings()
                {
                    using StreamWriter bounds = File.CreateText(Path.Combine(output, "finding-bounds.csv"));
                    bounds.WriteLine("image,control,left,top,right,bottom");
                    const string Reason = "Waiting for the final door recording.";
                    VisualElement Panel()
                    {
                        return view.Q("studio-problems");
                    }

                    void Settle()
                    {
                        for (int pass = 0; pass < 6; ++pass)
                        {
                            Paint(frame, repaint, render, redraw);
                        }
                    }

                    void Press(string text)
                    {
                        Settle();
                        Button button = Panel().Query<Button>().Where(item => string.Equals(item.text, text, StringComparison.Ordinal)).First();
                        if (button == null || !button.enabledInHierarchy)
                        {
                            throw new InvalidOperationException($"No active finding action named {text}.");
                        }

                        view.Q<ScrollView>(className: "dxa-studio-details").ScrollTo(button);
                        Settle();
                        Gesture(view, button.worldBound.center, button.worldBound.center);
                        Settle();
                    }

                    void Pair(string name, int expected, int active)
                    {
                        for (int pass = 0; pass < 2; ++pass)
                        {
                            browser.ToggleInClassList("dxaudio--light");
                            Settle();
                            if (
                                Panel().Query<HelpBox>().ToList().Count != expected
                                || !string.Equals(Panel().Q<Label>("studio-problem-count").text, active == 1 ? "1 problem" : "2 problems", StringComparison.Ordinal)
                            )
                            {
                                throw new InvalidOperationException($"Expected {expected} findings for {name}.");
                            }

                            string skin = browser.ClassListContains("dxaudio--light") ? "light" : "dark";
                            string image = $"{name}-{skin}.png";
                            void Record(VisualElement item, string key)
                            {
                                if (item == null)
                                {
                                    return;
                                }
                                Rect b = item.worldBound;
                                bounds.WriteLine(FormattableString.Invariant($"{image},{key},{b.xMin},{b.yMin},{b.xMax},{b.yMax}"));
                            }

                            foreach (Label tick in view.Q(className: "dxa-scale").Query<Label>().ToList())
                            {
                                Record(tick, $"scale{tick.text}");
                            }
                            Record(Panel().Q("studio-problem-count"), "count");
                            Record(Panel().Q(className: "dxa-reason"), "reason");
                            Record(Panel().Q(className: "dxa-silenced"), "silenced");
                            foreach (HelpBox box in Panel().Query<HelpBox>().ToList())
                            {
                                string role = box.messageType.ToString();
                                Record(box.Q<Label>(), role + "-label");
                                Record(box.parent.Q(className: "dxa-marker"), role + "-marker");
                                if (box.parent.ClassListContains("dxa-message"))
                                {
                                    VisualElement card = box.parent.parent;
                                    Record(card, role + "-card");
                                    Record(card.Q(className: "dxa-fix"), role + "-fix");
                                    Record(card.Q<Toggle>(), role + "-toggle");
                                }
                            }
                            WritePng(target, Path.Combine(output, image), frame, repaint, render, redraw, 1440, Height);
                        }
                    }

                    Press("Show info (1)");
                    Pair("findings", 3, 2);
                    Panel().Q<Foldout>().value = true;
                    Panel().Q<TextField>().value = Reason;
                    Pair("finding-options", 3, 2);
                    Press("Silence for This Asset");
                    Pair("finding-hidden", 2, 1);
                    Press("Show");
                    Pair("finding-revealed", 3, 1);
                    Panel().Q<Foldout>().value = true;
                    Press("Restore Shared Finding");
                    Pair("finding-restored", 3, 2);
                    if (Panel().Query<Button>().Where(button => string.Equals(button.text, "Show", StringComparison.Ordinal)).First() != null)
                    {
                        throw new InvalidOperationException("Shared silence remained after restore.");
                    }
                }
            }
            finally
            {
                Object.DestroyImmediate(window);
            }
        }

        private static void CaptureMonitor(string output, RenderTexture target)
        {
            // Earlier baselines have no Monitor fixture. The comparison requires it on the candidate.
            Type fixture = Type.GetType("WallstopStudios.DxAudio.Tests.Editor.MixMonitorFixture, WallstopStudios.DxAudio.Tests.Editor");
            if (fixture == null)
            {
                return;
            }
            MethodInfo run = fixture.GetMethod("Capture", BindingFlags.Public | BindingFlags.Static) ?? throw new MissingMethodException(fixture.FullName, "Capture");
            List<Color32[]> views = new(3);
            run.Invoke(null, new object[] { output, (Action<VisualElement, string>)Save });

            void Save(VisualElement view, string name)
            {
                IPanel panel = view.panel;
                VisualElement root = panel.visualTree;
                root.style.width = Width;
                root.style.height = Height;
                Event redraw = new() { type = EventType.Repaint, mousePosition = new Vector2(-100f, -100f) };
                Action<Event> repaint = (Action<Event>)Required(panel.GetType(), "Repaint", typeof(Event)).CreateDelegate(typeof(Action<Event>), panel);
                Action render = (Action)Required(panel.GetType(), "Render").CreateDelegate(typeof(Action), panel);
                RenderTexture.active = target;
                GL.Viewport(new Rect(0f, 0f, Width, Height));
                for (int pass = 0; pass < 6; ++pass)
                {
                    Paint(view, repaint, render, redraw);
                }
                Color32[] pixels = WritePng(target, Path.Combine(output, name + ".png"), view, repaint, render, redraw, 1440, Height);
                if (string.Equals(name, "monitor-repeat", StringComparison.Ordinal))
                {
                    if (!SamePixels(views[0], pixels))
                    {
                        throw new InvalidOperationException("The paused Monitor changed on repaint.");
                    }
                    return;
                }
                foreach (Color32[] earlier in views)
                {
                    if (SamePixels(earlier, pixels))
                    {
                        throw new InvalidOperationException($"The {name} view repeats an earlier Monitor image.");
                    }
                }
                views.Add(pixels);
            }
        }

        private static bool SamePixels(Color32[] left, Color32[] right)
        {
            if (left.Length != right.Length)
            {
                return false;
            }
            for (int i = 0, count = left.Length; i < count; ++i)
            {
                if (left[i].r != right[i].r || left[i].g != right[i].g || left[i].b != right[i].b)
                {
                    return false;
                }
            }
            return true;
        }

        private static MethodInfo Required(Type type, string name, params Type[] arguments)
        {
            return type.GetMethod(name, InstanceMethods, null, arguments, null) ?? throw new InvalidOperationException($"{type.FullName} has no {name} method for graph capture.");
        }

        private static VisualElement GetCanvas(VisualElement view)
        {
            return view.Q<VisualElement>(className: "dxaudio-graph") ?? throw new InvalidOperationException("The authoring view did not mount its graph canvas.");
        }

        private static void Paint(VisualElement canvas, Action<Event> repaint, Action render, Event redraw)
        {
            redraw.type = EventType.Repaint;
            canvas.MarkDirtyRepaint();
            repaint(redraw);
            render();
        }

        private static void VerifyPan(VisualElement canvas, Action<Vector2> center, Action<Event> repaint, Action render, Event redraw)
        {
            VisualElement card = canvas.Q<VisualElement>(className: "dxaudio-graph-card") ?? throw new InvalidOperationException("The graph has no node card.");
            Func<Vector2, int> hit = (Func<Vector2, int>)Required(canvas.GetType(), "HitNode", typeof(Vector2)).CreateDelegate(typeof(Func<Vector2, int>), canvas);
            center(FirstPanPosition);
            Paint(canvas, repaint, render, redraw);
            Vector2 start = card.worldBound.center;
            center(SecondPanPosition);
            Paint(canvas, repaint, render, redraw);
            Vector2 moved = card.worldBound.center;
            if (start.x <= moved.x || !Mathf.Approximately(start.y, moved.y) || hit(canvas.WorldToLocal(moved)) != 0)
            {
                throw new InvalidOperationException("Panning did not move the node card and its hit area together.");
            }
        }

        private static Sample Measure(VisualElement canvas, Action<Event> repaint, Action render, Event redraw, Action<Vector2> center)
        {
            double[] milliseconds = new double[Frames];
            for (int index = 0; index < Frames; ++index)
            {
                long start = Stopwatch.GetTimestamp();
                center?.Invoke((index & 1) == 0 ? FirstPanPosition : SecondPanPosition);
                Paint(canvas, repaint, render, redraw);
                milliseconds[index] = (Stopwatch.GetTimestamp() - start) * (1000.0 / Stopwatch.Frequency);
            }

            Array.Sort(milliseconds);
            return new Sample
            {
                frames = Frames,
                medianMs = (milliseconds[Frames / 2 - 1] + milliseconds[Frames / 2]) * 0.5,
                p95Ms = milliseconds[(int)Math.Ceiling(Frames * 0.95) - 1],
                maximumMs = milliseconds[Frames - 1],
            };
        }

        private static void VerifyKnobFocus(VisualElement canvas, Type windowType, EditorWindow window)
        {
            FloatField original = canvas.Q<VisualElement>(className: "dxaudio-graph-knob-row")?.Q<FloatField>()
                ?? throw new InvalidOperationException("The graph has no module knob.");
            const float UpdatedCutoff = 2350f;
            original.Focus();
            original.value = UpdatedCutoff;
            Required(windowType, "RefreshGraph").Invoke(window, null);
            FloatField updated = canvas.Q<VisualElement>(className: "dxaudio-graph-knob-row")?.Q<FloatField>();
            VisualElement focused = canvas.focusController?.focusedElement as VisualElement;
            if (updated == null || updated == original || updated.value != UpdatedCutoff || focused == null || (focused != updated && !updated.Contains(focused)))
            {
                throw new InvalidOperationException("A module knob lost keyboard focus or its saved value after the graph refreshed twice.");
            }
        }

        private static Color32[] WritePng(
            RenderTexture target,
            string path,
            VisualElement canvas,
            Action<Event> repaint,
            Action render,
            Event redraw,
            int width = Width,
            int height = Height
        )
        {
            RenderTexture.active = target;
            GL.Clear(true, true, Color.clear);
            Paint(canvas, repaint, render, redraw);
            RenderTexture.active = target;
            Texture2D readback = new(width, height, TextureFormat.RGB24, false);
            try
            {
                readback.ReadPixels(new Rect(0, target.height - height, width, height), 0, 0);
                readback.Apply(false);
                Color32[] pixels = readback.GetPixels32();
                Color32 first = pixels[0];
                int pixelCount = pixels.Length;
                int changed = 0;
                for (int index = 1; index < pixelCount; ++index)
                {
                    Color32 pixel = pixels[index];
                    if (Math.Abs(first.r - pixel.r) + Math.Abs(first.g - pixel.g) + Math.Abs(first.b - pixel.b) >= 24)
                    {
                        ++changed;
                    }
                }

                if (changed < pixelCount / 100)
                {
                    throw new InvalidOperationException($"The editor rendered a blank image for {Path.GetFileName(path)}.");
                }

                File.WriteAllBytes(path, ImageConversion.EncodeToPNG(readback));
                return pixels;
            }
            finally
            {
                Object.DestroyImmediate(readback);
            }
        }

        private static DspGraphAsset CreateFixture(out DspGraphAsset module)
        {
            const int Nodes = 16;
            const int Edges = 32;
            DspFilterAsset filter = DspFilterAsset.Create(new DspFilterOptions { FrequencyHz = 1400f });
            filter.name = "Low Pass";
            DspChainAsset chain = DspChainAsset.Create(new(filter));
            chain.name = "Repaint Filter";
            DspGraphAsset filterModule = DspGraphAsset.Create(
                new DspGraphOptions
                {
                    Nodes = new[] { new DspGraphNode("Filter", chain) },
                    InputNode = "Filter",
                    OutputNode = "Filter",
                    ExposedKnobs = new[] { new DspExposedKnob("Cutoff", new("Filter", "0.frequencyHz"), 1400f, 100f, 8000f) },
                }
            );
            filterModule.name = "Filter Module";
            DspGraphNode[] nodes = new DspGraphNode[Nodes];
            for (int index = 0; index < Nodes; ++index)
            {
                string name =
                    index == 0 ? "Input"
                    : index == Nodes - 1 ? "Output"
                    : $"Branch {index:00}";
                nodes[index] =
                    0 < index && index <= 8
                        ? DspGraphNode.ForModule(name, filterModule, new[] { new DspKnobValue("Cutoff", 1000f + index * 100f) })
                        : new DspGraphNode(name, index == 0 || index == Nodes - 1 ? null : chain);
            }

            DspGraphEdge[] edges = new DspGraphEdge[Edges];
            int edge = 0;
            for (int span = 1; edge < Edges; ++span)
            {
                for (int from = 0; from + span < Nodes && edge < Edges; ++from)
                {
                    edges[edge++] = new DspGraphEdge(nodes[from].Name, nodes[from + span].Name);
                }
            }

            DspGraphAsset graph = DspGraphAsset.Create(
                new DspGraphOptions
                {
                    Nodes = nodes,
                    Edges = edges,
                    InputNode = nodes[0].Name,
                    OutputNode = nodes[Nodes - 1].Name,
                }
            );
            graph.name = "Module Repaint Fixture";
            AssetDatabase.CreateAsset(graph, "Assets/Module Repaint Fixture.asset");
            AssetDatabase.AddObjectToAsset(filterModule, graph);
            AssetDatabase.AddObjectToAsset(chain, graph);
            AssetDatabase.AddObjectToAsset(filter, graph);
            Vector2[] layout = new Vector2[Nodes];
            for (int index = 0; index < Nodes; ++index)
            {
                layout[index] = new Vector2(index % 4 * 262f, index / 4 * 124f);
            }

            SetPositions(graph, layout);
            module = filterModule;
            return graph;
        }

        private static void SetPositions(DspGraphAsset graph, Vector2[] layout)
        {
            using SerializedObject serialized = new(graph);
            SerializedProperty positions = serialized.FindProperty("_nodes");
            for (int index = 0, count = layout.Length; index < count; ++index)
            {
                SerializedProperty node = positions.GetArrayElementAtIndex(index);
                node.FindPropertyRelative("_hasEditorPosition").boolValue = true;
                node.FindPropertyRelative("_editorPosition").vector2Value = layout[index];
            }

            serialized.ApplyModifiedPropertiesWithoutUndo();
            AssetDatabase.SaveAssets();
        }

        [Serializable]
        private sealed class Sample
        {
            public int frames;
            public double medianMs;
            public double p95Ms;
            public double maximumMs;
        }

        [Serializable]
        private sealed class Report
        {
            public string unity;
            public string graphicsApi;
            public string graphicsDevice;
            public string processor;
            public string skin;
            public string revision;
            public int width;
            public int height;
            public int nodes;
            public int edges;
            public int modules;
            public float minimumZoomCardWidth;
            public Sample stationary;
            public Sample moving;
        }
    }
}
