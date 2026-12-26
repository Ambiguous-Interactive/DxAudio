namespace WallstopStudios.DxAudio.Tests
{
    using System;
    using System.Collections.Generic;
    using System.Reflection;
    using NUnit.Framework;
    using WallstopStudios.DxAudio.Tests.Editor;

    /// <summary>Reads the specification as a tool does, from its text, and compares it with what the nodes and the import do.</summary>
    [TestFixture]
    public sealed class DspSpecificationTests
    {
        private const string ModuleId = "voice-id";

        /// <summary>The units that the name of a setting ends in.</summary>
        private static readonly Dictionary<string, string> KeyUnits = new(StringComparer.Ordinal)
        {
            { "Hz", "Hz" },
            { "Hertz", "Hz" },
            { "Seconds", "s" },
            { "Decibels", "dB" },
            { "Semitones", "st" },
            { "Bpm", "BPM" },
            { "Frames", "frames" },
        };

        private static DspJsonValue _specification;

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

        /// <summary>A list is set through a method, so it is every setting that is not a public property.</summary>
        private static IEnumerable<TestCaseData> ListCases()
        {
            foreach (string typeId in NodeTypeIds())
            {
                DspNodeDescriptor descriptor = Find(typeId);
                HashSet<string> settings = new(StringComparer.OrdinalIgnoreCase);
                foreach (PropertyInfo setting in SettingValues.SettingsOf(descriptor.RuntimeType))
                {
                    settings.Add(setting.Name);
                }

                foreach (DspJsonProperty property in descriptor.Properties)
                {
                    if (property.Write != null && !settings.Contains(property.Key))
                    {
                        yield return new TestCaseData(typeId, property.Key);
                    }
                }
            }
        }

        private static DspNodeDescriptor Find(string typeId)
        {
            Assert.That(DspNodeRegistry.TryGetByTypeId(typeId, out DspNodeDescriptor descriptor), Is.True);
            return descriptor;
        }

        private static DspJsonValue Parse(string text)
        {
            Assert.That(DspJsonValue.TryParse(text, out DspJsonValue value, out string error), Is.True, error);
            return value;
        }

        private static DspJsonValue Get(DspJsonValue value, string key)
        {
            Assert.That(value.TryGetProperty(key, out DspJsonValue found), Is.True, $"No \"{key}\" in {value.ToFormattedJson()}");
            return found;
        }

        /// <summary>The text under <paramref name="key"/>, or null when there is none.</summary>
        private static string Text(DspJsonValue value, string key)
        {
            return value.TryGetProperty(key, out DspJsonValue found) ? found.StringValue : null;
        }

        private static float Number(DspJsonValue value, string key)
        {
            Assert.That(Get(value, key).TryGetSingle(out float number), Is.True, key);
            return number;
        }

        /// <summary>The specification, which the tests only read.</summary>
        private static DspJsonValue Specification()
        {
            return _specification ??= Parse(DspNodeRegistry.GenerateSpecificationJson());
        }

        private static List<DspJsonValue> EntriesOf(string typeId)
        {
            return Get(NodeOf(typeId), "properties").ArrayItems;
        }

        private static DspJsonValue NodeOf(string typeId)
        {
            return FindIn("nodes", node => string.Equals(Text(node, "type"), typeId, StringComparison.Ordinal));
        }

        /// <summary>The keys that the specification lists for an object of a document.</summary>
        private static List<DspJsonValue> KeysOf(string objectName)
        {
            return Get(FindIn("objects", item => string.Equals(Text(item, "name"), objectName, StringComparison.Ordinal)), "properties").ArrayItems;
        }

        private static DspJsonValue FindIn(string list, Predicate<DspJsonValue> matches)
        {
            DspJsonValue found = Get(Specification(), list).ArrayItems.Find(matches);
            Assert.That(found != null, Is.True, $"The specification has no such item in \"{list}\".");
            return found;
        }

        private static DspJsonValue ListOf(params DspJsonValue[] items)
        {
            return DspJsonValue.Array(new List<DspJsonValue>(items));
        }

        /// <summary>Makes an object of a document. A key that is not chosen gets the default from the specification.</summary>
        private static DspJsonValue Make(string objectName, params (string Key, DspJsonValue Value)[] chosen)
        {
            DspJsonValue made = DspJsonValue.Object();
            foreach (DspJsonValue entry in KeysOf(objectName))
            {
                string key = Text(entry, "key");
                DspJsonValue value = Array.Find(chosen, choice => string.Equals(choice.Key, key, StringComparison.Ordinal)).Value;
                if (value == null && !entry.TryGetProperty("default", out value))
                {
                    Assert.That(entry.TryGetProperty("values", out DspJsonValue values) && values.ArrayItems.Count == 1, Is.True, $"\"{objectName}\" needs a \"{key}\".");
                    value = values.ArrayItems[0];
                }

                made.Set(key, value);
            }

            foreach ((string key, _) in chosen)
            {
                Assert.That(made.TryGetProperty(key, out _), Is.True, $"\"{objectName}\" lists no \"{key}\".");
            }

            return made;
        }

        /// <summary>Makes a node or an effect of <paramref name="typeId"/> with each setting at its default.</summary>
        private static DspJsonValue MakeOfType(string typeId, params (string Key, DspJsonValue Value)[] chosen)
        {
            DspJsonValue settings = DspJsonValue.Object();
            foreach (DspJsonValue entry in EntriesOf(typeId))
            {
                if (entry.TryGetProperty("default", out DspJsonValue value))
                {
                    settings.Set(Text(entry, "key"), value);
                }
            }

            List<(string Key, DspJsonValue Value)> all = new(chosen) { ("type", DspJsonValue.FromString(typeId)), ("properties", settings) };
            return Make(Text(NodeOf(typeId), "object"), all.ToArray());
        }

        private static DspJsonValue MakeKnob(string name, string nodePath, string keyPrefix, DspJsonValue parameter)
        {
            return Make(
                "exposed knob",
                ("name", DspJsonValue.FromString(name)),
                ("nodePath", DspJsonValue.FromString(nodePath)),
                ("parameterKey", DspJsonValue.FromString(keyPrefix + Text(parameter, "key"))),
                ("defaultValue", Get(parameter, "default")),
                ("minimumValue", Get(parameter, "min")),
                ("maximumValue", Get(parameter, "max"))
            );
        }

        private static DspJsonValue MakeAudioEdge(string from, string to)
        {
            return Make("audio edge", ("from", DspJsonValue.FromString(from)), ("to", DspJsonValue.FromString(to)));
        }

        /// <summary>
        /// Makes a graph with every kind of object, and with <paramref name="typeId"/> as its sound, its control source or its
        /// first effect. The control edge and the knob move the second effect.
        /// </summary>
        private static (DspJsonValue Document, DspJsonValue Module) MakeDocuments(string typeId)
        {
            bool Fits(DspJsonValue node, string objectName, string outputKind)
            {
                return string.Equals(Text(node, "object"), objectName, StringComparison.Ordinal)
                    && string.Equals(Text(node, "outputKind"), outputKind, StringComparison.Ordinal)
                    && 0 < Get(node, "parameters").ArrayItems.Count;
            }

            bool IsEffect(DspJsonValue node)
            {
                return string.Equals(Text(node, "object"), "effect", StringComparison.Ordinal);
            }

            DspJsonValue tested = NodeOf(typeId);
            DspJsonValue sound = Fits(tested, "source", "audio") ? tested : FindIn("nodes", node => Fits(node, "source", "audio"));
            DspJsonValue control = Fits(tested, "source", "control") ? tested : FindIn("nodes", node => Fits(node, "source", "control"));
            DspJsonValue effect = Fits(tested, "effect", "audio") ? tested : FindIn("nodes", node => Fits(node, "effect", "audio"));
            DspJsonValue soundParameter = Get(sound, "parameters").ArrayItems[0];
            DspJsonValue effectParameter = Get(effect, "parameters").ArrayItems[0];
            DspJsonValue first = IsEffect(tested) ? tested : FindIn("nodes", node => IsEffect(node) && Get(node, "parameters").ArrayItems.Count == 0);
            DspJsonValue module = Make(
                "document",
                ("name", DspJsonValue.FromString("Voice")),
                ("outputNode", DspJsonValue.FromString("sound")),
                ("nodes", ListOf(MakeOfType(Text(sound, "type"), ("name", DspJsonValue.FromString("sound"))))),
                ("edges", ListOf()),
                ("exposedKnobs", ListOf(MakeKnob("first", "sound", string.Empty, soundParameter)))
            );
            DspJsonValue document = Make(
                "document",
                ("name", DspJsonValue.FromString("Complete")),
                ("outputNode", DspJsonValue.FromString("out")),
                ("loopLength", Make("loop length", ("loopSeconds", DspJsonValue.FromFloat(4f)))),
                (
                    "nodes",
                    ListOf(
                        MakeOfType(Text(sound, "type"), ("name", DspJsonValue.FromString("sound"))),
                        MakeOfType(Text(control, "type"), ("name", DspJsonValue.FromString("control"))),
                        Make(
                            "module",
                            ("name", DspJsonValue.FromString("voice")),
                            ("type", DspJsonValue.FromString("module")),
                            ("module", DspJsonValue.FromString(ModuleId)),
                            ("moduleName", DspJsonValue.FromString("Voice")),
                            ("knobValues", ListOf(Make("knob value", ("knob", DspJsonValue.FromString("first")), ("value", Get(soundParameter, "max")))))
                        ),
                        Make(
                            "chain",
                            ("name", DspJsonValue.FromString("effects")),
                            ("type", DspJsonValue.FromString("chain")),
                            ("effects", ListOf(MakeOfType(Text(first, "type")), MakeOfType(Text(effect, "type"))))
                        ),
                        Make("junction", ("name", DspJsonValue.FromString("out")), ("type", DspJsonValue.FromString("junction")))
                    )
                ),
                (
                    "edges",
                    ListOf(
                        MakeAudioEdge("sound", "effects"),
                        MakeAudioEdge("voice", "effects"),
                        MakeAudioEdge("effects", "out"),
                        Make(
                            "control edge",
                            ("from", DspJsonValue.FromString("control")),
                            ("to", DspJsonValue.FromString("effects")),
                            ("parameterKey", Get(effectParameter, "key")),
                            ("attenuator", DspJsonValue.FromFloat(0.5f)),
                            ("offset", Get(effectParameter, "default")),
                            ("targetEffectIndex", DspJsonValue.FromInt(1))
                        )
                    )
                ),
                ("exposedKnobs", ListOf(MakeKnob("wet", "effects", "1.", effectParameter))),
                (
                    "parameters",
                    ListOf(
                        Make("parameter", ("nodePath", DspJsonValue.FromString("voice/sound")), ("parameterKey", Get(soundParameter, "key")), ("value", Get(soundParameter, "min")))
                    )
                )
            );
            return (document, module);
        }

        /// <summary>Lists <paramref name="value"/> and each object in it, with the name that the specification gives it. Settings are not objects of a document.</summary>
        private static List<(string Name, DspJsonValue Value)> ObjectsIn(DspJsonValue value, string name)
        {
            List<(string Name, DspJsonValue Value)> found = new() { (name, value) };
            foreach (DspJsonValue entry in KeysOf(name))
            {
                if (!entry.TryGetProperty("objects", out DspJsonValue names))
                {
                    continue;
                }

                DspJsonValue held = Get(value, Text(entry, "key"));
                foreach (DspJsonValue item in held.IsArray ? held.ArrayItems : new List<DspJsonValue> { held })
                {
                    string kind = item.TryGetProperty("type", out DspJsonValue type) ? Text(NodeOf(type.StringValue), "object") : names.ArrayItems[0].StringValue;
                    kind = item.TryGetProperty("kind", out DspJsonValue edge) ? $"{edge.StringValue} edge" : kind;
                    Assert.That(names.ArrayItems.Exists(allowed => string.Equals(allowed.StringValue, kind, StringComparison.Ordinal)), Is.True, kind);
                    found.AddRange(ObjectsIn(item, kind));
                }
            }

            return found;
        }

        private static bool TryImport(DspJsonValue document, DspJsonValue module, out DspModuleDefinition definition, out IReadOnlyList<DspGraphJsonError> errors)
        {
            Assert.That(
                DspGraphJson.TryImport(module.ToFormattedJson(), out DspModuleDefinition voice, out IReadOnlyList<DspGraphJsonError> problems),
                Is.True,
                string.Join(" ", problems)
            );
            return DspGraphJson.TryImport(document.ToFormattedJson(), out definition, out errors, id => string.Equals(id, ModuleId, StringComparison.Ordinal) ? voice : null);
        }

        private static DspJsonValue Export(DspModuleDefinition definition)
        {
            Assert.That(DspGraphJson.TryExport(definition, out string json, out _, _ => (ModuleId, "Voice")), Is.True);
            return Parse(json);
        }

        /// <summary>An export of the graph that the document gives, which must load.</summary>
        private static string ResultOf(DspJsonValue document, DspJsonValue module, string message)
        {
            Assert.That(
                TryImport(document, module, out DspModuleDefinition definition, out IReadOnlyList<DspGraphJsonError> errors),
                Is.True,
                $"{message}: {string.Join(" ", errors)}"
            );
            return Export(definition).ToFormattedJson();
        }

        private static string RefusalOf(DspJsonValue document, DspJsonValue module, string message)
        {
            Assert.That(TryImport(document, module, out _, out IReadOnlyList<DspGraphJsonError> errors), Is.False, message);
            return string.Join("\n", errors);
        }

        /// <summary>A value that is not of the JSON type in <paramref name="entry"/>.</summary>
        private static DspJsonValue OfAnotherType(DspJsonValue entry)
        {
            switch (Text(entry, "type"))
            {
                case "string":
                    return DspJsonValue.FromInt(3);
                case "integer":
                    return DspJsonValue.FromFloat(0.5f);
                case "number":
                    return DspJsonValue.FromString("1");
                case "array":
                    return DspJsonValue.Object();
                default:
                    return DspJsonValue.Array();
            }
        }

        /// <summary>Checks that <paramref name="document"/> has every value in <paramref name="exported"/>.</summary>
        private static void AssertHolds(DspJsonValue document, DspJsonValue exported, string place)
        {
            if (exported.IsObject)
            {
                foreach (KeyValuePair<string, DspJsonValue> entry in exported.ObjectEntries)
                {
                    Assert.That(document.TryGetProperty(entry.Key, out DspJsonValue value), Is.True, $"{place}.{entry.Key}");
                    AssertHolds(value, entry.Value, $"{place}.{entry.Key}");
                }

                return;
            }

            if (exported.IsArray)
            {
                Assert.That(document.ArrayItems.Count, Is.EqualTo(exported.ArrayItems.Count), place);
                for (int index = 0; index < exported.ArrayItems.Count; ++index)
                {
                    AssertHolds(document.ArrayItems[index], exported.ArrayItems[index], $"{place}[{index}]");
                }

                return;
            }

            Assert.That(document.ToFormattedJson(), Is.EqualTo(exported.ToFormattedJson()), place);
        }

        private static DspJsonValue EntryOf(string typeId, string key)
        {
            foreach (DspJsonValue entry in EntriesOf(typeId))
            {
                if (string.Equals(Text(entry, "key"), key, StringComparison.Ordinal))
                {
                    return entry;
                }
            }

            throw new ArgumentException($"\"{typeId}\" has no \"{key}\".", nameof(key));
        }

        /// <summary>Imports a graph with one node of this type and returns the settings that an export of that graph gives.</summary>
        private static DspJsonValue RoundTrip(string typeId, DspJsonValue properties)
        {
            Assert.That(TryRoundTrip(typeId, properties, out DspJsonValue exported, out string reason), Is.True, reason);
            return exported;
        }

        private static bool TryRoundTrip(string typeId, DspJsonValue properties, out DspJsonValue exported, out string reason)
        {
            bool isEffect = Find(typeId).IsEffect;
            string item = $"{{\"type\": \"{typeId}\", \"properties\": {properties.ToFormattedJson()}";
            string node = isEffect ? $"{{\"name\": \"node\", \"type\": \"chain\", \"effects\": [{item}}}]}}" : $"{item}, \"name\": \"node\"}}";
            string inputNode = isEffect ? "node" : string.Empty;
            string document = $"{{\"format\": \"dxaudio-graph\", \"version\": 1, \"inputNode\": \"{inputNode}\", \"outputNode\": \"node\", \"nodes\": [{node}], \"edges\": []}}";
            if (!DspGraphJson.TryImport(document, out DspModuleDefinition definition, out IReadOnlyList<DspGraphJsonError> errors))
            {
                exported = null;
                reason = errors[0].Reason;
                return false;
            }

            Assert.That(DspGraphJson.TryExport(definition, out string json, out _), Is.True);
            DspJsonValue written = Get(Parse(json), "nodes").ArrayItems[0];
            exported = Get(isEffect ? Get(written, "effects").ArrayItems[0] : written, "properties");
            reason = null;
            return true;
        }

        private static DspJsonValue Only(string key, DspJsonValue value)
        {
            DspJsonValue properties = DspJsonValue.Object();
            properties.Set(key, value);
            return properties;
        }

        /// <summary>Every whole number of a small range. For another range, evenly spaced numbers and common small ones, because a range can end at the largest float.</summary>
        private static List<double> NumbersIn(double lowest, double highest, bool isWhole)
        {
            Assert.That(lowest, Is.LessThan(highest));
            const int steps = 17;
            int count = isWhole && highest - lowest <= 100d ? (int)(highest - lowest) : steps;
            List<double> numbers = new();
            for (int index = 0; index <= count; ++index)
            {
                double part = (double)index / count;
                double number = (lowest * (1d - part)) + (highest * part);
                numbers.Add(isWhole ? Math.Round(number) : number);
            }

            foreach (double size in new double[] { 0.0007d, 0.03d, 0.7d, 3d, 41d, 997d })
            {
                foreach (double number in new double[] { size, -size })
                {
                    bool isPossible = !isWhole || number.Equals(Math.Round(number));
                    if (isPossible && lowest <= number && number <= highest)
                    {
                        numbers.Add(number);
                    }
                }
            }

            return numbers;
        }

        private static object Keep(DspNodeDescriptor descriptor, PropertyInfo setting, object value)
        {
            object node = descriptor.CreateNode();
            setting.SetValue(node, value);
            return setting.GetValue(node);
        }

        private static bool TryGetParameter(object node, string key, out float value)
        {
            return node is DspSource source ? source.TryGetParameter(key, out value) : ((DspEffect)node).TryGetParameter(key, out value);
        }

        [TestCaseSource(nameof(NodeTypeIds))]
        public void EveryKeyThatADocumentAcceptsIsListedOnceInTheOrderOfAnExport(string typeId)
        {
            List<string> expected = new();
            foreach (DspJsonProperty property in Find(typeId).Properties)
            {
                expected.Add(property.Write == null ? $"{property.Key} deprecated" : property.Key);
            }

            List<string> listed = new();
            foreach (DspJsonValue entry in EntriesOf(typeId))
            {
                listed.Add(entry.TryGetProperty("deprecated", out DspJsonValue deprecated) && deprecated.BoolValue ? $"{Text(entry, "key")} deprecated" : Text(entry, "key"));
            }

            Assert.That(listed, Is.EqualTo(expected));
            Assert.That(listed, Is.Not.Empty);
        }

        [TestCaseSource(nameof(NodeTypeIds))]
        public void EverySettingHasTheTypeTheRangeAndTheDefaultOfItsNode(string typeId)
        {
            DspNodeDescriptor descriptor = Find(typeId);
            object initial = descriptor.CreateNode();
            foreach (PropertyInfo setting in SettingValues.SettingsOf(descriptor.RuntimeType))
            {
                string key = char.ToLowerInvariant(setting.Name[0]) + setting.Name.Substring(1);
                DspJsonValue entry = EntryOf(typeId, key);
                object value = setting.GetValue(initial);
                bool isWhole = setting.PropertyType == typeof(int);
                if (isWhole || setting.PropertyType == typeof(float))
                {
                    Assert.That(Text(entry, "type"), Is.EqualTo(isWhole ? "integer" : "number"), key);
                    Assert.That(Number(entry, "min"), Is.EqualTo(Convert.ToSingle(Keep(descriptor, setting, isWhole ? int.MinValue : (object)float.MinValue))), key);
                    Assert.That(Number(entry, "max"), Is.EqualTo(Convert.ToSingle(Keep(descriptor, setting, isWhole ? int.MaxValue : (object)float.MaxValue))), key);
                    Assert.That(Number(entry, "default"), Is.EqualTo(Convert.ToSingle(value)), key);
                    Assert.That(entry.TryGetProperty("values", out _), Is.False, key);
                    continue;
                }

                Assert.That(entry.TryGetProperty("min", out _) || entry.TryGetProperty("max", out _) || entry.TryGetProperty("unit", out _), Is.False, key);
                if (setting.PropertyType == typeof(bool))
                {
                    Assert.That(Text(entry, "type"), Is.EqualTo("boolean"), key);
                    Assert.That(Get(entry, "default").BoolValue, Is.EqualTo(value), key);
                    continue;
                }

                Assert.That(setting.PropertyType.IsEnum, Is.True, $"{key} needs a check here.");
                List<string> names = new();
                foreach (DspJsonValue name in Get(entry, "values").ArrayItems)
                {
                    names.Add(name.StringValue);
                }

                // The first member is the unset one, which no document can hold.
                List<string> expected = new(Enum.GetNames(setting.PropertyType));
                expected.RemoveAt(0);
                Assert.That(Text(entry, "type"), Is.EqualTo("string"), key);
                Assert.That(names, Is.EqualTo(expected), key);
                Assert.That(Text(entry, "default"), Is.EqualTo(value.ToString()), key);
            }
        }

        [Test]
        public void AWholeNumberCanHaveARangeBelowZero()
        {
            // No node has such a setting yet, so this declares one on an array.
            DspJsonProperty[] declared = null;
            new DspNodeBuilder<int[]>(properties =>
            {
                declared = properties;
                return null;
            }).Int("turns", node => node[0], (node, value) => node[0] = Math.Max(-5, Math.Min(value, 3))).Build();

            DspJsonValue entry = declared[0].Describe(new int[] { 2 });
            Assert.That(Number(entry, "min"), Is.EqualTo(-5f));
            Assert.That(Number(entry, "max"), Is.EqualTo(3f));
            Assert.That(Number(entry, "default"), Is.EqualTo(2f));
        }

        [Test]
        public void AScaleThatChangesDuringAnExportIsWrittenWhole()
        {
            // Another thread can set the scale of a node. This one changes each time that it is read.
            DspScale[] scales = { new(0f, 4f, 7f), new(2f, 5f, 9f) };
            DspJsonProperty[] declared = null;
            new DspNodeBuilder<int[]>(properties =>
            {
                declared = properties;
                return null;
            }).Scale(reads => scales[reads[0]++ % 2], (_, _) => true, "root").Build();

            int[] node = { 0 };
            foreach (DspScale expected in scales)
            {
                List<float> notes = new();
                foreach (DspJsonValue note in declared[0].Write(node).ArrayItems)
                {
                    Assert.That(note.TryGetSingle(out float number), Is.True);
                    notes.Add(number);
                }

                Assert.That(notes, Is.EqualTo(expected.CopyNotes()));
            }
        }

        [TestCaseSource(nameof(NodeTypeIds))]
        public void ADocumentOfTheDefaultsImportsAsANewNode(string typeId)
        {
            DspJsonValue defaults = DspJsonValue.Object();
            foreach (DspJsonValue entry in EntriesOf(typeId))
            {
                if (entry.TryGetProperty("default", out DspJsonValue value))
                {
                    defaults.Set(Text(entry, "key"), value);
                }
            }

            string expected = RoundTrip(typeId, DspJsonValue.Object()).ToFormattedJson();
            Assert.That(defaults.ObjectEntries, Is.Not.Empty);
            Assert.That(defaults.ToFormattedJson(), Is.EqualTo(expected));
            Assert.That(RoundTrip(typeId, defaults).ToFormattedJson(), Is.EqualTo(expected));
        }

        [TestCaseSource(nameof(NodeTypeIds))]
        public void ADocumentKeepsEachNumberInItsRange(string typeId)
        {
            foreach (DspJsonValue entry in EntriesOf(typeId))
            {
                if (!entry.TryGetProperty("min", out DspJsonValue minimum))
                {
                    continue;
                }

                string key = Text(entry, "key");
                bool isWhole = string.Equals(Text(entry, "type"), "integer", StringComparison.Ordinal);
                foreach (double number in NumbersIn(minimum.NumberValue, Get(entry, "max").NumberValue, isWhole))
                {
                    DspJsonValue value = isWhole ? DspJsonValue.FromInt((int)number) : DspJsonValue.FromFloat((float)number);
                    Assert.That(value.TryGetSingle(out float expected), Is.True, key);

                    // A clock keeps only a power of two, and the description of this entry says so.
                    bool isDivision = string.Equals(typeId, "source.clock", StringComparison.Ordinal) && string.Equals(key, "division", StringComparison.Ordinal);
                    expected = isDivision ? DspClock.SnapDivision((int)number) : expected;
                    Assert.That(Number(RoundTrip(typeId, Only(key, value)), key), Is.EqualTo(expected), $"{key} of {number}");
                }
            }
        }

        [TestCaseSource(nameof(ListCases))]
        public void AListTakesOneItemToAsManyAsItsEntrySays(string typeId, string key)
        {
            DspJsonValue entry = EntryOf(typeId, key);
            Assert.That(Text(entry, "type"), Is.EqualTo("array"));
            Assert.That(entry.TryGetProperty("unit", out _), Is.False);
            bool isNumber = string.Equals(Text(entry, "items"), "number", StringComparison.Ordinal);
            Assert.That(isNumber || string.Equals(Text(entry, "items"), "object", StringComparison.Ordinal), Is.True);
            DspJsonValue item = isNumber ? DspJsonValue.FromFloat(0.5f) : Get(entry, "default").ArrayItems[0];
            Assert.That(Get(entry, "minItems").TryGetInt32(out int minimum), Is.True);
            Assert.That(Get(entry, "maxItems").TryGetInt32(out int maximum), Is.True);
            Assert.That(minimum, Is.EqualTo(1));
            Assert.That(maximum, Is.GreaterThan(1));
            foreach (int count in new int[] { minimum - 1, minimum, maximum, maximum + 1 })
            {
                DspJsonValue list = DspJsonValue.Array();
                for (int index = 0; index < count; ++index)
                {
                    list.Add(item);
                }

                bool isAccepted = TryRoundTrip(typeId, Only(key, list), out DspJsonValue exported, out string reason);
                Assert.That(isAccepted, Is.EqualTo(minimum <= count && count <= maximum), $"{count} items");
                if (isAccepted)
                {
                    // A resonator extends a short list to its mode count, so the two lengths can differ.
                    Assert.That(Get(exported, key).ArrayItems, Is.Not.Empty);
                }
                else
                {
                    string place = Find(typeId).IsEffect ? "effects[0]: " : string.Empty;
                    Assert.That(reason, Is.EqualTo($"{place}Property \"{key}\" must contain {minimum} to {maximum} {Text(entry, "description")}."));
                }
            }
        }

        [TestCaseSource(nameof(NodeTypeIds))]
        public void ANumberHasTheUnitOfTheParameterThatItMovesOrElseOfItsKey(string typeId)
        {
            DspNodeDescriptor descriptor = Find(typeId);
            foreach (PropertyInfo setting in SettingValues.SettingsOf(descriptor.RuntimeType))
            {
                bool isWhole = setting.PropertyType == typeof(int);
                if (!isWhole && setting.PropertyType != typeof(float))
                {
                    continue;
                }

                object lowest = descriptor.CreateNode();
                object highest = descriptor.CreateNode();
                setting.SetValue(lowest, isWhole ? int.MinValue : (object)float.MinValue);
                setting.SetValue(highest, isWhole ? int.MaxValue : (object)float.MaxValue);
                string expected = null;
                foreach (KeyValuePair<string, string> unit in KeyUnits)
                {
                    expected = setting.Name.EndsWith(unit.Key, StringComparison.Ordinal) ? unit.Value : expected;
                }

                foreach (DspParameterDescriptor parameter in descriptor.Parameters)
                {
                    bool isMoved = TryGetParameter(lowest, parameter.Key, out float low) && TryGetParameter(highest, parameter.Key, out float high) && !low.Equals(high);
                    expected = isMoved && parameter.UnitLabel.Length != 0 ? parameter.UnitLabel : expected;
                }

                string key = char.ToLowerInvariant(setting.Name[0]) + setting.Name.Substring(1);
                Assert.That(Text(EntryOf(typeId, key), "unit"), Is.EqualTo(expected), key);
            }
        }

        [Test]
        public void OnlyAGateSaysThatItHearsTheFallOfAWire()
        {
            List<string> gates = new();
            foreach (DspJsonValue node in Get(Specification(), "nodes").ArrayItems)
            {
                string typeId = Text(node, "type");
                foreach (DspJsonValue parameter in Get(node, "parameters").ArrayItems)
                {
                    if (parameter.TryGetProperty("gate", out DspJsonValue gate))
                    {
                        Assert.That(gate.BoolValue, Is.True, typeId);
                        gates.Add($"{typeId}.{Text(parameter, "key")}");
                    }
                }
            }

            Assert.That(gates, Is.EquivalentTo(new[] { "source.envelope.gate", "source.control-envelope.gate" }));
        }

        [TestCaseSource(nameof(NodeTypeIds))]
        public void ACompleteDocumentCanBeMadeFromTheSpecificationAlone(string typeId)
        {
            (DspJsonValue document, DspJsonValue module) = MakeDocuments(typeId);
            Assert.That(TryImport(document, module, out DspModuleDefinition definition, out IReadOnlyList<DspGraphJsonError> errors), Is.True, string.Join(" ", errors));
            AssertHolds(document, Export(definition), "document");

            HashSet<string> made = new(StringComparer.Ordinal);
            foreach ((string name, _) in ObjectsIn(document, "document"))
            {
                made.Add(name);
            }

            List<string> listed = new();
            foreach (DspJsonValue item in Get(Specification(), "objects").ArrayItems)
            {
                listed.Add(Text(item, "name"));
            }

            Assert.That(made, Is.EquivalentTo(listed));
        }

        [Test]
        public void EveryKeyOfADocumentTakesWhatItsEntrySays()
        {
            (DspJsonValue document, DspJsonValue module) = MakeDocuments("effect.delay");
            string text = document.ToFormattedJson();
            int objectCount = ObjectsIn(document, "document").Count;
            for (int index = 0; index < objectCount; ++index)
            {
                string name = ObjectsIn(document, "document")[index].Name;
                foreach (DspJsonValue entry in KeysOf(name))
                {
                    string key = Text(entry, "key");
                    string place = $"\"{key}\" of \"{name}\"";
                    string With(DspJsonValue value, bool isRefused = false)
                    {
                        DspJsonValue changed = Parse(text);
                        DspJsonValue target = ObjectsIn(changed, "document")[index].Value;
                        if (string.Equals(key, "effects", StringComparison.Ordinal))
                        {
                            // A chain with other effects has no place for the control edge, which is the last one, and the knob.
                            List<DspJsonValue> edges = Get(changed, "edges").ArrayItems;
                            edges.RemoveAt(edges.Count - 1);
                            changed.Set("exposedKnobs", ListOf());
                        }

                        target.ObjectEntries.RemoveAll(item => string.Equals(item.Key, key, StringComparison.Ordinal));
                        if (value != null)
                        {
                            target.Set(key, value);
                        }

                        return isRefused ? RefusalOf(changed, module, place) : ResultOf(changed, module, place);
                    }

                    Assert.That(With(OfAnotherType(entry), true), Does.Contain($"Property \"{key}\" must be"), place);
                    if (entry.TryGetProperty("values", out _))
                    {
                        Assert.That(With(DspJsonValue.FromString("other"), true), Does.Contain($"Property \"{key}\" must be"), place);
                    }

                    // The import takes an edge with no kind as an audio edge, so it names the keys that an audio edge does not have.
                    bool isControlKind = string.Equals(name, "control edge", StringComparison.Ordinal) && string.Equals(key, "kind", StringComparison.Ordinal);
                    string missing = isControlKind ? "for \"audio edge\"" : $"Missing required property \"{key}\"";
                    bool isRequired = entry.TryGetProperty("required", out DspJsonValue required) && required.BoolValue;
                    Assert.That(entry.TryGetProperty("default", out DspJsonValue initial), Is.Not.EqualTo(isRequired), place);
                    if (isRequired)
                    {
                        Assert.That(With(null, true), Does.Contain(missing), place);
                        Assert.That(With(DspJsonValue.Null(), true), Does.Contain(missing), place);
                        continue;
                    }

                    string loaded = With(initial);
                    Assert.That(With(null), Is.EqualTo(loaded), place);
                    Assert.That(With(DspJsonValue.Null()), Is.EqualTo(loaded), place);
                }
            }
        }

        [Test]
        public void AnObjectWithAnUnknownKeyIsRefusedByName()
        {
            (DspJsonValue document, DspJsonValue module) = MakeDocuments("effect.delay");
            string text = document.ToFormattedJson();
            int objectCount = ObjectsIn(document, "document").Count;
            for (int index = 0; index < objectCount; ++index)
            {
                DspJsonValue changed = Parse(text);
                (string name, DspJsonValue target) = ObjectsIn(changed, "document")[index];
                List<string> keys = new();
                foreach (DspJsonValue entry in KeysOf(name))
                {
                    keys.Add($"\"{Text(entry, "key")}\"");
                }

                target.Set("bogus", DspJsonValue.FromInt(1));
                string refusal = RefusalOf(changed, module, name);
                Assert.That(refusal, Does.EndWith($"Unknown property \"bogus\" for \"{name}\", which takes {string.Join(", ", keys)}."));
                Assert.That(refusal, Does.Not.Contain("\n"), name);
            }
        }

        [TestCase("document", "nodes", "[]", "holds no nodes")]
        [TestCase("document", "outputNode", "\"ghost\"", "\"ghost\"")]
        [TestCase("document", "inputNode", "\"effects\"", "cannot take incoming edges")]
        [TestCase("document", "inputNode", "\"sound\"", "is a source node")]
        [TestCase("source", "name", "\"voice\"", "Duplicate node name \"voice\"")]
        [TestCase("source", "name", "\" \"", "must be a non-empty string")]
        [TestCase("module", "module", "\"other-id\"", "\"other-id\" could not be resolved")]
        [TestCase("module", "knobValues", "[{\"knob\": \"first\", \"value\": 0}, {\"knob\": \"first\", \"value\": 0}]", "more than once")]
        [TestCase("knob value", "knob", "\"ghost\"", "does not expose")]
        [TestCase("knob value", "value", "1e9", "outside")]
        [TestCase("audio edge", "to", "\"control\"", "which has no audio input")]
        [TestCase("audio edge", "to", "\"out\"", null)]
        [TestCase("audio edge", "to", "\"voice\"", "which has no input node")]
        [TestCase("audio edge", "from", "\"voice\"", "repeats an edge")]
        [TestCase("audio edge", "from", "\"control\"", "repeats an edge or closes a cycle")]
        [TestCase("audio edge", "from", "\"out\"", "closes a cycle")]
        [TestCase("audio edge", "kind", "\"control\"", "Missing required property \"parameterKey\"")]
        [TestCase("control edge", "kind", "\"audio\"", "Unknown property \"parameterKey\" for \"audio edge\"")]
        [TestCase("control edge", "from", "\"sound\"", "is invalid")]
        [TestCase("control edge", "to", "\"voice\"", "cannot be modulated directly")]
        [TestCase("control edge", "parameterKey", "\"ghost\"", "is invalid")]
        [TestCase("control edge", "targetEffectIndex", "0", "is invalid")]
        [TestCase("control edge", "targetEffectIndex", "-1", null)]
        [TestCase("exposed knob", "nodePath", "\"voice/sound\"", "\"voice/sound\", which does not exist")]
        [TestCase("exposed knob", "parameterKey", "\"1.quality\"", null)]
        [TestCase("exposed knob", "parameterKey", "\"0.frequencyHz\"", "does not exist")]
        [TestCase("exposed knob", "parameterKey", "\"2.frequencyHz\"", "does not exist")]
        [TestCase("exposed knob", "minimumValue", "1e9", "invalid bounds")]
        [TestCase("exposed knob", "maximumValue", "-1e9", "invalid bounds")]
        [TestCase("exposed knob", "defaultValue", "1e9", "invalid bounds")]
        [TestCase(
            "document",
            "exposedKnobs",
            "[{\"name\": \"a\", \"nodePath\": \"effects\", \"parameterKey\": \"1.quality\", \"defaultValue\": 0, \"minimumValue\": 0, \"maximumValue\": 1}, {\"name\": \"a\", \"nodePath\": \"effects\", \"parameterKey\": \"1.frequencyHz\", \"defaultValue\": 0, \"minimumValue\": 0, \"maximumValue\": 1}]",
            "More than one exposed knob is named \"a\""
        )]
        [TestCase("parameter", "nodePath", "\"sound\"", null)]
        [TestCase("parameter", "nodePath", "\"voice/ghost\"", "voice/ghost")]
        public void ADocumentKeepsTheRulesInItsDescriptions(string objectName, string key, string json, string refusal)
        {
            (DspJsonValue document, DspJsonValue module) = MakeDocuments("effect.delay");
            ObjectsIn(document, "document").Find(item => string.Equals(item.Name, objectName, StringComparison.Ordinal)).Value.Set(key, Parse(json));
            if (refusal == null)
            {
                Assert.That(TryImport(document, module, out _, out IReadOnlyList<DspGraphJsonError> errors), Is.True, string.Join(" ", errors));
                return;
            }

            Assert.That(RefusalOf(document, module, json), Does.Contain(refusal));
        }

        [TestCase("0", true)]
        [TestCase("1", true)]
        [TestCase("2", false)]
        [TestCase("-1", false)]
        [TestCase("0, 1", true)]
        [TestCase("1, 1", false)]
        public void EachControlEdgeNamesItsEffectWhenTwoHaveTheParameter(string effectIndexes, bool expected)
        {
            (DspJsonValue document, DspJsonValue module) = MakeDocuments("effect.filter");
            DspJsonValue chain = ObjectsIn(document, "document").Find(item => string.Equals(item.Name, "chain", StringComparison.Ordinal)).Value;
            chain.Set("effects", ListOf(MakeOfType("effect.filter"), MakeOfType("effect.filter")));
            document.Set("exposedKnobs", ListOf());
            List<DspJsonValue> edges = Get(document, "edges").ArrayItems;
            string edge = edges[edges.Count - 1].ToFormattedJson();
            edges.RemoveAt(edges.Count - 1);
            foreach (DspJsonValue effectIndex in Parse($"[{effectIndexes}]").ArrayItems)
            {
                DspJsonValue added = Parse(edge);
                added.Set("parameterKey", DspJsonValue.FromString("frequencyHz"));
                added.Set("targetEffectIndex", effectIndex);
                edges.Add(added);
            }

            Assert.That(TryImport(document, module, out _, out _), Is.EqualTo(expected));
        }

        [TestCase(64, 0, true)]
        [TestCase(65, 0, false)]
        [TestCase(64, 128, true)]
        [TestCase(64, 129, false)]
        public void AGraphKeepsTheLimitsInItsDescriptions(int nodeCount, int edgeCount, bool expected)
        {
            DspJsonValue nodes = ListOf(MakeOfType("source.noise", ("name", DspJsonValue.FromString("0"))));
            for (int index = 1; index < nodeCount; ++index)
            {
                nodes.Add(Make("junction", ("name", DspJsonValue.FromString($"{index}")), ("type", DspJsonValue.FromString("junction"))));
            }

            // Each edge goes to a later node, so they make no circle.
            DspJsonValue edges = ListOf();
            for (int added = 0; added < edgeCount; ++added)
            {
                int distance = (added / (nodeCount - 3)) + 1;
                int from = added % (nodeCount - 3);
                edges.Add(MakeAudioEdge($"{from}", $"{from + distance}"));
            }

            DspJsonValue document = Make("document", ("outputNode", DspJsonValue.FromString("0")), ("nodes", nodes), ("edges", edges));
            Assert.That(DspGraphJson.TryImport(document.ToFormattedJson(), out _, out IReadOnlyList<DspGraphJsonError> errors), Is.EqualTo(expected), string.Join(" ", errors));
        }

        [Test]
        public void AModuleCanHoldAModule16Deep()
        {
            DspJsonValue sound = MakeOfType("source.noise", ("name", DspJsonValue.FromString("node")));
            DspJsonValue module = Make(
                "module",
                ("name", DspJsonValue.FromString("node")),
                ("type", DspJsonValue.FromString("module")),
                ("module", DspJsonValue.FromString(ModuleId))
            );
            DspModuleDefinition definition = null;
            for (int depth = 0; depth <= 17; ++depth)
            {
                DspModuleDefinition held = definition;
                DspJsonValue document = Make("document", ("outputNode", DspJsonValue.FromString("node")), ("nodes", ListOf(depth == 0 ? sound : module)), ("edges", ListOf()));
                bool isLoaded = DspGraphJson.TryImport(document.ToFormattedJson(), out definition, out IReadOnlyList<DspGraphJsonError> errors, _ => held);
                Assert.That(isLoaded, Is.EqualTo(depth <= 16), $"{depth}: {string.Join(" ", errors)}");
            }
        }

        [TestCase("[]", 0.25f)]
        [TestCase("[{\"knob\": \"gain\", \"value\": 0.75}]", 0.75f)]
        public void AModuleWithNoKnobValueKeepsTheValueOfTheNode(string knobValues, float expected)
        {
            const string knob = "{\"name\": \"gain\", \"nodePath\": \"sound\", \"parameterKey\": \"gain\", \"defaultValue\": 0.5, \"minimumValue\": 0, \"maximumValue\": 1}";
            (DspJsonValue document, DspJsonValue module) = MakeDocuments("source.noise");
            module.Set("exposedKnobs", Parse($"[{knob}]"));
            Get(module, "nodes").ArrayItems[0].Set("properties", Parse("{\"gain\": 0.25}"));
            DspJsonValue node = ObjectsIn(document, "document").Find(item => string.Equals(item.Name, "module", StringComparison.Ordinal)).Value;
            node.Set("knobValues", Parse(knobValues));
            document.Set("parameters", ListOf());
            Assert.That(TryImport(document, module, out DspModuleDefinition definition, out IReadOnlyList<DspGraphJsonError> errors), Is.True, string.Join(" ", errors));
            Assert.That(DspModuleFlattener.TryFlatten(definition, out DspGraph graph, out _), Is.True);
            Assert.That(graph.TryFindNode("voice/sound", out int index), Is.True);
            Assert.That(graph.TryGetSource(index, out DspSource voice), Is.True);
            Assert.That(voice.TryGetParameter("gain", out float gain) ? gain : -1f, Is.EqualTo(expected));
        }

        [TestCase("{\"bars\": 1, \"bpm\": 120}", true)]
        [TestCase("{\"bars\": 2, \"bpm\": 120}", true)]
        [TestCase("{\"bars\": 3, \"bpm\": 120}", false)]
        [TestCase("{}", true)]
        public void ALoopHoldsTheLoopOfAModuleAWholeNumberOfTimes(string loopLengthOfTheModule, bool expected)
        {
            (DspJsonValue document, DspJsonValue module) = MakeDocuments("effect.delay");
            module.Set("loopLength", Parse(loopLengthOfTheModule));
            Assert.That(TryImport(document, module, out _, out _), Is.EqualTo(expected));
        }

        [TestCase("{\"bars\": 256, \"bpm\": 600}", true)]
        [TestCase("{\"bars\": 257, \"bpm\": 600}", false)]
        [TestCase("{\"bars\": 1, \"bpm\": 1}", true)]
        [TestCase("{\"bars\": 1, \"bpm\": 0.9}", false)]
        [TestCase("{\"bars\": 1, \"bpm\": 601}", false)]
        [TestCase("{\"bars\": 1}", false)]
        [TestCase("{\"bars\": 1, \"bpm\": 60, \"beatsPerBar\": 32, \"stepsPerBeat\": 32}", true)]
        [TestCase("{\"bars\": 1, \"bpm\": 60, \"beatsPerBar\": 33}", false)]
        [TestCase("{\"bars\": 1, \"bpm\": 60, \"stepsPerBeat\": 33}", false)]
        [TestCase("{\"loopSeconds\": 0.01}", true)]
        [TestCase("{\"loopSeconds\": 0.009}", false)]
        [TestCase("{\"loopSeconds\": 300}", true)]
        [TestCase("{\"loopSeconds\": 301}", false)]
        [TestCase("{\"bars\": 1, \"bpm\": 60, \"loopSeconds\": 4}", false)]
        public void ALoopLengthKeepsTheRangesOfItsEntries(string loopLength, bool expected)
        {
            (DspJsonValue document, DspJsonValue module) = MakeDocuments("effect.delay");
            document.Set("loopLength", Parse(loopLength));
            Assert.That(TryImport(document, module, out _, out _), Is.EqualTo(expected));
        }

        [TestCase("loop length", "bars", "1 to 256,")]
        [TestCase("loop length", "beatsPerBar", "1 to 32, or 0 for 4")]
        [TestCase("loop length", "stepsPerBeat", "1 to 32, or 0 for 4")]
        [TestCase("loop length", "bpm", "1 to 600 beats")]
        [TestCase("loop length", "loopSeconds", "0.01 to 300 seconds")]
        [TestCase("document", "nodes", "1 to 64 nodes")]
        [TestCase("document", "edges", "at most 128 edges")]
        [TestCase("module", "module", "up to 16 deep")]
        public void AnEntryNamesItsLimits(string objectName, string key, string expected)
        {
            Assert.That(Text(KeysOf(objectName).Find(entry => string.Equals(Text(entry, "key"), key, StringComparison.Ordinal)), "description"), Does.Contain(expected));
        }

        [TestCase("[1e38, 1]", true)]
        [TestCase("[1, 1e38]", false)]
        [TestCase("[1e38]", false)]
        public void ALargeRatioLoadsOnlyWhenTheBankCanExtendTheList(string ratios, bool expected)
        {
            Assert.That(TryRoundTrip("source.resonator-bank", Only("customRatios", Parse(ratios)), out _, out _), Is.EqualTo(expected));
        }

        [TestCase("source.clock", "division", "power of two")]
        [TestCase("source.resonator-bank", "customRatios", "extends the list to 16")]
        [TestCase("source.resonator-bank", "modeCount", "\"customRatios\"")]
        [TestCase("source.resonator-bank", "modeCount", "\"ratioSet\"")]
        [TestCase("source.step-sequencer", "steps", "from 0 to 1")]
        [TestCase("source.tone-bank", "tones", "\"ratio\"")]
        [TestCase("source.tone-bank", "tones", "\"amplitude\"")]
        [TestCase("source.pick", "values", "\"weights\"")]
        public void AnEntryDescribesTheRuleThatItsRangeDoesNotShow(string typeId, string key, string expected)
        {
            Assert.That(Text(EntryOf(typeId, key), "description"), Does.Contain(expected));
        }

        [TestCase("effect.chorus", "rateHertz", "Hz")]
        [TestCase("effect.distortion", "toneHz", "Hz")]
        [TestCase("effect.resonator", "baseFrequencyHz", "Hz")]
        [TestCase("effect.reverb", "decaySeconds", "s")]
        [TestCase("effect.reverb", "crossoverHz", "Hz")]
        [TestCase("effect.limiter", "ceilingDecibels", "dB")]
        [TestCase("effect.pitch-shifter", "semitones", "st")]
        [TestCase("source.quantizer", "inputSemitones", "st")]
        [TestCase("source.tone-bank", "detuneCents", "cents")]
        [TestCase("source.clock", "bpm", "BPM")]
        [TestCase("source.step-sequencer", "gatePulseFrames", "frames")]
        [TestCase("source.lfo", "beatsPerCycle", "beats")]
        [TestCase("source.fm-bell", "modulationIndex", "rad")]
        [TestCase("effect.resonator", "mix", null)]
        [TestCase("effect.reverb", "wetLevel", null)]
        [TestCase("effect.limiter", "ceiling", null)]
        public void ASettingHasTheUnitThatItsKeyOrItsParameterNames(string typeId, string key, string expected)
        {
            Assert.That(Text(EntryOf(typeId, key), "unit"), Is.EqualTo(expected));
        }
    }
}
