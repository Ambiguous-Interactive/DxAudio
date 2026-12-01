namespace WallstopStudios.DxAudio
{
    using System.Collections.Generic;

    /// <summary>Extension methods for fast, zero-allocation enumeration of <see cref="IReadOnlyList{T}"/>.</summary>
    internal static class DxAudioListExtensions
    {
        /// <summary>
        /// Wraps <paramref name="source"/> in a value-type enumerable that special-cases <see cref="List{T}"/>
        /// and <typeparamref name="T"/>[] to avoid interface dispatch and enumerator boxing.
        /// </summary>
        internal static DxAudioListEnumerable<T> AsDxAudioEnumerable<T>(this IReadOnlyList<T> source)
        {
            return new DxAudioListEnumerable<T>(source);
        }
    }
}
