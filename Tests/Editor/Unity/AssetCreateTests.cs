namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System;
    using System.Collections;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Reflection;
    using NUnit.Framework;
    using UnityEngine;
    using Object = UnityEngine.Object;

    /// <summary>
    /// Checks the asset that each options struct builds. <see cref="DspOptionsTests"/> finds the structs of sources and effects, so only a list or a pattern
    /// needs an entry here. A chain, a graph and a vibe keep each setting as it is, and a duck and a library limit theirs as the Inspector does.
    /// </summary>
    [TestFixture]
    public sealed class AssetCreateTests
    {
        /// <summary>The options that are not a setting of their node, with a value and how to read it back from the node.</summary>
        private static readonly Dictionary<string, (object Value, Func<object, object> Read)> Lists = new(StringComparer.Ordinal)
        {
            { nameof(DspResonatorBankOptions.CustomRatios), (new float[] { 1f, 2.5f }, CustomRatiosOf) },
            { nameof(DspToneBankOptions.Tones), (new DspTone[] { new DspTone(2f, 0.5f) }, node => ((DspToneBank)node).CopyTones()) },
            { nameof(DspEnvelopeOptions.Output), (DspPortKind.Control, node => ((DspEnvelope)node).OutputKind) },
            { nameof(DspParticleOptions.Scale), (DspScale.MinorPentatonic, node => ((DspParticle)node).Scale) },
            { nameof(DspStepSequencerOptions.Pattern), (new DspStepPattern(0.333333343f, 0f, 1f), node => ((DspStepSequencer)node).CopyPattern()) },
        };

        /// <summary>What a duck or a library saves for a number that is not finite: a volume and cutoffs that change nothing, and a fade that takes no time.</summary>
        private static readonly Dictionary<string, float> NotFinite = new(StringComparer.Ordinal)
        {
            { nameof(MusicDuckOptions.VolumeScale), 1f },
            { nameof(MusicDuckOptions.LowPassCutoffHz), 22_000f },
            { nameof(MusicDuckOptions.HighPassCutoffHz), 10f },
            { nameof(MusicDuckOptions.ApplySeconds), 0f },
            { nameof(MusicDuckOptions.ReleaseSeconds), 0f },
            { nameof(MusicLibraryOptions.FadeInSeconds), 0f },
            { nameof(MusicLibraryOptions.FadeOutSeconds), 0f },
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

        /// <summary>Checks that <paramref name="value"/> changes only <paramref name="setting"/>, and that equality and the hash see it.</summary>
        internal static void AssertSetAndCompared(PropertyInfo setting, object value)
        {
            Type optionsType = setting.DeclaringType;
            object defaults = Activator.CreateInstance(optionsType);
            object initialized = Activator.CreateInstance(optionsType);
            setting.SetValue(initialized, value);
            object changed = optionsType.GetMethod("With" + setting.Name).Invoke(defaults, new object[] { value });
            foreach (PropertyInfo other in SettingValues.SettingsOf(optionsType))
            {
                object expected = other == setting ? value : other.GetValue(defaults);
                Assert.That(other.GetValue(changed), Is.EqualTo(expected), $"{optionsType.Name}.{other.Name} after {setting.Name}");
            }

            Assert.That(changed, Is.EqualTo(initialized), setting.Name);
            Assert.That(changed.GetHashCode(), Is.EqualTo(initialized.GetHashCode()), setting.Name);
            Assert.That(changed.Equals(defaults), Is.False, setting.Name);
            Assert.That(changed.GetHashCode(), Is.Not.EqualTo(defaults.GetHashCode()), setting.Name);
        }

        private static object CustomRatiosOf(object node)
        {
            return node is DspResonatorFilter effect ? effect.Modes.CopyCustomRatios() : ((DspResonatorBank)node).Modes.CopyCustomRatios();
        }

        private static object CreateNode(ScriptableObject asset)
        {
            return asset is DspSourceAsset source ? source.CreateSource() : (object)((DspEffectAsset)asset).CreateEffect();
        }

        private static Type AssetType(Type optionsType)
        {
            string name = optionsType.FullName;
            string asset = name.Substring(0, name.Length - OptionsTests.Suffix.Length);
            return optionsType.Assembly.GetType(asset + "Asset") ?? optionsType.Assembly.GetType(asset, true);
        }

        /// <summary>The options of each type that is neither an asset nor a node.</summary>
        private static IEnumerable<Type> OptionsOfPlainTypes()
        {
            foreach (Type optionsType in OptionsTests.OptionsTypes())
            {
                string name = optionsType.FullName.Substring(0, optionsType.FullName.Length - OptionsTests.Suffix.Length);
                Type built = optionsType.Assembly.GetType(name);
                if (built != null && !typeof(ScriptableObject).IsAssignableFrom(built) && optionsType.Assembly.GetType(name + "Asset") == null)
                {
                    yield return optionsType;
                }
            }
        }

        /// <summary>Options with every default. A duck must also say its holders.</summary>
        private static object Blank(Type optionsType)
        {
            return optionsType == typeof(MusicDuckOptions) ? new MusicDuckOptions(MusicDuckHolders.One) : Activator.CreateInstance(optionsType);
        }

        private static ScriptableObject Create(MadeObjects made, Type optionsType, PropertyInfo option, object value)
        {
            object options = Blank(optionsType);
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

        /// <summary>The value that a duck or a library saves for <paramref name="value"/>, from the limits in the Inspector.</summary>
        private static object SavedByADuckOrALibrary(FieldInfo field, PropertyInfo setting, object value)
        {
            UnityEngine.RangeAttribute range = field.GetCustomAttribute<UnityEngine.RangeAttribute>();
            MinAttribute minimum = field.GetCustomAttribute<MinAttribute>();
            switch (value)
            {
                case null when SettingValues.ItemOf(setting.PropertyType) != null:
                    return Array.Empty<object>();
                case int whole when minimum != null:
                    return Math.Max(whole, (int)minimum.min);
                case float number when float.IsNaN(number) || float.IsInfinity(number):
                    Assert.That(NotFinite.TryGetValue(setting.Name, out float saved), Is.True, $"{setting.Name} needs an entry in {nameof(NotFinite)}.");
                    return saved;
                case float number:
                    return range != null ? Mathf.Clamp(number, range.min, range.max) : Mathf.Max(number, minimum.min);
                default:
                    return value;
            }
        }

        /// <summary>A Unity object for a setting of <paramref name="type"/>, or null when it takes something else or a mixer group, which needs an asset file.</summary>
        private static Object MakeObject(MadeObjects made, Type type)
        {
            if (typeof(ScriptableObject).IsAssignableFrom(type))
            {
                return made.Track(ScriptableObject.CreateInstance(type));
            }

            if (type == typeof(AudioClip))
            {
                return made.Track(AudioClip.Create("clip", 1, 1, 8_000, stream: false));
            }

            return type == typeof(Transform) ? made.Track(new GameObject("target")).transform : null;
        }

        [Test]
        public void EachUnityObjectIsSetComparedAndHashedOnItsOwn()
        {
            using MadeObjects made = new();
            int objects = 0;
            foreach (Type optionsType in OptionsTests.OptionsTypes())
            {
                foreach (PropertyInfo setting in SettingValues.SettingsOf(optionsType))
                {
                    Object value = MakeObject(made, setting.PropertyType);
                    if (value != null)
                    {
                        ++objects;
                        AssertSetAndCompared(setting, value);
                    }
                }
            }

            // Three for a cue, three for a track, three for a play, the template of a vibe, the graph of a recipe and the clip of a take.
            Assert.That(objects, Is.EqualTo(12));
        }

        [Test]
        public void ATakeComparesItsRecipeByReference()
        {
            AssertSetAndCompared(typeof(SfxVariantOptions).GetProperty(nameof(SfxVariantOptions.Recipe)), new SfxRenderRecipe(new()));
            Assert.That(new SfxVariantOptions(new SfxRenderRecipe(new())).Equals(new(new SfxRenderRecipe(new()))), Is.False);
        }

        [Test]
        public void EachPartOfAPositionIsComparedAndHashed()
        {
            PropertyInfo position = typeof(SfxPlayOptions).GetProperty(nameof(SfxPlayOptions.Position));
            SfxPlayOptions origin = SfxPlayOptions.Default.WithPosition(new Vector3(0f, 0f, 0f));
            foreach (Vector3 place in new[] { new Vector3(1f, 0f, 0f), new Vector3(0f, 1f, 0f), new Vector3(0f, 0f, 1f) })
            {
                AssertSetAndCompared(position, place);
                SfxPlayOptions placed = SfxPlayOptions.Default.WithPosition(place);
                Assert.That(placed.Equals(origin), Is.False, place.ToString());
                Assert.That(placed.GetHashCode(), Is.Not.EqualTo(origin.GetHashCode()), place.ToString());
            }
        }

        [Test]
        public void OptionsThatNobodySetsKeepTheirDocumentedDefaults()
        {
            MusicDuckOptions duck = new();
            Assert.That((int)duck.Holders, Is.Zero, "a duck must say its holders");
            Assert.That(duck.VolumeScale, Is.EqualTo(0.5f));
            Assert.That(duck.LowPassCutoffHz, Is.EqualTo(22_000f));
            Assert.That(duck.HighPassCutoffHz, Is.EqualTo(10f));
            Assert.That(duck.ApplySeconds, Is.EqualTo(0.4f));
            Assert.That(duck.ApplyEase, Is.EqualTo(MusicEase.OutQuad));
            Assert.That(duck.ReleaseSeconds, Is.EqualTo(0.8f));
            Assert.That(duck.ReleaseEase, Is.EqualTo(MusicEase.InOutSine));

            MusicLibraryOptions music = new();
            Assert.That(music.FadeInSeconds, Is.EqualTo(1.5f));
            Assert.That(music.FadeInEase, Is.EqualTo(MusicEase.OutSine));
            Assert.That(music.FadeOutSeconds, Is.EqualTo(1.2f));
            Assert.That(music.FadeOutEase, Is.EqualTo(MusicEase.InOutSine));

            SfxLibraryOptions sounds = new();
            Assert.That(sounds.VoiceCount, Is.EqualTo(16));
            Assert.That(sounds.LoopingVoiceLimit, Is.EqualTo(6));
            Assert.That(sounds.DrawSeed, Is.Zero);

            SfxCueOptions cue = new();
            Assert.That(cue.Priority, Is.EqualTo(SfxPriority.Medium));
            Assert.That(cue.MinimumIntervalSeconds, Is.EqualTo(SfxCue.DefaultMinimumIntervalSeconds));
            Assert.That(cue.Volume, Is.EqualTo(1f));
            Assert.That(cue.FalloffStartUnits, Is.EqualTo(SfxCue.DefaultFalloffStartUnits));
            Assert.That(cue.FalloffEndUnits, Is.EqualTo(SfxCue.DefaultFalloffEndUnits));

            MusicTrackOptions track = new();
            Assert.That(track.Loop, Is.True);
            Assert.That(track.VolumeScale, Is.EqualTo(1f));
            Assert.That(track.ClipLoadType, Is.EqualTo(MusicClipLoadType.Auto));

            SfxPlayOptions play = new();
            Assert.That(play.VolumeScale, Is.EqualTo(1f));
            Assert.That(play.PitchScale, Is.EqualTo(1f));
            Assert.That(play.FadeInEase, Is.EqualTo(MusicEase.Linear));
            Assert.That(play.ChainMode, Is.EqualTo(SfxDspOverrideMode.UseCue));
            Assert.That(play.GraphMode, Is.EqualTo(SfxDspOverrideMode.UseCue));

            SfxRenderRecipeOptions recipe = new();
            Assert.That(recipe.Seed, Is.EqualTo(1UL));
            Assert.That(recipe.LengthSeconds, Is.EqualTo(0.5f));
        }

        [Test]
        public void ACueATrackATakeAndARecipeTakeTheirSoundInTheConstructor()
        {
            using MadeObjects made = new();
            SfxVariant[] takes = { new(new()) };
            Assert.That(new SfxCueOptions(takes).Variants, Is.SameAs(takes));

            AudioClip clip = made.Track(AudioClip.Create("clip", 1, 1, 8_000, stream: false));
            Assert.That(new MusicTrackOptions(clip).Clip == clip, Is.True);
            Assert.That(new SfxVariantOptions(clip), Is.EqualTo(new SfxVariantOptions { Clip = clip }));
            Assert.That(new SfxVariant(clip).Clip == clip, Is.True);

            DspGraphAsset graph = made.Track(DspGraphAsset.Create(new()));
            Assert.That(new SfxRenderRecipeOptions(graph), Is.EqualTo(new SfxRenderRecipeOptions { Graph = graph }));
            SfxRenderRecipe recipe = new(graph);
            Assert.That(recipe.Graph == graph, Is.True);
            Assert.That(new SfxVariantOptions(recipe), Is.EqualTo(new SfxVariantOptions { Recipe = recipe }));
            Assert.That(new SfxVariant(recipe).Recipe, Is.SameAs(recipe));
        }

        [Test]
        public void ARecipeAndATakeAreMadeOnlyFromTheirOptions()
        {
            List<Type> built = new();
            foreach (Type optionsType in OptionsOfPlainTypes())
            {
                Type type = AssetType(optionsType);
                built.Add(type);
                ConstructorInfo[] constructors = type.GetConstructors();
                Assert.That(constructors, Has.Length.EqualTo(1), $"{type.Name} needs one public constructor.");
                ParameterInfo[] parameters = constructors[0].GetParameters();
                Assert.That(parameters, Has.Length.EqualTo(1), $"new {type.Name}(…) takes only options.");
                Assert.That(parameters[0].ParameterType, Is.EqualTo(optionsType.MakeByRefType()));
                foreach (MethodInfo method in type.GetMethods(BindingFlags.Static | BindingFlags.Public))
                {
                    Assert.That(method.ReturnType, Is.Not.EqualTo(type), $"{type.Name}.{method.Name} repeats the constructor.");
                }
            }

            Assert.That(built, Is.EquivalentTo(new[] { typeof(SfxRenderRecipe), typeof(SfxVariant) }));
        }

        [TestCaseSource(nameof(OptionsOfPlainTypes))]
        public void ARecipeAndATakeKeepEachOptionAndLimitTheirAttenuation(Type optionsType)
        {
            using MadeObjects made = new();
            Type builtType = AssetType(optionsType);
            List<PropertyInfo> settings = SettingValues.SettingsOf(optionsType);
            foreach (PropertyInfo setting in settings)
            {
                List<object> values = new(SettingValues.For(setting.PropertyType)) { setting.GetValue(Activator.CreateInstance(optionsType)) };
                Object unityObject = MakeObject(made, setting.PropertyType);
                if (unityObject != null)
                {
                    values.Add(unityObject);
                }

                if (setting.PropertyType == typeof(SfxRenderRecipe))
                {
                    values.Add(new SfxRenderRecipe(new()));
                }

                foreach (object value in values)
                {
                    object options = Activator.CreateInstance(optionsType);
                    setting.SetValue(options, value);
                    object built = Activator.CreateInstance(builtType, options);
                    foreach (PropertyInfo other in settings)
                    {
                        object expected = other.GetValue(options);
                        if (string.Equals(other.Name, nameof(SfxVariantOptions.AttenuationDecibels), StringComparison.Ordinal))
                        {
                            float level = (float)expected;
                            expected = float.IsNaN(level) || float.IsInfinity(level) ? 0f : Mathf.Clamp(level, SfxVariation.MinimumLevelDecibels, 0f);
                            Assert.That(FieldOf(builtType, other.Name).GetValue(built), Is.EqualTo(expected), $"The saved {other.Name} after {setting.Name} = {value ?? "null"}");
                        }
                        else if (expected == null && other.PropertyType == typeof(string))
                        {
                            expected = string.Empty;
                        }
                        else if (expected == null && SettingValues.ItemOf(other.PropertyType) != null)
                        {
                            expected = Array.Empty<object>();
                        }

                        Assert.That(builtType.GetProperty(other.Name).GetValue(built), Is.EqualTo(expected), $"{other.Name} after {setting.Name} = {value ?? "null"}");
                    }
                }
            }
        }

        [TestCase(float.NaN, 0f)]
        [TestCase(float.NegativeInfinity, 0f)]
        [TestCase(6f, 0f)]
        [TestCase(-3f, -3f)]
        [TestCase(-200f, SfxVariation.MinimumLevelDecibels)]
        public void ADamagedAttenuationInASavedCueReadsAsItPlays(float saved, float plays)
        {
            SfxRenderRecipe recipe = new(new());
            FieldOf(typeof(SfxRenderRecipe), nameof(SfxRenderRecipe.AttenuationDecibels)).SetValue(recipe, saved);
            Assert.That(recipe.AttenuationDecibels, Is.EqualTo(plays));

            SfxVariant take = new(new());
            FieldOf(typeof(SfxVariant), nameof(SfxVariant.AttenuationDecibels)).SetValue(take, saved);
            Assert.That(take.AttenuationDecibels, Is.EqualTo(plays));
        }

        [Test]
        public void UnityMakesASavedRecipeThatIsNotEnabledWithTheDefaultLength()
        {
            SfxRenderRecipe recipe = (SfxRenderRecipe)Activator.CreateInstance(typeof(SfxRenderRecipe), nonPublic: true);
            Assert.That(recipe.IsEnabled, Is.False);
            Assert.That(recipe.HasValidFormat, Is.True);
            Assert.That(recipe.LengthSeconds, Is.EqualTo(SfxRenderRecipe.DefaultLengthSeconds));
            Assert.That(recipe.Knobs, Is.Empty);

            SfxVariant take = (SfxVariant)Activator.CreateInstance(typeof(SfxVariant), nonPublic: true);
            Assert.That(take.HasRecipe, Is.False);
            Assert.That(take.IsPlayable, Is.False);
        }

        [Test]
        public void ARecipeFromCodeIsEnabledAndCopiesItsKnobs()
        {
            List<SfxRenderKnob> knobs = new() { new SfxRenderKnob(new("tone", "gain"), 0.25f) };
            SfxRenderRecipe recipe = new(new() { Knobs = knobs });
            knobs.Clear();
            Assert.That(recipe.IsEnabled, Is.True);
            Assert.That(recipe.Knobs, Is.EqualTo(new[] { new SfxRenderKnob(new("tone", "gain"), 0.25f) }));
        }

        [Test]
        public void TheVariationsOfARecipeKeepItsOtherSettingsAndTakeTheOptions()
        {
            using MadeObjects made = new();
            SfxRenderRecipeOptions settings = new(made.Track(DspGraphAsset.Create(new())))
            {
                Seed = 9UL,
                LengthSeconds = 0.25f,
                SampleRate = 16_000,
                Channels = 2,
                AttenuationDecibels = -6f,
                Knobs = new[] { new SfxRenderKnob(new("tone", "gain"), 0.25f), new SfxRenderKnob(new("tone", "frequencyHz"), 100f) },
            };
            SfxRenderRecipe baseRecipe = new(settings);
            SfxVariantOptions options = new(new SfxRenderRecipe(new()))
            {
                Clip = made.Track(AudioClip.Create("clip", 1, 1, 8_000, stream: false)),
                StartTimeSeconds = 0.01f,
                AttenuationDecibels = -3f,
                Context = "wood",
            };
            SfxRenderKnobRange[] ranges = { new(new("tone", "frequencyHz"), 200f, 340f) };

            SfxVariant[] variations = SfxVariant.FromRecipeVariations(baseRecipe, 3, ranges, options);

            Assert.That(variations, Has.Length.EqualTo(3));
            HashSet<ulong> seeds = new() { settings.Seed };
            HashSet<float> pitches = new();
            foreach (SfxVariant variation in variations)
            {
                Assert.That(variation.Clip == null, Is.True, "a clip would play in place of each recipe");
                Assert.That(variation.StartTimeSeconds, Is.EqualTo(0.01f));
                Assert.That(variation.AttenuationDecibels, Is.EqualTo(-3f));
                Assert.That(variation.Context, Is.EqualTo("wood"));

                SfxRenderRecipe recipe = variation.Recipe;
                Assert.That(recipe.Graph == settings.Graph, Is.True);
                Assert.That(recipe.LengthSeconds, Is.EqualTo(0.25f));
                Assert.That(recipe.SampleRate, Is.EqualTo(16_000));
                Assert.That(recipe.Channels, Is.EqualTo(2));
                Assert.That(recipe.AttenuationDecibels, Is.EqualTo(-6f));
                Assert.That(seeds.Add(recipe.Seed), Is.True, "each take has its own seed");
                Assert.That(recipe.Knobs, Has.Count.EqualTo(2));
                Assert.That(recipe.Knobs[0], Is.EqualTo(new SfxRenderKnob(new("tone", "gain"), 0.25f)));
                Assert.That(recipe.Knobs[1].ParameterKey, Is.EqualTo("frequencyHz"));
                Assert.That(recipe.Knobs[1].Value, Is.InRange(200f, 340f));
                Assert.That(pitches.Add(recipe.Knobs[1].Value), Is.True, "each take has its own pitch");
            }

            Assert.That(SfxVariant.FromRecipeVariations(baseRecipe, 0, ranges, options), Is.Empty);
            Assert.That(SfxVariant.FromRecipeVariations(baseRecipe, -1, ranges, options), Is.Empty);
            Assert.That(SfxVariant.FromRecipeVariations(null, 3, ranges, options), Is.Empty);
        }

        [TestCase(typeof(MusicDuckOptions))]
        [TestCase(typeof(MusicLibraryOptions))]
        [TestCase(typeof(SfxLibraryOptions))]
        public void ADuckAndALibrarySaveEachOptionWithinItsRange(Type optionsType)
        {
            using MadeObjects made = new();
            Type assetType = AssetType(optionsType);
            object defaults = Blank(optionsType);
            ScriptableObject menu = made.Track(ScriptableObject.CreateInstance(assetType));
            List<PropertyInfo> settings = SettingValues.SettingsOf(optionsType);
            foreach (PropertyInfo setting in settings)
            {
                foreach (object value in SettingValues.For(setting.PropertyType))
                {
                    ScriptableObject asset = Create(made, optionsType, setting, value);
                    foreach (PropertyInfo other in settings)
                    {
                        FieldInfo field = FieldOf(assetType, other.Name);
                        object expected = SavedByADuckOrALibrary(field, other, other == setting ? value : other.GetValue(defaults));
                        Assert.That(field.GetValue(asset), Is.EqualTo(expected), $"{other.Name} after {setting.Name} = {value ?? "null"}");
                    }
                }

                object unset = SavedByADuckOrALibrary(FieldOf(assetType, setting.Name), setting, setting.GetValue(defaults));
                Assert.That(FieldOf(assetType, setting.Name).GetValue(menu), Is.EqualTo(unset), $"{setting.Name} from the create menu");
            }
        }

        [TestCase(0)]
        [TestCase(-1)]
        [TestCase(3)]
        public void ADuckMustSayItsHolders(int holders)
        {
            Assert.Throws<ArgumentException>(() => MusicDuck.Create(new((MusicDuckHolders)holders) { VolumeScale = 0.3f }));
        }

        [Test]
        public void ADuckSavesTheAttenuationThatPlays()
        {
            using MadeObjects made = new();
            MusicDuck duck = made.Track(
                MusicDuck.Create(
                    new(MusicDuckHolders.Many)
                    {
                        VolumeScale = 0.3f,
                        LowPassCutoffHz = 400f,
                        HighPassCutoffHz = 2_000f,
                    }
                )
            );

            Assert.That(duck.Holders, Is.EqualTo(MusicDuckHolders.Many));
            Assert.That(duck.Attenuation.volumeScale, Is.EqualTo(0.3f));
            Assert.That(duck.Attenuation.lowPassCutoffHz, Is.EqualTo(400f));
            Assert.That(FieldOf(typeof(MusicDuck), nameof(MusicDuckOptions.HighPassCutoffHz)).GetValue(duck), Is.EqualTo(400f), "crossed filters would cut everything");
        }

        [Test]
        public void ALibraryTakesItsSoundsOneByOneOrAsAList()
        {
            using MadeObjects made = new();
            SfxCue blip = made.Track(SfxCue.Create(SfxCueOptions.Default));
            SfxCue hum = made.Track(SfxCue.Create(SfxCueOptions.Default));
            SfxCue[] cues = { blip, hum };
            Assert.That(made.Track(SfxLibrary.Create(new(blip, hum))).Cues, Is.EqualTo(cues));
            Assert.That(made.Track(SfxLibrary.Create(new(cues))).Cues, Is.EqualTo(cues));
            Assert.That(made.Track(SfxLibrary.Create(new(new List<SfxCue>(cues)))).Cues, Is.EqualTo(cues));
            Assert.That(made.Track(SfxLibrary.Create(new(null))).Cues, Is.Empty);
            Assert.That(made.Track(SfxLibrary.Create(new((SfxCue)null))).Cues, Is.EqualTo(new SfxCue[] { null }), "an empty slot");
            Assert.That(new SfxLibraryOptions(blip).VoiceCount, Is.EqualTo(SfxLibraryOptions.Default.VoiceCount));

            MusicTrack town = made.Track(MusicTrack.Create(MusicTrackOptions.Default));
            MusicTrack cave = made.Track(MusicTrack.Create(MusicTrackOptions.Default));
            MusicTrack[] tracks = { town, cave };
            Assert.That(made.Track(MusicLibrary.Create(new(town, cave))).Tracks, Is.EqualTo(tracks));
            Assert.That(made.Track(MusicLibrary.Create(new(tracks))).Tracks, Is.EqualTo(tracks));
            Assert.That(made.Track(MusicLibrary.Create(new(new List<MusicTrack>(tracks)))).Tracks, Is.EqualTo(tracks));
            Assert.That(made.Track(MusicLibrary.Create(new(null))).Tracks, Is.Empty);
            Assert.That(new MusicLibraryOptions(town).FadeInSeconds, Is.EqualTo(MusicLibraryOptions.Default.FadeInSeconds));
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
        [TestCase(typeof(MusicLibraryOptions), 1)]
        [TestCase(typeof(SfxLibraryOptions), 1)]
        public void AnAssetCopiesTheListsOfItsOptions(Type optionsType, int lists)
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

        [TestCase("", "")]
        [TestCase(" on 0 4 7.5", "", 7.5f, 0f, 4f)]
        [TestCase(" on 0 NaN", "Note 2 of 2, NaN, is not a finite number.", 0f, float.NaN)]
        public void AParticleAssetNamesItsNotesAndWhatIsWrongWithThem(string described, string problem, params float[] notes)
        {
            using MadeObjects made = new();
            DspParticleAsset asset = made.Track(DspParticleAsset.Create(new DspParticleOptions { Scale = new DspScale(notes) }));
            Assert.That(asset.Describe(), Is.EqualTo($"particle 1000 Hz ±12 st{described}, 12 Hz, Q 12"));
            Assert.That(asset.Problem, Is.EqualTo(problem));
        }

        [TestCase(new float[0], "metal", true)]
        [TestCase(new float[] { 1f, 2.5f }, "custom", true)]
        [TestCase(new float[] { 1f, 0f }, "invalid custom", false)]
        public void AResonatorSaysWhichRatiosItHas(float[] ratios, string described, bool plays)
        {
            using MadeObjects made = new();
            DspResonatorBankAsset bank = made.Track(DspResonatorBankAsset.Create(new DspResonatorBankOptions { CustomRatios = ratios }));
            DspResonatorFilterAsset effect = made.Track(DspResonatorFilterAsset.Create(new DspResonatorFilterOptions { CustomRatios = ratios }));
            Assert.That(bank.CustomRatios, Is.EqualTo(ratios).And.Not.SameAs(ratios));
            Assert.That(effect.CustomRatios, Is.EqualTo(ratios).And.Not.SameAs(ratios));
            Assert.That(bank.Describe(), Is.EqualTo($"{described} 8 modes, 220 Hz, T60 0.6 s"));
            Assert.That(effect.Describe(), Does.StartWith($"{described} 8 modes, 220 Hz, T60 0.6 s, mix"));

            // An effect with ratios that cannot play uses its ratio set.
            float[] expected = plays ? ratios : Array.Empty<float>();
            Assert.That(((DspResonatorFilter)effect.CreateEffect()).Modes.CopyCustomRatios(), Is.EqualTo(expected));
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

            Assert.That(lists, Is.EqualTo(Lists.Count + 1), "Both resonators have custom ratios.");
        }
    }
}
