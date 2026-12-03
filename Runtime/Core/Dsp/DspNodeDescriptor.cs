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
        internal Action<object, DspJsonValue> ExportProperties { get; }
        internal Func<object, DspJsonValue, string, List<DspGraphJsonError>, bool> ImportProperties { get; }

        internal DspNodeDescriptor(
            string typeId,
            string displayName,
            DspNodeCategory category,
            DspPortKind outputKind,
            Type runtimeType,
            IReadOnlyList<DspParameterDescriptor> parameters,
            Func<DspSource> sourceFactory,
            Func<DspEffect> effectFactory,
            Action<object, DspJsonValue> exportProperties,
            Func<object, DspJsonValue, string, List<DspGraphJsonError>, bool> importProperties
        )
        {
            TypeId = typeId ?? string.Empty;
            DisplayName = string.IsNullOrWhiteSpace(displayName) ? TypeId : displayName;
            Category = category;
            OutputKind = outputKind;
            RuntimeType = runtimeType;
            Parameters = parameters ?? Array.Empty<DspParameterDescriptor>();
            SourceFactory = sourceFactory;
            EffectFactory = effectFactory;
            ExportProperties = exportProperties;
            ImportProperties = importProperties;
        }
    }
}
