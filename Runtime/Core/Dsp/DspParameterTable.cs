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

        private Entry[] _entries = Array.Empty<Entry>();
        private int _count;

        public void Register(string key, Func<float> getter, Action<float> setter)
        {
            if (string.IsNullOrWhiteSpace(key) || setter == null)
            {
                return;
            }

            for (int index = 0; index < _count; ++index)
            {
                if (string.Equals(_entries[index].Key, key, StringComparison.Ordinal))
                {
                    _entries[index] = new Entry(key, getter, setter);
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

            _entries[_count] = new Entry(key, getter, setter);
            ++_count;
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
            public readonly Func<float> Getter;
            public readonly Action<float> Setter;

            public Entry(string key, Func<float> getter, Action<float> setter)
            {
                Key = key;
                Getter = getter;
                Setter = setter;
            }
        }
    }
}
