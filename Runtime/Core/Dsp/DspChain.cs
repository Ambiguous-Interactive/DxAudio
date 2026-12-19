namespace WallstopStudios.DxAudio
{
    using System;
    using System.Collections.Generic;
    using System.Threading;

    /// <summary>Effects in the order the signal meets them, top of the list first.</summary>
    /// <remarks>
    /// Order is the sound: distortion before a compressor is driven and then controlled, while the reverse
    /// squashes the quiet part before the drive lifts it again. So the chain is a list, not a set, and the
    /// editor shows it in this order.
    ///
    /// A chain is built and prepared before it processes audio, as the same rule the effects follow. Adding or
    /// removing an effect while the audio thread is inside <see cref="Process"/> would reorder a list mid-block.
    /// Change the stages between live parameter batches. Editing them from a parameter getter or live setter throws
    /// <see cref="InvalidOperationException"/> so a level and its trigger reach the same stage.
    /// </remarks>
    public sealed class DspChain
    {
        public int Count => _effects.Count;

        public DspEffect this[int index] => _effects[index];

        /// <summary>The delay of every stage together, in samples.</summary>
        public int LatencySamples
        {
            get
            {
                int latency = 0;
                foreach (DspEffect effect in _effects)
                {
                    latency += effect.LatencySamples;
                }

                return latency;
            }
        }

        /// <summary>How far the chain holds the signal down now, in decibels; zero when nothing turns it down.</summary>
        /// <remarks>
        /// The stages run in series, so their reductions add: two stages of 3 dB hold the signal 6 dB down. Makeup gain
        /// is not counted, because it is a lift a later stage applies rather than a reduction.
        /// </remarks>
        public float GainReductionDecibels
        {
            get
            {
                float held = 0f;
                for (int i = 0; i < _effects.Count; ++i)
                {
                    held += _effects[i].GainReductionDecibels;
                }

                return held;
            }
        }

        internal object ControlIdentity { get; private set; }
        internal object[] ControlOrder { get; private set; }
        internal object[] SlotOrder { get; private set; }
        internal int[] ControlIndices => _distinct;
        internal int StructureVersion { get; private set; }
        internal int ParameterDepth => Volatile.Read(ref _parameterDepth);

        private readonly List<DspEffect> _effects;
        private int[] _distinct;
        private int _sampleRate;
        private int _maxBlockSize;
        private int _channels;
        private int _parameterDepth;
        private bool _prepared;

        public DspChain()
        {
            _effects = new List<DspEffect>();
        }

        /// <summary>Appends <paramref name="effect"/> to the end of the chain.</summary>
        /// <remarks>
        /// A stage added after <see cref="TryPrepare"/> is prepared at once with the chain's layout. Otherwise it would
        /// sit in the list doing nothing, and its latency would be missing from <see cref="LatencySamples"/>.
        /// </remarks>
        public void Add(DspEffect effect)
        {
            RequireEditable();
            if (effect == null)
            {
                throw new ArgumentNullException(nameof(effect));
            }

            if (0 < _sampleRate)
            {
                if (!effect.TryPrepare(_sampleRate, _maxBlockSize, _channels))
                {
                    throw new InvalidOperationException("Wait for the parameter update to finish before adding this stage.");
                }
            }

            _effects.Add(effect);
            SlotOrder = null;
            ControlOrder = null;
            ++StructureVersion;
        }

        /// <summary>Removes the first occurrence of <paramref name="effect"/>.</summary>
        /// <returns><see langword="false"/> when the chain does not hold it.</returns>
        public bool Remove(DspEffect effect)
        {
            RequireEditable();
            if (effect == null || !_effects.Remove(effect))
            {
                return false;
            }

            _distinct = null;
            SlotOrder = null;
            ControlOrder = null;
            ++StructureVersion;
            return true;
        }

        public void Clear()
        {
            RequireEditable();
            _effects.Clear();
            _distinct = null;
            SlotOrder = null;
            ControlOrder = null;
            ++StructureVersion;
        }

        /// <summary>Walks the effects in signal order without allocating, for a <see langword="foreach"/> over the chain.</summary>
        /// <remarks>
        /// Adding or removing a stage while the walk runs throws <see cref="InvalidOperationException"/> at the next step,
        /// as a <see cref="List{T}"/> walk does.
        /// </remarks>
        public Enumerator GetEnumerator()
        {
            return new Enumerator(this);
        }

        /// <summary>Prepares every effect for the same rate, block size and channel count.</summary>
        /// <remarks>
        /// A chain that refuses a layout, or that was never prepared, passes every block through. The effects may hold
        /// buffers from an earlier prepare, so without this answer a refused chain would keep running on them.
        /// </remarks>
        /// <returns>
        /// <see langword="false"/> during a control callback that uses this chain. A nonpositive layout
        /// dimension outside a callback clears the prepared state and also returns <see langword="false"/>.
        /// </returns>
        public bool TryPrepare(int sampleRate, int maxBlockSize, int channels)
        {
            if (0 < ParameterDepth || DspGraph.ControlScope.Uses(this))
            {
                return false;
            }

            _prepared = false;
            if (sampleRate <= 0 || maxBlockSize <= 0 || channels <= 0)
            {
                return false;
            }

            _sampleRate = sampleRate;
            _maxBlockSize = maxBlockSize;
            _channels = channels;
            /*
                Indexed on purpose. A stage may append to this chain from its own Prepare, and an enumerator would
                throw; the count is read per pass so the appended stage is prepared too in the same call.
            */
            for (int i = 0; i < _effects.Count; ++i)
            {
                _ = _effects[i].TryPrepare(sampleRate, maxBlockSize, channels);
            }

            _prepared = true;
            return true;
        }

        /// <summary>Runs the block through every stage, in order.</summary>
        /// <remarks>A chain that is not prepared passes the block through untouched.</remarks>
        public void Process(float[] buffer, int offset, int count, int channels)
        {
            if (!_prepared)
            {
                return;
            }

            /*
                Indexed for the same reason as TryPrepare: a stage that appends while processing must not make the
                audio thread throw. The new stage runs in this block.
            */
            for (int i = 0; i < _effects.Count; ++i)
            {
                _effects[i].Process(buffer, offset, count, channels);
            }
        }

        /// <summary>Resets every effect, so a pooled voice starts clean.</summary>
        public void Reset()
        {
            for (int i = 0; i < _effects.Count; ++i)
            {
                _effects[i].Reset();
            }
        }

        /// <summary>Whether any effect in this chain recognizes <paramref name="parameterKey"/>.</summary>
        public bool SupportsParameter(string parameterKey)
        {
            if (string.IsNullOrWhiteSpace(parameterKey))
            {
                return false;
            }

            using ParameterScope parameters = new(this);
            foreach (DspEffect effect in _effects)
            {
                if (effect.SupportsParameter(parameterKey))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>Whether the effect at <paramref name="effectIndex"/> recognizes <paramref name="parameterKey"/>.</summary>
        public bool SupportsParameter(int effectIndex, string parameterKey)
        {
            if (effectIndex < 0 || _effects.Count <= effectIndex || string.IsNullOrWhiteSpace(parameterKey))
            {
                return false;
            }

            using ParameterScope parameters = new(this);
            return _effects[effectIndex].SupportsParameter(parameterKey);
        }

        /// <summary>Updates every effect in this chain that accepts <paramref name="parameterKey"/>.</summary>
        public bool TrySetParameter(string parameterKey, float value)
        {
            if (string.IsNullOrWhiteSpace(parameterKey) || !AudioMath.IsFinite(value))
            {
                return false;
            }

            using ParameterScope parameters = new(this);
            bool updated = false;
            foreach (DspEffect effect in _effects)
            {
                if (effect.TrySetParameter(parameterKey, value))
                {
                    updated = true;
                }
            }

            return updated;
        }

        /// <summary>Updates one effect at <paramref name="effectIndex"/> with <paramref name="parameterKey"/>.</summary>
        public bool TrySetParameter(int effectIndex, string parameterKey, float value)
        {
            if (effectIndex < 0 || _effects.Count <= effectIndex || string.IsNullOrWhiteSpace(parameterKey) || !AudioMath.IsFinite(value))
            {
                return false;
            }

            using ParameterScope parameters = new(this);
            return _effects[effectIndex].TrySetParameter(parameterKey, value);
        }

        /// <summary>Reads the first effect in this chain that exposes <paramref name="parameterKey"/>.</summary>
        public bool TryGetParameter(string parameterKey, out float value)
        {
            if (!string.IsNullOrWhiteSpace(parameterKey))
            {
                using ParameterScope parameters = new(this);
                foreach (DspEffect effect in _effects)
                {
                    if (effect.TryGetParameter(parameterKey, out float found))
                    {
                        value = found;
                        return true;
                    }
                }
            }

            value = 0f;
            return false;
        }

        /// <summary>Reads <paramref name="parameterKey"/> from the effect at <paramref name="effectIndex"/>.</summary>
        public bool TryGetParameter(int effectIndex, string parameterKey, out float value)
        {
            if (0 <= effectIndex && effectIndex < _effects.Count && !string.IsNullOrWhiteSpace(parameterKey))
            {
                using ParameterScope parameters = new(this);
                return _effects[effectIndex].TryGetParameter(parameterKey, out value);
            }

            value = 0f;
            return false;
        }

        /// <summary>Reads the descriptor for <paramref name="parameterKey"/> from the first effect in this chain that exposes it.</summary>
        public bool TryGetParameterDescriptor(string parameterKey, out DspParameterDescriptor descriptor)
        {
            if (!string.IsNullOrWhiteSpace(parameterKey))
            {
                using ParameterScope parameters = new(this);
                foreach (DspEffect effect in _effects)
                {
                    if (effect.TryGetParameterDescriptor(parameterKey, out descriptor))
                    {
                        return true;
                    }
                }
            }

            descriptor = new();
            return false;
        }

        /// <summary>Reads the descriptor for <paramref name="parameterKey"/> from the effect at <paramref name="effectIndex"/>.</summary>
        public bool TryGetParameterDescriptor(int effectIndex, string parameterKey, out DspParameterDescriptor descriptor)
        {
            if (0 <= effectIndex && effectIndex < _effects.Count && !string.IsNullOrWhiteSpace(parameterKey))
            {
                using ParameterScope parameters = new(this);
                return _effects[effectIndex].TryGetParameterDescriptor(parameterKey, out descriptor);
            }

            descriptor = new();
            return false;
        }

        internal int RefusalIndex(int stage)
        {
            return _distinct[stage];
        }

        internal int FirstControlSlot(int index)
        {
            return Array.IndexOf(_distinct, index);
        }

        internal void IndexControls(int slot)
        {
            ControlIdentity ??= new object();
            if ((0 <= slot ? SlotOrder : ControlOrder) != null)
            {
                return;
            }

            if (0 <= slot)
            {
                object[] slots = new object[Count];
                for (int i = 0; i < Count; ++i)
                {
                    slots[i] = _effects[i].ControlIdentity;
                }

                SlotOrder = slots;
                return;
            }

            // One bit per distinct effect, even if several slots share it.
            int[] indices = new int[Count];
            int count = 0;
            for (int i = 0; i < Count; ++i)
            {
                int first = FindSlot(_effects[i], -1);
                indices[i] = first == i ? count++ : indices[first];
            }

            _distinct = indices;
            object[] order = new object[count];
            for (int i = 0; i < Count; ++i)
            {
                order[RefusalIndex(i)] = _effects[i].ControlIdentity;
            }

            ControlOrder = order;
        }

        internal int FindSlot(DspEffect effect, int hint)
        {
            if (0 <= hint && hint < Count && ReferenceEquals(_effects[hint], effect))
            {
                return hint;
            }

            for (int index = 0; index < Count; ++index)
            {
                if (ReferenceEquals(_effects[index], effect))
                {
                    return index;
                }
            }

            return -1;
        }

        private void EnterParameterScope()
        {
            _ = Interlocked.Increment(ref _parameterDepth);
        }

        private void ExitParameterScope()
        {
            _ = Interlocked.Decrement(ref _parameterDepth);
        }

        private void RequireEditable()
        {
            if (0 < ParameterDepth)
            {
                throw new InvalidOperationException("Wait for the parameter update to finish before editing the chain.");
            }
        }

        internal readonly struct ParameterScope : IDisposable
        {
            private readonly DspChain _chain;

            public ParameterScope(DspChain chain)
            {
                _chain = chain;
                if (chain != null)
                {
                    chain.EnterParameterScope();
                }
            }

            public void Dispose()
            {
                if (_chain != null)
                {
                    _chain.ExitParameterScope();
                }
            }
        }

        /// <summary>Holds the parameter scope of every chain in a set for one batch, as <see cref="ParameterScope"/> holds one chain's.</summary>
        internal readonly struct ParameterScopes : IDisposable
        {
            private readonly DspChain[] _chains;

            public ParameterScopes(DspChain[] chains)
            {
                _chains = chains;
                foreach (DspChain chain in chains)
                {
                    chain.EnterParameterScope();
                }
            }

            public void Dispose()
            {
                // Leave in the reverse of the order entered, as stacked using declarations do.
                for (int index = _chains.Length - 1; 0 <= index; --index)
                {
                    _chains[index].ExitParameterScope();
                }
            }
        }

        /// <summary>A walk over a chain's effects in signal order.</summary>
        /// <remarks>
        /// A struct, so a <see langword="foreach"/> never boxes it, and a coroutine can walk a chain. Two walks are equal
        /// when they are at the same step of the same chain. A walk made with <see langword="new"/> has no chain and walks
        /// nothing.
        /// </remarks>
        public struct Enumerator : IEquatable<Enumerator>
        {
            /// <summary>The effect at the current step.</summary>
            public DspEffect Current => _current;

            private readonly DspChain _chain;
            private readonly int _version;
            private int _index;
            private DspEffect _current;

            internal Enumerator(DspChain chain)
            {
                _chain = chain;
                _version = chain.StructureVersion;
                _index = 0;
                _current = null;
            }

            /// <summary>Steps to the next effect, answering <see langword="false"/> after the last.</summary>
            /// <exception cref="InvalidOperationException">A stage was added or removed since the walk began.</exception>
            public bool MoveNext()
            {
                if (_chain == null)
                {
                    return false;
                }

                if (_chain.StructureVersion != _version)
                {
                    throw new InvalidOperationException("A stage was added or removed while the chain was being walked.");
                }

                if (_chain._effects.Count <= _index)
                {
                    _current = null;
                    return false;
                }

                _current = _chain._effects[_index++];
                return true;
            }

            public bool Equals(Enumerator other)
            {
                return ReferenceEquals(_chain, other._chain) && _version == other._version && _index == other._index;
            }

            public override bool Equals(object obj)
            {
                return obj is Enumerator other && Equals(other);
            }

            public override int GetHashCode()
            {
                DxAudioHashCode hash = new();
                hash.AddReference(_chain);
                hash.Add(_version);
                hash.Add(_index);
                return hash.ToHashCode();
            }
        }
    }
}
