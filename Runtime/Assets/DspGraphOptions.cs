namespace WallstopStudios.DxAudio
{
    using System;
    using System.Collections.Generic;

    /// <summary>What <see cref="DspGraphAsset.Create(in DspGraphOptions)"/> builds a graph from.</summary>
    /// <remarks>
    /// <see cref="Default"/> and <c>new DspGraphOptions()</c> are the same value: a graph with no nodes, which cannot play yet.
    /// Set any property, or chain <c>With*</c> methods, which each return a changed copy. The asset copies each list, and options compare a list by reference.
    /// </remarks>
    public struct DspGraphOptions : IEquatable<DspGraphOptions>
    {
        /// <summary>Options with every default, the same as <c>new DspGraphOptions()</c>.</summary>
        public static DspGraphOptions Default => new();

        /// <summary>The nodes that the signal can pass through. Null is none.</summary>
        public IEnumerable<DspGraphNode> Nodes { readonly get; set; }

        /// <summary>The connections between the nodes. Null is none.</summary>
        public IEnumerable<DspGraphEdge> Edges { readonly get; set; }

        /// <summary>The node that the signal enters. Leave it unset for a graph that takes no signal, because its sources make the sound.</summary>
        public DspNodePath InputNode { readonly get; set; }

        /// <summary>The node that the signal leaves. Every graph needs one.</summary>
        public DspNodePath OutputNode { readonly get; set; }

        /// <summary>The parameters that a parent graph, a cue or a vibe can set when it uses this graph. Null is none.</summary>
        public IEnumerable<DspExposedKnob> ExposedKnobs { readonly get; set; }

        /// <summary>The length of the loop that the graph plays. The default is <see cref="DspLoopLength.None"/>.</summary>
        public DspLoopLength LoopLength { readonly get; set; }

        public readonly DspGraphOptions WithNodes(IEnumerable<DspGraphNode> nodes)
        {
            DspGraphOptions copy = this;
            copy.Nodes = nodes;
            return copy;
        }

        public readonly DspGraphOptions WithEdges(IEnumerable<DspGraphEdge> edges)
        {
            DspGraphOptions copy = this;
            copy.Edges = edges;
            return copy;
        }

        public readonly DspGraphOptions WithInputNode(DspNodePath inputNode)
        {
            DspGraphOptions copy = this;
            copy.InputNode = inputNode;
            return copy;
        }

        public readonly DspGraphOptions WithOutputNode(DspNodePath outputNode)
        {
            DspGraphOptions copy = this;
            copy.OutputNode = outputNode;
            return copy;
        }

        public readonly DspGraphOptions WithExposedKnobs(IEnumerable<DspExposedKnob> exposedKnobs)
        {
            DspGraphOptions copy = this;
            copy.ExposedKnobs = exposedKnobs;
            return copy;
        }

        public readonly DspGraphOptions WithLoopLength(DspLoopLength loopLength)
        {
            DspGraphOptions copy = this;
            copy.LoopLength = loopLength;
            return copy;
        }

        public readonly bool Equals(DspGraphOptions other)
        {
            return ReferenceEquals(Nodes, other.Nodes)
                && ReferenceEquals(Edges, other.Edges)
                && InputNode.Equals(other.InputNode)
                && OutputNode.Equals(other.OutputNode)
                && ReferenceEquals(ExposedKnobs, other.ExposedKnobs)
                && LoopLength.Equals(other.LoopLength);
        }

        public override readonly bool Equals(object obj)
        {
            return obj is DspGraphOptions other && Equals(other);
        }

        public override readonly int GetHashCode()
        {
            DxAudioHashCode hash = new();
            hash.AddReference(Nodes);
            hash.AddReference(Edges);
            hash.Add(InputNode.GetHashCode());
            hash.Add(OutputNode.GetHashCode());
            hash.AddReference(ExposedKnobs);
            hash.Add(LoopLength.GetHashCode());
            return hash.ToHashCode();
        }
    }
}
