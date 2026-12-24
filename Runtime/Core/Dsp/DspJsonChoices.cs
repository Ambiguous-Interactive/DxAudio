namespace WallstopStudios.DxAudio
{
    using System;
    using System.Collections.Generic;

    /// <summary>The names a graph document uses for the values of one enum, built once. The unset value has no name.</summary>
    internal static class DspJsonChoices<TEnum>
        where TEnum : struct, Enum
    {
        internal static IReadOnlyList<string> Names => NameList;

        private static readonly TEnum[] Values = Array.FindAll((TEnum[])Enum.GetValues(typeof(TEnum)), value => !EqualityComparer<TEnum>.Default.Equals(value, default));
        private static readonly string[] NameList = Array.ConvertAll(Values, value => value.ToString());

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
    }
}
