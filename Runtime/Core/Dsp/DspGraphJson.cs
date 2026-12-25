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
                collected.Add(new DspGraphJsonError("<root>", "Graph definition is null."));
                json = string.Empty;
                errors = collected;
                return false;
            }

            DspJsonValue root = DspJsonValue.Object();
            root.Set("format", DspJsonValue.FromString(Format));
            root.Set("version", DspJsonValue.FromInt(CurrentVersion));
            root.Set("name", DspJsonValue.FromString(definition.Name));
            root.Set("inputNode", DspJsonValue.FromString(definition.InputNode));
            root.Set("outputNode", DspJsonValue.FromString(definition.OutputNode));

            if (definition.LoopLength.IsLooped)
            {
                root.Set("loopLength", ExportLoopLength(definition.LoopLength));
            }

            DspJsonValue nodesArray = DspJsonValue.Array();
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
                    nodesArray.Add(nodeObj);
                }
            }

            root.Set("nodes", nodesArray);

            DspJsonValue edgesArray = DspJsonValue.Array();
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

                edgesArray.Add(ExportEdge(edge));
            }

            root.Set("edges", edgesArray);

            DspJsonValue knobsArray = DspJsonValue.Array();
            IReadOnlyList<DspExposedKnob> exposedKnobs = definition.ExposedKnobs;
            for (int index = 0; index < exposedKnobs.Count; ++index)
            {
                DspExposedKnob knob = exposedKnobs[index];
                if (!knob.HasValidBounds)
                {
                    collected.Add(new DspGraphJsonError(knob.NodePath, $"Exposed knob \"{knob.Name}\" has non-finite or invalid bounds."));
                    continue;
                }

                knobsArray.Add(ExportExposedKnob(knob));
            }

            root.Set("exposedKnobs", knobsArray);

            DspJsonValue parametersArray = DspJsonValue.Array();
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
                    paramObj.Set("nodePath", DspJsonValue.FromString(nodePath ?? string.Empty));
                    paramObj.Set("parameterKey", DspJsonValue.FromString(parameterKey ?? string.Empty));
                    paramObj.Set("value", DspJsonValue.FromFloat(value));
                    parametersArray.Add(paramObj);
                }
            }

            root.Set("parameters", parametersArray);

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
            if (!DspJsonValue.TryParse(json, out DspJsonValue root, out string parseError))
            {
                collected.Add(new DspGraphJsonError("<root>", parseError));
                definition = null;
                errors = collected;
                return false;
            }

            if (!root.IsObject)
            {
                collected.Add(new DspGraphJsonError("<root>", "Root JSON value must be an object."));
                definition = null;
                errors = collected;
                return false;
            }

            ValidateHeader(root, collected);
            if (0 < collected.Count)
            {
                definition = null;
                errors = collected;
                return false;
            }

            string graphName = ReadOptionalString(root, "name", "<root>", "Graph", collected);
            string inputNode = ReadOptionalString(root, "inputNode", "<root>", string.Empty, collected);
            string outputNode = ReadOptionalString(root, "outputNode", "<root>", string.Empty, collected);
            DspLoopLength loopLength = ReadOptionalLoopLength(root, collected);

            List<DspModuleNodeDefinition> nodes = new();
            HashSet<string> nodeNames = new(StringComparer.Ordinal);
            ReadNodes(root, moduleResolver, nodes, nodeNames, collected);

            List<DspModuleEdgeDefinition> edges = new();
            ReadEdges(root, nodeNames, edges, collected);

            List<DspExposedKnob> exposedKnobs = new();
            ReadExposedKnobs(root, exposedKnobs, collected);

            List<(string NodePath, string ParameterKey, float Value)> initialParameters = new();
            ReadInitialParameters(root, initialParameters, collected);

            if (0 < collected.Count)
            {
                definition = null;
                errors = collected;
                return false;
            }

            DspModuleDefinition built = new(graphName, nodes, edges, inputNode, outputNode, exposedKnobs, null, loopLength);
            if (0 < initialParameters.Count)
            {
                built.InitialParameters = initialParameters.ToArray();
            }

            IReadOnlyList<string> flattenProblems = DspModuleFlattener.FindProblems(built);
            if (0 < flattenProblems.Count)
            {
                for (int index = 0; index < flattenProblems.Count; ++index)
                {
                    string problem = flattenProblems[index];
                    string extractedNode = ExtractQuotedName(problem);
                    collected.Add(new DspGraphJsonError(string.IsNullOrEmpty(extractedNode) ? graphName : extractedNode, problem));
                }

                definition = null;
                errors = collected;
                return false;
            }

            definition = built;
            errors = Array.Empty<DspGraphJsonError>();
            return true;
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
            obj.Set("name", DspJsonValue.FromString(node.Name));

            if (node.IsModule)
            {
                obj.Set("type", DspJsonValue.FromString(DspNodeRegistry.ModuleTypeId));
                (string moduleId, string moduleName) = moduleIdResolver != null ? moduleIdResolver(node.Module) : (node.Module.Name, node.Module.Name);
                if (string.IsNullOrWhiteSpace(moduleId))
                {
                    errors.Add(new DspGraphJsonError(nodeName, $"Module reference \"{node.Module.Name}\" has no exportable identifier."));
                    return null;
                }

                obj.Set("module", DspJsonValue.FromString(moduleId));
                if (!string.IsNullOrWhiteSpace(moduleName))
                {
                    obj.Set("moduleName", DspJsonValue.FromString(moduleName));
                }

                if (0 < node.KnobValues.Count)
                {
                    DspJsonValue knobs = DspJsonValue.Array();
                    for (int index = 0; index < node.KnobValues.Count; ++index)
                    {
                        DspKnobValue kv = node.KnobValues[index];
                        if (!AudioMath.IsFinite(kv.Value))
                        {
                            errors.Add(new DspGraphJsonError(nodeName, $"Module knob \"{kv.Knob}\" has a non-finite value."));
                            continue;
                        }

                        DspJsonValue kvObj = DspJsonValue.Object();
                        kvObj.Set("knob", DspJsonValue.FromString(kv.Knob ?? string.Empty));
                        kvObj.Set("value", DspJsonValue.FromFloat(kv.Value));
                        knobs.Add(kvObj);
                    }

                    obj.Set("knobValues", knobs);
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

                obj.Set("type", DspJsonValue.FromString(descriptor.TypeId));
                DspJsonValue props = DspJsonValue.Object();
                descriptor.ExportProperties(source, props);
                obj.Set("properties", props);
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

                obj.Set("type", DspJsonValue.FromString(DspNodeRegistry.ChainTypeId));
                DspJsonValue effectsArray = DspJsonValue.Array();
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
                    effectObj.Set("type", DspJsonValue.FromString(effectDescriptor.TypeId));
                    DspJsonValue effectProps = DspJsonValue.Object();
                    effectDescriptor.ExportProperties(effect, effectProps);
                    effectObj.Set("properties", effectProps);
                    effectsArray.Add(effectObj);
                }

                obj.Set("effects", effectsArray);
                return obj;
            }

            obj.Set("type", DspJsonValue.FromString(DspNodeRegistry.JunctionTypeId));
            return obj;
        }

        private static DspJsonValue ExportEdge(DspModuleEdgeDefinition edge)
        {
            DspJsonValue obj = DspJsonValue.Object();
            obj.Set("from", DspJsonValue.FromString(edge.From));
            obj.Set("to", DspJsonValue.FromString(edge.To));
            if (edge.Kind == DspPortKind.Control)
            {
                obj.Set("kind", DspJsonValue.FromString("control"));
                obj.Set("parameterKey", DspJsonValue.FromString(edge.ParameterKey));
                obj.Set("attenuator", DspJsonValue.FromFloat(edge.Attenuator));
                obj.Set("offset", DspJsonValue.FromFloat(edge.Offset));
                if (0 <= edge.TargetEffectIndex)
                {
                    obj.Set("targetEffectIndex", DspJsonValue.FromInt(edge.TargetEffectIndex));
                }
            }

            return obj;
        }

        private static DspJsonValue ExportExposedKnob(DspExposedKnob knob)
        {
            DspJsonValue obj = DspJsonValue.Object();
            obj.Set("name", DspJsonValue.FromString(knob.Name ?? string.Empty));
            obj.Set("nodePath", DspJsonValue.FromString(knob.NodePath ?? string.Empty));
            obj.Set("parameterKey", DspJsonValue.FromString(knob.ParameterKey ?? string.Empty));
            obj.Set("defaultValue", DspJsonValue.FromFloat(knob.DefaultValue));
            obj.Set("minimumValue", DspJsonValue.FromFloat(knob.MinimumValue));
            obj.Set("maximumValue", DspJsonValue.FromFloat(knob.MaximumValue));
            return obj;
        }

        private static DspJsonValue ExportLoopLength(DspLoopLength loopLength)
        {
            DspJsonValue obj = DspJsonValue.Object();
            obj.Set("bars", DspJsonValue.FromInt(loopLength.Bars));
            obj.Set("beatsPerBar", DspJsonValue.FromInt(loopLength.BeatsPerBar));
            obj.Set("stepsPerBeat", DspJsonValue.FromInt(loopLength.StepsPerBeat));
            obj.Set("bpm", DspJsonValue.FromFloat(loopLength.Bpm));
            obj.Set("loopSeconds", DspJsonValue.FromFloat(loopLength.LoopSeconds));
            return obj;
        }

        private static void ValidateHeader(DspJsonValue root, List<DspGraphJsonError> errors)
        {
            if (!root.TryGetProperty("format", out DspJsonValue formatValue) || !formatValue.IsString)
            {
                errors.Add(new DspGraphJsonError("<root>", $"Missing required string \"format\" (expected \"{Format}\")."));
            }
            else if (!string.Equals(formatValue.StringValue, Format, StringComparison.Ordinal))
            {
                errors.Add(new DspGraphJsonError("<root>", $"Unsupported format \"{formatValue.StringValue}\" (expected \"{Format}\")."));
            }

            if (!root.TryGetProperty("version", out DspJsonValue versionValue) || !versionValue.TryGetInt32(out int version))
            {
                errors.Add(new DspGraphJsonError("<root>", $"Missing required integer \"version\" (expected {CurrentVersion})."));
            }
            else if (version != CurrentVersion)
            {
                errors.Add(new DspGraphJsonError("<root>", $"Unsupported schema version {version} (expected {CurrentVersion})."));
            }
        }

        private static void ReadNodes(
            DspJsonValue root,
            Func<string, DspModuleDefinition> moduleResolver,
            List<DspModuleNodeDefinition> nodes,
            HashSet<string> nodeNames,
            List<DspGraphJsonError> errors
        )
        {
            if (!root.TryGetProperty("nodes", out DspJsonValue nodesValue) || !nodesValue.IsArray)
            {
                errors.Add(new DspGraphJsonError("<root>", "Missing required \"nodes\" array."));
                return;
            }

            List<DspJsonValue> items = nodesValue.ArrayItems;
            for (int index = 0; index < items.Count; ++index)
            {
                string fallbackName = $"nodes[{index}]";
                DspJsonValue item = items[index];
                if (!item.IsObject)
                {
                    errors.Add(new DspGraphJsonError(fallbackName, "Node entry must be a JSON object."));
                    continue;
                }

                if (!item.TryGetProperty("name", out DspJsonValue nameValue) || !nameValue.IsString || string.IsNullOrWhiteSpace(nameValue.StringValue))
                {
                    errors.Add(new DspGraphJsonError(fallbackName, "Node is missing a non-empty \"name\" string."));
                    continue;
                }

                string nodeName = nameValue.StringValue;
                if (!nodeNames.Add(nodeName))
                {
                    errors.Add(new DspGraphJsonError(nodeName, $"Duplicate node name \"{nodeName}\"."));
                    continue;
                }

                if (!item.TryGetProperty("type", out DspJsonValue typeValue) || !typeValue.IsString || string.IsNullOrWhiteSpace(typeValue.StringValue))
                {
                    errors.Add(new DspGraphJsonError(nodeName, "Node is missing a non-empty \"type\" string."));
                    continue;
                }

                string typeId = typeValue.StringValue;
                if (!DspNodeRegistry.TryGetByTypeId(typeId, out DspNodeDescriptor descriptor))
                {
                    errors.Add(new DspGraphJsonError(nodeName, $"Unknown node type \"{typeId}\"."));
                    continue;
                }

                if (descriptor.IsEffect)
                {
                    errors.Add(new DspGraphJsonError(nodeName, $"Effect type \"{typeId}\" must appear inside a \"chain\" node's \"effects\" array."));
                    continue;
                }

                if (string.Equals(typeId, DspNodeRegistry.JunctionTypeId, StringComparison.Ordinal))
                {
                    nodes.Add(DspModuleNodeDefinition.ForJunction(nodeName));
                    continue;
                }

                if (string.Equals(typeId, DspNodeRegistry.ChainTypeId, StringComparison.Ordinal))
                {
                    DspModuleNodeDefinition chainNode = ReadChainNode(nodeName, item, errors);
                    if (chainNode != null)
                    {
                        nodes.Add(chainNode);
                    }

                    continue;
                }

                if (string.Equals(typeId, DspNodeRegistry.ModuleTypeId, StringComparison.Ordinal))
                {
                    DspModuleNodeDefinition moduleNode = ReadModuleNode(nodeName, item, moduleResolver, errors);
                    if (moduleNode != null)
                    {
                        nodes.Add(moduleNode);
                    }

                    continue;
                }

                DspModuleNodeDefinition sourceNode = ReadSourceNode(nodeName, descriptor, item, errors);
                if (sourceNode != null)
                {
                    nodes.Add(sourceNode);
                }
            }
        }

        private static DspModuleNodeDefinition ReadSourceNode(string nodeName, DspNodeDescriptor descriptor, DspJsonValue nodeObj, List<DspGraphJsonError> errors)
        {
            DspJsonValue properties = nodeObj.TryGetProperty("properties", out DspJsonValue rawProperties) ? rawProperties : null;
            DspSource prototype = descriptor.SourceFactory();
            if (!descriptor.ImportProperties(prototype, properties, nodeName, errors))
            {
                return null;
            }

            return DspModuleNodeDefinition.ForSource(nodeName, () =>
            {
                DspSource instance = descriptor.SourceFactory();
                List<DspGraphJsonError> ignored = new();
                descriptor.ImportProperties(instance, properties, nodeName, ignored);
                return instance;
            });
        }

        private static DspModuleNodeDefinition ReadChainNode(string nodeName, DspJsonValue nodeObj, List<DspGraphJsonError> errors)
        {
            List<(DspNodeDescriptor Descriptor, DspJsonValue Properties)> stages = new();
            if (nodeObj.TryGetProperty("effects", out DspJsonValue effectsValue) && !effectsValue.IsNull)
            {
                if (!effectsValue.IsArray)
                {
                    errors.Add(new DspGraphJsonError(nodeName, "\"effects\" must be an array of effect stage objects."));
                    return null;
                }

                bool valid = true;
                List<DspJsonValue> items = effectsValue.ArrayItems;
                for (int index = 0; index < items.Count; ++index)
                {
                    DspJsonValue stageObj = items[index];
                    if (!stageObj.IsObject)
                    {
                        errors.Add(new DspGraphJsonError(nodeName, $"Chain effect[{index}] must be a JSON object."));
                        valid = false;
                        continue;
                    }

                    if (!stageObj.TryGetProperty("type", out DspJsonValue typeValue) || !typeValue.IsString || string.IsNullOrWhiteSpace(typeValue.StringValue))
                    {
                        errors.Add(new DspGraphJsonError(nodeName, $"Chain effect[{index}] is missing a non-empty \"type\" string."));
                        valid = false;
                        continue;
                    }

                    string effectTypeId = typeValue.StringValue;
                    if (!DspNodeRegistry.TryGetByTypeId(effectTypeId, out DspNodeDescriptor effectDescriptor))
                    {
                        errors.Add(new DspGraphJsonError(nodeName, $"Chain effect[{index}] has unknown effect type \"{effectTypeId}\"."));
                        valid = false;
                        continue;
                    }

                    if (!effectDescriptor.IsEffect)
                    {
                        errors.Add(new DspGraphJsonError(nodeName, $"Chain effect[{index}] type \"{effectTypeId}\" is not an effect."));
                        valid = false;
                        continue;
                    }

                    DspJsonValue stageProperties = stageObj.TryGetProperty("properties", out DspJsonValue rawStageProperties) ? rawStageProperties : null;
                    DspEffect prototype = effectDescriptor.EffectFactory();
                    if (!effectDescriptor.ImportProperties(prototype, stageProperties, nodeName, errors))
                    {
                        valid = false;
                        continue;
                    }

                    stages.Add((effectDescriptor, stageProperties));
                }

                if (!valid)
                {
                    return null;
                }
            }

            return DspModuleNodeDefinition.ForChain(nodeName, () =>
            {
                DspChain chain = new();
                List<DspGraphJsonError> ignored = new();
                foreach ((DspNodeDescriptor stageDescriptor, DspJsonValue stageProps) in stages)
                {
                    DspEffect effect = stageDescriptor.EffectFactory();
                    stageDescriptor.ImportProperties(effect, stageProps, nodeName, ignored);
                    chain.Add(effect);
                }

                return chain;
            });
        }

        private static DspModuleNodeDefinition ReadModuleNode(
            string nodeName,
            DspJsonValue nodeObj,
            Func<string, DspModuleDefinition> moduleResolver,
            List<DspGraphJsonError> errors
        )
        {
            if (!nodeObj.TryGetProperty("module", out DspJsonValue moduleValue) || !moduleValue.IsString || string.IsNullOrWhiteSpace(moduleValue.StringValue))
            {
                errors.Add(new DspGraphJsonError(nodeName, "Module node is missing a non-empty \"module\" reference."));
                return null;
            }

            string moduleId = moduleValue.StringValue;
            DspModuleDefinition child = moduleResolver != null ? moduleResolver(moduleId) : null;
            if (child == null)
            {
                errors.Add(new DspGraphJsonError(nodeName, $"Module reference \"{moduleId}\" could not be resolved."));
                return null;
            }

            List<DspKnobValue> knobValues = new();
            if (nodeObj.TryGetProperty("knobValues", out DspJsonValue knobsValue) && !knobsValue.IsNull)
            {
                if (!knobsValue.IsArray)
                {
                    errors.Add(new DspGraphJsonError(nodeName, "\"knobValues\" must be an array."));
                    return null;
                }

                bool valid = true;
                List<DspJsonValue> items = knobsValue.ArrayItems;
                for (int index = 0; index < items.Count; ++index)
                {
                    DspJsonValue kvObj = items[index];
                    if (!kvObj.IsObject)
                    {
                        errors.Add(new DspGraphJsonError(nodeName, $"knobValues[{index}] must be a JSON object."));
                        valid = false;
                        continue;
                    }

                    if (!kvObj.TryGetProperty("knob", out DspJsonValue knobName) || !knobName.IsString || string.IsNullOrWhiteSpace(knobName.StringValue))
                    {
                        errors.Add(new DspGraphJsonError(nodeName, $"knobValues[{index}] is missing a non-empty \"knob\" string."));
                        valid = false;
                        continue;
                    }

                    if (!kvObj.TryGetProperty("value", out DspJsonValue knobVal) || !knobVal.TryGetSingle(out float parsed))
                    {
                        errors.Add(new DspGraphJsonError(nodeName, $"knobValues[{index}] for \"{knobName.StringValue}\" must have a finite numeric \"value\"."));
                        valid = false;
                        continue;
                    }

                    knobValues.Add(new DspKnobValue(knobName.StringValue, parsed));
                }

                if (!valid)
                {
                    return null;
                }
            }

            return DspModuleNodeDefinition.ForModule(nodeName, child, knobValues);
        }

        private static void ReadEdges(DspJsonValue root, HashSet<string> nodeNames, List<DspModuleEdgeDefinition> edges, List<DspGraphJsonError> errors)
        {
            if (!root.TryGetProperty("edges", out DspJsonValue edgesValue) || !edgesValue.IsArray)
            {
                errors.Add(new DspGraphJsonError("<root>", "Missing required \"edges\" array."));
                return;
            }

            List<DspJsonValue> items = edgesValue.ArrayItems;
            for (int index = 0; index < items.Count; ++index)
            {
                string edgeScope = $"edges[{index}]";
                DspJsonValue edgeObj = items[index];
                if (!edgeObj.IsObject)
                {
                    errors.Add(new DspGraphJsonError(edgeScope, "Edge entry must be a JSON object."));
                    continue;
                }

                if (!edgeObj.TryGetProperty("from", out DspJsonValue fromVal) || !fromVal.IsString || string.IsNullOrWhiteSpace(fromVal.StringValue))
                {
                    errors.Add(new DspGraphJsonError(edgeScope, "Edge is missing a non-empty \"from\" node name."));
                    continue;
                }

                if (!edgeObj.TryGetProperty("to", out DspJsonValue toVal) || !toVal.IsString || string.IsNullOrWhiteSpace(toVal.StringValue))
                {
                    errors.Add(new DspGraphJsonError(fromVal.StringValue, "Edge is missing a non-empty \"to\" node name."));
                    continue;
                }

                string from = fromVal.StringValue;
                string to = toVal.StringValue;
                bool missingEndpoint = false;
                if (!nodeNames.Contains(from))
                {
                    errors.Add(new DspGraphJsonError(from, $"Edge references unknown \"from\" node \"{from}\"."));
                    missingEndpoint = true;
                }

                if (!nodeNames.Contains(to))
                {
                    errors.Add(new DspGraphJsonError(to, $"Edge references unknown \"to\" node \"{to}\"."));
                    missingEndpoint = true;
                }

                if (missingEndpoint)
                {
                    continue;
                }

                string kindText = ReadOptionalString(edgeObj, "kind", from, "audio", errors);
                if (string.Equals(kindText, "audio", StringComparison.OrdinalIgnoreCase))
                {
                    edges.Add(DspModuleEdgeDefinition.ForAudio(from, to));
                    continue;
                }

                if (string.Equals(kindText, "control", StringComparison.OrdinalIgnoreCase))
                {
                    if (!edgeObj.TryGetProperty("parameterKey", out DspJsonValue keyVal) || !keyVal.IsString || string.IsNullOrWhiteSpace(keyVal.StringValue))
                    {
                        errors.Add(new DspGraphJsonError(to, $"Control edge from \"{from}\" to \"{to}\" is missing a non-empty \"parameterKey\"."));
                        continue;
                    }

                    float attenuator = ReadOptionalFloat(edgeObj, "attenuator", to, 1f, errors);
                    float offset = ReadOptionalFloat(edgeObj, "offset", to, 0f, errors);
                    int targetEffectIndex = ReadOptionalInt(edgeObj, "targetEffectIndex", to, -1, errors);
                    edges.Add(DspModuleEdgeDefinition.ForModulation(from, DspParameterAddress.OfEdge(to, keyVal.StringValue, targetEffectIndex), attenuator, offset));
                    continue;
                }

                errors.Add(new DspGraphJsonError(from, $"Edge from \"{from}\" to \"{to}\" has unknown kind \"{kindText}\" (expected \"audio\" or \"control\")."));
            }
        }

        private static void ReadExposedKnobs(DspJsonValue root, List<DspExposedKnob> knobs, List<DspGraphJsonError> errors)
        {
            if (!root.TryGetProperty("exposedKnobs", out DspJsonValue knobsValue) || knobsValue.IsNull)
            {
                return;
            }

            if (!knobsValue.IsArray)
            {
                errors.Add(new DspGraphJsonError("<root>", "\"exposedKnobs\" must be an array."));
                return;
            }

            List<DspJsonValue> items = knobsValue.ArrayItems;
            for (int index = 0; index < items.Count; ++index)
            {
                string scope = $"exposedKnobs[{index}]";
                DspJsonValue obj = items[index];
                if (!obj.IsObject)
                {
                    errors.Add(new DspGraphJsonError(scope, "Exposed knob entry must be a JSON object."));
                    continue;
                }

                string name = ReadRequiredString(obj, "name", scope, errors);
                string nodePath = ReadRequiredString(obj, "nodePath", string.IsNullOrEmpty(name) ? scope : name, errors);
                string parameterKey = ReadRequiredString(obj, "parameterKey", string.IsNullOrEmpty(nodePath) ? scope : nodePath, errors);
                string targetScope = string.IsNullOrEmpty(nodePath) ? scope : nodePath;
                if (
                    !ReadRequiredFloat(obj, "defaultValue", targetScope, errors, out float defaultValue)
                    || !ReadRequiredFloat(obj, "minimumValue", targetScope, errors, out float minimumValue)
                    || !ReadRequiredFloat(obj, "maximumValue", targetScope, errors, out float maximumValue)
                )
                {
                    continue;
                }

                if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(nodePath) || string.IsNullOrEmpty(parameterKey))
                {
                    continue;
                }

                DspExposedKnob knob = new(name, new(nodePath, parameterKey), defaultValue, minimumValue, maximumValue);
                if (!knob.HasValidBounds)
                {
                    errors.Add(new DspGraphJsonError(nodePath, $"Exposed knob \"{name}\" has invalid bounds [{minimumValue}, {maximumValue}] with default {defaultValue}."));
                    continue;
                }

                knobs.Add(knob);
            }
        }

        private static void ReadInitialParameters(DspJsonValue root, List<(string NodePath, string ParameterKey, float Value)> parameters, List<DspGraphJsonError> errors)
        {
            if (!root.TryGetProperty("parameters", out DspJsonValue paramsValue) || paramsValue.IsNull)
            {
                return;
            }

            if (!paramsValue.IsArray)
            {
                errors.Add(new DspGraphJsonError("<root>", "\"parameters\" must be an array."));
                return;
            }

            List<DspJsonValue> items = paramsValue.ArrayItems;
            for (int index = 0; index < items.Count; ++index)
            {
                string scope = $"parameters[{index}]";
                DspJsonValue obj = items[index];
                if (!obj.IsObject)
                {
                    errors.Add(new DspGraphJsonError(scope, "Parameter entry must be a JSON object."));
                    continue;
                }

                string nodePath = ReadRequiredString(obj, "nodePath", scope, errors);
                string targetScope = string.IsNullOrEmpty(nodePath) ? scope : nodePath;
                string parameterKey = ReadRequiredString(obj, "parameterKey", targetScope, errors);
                if (!ReadRequiredFloat(obj, "value", targetScope, errors, out float value))
                {
                    continue;
                }

                if (string.IsNullOrEmpty(nodePath) || string.IsNullOrEmpty(parameterKey))
                {
                    continue;
                }

                parameters.Add((nodePath, parameterKey, value));
            }
        }

        private static DspLoopLength ReadOptionalLoopLength(DspJsonValue root, List<DspGraphJsonError> errors)
        {
            if (!root.TryGetProperty("loopLength", out DspJsonValue loopValue) || loopValue.IsNull)
            {
                return DspLoopLength.None;
            }

            if (!loopValue.IsObject)
            {
                errors.Add(new DspGraphJsonError("<root>", "\"loopLength\" must be a JSON object."));
                return DspLoopLength.None;
            }

            DspLoopLength loopLength = new()
            {
                Bars = ReadOptionalInt(loopValue, "bars", "<root>", 0, errors),
                BeatsPerBar = ReadOptionalInt(loopValue, "beatsPerBar", "<root>", 0, errors),
                StepsPerBeat = ReadOptionalInt(loopValue, "stepsPerBeat", "<root>", 0, errors),
                Bpm = ReadOptionalFloat(loopValue, "bpm", "<root>", 0f, errors),
                LoopSeconds = ReadOptionalFloat(loopValue, "loopSeconds", "<root>", 0f, errors),
            };

            if (!loopLength.IsValid)
            {
                errors.Add(new DspGraphJsonError("<root>", "Invalid \"loopLength\" declaration."));
            }

            return loopLength;
        }

        private static string ReadOptionalString(DspJsonValue obj, string key, string scope, string fallback, List<DspGraphJsonError> errors)
        {
            if (!obj.TryGetProperty(key, out DspJsonValue value) || value.IsNull)
            {
                return fallback;
            }

            if (!value.IsString)
            {
                errors.Add(new DspGraphJsonError(scope, $"Property \"{key}\" must be a string."));
                return fallback;
            }

            return value.StringValue;
        }

        private static string ReadRequiredString(DspJsonValue obj, string key, string scope, List<DspGraphJsonError> errors)
        {
            if (!obj.TryGetProperty(key, out DspJsonValue value) || !value.IsString || string.IsNullOrWhiteSpace(value.StringValue))
            {
                errors.Add(new DspGraphJsonError(scope, $"Missing required non-empty string \"{key}\"."));
                return string.Empty;
            }

            return value.StringValue;
        }

        private static float ReadOptionalFloat(DspJsonValue obj, string key, string scope, float fallback, List<DspGraphJsonError> errors)
        {
            if (!obj.TryGetProperty(key, out DspJsonValue value) || value.IsNull)
            {
                return fallback;
            }

            if (!value.TryGetSingle(out float parsed))
            {
                errors.Add(new DspGraphJsonError(scope, $"Property \"{key}\" must be a finite number."));
                return fallback;
            }

            return parsed;
        }

        private static bool ReadRequiredFloat(DspJsonValue obj, string key, string scope, List<DspGraphJsonError> errors, out float parsed)
        {
            if (!obj.TryGetProperty(key, out DspJsonValue value) || !value.TryGetSingle(out float result))
            {
                errors.Add(new DspGraphJsonError(scope, $"Missing required finite number \"{key}\"."));
                parsed = 0f;
                return false;
            }

            parsed = result;
            return true;
        }

        private static int ReadOptionalInt(DspJsonValue obj, string key, string scope, int fallback, List<DspGraphJsonError> errors)
        {
            if (!obj.TryGetProperty(key, out DspJsonValue value) || value.IsNull)
            {
                return fallback;
            }

            if (!value.TryGetInt32(out int parsed))
            {
                errors.Add(new DspGraphJsonError(scope, $"Property \"{key}\" must be an integer."));
                return fallback;
            }

            return parsed;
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
