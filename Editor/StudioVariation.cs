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
        private readonly MinMaxSlider _level = new("Random level", SfxVariation.MinimumLevelDecibels, 0f, SfxVariation.MinimumLevelDecibels, 0f) { name = "studio-level" };
        private readonly MinMaxSlider _pitch = new("Pitch", 0f, 0f, -SfxVariation.PitchLimitCents, SfxVariation.PitchLimitCents) { name = "studio-pitch" };
        private readonly Label _levels = new();
        private readonly Label _cents = new();
        private readonly Label _distance = new() { name = "studio-distance" };
        private readonly Label _rate = new();
        private readonly VisualElement _curve = new();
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
            variation.Add(_level);
            variation.Add(_levels);
            variation.Add(Field("_variation.UsePitchCents", "Set pitch in cents"));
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

        internal void Refresh()
        {
            if (_cue == null)
            {
                return;
            }
            SfxVariation values = _cue.Variation;
            Vector2 level = Bounds(values.MinimumAttenuationDecibels, values.MaximumAttenuationDecibels, _level.lowLimit, _level.highLimit);
            _level.SetValueWithoutNotify(level);
            _levels.text = $"{level.x:0.#} to {level.y:0.#} dB";
            Vector2 cents = Bounds(values.MinimumPitchCents, values.MaximumPitchCents, _pitch.lowLimit, _pitch.highLimit);
            _pitch.SetValueWithoutNotify(cents);
            _pitch.style.display = values.UsePitchCents ? DisplayStyle.Flex : DisplayStyle.None;
            _legacy.style.display = values.UsePitchCents ? DisplayStyle.None : DisplayStyle.Flex;
            _cents.text = values.UsePitchCents ? $"{cents.x:0} to {cents.y:0} cents" : $"Pitch multiplier {_cue.PitchFor(0f):0.##} to {_cue.PitchFor(1f):0.##}";
            _gap.SetEnabled(!_cue.IsLooping);
            float gap = _cue.MinimumIntervalSeconds;
            _rate.text =
                _cue.IsLooping ? "Loops ignore the gap."
                : 0f < gap ? $"Up to {1f / gap:0.##} plays/s"
                : "No rate limit";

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
            if (plot.width <= 0f || plot.height <= 0f)
            {
                return;
            }
            float start = _cue.FalloffStartUnits;
            float end = _cue.FalloffEndUnits;
            if (!(0f <= start && start < end && AudioMath.IsFinite(end)))
            {
                return;
            }
            const int Columns = 192;
            MeshWriteData mesh = context.Allocate(Columns * 8, Columns * 12);
            float width = plot.width / Columns;
            Color stroke = _curve.resolvedStyle.color;
            Color fill = stroke;
            fill.a *= 0.18f;
            for (int index = 0; index < Columns; ++index)
            {
                float gain = SpatialGain(start, end, end * (index / (Columns - 1f)));
                float x = plot.xMin + index * width;
                float y = plot.yMax - 2f - gain * (plot.height - 2f);
                DspGraphCanvas.WriteRect(mesh, new Rect(x, y, width, plot.yMax - y), fill, (ushort)(index * 8));
                DspGraphCanvas.WriteRect(mesh, new Rect(x, y, width, 2f), stroke, (ushort)(index * 8 + 4));
            }
        }
    }
}
