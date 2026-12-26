namespace WallstopStudios.DxAudio
{
    using System;
    using System.Collections.Generic;

    /// <summary>One kind of object in a graph document, and every key that it takes.</summary>
    internal sealed class DspJsonObject
    {
        internal string Name { get; }

        private readonly DspJsonKey[] _keys;

        internal DspJsonObject(string name, params DspJsonKey[] keys)
        {
            Name = name;
            _keys = keys;
        }

        /// <summary>Adds an error for each key of <paramref name="value"/> that this object does not take.</summary>
        internal void RefuseUnknown(DspJsonValue value, string scope, List<DspGraphJsonError> errors)
        {
            foreach (KeyValuePair<string, DspJsonValue> entry in value.ObjectEntries)
            {
                if (!Array.Exists(_keys, key => string.Equals(key.Key, entry.Key, StringComparison.Ordinal)))
                {
                    string known = string.Join(", ", Array.ConvertAll(_keys, key => $"\"{key.Key}\""));
                    errors.Add(new DspGraphJsonError(scope, $"Unknown property \"{entry.Key}\" for \"{Name}\", which takes {known}."));
                }
            }
        }

        /// <summary>Describes the object for the specification.</summary>
        internal DspJsonValue Describe()
        {
            DspJsonValue properties = DspJsonValue.Array();
            foreach (DspJsonKey key in _keys)
            {
                properties.Add(key.Describe());
            }

            DspJsonValue entry = DspJsonValue.Object();
            entry.Set("name", DspJsonValue.FromString(Name));
            entry.Set("properties", properties);
            return entry;
        }
    }
}
