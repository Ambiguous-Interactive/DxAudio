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

        /// <summary>Says that the source node at <paramref name="path"/> creates no source, and why when <paramref name="problem"/> tells it.</summary>
        internal static string DescribeMissingSource(string path, string problem)
        {
            string message = $"Source node \"{path}\" failed to create a source instance.";
            return string.IsNullOrEmpty(problem) ? message : $"{message} {problem}";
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

            if (root == null)
            {
                Report(-1, -1, "The graph definition is missing.");
                return (null, new DspModuleFlattenResult(-1, -1, 0, 0, false, Array.Empty<string>(), null, problems));
            }

            FlattenContext context = new(root, rootInstanceIndex, bypassedPaths, Report);
            ExpandedModule expanded = FlattenModule(root, string.Empty, 0, -1, context);

            bool succeeded = problems.Count == 0 && 0 <= expanded.OutputNode;
            DspModuleFlattenResult result = new(
                succeeded ? expanded.InputNode : -1,
                succeeded ? expanded.OutputNode : -1,
                context.Built.NodeCount,
                context.Built.EdgeCount,
                expanded.HasSources,
                context.NodePaths,
                context.PathToNode,
                problems,
                context.TopLevelOwners
            );

            return (succeeded ? context.Built : null, result);

            void Report(int topNode, int topEdge, string message)
            {
                problems.Add(message);
                report?.Invoke(topNode, topEdge, message);
            }
        }

        private static ExpandedModule FlattenModule(DspModuleDefinition module, string pathPrefix, int depth, int parentTopLevelOwner, FlattenContext context)
        {
            bool isRoot = depth == 0;
            int startNodeIndex = context.Built.NodeCount;
            IReadOnlyList<DspModuleNodeDefinition> nodes = module.Nodes;
            IReadOnlyList<DspModuleEdgeDefinition> edges = module.Edges;

            if (nodes.Count == 0)
            {
                context.Report(-1, -1, isRoot ? "The graph holds no nodes, so it cannot play." : $"Module \"{pathPrefix}\" holds no nodes, so it cannot play.");
                return new ExpandedModule(-1, -1, false, startNodeIndex, context.Built.NodeCount);
            }

            if (!module.LoopLength.IsValid)
            {
                context.Report(
                    -1,
                    -1,
                    isRoot
                        ? "The graph declares an invalid loop length (set either positive bars with valid BPM or positive loop seconds, not both)."
                        : $"Module \"{pathPrefix}\" declares an invalid loop length."
                );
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
                int ownerIndex = isRoot ? index : parentTopLevelOwner;
                DspModuleNodeDefinition node = nodes[index];
                if (node == null)
                {
                    context.Report(topNode, -1, isRoot ? $"Node {index + 1} is empty." : $"Node {index + 1} in module \"{pathPrefix}\" is empty.");
                    continue;
                }

                // A source that fails is one problem, so the graph must not also report that its input is missing.
                hasAnySources = hasAnySources || node.IsSource;
                if (string.IsNullOrWhiteSpace(node.Name))
                {
                    context.Report(
                        topNode,
                        -1,
                        isRoot ? $"Node {index + 1} has no name, so no edge can reach it." : $"Node {index + 1} in module \"{pathPrefix}\" has no name, so no edge can reach it."
                    );
                    continue;
                }

                string fullPath = string.IsNullOrEmpty(pathPrefix) ? node.Name : $"{pathPrefix}/{node.Name}";

                if (HasEarlierNodeNamed(nodes, index, node.Name))
                {
                    context.Report(topNode, -1, $"More than one node is named \"{fullPath}\", so an edge to it is ambiguous.");
                    continue;
                }

                if (node.HasConflictingPayload)
                {
                    string conflictMessage =
                        node.HasChain && node.IsSource && !node.IsModule
                            ? $"Node \"{fullPath}\" assigns both a chain and a source; assign only one."
                            : $"Node \"{fullPath}\" assigns more than one of chain, source, or module; assign only one.";
                    context.Report(topNode, -1, conflictMessage);
                    continue;
                }

                if (!node.IsModule && 0 < node.KnobValues.Count)
                {
                    context.Report(topNode, -1, $"Node \"{fullPath}\" defines knob overrides but is not a module node.");
                }

                if (node.IsModule)
                {
                    DspModuleDefinition child = node.Module;
                    int cycleIndex = FindAncestorIndex(context.AncestorIdentities, child.Identity);
                    if (0 <= cycleIndex)
                    {
                        string cycleChain = BuildCycleChain(context.AncestorNames, cycleIndex, child.Name);
                        context.Report(topNode, -1, $"Module cycle detected at \"{fullPath}\": {cycleChain}.");
                        continue;
                    }

                    int nextDepth = depth + 1;
                    if (MaximumModuleDepth < nextDepth)
                    {
                        context.Report(topNode, -1, $"Module \"{fullPath}\" exceeds the maximum nesting depth of {MaximumModuleDepth}.");
                        continue;
                    }

                    if (context.BypassedPaths != null && context.BypassedPaths.Contains(fullPath) && !string.IsNullOrWhiteSpace(child.InputNode))
                    {
                        if (!TryPlaceChainNode(context, new DspChain(), fullPath, ownerIndex, topNode, true, out int bypassIndex))
                        {
                            continue;
                        }

                        context.BypassedModulePrefixes.Add(fullPath);
                        bindings[index] = new LocalNodeBinding(bypassIndex, bypassIndex, false, true, false);
                        continue;
                    }

                    if (child.LoopLength.IsLooped)
                    {
                        DspLoopLength effectiveChildLoop = ResolveEffectiveChildLoopLength(child, node.KnobValues);
                        if (!module.LoopLength.IsLooped)
                        {
                            context.Report(topNode, -1, $"Graph \"{module.Name}\" contains looped module \"{fullPath}\" but does not declare a loop length.");
                        }
                        else if (
                            module.LoopLength.TryGetDurationSeconds(out double parentSeconds)
                            && effectiveChildLoop.TryGetDurationSeconds(out double childSeconds)
                            && !DspLoopLength.IsWholeMultiple(module.LoopLength, effectiveChildLoop)
                        )
                        {
                            context.Report(
                                topNode,
                                -1,
                                $"Graph \"{module.Name}\" loop length ({parentSeconds:0.###} s) is not a whole multiple of module \"{fullPath}\" ({childSeconds:0.###} s)."
                            );
                        }
                    }

                    context.AncestorIdentities.Add(child.Identity);
                    context.AncestorNames.Add(child.Name);
                    ExpandedModule childExpanded = FlattenModule(child, fullPath, nextDepth, ownerIndex, context);
                    context.AncestorIdentities.RemoveAt(context.AncestorIdentities.Count - 1);
                    context.AncestorNames.RemoveAt(context.AncestorNames.Count - 1);

                    bindings[index] = new LocalNodeBinding(childExpanded.InputNode, childExpanded.OutputNode, false, true, childExpanded.HasSources);
                    if (childExpanded.HasSources)
                    {
                        hasAnySources = true;
                    }

                    ApplyKnobOverrides(child, fullPath, node.KnobValues, childExpanded.StartNodeIndex, childExpanded.EndNodeIndex, topNode, context);
                }
                else if (node.IsSource)
                {
                    if (DspGraph.MaximumNodes <= context.Built.NodeCount)
                    {
                        context.Report(topNode, -1, $"The flattened graph plays at most {DspGraph.MaximumNodes} nodes (exceeded at \"{fullPath}\").");
                        continue;
                    }

                    DspSource source = node.SourceFactory();
                    if (source == null)
                    {
                        context.Report(topNode, -1, DescribeMissingSource(fullPath, node.SourceProblem?.Invoke()));
                        context.FailedSources.Add(fullPath);
                        continue;
                    }

                    if (context.PathToNode.ContainsKey(fullPath) || !context.Built.TryAddSource(source, fullPath, out int placed, context.RootInstanceIndex))
                    {
                        context.Report(topNode, -1, $"Could not add source node \"{fullPath}\" (duplicate path or node budget reached).");
                        continue;
                    }

                    context.NodePaths.Add(fullPath);
                    context.TopLevelOwners.Add(ownerIndex);
                    context.PathToNode[fullPath] = placed;
                    bindings[index] = new LocalNodeBinding(-1, placed, true, false, true);
                }
                else
                {
                    bool bypassed = context.BypassedPaths != null && context.BypassedPaths.Contains(fullPath);
                    DspChain chain = bypassed ? new DspChain() : (node.ChainFactory != null ? node.ChainFactory() : new DspChain());
                    if (chain == null)
                    {
                        chain = new DspChain();
                    }

                    if (!TryPlaceChainNode(context, chain, fullPath, ownerIndex, topNode, bypassed, out int placed))
                    {
                        continue;
                    }

                    bindings[index] = new LocalNodeBinding(placed, placed, false, false, false);
                }
            }

            int endNodeIndex = context.Built.NodeCount;

            bool hasInputName = !string.IsNullOrWhiteSpace(module.InputNode);
            int localInput = FindNodeIndex(nodes, module.InputNode);
            int resolvedInput = -1;
            if (!hasInputName)
            {
                if (!hasAnySources)
                {
                    context.Report(-1, -1, isRoot ? "The graph has no input node." : $"Module \"{pathPrefix}\" has no input node and no sources.");
                }
            }
            else if (localInput < 0)
            {
                context.Report(
                    -1,
                    -1,
                    isRoot ? $"The input node \"{module.InputNode}\" is no node in this graph." : $"The input node \"{module.InputNode}\" is no node in module \"{pathPrefix}\"."
                );
            }
            else if (bindings[localInput].IsSource)
            {
                context.Report(isRoot ? localInput : -1, -1, $"The input node \"{module.InputNode}\" is a source node and cannot accept external input.");
            }
            else if (bindings[localInput].InputNode < 0)
            {
                if (bindings[localInput].IsModule)
                {
                    context.Report(isRoot ? localInput : -1, -1, $"The input node \"{module.InputNode}\" is a module with no input node.");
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
                context.Report(-1, -1, message);
            }
            else
            {
                resolvedOutput = bindings[localOutput].OutputNode;
            }

#if UNITY_EDITOR || !UNITY_5_3_OR_NEWER
            if (isRoot && nodes.Count < endNodeIndex)
            {
                // Nested edges are already present. On success each root edge follows in authored order.
                context.Built.Layout = new RootLayout(bindings, context.Built.EdgeCount, edges.Count);
            }
#endif
            for (int edgeIndex = 0; edgeIndex < edges.Count; ++edgeIndex)
            {
                int topEdge = isRoot ? edgeIndex : -1;
                DspModuleEdgeDefinition edge = edges[edgeIndex];
                if (edge == null)
                {
                    context.Report(-1, topEdge, isRoot ? $"Edge {edgeIndex + 1} is empty." : $"Edge {edgeIndex + 1} in module \"{pathPrefix}\" is empty.");
                    continue;
                }

                int fromLocal = FindNodeIndex(nodes, edge.From);
                int toLocal = FindNodeIndex(nodes, edge.To);
                if (fromLocal < 0)
                {
                    context.Report(-1, topEdge, $"An edge names \"{edge.From}\", which is no node in {(isRoot ? "this graph" : $"module \"{pathPrefix}\"")}.");
                }

                if (toLocal < 0)
                {
                    context.Report(-1, topEdge, $"An edge names \"{edge.To}\", which is no node in {(isRoot ? "this graph" : $"module \"{pathPrefix}\"")}.");
                }

                if (fromLocal < 0 || toLocal < 0)
                {
                    continue;
                }

                if (fromLocal == toLocal)
                {
                    context.Report(-1, topEdge, $"An edge joins \"{edge.From}\" to itself.");
                    continue;
                }

                LocalNodeBinding fromBinding = bindings[fromLocal];
                LocalNodeBinding toBinding = bindings[toLocal];

                if (DspGraph.MaximumEdges <= context.Built.EdgeCount)
                {
                    context.Report(-1, topEdge, $"The flattened graph plays at most {DspGraph.MaximumEdges} edges.");
                    continue;
                }

                if (edge.Kind == DspPortKind.Control)
                {
                    if (toBinding.IsModule)
                    {
                        context.Report(isRoot ? toLocal : -1, topEdge, $"A modulation edge targets module \"{edge.To}\", which cannot be modulated directly.");
                        continue;
                    }

                    int fromFlat = fromBinding.OutputNode;
                    int toFlat = toBinding.IsSource ? toBinding.OutputNode : toBinding.InputNode;
                    if (fromFlat < 0 || toFlat < 0)
                    {
                        continue;
                    }

                    if (!context.Built.TryAddModulationEdge(fromFlat, toFlat, edge.ParameterKey, edge.Attenuator, edge.Offset, edge.TargetEffectIndex))
                    {
                        context.Report(
                            -1,
                            topEdge,
                            $"The modulation edge from \"{edge.From}\" to \"{edge.To}.{edge.ParameterKey}\" is invalid, duplicates a wire, or closes a cycle."
                        );
                    }
                }
                else
                {
                    if (toBinding.IsSource)
                    {
                        context.Report(isRoot ? toLocal : -1, topEdge, $"An edge targets source node \"{edge.To}\", which has no audio input.");
                        continue;
                    }

                    if (toBinding.IsModule && toBinding.InputNode < 0)
                    {
                        context.Report(isRoot ? toLocal : -1, topEdge, $"An edge targets module \"{edge.To}\", which has no input node.");
                        continue;
                    }

                    if (0 <= localInput && toLocal == localInput)
                    {
                        context.Report(isRoot ? localInput : -1, topEdge, $"An edge targets the input node \"{edge.To}\", which cannot take incoming edges.");
                        continue;
                    }

                    int fromFlat = fromBinding.OutputNode;
                    int toFlat = toBinding.InputNode;
                    if (fromFlat < 0 || toFlat < 0)
                    {
                        continue;
                    }

                    if (!context.Built.TryAddEdge(fromFlat, toFlat))
                    {
                        context.Report(-1, topEdge, $"The edge from \"{edge.From}\" to \"{edge.To}\" repeats an edge or closes a cycle.");
                    }
                }
            }

            ApplyInitialParameters(module, pathPrefix, startNodeIndex, endNodeIndex, context);
            ValidateExposedKnobs(module, pathPrefix, startNodeIndex, endNodeIndex, context);

            return new ExpandedModule(resolvedInput, resolvedOutput, hasAnySources, startNodeIndex, endNodeIndex);
        }

        private static bool TryPlaceChainNode(FlattenContext context, DspChain chain, string fullPath, int ownerIndex, int topNode, bool bypassed, out int placed)
        {
            if (DspGraph.MaximumNodes <= context.Built.NodeCount)
            {
                context.Report(topNode, -1, $"The flattened graph plays at most {DspGraph.MaximumNodes} nodes (exceeded at \"{fullPath}\").");
                placed = -1;
                return false;
            }

            if (context.PathToNode.ContainsKey(fullPath) || !context.Built.TryAddNode(chain, fullPath, out int index, context.RootInstanceIndex))
            {
                context.Report(topNode, -1, $"Could not add node \"{fullPath}\" (duplicate path or node budget reached).");
                placed = -1;
                return false;
            }

            context.NodePaths.Add(fullPath);
            context.TopLevelOwners.Add(ownerIndex);
            context.PathToNode[fullPath] = index;
            if (bypassed)
            {
                context.BypassedFlatNodes.Add(index);
            }

            placed = index;
            return true;
        }

        private static void ApplyInitialParameters(DspModuleDefinition module, string pathPrefix, int start, int end, FlattenContext context)
        {
            foreach ((string relativePath, string key, float value) in module.InitialParameters)
            {
                string path = string.IsNullOrEmpty(pathPrefix) ? relativePath ?? string.Empty : $"{pathPrefix}/{relativePath}";
                if (IsUnchecked(context, path))
                {
                    continue;
                }

                if (!context.PathToNode.TryGetValue(path, out int index) || index < start || end <= index)
                {
                    context.Report(-1, -1, $"Initial parameter \"{key}\" targets missing node \"{path}\".");
                }
                else if (!context.BypassedFlatNodes.Contains(index) && (string.IsNullOrWhiteSpace(key) || !TryApplyParameter(context.Built, index, key, value)))
                {
                    context.Report(-1, -1, $"Could not set initial parameter \"{key}\" on \"{path}\" to {value}.");
                }
            }
        }

        private static void ValidateExposedKnobs(DspModuleDefinition module, string pathPrefix, int startNodeIndex, int endNodeIndex, FlattenContext context)
        {
            IReadOnlyList<DspExposedKnob> knobs = module.ExposedKnobs;
            for (int index = 0; index < knobs.Count; ++index)
            {
                DspExposedKnob knob = knobs[index];
                if (string.IsNullOrWhiteSpace(knob.Name))
                {
                    context.Report(-1, -1, $"Exposed knob {index + 1} in \"{module.Name}\" has no name.");
                    continue;
                }

                for (int earlier = 0; earlier < index; ++earlier)
                {
                    if (string.Equals(knobs[earlier].Name, knob.Name, StringComparison.Ordinal))
                    {
                        context.Report(-1, -1, $"More than one exposed knob is named \"{knob.Name}\" in \"{module.Name}\".");
                        break;
                    }
                }

                if (!knob.HasValidBounds)
                {
                    context.Report(-1, -1, $"Exposed knob \"{knob.Name}\" in \"{module.Name}\" has invalid range or default value.");
                }

                if (string.IsNullOrWhiteSpace(knob.NodePath) || string.IsNullOrWhiteSpace(knob.ParameterKey))
                {
                    context.Report(-1, -1, $"Exposed knob \"{knob.Name}\" in \"{module.Name}\" must name both a node path and a parameter key.");
                    continue;
                }

                string targetPath = string.IsNullOrEmpty(pathPrefix) ? knob.NodePath : $"{pathPrefix}/{knob.NodePath}";
                if (IsUnchecked(context, targetPath))
                {
                    continue;
                }

                if (!context.PathToNode.TryGetValue(targetPath, out int targetNode) || targetNode < startNodeIndex || endNodeIndex <= targetNode)
                {
                    context.Report(-1, -1, $"Exposed knob \"{knob.Name}\" targets node \"{targetPath}\", which does not exist.");
                    continue;
                }

                if (context.BypassedFlatNodes.Contains(targetNode))
                {
                    continue;
                }

                if (!HasTargetParameter(context.Built, targetNode, knob.ParameterKey))
                {
                    context.Report(-1, -1, $"Exposed knob \"{knob.Name}\" targets parameter \"{knob.ParameterKey}\" on \"{targetPath}\", which does not exist.");
                }
            }
        }

        private static void ApplyKnobOverrides(
            DspModuleDefinition child,
            string instancePath,
            IReadOnlyList<DspKnobValue> knobValues,
            int startNodeIndex,
            int endNodeIndex,
            int topNode,
            FlattenContext context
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
                    context.Report(topNode, -1, $"Module node \"{instancePath}\" has a knob override with no knob name.");
                    continue;
                }

                bool duplicate = false;
                for (int earlier = 0; earlier < index; ++earlier)
                {
                    if (string.Equals(knobValues[earlier].Knob, knobValue.Knob, StringComparison.Ordinal))
                    {
                        context.Report(topNode, -1, $"Module node \"{instancePath}\" overrides knob \"{knobValue.Knob}\" more than once.");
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
                    context.Report(topNode, -1, $"Module node \"{instancePath}\" overrides knob \"{knobValue.Knob}\", which \"{child.Name}\" does not expose.");
                    continue;
                }

                DspExposedKnob exposed = exposedKnobs[exposedIndex];
                if (!exposed.Contains(knobValue.Value))
                {
                    context.Report(
                        topNode,
                        -1,
                        $"Module node \"{instancePath}\" sets knob \"{knobValue.Knob}\" to {knobValue.Value}, outside [{exposed.MinimumValue}, {exposed.MaximumValue}]."
                    );
                    continue;
                }

                if (string.IsNullOrWhiteSpace(exposed.NodePath) || string.IsNullOrWhiteSpace(exposed.ParameterKey))
                {
                    continue;
                }

                string targetPath = string.IsNullOrEmpty(instancePath) ? exposed.NodePath : $"{instancePath}/{exposed.NodePath}";
                if (IsUnchecked(context, targetPath))
                {
                    continue;
                }

                if (!context.PathToNode.TryGetValue(targetPath, out int targetNode) || targetNode < startNodeIndex || endNodeIndex <= targetNode)
                {
                    continue;
                }

                if (context.BypassedFlatNodes.Contains(targetNode))
                {
                    continue;
                }

                if (!TryApplyParameter(context.Built, targetNode, exposed.ParameterKey, knobValue.Value))
                {
                    context.Report(topNode, -1, $"Module node \"{instancePath}\" could not apply knob \"{knobValue.Knob}\" to \"{targetPath}.{exposed.ParameterKey}\".");
                }
            }
        }

        /// <summary>Whether the graph leaves out the node at <paramref name="targetPath"/> for a known reason, so its parameters are not a problem of their own.</summary>
        private static bool IsUnchecked(FlattenContext context, string targetPath)
        {
            // A node name can hold a slash, so a source that fails can share its path with a node that plays.
            if (context.FailedSources.Contains(targetPath) && !context.PathToNode.ContainsKey(targetPath))
            {
                return true;
            }

            foreach (string prefix in context.BypassedModulePrefixes)
            {
                if (
                    string.Equals(targetPath, prefix, StringComparison.Ordinal)
                    || (prefix.Length < targetPath.Length && targetPath.StartsWith(prefix, StringComparison.Ordinal) && targetPath[prefix.Length] == '/')
                )
                {
                    return true;
                }
            }

            return false;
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

                // As in the chain's own parameter calls, a stage cannot edit the chain while one runs.
                using DspChain.ParameterScope stages = new(chain);
                if (0 <= effectIndex)
                {
                    DspEffect effect = chain[effectIndex];
                    return effect.TryGetParameterDescriptor(resolvedKey, out _) || effect.TryGetParameter(resolvedKey, out _);
                }

                foreach (DspEffect effect in chain)
                {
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

                // As in the chain's own parameter calls, a stage cannot edit the chain while one runs.
                using DspChain.ParameterScope stages = new(chain);
                if (0 <= effectIndex)
                {
                    return chain[effectIndex].TrySetParameter(resolvedKey, value);
                }

                foreach (DspEffect effect in chain)
                {
                    if (effect.TrySetParameter(resolvedKey, value))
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

        private static DspLoopLength ResolveEffectiveChildLoopLength(DspModuleDefinition child, IReadOnlyList<DspKnobValue> knobValues)
        {
            DspLoopLength declared = child.LoopLength;
            if (!declared.HasMusicalLength || knobValues == null || knobValues.Count == 0)
            {
                return declared;
            }

            IReadOnlyList<DspExposedKnob> exposedKnobs = child.ExposedKnobs;
            int valueCount = knobValues.Count;
            for (int index = 0; index < valueCount; ++index)
            {
                DspKnobValue knobValue = knobValues[index];
                int exposedIndex = FindExposedKnobIndex(exposedKnobs, knobValue.Knob);
                if (exposedIndex < 0)
                {
                    continue;
                }

                DspExposedKnob exposed = exposedKnobs[exposedIndex];
                if (string.Equals(exposed.ParameterKey, "bpm", StringComparison.Ordinal) && exposed.Contains(knobValue.Value))
                {
                    return DspLoopLength.FromBars(declared.Bars, knobValue.Value, declared.StepsPerBeat, declared.BeatsPerBar);
                }
            }

            return declared;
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

        private sealed class FlattenContext
        {
            public readonly DspGraph Built = new();
            public readonly List<string> NodePaths = new();
            public readonly List<int> TopLevelOwners = new();
            public readonly Dictionary<string, int> PathToNode = new(StringComparer.Ordinal);
            public readonly HashSet<int> BypassedFlatNodes = new();
            public readonly List<string> BypassedModulePrefixes = new();
            public readonly HashSet<string> FailedSources = new(StringComparer.Ordinal);
            public readonly List<object> AncestorIdentities;
            public readonly List<string> AncestorNames;
            public readonly ulong RootInstanceIndex;
            public readonly ISet<string> BypassedPaths;
            public readonly Action<int, int, string> Report;

            public FlattenContext(DspModuleDefinition root, ulong rootInstanceIndex, ISet<string> bypassedPaths, Action<int, int, string> report)
            {
                AncestorIdentities = new List<object> { root.Identity };
                AncestorNames = new List<string> { root.Name };
                RootInstanceIndex = rootInstanceIndex;
                BypassedPaths = bypassedPaths;
                Report = report;
            }
        }

        private readonly struct ExpandedModule
        {
            public readonly int InputNode;
            public readonly int OutputNode;
            public readonly bool HasSources;
            public readonly int StartNodeIndex;
            public readonly int EndNodeIndex;

            public ExpandedModule(int inputNode, int outputNode, bool hasSources, int startNodeIndex, int endNodeIndex)
            {
                InputNode = inputNode;
                OutputNode = outputNode;
                HasSources = hasSources;
                StartNodeIndex = startNodeIndex;
                EndNodeIndex = endNodeIndex;
            }
        }

#if UNITY_EDITOR || !UNITY_5_3_OR_NEWER
        /*
            A module has separate input and output nodes. Keep the bindings we already built,
            so the inspector and the meters agree regardless of declaration order.
        */
        internal readonly struct RootLayout
        {
            private readonly LocalNodeBinding[] _nodes;
            private readonly int _firstEdge;
            private readonly int _edgeCount;

            internal RootLayout(LocalNodeBinding[] nodes, int firstEdge, int edgeCount)
            {
                _nodes = nodes;
                _firstEdge = firstEdge;
                _edgeCount = edgeCount;
            }

            internal (int Input, int Output) FlatPorts(int node)
            {
                if (_nodes == null)
                {
                    return (node, node);
                }

                return 0 <= node && node < _nodes.Length ? (_nodes[node].InputNode, _nodes[node].OutputNode) : (-1, -1);
            }

            internal int FlatEdge(int index)
            {
                return _nodes == null ? index
                    : 0 <= index && index < _edgeCount ? _firstEdge + index
                    : -1;
            }
        }
#endif

        internal readonly struct LocalNodeBinding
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
