namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System;
    using System.Collections.Generic;
    using System.Reflection;
    using NUnit.Framework;
    using UnityEngine;

    /// <summary>Checks the asset that each DSP options struct builds. The structs come from <see cref="DspOptionsTests"/>, so a new one needs no entry here.</summary>
    [TestFixture]
    public sealed class DspAssetCreateTests
    {
        private static object CreateNode(ScriptableObject asset)
        {
            return asset is DspSourceAsset source ? source.CreateSource() : (object)((DspEffectAsset)asset).CreateEffect();
        }

        /// <summary>Finds the public factories of <paramref name="assetType"/>, and fails unless the options struct is the only way in.</summary>
        private static MethodInfo OnlyFactory(Type assetType, Type optionsType)
        {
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
            return factories[0];
        }

        [TestCaseSource(typeof(DspOptionsTests), nameof(DspOptionsTests.OptionsTypes))]
        public void EachOptionReachesTheAssetAndItsNodeWithinItsRange(Type optionsType)
        {
            using MadeObjects made = new();
            object defaults = DspOptionsTests.CreateNode(optionsType);
            Type assetType = optionsType.Assembly.GetType(defaults.GetType().FullName + "Asset");
            MethodInfo create = OnlyFactory(assetType, optionsType);
            List<PropertyInfo> settings = SettingValues.SettingsOf(defaults.GetType());
            foreach (PropertyInfo setting in settings)
            {
                int changes = 0;
                foreach (object value in SettingValues.For(setting.PropertyType))
                {
                    object expected = DspOptionsTests.CreateNode(optionsType);
                    setting.SetValue(expected, value);
                    if (!Equals(setting.GetValue(expected), setting.GetValue(defaults)))
                    {
                        ++changes;
                    }

                    object options = Activator.CreateInstance(optionsType);
                    optionsType.GetProperty(setting.Name).SetValue(options, value);
                    ScriptableObject asset = made.Track((ScriptableObject)create.Invoke(null, new object[] { options }));
                    object node = CreateNode(asset);
                    foreach (PropertyInfo other in settings)
                    {
                        string label = $"{other.Name} after {setting.Name} = {value}";
                        PropertyInfo stored = assetType.GetProperty(other.Name);
                        Assert.That(stored != null, $"{assetType.Name}.{other.Name} is missing.");
                        Assert.That(stored.GetValue(asset), Is.EqualTo(other.GetValue(expected)), $"The asset's {label}");
                        Assert.That(other.GetValue(node), Is.EqualTo(other.GetValue(expected)), $"The node's {label}");
                    }
                }

                Assert.That(changes, Is.GreaterThan(0), $"No test value changes {setting.Name}.");
            }
        }
    }
}
