namespace WallstopStudios.DxAudio.Editor
{
    using System;
    using UnityEditor;
    using UnityEditor.UIElements;
    using UnityEngine;
    using UnityEngine.Audio;
    using UnityEngine.UIElements;

    internal sealed class StudioAudition : VisualElement
    {
        internal AudioSource Source { get; private set; }

        internal int NextIndex
        {
            get
            {
                if (_cue == null || _takes.SelectedIndex < 0)
                {
                    return -1;
                }
                int count = _cue.Variants.Count;
                for (int step = 1; step < count; ++step)
                {
                    int index = (_takes.SelectedIndex + step) % count;
                    SfxVariant candidate = _cue.Variants[index];
                    if (candidate != null && candidate.IsPlayable)
                    {
                        return index;
                    }
                }
                return -1;
            }
        }

        private AudioMixerGroup Output =>
            _cue != null && _cue.MixerGroupOverride != null ? _cue.MixerGroupOverride
            : _library != null ? _library.MixerGroup
            : null;

        private readonly SfxCue _cue;
        private readonly SfxLibrary _library;
        private readonly StudioTakes _takes;
        private readonly Button _play;
        private readonly Label _action = new();
        private readonly VisualElement _symbol = new() { pickingMode = PickingMode.Ignore };
        private readonly Button _next;
        private readonly Label _selected = new();
        private readonly Label _output = new() { name = "studio-output" };
        private readonly Label _level = new() { name = "studio-db" };
        private readonly VisualElement _fill = new();
        private readonly float[] _buffer = new float[MixMonitorPlayerMeter.SampleCount];
        private readonly MixMonitorPlayerMeter _meter = new();
        private readonly IVisualElementScheduledItem _update;
        private double _started;
        private int? _shownLevel;

