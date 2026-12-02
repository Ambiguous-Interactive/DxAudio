namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>
    /// Compact, allocation-free-on-lookup scalar parameter registry shared by <see cref="DspSource"/> and
    /// <see cref="DspEffect"/> so every stage registers its keys once in its constructor.
    /// </summary>
    internal sealed class DspParameterTable
    {
        private const int InitialCapacity = 4;

        public int Count => _count;

        private Entry[] _entries = Array.Empty<Entry>();
        private int _count;

        public void Register(string key, Func<float> getter, Action<float> setter)
        {
            if (string.IsNullOrWhiteSpace(key) || setter == null)
            {
                return;
            }

            float defaultValue = getter != null ? getter() : 0f;
            DspParameterDescriptor descriptor = new DspParameterDescriptor(
                key,
                key,
                float.MinValue,
                float.MaxValue,
                defaultValue,
                DspParameterUnit.None,
                DspPortKind.Control,
                getter == null
            );
            Register(descriptor, getter, setter);
        }

        public void Register(in DspParameterDescriptor descriptor, Func<float> getter, Action<float> setter)
        {
            string key = descriptor.Key;
            if (string.IsNullOrWhiteSpace(key) || setter == null)
            {
                return;
            }

            DspParameterDescriptor normalized =
                getter == null && !descriptor.IsWriteOnly
                    ? new DspParameterDescriptor(
                        descriptor.Key,
                        descriptor.DisplayName,
                        descriptor.MinimumValue,
                        descriptor.MaximumValue,
                        descriptor.DefaultValue,
                        descriptor.Unit,
                        descriptor.Kind,
                        true,
                        descriptor.CustomUnit
                    )
                    : descriptor;

            for (int index = 0; index < _count; ++index)
            {
                if (string.Equals(_entries[index].Key, key, StringComparison.Ordinal))
                {
                    _entries[index] = new Entry(normalized, getter, setter);
                    return;
                }
            }

            int currentLength = _entries.Length;
            if (currentLength <= _count)
            {
                int nextCapacity = currentLength == 0 ? InitialCapacity : currentLength * 2;
                Entry[] grown = new Entry[nextCapacity];
                if (0 < _count)
                {
                    Array.Copy(_entries, 0, grown, 0, _count);
                }

                _entries = grown;
            }

            _entries[_count] = new Entry(normalized, getter, setter);
            ++_count;
        }

        public bool TryGetDescriptor(int index, out DspParameterDescriptor descriptor)
        {
            if (0 <= index && index < _count)
            {
                descriptor = _entries[index].Descriptor;
                return true;
            }

            descriptor = default;
            return false;
        }

        public bool TryGetDescriptor(string key, out DspParameterDescriptor descriptor)
        {
            if (!string.IsNullOrWhiteSpace(key))
            {
                for (int index = 0; index < _count; ++index)
                {
                    if (string.Equals(_entries[index].Key, key, StringComparison.Ordinal))
                    {
                        descriptor = _entries[index].Descriptor;
                        return true;
                    }
                }
            }

            descriptor = default;
            return false;
        }

        public bool Contains(string key)
        {
            if (string.IsNullOrWhiteSpace(key))
            {
                return false;
            }

            for (int index = 0; index < _count; ++index)
            {
                if (string.Equals(_entries[index].Key, key, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        public bool TrySet(string key, float value)
        {
            if (string.IsNullOrWhiteSpace(key) || !AudioMath.IsFinite(value))
            {
                return false;
            }

            for (int index = 0; index < _count; ++index)
            {
                if (string.Equals(_entries[index].Key, key, StringComparison.Ordinal))
                {
                    _entries[index].Setter(value);
                    return true;
                }
            }

            return false;
        }

        public bool TryGet(string key, out float value)
        {
            if (!string.IsNullOrWhiteSpace(key))
            {
                for (int index = 0; index < _count; ++index)
                {
                    if (string.Equals(_entries[index].Key, key, StringComparison.Ordinal))
                    {
                        Func<float> getter = _entries[index].Getter;
                        if (getter != null)
                        {
                            value = getter();
                            return true;
                        }

                        value = 0f;
                        return false;
                    }
                }
            }

            value = 0f;
            return false;
        }

        private readonly struct Entry
        {
            public readonly string Key;
            public readonly DspParameterDescriptor Descriptor;
            public readonly Func<float> Getter;
            public readonly Action<float> Setter;

            public Entry(in DspParameterDescriptor descriptor, Func<float> getter, Action<float> setter)
            {
                Key = descriptor.Key;
                Descriptor = descriptor;
                Getter = getter;
                Setter = setter;
            }
        }
    }
}
