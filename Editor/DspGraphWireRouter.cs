namespace WallstopStudios.DxAudio.Editor
{
    using System;
    using System.Collections.Generic;
    using UnityEngine;

    /// <summary>Routes wires in the same coordinates as the cards. Panning moves the whole layer.</summary>
    internal sealed class DspGraphWireRouter
    {
        private const float Tolerance = 0.001f;
        private const float BendRadius = 14f;
        private const int BendSteps = 5;
        internal float StrokeWidth { get; private set; }

        internal int PathCapacity => 2 + Math.Max(2 * (BendSteps + 1), Math.Min(_corners.Length, DspGraph.MaximumNodes * 4));

        internal float SelectedWidth => StrokeWidth * 2f;

        // A selected segment ends in a square. At a bend its corner can reach half the diagonal.
        private float Padding => SelectedWidth * 0.5f * Mathf.Sqrt(2f);

        private readonly Obstacle[] _boxes;
        private readonly List<Lane> _lanes;
        private readonly Vector2[] _corners;
        private readonly int[] _neighbors;
        private readonly int[] _neighborCount;
        private readonly float[] _distance;
        private readonly float[] _estimate;
        private readonly int[] _parent;
        private readonly int[] _pending;
        private Rect[] _cards;
        private float _zoom;
        private float _portClearance;

        internal DspGraphWireRouter(int nodes, int edges)
        {
            _boxes = new Obstacle[nodes];
            _lanes = new(edges);
            // Graphs open for repair still need every corner. Skip the quadratic cache above the node limit.
            int corners = nodes * 4;
            _corners = new Vector2[corners];
            _neighbors = nodes <= DspGraph.MaximumNodes ? new int[corners * corners] : Array.Empty<int>();
            _neighborCount = new int[corners];
            _distance = new float[corners];
            _estimate = new float[corners];
            _parent = new int[corners];
            _pending = new int[corners];
        }

        internal static Vector2 Midpoint(List<Vector2> path)
        {
            float length = 0f;
            for (int index = 1; index < path.Count; ++index)
            {
                length += (path[index] - path[index - 1]).magnitude;
            }

            float remaining = length * 0.5f;
            for (int index = 1; index < path.Count; ++index)
            {
                Vector2 start = path[index - 1];
                Vector2 segment = path[index] - start;
                float span = segment.magnitude;
                if (0f < span && remaining <= span)
                {
                    return start + segment * (remaining / span);
                }

                remaining -= span;
            }

            return path[0];
        }

        internal static float DistanceSquared(List<Vector2> path, Vector2 point)
        {
            float best = float.PositiveInfinity;
            for (int index = 1; index < path.Count; ++index)
            {
                Vector2 offset = point - path[index - 1];
                Vector2 direction = path[index] - path[index - 1];
                float factor = 0f < direction.sqrMagnitude ? Mathf.Clamp01(Vector2.Dot(offset, direction) / direction.sqrMagnitude) : 0f;
                best = Mathf.Min(best, (offset - factor * direction).sqrMagnitude);
            }

            return best;
        }

        private static void Expose(Vector2 point, float top, float bottom, ref float left, ref float right)
        {
            if (left < point.x && point.x < right && top < point.y && point.y < bottom)
            {
                if (point.x - left < right - point.x)
                {
                    left = point.x;
                }
                else
                {
                    right = point.x;
                }
            }
        }

        // At a top-left or bottom-right corner, a turn can only use the top-right and bottom-left quadrants.
        private static bool Tangent(int index, float slope)
        {
            return (index & 1) == 0 ? slope <= 0f : 0f <= slope;
        }

        internal void Layout(Rect[] cards, float zoom)
        {
            _cards = cards;
            _zoom = zoom;
            _lanes.Clear();
            StrokeWidth = Mathf.Clamp(4f * zoom, 1f, 2f);
            SetBounds(Padding, new(), new());
        }

        internal void Route(Vector2 start, Vector2 end, List<Vector2> path, bool preview = false)
        {
            path.Clear();
            if (!Clear(start, end))
            {
                if (!HasInterveningCard(start, end) && TryLane(start, end, path, preview))
                {
                    return;
                }

                int last = FindPath(start, end);
                bool tight = last < 0;
                if (tight)
                {
                    // The padding can cover a port or close a narrow gap. Try the actual card bounds.
                    SetBounds(0f, start, end);
                    if (!Clear(start, end))
                    {
                        last = FindPath(start, end);
                    }
                }

                while (0 <= last)
                {
                    path.Add(_corners[last]);
                    last = _parent[last];
                }

                if (tight)
                {
                    SetBounds(Padding, new(), new());
                }
            }

            // A drag can end inside an obstacle. Keep the pointer attached even there.
            path.Add(start);
            path.Reverse();
            path.Add(end);
        }

        private void SetBounds(float padding, Vector2 start, Vector2 end)
        {
            // Keep a visible gap beside normal ports and allow the input to grow when targeted.
            float scale = DspGraphCanvas.PortScale(_zoom);
            float normal = DspGraphCanvas.PortRadius * scale + SelectedWidth * 0.5f + 1f;
            float target = DspGraphCanvas.TargetPortRadius * scale + padding;
            _portClearance = 0f < padding ? Mathf.Max(normal, target) + Tolerance : 0f;
            for (int index = 0; index < _cards.Length; ++index)
            {
                ref Obstacle box = ref _boxes[index];
                box = new Obstacle(_cards[index], _zoom, padding, _portClearance, start, end);
                int offset = index * 4;
                _corners[offset] = new Vector2(box.OuterLeft, box.Top);
                _corners[offset + 1] = new Vector2(box.OuterRight, box.Top);
                _corners[offset + 2] = new Vector2(box.OuterRight, box.Bottom);
                _corners[offset + 3] = new Vector2(box.OuterLeft, box.Bottom);
            }

            Array.Fill(_neighborCount, -1);
        }

        // Adjacent rows can share a channel at any pitch. Use the corner search to cross other rows.
        private bool HasInterveningCard(Vector2 start, Vector2 end)
        {
            float left = Mathf.Min(start.x, end.x);
            float right = Mathf.Max(start.x, end.x);
            float top = Mathf.Min(start.y, end.y);
            float bottom = Mathf.Max(start.y, end.y);
            foreach (ref readonly Obstacle box in _boxes.AsSpan())
            {
                if (left < box.OuterRight && box.OuterLeft < right && top < box.Top && box.Bottom < bottom)
                {
                    return true;
                }
            }
            return false;
        }

        private bool TryLane(Vector2 start, Vector2 end, List<Vector2> path, bool preview)
        {
            int outgoing = 0,
                incoming = 0;
            foreach (Lane lane in _lanes)
            {
                if (lane.Start == start)
                {
                    ++outgoing;
                }
                if (lane.End == end)
                {
                    ++incoming;
                }
            }

            bool forward = start.x < end.x;
            // Let a forward wire slope into the open space. Turn a return wire close to its port.
            float Lead(int shared)
            {
                int tier = Math.Min(2, shared);
                return forward ? Mathf.Min((52f + tier * 9f) * _zoom, (end.x - start.x) * 0.4f) : (10f + tier * 8f) * _zoom;
            }

            float first = start.x + Lead(outgoing);
            float second = end.x - Lead(incoming);
            float left = Mathf.Min(first, second);
            float right = Mathf.Max(first, second);
            // Reserve a blank pixel between one-pixel wires even at a fractional pan.
            float minimum = SelectedWidth + Tolerance;
            float spacing = Mathf.Max(6f * _zoom, minimum);
            float margin = Mathf.Max(8f * _zoom, minimum);
            float best = float.PositiveInfinity;
            float bestY = 0f;
            float limit = (end - start).magnitude * 1.3f + 150f * _zoom - (right - left);

            bool Neighbor(Lane lane)
            {
                return lane.Left < right + 2f * BendRadius * _zoom && left < lane.Right + 2f * BendRadius * _zoom;
            }

            void Consider(float y)
            {
                // The two slopes together cannot be shorter than their vertical travel.
                float travel = Mathf.Abs(start.y - y) + Mathf.Abs(end.y - y);
                if (best <= travel || limit < travel)
                {
                    return;
                }

                Vector2 a = new(first, y);
                Vector2 b = new(second, y);
                float score = (a - start).magnitude + (b - end).magnitude;
                if (best <= score || limit < score)
                {
                    return;
                }

                if (start.y != end.y)
                {
                    // Favor lanes between the ports over a turn back around a row.
                    score += Mathf.Max(0f, Mathf.Max(Mathf.Min(start.y, end.y) - y, y - Mathf.Max(start.y, end.y)));
                }

                float room = margin;
                foreach (ref readonly Obstacle box in _boxes.AsSpan())
                {
                    if (right <= box.OuterLeft || box.OuterRight <= left)
                    {
                        continue;
                    }

                    float gap = Mathf.Max(box.Top - y, y - box.Bottom);
                    if (gap < 0f)
                    {
                        return;
                    }

                    room = Mathf.Min(room, gap);
                }

                // Pay a small extra distance for clearance. Prefer sharing a tight passage to a long loop.
                score += 3f * (margin - room);
                foreach (Lane lane in _lanes)
                {
                    float gap = Mathf.Abs(y - lane.Y);
                    if (gap < spacing && Neighbor(lane))
                    {
                        score += 3f * (spacing - gap);
                        if (gap + Tolerance < minimum)
                        {
                            score += 6f * spacing;
                        }
                    }
                }

                // Keep the first of two equal detours when rounding changes with zoom.
                if (score + Tolerance < best && Clear(start, a) && Clear(b, end))
                {
                    best = score;
                    bestY = y;
                }
            }

            Consider((start.y + end.y) * 0.5f);
            foreach (ref readonly Obstacle box in _boxes.AsSpan())
            {
                if (left < box.OuterRight && box.OuterLeft < right)
                {
                    Consider(box.Top - margin);
                    Consider(box.Bottom + margin);
                    Consider(box.Top);
                    Consider(box.Bottom);
                }
            }
            foreach (Lane lane in _lanes)
            {
                if (Neighbor(lane))
                {
                    Consider(lane.Y - spacing);
                    Consider(lane.Y + spacing);
                    if (minimum < spacing)
                    {
                        Consider(lane.Y - minimum);
                        Consider(lane.Y + minimum);
                    }
                }
            }
            if (best == float.PositiveInfinity)
            {
                return false;
            }

            Vector2 corner = new(first, bestY);
            Vector2 next = new(second, bestY);
            if (0 < outgoing)
            {
                corner = SeparateExit(start, corner, forward, output: true);
            }
            if (0 < incoming)
            {
                next = SeparateExit(end, next, forward, output: false);
            }
            path.Add(start);
            Bend(path, start, corner, next);
            Bend(path, corner, next, end);
            path.Add(end);
            if (!preview)
            {
                _lanes.Add(new Lane(start, corner, next, end));
            }

            return true;
        }

        // Turns at different distances can still leave a port along the same line.
        private Vector2 SeparateExit(Vector2 port, Vector2 bend, bool forward, bool output)
        {
            if (bend.y == port.y)
            {
                return bend;
            }

            Vector2 nearer = new(forward ? (port.x + bend.x) * 0.5f : port.x, bend.y);
            Vector2 direction = (bend - port).normalized;
            Vector2 alternate = (nearer - port).normalized;
            float current = -1f;
            float candidate = -1f;
            foreach (Lane lane in _lanes)
            {
                if ((output ? lane.Start : lane.End) == port)
                {
                    Vector2 previous = output ? lane.StartDirection : lane.EndDirection;
                    current = Mathf.Max(current, Vector2.Dot(direction, previous));
                    candidate = Mathf.Max(candidate, Vector2.Dot(alternate, previous));
                }
            }

            return candidate + Tolerance < current && Clear(port, nearer) && Clear(nearer, bend) ? nearer : bend;
        }

        private void Bend(List<Vector2> path, Vector2 start, Vector2 corner, Vector2 end)
        {
            float radius = Mathf.Min(BendRadius * _zoom, 0.45f * Mathf.Min((start - corner).magnitude, (end - corner).magnitude));
            Vector2 a = corner + (start - corner).normalized * radius;
            Vector2 b = corner + (end - corner).normalized * radius;
            if (!Clear(a, b))
            {
                path.Add(corner);
                return;
            }

            for (int step = 0; step <= BendSteps; ++step)
            {
                float t = (float)step / BendSteps;
                float u = 1f - t;
                path.Add(a * (u * u) + corner * (2f * u * t) + b * (t * t));
            }
        }

        // A shortest route around rectangles turns at visible corners. Search those with A*.
        private int FindPath(Vector2 start, Vector2 end)
        {
            Array.Fill(_distance, float.PositiveInfinity);
            int current = -1;
            int waiting = 0;
            Vector2 here = start;
            float traveled = 0f;
            while (true)
            {
                bool useCache = 0 <= current && 0 < _neighbors.Length;
                if (useCache && _neighborCount[current] < 0)
                {
                    FindNeighbors(current);
                }

                int count = useCache ? _neighborCount[current] : _corners.Length;
                for (int i = 0; i < count; ++i)
                {
                    int index = useCache ? _neighbors[current * _corners.Length + i] : i;
                    if (_distance[index] < 0f)
                    {
                        continue;
                    }

                    Vector2 point = _corners[index];
                    Vector2 delta = point - here;
                    float candidate = traveled + delta.magnitude;
                    if (_distance[index] <= candidate)
                    {
                        continue;
                    }

                    if (!useCache)
                    {
                        // A port sits inside its card's outer corners and can turn around either one on its side.
                        bool turn = Tangent(index, delta.x * delta.y) || (current < 0 && _boxes[index / 4].HasPort(here));
                        if (!turn || !Clear(here, point))
                        {
                            continue;
                        }
                    }

                    if (_distance[index] == float.PositiveInfinity)
                    {
                        _pending[waiting++] = index;
                    }

                    _distance[index] = candidate;
                    _estimate[index] = candidate + (point - end).magnitude;
                    _parent[index] = current;
                }

                float best = float.PositiveInfinity;
                int slot = -1;
                for (int i = 0; i < waiting; ++i)
                {
                    if (_estimate[_pending[i]] < best)
                    {
                        slot = i;
                        best = _estimate[_pending[i]];
                    }
                }

                if (slot < 0)
                {
                    return -1;
                }

                current = _pending[slot];
                here = _corners[current];
                if (Clear(here, end))
                {
                    return current;
                }

                _pending[slot] = _pending[--waiting];
                traveled = _distance[current];
                _distance[current] = -1f;
            }
        }

        private void FindNeighbors(int from)
        {
            int count = 0;
            for (int index = 0; index < _corners.Length; ++index)
            {
                Vector2 delta = _corners[index] - _corners[from];
                float slope = delta.x * delta.y;
                if (index != from && Tangent(from, slope) && Tangent(index, slope) && Clear(_corners[from], _corners[index]))
                {
                    _neighbors[from * _corners.Length + count++] = index;
                }
            }

            _neighborCount[from] = count;
        }

        private bool Clear(Vector2 start, Vector2 end)
        {
            float left = Mathf.Min(start.x, end.x);
            float right = Mathf.Max(start.x, end.x);
            float top = Mathf.Min(start.y, end.y);
            float bottom = Mathf.Max(start.y, end.y);
            Vector2 delta = end - start;
            foreach (ref readonly Obstacle box in _boxes.AsSpan())
            {
                if (bottom <= box.Top || box.Bottom <= top || right <= box.OuterLeft || box.OuterRight <= left || box.Left == box.Right)
                {
                    continue;
                }

                // At port height reserve the socket too, except at the wire's own endpoints.
                float xMin = box.Left;
                float xMax = box.Right;
                if (top < box.Input.y + _portClearance && box.Input.y - _portClearance < bottom)
                {
                    if (!start.Equals(box.Input) && !end.Equals(box.Input))
                    {
                        xMin = box.OuterLeft;
                    }
                    if (!start.Equals(box.Output) && !end.Equals(box.Output))
                    {
                        xMax = box.OuterRight;
                    }
                }
                if (right <= xMin || xMax <= left)
                {
                    continue;
                }

                // Check the two extreme projections on the segment normal. Touching the padded rim is safe.
                float low = delta.x * ((delta.x < 0f ? box.Bottom : box.Top) - start.y) - delta.y * ((delta.y < 0f ? xMin : xMax) - start.x);
                float high = delta.x * ((delta.x < 0f ? box.Top : box.Bottom) - start.y) - delta.y * ((delta.y < 0f ? xMax : xMin) - start.x);
                if (low < 0f && 0f < high)
                {
                    return false;
                }
            }

            return true;
        }

        private readonly struct Obstacle
        {
            internal readonly float Left;
            internal readonly float Top;
            internal readonly float Right;
            internal readonly float Bottom;

            internal readonly Vector2 Input;
            internal readonly Vector2 Output;
            internal readonly float OuterLeft;
            internal readonly float OuterRight;

            internal Obstacle(Rect card, float zoom, float padding, float clearance, Vector2 start, Vector2 end)
            {
                Top = card.yMin - padding;
                Bottom = card.yMax + padding;
                Left = card.xMin - padding;
                Right = card.xMax + padding;
                Input = DspGraphCanvas.PortPosition(card, false, zoom);
                Output = DspGraphCanvas.PortPosition(card, true, zoom);
                if (padding == 0f)
                {
                    // A covered port or a drag inside a card can still reach its nearer side.
                    Expose(start, Top, Bottom, ref Left, ref Right);
                    Expose(end, Top, Bottom, ref Left, ref Right);
                    OuterLeft = Left;
                    OuterRight = Right;
                }
                else
                {
                    OuterLeft = Input.x - clearance;
                    OuterRight = Output.x + clearance;
                }
            }

            internal bool HasPort(Vector2 point)
            {
                return Input.Equals(point) || Output.Equals(point);
            }
        }

        private readonly struct Lane
        {
            internal readonly float Left;
            internal readonly float Right;
            internal readonly float Y;
            internal readonly Vector2 Start;
            internal readonly Vector2 End;

            internal readonly Vector2 StartDirection;
            internal readonly Vector2 EndDirection;

            internal Lane(Vector2 start, Vector2 first, Vector2 second, Vector2 end)
            {
                Left = Mathf.Min(first.x, second.x);
                Right = Mathf.Max(first.x, second.x);
                Y = first.y;
                Start = start;
                End = end;
                StartDirection = (first - start).normalized;
                EndDirection = (second - end).normalized;
            }
        }
    }
}
