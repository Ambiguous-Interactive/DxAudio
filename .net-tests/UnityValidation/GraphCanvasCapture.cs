namespace WallstopStudios.DxAudio.Validation
{
    using System;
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
                WritePng(target, Path.Combine(output, "overview.png"), canvas, repaint, render, redraw);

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
                    stationary = stationary,
                    moving = moving,
                };
                File.WriteAllText(Path.Combine(output, "report.json"), JsonUtility.ToJson(result, true));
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
            long allocated = GC.GetAllocatedBytesForCurrentThread();
            for (int index = 0; index < Frames; ++index)
            {
                long start = Stopwatch.GetTimestamp();
                center?.Invoke((index & 1) == 0 ? FirstPanPosition : SecondPanPosition);
                Paint(canvas, repaint, render, redraw);
                milliseconds[index] = (Stopwatch.GetTimestamp() - start) * (1000.0 / Stopwatch.Frequency);
            }

            allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
            Array.Sort(milliseconds);
            return new Sample
            {
                frames = Frames,
                medianMs = (milliseconds[Frames / 2 - 1] + milliseconds[Frames / 2]) * 0.5,
                p95Ms = milliseconds[(int)Math.Ceiling(Frames * 0.95) - 1],
                maximumMs = milliseconds[Frames - 1],
                managedBytes = allocated,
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

        private static void WritePng(RenderTexture target, string path, VisualElement canvas, Action<Event> repaint, Action render, Event redraw)
        {
            RenderTexture.active = target;
            GL.Clear(true, true, Color.clear);
            Paint(canvas, repaint, render, redraw);
            RenderTexture.active = target;
            Texture2D readback = new(target.width, target.height, TextureFormat.RGB24, false);
            try
            {
                readback.ReadPixels(new Rect(0, 0, target.width, target.height), 0, 0);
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
                    throw new InvalidOperationException("The graph canvas rendered a blank image.");
                }

                File.WriteAllBytes(path, ImageConversion.EncodeToPNG(readback));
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
            DspFilterAsset filter = DspFilterAsset.Create(frequencyHz: 1400f);
            filter.name = "Low Pass";
            DspChainAsset chain = DspChainAsset.Create(new[] { filter });
            chain.name = "Repaint Filter";
            DspGraphAsset filterModule = DspGraphAsset.Create(
                new[] { new DspGraphNode("Filter", chain) },
                null,
                "Filter",
                "Filter",
                new[] { new DspExposedKnob("Cutoff", "Filter", "0.frequencyHz", 1400f, 100f, 8000f) }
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

            DspGraphAsset graph = DspGraphAsset.Create(nodes, edges, nodes[0].Name, nodes[Nodes - 1].Name);
            graph.name = "Module Repaint Fixture";
            AssetDatabase.CreateAsset(graph, "Assets/Module Repaint Fixture.asset");
            AssetDatabase.AddObjectToAsset(filterModule, graph);
            AssetDatabase.AddObjectToAsset(chain, graph);
            AssetDatabase.AddObjectToAsset(filter, graph);
            using SerializedObject serialized = new(graph);
            SerializedProperty positions = serialized.FindProperty("_nodes");
            for (int index = 0; index < Nodes; ++index)
            {
                SerializedProperty node = positions.GetArrayElementAtIndex(index);
                node.FindPropertyRelative("_hasEditorPosition").boolValue = true;
                node.FindPropertyRelative("_editorPosition").vector2Value = new Vector2(index % 4 * 262f, index / 4 * 124f);
            }

            serialized.ApplyModifiedPropertiesWithoutUndo();
            AssetDatabase.SaveAssets();
            module = filterModule;
            return graph;
        }

        [Serializable]
        private sealed class Sample
        {
            public int frames;
            public double medianMs;
            public double p95Ms;
            public double maximumMs;
            public long managedBytes;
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
            public Sample stationary;
            public Sample moving;
        }
    }
}