        internal StudioAudition(SfxCue cue, SfxLibrary library, StudioTakes takes)
        {
            _cue = cue;
            _library = library;
            _takes = takes;
            AddToClassList("dxa-audition");
            Label title = new("Audition");
            title.AddToClassList("dxa-heading");
            Add(title);
            _play = new Button(Toggle)
            {
                name = "studio-play",
                tooltip = "Preview the selected take at its original pitch and authored level. Press Space on the selected cue or take.",
            };
            _symbol.generateVisualContent += DrawSymbol;
            _symbol.style.width = 10;
            _symbol.style.height = 11;
            _symbol.style.marginRight = 7;
            _play.Add(_symbol);
            _action.pickingMode = PickingMode.Ignore;
            _play.Add(_action);
            Add(_play);
            VisualElement summary = new();
            summary.AddToClassList("dxa-summary");
            Add(summary);
            AddRow(summary, "Selected", _selected);
            _next = new Button(PlayNext) { name = "studio-next" };
            AddRow(summary, "Next take", _next);
            AddRow(summary, "Output", _output);
            AddRow(this, "Source peak", _level);
            VisualElement meter = new();
            meter.AddToClassList("dxa-meter");
            _fill.AddToClassList("dxa-level");
            meter.Add(_fill);
            Add(meter);
            VisualElement scale = DxAudioInspectorUi.Row();
            scale.AddToClassList("dxa-scale");
            for (int db = -48; db <= 0; db += 12)
            {
                scale.Add(new Label(db.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            }
            Add(scale);
            Label note = new("Take preview skips effects and random variation.");
            note.AddToClassList("dxa-note");
            Add(note);
            _update = schedule.Execute(Tick).Every(50);
            _update.Pause();
            _takes.SelectionChanged += ChangeTake;
            RegisterCallback<DetachFromPanelEvent>(_ => Stop());
            this.TrackSerializedObjectValue(new SerializedObject(cue), _ => UpdateOutput());
            if (library != null)
            {
                _output.TrackSerializedObjectValue(new SerializedObject(library), _ => UpdateOutput());
            }
            Refresh();
            ShowLevel(0f);
        }

        private static void AddRow(VisualElement parent, string caption, VisualElement value)
        {
            VisualElement row = DxAudioInspectorUi.Row();
            row.AddToClassList("dxa-reading");
            row.Add(new Label(caption));
            value.AddToClassList("dxa-readout");
            row.Add(value);
            parent.Add(row);
        }

        internal AudioSource Play()
        {
            int index = _takes.SelectedIndex;
            if (_cue == null || index < 0 || _cue.Variants.Count <= index)
            {
                return null;
            }
            Stop();
            Source = SfxAudition.Play(_cue, _cue.Variants[index], this, Output);
            if (Source == null)
            {
                _level.text = "Could not play this take.";
                return null;
            }
            _started = EditorApplication.timeSinceStartup;
            ShowAction(true);
            _update.Resume();
            return Source;
        }

        internal void PlayNext()
        {
            int next = NextIndex;
            if (0 <= next)
            {
                _takes.Select(next, render: false);
                // The cue can gain a take before the grid has rebuilt its cards.
                if (_takes.SelectedIndex == next)
                {
                    Play();
                }
            }
        }

        internal void Stop()
        {
            _update.Pause();
            SfxAudition.DestroyPreview(this);
            Source = null;
            _meter.Clear();
            ShowAction(false);
            _shownLevel = null;
            ShowLevel(0f);
        }

        internal void Toggle()
        {
            if (SfxAudition.IsPlaying(this))
            {
                Stop();
            }
            else
            {
                Play();
            }
        }

        internal void ShowLevel(float level)
        {
            float peak = AudioMath.LinearToDecibels(level);
            _fill.style.width = Length.Percent(Mathf.InverseLerp(-48f, 0f, peak) * 100f);
            _fill.EnableInClassList("dxa-hot", -6f <= peak);
            _fill.EnableInClassList("dxa-clip", 1f <= level);
            int db = 0f < level ? Mathf.RoundToInt(peak) : int.MinValue;
            if (_shownLevel != db)
            {
                _shownLevel = db;
                _level.text = 0f < level ? $"{db} dBFS" : "—";
            }
        }

        private void ShowAction(bool playing)
        {
            _action.text = playing ? "Stop" : "Play take  (Space)";
            _play.EnableInClassList("dxa-playing", playing);
            _symbol.MarkDirtyRepaint();
        }

        private void DrawSymbol(MeshGenerationContext context)
        {
            Color ink = _play.resolvedStyle.color;
            if (_play.ClassListContains("dxa-playing"))
            {
                DspGraphCanvas.WriteRect(context.Allocate(4, 6), new Rect(0f, 0f, 10f, 10f), ink, 0);
                return;
            }
            MeshWriteData triangle = context.Allocate(3, 3);
            triangle.SetNextVertex(new Vertex { position = new Vector3(0f, 0f, Vertex.nearZ), tint = ink });
            triangle.SetNextVertex(new Vertex { position = new Vector3(10f, 5.5f, Vertex.nearZ), tint = ink });
            triangle.SetNextVertex(new Vertex { position = new Vector3(0f, 11f, Vertex.nearZ), tint = ink });
            triangle.SetNextIndex(0);
            triangle.SetNextIndex(1);
            triangle.SetNextIndex(2);
        }

        private void ChangeTake()
        {
            Stop();
            Refresh();
        }

        private void Refresh()
        {
            int index = _takes.SelectedIndex;
            _play.SetEnabled(0 <= index);
            ShowAction(false);
            _selected.text = 0 <= index ? NameOf(index) : "No playable takes";
            _selected.tooltip = _selected.text;
            int next = NextIndex;
            _next.SetEnabled(0 <= next);
            _next.text = 0 <= next ? NameOf(next) : "No other take";
            _next.tooltip = 0 <= next ? $"Play {_next.text} and skip empty slots" : "Add a second playable take to advance";
            UpdateOutput();
        }

        private void UpdateOutput()
        {
            AudioMixerGroup group = Output;
            _output.text = group != null ? $"{group.audioMixer.name} / {group.name}" : "Default";
            _output.tooltip = _output.text;
            if (Source != null && SfxAudition.IsPlaying(this))
            {
                Source.outputAudioMixerGroup = group;
            }
        }

        private string NameOf(int index)
        {
            AudioClip clip = _cue.Variants[index].Clip;
            return clip != null ? clip.name : $"Synth {index + 1}";
        }

        private void Tick()
        {
            double now = EditorApplication.timeSinceStartup;
            if (!SfxAudition.IsPlaying(this))
            {
                if (_started + 0.25d <= now)
                {
                    Stop();
                }
                return;
            }

            DxAudioMixMonitorWindow.SampleSfxSource(Source, AudioSettings.speakerMode != AudioSpeakerMode.Mono, _buffer, _meter);
            _meter.FinishSample(now);
            ShowLevel(Math.Max(_meter.Left.Level, _meter.Right.Level));
        }
    }
}
