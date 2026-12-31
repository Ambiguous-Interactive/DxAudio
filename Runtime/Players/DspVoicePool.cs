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

        private static void DetachAll(AudioFilterHost[] hosts, DspChainSlot[] voiceChainSlots, DspChainSlot[] voicePlayChainSlots, DspGraphSlot[] voiceGraphSlots)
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

                Forget(voiceChainSlots, index);
                Forget(voicePlayChainSlots, index);
                Forget(voiceGraphSlots, index);
            }
        }

        private static void Forget<TSlot>(TSlot[] leases, int index)
            where TSlot : class
        {
            if (leases != null && index < leases.Length)
            {
                leases[index] = null;
            }
        }

        /// <summary>The chain asset each live voice holds in <paramref name="leases" />, or null.</summary>
        private static DspChainAsset[] HeldChains(AudioFilterHost[] hosts, DspChainSlot[] leases)
        {
            int hostCount = hosts != null ? hosts.Length : 0;
            DspChainAsset[] held = hostCount == 0 ? Array.Empty<DspChainAsset>() : new DspChainAsset[hostCount];
            for (int index = 0; index < hostCount; ++index)
            {
                DspChainSlot lease = hosts[index] != null && leases != null && index < leases.Length ? leases[index] : null;
                if (lease != null && lease.Asset != null)
                {
                    held[index] = lease.Asset;
                }
            }

            return held;
        }

        private static TSlot[] HeldSlots<TSlot>(AudioFilterHost[] hosts, TSlot[] leases)
            where TSlot : DspPoolSlot
        {
            int hostCount = hosts != null ? hosts.Length : 0;
            TSlot[] held = hostCount == 0 ? Array.Empty<TSlot>() : new TSlot[hostCount];
            for (int index = 0; index < hostCount; ++index)
            {
                if (hosts[index] != null && leases != null && index < leases.Length)
                {
                    held[index] = leases[index];
                }
            }

            return held;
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
        /// <remarks>A voice's play-chain insert rents from the chain slots, so it is rebuilt with them.</remarks>
        public void Rebuild(AudioFilterHost[] hosts, DspChainSlot[] voiceChainSlots, DspChainSlot[] voicePlayChainSlots, DspGraphSlot[] voiceGraphSlots)
        {
            List<(DspChainAsset Key, int Count)> chainBuckets = new();
            _chains.CopySnapshot(chainBuckets);

            List<(DspGraphAsset Key, int Count)> graphBuckets = new();
            _graphs.CopySnapshot(graphBuckets);

            int hostCount = hosts != null ? hosts.Length : 0;
            DspChainSlot[] previousChains = HeldSlots(hosts, voiceChainSlots);
            DspChainSlot[] previousPlayChains = HeldSlots(hosts, voicePlayChainSlots);
            DspGraphSlot[] previousGraphs = HeldSlots(hosts, voiceGraphSlots);
            DspChainAsset[] activeChains = HeldChains(hosts, voiceChainSlots);
            DspChainAsset[] activePlayChains = HeldChains(hosts, voicePlayChainSlots);
            DspGraphAsset[] activeGraphs = hostCount == 0 ? Array.Empty<DspGraphAsset>() : new DspGraphAsset[hostCount];
            for (int index = 0; index < hostCount; ++index)
            {
                if (hosts[index] == null)
                {
                    continue;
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
                _layout.Rebuild(() =>
                    RebuildPass(
                        chainBuckets,
                        graphBuckets,
                        hosts,
                        previousChains,
                        previousPlayChains,
                        previousGraphs,
                        activeChains,
                        activePlayChains,
                        activeGraphs,
                        voiceChainSlots,
                        voicePlayChainSlots,
                        voiceGraphSlots
                    )
                );
            }
            catch
            {
                DetachAll(hosts, voiceChainSlots, voicePlayChainSlots, voiceGraphSlots);
                Clear();
                throw;
            }
        }

        private void RebuildPass(
            List<(DspChainAsset Key, int Count)> chainBuckets,
            List<(DspGraphAsset Key, int Count)> graphBuckets,
            AudioFilterHost[] hosts,
            DspChainSlot[] previousChains,
            DspChainSlot[] previousPlayChains,
            DspGraphSlot[] previousGraphs,
            DspChainAsset[] activeChains,
            DspChainAsset[] activePlayChains,
            DspGraphAsset[] activeGraphs,
            DspChainSlot[] voiceChainSlots,
            DspChainSlot[] voicePlayChainSlots,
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
            DspChainSlot[] nextPlayChains = hostCount == 0 ? Array.Empty<DspChainSlot>() : new DspChainSlot[hostCount];
            DspGraphSlot[] nextGraphs = hostCount == 0 ? Array.Empty<DspGraphSlot>() : new DspGraphSlot[hostCount];
            for (int index = 0; index < hostCount; ++index)
            {
                if (hosts[index] == null)
                {
                    continue;
                }

                if (
                    !TryRentRebuilt(rebuiltChains, activeChains[index], passVersion, out nextChains[index])
                    || !TryRentRebuilt(rebuiltChains, activePlayChains[index], passVersion, out nextPlayChains[index])
                )
                {
                    return;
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

            /*
                Replay live parameter changes onto freshly built slots before mutating pool or host state. If a custom
                effect parameter setter triggers another layout change, abort cleanly so AudioLayout.Rebuild retries
                from the untouched live slots. If a setter modifies a source slot mid-copy, re-sync that replacement
                before publication so no accepted live change is lost.
            */
            const int MaxCopyPasses = 4;
            int[] chainVersions = new int[hostCount];
            int[] playChainVersions = new int[hostCount];
            int[] graphVersions = new int[hostCount];
            bool stillMutated = false;
            for (int copyPass = 0; copyPass < MaxCopyPasses; ++copyPass)
            {
                bool resync = 0 < copyPass;
                bool copiedAny = false;
                for (int index = 0; index < hostCount; ++index)
                {
                    AudioFilterHost host = hosts[index];
                    if (host == null)
                    {
                        continue;
                    }

                    DspChainSlot previousChain = index < previousChains.Length ? previousChains[index] : null;
                    DspChainSlot currentChain = voiceChainSlots != null && index < voiceChainSlots.Length ? voiceChainSlots[index] : null;
                    DspChainSlot nextChain = nextChains[index];
                    if (
                        nextChain != null
                        && ReferenceEquals(currentChain, previousChain)
                        && previousChain != null
                        && previousChain.Asset != null
                        && previousChain.Asset == nextChain.Asset
                        && (!resync || chainVersions[index] != previousChain.ChangeVersion)
                    )
                    {
                        chainVersions[index] = previousChain.ChangeVersion;
                        if (resync)
                        {
                            nextChain.RestoreAuthoredParameters();
                            if (passVersion != _layout.Version)
                            {
                                return;
                            }
                        }

                        previousChain.CopyLiveChangesTo(nextChain);
                        copiedAny = true;
                        if (passVersion != _layout.Version)
                        {
                            return;
                        }
                    }

                    DspChainSlot previousPlayChain = index < previousPlayChains.Length ? previousPlayChains[index] : null;
                    DspChainSlot currentPlayChain = voicePlayChainSlots != null && index < voicePlayChainSlots.Length ? voicePlayChainSlots[index] : null;
                    DspChainSlot nextPlayChain = nextPlayChains[index];
                    if (
                        nextPlayChain != null
                        && ReferenceEquals(currentPlayChain, previousPlayChain)
                        && previousPlayChain != null
                        && previousPlayChain.Asset != null
                        && previousPlayChain.Asset == nextPlayChain.Asset
                        && (!resync || playChainVersions[index] != previousPlayChain.ChangeVersion)
                    )
                    {
                        playChainVersions[index] = previousPlayChain.ChangeVersion;
                        if (resync)
                        {
                            nextPlayChain.RestoreAuthoredParameters();
                            if (passVersion != _layout.Version)
                            {
                                return;
                            }
                        }

                        previousPlayChain.CopyLiveChangesTo(nextPlayChain);
                        copiedAny = true;
                        if (passVersion != _layout.Version)
                        {
                            return;
                        }
                    }

                    DspGraphSlot previousGraph = index < previousGraphs.Length ? previousGraphs[index] : null;
                    DspGraphSlot currentGraph = voiceGraphSlots != null && index < voiceGraphSlots.Length ? voiceGraphSlots[index] : null;
                    DspGraphSlot nextGraph = nextGraphs[index];
                    if (
                        nextGraph != null
                        && ReferenceEquals(currentGraph, previousGraph)
                        && previousGraph != null
                        && previousGraph.Asset != null
                        && previousGraph.Asset == nextGraph.Asset
                        && (!resync || graphVersions[index] != previousGraph.ChangeVersion)
                    )
                    {
                        graphVersions[index] = previousGraph.ChangeVersion;
                        if (resync)
                        {
                            nextGraph.RestoreAuthoredParameters();
                            if (passVersion != _layout.Version)
                            {
                                return;
                            }
                        }

                        previousGraph.CopyLiveChangesTo(nextGraph);
                        copiedAny = true;
                        if (passVersion != _layout.Version)
                        {
                            return;
                        }
                    }
                }

                if (!copiedAny)
                {
                    stillMutated = false;
                    break;
                }

                bool mutated = false;
                for (int index = 0; index < hostCount; ++index)
                {
                    if (hosts[index] == null)
                    {
                        continue;
                    }

                    DspChainSlot previousChain = index < previousChains.Length ? previousChains[index] : null;
                    if (
                        previousChain != null
                        && voiceChainSlots != null
                        && index < voiceChainSlots.Length
                        && ReferenceEquals(voiceChainSlots[index], previousChain)
                        && chainVersions[index] != previousChain.ChangeVersion
                    )
                    {
                        mutated = true;
                        break;
                    }

                    DspChainSlot previousPlayChain = index < previousPlayChains.Length ? previousPlayChains[index] : null;
                    if (
                        previousPlayChain != null
                        && voicePlayChainSlots != null
                        && index < voicePlayChainSlots.Length
                        && ReferenceEquals(voicePlayChainSlots[index], previousPlayChain)
                        && playChainVersions[index] != previousPlayChain.ChangeVersion
                    )
                    {
                        mutated = true;
                        break;
                    }

                    DspGraphSlot previousGraph = index < previousGraphs.Length ? previousGraphs[index] : null;
                    if (
                        previousGraph != null
                        && voiceGraphSlots != null
                        && index < voiceGraphSlots.Length
                        && ReferenceEquals(voiceGraphSlots[index], previousGraph)
                        && graphVersions[index] != previousGraph.ChangeVersion
                    )
                    {
                        mutated = true;
                        break;
                    }
                }

                stillMutated = mutated;
                if (!mutated)
                {
                    break;
                }
            }

            if (stillMutated)
            {
                return;
            }

            _chains.Clear();
            _graphs.Clear();
            _chains = rebuiltChains;
            _graphs = rebuiltGraphs;

            for (int index = 0; index < hostCount; ++index)
            {
                AudioFilterHost host = hosts[index];
                // A factory may have stopped a voice during rebuild; return any slot that voice no longer holds.
                bool live = host != null;
                DspChainSlot nextChain = KeepChain(voiceChainSlots, index, nextChains[index], live);
                DspChainSlot nextPlayChain = KeepChain(voicePlayChainSlots, index, nextPlayChains[index], live);
                DspGraphSlot nextGraph = nextGraphs[index];
                bool keepGraph = live && voiceGraphSlots != null && index < voiceGraphSlots.Length && voiceGraphSlots[index] != null;
                if (!keepGraph && nextGraph != null)
                {
                    _graphs.Return(nextGraph);
                    nextGraph = null;
                }

                if (voiceGraphSlots != null && index < voiceGraphSlots.Length)
                {
                    voiceGraphSlots[index] = nextGraph;
                }

                if (live)
                {
                    host.ReplaceExternalSlots(nextChain, nextPlayChain, nextGraph);
                }
            }
        }

        /// <summary>Rents a rebuilt slot for a voice that held <paramref name="asset" />, preparing one if none is idle.</summary>
        /// <returns><see langword="false" /> when a factory moved the layout on, so the pass must stop.</returns>
        private bool TryRentRebuilt(DspSlotPool<DspChainAsset, DspChainSlot> rebuilt, DspChainAsset asset, int passVersion, out DspChainSlot replacement)
        {
            if (asset == null)
            {
                replacement = null;
                return true;
            }

            if (rebuilt.TryRent(asset, out DspChainSlot rented))
            {
                replacement = rented;
                return true;
            }

            DspChainSlot prepared = new(asset);
            prepared.Prepare(_layout.SampleRate, _layout.BlockSize, _layout.Channels);
            if (passVersion != _layout.Version)
            {
                replacement = null;
                return false;
            }

            if (asset == null)
            {
                replacement = null;
                return true;
            }

            rebuilt.AddLent(asset, prepared);
            replacement = prepared;
            return true;
        }

        /// <summary>Stores <paramref name="next" /> as the voice's lease, or returns it when the voice no longer holds one.</summary>
        private DspChainSlot KeepChain(DspChainSlot[] leases, int index, DspChainSlot next, bool live)
        {
            bool held = live && leases != null && index < leases.Length && leases[index] != null;
            if (!held && next != null)
            {
                _chains.Return(next);
                next = null;
            }

            if (leases != null && index < leases.Length)
            {
                leases[index] = next;
            }

            return next;
        }
    }
}
