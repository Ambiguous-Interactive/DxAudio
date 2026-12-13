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
        private readonly Button _next;
        private readonly Label _selected = new();
        private readonly Label _output = new() { name = "studio-output" };
        private readonly Label _level = new();
        private readonly VisualElement _fill = new();
        private readonly float[] _buffer = new float[MixMonitorPlayerMeter.SampleCount];
        private readonly MixMonitorPlayerMeter _meter = new();
        private readonly IVisualElementScheduledItem _update;
        private double _started;
        private int _shownLevel = int.MinValue;

        internal StudioAudition(SfxCue cue, SfxLibrary library, StudioTakes takes)
        {
            _cue = cue;
            _library = library;
            _takes = takes;
            AddToClassList("dxa-audition");
            Label title = new("Audition");
            title.AddToClassList("dxa-heading");
            Add(title);
            _play = new Button(Toggle) { name = "studio-play", tooltip = "Play the selected take at its original pitch and authored level. Press Space with this button focused." };
            Add(_play);
            Add(_selected);
            _next = new Button(PlayNext) { name = "studio-next", tooltip = "Play the next available take in order. Skip empty slots." };
            Add(_next);
            Add(_output);
            Add(_level);
            VisualElement meter = new();
            meter.AddToClassList("dxa-meter");
            _fill.AddToClassList("dxa-level");
            meter.Add(_fill);
            Add(meter);
            Label note = new("Preview skips cue effects and random variation. The meter reads the source.");
            note.style.whiteSpace = WhiteSpace.Normal;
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
            _play.text = "Stop";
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
            _play.text = "Play take";
            _shownLevel = int.MinValue;
            ShowLevel(0f);
        }

        private void Toggle()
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

        private void ChangeTake()
        {
            Stop();
            Refresh();
        }

        private void Refresh()
        {
            int index = _takes.SelectedIndex;
            _play.SetEnabled(0 <= index);
            _play.text = "Play take";
            _selected.text = 0 <= index ? $"Selected    {NameOf(index)}" : "No playable takes";
            int next = NextIndex;
            _next.SetEnabled(0 <= next);
            _next.text = 0 <= next ? $"Next    {NameOf(next)}" : "No other take";
            UpdateOutput();
        }

        private void UpdateOutput()
        {
            AudioMixerGroup group = Output;
            _output.text = group != null ? $"Output    {group.audioMixer.name} / {group.name}" : "Output    Default";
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

        private void ShowLevel(float level)
        {
            int db = Mathf.RoundToInt(AudioMath.LinearToDecibels(level));
            if (_shownLevel == db)
            {
                return;
            }
            _shownLevel = db;
            _fill.style.width = Length.Percent(Mathf.InverseLerp(-48f, 0f, db) * 100f);
            _level.text = 0f < level ? $"Level    {db} dBFS" : "Level    —";
        }
    }
}
