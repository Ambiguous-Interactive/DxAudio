namespace WallstopStudios.DxAudio
{
    /// <summary>One connection inside an engine-free <see cref="DspModuleDefinition"/>: either an audio edge or a control modulation wire.</summary>
    public sealed class DspModuleEdgeDefinition
    {
        /// <summary>Name of the source node.</summary>
        public string From { get; }

        /// <summary>Name of the target node.</summary>
        public string To { get; }

        /// <summary>Signal kind carried by this edge.</summary>
        public DspPortKind Kind { get; }

        /// <summary>Target parameter key for a control modulation edge, or empty for an audio edge.</summary>
        public string ParameterKey { get; }

        /// <summary>Multiplier applied to the control signal before adding <see cref="Offset"/>.</summary>
        public float Attenuator { get; }

        /// <summary>Offset added to the scaled control signal.</summary>
        public float Offset { get; }

        /// <summary>Zero-based chain effect index for a modulation target, or -1 to resolve automatically.</summary>
        public int TargetEffectIndex { get; }

        private DspModuleEdgeDefinition(string from, string to, DspPortKind kind, string parameterKey, float attenuator, float offset, int targetEffectIndex)
        {
            From = from ?? string.Empty;
            To = to ?? string.Empty;
            Kind = kind;
            ParameterKey = parameterKey ?? string.Empty;
            Attenuator = attenuator;
            Offset = offset;
            TargetEffectIndex = targetEffectIndex;
        }

        /// <summary>Creates an audio edge from <paramref name="from"/> to <paramref name="to"/>.</summary>
        public static DspModuleEdgeDefinition ForAudio(string from, string to)
        {
            return new DspModuleEdgeDefinition(from, to, DspPortKind.Audio, string.Empty, 1f, 0f, -1);
        }

        /// <summary>Creates a control modulation edge from <paramref name="from"/> to <paramref name="to"/> targeting <paramref name="parameterKey"/>.</summary>
        public static DspModuleEdgeDefinition ForModulation(string from, string to, string parameterKey, float attenuator = 1f, float offset = 0f, int targetEffectIndex = -1)
        {
            return new DspModuleEdgeDefinition(from, to, DspPortKind.Control, parameterKey, attenuator, offset, targetEffectIndex);
        }
    }
}
