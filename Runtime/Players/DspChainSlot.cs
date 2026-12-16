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
    internal sealed class DspChainSlot : AudioLayout.IStage
    {
        /// <summary>The asset every chain in this slot was built from.</summary>
        public DspChainAsset Asset { get; }

        /// <summary>The play that last asked for a clear. Written on the main thread only.</summary>
        public int ClearGeneration;

        /// <summary>The generation this slot has already cleared for. Written on the audio thread only.</summary>
        public int ClearedGeneration;

        private DspChain[] _chains = Array.Empty<DspChain>();
#if UNITY_EDITOR
        private DspEffectAsset[] _meterStages = Array.Empty<DspEffectAsset>();
        private int _meterVersion;
#endif

        public DspChainSlot(DspChainAsset asset)
        {
            Asset = asset;
        }

        /// <summary>Asks for this slot to be cleared before it next processes a block.</summary>
        public void RequestClear()
        {
            ++ClearGeneration;
        }

        /// <summary>Whether a clear is owed to this slot, recording it as taken when one is.</summary>
        public bool ClearBeforeNextBlock()
        {
            int requested = ClearGeneration;
            if (ClearedGeneration == requested)
            {
                return false;
            }

            ClearedGeneration = requested;
            return true;
        }

        /// <summary>Builds one chain for every block shape up to <paramref name="shapes" /> channels.</summary>
        public void Prepare(int sampleRate, int blockSize, int shapes)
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

        /// <summary>Clears every block shape this slot prepared, so a reused voice starts silent at any width.</summary>
        /// <remarks>
        /// A voice can run one block at one width and the next play's first block at another. Resetting only the width
        /// in front of the block would leave every other prepared shape holding the last play's delay line.
        /// </remarks>
        public void Reset()
        {
            foreach (DspChain chain in _chains)
            {
                chain.Reset();
            }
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
