namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>One sample-accurate parameter event on a <see cref="DspRenderer"/> timeline.</summary>
    public readonly struct DspParameterEvent : IEquatable<DspParameterEvent>
    {
        /// <summary>Zero-based sample frame at which this event takes effect.</summary>
        public long Frame { get; }

        /// <summary>Graph node path targeted by this event.</summary>
        public string NodePath { get; }

        /// <summary>Parameter key on the targeted node, optionally prefixed with <c>&lt;effectIndex&gt;.</c> for chains.</summary>
        public string ParameterKey { get; }

        /// <summary>Finite scalar parameter value to apply.</summary>
        public float Value { get; }

        public DspParameterEvent(long frame, string nodePath, string parameterKey, float value)
        {
            Frame = frame;
            NodePath = nodePath ?? string.Empty;
            ParameterKey = parameterKey ?? string.Empty;
            Value = value;
        }

        public bool Equals(DspParameterEvent other)
        {
            return Frame == other.Frame
                && Value.Equals(other.Value)
                && string.Equals(NodePath, other.NodePath, StringComparison.Ordinal)
                && string.Equals(ParameterKey, other.ParameterKey, StringComparison.Ordinal);
        }

        public override bool Equals(object obj)
        {
            return obj is DspParameterEvent other && Equals(other);
        }

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = Frame.GetHashCode();
                hash = (hash * 397) ^ (NodePath != null ? StringComparer.Ordinal.GetHashCode(NodePath) : 0);
                hash = (hash * 397) ^ (ParameterKey != null ? StringComparer.Ordinal.GetHashCode(ParameterKey) : 0);
                hash = (hash * 397) ^ Value.GetHashCode();
                return hash;
            }
        }
    }
}
