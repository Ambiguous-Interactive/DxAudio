namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System;
    using System.Collections.Generic;
    using System.Reflection;
    using System.Runtime.CompilerServices;
    using NUnit.Framework;

    /// <summary>Holds every public options struct to one contract. It finds them by name, so a new one needs no entry here.</summary>
    [TestFixture]
    public sealed class OptionsTests
    {
        internal const string Suffix = "Options";

        /// <summary>A <c>With*</c> method without a bound struct, so that a call does not box it.</summary>
        private delegate TOptions With<TOptions, TValue>(ref TOptions options, TValue value);

        /// <summary>The same for a <c>With*</c> method that takes its value with <c>in</c>.</summary>
        private delegate TOptions WithIn<TOptions, TValue>(ref TOptions options, in TValue value);

        internal static IEnumerable<Type> OptionsTypes()
        {
            foreach (Type type in typeof(DspToneBankOptions).Assembly.GetTypes())
            {
                if (type.IsPublic && type.IsValueType && type.Name.EndsWith(Suffix, StringComparison.Ordinal))
                {
                    yield return type;
                }
            }
        }

        private static object Default(Type optionsType)
        {
            return optionsType.GetProperty("Default", BindingFlags.Static | BindingFlags.Public).GetValue(null);
        }

        private static MethodInfo WithMethod(PropertyInfo setting)
        {
            string name = "With" + setting.Name;
            Type options = setting.DeclaringType;
            MethodInfo with = options.GetMethod(name, new Type[] { setting.PropertyType }) ?? options.GetMethod(name, new Type[] { setting.PropertyType.MakeByRefType() });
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
            if (with.GetParameters()[0].ParameterType.IsByRef)
            {
                WithIn<TOptions, TValue> callIn = (WithIn<TOptions, TValue>)Delegate.CreateDelegate(typeof(WithIn<TOptions, TValue>), with);
                return options => callIn(ref options, in value);
            }

            With<TOptions, TValue> call = (With<TOptions, TValue>)Delegate.CreateDelegate(typeof(With<TOptions, TValue>), with);
            return options => call(ref options, value);
        }

        private static void AssertAllocatesNothing<TOptions>()
            where TOptions : struct, IEquatable<TOptions>
        {
            MethodInfo bind = typeof(OptionsTests).GetMethod(nameof(Bind), BindingFlags.Static | BindingFlags.NonPublic);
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
                Dictionary<object, object> valueOf = new();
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

                    // Two values that differ make two options that differ, also when neither value is the default.
                    foreach (KeyValuePair<object, object> earlier in valueOf)
                    {
                        bool isSame = Equals(value, earlier.Value);
                        Assert.That(changed.Equals(earlier.Key), Is.EqualTo(isSame), $"{label} against {earlier.Value ?? "null"}");
                        Assert.That(changed.GetHashCode() == earlier.Key.GetHashCode(), Is.EqualTo(isSame), $"{label} hash against {earlier.Value ?? "null"}");
                    }

                    valueOf[changed] = value;
                }
            }
        }

        [TestCaseSource(nameof(OptionsTypes))]
        public void BuildingComparingAndHashingAllocateNothing(Type optionsType)
        {
            MethodInfo check = typeof(OptionsTests).GetMethod(nameof(AssertAllocatesNothing), BindingFlags.Static | BindingFlags.NonPublic);
            ((Action)Delegate.CreateDelegate(typeof(Action), check.MakeGenericMethod(optionsType)))();
        }
    }
}
