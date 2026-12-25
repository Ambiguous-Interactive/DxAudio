namespace WallstopStudios.DxAudio
{
    using System;
    using System.Collections.Generic;

    /// <summary>One node inside an engine-free <see cref="DspModuleDefinition"/>: a junction, a chain, a source, or a nested module reference.</summary>
    public sealed class DspModuleNodeDefinition
    {
        /// <summary>Node identity within its owning module.</summary>
        public string Name { get; }

        /// <summary>Factory that creates a fresh <see cref="DspChain"/> for a chain node, or null.</summary>
        public Func<DspChain> ChainFactory { get; }

        /// <summary>Factory that creates a fresh <see cref="DspSource"/> for a source node, or null.</summary>
        public Func<DspSource> SourceFactory { get; }

        /// <summary>Referenced child module definition for a module node, or null.</summary>
        public DspModuleDefinition Module { get; }

        /// <summary>Per-instance knob overrides applied when <see cref="Module"/> flattens.</summary>
        public IReadOnlyList<DspKnobValue> KnobValues { get; }

        /// <summary>Whether this node generates audio or control signals from a <see cref="DspSource"/>.</summary>
        public bool IsSource => SourceFactory != null;

        /// <summary>Whether this node references a child <see cref="DspModuleDefinition"/>.</summary>
        public bool IsModule => Module != null;

        /// <summary>Whether this node carries an authored chain factory.</summary>
        public bool HasChain => ChainFactory != null;

        /// <summary>Whether more than one of chain, source, or module is assigned on this node.</summary>
        public bool HasConflictingPayload
        {
            get
            {
                int count = 0;
                if (ChainFactory != null)
                {
                    ++count;
                }

                if (SourceFactory != null)
                {
                    ++count;
                }

                if (Module != null)
                {
                    ++count;
                }

                return 1 < count;
            }
        }

        /// <summary>Tells why <see cref="SourceFactory"/> returned null, or null when the node cannot know.</summary>
        internal Func<string> SourceProblem { get; private set; }

        private DspModuleNodeDefinition(string name, Func<DspChain> chainFactory, Func<DspSource> sourceFactory, DspModuleDefinition module, IReadOnlyList<DspKnobValue> knobValues)
        {
            Name = name ?? string.Empty;
            ChainFactory = chainFactory;
            SourceFactory = sourceFactory;
            Module = module;
            KnobValues = knobValues ?? Array.Empty<DspKnobValue>();
        }

        /// <summary>Names <paramref name="node"/>, for an edge or a <see cref="DspParameterAddress"/>.</summary>
        public static implicit operator DspNodePath(DspModuleNodeDefinition node)
        {
            return node?.Name;
        }

        /// <summary>Creates a pass-through junction node.</summary>
        public static DspModuleNodeDefinition ForJunction(string name)
        {
            return new DspModuleNodeDefinition(name, null, null, null, null);
        }

        /// <summary>Creates a chain node backed by <paramref name="chainFactory"/>.</summary>
        public static DspModuleNodeDefinition ForChain(string name, Func<DspChain> chainFactory)
        {
            if (chainFactory == null)
            {
                throw new ArgumentNullException(nameof(chainFactory));
            }

            return new DspModuleNodeDefinition(name, chainFactory, null, null, null);
        }

        /// <summary>Creates a source node backed by <paramref name="sourceFactory"/>.</summary>
        public static DspModuleNodeDefinition ForSource(string name, Func<DspSource> sourceFactory)
        {
            if (sourceFactory == null)
            {
                throw new ArgumentNullException(nameof(sourceFactory));
            }

            return new DspModuleNodeDefinition(name, null, sourceFactory, null, null);
        }

        /// <summary>Creates a module reference node with optional per-instance knob overrides.</summary>
        public static DspModuleNodeDefinition ForModule(string name, DspModuleDefinition module, IReadOnlyList<DspKnobValue> knobValues = null)
        {
            if (module == null)
            {
                throw new ArgumentNullException(nameof(module));
            }

            return new DspModuleNodeDefinition(name, null, null, module, knobValues);
        }

        internal static DspModuleNodeDefinition CreateRaw(
            string name,
            Func<DspChain> chainFactory,
            Func<DspSource> sourceFactory,
            Func<string> sourceProblem,
            DspModuleDefinition module,
            IReadOnlyList<DspKnobValue> knobValues
        )
        {
            return new DspModuleNodeDefinition(name, chainFactory, sourceFactory, module, knobValues) { SourceProblem = sourceProblem };
        }
    }
}
