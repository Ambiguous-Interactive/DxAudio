namespace WallstopStudios.DxAudio
{
    using System;
    using System.Runtime.CompilerServices;

    /// <summary>Keeps exact block energies and reads the relative gate in logarithmic time.</summary>
    internal sealed class LoudnessGate
    {
        // Index zero is the empty subtree. Grow the table of page references without moving any nodes.
        private const int ChunkBits = 8;
        private const int ChunkSize = 1 << ChunkBits;
        private readonly double _absoluteThreshold;
        private Node[][] _chunks = { new Node[ChunkSize] };
        private int _capacity = ChunkSize;
        private int _used;
        private int _root;

        internal LoudnessGate(double absoluteThreshold)
        {
            _absoluteThreshold = absoluteThreshold;
        }

        internal void Add(double energy)
        {
            if (!(_absoluteThreshold < energy))
            {
                return;
            }

            _root = Insert(_root, energy);
        }

        internal double? Mean()
        {
            if (_root == 0)
            {
                return null;
            }

            ref Node root = ref At(_root);
            double threshold = Math.Max(_absoluteThreshold, 0.1d * (root.Sum / root.Count));
            double sum = 0d;
            int count = 0;
            int index = _root;
            while (index != 0)
            {
                ref Node node = ref At(index);
                if (threshold < node.Energy)
                {
                    // The whole right subtree passes when this energy passes.
                    ref Node right = ref At(node.Right);
                    sum += node.Energy * node.Occurrences + right.Sum;
                    count += node.Occurrences + right.Count;
                    index = node.Left;
                }
                else
                {
                    index = node.Right;
                }
            }

            return sum / count;
        }

        internal void Clear()
        {
            _used = 0;
            _root = 0;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private ref Node At(int index)
        {
            return ref _chunks[index >> ChunkBits][index & (ChunkSize - 1)];
        }

        private void Grow()
        {
            int block = _capacity >> ChunkBits;
            if (_chunks.Length == block)
            {
                Array.Resize(ref _chunks, block * 2);
            }

            _chunks[block] = new Node[ChunkSize];
            _capacity += ChunkSize;
        }

        // An AVL tree puts a bound on both sorted input and sustained playback.
        private int Insert(int index, double energy)
        {
            if (index == 0)
            {
                if (_capacity <= _used + 1)
                {
                    Grow();
                }

                ++_used;
                At(_used) = new Node(energy);
                return _used;
            }

            ref Node node = ref At(index);
            if (energy < node.Energy)
            {
                node.Left = Insert(node.Left, energy);
            }
            else if (node.Energy < energy)
            {
                node.Right = Insert(node.Right, energy);
            }
            else
            {
                ++node.Occurrences;
            }

            // Only insertions change the height. The new key locates the outer or inner branch.
            int balance = Update(ref node);
            if (1 < balance)
            {
                if (At(node.Left).Energy < energy)
                {
                    node.Left = RotateLeft(node.Left);
                }

                return RotateRight(index);
            }

            if (balance < -1)
            {
                if (energy < At(node.Right).Energy)
                {
                    node.Right = RotateRight(node.Right);
                }

                return RotateLeft(index);
            }

            return index;
        }

        private int RotateLeft(int index)
        {
            ref Node node = ref At(index);
            int parent = node.Right;
            ref Node right = ref At(parent);
            node.Right = right.Left;
            right.Left = index;
            _ = Update(ref node);
            _ = Update(ref right);
            return parent;
        }

        private int RotateRight(int index)
        {
            ref Node node = ref At(index);
            int parent = node.Left;
            ref Node left = ref At(parent);
            node.Left = left.Right;
            left.Right = index;
            _ = Update(ref node);
            _ = Update(ref left);
            return parent;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private int Update(ref Node node)
        {
            ref Node left = ref At(node.Left);
            ref Node right = ref At(node.Right);
            node.Count = node.Occurrences + left.Count + right.Count;
            node.Sum = node.Energy * node.Occurrences + left.Sum + right.Sum;
            node.Height = 1 + Math.Max(left.Height, right.Height);
            return left.Height - right.Height;
        }

        private struct Node
        {
            internal readonly double Energy;
            internal double Sum;
            internal int Left;
            internal int Right;
            internal int Occurrences;
            internal int Count;
            internal int Height;

            internal Node(double energy)
            {
                Energy = energy;
                Sum = energy;
                Left = 0;
                Right = 0;
                Occurrences = 1;
                Count = 1;
                Height = 1;
            }
        }
    }
}
