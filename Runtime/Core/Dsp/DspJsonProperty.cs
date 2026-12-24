namespace WallstopStudios.DxAudio
{
    using System;
    using System.Collections.Generic;

    /// <summary>One setting of a node type in a graph document: its key, how to write it and how to read it back.</summary>
    internal sealed class DspJsonProperty
    {
        internal string Key { get; }

        /// <summary>The names this property accepts, or empty when it does not take a name.</summary>
        internal IReadOnlyList<string> Choices { get; }

        /// <summary>Returns the node's value, or null to leave the property out of the document. Null itself for a key that only an older document has.</summary>
        internal Func<object, DspJsonValue> Write { get; }

        /// <summary>Gives the node a value. Returns null, or what the value must be when the node refuses it.</summary>
        internal Func<object, DspJsonValue, string> Read { get; }

        internal DspJsonProperty(string key, IReadOnlyList<string> choices, Func<object, DspJsonValue> write, Func<object, DspJsonValue, string> read)
        {
            Key = key;
            Choices = choices;
            Write = write;
            Read = read;
        }
    }
}
