namespace WallstopStudios.DxAudio
{
    using System;
    using System.Collections.Generic;

    /// <summary>One setting of a node type in a graph document: its key, what it takes, how to write it and how to read it back.</summary>
    internal sealed class DspJsonProperty
    {
        internal string Key { get; }

        /// <summary>What the property takes, in the form of the specification. A <c>min</c> and a <c>max</c> here are the limits of the JSON type, and a node can have closer ones.</summary>
        internal DspJsonValue Schema { get; }

        /// <summary>Returns the node's value, or null to leave the property out of the document. Null itself for a key that only an older document has.</summary>
        internal Func<object, DspJsonValue> Write { get; }

        /// <summary>Gives the node a value. Returns null, or what the value must be when the node refuses it.</summary>
        internal Func<object, DspJsonValue, string> Read { get; }

        internal DspJsonProperty(string key, DspJsonValue schema, Func<object, DspJsonValue> write, Func<object, DspJsonValue, string> read)
        {
            Key = key;
            Schema = schema;
            Write = write;
            Read = read;
        }

        /// <summary>Describes the property for the specification. The default and the range are what <paramref name="node"/>, a new node, holds and keeps, so no declaration repeats them.</summary>
        internal DspJsonValue Describe(object node)
        {
            DspJsonValue initial = Write?.Invoke(node);
            DspJsonValue entry = DspJsonValue.Object();
            entry.Set("key", DspJsonValue.FromString(Key));
            foreach (KeyValuePair<string, DspJsonValue> item in Schema.ObjectEntries)
            {
                bool isLimit = item.Key is "min" or "max";
                entry.Set(item.Key, isLimit ? Keep(node, item.Value) : item.Value);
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
