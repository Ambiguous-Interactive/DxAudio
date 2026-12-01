namespace WallstopStudios.DxAudio
{
    using System;
    using UnityEngine;

    /// <summary>One authored node of a <see cref="DspGraphAsset" />: a name, and the chain it runs.</summary>
    /// <remarks>
    /// The name is the node's identity because an edge names its two ends. A position in the list would move when a
    /// node above it is added or removed, and an edge would then carry the signal through a different node with no
    /// warning. A node with no chain is a junction: it passes whatever reaches it straight on, which is how a fan-out
    /// or fan-in with no processing of its own is authored.
    /// </remarks>
    [Serializable]
    public sealed class DspGraphNode
    {
        /// <summary>The node's identity, which edges name.</summary>
        public string Name => _name;

        /// <summary>The chain this node runs, or null for a junction or source node.</summary>
        public DspChainAsset Chain => _chain;

        /// <summary>The signal generator this node runs, or null for a chain or junction node.</summary>
        public DspSourceAsset Source => _source;

        /// <summary>Whether this node generates audio from a <see cref="DspSourceAsset"/> root.</summary>
        public bool IsSource => _source != null;

        [SerializeField]
        [Tooltip("The name edges use. It must be unique in the graph, and a rename needs every edge updated.")]
        private string _name;

        [SerializeField]
        [Tooltip("The chain this node runs. Empty makes it a junction that passes its input on untouched.")]
        private DspChainAsset _chain;

        [SerializeField]
        [Tooltip("Optional signal generator for a source-rooted node. Assign either a chain or a source, never both.")]
        private DspSourceAsset _source;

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

        /// <summary>Builds a source-rooted node carrying <paramref name="source"/>.</summary>
        public static DspGraphNode ForSource(string name, DspSourceAsset source)
        {
            return new DspGraphNode { _name = name ?? string.Empty, _source = source };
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

        /// <summary>Builds a fresh <see cref="DspSource"/> from <see cref="Source"/>, or null when this node is not a source.</summary>
        public DspSource CreateSource()
        {
            return _source != null ? _source.CreateSource() : null;
        }
    }
}
