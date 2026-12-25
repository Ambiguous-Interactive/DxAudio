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

        private static List<DspJsonValue> EntriesOf(string typeId)
        {
            foreach (DspJsonValue node in Get(Parse(DspNodeRegistry.GenerateSpecificationJson()), "nodes").ArrayItems)
            {
                if (string.Equals(Text(node, "type"), typeId, StringComparison.Ordinal))
                {
                    return Get(node, "properties").ArrayItems;
                }
            }

            throw new ArgumentException($"The specification has no \"{typeId}\".", nameof(typeId));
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
                    // A resonator bank extends a short list to its mode count, so the two lengths can differ.
                    Assert.That(Get(exported, key).ArrayItems, Is.Not.Empty);
                }
                else
                {
                    Assert.That(reason, Is.EqualTo($"Property \"{key}\" must contain {minimum} to {maximum} {Text(entry, "description")}."));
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
            foreach (DspJsonValue node in Get(Parse(DspNodeRegistry.GenerateSpecificationJson()), "nodes").ArrayItems)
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
        [TestCase("effect.reverb", "decaySeconds", "s")]
        [TestCase("effect.limiter", "ceilingDecibels", "dB")]
        [TestCase("effect.pitch-shifter", "semitones", "st")]
        [TestCase("source.quantizer", "inputSemitones", "st")]
        [TestCase("source.tone-bank", "detuneCents", "cents")]
        [TestCase("source.clock", "bpm", "BPM")]
        [TestCase("source.step-sequencer", "gatePulseFrames", "frames")]
        [TestCase("source.lfo", "beatsPerCycle", "beats")]
        [TestCase("source.fm-bell", "modulationIndex", "rad")]
        [TestCase("effect.reverb", "wetLevel", null)]
        [TestCase("effect.limiter", "ceiling", null)]
        public void ASettingHasTheUnitThatItsKeyOrItsParameterNames(string typeId, string key, string expected)
        {
            Assert.That(Text(EntryOf(typeId, key), "unit"), Is.EqualTo(expected));
        }
    }
}
