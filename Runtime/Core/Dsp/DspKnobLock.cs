namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>Pins one exposed knob to a fixed scalar value across every vibe roll.</summary>
    [Serializable]
    public struct DspKnobLock : IEquatable<DspKnobLock>
    {
        /// <summary>Optional node path of the target knob inside the template graph, or empty to match by exposed knob name.</summary>
        public string NodePath;

        /// <summary>Exposed knob name on the template graph.</summary>
        public string Knob;

        /// <summary>Fixed scalar value applied to the knob on every generated candidate.</summary>
        public float Value;

        public DspKnobLock(string nodePath, string knob, float value)
        {
            NodePath = nodePath ?? string.Empty;
            Knob = knob ?? string.Empty;
            Value = value;
        }

        public bool Equals(DspKnobLock other)
        {
            return string.Equals(NodePath ?? string.Empty, other.NodePath ?? string.Empty, StringComparison.Ordinal)
                && string.Equals(Knob ?? string.Empty, other.Knob ?? string.Empty, StringComparison.Ordinal)
                && Value.Equals(other.Value);
        }

        public override bool Equals(object obj)
        {
            return obj is DspKnobLock other && Equals(other);
        }

        public override int GetHashCode()
        {
            HashCode hash = new();
            hash.Add(NodePath ?? string.Empty, StringComparer.Ordinal);
            hash.Add(Knob ?? string.Empty, StringComparer.Ordinal);
            hash.Add(Value);
            return hash.ToHashCode();
        }
    }
}
