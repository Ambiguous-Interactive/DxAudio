namespace WallstopStudios.DxAudio
{
    using System;
    using System.Collections.Generic;

    /// <summary>The names a graph document uses for the values of one enum, built once. The unset value has no name.</summary>
    internal static class DspJsonChoices<TEnum>
        where TEnum : struct, Enum
    {
        internal static IReadOnlyList<string> Names => NameList;

        // Enum.GetValues makes an array type at run time, which an ahead-of-time compiler cannot promise.
        private static readonly string[] NameList = Array.FindAll(Enum.GetNames(typeof(TEnum)), name => !EqualityComparer<TEnum>.Default.Equals(ValueOf(name), default));
        private static readonly TEnum[] Values = Array.ConvertAll(NameList, ValueOf);

        /// <summary>Returns the name of <paramref name="value"/>. A value with no name gives text that <see cref="TryParse"/> refuses.</summary>
        internal static string NameOf(TEnum value)
        {
            int index = Array.IndexOf(Values, value);
            return index < 0 ? value.ToString() : NameList[index];
        }

        /// <summary>Finds the value with this name, in any letter case, with or without spaces around it.</summary>
        internal static bool TryParse(string name, out TEnum value)
        {
            string trimmed = name?.Trim();
            int index = Array.FindIndex(NameList, candidate => string.Equals(candidate, trimmed, StringComparison.OrdinalIgnoreCase));
            value = index < 0 ? default : Values[index];
            return 0 <= index;
        }

        private static TEnum ValueOf(string name)
        {
            return Enum.TryParse(name, out TEnum value) ? value : default;
        }
    }
}
