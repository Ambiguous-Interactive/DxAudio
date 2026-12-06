namespace WallstopStudios.DxAudio
{
    using System;
    using System.Collections.Generic;

    /// <summary>Engine-free reusable DSP graph definition that can be referenced as a module inside other graphs and flattened into a <see cref="DspGraph"/>.</summary>
    public sealed class DspModuleDefinition
    {
        /// <summary>Human-readable module name used in diagnostics and cycle chains.</summary>
        public string Name { get; }

        /// <summary>Reference identity used for ancestor cycle detection; defaults to this definition instance.</summary>
        public object Identity { get; }

        /// <summary>Authored nodes inside this module.</summary>
        public IReadOnlyList<DspModuleNodeDefinition> Nodes { get; }

        /// <summary>Authored audio and modulation edges inside this module.</summary>
        public IReadOnlyList<DspModuleEdgeDefinition> Edges { get; }

        /// <summary>Name of the external input node, or empty for a source-only module.</summary>
        public string InputNode { get; }

        /// <summary>Name of the output node.</summary>
        public string OutputNode { get; }

        /// <summary>Knobs exposed by this module for parent instances to override.</summary>
        public IReadOnlyList<DspExposedKnob> ExposedKnobs { get; }

        /// <summary>Optional loop length declared by this module.</summary>
        public DspLoopLength LoopLength { get; }

        internal IReadOnlyList<(string NodePath, string ParameterKey, float Value)> InitialParameters { get; set; } = Array.Empty<(string, string, float)>();

        public DspModuleDefinition(
            string name,
            IReadOnlyList<DspModuleNodeDefinition> nodes,
            IReadOnlyList<DspModuleEdgeDefinition> edges,
            string inputNode,
            string outputNode,
            IReadOnlyList<DspExposedKnob> exposedKnobs = null,
            object identity = null,
            DspLoopLength loopLength = new DspLoopLength()
        )
        {
            Name = string.IsNullOrWhiteSpace(name) ? "Module" : name;
            Identity = identity ?? this;
            Nodes = nodes ?? Array.Empty<DspModuleNodeDefinition>();
            Edges = edges ?? Array.Empty<DspModuleEdgeDefinition>();
            InputNode = inputNode ?? string.Empty;
            OutputNode = outputNode ?? string.Empty;
            ExposedKnobs = exposedKnobs ?? Array.Empty<DspExposedKnob>();
            LoopLength = loopLength;
        }
    }
}
