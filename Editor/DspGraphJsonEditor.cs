namespace WallstopStudios.DxAudio.Editor
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.IO;
    using System.Text;
    using UnityEditor;
    using UnityEngine;

    /// <summary>
    /// Unity Editor bridge for <see cref="DspGraphJson"/>: exports <see cref="DspGraphAsset"/> graphs with asset GUID
    /// module references and imports validated <c>dxaudio-graph</c> v1 JSON back into <see cref="DspGraphAsset"/> assets.
    /// </summary>
    public static class DspGraphJsonEditor
    {
        /// <summary>Exports <paramref name="asset"/> to formatted <c>dxaudio-graph</c> v1 JSON, resolving child modules to asset GUIDs.</summary>
        public static bool TryExport(DspGraphAsset asset, out string json, out IReadOnlyList<DspGraphJsonError> errors)
        {
            if (asset == null)
            {
                json = string.Empty;
                errors = new DspGraphJsonError[] { new DspGraphJsonError("<root>", "Graph asset is null.") };
                return false;
            }

            DspModuleDefinition definition = asset.ToModuleDefinition();
            return DspGraphJson.TryExport(definition, out json, out errors, ResolveModuleId);
        }

        /// <summary>Imports <paramref name="json"/> into a fresh <see cref="DspGraphAsset"/>, resolving module references via GUIDs or <paramref name="moduleAssetResolver"/>.</summary>
        public static bool TryImport(string json, out DspGraphAsset asset, out IReadOnlyList<DspGraphJsonError> errors, Func<string, DspGraphAsset> moduleAssetResolver = null)
        {
            Dictionary<object, DspGraphAsset> identityToAsset = new();
            Func<string, DspGraphAsset> assetResolver = moduleAssetResolver ?? ResolveModuleAssetByGuid;

            DspModuleDefinition ResolveModule(string moduleId)
            {
                DspGraphAsset childAsset = assetResolver(moduleId);
                if (childAsset == null)
                {
                    return null;
                }

                DspModuleDefinition childDef = childAsset.ToModuleDefinition();
                identityToAsset[childDef.Identity] = childAsset;
                return childDef;
            }

            if (!DspGraphJson.TryImport(json, out DspModuleDefinition definition, out IReadOnlyList<DspGraphJsonError> importErrors, ResolveModule))
            {
                asset = null;
                errors = importErrors;
                return false;
            }

            List<DspGraphJsonError> assetErrors = new();
            DspGraphAsset built = BuildGraphAsset(definition, identityToAsset, assetErrors);
            if (0 < assetErrors.Count)
            {
                if (built != null)
                {
                    UnityEngine.Object.DestroyImmediate(built);
                }

                asset = null;
                errors = assetErrors;
                return false;
            }

            asset = built;
            errors = Array.Empty<DspGraphJsonError>();
            return true;
        }

        /// <summary>Validates <paramref name="json"/> and applies it to <paramref name="target"/>; leaves <paramref name="target"/> untouched on refusal.</summary>
        public static bool TryImportInto(DspGraphAsset target, string json, out IReadOnlyList<DspGraphJsonError> errors, Func<string, DspGraphAsset> moduleAssetResolver = null)
        {
            if (target == null)
            {
                errors = new DspGraphJsonError[] { new DspGraphJsonError("<root>", "Target graph asset is null.") };
                return false;
            }

            if (AssetDatabase.Contains(target) && !AssetDatabase.IsOpenForEdit(target))
            {
                errors = new DspGraphJsonError[] { new DspGraphJsonError("<root>", "Target graph asset is read-only.") };
                return false;
            }

            if (!TryImport(json, out DspGraphAsset imported, out IReadOnlyList<DspGraphJsonError> importErrors, moduleAssetResolver))
            {
                errors = importErrors;
                return false;
            }

            if (ReferencesModule(imported, target, out string cycleNode))
            {
                DestroyGraphAndSubAssets(imported);
                errors = new DspGraphJsonError[] { new DspGraphJsonError(cycleNode, $"Importing into \"{target.name}\" would create a circular module reference.") };
                return false;
            }

            try
            {
                ApplyImportedAsset(target, imported);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(imported);
            }

            errors = Array.Empty<DspGraphJsonError>();
            return true;
        }

        /// <summary>Whether <paramref name="typeId"/> has a Unity <see cref="DspSourceAsset"/> representation.</summary>
        public static bool HasSourceAsset(string typeId)
        {
            if (!DspNodeRegistry.TryGetByTypeId(typeId, out DspNodeDescriptor descriptor) || !descriptor.IsSource)
            {
                return false;
            }

            Type runtimeType = descriptor.RuntimeType;
            return runtimeType == typeof(DspAdEnvelope)
                || runtimeType == typeof(DspClock)
                || runtimeType == typeof(DspDust)
                || runtimeType == typeof(DspFmBell)
                || runtimeType == typeof(DspHiHat)
                || runtimeType == typeof(DspKarplusString)
                || runtimeType == typeof(DspKickDrum)
                || runtimeType == typeof(DspNoise)
                || runtimeType == typeof(DspParticle)
                || runtimeType == typeof(DspToneBank)
                || runtimeType == typeof(DspPolyBlepOscillator)
                || runtimeType == typeof(DspResonatorBank)
                || runtimeType == typeof(DspSnareDrum)
                || runtimeType == typeof(DspStepSequencer)
                || runtimeType == typeof(DspThud);
        }

        /// <summary>Creates a default <see cref="DspSourceAsset"/> for a source type registered in <see cref="DspNodeRegistry"/>.</summary>
        public static bool TryCreateSourceAsset(string typeId, out DspSourceAsset sourceAsset)
        {
            if (DspNodeRegistry.TryGetByTypeId(typeId, out DspNodeDescriptor descriptor) && descriptor.IsSource)
            {
                DspSource prototype = descriptor.SourceFactory();
                DspSourceAsset created = CreateSourceAsset(prototype);
                if (created != null)
                {
                    sourceAsset = created;
                    return true;
                }
            }

            sourceAsset = null;
            return false;
        }

        internal static void ExportWithSaveDialog(DspGraphAsset asset)
        {
            if (asset == null)
            {
                return;
            }

            if (!TryExport(asset, out string json, out IReadOnlyList<DspGraphJsonError> errors))
            {
                EditorUtility.DisplayDialog("Export Graph JSON Failed", FormatErrors(errors), "OK");
                return;
            }

            string defaultName = string.IsNullOrWhiteSpace(asset.name) ? "DspGraph" : asset.name;
            string path = EditorUtility.SaveFilePanel("Export DSP Graph JSON", string.Empty, defaultName + ".json", "json");
            if (string.IsNullOrEmpty(path))
            {
                return;
            }

            try
            {
                File.WriteAllText(path, json, new UTF8Encoding(false));
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                EditorUtility.DisplayDialog("Export Graph JSON Failed", $"Could not write \"{path}\": {ex.Message}", "OK");
            }
        }

        internal static void ImportWithOpenDialog(DspGraphAsset target)
        {
            if (target == null)
            {
                return;
            }

            string path = EditorUtility.OpenFilePanel("Import DSP Graph JSON", string.Empty, "json");
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                return;
            }

            string json;
            try
            {
                json = File.ReadAllText(path, Encoding.UTF8);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                EditorUtility.DisplayDialog("Import Graph JSON Failed", $"Could not read \"{path}\": {ex.Message}", "OK");
                return;
            }
            if (!TryImportInto(target, json, out IReadOnlyList<DspGraphJsonError> errors))
            {
                EditorUtility.DisplayDialog("Import Graph JSON Refused", FormatErrors(errors), "OK");
            }
        }

        internal static string FormatErrors(IReadOnlyList<DspGraphJsonError> errors)
        {
            if (errors == null || errors.Count == 0)
            {
                return string.Empty;
            }

            StringBuilder builder = new();
            for (int index = 0; index < errors.Count; ++index)
            {
                if (0 < index)
                {
                    builder.Append('\n');
                }

                builder.Append(errors[index].ToString());
            }

            return builder.ToString();
        }

        private static (string ModuleId, string ModuleName) ResolveModuleId(DspModuleDefinition module)
        {
            if (module.Identity is DspGraphAsset asset && asset != null)
            {
                string path = AssetDatabase.GetAssetPath(asset);
                if (!string.IsNullOrEmpty(path))
                {
                    string guid = AssetDatabase.AssetPathToGUID(path);
                    if (!string.IsNullOrEmpty(guid))
                    {
                        return (guid, asset.name);
                    }
                }

                return (string.IsNullOrWhiteSpace(asset.name) ? module.Name : asset.name, asset.name);
            }

            return (module.Name, module.Name);
        }

        private static DspGraphAsset ResolveModuleAssetByGuid(string moduleId)
        {
            if (string.IsNullOrWhiteSpace(moduleId))
            {
                return null;
            }

            string path = AssetDatabase.GUIDToAssetPath(moduleId);
            return string.IsNullOrEmpty(path) ? null : AssetDatabase.LoadAssetAtPath<DspGraphAsset>(path);
        }

        private static DspGraphAsset BuildGraphAsset(DspModuleDefinition definition, Dictionary<object, DspGraphAsset> identityToAsset, List<DspGraphJsonError> errors)
        {
            List<DspGraphNode> nodes = new(definition.Nodes.Count);
            List<ScriptableObject> createdSubAssets = new();

            IReadOnlyList<DspModuleNodeDefinition> sourceNodes = definition.Nodes;
            for (int index = 0; index < sourceNodes.Count; ++index)
            {
                DspModuleNodeDefinition node = sourceNodes[index];
                if (node.IsModule)
                {
                    if (!identityToAsset.TryGetValue(node.Module.Identity, out DspGraphAsset moduleAsset) || moduleAsset == null)
                    {
                        errors.Add(new DspGraphJsonError(node.Name, $"Module \"{node.Module.Name}\" is not backed by a DspGraphAsset."));
                        continue;
                    }

                    nodes.Add(DspGraphNode.ForModule(node.Name, moduleAsset, node.KnobValues));
                    continue;
                }

                if (node.IsSource)
                {
                    DspSource source = node.SourceFactory();
                    if (source is DspResonatorBank bank && bank.UsesCustomRatios)
                    {
                        errors.Add(new DspGraphJsonError(node.Name, "Resonator Bank \"customRatios\" cannot be stored on a DspResonatorBankAsset."));
                        continue;
                    }

                    DspSourceAsset sourceAsset = CreateSourceAsset(source);
                    if (sourceAsset == null)
                    {
                        errors.Add(new DspGraphJsonError(node.Name, $"Source type \"{source.GetType().Name}\" has no Unity DspSourceAsset representation."));
                        continue;
                    }

                    sourceAsset.name = node.Name;
                    createdSubAssets.Add(sourceAsset);
                    nodes.Add(DspGraphNode.ForSource(node.Name, sourceAsset));
                    continue;
                }

                if (node.HasChain)
                {
                    DspChain chain = node.ChainFactory();
                    List<DspEffectAsset> effectAssets = new(chain.Count);
                    for (int effectIndex = 0; effectIndex < chain.Count; ++effectIndex)
                    {
                        DspEffect effect = chain[effectIndex];
                        if (effect is DspLimiter limiter && AudioMath.LinearToDecibels(limiter.Ceiling) < -48f)
                        {
                            errors.Add(
                                new DspGraphJsonError(
                                    node.Name,
                                    $"Effect[{effectIndex}] DspLimiter ceiling ({AudioMath.LinearToDecibels(limiter.Ceiling):0.##} dB) is below DspLimiterAsset minimum (-48 dB)."
                                )
                            );
                            continue;
                        }

                        DspEffectAsset effectAsset = CreateEffectAsset(effect);
                        if (effectAsset == null)
                        {
                            errors.Add(new DspGraphJsonError(node.Name, $"Effect[{effectIndex}] type \"{effect.GetType().Name}\" has no Unity DspEffectAsset representation."));
                            continue;
                        }

                        effectAsset.name = $"{node.Name}_{effect.DisplayName}_{effectIndex}";
                        createdSubAssets.Add(effectAsset);
                        effectAssets.Add(effectAsset);
                    }

                    DspChainAsset chainAsset = DspChainAsset.Create(effectAssets);
                    chainAsset.name = node.Name;
                    createdSubAssets.Add(chainAsset);
                    nodes.Add(new DspGraphNode(node.Name, chainAsset));
                    continue;
                }

                nodes.Add(new DspGraphNode(node.Name, null));
            }

            if (0 < errors.Count)
            {
                foreach (ScriptableObject subAsset in createdSubAssets)
                {
                    UnityEngine.Object.DestroyImmediate(subAsset);
                }

                return null;
            }

            List<DspGraphEdge> edges = new(definition.Edges.Count);
            IReadOnlyList<DspModuleEdgeDefinition> sourceEdges = definition.Edges;
            for (int index = 0; index < sourceEdges.Count; ++index)
            {
                DspModuleEdgeDefinition edge = sourceEdges[index];
                if (edge.Kind == DspPortKind.Control)
                {
                    edges.Add(DspGraphEdge.ForModulation(edge.From, edge.To, edge.ParameterKey, edge.Attenuator, edge.Offset, edge.TargetEffectIndex));
                }
                else
                {
                    edges.Add(new DspGraphEdge(edge.From, edge.To));
                }
            }

            DspGraphAsset graph = DspGraphAsset.Create(nodes, edges, definition.InputNode, definition.OutputNode, definition.ExposedKnobs, definition.LoopLength);
            graph.name = definition.Name;

            if (definition.InitialParameters != null && 0 < definition.InitialParameters.Count)
            {
                List<SfxRenderKnob> initialParameters = new(definition.InitialParameters.Count);
                for (int index = 0; index < definition.InitialParameters.Count; ++index)
                {
                    (string nodePath, string parameterKey, float value) = definition.InitialParameters[index];
                    initialParameters.Add(new SfxRenderKnob(nodePath, parameterKey, value));
                }

                graph.SetInitialParameters(initialParameters);
            }

            return graph;
        }

        private static bool ReferencesModule(DspGraphAsset candidate, DspGraphAsset target, out string offendingNode)
        {
            HashSet<DspGraphAsset> visited = new();
            return ReferencesModuleRecursive(candidate, target, visited, out offendingNode);
        }

        private static bool ReferencesModuleRecursive(DspGraphAsset current, DspGraphAsset target, HashSet<DspGraphAsset> visited, out string offendingNode)
        {
            if (current == null || !visited.Add(current))
            {
                offendingNode = string.Empty;
                return false;
            }

            IReadOnlyList<DspGraphNode> nodes = current.Nodes;
            for (int index = 0; index < nodes.Count; ++index)
            {
                DspGraphNode node = nodes[index];
                if (node == null || !node.IsModule || node.Module == null)
                {
                    continue;
                }

                if (node.Module == target || ReferencesModuleRecursive(node.Module, target, visited, out _))
                {
                    offendingNode = node.Name;
                    return true;
                }
            }

            offendingNode = string.Empty;
            return false;
        }

        private static void DestroyGraphAndSubAssets(DspGraphAsset graph)
        {
            if (graph == null)
            {
                return;
            }

            IReadOnlyList<DspGraphNode> nodes = graph.Nodes;
            for (int index = 0; index < nodes.Count; ++index)
            {
                DspGraphNode node = nodes[index];
                if (node == null)
                {
                    continue;
                }

                if (node.Source != null && !AssetDatabase.Contains(node.Source))
                {
                    UnityEngine.Object.DestroyImmediate(node.Source);
                }

                if (node.Chain != null && !AssetDatabase.Contains(node.Chain))
                {
                    IReadOnlyList<DspEffectAsset> effects = node.Chain.Effects;
                    for (int effectIndex = 0; effectIndex < effects.Count; ++effectIndex)
                    {
                        if (effects[effectIndex] != null && !AssetDatabase.Contains(effects[effectIndex]))
                        {
                            UnityEngine.Object.DestroyImmediate(effects[effectIndex]);
                        }
                    }

                    UnityEngine.Object.DestroyImmediate(node.Chain);
                }
            }

            UnityEngine.Object.DestroyImmediate(graph);
        }

        private static void ApplyImportedAsset(DspGraphAsset target, DspGraphAsset imported)
        {
            bool isPersisted = AssetDatabase.Contains(target);
            List<UnityEngine.Object> previousSubAssets = isPersisted ? CollectOwnedSubAssets(target) : null;
            if (isPersisted)
            {
                AttachSubAssets(target, imported);
            }

            Undo.IncrementCurrentGroup();
            int undoGroup = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("Import DSP Graph JSON");
            Undo.RecordObject(target, "Import DSP Graph JSON");

            using SerializedObject sourceObj = new(imported);
            using SerializedObject targetObj = new(target);

            CopyProperty(sourceObj, targetObj, "_nodes");
            CopyProperty(sourceObj, targetObj, "_edges");
            CopyProperty(sourceObj, targetObj, "_inputNode");
            CopyProperty(sourceObj, targetObj, "_outputNode");
            CopyProperty(sourceObj, targetObj, "_exposedKnobs");
            CopyProperty(sourceObj, targetObj, "_initialParameters");
            CopyProperty(sourceObj, targetObj, "_loopLength");

            targetObj.ApplyModifiedProperties();

            if (previousSubAssets != null)
            {
                HashSet<UnityEngine.Object> externallyReferenced = CollectExternallyReferencedSubAssets(target, previousSubAssets);
                foreach (UnityEngine.Object oldSubAsset in previousSubAssets)
                {
                    if (oldSubAsset != null && !externallyReferenced.Contains(oldSubAsset))
                    {
                        Undo.DestroyObjectImmediate(oldSubAsset);
                    }
                }
            }

            Undo.CollapseUndoOperations(undoGroup);
            EditorUtility.SetDirty(target);
            if (isPersisted)
            {
                AssetDatabase.SaveAssets();
            }
        }

        private static HashSet<UnityEngine.Object> CollectExternallyReferencedSubAssets(DspGraphAsset target, List<UnityEngine.Object> candidates)
        {
            HashSet<UnityEngine.Object> referenced = new();
            if (candidates.Count == 0)
            {
                return referenced;
            }

            HashSet<UnityEngine.Object> candidateSet = new(candidates);
            string targetPath = AssetDatabase.GetAssetPath(target);
            string[] graphGuids = AssetDatabase.FindAssets("t:DspGraphAsset");
            foreach (string guid in graphGuids)
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (string.IsNullOrEmpty(path) || string.Equals(path, targetPath, StringComparison.Ordinal))
                {
                    continue;
                }

                DspGraphAsset other = AssetDatabase.LoadAssetAtPath<DspGraphAsset>(path);
                if (other == null || other == target)
                {
                    continue;
                }

                IReadOnlyList<DspGraphNode> nodes = other.Nodes;
                for (int index = 0; index < nodes.Count; ++index)
                {
                    DspGraphNode node = nodes[index];
                    if (node == null)
                    {
                        continue;
                    }

                    if (node.Source != null && candidateSet.Contains(node.Source))
                    {
                        referenced.Add(node.Source);
                    }

                    if (node.Chain != null)
                    {
                        if (candidateSet.Contains(node.Chain))
                        {
                            referenced.Add(node.Chain);
                        }

                        IReadOnlyList<DspEffectAsset> effects = node.Chain.Effects;
                        for (int effectIndex = 0; effectIndex < effects.Count; ++effectIndex)
                        {
                            DspEffectAsset effect = effects[effectIndex];
                            if (effect != null && candidateSet.Contains(effect))
                            {
                                referenced.Add(effect);
                            }
                        }
                    }
                }
            }

            return referenced;
        }

        private static List<UnityEngine.Object> CollectOwnedSubAssets(DspGraphAsset target)
        {
            List<UnityEngine.Object> owned = new();
            string targetPath = AssetDatabase.GetAssetPath(target);
            if (string.IsNullOrEmpty(targetPath))
            {
                return owned;
            }

            HashSet<UnityEngine.Object> seen = new();
            IReadOnlyList<DspGraphNode> nodes = target.Nodes;
            for (int index = 0; index < nodes.Count; ++index)
            {
                DspGraphNode node = nodes[index];
                if (node == null)
                {
                    continue;
                }

                AddOwnedSubAsset(node.Source, targetPath, seen, owned);
                if (node.Chain != null)
                {
                    AddOwnedSubAsset(node.Chain, targetPath, seen, owned);
                    IReadOnlyList<DspEffectAsset> effects = node.Chain.Effects;
                    for (int effectIndex = 0; effectIndex < effects.Count; ++effectIndex)
                    {
                        AddOwnedSubAsset(effects[effectIndex], targetPath, seen, owned);
                    }
                }
            }

            return owned;
        }

        private static void AddOwnedSubAsset(UnityEngine.Object candidate, string targetPath, HashSet<UnityEngine.Object> seen, List<UnityEngine.Object> owned)
        {
            if (
                candidate != null
                && AssetDatabase.IsSubAsset(candidate)
                && string.Equals(AssetDatabase.GetAssetPath(candidate), targetPath, StringComparison.Ordinal)
                && seen.Add(candidate)
            )
            {
                owned.Add(candidate);
            }
        }

        private static void AttachSubAssets(DspGraphAsset target, DspGraphAsset imported)
        {
            IReadOnlyList<DspGraphNode> nodes = imported.Nodes;
            for (int index = 0; index < nodes.Count; ++index)
            {
                DspGraphNode node = nodes[index];
                if (node == null)
                {
                    continue;
                }

                if (node.Source != null && !AssetDatabase.Contains(node.Source))
                {
                    AssetDatabase.AddObjectToAsset(node.Source, target);
                }

                if (node.Chain != null && !AssetDatabase.Contains(node.Chain))
                {
                    AssetDatabase.AddObjectToAsset(node.Chain, target);
                    IReadOnlyList<DspEffectAsset> effects = node.Chain.Effects;
                    for (int effectIndex = 0; effectIndex < effects.Count; ++effectIndex)
                    {
                        DspEffectAsset effect = effects[effectIndex];
                        if (effect != null && !AssetDatabase.Contains(effect))
                        {
                            AssetDatabase.AddObjectToAsset(effect, target);
                        }
                    }
                }
            }
        }

        private static void CopyProperty(SerializedObject source, SerializedObject destination, string propertyName)
        {
            SerializedProperty src = source.FindProperty(propertyName);
            SerializedProperty dst = destination.FindProperty(propertyName);
            if (src != null && dst != null)
            {
                destination.CopyFromSerializedProperty(src);
            }
        }

        private static DspSourceAsset CreateSourceAsset(DspSource source)
        {
            if (source is DspAdEnvelope env)
            {
                return DspAdEnvelopeAsset.Create(env.AttackSeconds, env.DecaySeconds, env.Curve);
            }

            if (source is DspClock clock)
            {
                return DspClockAsset.Create(clock.Bpm, clock.Division, clock.PulseWidth, clock.SecondsPerPulse);
            }

            if (source is DspDust dust)
            {
                return DspDustAsset.Create(dust.DensityHz, dust.Gain, dust.Bipolar);
            }

            if (source is DspFmBell bell)
            {
                return DspFmBellAsset.Create(bell.BaseFrequencyHz, bell.ModulatorRatio, bell.ModulationIndex, bell.DecaySeconds, bell.IndexDecaySeconds, bell.Velocity);
            }

            if (source is DspHiHat hat)
            {
                return DspHiHatAsset.Create(hat.DecaySeconds, hat.Tone, hat.Accent);
            }

            if (source is DspKarplusString ks)
            {
                return DspKarplusStringAsset.Create(ks.FrequencyHz, ks.DecaySeconds, ks.Brightness, ks.Damping, ks.ExcitationDurationSeconds, ks.Velocity, ks.Feedback);
            }

            if (source is DspKickDrum kick)
            {
                return DspKickDrumAsset.Create(kick.FrequencyHz, kick.StartFrequencyHz, kick.PitchDecaySeconds, kick.DecaySeconds, kick.Tone, kick.Click, kick.Accent);
            }

            if (source is DspNoise noise)
            {
                return DspNoiseAsset.Create(noise.Color, noise.Gain);
            }

            if (source is DspParticle particle)
            {
                return DspParticleAsset.Create(particle.DensityHz, particle.BaseFrequencyHz, particle.SpreadSemitones, particle.RandomRateHz, particle.Resonance, particle.Gain);
            }

            if (source is DspToneBank toneBank)
            {
                return DspToneBankAsset.Create(
                    new DspToneBankOptions(toneBank.CopyTones())
                    {
                        Waveform = toneBank.Waveform,
                        BaseFrequencyHz = toneBank.BaseFrequencyHz,
                        PulseWidth = toneBank.PulseWidth,
                        Gain = toneBank.Gain,
                        DetuneCents = toneBank.DetuneCents,
                        DriftDepth = toneBank.DriftDepth,
                        DriftSeconds = toneBank.DriftSeconds,
                        StereoWidth = toneBank.StereoWidth,
                    }
                );
            }

            if (source is DspPolyBlepOscillator osc)
            {
                return DspPolyBlepOscillatorAsset.Create(osc.Waveform, osc.FrequencyHz, osc.PulseWidth, osc.Gain);
            }

            if (source is DspResonatorBank res)
            {
                return DspResonatorBankAsset.Create(
                    res.ModeCount,
                    res.BaseFrequencyHz,
                    res.RatioSet,
                    res.DecaySeconds,
                    res.BrightnessTilt,
                    res.DampingSpread,
                    res.Excitation,
                    res.ExcitationDurationSeconds,
                    res.Velocity
                );
            }

            if (source is DspSnareDrum snare)
            {
                return DspSnareDrumAsset.Create(snare.FrequencyHz, snare.DecaySeconds, snare.Snappy, snare.Tone, snare.Accent);
            }

            if (source is DspStepSequencer seq)
            {
                StringBuilder pattern = new();
                for (int i = 0; i < seq.StepCount; ++i)
                {
                    if (0 < i)
                    {
                        pattern.Append(' ');
                    }

                    pattern.Append(seq.GetStep(i).ToString("G9", CultureInfo.InvariantCulture));
                }

                return DspStepSequencerAsset.Create(pattern.ToString(), seq.OutputMode, seq.MinimumValue, seq.MaximumValue, seq.GatePulseFrames);
            }

            if (source is DspThud thud)
            {
                return DspThudAsset.Create(
                    thud.FrequencyHz,
                    thud.StartFrequencyHz,
                    thud.PitchDecaySeconds,
                    thud.DecaySeconds,
                    thud.ClickAmount,
                    thud.ClickDurationSeconds,
                    thud.Velocity
                );
            }

            return null;
        }

        private static DspEffectAsset CreateEffectAsset(DspEffect effect)
        {
            if (effect is DspBitCrusher crusher)
            {
                return DspBitCrusherAsset.Create(crusher.Bits, crusher.RateReduction);
            }

            if (effect is DspChorus chorus)
            {
                return DspChorusAsset.Create(chorus.RateHertz, chorus.DepthSeconds, chorus.Mix);
            }

            if (effect is DspCompressor comp)
            {
                return DspCompressorAsset.Create(comp.ThresholdDecibels, comp.Ratio, comp.AttackSeconds, comp.ReleaseSeconds, comp.MakeupDecibels);
            }

            if (effect is DspDelay delay)
            {
                return DspDelayAsset.Create(delay.DelaySeconds, delay.Feedback, delay.EchoLevel);
            }

            if (effect is DspDistortion dist)
            {
                return DspDistortionAsset.Create(dist.Drive, dist.ToneHz);
            }

            if (effect is DspFilter filter)
            {
                return DspFilterAsset.Create(filter.Mode, filter.FrequencyHz, filter.Quality, filter.PeakDecibels);
            }

            if (effect is DspLimiter limiter)
            {
                return DspLimiterAsset.Create(AudioMath.LinearToDecibels(limiter.Ceiling), limiter.LookaheadSeconds, limiter.ReleaseSeconds, limiter.TruePeak);
            }

            if (effect is DspNoiseGate gate)
            {
                return DspNoiseGateAsset.Create(gate.ThresholdDecibels, gate.AttackSeconds, gate.ReleaseSeconds);
            }

            if (effect is DspPhaser phaser)
            {
                return DspPhaserAsset.Create(phaser.RateHertz, phaser.Depth);
            }

            if (effect is DspPitchShifter pitch)
            {
                return DspPitchShifterAsset.Create(pitch.Semitones, pitch.WindowSeconds);
            }

            if (effect is DspReverb reverb)
            {
                return DspReverbAsset.Create(reverb.DecaySeconds, reverb.WetLevel);
            }

            if (effect is DspStereoWidth width)
            {
                return DspStereoWidthAsset.Create(width.Width);
            }

            if (effect is DspTremolo tremolo)
            {
                return DspTremoloAsset.Create(tremolo.RateHertz, tremolo.Depth);
            }

            return null;
        }
    }
}
