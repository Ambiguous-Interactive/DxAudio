namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>One setting of a node type in a graph document: its key, what it takes, how to write it and how to read it back.</summary>
    internal sealed class DspJsonProperty : DspJsonKey
    {
        /// <summary>Returns the node's value, or null to leave the property out of the document. Null itself for a key that only an older document has.</summary>
        internal Func<object, DspJsonValue> Write { get; }

        /// <summary>Gives the node a value. Returns null, or what the value must be when the node refuses it.</summary>
        internal Func<object, DspJsonValue, string> Read { get; }

        internal DspJsonProperty(string key, DspJsonValue schema, Func<object, DspJsonValue> write, Func<object, DspJsonValue, string> read)
            : base(key, schema)
        {
            Write = write;
            Read = read;
        }

        /// <summary>Describes the property for the specification. The default and the range are what <paramref name="node"/>, a new node, holds and keeps, so no declaration repeats them.</summary>
        internal DspJsonValue Describe(object node)
        {
            DspJsonValue initial = Write?.Invoke(node);
            DspJsonValue entry = Describe();
            foreach (string limit in new[] { "min", "max" })
            {
                // The schema holds the limit of the JSON type, and a node can have a closer one.
                if (Schema.TryGetProperty(limit, out DspJsonValue value))
                {
                    entry.Set(limit, Keep(node, value));
                }
            }

            if (initial != null)
            {
                entry.Set("default", initial);
            }

            return entry;
        }

        /// <summary>Gives <paramref name="node"/> a value and returns what it keeps of it.</summary>
        private DspJsonValue Keep(object node, DspJsonValue value)
        {
            Read(node, value);
            return Write(node);
        }
    }
}
