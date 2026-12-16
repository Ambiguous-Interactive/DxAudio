#if UNITY_EDITOR || !UNITY_5_3_OR_NEWER
namespace WallstopStudios.DxAudio
{
    using System;
    using System.Threading;

    /// <summary>Publishes graph audition peaks from one audio thread to the editor without copying PCM.</summary>
    /// <remarks>Editor-only: compiled under <c>UNITY_EDITOR</c> (and plain .NET tests), never in a Unity player build.</remarks>
    internal sealed class DspGraphMeterTap
    {
        internal DspGraphSpectrumTap Spectrum { get; }
        internal DspModuleFlattener.RootLayout Layout { get; set; }

        private readonly int[] _nodes = new int[DspGraph.MaximumNodes];
        private readonly int[] _edges = new int[DspGraph.MaximumEdges];
        private readonly PeakHold[] _nodePeaks = new PeakHold[DspGraph.MaximumNodes];
        private readonly long[] _edgePeaks = new long[DspGraph.MaximumEdges];
        private readonly long _holdFrames;
        private long _frame;

        internal DspGraphMeterTap(int sampleRate, DspGraphSpectrumTap spectrum = null)
        {
            Spectrum = spectrum;
            _holdFrames = 2L * sampleRate;
            for (int node = 0; node < DspGraph.MaximumNodes; ++node)
            {
                _nodes[node] = node;
            }

            for (int edge = 0; edge < DspGraph.MaximumEdges; ++edge)
            {
                _edges[edge] = edge;
            }
        }

        private static (float, float) Scan(float[] buffer, int start, int count, int channels)
        {
            float left = 0f;
            float right = 0f;
            int rightOffset = channels == 1 ? 0 : 1;
            int end = start + count;
            for (int sample = start; sample < end; sample += channels)
            {
                float a = Math.Abs(buffer[sample]);
                float b = Math.Abs(buffer[sample + rightOffset]);
                // Ignore NaN so one invalid sample cannot replace a valid block peak.
                left = left < a ? a : left;
                right = right < b ? b : right;
            }

            return (left, right);
        }

        private static long Pack(float left, float right)
        {
            return (long)BitConverter.SingleToInt32Bits(left) << 32 | (uint)BitConverter.SingleToInt32Bits(right);
        }

        private static (float, float) Unpack(long value)
        {
            return (BitConverter.Int32BitsToSingle((int)(value >> 32)), BitConverter.Int32BitsToSingle(unchecked((int)value)));
        }

        // Solo filters the flattened graph before the audio thread receives it.
        internal void MapNode(int flat, int prepared)
        {
            _nodes[flat] = prepared;
        }

        internal void MapEdge(int flat, int prepared)
        {
            _edges[flat] = prepared;
        }

        internal (int Input, int Output) PreparedPorts(int authored)
        {
            (int input, int output) = Layout.FlatPorts(authored);
            return (0 <= input && input < _nodes.Length ? _nodes[input] : -1, 0 <= output && output < _nodes.Length ? _nodes[output] : -1);
        }

        internal int PreparedNode(int authored)
        {
            return PreparedPorts(authored).Output;
        }

        internal (bool Active, float Left, float Right, float HeldLeft, float HeldRight, bool Clipped) ReadNode(int authored)
        {
            int node = PreparedNode(authored);
            return node < 0 ? (false, 0f, 0f, 0f, 0f, false) : _nodePeaks[node].Read();
        }

        internal (bool Active, float Left, float Right) ReadEdge(int authored)
        {
            int flat = Layout.FlatEdge(authored);
            int edge = 0 <= flat && flat < _edges.Length ? _edges[flat] : -1;
            if (edge < 0)
            {
                return (false, 0f, 0f);
            }

            (float left, float right) = Unpack(Interlocked.Read(ref _edgePeaks[edge]));
            return (true, left, right);
        }

        internal void Advance(int frames)
        {
            _frame += frames;
        }

        internal void ObserveNode(int node, float[] buffer, int count, int channels)
        {
            (float left, float right) = Scan(buffer, 0, count, channels);
            _nodePeaks[node].Write(left, right, _frame, _holdFrames);
        }

        internal void ObserveEdge(int edge, int from)
        {
            Interlocked.Exchange(ref _edgePeaks[edge], _nodePeaks[from].Latest);
        }

        internal void ObserveDelayedEdge(int edge, float[] line, int start, int count, int channels)
        {
            int first = Math.Min(count, line.Length - start);
            (float left, float right) = Scan(line, start, first, channels);
            if (first < count)
            {
                (float leftWrapped, float rightWrapped) = Scan(line, 0, count - first, channels);
                left = Math.Max(left, leftWrapped);
                right = Math.Max(right, rightWrapped);
            }

            Interlocked.Exchange(ref _edgePeaks[edge], Pack(left, right));
        }

        private struct PeakHold
        {
            internal long Latest;

            private long _held;
            private int _clip;
            private float _left;
            private float _right;
            private long _leftExpires;
            private long _rightExpires;
            private long _clipExpires;

            internal void Write(float left, float right, long frame, long hold)
            {
                long expires = frame + hold;
                if (_left <= left || _leftExpires <= frame)
                {
                    _left = left;
                    _leftExpires = expires;
                }

                if (_right <= right || _rightExpires <= frame)
                {
                    _right = right;
                    _rightExpires = expires;
                }

                if (1f <= left || 1f <= right)
                {
                    _clipExpires = expires;
                }

                Interlocked.Exchange(ref Latest, Pack(left, right));
                Interlocked.Exchange(ref _held, Pack(_left, _right));
                Volatile.Write(ref _clip, frame < _clipExpires ? 1 : 0);
            }

            internal (bool, float, float, float, float, bool) Read()
            {
                (float left, float right) = Unpack(Interlocked.Read(ref Latest));
                (float heldLeft, float heldRight) = Unpack(Interlocked.Read(ref _held));
                return (true, left, right, heldLeft, heldRight, Volatile.Read(ref _clip) == 1);
            }
        }
    }
}
#endif
