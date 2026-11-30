namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>
    /// Deterministic, resumable offline renderer for a <see cref="DspGraph"/>: prepares once, derives per-node source
    /// seeds, applies parameter events at exact sample boundaries, and renders any frame count in caller-sized chunks
    /// without allocating on <see cref="Render(int, float[], int)"/> or <see cref="Reset"/>.
    /// </summary>
    /// <remarks>
    /// Internally renders whole graph blocks up to <see cref="BlockFrames"/> (splitting at scheduled parameter-event
    /// boundaries) and copies the caller's requested frame count out of a pre-allocated block buffer. Same graph, seed,
    /// and scheduled event timeline produce bit-identical bytes on the same runtime regardless of
    /// <see cref="BlockFrames"/> or caller chunk size.
    /// </remarks>
    public sealed class DspRenderer
    {
        /// <summary>Maximum number of scheduled parameter events one renderer instance accepts.</summary>
        public const int MaximumScheduledEvents = 65_536;

        /// <summary>Maximum byte size of the renderer's internal interleaved block buffer.</summary>
        public const int MaximumBlockBytes = DspGraph.MaximumPreparedBytes;

        private const int InitialEventCapacity = 16;
        private const int InitialBaselineCapacity = 16;

        /// <summary>Whether <see cref="TryPrepare(DspGraph, int, int, int, ulong, long)"/> accepted a graph and layout.</summary>
        public bool IsPrepared { get; private set; }

        /// <summary>Prepared sample rate in hertz; zero until prepared.</summary>
        public int SampleRate { get; private set; }

        /// <summary>Internal graph render block size in frames; zero until prepared.</summary>
        public int BlockFrames { get; private set; }

        /// <summary>Prepared interleaved channel count; zero until prepared.</summary>
        public int Channels { get; private set; }

        /// <summary>Root seed used to derive deterministic per-node seeds via <see cref="SfxRandomSeeds.NodeSeed"/>.</summary>
        public ulong Seed { get; private set; }

        /// <summary>Total frames configured for this render pass.</summary>
        public long TotalFrames { get; private set; }

        /// <summary>Frames delivered to the caller so far in this render pass.</summary>
        public long RenderedFrames { get; private set; }

        /// <summary>Graph frame cursor reached by internal block rendering (equals <see cref="RenderedFrames"/> plus buffered frames).</summary>
        public long GraphFrameCursor => _graphCursorFrame;

        /// <summary>Frames still remaining to deliver in this render pass.</summary>
        public long RemainingFrames => IsPrepared ? TotalFrames - RenderedFrames : 0L;

        /// <summary>Whether all <see cref="TotalFrames"/> have been delivered.</summary>
        public bool IsComplete => IsPrepared && TotalFrames <= RenderedFrames;

        /// <summary>Number of events currently scheduled on the timeline.</summary>
        public int ScheduledEventCount => _eventCount;

        /// <summary>Number of scheduled events successfully applied by target nodes during this render pass.</summary>
        public int AppliedEventCount { get; private set; }

        /// <summary>Prepared graph latency in sample frames; zero until prepared.</summary>
        public int LatencySamples => IsPrepared && _graph != null ? _graph.LatencySamples : 0;

        private readonly ulong[] _derivedSourceSeeds = new ulong[DspGraph.MaximumNodes];
        private DspGraph _graph;
        private float[] _blockBuffer = Array.Empty<float>();
        private int _bufferedOffset;
        private int _bufferedCount;
        private long _graphCursorFrame;
        private ScheduledEvent[] _events = Array.Empty<ScheduledEvent>();
        private int _eventCount;
        private int _eventIndex;
        private ParameterBaseline[] _baselines = Array.Empty<ParameterBaseline>();
        private int _baselineCount;

        private static bool TryParseChainKey(string parameterKey, int effectCount, out int effectIndex, out string resolvedKey)
        {
            int dot = parameterKey.IndexOf('.');
            if (dot < 0)
            {
                effectIndex = -1;
                resolvedKey = parameterKey;
                return true;
            }

            if (dot == 0 || parameterKey.Length - 1 <= dot)
            {
                effectIndex = -1;
                resolvedKey = string.Empty;
                return false;
            }

            int parsed = 0;
            for (int i = 0; i < dot; ++i)
            {
                char ch = parameterKey[i];
                if (ch < '0' || '9' < ch)
                {
                    effectIndex = -1;
                    resolvedKey = string.Empty;
                    return false;
                }

                int digit = ch - '0';
                if ((int.MaxValue - digit) / 10 < parsed)
                {
                    effectIndex = -1;
                    resolvedKey = string.Empty;
                    return false;
                }

                parsed = (parsed * 10) + digit;
            }

            if (effectCount <= parsed)
            {
                effectIndex = -1;
                resolvedKey = string.Empty;
                return false;
            }

            effectIndex = parsed;
            resolvedKey = parameterKey.Substring(dot + 1);
            return true;
        }

        /// <summary>Prepares the renderer for <paramref name="graph"/>, deriving deterministic per-node source seeds.</summary>
        /// <remarks>
        /// Uses <paramref name="graph"/>'s prepared input and output nodes when <see cref="DspGraph.IsPrepared"/> is
        /// <see langword="true"/>; otherwise resolves the unique sink of a source-rooted graph. Preparation clears any
        /// previous timeline and starts a fresh baseline snapshot, so call <see cref="Reset"/> before re-preparing the
        /// same graph if prior parameter events mutated node knobs that should revert first.
        /// </remarks>
        public bool TryPrepare(DspGraph graph, int sampleRate, int blockFrames, int channels, ulong seed, long totalFrames)
        {
            return TryPrepare(graph, sampleRate, blockFrames, channels, seed, totalFrames, out _);
        }

        /// <summary>Prepares the renderer for <paramref name="graph"/> and names any refusal reason in <paramref name="error"/>.</summary>
        public bool TryPrepare(DspGraph graph, int sampleRate, int blockFrames, int channels, ulong seed, long totalFrames, out string error)
        {
            if (graph == null)
            {
                Invalidate();
                error = "Graph must not be null.";
                return false;
            }

            int inputNode;
            int outputNode;
            if (graph.IsPrepared)
            {
                inputNode = graph.InputNode;
                outputNode = graph.OutputNode;
            }
            else if (graph.TryFindUniqueSink(out int sink))
            {
                inputNode = -1;
                outputNode = sink;
            }
            else
            {
                Invalidate();
                error = "Graph is not prepared and has no unique output node; prepare the graph or pass inputNode and outputNode.";
                return false;
            }

            return TryPrepare(graph, inputNode, outputNode, sampleRate, blockFrames, channels, seed, totalFrames, out error);
        }

        /// <summary>Prepares the renderer for <paramref name="graph"/> with explicit <paramref name="inputNode"/> and <paramref name="outputNode"/>.</summary>
        /// <remarks>Pass a negative <paramref name="inputNode"/> for a source-rooted graph without an external input.</remarks>
        public bool TryPrepare(DspGraph graph, int inputNode, int outputNode, int sampleRate, int blockFrames, int channels, ulong seed, long totalFrames, out string error)
        {
            Invalidate();
            if (graph == null)
            {
                error = "Graph must not be null.";
                return false;
            }

            if (sampleRate <= 0 || blockFrames <= 0 || channels <= 0)
            {
                error = "Sample rate, block frames, and channels must be positive.";
                return false;
            }

            if (totalFrames < 0L)
            {
                error = "Total frames must not be negative.";
                return false;
            }

            const long maxBlockSamples = MaximumBlockBytes / sizeof(float);
            long blockSamples = (long)blockFrames * channels;
            if (blockSamples <= 0L || maxBlockSamples < blockSamples)
            {
                error = "Renderer block buffer exceeds MaximumBlockBytes.";
                return false;
            }

            bool graphMatches =
                graph.IsPrepared
                && graph.SampleRate == sampleRate
                && graph.Channels == channels
                && blockFrames <= graph.MaxBlockSize
                && graph.InputNode == inputNode
                && graph.OutputNode == outputNode;

            if (!graphMatches && !graph.TryPrepare(sampleRate, blockFrames, channels, inputNode, outputNode, out error))
            {
                return false;
            }

            int requiredSamples = (int)blockSamples;
            if (_blockBuffer.Length != requiredSamples)
            {
                _blockBuffer = new float[requiredSamples];
            }
            else
            {
                Array.Clear(_blockBuffer, 0, requiredSamples);
            }

            _graph = graph;
            SampleRate = sampleRate;
            BlockFrames = blockFrames;
            Channels = channels;
            Seed = seed;
            TotalFrames = totalFrames;
            IsPrepared = true;

            DeriveAndCacheSourceSeeds(graph, seed);
            ApplyDerivedSeedsAndResetGraph();

            error = string.Empty;
            return true;
        }

        /// <summary>
        /// Schedules a parameter update at <see cref="GraphFrameCursor"/> (frame 0 before rendering starts, or the next
        /// internal block boundary once rendering is underway). For exact sample-accurate placement independent of
        /// <see cref="BlockFrames"/>, use <see cref="TryScheduleParameter"/> or <see cref="TryScheduleEvent"/>.
        /// </summary>
        public void SetParameter(string nodePath, string parameterKey, float value)
        {
            _ = TrySetParameter(nodePath, parameterKey, value);
        }

        /// <summary>Schedules a parameter update at <see cref="GraphFrameCursor"/> and reports whether it was accepted.</summary>
        public bool TrySetParameter(string nodePath, string parameterKey, float value)
        {
            return TryScheduleParameter(_graphCursorFrame, nodePath, parameterKey, value);
        }

        /// <summary>Schedules <paramref name="parameterEvent"/> on the timeline at its exact sample frame.</summary>
        public bool TryScheduleEvent(in DspParameterEvent parameterEvent)
        {
            return TryScheduleParameter(parameterEvent.Frame, parameterEvent.NodePath, parameterEvent.ParameterKey, parameterEvent.Value);
        }

        /// <summary>Schedules a sample-accurate parameter update at <paramref name="frame"/>.</summary>
        /// <remarks>
        /// Out-of-order schedules are sorted by <paramref name="frame"/> while preserving insertion order for events on
        /// the same frame. For chain nodes, <paramref name="parameterKey"/> may prefix a zero-based effect index as
        /// <c>&lt;index&gt;.&lt;key&gt;</c>.
        /// </remarks>
        public bool TryScheduleParameter(long frame, string nodePath, string parameterKey, float value)
        {
            if (
                !IsPrepared
                || frame < _graphCursorFrame
                || frame < 0L
                || MaximumScheduledEvents <= _eventCount
                || !AudioMath.IsFinite(value)
                || string.IsNullOrEmpty(nodePath)
                || string.IsNullOrEmpty(parameterKey)
            )
            {
                return false;
            }

            if (!_graph.TryFindNode(nodePath, out int nodeIndex))
            {
                return false;
            }

            int effectIndex = -1;
            string resolvedKey = parameterKey;
            if (_graph.TryGetChain(nodeIndex, out DspChain chain))
            {
                if (!TryParseChainKey(parameterKey, chain.Count, out effectIndex, out resolvedKey))
                {
                    return false;
                }

                if (effectIndex < 0 && chain.TryFindParameterEffect(resolvedKey, out int canonicalEffectIndex))
                {
                    effectIndex = canonicalEffectIndex;
                }
            }

            CaptureBaselineIfFirstTouch(nodeIndex, effectIndex, resolvedKey);

            EnsureEventCapacity(_eventCount + 1);
            ScheduledEvent item = new ScheduledEvent
            {
                Frame = frame,
                NodeIndex = nodeIndex,
                EffectIndex = effectIndex,
                ParameterKey = resolvedKey,
                Value = value,
            };

            /*
                Keep events sorted by frame while preserving insertion order for ties. Since _graphCursorFrame <= frame
                and every applied event has Frame < _graphCursorFrame, insertion always lands at or after _eventIndex.
            */
            int insertAt = _eventCount;
            while (_eventIndex < insertAt && item.Frame < _events[insertAt - 1].Frame)
            {
                _events[insertAt] = _events[insertAt - 1];
                --insertAt;
            }

            _events[insertAt] = item;
            ++_eventCount;
            return true;
        }

        /// <summary>Removes all scheduled events from the timeline without modifying baseline restore state.</summary>
        public void ClearEvents()
        {
            if (0 < _eventCount)
            {
                Array.Clear(_events, 0, _eventCount);
            }

            _eventCount = 0;
            _eventIndex = 0;
        }

        /// <summary>
        /// Rewinds the render pass to frame zero, restores captured baseline parameter values, re-applies derived node
        /// seeds, and resets the graph without allocating. Scheduled timeline events are preserved for re-render.
        /// </summary>
        public void Reset()
        {
            if (!IsPrepared)
            {
                return;
            }

            for (int index = 0; index < _baselineCount; ++index)
            {
                ParameterBaseline baseline = _baselines[index];
                _ = TrySetNodeParameter(baseline.NodeIndex, baseline.EffectIndex, baseline.ParameterKey, baseline.Value);
            }

            ApplyDerivedSeedsAndResetGraph();
            int bufferLength = _blockBuffer.Length;
            if (0 < bufferLength)
            {
                Array.Clear(_blockBuffer, 0, bufferLength);
            }

            _bufferedOffset = 0;
            _bufferedCount = 0;
            _graphCursorFrame = 0L;
            RenderedFrames = 0L;
            _eventIndex = 0;
            AppliedEventCount = 0;
        }

        /// <summary>
        /// Renders up to <paramref name="maxFrames"/> interleaved frames into <paramref name="destination"/> starting at
        /// sample index <paramref name="offset"/>, returning the number of frames written. Allocates nothing once prepared.
        /// </summary>
        public int Render(int maxFrames, float[] destination, int offset)
        {
            if (!IsPrepared || destination == null || maxFrames <= 0 || offset < 0)
            {
                return 0;
            }

            long remaining = TotalFrames - RenderedFrames;
            if (remaining <= 0L)
            {
                return 0;
            }

            int framesToWrite = maxFrames < remaining ? maxFrames : (int)remaining;
            int channels = Channels;
            long requiredSamples = (long)framesToWrite * channels;
            if (destination.Length - offset < requiredSamples)
            {
                return 0;
            }

            int writtenFrames = 0;
            while (writtenFrames < framesToWrite)
            {
                if (_bufferedCount == 0)
                {
                    if (!RenderNextInternalBlock())
                    {
                        break;
                    }
                }

                int needed = framesToWrite - writtenFrames;
                int copyFrames = _bufferedCount < needed ? _bufferedCount : needed;
                Array.Copy(_blockBuffer, _bufferedOffset * channels, destination, offset + (writtenFrames * channels), copyFrames * channels);
                _bufferedOffset += copyFrames;
                _bufferedCount -= copyFrames;
                writtenFrames += copyFrames;
                RenderedFrames += copyFrames;
            }

            return writtenFrames;
        }

        /// <summary>
        /// Renders up to <paramref name="maxFrames"/> interleaved frames for an input-driven graph by feeding
        /// <paramref name="source"/> starting at <paramref name="sourceOffset"/> into the graph's input node and writing
        /// output into <paramref name="destination"/> starting at <paramref name="destinationOffset"/>. Allocates nothing
        /// once prepared. Do not mix this overload with zero-input <see cref="Render(int, float[], int)"/> mid-block
        /// without calling <see cref="Reset"/> first.
        /// </summary>
        public int Render(int maxFrames, float[] source, int sourceOffset, float[] destination, int destinationOffset)
        {
            if (!IsPrepared || source == null || destination == null || maxFrames <= 0 || sourceOffset < 0 || destinationOffset < 0)
            {
                return 0;
            }

            long remaining = TotalFrames - RenderedFrames;
            if (remaining <= 0L)
            {
                return 0;
            }

            int framesToWrite = maxFrames < remaining ? maxFrames : (int)remaining;
            int channels = Channels;
            long requiredSamples = (long)framesToWrite * channels;
            if (source.Length - sourceOffset < requiredSamples || destination.Length - destinationOffset < requiredSamples)
            {
                return 0;
            }

            int writtenFrames = 0;
            if (0 < _bufferedCount)
            {
                int copyFrames = _bufferedCount < framesToWrite ? _bufferedCount : framesToWrite;
                Array.Copy(_blockBuffer, _bufferedOffset * channels, destination, destinationOffset, copyFrames * channels);
                _bufferedOffset += copyFrames;
                _bufferedCount -= copyFrames;
                writtenFrames += copyFrames;
                RenderedFrames += copyFrames;
            }

            while (writtenFrames < framesToWrite)
            {
                ApplyEventsAt(_graphCursorFrame);
                int stepFrames = ComputeNextStepFrames(framesToWrite - writtenFrames);
                if (stepFrames <= 0)
                {
                    break;
                }

                int stepSamples = stepFrames * channels;
                Array.Copy(source, sourceOffset + (writtenFrames * channels), _blockBuffer, 0, stepSamples);
                _graph.Process(_blockBuffer, 0, stepSamples, channels);
                Array.Copy(_blockBuffer, 0, destination, destinationOffset + (writtenFrames * channels), stepSamples);
                _graphCursorFrame += stepFrames;
                writtenFrames += stepFrames;
                RenderedFrames += stepFrames;
            }

            return writtenFrames;
        }

        private bool RenderNextInternalBlock()
        {
            long remainingGraphFrames = TotalFrames - _graphCursorFrame;
            if (remainingGraphFrames <= 0L)
            {
                return false;
            }

            ApplyEventsAt(_graphCursorFrame);
            int maxStep = BlockFrames < remainingGraphFrames ? BlockFrames : (int)remainingGraphFrames;
            int stepFrames = ComputeNextStepFrames(maxStep);
            if (stepFrames <= 0)
            {
                return false;
            }

            int stepSamples = stepFrames * Channels;
            Array.Clear(_blockBuffer, 0, stepSamples);
            _graph.Process(_blockBuffer, 0, stepSamples, Channels);
            _graphCursorFrame += stepFrames;
            _bufferedOffset = 0;
            _bufferedCount = stepFrames;
            return true;
        }

        private int ComputeNextStepFrames(int maxFrames)
        {
            long remainingGraphFrames = TotalFrames - _graphCursorFrame;
            if (remainingGraphFrames <= 0L || maxFrames <= 0)
            {
                return 0;
            }

            int step = maxFrames < BlockFrames ? maxFrames : BlockFrames;
            if (remainingGraphFrames < step)
            {
                step = (int)remainingGraphFrames;
            }

            if (_eventIndex < _eventCount)
            {
                long framesUntilEvent = _events[_eventIndex].Frame - _graphCursorFrame;
                if (0L < framesUntilEvent && framesUntilEvent < step)
                {
                    step = (int)framesUntilEvent;
                }
            }

            return step;
        }

        private void ApplyEventsAt(long frame)
        {
            while (_eventIndex < _eventCount && _events[_eventIndex].Frame <= frame)
            {
                ScheduledEvent item = _events[_eventIndex];
                ++_eventIndex;
                if (TrySetNodeParameter(item.NodeIndex, item.EffectIndex, item.ParameterKey, item.Value))
                {
                    ++AppliedEventCount;
                }
            }
        }

        private bool TrySetNodeParameter(int nodeIndex, int effectIndex, string parameterKey, float value)
        {
            if (_graph.TryGetSource(nodeIndex, out DspSource source))
            {
                return source.TrySetParameter(parameterKey, value);
            }

            if (_graph.TryGetChain(nodeIndex, out DspChain chain))
            {
                return 0 <= effectIndex ? chain.TrySetParameter(effectIndex, parameterKey, value) : chain.TrySetParameter(parameterKey, value);
            }

            return false;
        }

        private bool TryGetNodeParameter(int nodeIndex, int effectIndex, string parameterKey, out float value)
        {
            if (_graph.TryGetSource(nodeIndex, out DspSource source))
            {
                return source.TryGetParameter(parameterKey, out value);
            }

            if (_graph.TryGetChain(nodeIndex, out DspChain chain))
            {
                return 0 <= effectIndex ? chain.TryGetParameter(effectIndex, parameterKey, out value) : chain.TryGetParameter(parameterKey, out value);
            }

            value = 0f;
            return false;
        }

        private void CaptureBaselineIfFirstTouch(int nodeIndex, int effectIndex, string parameterKey)
        {
            for (int index = 0; index < _baselineCount; ++index)
            {
                ParameterBaseline existing = _baselines[index];
                if (existing.NodeIndex == nodeIndex && existing.EffectIndex == effectIndex && string.Equals(existing.ParameterKey, parameterKey, StringComparison.Ordinal))
                {
                    return;
                }
            }

            if (!TryGetNodeParameter(nodeIndex, effectIndex, parameterKey, out float baselineValue))
            {
                return;
            }

            EnsureBaselineCapacity(_baselineCount + 1);
            _baselines[_baselineCount] = new ParameterBaseline
            {
                NodeIndex = nodeIndex,
                EffectIndex = effectIndex,
                ParameterKey = parameterKey,
                Value = baselineValue,
            };
            ++_baselineCount;
        }

        private void DeriveAndCacheSourceSeeds(DspGraph graph, ulong seed)
        {
            int nodeCount = graph.NodeCount;
            for (int node = 0; node < nodeCount; ++node)
            {
                if (graph.TryGetSource(node, out _))
                {
                    _derivedSourceSeeds[node] = SfxRandomSeeds.NodeSeed(seed, graph.GetNodePath(node), graph.GetNodeInstanceIndex(node));
                }
                else
                {
                    _derivedSourceSeeds[node] = 0UL;
                }
            }
        }

        private void ApplyDerivedSeedsAndResetGraph()
        {
            int nodeCount = _graph.NodeCount;
            for (int node = 0; node < nodeCount; ++node)
            {
                if (_graph.TryGetSource(node, out DspSource source))
                {
                    source.SetSeed(_derivedSourceSeeds[node]);
                }
            }

            _graph.Reset();
        }

        private void EnsureEventCapacity(int required)
        {
            int currentLength = _events.Length;
            if (required <= currentLength)
            {
                return;
            }

            int nextCapacity = currentLength == 0 ? InitialEventCapacity : currentLength * 2;
            if (nextCapacity < required)
            {
                nextCapacity = required;
            }

            if (MaximumScheduledEvents < nextCapacity)
            {
                nextCapacity = MaximumScheduledEvents;
            }

            ScheduledEvent[] grown = new ScheduledEvent[nextCapacity];
            if (0 < _eventCount)
            {
                Array.Copy(_events, 0, grown, 0, _eventCount);
            }

            _events = grown;
        }

        private void EnsureBaselineCapacity(int required)
        {
            int currentLength = _baselines.Length;
            if (required <= currentLength)
            {
                return;
            }

            int nextCapacity = currentLength == 0 ? InitialBaselineCapacity : currentLength * 2;
            if (nextCapacity < required)
            {
                nextCapacity = required;
            }

            ParameterBaseline[] grown = new ParameterBaseline[nextCapacity];
            if (0 < _baselineCount)
            {
                Array.Copy(_baselines, 0, grown, 0, _baselineCount);
            }

            _baselines = grown;
        }

        private void Invalidate()
        {
            IsPrepared = false;
            SampleRate = 0;
            BlockFrames = 0;
            Channels = 0;
            Seed = 0UL;
            TotalFrames = 0L;
            RenderedFrames = 0L;
            AppliedEventCount = 0;
            _graph = null;
            _bufferedOffset = 0;
            _bufferedCount = 0;
            _graphCursorFrame = 0L;
            ClearEvents();
            if (0 < _baselineCount)
            {
                Array.Clear(_baselines, 0, _baselineCount);
            }

            _baselineCount = 0;
        }

        private struct ScheduledEvent
        {
            public long Frame;
            public int NodeIndex;
            public int EffectIndex;
            public string ParameterKey;
            public float Value;
        }

        private struct ParameterBaseline
        {
            public int NodeIndex;
            public int EffectIndex;
            public string ParameterKey;
            public float Value;
        }
    }
}
