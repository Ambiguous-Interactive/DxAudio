namespace WallstopStudios.DxAudio.Editor
{
    using System;
    using System.Collections.Generic;
    using UnityEditor;
    using UnityEngine;
    using Object = UnityEngine.Object;

    public sealed partial class DspGraphEdits
    {
        private static string AddPort(List<DspGraphNode> nodes, HashSet<string> reserved, string basename)
        {
            string name = ReserveName(reserved, basename);
            nodes.Add(new DspGraphNode(name, null));
            return name;
        }

        private static string ReserveName(HashSet<string> reserved, string basename)
        {
            string name = basename;
            int suffix = 2;
            while (!reserved.Add(name))
            {
                name = $"{basename} {suffix++}";
            }

            return name;
        }

        private static string MapPath(string path, Dictionary<string, string> renamed)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return path;
            }

            for (int end = path.Length; 0 < end; end = path.LastIndexOf('/', end - 1))
            {
                if (renamed.TryGetValue(path.Substring(0, end), out string name))
                {
                    return name + path.Substring(end);
                }
            }

            return path;
        }

        private static bool CanApply(DspGraphAsset candidate, out string error)
        {
            IReadOnlyList<string> problems = candidate.FindProblems();
            error = problems.Count == 0 ? string.Empty : problems[0];
            return problems.Count == 0;
        }

        /// <summary>Saves selected nodes to a new module under Assets and returns its node index. Undo restores the parent graph and keeps the saved asset.</summary>
        public bool TryEncapsulate(IReadOnlyCollection<int> selection, string assetPath, Vector2 position, out int index, out string error)
        {
            if (!CanPlace(position, out error))
            {
                index = -1;
                return false;
            }

            if (IsReadOnly() || selection == null || selection.Count == 0)
            {
                error = IsReadOnly() ? "The graph is read-only." : "Select nodes to encapsulate.";
                index = -1;
                return false;
            }

            if (!DspAuthoringPath.TryGetNewAssetName(assetPath, out string assetName, out error))
            {
                index = -1;
                return false;
            }

            HashSet<string> names = new(StringComparer.Ordinal);
            foreach (int row in selection)
            {
                if (!CanUseNode(row))
                {
                    error = "The selection contains a node without a unique name.";
                    index = -1;
                    return false;
                }

                DspGraphNode selectedNode = _asset.Nodes[row];
                if (selectedNode.IsSource && !AssetDatabase.Contains(selectedNode.Source))
                {
                    error = "Save the graph before encapsulating an unsaved source node.";
                    index = -1;
                    return false;
                }

                names.Add(selectedNode.Name);
            }

            string moduleName = NextName(assetName);
            string input = names.Contains(_asset.InputNode) ? _asset.InputNode : string.Empty;
            string output = names.Contains(_asset.OutputNode) ? _asset.OutputNode : string.Empty;
            DspGraphEdge incoming = null;
            DspGraphEdge outgoing = null;
            List<DspGraphEdge> inside = new();
            List<DspGraphEdge> outside = new();
            foreach (DspGraphEdge edge in _asset.Edges)
            {
                if (edge == null)
                {
                    outside.Add(null);
                    continue;
                }

                bool fromSelected = names.Contains(edge.From);
                bool toSelected = names.Contains(edge.To);
                if (fromSelected == toSelected)
                {
                    (fromSelected ? inside : outside).Add(edge);
                }
                else if (edge.IsModulation)
                {
                    error = $"Modulation from \"{edge.From}\" to \"{edge.To}.{edge.ParameterKey}\" crosses the module boundary.";
                    index = -1;
                    return false;
                }
                else if (toSelected)
                {
                    if (input.Length != 0)
                    {
                        string prior = incoming == null ? $"the graph input {input}" : $"{incoming.From} to {incoming.To}";
                        error = $"Module inputs conflict: {prior} and {edge.From} to {edge.To}.";
                        index = -1;
                        return false;
                    }

                    incoming = edge;
                    input = edge.To;
                    outside.Add(edge.CopyTo(edge.From, moduleName));
                }
                else
                {
                    if (output.Length != 0 && !string.Equals(output, edge.From, StringComparison.Ordinal))
                    {
                        string prior = outgoing == null ? $"the graph output {output}" : $"{outgoing.From} to {outgoing.To}";
                        error = $"Module outputs conflict: {prior} and {edge.From} to {edge.To}.";
                        index = -1;
                        return false;
                    }

                    outgoing = edge;
                    output = edge.From;
                    outside.Add(edge.CopyTo(moduleName, edge.To));
                }
            }

            if (output.Length == 0)
            {
                HashSet<string> sinks = new(names, StringComparer.Ordinal);
                foreach (DspGraphEdge edge in inside)
                {
                    sinks.Remove(edge.From);
                }

                if (sinks.Count != 1)
                {
                    error = "The selection needs one output.";
                    index = -1;
                    return false;
                }

                foreach (string sink in sinks)
                {
                    output = sink;
                }
            }

            List<DspGraphNode> local = new();
            List<DspGraphNode> parent = new();
            foreach (DspGraphNode node in _asset.Nodes)
            {
                if (node != null && names.Contains(node.Name))
                {
                    local.Add(node.CopyAt(node.Name, node.EditorPosition - position, node.HasEditorPosition));
                }
                else
                {
                    parent.Add(node);
                }
            }

            Dictionary<string, string> nestedPaths = new(StringComparer.Ordinal);
            foreach (DspGraphNode node in _asset.Nodes)
            {
                if (!string.IsNullOrWhiteSpace(node?.Name))
                {
                    nestedPaths[node.Name] = names.Contains(node.Name) ? $"{moduleName}/{node.Name}" : node.Name;
                }
            }

            HashSet<string> reservedPorts = new(names, StringComparer.Ordinal);
            string inputPort = string.Empty;
            if (input.Length != 0)
            {
                inputPort = AddPort(local, reservedPorts, "Input");
                inside.Add(new DspGraphEdge(inputPort, input));
            }

            string outputPort = AddPort(local, reservedPorts, "Output");
            inside.Add(new DspGraphEdge(output, outputPort));
            List<DspExposedKnob> childKnobs = new();
            List<DspExposedKnob> parentKnobs = new();
            foreach (DspExposedKnob knob in _asset.ExposedKnobs)
            {
                DspExposedKnob mapped = knob;
                mapped.NodePath = MapPath(knob.NodePath, nestedPaths);
                if (!string.Equals(knob.NodePath, mapped.NodePath, StringComparison.Ordinal))
                {
                    childKnobs.Add(knob);
                }

                parentKnobs.Add(mapped);
            }

            List<SfxRenderKnob> localParameters = new();
            List<SfxRenderKnob> outerParameters = new();
            foreach (SfxRenderKnob knob in _asset.InitialParameters)
            {
                string path = MapPath(knob.NodePath, nestedPaths);
                (string.Equals(path, knob.NodePath, StringComparison.Ordinal) ? outerParameters : localParameters).Add(knob);
            }

            DspGraphAsset child = DspGraphAsset.Create(
                new DspGraphOptions
                {
                    Nodes = local,
                    Edges = inside,
                    InputNode = inputPort,
                    OutputNode = outputPort,
                    ExposedKnobs = childKnobs,
                    LoopLength = _asset.LoopLength,
                }
            );
            child.name = assetName;
            child.SetInitialParameters(localParameters);
            parent.Add(DspGraphNode.ForModule(moduleName, child).CopyAt(moduleName, position, true));
            string parentInput = names.Contains(_asset.InputNode) ? moduleName : _asset.InputNode;
            string parentOutput = names.Contains(_asset.OutputNode) ? moduleName : _asset.OutputNode;
            DspGraphAsset candidate = DspGraphAsset.Create(
                new DspGraphOptions
                {
                    Nodes = parent,
                    Edges = outside,
                    InputNode = parentInput,
                    OutputNode = parentOutput,
                    ExposedKnobs = parentKnobs,
                    LoopLength = _asset.LoopLength,
                }
            );
            candidate.SetInitialParameters(outerParameters);
            try
            {
                if (!CanApply(candidate, out error) || !PreservesExternalBindings(path => MapPath(path, nestedPaths), out error))
                {
                    index = -1;
                    return false;
                }

                AssetDatabase.CreateAsset(child, assetPath);
                if (!AssetDatabase.Contains(child))
                {
                    error = "Unity could not create the module asset.";
                    index = -1;
                    return false;
                }

                ApplyTopology(candidate, "Encapsulate DSP Nodes");
                index = parent.Count - 1;
                return true;
            }
            finally
            {
                Object.DestroyImmediate(candidate);
                if (!AssetDatabase.Contains(child))
                {
                    Object.DestroyImmediate(child);
                }
            }
        }

        /// <summary>Replaces a module node with its contents without editing the module asset.</summary>
        public bool TryUnpack(int index, Vector2 position, out string error)
        {
            if (!CanPlace(position, out error))
            {
                return false;
            }

            DspGraphNode instance = 0 <= index && index < _asset.NodeCount ? _asset.Nodes[index] : null;
            DspGraphAsset module = instance?.Module;
            if (IsReadOnly() || module == null || !CanUseNode(index))
            {
                error = IsReadOnly() ? "The graph is read-only." : "Select a module node with a unique name.";
                return false;
            }

            HashSet<string> reserved = new(StringComparer.Ordinal);
            foreach (DspGraphNode node in _asset.Nodes)
            {
                if (node != null && node != instance)
                {
                    reserved.Add(node.Name);
                }
            }

            Dictionary<string, string> renamed = new(StringComparer.Ordinal);
            List<DspGraphNode> nodes = new();
            float nextY = 0f;
            foreach (DspGraphNode child in module.Nodes)
            {
                if (child != null && child.HasEditorPosition && AudioMath.IsFinite(child.EditorPosition.y))
                {
                    nextY = Mathf.Max(nextY, child.EditorPosition.y + DspGraphCanvas.CardHeight(child) + DspGraphCanvas.VerticalSpacing);
                }
            }

            for (int row = 0; row < _asset.NodeCount; ++row)
            {
                if (row != index)
                {
                    nodes.Add(_asset.Nodes[row]);
                    continue;
                }

                for (int local = 0; local < module.NodeCount; ++local)
                {
                    DspGraphNode node = module.Nodes[local];
                    if (string.IsNullOrWhiteSpace(node?.Name) || renamed.ContainsKey(node.Name))
                    {
                        error = "Repair the module's unnamed or duplicate nodes before unpacking.";
                        return false;
                    }

                    string name = ReserveName(reserved, $"{instance.Name}/{node.Name}");
                    renamed.Add(node.Name, name);
                    Vector2 offset = node.EditorPosition;
                    if (!node.HasEditorPosition)
                    {
                        offset = new Vector2(0f, nextY);
                        nextY += DspGraphCanvas.CardHeight(node) + DspGraphCanvas.VerticalSpacing;
                    }

                    nodes.Add(node.CopyAt(name, position + offset, true));
                }
            }

            string input = RenamePath(module.InputNode);
            string output = RenamePath(module.OutputNode);
            List<DspGraphEdge> edges = new();
            foreach (DspGraphEdge edge in _asset.Edges)
            {
                edges.Add(edge?.CopyTo(ReplaceInstance(edge.From, output), ReplaceInstance(edge.To, input)));
            }

            foreach (DspGraphEdge edge in module.Edges)
            {
                edges.Add(edge?.CopyTo(RenamePath(edge.From), RenamePath(edge.To)));
            }

            List<DspExposedKnob> knobs = new();
            foreach (DspExposedKnob knob in _asset.ExposedKnobs)
            {
                DspExposedKnob mapped = knob;
                mapped.NodePath = RewriteInstancePath(knob.NodePath);
                knobs.Add(mapped);
            }

            List<SfxRenderKnob> parameters = new();
            foreach (SfxRenderKnob knob in module.InitialParameters)
            {
                parameters.Add(new SfxRenderKnob(new(RenamePath(knob.NodePath), knob.ParameterKey), knob.Value));
            }

            foreach (DspKnobValue saved in instance.KnobValues)
            {
                bool found = false;
                foreach (DspExposedKnob knob in module.ExposedKnobs)
                {
                    if (string.Equals(knob.Name, saved.Knob, StringComparison.Ordinal) && knob.Contains(saved.Value))
                    {
                        parameters.Add(new SfxRenderKnob(new(RenamePath(knob.NodePath), knob.ParameterKey), saved.Value));
                        found = true;
                        break;
                    }
                }

                if (!found)
                {
                    error = $"Repair the override for \"{saved.Knob}\" before unpacking.";
                    return false;
                }
            }

            foreach (SfxRenderKnob knob in _asset.InitialParameters)
            {
                parameters.Add(new SfxRenderKnob(new(RewriteInstancePath(knob.NodePath), knob.ParameterKey), knob.Value));
            }

            DspGraphAsset candidate = DspGraphAsset.Create(
                new DspGraphOptions
                {
                    Nodes = nodes,
                    Edges = edges,
                    InputNode = ReplaceInstance(_asset.InputNode, input),
                    OutputNode = ReplaceInstance(_asset.OutputNode, output),
                    ExposedKnobs = knobs,
                    LoopLength = _asset.LoopLength,
                }
            );
            candidate.SetInitialParameters(parameters);
            try
            {
                if (!CanApply(candidate, out error) || !PreservesExternalBindings(RewriteInstancePath, out error))
                {
                    return false;
                }

                ApplyTopology(candidate, "Unpack DSP Module");
                return true;
            }
            finally
            {
                Object.DestroyImmediate(candidate);
            }

            string RenamePath(string path)
            {
                return MapPath(path, renamed);
            }

            string ReplaceInstance(string endpoint, string replacement)
            {
                return string.Equals(endpoint, instance.Name, StringComparison.Ordinal) ? replacement : endpoint;
            }

            string RewriteInstancePath(string path)
            {
                return OwnsPath(instance.Name, path) && instance.Name.Length < path.Length ? RenamePath(path.Substring(instance.Name.Length + 1)) : path;
            }
        }

        private bool ChangesExternalPath(DspGraphAsset graph, string path, Func<string, string> rewrite)
        {
            while (graph != null && !string.IsNullOrEmpty(path))
            {
                if (graph == _asset)
                {
                    return !string.Equals(path, rewrite(path), StringComparison.Ordinal);
                }

                DspGraphNode owner = null;
                foreach (DspGraphNode node in graph.Nodes)
                {
                    if (IsPathPrefix(node?.Name, path) && (owner == null || owner.Name.Length < node.Name.Length))
                    {
                        owner = node;
                    }
                }

                if (owner?.Module == null || path.Length <= owner.Name.Length)
                {
                    return false;
                }

                graph = owner.Module;
                path = path.Substring(owner.Name.Length + 1);
            }

            return false;
        }

        private bool PreservesExternalBindings(Func<string, string> rewrite, out string error)
        {
            foreach (string guid in AssetDatabase.FindAssets("t:DspGraphAsset t:SfxCue"))
            {
                foreach (Object asset in AssetDatabase.LoadAllAssetsAtPath(AssetDatabase.GUIDToAssetPath(guid)))
                {
                    string path = FindChangedBinding(asset, rewrite);
                    if (path != null)
                    {
                        error = $"The edit would change the parameter path \"{path}\" used by \"{asset.name}\".";
                        return false;
                    }
                }
            }

            error = string.Empty;
            return true;
        }

        private string FindChangedBinding(Object asset, Func<string, string> rewrite)
        {
            if (asset is DspGraphAsset graph && graph != _asset)
            {
                foreach (DspExposedKnob knob in graph.ExposedKnobs)
                {
                    if (ChangesExternalPath(graph, knob.NodePath, rewrite))
                    {
                        return knob.NodePath;
                    }
                }

                foreach (SfxRenderKnob knob in graph.InitialParameters)
                {
                    if (ChangesExternalPath(graph, knob.NodePath, rewrite))
                    {
                        return knob.NodePath;
                    }
                }
            }
            else if (asset is SfxCue cue)
            {
                foreach (SfxVariant variant in cue.Variants)
                {
                    SfxRenderRecipe recipe = variant?.Recipe;
                    if (recipe?.Graph == null)
                    {
                        continue;
                    }

                    foreach (SfxRenderKnob knob in recipe.Knobs)
                    {
                        if (ChangesExternalPath(recipe.Graph, knob.NodePath, rewrite))
                        {
                            return knob.NodePath;
                        }
                    }
                }
            }

            return null;
        }

        private void ApplyTopology(DspGraphAsset candidate, string label)
        {
            Undo.IncrementCurrentGroup();
            int operation = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName(label);
            Undo.RegisterCompleteObjectUndo(_asset, label);
            candidate.name = _asset.name;
            candidate.hideFlags = _asset.hideFlags;
            EditorUtility.CopySerialized(candidate, _asset);
            EditorUtility.SetDirty(_asset);
            Undo.CollapseUndoOperations(operation);
            Changed?.Invoke();
        }
    }
}
