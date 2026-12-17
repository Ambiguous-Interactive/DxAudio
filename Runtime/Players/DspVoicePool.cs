namespace WallstopStudios.DxAudio
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Pools prepared <see cref="DspChainSlot" /> and <see cref="DspGraphSlot" /> instances across an
    /// <see cref="SfxPlayer" />'s voices instead of duplicating every cue's DSP assets on every voice host.
    /// </summary>
    /// <remarks>
    /// Active voices borrow slots and return them when playback stops or finishes. Returned slots stay protected by
    /// their 32-bit <see cref="DspPoolSlot.IsBusy" /> audio-thread fence so a slot whose callback is still in flight
    /// is never lent to another voice. Device configuration changes rebuild both idle and active slots into fresh
    /// instances so in-flight audio blocks never observe mutated arrays.
    /// </remarks>
    internal sealed class DspVoicePool
    {
        /// <summary>Number of chain and graph slots currently leased to voices.</summary>
        public int LentCount => _chains.LentCount + _graphs.LentCount;

        /// <summary>Total chain slots currently retained in this pool (lent and idle).</summary>
        public int PreparedChainSlotCount => _chains.TotalSlotCount;

        /// <summary>Total graph slots currently retained in this pool (lent and idle).</summary>
        public int PreparedGraphSlotCount => _graphs.TotalSlotCount;

        /// <summary>Total prepared per-channel <see cref="DspChain" /> instances across all pooled chain slots.</summary>
        public int PreparedChainInstanceCount => _chains.Sum(static slot => slot.PreparedShapeCount);

        /// <summary>Total prepared per-channel <see cref="DspGraph" /> instances across all pooled graph slots.</summary>
        public int PreparedGraphInstanceCount => _graphs.Sum(static slot => slot.PreparedShapeCount);

        /// <summary>The output channel count this pool prepares for.</summary>
        public int ChannelCount => _layout.Channels;

        internal int ConfigurationVersion => _layout.Version;

        private readonly AudioLayout _layout = new();
        private DspSlotPool<DspChainAsset, DspChainSlot> _chains = new();
        private DspSlotPool<DspGraphAsset, DspGraphSlot> _graphs = new();

        private static void DetachAll(AudioFilterHost[] hosts, DspChainSlot[] voiceChainSlots, DspGraphSlot[] voiceGraphSlots)
        {
            if (hosts == null)
            {
                return;
            }

            int count = hosts.Length;
            for (int index = 0; index < count; ++index)
            {
                AudioFilterHost host = hosts[index];
                if (host != null)
                {
                    host.DetachExternalSlots();
                }

                if (voiceChainSlots != null && index < voiceChainSlots.Length)
                {
                    voiceChainSlots[index] = null;
                }

                if (voiceGraphSlots != null && index < voiceGraphSlots.Length)
                {
                    voiceGraphSlots[index] = null;
                }
            }
        }

        /// <summary>Whether at least one prepared chain slot exists for <paramref name="asset" />.</summary>
        public bool IsPrepared(DspChainAsset asset)
        {
            return asset != null && _chains.ContainsKey(asset);
        }

        /// <summary>Whether at least one prepared graph slot exists for <paramref name="asset" />.</summary>
        public bool IsPrepared(DspGraphAsset asset)
        {
            return asset != null && _graphs.ContainsKey(asset);
        }

        /// <summary>Number of prepared slots retained for <paramref name="asset" />.</summary>
        public int GetPreparedSlotCount(DspChainAsset asset)
        {
            return asset != null ? _chains.GetSlotCount(asset) : 0;
        }

        /// <summary>Number of prepared slots retained for <paramref name="asset" />.</summary>
        public int GetPreparedSlotCount(DspGraphAsset asset)
        {
            return asset != null ? _graphs.GetSlotCount(asset) : 0;
        }

        /// <summary>Whether the pool's prepared layout still matches the active audio device.</summary>
        public bool MatchesDevice()
        {
            return (_layout.SampleRate == 0 && _chains.TotalSlotCount == 0 && _graphs.TotalSlotCount == 0) || _layout.MatchesDevice();
        }

        /// <summary>Ensures at least <paramref name="targetCount" /> prepared slots exist for <paramref name="asset" />.</summary>
        public bool WarmChain(DspChainAsset asset, int targetCount)
        {
            if (asset == null || targetCount <= 0)
            {
                return false;
            }

            int existing = _chains.GetSlotCount(asset);
            for (int index = existing; index < targetCount; ++index)
            {
                DspChainSlot slot = new(asset);
                _layout.Prepare(slot);
                if (asset == null)
                {
                    _chains.RemoveBucket(asset);
                    return false;
                }

                _chains.AddWarmed(asset, slot);
            }

            return true;
        }

        /// <summary>Ensures at least <paramref name="targetCount" /> prepared slots exist for <paramref name="asset" />.</summary>
        public bool WarmGraph(DspGraphAsset asset, int targetCount)
        {
            if (asset == null || targetCount <= 0)
            {
                return false;
            }

            int existing = _graphs.GetSlotCount(asset);
            for (int index = existing; index < targetCount; ++index)
            {
                DspGraphSlot slot = new(asset);
                _layout.Prepare(slot);
                if (asset == null)
                {
                    _graphs.RemoveBucket(asset);
                    return false;
                }

                _graphs.AddWarmed(asset, slot);
            }

            return true;
        }

        /// <summary>Rents an available, non-busy prepared chain slot without allocating.</summary>
        public bool TryRentChain(DspChainAsset asset, out DspChainSlot slot)
        {
            if (asset == null)
            {
                slot = null;
                return false;
            }

            return _chains.TryRent(asset, out slot);
        }

        /// <summary>Rents an available, non-busy prepared graph slot without allocating.</summary>
        public bool TryRentGraph(DspGraphAsset asset, out DspGraphSlot slot)
        {
            if (asset == null)
            {
                slot = null;
                return false;
            }

            return _graphs.TryRent(asset, out slot);
        }

        /// <summary>Prepares one fresh chain slot on demand and marks it leased.</summary>
        public DspChainSlot CreateAndRentChain(DspChainAsset asset)
        {
            if (asset == null)
            {
                return null;
            }

            DspChainSlot slot = new(asset);
            _layout.Prepare(slot);
            if (asset == null)
            {
                _chains.RemoveBucket(asset);
                return null;
            }

            _chains.AddLent(asset, slot);
            return slot;
        }

        /// <summary>Prepares one fresh graph slot on demand and marks it leased.</summary>
        public DspGraphSlot CreateAndRentGraph(DspGraphAsset asset)
        {
            if (asset == null)
            {
                return null;
            }

            DspGraphSlot slot = new(asset);
            _layout.Prepare(slot);
            if (asset == null)
            {
                _graphs.RemoveBucket(asset);
                return null;
            }

            _graphs.AddLent(asset, slot);
            return slot;
        }

        /// <summary>Returns a leased chain slot to the pool without allocating.</summary>
        public void ReturnChain(DspChainSlot slot)
        {
            _chains.Return(slot);
        }

        /// <summary>Returns a leased graph slot to the pool without allocating.</summary>
        public void ReturnGraph(DspGraphSlot slot)
        {
            _graphs.Return(slot);
        }

        /// <summary>Drops all pooled slots, invalidates prior lease generations, and invalidates cached device figures.</summary>
        public void Clear()
        {
            _chains.Clear();
            _graphs.Clear();
            _layout.Invalidate();
        }

        /// <summary>
        /// Re-prepares every pooled and active slot into fresh instances for the current audio device layout, then
        /// atomically swaps active voice hosts so audio blocks in flight keep reading their previous slots safely.
        /// </summary>
        public void Rebuild(AudioFilterHost[] hosts, DspChainSlot[] voiceChainSlots, DspGraphSlot[] voiceGraphSlots)
        {
            List<(DspChainAsset Key, int Count)> chainBuckets = new();
            _chains.CopySnapshot(chainBuckets);

            List<(DspGraphAsset Key, int Count)> graphBuckets = new();
            _graphs.CopySnapshot(graphBuckets);

            int hostCount = hosts != null ? hosts.Length : 0;
            DspChainAsset[] activeChains = hostCount == 0 ? Array.Empty<DspChainAsset>() : new DspChainAsset[hostCount];
            DspGraphAsset[] activeGraphs = hostCount == 0 ? Array.Empty<DspGraphAsset>() : new DspGraphAsset[hostCount];
            for (int index = 0; index < hostCount; ++index)
            {
                if (hosts[index] == null)
                {
                    continue;
                }

                if (voiceChainSlots != null && index < voiceChainSlots.Length)
                {
                    DspChainSlot currentChain = voiceChainSlots[index];
                    if (currentChain != null && currentChain.Asset != null)
                    {
                        activeChains[index] = currentChain.Asset;
                    }
                }

                if (voiceGraphSlots != null && index < voiceGraphSlots.Length)
                {
                    DspGraphSlot currentGraph = voiceGraphSlots[index];
                    if (currentGraph != null && currentGraph.Asset != null)
                    {
                        activeGraphs[index] = currentGraph.Asset;
                    }
                }
            }

            try
            {
                _layout.Rebuild(() => RebuildPass(chainBuckets, graphBuckets, hosts, activeChains, activeGraphs, voiceChainSlots, voiceGraphSlots));
            }
            catch
            {
                DetachAll(hosts, voiceChainSlots, voiceGraphSlots);
                Clear();
                throw;
            }
        }

        private void RebuildPass(
            List<(DspChainAsset Key, int Count)> chainBuckets,
            List<(DspGraphAsset Key, int Count)> graphBuckets,
            AudioFilterHost[] hosts,
            DspChainAsset[] activeChains,
            DspGraphAsset[] activeGraphs,
            DspChainSlot[] voiceChainSlots,
            DspGraphSlot[] voiceGraphSlots
        )
        {
            int passVersion = _layout.Version;
            int sampleRate = _layout.SampleRate;
            int blockSize = _layout.BlockSize;
            int channels = _layout.Channels;

            DspSlotPool<DspChainAsset, DspChainSlot> rebuiltChains = new();
            foreach ((DspChainAsset asset, int count) in chainBuckets)
            {
                if (asset == null)
                {
                    continue;
                }

                for (int index = 0; index < count; ++index)
                {
                    DspChainSlot slot = new(asset);
                    slot.Prepare(sampleRate, blockSize, channels);
                    if (passVersion != _layout.Version)
                    {
                        return;
                    }

                    if (asset == null)
                    {
                        rebuiltChains.RemoveBucket(asset);
                        break;
                    }

                    rebuiltChains.AddWarmed(asset, slot);
                }
            }

            DspSlotPool<DspGraphAsset, DspGraphSlot> rebuiltGraphs = new();
            foreach ((DspGraphAsset asset, int count) in graphBuckets)
            {
                if (asset == null)
                {
                    continue;
                }

                for (int index = 0; index < count; ++index)
                {
                    DspGraphSlot slot = new(asset);
                    slot.Prepare(sampleRate, blockSize, channels);
                    if (passVersion != _layout.Version)
                    {
                        return;
                    }

                    if (asset == null)
                    {
                        rebuiltGraphs.RemoveBucket(asset);
                        break;
                    }

                    rebuiltGraphs.AddWarmed(asset, slot);
                }
            }

            int hostCount = hosts != null ? hosts.Length : 0;
            DspChainSlot[] nextChains = hostCount == 0 ? Array.Empty<DspChainSlot>() : new DspChainSlot[hostCount];
            DspGraphSlot[] nextGraphs = hostCount == 0 ? Array.Empty<DspGraphSlot>() : new DspGraphSlot[hostCount];
            for (int index = 0; index < hostCount; ++index)
            {
                if (hosts[index] == null)
                {
                    continue;
                }

                DspChainAsset chainAsset = activeChains[index];
                if (chainAsset != null)
                {
                    if (!rebuiltChains.TryRent(chainAsset, out DspChainSlot replacement))
                    {
                        replacement = new DspChainSlot(chainAsset);
                        replacement.Prepare(sampleRate, blockSize, channels);
                        if (passVersion != _layout.Version)
                        {
                            return;
                        }

                        if (chainAsset != null)
                        {
                            rebuiltChains.AddLent(chainAsset, replacement);
                        }
                        else
                        {
                            replacement = null;
                        }
                    }

                    nextChains[index] = replacement;
                }

                DspGraphAsset graphAsset = activeGraphs[index];
                if (graphAsset != null)
                {
                    if (!rebuiltGraphs.TryRent(graphAsset, out DspGraphSlot replacement))
                    {
                        replacement = new DspGraphSlot(graphAsset);
                        replacement.Prepare(sampleRate, blockSize, channels);
                        if (passVersion != _layout.Version)
                        {
                            return;
                        }

                        if (graphAsset != null)
                        {
                            rebuiltGraphs.AddLent(graphAsset, replacement);
                        }
                        else
                        {
                            replacement = null;
                        }
                    }

                    nextGraphs[index] = replacement;
                }
            }

            _chains.Clear();
            _graphs.Clear();
            _chains = rebuiltChains;
            _graphs = rebuiltGraphs;

            for (int index = 0; index < hostCount; ++index)
            {
                AudioFilterHost host = hosts[index];
                DspChainSlot nextChain = nextChains[index];
                DspGraphSlot nextGraph = nextGraphs[index];
                if (host != null)
                {
                    // A factory may have stopped a voice during rebuild; return any slot that voice no longer holds.
                    bool keepChain = voiceChainSlots != null && index < voiceChainSlots.Length && voiceChainSlots[index] != null;
                    bool keepGraph = voiceGraphSlots != null && index < voiceGraphSlots.Length && voiceGraphSlots[index] != null;
                    if (!keepChain && nextChain != null)
                    {
                        _chains.Return(nextChain);
                        nextChain = null;
                    }

                    if (!keepGraph && nextGraph != null)
                    {
                        _graphs.Return(nextGraph);
                        nextGraph = null;
                    }

                    if (voiceChainSlots != null && index < voiceChainSlots.Length)
                    {
                        voiceChainSlots[index] = nextChain;
                    }

                    if (voiceGraphSlots != null && index < voiceGraphSlots.Length)
                    {
                        voiceGraphSlots[index] = nextGraph;
                    }

                    host.ReplaceExternalSlots(nextChain, nextGraph);
                }
                else
                {
                    if (nextChain != null)
                    {
                        _chains.Return(nextChain);
                    }

                    if (nextGraph != null)
                    {
                        _graphs.Return(nextGraph);
                    }

                    if (voiceChainSlots != null && index < voiceChainSlots.Length)
                    {
                        voiceChainSlots[index] = null;
                    }

                    if (voiceGraphSlots != null && index < voiceGraphSlots.Length)
                    {
                        voiceGraphSlots[index] = null;
                    }
                }
            }
        }
    }
}
