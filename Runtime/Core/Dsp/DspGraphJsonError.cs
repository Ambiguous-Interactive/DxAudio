namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>One validation or parse refusal produced while reading a <c>dxaudio-graph</c> JSON document, naming the offending node and reason.</summary>
    public readonly struct DspGraphJsonError : IEquatable<DspGraphJsonError>
    {
        /// <summary>Name of the offending node, or a document scope such as <c>&lt;root&gt;</c> when the failure precedes node parsing.</summary>
        public string NodeName { get; }

        /// <summary>Human-readable reason why the node or document was refused.</summary>
        public string Reason { get; }

        public DspGraphJsonError(string nodeName, string reason)
        {
            NodeName = string.IsNullOrWhiteSpace(nodeName) ? "<root>" : nodeName;
            Reason = string.IsNullOrWhiteSpace(reason) ? "Invalid graph JSON." : reason;
        }

        public bool Equals(DspGraphJsonError other)
        {
            return string.Equals(NodeName, other.NodeName, StringComparison.Ordinal) && string.Equals(Reason, other.Reason, StringComparison.Ordinal);
        }

        public override bool Equals(object obj)
        {
            return obj is DspGraphJsonError other && Equals(other);
        }

        public override int GetHashCode()
        {
            DxAudioHashCode hash = new();
            hash.Add(NodeName);
            hash.Add(Reason);
            return hash.ToHashCode();
        }

        public override string ToString()
        {
            return $"Node \"{NodeName}\": {Reason}";
        }
    }
}
