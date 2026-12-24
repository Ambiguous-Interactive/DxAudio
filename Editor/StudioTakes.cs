namespace WallstopStudios.DxAudio.Editor
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using UnityEditor;
    using UnityEditor.UIElements;
    using UnityEngine;
    using UnityEngine.UIElements;

    internal sealed class StudioTakes : VisualElement
    {
        // Added to the loss of unrelated channels, which is 3 dB for two of them.
        private const float CancelingDecibels = 3f;

        internal event Action SelectionChanged;

        internal int SelectedIndex { get; private set; } = -1;

        internal ReadOnlySpan<float> Peaks
        {
            get
            {
                if (SelectedIndex < 0 || _cards.Count <= SelectedIndex)
                {
                    return ReadOnlySpan<float>.Empty;
                }

                return _cards[SelectedIndex].Q<VisualElement>("waveform").userData as float[];
            }
        }

        private readonly SfxCue _cue;
        private readonly MixMonitorWaveforms _waveforms = new();
        private readonly Label _heading = new();
        private readonly VisualElement _grid = new();
        private readonly List<Button> _cards = new();

        internal StudioTakes(SfxCue cue)
        {
            _cue = cue;
            AddToClassList("dxa-panel");
            _heading.AddToClassList("dxa-heading");
            VisualElement row = DxAudioInspectorUi.Row();
            _heading.style.flexGrow = 1;
            row.Add(_heading);
            Label drop = new("+ Drop clips") { name = "DxAudioTakeDrop", tooltip = "Drop AudioClips anywhere on the takes panel to add them" };
            row.Add(drop);
            Add(row);
            _grid.AddToClassList("dxa-take-grid");
            Add(_grid);
            SerializedObject asset = new(cue);
            SfxCueEditor.RegisterClipDrop(this, asset);
            _grid.TrackPropertyValue(asset.FindProperty("_variants"), _ => Refresh());
            _heading.TrackPropertyValue(asset.FindProperty("_variation.UseShuffle"), _ => UpdateHeading());
            this.TrackPropertyValue(asset.FindProperty("_followsTakeOf"), _ => Refresh());
            Refresh();
        }

        private static void Draw(VisualElement waveform, MeshGenerationContext context)
        {
            if (waveform.userData is not float[] peaks || peaks.Length == 0)
            {
                return;
            }

            const int Bars = 24;
            Rect bounds = waveform.contentRect;
            if (bounds.width <= 0f || bounds.height <= 0f)
            {
                return;
            }

            float width = bounds.width / Bars;
            Color tint = waveform.resolvedStyle.color;
            MeshWriteData mesh = context.Allocate(Bars * 4, Bars * 6);
            for (int bin = 0; bin < Bars; ++bin)
            {
                float peak = MixMonitorWaveforms.Peak(peaks, bin / (float)Bars, (bin + 1) / (float)Bars);
                float height = Mathf.Max(1f, peak * bounds.height);
                Rect bar = new(bounds.x + bin * width, bounds.center.y - height * 0.5f, width * 0.72f, height);
                DspGraphCanvas.WriteRect(mesh, bar, tint, (ushort)(bin * 4));
            }
        }

        private static void SetWaveform(VisualElement view, Label level, MixMonitorWaveforms.Waveform waveform)
        {
            if (waveform == null)
            {
                level.text = "No waveform";
                level.tooltip = "The clip needs loaded PCM data and at most two million samples.";
                return;
            }

            float maximum = 0f;
            foreach (float peak in waveform.Peaks)
            {
                maximum = Math.Max(maximum, peak);
            }
            if (!AudioMath.IsFinite(maximum))
            {
                level.text = "Invalid audio";
                return;
            }
            level.text = maximum == 0f ? "Silent" : AudioMath.LinearToDecibels(maximum).ToString("0.0", CultureInfo.InvariantCulture) + " dBFS";
            level.tooltip = "Sample peak of the whole source before cue gain, offsets and effects.";
            float monoLoss = waveform.MonoLossDecibels;
            if ((10f * Mathf.Log10(waveform.Channels)) + CancelingDecibels <= monoLoss)
            {
                level.tooltip = $"The channels cancel in mono, which is how this take plays in 3D and on a mono speaker. Its sample peak is {level.text}.";
                level.text = -AudioMath.SilentDecibels <= monoLoss ? "Silent in mono" : $"-{monoLoss.ToString("0", CultureInfo.InvariantCulture)} dB in mono";
                level.AddToClassList("dxa-take-warning");
            }

            view.userData = waveform.Peaks;
            view.MarkDirtyRepaint();
        }

        internal bool Select(int index, bool render = true)
        {
            if (_cue == null || index < 0 || _cards.Count <= index || _cue.Variants.Count <= index || !_cards[index].enabledSelf)
            {
                return false;
            }

            SfxVariant take = _cue.Variants[index];
            if (take == null || !take.IsPlayable)
            {
                return false;
            }

            if (index != SelectedIndex)
            {
                Highlight(index);
            }
            if (!render)
            {
                return true;
            }
            VisualElement waveform = _cards[index].Q<VisualElement>("waveform");
            if (take.Clip != null || !take.HasRecipe || waveform.userData != null)
            {
                return true;
            }

            SfxRenderRecipe recipe = take.Recipe;
            Label level = _cards[index].Q<Label>($"peak-{index}");
            if (MixMonitorWaveforms.MaxSamples * sizeof(float) < recipe.EstimatedPcmBytes)
            {
                SetWaveform(waveform, level, null);
                return true;
            }
            if (!DspClipSink.TryRenderPcm(recipe, out float[] samples, out int frames, out int channels, out _, out string reason))
            {
                level.text = "Render failed";
                level.tooltip = reason;
                return true;
            }

            SetWaveform(waveform, level, MixMonitorWaveforms.FromPcm(samples, frames, channels));
            return true;
        }

        private void Highlight(int index)
        {
            SelectedIndex = index;
            for (int card = 0, count = _cards.Count; card < count; ++card)
            {
                _cards[card].EnableInClassList("dxa-chosen", card == index);
            }
            SelectionChanged?.Invoke();
        }

        private void UpdateHeading()
        {
            if (_cue == null)
            {
                return;
            }
            string mode =
                _cue.FollowsTakeOf != null ? $"follows {_cue.FollowsTakeOf.name}"
                : !_cue.TryGetPlayableVariant(1, out _) ? string.Empty
                : _cue.Variation.UseShuffle ? "shuffle cycle"
                : "random without immediate repeats";
            _heading.text = $"Takes  ·  {_cue.Variants.Count}" + (mode.Length == 0 ? string.Empty : $"  ·  {mode}");
        }

        private void Refresh()
        {
            _grid.Clear();
            _cards.Clear();
            if (_cue == null)
            {
                SelectedIndex = -1;
                return;
            }

            int count = _cue.Variants.Count;
            UpdateHeading();
            if (count == 0)
            {
                _grid.Add(new Label("Drop audio clips here or add a synthesis recipe in Cue settings.") { name = "studio-empty-takes" });
            }
            int next = -1;
            for (int index = 0; index < count; ++index)
            {
                SfxVariant take = _cue.Variants[index];
                Button card = BuildCard(index, take);
                _cards.Add(card);
                _grid.Add(card);
                if (card.enabledSelf && (next < 0 || index == SelectedIndex))
                {
                    next = index;
                }
            }
            Highlight(next);
        }

        private Button BuildCard(int index, SfxVariant take)
        {
            Button card = new(() => Select(index)) { name = $"take-{index}" };
            card.AddToClassList("dxa-take");
            AudioClip clip = take?.Clip;
            bool playable = take != null && take.IsPlayable;
            bool synthetic = take != null && clip == null && take.HasRecipe;
            card.SetEnabled(playable);

            VisualElement header = DxAudioInspectorUi.Row();
            card.Add(header);
            string title =
                clip != null ? clip.name
                : synthetic ? $"Synth {index + 1}"
                : $"Take {index + 1}";
            Label nameLabel = new(title) { tooltip = title };
            nameLabel.AddToClassList("dxa-studio-meta");
            header.Add(nameLabel);
            if (playable)
            {
                float seconds = clip != null ? clip.length : take.Recipe.LengthSeconds;
                header.Add(new Label(seconds.ToString("0.00", CultureInfo.InvariantCulture) + " s") { name = $"length-{index}" });
            }

            VisualElement waveform = new() { name = "waveform" };
            waveform.AddToClassList("dxa-take-wave");
            waveform.generateVisualContent += context => Draw(waveform, context);
            card.Add(waveform);
            VisualElement footer = DxAudioInspectorUi.Row();
            card.Add(footer);
            if (playable && _cue.FollowsTakeOf == null)
            {
                Label weight = new("Weight 1") { tooltip = "Every eligible take has the same chance on each draw." };
                weight.style.flexGrow = 1f;
                footer.Add(weight);
            }
            Label level = new() { name = $"peak-{index}" };
            footer.Add(level);
            if (clip != null)
            {
                bool canRead = true;
                SetWaveform(waveform, level, _waveforms.Observe(clip, ref canRead));
            }
            else
            {
                level.text =
                    !synthetic ? "No clip"
                    : playable ? "Click to render"
                    : "Invalid recipe";
            }

            return card;
        }
    }
}
