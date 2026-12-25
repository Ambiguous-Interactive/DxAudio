namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System;
    using System.Collections.Generic;
    using System.Reflection;
    using System.Runtime.CompilerServices;
    using NUnit.Framework;

    /// <summary>Holds every options struct of a DSP asset to one contract. It finds them by name, so a new one needs no entry here.</summary>
    [TestFixture]
    public sealed class DspOptionsTests
    {
        private const string Suffix = "Options";

        /// <summary>A <c>With*</c> method without a bound struct, so that a call does not box it.</summary>
        private delegate TOptions With<TOptions, TValue>(ref TOptions options, TValue value);

        /// <summary>The structs that build something else than one source or effect, as text because plain .NET has no chain, graph or vibe asset.</summary>
        private static readonly HashSet<string> OtherOptionsTypes = new(StringComparer.Ordinal)
        {
            nameof(DspDrumPatternOptions),
            "DspChainOptions",
            "DspGraphOptions",
            "DspVibeOptions",
        };

        internal static IEnumerable<Type> OptionsTypes()
        {
            foreach (Type type in typeof(DspToneBankOptions).Assembly.GetTypes())
            {
                bool isNamed = type.Name.StartsWith("Dsp", StringComparison.Ordinal) && type.Name.EndsWith(Suffix, StringComparison.Ordinal);
                if (type.IsPublic && type.IsValueType && isNamed)
                {
                    yield return type;
                }
            }
        }

        /// <summary>The structs that build the asset of one source or effect. The others are named above, so a misspelled name fails a test.</summary>
        internal static IEnumerable<Type> NodeOptionsTypes()
        {
            foreach (Type type in OptionsTypes())
            {
                if (!OtherOptionsTypes.Contains(type.Name))
                {
                    yield return type;
                }
            }
        }

        /// <summary>The source or effect that <paramref name="optionsType"/> sets up, such as <see cref="DspToneBank"/> for <see cref="DspToneBankOptions"/>.</summary>
        internal static object CreateNode(Type optionsType)
        {
            string name = optionsType.FullName;
            Type nodeType = optionsType.Assembly.GetType(name.Substring(0, name.Length - Suffix.Length));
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

        private static object Default(Type optionsType)
        {
            return optionsType.GetProperty("Default", BindingFlags.Static | BindingFlags.Public).GetValue(null);
        }

        private static MethodInfo WithMethod(PropertyInfo setting)
        {
            MethodInfo with = setting.DeclaringType.GetMethod("With" + setting.Name, new Type[] { setting.PropertyType });
            Assert.That(with != null, $"{setting.DeclaringType.Name}.With{setting.Name}({setting.PropertyType.Name}) is missing.");
            Assert.That(with.ReturnType, Is.EqualTo(setting.DeclaringType), with.Name);
            Assert.That(with.IsDefined(typeof(IsReadOnlyAttribute), false), Is.True, $"{with.Name} needs readonly.");
            if (setting.PropertyType == typeof(bool))
            {
                Assert.That(with.GetParameters()[0].DefaultValue, Is.EqualTo(true), $"{with.Name}() turns its option on.");
            }

            return with;
        }

        private static Func<TOptions, TOptions> Bind<TOptions, TValue>(MethodInfo with, TValue value)
            where TOptions : struct
        {
            With<TOptions, TValue> call = (With<TOptions, TValue>)Delegate.CreateDelegate(typeof(With<TOptions, TValue>), with);
            return options => call(ref options, value);
        }

        private static void AssertAllocatesNothing<TOptions>()
            where TOptions : struct, IEquatable<TOptions>
        {
            MethodInfo bind = typeof(DspOptionsTests).GetMethod(nameof(Bind), BindingFlags.Static | BindingFlags.NonPublic);
            List<Func<TOptions, TOptions>> steps = new();
            object expected = new TOptions();
            foreach (PropertyInfo setting in SettingValues.SettingsOf(typeof(TOptions)))
            {
                object[] values = SettingValues.For(setting.PropertyType);
                object value = values[values.Length - 1];
                setting.SetValue(expected, value);
                MethodInfo step = bind.MakeGenericMethod(typeof(TOptions), setting.PropertyType);
                steps.Add((Func<TOptions, TOptions>)step.Invoke(null, new object[] { WithMethod(setting), value }));
            }

            TOptions initialized = (TOptions)expected;
            AllocationCounter.AssertNoKeyAllocations(initialized, initialized.GetHashCode());
            int matches = 0;
            Action build = () =>
            {
                // Mono allocates for new() on a type parameter.
                TOptions options = default;
                foreach (Func<TOptions, TOptions> step in steps)
                {
                    options = step(options);
                }

                if (options.Equals(initialized))
                {
                    ++matches;
                }
            };
            build();

            AllocationCounter.AssertNoAllocations(build, 1_000, "Fluent " + typeof(TOptions).Name);
            Assert.That(matches, Is.EqualTo(1_001));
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

        [TestCaseSource(nameof(OptionsTypes))]
        public void EachWithMethodChangesItsOwnOptionInACopy(Type optionsType)
        {
            Assert.That(Default(optionsType), Is.EqualTo(Activator.CreateInstance(optionsType)));
            List<PropertyInfo> settings = SettingValues.SettingsOf(optionsType);
            object template = Default(optionsType);
            object untouched = Default(optionsType);
            foreach (PropertyInfo setting in settings)
            {
                MethodInfo with = WithMethod(setting);

                // A default that a caller sets equals one that nobody set.
                List<object> values = new(SettingValues.For(setting.PropertyType)) { setting.GetValue(untouched) };
                foreach (object value in values)
                {
                    string label = $"{setting.Name} = {value ?? "null"}";
                    object changed = with.Invoke(template, new object[] { value });
                    object initialized = Default(optionsType);
                    setting.SetValue(initialized, value);
                    foreach (PropertyInfo other in settings)
                    {
                        object expected = other == setting ? value : other.GetValue(untouched);
                        Assert.That(other.GetValue(changed), Is.EqualTo(expected), $"{other.Name} after {label}");
                    }

                    bool isDefault = Equals(value, setting.GetValue(untouched));
                    Assert.That(changed, Is.EqualTo(initialized), label);
                    Assert.That(changed.GetHashCode(), Is.EqualTo(initialized.GetHashCode()), label);
                    Assert.That(changed.Equals(untouched), Is.EqualTo(isDefault), label);
                    Assert.That(changed.GetHashCode() == untouched.GetHashCode(), Is.EqualTo(isDefault), label);
                    Assert.That(template, Is.EqualTo(untouched), label);
                }
            }
        }

        [TestCaseSource(nameof(OptionsTypes))]
        public void BuildingComparingAndHashingAllocateNothing(Type optionsType)
        {
            MethodInfo check = typeof(DspOptionsTests).GetMethod(nameof(AssertAllocatesNothing), BindingFlags.Static | BindingFlags.NonPublic);
            ((Action)Delegate.CreateDelegate(typeof(Action), check.MakeGenericMethod(optionsType)))();
        }
    }
}
