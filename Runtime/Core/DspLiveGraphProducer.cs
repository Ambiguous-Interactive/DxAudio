namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>
    /// Adapts a <see cref="DspGraph"/> and <see cref="DspRenderer"/> to <see cref="ILiveAudioProducer"/> so
    /// <see cref="LiveAudioPump"/> can drive live synthesis voices identically to offline rendering (PLAN W2).
    /// </summary>
    public sealed class DspLiveGraphProducer : ILiveAudioProducer
    {
        /// <summary>Whether the underlying <see cref="DspRenderer"/> is prepared for live rendering.</summary>
        public bool IsPrepared => _renderer.IsPrepared;

        /// <summary>Prepared sample rate in hertz; zero until prepared.</summary>
        public int SampleRate => _renderer.SampleRate;

        /// <summary>Prepared interleaved channel count; zero until prepared.</summary>
        public int Channels => _renderer.Channels;

        /// <summary>Prepared internal render block size in frames; zero until prepared.</summary>
        public int BlockFrames => _renderer.BlockFrames;

        /// <summary>Total frames delivered by the underlying renderer.</summary>
        public long RenderedFrames => _renderer.RenderedFrames;

        /// <summary>First graph frame available for scheduling after any buffered audio and the block in progress.</summary>
        public long NextSchedulableFrame => _renderer.NextSchedulableFrame;

        /// <summary>Whether the finite render length (if any) has been fully rendered.</summary>
        public bool IsComplete => _renderer.IsComplete;

        /// <summary>
        /// Whether any source node in the prepared graph still reports <see cref="DspSource.IsActive"/> as
        /// <see langword="true"/>. One-shot graphs report <see langword="false"/> once all envelopes and tails finish.
        /// </summary>
        public bool HasActiveSources
        {
            get
            {
                if (!IsPrepared)
                {
                    return false;
                }

                foreach (DspSource source in _sources)
                {
                    if (source.IsActive)
                    {
                        return true;
                    }
                }

                return false;
            }
        }

        internal bool IsBusy => _draining || _renderer.IsBusy;

        internal DspRenderer Renderer => _renderer;

        private readonly DspRenderer _renderer = new() { TrackLiveParameters = true };
        private DspSource[] _sources = Array.Empty<DspSource>();
        private DspChain[] _chains = Array.Empty<DspChain>();
        private bool _draining;

        /// <summary>Prepares the live producer for a source-rooted <paramref name="graph"/>.</summary>
        public bool TryPrepare(DspGraph graph, int sampleRate, int blockFrames, int channels, ulong seed, long totalFrames = long.MaxValue)
        {
            return TryPrepare(graph, sampleRate, blockFrames, channels, seed, totalFrames, out _);
        }

        /// <summary>Prepares the live producer for <paramref name="graph"/> and names any refusal reason in <paramref name="error"/>.</summary>
        public bool TryPrepare(DspGraph graph, int sampleRate, int blockFrames, int channels, ulong seed, long totalFrames, out string error)
        {
            if ((_draining ? DspGraph.BusyMessage : _renderer.PrepareError(graph)) is string refusal)
            {
                error = refusal;
                return false;
            }

            _sources = Array.Empty<DspSource>();
            _chains = Array.Empty<DspChain>();
            if (!_renderer.TryPrepare(graph, sampleRate, blockFrames, channels, seed, totalFrames, out error))
            {
                return false;
            }

            CaptureNodes(graph);
            return true;
        }

        /// <summary>Prepares the live producer with explicit <paramref name="inputNode"/> and <paramref name="outputNode"/>.</summary>
        public bool TryPrepare(DspGraph graph, int inputNode, int outputNode, int sampleRate, int blockFrames, int channels, ulong seed, long totalFrames, out string error)
        {
            if ((_draining ? DspGraph.BusyMessage : _renderer.PrepareError(graph)) is string refusal)
            {
                error = refusal;
                return false;
            }

            _sources = Array.Empty<DspSource>();
            _chains = Array.Empty<DspChain>();
            if (!_renderer.TryPrepare(graph, inputNode, outputNode, sampleRate, blockFrames, channels, seed, totalFrames, out error))
            {
                return false;
            }

            CaptureNodes(graph);
            return true;
        }

        /// <summary>Pre-captures baseline state for a parameter so live updates allocate zero bytes.</summary>
        public bool WarmParameter(string nodePath, string parameterKey)
        {
            return _renderer.TryWarmParameter(nodePath, parameterKey);
        }

        /// <summary>Schedules a sample-accurate parameter event on the underlying renderer timeline.</summary>
        public bool TryScheduleParameter(long frame, string nodePath, string parameterKey, float value)
        {
            return _renderer.TryScheduleParameter(frame, nodePath, parameterKey, value);
        }

        /// <summary>Applies a single live parameter update immediately without allocating once warmed.</summary>
        public bool TryApplyParameter(string nodePath, string parameterKey, float value)
        {
            return _renderer.TryApplyParameterNow(nodePath, parameterKey, value);
        }

        /// <summary>Applies queued level commands before trigger commands, regardless of binding order.</summary>
        /// <remarks>
        /// A shared key is one command and visits stages in chain order. For a trigger at stage zero and a level
        /// at stage one with the same key, bind <c>0.gain</c> and <c>1.gain</c> to set the level first.
        /// A setter can queue another update. After three passes, unfinished work stays pending for the next drain.
        /// A refused level delays hits on that node. Other nodes can still play.
        /// Writes from another thread can replace a pending value or wait for the next drain.
        /// The producer refuses graph preparation and nested drains while it is applying this batch.
        /// Edit chains between batches. A setter that changes the stages throws <see cref="InvalidOperationException"/>.
        /// </remarks>
        /// <returns>The number of updates accepted by at least one stage, including changes interrupted by a clear.</returns>
        public int DrainParameters(DspLiveParameterChannel channel)
        {
            if (channel == null || !IsPrepared || IsBusy || !_renderer.CanResumePlayback())
            {
                return 0;
            }

            using DspGraph.ControlScope controls = _renderer.EnterControls();
            _draining = true;
            foreach (DspChain chain in _chains)
            {
                chain.EnterParameterScope();
            }

            try
            {
                return channel.Drain(_renderer);
            }
            finally
            {
                foreach (DspChain chain in _chains)
                {
                    chain.ExitParameterScope();
                }

                _draining = false;
            }
        }

        /// <summary>Rewinds the underlying renderer to frame zero and restores captured parameter baselines.</summary>
        /// <remarks>A reset inside a parameter drain has no effect. Call this method between drains.</remarks>
        public void Reset()
        {
            if (!_draining)
            {
                _renderer.Reset();
            }
        }

        /// <summary>
        /// Renders <paramref name="frameCount"/> interleaved frames from the stateful prepared <see cref="DspGraph"/>.
        /// </summary>
        /// <remarks>
        /// Live synthesis continues smoothly from the graph's current DSP state when a parameter flush discards queued
        /// future audio rather than rewinding oscillators or filter memory; offline-vs-live bit-identical parity holds
        /// across unbroken timelines where no mid-stream flush occurred.
        /// A callback that renders this producer again leaves its buffer untouched.
        /// </remarks>
        public void Render(float[] interleavedBuffer, int frameCount, int channels, long startFrame)
        {
            if (IsBusy || interleavedBuffer == null || frameCount <= 0 || channels <= 0 || interleavedBuffer.Length / channels < frameCount)
            {
                return;
            }

            int requiredSamples = frameCount * channels;

            if (!IsPrepared || channels != _renderer.Channels)
            {
                Array.Clear(interleavedBuffer, 0, requiredSamples);
                return;
            }

            int writtenFrames = _renderer.Render(frameCount, interleavedBuffer, 0);
            if (writtenFrames < frameCount)
            {
                Array.Clear(interleavedBuffer, writtenFrames * channels, (frameCount - writtenFrames) * channels);
            }
        }

        private void CaptureNodes(DspGraph graph)
        {
            int nodeCount = graph.NodeCount;
            int sourceCount = 0;
            for (int node = 0; node < nodeCount; ++node)
            {
                if (graph.TryGetSource(node, out _))
                {
                    ++sourceCount;
                }
            }

            int chainCount = nodeCount - sourceCount;
            _sources = sourceCount == 0 ? Array.Empty<DspSource>() : new DspSource[sourceCount];
            _chains = chainCount == 0 ? Array.Empty<DspChain>() : new DspChain[chainCount];
            int nextSource = 0;
            int nextChain = 0;
            for (int node = 0; node < nodeCount; ++node)
            {
                if (graph.TryGetSource(node, out DspSource source))
                {
                    _sources[nextSource++] = source;
                }
                else if (graph.TryGetChain(node, out DspChain chain))
                {
                    _chains[nextChain++] = chain;
                }
            }
        }
    }
}
