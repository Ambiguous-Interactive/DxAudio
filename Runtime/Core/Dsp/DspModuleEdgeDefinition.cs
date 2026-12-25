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

        /// <summary>The parameter that a control modulation edge drives.</summary>
        internal DspParameterAddress Target => DspParameterAddress.OfEdge(To, ParameterKey, TargetEffectIndex);

        private DspModuleEdgeDefinition(DspNodePath from, in DspParameterAddress to, DspPortKind kind, float attenuator, float offset)
        {
            From = from.Text;
            To = to.Node.Text;
            Kind = kind;
            ParameterKey = to.Key;
            Attenuator = attenuator;
            Offset = offset;
            TargetEffectIndex = to.EffectIndex ?? -1;
        }

        /// <summary>Creates an audio edge. Pass two nodes of the module, or their names.</summary>
        public static DspModuleEdgeDefinition ForAudio(DspNodePath from, DspNodePath to)
        {
            return new DspModuleEdgeDefinition(from, new DspParameterAddress(to, null), DspPortKind.Audio, 1f, 0f);
        }

        /// <summary>Creates a control modulation edge, which drives the parameter <paramref name="to"/> from the control source <paramref name="from"/>.</summary>
        public static DspModuleEdgeDefinition ForModulation(DspNodePath from, in DspParameterAddress to, float attenuator = 1f, float offset = 0f)
        {
            return new DspModuleEdgeDefinition(from, to, DspPortKind.Control, attenuator, offset);
        }
    }
}
