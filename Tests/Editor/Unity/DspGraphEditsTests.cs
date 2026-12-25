namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System.Collections.Generic;
    using NUnit.Framework;
    using UnityEditor;
    using UnityEngine;
    using WallstopStudios.DxAudio.Editor;

    public sealed class DspGraphEditsTests
    {
        private static DspGraphAsset Graph(MadeObjects made)
        {
            return made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[] { new DspGraphNode("In", null), new DspGraphNode("Out", null) },
                        Edges = new[] { new DspGraphEdge("In", "Out") },
                        InputNode = "In",
                        OutputNode = "Out",
                    }
                )
            );
        }

        private static DspGraphAsset Rhythm(MadeObjects made, string target = "Low")
        {
            return made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[]
                        {
                            DspGraphNode.ForSource("Clock", made.Track(DspClockAsset.Create(DspClockOptions.Default))),
                            DspGraphNode.ForSource("Low", made.Track(DspKickDrumAsset.Create(new DspKickDrumOptions { FrequencyHz = 40f }))),
                            DspGraphNode.ForSource("High", made.Track(DspKickDrumAsset.Create(new DspKickDrumOptions { FrequencyHz = 125f }))),
                            new DspGraphNode("Out", null),
                        },
                        Edges = new[]
                        {
                            new DspGraphEdge("Low", "Out"),
                            new DspGraphEdge("High", "Out"),
                            DspGraphEdge.ForModulation("Clock", new("High", "tone"), 0.25f, 0.5f),
                            DspGraphEdge.ForModulation("Clock", new(target, "trigger"), 0.75f, 0.125f),
                        },
                        OutputNode = "Out",
                    }
                )
            );
        }

        private static float[] PlayRhythm(DspGraphAsset rhythm)
        {
            Assert.That(rhythm.FindProblems(), Is.Empty);
            Assert.That(rhythm.TryCreateGraph(out DspGraph graph, out int input, out int output), Is.True);
            Assert.That(graph.TryPrepare(48_000, 256, 1, input, output), Is.True);
            float[] samples = new float[256];
            graph.Process(samples, 0, samples.Length, 1);
            Assert.That(System.Array.Exists(samples, sample => sample != 0f), Is.True);
            return samples;
        }

        [Test]
        public void AddingAGraphAsAModuleKeepsItsReferenceAndPositionThroughRedo()
        {
            using MadeObjects made = new();
            DspGraphAsset graph = Graph(made);
            DspGraphAsset module = Graph(made);
            module.name = "Effects";
            DspGraphEdits edits = new(graph);
            Vector2 drop = new(120f, 45f);

            Assert.That(edits.TryAddModule(module, drop, out string reason), Is.True, reason);
            Assert.That(graph.Nodes[2].Module == module, Is.True);
            Assert.That(graph.Nodes[2].EditorPosition, Is.EqualTo(drop));
            Assert.That(graph.Nodes[2].KnobValues, Is.Empty);

            Undo.PerformUndo();
            Assert.That(graph.NodeCount, Is.EqualTo(2));
            Undo.PerformRedo();
            Assert.That(graph.Nodes[2].Module == module, Is.True);
            Assert.That(graph.Nodes[2].EditorPosition, Is.EqualTo(drop));

            Assert.That(edits.TryAdd("Junction", null, Vector2.zero, out string addReason), Is.True, addReason);
            Assert.That(graph.Nodes[3].Module == null, Is.True);
        }

        [TestCase(false, TestName = "The canvas rejects its own graph as a module")]
        [TestCase(true, TestName = "The canvas rejects a module that contains its graph")]
        public void ModuleRecursionDoesNotChangeTheGraph(bool indirect)
        {
            using MadeObjects made = new();
            DspGraphAsset graph = Graph(made);
            DspGraphAsset module = indirect
                ? made.Track(
                    DspGraphAsset.Create(
                        new DspGraphOptions
                        {
                            Nodes = new[] { DspGraphNode.ForModule("back", graph) },
                            InputNode = "back",
                            OutputNode = "back",
                        }
                    )
                )
                : graph;
            DspGraphEdits edits = new(graph);
            string original = EditorJsonUtility.ToJson(graph);

            Assert.That(edits.TryAddModule(module, Vector2.zero, out string reason), Is.False);
            Assert.That(reason, Does.Contain("cycle"));
            Assert.That(EditorJsonUtility.ToJson(graph), Is.EqualTo(original));
        }

        [Test]
        public void AModuleKnobEditOnlyChangesItsOwnOverride()
        {
            using MadeObjects made = new();
            DspGraphAsset module = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[] { DspGraphNode.ForSource("osc", made.Track(ScriptableObject.CreateInstance<DspPolyBlepOscillatorAsset>())) },
                        OutputNode = "osc",
                        ExposedKnobs = new[] { new DspExposedKnob("Pitch", new("osc", "frequencyHz"), 440f, 100f, 800f) },
                    }
                )
            );
            module.name = "Oscillator";
            DspGraphAsset graph = Graph(made);
            DspGraphEdits edits = new(graph);
            Assert.That(edits.TryAddModule(module, Vector2.zero, out string first), Is.True, first);
            Assert.That(edits.TryAddModule(module, Vector2.one, out string second), Is.True, second);
            Assert.That(graph.Nodes[2].Name, Is.Not.EqualTo(graph.Nodes[3].Name));

            Assert.That(edits.TrySetModuleKnob(2, "Pitch", 660f, out string reason), Is.True, reason);
            Assert.That(graph.Nodes[2].KnobValues, Is.EqualTo(new[] { new DspKnobValue("Pitch", 660f) }));
            Assert.That(graph.Nodes[3].KnobValues, Is.Empty);
            Assert.That(edits.TrySetModuleKnob(2, "Pitch", 801f, out _), Is.False);
            Assert.That(graph.Nodes[2].KnobValues[0].Value, Is.EqualTo(660f));
            Assert.That(edits.TrySetModuleKnob(2, "Pitch", null, out string clear), Is.True, clear);
            Assert.That(graph.Nodes[2].KnobValues, Is.Empty);
            Assert.That(module.ExposedKnobs[0].DefaultValue, Is.EqualTo(440f));
        }

        [Test]
        public void ClearingAnOverrideStillWorksAfterItsKnobIsRemoved()
        {
            using MadeObjects made = new();
            DspGraphNode instance = DspGraphNode.ForModule("Voice", Graph(made), new[] { new DspKnobValue("Old pitch", 660f) });
            DspGraphAsset graph = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[] { instance },
                        InputNode = "Voice",
                        OutputNode = "Voice",
                    }
                )
            );
            DspGraphEdits edits = new(graph);

            Assert.That(edits.TrySetModuleKnob(0, "Old pitch", 440f, out _), Is.False);
            Assert.That(edits.TrySetModuleKnob(0, "Old pitch", null, out string error), Is.True, error);
            Assert.That(graph.Nodes[0].KnobValues, Is.Empty);
            Assert.That(graph.FindProblems(), Is.Empty);
        }

        [Test]
        public void EncapsulationRewiresTheBoundaryAndKeepsTheInternalPath()
        {
            using MadeObjects made = new();
            DspGraphAsset graph = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[] { new DspGraphNode("in", null), new DspGraphNode("a", null), new DspGraphNode("b", null), new DspGraphNode("out", null) },
                        Edges = new[] { new DspGraphEdge("in", "a"), new DspGraphEdge("a", "b"), new DspGraphEdge("b", "out") },
                        InputNode = "in",
                        OutputNode = "out",
                    }
                )
            );
            DspGraphEdits edits = new(graph);
            string path = AssetDatabase.GenerateUniqueAssetPath("Assets/DxAudioTestModule.asset");
            try
            {
                Assert.That(edits.TryEncapsulate(new[] { 1, 2 }, path, Vector2.one, out int index, out string error), Is.True, error);
                DspGraphAsset module = graph.Nodes[index].Module;
                Assert.That(AssetDatabase.GetAssetPath(module), Is.EqualTo(path));
                Assert.That(graph.FindProblems(), Is.Empty);
                Assert.That(graph.NodeCount, Is.EqualTo(3));
                Assert.That(graph.Edges[0].To, Is.EqualTo(graph.Nodes[index].Name));
                Assert.That(graph.Edges[1].From, Is.EqualTo(graph.Nodes[index].Name));
                Assert.That(module.IndexOfNode("a"), Is.GreaterThanOrEqualTo(0));
                Assert.That(module.IndexOfNode("b"), Is.GreaterThanOrEqualTo(0));

                Undo.PerformUndo();
                Assert.That(graph.NodeCount, Is.EqualTo(4));
                Assert.That(graph.Edges[1].From, Is.EqualTo("a"));
                Assert.That(AssetDatabase.GetAssetPath(module), Is.EqualTo(path));
                Undo.PerformRedo();
                Assert.That(graph.NodeCount, Is.EqualTo(3));
                Assert.That(graph.Nodes[index].Module != null, Is.True);
            }
            finally
            {
                if (AssetDatabase.LoadMainAssetAtPath(path) != null)
                {
                    AssetDatabase.DeleteAsset(path);
                }
            }
        }

        [Test]
        public void EncapsulationAndUnpackingKeepTheKnobsAndTheLoop()
        {
            using MadeObjects made = new();
            DspPolyBlepOscillatorAsset low = made.Track(DspPolyBlepOscillatorAsset.Create(DspPolyBlepOscillatorOptions.Default));
            DspPolyBlepOscillatorAsset high = made.Track(DspPolyBlepOscillatorAsset.Create(DspPolyBlepOscillatorOptions.Default));
            DspExposedKnob lowPitch = new("Low pitch", new("low", "frequencyHz"), 110f, 55f, 220f);
            DspExposedKnob highPitch = new("High pitch", new("high", "frequencyHz"), 880f, 440f, 1_760f);
            DspLoopLength loop = DspLoopLength.FromBars(1, 120f);
            DspGraphAsset graph = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[] { DspGraphNode.ForSource("low", low), DspGraphNode.ForSource("high", high), new DspGraphNode("out", null) },
                        Edges = new[] { new DspGraphEdge("low", "out"), new DspGraphEdge("high", "out") },
                        OutputNode = "out",
                        ExposedKnobs = new[] { lowPitch, highPitch },
                        LoopLength = loop,
                    }
                )
            );
            string graphPath = AssetDatabase.GenerateUniqueAssetPath("Assets/DxAudioLoopedGraph.asset");
            string modulePath = AssetDatabase.GenerateUniqueAssetPath("Assets/DxAudioLoopedModule.asset");
            try
            {
                AssetDatabase.CreateAsset(graph, graphPath);
                AssetDatabase.AddObjectToAsset(low, graph);
                AssetDatabase.AddObjectToAsset(high, graph);
                DspGraphEdits edits = new(graph);
                Assert.That(edits.TryEncapsulate(new[] { 0 }, modulePath, Vector2.one, out int index, out string error), Is.True, error);

                DspGraphAsset module = graph.Nodes[index].Module;
                string lowPath = graph.Nodes[index].Name + "/low";
                DspExposedKnob[] moved = { new("Low pitch", new(lowPath, "frequencyHz"), 110f, 55f, 220f), highPitch };
                Assert.That(module.ExposedKnobs, Is.EqualTo(new[] { lowPitch }));
                Assert.That(module.LoopLength, Is.EqualTo(loop));
                Assert.That(graph.ExposedKnobs, Is.EqualTo(moved));
                Assert.That(graph.LoopLength, Is.EqualTo(loop));

                Assert.That(edits.TryUnpack(index, Vector2.zero, out string reason), Is.True, reason);
                Assert.That(graph.IndexOfNode(lowPath), Is.EqualTo(index));
                Assert.That(graph.ExposedKnobs, Is.EqualTo(moved));
                Assert.That(graph.LoopLength, Is.EqualTo(loop));
            }
            finally
            {
                AssetDatabase.DeleteAsset(graphPath);
                if (AssetDatabase.LoadMainAssetAtPath(modulePath) != null)
                {
                    AssetDatabase.DeleteAsset(modulePath);
                }
            }
        }

        [Test]
        public void EncapsulationNamesAnEdgeWhenTheSelectionHasTwoInputs()
        {
            using MadeObjects made = new();
            DspGraphAsset graph = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[] { new DspGraphNode("a", null), new DspGraphNode("b", null), new DspGraphNode("sum", null) },
                        Edges = new[] { new DspGraphEdge("a", "sum"), new DspGraphEdge("b", "sum") },
                        InputNode = "a",
                        OutputNode = "sum",
                    }
                )
            );
            DspGraphEdits edits = new(graph);
            string original = EditorJsonUtility.ToJson(graph);
            string path = AssetDatabase.GenerateUniqueAssetPath("Assets/DxAudioRefusedModule.asset");
            try
            {
                Assert.That(edits.TryEncapsulate(new[] { 2 }, path, Vector2.zero, out _, out string error), Is.False);
                Assert.That(error, Does.Contain("a to sum").And.Contain("b to sum"));
                Assert.That(AssetDatabase.LoadMainAssetAtPath(path) == null, Is.True);
                Assert.That(EditorJsonUtility.ToJson(graph), Is.EqualTo(original));
            }
            finally
            {
                if (AssetDatabase.LoadMainAssetAtPath(path) != null)
                {
                    AssetDatabase.DeleteAsset(path);
                }
            }
        }

        [Test]
        public void TopologyEditsKeepPathsUsedByAnotherGraph()
        {
            using MadeObjects made = new();
            DspFilterAsset filter = made.Track(DspFilterAsset.Create(new DspFilterOptions { FrequencyHz = 440f }));
            DspChainAsset chain = made.Track(DspChainAsset.Create(new(filter)));
            DspGraphAsset local = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[] { new DspGraphNode("Filter", chain) },
                        InputNode = "Filter",
                        OutputNode = "Filter",
                    }
                )
            );
            DspGraphAsset parent = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[] { DspGraphNode.ForModule("Child", local) },
                        InputNode = "Child",
                        OutputNode = "Child",
                        ExposedKnobs = new[] { new DspExposedKnob("Cutoff", new("Child/Filter", "0.frequencyHz"), 440f, 100f, 800f) },
                    }
                )
            );
            parent.name = "Dependent graph";
            string localPath = AssetDatabase.GenerateUniqueAssetPath("Assets/DxAudioBoundGraph.asset");
            string parentPath = AssetDatabase.GenerateUniqueAssetPath("Assets/DxAudioParentGraph.asset");
            string wrapperPath = AssetDatabase.GenerateUniqueAssetPath("Assets/DxAudioWrappedGraph.asset");
            try
            {
                AssetDatabase.CreateAsset(local, localPath);
                AssetDatabase.AddObjectToAsset(chain, local);
                AssetDatabase.AddObjectToAsset(filter, local);
                AssetDatabase.CreateAsset(parent, parentPath);
                AssetDatabase.SaveAssets();
                Assert.That(parent.FindProblems(), Is.Empty);

                DspGraphEdits edits = new(local);
                Assert.That(edits.TryEncapsulate(new[] { 0 }, wrapperPath, Vector2.zero, out _, out string reason), Is.False);
                Assert.That(reason, Does.Contain("Child/Filter").And.Contain(parent.name));
                Assert.That(AssetDatabase.LoadMainAssetAtPath(wrapperPath) == null, Is.True);

                Assert.That(edits.TryRename(0, "LowPass", out string renameReason), Is.False);
                Assert.That(renameReason, Does.Contain("Child/Filter").And.Contain(parent.name));
                Assert.That(edits.TryDelete(new[] { 0 }, System.Array.Empty<int>(), out string deleteReason), Is.False);
                Assert.That(deleteReason, Does.Contain("Child/Filter").And.Contain(parent.name));
                Assert.That(local.Nodes[0].Name, Is.EqualTo("Filter"));
                Assert.That(parent.FindProblems(), Is.Empty);
            }
            finally
            {
                AssetDatabase.DeleteAsset(parentPath);
                AssetDatabase.DeleteAsset(localPath);
                if (AssetDatabase.LoadMainAssetAtPath(wrapperPath) != null)
                {
                    AssetDatabase.DeleteAsset(wrapperPath);
                }
            }
        }

        [Test]
        public void UnpackingPreservesTheInstanceKnobAndLeavesTheModuleAssetAlone()
        {
            using MadeObjects made = new();
            DspPolyBlepOscillatorAsset oscillator = made.Track(ScriptableObject.CreateInstance<DspPolyBlepOscillatorAsset>());
            DspGraphAsset module = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[] { DspGraphNode.ForSource("osc", oscillator) },
                        OutputNode = "osc",
                        ExposedKnobs = new[] { new DspExposedKnob("Pitch", new("osc", "frequencyHz"), 440f, 100f, 800f) },
                    }
                )
            );
            DspGraphAsset graph = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[] { DspGraphNode.ForModule("voice", module, new[] { new DspKnobValue("Pitch", 660f) }), new DspGraphNode("out", null) },
                        Edges = new[] { new DspGraphEdge("voice", "out") },
                        OutputNode = "out",
                    }
                )
            );
            DspGraphEdits edits = new(graph);
            string original = EditorJsonUtility.ToJson(module);

            Assert.That(edits.TryUnpack(0, Vector2.zero, out string reason), Is.True, reason);
            Assert.That(graph.Nodes[0].Module == null, Is.True);
            Assert.That(graph.TryCreateGraph(out DspGraph built, out DspModuleFlattenResult flat), Is.True);
            Assert.That(flat.TryResolvePath(graph.Nodes[0].Name, out int target), Is.True);
            Assert.That(built.TryGetSource(target, out DspSource source), Is.True);
            Assert.That(source.TryGetParameter("frequencyHz", out float value), Is.True);
            Assert.That(value, Is.EqualTo(660f));
            Assert.That(EditorJsonUtility.ToJson(module), Is.EqualTo(original));

            Assert.That(edits.TryRename(0, "Lead", out string renameReason), Is.True, renameReason);
            Assert.That(graph.InitialParameters[0].NodePath, Is.EqualTo("Lead"));
            Assert.That(graph.FindProblems(), Is.Empty);
            Undo.PerformUndo();
            Assert.That(graph.Nodes[0].Module == null, Is.True);

            Undo.PerformUndo();
            Assert.That(graph.Nodes[0].Module == module, Is.True);
            Assert.That(graph.Nodes[0].KnobValues[0].Value, Is.EqualTo(660f));
        }

        [Test]
        public void UnpackingSpacesUnpositionedCardsByTheirHeight()
        {
            using MadeObjects made = new();
            DspChainAsset chain = made.Track(DspChainAsset.Create(new(made.Track(DspFilterAsset.Create(new DspFilterOptions { FrequencyHz = 440f })))));
            DspGraphAsset inner = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[] { new DspGraphNode("Filter", chain) },
                        InputNode = "Filter",
                        OutputNode = "Filter",
                        ExposedKnobs = new[] { new DspExposedKnob("Cutoff", new("Filter", "0.frequencyHz"), 440f, 100f, 800f) },
                    }
                )
            );
            DspGraphAsset outer = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[] { DspGraphNode.ForModule("Nested", inner), new DspGraphNode("Out", null) },
                        Edges = new[] { new DspGraphEdge("Nested", "Out") },
                        InputNode = "Nested",
                        OutputNode = "Out",
                    }
                )
            );
            DspGraphAsset graph = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[] { DspGraphNode.ForModule("Voice", outer) },
                        InputNode = "Voice",
                        OutputNode = "Voice",
                    }
                )
            );
            DspGraphEdits edits = new(graph);

            Assert.That(edits.TryUnpack(0, Vector2.one, out string reason), Is.True, reason);
            Assert.That(graph.Nodes[0].EditorPosition, Is.EqualTo(Vector2.one));
            Assert.That(graph.Nodes[1].EditorPosition.y, Is.EqualTo(1f + DspGraphCanvas.CardHeight(graph.Nodes[0]) + DspGraphCanvas.VerticalSpacing));
        }

        [Test]
        public void RenamingAnEndpointUpdatesItsReferencesInOneUndo()
        {
            using MadeObjects made = new();
            DspGraphAsset graph = Graph(made);
            DspGraphEdits edits = new(graph);

            Assert.That(edits.TryRename(0, "Source", out string reason), Is.True, reason);
            Assert.That(graph.InputNode, Is.EqualTo("Source"));
            Assert.That(graph.Edges[0].From, Is.EqualTo("Source"));

            Undo.PerformUndo();
            Assert.That(graph.InputNode, Is.EqualTo("In"));
            Assert.That(graph.Edges[0].From, Is.EqualTo("In"));
        }

        [Test]
        public void WirePreviewChecksTheSelectedPortWithoutCommitting()
        {
            using MadeObjects made = new();
            DspClockAsset clock = made.Track(DspClockAsset.Create(DspClockOptions.Default));
            DspKickDrumAsset kick = made.Track(DspKickDrumAsset.Create(DspKickDrumOptions.Default));
            DspGraphAsset graph = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[] { DspGraphNode.ForSource("clock", clock), DspGraphNode.ForSource("kick", kick), new DspGraphNode("out", null) },
                        OutputNode = "out",
                    }
                )
            );
            DspGraphEdits edits = new(graph);
            int changes = 0;
            edits.Changed += () => ++changes;

            Assert.That(edits.CanConnect(0, 2, out string reason), Is.False);
            Assert.That(edits.TryConnect(0, 2, out string error), Is.False);
            Assert.That(reason, Is.Not.Empty.And.EqualTo(error));
            Assert.That(edits.CanConnect(1, 2, out reason), Is.True, reason);
            DspGraphEdge wire = DspGraphEdge.ForModulation("clock", new("kick", "trigger"));
            Assert.That(edits.CanConnect(wire, out reason), Is.True, reason);
            Assert.That(graph.EdgeCount, Is.Zero);
            Assert.That(changes, Is.Zero);

            Assert.That(edits.TryConnect(wire, out error), Is.True, error);
            Assert.That(edits.CanConnect(wire, out reason), Is.False);
            Assert.That(edits.TryConnect(wire, out error), Is.False);
            Assert.That(reason, Is.Not.Empty.And.EqualTo(error));
            Assert.That(changes, Is.EqualTo(1));
            Assert.That(graph.EdgeCount, Is.EqualTo(1));
        }

        [TestCase("seq", "kick", "trigger", "seq", TestName = "AWireFromASequencerWithABadPatternNamesTheStep")]
        [TestCase("clock", "seq", "trigger", "seq", TestName = "AWireToASequencerWithABadPatternNamesTheStep")]
        [TestCase("seq", "out", null, "seq", TestName = "AnAudioWireFromASequencerWithABadPatternNamesTheStep")]
        [TestCase("drums", "out", null, "drums/seq", TestName = "AWireFromAModuleWithABadPatternNamesThePathAndTheStep")]
        public void AWireThatNeedsASourceThatCannotPlayGivesTheReason(string from, string to, string parameterKey, string path)
        {
            using MadeObjects made = new();
            DspStepSequencerAsset sequencer = made.Track(DspStepSequencerAsset.Create(new DspStepSequencerOptions { Pattern = "1 0 O 0" }));
            DspGraphAsset drums = made.Track(DspGraphAsset.Create(new DspGraphOptions { Nodes = new[] { DspGraphNode.ForSource("seq", sequencer) }, OutputNode = "seq" }));
            DspGraphAsset graph = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[]
                        {
                            DspGraphNode.ForSource("clock", made.Track(DspClockAsset.Create(DspClockOptions.Default))),
                            DspGraphNode.ForSource("seq", sequencer),
                            DspGraphNode.ForSource("kick", made.Track(DspKickDrumAsset.Create(DspKickDrumOptions.Default))),
                            DspGraphNode.ForModule("drums", drums),
                            new DspGraphNode("out", null),
                        },
                        OutputNode = "out",
                    }
                )
            );
            DspGraphEdge wire = parameterKey == null ? new DspGraphEdge(from, to) : DspGraphEdge.ForModulation(from, new(to, parameterKey));

            Assert.That(new DspGraphEdits(graph).CanConnect(wire, out string reason), Is.False);
            Assert.That(reason, Is.EqualTo($"Source node \"{path}\" failed to create a source instance. Step 3 of 4, \"O\", is not a finite number."));
        }

        [Test]
        public void ARejectedCycleLeavesTheOriginalEdgeIntact()
        {
            using MadeObjects made = new();
            DspGraphAsset graph = Graph(made);
            DspGraphEdits edits = new(graph);

            Assert.That(edits.CanConnect(1, 0, out string previewReason), Is.False);
            Assert.That(previewReason, Does.Contain("cycle"));
            Assert.That(edits.TryConnect(1, 0, out string reason), Is.False);
            Assert.That(reason, Is.EqualTo(previewReason));
            Assert.That(graph.EdgeCount, Is.EqualTo(1));
        }

        [Test]
        public void InsertingAChainReplacesTheWireAndPreservesASignalPath()
        {
            using MadeObjects made = new();
            DspGraphAsset graph = Graph(made);
            DspGraphEdits edits = new(graph);

            Assert.That(edits.TryInsert(0, "Insert", null, Vector2.zero, out string reason), Is.True, reason);
            Assert.That(graph.FindProblems(), Is.Empty);
            Assert.That(graph.Edges[0].To, Is.EqualTo("Insert"));
            Assert.That(graph.Edges[1].From, Is.EqualTo("Insert"));
            Assert.That(graph.Nodes[2].HasEditorPosition, Is.True);

            Undo.PerformUndo();
            Assert.That(graph.NodeCount, Is.EqualTo(2));
            Assert.That(graph.EdgeCount, Is.EqualTo(1));
            Assert.That(graph.Edges[0].To, Is.EqualTo("Out"));

            Undo.PerformRedo();
            Assert.That(graph.Nodes[2].Name, Is.EqualTo("Insert"));
            Assert.That(graph.EdgeCount, Is.EqualTo(2));
        }

        [Test]
        public void ReconnectingAWireRestoresItsOriginalEndpointInOneUndo()
        {
            using MadeObjects made = new();
            DspGraphAsset graph = Graph(made);
            DspGraphEdits edits = new(graph);
            Assert.That(edits.TryAdd("Branch", null, Vector2.zero, out string addError), Is.True, addError);

            Assert.That(edits.TrySetEdge(0, 0, 2, out string edgeError), Is.True, edgeError);
            Assert.That(graph.Edges[0].To, Is.EqualTo("Branch"));

            Undo.PerformUndo();
            Assert.That(graph.NodeCount, Is.EqualTo(3));
            Assert.That(graph.Edges[0].To, Is.EqualTo("Out"));

            Undo.PerformRedo();
            Assert.That(graph.Edges[0].To, Is.EqualTo("Branch"));
        }

        [Test]
        public void AmbiguousEdgesMustBeRepairedBeforeADuplicateCanBeRenamed()
        {
            using MadeObjects made = new();
            DspGraphAsset graph = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[] { new DspGraphNode("In", null), new DspGraphNode("In", null), new DspGraphNode("Out", null) },
                        Edges = new[] { new DspGraphEdge("In", "Out") },
                        InputNode = "In",
                        OutputNode = "Out",
                    }
                )
            );
            DspGraphEdits edits = new(graph);

            Assert.That(edits.TryRename(1, "Branch", out _), Is.False);
            Assert.That(graph.Nodes[1].Name, Is.EqualTo("In"));
        }

        [Test]
        public void AddingANodeCannotSilentlyAdoptADanglingConnection()
        {
            using MadeObjects made = new();
            DspGraphAsset graph = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[] { new DspGraphNode("In", null) },
                        Edges = new[] { new DspGraphEdge("In", "Missing") },
                        InputNode = "In",
                        OutputNode = "In",
                    }
                )
            );
            DspGraphEdits edits = new(graph);

            Assert.That(edits.TryAdd("Missing", null, Vector2.zero, out _), Is.False);
            Assert.That(graph.NodeCount, Is.EqualTo(1));
            Assert.That(graph.Edges[0].To, Is.EqualTo("Missing"));
        }

        [Test]
        public void ClearingAmbiguousEndpointsAllowsExplicitRepair()
        {
            using MadeObjects made = new();
            DspGraphAsset graph = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[] { new DspGraphNode("Duplicate", null), new DspGraphNode("Duplicate", null) },
                        InputNode = "Duplicate",
                        OutputNode = "Duplicate",
                    }
                )
            );
            DspGraphEdits edits = new(graph);

            Assert.That(edits.TrySetEndpoint(true, -1, out _), Is.True);
            Assert.That(edits.TrySetEndpoint(false, -1, out _), Is.True);
            Assert.That(edits.TryRename(1, "Renamed", out _), Is.True);
            Assert.That(graph.InputNode, Is.Empty);
            Assert.That(graph.OutputNode, Is.Empty);
        }

        [Test]
        public void ALayoutChangeSurvivesReloadWithoutChangingTheSignal()
        {
            using MadeObjects made = new();
            DspGraphAsset graph = Graph(made);
            string path = AssetDatabase.GenerateUniqueAssetPath("Assets/DxAudioGraphLayoutTest.asset");
            AssetDatabase.CreateAsset(graph, path);
            try
            {
                Vector2 position = new(20f, 35f);
                DspGraphEdits edits = new(graph);
                Assert.That(graph.Nodes[0].HasEditorPosition, Is.False);
                Assert.That(edits.TryMove(new Dictionary<int, Vector2> { [0] = position }, out _), Is.True);
                AssetDatabase.SaveAssetIfDirty(graph);
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);

                DspGraphAsset loaded = AssetDatabase.LoadAssetAtPath<DspGraphAsset>(path);
                Assert.That(loaded.Nodes[0].HasEditorPosition, Is.True);
                Assert.That(loaded.Nodes[0].EditorPosition, Is.EqualTo(position));
                Assert.That(loaded.TryCreateGraph(out DspGraph dsp), Is.True);
                Assert.That(dsp.TryPrepare(48_000, 16, 1, 0, 1), Is.True);
                float[] signal = { 0.5f, -0.25f, 0f };
                dsp.Process(signal, 0, signal.Length, 1);
                Assert.That(signal, Is.EqualTo(new[] { 0.5f, -0.25f, 0f }));
            }
            finally
            {
                AssetDatabase.DeleteAsset(path);
            }
        }

        [Test]
        public void InsertingAfterAModulationWireKeepsTheAudioAndUndoIntact()
        {
            using MadeObjects made = new();
            DspGraphAsset rhythm = Rhythm(made);
            DspGraphEdits edits = new(rhythm);
            float[] expected = PlayRhythm(rhythm);

            Assert.That(edits.TryInsert(0, "Junction", null, Vector2.zero, out string reason), Is.True, reason);
            Assert.That(PlayRhythm(rhythm), Is.EqualTo(expected));
            DspGraphEdge wire = rhythm.Edges[4];
            Assert.That(wire.From, Is.EqualTo("Junction"));
            Assert.That(wire.To, Is.EqualTo("Out"));
            Assert.That(wire.IsModulation, Is.False);
            Assert.That(wire.ParameterKey, Is.Empty);
            Assert.That(wire.Attenuator, Is.EqualTo(1f));
            Assert.That(wire.Offset, Is.Zero);
            Assert.That(wire.TargetEffectIndex, Is.EqualTo(-1));

            Undo.PerformUndo();
            Assert.That(rhythm.EdgeCount, Is.EqualTo(4));
            Assert.That(PlayRhythm(rhythm), Is.EqualTo(expected));
            Undo.PerformRedo();
            Assert.That(PlayRhythm(rhythm), Is.EqualTo(expected));
        }

        [Test]
        public void OneClockCanControlTwoDifferentParametersOnTheSameKick()
        {
            using MadeObjects made = new();
            DspGraphAsset rhythm = Rhythm(made);
            DspGraphEdits edits = new(rhythm);
            float[] original = PlayRhythm(rhythm);
            float[] high = PlayRhythm(Rhythm(made, "High"));
            Assert.That(high, Is.Not.EqualTo(original));

            Assert.That(edits.TrySetEdge(3, 0, 2, out string reason), Is.True, reason);
            Assert.That(PlayRhythm(rhythm), Is.EqualTo(high));
            DspGraphEdge trigger = rhythm.Edges[3];
            Assert.That(trigger.IsModulation, Is.True);
            Assert.That(trigger.ParameterKey, Is.EqualTo("trigger"));
            Assert.That(trigger.Attenuator, Is.EqualTo(0.75f));
            Assert.That(trigger.Offset, Is.EqualTo(0.125f));
            Undo.PerformUndo();
            Assert.That(PlayRhythm(rhythm), Is.EqualTo(original));
            Undo.PerformRedo();
            Assert.That(PlayRhythm(rhythm), Is.EqualTo(high));
        }

        [Test]
        public void InvalidWiresLeaveTheGraphAndThePreviousUndoAlone()
        {
            using MadeObjects made = new();
            DspGraphAsset rhythm = Rhythm(made);
            DspGraphEdits edits = new(rhythm);
            float[] expected = PlayRhythm(rhythm);
            Assert.That(edits.TryRename(3, "Mix", out string renameError), Is.True, renameError);
            string original = EditorJsonUtility.ToJson(rhythm);
            int changes = 0;
            edits.Changed += () => ++changes;

            Assert.That(edits.TryInsert(3, "Node", null, Vector2.zero, out string reason), Is.False);
            Assert.That(reason, Does.Contain("modulation"));
            Assert.That(edits.TrySetEdge(0, 1, 2, out reason), Is.False);
            Assert.That(reason, Does.Contain("audio input"));
            Assert.That(edits.TrySetEdge(3, 1, 2, out reason), Is.False);
            Assert.That(reason, Does.Contain("trigger"));
            Assert.That(edits.TryConnect(0, 3, out reason), Is.False);
            Assert.That(reason, Does.Contain("control"));
            Assert.That(edits.TryAddConnected(0, "Node", null, Vector2.zero, out reason), Is.False);
            Assert.That(reason, Does.Contain("control"));
            Assert.That(edits.TrySetEdge(-2, 1, 3, out _), Is.False);
            Assert.That(edits.TryAddConnected(-1, "Node", null, Vector2.zero, out _), Is.False);
            Assert.That(changes, Is.Zero);
            Assert.That(EditorJsonUtility.ToJson(rhythm), Is.EqualTo(original));

            Undo.PerformUndo();
            Assert.That(rhythm.OutputNode, Is.EqualTo("Out"));
            Assert.That(PlayRhythm(rhythm), Is.EqualTo(expected));
        }

        [Test]
        public void SourceNodesRejectNullChainAndUnsavedEncapsulation()
        {
            using MadeObjects made = new();
            DspGraphAsset rhythm = Rhythm(made);
            DspGraphEdits edits = new(rhythm);
            string path = AssetDatabase.GenerateUniqueAssetPath("Assets/DxAudioUnsavedSourceModule.asset");
            try
            {
                Assert.That(edits.TrySetChain(0, null, out string chainError), Is.False);
                Assert.That(chainError, Does.Contain("junction or chain"));
                Assert.That(rhythm.Nodes[0].IsSource, Is.True);

                Assert.That(edits.TryEncapsulate(new[] { 1 }, path, Vector2.zero, out _, out string moduleError), Is.False);
                Assert.That(moduleError, Does.Contain("unsaved source"));
                Assert.That(AssetDatabase.LoadMainAssetAtPath(path) == null, Is.True);
            }
            finally
            {
                AssetDatabase.DeleteAsset(path);
            }
        }
    }
}
