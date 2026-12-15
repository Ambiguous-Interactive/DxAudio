namespace WallstopStudios.DxAudio
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Compact, allocation-free-on-lookup scalar parameter registry shared by <see cref="DspSource"/> and
    /// <see cref="DspEffect"/> so every stage registers its keys once in its constructor.
    /// </summary>
    internal sealed class DspParameterTable
    {
        private const int InitialCapacity = 4;
        private const int IndexedThreshold = 16;

        public int Count => _count;

        private Entry[] _entries = Array.Empty<Entry>();
        private int _count;
        private bool _hasGetter;
        private Dictionary<string, int> _indices;
        private int _next;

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

            _hasGetter = _hasGetter || getter != null;
            int existing = Find(key);
            if (0 <= existing)
            {
                _entries[existing] = new Entry(normalized, getter, setter);
                return;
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

            // Most modules have few controls. Large racks can check many keys between successive hits.
            if (_count == IndexedThreshold)
            {
                _indices = new Dictionary<string, int>(_entries.Length, StringComparer.Ordinal);
                for (int index = 0; index < _count; ++index)
                {
                    _indices.Add(_entries[index].Key, index);
                }
            }

            _indices?.Add(key, _count);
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

            descriptor = new();
            return false;
        }

        public bool TryGetDescriptor(string key, out DspParameterDescriptor descriptor)
        {
            return TryGetDescriptor(Find(key), out descriptor);
        }

        public bool Contains(string key)
        {
            return 0 <= Find(key);
        }

        public bool TrySet(string key, float value)
        {
            int index = Find(key);
            if (index < 0 || !AudioMath.IsFinite(value))
            {
                return false;
            }

            _entries[index].Setter(value);
            return true;
        }

        public bool TryGet(string key, out float value)
        {
            if (_hasGetter)
            {
                int index = Find(key);
                if (0 <= index && _entries[index].Getter != null)
                {
                    value = _entries[index].Getter();
                    return true;
                }
            }

            value = 0f;
            return false;
        }

        private int Find(string key)
        {
            if (_indices != null)
            {
                // A live batch often checks controls in registration order before firing the next hit.
                int slot = _next;
                if (0 < slot && ReferenceEquals(_entries[slot - 1].Key, key))
                {
                    return slot - 1;
                }

                if (_count <= slot || !string.Equals(_entries[slot].Key, key, StringComparison.Ordinal))
                {
                    if (1 < slot && string.Equals(_entries[slot - 2].Key, key, StringComparison.Ordinal))
                    {
                        slot -= 2;
                    }
                    else if (key == null || !_indices.TryGetValue(key, out slot))
                    {
                        return -1;
                    }
                }

                _next = slot + 1;
                return slot;
            }

            for (int index = 0; index < _count; ++index)
            {
                if (string.Equals(_entries[index].Key, key, StringComparison.Ordinal))
                {
                    return index;
                }
            }

            return -1;
        }

        // Keep the first value a custom control returns during a support check.
        internal struct SupportProbe
        {
            private string _key;
            private float? _sample;

            public static bool Check(DspSource source, DspEffect effect, string key, out float? sample)
            {
                ref SupportProbe probe = ref (source != null ? ref source.ParameterRead : ref effect.ParameterRead);
                SupportProbe previous = probe;
                probe = new SupportProbe { _key = key };
                try
                {
                    bool supported = source != null ? source.SupportsParameter(key) : effect.SupportsParameter(key);
                    sample = supported ? probe._sample : null;
                    return supported;
                }
                finally
                {
                    probe = previous;
                }
            }

            public void Record(string key, float value)
            {
                if (string.Equals(_key, key, StringComparison.Ordinal))
                {
                    _sample ??= value;
                }
            }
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
