namespace WallstopStudios.DxAudio.Validation
{
    using System;
    using System.IO;
    using System.Reflection;
    using UnityEditor;
    using UnityEditor.UIElements;
    using UnityEngine;
    using UnityEngine.Rendering;
    using UnityEngine.UIElements;
    using Object = UnityEngine.Object;

    internal static class ReviewGraphCanvasCapture
    {
        private const int Width = 1920;
        private const int Height = 1080;
        private const BindingFlags InstanceMethods = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        public static void Run()
        {
            GraphCanvasCapture.Run();
            string output = Environment.GetEnvironmentVariable("DXAUDIO_CANVAS_CAPTURE");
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
                VisualElement view = document.rootVisualElement;
                IPanel panel = view.panel ?? throw new InvalidOperationException("The graph view has no offscreen panel.");
                Action<Event> repaint = (Action<Event>)Required(panel.GetType(), "Repaint", typeof(Event)).CreateDelegate(typeof(Action<Event>), panel);
                Action render = (Action)Required(panel.GetType(), "Render").CreateDelegate(typeof(Action), panel);
                Event redraw = new() { type = EventType.Repaint };
                RenderTexture.active = target;
                CaptureWindows(output, document, target, repaint, render, redraw);
            }
            finally
            {
                RenderTexture.active = previous;
                Object.DestroyImmediate(host);

                Object.DestroyImmediate(settings);
                target.Release();
                Object.DestroyImmediate(target);
            }
        }

        private static void CaptureWindows(string output, UIDocument document, RenderTexture target, Action<Event> repaint, Action render, Event redraw)
        {
            VisualElement root = document.rootVisualElement;
            root.Clear();
            void Capture(string path, VisualElement element, int width, int height, bool? dark = null)
            {
                root.Clear();
                VisualElement frame = new();
                frame.style.width = width;
                frame.style.height = height;
                frame.style.backgroundColor = (Color)((dark ?? EditorGUIUtility.isProSkin) ? new Color32(56, 56, 56, 255) : new Color32(194, 194, 194, 255));
                frame.Add(element);
                root.Add(frame);
                for (int count = 0; count < 6; ++count)
                {
                    Paint(frame, repaint, render, redraw);
                }
                WritePng(target, Path.Combine(output, path + ".png"), frame, repaint, render, redraw, width, height);
                UnityEngine.Debug.Log($"Captured {path} at {width} x {height}, content {element.layout}.");
                element.RemoveFromHierarchy();
            }

            // Use the opposite common editor sheet only on the offscreen tree. Keep the runner's skin unchanged.
            const BindingFlags StaticMethods = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
            Type utility = typeof(EditorGUIUtility).Assembly.GetType("UnityEditor.UIElements.UIElementsEditorUtility");
            bool dark = !EditorGUIUtility.isProSkin;
            string getter = dark ? "GetCommonDarkStyleSheet" : "GetCommonLightStyleSheet";
            if (utility?.GetMethod(getter, StaticMethods)?.Invoke(null, null) is StyleSheet theme)
            {
                Type typeToDraw = Type.GetType("WallstopStudios.DxAudio.Editor.DxAudioStudioWindow, WallstopStudios.DxAudio.Editor", true);
                EditorWindow editorWindow = (EditorWindow)ScriptableObject.CreateInstance(typeToDraw);
                try
                {
                    VisualElement view = editorWindow.rootVisualElement;
                    view.styleSheets.Clear();
                    view.styleSheets.Add(theme);
                    root.Add(view);
                    view.style.flexGrow = 1f;
                    Required(typeToDraw, "CreateGUI").Invoke(editorWindow, null);
                    VisualElement studio = view.ElementAt(0);
                    SfxCue steps = AssetDatabase.LoadAssetAtPath<SfxCue>("Assets/Footstep_wood.asset");
                    SfxLibrary library = AssetDatabase.LoadAssetAtPath<SfxLibrary>("Assets/Gameplay.asset");
                    Required(studio.GetType(), "Select", typeof(Object), typeof(Object)).Invoke(studio, new object[] { library, steps });
                    studio.EnableInClassList("dxaudio--light", !dark);
                    Capture("alternate-sheet", view, 1440, 940, dark);
                }
                finally
                {
                    Object.DestroyImmediate(editorWindow);
                }
            }

            GameObject sound = new("Inspector Fixture");
            sound.SetActive(false);
            try
            {
                AudioMixBus bus = sound.AddComponent<AudioMixBus>();
                foreach (bool withSource in new[] { false, true })
                {
                    if (withSource)
                    {
                        sound.AddComponent<AudioListener>();
                        sound.AddComponent<AudioSource>();
                    }
                    UnityEditor.Editor editor = UnityEditor.Editor.CreateEditor(bus);
                    try
                    {
                        VisualElement inspector = editor.CreateInspectorGUI();
                        inspector.Bind(editor.serializedObject);
                        HelpBox warning = inspector.Q<HelpBox>() ?? throw new InvalidOperationException("The bus should show its placement warning.");
                        Capture(withSource ? "local-source" : "no-listener", warning, 512, 104);
                        inspector.Unbind();
                    }
                    finally
                    {
                        Object.DestroyImmediate(editor);
                    }
                }
                VisualElement marks = new();
                foreach (
                    Type type in new[]
                    {
                        typeof(AudioMixBus),
                        typeof(AudioFilterHost),
                        typeof(DspLiveVoice),
                        typeof(AudioDiagnosticsOverlay),
                        typeof(SfxPlayer),
                        typeof(MusicPlayer),
                    }
                )
                {
                    VisualElement row = new();
                    row.style.flexDirection = FlexDirection.Row;
                    row.style.alignItems = Align.Center;
                    row.style.height = 32;
                    Texture image = EditorGUIUtility.ObjectContent(null, type).image;
                    Image icon = new() { image = image };
                    icon.style.width = 16;
                    icon.style.height = 16;
                    icon.style.marginLeft = 14;
                    row.Add(icon);
                    Label component = new(ObjectNames.NicifyVariableName(type.Name));
                    component.style.color = EditorGUIUtility.isProSkin ? Color.white : Color.black;
                    row.Add(component);
                    marks.Add(row);
                }
                Capture("components", marks, 288, 192);
            }
            finally
            {
                Object.DestroyImmediate(sound);
            }
        }

        private static MethodInfo Required(Type type, string name, params Type[] arguments)
        {
            return type.GetMethod(name, InstanceMethods, null, arguments, null) ?? throw new InvalidOperationException($"{type.FullName} has no {name} method for graph capture.");
        }

        private static void Paint(VisualElement canvas, Action<Event> repaint, Action render, Event redraw)
        {
            redraw.type = EventType.Repaint;
            canvas.MarkDirtyRepaint();
            repaint(redraw);
            render();
        }

        private static void WritePng(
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
                    throw new InvalidOperationException("The graph canvas rendered a blank image.");
                }

                File.WriteAllBytes(path, ImageConversion.EncodeToPNG(readback));
            }
            finally
            {
                Object.DestroyImmediate(readback);
            }
        }
    }
}
