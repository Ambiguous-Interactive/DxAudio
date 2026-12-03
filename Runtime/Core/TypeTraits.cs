namespace WallstopStudios.DxAudio
{
    /// <summary>Facts about a type, found once per type, so that each fact has one owner.</summary>
    /// <remarks>
    /// In generic code, <c>value == null</c> compiles to a box of the value and a reference test. In Release IL a
    /// branch reads the box directly, and the JIT skips it. In Debug IL, which the Unity editor can compile, the
    /// box runs, so a struct key allocates on each call. Test <see cref="CanBeNull"/> first, so a struct never
    /// reaches the box.
    ///
    /// Mono shares a generic type's code across class type arguments, and that shared code looks up a static of
    /// another generic type on each read: about 10 ns, four times the null test itself. On a hot path, copy a
    /// fact into a readonly instance field at construction and read the copy.
    /// </remarks>
    /// <typeparam name="T">The type that the facts are about.</typeparam>
    internal static class TypeTraits<T>
    {
        /// <summary>Whether a <typeparamref name="T"/> can be null: a class, an interface or a nullable struct.</summary>
        internal static readonly bool CanBeNull = default(T) == null;
    }
}
