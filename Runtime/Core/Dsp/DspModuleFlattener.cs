namespace WallstopStudios.DxAudio
{
    using System;
    using System.Collections.Generic;
    using System.Text;

    /// <summary>Engine-free compiler that flattens nested <see cref="DspModuleDefinition"/> graphs into a single <see cref="DspGraph"/>.</summary>
    /// <remarks>
    /// Walks modules depth-first, prefixes child node paths with their instance path (<c>drums/kick</c>), instantiates
    /// chains and sources fresh per instance, applies per-instance knob overrides through exposed knobs, rewires
    /// incoming and outgoing edges across module boundaries, and refuses ancestor cycles, excessive nesting depth,
    /// invalid knobs, and graphs over budget.
    /// </remarks>
    public static class DspModuleFlattener
    {
        /// <summary>Maximum allowed module nesting depth (root is depth 0; 16 nested levels are allowed).</summary>
        public const int MaximumModuleDepth = 16;

        /// <summary>Flattens <paramref name="root"/> into a ready-to-prepare <see cref="DspGraph"/> and path map.</summary>
        public static bool TryFlatten(
            DspModuleDefinition root,
            out DspGraph graph,
            out DspModuleFlattenResult result,
            ulong rootInstanceIndex = 0UL,
            ISet<string> bypassedPaths = null
        )
        {
            return TryFlatten(root, null, out graph, out result, rootInstanceIndex, bypassedPaths);
        }

        /// <summary>Returns all structural, cycle, depth, knob, and budget problems for <paramref name="root"/>; empty means it can flatten.</summary>
        public static IReadOnlyList<string> FindProblems(DspModuleDefinition root)
        {
            (_, DspModuleFlattenResult result) = FlattenCore(root, null, 0UL, null);
            return result.Problems;
        }

        internal static bool TryFlatten(
            DspModuleDefinition root,
            Action<int, int, string> report,
            out DspGraph graph,
            out DspModuleFlattenResult result,
            ulong rootInstanceIndex = 0UL,
            ISet<string> bypassedPaths = null
        )
        {
            (DspGraph built, DspModuleFlattenResult flattened) = FlattenCore(root, report, rootInstanceIndex, bypassedPaths);
            if (!flattened.Succeeded)
            {
                graph = null;
                result = flattened;
                return false;
            }

            graph = built;
            result = flattened;
            return true;
        }

        private static (DspGraph Graph, DspModuleFlattenResult Result) FlattenCore(
            DspModuleDefinition root,
            Action<int, int, string> report,
            ulong rootInstanceIndex,
            ISet<string> bypassedPaths
        )
        {
            List<string> problems = new();
            void Report(int topNode, int topEdge, string message)
            {
                problems.Add(message);
                report?.Invoke(topNode, topEdge, message);
            }

            if (root == null)
            {
                Report(-1, -1, "The graph definition is missing.");
                return (null, new DspModuleFlattenResult(-1, -1, 0, 0, false, Array.Empty<string>(), null, problems));
            }

            DspGraph built = new();
            List<string> nodePaths = new();
            Dictionary<string, int> pathToNode = new(StringComparer.Ordinal);
            List<object> ancestorIdentities = new() { root.Identity };
            List<string> ancestorNames = new() { root.Name };

            ExpandedModule expanded = FlattenModule(
                root,
                string.Empty,
                0,
                rootInstanceIndex,
                bypassedPaths,
                built,
                nodePaths,
                pathToNode,
                ancestorIdentities,
                ancestorNames,
                Report
            );

            bool succeeded = problems.Count == 0 && 0 <= expanded.OutputNode;
            DspModuleFlattenResult result = new(
                succeeded ? expanded.InputNode : -1,
                succeeded ? expanded.OutputNode : -1,
                built.NodeCount,
                built.EdgeCount,
                expanded.HasSources,
                nodePaths,
                pathToNode,
                problems
            );

            return (succeeded ? built : null, result);
        }

        private static ExpandedModule FlattenModule(
            DspModuleDefinition module,
            string pathPrefix,
            int depth,
            ulong rootInstanceIndex,
            ISet<string> bypassedPaths,
            DspGraph built,
            List<string> nodePaths,
            Dictionary<string, int> pathToNode,
            List<object> ancestorIdentities,
            List<string> ancestorNames,
            Action<int, int, string> report
        )
        {
            bool isRoot = depth == 0;
            IReadOnlyList<DspModuleNodeDefinition> nodes = module.Nodes;
            IReadOnlyList<DspModuleEdgeDefinition> edges = module.Edges;

            if (nodes.Count == 0)
            {
                report(-1, -1, isRoot ? "The graph holds no nodes, so it cannot play." : $"Module \"{pathPrefix}\" holds no nodes, so it cannot play.");
                return new ExpandedModule(-1, -1, false);
            }

            LocalNodeBinding[] bindings = new LocalNodeBinding[nodes.Count];
            for (int index = 0; index < nodes.Count; ++index)
            {
                bindings[index] = new LocalNodeBinding(-1, -1, false, false, false);
            }

            bool hasAnySources = false;

            for (int index = 0; index < nodes.Count; ++index)
            {
                int topNode = isRoot ? index : -1;
                DspModuleNodeDefinition node = nodes[index];
                if (node == null)
                {
                    report(topNode, -1, isRoot ? $"Node {index + 1} is empty." : $"Node {index + 1} in module \"{pathPrefix}\" is empty.");
                    continue;
                }

                if (string.IsNullOrWhiteSpace(node.Name))
                {
                    report(
                        topNode,
                        -1,
                        isRoot ? $"Node {index + 1} has no name, so no edge can reach it." : $"Node {index + 1} in module \"{pathPrefix}\" has no name, so no edge can reach it."
                    );
                    continue;
                }

                string fullPath = string.IsNullOrEmpty(pathPrefix) ? node.Name : $"{pathPrefix}/{node.Name}";

                if (HasEarlierNodeNamed(nodes, index, node.Name))
                {
                    report(topNode, -1, $"More than one node is named \"{fullPath}\", so an edge to it is ambiguous.");
                    continue;
                }

                if (node.HasConflictingPayload)
                {
                    report(topNode, -1, $"Node \"{fullPath}\" assigns more than one of chain, source, or module; assign only one.");
                    continue;
                }

                if (!node.IsModule && 0 < node.KnobValues.Count)
                {
                    report(topNode, -1, $"Node \"{fullPath}\" defines knob overrides but is not a module node.");
                }

                if (node.IsModule)
                {
                    DspModuleDefinition child = node.Module;
                    int cycleIndex = FindAncestorIndex(ancestorIdentities, child.Identity);
                    if (0 <= cycleIndex)
                    {
                        string cycleChain = BuildCycleChain(ancestorNames, cycleIndex, child.Name);
                        report(topNode, -1, $"Module cycle detected at \"{fullPath}\": {cycleChain}.");
                        continue;
                    }

                    int nextDepth = depth + 1;
                    if (MaximumModuleDepth < nextDepth)
                    {
                        report(topNode, -1, $"Module \"{fullPath}\" exceeds the maximum nesting depth of {MaximumModuleDepth}.");
                        continue;
                    }

                    if (bypassedPaths != null && bypassedPaths.Contains(fullPath) && !string.IsNullOrWhiteSpace(child.InputNode))
                    {
                        if (!TryPlaceChainNode(built, new DspChain(), fullPath, rootInstanceIndex, nodePaths, pathToNode, topNode, report, out int bypassIndex))
                        {
                            continue;
                        }

                        bindings[index] = new LocalNodeBinding(bypassIndex, bypassIndex, false, true, false);
                        continue;
                    }

                    ancestorIdentities.Add(child.Identity);
                    ancestorNames.Add(child.Name);
                    ExpandedModule childExpanded = FlattenModule(
                        child,
                        fullPath,
                        nextDepth,
                        rootInstanceIndex,
                        bypassedPaths,
                        built,
                        nodePaths,
                        pathToNode,
                        ancestorIdentities,
                        ancestorNames,
                        report
                    );
                    ancestorIdentities.RemoveAt(ancestorIdentities.Count - 1);
                    ancestorNames.RemoveAt(ancestorNames.Count - 1);

                    bindings[index] = new LocalNodeBinding(childExpanded.InputNode, childExpanded.OutputNode, false, true, childExpanded.HasSources);
                    if (childExpanded.HasSources)
                    {
                        hasAnySources = true;
                    }

                    ApplyKnobOverrides(child, fullPath, node.KnobValues, built, pathToNode, topNode, report);
                }
                else if (node.IsSource)
                {
                    if (DspGraph.MaximumNodes <= built.NodeCount)
                    {
                        report(topNode, -1, $"Flattened graph exceeds the maximum of {DspGraph.MaximumNodes} nodes at \"{fullPath}\".");
                        continue;
                    }

                    DspSource source = node.SourceFactory();
                    if (source == null)
                    {
                        report(topNode, -1, $"Source node \"{fullPath}\" failed to create a source instance.");
                        continue;
                    }

                    if (pathToNode.ContainsKey(fullPath) || !built.TryAddSource(source, fullPath, out int placed, rootInstanceIndex))
                    {
                        report(topNode, -1, $"Could not add source node \"{fullPath}\" (duplicate path or node budget reached).");
                        continue;
                    }

                    nodePaths.Add(fullPath);
                    pathToNode[fullPath] = placed;
                    bindings[index] = new LocalNodeBinding(-1, placed, true, false, true);
                    hasAnySources = true;
                }
                else
                {
                    DspChain chain =
                        bypassedPaths != null && bypassedPaths.Contains(fullPath) ? new DspChain() : (node.ChainFactory != null ? node.ChainFactory() : new DspChain());
                    if (chain == null)
                    {
                        chain = new DspChain();
                    }

                    if (!TryPlaceChainNode(built, chain, fullPath, rootInstanceIndex, nodePaths, pathToNode, topNode, report, out int placed))
                    {
                        continue;
                    }

                    bindings[index] = new LocalNodeBinding(placed, placed, false, false, false);
                }
            }

            bool hasInputName = !string.IsNullOrWhiteSpace(module.InputNode);
            int localInput = FindNodeIndex(nodes, module.InputNode);
            int resolvedInput = -1;
            if (!hasInputName)
            {
                if (!hasAnySources)
                {
                    report(-1, -1, isRoot ? "The graph has no input node." : $"Module \"{pathPrefix}\" has no input node and no sources.");
                }
            }
            else if (localInput < 0)
            {
                report(
                    -1,
                    -1,
                    isRoot ? $"The input node \"{module.InputNode}\" is no node in this graph." : $"The input node \"{module.InputNode}\" is no node in module \"{pathPrefix}\"."
                );
            }
            else if (bindings[localInput].IsSource)
            {
                report(isRoot ? localInput : -1, -1, $"The input node \"{module.InputNode}\" is a source node and cannot accept external input.");
            }
            else if (bindings[localInput].InputNode < 0)
            {
                if (bindings[localInput].IsModule)
                {
                    report(isRoot ? localInput : -1, -1, $"The input node \"{module.InputNode}\" is a module with no input node.");
                }
            }
            else
            {
                resolvedInput = bindings[localInput].InputNode;
            }

            int localOutput = FindNodeIndex(nodes, module.OutputNode);
            int resolvedOutput = -1;
            if (localOutput < 0)
            {
                string message = string.IsNullOrWhiteSpace(module.OutputNode)
                    ? (isRoot ? "The graph has no output node." : $"Module \"{pathPrefix}\" has no output node.")
                    : (
                        isRoot
                            ? $"The output node \"{module.OutputNode}\" is no node in this graph."
                            : $"The output node \"{module.OutputNode}\" is no node in module \"{pathPrefix}\"."
                    );
                report(-1, -1, message);
            }
            else
            {
                resolvedOutput = bindings[localOutput].OutputNode;
            }

            for (int edgeIndex = 0; edgeIndex < edges.Count; ++edgeIndex)
            {
                int topEdge = isRoot ? edgeIndex : -1;
                DspModuleEdgeDefinition edge = edges[edgeIndex];
                if (edge == null)
                {
                    report(-1, topEdge, isRoot ? $"Edge {edgeIndex + 1} is empty." : $"Edge {edgeIndex + 1} in module \"{pathPrefix}\" is empty.");
                    continue;
                }

                int fromLocal = FindNodeIndex(nodes, edge.From);
                int toLocal = FindNodeIndex(nodes, edge.To);
                if (fromLocal < 0)
                {
                    report(-1, topEdge, $"An edge names \"{edge.From}\", which is no node in {(isRoot ? "this graph" : $"module \"{pathPrefix}\"")}.");
                }

                if (toLocal < 0)
                {
                    report(-1, topEdge, $"An edge names \"{edge.To}\", which is no node in {(isRoot ? "this graph" : $"module \"{pathPrefix}\"")}.");
                }

                if (fromLocal < 0 || toLocal < 0)
                {
                    continue;
                }

                if (fromLocal == toLocal)
                {
                    report(-1, topEdge, $"An edge joins \"{edge.From}\" to itself.");
                    continue;
                }

                LocalNodeBinding fromBinding = bindings[fromLocal];
                LocalNodeBinding toBinding = bindings[toLocal];

                if (DspGraph.MaximumEdges <= built.EdgeCount)
                {
                    report(-1, topEdge, $"Flattened graph exceeds the maximum of {DspGraph.MaximumEdges} edges.");
                    continue;
                }

                if (edge.Kind == DspPortKind.Control)
                {
                    if (toBinding.IsModule)
                    {
                        report(isRoot ? toLocal : -1, topEdge, $"A modulation edge targets module \"{edge.To}\", which cannot be modulated directly.");
                        continue;
                    }

                    int fromFlat = fromBinding.OutputNode;
                    int toFlat = toBinding.IsSource ? toBinding.OutputNode : toBinding.InputNode;
                    if (fromFlat < 0 || toFlat < 0)
                    {
                        continue;
                    }

                    if (!built.TryAddModulationEdge(fromFlat, toFlat, edge.ParameterKey, edge.Attenuator, edge.Offset, edge.TargetEffectIndex))
                    {
                        report(-1, topEdge, $"The modulation edge from \"{edge.From}\" to \"{edge.To}.{edge.ParameterKey}\" is invalid, duplicates a wire, or closes a cycle.");
                    }
                }
                else
                {
                    if (toBinding.IsSource)
                    {
                        report(isRoot ? toLocal : -1, topEdge, $"An edge targets source node \"{edge.To}\", which has no audio input.");
                        continue;
                    }

                    if (toBinding.IsModule && toBinding.InputNode < 0)
                    {
                        report(isRoot ? toLocal : -1, topEdge, $"An edge targets module \"{edge.To}\", which has no input node.");
                        continue;
                    }

                    if (0 <= localInput && toLocal == localInput)
                    {
                        report(isRoot ? localInput : -1, topEdge, $"An edge targets the input node \"{edge.To}\", which cannot take incoming edges.");
                        continue;
                    }

                    int fromFlat = fromBinding.OutputNode;
                    int toFlat = toBinding.InputNode;
                    if (fromFlat < 0 || toFlat < 0)
                    {
                        continue;
                    }

                    if (!built.TryAddEdge(fromFlat, toFlat))
                    {
                        report(-1, topEdge, $"The edge from \"{edge.From}\" to \"{edge.To}\" repeats an edge or closes a cycle.");
                    }
                }
            }

            ValidateExposedKnobs(module, pathPrefix, built, pathToNode, report);

            return new ExpandedModule(resolvedInput, resolvedOutput, hasAnySources);
        }

        private static bool TryPlaceChainNode(
            DspGraph built,
            DspChain chain,
            string fullPath,
            ulong rootInstanceIndex,
            List<string> nodePaths,
            Dictionary<string, int> pathToNode,
            int topNode,
            Action<int, int, string> report,
            out int placed
        )
        {
            if (DspGraph.MaximumNodes <= built.NodeCount)
            {
                report(topNode, -1, $"Flattened graph exceeds the maximum of {DspGraph.MaximumNodes} nodes at \"{fullPath}\".");
                placed = -1;
                return false;
            }

            if (pathToNode.ContainsKey(fullPath) || !built.TryAddNode(chain, fullPath, out int index, rootInstanceIndex))
            {
                report(topNode, -1, $"Could not add node \"{fullPath}\" (duplicate path or node budget reached).");
                placed = -1;
                return false;
            }

            nodePaths.Add(fullPath);
            pathToNode[fullPath] = index;
            placed = index;
            return true;
        }

        private static void ValidateExposedKnobs(DspModuleDefinition module, string pathPrefix, DspGraph built, Dictionary<string, int> pathToNode, Action<int, int, string> report)
        {
            IReadOnlyList<DspExposedKnob> knobs = module.ExposedKnobs;
            for (int index = 0; index < knobs.Count; ++index)
            {
                DspExposedKnob knob = knobs[index];
                if (string.IsNullOrWhiteSpace(knob.Name))
                {
                    report(-1, -1, $"Exposed knob {index + 1} in \"{module.Name}\" has no name.");
                    continue;
                }

                for (int earlier = 0; earlier < index; ++earlier)
                {
                    if (string.Equals(knobs[earlier].Name, knob.Name, StringComparison.Ordinal))
                    {
                        report(-1, -1, $"More than one exposed knob is named \"{knob.Name}\" in \"{module.Name}\".");
                        break;
                    }
                }

                if (!knob.HasValidBounds)
                {
                    report(-1, -1, $"Exposed knob \"{knob.Name}\" in \"{module.Name}\" has invalid range or default value.");
                }

                if (string.IsNullOrWhiteSpace(knob.NodePath) || string.IsNullOrWhiteSpace(knob.ParameterKey))
                {
                    report(-1, -1, $"Exposed knob \"{knob.Name}\" in \"{module.Name}\" must name both a node path and a parameter key.");
                    continue;
                }

                string targetPath = string.IsNullOrEmpty(pathPrefix) ? knob.NodePath : $"{pathPrefix}/{knob.NodePath}";
                if (!pathToNode.TryGetValue(targetPath, out int targetNode))
                {
                    report(-1, -1, $"Exposed knob \"{knob.Name}\" targets node \"{targetPath}\", which does not exist.");
                    continue;
                }

                if (!HasTargetParameter(built, targetNode, knob.ParameterKey))
                {
                    report(-1, -1, $"Exposed knob \"{knob.Name}\" targets parameter \"{knob.ParameterKey}\" on \"{targetPath}\", which does not exist.");
                }
            }
        }

        private static void ApplyKnobOverrides(
            DspModuleDefinition child,
            string instancePath,
            IReadOnlyList<DspKnobValue> knobValues,
            DspGraph built,
            Dictionary<string, int> pathToNode,
            int topNode,
            Action<int, int, string> report
        )
        {
            if (knobValues == null || knobValues.Count == 0)
            {
                return;
            }

            IReadOnlyList<DspExposedKnob> exposedKnobs = child.ExposedKnobs;
            for (int index = 0; index < knobValues.Count; ++index)
            {
                DspKnobValue knobValue = knobValues[index];
                if (string.IsNullOrWhiteSpace(knobValue.Knob))
                {
                    report(topNode, -1, $"Module node \"{instancePath}\" has a knob override with no knob name.");
                    continue;
                }

                bool duplicate = false;
                for (int earlier = 0; earlier < index; ++earlier)
                {
                    if (string.Equals(knobValues[earlier].Knob, knobValue.Knob, StringComparison.Ordinal))
                    {
                        report(topNode, -1, $"Module node \"{instancePath}\" overrides knob \"{knobValue.Knob}\" more than once.");
                        duplicate = true;
                        break;
                    }
                }

                if (duplicate)
                {
                    continue;
                }

                int exposedIndex = FindExposedKnobIndex(exposedKnobs, knobValue.Knob);
                if (exposedIndex < 0)
                {
                    report(topNode, -1, $"Module node \"{instancePath}\" overrides knob \"{knobValue.Knob}\", which \"{child.Name}\" does not expose.");
                    continue;
                }

                DspExposedKnob exposed = exposedKnobs[exposedIndex];
                if (!exposed.Contains(knobValue.Value))
                {
                    report(
                        topNode,
                        -1,
                        $"Module node \"{instancePath}\" sets knob \"{knobValue.Knob}\" to {knobValue.Value}, outside [{exposed.MinimumValue}, {exposed.MaximumValue}]."
                    );
                    continue;
                }

                string targetPath = string.IsNullOrEmpty(instancePath) ? exposed.NodePath : $"{instancePath}/{exposed.NodePath}";
                if (!pathToNode.TryGetValue(targetPath, out int targetNode))
                {
                    continue;
                }

                if (!TryApplyParameter(built, targetNode, exposed.ParameterKey, knobValue.Value))
                {
                    report(topNode, -1, $"Module node \"{instancePath}\" could not apply knob \"{knobValue.Knob}\" to \"{targetPath}.{exposed.ParameterKey}\".");
                }
            }
        }

        private static bool HasTargetParameter(DspGraph graph, int nodeIndex, string parameterKey)
        {
            if (graph.TryGetSource(nodeIndex, out DspSource source))
            {
                return source.TryGetParameterDescriptor(parameterKey, out _) || source.TryGetParameter(parameterKey, out _);
            }

            if (graph.TryGetChain(nodeIndex, out DspChain chain) && chain != null)
            {
                if (!TryParseChainKey(parameterKey, chain.Count, out int effectIndex, out string resolvedKey))
                {
                    return false;
                }

                if (0 <= effectIndex)
                {
                    DspEffect effect = chain[effectIndex];
                    return effect.TryGetParameterDescriptor(resolvedKey, out _) || effect.TryGetParameter(resolvedKey, out _);
                }

                int effectCount = chain.Count;
                for (int i = 0; i < effectCount; ++i)
                {
                    DspEffect effect = chain[i];
                    if (effect.TryGetParameterDescriptor(resolvedKey, out _) || effect.TryGetParameter(resolvedKey, out _))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private static bool TryApplyParameter(DspGraph graph, int nodeIndex, string parameterKey, float value)
        {
            if (!AudioMath.IsFinite(value))
            {
                return false;
            }

            if (graph.TryGetSource(nodeIndex, out DspSource source))
            {
                return source.TrySetParameter(parameterKey, value);
            }

            if (graph.TryGetChain(nodeIndex, out DspChain chain) && chain != null)
            {
                if (!TryParseChainKey(parameterKey, chain.Count, out int effectIndex, out string resolvedKey))
                {
                    return false;
                }

                if (0 <= effectIndex)
                {
                    return chain[effectIndex].TrySetParameter(resolvedKey, value);
                }

                int effectCount = chain.Count;
                for (int i = 0; i < effectCount; ++i)
                {
                    if (chain[i].TrySetParameter(resolvedKey, value))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private static bool TryParseChainKey(string parameterKey, int effectCount, out int effectIndex, out string resolvedKey)
        {
            int dot = parameterKey.IndexOf('.');
            if (dot < 0)
            {
                effectIndex = -1;
                resolvedKey = parameterKey;
                return true;
            }

            if (dot == 0 || parameterKey.Length - 1 <= dot)
            {
                effectIndex = -1;
                resolvedKey = string.Empty;
                return false;
            }

            int parsed = 0;
            for (int i = 0; i < dot; ++i)
            {
                char ch = parameterKey[i];
                if (ch < '0' || '9' < ch)
                {
                    effectIndex = -1;
                    resolvedKey = string.Empty;
                    return false;
                }

                int digit = ch - '0';
                if ((int.MaxValue - digit) / 10 < parsed)
                {
                    effectIndex = -1;
                    resolvedKey = string.Empty;
                    return false;
                }

                parsed = (parsed * 10) + digit;
            }

            if (effectCount <= parsed)
            {
                effectIndex = -1;
                resolvedKey = string.Empty;
                return false;
            }

            string suffix = parameterKey.Substring(dot + 1);
            if (string.IsNullOrWhiteSpace(suffix))
            {
                effectIndex = -1;
                resolvedKey = string.Empty;
                return false;
            }

            effectIndex = parsed;
            resolvedKey = suffix;
            return true;
        }

        private static int FindNodeIndex(IReadOnlyList<DspModuleNodeDefinition> nodes, string name)
        {
            if (string.IsNullOrEmpty(name))
            {
                return -1;
            }

            for (int index = 0; index < nodes.Count; ++index)
            {
                DspModuleNodeDefinition node = nodes[index];
                if (node != null && string.Equals(node.Name, name, StringComparison.Ordinal))
                {
                    return index;
                }
            }

            return -1;
        }

        private static bool HasEarlierNodeNamed(IReadOnlyList<DspModuleNodeDefinition> nodes, int index, string name)
        {
            for (int earlier = 0; earlier < index; ++earlier)
            {
                DspModuleNodeDefinition node = nodes[earlier];
                if (node != null && string.Equals(node.Name, name, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        private static int FindExposedKnobIndex(IReadOnlyList<DspExposedKnob> knobs, string name)
        {
            if (knobs == null || string.IsNullOrEmpty(name))
            {
                return -1;
            }

            for (int index = 0; index < knobs.Count; ++index)
            {
                if (string.Equals(knobs[index].Name, name, StringComparison.Ordinal))
                {
                    return index;
                }
            }

            return -1;
        }

        private static int FindAncestorIndex(List<object> ancestorIdentities, object candidate)
        {
            for (int index = 0; index < ancestorIdentities.Count; ++index)
            {
                if (ReferenceEquals(ancestorIdentities[index], candidate))
                {
                    return index;
                }
            }

            return -1;
        }

        private static string BuildCycleChain(List<string> ancestorNames, int startIndex, string closingName)
        {
            StringBuilder builder = new();
            for (int index = startIndex; index < ancestorNames.Count; ++index)
            {
                if (startIndex < index)
                {
                    builder.Append(" -> ");
                }

                builder.Append(ancestorNames[index]);
            }

            builder.Append(" -> ");
            builder.Append(closingName);
            return builder.ToString();
        }

        private readonly struct ExpandedModule
        {
            public readonly int InputNode;
            public readonly int OutputNode;
            public readonly bool HasSources;

            public ExpandedModule(int inputNode, int outputNode, bool hasSources)
            {
                InputNode = inputNode;
                OutputNode = outputNode;
                HasSources = hasSources;
            }
        }

        private readonly struct LocalNodeBinding
        {
            public readonly int InputNode;
            public readonly int OutputNode;
            public readonly bool IsSource;
            public readonly bool IsModule;
            public readonly bool HasSources;

            public LocalNodeBinding(int inputNode, int outputNode, bool isSource, bool isModule, bool hasSources)
            {
                InputNode = inputNode;
                OutputNode = outputNode;
                IsSource = isSource;
                IsModule = isModule;
                HasSources = hasSources;
            }
        }
    }
}
