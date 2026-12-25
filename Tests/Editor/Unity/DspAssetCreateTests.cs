namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System;
    using System.Collections;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Reflection;
    using NUnit.Framework;
    using UnityEngine;

    /// <summary>
    /// Checks the asset that each DSP options struct builds. <see cref="DspOptionsTests"/> finds the structs of sources and effects, so only a list or a pattern
    /// needs an entry here. A chain, a graph and a vibe keep each setting as it is.
    /// </summary>
    [TestFixture]
    public sealed class DspAssetCreateTests
    {
        /// <summary>The options that a node takes through a method, with a value and how to read it back from the node.</summary>
        private static readonly Dictionary<string, (object Value, Func<object, object> Read)> Lists = new(StringComparer.Ordinal)
        {
            { nameof(DspToneBankOptions.Tones), (new DspTone[] { new DspTone(2f, 0.5f) }, node => ((DspToneBank)node).CopyTones()) },
            { nameof(DspStepSequencerOptions.Pattern), (new DspStepPattern(0.333333343f, 0f, 1f), node => ((DspStepSequencer)node).CopyPattern()) },
        };

        /// <summary>Builds an asset through its only public factory. It fails when the asset has another one.</summary>
        internal static ScriptableObject Create(object options)
        {
            Type optionsType = options.GetType();
            Type assetType = AssetType(optionsType);
            List<MethodInfo> factories = new();
            foreach (MethodInfo method in assetType.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.DeclaredOnly))
            {
                if (method.ReturnType == assetType)
                {
                    factories.Add(method);
                }
            }

            Assert.That(factories, Has.Count.EqualTo(1), $"{assetType.Name} needs one public factory.");
            ParameterInfo[] parameters = factories[0].GetParameters();
            Assert.That(parameters, Has.Length.EqualTo(1), $"{assetType.Name}.{factories[0].Name} takes only options.");
            Assert.That(parameters[0].ParameterType, Is.EqualTo(optionsType.MakeByRefType()));
            return (ScriptableObject)factories[0].Invoke(null, new object[] { options });
        }

        private static object CreateNode(ScriptableObject asset)
        {
            return asset is DspSourceAsset source ? source.CreateSource() : (object)((DspEffectAsset)asset).CreateEffect();
        }

        private static Type AssetType(Type optionsType)
        {
            string name = optionsType.FullName;
            return optionsType.Assembly.GetType(name.Substring(0, name.Length - "Options".Length) + "Asset", true);
        }

        private static ScriptableObject Create(MadeObjects made, Type optionsType, PropertyInfo option, object value)
        {
            object options = Activator.CreateInstance(optionsType);
            option.SetValue(options, value);
            return made.Track(Create(options));
        }

        /// <summary>What a node keeps of <paramref name="value"/>, which can be out of its range.</summary>
        private static double Limited(Type optionsType, PropertyInfo setting, object value)
        {
            object node = DspOptionsTests.CreateNode(optionsType);
            setting.SetValue(node, value);
            return Convert.ToDouble(setting.GetValue(node), CultureInfo.InvariantCulture);
        }

        /// <summary>The saved field of an asset for a setting of its node, which a property of the asset may correct.</summary>
        private static FieldInfo FieldOf(Type assetType, string setting)
        {
            string name = "_" + char.ToLowerInvariant(setting[0]) + setting.Substring(1);
            FieldInfo field = assetType.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field != null, $"{assetType.Name}.{name} is missing.");
            return field;
        }

        /// <summary>Adds an unset and an unnamed enum value, which an asset must replace, although a document or a filter can hold one.</summary>
        private static List<object> ValuesFor(Type settingType)
        {
            List<object> values = new(SettingValues.For(settingType));
            if (settingType.IsEnum)
            {
                values.Add(Enum.ToObject(settingType, 0));
                values.Add(Enum.ToObject(settingType, 99));
            }

            return values;
        }

        /// <summary>Checks that <paramref name="asset"/> holds each of <paramref name="settings"/> as <paramref name="options"/> do, with an empty list for null.</summary>
        private static void AssertHolds(ScriptableObject asset, object options, List<PropertyInfo> settings, string label)
        {
            foreach (PropertyInfo setting in settings)
            {
                PropertyInfo stored = asset.GetType().GetProperty(setting.Name);
                Assert.That(stored != null, $"{asset.GetType().Name}.{setting.Name} is missing.");
                object expected = setting.GetValue(options);
                object actual = stored.GetValue(asset);
                if (setting.PropertyType == typeof(DspNodePath))
                {
                    expected = expected.ToString();
                }
                else if (expected == null && SettingValues.ItemOf(setting.PropertyType) != null)
                {
                    expected = Array.Empty<object>();
                }

                Assert.That(actual, Is.EqualTo(expected), $"{setting.Name} {label}");
            }
        }

        [TestCase(typeof(DspChainOptions))]
        [TestCase(typeof(DspGraphOptions))]
        [TestCase(typeof(DspVibeOptions))]
        public void AChainAGraphAndAVibeKeepEachOptionAsItIs(Type optionsType)
        {
            using MadeObjects made = new();
            List<PropertyInfo> settings = SettingValues.SettingsOf(optionsType);
            foreach (PropertyInfo setting in settings)
            {
                List<object> values = new(SettingValues.For(setting.PropertyType));
                if (typeof(ScriptableObject).IsAssignableFrom(setting.PropertyType))
                {
                    values.Add(made.Track(ScriptableObject.CreateInstance(setting.PropertyType)));
                }

                foreach (object value in values)
                {
                    object options = Activator.CreateInstance(optionsType);
                    setting.SetValue(options, value);
                    AssertHolds(made.Track(Create(options)), options, settings, $"after {setting.Name} = {value ?? "null"}");
                }
            }

            ScriptableObject menu = made.Track(ScriptableObject.CreateInstance(AssetType(optionsType)));
            foreach (PropertyInfo node in settings.FindAll(setting => setting.PropertyType == typeof(DspNodePath)))
            {
                // Unity saves the null of a new asset as empty text.
                Assert.That(string.IsNullOrEmpty((string)menu.GetType().GetProperty(node.Name).GetValue(menu)), Is.True, node.Name);
                settings.Remove(node);
            }

            AssertHolds(menu, Activator.CreateInstance(optionsType), settings, "from the create menu");
        }

        [Test]
        public void AChainTakesItsEffectsOneByOneOrAsAList()
        {
            using MadeObjects made = new();
            DspEffectAsset filter = made.Track(DspFilterAsset.Create(DspFilterOptions.Default));
            DspEffectAsset delay = made.Track(DspDelayAsset.Create(DspDelayOptions.Default));
            DspEffectAsset[] effects = { filter, delay };

            Assert.That(made.Track(DspChainAsset.Create(new(filter, delay))).Effects, Is.EqualTo(effects));
            Assert.That(made.Track(DspChainAsset.Create(new(effects))).Effects, Is.EqualTo(effects));
            Assert.That(made.Track(DspChainAsset.Create(new(new List<DspEffectAsset>(effects)))).Effects, Is.EqualTo(effects));
            Assert.That(made.Track(DspChainAsset.Create(new(null))).Effects, Is.Empty);
            Assert.That(made.Track(DspChainAsset.Create(new())).Effects, Is.Empty);
        }

        [TestCase(typeof(DspChainOptions), 1)]
        [TestCase(typeof(DspGraphOptions), 3)]
        [TestCase(typeof(DspVibeOptions), 2)]
        public void AChainAGraphAndAVibeCopyTheListsOfTheirOptions(Type optionsType, int lists)
        {
            using MadeObjects made = new();
            foreach (PropertyInfo setting in SettingValues.SettingsOf(optionsType))
            {
                Type itemType = SettingValues.ItemOf(setting.PropertyType);
                if (itemType == null)
                {
                    continue;
                }

                --lists;
                IList list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(itemType));
                list.Add(itemType.IsValueType ? Activator.CreateInstance(itemType) : null);
                ScriptableObject asset = Create(made, optionsType, setting, list);
                list.Clear();
                Assert.That(asset.GetType().GetProperty(setting.Name).GetValue(asset), Has.Count.EqualTo(1), setting.Name);
            }

            Assert.That(lists, Is.Zero);
        }

        [TestCaseSource(typeof(DspOptionsTests), nameof(DspOptionsTests.NodeOptionsTypes))]
        public void EachOptionReachesTheAssetAndItsNodeWithinItsRange(Type optionsType)
        {
            using MadeObjects made = new();
            object defaults = DspOptionsTests.CreateNode(optionsType);
            List<PropertyInfo> settings = SettingValues.SettingsOf(defaults.GetType());
            foreach (PropertyInfo setting in settings)
            {
                int changes = 0;
                foreach (object value in ValuesFor(setting.PropertyType))
                {
                    object expected = DspOptionsTests.CreateNode(optionsType);
                    setting.SetValue(expected, value);
                    if (!Equals(setting.GetValue(expected), setting.GetValue(defaults)))
                    {
                        ++changes;
                    }

                    ScriptableObject asset = Create(made, optionsType, optionsType.GetProperty(setting.Name), value);
                    object node = CreateNode(asset);
                    foreach (PropertyInfo other in settings)
                    {
                        string label = $"{other.Name} after {setting.Name} = {value}";
                        PropertyInfo stored = asset.GetType().GetProperty(other.Name);
                        Assert.That(stored != null, $"{asset.GetType().Name}.{other.Name} is missing.");
                        Assert.That(stored.GetValue(asset), Is.EqualTo(other.GetValue(expected)), $"The asset's {label}");
                        Assert.That(FieldOf(asset.GetType(), other.Name).GetValue(asset), Is.EqualTo(other.GetValue(expected)), $"The saved {label}");
                        Assert.That(other.GetValue(node), Is.EqualTo(other.GetValue(expected)), $"The node's {label}");
                    }
                }

                Assert.That(changes, Is.GreaterThan(0), $"No test value changes {setting.Name}.");
            }
        }

        [TestCaseSource(typeof(DspOptionsTests), nameof(DspOptionsTests.NodeOptionsTypes))]
        public void AnAssetFromTheCreateMenuHasTheDefaultsOfItsNode(Type optionsType)
        {
            using MadeObjects made = new();
            object defaults = DspOptionsTests.CreateNode(optionsType);
            ScriptableObject asset = made.Track(ScriptableObject.CreateInstance(AssetType(optionsType)));
            object node = CreateNode(asset);
            foreach (PropertyInfo setting in SettingValues.SettingsOf(defaults.GetType()))
            {
                // The node corrects an unset or out-of-range field, which the Inspector would still show.
                Assert.That(asset.GetType().GetProperty(setting.Name).GetValue(asset), Is.EqualTo(setting.GetValue(defaults)), $"The asset's {setting.Name}");
                Assert.That(setting.GetValue(node), Is.EqualTo(setting.GetValue(defaults)), $"The node's {setting.Name}");
            }

            foreach (PropertyInfo option in SettingValues.SettingsOf(optionsType))
            {
                if (Lists.TryGetValue(option.Name, out (object Value, Func<object, object> Read) list))
                {
                    Assert.That(list.Read(node), Is.EqualTo(list.Read(defaults)), option.Name);
                }
            }
        }

        [TestCaseSource(typeof(DspOptionsTests), nameof(DspOptionsTests.NodeOptionsTypes))]
        public void TheLimitsInTheInspectorAreTheLimitsOfTheNode(Type optionsType)
        {
            foreach (PropertyInfo setting in SettingValues.SettingsOf(DspOptionsTests.CreateNode(optionsType).GetType()))
            {
                bool isWhole = setting.PropertyType == typeof(int);
                if (!isWhole && setting.PropertyType != typeof(float))
                {
                    continue;
                }

                FieldInfo field = FieldOf(AssetType(optionsType), setting.Name);

                // A field with neither attribute shows no limit, so there is none to compare. Min shows that no highest value exists.
                UnityEngine.RangeAttribute range = field.GetCustomAttribute<UnityEngine.RangeAttribute>();
                MinAttribute minimum = field.GetCustomAttribute<MinAttribute>();
                if (range == null && minimum == null)
                {
                    continue;
                }

                double lowest = Limited(optionsType, setting, isWhole ? (object)int.MinValue : float.MinValue);
                Assert.That(lowest, Is.EqualTo((double)(range != null ? range.min : minimum.min)), $"The lowest {setting.Name}");

                double unlimited = isWhole ? (double)int.MaxValue : float.MaxValue;
                double highest = Limited(optionsType, setting, isWhole ? (object)int.MaxValue : float.MaxValue);
                Assert.That(highest, Is.EqualTo(range != null ? range.max : unlimited), $"The highest {setting.Name}");
            }
        }

        [TestCase(float.NaN, float.NaN, float.NaN)]
        [TestCase(1f, -5f, -100f)]
        [TestCase(30_000f, 100f, 100f)]
        public void ADamagedFilterAssetReportsTheSettingsThatPlay(float frequencyHz, float quality, float peakDecibels)
        {
            using MadeObjects made = new();
            DspFilterAsset asset = made.Track(DspFilterAsset.Create(new DspFilterOptions { Mode = DspFilterMode.Bell }));
            FieldOf(typeof(DspFilterAsset), nameof(DspFilterAsset.FrequencyHz)).SetValue(asset, frequencyHz);
            FieldOf(typeof(DspFilterAsset), nameof(DspFilterAsset.Quality)).SetValue(asset, quality);
            FieldOf(typeof(DspFilterAsset), nameof(DspFilterAsset.PeakDecibels)).SetValue(asset, peakDecibels);

            DspFilter filter = (DspFilter)asset.CreateEffect();
            Assert.That(asset.FrequencyHz, Is.EqualTo(filter.FrequencyHz));
            Assert.That(asset.Quality, Is.EqualTo(filter.Quality));
            Assert.That(asset.PeakDecibels, Is.EqualTo(filter.PeakDecibels));
            Assert.That(asset.Describe(), Is.EqualTo(made.Track(DspFilterAsset.From(filter)).Describe()));
        }

        [Test]
        public void EachOptionThatIsNoSettingOfTheNodeIsAListThatReachesIt()
        {
            using MadeObjects made = new();
            int lists = 0;
            foreach (Type optionsType in DspOptionsTests.NodeOptionsTypes())
            {
                Type nodeType = DspOptionsTests.CreateNode(optionsType).GetType();
                foreach (PropertyInfo option in SettingValues.SettingsOf(optionsType))
                {
                    if (nodeType.GetProperty(option.Name)?.GetSetMethod() != null)
                    {
                        continue;
                    }

                    ++lists;
                    string label = $"{optionsType.Name}.{option.Name}";
                    Assert.That(Lists.TryGetValue(option.Name, out (object Value, Func<object, object> Read) list), Is.True, $"{label} needs an entry in {nameof(Lists)}.");
                    ScriptableObject asset = Create(made, optionsType, option, list.Value);
                    object node = CreateNode(asset);
                    Assert.That(list.Read(node), Is.EqualTo(list.Value), label);

                    MethodInfo from = asset.GetType().GetMethod("From", BindingFlags.Static | BindingFlags.NonPublic);
                    ScriptableObject copy = made.Track((ScriptableObject)from.Invoke(null, new object[] { node }));
                    Assert.That(list.Read(CreateNode(copy)), Is.EqualTo(list.Value), $"{label} from a node");

                    object unset = option.GetValue(Activator.CreateInstance(optionsType));
                    object defaults = list.Read(CreateNode(Create(made, optionsType, option, unset)));
                    Assert.That(defaults, Is.EqualTo(list.Read(DspOptionsTests.CreateNode(optionsType))), $"The default {label}");
                }
            }

            Assert.That(lists, Is.EqualTo(Lists.Count));
        }
    }
}
