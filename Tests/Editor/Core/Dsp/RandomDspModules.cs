namespace WallstopStudios.DxAudio.Tests.Dsp
{
    using System;
    using System.Collections.Generic;

    /// <summary>Random module trees over every registered node, for a comparison of two ways to render one graph.</summary>
    internal static class RandomDspModules
    {
        /// <summary>Makes a module with no input. Each factory gives equal nodes, so two flattened copies are equal.</summary>
        public static DspModuleDefinition Create(Random random, int depth, string name)
        {
            List<DspModuleNodeDefinition> nodes = new();
            List<DspModuleEdgeDefinition> edges = new();
            List<(string, string, float)> starts = new();
            List<(string Name, string Key, float Minimum, float Maximum, int Effect)> sockets = new();
            List<string> controls = new();
            List<string> audio = new();
            int sourceCount = 2 + random.Next(4);
            for (int index = 0; index < sourceCount; ++index)
            {
                DspNodeDescriptor descriptor = DspNodeRegistry.SourceNodes[random.Next(DspNodeRegistry.SourceNodes.Count)];
                int seed = random.Next();
                string node = "s" + index;
                nodes.Add(DspModuleNodeDefinition.ForSource(node, () => (DspSource)CreateRandomNode(descriptor, new Random(seed))));
                (descriptor.OutputKind == DspPortKind.Control ? controls : audio).Add(node);
                foreach (DspParameterDescriptor parameter in descriptor.Parameters)
                {
                    if (parameter.Kind == DspPortKind.Control && random.Next(4) == 0)
                    {
                        sockets.Add((node, parameter.Key, parameter.MinimumValue, parameter.MaximumValue, -1));
                    }

                    if (parameter.IsWriteOnly && random.Next(2) == 0)
                    {
                        starts.Add((node, parameter.Key, 1f));
                    }
                }
            }

            if (0 < depth)
            {
                nodes.Add(DspModuleNodeDefinition.ForModule("inner", Create(random, depth - 1, name + "x")));
                audio.Add("inner");
            }

            int effectCount = 1 + random.Next(3);
            int[] seeds = new int[effectCount];
            DspNodeDescriptor[] effects = new DspNodeDescriptor[effectCount];
            for (int index = 0; index < effectCount; ++index)
            {
                seeds[index] = random.Next();
                effects[index] = DspNodeRegistry.EffectNodes[random.Next(DspNodeRegistry.EffectNodes.Count)];
                foreach (DspParameterDescriptor parameter in effects[index].Parameters)
                {
                    if (parameter.Kind == DspPortKind.Control && random.Next(4) == 0)
                    {
                        sockets.Add(("fx", parameter.Key, parameter.MinimumValue, parameter.MaximumValue, index));
                    }
                }
            }

            nodes.Add(DspModuleNodeDefinition.ForChain("fx", () =>
                {
                    DspChain chain = new();
                    for (int index = 0; index < effectCount; ++index)
                    {
                        chain.Add((DspEffect)CreateRandomNode(effects[index], new Random(seeds[index])));
                    }

                    return chain;
                }));
            nodes.Add(DspModuleNodeDefinition.ForJunction("out"));
            nodes.Add(DspModuleNodeDefinition.ForSource("tone", () => new DspPolyBlepOscillator()));
            edges.Add(DspModuleEdgeDefinition.ForAudio("tone", "fx"));
            foreach (string node in audio)
            {
                edges.Add(DspModuleEdgeDefinition.ForAudio(node, random.Next(2) == 0 ? "fx" : "out"));
            }

            edges.Add(DspModuleEdgeDefinition.ForAudio("fx", "out"));
            HashSet<string> wired = new(StringComparer.Ordinal);
            int controlCount = controls.Count;
            foreach (string control in controls)
            {
                // A graph refuses a control source that drives nothing.
                string carrier = "t" + control;
                nodes.Add(DspModuleNodeDefinition.ForSource(carrier, () => new DspPolyBlepOscillator()));
                edges.Add(DspModuleEdgeDefinition.ForAudio(carrier, "fx"));
                edges.Add(DspModuleEdgeDefinition.ForModulation(control, new(carrier, "frequencyHz"), 200f, 440f));
            }

            foreach ((string node, string key, float minimum, float maximum, int effect) in sockets)
            {
                // A wire goes only to a later node, so that no wire closes a loop.
                string from = controlCount == 0 ? node : controls[random.Next(controlCount)];
                bool isLater = 0 <= effect || string.CompareOrdinal(from, node) < 0;
                if (isLater && !string.Equals(from, node, StringComparison.Ordinal) && wired.Add(node + "." + effect + "." + key))
                {
                    float range = maximum - minimum;
                    edges.Add(
                        DspModuleEdgeDefinition.ForModulation(
                            from,
                            new DspParameterAddress(node, key, effect < 0 ? null : effect),
                            range * 0.25f * (float)random.NextDouble(),
                            minimum + (range * 0.5f * (float)random.NextDouble())
                        )
                    );
                }
            }

            return new DspModuleDefinition(name, nodes, edges, string.Empty, "out") { InitialParameters = starts };
        }

        private static object CreateRandomNode(DspNodeDescriptor descriptor, Random random)
        {
            object node = descriptor.CreateNode();
            foreach (DspParameterDescriptor parameter in descriptor.Parameters)
            {
                if (parameter.IsWriteOnly || random.Next(2) == 0)
                {
                    continue;
                }

                float value = parameter.MinimumValue + ((parameter.MaximumValue - parameter.MinimumValue) * (float)random.NextDouble());
                _ = node is DspSource source ? source.TrySetParameter(parameter.Key, value) : ((DspEffect)node).TrySetParameter(parameter.Key, value);
            }

            return node;
        }
    }
}
