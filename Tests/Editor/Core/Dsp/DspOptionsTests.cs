namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System;
    using System.Collections.Generic;
    using System.Reflection;
    using NUnit.Framework;

    /// <summary>Holds the options struct of each source and effect to its node. <see cref="OptionsTests"/> checks what every options struct shares.</summary>
    [TestFixture]
    public sealed class DspOptionsTests
    {
        /// <summary>The <c>Dsp*Options</c> structs that build something else than one source or effect, as text because plain .NET has no chain, graph or vibe asset.</summary>
        private static readonly HashSet<string> OtherOptionsTypes = new(StringComparer.Ordinal)
        {
            nameof(DspDrumPatternOptions),
            "DspChainOptions",
            "DspGraphOptions",
            "DspVibeOptions",
        };

        /// <summary>The structs that build the asset of one source or effect. The others are named above, so a misspelled name fails a test.</summary>
        internal static IEnumerable<Type> NodeOptionsTypes()
        {
            foreach (Type type in OptionsTests.OptionsTypes())
            {
                if (type.Name.StartsWith("Dsp", StringComparison.Ordinal) && !OtherOptionsTypes.Contains(type.Name))
                {
                    yield return type;
                }
            }
        }

        /// <summary>The source or effect that <paramref name="optionsType"/> sets up, such as <see cref="DspToneBank"/> for <see cref="DspToneBankOptions"/>.</summary>
        internal static object CreateNode(Type optionsType)
        {
            string name = optionsType.FullName;
            Type nodeType = optionsType.Assembly.GetType(name.Substring(0, name.Length - OptionsTests.Suffix.Length));
            Assert.That(nodeType != null, $"{optionsType.Name} needs a source or effect with its name.");
            return Activator.CreateInstance(nodeType);
        }

        /// <summary>Options with a value other than the default for every setting of their node, after the node applies its range.</summary>
        internal static object ChangedOptions(Type optionsType)
        {
            object options = Activator.CreateInstance(optionsType);
            object defaults = CreateNode(optionsType);
            foreach (PropertyInfo setting in SettingValues.SettingsOf(defaults.GetType()))
            {
                bool isChanged = false;
                foreach (object value in SettingValues.For(setting.PropertyType))
                {
                    object node = CreateNode(optionsType);
                    setting.SetValue(node, value);
                    if (!Equals(setting.GetValue(node), setting.GetValue(defaults)))
                    {
                        optionsType.GetProperty(setting.Name).SetValue(options, value);
                        isChanged = true;
                    }
                }

                Assert.That(isChanged, Is.True, $"No test value changes {setting.Name}.");
            }

            return options;
        }

        [TestCaseSource(nameof(NodeOptionsTypes))]
        public void EverySettingOfTheNodeIsAnOptionWithTheSameDefault(Type optionsType)
        {
            object node = CreateNode(optionsType);
            object options = Activator.CreateInstance(optionsType);
            foreach (PropertyInfo setting in SettingValues.SettingsOf(node.GetType()))
            {
                PropertyInfo option = optionsType.GetProperty(setting.Name);
                Assert.That(option != null, $"{optionsType.Name}.{setting.Name} is missing.");
                Assert.That(option.GetValue(options), Is.EqualTo(setting.GetValue(node)), setting.Name);
            }
        }

        [TestCaseSource(nameof(NodeOptionsTypes))]
        public void ANumberThatIsNotFiniteGivesANodeItsDefault(Type optionsType)
        {
            object defaults = CreateNode(optionsType);
            foreach (PropertyInfo setting in SettingValues.SettingsOf(defaults.GetType()))
            {
                if (setting.PropertyType != typeof(float))
                {
                    continue;
                }

                foreach (float value in new[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity })
                {
                    object node = CreateNode(optionsType);
                    setting.SetValue(node, value);
                    Assert.That(setting.GetValue(node), Is.EqualTo(setting.GetValue(defaults)), $"{setting.Name} = {value}");
                }
            }
        }
    }
}
