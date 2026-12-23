namespace WallstopStudios.DxAudio
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;

    /// <summary>
    /// Single source of truth for every DSP graph node and effect type: drives the editor add-node menu,
    /// <see cref="DspGraphJson"/> validation and serialization, and the generated schema specification.
    /// </summary>
    public static class DspNodeRegistry
    {
        /// <summary>Canonical type ID for a pass-through junction node.</summary>
        public const string JunctionTypeId = "junction";

        /// <summary>Canonical type ID for an effect-chain container node.</summary>
        public const string ChainTypeId = "chain";

        /// <summary>Canonical type ID for a reusable module reference node.</summary>
        public const string ModuleTypeId = "module";

        private const string UnsetEnumName = "Unknown";

        /// <summary>All registered node and effect descriptors in canonical order.</summary>
        public static IReadOnlyList<DspNodeDescriptor> All => AllReadOnly;

        /// <summary>Registered structural graph node descriptors (<c>junction</c>, <c>chain</c>, <c>module</c>).</summary>
        public static IReadOnlyList<DspNodeDescriptor> StructuralNodes => StructuralReadOnly;

        /// <summary>Registered audio and control source descriptors.</summary>
        public static IReadOnlyList<DspNodeDescriptor> SourceNodes => SourceReadOnly;

        /// <summary>Registered effect stage descriptors for chain nodes.</summary>
        public static IReadOnlyList<DspNodeDescriptor> EffectNodes => EffectReadOnly;

        private static readonly DspNodeDescriptor[] AllDescriptors = BuildDescriptors();
        private static readonly DspNodeDescriptor[] StructuralDescriptors = FilterByCategory(AllDescriptors, DspNodeCategory.Structural);
        private static readonly DspNodeDescriptor[] SourceDescriptors = FilterSources(AllDescriptors);
        private static readonly DspNodeDescriptor[] EffectDescriptors = FilterByCategory(AllDescriptors, DspNodeCategory.Effect);
        private static readonly IReadOnlyList<DspNodeDescriptor> AllReadOnly = Array.AsReadOnly(AllDescriptors);
        private static readonly IReadOnlyList<DspNodeDescriptor> StructuralReadOnly = Array.AsReadOnly(StructuralDescriptors);
        private static readonly IReadOnlyList<DspNodeDescriptor> SourceReadOnly = Array.AsReadOnly(SourceDescriptors);
        private static readonly IReadOnlyList<DspNodeDescriptor> EffectReadOnly = Array.AsReadOnly(EffectDescriptors);
        private static readonly Dictionary<string, DspNodeDescriptor> ByTypeId = BuildByTypeId(AllDescriptors);
        private static readonly Dictionary<Type, DspNodeDescriptor> ByRuntimeType = BuildByRuntimeType(AllDescriptors);

        /// <summary>Whether <paramref name="typeId"/> is registered in this registry.</summary>
        public static bool ContainsTypeId(string typeId)
        {
            return !string.IsNullOrEmpty(typeId) && ByTypeId.ContainsKey(typeId);
        }

        /// <summary>Looks up a descriptor by canonical schema <paramref name="typeId"/>.</summary>
        public static bool TryGetByTypeId(string typeId, out DspNodeDescriptor descriptor)
        {
            if (!string.IsNullOrEmpty(typeId) && ByTypeId.TryGetValue(typeId, out DspNodeDescriptor found))
            {
                descriptor = found;
                return true;
            }

            descriptor = null;
            return false;
        }

        /// <summary>Looks up a descriptor by runtime <see cref="DspSource"/> or <see cref="DspEffect"/> type.</summary>
        public static bool TryGetByRuntimeType(Type runtimeType, out DspNodeDescriptor descriptor)
        {
            if (runtimeType != null && ByRuntimeType.TryGetValue(runtimeType, out DspNodeDescriptor found))
            {
                descriptor = found;
                return true;
            }

            descriptor = null;
            return false;
        }

        /// <summary>Generates the machine-readable JSON specification of the <c>dxaudio-graph</c> schema from this registry.</summary>
        public static string GenerateSpecificationJson()
        {
            DspJsonValue root = DspJsonValue.Object();
            root.Set("format", DspJsonValue.FromString(DspGraphJson.Format));
            root.Set("version", DspJsonValue.FromInt(DspGraphJson.CurrentVersion));

            DspJsonValue nodesArray = DspJsonValue.Array();
            foreach (DspNodeDescriptor descriptor in AllDescriptors)
            {
                DspJsonValue entry = DspJsonValue.Object();
                entry.Set("type", DspJsonValue.FromString(descriptor.TypeId));
                entry.Set("displayName", DspJsonValue.FromString(descriptor.DisplayName));
                entry.Set("category", DspJsonValue.FromString(FormatCategory(descriptor.Category)));
                entry.Set("outputKind", DspJsonValue.FromString(FormatPortKind(descriptor.OutputKind)));

                DspJsonValue parametersArray = DspJsonValue.Array();
                IReadOnlyList<DspParameterDescriptor> parameters = descriptor.Parameters;
                for (int paramIndex = 0; paramIndex < parameters.Count; ++paramIndex)
                {
                    DspParameterDescriptor param = parameters[paramIndex];
                    DspJsonValue paramObj = DspJsonValue.Object();
                    paramObj.Set("key", DspJsonValue.FromString(param.Key));
                    paramObj.Set("displayName", DspJsonValue.FromString(param.DisplayName));
                    paramObj.Set("min", DspJsonValue.FromFloat(param.MinimumValue));
                    paramObj.Set("max", DspJsonValue.FromFloat(param.MaximumValue));
                    paramObj.Set("default", DspJsonValue.FromFloat(param.DefaultValue));
                    paramObj.Set("unit", DspJsonValue.FromString(param.UnitLabel));
                    paramObj.Set("kind", DspJsonValue.FromString(FormatPortKind(param.Kind)));
                    paramObj.Set("writeOnly", DspJsonValue.FromBool(param.IsWriteOnly));
                    parametersArray.Add(paramObj);
                }

                entry.Set("parameters", parametersArray);
                entry.Set("choices", DescribeChoices(descriptor));
                nodesArray.Add(entry);
            }

            root.Set("nodes", nodesArray);
            return root.ToFormattedJson();
        }

        /// <summary>Generates a Markdown reference document of all registered node types directly from this registry.</summary>
        public static string GenerateSpecificationMarkdown()
        {
            StringBuilder builder = new();
            builder.Append("# DxAudio Graph Schema (`").Append(DspGraphJson.Format).Append("`, version ").Append(DspGraphJson.CurrentVersion).Append(")\n\n");
            builder.Append("Generated from `DspNodeRegistry`.\n\n");
            builder.Append("| Type | Display Name | Category | Output | Parameters |\n");
            builder.Append("| --- | --- | --- | --- | --- |\n");

            foreach (DspNodeDescriptor descriptor in AllDescriptors)
            {
                builder
                    .Append("| `")
                    .Append(descriptor.TypeId)
                    .Append("` | ")
                    .Append(descriptor.DisplayName)
                    .Append(" | ")
                    .Append(FormatCategory(descriptor.Category))
                    .Append(" | ")
                    .Append(FormatPortKind(descriptor.OutputKind))
                    .Append(" | ")
                    .Append(descriptor.Parameters.Count.ToString(CultureInfo.InvariantCulture))
                    .Append(" |\n");
            }

            return builder.ToString();
        }

        /// <summary>Lists each JSON property that takes a name instead of a number, with the names it accepts.</summary>
        private static DspJsonValue DescribeChoices(DspNodeDescriptor descriptor)
        {
            DspJsonValue choices = DspJsonValue.Array();
            object prototype = (object)descriptor.SourceFactory?.Invoke() ?? descriptor.EffectFactory?.Invoke();
            if (prototype == null)
            {
                return choices;
            }

            DspJsonValue properties = DspJsonValue.Object();
            descriptor.ExportProperties(prototype, properties);
            foreach (KeyValuePair<string, DspJsonValue> property in properties.ObjectEntries)
            {
                Type enumType = property.Value.EnumType;
                if (enumType == null)
                {
                    continue;
                }

                DspJsonValue values = DspJsonValue.Array();
                foreach (string name in Enum.GetNames(enumType))
                {
                    if (!string.Equals(name, UnsetEnumName, StringComparison.Ordinal))
                    {
                        values.Add(DspJsonValue.FromString(name));
                    }
                }

                DspJsonValue choice = DspJsonValue.Object();
                choice.Set("key", DspJsonValue.FromString(property.Key));
                choice.Set("values", values);
                choices.Add(choice);
            }

            return choices;
        }

        private static string FormatCategory(DspNodeCategory category)
        {
            switch (category)
            {
                case DspNodeCategory.Structural:
                    return "structural";
                case DspNodeCategory.AudioSource:
                    return "audio-source";
                case DspNodeCategory.ControlSource:
                    return "control-source";
                case DspNodeCategory.Effect:
                    return "effect";
                default:
                    return "structural";
            }
        }

        private static string FormatPortKind(DspPortKind kind)
        {
            return kind == DspPortKind.Control ? "control" : "audio";
        }

        private static DspNodeDescriptor[] FilterByCategory(DspNodeDescriptor[] all, DspNodeCategory category)
        {
            List<DspNodeDescriptor> filtered = new();
            foreach (DspNodeDescriptor descriptor in all)
            {
                if (descriptor.Category == category)
                {
                    filtered.Add(descriptor);
                }
            }

            return filtered.ToArray();
        }

        private static DspNodeDescriptor[] FilterSources(DspNodeDescriptor[] all)
        {
            List<DspNodeDescriptor> filtered = new();
            foreach (DspNodeDescriptor descriptor in all)
            {
                if (descriptor.IsSource)
                {
                    filtered.Add(descriptor);
                }
            }

            return filtered.ToArray();
        }

        private static Dictionary<string, DspNodeDescriptor> BuildByTypeId(DspNodeDescriptor[] all)
        {
            Dictionary<string, DspNodeDescriptor> map = new(all.Length, StringComparer.Ordinal);
            foreach (DspNodeDescriptor descriptor in all)
            {
                map[descriptor.TypeId] = descriptor;
            }

            return map;
        }

        private static Dictionary<Type, DspNodeDescriptor> BuildByRuntimeType(DspNodeDescriptor[] all)
        {
            Dictionary<Type, DspNodeDescriptor> map = new(all.Length);
            foreach (DspNodeDescriptor descriptor in all)
            {
                if (descriptor.RuntimeType != null)
                {
                    map[descriptor.RuntimeType] = descriptor;
                }
            }

            return map;
        }

        private static DspNodeDescriptor Structural(string typeId, string displayName)
        {
            return new DspNodeDescriptor(typeId, displayName, DspNodeCategory.Structural, DspPortKind.Audio, null, Array.Empty<DspParameterDescriptor>(), null, null, null, null);
        }

        private static DspNodeDescriptor SourceWithObjectImport<TSource>(
            string typeId,
            Func<TSource> factory,
            Action<TSource, DspJsonValue> exportProperties,
            Func<TSource, DspJsonValue, string, List<DspGraphJsonError>, bool> importProperties
        )
            where TSource : DspSource
        {
            TSource prototype = factory();
            DspParameterDescriptor[] parameters = ExtractSourceParameters(prototype);
            DspNodeCategory category = prototype.OutputKind == DspPortKind.Control ? DspNodeCategory.ControlSource : DspNodeCategory.AudioSource;
            return new DspNodeDescriptor(
                typeId,
                prototype.DisplayName,
                category,
                prototype.OutputKind,
                typeof(TSource),
                parameters,
                () => factory(),
                null,
                (instance, target) => exportProperties((TSource)instance, target),
                (instance, properties, nodeName, errors) => importProperties((TSource)instance, properties, nodeName, errors)
            );
        }

        private static bool ImportPickProperties(DspPick pick, DspJsonValue properties, string nodeName, List<DspGraphJsonError> errors)
        {
            if (properties == null || properties.IsNull)
            {
                return true;
            }

            if (!properties.IsObject)
            {
                errors.Add(new DspGraphJsonError(nodeName, "\"properties\" for type \"source.pick\" must be a JSON object."));
                return false;
            }

            bool ok = true;
            float[] weights = null;
            float[] values = null;

            foreach (KeyValuePair<string, DspJsonValue> entry in properties.ObjectEntries)
            {
                string key = entry.Key;
                DspJsonValue val = entry.Value;
                if (string.Equals(key, "temperature", StringComparison.Ordinal))
                {
                    if (!ReadFloat(val, key, nodeName, errors, x => pick.Temperature = x))
                    {
                        ok = false;
                    }
                }
                else if (string.Equals(key, "weights", StringComparison.Ordinal))
                {
                    if (!ReadFloatArray(val, key, nodeName, errors, out weights))
                    {
                        ok = false;
                    }
                    else
                    {
                        int weightCount = weights.Length;
                        if (weightCount == 0 || DspPick.MaximumChoices < weightCount)
                        {
                            errors.Add(new DspGraphJsonError(nodeName, $"Property \"weights\" must contain 1 to {DspPick.MaximumChoices} finite values."));
                            ok = false;
                        }
                    }
                }
                else if (string.Equals(key, "values", StringComparison.Ordinal))
                {
                    if (!ReadFloatArray(val, key, nodeName, errors, out values))
                    {
                        ok = false;
                    }
                    else
                    {
                        int valueCount = values.Length;
                        if (valueCount == 0 || DspPick.MaximumChoices < valueCount)
                        {
                            errors.Add(new DspGraphJsonError(nodeName, $"Property \"values\" must contain 1 to {DspPick.MaximumChoices} finite values."));
                            ok = false;
                        }
                    }
                }
                else
                {
                    UnknownProperty("source.pick", key, nodeName, errors);
                    ok = false;
                }
            }

            if (!ok)
            {
                return false;
            }

            if (weights != null && values != null)
            {
                int weightCount = weights.Length;
                int valueCount = values.Length;
                if (weightCount != valueCount)
                {
                    errors.Add(new DspGraphJsonError(nodeName, $"Property \"weights\" length ({weightCount}) must match \"values\" length ({valueCount})."));
                    return false;
                }

                if (!pick.TrySetChoices(weights, weightCount, values))
                {
                    errors.Add(new DspGraphJsonError(nodeName, $"Property \"weights\" and \"values\" must contain 1 to {DspPick.MaximumChoices} finite values."));
                    return false;
                }
            }
            else if (weights != null)
            {
                int weightCount = weights.Length;
                if (!pick.TrySetChoices(weights, weightCount, null))
                {
                    errors.Add(new DspGraphJsonError(nodeName, $"Property \"weights\" must contain 1 to {DspPick.MaximumChoices} finite values."));
                    return false;
                }
            }
            else if (values != null)
            {
                int valueCount = values.Length;
                float[] uniformWeights = new float[valueCount];
                for (int index = 0; index < valueCount; ++index)
                {
                    uniformWeights[index] = 1f;
                }

                if (!pick.TrySetChoices(uniformWeights, valueCount, values))
                {
                    errors.Add(new DspGraphJsonError(nodeName, $"Property \"values\" must contain 1 to {DspPick.MaximumChoices} finite values."));
                    return false;
                }
            }

            return true;
        }

        private static DspNodeDescriptor Source<TSource>(
            string typeId,
            Func<TSource> factory,
            Action<TSource, DspJsonValue> exportProperties,
            Func<TSource, string, DspJsonValue, string, List<DspGraphJsonError>, bool> importProperty
        )
            where TSource : DspSource
        {
            TSource prototype = factory();
            DspParameterDescriptor[] parameters = ExtractSourceParameters(prototype);
            DspNodeCategory category = prototype.OutputKind == DspPortKind.Control ? DspNodeCategory.ControlSource : DspNodeCategory.AudioSource;
            return new DspNodeDescriptor(
                typeId,
                prototype.DisplayName,
                category,
                prototype.OutputKind,
                typeof(TSource),
                parameters,
                () => factory(),
                null,
                (instance, target) => exportProperties((TSource)instance, target),
                (instance, properties, nodeName, errors) => ImportAllProperties((TSource)instance, typeId, properties, nodeName, errors, importProperty)
            );
        }

        private static DspNodeDescriptor Effect<TEffect>(
            string typeId,
            Func<TEffect> factory,
            Action<TEffect, DspJsonValue> exportProperties,
            Func<TEffect, string, DspJsonValue, string, List<DspGraphJsonError>, bool> importProperty
        )
            where TEffect : DspEffect
        {
            TEffect prototype = factory();
            DspParameterDescriptor[] parameters = ExtractEffectParameters(prototype);
            return new DspNodeDescriptor(
                typeId,
                prototype.DisplayName,
                DspNodeCategory.Effect,
                DspPortKind.Audio,
                typeof(TEffect),
                parameters,
                null,
                () => factory(),
                (instance, target) => exportProperties((TEffect)instance, target),
                (instance, properties, nodeName, errors) => ImportAllProperties((TEffect)instance, typeId, properties, nodeName, errors, importProperty)
            );
        }

        private static DspParameterDescriptor[] ExtractSourceParameters(DspSource source)
        {
            int count = source.ParameterCount;
            if (count <= 0)
            {
                return Array.Empty<DspParameterDescriptor>();
            }

            DspParameterDescriptor[] descriptors = new DspParameterDescriptor[count];
            int written = 0;
            for (int index = 0; index < count; ++index)
            {
                if (source.TryGetParameterDescriptor(index, out DspParameterDescriptor descriptor))
                {
                    descriptors[written] = descriptor;
                    ++written;
                }
            }

            if (written == count)
            {
                return descriptors;
            }

            DspParameterDescriptor[] trimmed = new DspParameterDescriptor[written];
            Array.Copy(descriptors, trimmed, written);
            return trimmed;
        }

        private static DspParameterDescriptor[] ExtractEffectParameters(DspEffect effect)
        {
            int count = effect.ParameterCount;
            if (count <= 0)
            {
                return Array.Empty<DspParameterDescriptor>();
            }

            DspParameterDescriptor[] descriptors = new DspParameterDescriptor[count];
            int written = 0;
            for (int index = 0; index < count; ++index)
            {
                if (effect.TryGetParameterDescriptor(index, out DspParameterDescriptor descriptor))
                {
                    descriptors[written] = descriptor;
                    ++written;
                }
            }

            if (written == count)
            {
                return descriptors;
            }

            DspParameterDescriptor[] trimmed = new DspParameterDescriptor[written];
            Array.Copy(descriptors, trimmed, written);
            return trimmed;
        }

        private static bool ImportAllProperties<TInstance>(
            TInstance instance,
            string typeId,
            DspJsonValue properties,
            string nodeName,
            List<DspGraphJsonError> errors,
            Func<TInstance, string, DspJsonValue, string, List<DspGraphJsonError>, bool> importProperty
        )
        {
            if (properties == null || properties.IsNull)
            {
                return true;
            }

            if (!properties.IsObject)
            {
                errors.Add(new DspGraphJsonError(nodeName, $"\"properties\" for type \"{typeId}\" must be a JSON object."));
                return false;
            }

            bool ok = true;
            foreach (KeyValuePair<string, DspJsonValue> entry in properties.ObjectEntries)
            {
                if (!importProperty(instance, entry.Key, entry.Value, nodeName, errors))
                {
                    ok = false;
                }
            }

            return ok;
        }

        private static bool ReadFloat(DspJsonValue value, string key, string nodeName, List<DspGraphJsonError> errors, Action<float> apply)
        {
            if (!value.TryGetSingle(out float parsed))
            {
                errors.Add(new DspGraphJsonError(nodeName, $"Property \"{key}\" must be a finite number."));
                return false;
            }

            apply(parsed);
            return true;
        }

        private static bool ReadInt(DspJsonValue value, string key, string nodeName, List<DspGraphJsonError> errors, Action<int> apply)
        {
            if (!value.TryGetInt32(out int parsed))
            {
                errors.Add(new DspGraphJsonError(nodeName, $"Property \"{key}\" must be an integer."));
                return false;
            }

            apply(parsed);
            return true;
        }

        private static bool ReadBool(DspJsonValue value, string key, string nodeName, List<DspGraphJsonError> errors, Action<bool> apply)
        {
            if (!value.IsBool)
            {
                errors.Add(new DspGraphJsonError(nodeName, $"Property \"{key}\" must be a boolean."));
                return false;
            }

            apply(value.BoolValue);
            return true;
        }

        private static bool ReadEnum<TEnum>(DspJsonValue value, string key, string nodeName, List<DspGraphJsonError> errors, Action<TEnum> apply)
            where TEnum : struct, Enum
        {
            if (!value.IsString || string.IsNullOrWhiteSpace(value.StringValue))
            {
                errors.Add(new DspGraphJsonError(nodeName, $"Property \"{key}\" must be a valid {typeof(TEnum).Name} name."));
                return false;
            }

            char first = value.StringValue[0];
            if (('0' <= first && first <= '9') || first == '-' || first == '+' || 0 <= value.StringValue.IndexOf(','))
            {
                errors.Add(new DspGraphJsonError(nodeName, $"Property \"{key}\" must be a single named {typeof(TEnum).Name} value, not \"{value.StringValue}\"."));
                return false;
            }

            if (string.Equals(value.StringValue, UnsetEnumName, StringComparison.OrdinalIgnoreCase))
            {
                errors.Add(new DspGraphJsonError(nodeName, $"Property \"{key}\" cannot use unset value \"Unknown\"."));
                return false;
            }

            if (!Enum.TryParse(value.StringValue, true, out TEnum parsed) || Convert.ToInt32(parsed, CultureInfo.InvariantCulture) == 0 || !Enum.IsDefined(typeof(TEnum), parsed))
            {
                errors.Add(new DspGraphJsonError(nodeName, $"Property \"{key}\" has unknown {typeof(TEnum).Name} value \"{value.StringValue}\"."));
                return false;
            }

            apply(parsed);
            return true;
        }

        private static bool ReadFloatArray(DspJsonValue value, string key, string nodeName, List<DspGraphJsonError> errors, out float[] result)
        {
            if (!value.IsArray)
            {
                errors.Add(new DspGraphJsonError(nodeName, $"Property \"{key}\" must be an array of finite numbers."));
                result = null;
                return false;
            }

            List<DspJsonValue> items = value.ArrayItems;
            float[] parsed = new float[items.Count];
            for (int index = 0; index < items.Count; ++index)
            {
                if (!items[index].TryGetSingle(out float element))
                {
                    errors.Add(new DspGraphJsonError(nodeName, $"Property \"{key}[{index}]\" must be a finite number."));
                    result = null;
                    return false;
                }

                parsed[index] = element;
            }

            result = parsed;
            return true;
        }

        private static bool ReadTones(DspJsonValue value, string key, string nodeName, List<DspGraphJsonError> errors, DspToneBank bank)
        {
            if (!value.IsArray)
            {
                errors.Add(new DspGraphJsonError(nodeName, $"Property \"{key}\" must be an array of objects with a \"ratio\" and an \"amplitude\"."));
                return false;
            }

            List<DspTone> tones = new(value.ArrayItems.Count);
            foreach (DspJsonValue item in value.ArrayItems)
            {
                if (
                    !item.IsObject
                    || item.ObjectEntries.Count != 2
                    || !item.TryGetProperty("ratio", out DspJsonValue ratio)
                    || !ratio.TryGetSingle(out float ratioValue)
                    || !item.TryGetProperty("amplitude", out DspJsonValue amplitude)
                    || !amplitude.TryGetSingle(out float amplitudeValue)
                )
                {
                    errors.Add(new DspGraphJsonError(nodeName, $"Property \"{key}[{tones.Count}]\" must hold only a finite \"ratio\" and a finite \"amplitude\"."));
                    return false;
                }

                tones.Add(new DspTone(ratioValue, amplitudeValue));
            }

            if (!bank.TrySetTones(tones.ToArray(), tones.Count))
            {
                errors.Add(
                    new DspGraphJsonError(
                        nodeName,
                        $"Property \"{key}\" must contain 1 to {DspToneBank.MaximumTones} tones with a ratio above 0 and an amplitude of at least 0, and one amplitude above 0."
                    )
                );
                return false;
            }

            return true;
        }

        private static bool UnknownProperty(string typeId, string key, string nodeName, List<DspGraphJsonError> errors)
        {
            errors.Add(new DspGraphJsonError(nodeName, $"Unknown property \"{key}\" for type \"{typeId}\"."));
            return false;
        }

        private static DspJsonValue FloatArray(float[] values, int count)
        {
            DspJsonValue array = DspJsonValue.Array();
            for (int index = 0; index < count; ++index)
            {
                array.Add(DspJsonValue.FromFloat(values[index]));
            }

            return array;
        }

        private static DspNodeDescriptor[] BuildDescriptors()
        {
            return new DspNodeDescriptor[]
            {
                // Structural nodes
                Structural(JunctionTypeId, "Junction"),
                Structural(ChainTypeId, "Effect Chain"),
                Structural(ModuleTypeId, "Module"),
                // Audio sources
                Source(
                    "source.ad-envelope",
                    () => new DspAdEnvelope(),
                    (s, obj) =>
                    {
                        obj.Set("attackSeconds", DspJsonValue.FromFloat(s.AttackSeconds));
                        obj.Set("decaySeconds", DspJsonValue.FromFloat(s.DecaySeconds));
                        obj.Set("curve", DspJsonValue.FromEnum(s.Curve));
                    },
                    (s, k, v, n, e) =>
                        string.Equals(k, "attackSeconds", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => s.AttackSeconds = x)
                        : string.Equals(k, "decaySeconds", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => s.DecaySeconds = x)
                        : string.Equals(k, "curve", StringComparison.Ordinal) ? ReadEnum<DspEnvelopeCurve>(v, k, n, e, x => s.Curve = x)
                        : UnknownProperty("source.ad-envelope", k, n, e)
                ),
                Source(
                    "source.dust",
                    () => new DspDust(),
                    (s, obj) =>
                    {
                        obj.Set("densityHz", DspJsonValue.FromFloat(s.DensityHz));
                        obj.Set("gain", DspJsonValue.FromFloat(s.Gain));
                        obj.Set("bipolar", DspJsonValue.FromBool(s.Bipolar));
                    },
                    (s, k, v, n, e) =>
                        string.Equals(k, "densityHz", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => s.DensityHz = x)
                        : string.Equals(k, "gain", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => s.Gain = x)
                        : string.Equals(k, "bipolar", StringComparison.Ordinal) ? ReadBool(v, k, n, e, x => s.Bipolar = x)
                        : UnknownProperty("source.dust", k, n, e)
                ),
                Source(
                    "source.fm-bell",
                    () => new DspFmBell(),
                    (s, obj) =>
                    {
                        obj.Set("baseFrequencyHz", DspJsonValue.FromFloat(s.BaseFrequencyHz));
                        obj.Set("modulatorRatio", DspJsonValue.FromFloat(s.ModulatorRatio));
                        obj.Set("modulationIndex", DspJsonValue.FromFloat(s.ModulationIndex));
                        obj.Set("decaySeconds", DspJsonValue.FromFloat(s.DecaySeconds));
                        obj.Set("indexDecaySeconds", DspJsonValue.FromFloat(s.IndexDecaySeconds));
                        obj.Set("velocity", DspJsonValue.FromFloat(s.Velocity));
                    },
                    (s, k, v, n, e) =>
                        string.Equals(k, "baseFrequencyHz", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => s.BaseFrequencyHz = x)
                        : string.Equals(k, "modulatorRatio", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => s.ModulatorRatio = x)
                        : string.Equals(k, "modulationIndex", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => s.ModulationIndex = x)
                        : string.Equals(k, "decaySeconds", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => s.DecaySeconds = x)
                        : string.Equals(k, "indexDecaySeconds", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => s.IndexDecaySeconds = x)
                        : string.Equals(k, "velocity", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => s.Velocity = x)
                        : UnknownProperty("source.fm-bell", k, n, e)
                ),
                Source(
                    "source.hi-hat",
                    () => new DspHiHat(),
                    (s, obj) =>
                    {
                        obj.Set("decaySeconds", DspJsonValue.FromFloat(s.DecaySeconds));
                        obj.Set("tone", DspJsonValue.FromFloat(s.Tone));
                        obj.Set("accent", DspJsonValue.FromFloat(s.Accent));
                    },
                    (s, k, v, n, e) =>
                        string.Equals(k, "decaySeconds", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => s.DecaySeconds = x)
                        : string.Equals(k, "tone", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => s.Tone = x)
                        : string.Equals(k, "accent", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => s.Accent = x)
                        : UnknownProperty("source.hi-hat", k, n, e)
                ),
                Source(
                    "source.karplus-string",
                    () => new DspKarplusString(),
                    (s, obj) =>
                    {
                        obj.Set("frequencyHz", DspJsonValue.FromFloat(s.FrequencyHz));
                        obj.Set("decaySeconds", DspJsonValue.FromFloat(s.DecaySeconds));
                        obj.Set("brightness", DspJsonValue.FromFloat(s.Brightness));
                        obj.Set("damping", DspJsonValue.FromFloat(s.Damping));
                        obj.Set("excitationDurationSeconds", DspJsonValue.FromFloat(s.ExcitationDurationSeconds));
                        obj.Set("velocity", DspJsonValue.FromFloat(s.Velocity));
                        obj.Set("feedback", DspJsonValue.FromFloat(s.Feedback));
                    },
                    (s, k, v, n, e) =>
                        string.Equals(k, "frequencyHz", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => s.FrequencyHz = x)
                        : string.Equals(k, "decaySeconds", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => s.DecaySeconds = x)
                        : string.Equals(k, "brightness", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => s.Brightness = x)
                        : string.Equals(k, "damping", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => s.Damping = x)
                        : string.Equals(k, "excitationDurationSeconds", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => s.ExcitationDurationSeconds = x)
                        : string.Equals(k, "velocity", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => s.Velocity = x)
                        : string.Equals(k, "feedback", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => s.Feedback = x)
                        : UnknownProperty("source.karplus-string", k, n, e)
                ),
                Source(
                    "source.kick-drum",
                    () => new DspKickDrum(),
                    (s, obj) =>
                    {
                        obj.Set("frequencyHz", DspJsonValue.FromFloat(s.FrequencyHz));
                        obj.Set("startFrequencyHz", DspJsonValue.FromFloat(s.StartFrequencyHz));
                        obj.Set("pitchDecaySeconds", DspJsonValue.FromFloat(s.PitchDecaySeconds));
                        obj.Set("decaySeconds", DspJsonValue.FromFloat(s.DecaySeconds));
                        obj.Set("tone", DspJsonValue.FromFloat(s.Tone));
                        obj.Set("click", DspJsonValue.FromFloat(s.Click));
                        obj.Set("accent", DspJsonValue.FromFloat(s.Accent));
                    },
                    (s, k, v, n, e) =>
                        string.Equals(k, "frequencyHz", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => s.FrequencyHz = x)
                        : string.Equals(k, "startFrequencyHz", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => s.StartFrequencyHz = x)
                        : string.Equals(k, "pitchDecaySeconds", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => s.PitchDecaySeconds = x)
                        : string.Equals(k, "decaySeconds", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => s.DecaySeconds = x)
                        : string.Equals(k, "tone", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => s.Tone = x)
                        : string.Equals(k, "click", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => s.Click = x)
                        : string.Equals(k, "accent", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => s.Accent = x)
                        : UnknownProperty("source.kick-drum", k, n, e)
                ),
                Source(
                    "source.noise",
                    () => new DspNoise(),
                    (s, obj) =>
                    {
                        obj.Set("color", DspJsonValue.FromEnum(s.Color));
                        obj.Set("gain", DspJsonValue.FromFloat(s.Gain));
                    },
                    (s, k, v, n, e) =>
                        string.Equals(k, "color", StringComparison.Ordinal) ? ReadEnum<DspNoiseColor>(v, k, n, e, x => s.Color = x)
                        : string.Equals(k, "gain", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => s.Gain = x)
                        : UnknownProperty("source.noise", k, n, e)
                ),
                Source(
                    "source.particle",
                    () => new DspParticle(),
                    (s, obj) =>
                    {
                        obj.Set("densityHz", DspJsonValue.FromFloat(s.DensityHz));
                        obj.Set("baseFrequencyHz", DspJsonValue.FromFloat(s.BaseFrequencyHz));
                        obj.Set("spreadSemitones", DspJsonValue.FromFloat(s.SpreadSemitones));
                        obj.Set("randomRateHz", DspJsonValue.FromFloat(s.RandomRateHz));
                        obj.Set("resonance", DspJsonValue.FromFloat(s.Resonance));
                        obj.Set("gain", DspJsonValue.FromFloat(s.Gain));
                    },
                    (s, k, v, n, e) =>
                        string.Equals(k, "densityHz", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => s.DensityHz = x)
                        : string.Equals(k, "baseFrequencyHz", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => s.BaseFrequencyHz = x)
                        : string.Equals(k, "spreadSemitones", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => s.SpreadSemitones = x)
                        : string.Equals(k, "randomRateHz", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => s.RandomRateHz = x)
                        : string.Equals(k, "resonance", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => s.Resonance = x)
                        : string.Equals(k, "gain", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => s.Gain = x)
                        : UnknownProperty("source.particle", k, n, e)
                ),
                Source(
                    "source.oscillator",
                    () => new DspPolyBlepOscillator(),
                    (s, obj) =>
                    {
                        obj.Set("waveform", DspJsonValue.FromEnum(s.Waveform));
                        obj.Set("frequencyHz", DspJsonValue.FromFloat(s.FrequencyHz));
                        obj.Set("pulseWidth", DspJsonValue.FromFloat(s.PulseWidth));
                        obj.Set("gain", DspJsonValue.FromFloat(s.Gain));
                    },
                    (s, k, v, n, e) =>
                        string.Equals(k, "waveform", StringComparison.Ordinal) ? ReadEnum<DspWaveform>(v, k, n, e, x => s.Waveform = x)
                        : string.Equals(k, "frequencyHz", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => s.FrequencyHz = x)
                        : string.Equals(k, "pulseWidth", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => s.PulseWidth = x)
                        : string.Equals(k, "gain", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => s.Gain = x)
                        : UnknownProperty("source.oscillator", k, n, e)
                ),
                Source(
                    "source.tone-bank",
                    () => new DspToneBank(),
                    (s, obj) =>
                    {
                        obj.Set("waveform", DspJsonValue.FromEnum(s.Waveform));
                        obj.Set("baseFrequencyHz", DspJsonValue.FromFloat(s.BaseFrequencyHz));
                        obj.Set("pulseWidth", DspJsonValue.FromFloat(s.PulseWidth));
                        obj.Set("gain", DspJsonValue.FromFloat(s.Gain));
                        DspJsonValue tones = DspJsonValue.Array();
                        foreach (DspTone tone in s.CopyTones())
                        {
                            DspJsonValue item = DspJsonValue.Object();
                            item.Set("ratio", DspJsonValue.FromFloat(tone.Ratio));
                            item.Set("amplitude", DspJsonValue.FromFloat(tone.Amplitude));
                            tones.Add(item);
                        }

                        obj.Set("tones", tones);
                        obj.Set("detuneCents", DspJsonValue.FromFloat(s.DetuneCents));
                        obj.Set("driftDepth", DspJsonValue.FromFloat(s.DriftDepth));
                        obj.Set("driftSeconds", DspJsonValue.FromFloat(s.DriftSeconds));
                        obj.Set("stereoWidth", DspJsonValue.FromFloat(s.StereoWidth));
                    },
                    (s, k, v, n, e) =>
                        string.Equals(k, "waveform", StringComparison.Ordinal) ? ReadEnum<DspWaveform>(v, k, n, e, x => s.Waveform = x)
                        : string.Equals(k, "baseFrequencyHz", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => s.BaseFrequencyHz = x)
                        : string.Equals(k, "pulseWidth", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => s.PulseWidth = x)
                        : string.Equals(k, "gain", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => s.Gain = x)
                        : string.Equals(k, "tones", StringComparison.Ordinal) ? ReadTones(v, k, n, e, s)
                        : string.Equals(k, "detuneCents", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => s.DetuneCents = x)
                        : string.Equals(k, "driftDepth", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => s.DriftDepth = x)
                        : string.Equals(k, "driftSeconds", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => s.DriftSeconds = x)
                        : string.Equals(k, "stereoWidth", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => s.StereoWidth = x)
                        : UnknownProperty("source.tone-bank", k, n, e)
                ),
                Source(
                    "source.resonator-bank",
                    () => new DspResonatorBank(),
                    (s, obj) =>
                    {
                        obj.Set("modeCount", DspJsonValue.FromInt(s.ModeCount));
                        obj.Set("baseFrequencyHz", DspJsonValue.FromFloat(s.BaseFrequencyHz));
                        obj.Set("ratioSet", DspJsonValue.FromEnum(s.RatioSet));
                        if (s.UsesCustomRatios)
                        {
                            float[] ratios = new float[s.ModeCount];
                            int copied = s.CopyModeRatios(ratios);
                            obj.Set("customRatios", FloatArray(ratios, copied));
                        }

                        obj.Set("decaySeconds", DspJsonValue.FromFloat(s.DecaySeconds));
                        obj.Set("brightnessTilt", DspJsonValue.FromFloat(s.BrightnessTilt));
                        obj.Set("dampingSpread", DspJsonValue.FromFloat(s.DampingSpread));
                        obj.Set("excitation", DspJsonValue.FromEnum(s.Excitation));
                        obj.Set("excitationDurationSeconds", DspJsonValue.FromFloat(s.ExcitationDurationSeconds));
                        obj.Set("velocity", DspJsonValue.FromFloat(s.Velocity));
                    },
                    (s, k, v, n, e) =>
                    {
                        if (string.Equals(k, "modeCount", StringComparison.Ordinal))
                        {
                            return ReadInt(v, k, n, e, x => s.ModeCount = x);
                        }

                        if (string.Equals(k, "baseFrequencyHz", StringComparison.Ordinal))
                        {
                            return ReadFloat(v, k, n, e, x => s.BaseFrequencyHz = x);
                        }

                        if (string.Equals(k, "ratioSet", StringComparison.Ordinal))
                        {
                            return ReadEnum<DspResonatorRatioSet>(v, k, n, e, x =>
                            {
                                if (!s.UsesCustomRatios)
                                {
                                    s.RatioSet = x;
                                }
                            });
                        }

                        if (string.Equals(k, "customRatios", StringComparison.Ordinal))
                        {
                            if (!ReadFloatArray(v, k, n, e, out float[] ratios))
                            {
                                return false;
                            }

                            if (!s.TrySetCustomRatios(ratios))
                            {
                                e.Add(new DspGraphJsonError(n, "Property \"customRatios\" must contain positive finite ratios."));
                                return false;
                            }

                            return true;
                        }

                        if (string.Equals(k, "decaySeconds", StringComparison.Ordinal))
                        {
                            return ReadFloat(v, k, n, e, x => s.DecaySeconds = x);
                        }

                        if (string.Equals(k, "brightnessTilt", StringComparison.Ordinal))
                        {
                            return ReadFloat(v, k, n, e, x => s.BrightnessTilt = x);
                        }

                        if (string.Equals(k, "dampingSpread", StringComparison.Ordinal))
                        {
                            return ReadFloat(v, k, n, e, x => s.DampingSpread = x);
                        }

                        if (string.Equals(k, "excitation", StringComparison.Ordinal))
                        {
                            return ReadEnum<DspResonatorExcitation>(v, k, n, e, x => s.Excitation = x);
                        }

                        if (string.Equals(k, "excitationDurationSeconds", StringComparison.Ordinal))
                        {
                            return ReadFloat(v, k, n, e, x => s.ExcitationDurationSeconds = x);
                        }

                        if (string.Equals(k, "velocity", StringComparison.Ordinal))
                        {
                            return ReadFloat(v, k, n, e, x => s.Velocity = x);
                        }

                        return UnknownProperty("source.resonator-bank", k, n, e);
                    }
                ),
                Source(
                    "source.snare-drum",
                    () => new DspSnareDrum(),
                    (s, obj) =>
                    {
                        obj.Set("frequencyHz", DspJsonValue.FromFloat(s.FrequencyHz));
                        obj.Set("decaySeconds", DspJsonValue.FromFloat(s.DecaySeconds));
                        obj.Set("snappy", DspJsonValue.FromFloat(s.Snappy));
                        obj.Set("tone", DspJsonValue.FromFloat(s.Tone));
                        obj.Set("accent", DspJsonValue.FromFloat(s.Accent));
                    },
                    (s, k, v, n, e) =>
                        string.Equals(k, "frequencyHz", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => s.FrequencyHz = x)
                        : string.Equals(k, "decaySeconds", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => s.DecaySeconds = x)
                        : string.Equals(k, "snappy", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => s.Snappy = x)
                        : string.Equals(k, "tone", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => s.Tone = x)
                        : string.Equals(k, "accent", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => s.Accent = x)
                        : UnknownProperty("source.snare-drum", k, n, e)
                ),
                Source(
                    "source.thud",
                    () => new DspThud(),
                    (s, obj) =>
                    {
                        obj.Set("frequencyHz", DspJsonValue.FromFloat(s.FrequencyHz));
                        obj.Set("startFrequencyHz", DspJsonValue.FromFloat(s.StartFrequencyHz));
                        obj.Set("pitchDecaySeconds", DspJsonValue.FromFloat(s.PitchDecaySeconds));
                        obj.Set("decaySeconds", DspJsonValue.FromFloat(s.DecaySeconds));
                        obj.Set("clickAmount", DspJsonValue.FromFloat(s.ClickAmount));
                        obj.Set("clickDurationSeconds", DspJsonValue.FromFloat(s.ClickDurationSeconds));
                        obj.Set("velocity", DspJsonValue.FromFloat(s.Velocity));
                    },
                    (s, k, v, n, e) =>
                        string.Equals(k, "frequencyHz", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => s.FrequencyHz = x)
                        : string.Equals(k, "startFrequencyHz", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => s.StartFrequencyHz = x)
                        : string.Equals(k, "pitchDecaySeconds", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => s.PitchDecaySeconds = x)
                        : string.Equals(k, "decaySeconds", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => s.DecaySeconds = x)
                        : string.Equals(k, "clickAmount", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => s.ClickAmount = x)
                        : string.Equals(k, "clickDurationSeconds", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => s.ClickDurationSeconds = x)
                        : string.Equals(k, "velocity", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => s.Velocity = x)
                        : UnknownProperty("source.thud", k, n, e)
                ),
                // Control sources
                Source(
                    "source.chance",
                    () => new DspChance(),
                    (s, obj) =>
                    {
                        obj.Set("mode", DspJsonValue.FromEnum(s.Mode));
                        obj.Set("probability", DspJsonValue.FromFloat(s.Probability));
                        obj.Set("pityStep", DspJsonValue.FromFloat(s.PityStep));
                        obj.Set("pityMaxMisses", DspJsonValue.FromInt(s.PityMaxMisses));
                        obj.Set("holdResult", DspJsonValue.FromBool(s.HoldResult));
                    },
                    (s, k, v, n, e) =>
                        string.Equals(k, "mode", StringComparison.Ordinal) ? ReadEnum<DspChanceMode>(v, k, n, e, x => s.Mode = x)
                        : string.Equals(k, "probability", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => s.Probability = x)
                        : string.Equals(k, "pityStep", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => s.PityStep = x)
                        : string.Equals(k, "pityMaxMisses", StringComparison.Ordinal) ? ReadInt(v, k, n, e, x => s.PityMaxMisses = x)
                        : string.Equals(k, "holdResult", StringComparison.Ordinal) ? ReadBool(v, k, n, e, x => s.HoldResult = x)
                        : UnknownProperty("source.chance", k, n, e)
                ),
                Source(
                    "source.clock",
                    () => new DspClock(),
                    (s, obj) =>
                    {
                        obj.Set("bpm", DspJsonValue.FromFloat(s.Bpm));
                        obj.Set("secondsPerPulse", DspJsonValue.FromFloat(s.SecondsPerPulse));
                        obj.Set("division", DspJsonValue.FromInt(s.Division));
                        obj.Set("pulseWidth", DspJsonValue.FromFloat(s.PulseWidth));
                    },
                    (s, k, v, n, e) =>
                        string.Equals(k, "bpm", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => s.Bpm = x)
                        : string.Equals(k, "secondsPerPulse", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => s.SecondsPerPulse = x)
                        : string.Equals(k, "division", StringComparison.Ordinal) ? ReadInt(v, k, n, e, x => s.Division = x)
                        : string.Equals(k, "pulseWidth", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => s.PulseWidth = x)
                        : UnknownProperty("source.clock", k, n, e)
                ),
                Source(
                    "source.drift",
                    () => new DspDrift(),
                    (s, obj) =>
                    {
                        obj.Set("center", DspJsonValue.FromFloat(s.Center));
                        obj.Set("speed", DspJsonValue.FromFloat(s.Speed));
                        obj.Set("memorySeconds", DspJsonValue.FromFloat(s.MemorySeconds));
                        obj.Set("octaves", DspJsonValue.FromInt(s.Octaves));
                        obj.Set("lacunarity", DspJsonValue.FromInt(s.Lacunarity));
                        obj.Set("persistence", DspJsonValue.FromFloat(s.Persistence));
                        obj.Set("fractalAmount", DspJsonValue.FromFloat(s.FractalAmount));
                        obj.Set("loopPeriodSeconds", DspJsonValue.FromFloat(s.LoopPeriodSeconds));
                    },
                    (s, k, v, n, e) =>
                        string.Equals(k, "center", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => s.Center = x)
                        : string.Equals(k, "speed", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => s.Speed = x)
                        : string.Equals(k, "memorySeconds", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => s.MemorySeconds = x)
                        : string.Equals(k, "octaves", StringComparison.Ordinal) ? ReadInt(v, k, n, e, x => s.Octaves = x)
                        : string.Equals(k, "lacunarity", StringComparison.Ordinal) ? ReadInt(v, k, n, e, x => s.Lacunarity = x)
                        : string.Equals(k, "persistence", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => s.Persistence = x)
                        : string.Equals(k, "fractalAmount", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => s.FractalAmount = x)
                        : string.Equals(k, "loopPeriodSeconds", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => s.LoopPeriodSeconds = x)
                        : UnknownProperty("source.drift", k, n, e)
                ),
                Source(
                    "source.lfo",
                    () => new DspLfo(),
                    (s, obj) =>
                    {
                        obj.Set("waveform", DspJsonValue.FromEnum(s.Waveform));
                        obj.Set("frequencyHz", DspJsonValue.FromFloat(s.FrequencyHz));
                        obj.Set("tempoSync", DspJsonValue.FromBool(s.TempoSync));
                        obj.Set("tempoBpm", DspJsonValue.FromFloat(s.TempoBpm));
                        obj.Set("beatsPerCycle", DspJsonValue.FromFloat(s.BeatsPerCycle));
                        obj.Set("phaseOffset", DspJsonValue.FromFloat(s.PhaseOffset));
                        obj.Set("depth", DspJsonValue.FromFloat(s.Depth));
                        obj.Set("offset", DspJsonValue.FromFloat(s.Offset));
                    },
                    (s, k, v, n, e) =>
                        string.Equals(k, "waveform", StringComparison.Ordinal) ? ReadEnum<DspLfoWaveform>(v, k, n, e, x => s.Waveform = x)
                        : string.Equals(k, "frequencyHz", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => s.FrequencyHz = x)
                        : string.Equals(k, "tempoSync", StringComparison.Ordinal) ? ReadBool(v, k, n, e, x => s.TempoSync = x)
                        : string.Equals(k, "tempoBpm", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => s.TempoBpm = x)
                        : string.Equals(k, "beatsPerCycle", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => s.BeatsPerCycle = x)
                        : string.Equals(k, "phaseOffset", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => s.PhaseOffset = x)
                        : string.Equals(k, "depth", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => s.Depth = x)
                        : string.Equals(k, "offset", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => s.Offset = x)
                        : UnknownProperty("source.lfo", k, n, e)
                ),
                SourceWithObjectImport(
                    "source.pick",
                    () => new DspPick(),
                    (s, obj) =>
                    {
                        obj.Set("temperature", DspJsonValue.FromFloat(s.Temperature));
                        if (0 < s.ChoiceCount)
                        {
                            DspJsonValue weights = DspJsonValue.Array();
                            DspJsonValue values = DspJsonValue.Array();
                            for (int i = 0; i < s.ChoiceCount; ++i)
                            {
                                weights.Add(DspJsonValue.FromFloat(s.GetChoiceWeight(i)));
                                values.Add(DspJsonValue.FromFloat(s.GetChoiceValue(i)));
                            }

                            obj.Set("weights", weights);
                            obj.Set("values", values);
                        }
                    },
                    ImportPickProperties
                ),
                Source(
                    "source.quantizer",
                    () => new DspQuantizer(),
                    (s, obj) =>
                    {
                        obj.Set("inputSemitones", DspJsonValue.FromFloat(s.InputSemitones));
                        obj.Set("baseSemitones", DspJsonValue.FromFloat(s.BaseSemitones));
                        DspJsonValue scale = DspJsonValue.Array();
                        for (int i = 0; i < s.ScaleCount; ++i)
                        {
                            scale.Add(DspJsonValue.FromFloat(s.GetScaleNote(i)));
                        }

                        obj.Set("scale", scale);
                    },
                    (s, k, v, n, e) =>
                    {
                        if (string.Equals(k, "inputSemitones", StringComparison.Ordinal))
                        {
                            return ReadFloat(v, k, n, e, x => s.InputSemitones = x);
                        }

                        if (string.Equals(k, "baseSemitones", StringComparison.Ordinal))
                        {
                            return ReadFloat(v, k, n, e, x => s.BaseSemitones = x);
                        }

                        if (string.Equals(k, "scale", StringComparison.Ordinal))
                        {
                            if (!ReadFloatArray(v, k, n, e, out float[] notes))
                            {
                                return false;
                            }

                            if (!s.TrySetScale(notes, notes.Length))
                            {
                                e.Add(new DspGraphJsonError(n, $"Property \"scale\" must contain 1 to {DspQuantizer.MaximumScaleNotes} finite semitone values."));
                                return false;
                            }

                            return true;
                        }

                        return UnknownProperty("source.quantizer", k, n, e);
                    }
                ),
                Source(
                    "source.sample-hold",
                    () => new DspSampleHold(),
                    (s, obj) =>
                    {
                        obj.Set("inputValue", DspJsonValue.FromFloat(s.InputValue));
                        obj.Set("rateHz", DspJsonValue.FromFloat(s.RateHz));
                        obj.Set("minimumValue", DspJsonValue.FromFloat(s.MinimumValue));
                        obj.Set("maximumValue", DspJsonValue.FromFloat(s.MaximumValue));
                        obj.Set("useRandomInput", DspJsonValue.FromBool(s.UseRandomInput));
                        obj.Set("slewSeconds", DspJsonValue.FromFloat(s.SlewSeconds));
                    },
                    (s, k, v, n, e) =>
                        string.Equals(k, "inputValue", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => s.InputValue = x)
                        : string.Equals(k, "rateHz", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => s.RateHz = x)
                        : string.Equals(k, "minimumValue", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => s.MinimumValue = x)
                        : string.Equals(k, "maximumValue", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => s.MaximumValue = x)
                        : string.Equals(k, "useRandomInput", StringComparison.Ordinal) ? ReadBool(v, k, n, e, x => s.UseRandomInput = x)
                        : string.Equals(k, "slewSeconds", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => s.SlewSeconds = x)
                        : UnknownProperty("source.sample-hold", k, n, e)
                ),
                Source(
                    "source.step-sequencer",
                    () => new DspStepSequencer(),
                    (s, obj) =>
                    {
                        obj.Set("minimumValue", DspJsonValue.FromFloat(s.MinimumValue));
                        obj.Set("maximumValue", DspJsonValue.FromFloat(s.MaximumValue));
                        obj.Set("outputMode", DspJsonValue.FromEnum(s.OutputMode));
                        obj.Set("gatePulseFrames", DspJsonValue.FromInt(s.GatePulseFrames));
                        DspJsonValue steps = DspJsonValue.Array();
                        for (int i = 0; i < s.StepCount; ++i)
                        {
                            steps.Add(DspJsonValue.FromFloat(s.GetStep(i)));
                        }

                        obj.Set("steps", steps);
                    },
                    (s, k, v, n, e) =>
                    {
                        if (string.Equals(k, "minimumValue", StringComparison.Ordinal))
                        {
                            return ReadFloat(v, k, n, e, x => s.MinimumValue = x);
                        }

                        if (string.Equals(k, "maximumValue", StringComparison.Ordinal))
                        {
                            return ReadFloat(v, k, n, e, x => s.MaximumValue = x);
                        }

                        if (string.Equals(k, "outputMode", StringComparison.Ordinal))
                        {
                            return ReadEnum<DspStepSequencerOutputMode>(v, k, n, e, x => s.OutputMode = x);
                        }

                        if (string.Equals(k, "gatePulseFrames", StringComparison.Ordinal))
                        {
                            return ReadInt(v, k, n, e, x => s.GatePulseFrames = x);
                        }

                        if (string.Equals(k, "steps", StringComparison.Ordinal))
                        {
                            if (!ReadFloatArray(v, k, n, e, out float[] steps))
                            {
                                return false;
                            }

                            if (!s.TrySetSteps(steps, steps.Length))
                            {
                                e.Add(new DspGraphJsonError(n, $"Property \"steps\" must contain 1 to {DspStepSequencer.MaximumSteps} finite values."));
                                return false;
                            }

                            return true;
                        }

                        return UnknownProperty("source.step-sequencer", k, n, e);
                    }
                ),
                // Effects
                Effect(
                    "effect.bit-crusher",
                    () => new DspBitCrusher(),
                    (fx, obj) =>
                    {
                        obj.Set("bits", DspJsonValue.FromInt(fx.Bits));
                        obj.Set("rateReduction", DspJsonValue.FromInt(fx.RateReduction));
                    },
                    (fx, k, v, n, e) =>
                        string.Equals(k, "bits", StringComparison.Ordinal) ? ReadInt(v, k, n, e, x => fx.Bits = x)
                        : string.Equals(k, "rateReduction", StringComparison.Ordinal) ? ReadInt(v, k, n, e, x => fx.RateReduction = x)
                        : UnknownProperty("effect.bit-crusher", k, n, e)
                ),
                Effect(
                    "effect.chorus",
                    () => new DspChorus(),
                    (fx, obj) =>
                    {
                        obj.Set("rateHertz", DspJsonValue.FromFloat(fx.RateHertz));
                        obj.Set("depthSeconds", DspJsonValue.FromFloat(fx.DepthSeconds));
                        obj.Set("mix", DspJsonValue.FromFloat(fx.Mix));
                    },
                    (fx, k, v, n, e) =>
                        string.Equals(k, "rateHertz", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => fx.RateHertz = x)
                        : string.Equals(k, "depthSeconds", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => fx.DepthSeconds = x)
                        : string.Equals(k, "mix", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => fx.Mix = x)
                        : UnknownProperty("effect.chorus", k, n, e)
                ),
                Effect(
                    "effect.compressor",
                    () => new DspCompressor(),
                    (fx, obj) =>
                    {
                        obj.Set("thresholdDecibels", DspJsonValue.FromFloat(fx.ThresholdDecibels));
                        obj.Set("ratio", DspJsonValue.FromFloat(fx.Ratio));
                        obj.Set("attackSeconds", DspJsonValue.FromFloat(fx.AttackSeconds));
                        obj.Set("releaseSeconds", DspJsonValue.FromFloat(fx.ReleaseSeconds));
                        obj.Set("makeupDecibels", DspJsonValue.FromFloat(fx.MakeupDecibels));
                    },
                    (fx, k, v, n, e) =>
                        string.Equals(k, "thresholdDecibels", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => fx.ThresholdDecibels = x)
                        : string.Equals(k, "ratio", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => fx.Ratio = x)
                        : string.Equals(k, "attackSeconds", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => fx.AttackSeconds = x)
                        : string.Equals(k, "releaseSeconds", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => fx.ReleaseSeconds = x)
                        : string.Equals(k, "makeupDecibels", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => fx.MakeupDecibels = x)
                        : UnknownProperty("effect.compressor", k, n, e)
                ),
                Effect(
                    "effect.delay",
                    () => new DspDelay(),
                    (fx, obj) =>
                    {
                        obj.Set("delaySeconds", DspJsonValue.FromFloat(fx.DelaySeconds));
                        obj.Set("feedback", DspJsonValue.FromFloat(fx.Feedback));
                        obj.Set("echoLevel", DspJsonValue.FromFloat(fx.EchoLevel));
                    },
                    (fx, k, v, n, e) =>
                        string.Equals(k, "delaySeconds", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => fx.DelaySeconds = x)
                        : string.Equals(k, "feedback", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => fx.Feedback = x)
                        : string.Equals(k, "echoLevel", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => fx.EchoLevel = x)
                        : UnknownProperty("effect.delay", k, n, e)
                ),
                Effect(
                    "effect.distortion",
                    () => new DspDistortion(),
                    (fx, obj) =>
                    {
                        obj.Set("drive", DspJsonValue.FromFloat(fx.Drive));
                        obj.Set("toneHz", DspJsonValue.FromFloat(fx.ToneHz));
                    },
                    (fx, k, v, n, e) =>
                        string.Equals(k, "drive", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => fx.Drive = x)
                        : string.Equals(k, "toneHz", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => fx.ToneHz = x)
                        : UnknownProperty("effect.distortion", k, n, e)
                ),
                Effect(
                    "effect.filter",
                    () => new DspFilter(),
                    (fx, obj) =>
                    {
                        obj.Set("mode", DspJsonValue.FromEnum(fx.Mode));
                        obj.Set("frequencyHz", DspJsonValue.FromFloat(fx.FrequencyHz));
                        obj.Set("quality", DspJsonValue.FromFloat(fx.Quality));
                        obj.Set("peakDecibels", DspJsonValue.FromFloat(fx.PeakDecibels));
                    },
                    (fx, k, v, n, e) =>
                        string.Equals(k, "mode", StringComparison.Ordinal) ? ReadEnum<DspFilterMode>(v, k, n, e, x => fx.Mode = x)
                        : string.Equals(k, "frequencyHz", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => fx.FrequencyHz = x)
                        : string.Equals(k, "quality", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => fx.Quality = x)
                        : string.Equals(k, "peakDecibels", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => fx.PeakDecibels = x)
                        : UnknownProperty("effect.filter", k, n, e)
                ),
                Effect(
                    "effect.limiter",
                    () => new DspLimiter(),
                    (fx, obj) =>
                    {
                        obj.Set("ceiling", DspJsonValue.FromFloat(fx.Ceiling));
                        obj.Set("lookaheadSeconds", DspJsonValue.FromFloat(fx.LookaheadSeconds));
                        obj.Set("releaseSeconds", DspJsonValue.FromFloat(fx.ReleaseSeconds));
                        // Written only when on, so a sample-peak limiter still loads in a version that refuses unknown keys.
                        if (fx.TruePeak)
                        {
                            obj.Set("truePeak", DspJsonValue.FromBool(true));
                        }
                    },
                    (fx, k, v, n, e) =>
                        string.Equals(k, "ceiling", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => fx.Ceiling = x)
                        : string.Equals(k, "lookaheadSeconds", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => fx.LookaheadSeconds = x)
                        : string.Equals(k, "releaseSeconds", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => fx.ReleaseSeconds = x)
                        : string.Equals(k, "truePeak", StringComparison.Ordinal) ? ReadBool(v, k, n, e, x => fx.TruePeak = x)
                        : UnknownProperty("effect.limiter", k, n, e)
                ),
                Effect(
                    "effect.noise-gate",
                    () => new DspNoiseGate(),
                    (fx, obj) =>
                    {
                        obj.Set("thresholdDecibels", DspJsonValue.FromFloat(fx.ThresholdDecibels));
                        obj.Set("attackSeconds", DspJsonValue.FromFloat(fx.AttackSeconds));
                        obj.Set("releaseSeconds", DspJsonValue.FromFloat(fx.ReleaseSeconds));
                    },
                    (fx, k, v, n, e) =>
                        string.Equals(k, "thresholdDecibels", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => fx.ThresholdDecibels = x)
                        : string.Equals(k, "attackSeconds", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => fx.AttackSeconds = x)
                        : string.Equals(k, "releaseSeconds", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => fx.ReleaseSeconds = x)
                        : UnknownProperty("effect.noise-gate", k, n, e)
                ),
                Effect(
                    "effect.phaser",
                    () => new DspPhaser(),
                    (fx, obj) =>
                    {
                        obj.Set("rateHertz", DspJsonValue.FromFloat(fx.RateHertz));
                        obj.Set("depth", DspJsonValue.FromFloat(fx.Depth));
                    },
                    (fx, k, v, n, e) =>
                        string.Equals(k, "rateHertz", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => fx.RateHertz = x)
                        : string.Equals(k, "depth", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => fx.Depth = x)
                        : UnknownProperty("effect.phaser", k, n, e)
                ),
                Effect(
                    "effect.pitch-shifter",
                    () => new DspPitchShifter(),
                    (fx, obj) =>
                    {
                        obj.Set("semitones", DspJsonValue.FromFloat(fx.Semitones));
                        obj.Set("windowSeconds", DspJsonValue.FromFloat(fx.WindowSeconds));
                    },
                    (fx, k, v, n, e) =>
                        string.Equals(k, "semitones", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => fx.Semitones = x)
                        : string.Equals(k, "windowSeconds", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => fx.WindowSeconds = x)
                        : UnknownProperty("effect.pitch-shifter", k, n, e)
                ),
                Effect(
                    "effect.reverb",
                    () => new DspReverb(),
                    (fx, obj) =>
                    {
                        obj.Set("decaySeconds", DspJsonValue.FromFloat(fx.DecaySeconds));
                        obj.Set("wetLevel", DspJsonValue.FromFloat(fx.WetLevel));
                    },
                    (fx, k, v, n, e) =>
                        string.Equals(k, "decaySeconds", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => fx.DecaySeconds = x)
                        : string.Equals(k, "wetLevel", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => fx.WetLevel = x)
                        : UnknownProperty("effect.reverb", k, n, e)
                ),
                Effect(
                    "effect.stereo-width",
                    () => new DspStereoWidth(),
                    (fx, obj) =>
                    {
                        obj.Set("width", DspJsonValue.FromFloat(fx.Width));
                    },
                    (fx, k, v, n, e) =>
                        string.Equals(k, "width", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => fx.Width = x) : UnknownProperty("effect.stereo-width", k, n, e)
                ),
                Effect(
                    "effect.tremolo",
                    () => new DspTremolo(),
                    (fx, obj) =>
                    {
                        obj.Set("rateHertz", DspJsonValue.FromFloat(fx.RateHertz));
                        obj.Set("depth", DspJsonValue.FromFloat(fx.Depth));
                    },
                    (fx, k, v, n, e) =>
                        string.Equals(k, "rateHertz", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => fx.RateHertz = x)
                        : string.Equals(k, "depth", StringComparison.Ordinal) ? ReadFloat(v, k, n, e, x => fx.Depth = x)
                        : UnknownProperty("effect.tremolo", k, n, e)
                ),
            };
        }
    }
}
