namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System;
    using System.Collections.Generic;
    using NUnit.Framework;
    using UnityEditor;
    using UnityEngine;
    using UnityEngine.UIElements;
    using WallstopStudios.DxAudio.Editor;

    /// <summary>Keeps a graph asset honest: it builds what its nodes and edges say, and it keeps them in a file.</summary>
    /// <remarks>
    /// A graph asset is a recipe. These tests build one in code, read it back the way a domain reload leaves it, and
    /// prove the refusals that a cue would otherwise meet as a silent pass-through.
    /// </remarks>
    public sealed class DspGraphAssetTests
    {
        private static AudioClip Clip(MadeObjects made)
        {
            return made.Track(AudioClip.Create("test clip", 400, 1, 8_000, stream: false));
        }

        [Test]
        public void AGraphAssetBuildsANodePerAuthoredNodeAndAFreshChainForEach()
        {
            using MadeObjects made = new();
            DspChainAsset shared = made.Track(DspChainAsset.Create(new(made.Track(DspDistortionAsset.Create(DspDistortionOptions.Default)))));
            DspGraphAsset asset = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[] { new DspGraphNode("in", null), new DspGraphNode("left", shared), new DspGraphNode("right", shared), new DspGraphNode("out", null) },
                        Edges = new[] { new DspGraphEdge("in", "left"), new DspGraphEdge("in", "right"), new DspGraphEdge("left", "out"), new DspGraphEdge("right", "out") },
                        InputNode = "in",
                        OutputNode = "out",
                    }
                )
            );

            Assert.That(asset.TryCreateGraph(out DspGraph graph), Is.True);
            Assert.That(graph.NodeCount, Is.EqualTo(4));
            Assert.That(graph.EdgeCount, Is.EqualTo(4));
            Assert.That(asset.IndexOfNode("right"), Is.EqualTo(2));
            Assert.That(asset.IndexOfNode("gone"), Is.EqualTo(-1));
            Assert.That(
                graph.TryPrepare(48_000, 64, 1, asset.IndexOfNode(asset.InputNode), asset.IndexOfNode(asset.OutputNode)),
                Is.True,
                "two nodes may name one chain asset, because each node builds its own chain"
            );
        }

        [Test]
        public void BypassingANodeKeepsItsBranchAndTheAuthoredGraph()
        {
            const int Frames = 32;
            using MadeObjects made = new();
            DspChainAsset chain = made.Track(DspChainAsset.Create(new(made.Track(DspBitCrusherAsset.Create(new DspBitCrusherOptions { Bits = 1 })))));
            DspGraphNode left = new("left", chain);
            DspGraphAsset asset = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[] { new DspGraphNode("in", null), left, new DspGraphNode("right", chain), new DspGraphNode("out", null) },
                        Edges = new[] { new DspGraphEdge("in", "left"), new DspGraphEdge("in", "right"), new DspGraphEdge("left", "out"), new DspGraphEdge("right", "out") },
                        InputNode = "in",
                        OutputNode = "out",
                    }
                )
            );
            string serialized = EditorJsonUtility.ToJson(asset);
            int dirtyCount = EditorUtility.GetDirtyCount(asset);
            DspAuditionPanel panel = new(null, null);
            panel.SetTarget(asset);
            DspAuditionProcessor processor = new(1_000, Frames, 1);
            float[] block = new float[Frames];

            void Publish(DspGraph graph, int number)
            {
                Assert.That(graph.TryPrepare(1_000, Frames, 1, 0, 3), Is.True);
                processor.Publish(new DspAuditionProcessor.Revision(number, new[] { new DspAuditionProcessor.Path(Frames, 1, null, graph) }));
            }

            void Render()
            {
                Array.Fill(block, 0.25f);
                processor.Process(block, 1);
            }

            void CheckOutput(float expected, int activeRevision)
            {
                Render();
                Render();
                Assert.That(processor.ActiveRevision, Is.EqualTo(activeRevision));
                Assert.That(block, Is.All.EqualTo(expected));
            }

            void AssertRenderDoesNotAllocate(Action render)
            {
                for (int iteration = 0; iteration < 16; ++iteration)
                {
                    render();
                }

                AllocationCounter.AssertNoAllocations(render, 128, "A graph audition render");
            }

            Assert.That(panel.CreateGraphNodeBypassToggle(left).value, Is.False);
            Assert.That(panel.TryCreateAuditionGraph(asset, out DspGraph wet, out _, out _), Is.True);
            Publish(wet, 1);
            CheckOutput(2f, 1);
            AssertRenderDoesNotAllocate(Render);

            _ = panel.TrySetGraphNodeBypassed(left.Name, true);
            Assert.That(panel.CreateGraphNodeBypassToggle(left).value, Is.True);
            Assert.That(panel.TryCreateAuditionGraph(asset, out DspGraph bypassed, out _, out _), Is.True);
            Publish(bypassed, 2);
            CheckOutput(1.25f, 2);
            AssertRenderDoesNotAllocate(Render);

            Assert.That(asset.TryCreateGraph(out DspGraph authored), Is.True);
            Publish(authored, 3);
            CheckOutput(2f, 3);

            _ = panel.TrySetGraphNodeBypassed(left.Name, false);
            Assert.That(panel.TryCreateAuditionGraph(asset, out DspGraph restored, out _, out _), Is.True);
            Publish(restored, 4);
            CheckOutput(2f, 4);

            _ = panel.TrySetGraphNodeBypassed(left.Name, true);
            panel.SetTarget(null);
            panel.SetTarget(asset);
            Assert.That(panel.CreateGraphNodeBypassToggle(left).value, Is.False);
            Assert.That(EditorJsonUtility.ToJson(asset), Is.EqualTo(serialized));
            Assert.That(EditorUtility.GetDirtyCount(asset), Is.EqualTo(dirtyCount));
        }

        [Test]
        public void BypassFollowsTheNamedNodeUntilItIsDeleted()
        {
            using MadeObjects made = new();
            DspChainAsset chain = made.Track(DspChainAsset.Create(new()));
            DspGraphAsset asset = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[] { new DspGraphNode("first", chain), new DspGraphNode("branch", chain) },
                        InputNode = "first",
                        OutputNode = "branch",
                    }
                )
            );
            DspAuditionPanel panel = new(null, null);
            panel.SetTarget(asset);
            DspGraphEdits edits = new(asset);
            edits.Changed += panel.RefreshGraphAudition;
            _ = panel.TrySetGraphNodeBypassed("branch", true);

            Assert.That(edits.TryDelete(new[] { 0 }, Array.Empty<int>(), out string firstError), Is.True, firstError);
            Assert.That(panel.CreateGraphNodeBypassToggle(asset.Nodes[0]).value, Is.True);

            Assert.That(edits.TryDelete(new[] { 0 }, Array.Empty<int>(), out string branchError), Is.True, branchError);
            Assert.That(edits.TryAdd("branch", chain, Vector2.zero, out string addError), Is.True, addError);
            Assert.That(panel.CreateGraphNodeBypassToggle(asset.Nodes[0]).value, Is.False);
        }

        [TestCase(-80, false, "-80 dBFS")]
        [TestCase(-13, false, "-13 dBFS")]
        [TestCase(0, true, "0 dBFS  CLIP")]
        [TestCase(771, true, "771 dBFS  CLIP")]
        public void GraphMetersReusePeakTextAsLevelsChange(int decibels, bool clipped, string expected)
        {
            string caption = DspGraphNodeMeter.FormatDb(decibels, clipped);
            Assert.That(caption, Is.EqualTo(expected));
            Assert.That(DspGraphNodeMeter.FormatDb(decibels, clipped), Is.SameAs(caption));
        }

        [Test]
        public void SoloRevisesOnlyWetAuditionAndClearsWithTheTarget()
        {
            const int Frames = 32;
            using MadeObjects made = new();
            DspChainAsset chain = made.Track(DspChainAsset.Create(new(made.Track(DspBitCrusherAsset.Create(new DspBitCrusherOptions { Bits = 1 })))));
            DspGraphNode left = new("left", chain);
            DspGraphNode right = new("right", null);
            DspGraphAsset asset = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[] { new DspGraphNode("in", null), left, right, new DspGraphNode("out", null) },
                        Edges = new[] { new DspGraphEdge("in", "left"), new DspGraphEdge("in", "right"), new DspGraphEdge("left", "out"), new DspGraphEdge("right", "out") },
                        InputNode = "in",
                        OutputNode = "out",
                    }
                )
            );
            string serialized = EditorJsonUtility.ToJson(asset);
            int dirtyCount = EditorUtility.GetDirtyCount(asset);
            DspAuditionPanel panel = new(null, null);
            panel.SetTarget(asset);
            Button soloStatus = panel.Q<Button>("graph-solo-status");
            DspGraphEdits edits = new(asset);
            DspGraphCanvas canvas = new(asset, edits, panel, null, null, null, null);
            DspAuditionProcessor processor = new(1_000, Frames, 1);
            float[] block = new float[Frames];

            void Render()
            {
                Array.Fill(block, 0.25f);
                processor.Process(block, 1);
            }

            void CheckAudition(float expected, int revision)
            {
                DspGraphMeterTap meters = new(1_000);
                Assert.That(panel.TryCreateAuditionGraph(asset, out DspGraph graph, out int input, out int output, meters), Is.True);
                Assert.That(graph.TryPrepare(1_000, Frames, 1, input, output), Is.True);
                DspAuditionProcessor.Path path = new(Frames, 1, null, graph, graphMeters: meters);
                processor.Publish(new DspAuditionProcessor.Revision(revision, new[] { path }));
                Render();
                Render();
                Assert.That(processor.ActiveRevision, Is.EqualTo(revision));
                Assert.That(block, Is.All.EqualTo(expected));
                canvas.DisplayMeters(meters);
            }

            Assert.That(soloStatus.style.display.value, Is.EqualTo(DisplayStyle.None));
            CheckAudition(1.25f, 1);
            _ = panel.TrySetGraphNodeSolo(left.Name, true);
            Assert.That(panel.CreateGraphNodeSoloToggle(left).value, Is.True);
            Assert.That(soloStatus.style.display.value, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(soloStatus.text, Is.EqualTo("Solo: left"));
            CheckAudition(1f, 2);
            List<Label> edges = canvas.Query<Label>("DxAudioGraphEdgeMeter").ToList();
            Assert.That(edges[1].text, Is.EqualTo("Muted by Solo"));
            Assert.That(edges[2].text, Is.EqualTo("0 dBFS"));
            Assert.That(canvas.Query<DspGraphNodeMeter>().ToList()[1].Q<Label>().text, Is.EqualTo("0 dBFS  CLIP"));
            for (int index = 0; index < 16; ++index)
            {
                Render();
            }
            AllocationCounter.AssertNoAllocations(Render, 128, "A graph canvas render");

            _ = panel.TrySetGraphNodeBypassed(left.Name, true);
            CheckAudition(0.25f, 3);
            Assert.That(edges[2].text, Is.EqualTo("Bypassed"));
            _ = panel.TrySetGraphNodeBypassed(left.Name, false);
            _ = panel.TrySetGraphNodeSolo(right.Name, true);
            Assert.That(panel.CreateGraphNodeSoloToggle(left).value, Is.False);
            Assert.That(soloStatus.text, Is.EqualTo("Solo: right"));
            CheckAudition(0.25f, 4);

            Assert.That(asset.TryCreateGraph(out DspGraph authored), Is.True);
            Assert.That(authored.NodeCount, Is.EqualTo(4));
            Assert.That(authored.EdgeCount, Is.EqualTo(4));
            panel.SetTarget(null);
            panel.SetTarget(asset);
            Assert.That(panel.CreateGraphNodeSoloToggle(right).value, Is.False);
            Assert.That(soloStatus.style.display.value, Is.EqualTo(DisplayStyle.None));
            CheckAudition(1.25f, 5);
            Assert.That(EditorJsonUtility.ToJson(asset), Is.EqualTo(serialized));
            Assert.That(EditorUtility.GetDirtyCount(asset), Is.EqualTo(dirtyCount));

            canvas.DisplayMeters(null);
            Assert.That(canvas.Q<DspGraphNodeMeter>().style.display.value, Is.EqualTo(DisplayStyle.None));
            edits.Changed += panel.RefreshGraphAudition;
            _ = panel.TrySetGraphNodeSolo(right.Name, true);
            Assert.That(edits.TryDelete(new[] { 2 }, Array.Empty<int>(), out string deleteError), Is.True, deleteError);
            Assert.That(edits.TryAdd("right", null, Vector2.zero, out string addError), Is.True, addError);
            Assert.That(panel.CreateGraphNodeSoloToggle(asset.Nodes[3]).value, Is.False);
            Assert.That(soloStatus.style.display.value, Is.EqualTo(DisplayStyle.None));
        }

        [Test]
        public void AnEdgeToANameNoNodeHoldsIsRefused()
        {
            using MadeObjects made = new();
            DspGraphAsset asset = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[] { new DspGraphNode("in", null), new DspGraphNode("out", null) },
                        Edges = new[] { new DspGraphEdge("in", "sidechain") },
                        InputNode = "in",
                        OutputNode = "out",
                    }
                )
            );

            Assert.That(asset.TryCreateGraph(out DspGraph graph), Is.False);
            Assert.That(graph == null, Is.True);
            Assert.That(string.Join(" ", asset.FindProblems()), Does.Contain("sidechain"), "the finding names the edge a person has to fix");
        }

        [Test]
        public void TwoNodesMayNotShareAName()
        {
            using MadeObjects made = new();
            DspGraphAsset asset = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[] { new DspGraphNode("in", null), new DspGraphNode("in", null) },
                        Edges = new[] { new DspGraphEdge("in", "in") },
                        InputNode = "in",
                        OutputNode = "in",
                    }
                )
            );

            Assert.That(asset.TryCreateGraph(out DspGraph graph), Is.False);
            Assert.That(graph == null, Is.True);
            Assert.That(string.Join(" ", asset.FindProblems()), Does.Contain("More than one node"));
        }

        [Test]
        public void ANodeOffThePathIsReportedAndRefused()
        {
            using MadeObjects made = new();
            DspGraphAsset asset = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[] { new DspGraphNode("in", null), new DspGraphNode("out", null), new DspGraphNode("orphan", null) },
                        Edges = new[] { new DspGraphEdge("in", "out") },
                        InputNode = "in",
                        OutputNode = "out",
                    }
                )
            );

            Assert.That(asset.TryCreateGraph(out DspGraph graph), Is.True, "the shape builds; the prepare step is what refuses an orphan");
            Assert.That(graph.TryPrepare(48_000, 64, 1, 0, 1), Is.False);
            Assert.That(string.Join(" ", asset.FindProblems()), Does.Contain("orphan"), "the finding names the node that would never run");
        }

        [Test]
        public void AGraphOverTheNodeLimitIsReported()
        {
            using MadeObjects made = new();
            DspGraphNode[] nodes = new DspGraphNode[DspGraph.MaximumNodes + 1];
            for (int index = 0, nodesLength = nodes.Length; index < nodesLength; ++index)
            {
                nodes[index] = new DspGraphNode($"n{index}", null);
            }

            DspGraphAsset asset = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = nodes,
                        InputNode = "n0",
                        OutputNode = $"n{DspGraph.MaximumNodes}",
                    }
                )
            );

            Assert.That(string.Join(" ", asset.FindProblems()), Does.Contain("at most"));
            Assert.That(asset.TryCreateGraph(out DspGraph graph), Is.False, "a graph over the node limit cannot build");
            Assert.That(graph == null, Is.True);
        }

        [Test]
        public void AGraphOverTheMemoryBudgetIsReported()
        {
            using MadeObjects made = new();
            /*
                Six branches of unequal length: every edge into the output waits for the longest one, so their lines
                together ask for more than the 2 MiB a prepared graph may reserve.
            */
            int[] stages = { 16, 12, 8, 4, 2, 1 };
            DspGraphNode[] nodes = new DspGraphNode[stages.Length + 2];
            DspGraphEdge[] edges = new DspGraphEdge[stages.Length * 2];
            nodes[0] = new DspGraphNode("in", null);
            for (int branch = 0, stagesLength = stages.Length; branch < stagesLength; ++branch)
            {
                DspEffectAsset[] effects = new DspEffectAsset[stages[branch]];
                for (int index = 0, effectsLength = effects.Length; index < effectsLength; ++index)
                {
                    effects[index] = made.Track(DspPitchShifterAsset.Create(new DspPitchShifterOptions { WindowSeconds = 0.2f }));
                }

                string name = $"branch{branch}";
                nodes[branch + 1] = new DspGraphNode(name, made.Track(DspChainAsset.Create(new(effects))));
                edges[branch * 2] = new DspGraphEdge("in", name);
                edges[(branch * 2) + 1] = new DspGraphEdge(name, "out");
            }

            nodes[stages.Length + 1] = new DspGraphNode("out", null);
            DspGraphAsset asset = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = nodes,
                        Edges = edges,
                        InputNode = "in",
                        OutputNode = "out",
                    }
                )
            );

            Assert.That(string.Join(" ", asset.FindProblems()), Does.Contain("2 MiB"), "a graph no device layout this size can run is not ready");
        }

        [Test]
        public void AReadyGraphHasNoProblems()
        {
            using MadeObjects made = new();
            DspGraphAsset asset = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[] { new DspGraphNode("in", null), new DspGraphNode("out", null) },
                        Edges = new[] { new DspGraphEdge("in", "out") },
                        InputNode = "in",
                        OutputNode = "out",
                    }
                )
            );

            Assert.That(asset.FindProblems(), Is.Empty);
        }

        [Test]
        public void AGraphAssetKeepsItsNodesEdgesAndChainReferencesInTheFile()
        {
            using MadeObjects made = new();
            string folder = AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder("Assets", "DxAudioGraphTest"));
            try
            {
                DspChainAsset branch = made.Track(ScriptableObject.CreateInstance<DspChainAsset>());
                string branchPath = folder + "/Branch.asset";
                AssetDatabase.CreateAsset(branch, branchPath);
                DspGraphAsset authored = DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[] { new DspGraphNode("in", null), new DspGraphNode("out", branch) },
                        Edges = new[] { new DspGraphEdge("in", "out") },
                        InputNode = "in",
                        OutputNode = "out",
                    }
                );
                string path = folder + "/Authored.asset";
                AssetDatabase.CreateAsset(authored, path);
                AssetDatabase.SaveAssets();
                // Dropping the object and reading the file back is what a domain reload does to an authored asset.
                Resources.UnloadAsset(branch);
                Resources.UnloadAsset(authored);

                DspGraphAsset loaded = AssetDatabase.LoadAssetAtPath<DspGraphAsset>(path);
                Assert.That(loaded != null);
                Assert.That(loaded, Is.Not.SameAs(authored), "the file, not the object still in memory, is what a reload reads");
                Assert.That(loaded.NodeCount, Is.EqualTo(2));
                Assert.That(loaded.EdgeCount, Is.EqualTo(1));
                Assert.That(loaded.InputNode, Is.EqualTo("in"));
                Assert.That(loaded.OutputNode, Is.EqualTo("out"));
                Assert.That(loaded.Nodes[1].Chain != null, Is.True, "a node's chain reference survives the file");
                Assert.That(loaded.Nodes[1].Chain == AssetDatabase.LoadAssetAtPath<DspChainAsset>(branchPath));
                Assert.That(loaded.TryCreateGraph(out DspGraph graph), Is.True);
                Assert.That(graph.TryPrepare(48_000, 64, 1, loaded.IndexOfNode("in"), loaded.IndexOfNode("out")), Is.True);
            }
            finally
            {
                AssetDatabase.DeleteAsset(folder);
            }
        }

        [Test]
        public void TwoTracksWithDifferentChainsOrGraphsAreNotTheSameSound()
        {
            using MadeObjects made = new();
            AudioClip clip = Clip(made);
            DspChainAsset firstChain = made.Track(DspChainAsset.Create(new(made.Track(DspDistortionAsset.Create(new DspDistortionOptions { Drive = 4f })))));
            DspChainAsset secondChain = made.Track(DspChainAsset.Create(new(made.Track(DspDistortionAsset.Create(new DspDistortionOptions { Drive = 12f })))));
            DspGraphAsset firstGraph = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[] { new DspGraphNode("in", null), new DspGraphNode("out", null) },
                        Edges = new[] { new DspGraphEdge("in", "out") },
                        InputNode = "in",
                        OutputNode = "out",
                    }
                )
            );
            DspGraphAsset secondGraph = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[] { new DspGraphNode("in", null), new DspGraphNode("out", null) },
                        Edges = new[] { new DspGraphEdge("in", "out") },
                        InputNode = "in",
                        OutputNode = "out",
                    }
                )
            );
            MusicTrack bare = made.Track(MusicTrack.Create(new MusicTrackOptions(clip) { Context = "town" }));
            MusicTrack sameGraph = made.Track(MusicTrack.Create(new MusicTrackOptions(clip) { Graph = firstGraph, Context = "shop" }));
            MusicTrack alsoSameGraph = made.Track(MusicTrack.Create(new MusicTrackOptions(clip) { Graph = firstGraph, Context = "cave" }));
            MusicTrack otherGraph = made.Track(MusicTrack.Create(new MusicTrackOptions(clip) { Graph = secondGraph, Context = "den" }));
            MusicTrack firstChained = made.Track(MusicTrack.Create(new MusicTrackOptions(clip) { Context = "a", Chain = firstChain }));
            MusicTrack secondChained = made.Track(MusicTrack.Create(new MusicTrackOptions(clip) { Context = "b", Chain = secondChain }));

            Assert.That(MusicTrack.SameMusic(sameGraph, alsoSameGraph), Is.True, "two tracks with one graph keep it playing");
            Assert.That(MusicTrack.SameMusic(bare, sameGraph), Is.False, "a graph where the other track has none is heard differently");
            Assert.That(MusicTrack.SameMusic(sameGraph, otherGraph), Is.False, "a different graph is heard differently");
            Assert.That(MusicTrack.SameMusic(firstChained, secondChained), Is.False, "a different chain is heard differently");
        }

        [TestCase(false)]
        [TestCase(true)]
        public void AnAuditionShowsTheModuleReturnAndItsOwnWires(bool solo)
        {
            using MadeObjects made = new();
            DspChainAsset chain = made.Track(DspChainAsset.Create(new(made.Track(DspBitCrusherAsset.Create(new DspBitCrusherOptions { Bits = 1 })))));
            DspGraphAsset module = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[] { new DspGraphNode("send", null), new DspGraphNode("crush", chain) },
                        Edges = new[] { new DspGraphEdge("send", "crush") },
                        InputNode = "send",
                        OutputNode = "crush",
                    }
                )
            );
            DspGraphAsset asset = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[] { new DspGraphNode("in", null), DspGraphNode.ForModule("rack", module), new DspGraphNode("dry", null), new DspGraphNode("out", null) },
                        Edges = new[] { new DspGraphEdge("rack", "out"), new DspGraphEdge("in", "rack"), new DspGraphEdge("dry", "out"), new DspGraphEdge("in", "dry") },
                        InputNode = "in",
                        OutputNode = "out",
                    }
                )
            );
            string saved = EditorJsonUtility.ToJson(asset);
            int dirty = EditorUtility.GetDirtyCount(asset);
            DspAuditionPanel panel = new(null, null);
            panel.SetTarget(asset);
            if (solo)
            {
                Assert.That(panel.TrySetGraphNodeSolo("dry", true), Is.True);
            }

            DspGraphSpectrumTap spectrum = new(48_000, 8);
            DspGraphMeterTap meters = new(48_000, spectrum);
            Assert.That(panel.TryCreateAuditionGraph(asset, out DspGraph graph, out int input, out int output, meters), Is.True);
            Assert.That(graph.TryPrepare(48_000, 8, 2, input, output), Is.True);
            float[] block = new float[16];
            float[] before = new float[16];
            float[] after = new float[16];
            spectrum.Select(1);
            void Render()
            {
                Array.Fill(block, 0.25f);
                graph.Process(block, 0, block.Length, 2, meters);
                _ = spectrum.TryRead(before, after);
            }
            for (int pass = 0; pass < 16; ++pass)
            {
                Render();
            }
            AllocationCounter.AssertNoAllocations(Render, 128, "Audition a module with live meters");
            Assert.That(block, Is.All.EqualTo(solo ? 0.25f : 1.25f));
            Assert.That(meters.ReadNode(1).Active, Is.EqualTo(!solo));
            Assert.That(meters.ReadNode(1).Left, Is.EqualTo(solo ? 0f : 1f));
            Assert.That(meters.ReadNode(2).Right, Is.EqualTo(0.25f));
            Assert.That(meters.ReadNode(3).Left, Is.EqualTo(block[0]));
            Assert.That(meters.ReadEdge(0).Left, Is.EqualTo(solo ? 0f : 1f));
            Assert.That(meters.ReadEdge(2).Left, Is.EqualTo(0.25f));
            Assert.That(before, Is.All.EqualTo(solo ? 0f : 0.25f));
            Assert.That(after, Is.All.EqualTo(solo ? 0f : 1f));
            Assert.That(EditorJsonUtility.ToJson(asset), Is.EqualTo(saved));
            Assert.That(EditorUtility.GetDirtyCount(asset), Is.EqualTo(dirty));
        }

        [Test]
        public void ModuleAssetRendersBitIdenticallyToPastedAssetThroughClipSink()
        {
            using MadeObjects made = new();
            DspPolyBlepOscillatorAsset osc = made.Track(DspPolyBlepOscillatorAsset.Create(new DspPolyBlepOscillatorOptions { FrequencyHz = 220f }));
            DspFilterAsset filter = made.Track(DspFilterAsset.Create(new DspFilterOptions { FrequencyHz = 1_400f }));
            DspChainAsset filterChain = made.Track(DspChainAsset.Create(new(filter)));

            DspGraphAsset voiceModule = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[] { DspGraphNode.ForSource("osc", osc), new DspGraphNode("filter", filterChain) },
                        Edges = new[] { new DspGraphEdge("osc", "filter") },
                        OutputNode = "filter",
                        ExposedKnobs = new[] { new DspExposedKnob("pitch", new("osc", "frequencyHz"), 220f, 40f, 4_000f) },
                    }
                )
            );
            voiceModule.name = "VoiceModule";

            DspGraphAsset rootWithModule = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[] { DspGraphNode.ForModule("lead", voiceModule), new DspGraphNode("out", null) },
                        Edges = new[] { new DspGraphEdge("lead", "out") },
                        OutputNode = "out",
                    }
                )
            );

            DspGraphAsset pasted = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[] { DspGraphNode.ForSource("lead/osc", osc), new DspGraphNode("lead/filter", filterChain), new DspGraphNode("out", null) },
                        Edges = new[] { new DspGraphEdge("lead/osc", "lead/filter"), new DspGraphEdge("lead/filter", "out") },
                        OutputNode = "out",
                    }
                )
            );

            Assert.That(rootWithModule.HasSourceNodes, Is.True);
            Assert.That(rootWithModule.FindProblems(), Is.Empty);

            SfxRenderRecipe moduleRecipe = new(new(rootWithModule) { Seed = 42UL, LengthSeconds = 0.05f });
            SfxRenderRecipe pastedRecipe = new(new(pasted) { Seed = 42UL, LengthSeconds = 0.05f });

            Assert.That(DspClipSink.TryRenderPcm(moduleRecipe, out float[] modulePcm, out _, out _, out _, out string moduleError), Is.True, moduleError);
            Assert.That(DspClipSink.TryRenderPcm(pastedRecipe, out float[] pastedPcm, out _, out _, out _, out string pastedError), Is.True, pastedError);
            Assert.That(modulePcm, Is.EqualTo(pastedPcm));
        }

        [Test]
        public void ModuleAssetKnobOverrideChangesOnlyTargetedInstance()
        {
            using MadeObjects made = new();
            DspPolyBlepOscillatorAsset osc = made.Track(DspPolyBlepOscillatorAsset.Create(new DspPolyBlepOscillatorOptions { FrequencyHz = 220f }));
            DspGraphAsset voice = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[] { DspGraphNode.ForSource("osc", osc) },
                        OutputNode = "osc",
                        ExposedKnobs = new[] { new DspExposedKnob("pitch", new("osc", "frequencyHz"), 220f, 40f, 4_000f) },
                    }
                )
            );

            DspGraphAsset root = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[]
                        {
                            DspGraphNode.ForModule("a", voice, new[] { new DspKnobValue("pitch", 440f) }),
                            DspGraphNode.ForModule("b", voice),
                            new DspGraphNode("mix", null),
                        },
                        Edges = new[] { new DspGraphEdge("a", "mix"), new DspGraphEdge("b", "mix") },
                        OutputNode = "mix",
                    }
                )
            );

            Assert.That(root.FindProblems(), Is.Empty);
            Assert.That(root.TryCreateGraph(out DspGraph graph, out DspModuleFlattenResult flatten), Is.True);
            Assert.That(flatten.TryResolvePath("a/osc", out int aIndex), Is.True);
            Assert.That(flatten.TryResolvePath("b/osc", out int bIndex), Is.True);
            Assert.That(graph.TryGetSource(aIndex, out DspSource aSource), Is.True);
            Assert.That(graph.TryGetSource(bIndex, out DspSource bSource), Is.True);
            Assert.That(aSource.TryGetParameter("frequencyHz", out float aFreq), Is.True);
            Assert.That(bSource.TryGetParameter("frequencyHz", out float bFreq), Is.True);
            Assert.That(aFreq, Is.EqualTo(440f).Within(1e-4f));
            Assert.That(bFreq, Is.EqualTo(220f).Within(1e-4f));
        }

        [Test]
        public void ModuleAssetCycleIsRefusedAndNamesChain()
        {
            using MadeObjects made = new();
            DspGraphAsset self = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[] { new DspGraphNode("in", null), new DspGraphNode("sub", null) },
                        Edges = new[] { new DspGraphEdge("in", "sub") },
                        InputNode = "in",
                        OutputNode = "sub",
                    }
                )
            );
            self.name = "SelfCycleGraph";

            SerializedObject serialized = new(self);
            SerializedProperty nodesProperty = serialized.FindProperty("_nodes");
            SerializedProperty subModule = nodesProperty.GetArrayElementAtIndex(1).FindPropertyRelative("_module");
            subModule.objectReferenceValue = self;
            serialized.ApplyModifiedPropertiesWithoutUndo();

            IReadOnlyList<string> problems = self.FindProblems();
            Assert.That(problems.Count, Is.GreaterThan(0));
            Assert.That(problems[0], Does.Contain("SelfCycleGraph"));
            Assert.That(self.TryCreateGraph(out DspGraph graph), Is.False);
            Assert.That(graph == null, Is.True);
        }

        [Test]
        public void WarmClipCacheVersionChangesWhenReferencedModuleSourceChanges()
        {
            using MadeObjects made = new();
            DspPolyBlepOscillatorAsset osc = made.Track(DspPolyBlepOscillatorAsset.Create(new DspPolyBlepOscillatorOptions { FrequencyHz = 220f }));
            DspGraphAsset voice = made.Track(DspGraphAsset.Create(new DspGraphOptions { Nodes = new[] { DspGraphNode.ForSource("osc", osc) }, OutputNode = "osc" }));
            DspGraphAsset root = made.Track(DspGraphAsset.Create(new DspGraphOptions { Nodes = new[] { DspGraphNode.ForModule("lead", voice) }, OutputNode = "lead" }));

            int before = DspWarmClipCache.ComputeGraphContentVersion(root);
            EditorUtility.SetDirty(osc);
            int after = DspWarmClipCache.ComputeGraphContentVersion(root);

            Assert.That(after, Is.Not.EqualTo(before));
        }
    }
}
