namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>Facts about a type, found once per type, so that each fact has one owner.</summary>
    /// <remarks>
    /// In generic code, <c>value == null</c> compiles to a box of the value and a reference test. When a branch
    /// reads the box directly, as in Release IL, the JIT skips it. A lone null test in Debug IL, which the Unity
    /// editor can compile, compares the box with null first, so the box runs and a struct key allocates on each
    /// call. Test <see cref="CanBeNull"/> first, so a non-nullable struct never reaches the box.
    ///
    /// Mono shares a generic type's code across class type arguments, and that shared code looks up any static of
    /// a generic type on each read, which costs more than the null test. On a hot path, copy a fact into a
    /// readonly instance field at construction and read the copy.
    /// </remarks>
    /// <typeparam name="T">The type that the facts are about.</typeparam>
    internal static class TypeTraits<T>
    {
        /// <summary>Whether <typeparamref name="T"/> is a class or an interface.</summary>
        internal static readonly bool IsReferenceType = !typeof(T).IsValueType;

        /// <summary>Whether a <typeparamref name="T"/> can be null: a reference type, or a nullable struct such as <c>int?</c>.</summary>
        /// <remarks>
        /// A null test needs this rather than <see cref="IsReferenceType"/>: an empty <c>int?</c> key is null, and a
        /// dictionary throws when it receives one.
        /// </remarks>
        internal static readonly bool CanBeNull = IsReferenceType || Nullable.GetUnderlyingType(typeof(T)) != null;
    }
}
