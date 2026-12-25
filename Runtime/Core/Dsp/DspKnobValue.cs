namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>One per-instance knob override authored on a module node.</summary>
    [Serializable]
    public struct DspKnobValue : IEquatable<DspKnobValue>
    {
        /// <summary>Name of the exposed knob on the referenced module.</summary>
        public string Knob;

        /// <summary>Finite scalar value applied to that instance when the module flattens.</summary>
        /// <remarks>On a trigger or a gate, the graph applies it each time that it starts, so 0 mutes a source that waits for one.</remarks>
        public float Value;

        public DspKnobValue(string knob, float value)
        {
            Knob = knob ?? string.Empty;
            Value = value;
        }

        public bool Equals(DspKnobValue other)
        {
            return string.Equals(Knob ?? string.Empty, other.Knob ?? string.Empty, StringComparison.Ordinal) && Value.Equals(other.Value);
        }

        public override bool Equals(object obj)
        {
            return obj is DspKnobValue other && Equals(other);
        }

        public override int GetHashCode()
        {
            DxAudioHashCode hash = new();
            hash.Add(Knob ?? string.Empty);
            hash.Add(Value);
            return hash.ToHashCode();
        }
    }
}
