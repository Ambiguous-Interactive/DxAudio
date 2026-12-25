namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System;
    using System.Collections.Generic;
    using System.Reflection;

    /// <summary>Finds the settings of a type by reflection, and values to try on each, so a test covers a new setting with no change.</summary>
    internal static class SettingValues
    {
        private static readonly object[] Numbers = { 0f, float.NaN, float.PositiveInfinity, 0.3f, 0.7f, 1.7f, 25f, 310f, 1_500f, -7f };
        private static readonly object[] WholeNumbers = { 0, 2, 3, 5, 9, 100 };
        private static readonly object[] Switches = { false, true };
        private static readonly object[] Patterns = { new DspStepPattern(), (DspStepPattern)"1 nope", new DspStepPattern(0.5f, 1f) };
        private static readonly object[] Paths = { new DspNodePath(), (DspNodePath)"tone", (DspNodePath)"kick/body" };
        private static readonly object[] Loops = { DspLoopLength.None, DspLoopLength.FromSeconds(2f), DspLoopLength.FromBars(4, 90f) };
        private static readonly object[] Gates = { new DspVibeQualityGate(), new DspVibeQualityGate(-40f, -3f, 0.02f, 0.9f, 6f, false) };

        /// <summary>Every public property of <paramref name="type"/> that a caller can set.</summary>
        internal static List<PropertyInfo> SettingsOf(Type type)
        {
            List<PropertyInfo> settings = new();
            foreach (PropertyInfo property in type.GetProperties(BindingFlags.Instance | BindingFlags.Public))
            {
                if (property.GetSetMethod() != null)
                {
                    settings.Add(property);
                }
            }

            return settings;
        }

        /// <summary>The type of the items when <paramref name="settingType"/> is a list, or null.</summary>
        internal static Type ItemOf(Type settingType)
        {
            if (settingType.IsArray)
            {
                return settingType.GetElementType();
            }

            return settingType.IsGenericType && settingType.GetGenericTypeDefinition() == typeof(IEnumerable<>) ? settingType.GetGenericArguments()[0] : null;
        }

        /// <summary>Values to try on a setting, zero first. A node may move one into its range. An asset gives only null, because plain .NET cannot make one.</summary>
        internal static object[] For(Type settingType)
        {
            Type itemType = ItemOf(settingType);
            if (itemType != null)
            {
                return new object[] { null, Array.CreateInstance(itemType, 1) };
            }

            if (!settingType.IsValueType)
            {
                return new object[] { null };
            }

            if (!settingType.IsEnum)
            {
                return settingType == typeof(bool) ? Switches
                    : settingType == typeof(int) ? WholeNumbers
                    : settingType == typeof(DspStepPattern) ? Patterns
                    : settingType == typeof(DspNodePath) ? Paths
                    : settingType == typeof(DspLoopLength) ? Loops
                    : settingType == typeof(DspVibeQualityGate) ? Gates
                    : Numbers;
            }

            // The first member is the unset one, which code cannot name and no document can hold.
            Array members = Enum.GetValues(settingType);
            object[] values = new object[members.Length - 1];
            Array.Copy(members, 1, values, 0, values.Length);
            return values;
        }
    }
}
