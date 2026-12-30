namespace WallstopStudios.DxAudio
{
    using System.Collections.Generic;
    using UnityEngine;

    /// <summary>Runs a chain on the final mix of every source, on the object that carries the AudioListener.</summary>
    /// <remarks>
    /// Keep every AudioSource on a separate object from the listener. A local source can take over the callback
    /// and leave the other voices outside the bus. A filter on a dedicated listener receives their sum. The bus
    /// on <see cref="AudioFilterHost" /> runs once per voice, so two voices under the ceiling can sum above it.
    ///
    /// A mix bus adds no buffering of its own. It shapes the block Unity gives it in place, so the only delay is the
    /// one its chain reports, and only effects with a lookahead or a window report any.
    ///
    /// A mix bus shapes every source in the scene, including ones this package does not play. That is what makes it a
    /// master stage; use the per-voice bus for shaping one player.
    /// </remarks>
    [DisallowMultipleComponent]
    [Icon("Packages/com.wallstop-studios.dxaudio/Editor/Icons/DxAudio.png")]
    [AddComponentMenu("Wallstop Studios/DxAudio/Audio Mix Bus")]
    public sealed class AudioMixBus : MonoBehaviour
    {
        /// <summary>The chain this bus runs, or null when it passes the mix through.</summary>
        /// <remarks>
        /// Assigning another asset selects that asset's prepared chain and clears it at the next block, never here: the
        /// audio thread may be inside a block on the old chain. Assigning the asset that already runs does nothing, so
        /// a game can set the same bus every scene without restarting a compressor's release.
        /// </remarks>
        public DspChainAsset Chain
        {
            get => _chain;
            set
            {
                if (!_selection.Active && _chain == value && (_running == null) == (value == null))
                {
                    return;
                }
                Select(value);
            }
        }

        /// <summary>The chain running now, for a test or an inspector reading a stage. Null is a pass-through.</summary>
        public DspChain LiveChain => _running != null ? _running.For(ReadingChannels) : null;

        /// <summary>The delay the running chain adds, in samples.</summary>
        public int LatencySamples
        {
            get
            {
                DspChain chain = LiveChain;
                return chain != null ? chain.LatencySamples : 0;
            }
        }

        /// <summary>How far the running chain holds the mix down now, in decibels; zero is untouched.</summary>
        public float GainReductionDecibels
        {
            get
            {
                DspChain chain = LiveChain;
                return chain != null ? chain.GainReductionDecibels : 0f;
            }
        }

        /// <summary>The output channel count this bus prepares for; every narrower block also runs.</summary>
        public int ChannelCount => _layout.Channels;

        /// <summary>How many blocks no prepared chain ran. A diagnostic; zero is healthy.</summary>
        public int SkippedBlocks => _skippedBlocks;

        /// <summary>Whether this object also carries the AudioListener a mix bus needs to receive the mix.</summary>
        public bool IsOnListener => TryGetComponent<AudioListener>(out _);

        /// <summary>The sample rate every slot here was prepared with, for a test that checks a device change.</summary>
        internal int PreparedSampleRate => _layout.SampleRate;

        /// <summary>The block shape a reading describes: the last block run, or the output layout before any block.</summary>
        private int ReadingChannels => 0 < _liveChannels ? _liveChannels : _layout.Channels;

        [SerializeField]
        [Tooltip("The chain this bus runs on the final mix, after Unity sums every source. Use a listener object without an AudioSource.")]
        private DspChainAsset _chain;

        private readonly AudioLayout _layout = new();
        private readonly List<DspChainSlot> _slots = new();

        // Written on the main thread, read on the audio thread. Volatile makes a swap visible to the next block.
        private volatile DspChainSlot _running;
        private DspChainSlot _rebuilding;
        private DspChainSlot _carry;
        private int _liveChannels;
        private AudioLayout.Selection<DspChainAsset> _selection;
        private int _skippedBlocks;

#if UNITY_EDITOR
        private volatile StereoPeakTap _peakTap;
#endif

        /// <summary>Prepares <paramref name="asset" />'s chain now, so the first block that meets it allocates nothing.</summary>
        public void Warm(DspChainAsset asset)
        {
            Select(asset, warm: true);
        }

        /// <summary>Whether <paramref name="asset" />'s chain is prepared here, so a switch to it cannot allocate.</summary>
        public bool IsPrepared(DspChainAsset asset)
        {
            if (asset == null)
            {
                return false;
            }

            foreach (DspChainSlot slot in _slots)
            {
                if (slot.Asset == asset)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>Sets <paramref name="parameterKey" /> on every effect of the running <see cref="Chain" /> that accepts it.</summary>
        /// <remarks>
        /// Every prepared block shape takes the value, so a narrower block sounds the same. The change lasts while this
        /// chain runs: assigning the same asset again keeps it, and a chain that is selected again after another one ran
        /// starts from its authored values. A change of audio configuration, such as a new device, rebuilds the chain from
        /// its asset and carries the live change into every new shape while keeping the authored value for a later
        /// selection. Main thread only.
        /// </remarks>
        /// <returns><see langword="false" /> when no chain runs, no effect accepts the key, or the value is not finite.</returns>
        public bool TrySetParameter(string parameterKey, float value)
        {
            DspChainSlot slot = _running;
            return slot != null && slot.TrySetParameter(parameterKey, value);
        }

        /// <summary>Sets <paramref name="parameterKey" /> on the effect at <paramref name="effectIndex" /> of the running <see cref="Chain" />.</summary>
        /// <remarks>Works as <see cref="TrySetParameter(string, float)" /> does, on one effect.</remarks>
        public bool TrySetParameter(int effectIndex, string parameterKey, float value)
        {
            DspChainSlot slot = _running;
            return slot != null && slot.TrySetParameter(effectIndex, parameterKey, value);
        }

        /// <summary>Runs <paramref name="buffer" /> through the chain in place.</summary>
        /// <remarks>
        /// This is the entry point a test drives: it is what <c>OnAudioFilterRead</c> calls. A block no prepared
        /// chain matches passes through and counts in <see cref="SkippedBlocks" />, so a bypass is visible at run time.
        /// </remarks>
        public void ProcessBuffer(float[] buffer, int channels)
        {
            if (buffer == null)
            {
                return;
            }

            DspChainSlot slot = _running;
            DspChain chain = slot != null ? slot.For(channels) : null;
            if (chain != null)
            {
#if UNITY_EDITOR
                using MixMonitorPerformanceCapture.DspScope measurement = MixMonitorPerformanceCapture.MeasureDsp();
#endif
                _liveChannels = channels;
                if (slot.ClearBeforeNextBlock())
                {
                    slot.Reset();
                }

                chain.Process(buffer, 0, buffer.Length, channels);
            }
            else if (slot != null)
            {
                ++_skippedBlocks;
            }

#if UNITY_EDITOR
            _peakTap?.Observe(buffer, channels);
#endif
        }

        /// <summary>Reads the serialized chain and prepares it. This is what <see cref="Awake" /> runs.</summary>
        /// <remarks>
        /// It does not go through the <see cref="Chain" /> setter, because that setter treats the asset already stored
        /// as a no-op: an object loaded with a chain would otherwise never prepare it.
        /// </remarks>
        internal void Initialize()
        {
            _layout.Refresh();
            Select(_chain);
        }

        /// <summary>Re-prepares the selected chain for a new output rate or layout. Runs on the main thread.</summary>
        /// <remarks>
        /// A chain's delay lines are sized from the sample rate, so a device change leaves the prepared chain wrong
        /// until this runs. The old slot stays alive for the block in flight and is dropped after it.
        /// </remarks>
        internal void OnAudioConfigurationChanged(bool deviceChanged)
        {
            bool outer = !_layout.Rebuilding;
            if (outer)
            {
                _rebuilding = _running;
            }

            try
            {
                _layout.Rebuild(Rebuild);
            }
            catch
            {
                _slots.Clear();
                _running = null;
                throw;
            }
            finally
            {
                if (outer)
                {
                    _rebuilding = null;
                }
#if UNITY_EDITOR
                if (!_layout.Rebuilding)
                {
                    _peakTap?.SetSampleRate(_layout.SampleRate);
                }
#endif
            }
        }

#if UNITY_EDITOR
        internal DspChain MeterChain(DspChainAsset asset)
        {
            return _running?.ForMeter(asset, ReadingChannels);
        }

        // The editor owns attachment and reads. The audio thread can finish a block on a detached tap.
        internal bool TryAttachPeakTap(out StereoPeakTap tap)
        {
            if (_peakTap != null)
            {
                tap = null;
                return false;
            }

            _layout.Refresh();
            StereoPeakTap attached = new(_layout.SampleRate);
            _peakTap = attached;
            tap = attached;
            return true;
        }

        internal void DetachPeakTap(StereoPeakTap tap)
        {
            if (tap != null && _peakTap == tap)
            {
                // A callback can have read this tap before the editor removes it.
                tap.AuditionGain = 1f;
                _peakTap = null;
            }
        }
#endif

        private void Rebuild()
        {
            _liveChannels = 0;
            _slots.Clear();
            _running = null;
            if (!_selection.Selecting)
            {
                _carry = _rebuilding;
                try
                {
                    Select(_chain);
                }
                finally
                {
                    if (!_selection.Active)
                    {
                        _carry = null;
                    }
                }
            }
        }

        private void OnAudioFilterRead(float[] data, int channels)
        {
            ProcessBuffer(data, channels);
        }

        private void Awake()
        {
            Initialize();
        }

        private void OnEnable()
        {
            AudioSettings.OnAudioConfigurationChanged += OnAudioConfigurationChanged;
            /*
                A device change while this component was disabled never reached the handler. An unchanged layout leaves a
                running release alone, so a plain enable does not restart it.
            */
            if (!_layout.MatchesDevice())
            {
                OnAudioConfigurationChanged(deviceChanged: true);
            }
        }

        /// <summary>Re-selects the serialized chain when an inspector edit changes it in play mode.</summary>
        /// <remarks>
        /// A game assigns <see cref="Chain" />, but an edit to the serialized field does not pass through that setter.
        /// Without this, the audio would keep the slot it already ran while the inspector named the new asset.
        /// </remarks>
        private void OnValidate()
        {
            if (!Application.isPlaying)
            {
                return;
            }

            Select(_chain);
        }

        private void OnDisable()
        {
            AudioSettings.OnAudioConfigurationChanged -= OnAudioConfigurationChanged;
        }

        /// <summary>Publishes the prepared slot for <paramref name="asset" />, owing it a clear first.</summary>
        private void Select(DspChainAsset asset, bool warm = false)
        {
            if (!warm && !_layout.Rebuilding)
            {
                _carry = null;
            }

            DspChainSlot cached = SlotFor(asset, prepare: false);
            if (!_selection.Active && (cached != null || asset == null))
            {
                if (!warm)
                {
                    SetMix(cached);
                }
                return;
            }
            try
            {
                _selection.Run(this, asset, static (owner, value) => owner.SlotFor(value), static (owner, prepared) => owner.SetMix(prepared), warm);
            }
            finally
            {
                if (!_selection.Active)
                {
                    _carry = null;
                }

                if (!warm && !_selection.Active && _chain != null && _running == null && _chain != asset)
                {
                    try
                    {
                        Select(_chain);
                    }
                    catch
                    {
                        // Keep the original replacement exception while leaving the bus safe.
                    }
                }
            }
        }

        private void SetMix(DspChainSlot prepared)
        {
            DspChainSlot carry = _carry;
            _carry = null;
            if (prepared != null)
            {
                prepared.RestoreAuthoredParameters();
                if (carry != null && carry.Asset != null && carry.Asset == prepared.Asset)
                {
                    carry.CopyLiveChangesTo(prepared);
                }

                prepared.RequestClear();
            }

            _chain = prepared?.Asset;
            _running = prepared;
        }

        /// <summary>The prepared chain for <paramref name="asset" /> in one slot, built the first time this bus meets it.</summary>
        private DspChainSlot SlotFor(DspChainAsset asset, bool prepare = true)
        {
            if (asset == null)
            {
                return null;
            }

            foreach (DspChainSlot slot in _slots)
            {
                if (slot.Asset == asset)
                {
                    return slot;
                }
            }

            if (!prepare)
            {
                return null;
            }

            DspChainSlot created = new(asset);
            _layout.Prepare(created);
            if (asset == null)
            {
                return null;
            }

            _slots.Add(created);
            return created;
        }
    }
}
