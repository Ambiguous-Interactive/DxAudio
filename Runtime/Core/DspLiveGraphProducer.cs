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

        private readonly DspRenderer _renderer = new();
        private DspSource[] _sources = Array.Empty<DspSource>();

        /// <summary>Prepares the live producer for a source-rooted <paramref name="graph"/>.</summary>
        public bool TryPrepare(DspGraph graph, int sampleRate, int blockFrames, int channels, ulong seed, long totalFrames = long.MaxValue)
        {
            return TryPrepare(graph, sampleRate, blockFrames, channels, seed, totalFrames, out _);
        }

        /// <summary>Prepares the live producer for <paramref name="graph"/> and names any refusal reason in <paramref name="error"/>.</summary>
        public bool TryPrepare(DspGraph graph, int sampleRate, int blockFrames, int channels, ulong seed, long totalFrames, out string error)
        {
            _sources = Array.Empty<DspSource>();
            if (!_renderer.TryPrepare(graph, sampleRate, blockFrames, channels, seed, totalFrames, out error))
            {
                return false;
            }

            CaptureSources(graph);
            return true;
        }

        /// <summary>Prepares the live producer with explicit <paramref name="inputNode"/> and <paramref name="outputNode"/>.</summary>
        public bool TryPrepare(DspGraph graph, int inputNode, int outputNode, int sampleRate, int blockFrames, int channels, ulong seed, long totalFrames, out string error)
        {
            _sources = Array.Empty<DspSource>();
            if (!_renderer.TryPrepare(graph, inputNode, outputNode, sampleRate, blockFrames, channels, seed, totalFrames, out error))
            {
                return false;
            }

            CaptureSources(graph);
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

        /// <summary>Drains all pending latest-wins updates from <paramref name="channel"/> and applies them to the graph.</summary>
        /// <returns>The number of parameter updates successfully applied.</returns>
        public int DrainParameters(DspLiveParameterChannel channel)
        {
            if (channel == null || !IsPrepared)
            {
                return 0;
            }

            int applied = 0;
            while (channel.TryReadNext(out string nodePath, out string parameterKey, out float value))
            {
                if (_renderer.TryApplyParameterNow(nodePath, parameterKey, value))
                {
                    ++applied;
                }
            }

            return applied;
        }

        /// <summary>Rewinds the underlying renderer to frame zero and restores captured parameter baselines.</summary>
        public void Reset()
        {
            _renderer.Reset();
        }

        /// <summary>
        /// Renders <paramref name="frameCount"/> interleaved frames from the stateful prepared <see cref="DspGraph"/>.
        /// </summary>
        /// <remarks>
        /// Live synthesis continues smoothly from the graph's current DSP state when a parameter flush discards queued
        /// future audio rather than rewinding oscillators or filter memory; offline-vs-live bit-identical parity holds
        /// across unbroken timelines where no mid-stream flush occurred.
        /// </remarks>
        public void Render(float[] interleavedBuffer, int frameCount, int channels, long startFrame)
        {
            if (interleavedBuffer == null || frameCount <= 0 || channels <= 0)
            {
                return;
            }

            int requiredSamples = frameCount * channels;
            if (interleavedBuffer.Length < requiredSamples)
            {
                return;
            }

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

        private void CaptureSources(DspGraph graph)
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

            if (sourceCount == 0)
            {
                _sources = Array.Empty<DspSource>();
                return;
            }

            DspSource[] sources = new DspSource[sourceCount];
            int writeIndex = 0;
            for (int node = 0; node < nodeCount; ++node)
            {
                if (graph.TryGetSource(node, out DspSource source))
                {
                    sources[writeIndex] = source;
                    ++writeIndex;
                }
            }

            _sources = sources;
        }
    }
}
