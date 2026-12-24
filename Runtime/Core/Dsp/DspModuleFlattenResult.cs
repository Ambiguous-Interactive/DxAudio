namespace WallstopStudios.DxAudio
{
    using System;
    using System.Collections.Generic;

    /// <summary>Metadata and diagnostics produced when <see cref="DspModuleFlattener"/> flattens a <see cref="DspModuleDefinition"/> into a <see cref="DspGraph"/>.</summary>
    public sealed class DspModuleFlattenResult
    {
        /// <summary>Resolved external input node index in the flattened <see cref="DspGraph"/>, or -1 for a source-only graph.</summary>
        public int InputNode { get; }

        /// <summary>Resolved output node index in the flattened <see cref="DspGraph"/>, or -1 when flattening failed.</summary>
        public int OutputNode { get; }

        /// <summary>Number of flattened nodes placed into the <see cref="DspGraph"/>.</summary>
        public int FlattenedNodeCount { get; }

        /// <summary>Number of flattened edges placed into the <see cref="DspGraph"/>.</summary>
        public int FlattenedEdgeCount { get; }

        /// <summary>Whether the graph uses a source node, in a module or not. A bypassed module uses none.</summary>
        public bool HasSources { get; }

        /// <summary>Ordered node paths indexed by flattened <see cref="DspGraph"/> node index.</summary>
        public IReadOnlyList<string> NodePaths { get; }

        /// <summary>Validation or flattening problems; empty when flattening succeeded.</summary>
        public IReadOnlyList<string> Problems { get; }

        /// <summary>Whether flattening succeeded with no problems.</summary>
        public bool Succeeded => Problems.Count == 0;

        private readonly Dictionary<string, int> _pathToNode;
        private readonly IReadOnlyList<int> _topLevelOwners;

        internal DspModuleFlattenResult(
            int inputNode,
            int outputNode,
            int flattenedNodeCount,
            int flattenedEdgeCount,
            bool hasSources,
            IReadOnlyList<string> nodePaths,
            Dictionary<string, int> pathToNode,
            IReadOnlyList<string> problems,
            IReadOnlyList<int> topLevelOwners = null
        )
        {
            InputNode = inputNode;
            OutputNode = outputNode;
            FlattenedNodeCount = flattenedNodeCount;
            FlattenedEdgeCount = flattenedEdgeCount;
            HasSources = hasSources;
            NodePaths = nodePaths ?? Array.Empty<string>();
            _pathToNode = pathToNode;
            Problems = problems ?? Array.Empty<string>();
            _topLevelOwners = topLevelOwners;
        }

        /// <summary>Resolves a flattened node path (for example <c>drums/kick/osc</c>) to its node index in the flattened <see cref="DspGraph"/>.</summary>
        public bool TryResolvePath(string path, out int nodeIndex)
        {
            if (!string.IsNullOrWhiteSpace(path) && _pathToNode != null && _pathToNode.TryGetValue(path, out int found))
            {
                nodeIndex = found;
                return true;
            }

            nodeIndex = -1;
            return false;
        }

        internal int GetTopLevelOwner(int flattenedNodeIndex)
        {
            if (_topLevelOwners != null && 0 <= flattenedNodeIndex && flattenedNodeIndex < _topLevelOwners.Count)
            {
                return _topLevelOwners[flattenedNodeIndex];
            }

            return -1;
        }
    }
}
