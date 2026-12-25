namespace WallstopStudios.DxAudio
{
    using System;
    using UnityEngine;

    /// <summary>One static parameter override applied at frame zero when rendering an <see cref="SfxRenderRecipe"/>.</summary>
    [Serializable]
    public struct SfxRenderKnob : IEquatable<SfxRenderKnob>
    {
        /// <summary>Name or path of the graph node targeted by this knob.</summary>
        public string NodePath => _nodePath;

        /// <summary>Parameter key on the target source or chain (for example <c>frequencyHz</c> or <c>0.frequencyHz</c>).</summary>
        public string ParameterKey => _parameterKey;

        /// <summary>Finite scalar value applied at frame zero.</summary>
        public float Value => _value;

        /// <summary>The parameter targeted by this knob.</summary>
        internal DspParameterAddress Address => new(_nodePath, _parameterKey);

        [SerializeField]
        [Tooltip("Name of the source or chain node in the graph asset.")]
        private string _nodePath;

        [SerializeField]
        [Tooltip("Parameter key on the target node (prefix with '<index>.' for one stage in a chain).")]
        private string _parameterKey;

        [SerializeField]
        [Tooltip("Scalar value applied when rendering this take.")]
        private float _value;

        public SfxRenderKnob(in DspParameterAddress address, float value)
        {
            _nodePath = address.Node.Text;
            _parameterKey = address.KeyText;
            _value = value;
        }

        public bool Equals(SfxRenderKnob other)
        {
            return string.Equals(_nodePath ?? string.Empty, other._nodePath ?? string.Empty, StringComparison.Ordinal)
                && string.Equals(_parameterKey ?? string.Empty, other._parameterKey ?? string.Empty, StringComparison.Ordinal)
                && _value.Equals(other._value);
        }

        public override bool Equals(object obj)
        {
            return obj is SfxRenderKnob other && Equals(other);
        }

        public override int GetHashCode()
        {
            DxAudioHashCode hash = new();
            hash.Add(_nodePath ?? string.Empty);
            hash.Add(_parameterKey ?? string.Empty);
            hash.Add(_value);
            return hash.ToHashCode();
        }
    }
}
