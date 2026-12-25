namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>Names a node of a graph: its name, or <c>kick/body</c> for the node <c>body</c> in the module node <c>kick</c>.</summary>
    /// <remarks>Text converts by itself, and so does a <see cref="DspGraphNode"/> or a <see cref="DspModuleNodeDefinition"/>, which gives its name.</remarks>
    public readonly struct DspNodePath : IEquatable<DspNodePath>
    {
        internal string Text => _text ?? string.Empty;

        private readonly string _text;

        private DspNodePath(string text)
        {
            _text = text;
        }

        /// <summary>Names the node at <paramref name="text"/>.</summary>
        public static implicit operator DspNodePath(string text)
        {
            return new DspNodePath(text);
        }

        public bool Equals(DspNodePath other)
        {
            return string.Equals(Text, other.Text, StringComparison.Ordinal);
        }

        public override bool Equals(object obj)
        {
            return obj is DspNodePath other && Equals(other);
        }

        public override int GetHashCode()
        {
            DxAudioHashCode hash = new();
            hash.Add(Text);
            return hash.ToHashCode();
        }

        /// <summary>The path as text, or empty when it names no node.</summary>
        public override string ToString()
        {
            return Text;
        }
    }
}
