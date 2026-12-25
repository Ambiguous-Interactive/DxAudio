namespace WallstopStudios.DxAudio
{
    using System;
    using UnityEngine;

    /// <summary>One authored connection of a <see cref="DspGraphAsset" />: the signal leaves one node and enters another.</summary>
    /// <remarks>
    /// An edge names its ends rather than their positions, so it survives a node that is added above them. A node that
    /// receives several edges sums them, which is the fan-in; a node that sends several feeds every one, which is the
    /// fan-out.
    /// </remarks>
    [Serializable]
    public sealed class DspGraphEdge
    {
        /// <summary>The name of the node the signal leaves.</summary>
        public string From => _from;

        /// <summary>The name of the node the signal enters.</summary>
        public string To => _to;

        /// <summary>Whether this edge carries a control modulation signal rather than audio.</summary>
        public bool IsModulation => _isModulation;

        /// <summary>Target parameter key for a control modulation edge, or empty for an audio edge.</summary>
        public string ParameterKey => _parameterKey ?? string.Empty;

        /// <summary>Multiplier applied to the control signal before adding <see cref="Offset"/>.</summary>
        public float Attenuator => _attenuator;

        /// <summary>Offset added to the scaled control signal.</summary>
        public float Offset => _offset;

        /// <summary>Zero-based chain effect index for a modulation target, or -1 to resolve automatically.</summary>
        public int TargetEffectIndex => _targetEffectIndex;

        /// <summary>The parameter that a control modulation edge drives.</summary>
        internal DspParameterAddress Target => DspParameterAddress.OfEdge(To, ParameterKey, TargetEffectIndex);

        [SerializeField]
        [Tooltip("The node the signal leaves. Its name must match a node in this graph.")]
        private string _from;

        [SerializeField]
        [Tooltip("The node the signal enters. Its name must match a node in this graph, and it runs after the node it left.")]
        private string _to;

        [SerializeField]
        [Tooltip("When enabled, routes a control-rate source into a parameter socket instead of summing audio.")]
        private bool _isModulation;

        [SerializeField]
        [Tooltip("Target parameter key when IsModulation is enabled.")]
        private string _parameterKey;

        [SerializeField]
        [Tooltip("Multiplier applied to the control signal when IsModulation is enabled.")]
        private float _attenuator = 1f;

        [SerializeField]
        [Tooltip("Offset added to the scaled control signal when IsModulation is enabled.")]
        private float _offset;

        [SerializeField]
        [Tooltip("Optional zero-based effect index inside a chain target, or -1 to resolve automatically.")]
        private int _targetEffectIndex = -1;

        public DspGraphEdge()
        {
            _from = string.Empty;
            _to = string.Empty;
            _parameterKey = string.Empty;
        }

        /// <summary>Creates an audio edge. Pass two nodes of the graph, or their names.</summary>
        public DspGraphEdge(DspNodePath from, DspNodePath to)
        {
            _from = from.Text;
            _to = to.Text;
            _parameterKey = string.Empty;
        }

        /// <summary>Creates a control modulation edge, which drives the parameter <paramref name="to"/> from the control source <paramref name="from"/>.</summary>
        public static DspGraphEdge ForModulation(DspNodePath from, in DspParameterAddress to, float attenuator = 1f, float offset = 0f)
        {
            (string key, int targetEffectIndex) = to.ToEdge();
            return new DspGraphEdge(from, to.Node)
            {
                _isModulation = true,
                _parameterKey = key,
                _attenuator = attenuator,
                _offset = offset,
                _targetEffectIndex = targetEffectIndex,
            };
        }

        internal DspGraphEdge CopyTo(string from, string to)
        {
            DspGraphEdge copy = (DspGraphEdge)MemberwiseClone();
            copy._from = from;
            copy._to = to;
            return copy;
        }
    }
}
