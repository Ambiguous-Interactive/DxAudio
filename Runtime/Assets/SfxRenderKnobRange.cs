namespace WallstopStudios.DxAudio
{
    using System;
    using UnityEngine;

    /// <summary>One per-cue parameter variation range used to derive several rendered variants from one base recipe.</summary>
    [Serializable]
    public struct SfxRenderKnobRange : IEquatable<SfxRenderKnobRange>
    {
        /// <summary>Name or path of the graph node targeted by this range.</summary>
        public string NodePath => _nodePath;

        /// <summary>Parameter key on the target source or chain (for example <c>frequencyHz</c> or <c>0.frequencyHz</c>).</summary>
        public string ParameterKey => _parameterKey;

        /// <summary>Lower bound of the variation range.</summary>
        public float MinimumValue => _minimumValue;

        /// <summary>Upper bound of the variation range.</summary>
        public float MaximumValue => _maximumValue;

        /// <summary>Whether this range names a target parameter with finite ordered bounds.</summary>
        public bool IsValid =>
            !string.IsNullOrWhiteSpace(_nodePath)
            && !string.IsNullOrWhiteSpace(_parameterKey)
            && AudioMath.IsFinite(_minimumValue)
            && AudioMath.IsFinite(_maximumValue)
            && _minimumValue <= _maximumValue;

        /// <summary>The parameter targeted by this range.</summary>
        internal DspParameterAddress Address => new(_nodePath, _parameterKey);

        [SerializeField]
        [Tooltip("Name of the source or chain node in the graph asset.")]
        private string _nodePath;

        [SerializeField]
        [Tooltip("Parameter key on the target node (prefix with '<index>.' for one stage in a chain).")]
        private string _parameterKey;

        [SerializeField]
        [Tooltip("Lower bound of the parameter variation range.")]
        private float _minimumValue;

        [SerializeField]
        [Tooltip("Upper bound of the parameter variation range.")]
        private float _maximumValue;

        public SfxRenderKnobRange(in DspParameterAddress address, float minimumValue, float maximumValue)
        {
            _nodePath = address.Node.Text;
            _parameterKey = address.KeyText;
            _minimumValue = minimumValue;
            _maximumValue = maximumValue;
        }

        /// <summary>Samples a value inside <c>[MinimumValue, MaximumValue]</c> for a draw in <c>[0, 1]</c>.</summary>
        public float Sample(float unitRandom)
        {
            if (!AudioMath.IsFinite(_minimumValue) || !AudioMath.IsFinite(_maximumValue))
            {
                return 0f;
            }

            double lower = Math.Min(_minimumValue, _maximumValue);
            double upper = Math.Max(_minimumValue, _maximumValue);
            double clampedDraw = AudioMath.ClampFinite(unitRandom, 0f, 1f, 0f);
            return (float)((lower * (1d - clampedDraw)) + (upper * clampedDraw));
        }

        public bool Equals(SfxRenderKnobRange other)
        {
            return string.Equals(_nodePath ?? string.Empty, other._nodePath ?? string.Empty, StringComparison.Ordinal)
                && string.Equals(_parameterKey ?? string.Empty, other._parameterKey ?? string.Empty, StringComparison.Ordinal)
                && _minimumValue.Equals(other._minimumValue)
                && _maximumValue.Equals(other._maximumValue);
        }

        public override bool Equals(object obj)
        {
            return obj is SfxRenderKnobRange other && Equals(other);
        }

        public override int GetHashCode()
        {
            DxAudioHashCode hash = new();
            hash.Add(_nodePath ?? string.Empty);
            hash.Add(_parameterKey ?? string.Empty);
            hash.Add(_minimumValue);
            hash.Add(_maximumValue);
            return hash.ToHashCode();
        }
    }
}
