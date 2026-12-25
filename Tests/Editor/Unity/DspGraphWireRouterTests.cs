namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System.Collections.Generic;
    using NUnit.Framework;
    using UnityEditor;
    using UnityEngine;
    using UnityEngine.UIElements;
    using WallstopStudios.DxAudio.Editor;

    public sealed class DspGraphWireRouterTests
    {
        private static DspGraphNode Node(string name, float x, float y = 0f)
        {
            return new DspGraphNode(name, null).CopyAt(name, new Vector2(x, y), true);
        }

        // Clip against the interior on each axis independently of the router's projection test.
        private static bool Crosses(Rect card, Vector2 start, Vector2 end)
        {
            float enter = 0f;
            float exit = 1f;
            for (int axis = 0; axis < 2; ++axis)
            {
                float low = card.min[axis] + 0.001f;
                float high = card.max[axis] - 0.001f;
                float delta = end[axis] - start[axis];
                if (delta == 0f)
                {
                    if (start[axis] <= low || high <= start[axis])
                    {
                        return false;
                    }
                    continue;
                }

                float a = (low - start[axis]) / delta;
                float b = (high - start[axis]) / delta;
                enter = Mathf.Max(enter, Mathf.Min(a, b));
                exit = Mathf.Min(exit, Mathf.Max(a, b));
            }

            return enter < exit;
        }

        private static void AssertClear(List<Vector2> path, Vector2 start, Vector2 end, Rect[] cards)
        {
            Assert.That(path[0], Is.EqualTo(start));
            Assert.That(path[path.Count - 1], Is.EqualTo(end));
            for (int index = 1; index < path.Count; ++index)
            {
                foreach (Rect card in cards)
                {
                    if (Crosses(card, path[index - 1], path[index]))
                    {
                        Assert.Fail($"The wire from {start} to {end} crosses {card} at segment {index}.");
                    }
                }
            }

            Vector2 meter = DspGraphWireRouter.Midpoint(path);
            Assert.That(DspGraphWireRouter.DistanceSquared(path, meter), Is.LessThan(0.001f));
        }

        private static Vector2[] SpacedPositions(Vector2[] saved, float[] heights)
        {
            Vector2[] positions = (Vector2[])saved.Clone();
            DspGraphCanvas.SpacePositions(positions, heights, new int[positions.Length]);
            return positions;
        }

        private static void AssertManualLayout(Vector2[] positions, float[] heights, float zoom, bool checkSpacing)
        {
            int nodes = positions.Length;
            List<Rect> lanes = new();
            List<(Vector2 Port, Vector2 Direction)> exits = new();
            void CheckExit(Vector2 port, Vector2 bend)
            {
                Vector2 direction = bend - port;
                if (11f * DspGraphCanvas.PortScale(zoom) < direction.magnitude)
                {
                    direction.Normalize();
                    foreach ((Vector2 other, Vector2 previous) in exits)
                    {
                        if (other == port)
                        {
                            Assert.That((direction - previous).sqrMagnitude, Is.GreaterThan(0.000001f), "Two wires leave the port along the same line.");
                        }
                    }

                    exits.Add((port, direction));
                }
            }
            Rect[] cards = new Rect[nodes];
            for (int index = 0; index < nodes; ++index)
            {
                cards[index] = new Rect(positions[index] * zoom, new Vector2(170f, DspGraphCanvas.DisplayHeight(heights[index], zoom)) * zoom);
            }

            const int Edges = 32;
            DspGraphWireRouter router = new(nodes, Edges);
            List<Vector2> path = new(router.PathCapacity);
            router.Layout(cards, zoom);
            Assert.That(router.StrokeWidth, Is.EqualTo(Mathf.Clamp(4f * zoom, 1f, 2f)));
            Assert.That(router.SelectedWidth, Is.EqualTo(router.StrokeWidth * 2f));
            int edge = 0;
            for (int span = 1; edge < Edges; ++span)
            {
                for (int from = 0; from + span < nodes && edge < Edges; ++from, ++edge)
                {
                    Vector2 start = DspGraphCanvas.PortPosition(cards[from], true, zoom);
                    Vector2 end = DspGraphCanvas.PortPosition(cards[from + span], false, zoom);
                    router.Route(start, end, path);
                    AssertClear(path, start, end, cards);
                    if (checkSpacing)
                    {
                        CheckExit(start, path[1]);
                        CheckExit(end, path[path.Count - 2]);
                        for (int point = 1, length = path.Count; point < length; ++point)
                        {
                            Vector2 a = path[point - 1];
                            Vector2 b = path[point];
                            if (Mathf.Abs(a.y - b.y) < 0.001f && 2f <= Mathf.Abs(b.x - a.x))
                            {
                                // Leave a pixel between normal strokes, even at a fractional pan.
                                float highlighted = (router.StrokeWidth + router.SelectedWidth) * 0.5f;
                                float width = Mathf.Max(router.StrokeWidth + 1f, highlighted + 0.1f);
                                Rect stroke = new(Mathf.Min(a.x, b.x), a.y - width * 0.5f, Mathf.Abs(b.x - a.x), width);
                                foreach (Rect earlier in lanes)
                                {
                                    Assert.That(stroke.Overlaps(earlier), Is.False, "Two horizontal wires leave no visible gap.");
                                }

                                lanes.Add(stroke);
                            }
                        }
                    }

                    if (span == 1 && from % 4 != 3)
                    {
                        Assert.That(path, Has.Count.EqualTo(2));
                        float hitDiameter = 22f * DspGraphCanvas.PortScale(zoom);
                        Assert.That(start.x + hitDiameter, Is.LessThan(end.x), "Leave room to select the wire between the ports.");
                    }

                    foreach (Vector2 point in path)
                    {
                        Assert.That(point.x, Is.InRange(Mathf.Min(start.x, end.x) - 28f * zoom, Mathf.Max(start.x, end.x) + 28f * zoom));
                    }
                }
            }
        }

        [TestCase(1)]
        [TestCase(2)]
        [TestCase(3)]
        [TestCase(4)]
        [TestCase(5)]
        [TestCase(11)]
        public void EachInputAndOutputSpreadsItsWiresEvenlyAcrossTheThemeColors(int count)
        {
            // Shuffle the connections to catch greedy choices that leave a port with a repeated color.
            System.Random random = new(373);
            DspGraphCanvas.Wire[] wires = new DspGraphCanvas.Wire[count * count + 2];
            wires[0] = new DspGraphCanvas.Wire { FromNode = -1, ToNode = count };
            wires[1] = new DspGraphCanvas.Wire { FromNode = 0, ToNode = -1 };
            for (int index = 0; index < count * count; ++index)
            {
                int slot = 2 + random.Next(index + 1);
                wires[index + 2] = wires[slot];
                wires[slot] = new DspGraphCanvas.Wire { FromNode = index / count, ToNode = count + index % count };
            }

            DspGraphCanvas.AssignWireColors(wires, 2 * count);
            int[,] uses = new int[2 * count, 4];
            for (int index = 2, length = wires.Length; index < length; ++index)
            {
                DspGraphCanvas.Wire wire = wires[index];
                ++uses[wire.FromNode, wire.ColorIndex];
                ++uses[wire.ToNode, wire.ColorIndex];
            }

            foreach (int value in uses)
            {
                Assert.That(value, Is.InRange(count / 4, (count + 3) / 4));
            }
        }

        [Test]
        public void SpacingKeepsAlignedRowsAndLeavesWideGapsAlone()
        {
            Vector2[] original = { new(280f, 124f), new(0f, 0f), new(0f, 124f), new(280f, 0f), new(0f, 600f) };
            float[] heights = { 68f, 68f, 68f, 116f, 68f };
            Vector2[] spaced = SpacedPositions(original, heights);
            Assert.That(spaced[0].y, Is.EqualTo(116f + DspGraphCanvas.VerticalSpacing));
            Assert.That(spaced[2].y, Is.EqualTo(spaced[0].y));
            Assert.That(spaced[4], Is.EqualTo(original[4]));
            Assert.That(original[0].y, Is.EqualTo(124f));
            Assert.That(SpacedPositions(spaced, heights), Is.EqualTo(spaced));
        }

        [Test]
        public void TheCanvasSpacesTheCurrentRowsAndArrangesBySignalOrderAsSeparateUndoSteps()
        {
            using MadeObjects made = new();
            DspGraphNode[] nodes = { Node("A", -20f), Node("B", -20f), Node("C", -20f, 76f), Node("D", 242f, 76f) };
            DspGraphEdge[] edges = { new("A", "B"), new("A", "C"), new("B", "D"), new("C", "D") };
            DspGraphAsset asset = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = nodes,
                        Edges = edges,
                        InputNode = "A",
                        OutputNode = "D",
                    }
                )
            );
            DspGraphEdits edits = new(asset);
            DspGraphCanvas canvas = new(asset, edits, new DspAuditionPanel(null, null), _ => { }, null, error => Assert.Fail(error), null);
            edits.Changed += canvas.Refresh;
            Assert.That(asset.Nodes[1].EditorPosition, Is.EqualTo(new Vector2(-20f, 0f)));

            canvas.SpaceNodes();
            Vector2 b = asset.Nodes[1].EditorPosition;
            Vector2 c = asset.Nodes[2].EditorPosition;
            Assert.That(b.x, Is.GreaterThan(150f));
            Assert.That(b.y, Is.Zero);
            Assert.That(c, Is.EqualTo(new Vector2(-20f, 68f + DspGraphCanvas.VerticalSpacing)));
            Assert.That(asset.Nodes[3].EditorPosition, Is.EqualTo(new Vector2(242f, c.y)));

            canvas.SpaceNodes();
            canvas.Arrange();
            Assert.That(asset.Nodes[0].EditorPosition.x, Is.LessThan(asset.Nodes[1].EditorPosition.x));
            Assert.That(asset.Nodes[1].EditorPosition.x, Is.EqualTo(asset.Nodes[2].EditorPosition.x));
            Assert.That(asset.Nodes[2].EditorPosition.x, Is.LessThan(asset.Nodes[3].EditorPosition.x));
            Assert.That(asset.Nodes[2].EditorPosition.y, Is.EqualTo(c.y));
            Undo.PerformUndo();
            Assert.That(asset.Nodes[1].EditorPosition, Is.EqualTo(b));
            Assert.That(asset.Nodes[2].EditorPosition, Is.EqualTo(c));
            Undo.PerformUndo();
            Assert.That(asset.Nodes[1].EditorPosition, Is.EqualTo(new Vector2(-20f, 0f)));
            Assert.That(asset.Nodes[2].EditorPosition, Is.EqualTo(new Vector2(-20f, 76f)));
        }

        [TestCase(0.12f, TestName = "Manual graph at minimum zoom")]
        [TestCase(0.122f, TestName = "Equal detours at fractional zoom")]
        [TestCase(0.16f, TestName = "Manual graph before the old lanes reach one pixel")]
        [TestCase(0.25f, TestName = "Manual graph with hidden titles")]
        [TestCase(0.27f, TestName = "Manual graph when titles appear")]
        [TestCase(0.58f, TestName = "Manual graph at the meter threshold")]
        [TestCase(0.75f, TestName = "Manual graph at the module control threshold")]
        [TestCase(1f, TestName = "Manual graph at actual size")]
        [TestCase(1.15f, TestName = "Manual graph as captured")]
        [TestCase(1.8f, TestName = "Manual graph at maximum zoom")]
        public void AllWiresInTheManualClearTheCardsAndTheirControls(float zoom)
        {
            // Same layout and edge order as GraphCanvasCapture, including the eight taller modules.
            Vector2[] positions = new Vector2[16];
            float[] heights = new float[positions.Length];
            for (int index = 0, count = positions.Length; index < count; ++index)
            {
                heights[index] = 1 <= index && index <= 8 ? 116f : 68f;
                positions[index] = new Vector2(index % 4 * 262f, index / 4 * 124f);
            }

            AssertManualLayout(positions, heights, zoom, checkSpacing: false);
            Vector2[] spaced = SpacedPositions(positions, heights);
            AssertManualLayout(spaced, heights, zoom, checkSpacing: true);

            // Return wires used to share their sloping ends when the row pitch exceeded the card width.
            for (int index = 0, count = spaced.Length; index < count; ++index)
            {
                spaced[index].y += index / 4 * 12f;
            }
            AssertManualLayout(spaced, heights, zoom, checkSpacing: true);
        }

        [Test]
        public void DraggingDoesNotReserveLanesAndMovingTheObstacleRestoresTheDirectWire()
        {
            Rect[] cards = { new(0f, 0f, 170f, 116f) };
            DspGraphWireRouter router = new(1, 2);
            List<Vector2> path = new(router.PathCapacity);
            Vector2 start = new(-80f, 34f);
            Vector2 end = new(250f, 34f);
            router.Layout(cards, 1f);
            router.Route(start, end, path, preview: true);
            AssertClear(path, start, end, cards);
            Vector2[] preview = path.ToArray();
            router.Route(start, end, path);
            Assert.That(path, Is.EqualTo(preview));
            router.Route(start, end, path);
            AssertClear(path, start, end, cards);
            Assert.That(path, Is.Not.EqualTo(preview));

            cards[0].y = 100f;
            router.Layout(cards, 1f);
            router.Route(start, end, path);
            Assert.That(path, Is.EqualTo(new[] { start, end }));
        }

        [TestCase(0.12f)]
        [TestCase(0.25f)]
        [TestCase(1f)]
        public void HighlightingTheWireClearsTheEdgeOfTheCard(float zoom)
        {
            Rect card = new(0f, 0f, 170f * zoom, 68f * zoom);
            DspGraphWireRouter router = new(1, 1);
            List<Vector2> path = new(router.PathCapacity);
            router.Layout(new[] { card }, zoom);
            float radius = router.SelectedWidth * 0.5f;
            Vector2 start = new(-40f * zoom, -0.8f * radius);
            Vector2 end = new(card.xMax + 40f * zoom, start.y);
            router.Route(start, end, path);

            Rect padded = Rect.MinMaxRect(-radius, -radius, card.xMax + radius, card.yMax + radius);
            AssertClear(path, start, end, new[] { padded });
        }

        [TestCase(0.12f)]
        [TestCase(0.25f)]
        [TestCase(1.15f)]
        [TestCase(1.8f)]
        public void APassingWireCannotLookConnectedToAnotherPort(float zoom)
        {
            Rect card = new(0f, 0f, 170f * zoom, 68f * zoom);
            DspGraphWireRouter router = new(1, 2);
            List<Vector2> path = new(router.PathCapacity);
            router.Layout(new[] { card }, zoom);
            foreach (bool output in new[] { false, true })
            {
                Vector2 port = DspGraphCanvas.PortPosition(card, output, zoom);
                Vector2 start = port - Vector2.up * (120f * zoom);
                Vector2 end = port + Vector2.up * (120f * zoom);
                router.Route(start, end, path);

                float size = output ? DspGraphCanvas.PortRadius : DspGraphCanvas.TargetPortRadius;
                float radius = size * DspGraphCanvas.PortScale(zoom) + router.SelectedWidth * 0.5f;
                Rect socket = new(port - Vector2.one * radius, Vector2.one * (radius * 2f));
                AssertClear(path, start, end, new[] { card, socket });
            }
        }

        [TestCase(0, 1, 280f, 390f, TestName = "Drag past Voice to just above Strings")]
        [TestCase(1, 0, 170.25f, 173.25f, TestName = "Drag back towards the side of Input")]
        public void ADragNearANodeStillAvoidsOtherPorts(int source, int obstacle, float x, float y)
        {
            Rect[] cards = { new(0f, 152f, 170f, 68f), new(100f, 272f, 170f, 68f), new(222f, 392f, 170f, 68f), new(244f, 152f, 170f, 68f) };
            DspGraphWireRouter router = new(cards.Length, 1);
            List<Vector2> path = new(router.PathCapacity);
            router.Layout(cards, 1f);
            Vector2 start = DspGraphCanvas.PortPosition(cards[source], true, 1f);
            Vector2 end = new(x, y);
            router.Route(start, end, path, preview: true);

            AssertClear(path, start, end, cards);
            Vector2 other = DspGraphCanvas.PortPosition(cards[obstacle], true, 1f);
            Vector2 margin = Vector2.one * (DspGraphCanvas.PortRadius + router.StrokeWidth);
            AssertClear(path, start, end, new[] { new Rect(other - margin, 2f * margin) });
        }

        [Test]
        public void ADragInsideACompactCardCanMissTheInputByAFractionOfAPixel()
        {
            const float Zoom = 0.12f;
            Rect card = new(0f, 0f, 170f * Zoom, 68f * Zoom);
            DspGraphWireRouter router = new(1, 1);
            List<Vector2> path = new(router.PathCapacity);
            router.Layout(new[] { card }, Zoom);
            Vector2 start = new(10f, 20f);
            Vector2 end = new(0.75f, 2.4f);
            router.Route(start, end, path, preview: true);

            Vector2 port = DspGraphCanvas.PortPosition(card, false, Zoom);
            float scale = DspGraphCanvas.PortScale(Zoom);
            Assert.That((end - port).magnitude, Is.GreaterThan(11f * scale));
            Vector2 margin = Vector2.one * (DspGraphCanvas.PortRadius * scale + router.StrokeWidth);
            AssertClear(path, start, end, new[] { new Rect(port - margin, 2f * margin) });
        }

        [Test]
        public void APortInsideThePaddingStillRoutesAroundTheNextCard()
        {
            Rect[] cards = { new(0f, 0f, 170f, 68f), new(215f, -28f, 170f, 144f), new(50f, 180f, 170f, 170f) };
            Vector2 start = new(170.5f, 32f);
            Vector2 end = new(40f, 370f);
            DspGraphWireRouter router = new(cards.Length, 1);
            List<Vector2> path = new(router.PathCapacity);
            router.Layout(cards, 1f);
            router.Route(start, end, path);
            AssertClear(path, start, end, cards);
            Assert.That(path.Count, Is.GreaterThan(2));
        }

        [TestCase(true, TestName = "Stacked nodes leave no other nearby turn")]
        [TestCase(false, TestName = "Distant nodes do not force a long detour")]
        public void AGraphOpenForRepairRoutesAroundTheLastCardEvenOverBudget(bool stacked)
        {
            const int Last = DspGraph.MaximumNodes;
            Rect[] cards = new Rect[Last + 1];
            cards[0] = new Rect(-176f, -34f, 170f, 68f);
            cards[1] = new Rect(6f, 246f, 170f, 68f);
            for (int index = 2; index < Last; ++index)
            {
                cards[index] = stacked ? cards[0] : new Rect(2000f + 200f * index, 0f, 170f, 68f);
            }
            cards[Last] = new Rect(-85f, 82f, 170f, 116f);
            Vector2 start = DspGraphCanvas.PortPosition(cards[0], true, 1f);
            Vector2 end = DspGraphCanvas.PortPosition(cards[1], false, 1f);
            DspGraphWireRouter router = new(cards.Length, 1);
            List<Vector2> path = new(router.PathCapacity);
            router.Layout(cards, 1f);
            router.Route(start, end, path);
            AssertClear(path, start, end, cards);
            // Allow the highlighted stroke to skirt the hovered port without a long detour.
            float outer = DspGraphCanvas.PortPosition(cards[Last], true, 1f).x + DspGraphCanvas.TargetPortRadius;
            foreach (Vector2 point in path)
            {
                Assert.That(Mathf.Abs(point.x), Is.LessThan(outer + router.SelectedWidth));
            }
        }

        [Test]
        public void ADragPreviewKeepsBothEndpointsEvenInsideAClosedObstacle()
        {
            Rect[] cards = { new(-120f, -120f, 80f, 240f), new(40f, -120f, 80f, 240f), new(-60f, -100f, 120f, 60f), new(-60f, 40f, 120f, 60f) };
            Vector2 end = new(210f, 0f);
            DspGraphWireRouter router = new(cards.Length, 1);
            List<Vector2> path = new(router.PathCapacity);
            router.Layout(cards, 1f);
            router.Route(Vector2.zero, end, path, preview: true);
            Assert.That(path[0], Is.EqualTo(Vector2.zero));
            Assert.That(path[path.Count - 1], Is.EqualTo(end));

            cards[2].y = -220f;
            router.Layout(cards, 1f);
            router.Route(Vector2.zero, end, path, preview: true);
            AssertClear(path, Vector2.zero, end, cards);
        }

        [Test]
        public void TheCanvasOpensAChannelForAnEnclosedPortWithoutWritingTheLayout()
        {
            using MadeObjects made = new();
            // The input's output port sits in the hole between the first four cards.
            DspGraphNode[] nodes = { Node("In", 0f, 90f), Node("Top", 100f, 32f), Node("Right", 222f, 90f), Node("Bottom", 100f, 148f), Node("Out", 540f, 90f) };
            DspGraphEdge[] edges = { new("In", "Out") };
            DspGraphAsset asset = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = nodes,
                        Edges = edges,
                        InputNode = "In",
                        OutputNode = "Out",
                    }
                )
            );
            string original = EditorJsonUtility.ToJson(asset);
            int dirty = EditorUtility.GetDirtyCount(asset);
            DspGraphEdits edits = new(asset);
            DspGraphCanvas canvas = new(asset, edits, new DspAuditionPanel(null, null), _ => { }, null, error => Assert.Fail(error), null);
            edits.Changed += canvas.Refresh;
            VisualElement cards = canvas.Q<VisualElement>(className: "dxaudio-graph-card").parent;
            Rect[] obstacles = new Rect[nodes.Length];
            for (int index = 0, count = nodes.Length; index < count; ++index)
            {
                IStyle style = cards[index].style;
                obstacles[index] = new Rect(style.left.value.value, style.top.value.value, style.width.value.value, style.height.value.value);
            }

            Vector2 start = DspGraphCanvas.PortPosition(obstacles[0], true, 1f);
            Vector2 end = DspGraphCanvas.PortPosition(obstacles[4], false, 1f);
            DspGraphWireRouter router = new(nodes.Length, edges.Length);
            List<Vector2> path = new(router.PathCapacity);
            router.Layout(obstacles, 1f);
            router.Route(start, end, path);
            AssertClear(path, start, end, obstacles);
            Assert.That(canvas.EdgeAtGraphPoint(DspGraphWireRouter.Midpoint(path)), Is.EqualTo(0));
            Assert.That(EditorJsonUtility.ToJson(asset), Is.EqualTo(original));
            Assert.That(EditorUtility.GetDirtyCount(asset), Is.EqualTo(dirty));

            canvas.SpaceNodes();
            for (int index = 0, count = nodes.Length; index < count; ++index)
            {
                Assert.That(asset.Nodes[index].EditorPosition, Is.EqualTo(obstacles[index].position));
            }

            Undo.PerformUndo();
            Assert.That(EditorJsonUtility.ToJson(asset), Is.EqualTo(original));
        }

        [Test]
        public void TheCanvasDragsFromTheVisiblePositionsAndUndoesTheMoveTogether()
        {
            using MadeObjects made = new();
            DspGraphNode[] nodes = { Node("In", 0f), Node("Left", 200f), Node("Right", 200f), Node("Out", 500f) };
            DspGraphEdge[] edges = { new("In", "Left"), new("In", "Right"), new("Left", "Out"), new("Right", "Out") };
            DspGraphAsset asset = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = nodes,
                        Edges = edges,
                        InputNode = "In",
                        OutputNode = "Out",
                    }
                )
            );
            string original = EditorJsonUtility.ToJson(asset);
            DspGraphEdits edits = new(asset);
            DspGraphCanvas canvas = new(asset, edits, new DspAuditionPanel(null, null), _ => { }, null, error => Assert.Fail(error), null);
            edits.Changed += canvas.Refresh;
            VisualElement cards = canvas.Q<VisualElement>(className: "dxaudio-graph-card").parent;
            float left = cards[1].style.left.value.value;
            float right = cards[2].style.left.value.value;
            Assert.That(left, Is.LessThan(right));

            canvas.SelectNode(1);
            canvas.MoveSelection(Vector2.right);
            Assert.That(EditorJsonUtility.ToJson(asset), Is.EqualTo(original));
            canvas.MoveSelection(Vector2.right * 4f);
            Assert.That(asset.Nodes[1].EditorPosition.x, Is.EqualTo(left + 4f));
            Assert.That(asset.Nodes[2].EditorPosition.x, Is.EqualTo(right + 4f));
            Assert.That(cards[1].style.left.value.value, Is.EqualTo(left + 4f));
            Assert.That(cards[2].style.left.value.value, Is.EqualTo(right + 4f));

            Undo.PerformUndo();
            Assert.That(EditorJsonUtility.ToJson(asset), Is.EqualTo(original));
        }

        [Test]
        public void TheCanvasCyclesThroughEveryWireAtBothEndsOfAStar()
        {
            using MadeObjects made = new();
            DspGraphNode[] nodes = { Node("In", 0f), Node("A", 200f), Node("B", 200f), Node("C", 200f), Node("D", 200f), Node("E", 200f), Node("Out", 500f) };
            DspGraphEdge[] edges = new DspGraphEdge[10];
            for (int index = 0; index < 5; ++index)
            {
                string branch = nodes[index + 1].Name;
                edges[index * 2] = new DspGraphEdge("In", branch);
                edges[index * 2 + 1] = new DspGraphEdge(branch, "Out");
            }

            DspGraphAsset asset = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = nodes,
                        Edges = edges,
                        InputNode = "In",
                        OutputNode = "Out",
                    }
                )
            );
            int selected = -1;
            DspGraphCanvas canvas = new(asset, new DspGraphEdits(asset), new DspAuditionPanel(null, null), _ => { }, index => selected = index, null, null);
            for (int step = 0; step <= 5; ++step)
            {
                Assert.That(canvas.SelectNextWire(0, output: true), Is.True);
                Assert.That(selected, Is.EqualTo(step % 5 * 2));
            }

            canvas.SelectNode(-1);
            for (int step = 0; step <= 5; ++step)
            {
                Assert.That(canvas.SelectNextWire(6, output: false), Is.True);
                Assert.That(selected, Is.EqualTo(step % 5 * 2 + 1));
            }

            Assert.That(canvas.SelectNextWire(0, output: false), Is.False);
        }

        [Test]
        public void PickingAndMeterPlacementFollowTheLengthOfTheWire()
        {
            List<Vector2> path = new() { Vector2.zero, Vector2.zero, new(6f, 0f), new(6f, 10f) };
            Assert.That(DspGraphWireRouter.Midpoint(path), Is.EqualTo(new Vector2(6f, 2f)));
            Assert.That(DspGraphWireRouter.DistanceSquared(path, new Vector2(4f, 5f)), Is.EqualTo(4f));
            Assert.That(DspGraphWireRouter.DistanceSquared(path, new Vector2(6f, 18f)), Is.EqualTo(64f));
        }

        [Test]
        public void ReroutingAndPickingReuseTheirStorage()
        {
            Rect[] cards = { new(0f, 0f, 170f, 68f), new(210f, 150f, 170f, 116f) };
            DspGraphWireRouter router = new(cards.Length, 2);
            List<Vector2> path = new(router.PathCapacity);
            Vector2 start = new(-80f, 34f);
            Vector2[] positions = { new(0f, 0f), new(0f, 0f) };
            int[] order = new int[2];
            float[] heights = { 68f, 116f };
            void Move()
            {
                positions[1] = Vector2.zero;
                DspGraphCanvas.SpacePositions(positions, heights, order);
                router.Layout(cards, 1f);
                router.Route(start, new Vector2(250f, 34f), path);
                router.Route(start, new Vector2(460f, 280f), path);
                DspGraphWireRouter.DistanceSquared(path, DspGraphWireRouter.Midpoint(path));
            }

            Move();
            AllocationCounter.AssertNoAllocations(Move, 64, "Route and pick wires");
        }

        [Test]
        public void ARightClickAtACrossingKeepsTheHighlightedWireUntilAnotherIsCloser()
        {
            using MadeObjects made = new();
            DspGraphNode[] nodes = { Node("A", 0f), Node("B", 0f, 104f), Node("C", 262f), Node("D", 262f, 104f) };
            DspGraphEdge[] edges = { new("A", "D"), new("B", "C") };
            DspGraphAsset asset = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = nodes,
                        Edges = edges,
                        InputNode = "A",
                        OutputNode = "D",
                    }
                )
            );
            DspGraphCanvas canvas = new(asset, new DspGraphEdits(asset), new DspAuditionPanel(null, null), null, _ => { }, null, null);
            Vector2 crossing = new(216f, 34f + (68f + DspGraphCanvas.VerticalSpacing) * 0.5f);

            Assert.That(canvas.EdgeAtGraphPoint(crossing), Is.EqualTo(1));
            canvas.SelectEdge(0);
            Assert.That(canvas.EdgeAtGraphPoint(crossing), Is.EqualTo(0));
            Assert.That(canvas.EdgeAtGraphPoint(crossing + new Vector2(3f, -4f)), Is.EqualTo(1));
            Assert.That(canvas.EdgeAtGraphPoint(Vector2.zero), Is.EqualTo(-1));
        }

        [Test]
        public void TheCanvasMovesTheMeterWithTheWireAndKeepsSavedNodePositions()
        {
            using MadeObjects made = new();
            DspGraphAsset asset = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[] { Node("A", 0f), Node("B", 262f), Node("C", 524f) },
                        Edges = new[] { new DspGraphEdge("A", "C") },
                        InputNode = "A",
                        OutputNode = "C",
                    }
                )
            );
            DspGraphEdits edits = new(asset);
            DspGraphCanvas canvas = new(asset, edits, new DspAuditionPanel(null, null), null, null, null, null);
            Label meter = canvas.Q<Label>("DxAudioGraphEdgeMeter");
            Vector2 detour = new(meter.style.left.value.value, meter.style.top.value.value);
            Vector2 direct = new(347f, 34f);
            Assert.That(detour.y, Is.Not.InRange(0f, 68f));
            Assert.That(canvas.EdgeAtGraphPoint(detour), Is.EqualTo(0));
            Assert.That(canvas.EdgeAtGraphPoint(direct), Is.EqualTo(-1));
            Assert.That(asset.Nodes[1].EditorPosition, Is.EqualTo(new Vector2(262f, 0f)));

            Assert.That(edits.TryMove(new Dictionary<int, Vector2> { [1] = new(262f, 140f) }, out string error), Is.True, error);
            canvas.Refresh();
            meter = canvas.Q<Label>("DxAudioGraphEdgeMeter");
            Assert.That(new Vector2(meter.style.left.value.value, meter.style.top.value.value), Is.EqualTo(direct));
            Assert.That(canvas.EdgeAtGraphPoint(direct), Is.EqualTo(0));
            Assert.That(canvas.EdgeAtGraphPoint(detour), Is.EqualTo(-1));
        }
    }
}
