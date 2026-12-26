namespace WallstopStudios.DxAudio.Tests
{
    using System;
    using System.Collections.Generic;
    using System.Reflection;
    using NUnit.Framework;
    using WallstopStudios.DxAudio.Tests.Editor;

    [TestFixture]
    public sealed class DspNodePropertyTests
    {
        /// <summary>Public methods that act on a playing node or change a parameter by its key, so a document does not hold them.</summary>
        private static readonly HashSet<string> Actions = new(StringComparer.Ordinal)
        {
            nameof(DspSource.SetSeed),
            nameof(DspSource.TrySetParameter),
            nameof(DspAdEnvelope.SetGate),
        };

        /// <summary>The settings that take a list through a method, with the JSON properties each call gives. A new method needs an entry here.</summary>
        private static readonly Dictionary<string, (string Document, Func<object, bool> Apply)> ListSettings = new(StringComparer.Ordinal)
        {
            {
                nameof(DspToneBank.TrySetTones),
                ("{\"tones\": [{\"ratio\": 1, \"amplitude\": 0.5}, {\"ratio\": 1.5, \"amplitude\": 0.25}]}", node =>
                    ((DspToneBank)node).TrySetTones(new DspTone[] { new DspTone(1f, 0.5f), new DspTone(1.5f, 0.25f) }, 2)
                )
            },
            {
                nameof(DspResonatorBank.TrySetCustomRatios),
                ("{\"customRatios\": [1, 1.5, 2.25, 3, 4, 5.5, 7, 9]}", node =>
                    node is DspResonatorFilter effect
                        ? effect.TrySetCustomRatios(new float[] { 1f, 1.5f, 2.25f, 3f, 4f, 5.5f, 7f, 9f })
                        : ((DspResonatorBank)node).TrySetCustomRatios(new float[] { 1f, 1.5f, 2.25f, 3f, 4f, 5.5f, 7f, 9f })
                )
            },
            {
                nameof(DspPick.TrySetChoices),
                ("{\"weights\": [1, 2, 0.5], \"values\": [9, 8, 7]}", node => ((DspPick)node).TrySetChoices(new float[] { 1f, 2f, 0.5f }, 3, new float[] { 9f, 8f, 7f }))
            },
            {
                nameof(DspQuantizer.TrySetScale),
                ("{\"scale\": [0, 2, 4]}", node => node is DspParticle particle ? particle.TrySetScale(new(0f, 2f, 4f)) : ((DspQuantizer)node).TrySetScale(new(0f, 2f, 4f)))
            },
            { nameof(DspStepSequencer.TrySetPattern), ("{\"steps\": [1, 0, 0.5]}", node => ((DspStepSequencer)node).TrySetPattern("1 0 0.5")) },
            { nameof(DspStepSequencer.TrySetSteps), ("{\"steps\": [0, 0.5, 1]}", node => ((DspStepSequencer)node).TrySetSteps(new float[] { 0f, 0.5f, 1f }, 3)) },
        };

        private static IEnumerable<string> NodeTypeIds()
        {
            foreach (DspNodeDescriptor descriptor in DspNodeRegistry.All)
            {
                if (!descriptor.IsStructural)
                {
                    yield return descriptor.TypeId;
                }
            }
        }

        private static IEnumerable<TestCaseData> RefusedPropertyCases()
        {
            const string filterModes = "Property \"mode\" must be a named DspFilterMode value (LowPass, HighPass, BandPass, Notch, Peak, Bell)";
            const string numbers = "must be an array of finite numbers";
            const string scale = "Property \"scale\" must contain 1 to 24 finite numbers of semitones above";
            const string octaves = "which repeat in every octave";
            (string Name, string TypeId, string Properties, string Reason)[] cases =
            {
                (
                    "AMisspelledKey",
                    "effect.reverb",
                    "{\"wetlevel\": 1}",
                    "Unknown property \"wetlevel\" for \"effect.reverb\", which takes \"decaySeconds\", \"highDecayRatio\", \"crossoverHz\", \"wetLevel\"."
                ),
                ("TextForANumber", "source.dust", "{\"gain\": \"1\"}", "Property \"gain\" must be a finite number."),
                ("TextForAnOldNumber", "effect.limiter", "{\"ceiling\": \"1\"}", "Property \"ceiling\" must be a finite number."),
                ("AFractionForAnInteger", "source.clock", "{\"division\": 1.5}", "Property \"division\" must be an integer."),
                ("ANumberForABoolean", "source.dust", "{\"bipolar\": 1}", "Property \"bipolar\" must be a boolean."),
                ("ANumberForAName", "effect.filter", "{\"mode\": 3}", filterModes + "."),
                ("ANumberInTextForAName", "effect.filter", "{\"mode\": \"3\"}", filterModes + ", not \"3\"."),
                ("TheUnsetName", "effect.filter", "{\"mode\": \"unknown\"}", filterModes + ", not \"unknown\"."),
                ("ANumberInTextWithSpaces", "effect.filter", "{\"mode\": \" 3 \"}", filterModes + ", not \" 3 \"."),
                ("TwoNames", "effect.filter", "{\"mode\": \"Peak, Bell\"}", filterModes + ", not \"Peak, Bell\"."),
                ("ANumberForAList", "source.quantizer", "{\"scale\": 1}", $"Property \"scale\" {numbers}."),
                ("TextInAList", "source.quantizer", "{\"scale\": [0, \"a\"]}", $"Property \"scale\" {numbers}, and \"scale[1]\" is not one."),
                ("AnEmptyScale", "source.particle", "{\"scale\": []}", $"{scale} \"baseFrequencyHz\", {octaves}; leave it out for any pitch."),
                ("AnEmptyScaleOfAQuantizer", "source.quantizer", "{\"scale\": []}", $"{scale} \"baseSemitones\", {octaves}."),
                (
                    "ANoteTooMany",
                    "source.particle",
                    "{\"scale\": [0,0,0,0,0, 0,0,0,0,0, 0,0,0,0,0, 0,0,0,0,0, 0,0,0,0,0]}",
                    $"{scale} \"baseFrequencyHz\", {octaves}; leave it out for any pitch."
                ),
                ("AnEmptyList", "source.step-sequencer", "{\"steps\": []}", "Property \"steps\" must contain 1 to 16 finite values from 0 to 1."),
                (
                    "ARatioOfZero",
                    "source.resonator-bank",
                    "{\"customRatios\": [1, 0]}",
                    "Property \"customRatios\" must contain 1 to 16 ratios above 0 that stay finite when the node extends the list to 16."
                ),
                (
                    "ARatioTooLargeToExtend",
                    "source.resonator-bank",
                    "{\"customRatios\": [1e38]}",
                    "Property \"customRatios\" must contain 1 to 16 ratios above 0 that stay finite when the node extends the list to 16."
                ),
                (
                    "MoreValuesThanWeights",
                    "source.pick",
                    "{\"values\": [1, 2], \"weights\": [1]}",
                    "Property \"values\" must contain 1 to 32 finite values and must match \"weights\" in length if both are present."
                ),
            };
            foreach ((string name, string typeId, string properties, string reason) in cases)
            {
                yield return new TestCaseData(typeId, properties, reason).SetName("Refuses" + name);
            }
        }

        private static DspNodeDescriptor Find(string typeId)
        {
            Assert.That(DspNodeRegistry.TryGetByTypeId(typeId, out DspNodeDescriptor descriptor), Is.True);
            return descriptor;
        }

        private static DspJsonValue Export(DspNodeDescriptor descriptor, object node)
        {
            DspJsonValue properties = DspJsonValue.Object();
            descriptor.ExportProperties(node, properties);
            return properties;
        }

        private static object Import(DspNodeDescriptor descriptor, DspJsonValue properties)
        {
            object node = descriptor.CreateNode();
            List<DspGraphJsonError> errors = new();
            descriptor.ImportProperties(node, properties, "node", errors);
            Assert.That(errors, Is.Empty);
            return node;
        }

        /// <summary>Finds each public method that sets something, and the JSON properties it must have.</summary>
        private static List<(DspJsonValue Properties, Func<object, bool> Apply)> ListSettingsOf(DspNodeDescriptor descriptor)
        {
            List<(DspJsonValue Properties, Func<object, bool> Apply)> settings = new();
            foreach (MethodInfo method in descriptor.RuntimeType.GetMethods(BindingFlags.Instance | BindingFlags.Public))
            {
                bool isSetter = method.Name.StartsWith("Set", StringComparison.Ordinal) || method.Name.StartsWith("TrySet", StringComparison.Ordinal);
                if (!isSetter || Actions.Contains(method.Name))
                {
                    continue;
                }

                Assert.That(
                    ListSettings.TryGetValue(method.Name, out (string Document, Func<object, bool> Apply) list),
                    Is.True,
                    $"{method.Name} needs a JSON property and an entry in {nameof(ListSettings)}."
                );
                Assert.That(DspJsonValue.TryParse(list.Document, out DspJsonValue properties, out _), Is.True);
                settings.Add((properties, list.Apply));
            }

            return settings;
        }

        [TestCaseSource(nameof(NodeTypeIds))]
        public void EveryPublicSettingHasItsOwnJsonProperty(string typeId)
        {
            DspNodeDescriptor descriptor = Find(typeId);
            HashSet<string> declared = new(StringComparer.Ordinal);
            foreach (DspJsonProperty property in descriptor.Properties)
            {
                // An older document has this key. It names no setting now, and an export never writes it.
                if (property.Write != null)
                {
                    Assert.That(declared.Add(property.Key), Is.True, $"\"{property.Key}\" is declared twice.");
                }
            }

            HashSet<string> settings = new(StringComparer.Ordinal);
            foreach (PropertyInfo setting in SettingValues.SettingsOf(descriptor.RuntimeType))
            {
                settings.Add(char.ToLowerInvariant(setting.Name[0]) + setting.Name.Substring(1));
            }

            foreach ((DspJsonValue properties, _) in ListSettingsOf(descriptor))
            {
                foreach (KeyValuePair<string, DspJsonValue> property in properties.ObjectEntries)
                {
                    settings.Add(property.Key);
                }
            }

            Assert.That(declared, Is.EquivalentTo(settings));
            Assert.That(descriptor.RuntimeType.GetFields(BindingFlags.Instance | BindingFlags.Public), Is.Empty, "Make a setting a property.");
        }

        [TestCaseSource(nameof(NodeTypeIds))]
        public void ChangingASettingChangesOnlyItsOwnJsonPropertyAndSurvivesARoundTrip(string typeId)
        {
            DspNodeDescriptor descriptor = Find(typeId);
            DspJsonValue defaults = Export(descriptor, descriptor.CreateNode());
            foreach (PropertyInfo setting in SettingValues.SettingsOf(descriptor.RuntimeType))
            {
                int changes = 0;
                foreach (object value in SettingValues.For(setting.PropertyType))
                {
                    object node = descriptor.CreateNode();
                    object initial = setting.GetValue(node);
                    setting.SetValue(node, value);
                    object changed = setting.GetValue(node);
                    if (Equals(changed, initial))
                    {
                        continue;
                    }

                    ++changes;
                    DspJsonValue exported = Export(descriptor, node);
                    foreach (KeyValuePair<string, DspJsonValue> property in exported.ObjectEntries)
                    {
                        bool isOwn = string.Equals(property.Key, setting.Name, StringComparison.OrdinalIgnoreCase);
                        bool isDefault =
                            defaults.TryGetProperty(property.Key, out DspJsonValue initialValue)
                            && string.Equals(initialValue.ToFormattedJson(), property.Value.ToFormattedJson(), StringComparison.Ordinal);
                        Assert.That(isDefault, Is.EqualTo(!isOwn), $"\"{property.Key}\" after {setting.Name} = {changed}");
                    }

                    Assert.That(setting.GetValue(Import(descriptor, exported)), Is.EqualTo(changed), setting.Name);
                }

                Assert.That(changes, Is.GreaterThan(0), $"No test value changes {setting.Name}.");
            }
        }

        [Test]
        public void EachListIsWrittenAsItWasSet()
        {
            int lists = 0;
            foreach (string typeId in NodeTypeIds())
            {
                DspNodeDescriptor descriptor = Find(typeId);
                foreach ((DspJsonValue properties, Func<object, bool> apply) in ListSettingsOf(descriptor))
                {
                    ++lists;
                    object node = descriptor.CreateNode();
                    Assert.That(apply(node), Is.True, typeId);
                    DspJsonValue exported = Export(descriptor, node);
                    foreach (KeyValuePair<string, DspJsonValue> property in properties.ObjectEntries)
                    {
                        Assert.That(exported.TryGetProperty(property.Key, out DspJsonValue list), Is.True, property.Key);
                        Assert.That(list.ToFormattedJson(), Is.EqualTo(property.Value.ToFormattedJson()), property.Key);
                    }
                }
            }

            // The particle and the quantizer both take a scale, and the two resonators both take ratios.
            Assert.That(lists, Is.EqualTo(ListSettings.Count + 2));
        }

        [TestCaseSource(nameof(NodeTypeIds))]
        public void ADocumentGivesTheSameNodeWhateverTheOrderOfItsProperties(string typeId)
        {
            DspNodeDescriptor descriptor = Find(typeId);
            object node = descriptor.CreateNode();
            foreach (PropertyInfo setting in SettingValues.SettingsOf(descriptor.RuntimeType))
            {
                foreach (object value in SettingValues.For(setting.PropertyType))
                {
                    setting.SetValue(node, value);
                }
            }

            foreach ((_, Func<object, bool> apply) in ListSettingsOf(descriptor))
            {
                Assert.That(apply(node), Is.True);
            }

            DspJsonValue exported = Export(descriptor, node);
            DspJsonValue reversed = DspJsonValue.Object();
            for (int index = exported.ObjectEntries.Count - 1; 0 <= index; --index)
            {
                reversed.Set(exported.ObjectEntries[index].Key, exported.ObjectEntries[index].Value);
            }

            string expected = exported.ToFormattedJson();
            Assert.That(expected, Is.Not.EqualTo(Export(descriptor, descriptor.CreateNode()).ToFormattedJson()));
            Assert.That(Export(descriptor, Import(descriptor, exported)).ToFormattedJson(), Is.EqualTo(expected));
            Assert.That(Export(descriptor, Import(descriptor, reversed)).ToFormattedJson(), Is.EqualTo(expected));
        }

        [Test]
        public void EveryListedChoiceIsAcceptedInAnyLetterCaseAndWithSpacesAroundIt()
        {
            int choices = 0;
            foreach (string typeId in NodeTypeIds())
            {
                DspNodeDescriptor descriptor = Find(typeId);
                foreach (DspJsonProperty property in descriptor.Properties)
                {
                    if (!property.Schema.TryGetProperty("values", out DspJsonValue names))
                    {
                        continue;
                    }

                    foreach (DspJsonValue name in names.ArrayItems)
                    {
                        string choice = name.StringValue;
                        ++choices;
                        DspJsonValue document = DspJsonValue.Object();
                        document.Set(property.Key, DspJsonValue.FromString($" {choice.ToUpperInvariant()} "));
                        Assert.That(Export(descriptor, Import(descriptor, document)).TryGetProperty(property.Key, out DspJsonValue exported), Is.True);
                        Assert.That(exported.StringValue, Is.EqualTo(choice));
                    }
                }
            }

            Assert.That(choices, Is.GreaterThan(0));
        }

        [TestCaseSource(nameof(RefusedPropertyCases))]
        public void ARefusedPropertySaysWhatItMustBe(string typeId, string properties, string expectedReason)
        {
            DspNodeDescriptor descriptor = Find(typeId);
            Assert.That(DspJsonValue.TryParse(properties, out DspJsonValue document, out _), Is.True);
            List<DspGraphJsonError> errors = new();

            descriptor.ImportProperties(descriptor.CreateNode(), document, "node", errors);
            Assert.That(errors, Is.EqualTo(new DspGraphJsonError[] { new DspGraphJsonError("node", expectedReason) }));
        }

        [TestCase("{\"ceiling\": 0.5}", -6.0206f, TestName = "AnOldDocumentHoldsTheCeilingAsAGain")]
        [TestCase("{\"ceiling\": 1}", 0f, TestName = "AnOldCeilingAtFullScaleIsZeroDecibels")]
        [TestCase("{\"ceiling\": 0.0001}", -48f, TestName = "AnOldCeilingUnderTheRangeMovesToTheLowest")]
        [TestCase("{\"ceiling\": 0.5, \"ceilingDecibels\": -3}", -3f, TestName = "TheNewCeilingWinsOverTheOldOne")]
        [TestCase("{\"ceilingDecibels\": -3, \"ceiling\": 0.5}", -3f, TestName = "TheNewCeilingWinsInAnyOrder")]
        public void ALimiterStillReadsTheCeilingOfAnOldDocument(string properties, float expectedDecibels)
        {
            DspNodeDescriptor descriptor = Find("effect.limiter");
            Assert.That(DspJsonValue.TryParse(properties, out DspJsonValue document, out _), Is.True);

            DspLimiter limiter = (DspLimiter)Import(descriptor, document);
            Assert.That(limiter.CeilingDecibels, Is.EqualTo(expectedDecibels).Within(0.0001f));
            Assert.That(Export(descriptor, limiter).TryGetProperty("ceiling", out _), Is.False);
        }

        [Test]
        public void EveryCeilingInTenthsOfADecibelSurvivesADocument()
        {
            DspNodeDescriptor descriptor = Find("effect.limiter");
            for (int tenths = -480; tenths <= 0; ++tenths)
            {
                DspLimiter limiter = new() { CeilingDecibels = tenths / 10f };
                Assert.That(DspJsonValue.TryParse(Export(descriptor, limiter).ToFormattedJson(), out DspJsonValue document, out _), Is.True);
                Assert.That(((DspLimiter)Import(descriptor, document)).CeilingDecibels, Is.EqualTo(tenths / 10f));
            }
        }

        [Test]
        public void PickValuesWithNoWeightsAreEquallyLikely()
        {
            DspNodeDescriptor descriptor = Find("source.pick");
            Assert.That(DspJsonValue.TryParse("{\"values\": [5, 7]}", out DspJsonValue document, out _), Is.True);

            DspPick pick = (DspPick)Import(descriptor, document);
            Assert.That(pick.ChoiceCount, Is.EqualTo(2));
            Assert.That(pick.GetChoiceValue(1), Is.EqualTo(7f));
            Assert.That(pick.GetChoiceWeight(0), Is.EqualTo(1f));
            Assert.That(pick.GetChoiceWeight(1), Is.EqualTo(1f));
        }

        [Test]
        public void EveryRefusedPropertyIsReported()
        {
            DspNodeDescriptor descriptor = Find("source.dust");
            Assert.That(DspJsonValue.TryParse("{\"loud\": 1, \"gain\": \"1\", \"densityHz\": 5, \"bipolar\": 1}", out DspJsonValue document, out _), Is.True);
            List<DspGraphJsonError> errors = new();

            descriptor.ImportProperties(descriptor.CreateNode(), document, "node", errors);
            Assert.That(errors.Count, Is.EqualTo(3));
        }

        [Test]
        public void AModeWithNoNameIsWrittenAsTextThatImportRefuses()
        {
            DspNodeDescriptor descriptor = Find("effect.filter");
            DspJsonValue exported = Export(descriptor, new DspFilter { Mode = (DspFilterMode)99 });
            List<DspGraphJsonError> errors = new();

            descriptor.ImportProperties(descriptor.CreateNode(), exported, "node", errors);
            Assert.That(errors[0].Reason, Does.EndWith("not \"99\"."));
        }
    }
}
