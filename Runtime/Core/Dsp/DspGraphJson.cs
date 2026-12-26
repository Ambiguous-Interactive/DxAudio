namespace WallstopStudios.DxAudio
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Export, import, and validation for DxAudio's versioned JSON graph interchange schema
    /// (<c>format: "dxaudio-graph"</c>, <c>version: 1</c>), driven by <see cref="DspNodeRegistry"/>.
    /// </summary>
    public static class DspGraphJson
    {
        /// <summary>Schema format identifier required on every graph document.</summary>
        public const string Format = "dxaudio-graph";

        /// <summary>Current supported schema version.</summary>
        public const int CurrentVersion = 1;

        private const string RootScope = "<root>";

        /// <summary>Serializes <paramref name="definition"/> into a formatted <c>dxaudio-graph</c> v1 JSON document.</summary>
        /// <param name="definition">The engine-free graph or module definition to export.</param>
        /// <param name="json">The formatted JSON output when export succeeds, or empty when refused.</param>
        /// <param name="errors">Named-node refusal errors when export fails, or an empty list on success.</param>
        /// <param name="moduleIdResolver">Optional mapper from a child module definition to its persisted ID (for example an asset GUID) and readable name.</param>
        /// <returns><see langword="true"/> when every node and effect is registered and exported cleanly.</returns>
        public static bool TryExport(
            DspModuleDefinition definition,
            out string json,
            out IReadOnlyList<DspGraphJsonError> errors,
            Func<DspModuleDefinition, (string ModuleId, string ModuleName)> moduleIdResolver = null
        )
        {
            List<DspGraphJsonError> collected = new();
            if (definition == null)
            {
                collected.Add(new DspGraphJsonError(RootScope, "Graph definition is null."));
                json = string.Empty;
                errors = collected;
                return false;
            }

            DspJsonValue root = DspJsonValue.Object();
            DspGraphSchema.Format.Write(root, Format);
            DspGraphSchema.Version.Write(root, CurrentVersion);
            DspGraphSchema.GraphName.Write(root, definition.Name);
            DspGraphSchema.InputNode.Write(root, definition.InputNode);
            DspGraphSchema.OutputNode.Write(root, definition.OutputNode);

            if (definition.LoopLength.IsLooped)
            {
                DspGraphSchema.LoopLength.Write(root, ExportLoopLength(definition.LoopLength));
            }

            List<DspJsonValue> nodeItems = new();
            IReadOnlyList<DspModuleNodeDefinition> nodes = definition.Nodes;
            for (int index = 0; index < nodes.Count; ++index)
            {
                DspModuleNodeDefinition node = nodes[index];
                if (node == null)
                {
                    collected.Add(new DspGraphJsonError($"nodes[{index}]", "Node entry is null."));
                    continue;
                }

                DspJsonValue nodeObj = ExportNode(node, moduleIdResolver, collected);
                if (nodeObj != null)
                {
                    nodeItems.Add(nodeObj);
                }
            }

            DspGraphSchema.Nodes.Write(root, nodeItems);

            List<DspJsonValue> edgeItems = new();
            IReadOnlyList<DspModuleEdgeDefinition> edges = definition.Edges;
            for (int index = 0; index < edges.Count; ++index)
            {
                DspModuleEdgeDefinition edge = edges[index];
                if (edge == null)
                {
                    collected.Add(new DspGraphJsonError($"edges[{index}]", "Edge entry is null."));
                    continue;
                }

                if (edge.Kind == DspPortKind.Control && (!AudioMath.IsFinite(edge.Attenuator) || !AudioMath.IsFinite(edge.Offset)))
                {
                    collected.Add(new DspGraphJsonError(edge.To, $"Control edge from \"{edge.From}\" to \"{edge.To}\" has a non-finite attenuator or offset."));
                    continue;
                }

                edgeItems.Add(ExportEdge(edge));
            }

            DspGraphSchema.Edges.Write(root, edgeItems);

            List<DspJsonValue> knobItems = new();
            IReadOnlyList<DspExposedKnob> exposedKnobs = definition.ExposedKnobs;
            for (int index = 0; index < exposedKnobs.Count; ++index)
            {
                DspExposedKnob knob = exposedKnobs[index];
                if (!knob.HasValidBounds)
                {
                    collected.Add(new DspGraphJsonError(knob.NodePath, $"Exposed knob \"{knob.Name}\" has non-finite or invalid bounds."));
                    continue;
                }

                knobItems.Add(ExportExposedKnob(knob));
            }

            DspGraphSchema.ExposedKnobs.Write(root, knobItems);

            List<DspJsonValue> parameterItems = new();
            IReadOnlyList<(string NodePath, string ParameterKey, float Value)> initialParameters = definition.InitialParameters;
            if (initialParameters != null)
            {
                for (int index = 0; index < initialParameters.Count; ++index)
                {
                    (string nodePath, string parameterKey, float value) = initialParameters[index];
                    if (!AudioMath.IsFinite(value))
                    {
                        collected.Add(new DspGraphJsonError(nodePath, $"Initial parameter \"{parameterKey}\" has a non-finite value."));
                        continue;
                    }

                    DspJsonValue paramObj = DspJsonValue.Object();
                    DspGraphSchema.NodePath.Write(paramObj, nodePath);
                    DspGraphSchema.ParameterKey.Write(paramObj, parameterKey);
                    DspGraphSchema.ParameterValue.Write(paramObj, value);
                    parameterItems.Add(paramObj);
                }
            }

            DspGraphSchema.Parameters.Write(root, parameterItems);

            if (0 < collected.Count)
            {
                json = string.Empty;
                errors = collected;
                return false;
            }

            json = root.ToFormattedJson();
            errors = Array.Empty<DspGraphJsonError>();
            return true;
        }

        /// <summary>Parses, validates against <see cref="DspNodeRegistry"/>, and builds a <see cref="DspModuleDefinition"/> from JSON.</summary>
        /// <param name="json">The JSON document to parse.</param>
        /// <param name="definition">The built graph definition on success, or <see langword="null"/> when refused.</param>
        /// <param name="errors">Named-node refusal errors when import fails, or an empty list on success.</param>
        /// <param name="moduleResolver">Optional resolver mapping a <c>"module"</c> reference string (for example an asset GUID) to a <see cref="DspModuleDefinition"/>.</param>
        /// <returns><see langword="true"/> when the document is valid and flattens without problems.</returns>
        public static bool TryImport(
            string json,
            out DspModuleDefinition definition,
            out IReadOnlyList<DspGraphJsonError> errors,
            Func<string, DspModuleDefinition> moduleResolver = null
        )
        {
            List<DspGraphJsonError> collected = new();
            DspModuleDefinition built = ReadDocument(json, moduleResolver, collected);
            definition = built;
            errors = collected;
            return built != null;
        }

        /// <summary>Validates a <c>dxaudio-graph</c> JSON document without returning the built definition.</summary>
        public static bool TryValidate(string json, out IReadOnlyList<DspGraphJsonError> errors, Func<string, DspModuleDefinition> moduleResolver = null)
        {
            return TryImport(json, out _, out errors, moduleResolver);
        }

        private static DspJsonValue ExportNode(
            DspModuleNodeDefinition node,
            Func<DspModuleDefinition, (string ModuleId, string ModuleName)> moduleIdResolver,
            List<DspGraphJsonError> errors
        )
        {
            string nodeName = string.IsNullOrWhiteSpace(node.Name) ? "<unnamed>" : node.Name;
            if (node.HasConflictingPayload)
            {
                errors.Add(new DspGraphJsonError(nodeName, "Node has more than one of chain, source, or module assigned."));
                return null;
            }

            DspJsonValue obj = DspJsonValue.Object();
            DspGraphSchema.NodeName.Write(obj, node.Name);

            if (node.IsModule)
            {
                DspGraphSchema.Type.Write(obj, DspNodeRegistry.ModuleTypeId);
                (string moduleId, string moduleName) = moduleIdResolver != null ? moduleIdResolver(node.Module) : (node.Module.Name, node.Module.Name);
                if (string.IsNullOrWhiteSpace(moduleId))
                {
                    errors.Add(new DspGraphJsonError(nodeName, $"Module reference \"{node.Module.Name}\" has no exportable identifier."));
                    return null;
                }

                DspGraphSchema.ModuleId.Write(obj, moduleId);
                if (!string.IsNullOrWhiteSpace(moduleName))
                {
                    DspGraphSchema.ModuleName.Write(obj, moduleName);
                }

                if (0 < node.KnobValues.Count)
                {
                    List<DspJsonValue> knobs = new();
                    for (int index = 0; index < node.KnobValues.Count; ++index)
                    {
                        DspKnobValue kv = node.KnobValues[index];
                        if (!AudioMath.IsFinite(kv.Value))
                        {
                            errors.Add(new DspGraphJsonError(nodeName, $"Module knob \"{kv.Knob}\" has a non-finite value."));
                            continue;
                        }

                        DspJsonValue kvObj = DspJsonValue.Object();
                        DspGraphSchema.Knob.Write(kvObj, kv.Knob);
                        DspGraphSchema.KnobValueNumber.Write(kvObj, kv.Value);
                        knobs.Add(kvObj);
                    }

                    DspGraphSchema.KnobValues.Write(obj, knobs);
                }

                return obj;
            }

            if (node.IsSource)
            {
                DspSource source = node.SourceFactory();
                if (source == null)
                {
                    string problem = node.SourceProblem?.Invoke();
                    errors.Add(new DspGraphJsonError(nodeName, string.IsNullOrEmpty(problem) ? "Source factory returned null." : problem));
                    return null;
                }

                if (!DspNodeRegistry.TryGetByRuntimeType(source.GetType(), out DspNodeDescriptor descriptor))
                {
                    errors.Add(new DspGraphJsonError(nodeName, $"Source type \"{source.GetType().Name}\" is not registered in DspNodeRegistry."));
                    return null;
                }

                DspGraphSchema.Type.Write(obj, descriptor.TypeId);
                DspJsonValue props = DspJsonValue.Object();
                descriptor.ExportProperties(source, props);
                DspGraphSchema.Settings.Write(obj, props);
                return obj;
            }

            if (node.HasChain)
            {
                DspChain chain = node.ChainFactory();
                if (chain == null)
                {
                    errors.Add(new DspGraphJsonError(nodeName, "Chain factory returned null."));
                    return null;
                }

                DspGraphSchema.Type.Write(obj, DspNodeRegistry.ChainTypeId);
                List<DspJsonValue> effects = new();
                for (int index = 0; index < chain.Count; ++index)
                {
                    DspEffect effect = chain[index];
                    if (effect == null)
                    {
                        continue;
                    }

                    if (!DspNodeRegistry.TryGetByRuntimeType(effect.GetType(), out DspNodeDescriptor effectDescriptor))
                    {
                        errors.Add(new DspGraphJsonError(nodeName, $"Chain effect[{index}] type \"{effect.GetType().Name}\" is not registered in DspNodeRegistry."));
                        continue;
                    }

                    DspJsonValue effectObj = DspJsonValue.Object();
                    DspGraphSchema.Type.Write(effectObj, effectDescriptor.TypeId);
                    DspJsonValue effectProps = DspJsonValue.Object();
                    effectDescriptor.ExportProperties(effect, effectProps);
                    DspGraphSchema.Settings.Write(effectObj, effectProps);
                    effects.Add(effectObj);
                }

                DspGraphSchema.Effects.Write(obj, effects);
                return obj;
            }

            DspGraphSchema.Type.Write(obj, DspNodeRegistry.JunctionTypeId);
            return obj;
        }

        private static DspJsonValue ExportEdge(DspModuleEdgeDefinition edge)
        {
            DspJsonValue obj = DspJsonValue.Object();
            DspGraphSchema.From.Write(obj, edge.From);
            DspGraphSchema.To.Write(obj, edge.To);
            if (edge.Kind == DspPortKind.Control)
            {
                DspGraphSchema.ControlKind.Write(obj, edge.Kind);
                DspGraphSchema.EdgeParameterKey.Write(obj, edge.ParameterKey);
                DspGraphSchema.Attenuator.Write(obj, edge.Attenuator);
                DspGraphSchema.Offset.Write(obj, edge.Offset);
                if (0 <= edge.TargetEffectIndex)
                {
                    DspGraphSchema.TargetEffectIndex.Write(obj, edge.TargetEffectIndex);
                }
            }

            return obj;
        }

        private static DspJsonValue ExportExposedKnob(DspExposedKnob knob)
        {
            DspJsonValue obj = DspJsonValue.Object();
            DspGraphSchema.KnobName.Write(obj, knob.Name);
            DspGraphSchema.NodePath.Write(obj, knob.NodePath);
            DspGraphSchema.ParameterKey.Write(obj, knob.ParameterKey);
            DspGraphSchema.DefaultValue.Write(obj, knob.DefaultValue);
            DspGraphSchema.MinimumValue.Write(obj, knob.MinimumValue);
            DspGraphSchema.MaximumValue.Write(obj, knob.MaximumValue);
            return obj;
        }

        private static DspJsonValue ExportLoopLength(DspLoopLength loopLength)
        {
            DspJsonValue obj = DspJsonValue.Object();
            DspGraphSchema.Bars.Write(obj, loopLength.Bars);
            DspGraphSchema.BeatsPerBar.Write(obj, loopLength.BeatsPerBar);
            DspGraphSchema.StepsPerBeat.Write(obj, loopLength.StepsPerBeat);
            DspGraphSchema.Bpm.Write(obj, loopLength.Bpm);
            DspGraphSchema.LoopSeconds.Write(obj, loopLength.LoopSeconds);
            return obj;
        }

        /// <summary>Builds the graph, or returns null and adds an error for each problem.</summary>
        private static DspModuleDefinition ReadDocument(string json, Func<string, DspModuleDefinition> moduleResolver, List<DspGraphJsonError> errors)
        {
            if (!DspJsonValue.TryParse(json, out DspJsonValue root, out string parseError))
            {
                errors.Add(new DspGraphJsonError(RootScope, parseError));
                return null;
            }

            if (!root.IsObject)
            {
                errors.Add(new DspGraphJsonError(RootScope, "Root JSON value must be an object."));
                return null;
            }

            // Another format or version can have other keys, so say only that this is one.
            DspGraphSchema.Format.Read(root, RootScope, errors);
            DspGraphSchema.Version.Read(root, RootScope, errors);
            if (0 < errors.Count)
            {
                return null;
            }

            DspGraphSchema.Document.RefuseUnknown(root, RootScope, errors);
            string graphName = DspGraphSchema.GraphName.Read(root, RootScope, errors);
            string inputNode = DspGraphSchema.InputNode.Read(root, RootScope, errors);
            string outputNode = DspGraphSchema.OutputNode.Read(root, RootScope, errors);
            DspLoopLength loopLength = ReadLoopLength(root, errors);
            HashSet<string> nodeNames = new(StringComparer.Ordinal);
            List<DspModuleNodeDefinition> nodes = ReadNodes(root, moduleResolver, nodeNames, errors);
            List<DspModuleEdgeDefinition> edges = ReadEdges(root, nodeNames, errors);
            List<DspExposedKnob> exposedKnobs = ReadExposedKnobs(root, errors);
            List<(string NodePath, string ParameterKey, float Value)> parameters = ReadParameters(root, errors);
            if (0 < errors.Count)
            {
                return null;
            }

            DspModuleDefinition built = new(graphName, nodes, edges, inputNode, outputNode, exposedKnobs, null, loopLength) { InitialParameters = parameters };
            IReadOnlyList<string> problems = DspModuleFlattener.FindProblems(built);
            for (int index = 0; index < problems.Count; ++index)
            {
                string problem = problems[index];
                string nodeName = ExtractQuotedName(problem);
                errors.Add(new DspGraphJsonError(string.IsNullOrEmpty(nodeName) ? graphName : nodeName, problem));
            }

            return errors.Count == 0 ? built : null;
        }

        /// <summary>Reads each object of an array with its place, and adds an error for each item that is not an object.</summary>
        private static List<(int Index, DspJsonValue Item)> ReadObjects(DspJsonField<List<DspJsonValue>> field, DspJsonValue owner, string scope, List<DspGraphJsonError> errors)
        {
            List<(int Index, DspJsonValue Item)> objects = new();
            List<DspJsonValue> items = field.Read(owner, scope, errors);
            for (int index = 0; index < items.Count; ++index)
            {
                if (items[index].IsObject)
                {
                    objects.Add((index, items[index]));
                }
                else
                {
                    errors.Add(new DspGraphJsonError(scope, $"{field.Key}[{index}] must be an object."));
                }
            }

            return objects;
        }

        private static List<DspModuleNodeDefinition> ReadNodes(
            DspJsonValue root,
            Func<string, DspModuleDefinition> moduleResolver,
            HashSet<string> nodeNames,
            List<DspGraphJsonError> errors
        )
        {
            List<DspModuleNodeDefinition> nodes = new();
            foreach ((int index, DspJsonValue item) in ReadObjects(DspGraphSchema.Nodes, root, RootScope, errors))
            {
                string name = DspGraphSchema.NodeName.Read(item, $"nodes[{index}]", errors);
                string scope = name.Length == 0 ? $"nodes[{index}]" : name;
                if (name.Length != 0 && !nodeNames.Add(name))
                {
                    errors.Add(new DspGraphJsonError(scope, $"Duplicate node name \"{name}\"."));
                }

                string typeId = DspGraphSchema.Type.Read(item, scope, errors);
                if (typeId.Length == 0)
                {
                    continue;
                }

                if (!DspNodeRegistry.TryGetByTypeId(typeId, out DspNodeDescriptor descriptor))
                {
                    errors.Add(new DspGraphJsonError(scope, $"Unknown node type \"{typeId}\"."));
                    continue;
                }

                if (descriptor.IsEffect)
                {
                    errors.Add(new DspGraphJsonError(scope, $"Effect type \"{typeId}\" must appear inside a \"chain\" node's \"effects\" array."));
                    continue;
                }

                DspGraphSchema.ObjectOf(descriptor).RefuseUnknown(item, scope, errors);
                DspModuleNodeDefinition node = ReadNode(scope, descriptor, item, moduleResolver, errors);
                if (node != null)
                {
                    nodes.Add(node);
                }
            }

            return nodes;
        }

        private static DspModuleNodeDefinition ReadNode(
            string nodeName,
            DspNodeDescriptor descriptor,
            DspJsonValue item,
            Func<string, DspModuleDefinition> moduleResolver,
            List<DspGraphJsonError> errors
        )
        {
            switch (descriptor.TypeId)
            {
                case DspNodeRegistry.JunctionTypeId:
                    return DspModuleNodeDefinition.ForJunction(nodeName);
                case DspNodeRegistry.ChainTypeId:
                    return ReadChainNode(nodeName, item, errors);
                case DspNodeRegistry.ModuleTypeId:
                    return ReadModuleNode(nodeName, item, moduleResolver, errors);
                default:
                    DspJsonValue settings = DspGraphSchema.Settings.Read(item, nodeName, errors);
                    _ = CreateNode(descriptor, settings, nodeName, errors);
                    return DspModuleNodeDefinition.ForSource(nodeName, () => (DspSource)CreateNode(descriptor, settings, nodeName, new List<DspGraphJsonError>()));
            }
        }

        /// <summary>Creates a source or an effect with <paramref name="settings"/>, and adds an error for each setting that it refuses.</summary>
        private static object CreateNode(DspNodeDescriptor descriptor, DspJsonValue settings, string nodeName, List<DspGraphJsonError> errors)
        {
            object node = descriptor.CreateNode();
            descriptor.ImportProperties(node, settings, nodeName, errors);
            return node;
        }

        private static DspModuleNodeDefinition ReadChainNode(string nodeName, DspJsonValue item, List<DspGraphJsonError> errors)
        {
            List<(DspNodeDescriptor Descriptor, DspJsonValue Settings)> stages = new();
            foreach ((int index, DspJsonValue effect) in ReadObjects(DspGraphSchema.Effects, item, nodeName, errors))
            {
                int errorCount = errors.Count;
                DspGraphSchema.Effect.RefuseUnknown(effect, nodeName, errors);
                string typeId = DspGraphSchema.Type.Read(effect, nodeName, errors);
                DspJsonValue settings = DspGraphSchema.Settings.Read(effect, nodeName, errors);
                bool isKnown = DspNodeRegistry.TryGetByTypeId(typeId, out DspNodeDescriptor descriptor);
                if (isKnown && descriptor.IsEffect)
                {
                    _ = CreateNode(descriptor, settings, nodeName, errors);
                    stages.Add((descriptor, settings));
                }
                else if (typeId.Length != 0)
                {
                    errors.Add(new DspGraphJsonError(nodeName, isKnown ? $"Type \"{typeId}\" is not an effect." : $"Unknown effect type \"{typeId}\"."));
                }

                NameItem($"effects[{index}]", errors, errorCount);
            }

            return DspModuleNodeDefinition.ForChain(nodeName, () =>
            {
                DspChain chain = new();
                List<DspGraphJsonError> ignored = new();
                foreach ((DspNodeDescriptor descriptor, DspJsonValue settings) in stages)
                {
                    chain.Add((DspEffect)CreateNode(descriptor, settings, nodeName, ignored));
                }

                return chain;
            });
        }

        private static DspModuleNodeDefinition ReadModuleNode(string nodeName, DspJsonValue item, Func<string, DspModuleDefinition> moduleResolver, List<DspGraphJsonError> errors)
        {
            List<DspKnobValue> knobValues = new();
            foreach ((int index, DspJsonValue knobItem) in ReadObjects(DspGraphSchema.KnobValues, item, nodeName, errors))
            {
                int errorCount = errors.Count;
                DspGraphSchema.KnobValue.RefuseUnknown(knobItem, nodeName, errors);
                string knob = DspGraphSchema.Knob.Read(knobItem, nodeName, errors);
                knobValues.Add(new DspKnobValue(knob, DspGraphSchema.KnobValueNumber.Read(knobItem, nodeName, errors)));
                NameItem($"knobValues[{index}]", errors, errorCount);
            }

            // The import needs no name, but a value of another type is still a mistake.
            _ = DspGraphSchema.ModuleName.Read(item, nodeName, errors);
            string moduleId = DspGraphSchema.ModuleId.Read(item, nodeName, errors);
            if (moduleId.Length == 0)
            {
                return null;
            }

            DspModuleDefinition module = moduleResolver?.Invoke(moduleId);
            if (module == null)
            {
                errors.Add(new DspGraphJsonError(nodeName, $"Module reference \"{moduleId}\" could not be resolved."));
                return null;
            }

            return DspModuleNodeDefinition.ForModule(nodeName, module, knobValues);
        }

        /// <summary>Puts <paramref name="place"/>, such as <c>effects[1]</c>, before each error from <paramref name="firstError"/> on.</summary>
        private static void NameItem(string place, List<DspGraphJsonError> errors, int firstError)
        {
            for (int index = firstError; index < errors.Count; ++index)
            {
                errors[index] = new DspGraphJsonError(errors[index].NodeName, $"{place}: {errors[index].Reason}");
            }
        }

        private static List<DspModuleEdgeDefinition> ReadEdges(DspJsonValue root, HashSet<string> nodeNames, List<DspGraphJsonError> errors)
        {
            List<DspModuleEdgeDefinition> edges = new();
            foreach ((int index, DspJsonValue item) in ReadObjects(DspGraphSchema.Edges, root, RootScope, errors))
            {
                int errorCount = errors.Count;
                edges.Add(ReadEdge(item, nodeNames, errors));
                NameItem($"edges[{index}]", errors, errorCount);
            }

            return edges;
        }

        /// <summary>Reads an edge, and gives each error to the node that the edge ends at.</summary>
        private static DspModuleEdgeDefinition ReadEdge(DspJsonValue item, HashSet<string> nodeNames, List<DspGraphJsonError> errors)
        {
            string to = DspGraphSchema.To.Read(item, RootScope, errors);
            string from = DspGraphSchema.From.Read(item, to, errors);
            foreach (string name in new[] { from, to })
            {
                // With no nodes at all, that is the only problem to name.
                if (name.Length != 0 && nodeNames.Count != 0 && !nodeNames.Contains(name))
                {
                    errors.Add(new DspGraphJsonError(name, $"The edge names an unknown node \"{name}\"."));
                }
            }

            // The kind says which keys the edge takes, so a wrong one is the only error to give for them.
            int errorCount = errors.Count;
            DspPortKind kind = DspGraphSchema.AudioKind.Read(item, to, errors);
            if (kind != DspPortKind.Control)
            {
                if (errors.Count == errorCount)
                {
                    DspGraphSchema.AudioEdge.RefuseUnknown(item, to, errors);
                }

                return DspModuleEdgeDefinition.ForAudio(from, to);
            }

            DspGraphSchema.ControlEdge.RefuseUnknown(item, to, errors);
            string parameterKey = DspGraphSchema.EdgeParameterKey.Read(item, to, errors);
            float attenuator = DspGraphSchema.Attenuator.Read(item, to, errors);
            float offset = DspGraphSchema.Offset.Read(item, to, errors);
            int targetEffectIndex = DspGraphSchema.TargetEffectIndex.Read(item, to, errors);
            return DspModuleEdgeDefinition.ForModulation(from, DspParameterAddress.OfEdge(to, parameterKey, targetEffectIndex), attenuator, offset);
        }

        private static List<DspExposedKnob> ReadExposedKnobs(DspJsonValue root, List<DspGraphJsonError> errors)
        {
            List<DspExposedKnob> knobs = new();
            foreach ((int index, DspJsonValue item) in ReadObjects(DspGraphSchema.ExposedKnobs, root, RootScope, errors))
            {
                string scope = $"exposedKnobs[{index}]";
                int errorCount = errors.Count;
                DspGraphSchema.ExposedKnob.RefuseUnknown(item, scope, errors);
                string name = DspGraphSchema.KnobName.Read(item, scope, errors);
                string nodePath = DspGraphSchema.NodePath.Read(item, scope, errors);
                string parameterKey = DspGraphSchema.ParameterKey.Read(item, scope, errors);
                float defaultValue = DspGraphSchema.DefaultValue.Read(item, scope, errors);
                float minimumValue = DspGraphSchema.MinimumValue.Read(item, scope, errors);
                float maximumValue = DspGraphSchema.MaximumValue.Read(item, scope, errors);
                DspExposedKnob knob = new(name, new(nodePath, parameterKey), defaultValue, minimumValue, maximumValue);
                if (errors.Count == errorCount && !knob.HasValidBounds)
                {
                    errors.Add(new DspGraphJsonError(nodePath, $"Exposed knob \"{name}\" has invalid bounds [{minimumValue}, {maximumValue}] with default {defaultValue}."));
                }

                knobs.Add(knob);
            }

            return knobs;
        }

        private static List<(string NodePath, string ParameterKey, float Value)> ReadParameters(DspJsonValue root, List<DspGraphJsonError> errors)
        {
            List<(string NodePath, string ParameterKey, float Value)> parameters = new();
            foreach ((int index, DspJsonValue item) in ReadObjects(DspGraphSchema.Parameters, root, RootScope, errors))
            {
                string scope = $"parameters[{index}]";
                DspGraphSchema.Parameter.RefuseUnknown(item, scope, errors);
                string nodePath = DspGraphSchema.NodePath.Read(item, scope, errors);
                string parameterKey = DspGraphSchema.ParameterKey.Read(item, scope, errors);
                parameters.Add((nodePath, parameterKey, DspGraphSchema.ParameterValue.Read(item, scope, errors)));
            }

            return parameters;
        }

        private static DspLoopLength ReadLoopLength(DspJsonValue root, List<DspGraphJsonError> errors)
        {
            const string scope = "loopLength";
            DspJsonValue item = DspGraphSchema.LoopLength.Read(root, RootScope, errors);
            DspGraphSchema.Loop.RefuseUnknown(item, scope, errors);
            return new DspLoopLength
            {
                Bars = DspGraphSchema.Bars.Read(item, scope, errors),
                BeatsPerBar = DspGraphSchema.BeatsPerBar.Read(item, scope, errors),
                StepsPerBeat = DspGraphSchema.StepsPerBeat.Read(item, scope, errors),
                Bpm = DspGraphSchema.Bpm.Read(item, scope, errors),
                LoopSeconds = DspGraphSchema.LoopSeconds.Read(item, scope, errors),
            };
        }

        private static string ExtractQuotedName(string message)
        {
            if (string.IsNullOrEmpty(message))
            {
                return string.Empty;
            }

            int start = message.IndexOf('"');
            if (start < 0)
            {
                return string.Empty;
            }

            int end = message.IndexOf('"', start + 1);
            if (end <= start + 1)
            {
                return string.Empty;
            }

            return message.Substring(start + 1, end - start - 1);
        }
    }
}
