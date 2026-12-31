namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>One chain asset prepared for every block shape one voice or one mix bus can be handed.</summary>
    /// <remarks>
    /// Narrower shapes are prepared too, because a filter block can carry fewer channels than the device: a chain
    /// prepared only for the output layout would pass a mono block through and the sound would play unshaped, which is
    /// the one failure that is invisible by ear until the mix is compared.
    ///
    /// The clear is a generation, not a flag, because a swap races the audio thread: a block that reads a request must
    /// not spend a newer one written while it ran, or the next play would start on the delay line the last one left.
    /// </remarks>
    internal sealed class DspChainSlot : DspPoolSlot, AudioLayout.IStage
    {
        /// <summary>The asset every chain in this slot was built from.</summary>
        public DspChainAsset Asset { get; }

        protected override int ShapeCount => _chains.Length;

        /// <summary>How many channel block shapes this slot has prepared.</summary>
        internal int PreparedShapeCount => _chains.Length;

        /// <summary>How many effects each prepared chain holds.</summary>
        internal int EffectCount => 0 < _chains.Length ? _chains[0].Count : 0;

        private DspChain[] _chains = Array.Empty<DspChain>();
#if UNITY_EDITOR
        private DspEffectAsset[] _meterStages = Array.Empty<DspEffectAsset>();
        private int _meterVersion;
#endif

        public DspChainSlot(DspChainAsset asset)
        {
            Asset = asset;
        }

        private static int CountParameters(DspChain chain)
        {
            int parameters = 0;
            foreach (DspEffect effect in chain)
            {
                parameters += effect.ParameterCount;
            }

            return parameters;
        }

        /// <summary>Builds one chain for every block shape up to <paramref name="shapes" /> channels.</summary>
        public void Prepare(int sampleRate, int blockSize, int shapes)
        {
            // Freshly built effects carry the authored values, so nothing is left to put back.
            ForgetChanges();
            if (Asset == null)
            {
                _chains = Array.Empty<DspChain>();
#if UNITY_EDITOR
                _meterStages = Array.Empty<DspEffectAsset>();
                _meterVersion = 0;
#endif
                return;
            }

#if UNITY_EDITOR
            // Capture stage identity once per slot. Several voices can have prepared different edits of the same asset.
            int slots = Asset.Count;
            _meterStages = new DspEffectAsset[slots];
            int stage = 0;
            for (int slot = 0; slot < slots; ++slot)
            {
                DspEffectAsset effect = Asset.Effects[slot];
                if (effect != null)
                {
                    _meterStages[stage++] = effect;
                }
            }
#endif
            _chains = new DspChain[shapes];
            for (int index = 0; index < shapes; ++index)
            {
                if (Asset == null)
                {
                    _chains = Array.Empty<DspChain>();
#if UNITY_EDITOR
                    _meterStages = Array.Empty<DspEffectAsset>();
                    _meterVersion = 0;
#endif
                    return;
                }

                DspChain chain = Asset.CreateChain();
                _ = chain.TryPrepare(sampleRate, blockSize, index + 1);
                _chains[index] = chain;
            }

            if (0 < shapes)
            {
                ReserveChanges(CountParameters(_chains[0]));
            }

            NoteStructure();
#if UNITY_EDITOR
            _meterVersion = shapes == 0 ? 0 : _chains[0].StructureVersion;
#endif
        }

        /// <summary>The chain prepared for <paramref name="channels" />, or null when that shape is wider than the layout.</summary>
        public DspChain For(int channels)
        {
            if (channels <= 0 || _chains.Length < channels)
            {
                return null;
            }

            return _chains[channels - 1];
        }

        /// <summary>Sets <paramref name="parameterKey" /> on every effect that accepts it, in every prepared block shape.</summary>
        /// <remarks>Main thread only. The slot puts the authored value back when it is next assigned.</remarks>
        public bool TrySetParameter(string parameterKey, float value)
        {
            if (_chains.Length == 0 || string.IsNullOrWhiteSpace(parameterKey) || !AudioMath.IsFinite(value))
            {
                return false;
            }

            bool updated = false;
            int effects = MaxEffectCount();
            for (int effect = 0; effect < effects; ++effect)
            {
                if (SetEveryShape(-1, effect, parameterKey, value))
                {
                    updated = true;
                }
            }

            return updated;
        }

        /// <summary>Sets <paramref name="parameterKey" /> on the effect at <paramref name="effectIndex" />, in every prepared block shape.</summary>
        /// <remarks>Main thread only. The slot puts the authored value back when it is next assigned.</remarks>
        public bool TrySetParameter(int effectIndex, string parameterKey, float value)
        {
            if (_chains.Length == 0 || effectIndex < 0 || MaxEffectCount() <= effectIndex || string.IsNullOrWhiteSpace(parameterKey) || !AudioMath.IsFinite(value))
            {
                return false;
            }

            return SetEveryShape(-1, effectIndex, parameterKey, value);
        }

        /// <summary>Clears every block shape this slot prepared, so a reused voice starts silent at any width.</summary>
        /// <remarks>
        /// A voice can run one block at one width and the next play's first block at another. Resetting only the width
        /// in front of the block would leave every other prepared shape holding the last play's delay line.
        /// </remarks>
        public override void Reset()
        {
            foreach (DspChain chain in _chains)
            {
                chain.Reset();
            }
        }

        protected override void CaptureAuthoredStages()
        {
            int stages = 0 < _chains.Length ? _chains[0].Count : 0;
            BeginAuthoredStages(stages, hasNodes: false);
            for (int effect = 0; effect < stages; ++effect)
            {
                RecordAuthoredStage(effect, -1, effect);
            }
        }

        protected override object ResolveTarget(int shape, int node, int effect)
        {
            if (shape < 0 || _chains.Length <= shape || effect < 0)
            {
                return null;
            }

            DspChain chain = _chains[shape];
            return effect < chain.Count ? chain[effect] : null;
        }

        protected override bool TryReadShape(int shape, int node, int effect, string parameterKey, out float value)
        {
            if (0 <= shape && shape < _chains.Length && _chains[shape].TryGetParameter(effect, parameterKey, out float authored) && AudioMath.IsFinite(authored))
            {
                value = authored;
                return true;
            }

            value = 0f;
            return false;
        }

        protected override bool TryReadTarget(int shape, int node, int effect, object target, string parameterKey, out float value)
        {
            if (0 <= shape && shape < _chains.Length && target is DspEffect stage)
            {
                DspChain chain = _chains[shape];
                int slot = chain.FindSlot(stage, effect);
                if (0 <= slot && chain.TryGetParameter(slot, parameterKey, out float live) && AudioMath.IsFinite(live))
                {
                    value = live;
                    return true;
                }
            }

            value = 0f;
            return false;
        }

        protected override bool TryWriteTarget(int shape, int node, int effect, object target, string parameterKey, float value)
        {
            if (0 <= shape && shape < _chains.Length && target is DspEffect stage)
            {
                DspChain chain = _chains[shape];
                int slot = chain.FindSlot(stage, effect);
                if (0 <= slot)
                {
                    return chain.TrySetParameter(slot, parameterKey, value);
                }
            }

            return false;
        }

        // Stage edits only ever add to a chain's version, so the sum moves whenever any shape changes.
        protected override long ReadStructure()
        {
            long structure = 0L;
            foreach (DspChain chain in _chains)
            {
                structure += chain.StructureVersion;
            }

            return structure;
        }

        protected override bool WriteEveryShape(int node, int effect, string parameterKey, float value)
        {
            bool updated = false;
            foreach (DspChain chain in _chains)
            {
                if (chain.TrySetParameter(effect, parameterKey, value))
                {
                    updated = true;
                }
            }

            return updated;
        }

        private int MaxEffectCount()
        {
            int max = 0;
            foreach (DspChain chain in _chains)
            {
                if (max < chain.Count)
                {
                    max = chain.Count;
                }
            }

            return max;
        }

#if UNITY_EDITOR
        /// <summary>Use only readings that still belong to the authored stages, in order. Empty rows can move.</summary>
        internal DspChain ForMeter(DspChainAsset asset, int channels)
        {
            if (asset == null || Asset != asset)
            {
                return null;
            }

            DspChain chain = For(channels);
            if (chain == null)
            {
                return null;
            }

            int stages = chain.Count;
            if (stages == 0 || chain.StructureVersion != _meterVersion)
            {
                return null;
            }

            int stage = 0;
            int slots = asset.Count;
            for (int slot = 0; slot < slots; ++slot)
            {
                DspEffectAsset effect = asset.Effects[slot];
                if (effect != null)
                {
                    if (stages <= stage || _meterStages.Length <= stage || _meterStages[stage] != effect)
                    {
                        return null;
                    }
                    ++stage;
                }
            }

            return stage == stages ? chain : null;
        }
#endif
    }
}
