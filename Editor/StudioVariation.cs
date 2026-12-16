namespace WallstopStudios.DxAudio.Editor
{
    using System;
    using UnityEditor;
    using UnityEditor.UIElements;
    using UnityEngine;
    using UnityEngine.UIElements;

    internal sealed class StudioVariation : VisualElement
    {
        private readonly SfxCue _cue;
        private readonly SerializedObject _asset;
        private readonly MinMaxSlider _level = new(null, SfxVariation.MinimumLevelDecibels, 0f, SfxVariation.MinimumLevelDecibels, 0f) { name = "studio-level" };
        private readonly MinMaxSlider _pitch = new(null, 0f, 0f, -SfxVariation.PitchLimitCents, SfxVariation.PitchLimitCents) { name = "studio-pitch" };
        private readonly FloatField _levelMin = new();
        private readonly FloatField _levelMax = new();
        private readonly FloatField _pitchMin = new();
        private readonly FloatField _pitchMax = new();
        private readonly VisualElement _pitchHeader;
        private readonly Label _levels = new() { name = "studio-volume-summary", tooltip = "Cue gain after random attenuation, before take trim, player volume and effects." };
        private readonly Label _cents = new() { name = "studio-pitch-summary" };
        private readonly Label _distance = new() { name = "studio-distance" };
        private readonly Label _rate = new() { name = "studio-rate" };
        private readonly VisualElement _curve = new() { name = "studio-falloff", tooltip = "Point at the curve for the linear gain of the 3D part at that distance." };
        private readonly VisualElement _axis = new();
        private readonly Label _middle = new();
        private readonly Label _end = new();
        private readonly PropertyField _legacy;
        private readonly PropertyField _gap;

        internal StudioVariation(SfxCue cue)
        {
            _cue = cue;
            _asset = new SerializedObject(cue);
            AddToClassList("dxa-settings");
            VisualElement variation = Section("Variation");
            variation.Add(Field("_volume", "Volume"));
            variation.Add(RangeHeader(_level, _levelMin, _levelMax, "Random level", "dB"));
            variation.Add(_level);
            variation.Add(_levels);
            variation.Add(Field("_variation.UsePitchCents", "Set pitch in cents"));
            _pitchHeader = RangeHeader(_pitch, _pitchMin, _pitchMax, "Pitch", "cents");
            variation.Add(_pitchHeader);
            variation.Add(_pitch);
            _legacy = Field("_pitchJitter", "Pitch jitter");
            variation.Add(_legacy);
            variation.Add(_cents);
            _gap = Field("_minimumIntervalSeconds", "Minimum gap (s)");
            _gap.name = "studio-gap";
            variation.Add(_gap);
            variation.Add(_rate);
            PropertyField priority = Field("_priority", "Priority");
            priority.name = "studio-priority";
            variation.Add(priority);
            variation.Add(Field("_variation.UseShuffle", "Shuffle takes"));

            _levels.AddToClassList("dxa-value");
            _cents.AddToClassList("dxa-value");
            _rate.AddToClassList("dxa-value");
            VisualElement falloff = Section("3D falloff");
            falloff.Add(_distance);
            _distance.style.whiteSpace = WhiteSpace.Normal;
            _curve.AddToClassList("dxa-curve");
            _curve.generateVisualContent += Draw;
            _curve.RegisterCallback<PointerMoveEvent>(evt => ReadCurve(evt.localPosition.x));
            _curve.RegisterCallback<PointerLeaveEvent>(_ => ShowFalloff());
            falloff.Add(_curve);
            _axis.AddToClassList("dxa-axis");
            _axis.Add(new Label("0"));
            _axis.Add(_middle);
            _axis.Add(_end);
            falloff.Add(_axis);
            falloff.Add(Field("_spatialBlend", "Spatial blend"));
            falloff.Add(Field("_falloffStartUnits", "Full level to"));
            falloff.Add(Field("_falloffEndUnits", "Silent at"));
            falloff.Add(Field("_heardCentred", "Keep centred"));
            Label note = new("The curve shows the 3D part of a placed sound. A cue played without a position stays 2D.");
            note.style.whiteSpace = WhiteSpace.Normal;
            falloff.Add(note);

            _level.RegisterValueChangedCallback(change => SetRange(false, change.newValue));
            _pitch.RegisterValueChangedCallback(change => SetRange(true, change.newValue));
            this.Bind(_asset);
            this.TrackSerializedObjectValue(_asset, _ => Refresh());
            Refresh();
        }

        internal static float SpatialGain(float start, float end, float distance)
        {
            if (distance <= start)
            {
                return 1f;
            }
            return end <= distance ? 0f : (end - distance) / (end - start);
        }

        private static Vector2 Bounds(float low, float high, float minimum, float maximum)
        {
            float a = AudioMath.ClampFinite(low, minimum, maximum, 0f);
            float b = AudioMath.ClampFinite(high, minimum, maximum, 0f);
            return new Vector2(Math.Min(a, b), Math.Max(a, b));
        }

        internal void SetRange(bool pitch, Vector2 value)
        {
            if (_cue == null)
            {
                return;
            }
            _asset.Update();
            SerializedProperty variation = _asset.FindProperty("_variation");
            string low = pitch ? nameof(SfxVariation.MinimumPitchCents) : nameof(SfxVariation.MinimumAttenuationDecibels);
            string high = pitch ? nameof(SfxVariation.MaximumPitchCents) : nameof(SfxVariation.MaximumAttenuationDecibels);
            MinMaxSlider field = pitch ? _pitch : _level;
            Vector2 range = Bounds(value.x, value.y, field.lowLimit, field.highLimit);
            if (pitch)
            {
                variation.FindPropertyRelative(nameof(SfxVariation.UsePitchCents)).boolValue = true;
            }
            variation.FindPropertyRelative(low).floatValue = range.x;
            variation.FindPropertyRelative(high).floatValue = range.y;
            Undo.SetCurrentGroupName(pitch ? "Change pitch range" : "Change random level");
            _asset.ApplyModifiedProperties();
            Refresh();
        }

        internal void SetEndpoint(bool pitch, bool minimum, float value)
        {
            if (!AudioMath.IsFinite(value))
            {
                Refresh();
                return;
            }

            if (_cue == null)
            {
                return;
            }
            // Another tool can change the other endpoint between binding updates.
            Vector2 range = CurrentRange(pitch);
            if (minimum)
            {
                range.x = Math.Min(value, range.y);
            }
            else
            {
                range.y = Math.Max(value, range.x);
            }
            SetRange(pitch, range);
        }

        internal void Refresh()
        {
            if (_cue == null)
            {
                return;
            }
            SfxVariation values = _cue.Variation;
            Vector2 level = CurrentRange(false);
            _level.SetValueWithoutNotify(level);
            _levelMin.SetValueWithoutNotify(level.x);
            _levelMax.SetValueWithoutNotify(level.y);
            float low = values.Volume(_cue.Volume, 0f, out _);
            float high = values.Volume(_cue.Volume, 1f, out _);
            _levels.text = low == high ? $"Cue gain {low:0.####}" : $"Cue gain {low:0.####} to {high:0.####}";
            Vector2 cents = CurrentRange(true);
            _pitch.SetValueWithoutNotify(cents);
            _pitchMin.SetValueWithoutNotify(cents.x);
            _pitchMax.SetValueWithoutNotify(cents.y);
            _pitchHeader.style.display = values.UsePitchCents ? DisplayStyle.Flex : DisplayStyle.None;
            _pitch.style.display = values.UsePitchCents ? DisplayStyle.Flex : DisplayStyle.None;
            _legacy.style.display = values.UsePitchCents ? DisplayStyle.None : DisplayStyle.Flex;
            _cents.text = $"Pitch multiplier {_cue.PitchFor(0f):0.####} to {_cue.PitchFor(1f):0.####}";
            _gap.SetEnabled(!_cue.IsLooping);
            float gap = _cue.MinimumIntervalSeconds;
            _rate.text =
                _cue.IsLooping ? "Loops ignore the gap."
                : 0f < gap ? $"Up to {1f / gap:0.##} plays/s"
                : "No rate limit";

            ShowFalloff();
        }

        private void ShowFalloff()
        {
            if (_cue == null)
            {
                return;
            }
            float start = _cue.FalloffStartUnits;
            float end = _cue.FalloffEndUnits;
            bool valid = 0f <= start && start < end && AudioMath.IsFinite(end);
            _distance.text =
                !_cue.IsPositional ? "2D sound. No distance fade."
                : valid ? $"Linear  ·  {start:0.##} to {end:0.##} units  ·  blend {_cue.SpatialBlend:0.##}"
                : "Set the end distance greater than the full-level distance.";
            _curve.style.display = valid && _cue.IsPositional ? DisplayStyle.Flex : DisplayStyle.None;
            _axis.style.display = _curve.style.display;
            _middle.text = $"{end * 0.5f:0.##}";
            _end.text = $"{end:0.##} units";
            _curve.MarkDirtyRepaint();
        }

        private Vector2 CurrentRange(bool pitch)
        {
            SfxVariation values = _cue.Variation;
            return pitch
                ? Bounds(values.MinimumPitchCents, values.MaximumPitchCents, _pitch.lowLimit, _pitch.highLimit)
                : Bounds(values.MinimumAttenuationDecibels, values.MaximumAttenuationDecibels, _level.lowLimit, _level.highLimit);
        }

        private void ReadCurve(float x)
        {
            Rect plot = _curve.contentRect;
            if (_cue == null || plot.width <= 0f || !_cue.IsPositional || !AudioMath.IsFinite(x))
            {
                return;
            }
            float start = _cue.FalloffStartUnits;
            float end = _cue.FalloffEndUnits;
            if (!(0f <= start && start < end && AudioMath.IsFinite(end)))
            {
                return;
            }
            float units = end * Mathf.Clamp01((x - plot.xMin) / plot.width);
            float gain = SpatialGain(start, end, units);
            _distance.text = $"{units:0.##} units  ·  3D gain {gain:0.#%}";
        }

        private VisualElement RangeHeader(MinMaxSlider slider, FloatField low, FloatField high, string caption, string unit)
        {
            VisualElement row = DxAudioInspectorUi.Row();
            row.AddToClassList("dxa-range");
            DxAudioInspectorUi.AddText(row, caption);
            low.name = slider.name + "-min";
            high.name = slider.name + "-max";
            low.tooltip = $"Minimum {caption.ToLowerInvariant()} in {unit}";
            high.tooltip = $"Maximum {caption.ToLowerInvariant()} in {unit}";
            low.isDelayed = true;
            high.isDelayed = true;
            row.Add(low);
            row.Add(new Label("to"));
            row.Add(high);
            row.Add(new Label(unit));
            low.RegisterValueChangedCallback(change => SetEndpoint(slider == _pitch, true, change.newValue));
            high.RegisterValueChangedCallback(change => SetEndpoint(slider == _pitch, false, change.newValue));
            return row;
        }

        private VisualElement Section(string heading)
        {
            VisualElement section = new();
            section.AddToClassList("dxa-panel");
            Label label = new(heading);
            label.AddToClassList("dxa-heading");
            section.Add(label);
            Add(section);
            return section;
        }

        private PropertyField Field(string field, string label)
        {
            return new PropertyField(_asset.FindProperty(field), label);
        }

        private void Draw(MeshGenerationContext context)
        {
            if (_cue == null)
            {
                return;
            }
            Rect plot = _curve.contentRect;
            if (plot.width <= 0f || plot.height <= 2f)
            {
                return;
            }
            float start = _cue.FalloffStartUnits;
            float end = _cue.FalloffEndUnits;
            if (!(0f <= start && start < end && AudioMath.IsFinite(end)))
            {
                return;
            }
            // Linear rolloff is flat up to the near distance. Two spans meet at its exact position.
            MeshWriteData mesh = context.Allocate(40, 60);
            Color stroke = _curve.resolvedStyle.color;
            Color fill = stroke;
            fill.a *= 0.16f;
            for (int line = 1; line <= 3; ++line)
            {
                float offset = line * 0.25f;
                DspGraphCanvas.WriteRect(mesh, new Rect(plot.xMin + plot.width * offset, plot.yMin, 1f, plot.height), fill, (ushort)((line - 1) * 8));
                DspGraphCanvas.WriteRect(mesh, new Rect(plot.xMin, plot.yMin + plot.height * offset, plot.width, 1f), fill, (ushort)((line - 1) * 8 + 4));
            }
            float knee = plot.width * (start / end);
            Vector2 bend = new(plot.xMin + knee, plot.yMin);
            Vector2 underBend = new(bend.x, plot.yMax);
            Vector2 endPoint = new(plot.xMax, plot.yMax - 2f);
            DspGraphCanvas.WriteRect(mesh, new Rect(plot.xMin, plot.yMin, knee, plot.height), fill, 24);
            DspGraphCanvas.Quad(mesh, bend, endPoint, plot.max, underBend, fill, 28);
            DspGraphCanvas.WriteRect(mesh, new Rect(plot.xMin, plot.yMin, knee, 2f), stroke, 32);
            DspGraphCanvas.Quad(mesh, bend, endPoint, plot.max, new Vector2(bend.x, plot.yMin + 2f), stroke, 36);
        }
    }
}
