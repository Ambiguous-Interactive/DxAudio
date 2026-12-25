namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>One parameter exposed by a reusable <see cref="DspGraphAsset"/> or <see cref="DspModuleDefinition"/> for parent graphs to override.</summary>
    [Serializable]
    public struct DspExposedKnob : IEquatable<DspExposedKnob>
    {
        /// <summary>Whether <see cref="MinimumValue"/>, <see cref="DefaultValue"/>, and <see cref="MaximumValue"/> are finite and ordered.</summary>
        public bool HasValidBounds =>
            AudioMath.IsFinite(MinimumValue)
            && AudioMath.IsFinite(MaximumValue)
            && AudioMath.IsFinite(DefaultValue)
            && MinimumValue <= DefaultValue
            && DefaultValue <= MaximumValue;

        /// <summary>The parameter that this knob sets.</summary>
        internal DspParameterAddress Address => new(NodePath, ParameterKey);

        /// <summary>Unique knob name used by parent module nodes and vibes.</summary>
        public string Name;

        /// <summary>Path of the target node inside this graph (for example <c>osc</c> or <c>kick/body</c>).</summary>
        public string NodePath;

        /// <summary>Parameter key on the target source or chain (prefix with <c>&lt;index&gt;.</c> for one stage in a chain).</summary>
        public string ParameterKey;

        /// <summary>Default scalar value advertised for authoring UI and vibes; unoverridden module instances keep their authored node parameters.</summary>
        public float DefaultValue;

        /// <summary>Lowest valid scalar value accepted for this knob.</summary>
        public float MinimumValue;

        /// <summary>Highest valid scalar value accepted for this knob.</summary>
        public float MaximumValue;

        /// <summary>Exposes <paramref name="parameter"/> as <paramref name="name"/>, as in <c>new("Cutoff", new("tone", "frequencyHz", 0), 1_400f, 100f, 8_000f)</c>.</summary>
        public DspExposedKnob(string name, in DspParameterAddress parameter, float defaultValue, float minimumValue, float maximumValue)
        {
            Name = name ?? string.Empty;
            NodePath = parameter.Node.Text;
            ParameterKey = parameter.KeyText;
            DefaultValue = defaultValue;
            MinimumValue = minimumValue;
            MaximumValue = maximumValue;
        }

        /// <summary>Whether <paramref name="value"/> is finite and lies within [<see cref="MinimumValue"/>, <see cref="MaximumValue"/>].</summary>
        public bool Contains(float value)
        {
            return HasValidBounds && AudioMath.IsFinite(value) && MinimumValue <= value && value <= MaximumValue;
        }

        public bool Equals(DspExposedKnob other)
        {
            return string.Equals(Name ?? string.Empty, other.Name ?? string.Empty, StringComparison.Ordinal)
                && string.Equals(NodePath ?? string.Empty, other.NodePath ?? string.Empty, StringComparison.Ordinal)
                && string.Equals(ParameterKey ?? string.Empty, other.ParameterKey ?? string.Empty, StringComparison.Ordinal)
                && DefaultValue.Equals(other.DefaultValue)
                && MinimumValue.Equals(other.MinimumValue)
                && MaximumValue.Equals(other.MaximumValue);
        }

        public override bool Equals(object obj)
        {
            return obj is DspExposedKnob other && Equals(other);
        }

        public override int GetHashCode()
        {
            DxAudioHashCode hash = new();
            hash.Add(Name ?? string.Empty);
            hash.Add(NodePath ?? string.Empty);
            hash.Add(ParameterKey ?? string.Empty);
            hash.Add(DefaultValue);
            hash.Add(MinimumValue);
            hash.Add(MaximumValue);
            return hash.ToHashCode();
        }
    }
}
