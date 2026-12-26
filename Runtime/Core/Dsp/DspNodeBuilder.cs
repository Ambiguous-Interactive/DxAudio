namespace WallstopStudios.DxAudio
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Declares a node type for <see cref="DspNodeRegistry"/> with one call for each setting. Export writes the settings
    /// in this order, import applies them in this order, and the specification lists them from it. End the key of a
    /// setting in its unit, such as <c>decaySeconds</c>. The specification reads the unit from the key, and
    /// <see cref="DspNodeDescriptor"/> lists the units that it knows.
    /// </summary>
    internal sealed class DspNodeBuilder<TNode>
        where TNode : class
    {
        internal delegate bool ItemReader<TItem>(DspJsonValue value, out TItem item);

        private readonly Func<DspJsonProperty[], DspNodeDescriptor> _describe;
        private readonly List<DspJsonProperty> _properties = new();

        internal DspNodeBuilder(Func<DspJsonProperty[], DspNodeDescriptor> describe)
        {
            _describe = describe;
        }

        private static string ReadFloat(TNode node, DspJsonValue value, Action<TNode, float> set)
        {
            if (!value.TryGetSingle(out float number))
            {
                return "must be a finite number";
            }

            set(node, number);
            return null;
        }

        internal DspNodeBuilder<TNode> Float(string key, Func<TNode, float> get, Action<TNode, float> set)
        {
            return Property(
                key,
                DspJsonKey.SchemaOf("number", ("min", DspJsonValue.FromFloat(float.MinValue)), ("max", DspJsonValue.FromFloat(float.MaxValue))),
                node => DspJsonValue.FromFloat(get(node)),
                (node, value) => ReadFloat(node, value, set)
            );
        }

        /// <summary>
        /// Reads a number under a key that an older version wrote and this one does not. Declare it before the setting that
        /// replaced it, which then wins in a document with both.
        /// </summary>
        internal DspNodeBuilder<TNode> OldFloat(string key, Action<TNode, float> set)
        {
            return Property(key, DspJsonKey.SchemaOf("number", ("deprecated", DspJsonValue.FromBool(true))), null, (node, value) => ReadFloat(node, value, set));
        }

        /// <param name="description">For the specification, a rule that the range does not show, such as a number in the range that the node changes.</param>
        internal DspNodeBuilder<TNode> Int(string key, Func<TNode, int> get, Action<TNode, int> set, string description = null)
        {
            DspJsonValue schema = DspJsonKey.SchemaOf("integer", ("min", DspJsonValue.FromInt(int.MinValue)), ("max", DspJsonValue.FromInt(int.MaxValue)));
            if (description != null)
            {
                schema.Set("description", DspJsonValue.FromString(description));
            }

            return Property(
                key,
                schema,
                node => DspJsonValue.FromInt(get(node)),
                (node, value) =>
                {
                    if (!value.TryGetInt32(out int number))
                    {
                        return "must be an integer";
                    }

                    set(node, number);
                    return null;
                }
            );
        }

        internal DspNodeBuilder<TNode> Bool(string key, Func<TNode, bool> get, Action<TNode, bool> set)
        {
            return Property(
                key,
                DspJsonKey.SchemaOf("boolean"),
                node => DspJsonValue.FromBool(get(node)),
                (node, value) =>
                {
                    if (!value.IsBool)
                    {
                        return "must be a boolean";
                    }

                    set(node, value.BoolValue);
                    return null;
                }
            );
        }

        /// <summary>Declares an enum setting. A document holds the name of its value.</summary>
        internal DspNodeBuilder<TNode> Choice<TEnum>(string key, Func<TNode, TEnum> get, Action<TNode, TEnum> set)
            where TEnum : struct, Enum
        {
            DspJsonValue names = DspJsonValue.Array();
            foreach (string name in DspJsonChoices<TEnum>.Names)
            {
                names.Add(DspJsonValue.FromString(name));
            }

            return Property(
                key,
                DspJsonKey.SchemaOf("string", ("values", names)),
                node => DspJsonValue.FromString(DspJsonChoices<TEnum>.NameOf(get(node))),
                (node, value) =>
                {
                    if (!DspJsonChoices<TEnum>.TryParse(value.StringValue, out TEnum choice))
                    {
                        string refused = value.IsString ? $", not \"{value.StringValue}\"" : string.Empty;
                        return $"must be a named {typeof(TEnum).Name} value ({string.Join(", ", DspJsonChoices<TEnum>.Names)}){refused}";
                    }

                    set(node, choice);
                    return null;
                }
            );
        }

        /// <summary>Declares a list of numbers. See <see cref="List{TItem}"/> for <paramref name="maximumCount"/> and <paramref name="description"/>.</summary>
        internal DspNodeBuilder<TNode> FloatArray(
            string key,
            Func<TNode, int> count,
            Func<TNode, int, float> get,
            Func<TNode, float[], bool> trySet,
            int maximumCount,
            string description
        )
        {
            return FloatArray(
                key,
                node =>
                {
                    float[] numbers = new float[count(node)];
                    for (int index = 0; index < numbers.Length; ++index)
                    {
                        numbers[index] = get(node, index);
                    }

                    return numbers;
                },
                trySet,
                maximumCount,
                description
            );
        }

        /// <summary>Declares the notes of a scale. A scale with no notes is left out, as any empty list is.</summary>
        /// <param name="root">The key of the setting that holds the root of the scale, for the specification.</param>
        /// <param name="whenLeftOut">What the node does without a scale, for the specification, when that is not the default scale.</param>
        internal DspNodeBuilder<TNode> Scale(Func<TNode, DspScale> get, Func<TNode, DspScale, bool> trySet, string root, string whenLeftOut = "")
        {
            return FloatArray(
                "scale",
                node => get(node).CopyNotes(),
                (node, notes) => trySet(node, new DspScale(notes)),
                DspScale.MaximumNotes,
                $"finite numbers of semitones above \"{root}\", which repeat in every octave{whenLeftOut}"
            );
        }

        /// <summary>Declares the settings of the modes of a resonator.</summary>
        internal DspNodeBuilder<TNode> Modes(Func<TNode, DspModes> get)
        {
            return Int(
                    "modeCount",
                    node => get(node).ModeCount,
                    (node, value) => get(node).ModeCount = value,
                    "the number of ratios that play, from \"customRatios\" or else from \"ratioSet\"; a shorter list gets more ratios"
                )
                .Float("baseFrequencyHz", node => get(node).BaseFrequencyHz, (node, value) => get(node).BaseFrequencyHz = value)
                // The ratio set turns custom ratios off, so it comes before them.
                .Choice("ratioSet", node => get(node).RatioSet, (node, value) => get(node).RatioSet = value)
                .FloatArray(
                    "customRatios",
                    node => get(node).UsesCustomRatios ? get(node).ModeCount : 0,
                    (node, index) => get(node).GetRatio(index),
                    (node, values) => get(node).TrySetCustomRatios(values),
                    DspResonatorBank.MaximumModeCount,
                    $"ratios above 0 that stay finite when the node extends the list to {DspResonatorBank.MaximumModeCount}"
                )
                .Float("decaySeconds", node => get(node).DecaySeconds, (node, value) => get(node).DecaySeconds = value)
                .Float("brightnessTilt", node => get(node).BrightnessTilt, (node, value) => get(node).BrightnessTilt = value)
                .Float("dampingSpread", node => get(node).DampingSpread, (node, value) => get(node).DampingSpread = value);
        }

        /// <summary>Declares a list. An empty list is left out of the document, and a document that holds one is refused.</summary>
        /// <param name="itemType">The JSON type of an item.</param>
        /// <param name="items">What <paramref name="read"/> takes, to refuse an array with another item.</param>
        /// <param name="description">What <paramref name="trySet"/> takes, for the specification and to refuse a list: "must contain 1 to <paramref name="maximumCount"/> ...".</param>
        internal DspNodeBuilder<TNode> List<TItem>(
            string key,
            string itemType,
            string items,
            Func<TNode, TItem[]> get,
            Func<TItem, DspJsonValue> write,
            ItemReader<TItem> read,
            Func<TNode, TItem[], bool> trySet,
            int maximumCount,
            string description
        )
        {
            return Property(
                key,
                DspJsonKey.SchemaOf(
                    "array",
                    ("items", DspJsonValue.FromString(itemType)),
                    ("minItems", DspJsonValue.FromInt(1)),
                    ("maxItems", DspJsonValue.FromInt(maximumCount)),
                    ("description", DspJsonValue.FromString(description))
                ),
                node =>
                {
                    DspJsonValue array = DspJsonValue.Array();
                    foreach (TItem item in get(node))
                    {
                        array.Add(write(item));
                    }

                    return array.ArrayItems.Count == 0 ? null : array;
                },
                (node, value) =>
                {
                    if (!value.IsArray)
                    {
                        return $"must be an array of {items}";
                    }

                    TItem[] list = new TItem[value.ArrayItems.Count];
                    for (int index = 0; index < list.Length; ++index)
                    {
                        if (!read(value.ArrayItems[index], out list[index]))
                        {
                            return $"must be an array of {items}, and \"{key}[{index}]\" is not one";
                        }
                    }

                    return 0 < list.Length && trySet(node, list) ? null : $"must contain 1 to {maximumCount} {description}";
                }
            );
        }

        internal DspNodeDescriptor Build()
        {
            return _describe(_properties.ToArray());
        }

        private DspNodeBuilder<TNode> FloatArray(string key, Func<TNode, float[]> get, Func<TNode, float[], bool> trySet, int maximumCount, string description)
        {
            return List(
                key,
                "number",
                "finite numbers",
                get,
                DspJsonValue.FromFloat,
                (DspJsonValue value, out float number) => value.TryGetSingle(out number),
                trySet,
                maximumCount,
                description
            );
        }

        private DspNodeBuilder<TNode> Property(string key, DspJsonValue schema, Func<TNode, DspJsonValue> write, Func<TNode, DspJsonValue, string> read)
        {
            Func<object, DspJsonValue> writeNode = write == null ? null : node => write((TNode)node);
            _properties.Add(new DspJsonProperty(key, schema, writeNode, (node, value) => read((TNode)node, value)));
            return this;
        }
    }
}
