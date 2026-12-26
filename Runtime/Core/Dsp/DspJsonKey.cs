namespace WallstopStudios.DxAudio
{
    using System.Collections.Generic;

    /// <summary>One key of an object in a graph document.</summary>
    internal abstract class DspJsonKey
    {
        internal string Key { get; }

        /// <summary>What the key takes, in the form of the specification.</summary>
        internal DspJsonValue Schema { get; }

        protected DspJsonKey(string key, DspJsonValue schema)
        {
            Key = key;
            Schema = schema;
        }

        /// <summary>Makes a <see cref="Schema"/> from the JSON type and what else the specification says.</summary>
        internal static DspJsonValue SchemaOf(string type, params (string Key, DspJsonValue Value)[] details)
        {
            DspJsonValue schema = DspJsonValue.Object();
            schema.Set("type", DspJsonValue.FromString(type));
            foreach ((string key, DspJsonValue value) in details)
            {
                schema.Set(key, value);
            }

            return schema;
        }

        /// <summary>Describes the key for the specification.</summary>
        internal DspJsonValue Describe()
        {
            DspJsonValue entry = DspJsonValue.Object();
            entry.Set("key", DspJsonValue.FromString(Key));
            foreach (KeyValuePair<string, DspJsonValue> item in Schema.ObjectEntries)
            {
                entry.Set(item.Key, item.Value);
            }

            return entry;
        }
    }
}
