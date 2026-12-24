namespace WallstopStudios.DxAudio
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Declares a node type for <see cref="DspNodeRegistry"/> with one call for each setting. Export writes the settings
    /// in this order, import applies them in this order, and the specification lists their choices from it.
    /// </summary>
    internal sealed class DspNodeBuilder<TNode>
        where TNode : class
    {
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
            return Property(key, node => DspJsonValue.FromFloat(get(node)), (node, value) => ReadFloat(node, value, set));
        }

        /// <summary>
        /// Reads a number under a key that an older version wrote and this one does not. Declare it before the setting that
        /// replaced it, which then wins in a document with both.
        /// </summary>
        internal DspNodeBuilder<TNode> OldFloat(string key, Action<TNode, float> set)
        {
            return Property(key, null, (node, value) => ReadFloat(node, value, set));
        }

        internal DspNodeBuilder<TNode> Int(string key, Func<TNode, int> get, Action<TNode, int> set)
        {
            return Property(
                key,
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
            return Property(
                key,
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
                },
                DspJsonChoices<TEnum>.Names
            );
        }

        /// <summary>Declares a list of numbers. An empty list is left out of the document.</summary>
        /// <param name="requirement">What a list that <paramref name="trySet"/> refuses must be.</param>
        internal DspNodeBuilder<TNode> FloatArray(string key, Func<TNode, int> count, Func<TNode, int, float> get, Func<TNode, float[], bool> trySet, string requirement)
        {
            return Property(
                key,
                node =>
                {
                    int length = count(node);
                    if (length == 0)
                    {
                        return null;
                    }

                    DspJsonValue array = DspJsonValue.Array();
                    for (int index = 0; index < length; ++index)
                    {
                        array.Add(DspJsonValue.FromFloat(get(node, index)));
                    }

                    return array;
                },
                (node, value) =>
                {
                    const string contents = "must be an array of finite numbers";
                    if (!value.IsArray)
                    {
                        return contents;
                    }

                    int length = value.ArrayItems.Count;
                    float[] numbers = new float[length];
                    for (int index = 0; index < length; ++index)
                    {
                        if (!value.ArrayItems[index].TryGetSingle(out numbers[index]))
                        {
                            return $"{contents}, and \"{key}[{index}]\" is not one";
                        }
                    }

                    return trySet(node, numbers) ? null : requirement;
                }
            );
        }

        /// <summary>Declares a setting that no other method fits. See <see cref="DspJsonProperty"/> for the two functions.</summary>
        internal DspNodeBuilder<TNode> Property(string key, Func<TNode, DspJsonValue> write, Func<TNode, DspJsonValue, string> read, IReadOnlyList<string> choices = null)
        {
            Func<object, DspJsonValue> writeNode = write == null ? null : node => write((TNode)node);
            _properties.Add(new DspJsonProperty(key, choices ?? Array.Empty<string>(), writeNode, (node, value) => read((TNode)node, value)));
            return this;
        }

        internal DspNodeDescriptor Build()
        {
            return _describe(_properties.ToArray());
        }
    }
}
