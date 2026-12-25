namespace WallstopStudios.DxAudio
{
    using System;
    using System.Collections.Generic;
    using UnityEngine;

    /// <summary>One authored node of a <see cref="DspGraphAsset" />: a name, and the chain, source, or reusable module it runs.</summary>
    /// <remarks>
    /// The name is the node's identity because an edge names its two ends. A position in the list would move when a
    /// node above it is added or removed, and an edge would then carry the signal through a different node with no
    /// warning. A node with no chain, source, or module is a junction: it passes whatever reaches it straight on,
    /// which is how a fan-out or fan-in with no processing of its own is authored.
    /// </remarks>
    [Serializable]
    public sealed class DspGraphNode
    {
        /// <summary>The node's identity, which edges name.</summary>
        public string Name => _name;

        /// <summary>The chain this node runs, or null for a junction, source, or module node.</summary>
        public DspChainAsset Chain => _chain;

        /// <summary>The signal generator this node runs, or null for a chain, junction, or module node.</summary>
        public DspSourceAsset Source => _source;

        /// <summary>The reusable graph asset flattened at build time, or null for a chain, junction, or source node.</summary>
        public DspGraphAsset Module => _module;

        /// <summary>Per-instance knob overrides applied to <see cref="Module"/> when flattened.</summary>
        public IReadOnlyList<DspKnobValue> KnobValues => _knobValues;

        /// <summary>Whether this node generates audio from a <see cref="DspSourceAsset"/> root.</summary>
        public bool IsSource => _source != null;

        /// <summary>Whether this node references a reusable <see cref="DspGraphAsset"/> module.</summary>
        public bool IsModule => _module != null;

        /// <summary>Why <see cref="CreateSource"/> returns null for the <see cref="Source"/>, or null when the node holds none.</summary>
        internal string SourceProblem => _source != null ? _source.Problem : null;

        [SerializeField]
        [Tooltip("The name edges use. It must be unique in the graph, and a rename needs every edge updated.")]
        private string _name;

        [SerializeField]
        [Tooltip("The chain this node runs. Empty makes it a junction that passes its input on untouched.")]
        private DspChainAsset _chain;

        [SerializeField]
        [Tooltip("Optional signal generator for a source-rooted node. Assign at most one of chain, source, or module.")]
        private DspSourceAsset _source;

        [SerializeField]
        [Tooltip("Optional reusable graph asset flattened at build time. Assign at most one of chain, source, or module.")]
        private DspGraphAsset _module;

        [SerializeField]
        [Tooltip("Per-instance knob overrides applied to the referenced module's exposed knobs when flattened.")]
        private List<DspKnobValue> _knobValues = new();

#if UNITY_EDITOR
        internal bool HasEditorPosition => _hasEditorPosition;

        internal Vector2 EditorPosition => _editorPosition;

        [SerializeField, HideInInspector]
        private bool _hasEditorPosition = false;

        [SerializeField, HideInInspector]
        private Vector2 _editorPosition = Vector2.zero;
#endif

        public DspGraphNode()
        {
            _name = string.Empty;
        }

        public DspGraphNode(string name, DspChainAsset chain)
        {
            _name = name ?? string.Empty;
            _chain = chain;
        }

        /// <summary>Names <paramref name="node"/>, for an edge or a <see cref="DspParameterAddress"/>.</summary>
        public static implicit operator DspNodePath(DspGraphNode node)
        {
            return node?.Name;
        }

        /// <summary>Builds a source-rooted node carrying <paramref name="source"/>.</summary>
        public static DspGraphNode ForSource(string name, DspSourceAsset source)
        {
            return new DspGraphNode { _name = name ?? string.Empty, _source = source };
        }

        /// <summary>Builds a module reference node carrying <paramref name="module"/> and optional per-instance knob overrides.</summary>
        public static DspGraphNode ForModule(string name, DspGraphAsset module, IEnumerable<DspKnobValue> knobValues = null)
        {
            return new DspGraphNode
            {
                _name = name ?? string.Empty,
                _module = module,
                _knobValues = knobValues == null ? new List<DspKnobValue>() : new List<DspKnobValue>(knobValues),
            };
        }

        /// <summary>Builds this node's own chain, or an empty one for a junction.</summary>
        /// <remarks>
        /// Two nodes never share the returned chain: a chain holds delay lines and envelopes, and a graph that ran one
        /// chain at two nodes would run the same line twice in a block.
        /// </remarks>
        public DspChain CreateChain()
        {
            return _chain != null ? _chain.CreateChain() : new DspChain();
        }

        /// <summary>Builds a fresh <see cref="DspSource"/> from <see cref="Source"/>, or null when this node is not a source or its asset has a <see cref="DspSourceAsset.Problem"/>.</summary>
        public DspSource CreateSource()
        {
            return _source != null ? _source.CreateSource() : null;
        }

#if UNITY_EDITOR
        internal DspGraphNode CopyAt(string name, Vector2 position, bool hasPosition)
        {
            DspGraphNode copy = (DspGraphNode)MemberwiseClone();
            copy._name = name;
            copy._editorPosition = position;
            copy._hasEditorPosition = hasPosition;
            copy._knobValues = new List<DspKnobValue>(_knobValues);
            return copy;
        }
#endif
    }
}
