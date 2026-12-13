namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System.Collections.Generic;
    using NUnit.Framework;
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

        [TestCase(0.12f, TestName = "Manual graph at minimum zoom")]
        [TestCase(0.25f, TestName = "Manual graph with hidden titles")]
        [TestCase(0.58f, TestName = "Manual graph at the meter threshold")]
        [TestCase(0.75f, TestName = "Manual graph at the module control threshold")]
        [TestCase(1f, TestName = "Manual graph at actual size")]
        [TestCase(1.15f, TestName = "Manual graph as captured")]
        [TestCase(1.8f, TestName = "Manual graph at maximum zoom")]
        public void AllWiresInTheManualClearTheCardsAndTheirControls(float zoom)
        {
            // Same layout and edge order as GraphCanvasCapture, including the eight taller modules.
            const int Nodes = 16;
            Rect[] cards = new Rect[Nodes];
            for (int index = 0; index < Nodes; ++index)
            {
                float height = 1 <= index && index <= 8 ? 116f : 68f;
                cards[index] = new Rect(index % 4 * 262f * zoom, index / 4 * 124f * zoom, 170f * zoom, height * zoom);
            }

            const int Edges = 32;
            DspGraphWireRouter router = new(Nodes, Edges);
            List<Vector2> path = new(router.PathCapacity);
            router.Layout(cards, zoom);
            int edge = 0;
            for (int span = 1; edge < Edges; ++span)
            {
                for (int from = 0; from + span < Nodes && edge < Edges; ++from, ++edge)
                {
                    Vector2 start = DspGraphCanvas.PortPosition(cards[from], true, zoom);
                    Vector2 end = DspGraphCanvas.PortPosition(cards[from + span], false, zoom);
                    router.Route(start, end, path);
                    AssertClear(path, start, end, cards);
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
            foreach (Vector2 point in path)
            {
                Assert.That(Mathf.Abs(point.x), Is.LessThan(90f));
            }
        }

        [Test]
        public void AnEnclosedPortKeepsBothEndpointsAndRecoversWhenTheGapOpens()
        {
            Rect[] cards = { new(-120f, -120f, 80f, 240f), new(40f, -120f, 80f, 240f), new(-60f, -100f, 120f, 60f), new(-60f, 40f, 120f, 60f) };
            Vector2 end = new(210f, 0f);
            DspGraphWireRouter router = new(cards.Length, 1);
            List<Vector2> path = new(router.PathCapacity);
            router.Layout(cards, 1f);
            router.Route(Vector2.zero, end, path);
            Assert.That(path, Is.EqualTo(new[] { Vector2.zero, end }));

            cards[2].y = -220f;
            router.Layout(cards, 1f);
            router.Route(Vector2.zero, end, path);
            AssertClear(path, Vector2.zero, end, cards);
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
            void Move()
            {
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
            DspGraphAsset asset = made.Track(DspGraphAsset.Create(nodes, edges, "A", "D"));
            DspGraphCanvas canvas = new(asset, new DspGraphEdits(asset), new DspAuditionPanel(null, null), null, _ => { }, null, null);
            Vector2 crossing = new(216f, 86f);

            Assert.That(canvas.EdgeAtGraphPoint(crossing), Is.EqualTo(1));
            canvas.SelectEdge(0);
            Assert.That(canvas.EdgeAtGraphPoint(crossing), Is.EqualTo(0));
            Assert.That(canvas.EdgeAtGraphPoint(new Vector2(219f, 82f)), Is.EqualTo(1));
            Assert.That(canvas.EdgeAtGraphPoint(Vector2.zero), Is.EqualTo(-1));
        }

        [Test]
        public void TheCanvasMovesTheMeterWithTheWireAndKeepsSavedNodePositions()
        {
            using MadeObjects made = new();
            DspGraphAsset asset = made.Track(DspGraphAsset.Create(new[] { Node("A", 0f), Node("B", 262f), Node("C", 524f) }, new[] { new DspGraphEdge("A", "C") }, "A", "C"));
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
