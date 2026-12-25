namespace WallstopStudios.DxAudio
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Single-source-of-truth description of one DSP node or effect type registered in <see cref="DspNodeRegistry"/>:
    /// canonical schema type ID, display name, category, output kind, parameter descriptors, and JSON property codecs.
    /// </summary>
    public sealed class DspNodeDescriptor
    {
        private delegate bool ParameterReader(int index, out DspParameterDescriptor descriptor);

        /// <summary>The unit that the end of a key names, in any letter case. A key that is not here gets the unit of the parameter with the same key.</summary>
        private static readonly (string KeyEnd, string Unit)[] Units =
        {
            ("Hz", "Hz"),
            ("Hertz", "Hz"),
            ("Seconds", "s"),
            ("Decibels", "dB"),
            ("Semitones", "st"),
            ("Bpm", "BPM"),
            ("Frames", "frames"),
        };

        /// <summary>Canonical lowercase schema identifier (for example <c>source.oscillator</c>, <c>effect.filter</c>, <c>junction</c>).</summary>
        public string TypeId { get; }

        /// <summary>Human-readable label shown in the editor add-node menu and generated specification.</summary>
        public string DisplayName { get; }

        /// <summary>Functional category used to group editor menu entries and validate node roles.</summary>
        public DspNodeCategory Category { get; }

        /// <summary>Signal kind emitted by this node's output port.</summary>
        public DspPortKind OutputKind { get; }

        /// <summary>Concrete runtime <see cref="DspSource"/> or <see cref="DspEffect"/> type, or <see langword="null"/> for structural nodes.</summary>
        public Type RuntimeType { get; }

        /// <summary>Self-describing parameter descriptors exposed by this node type.</summary>
        public IReadOnlyList<DspParameterDescriptor> Parameters { get; }

        /// <summary>Whether this descriptor represents a <see cref="DspSource"/> generator (audio or control).</summary>
        public bool IsSource => Category == DspNodeCategory.AudioSource || Category == DspNodeCategory.ControlSource;

        /// <summary>Whether this descriptor represents a <see cref="DspEffect"/> stage for a chain node.</summary>
        public bool IsEffect => Category == DspNodeCategory.Effect;

        /// <summary>Whether this descriptor represents a structural graph node (<c>junction</c>, <c>chain</c>, or <c>module</c>).</summary>
        public bool IsStructural => Category == DspNodeCategory.Structural;

        internal Func<DspSource> SourceFactory { get; }
        internal Func<DspEffect> EffectFactory { get; }

        /// <summary>The settings a graph document holds for this node type, in the order export writes them.</summary>
        internal IReadOnlyList<DspJsonProperty> Properties => _properties;

        private readonly DspJsonProperty[] _properties;

        internal DspNodeDescriptor(string typeId, string displayName)
        {
            TypeId = typeId;
            DisplayName = displayName;
            Category = DspNodeCategory.Structural;
            OutputKind = DspPortKind.Audio;
            Parameters = Array.Empty<DspParameterDescriptor>();
            _properties = Array.Empty<DspJsonProperty>();
        }

        internal DspNodeDescriptor(string typeId, Func<DspSource> factory, DspJsonProperty[] properties)
        {
            DspSource prototype = factory();
            TypeId = typeId;
            DisplayName = prototype.DisplayName;
            Category = prototype.OutputKind == DspPortKind.Control ? DspNodeCategory.ControlSource : DspNodeCategory.AudioSource;
            OutputKind = prototype.OutputKind;
            RuntimeType = prototype.GetType();
            Parameters = ReadParameters(prototype.TryGetParameterDescriptor);
            SourceFactory = factory;
            _properties = properties;
        }

        internal DspNodeDescriptor(string typeId, Func<DspEffect> factory, DspJsonProperty[] properties)
        {
            DspEffect prototype = factory();
            TypeId = typeId;
            DisplayName = prototype.DisplayName;
            Category = DspNodeCategory.Effect;
            OutputKind = DspPortKind.Audio;
            RuntimeType = prototype.GetType();
            Parameters = ReadParameters(prototype.TryGetParameterDescriptor);
            EffectFactory = factory;
            _properties = properties;
        }

        private static DspParameterDescriptor[] ReadParameters(ParameterReader tryRead)
        {
            List<DspParameterDescriptor> parameters = new();
            while (tryRead(parameters.Count, out DspParameterDescriptor parameter))
            {
                parameters.Add(parameter);
            }

            return parameters.ToArray();
        }

        /// <summary>Makes a source or effect of this type with its defaults, or null for a structural node.</summary>
        internal object CreateNode()
        {
            return IsSource ? SourceFactory() : (object)EffectFactory?.Invoke();
        }

        /// <summary>Lists the settings for the specification, in the order export writes them.</summary>
        internal DspJsonValue DescribeProperties()
        {
            DspJsonValue entries = DspJsonValue.Array();
            foreach (DspJsonProperty property in _properties)
            {
                DspJsonValue entry = property.Describe(CreateNode());
                string unit = UnitOf(property.Key);
                if (unit.Length != 0)
                {
                    entry.Set("unit", DspJsonValue.FromString(unit));
                }

                entries.Add(entry);
            }

            return entries;
        }

        /// <summary>Writes the settings of <paramref name="node"/>, a source or effect of this type, to <paramref name="target"/>.</summary>
        internal void ExportProperties(object node, DspJsonValue target)
        {
            foreach (DspJsonProperty property in _properties)
            {
                DspJsonValue value = property.Write?.Invoke(node);
                if (value != null)
                {
                    target.Set(property.Key, value);
                }
            }
        }

        /// <summary>Applies <paramref name="properties"/> to a new <paramref name="node"/> of this type and adds an error for each one it refuses.</summary>
        internal bool ImportProperties(object node, DspJsonValue properties, string nodeName, List<DspGraphJsonError> errors)
        {
            if (properties == null || properties.IsNull)
            {
                return true;
            }

            if (!properties.IsObject)
            {
                errors.Add(new DspGraphJsonError(nodeName, $"\"properties\" for type \"{TypeId}\" must be a JSON object."));
                return false;
            }

            // The properties of a JSON object have no order, so apply them in the declared one.
            bool ok = true;
            foreach (DspJsonProperty property in _properties)
            {
                string requirement = properties.TryGetProperty(property.Key, out DspJsonValue value) ? property.Read(node, value) : null;
                if (requirement != null)
                {
                    errors.Add(new DspGraphJsonError(nodeName, $"Property \"{property.Key}\" {requirement}."));
                    ok = false;
                }
            }

            foreach (KeyValuePair<string, DspJsonValue> entry in properties.ObjectEntries)
            {
                if (!Array.Exists(_properties, property => string.Equals(property.Key, entry.Key, StringComparison.Ordinal)))
                {
                    errors.Add(new DspGraphJsonError(nodeName, $"Unknown property \"{entry.Key}\" for type \"{TypeId}\"."));
                    ok = false;
                }
            }

            return ok;
        }

        /// <summary>Returns the unit that <paramref name="key"/> ends in, or else that of the parameter with this key. Empty when there is none.</summary>
        private string UnitOf(string key)
        {
            foreach ((string keyEnd, string unit) in Units)
            {
                if (key.EndsWith(keyEnd, StringComparison.OrdinalIgnoreCase))
                {
                    return unit;
                }
            }

            foreach (DspParameterDescriptor parameter in Parameters)
            {
                if (string.Equals(parameter.Key, key, StringComparison.Ordinal))
                {
                    return parameter.UnitLabel;
                }
            }

            return string.Empty;
        }
    }
}
