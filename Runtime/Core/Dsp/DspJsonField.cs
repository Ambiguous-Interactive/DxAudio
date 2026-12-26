namespace WallstopStudios.DxAudio
{
    using System;
    using System.Collections.Generic;

    /// <summary>A key that <see cref="DspGraphSchema"/> declares, with how to write its value and how to read it back.</summary>
    internal sealed class DspJsonField<T> : DspJsonKey
    {
        internal delegate bool Reader(DspJsonValue value, out T result);

        private readonly string _takes;
        private readonly Reader _tryRead;
        private readonly Func<T, DspJsonValue> _write;
        private readonly bool _isRequired;
        private readonly T _initial;

        /// <param name="takes">What <paramref name="tryRead"/> takes, to refuse another value: "must be <paramref name="takes"/>".</param>
        /// <param name="initial">What the import reads from an object without this key, also after the error for a required one.</param>
        internal DspJsonField(string key, DspJsonValue schema, string takes, Reader tryRead, Func<T, DspJsonValue> write, bool isRequired, T initial)
            : base(key, schema)
        {
            _takes = takes;
            _tryRead = tryRead;
            _write = write;
            _isRequired = isRequired;
            _initial = initial;
            (string name, DspJsonValue value) = isRequired ? ("required", DspJsonValue.FromBool(true)) : ("default", write(initial));
            schema.Set(name, value);
        }

        internal void Write(DspJsonValue owner, T value)
        {
            owner.Set(Key, _write(value));
        }

        /// <summary>Reads the key from <paramref name="owner"/>. Null is the same as no key. A value that it refuses adds an error and reads as no key.</summary>
        internal T Read(DspJsonValue owner, string scope, List<DspGraphJsonError> errors)
        {
            if (!owner.TryGetProperty(Key, out DspJsonValue value) || value.IsNull)
            {
                if (_isRequired)
                {
                    errors.Add(new DspGraphJsonError(scope, $"Missing required property \"{Key}\", which must be {_takes}."));
                }

                return _initial;
            }

            if (_tryRead(value, out T result))
            {
                return result;
            }

            string refused = value.IsArray || value.IsObject ? string.Empty : $", not {value.ToFormattedJson().TrimEnd()}";
            errors.Add(new DspGraphJsonError(scope, $"Property \"{Key}\" must be {_takes}{refused}."));
            return _initial;
        }
    }
}
