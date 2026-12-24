namespace WallstopStudios.DxAudio.Editor
{
    using System;
    using System.Collections.Generic;
    using UnityEditor;
    using UnityEngine;

    /// <summary>Edits a graph with the same validation and Undo operations as DxAudio Authoring.</summary>
    /// <remarks>Use this on the Unity editor thread. Indices are zero-based. Resolve names again after changing the node list.
    /// A graph can be incomplete between edits. Call <see cref="DspGraphAsset.FindProblems"/> before playback.</remarks>
    public sealed partial class DspGraphEdits
    {
        /// <summary>Raised after this instance applies a change. Undo and edits in other windows have separate notifications.</summary>
        public event Action Changed;
        private readonly DspGraphAsset _asset;

        /// <summary>Edits a saved or in-memory graph.</summary>
        public DspGraphEdits(DspGraphAsset asset)
        {
            _asset = asset != null ? asset : throw new ArgumentNullException(nameof(asset));
        }

        internal static bool TryFindExposedKnob(DspGraphAsset module, string name, out DspExposedKnob exposed)
        {
            foreach (DspExposedKnob knob in module.ExposedKnobs)
            {
                if (string.Equals(knob.Name, name, StringComparison.Ordinal))
                {
                    exposed = knob;
                    return true;
                }
            }

            exposed = new();
            return false;
        }

        private static bool CanPlace(Vector2 position, out string error)
        {
            if (!AudioMath.IsFinite(position.x) || !AudioMath.IsFinite(position.y))
            {
                error = "Choose finite coordinates for the node.";
                return false;
            }

            error = string.Empty;
            return true;
        }

        private static bool CanReceiveAudio(DspGraphNode node, out string error)
        {
            if (node.IsSource || (node.Module != null && string.IsNullOrWhiteSpace(node.Module.InputNode)))
            {
                error = "This node has no audio input.";
                return false;
            }

            error = string.Empty;
            return true;
        }

        /// <summary>Builds the source of <paramref name="node"/>, or null for a node that holds none. A source that cannot play is an error.</summary>
        private static bool TryCreateSource(DspGraphNode node, string path, out DspSource source, out string error)
        {
            DspSource created = node.CreateSource();
            if (created == null && node.IsSource)
            {
                source = null;
                error = DspModuleFlattener.DescribeMissingSource(path, node.Source.Problem);
                return false;
            }

            source = created;
            error = string.Empty;
            return true;
        }

        private static SerializedProperty Append(SerializedProperty array)
        {
            int index = array.arraySize;
            ++array.arraySize;
            return array.GetArrayElementAtIndex(index);
        }

        private static void SetPosition(SerializedProperty node, Vector2 position)
        {
            node.FindPropertyRelative("_hasEditorPosition").boolValue = true;
            node.FindPropertyRelative("_editorPosition").vector2Value = position;
        }

        private static void SetNode(SerializedProperty node, string name, DspChainAsset chain, DspGraphAsset module, Vector2 position)
        {
            node.FindPropertyRelative("_name").stringValue = name;
            node.FindPropertyRelative("_chain").objectReferenceValue = chain;
            node.FindPropertyRelative("_source").objectReferenceValue = null;
            node.FindPropertyRelative("_module").objectReferenceValue = module;
            node.FindPropertyRelative("_knobValues").ClearArray();
            SetPosition(node, position);
        }

        private static void SetEdge(SerializedProperty edge, DspGraphEdge connection)
        {
            edge.FindPropertyRelative("_from").stringValue = connection.From;
            edge.FindPropertyRelative("_to").stringValue = connection.To;
            edge.FindPropertyRelative("_isModulation").boolValue = connection.IsModulation;
            edge.FindPropertyRelative("_parameterKey").stringValue = connection.ParameterKey;
            edge.FindPropertyRelative("_attenuator").floatValue = connection.Attenuator;
            edge.FindPropertyRelative("_offset").floatValue = connection.Offset;
            edge.FindPropertyRelative("_targetEffectIndex").intValue = connection.TargetEffectIndex;
        }

        private static void Replace(SerializedProperty property, string before, string after)
        {
            if (!string.IsNullOrEmpty(before) && property != null && string.Equals(property.stringValue, before, StringComparison.Ordinal))
            {
                property.stringValue = after;
            }
        }

        private static void ClearEndpoint(SerializedProperty property, HashSet<string> names)
        {
            if (names.Contains(property.stringValue))
            {
                property.stringValue = string.Empty;
            }
        }

        private static bool IsPathPrefix(string name, string path)
        {
            return !string.IsNullOrEmpty(name) && path != null && (string.Equals(name, path, StringComparison.Ordinal) || path.StartsWith(name + "/", StringComparison.Ordinal));
        }

        /// <summary>Adds a chain or a junction when the chain is null.</summary>
        public bool TryAdd(string name, DspChainAsset chain, Vector2 position, out string error)
        {
            return TryAddNode(name, chain, position, -1, -1, out error);
        }

        /// <summary>Adds a source. A saved graph adopts an unsaved source as a subasset.</summary>
        public bool TryAddSource(string name, DspSourceAsset source, Vector2 position, out string error)
        {
            if (IsReadOnly())
            {
                error = "The graph is read-only.";
                return false;
            }

            name = name?.Trim();
            if (!CanPlace(position, out error) || !CanName(name, -1, out error))
            {
                return false;
            }

            if (source == null)
            {
                error = "Source asset is missing.";
                return false;
            }

            if (DspGraph.MaximumNodes <= _asset.NodeCount)
            {
                error = "The graph has reached its node or connection limit.";
                return false;
            }

            if (HasReference(name))
            {
                error = "Repair the existing references to this name before adding the node.";
                return false;
            }

            bool attachSubAsset = AssetDatabase.Contains(_asset) && !AssetDatabase.Contains(source);
            if (attachSubAsset)
            {
                source.name = name;
            }

            return Commit(
                "Add DSP Source Node",
                serialized =>
                {
                    if (attachSubAsset)
                    {
                        AssetDatabase.AddObjectToAsset(source, _asset);
                        Undo.RegisterCreatedObjectUndo(source, "Add DSP Source Node");
                    }

                    SerializedProperty nodes = serialized.FindProperty("_nodes");
                    SerializedProperty node = Append(nodes);
                    SetNode(node, name, null, null, position);
                    node.FindPropertyRelative("_source").objectReferenceValue = source;
                    if (nodes.arraySize == 1)
                    {
                        serialized.FindProperty("_outputNode").stringValue = name;
                    }
                },
                out error
            );
        }

        /// <summary>Returns a name unused by nodes or unresolved references.</summary>
        public string NextName(string basename)
        {
            basename = string.IsNullOrWhiteSpace(basename) ? "Node" : basename.Trim();
            string name = basename;
            int suffix = 2;
            while (!CanName(name, -1, out _) || HasReference(name))
            {
                name = $"{basename} {suffix++}";
            }

            return name;
        }

        /// <summary>Checks the node limit and rejects a recursive module reference.</summary>
        public bool CanAddModule(DspGraphAsset module, out string error)
        {
            if (module == null || IsReadOnly())
            {
                error = module == null ? "Choose a DSP graph asset." : "The graph is read-only.";
                return false;
            }

            if (DspGraph.MaximumNodes <= _asset.NodeCount)
            {
                error = "The graph has reached its node limit.";
                return false;
            }

            HashSet<DspGraphAsset> visited = new();
            Stack<DspGraphAsset> pending = new();
            pending.Push(module);
            while (pending.TryPop(out DspGraphAsset graph))
            {
                if (graph == _asset)
                {
                    error = $"Adding \"{module.name}\" would close a module cycle.";
                    return false;
                }

                if (visited.Add(graph))
                {
                    foreach (DspGraphNode node in graph.Nodes)
                    {
                        if (node != null && node.Module != null)
                        {
                            pending.Push(node.Module);
                        }
                    }
                }
            }

            error = string.Empty;
            return true;
        }

        /// <summary>Inserts a reference to a graph at the chosen position.</summary>
        public bool TryAddModule(DspGraphAsset module, Vector2 position, out string error)
        {
            if (!CanPlace(position, out error) || !CanAddModule(module, out error))
            {
                return false;
            }

            string name = NextName(string.IsNullOrWhiteSpace(module.name) ? "Module" : module.name.Trim());
            return Commit(
                "Add DSP Module",
                serialized =>
                {
                    SerializedProperty nodes = serialized.FindProperty("_nodes");
                    SetNode(Append(nodes), name, null, module, position);
                    if (nodes.arraySize == 1)
                    {
                        serialized.FindProperty("_inputNode").stringValue = string.IsNullOrWhiteSpace(module.InputNode) ? string.Empty : name;
                        serialized.FindProperty("_outputNode").stringValue = name;
                    }
                },
                out error
            );
        }

        /// <summary>Sets one exposed knob. Pass null to restore the value from the module.</summary>
        public bool TrySetModuleKnob(int index, string name, float? value, out string error)
        {
            DspGraphAsset module = 0 <= index && index < _asset.NodeCount ? _asset.Nodes[index]?.Module : null;
            if (module == null)
            {
                error = "Select a module node first.";
                return false;
            }

            if (value.HasValue)
            {
                if (!TryFindExposedKnob(module, name, out DspExposedKnob knob))
                {
                    error = $"The module does not expose \"{name}\".";
                    return false;
                }

                if (!knob.Contains(value.Value))
                {
                    error = $"Set \"{name}\" between {knob.MinimumValue} and {knob.MaximumValue}.";
                    return false;
                }
            }

            return Commit(
                "Set DSP Module Knob",
                serialized =>
                {
                    SerializedProperty values = serialized.FindProperty("_nodes").GetArrayElementAtIndex(index).FindPropertyRelative("_knobValues");
                    for (int row = 0; row < values.arraySize; ++row)
                    {
                        SerializedProperty entry = values.GetArrayElementAtIndex(row);
                        if (!string.Equals(entry.FindPropertyRelative(nameof(DspKnobValue.Knob)).stringValue, name ?? string.Empty, StringComparison.Ordinal))
                        {
                            continue;
                        }

                        if (value.HasValue)
                        {
                            entry.FindPropertyRelative(nameof(DspKnobValue.Value)).floatValue = value.Value;
                            return;
                        }

                        values.DeleteArrayElementAtIndex(row);
                        --row;
                    }

                    if (value.HasValue)
                    {
                        SerializedProperty entry = Append(values);
                        entry.FindPropertyRelative(nameof(DspKnobValue.Knob)).stringValue = name;
                        entry.FindPropertyRelative(nameof(DspKnobValue.Value)).floatValue = value.Value;
                    }
                },
                out error
            );
        }

        /// <summary>Adds a chain or junction to an audio output.</summary>
        public bool TryAddConnected(int from, string name, DspChainAsset chain, Vector2 position, out string error)
        {
            if (!CanUseNode(from))
            {
                error = "Choose a node with a unique name.";
                return false;
            }

            return TryAddNode(name, chain, position, from, -1, out error);
        }

        /// <summary>Splits an audio connection with a chain or junction.</summary>
        public bool TryInsert(int edge, string name, DspChainAsset chain, Vector2 position, out string error)
        {
            if (edge < 0 || _asset.EdgeCount <= edge)
            {
                error = "Select a connection to insert on.";
                return false;
            }

            if (_asset.Edges[edge]?.IsModulation == true)
            {
                error = "Choose an audio connection. An audio chain cannot split a modulation wire.";
                return false;
            }

            return TryAddNode(name, chain, position, -1, edge, out error);
        }

        /// <summary>Adds an audio connection between two node indices.</summary>
        public bool TryConnect(int from, int to, out string error)
        {
            return TryWire(-1, from, to, out error);
        }

        /// <summary>Moves an existing connection to new endpoints and keeps its modulation settings.</summary>
        public bool TrySetEdge(int edge, int from, int to, out string error)
        {
            if (edge < 0)
            {
                error = "Choose the connection to repair.";
                return false;
            }

            return TryWire(edge, from, to, out error);
        }

        /// <summary>Checks a named audio or modulation connection without editing the graph.</summary>
        /// <remarks>This can create sources or effects to check their ports. The actual edit checks the ports again.</remarks>
        public bool CanConnect(DspGraphEdge connection, out string error)
        {
            return CanConnect(-1, Resolve(connection?.From), Resolve(connection?.To), out error, connection);
        }

        /// <summary>Adds a named audio or modulation connection, including any effect index and control settings.</summary>
        public bool TryConnect(DspGraphEdge connection, out string error)
        {
            return TryWire(-1, Resolve(connection?.From), Resolve(connection?.To), out error, connection);
        }

        /// <summary>Replaces an entire connection, including the control socket and settings.</summary>
        public bool TrySetEdge(int edge, DspGraphEdge connection, out string error)
        {
            if (edge < 0)
            {
                error = "Choose the connection to repair.";
                return false;
            }

            return TryWire(edge, Resolve(connection?.From), Resolve(connection?.To), out error, connection);
        }

        /// <summary>Renames a node and its local references together.</summary>
        public bool TryRename(int index, string name, out string error)
        {
            name = name?.Trim();
            if (!CanName(name, index, out error))
            {
                return false;
            }

            if (index < 0 || _asset.NodeCount <= index || _asset.Nodes[index] == null)
            {
                error = "Select a node to rename.";
                return false;
            }

            string previous = _asset.Nodes[index].Name;
            if (string.Equals(previous, name, StringComparison.Ordinal))
            {
                return true;
            }

            if (HasReference(name))
            {
                error = "Repair the existing references to this name before renaming the node.";
                return false;
            }

            if (Resolve(previous) < 0 && HasReference(previous))
            {
                error = "Repair references to the ambiguous name before renaming this node.";
                return false;
            }

            if (!PreservesExternalBindings(path => OwnsPath(previous, path) || OwnsPath(name, path) ? null : path, out error))
            {
                return false;
            }

            return Commit(
                "Rename DSP Node",
                serialized =>
                {
                    serialized.FindProperty("_nodes").GetArrayElementAtIndex(index).FindPropertyRelative("_name").stringValue = name;
                    SerializedProperty edges = serialized.FindProperty("_edges");
                    for (int row = 0; row < edges.arraySize; ++row)
                    {
                        SerializedProperty connection = edges.GetArrayElementAtIndex(row);
                        Replace(connection.FindPropertyRelative("_from"), previous, name);
                        Replace(connection.FindPropertyRelative("_to"), previous, name);
                    }

                    Replace(serialized.FindProperty("_inputNode"), previous, name);
                    Replace(serialized.FindProperty("_outputNode"), previous, name);
                    RenamePaths(serialized.FindProperty("_exposedKnobs"), nameof(DspExposedKnob.NodePath), previous, name);
                    RenamePaths(serialized.FindProperty("_initialParameters"), "_nodePath", previous, name);
                },
                out error
            );
        }

        /// <summary>Sets the external input or the output. An index of -1 clears the endpoint.</summary>
        public bool TrySetEndpoint(bool input, int index, out string error)
        {
            if (index != -1 && !CanUseNode(index))
            {
                error = "Choose a node with a unique name.";
                return false;
            }

            if (input && 0 <= index)
            {
                DspGraphNode node = _asset.Nodes[index];
                if (!CanReceiveAudio(node, out error))
                {
                    return false;
                }

                foreach (DspGraphEdge edge in _asset.Edges)
                {
                    if (edge != null && !edge.IsModulation && string.Equals(edge.To, node.Name, StringComparison.Ordinal))
                    {
                        error = "The graph input cannot take incoming audio connections.";
                        return false;
                    }
                }
            }

            return Commit(
                input ? "Set DSP Input" : "Set DSP Output",
                serialized =>
                {
                    serialized.FindProperty(input ? "_inputNode" : "_outputNode").stringValue = index == -1 ? string.Empty : _asset.Nodes[index].Name;
                },
                out error
            );
        }

        /// <summary>Changes the chain at a node. Null restores a junction.</summary>
        public bool TrySetChain(int index, DspChainAsset chain, out string error)
        {
            if (index < 0 || _asset.NodeCount <= index || _asset.Nodes[index] == null)
            {
                error = "Select a node first.";
                return false;
            }

            DspGraphNode node = _asset.Nodes[index];
            if (node.IsSource || node.Module != null)
            {
                error = "Choose a junction or chain node.";
                return false;
            }

            if (!ReferenceEquals(chain, null) && chain == null)
            {
                error = "The selected chain no longer exists.";
                return false;
            }

            return Commit(
                "Set DSP Node Chain",
                serialized =>
                {
                    serialized.FindProperty("_nodes").GetArrayElementAtIndex(index).FindPropertyRelative("_chain").objectReferenceValue = chain;
                },
                out error
            );
        }

        /// <summary>Moves the specified nodes in graph coordinates in one Undo step.</summary>
        public bool TryMove(IReadOnlyDictionary<int, Vector2> positions, out string error)
        {
            if (positions == null)
            {
                error = "Provide the node positions to move.";
                return false;
            }

            foreach (KeyValuePair<int, Vector2> placement in positions)
            {
                if (!CanPlace(placement.Value, out error))
                {
                    return false;
                }

                if (placement.Key < 0 || _asset.NodeCount <= placement.Key || _asset.Nodes[placement.Key] == null)
                {
                    error = "The selected node no longer exists.";
                    return false;
                }
            }

            return Commit(
                "Move DSP Nodes",
                serialized =>
                {
                    SerializedProperty nodes = serialized.FindProperty("_nodes");
                    foreach (KeyValuePair<int, Vector2> placement in positions)
                    {
                        SetPosition(nodes.GetArrayElementAtIndex(placement.Key), placement.Value);
                    }
                },
                out error
            );
        }

        /// <summary>Removes the selected nodes, their wires and any other listed connections. Supply empty collections to keep the other selection.</summary>
        public bool TryDelete(IReadOnlyCollection<int> nodes, IReadOnlyCollection<int> edges, out string error)
        {
            if (nodes == null || edges == null)
            {
                error = "Provide the nodes and connections to delete.";
                return false;
            }

            HashSet<int> removedNodes = new(nodes);
            HashSet<int> removedEdges = new(edges);
            foreach (int index in removedEdges)
            {
                if (index < 0 || _asset.EdgeCount <= index)
                {
                    error = "The selected connection no longer exists.";
                    return false;
                }
            }

            HashSet<string> detach = new(StringComparer.Ordinal);
            foreach (int index in removedNodes)
            {
                if (index < 0 || _asset.NodeCount <= index)
                {
                    error = "The selected node no longer exists.";
                    return false;
                }

                string name = _asset.Nodes[index]?.Name;
                if (Resolve(name) < 0)
                {
                    if (HasReference(name))
                    {
                        error = "Repair references to the ambiguous name before deleting this node.";
                        return false;
                    }
                }
                else
                {
                    detach.Add(name);
                }
            }

            if (detach.Count != 0 && !PreservesExternalBindings(path => OwnsAnyPath(detach, path) ? null : path, out error))
            {
                return false;
            }

            return Commit(
                "Delete DSP Selection",
                serialized =>
                {
                    SerializedProperty edgeList = serialized.FindProperty("_edges");
                    for (int index = edgeList.arraySize - 1; 0 <= index; index--)
                    {
                        DspGraphEdge edge = _asset.Edges[index];
                        if (removedEdges.Contains(index) || (edge != null && (detach.Contains(edge.From) || detach.Contains(edge.To))))
                        {
                            edgeList.DeleteArrayElementAtIndex(index);
                        }
                    }

                    SerializedProperty nodeList = serialized.FindProperty("_nodes");
                    for (int index = nodeList.arraySize - 1; 0 <= index; index--)
                    {
                        if (removedNodes.Contains(index))
                        {
                            nodeList.DeleteArrayElementAtIndex(index);
                        }
                    }

                    ClearEndpoint(serialized.FindProperty("_inputNode"), detach);
                    ClearEndpoint(serialized.FindProperty("_outputNode"), detach);
                    RemovePaths(serialized.FindProperty("_exposedKnobs"), nameof(DspExposedKnob.NodePath), detach);
                    RemovePaths(serialized.FindProperty("_initialParameters"), "_nodePath", detach);
                },
                out error
            );
        }

        /// <summary>Returns the node index or -1 for a missing or ambiguous name.</summary>
        public int Resolve(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return -1;
            }

            int match = -1;
            for (int index = 0; index < _asset.NodeCount; ++index)
            {
                if (string.Equals(_asset.Nodes[index]?.Name, name, StringComparison.Ordinal))
                {
                    if (0 <= match)
                    {
                        return -1;
                    }

                    match = index;
                }
            }

            return match;
        }

        /// <summary>Checks the same audio connection as dragging a wire on the canvas, without editing the graph.</summary>
        /// <remarks>This can create a source to check its output port. The actual edit checks the ports again.</remarks>
        public bool CanConnect(int from, int to, out string error)
        {
            return CanConnect(-1, from, to, out error);
        }

        private bool OwnsPath(string name, string path)
        {
            if (!IsPathPrefix(name, path))
            {
                return false;
            }

            foreach (DspGraphNode node in _asset.Nodes)
            {
                string other = node?.Name;
                if (other != null && name.Length < other.Length && IsPathPrefix(other, path))
                {
                    return false;
                }
            }

            return true;
        }

        private bool OwnsAnyPath(HashSet<string> names, string path)
        {
            foreach (string name in names)
            {
                if (OwnsPath(name, path))
                {
                    return true;
                }
            }

            return false;
        }

        private void RenamePaths(SerializedProperty values, string field, string before, string after)
        {
            for (int index = 0; index < values.arraySize; ++index)
            {
                SerializedProperty path = values.GetArrayElementAtIndex(index).FindPropertyRelative(field);
                if (OwnsPath(before, path.stringValue))
                {
                    path.stringValue = after + path.stringValue.Substring(before.Length);
                }
            }
        }

        private void RemovePaths(SerializedProperty values, string field, HashSet<string> removed)
        {
            for (int index = values.arraySize - 1; 0 <= index; --index)
            {
                string path = values.GetArrayElementAtIndex(index).FindPropertyRelative(field).stringValue;
                if (OwnsAnyPath(removed, path))
                {
                    values.DeleteArrayElementAtIndex(index);
                }
            }
        }

        private bool TryAddNode(string name, DspChainAsset chain, Vector2 position, int from, int edge, out string error)
        {
            name = name?.Trim();
            if (!CanPlace(position, out error) || !CanName(name, -1, out error))
            {
                return false;
            }

            if (!ReferenceEquals(chain, null) && chain == null)
            {
                error = "The selected chain no longer exists.";
                return false;
            }

            if (DspGraph.MaximumNodes <= _asset.NodeCount || ((0 <= from || 0 <= edge) && DspGraph.MaximumEdges <= _asset.EdgeCount))
            {
                error = "The graph has reached its node or connection limit.";
                return false;
            }

            DspGraphEdge replaced = 0 <= edge ? _asset.Edges[edge] : null;
            if ((0 <= from && !CanUseNode(from)) || (0 <= edge && (replaced == null || Resolve(replaced.From) < 0 || Resolve(replaced.To) < 0)))
            {
                error = "Choose unambiguous endpoints before adding a connected node.";
                return false;
            }

            if (replaced != null && !CanConnect(edge, Resolve(replaced.From), Resolve(replaced.To), out error))
            {
                return false;
            }

            if (HasReference(name))
            {
                error = "Repair the existing references to this name before adding the node.";
                return false;
            }

            int upstream = replaced != null ? Resolve(replaced.From) : from;
            if (0 <= upstream && !CanRoute(edge, _asset.Nodes[upstream], null, null, out error))
            {
                return false;
            }

            return Commit(
                0 <= edge ? "Insert DSP Node" : "Add DSP Node",
                serialized =>
                {
                    SerializedProperty nodes = serialized.FindProperty("_nodes");
                    SetNode(Append(nodes), name, chain, null, position);
                    SerializedProperty edges = serialized.FindProperty("_edges");
                    if (replaced != null)
                    {
                        SetEdge(edges.GetArrayElementAtIndex(edge), new DspGraphEdge(replaced.From, name));
                        SetEdge(Append(edges), new DspGraphEdge(name, replaced.To));
                    }
                    else if (0 <= from)
                    {
                        SetEdge(Append(edges), new DspGraphEdge(_asset.Nodes[from].Name, name));
                    }
                    else if (nodes.arraySize == 1)
                    {
                        serialized.FindProperty("_inputNode").stringValue = name;
                        serialized.FindProperty("_outputNode").stringValue = name;
                    }
                },
                out error
            );
        }

        private bool TryWire(int edge, int from, int to, out string error, DspGraphEdge requested = null)
        {
            if (!CanConnect(edge, from, to, out error, requested))
            {
                return false;
            }

            string source = _asset.Nodes[from].Name;
            string target = _asset.Nodes[to].Name;
            DspGraphEdge previous = edge < 0 ? null : _asset.Edges[edge];
            DspGraphEdge connection = requested ?? previous?.CopyTo(source, target) ?? new DspGraphEdge(source, target);

            return Commit(
                edge < 0 ? "Connect DSP Nodes" : "Repair DSP Connection",
                serialized =>
                {
                    SerializedProperty edges = serialized.FindProperty("_edges");
                    SetEdge(edge < 0 ? Append(edges) : edges.GetArrayElementAtIndex(edge), connection);
                },
                out error
            );
        }

        private bool CanRoute(int edge, DspGraphNode from, DspGraphNode to, DspGraphEdge wire, out string error)
        {
            // Check only the edited ports. Building an unfinished graph would invoke unrelated factories.
            int depth = 0;
            string path = from.Name;
            while (from.Module != null)
            {
                int output = from.Module.IndexOfNode(from.Module.OutputNode);
                if (output < 0 || DspModuleFlattener.MaximumModuleDepth < ++depth)
                {
                    error = "Choose a module with a valid output.";
                    return false;
                }

                from = from.Module.Nodes[output];
                path = $"{path}/{from.Name}";
            }

            try
            {
                if (!TryCreateSource(from, path, out DspSource source, out error))
                {
                    return false;
                }

                if (wire?.IsModulation == true)
                {
                    if (!TryCreateSource(to, to.Name, out DspSource target, out error))
                    {
                        return false;
                    }

                    if (!CanModulate(edge, source, to, target, wire))
                    {
                        error = $"Choose a control source and a free {wire.ParameterKey} socket.";
                        return false;
                    }
                }
                else if (from.IsSource && source?.OutputKind != DspPortKind.Audio)
                {
                    error = "Choose an audio output. A control signal needs a modulation socket.";
                    return false;
                }
            }
            catch (Exception exception)
            {
                error = $"Cannot check the connection. {exception.Message}";
                return false;
            }

            error = string.Empty;
            return true;
        }

        private bool CanModulate(int edge, DspSource source, DspGraphNode target, DspSource targetSource, DspGraphEdge wire)
        {
            DspGraph ports = new();
            if (target.Module != null || !ports.TryAddSource(source, out int from))
            {
                return false;
            }

            int to;
            if (!(target.IsSource ? ports.TryAddSource(targetSource, out to) : ports.TryAddNode(target.CreateChain(), out to)))
            {
                return false;
            }

            // Check socket occupancy with the runtime's rule for implicit and explicit effect indices.
            for (int index = 0; index < _asset.EdgeCount; ++index)
            {
                DspGraphEdge existing = _asset.Edges[index];
                if (index != edge && existing?.IsModulation == true && string.Equals(existing.To, target.Name, StringComparison.Ordinal))
                {
                    ports.TryAddModulationEdge(from, to, existing.ParameterKey, existing.Attenuator, existing.Offset, existing.TargetEffectIndex);
                }
            }

            return ports.TryAddModulationEdge(from, to, wire.ParameterKey, wire.Attenuator, wire.Offset, wire.TargetEffectIndex);
        }

        private bool CanConnect(int edge, int from, int to, out string error, DspGraphEdge requested = null)
        {
            if (IsReadOnly())
            {
                error = "The graph is read-only.";
                return false;
            }

            if (_asset.EdgeCount <= edge || !CanUseNode(from) || !CanUseNode(to))
            {
                error = "Choose two nodes with unique names.";
                return false;
            }

            if (from == to)
            {
                error = "A node cannot connect to itself.";
                return false;
            }

            if (edge < 0 && DspGraph.MaximumEdges <= _asset.EdgeCount)
            {
                error = "The graph has reached its connection limit.";
                return false;
            }

            DspGraphEdge connection = requested ?? (0 <= edge ? _asset.Edges[edge] : null);
            bool modulation = connection?.IsModulation == true;
            if (!modulation && !CanReceiveAudio(_asset.Nodes[to], out error))
            {
                return false;
            }

            string source = _asset.Nodes[from].Name;
            string target = _asset.Nodes[to].Name;
            for (int index = 0; index < _asset.EdgeCount; ++index)
            {
                DspGraphEdge existing = _asset.Edges[index];
                if (
                    !modulation
                    && index != edge
                    && existing != null
                    && !existing.IsModulation
                    && string.Equals(existing.From, source, StringComparison.Ordinal)
                    && string.Equals(existing.To, target, StringComparison.Ordinal)
                )
                {
                    error = "These nodes already have this connection.";
                    return false;
                }
            }

            if (Reaches(to, from, edge, new HashSet<int>()))
            {
                error = "This connection would close a cycle.";
                return false;
            }

            if (!modulation && string.Equals(_asset.InputNode, target, StringComparison.Ordinal))
            {
                error = "The graph input cannot take incoming audio connections.";
                return false;
            }

            return CanRoute(edge, _asset.Nodes[from], _asset.Nodes[to], connection, out error);
        }

        private bool CanUseNode(int index)
        {
            return 0 <= index && index < _asset.NodeCount && Resolve(_asset.Nodes[index]?.Name) == index;
        }

        private bool CanName(string name, int except, out string error)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                error = "Enter a node name.";
                return false;
            }

            for (int index = 0; index < _asset.NodeCount; ++index)
            {
                if (index != except && string.Equals(_asset.Nodes[index]?.Name, name, StringComparison.Ordinal))
                {
                    error = "That node name is already in use.";
                    return false;
                }
            }

            error = string.Empty;
            return true;
        }

        private bool HasReference(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return false;
            }

            if (string.Equals(_asset.InputNode, name, StringComparison.Ordinal) || string.Equals(_asset.OutputNode, name, StringComparison.Ordinal))
            {
                return true;
            }

            foreach (DspExposedKnob knob in _asset.ExposedKnobs)
            {
                if (OwnsPath(name, knob.NodePath))
                {
                    return true;
                }
            }

            foreach (SfxRenderKnob initial in _asset.InitialParameters)
            {
                if (OwnsPath(name, initial.NodePath))
                {
                    return true;
                }
            }

            foreach (DspGraphEdge edge in _asset.Edges)
            {
                if (edge != null && (string.Equals(edge.From, name, StringComparison.Ordinal) || string.Equals(edge.To, name, StringComparison.Ordinal)))
                {
                    return true;
                }
            }

            return false;
        }

        private bool Reaches(int from, int to, int excludedEdge, HashSet<int> visited)
        {
            if (from == to)
            {
                return true;
            }

            if (!visited.Add(from))
            {
                return false;
            }

            string name = _asset.Nodes[from].Name;
            for (int index = 0; index < _asset.EdgeCount; ++index)
            {
                DspGraphEdge edge = _asset.Edges[index];
                if (index != excludedEdge && edge != null && string.Equals(edge.From, name, StringComparison.Ordinal))
                {
                    int next = Resolve(edge.To);
                    if (0 <= next && Reaches(next, to, excludedEdge, visited))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private bool Commit(string label, Action<SerializedObject> edit, out string error)
        {
            if (IsReadOnly())
            {
                error = "The graph is read-only.";
                return false;
            }

            using SerializedObject serialized = new(_asset);
            edit(serialized);
            Undo.IncrementCurrentGroup();
            int undo = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName(label);
            bool changed = serialized.ApplyModifiedProperties();
            Undo.CollapseUndoOperations(undo);
            if (changed)
            {
                Changed?.Invoke();
            }

            error = string.Empty;
            return true;
        }

        private bool IsReadOnly()
        {
            return _asset == null || (AssetDatabase.Contains(_asset) && !AssetDatabase.IsOpenForEdit(_asset));
        }
    }
}
