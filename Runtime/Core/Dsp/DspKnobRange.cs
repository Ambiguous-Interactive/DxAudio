namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>Allowed randomization range and distribution shape for one exposed knob inside a vibe.</summary>
    [Serializable]
    public struct DspKnobRange : IEquatable<DspKnobRange>
    {
        /// <summary>Whether <see cref="MinimumValue"/> and <see cref="MaximumValue"/> are finite and ordered.</summary>
        public bool HasValidBounds => AudioMath.IsFinite(MinimumValue) && AudioMath.IsFinite(MaximumValue) && MinimumValue <= MaximumValue;

        /// <summary>Optional node path of the target knob inside the template graph, or empty to match by exposed knob name.</summary>
        public string NodePath;

        /// <summary>Exposed knob name on the template graph.</summary>
        public string Knob;

        /// <summary>Lowest allowed scalar value for this knob.</summary>
        public float MinimumValue;

        /// <summary>Highest allowed scalar value for this knob.</summary>
        public float MaximumValue;

        /// <summary>Sampling distribution shape inside [<see cref="MinimumValue"/>, <see cref="MaximumValue"/>].</summary>
        public DspKnobRangeShape Shape;

        public DspKnobRange(string nodePath, string knob, float minimumValue, float maximumValue, DspKnobRangeShape shape = DspKnobRangeShape.Uniform)
        {
            NodePath = nodePath ?? string.Empty;
            Knob = knob ?? string.Empty;
            MinimumValue = minimumValue;
            MaximumValue = maximumValue;
            Shape = shape;
        }

        /// <summary>Whether <paramref name="value"/> is finite and lies within [<see cref="MinimumValue"/>, <see cref="MaximumValue"/>].</summary>
        public bool Contains(float value)
        {
            return HasValidBounds && AudioMath.IsFinite(value) && MinimumValue <= value && value <= MaximumValue;
        }

        public bool Equals(DspKnobRange other)
        {
            return string.Equals(NodePath ?? string.Empty, other.NodePath ?? string.Empty, StringComparison.Ordinal)
                && string.Equals(Knob ?? string.Empty, other.Knob ?? string.Empty, StringComparison.Ordinal)
                && MinimumValue.Equals(other.MinimumValue)
                && MaximumValue.Equals(other.MaximumValue)
                && Shape == other.Shape;
        }

        public override bool Equals(object obj)
        {
            return obj is DspKnobRange other && Equals(other);
        }

        public override int GetHashCode()
        {
            HashCode hash = new();
            hash.Add(NodePath ?? string.Empty, StringComparer.Ordinal);
            hash.Add(Knob ?? string.Empty, StringComparer.Ordinal);
            hash.Add(MinimumValue);
            hash.Add(MaximumValue);
            hash.Add(Shape);
            return hash.ToHashCode();
        }
    }
}
