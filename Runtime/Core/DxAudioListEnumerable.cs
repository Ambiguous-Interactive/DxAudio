namespace WallstopStudios.DxAudio
{
    using System.Collections.Generic;

    /// <summary>
    /// Value-type enumerable wrapper over an <see cref="IReadOnlyList{T}"/> that special-cases concrete
    /// <see cref="List{T}"/> and <typeparamref name="T"/>[] instances to avoid interface dispatch and boxing.
    /// </summary>
    internal readonly struct DxAudioListEnumerable<T>
    {
        private readonly List<T> _list;
        private readonly T[] _array;
        private readonly IReadOnlyList<T> _fallback;

        public DxAudioListEnumerable(IReadOnlyList<T> source)
        {
            if (source is List<T> list)
            {
                _list = list;
                _array = null;
                _fallback = null;
                return;
            }

            if (source is T[] array)
            {
                _list = null;
                _array = array;
                _fallback = null;
                return;
            }

            _list = null;
            _array = null;
            _fallback = source;
        }

        /// <summary>Returns a value-type enumerator over the wrapped sequence.</summary>
        public Enumerator GetEnumerator()
        {
            if (_list != null)
            {
                return new Enumerator(_list);
            }

            if (_array != null)
            {
                return new Enumerator(_array);
            }

            return new Enumerator(_fallback);
        }

        /// <summary>Zero-allocation value-type enumerator for <see cref="DxAudioListEnumerable{T}"/>.</summary>
        public struct Enumerator
        {
            /// <summary>The element at the current enumerator position.</summary>
            public T Current => _current;

            private readonly List<T> _list;
            private readonly T[] _array;
            private readonly IReadOnlyList<T> _fallback;
            private readonly int _count;
            private int _index;
            private T _current;

            internal Enumerator(List<T> list)
            {
                _list = list;
                _array = null;
                _fallback = null;
                _count = list.Count;
                _index = 0;
                _current = default;
            }

            internal Enumerator(T[] array)
            {
                _list = null;
                _array = array;
                _fallback = null;
                _count = array.Length;
                _index = 0;
                _current = default;
            }

            internal Enumerator(IReadOnlyList<T> fallback)
            {
                _list = null;
                _array = null;
                _fallback = fallback;
                _count = fallback != null ? fallback.Count : 0;
                _index = 0;
                _current = default;
            }

            /// <summary>Advances the enumerator to the next element.</summary>
            public bool MoveNext()
            {
                if (_count <= _index)
                {
                    _current = default;
                    return false;
                }

                if (_list != null)
                {
                    _current = _list[_index++];
                    return true;
                }

                if (_array != null)
                {
                    _current = _array[_index++];
                    return true;
                }

                _current = _fallback[_index++];
                return true;
            }
        }
    }
}
