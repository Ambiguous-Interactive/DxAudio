namespace WallstopStudios.DxAudio
{
    using System;
    using System.Collections.Generic;
    using System.Runtime.CompilerServices;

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

        /// <summary>
        /// Incremented whenever a DSP source, effect, or renderer change alters the audio rendered for saved assets.
        /// Included in <c>DspAssetBaker</c> hashes so cached WAV bakes re-render once after such a change.
        /// </summary>
        public const int RenderVersion = 2;

        /// <summary>Maximum number of distinct parameter baseline entries retained across <see cref="ClearEvents"/> cycles.</summary>
        public const int MaximumParameterBaselines = 1_024;

        /// <summary>Maximum byte size of the renderer's internal interleaved block buffer.</summary>
        public const int MaximumBlockBytes = DspGraph.MaximumPreparedBytes;

        internal const string ResetMessage = "Reset could not restore a level. Check that it is readable and accepts its original value.";

        private const int InitialEventCapacity = 16;
        private const int InitialBaselineCapacity = 16;

        /// <summary>
        /// Whether <see cref="TryPrepare(DspGraph, int, int, int, ulong, long)"/> accepted a graph and that graph still
        /// holds the same prepared structure and layout.
        /// </summary>
        public bool IsPrepared
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get
            {
                // A live voice may switch graphs while another thread posts a parameter.
                DspGraph graph = _graph;
                return _prepared && graph != null && graph.IsPrepared && graph.StructureVersion == _graphVersion;
            }
        }

        /// <summary>Prepared sample rate in hertz; zero until prepared.</summary>
        public int SampleRate { get; private set; }

        /// <summary>Internal graph render block size in frames; zero until prepared.</summary>
        public int BlockFrames { get; private set; }

        /// <summary>Prepared interleaved channel count; zero until prepared.</summary>
        public int Channels { get; private set; }

        /// <summary>Root seed that each node's seed derives from, together with the node's path and instance index.</summary>
        public ulong Seed { get; private set; }

        /// <summary>Total frames configured for this render pass.</summary>
        public long TotalFrames { get; private set; }

        /// <summary>Frames delivered to the caller so far in this render pass.</summary>
        public long RenderedFrames { get; private set; }

        /// <summary>Graph frame cursor reached by internal block rendering (equals <see cref="RenderedFrames"/> plus buffered frames).</summary>
        public long GraphFrameCursor => _graphCursorFrame;

        /// <summary>First frame outside the rendered and in-progress audio, or zero before preparation.</summary>
        /// <remarks>
        /// During a scheduled setter this is the following frame. During processing it is the end of the block.
        /// Check the result of <see cref="TryScheduleParameter"/> for capacity and target validity.
        /// </remarks>
        public long NextSchedulableFrame => IsPrepared ? Math.Max(_graphCursorFrame, _reservedUntil) : 0L;

        /// <summary>Frames still remaining to deliver in this render pass.</summary>
        public long RemainingFrames => IsPrepared ? TotalFrames - RenderedFrames : 0L;

        /// <summary>Whether all <see cref="TotalFrames"/> have been delivered.</summary>
        public bool IsComplete => IsPrepared && TotalFrames <= RenderedFrames;

        /// <summary>Number of events currently scheduled on the timeline.</summary>
        public int ScheduledEventCount => _eventCount;

        /// <summary>Number of scheduled events successfully applied by target nodes during this render pass.</summary>
        public int AppliedEventCount { get; private set; }

        /// <summary>Prepared graph latency in sample frames; zero until prepared.</summary>
        public int LatencySamples => IsPrepared ? _graph.LatencySamples : 0;

        internal bool TrackLiveParameters { get; set; }
        internal bool StopPending { get; set; }
        internal bool NeedsReset { get; private set; }
        internal DspGraph Graph => _graph;

        internal bool IsBusy => _resolvingParameter || 0 < _parameterDepth || _graph?.IsBusy == true;

        private bool _resolvingParameter;
        private int _parameterDepth;

        private readonly ulong[] _derivedSourceSeeds = new ulong[DspGraph.MaximumNodes];
        private bool _prepared;
        private int _graphVersion;

        // A channel can move to a different producer. Give it an identity without retaining the graph.
        private object _liveOwner;
        private long _livePass;
        private DspGraph _graph;
        private float[] _blockBuffer = Array.Empty<float>();
        private int _bufferedOffset;
        private int _bufferedCount;
        private long _graphCursorFrame;
        private long _reservedUntil;
        private ScheduledEvent[] _events = Array.Empty<ScheduledEvent>();
        private int _eventCount;
        private int _pendingSchedules;
        private int _eventIndex;
        private ParameterBaseline[] _baselines = Array.Empty<ParameterBaseline>();
        private int _baselineCount;
        private int _firstPreview = -1;
        private int _nextBaseline;
        private ResolvedParameterTarget[] _resolvedTargets = Array.Empty<ResolvedParameterTarget>();
        private int _resolvedTargetCount;
        private int _lastTarget;
        private bool _hit;
        private short[] _targetIndex = Array.Empty<short>();

        private static LiveParameterKind DeclaredKind(DspSource source, DspEffect stage, string key)
        {
            bool known = source != null ? source.TryGetParameterDescriptor(key, out DspParameterDescriptor descriptor) : stage.TryGetParameterDescriptor(key, out descriptor);
            return !known ? default
                : descriptor.IsWriteOnly ? LiveParameterKind.Hit
                : LiveParameterKind.Level;
        }

        private static bool IsGate(DspSource source, DspEffect stage, string key)
        {
            DspParameterDescriptor descriptor = new();
            return (source != null ? source.TryGetParameterDescriptor(key, out descriptor) : stage != null && stage.TryGetParameterDescriptor(key, out descriptor))
                && descriptor.IsGate;
        }

        private static void RefuseLevel(DspChain chain, DspLiveParameterChannel channel, ref Broadcast update)
        {
            Span<uint> refused = channel.RefusedLevels(update.Slot);
            if (update.RequiredStage <= 0)
            {
                refused.Clear();
            }

            int bit = chain.RefusalIndex(update.Next);
            refused[bit / 32] |= 1u << (bit % 32);
            update.RequiredStage = Math.Max(update.RequiredStage, update.Next + 1);
            update.RefusedSlot = -1;
            update.RefusedRack = chain.ControlIdentity;
            update.RefusedControls = chain.ControlOrder;
            update.RefusedIndices = chain.ControlIndices;
        }

        private static bool TryMoveRefusals(DspChain rack, ref Broadcast update, Span<uint> refused, bool commit)
        {
            object[] order = update.RefusedControls;
            if (order == null || ReferenceEquals(order, rack.ControlOrder))
            {
                return true;
            }

            // Only commit a remapped mask once every refused effect has a destination.
            Span<uint> moved = stackalloc uint[DspLiveParameterChannel.WordsPerSlot];
            moved.Clear();
            int required = 0;
            for (int bit = 0; bit < order.Length; ++bit)
            {
                if (0 < update.RequiredStage && (refused[bit / 32] & (1u << (bit % 32))) == 0)
                {
                    continue;
                }

                int index = Array.IndexOf(rack.ControlOrder, order[bit]);
                if (index < 0)
                {
                    // A reload can split or merge aliases. Reconnect only at the original physical slot.
                    int original = Array.IndexOf(update.RefusedIndices, bit);
                    if (ReferenceEquals(update.RefusedRack, rack.ControlIdentity) || rack.Count <= original)
                    {
                        return false;
                    }

                    index = rack.RefusalIndex(original);
                    if (rack.FirstControlSlot(index) != original || 0 <= Array.IndexOf(order, rack.ControlOrder[index]))
                    {
                        return false;
                    }
                }

                int slot = rack.FirstControlSlot(index);
                moved[index / 32] |= 1u << (index % 32);
                required = Math.Max(required, slot + 1);
            }

            if (commit)
            {
                moved.CopyTo(refused);
                update.RefusedRack = rack.ControlIdentity;
                update.RefusedControls = rack.ControlOrder;
                update.RefusedIndices = rack.ControlIndices;
            }

            update.RequiredStage = required;
            return true;
        }

        private static bool MustWaitForLevel(LiveParameterKind access, int slot, int requiredStage)
        {
            // A replacement must reach the refused stage before it can fire a trigger.
            return (slot + 1 == requiredStage && access != LiveParameterKind.Level) || (slot + 1 < requiredStage && access == LiveParameterKind.Hit);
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
            if (PrepareError(graph) is string refusal)
            {
                error = refusal;
                return false;
            }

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
            if (PrepareError(graph) is string refusal)
            {
                error = refusal;
                return false;
            }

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

            if (outputNode < 0 || graph.NodeCount <= outputNode)
            {
                error = $"Output node {outputNode} is out of range.";
                return false;
            }

            if (graph.NodeCount <= inputNode)
            {
                error = $"Input node {inputNode} is out of range.";
                return false;
            }

            if (0 <= inputNode && graph.TryGetSource(inputNode, out _))
            {
                error = $"Node {inputNode} is a source and cannot be used as the input node.";
                return false;
            }

            const long maxBlockSamples = MaximumBlockBytes / sizeof(float);
            long blockSamples = (long)blockFrames * channels;
            if (blockSamples <= 0L || maxBlockSamples < blockSamples)
            {
                error = "Renderer block buffer exceeds MaximumBlockBytes.";
                return false;
            }

            using ParameterScope parameters = new(this);
            if (!graph.TryPrepareForRender(sampleRate, blockFrames, channels, inputNode, outputNode, out error))
            {
                return false;
            }

            DeriveAndCacheSourceSeeds(graph, seed);
            graph.Reset(_derivedSourceSeeds);

            _graph = graph;
            _prepared = true;

            int requiredSamples = (int)blockSamples;
            if (_blockBuffer.Length != requiredSamples)
            {
                _blockBuffer = new float[requiredSamples];
            }
            else
            {
                Array.Clear(_blockBuffer, 0, requiredSamples);
            }

            _graphVersion = graph.StructureVersion;
            SampleRate = sampleRate;
            BlockFrames = blockFrames;
            Channels = channels;
            Seed = seed;
            TotalFrames = totalFrames;
            if (TrackLiveParameters)
            {
                _liveOwner ??= new object();
                ++_livePass;
            }

            error = string.Empty;
            return true;
        }

        /// <summary>
        /// Schedules a parameter update at <see cref="GraphFrameCursor"/> (frame 0 before rendering starts, or the next
        /// internal block boundary once rendering is underway). For exact sample-accurate placement independent of
        /// <see cref="BlockFrames"/>, use <see cref="TryScheduleParameter"/>. Reports whether the update was accepted.
        /// </summary>
        public bool TrySetParameter(in DspParameterAddress address, float value)
        {
            return TryScheduleParameter(_graphCursorFrame, address, value);
        }

        /// <summary>
        /// Pre-captures the baseline state for <paramref name="address"/> so subsequent live calls to
        /// <see cref="TryApplyParameterNow"/> allocate nothing.
        /// </summary>
        public bool TryWarmParameter(in DspParameterAddress address)
        {
            return IsPrepared && address.IsComplete && TryResolveAndCaptureTarget(address, requireCacheEntry: true, out _, out _, out _, out _);
        }

        /// <summary>
        /// Immediately applies <paramref name="value"/> to <paramref name="address"/> without appending to the scheduled
        /// event timeline, keeping long-running live voices bounded and allocation-free once warmed via
        /// <see cref="TryWarmParameter"/>.
        /// </summary>
        public bool TryApplyParameterNow(in DspParameterAddress address, float value)
        {
            if (!IsPrepared || !AudioMath.IsFinite(value) || !address.IsComplete)
            {
                return false;
            }

            if (!CanResumePlayback())
            {
                return false;
            }

            if (!TryResolveAndCaptureTarget(address, requireCacheEntry: false, out int nodeIndex, out int effectIndex, out string resolvedKey, out int target))
            {
                return false;
            }

            using ParameterScope parameters = new(this);
            using DspGraph.ControlScope controls = DspGraph.ControlScope.Enter(_graph);
            return TryApplyResolved(nodeIndex, effectIndex, resolvedKey, value, CheckAtWrite(target), target);
        }

        /// <summary>Schedules a sample-accurate parameter update at <paramref name="frame"/>.</summary>
        /// <remarks>
        /// Out-of-order schedules are sorted by <paramref name="frame"/> while preserving insertion order for events on
        /// the same frame. For a chain node, an <paramref name="address"/> with no effect updates each effect that supports its key.
        /// A scheduled setter can target the following frame. During processing, the earliest target is the
        /// first frame after the current block. Requests before <see cref="NextSchedulableFrame"/> return <see langword="false"/>.
        /// </remarks>
        public bool TryScheduleParameter(long frame, in DspParameterAddress address, float value)
        {
            if (
                !IsPrepared
                || (NeedsReset && IsBusy)
                || frame < NextSchedulableFrame
                || MaximumScheduledEvents <= _eventCount + _pendingSchedules
                || !AudioMath.IsFinite(value)
                || !address.IsComplete
            )
            {
                return false;
            }

            // A getter can schedule a known key. Reserve this slot before it can fill the timeline.
            int nodeIndex;
            int effectIndex;
            string resolvedKey;
            int target;
            ++_pendingSchedules;
            try
            {
                if (!TryResolveAndCaptureTarget(address, requireCacheEntry: false, out nodeIndex, out effectIndex, out resolvedKey, out target, schedule: true))
                {
                    return false;
                }
            }
            finally
            {
                --_pendingSchedules;
            }

            EnsureEventCapacity(_eventCount + 1);
            ScheduledEvent item = new ScheduledEvent
            {
                Frame = frame,
                NodeIndex = nodeIndex,
                EffectIndex = effectIndex,
                ParameterKey = resolvedKey,
                Value = value,
                // Chain slots can point at different effects by the time the event runs.
                CheckAtWrite = CheckAtWrite(target) || _resolvedTargets[target].ChainVersion.HasValue,
                TargetIndex = checked((short)target),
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
            if (!_prepared || IsBusy)
            {
                return;
            }

            if (TrackLiveParameters)
            {
                ++_livePass;
            }

            using ParameterScope parameters = new(this);
            NeedsReset = true;
            bool restored;
            try
            {
                restored = RestoreBaselines(appliedOnly: false);
            }
            finally
            {
                // A failed level must not leave a buffered note or a completed timeline behind.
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
                if (IsPrepared)
                {
                    _graph.Reset(_derivedSourceSeeds);
                }
            }

            NeedsReset = !restored;
        }

        /// <summary>
        /// Renders up to <paramref name="maxFrames"/> interleaved frames into <paramref name="destination"/> starting at
        /// sample index <paramref name="offset"/>, returning the number of frames written. Allocates nothing once prepared.
        /// </summary>
        public int Render(int maxFrames, float[] destination, int offset)
        {
            if (!IsPrepared || IsBusy || destination == null || maxFrames <= 0 || offset < 0)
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

            if (!CanResumePlayback())
            {
                return 0;
            }

            using ParameterScope parameters = new(this);
            int writtenFrames = 0;
            while (writtenFrames < framesToWrite)
            {
                if (_bufferedCount == 0)
                {
                    _bufferedOffset = 0;
                    _bufferedCount = RenderBlock(BlockFrames, null, 0);
                    if (_bufferedCount == 0)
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
        /// once prepared. Exact in-place (<paramref name="source"/> == <paramref name="destination"/> with equal offsets)
        /// and disjoint slices are supported; partially overlapping slices are rejected. Do not mix this overload with
        /// zero-input <see cref="Render(int, float[], int)"/> mid-block without calling <see cref="Reset"/> first.
        /// </summary>
        public int Render(int maxFrames, float[] source, int sourceOffset, float[] destination, int destinationOffset)
        {
            if (!IsPrepared || IsBusy || source == null || destination == null || maxFrames <= 0 || sourceOffset < 0 || destinationOffset < 0)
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

            if (
                ReferenceEquals(source, destination)
                && sourceOffset != destinationOffset
                && sourceOffset < destinationOffset + requiredSamples
                && destinationOffset < sourceOffset + requiredSamples
            )
            {
                return 0;
            }

            if (!CanResumePlayback())
            {
                return 0;
            }

            using ParameterScope parameters = new(this);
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
                int stepFrames = RenderBlock(framesToWrite - writtenFrames, source, sourceOffset + (writtenFrames * channels));
                if (stepFrames <= 0)
                {
                    break;
                }

                Array.Copy(_blockBuffer, 0, destination, destinationOffset + (writtenFrames * channels), stepFrames * channels);
                writtenFrames += stepFrames;
                RenderedFrames += stepFrames;
            }

            return writtenFrames;
        }

        /// <summary>Goes on to <paramref name="frame"/> with no audio and applies the events before it, for a graph that plays elsewhere.</summary>
        internal void FollowTo(long frame)
        {
            long end = Math.Min(frame, TotalFrames);
            if (!IsPrepared || IsBusy || end <= _graphCursorFrame || !CanResumePlayback())
            {
                return;
            }

            using ParameterScope parameters = new(this);
            ApplyEventsUntil(end - 1L);
            _bufferedCount = 0;
            _graphCursorFrame = end;
            RenderedFrames = end;
        }

        /// <summary>Applies the events from <paramref name="frame"/> to the present frame again, after a change that came before them.</summary>
        internal void RepeatEventsSince(long frame)
        {
            int last = _eventIndex;
            int first = last;
            while (0 < first && frame <= _events[first - 1].Frame)
            {
                --first;
            }

            if (first == last || !IsPrepared || IsBusy || !CanResumePlayback())
            {
                return;
            }

            using ParameterScope parameters = new(this);
            using DspGraph.CallScope scope = new(_graph);
            using DspGraph.ControlScope controls = DspGraph.ControlScope.Enter(_graph);
            for (int index = first; index < last && !StopPending; ++index)
            {
                ScheduledEvent item = _events[index];
                _ = TryApplyResolved(item.NodeIndex, item.EffectIndex, item.ParameterKey, item.Value, item.CheckAtWrite, item.TargetIndex);
            }
        }

        internal DspGraph.ControlScope EnterControls()
        {
            return DspGraph.ControlScope.Enter(_graph);
        }

        /// <summary>
        /// Triggers each source that nothing else starts, at frame 0 and again at <paramref name="loopStart"/>, for a clip with
        /// no player. Call it when the timeline holds only the knobs of the render, at frame 0.
        /// </summary>
        /// <remarks>
        /// A wire or a knob on its trigger or on a gate starts a source instead, and a knob on the trigger also repeats at the
        /// loop. A knob of the render replaces the knob of a module on the same parameter. A trigger is as strong as the
        /// velocity of the source, and at 0 the source stays silent.
        /// </remarks>
        /// <param name="loopStart">The frame where the loop starts after its warm-up, or 0 for a render that does not loop.</param>
        /// <param name="refused">The path of the source that takes no trigger, or null.</param>
        internal bool TryStartSources(long loopStart, out string refused)
        {
            int knobCount = _eventCount;
            int nodeCount = _graph.NodeCount;
            for (int node = 0; node < nodeCount; ++node)
            {
                if (!_graph.TryGetSource(node, out DspSource source))
                {
                    continue;
                }

                string path = _graph.GetNodePath(node);
                DspParameterAddress trigger = new(path, DspSource.TriggerKey);
                bool isStarted = _graph.IsStarted(node);
                float? velocity = null;
                bool isScheduled = true;
                bool isTriggered = false;
                for (int index = 0; index < knobCount; ++index)
                {
                    ScheduledEvent knob = _events[index];
                    if (knob.NodeIndex != node)
                    {
                        continue;
                    }

                    if (string.Equals(knob.ParameterKey, DspSource.TriggerKey, StringComparison.Ordinal))
                    {
                        isStarted = true;
                        isTriggered = true;
                        isScheduled = isScheduled && (loopStart <= 0L || TryScheduleParameter(loopStart, trigger, knob.Value));
                    }
                    else if (string.Equals(knob.ParameterKey, "velocity", StringComparison.Ordinal))
                    {
                        velocity = knob.Value;
                    }
                    else if (source.TryGetParameterDescriptor(knob.ParameterKey, out DspParameterDescriptor descriptor) && descriptor.IsGate)
                    {
                        isStarted = true;
                    }
                }

                if (!isTriggered && 0L < loopStart)
                {
                    isScheduled = TryRepeatTrigger(node, loopStart);
                }

                if (!isStarted)
                {
                    float strength = velocity ?? (source.TryGetParameter("velocity", out float own) ? own : 1f);
                    if (0f < strength)
                    {
                        isScheduled = TryScheduleParameter(0L, trigger, strength) && (loopStart <= 0L || TryScheduleParameter(loopStart, trigger, strength));
                    }
                }

                if (!isScheduled)
                {
                    refused = path;
                    return false;
                }
            }

            refused = null;
            return true;
        }

        /// <summary>Schedules the trigger that a knob of a module gives the source at <paramref name="node"/>, if any, again at <paramref name="frame"/>, where a loop starts.</summary>
        internal bool TryRepeatTrigger(int node, long frame)
        {
            return !_graph.TryGetStartTrigger(node, out float strength) || TryScheduleParameter(frame, new(_graph.GetNodePath(node), DspSource.TriggerKey), strength);
        }

        internal string PrepareError(DspGraph graph)
        {
            if (IsBusy || graph?.IsBusy == true)
            {
                return DspGraph.BusyMessage;
            }

            return NeedsReset && !TryFinishReset() ? ResetMessage : null;
        }

        internal bool CanResumePlayback()
        {
            // A setter restoring a level can invalidate a previously prepared graph.
            return !NeedsReset || (TryFinishReset() && IsPrepared);
        }

        internal bool TryFinishReset()
        {
            if (IsBusy)
            {
                return false;
            }

            if (IsPrepared)
            {
                Reset();
            }
            else
            {
                // An edit invalidated the buffers. Restore the original objects before preparing new ones.
                NeedsReset = !RestoreBaselines(appliedOnly: false);
            }

            return !NeedsReset;
        }

        internal bool RestoreBaselines(bool appliedOnly)
        {
            using DspGraph.ControlScope controls = DspGraph.ControlScope.Enter(_graph);
            using ParameterScope parameters = new(this);
            // Undo the last modulation before the earlier level. Both may have set the same value.
            if (_graph != null && !_graph.TryRestoreModulation())
            {
                return false;
            }

            bool restored = true;
            for (int index = 0; index < _baselineCount; ++index)
            {
                ref ParameterBaseline baseline = ref _baselines[index];
                baseline.GateValue = null;
                if (appliedOnly && !baseline.Applied && !baseline.RestorePending)
                {
                    continue;
                }

                baseline.Applied = false;
                if (!baseline.InitialValue.HasValue)
                {
                    continue;
                }

                DspChain chain = null;
                if (baseline.Effect != null && !FindStage(ref baseline, out chain))
                {
                    continue;
                }

                using DspChain.ParameterScope stage = new(chain);
                // A custom module can turn a level into a trigger without editing the graph.
                string key = baseline.ParameterKey;
                bool retry = baseline.RestorePending;
                baseline.RestorePending = true;
                bool readable = baseline.TryRead(out float current);
                LiveParameterKind kind = DeclaredKind(baseline.Source, baseline.Effect, key);
                _baselines[index].Declared = _baselines[index].Declared || kind == LiveParameterKind.Level;
                if (!readable || kind == LiveParameterKind.Hit)
                {
                    _baselines[index].RestorePending = kind != LiveParameterKind.Hit && (retry || _baselines[index].Declared);
                }
                else
                {
                    float initial = baseline.InitialValue.Value;
                    bool accepted = baseline.Source != null ? baseline.Source.TrySetParameter(key, initial) : baseline.Effect.TrySetParameter(key, initial);
                    _baselines[index].RestorePending = !accepted && current != initial;
                }

                restored = restored && !_baselines[index].RestorePending;
            }

            return restored;
        }

        internal (int node, int effect, string key, LiveParameterKind kind, int index) ResolveLiveTarget(
            int slot,
            in DspParameterAddress address,
            bool checkAccess = true,
            bool inspectOnly = false
        )
        {
            // A voice normally warms its targets in slot order. Always verify the address below.
            if (slot < _resolvedTargetCount)
            {
                _lastTarget = slot;
            }

            if (!IsPrepared)
            {
                return (-1, -1, null, LiveParameterKind.Hit, -1);
            }

            if (!TryResolveAndCaptureTarget(address, requireCacheEntry: false, out int node, out int effect, out string key, out int index, checkAccess, previewStart: 0))
            {
                // A full baseline table can delay delivery. A device change still needs the key's role.
                if (inspectOnly && 0 <= node)
                {
                    return (node, effect, key, Classify(node, effect, key, capture: false).kind, -1);
                }

                // A known level that could not fit must not let a hit through at the old gain.
                return (-1, -1, null, 0 <= node ? LiveParameterKind.Waiting : LiveParameterKind.Hit, -1);
            }

            return (node, effect, key, index < 0 ? Classify(node, effect, key).kind : _resolvedTargets[index].Kind, index);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal bool TryApplyResolved(int nodeIndex, int effectIndex, string resolvedKey, float value, bool checkAtWrite, int targetIndex)
        {
            if (checkAtWrite && 0 <= targetIndex)
            {
                // Events can run in any order. FindBaseline still checks the object and key.
                _nextBaseline = _resolvedTargets[targetIndex].FirstBaseline;
            }

            if (resolvedKey == null || !TrySetNodeParameter(nodeIndex, effectIndex, resolvedKey, value, checkAtWrite, targetIndex))
            {
                return false;
            }

            _graph.ReplaceStart(nodeIndex, effectIndex, resolvedKey);
            ++AppliedEventCount;
            return true;
        }

        internal bool CanResume(in Broadcast update)
        {
            return ReferenceEquals(update.Owner, _liveOwner)
                && update.Pass == _livePass
                && IsPrepared
                && (!_graph.TryGetChain(update.Node, out DspChain chain) || chain.StructureVersion == update.Version);
        }

        internal bool TryRebind(ref Broadcast update, DspNodePath path, Span<uint> refused)
        {
            // Reject a different kind of node before inspecting its controls.
            if (!_graph.TryFindNode(path, out int node) || _graph.TryGetChain(node, out DspChain chain) != (update.RefusedRack != null))
            {
                return false;
            }

            int effect = update.RefusedSlot;
            if (chain != null && chain.Count <= effect)
            {
                return false;
            }

            // Check the saved identity first. A failed retry must not bind a replacement to earlier events.
            chain?.IndexControls(effect);
            bool broadcast = effect < 0 && chain != null;
            if (broadcast && (MaximumParameterBaselines < chain.ControlOrder.Length || !TryMoveRefusals(chain, ref update, refused, commit: false)))
            {
                return false;
            }

            // Only a new effect in a new rack can replace a missing indexed control.
            object[] previous = update.RefusedControls;
            if (0 <= effect && previous != null && !ReferenceEquals(previous[effect], chain.SlotOrder[effect]))
            {
                if (
                    ReferenceEquals(update.RefusedRack, chain.ControlIdentity)
                    || 0 <= Array.IndexOf(previous, chain.SlotOrder[effect])
                    || 0 <= Array.IndexOf(chain.SlotOrder, previous[effect])
                )
                {
                    return false;
                }
            }

            update.CheckReservations = true;
            update.Next = 0;
            update.Node = node;
            update.RequiredStage = broadcast && 1 < chain.Count ? Math.Max(update.RequiredStage, 1) : -1;
            return true;
        }

        internal LiveParameterKind RemainingStages(in Broadcast update, in DspParameterAddress address, bool restart)
        {
            // A previous drain may have released stages after the one that refused the write.
            int first = restart ? 0 : update.Next;
            if (update.CheckReservations && !TryResolveAndCaptureTarget(address, requireCacheEntry: false, out _, out _, out _, out _, previewStart: first))
            {
                return LiveParameterKind.Waiting;
            }

            LiveParameterKind kind = Classify(update.Node, -1, address.Key, first, requiredStage: update.RequiredStage).kind;
            return kind == LiveParameterKind.Hidden ? LiveParameterKind.Waiting : kind;
        }

        internal bool TryApplyLive(
            int node,
            int effect,
            string key,
            ref Broadcast update,
            int targetIndex,
            DspLiveParameterChannel channel,
            LiveParameterKind phase,
            ref bool retry
        )
        {
            float value = BitConverter.Int32BitsToSingle(update.Bits);
            DspChain chain = _graph.TryGetChain(node, out DspChain rack) ? rack : null;
            bool single = 0 <= effect || chain == null || chain.Count < 2;
            bool transfer = !single && update.RequiredStage != 0 && !CanResume(update);
            if (!transfer)
            {
                Bind(ref update, node, chain);
            }

            if (single)
            {
                bool hit = phase == LiveParameterKind.Hit;
                update.RequiredStage = -1;
                update.RefusedSlot = effect;
                update.RefusedRack = chain?.ControlIdentity;
                update.RefusedControls = effect < 0 ? chain?.ControlOrder : chain.SlotOrder;
                update.RefusedIndices = effect < 0 ? chain?.ControlIndices : null;
                retry = !hit;
                if (0 <= _firstPreview && chain != null)
                {
                    BindStage(chain[Math.Max(0, effect)], key);
                }

                if (update.Edge.HasValue && 0 < CountGates(node, effect, key))
                {
                    DspSource source = _graph.TryGetSource(node, out DspSource found) ? found : null;
                    if (!TrySendEdge(source, chain?[Math.Max(0, effect)], key, update.Edge.Value, value, channel))
                    {
                        retry = false;
                        return true;
                    }
                }

                bool changed = TryApplyResolved(node, effect, key, value, false, targetIndex);
                retry = !hit && !changed;
                return changed;
            }

            bool applied = transfer
                ? TryTransfer(node, chain, key, value, channel, phase, ref retry, ref update)
                : TryBroadcast(chain, key, value, channel, phase, ref retry, ref update);
            if (applied)
            {
                _graph.ReplaceStart(node, effect, key);
            }

            if (!applied || update.Counted)
            {
                return false;
            }

            update.Counted = true;
            ++AppliedEventCount;
            return true;
        }

        internal bool CouldBeLevel(int index, bool mixed)
        {
            if (index < 0)
            {
                return true;
            }

            ref ResolvedParameterTarget target = ref _resolvedTargets[index];
            if (target.Source != null)
            {
                return ReadLevel(target.Source, null, target.ResolvedKey);
            }

            if (_graph.TryGetChain(target.NodeIndex, out DspChain chain) && (0 <= target.EffectIndex || chain.Count == 1))
            {
                return ReadLevel(null, chain[Math.Max(0, target.EffectIndex)], target.ResolvedKey);
            }

            _nextBaseline = target.FirstBaseline;
            if (mixed && target.Kind == LiveParameterKind.Mixed && chain != null && target.FirstHit < chain.Count)
            {
                // A shared key still counts as a hit while its trigger is available.
                return ReadStage(chain[target.FirstHit], target.ResolvedKey, finalHit: target.FirstHit + 1 == chain.Count) != LiveParameterKind.Hit;
            }

            LiveParameterKind kind = Classify(target.NodeIndex, target.EffectIndex, target.ResolvedKey).kind;
            return kind is LiveParameterKind.Level or LiveParameterKind.Waiting || (!mixed && kind == LiveParameterKind.Mixed);
        }

        /// <summary>Counts the gates that a key sets. The effects of a rack can share one key.</summary>
        internal int CountGates(int node, int effect, string key)
        {
            if (!_graph.TryGetChain(node, out DspChain chain))
            {
                return _graph.TryGetSource(node, out DspSource source) && IsGate(source, null, key) ? 1 : 0;
            }

            int gates = 0;
            int end = 0 <= effect ? effect + 1 : chain.Count;
            for (int stage = Math.Max(0, effect); stage < end; ++stage)
            {
                gates += IsGate(null, chain[stage], key) ? 1 : 0;
            }

            return gates;
        }

        /// <summary>Whether a trigger or a gate took a value since the last call.</summary>
        internal bool TakeHit()
        {
            bool hit = _hit;
            _hit = false;
            return hit;
        }

        /// <summary>Lists each level that a change reached, then each gate, for a new preparation of the graph.</summary>
        internal bool TryCaptureParameterChanges(out List<(string path, int effect, string key, float value, bool isGate)> changes)
        {
            using DspGraph.ControlScope controls = DspGraph.ControlScope.Enter(_graph);
            // Only carry values that reached the controls. A binding alone must not override device defaults.
            List<(string path, int effect, string key, float value, bool isGate)> captured = null;
            int levels = 0;
            for (int index = 0; index < _baselineCount; ++index)
            {
                ParameterBaseline baseline = _baselines[index];
                string key = baseline.ParameterKey;
                DspChain chain = null;
                if ((!baseline.Applied && !baseline.GateValue.HasValue) || (baseline.Effect != null && !FindStage(ref baseline, out chain)))
                {
                    continue;
                }

                using DspChain.ParameterScope stage = new(chain);
                if (!baseline.Applied)
                {
                    // A wire on the gate starts again with the graph.
                    if (IsGate(baseline.Source, baseline.Effect, key) && !_graph.HasWire(baseline.Node, baseline.Effect, key))
                    {
                        captured ??= new();
                        captured.Add((_graph.GetNodePath(baseline.Node), baseline.Slot, key, LastGateValue(baseline), true));
                    }
                }
                else if (baseline.TryRead(out float value))
                {
                    captured ??= new();
                    // A wire on another slot can override the same knob.
                    value = _graph.UnmodulatedValue(baseline.Node, baseline.Effect, key, value) ?? value;

                    captured.Insert(levels++, (_graph.GetNodePath(baseline.Node), baseline.Slot, key, value, false));
                }
                else if (DeclaredKind(baseline.Source, baseline.Effect, key) != LiveParameterKind.Hit)
                {
                    // A hidden descriptor does not turn an applied mute into a trigger.
                    changes = null;
                    return false;
                }
            }

            changes = captured;
            return true;
        }

        internal void DiscardPreviews()
        {
            if (_firstPreview < 0)
            {
                return;
            }

            // Preserve stages that received a setter call or an explicit binding later in the batch.
            int keep = _firstPreview;
            for (int i = keep; i < _baselineCount; ++i)
            {
                if (!_baselines[i].Preview)
                {
                    _baselines[keep++] = _baselines[i];
                }
            }

            if (keep < _baselineCount)
            {
                Array.Clear(_baselines, keep, _baselineCount - keep);
                _baselineCount = keep;
                _nextBaseline = 0;
            }

            _firstPreview = -1;
        }

        private void Bind(ref Broadcast update, int node, DspChain chain)
        {
            update.Owner = _liveOwner;
            update.Pass = _livePass;
            update.Node = node;
            update.Version = chain?.StructureVersion ?? 0;
            update.CheckReservations = 0 <= _firstPreview;
        }

        private bool TryTransfer(int node, DspChain chain, string key, float value, DspLiveParameterChannel channel, LiveParameterKind phase, ref bool retry, ref Broadcast update)
        {
            // Looking up a hidden level on another producer must not redirect the original retry.
            Broadcast next = update;
            Span<uint> refused = channel.RefusedLevels(update.Slot);
            Span<uint> saved = stackalloc uint[DspLiveParameterChannel.WordsPerSlot];
            refused.CopyTo(saved);
            if (!TryMoveRefusals(chain, ref next, refused, commit: true))
            {
                retry = true;
                return false;
            }

            next.RequiredStage = Math.Max(next.RequiredStage, 1);
            next.Next = 0;
            Bind(ref next, node, chain);
            next.Attempted = false;
            try
            {
                return TryBroadcast(chain, key, value, channel, phase, ref retry, ref next);
            }
            finally
            {
                if (next.Attempted)
                {
                    update = next;
                }
                else
                {
                    saved.CopyTo(refused);
                }
            }
        }

        private void ApplyEventsUntil(long frame)
        {
            if (_eventCount <= _eventIndex || frame < _events[_eventIndex].Frame || StopPending)
            {
                return;
            }

            // A setter may schedule the next frame but cannot keep adding work to this one.
            _reservedUntil = frame + 1;
            using DspGraph.CallScope scope = new(_graph);
            using DspGraph.ControlScope controls = DspGraph.ControlScope.Enter(_graph);
            do
            {
                ScheduledEvent item = _events[_eventIndex++];
                _ = TryApplyResolved(item.NodeIndex, item.EffectIndex, item.ParameterKey, item.Value, item.CheckAtWrite, item.TargetIndex);
            } while (_eventIndex < _eventCount && _events[_eventIndex].Frame <= frame && !StopPending);
        }

        private int RenderBlock(int maxFrames, float[] source, int offset)
        {
            ApplyEventsUntil(_graphCursorFrame);
            int frames = ComputeNextStepFrames(maxFrames);
            if (frames <= 0)
            {
                return 0;
            }

            _reservedUntil = _graphCursorFrame + frames;
            int samples = frames * Channels;
            if (source == null)
            {
                Array.Clear(_blockBuffer, 0, samples);
            }
            else
            {
                Array.Copy(source, offset, _blockBuffer, 0, samples);
            }

            _graph.Process(_blockBuffer, 0, samples, Channels);
            _graphCursorFrame = _reservedUntil;
            return frames;
        }

        private int ComputeNextStepFrames(int maxFrames)
        {
            long remainingGraphFrames = TotalFrames - _graphCursorFrame;
            if (StopPending || remainingGraphFrames <= 0L || maxFrames <= 0)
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

        private int FindTargetSlot(in DspParameterAddress address)
        {
            // No removals between preparations. At most half of the slots can be occupied.
            int slot = (address.GetHashCode() & int.MaxValue) % _targetIndex.Length;
            while (0 < _targetIndex[slot] && !_resolvedTargets[_targetIndex[slot] - 1].Address.Matches(address))
            {
                slot = (slot + 1) % _targetIndex.Length;
            }

            return slot;
        }

        private int FindResolvedTarget(in DspParameterAddress address)
        {
            if (_resolvedTargetCount == 0)
            {
                return -1;
            }

            if (_resolvedTargets[_lastTarget].Address.Matches(address))
            {
                return _lastTarget;
            }

            if (0 < _targetIndex.Length)
            {
                ref ResolvedParameterTarget previous = ref _resolvedTargets[_lastTarget];
                if (_resolvedTargets[previous.Successor].Address.Matches(address))
                {
                    return previous.Successor;
                }

                int index = _targetIndex[FindTargetSlot(address)] - 1;
                if (0 <= index)
                {
                    previous.Successor = checked((short)index);
                }

                return index;
            }

            for (int index = 0; index < _resolvedTargetCount; ++index)
            {
                if (_resolvedTargets[index].Address.Matches(address))
                {
                    return index;
                }
            }

            return -1;
        }

        private bool TryResolveAndCaptureTarget(
            in DspParameterAddress address,
            bool requireCacheEntry,
            out int nodeIndex,
            out int effectIndex,
            out string resolvedKey,
            out int targetIndex,
            bool checkAccess = false,
            int previewStart = -1,
            bool schedule = false
        )
        {
            int existingCacheIndex = FindResolvedTarget(address);
            if (0 <= existingCacheIndex)
            {
                ResolvedParameterTarget cached = _resolvedTargets[existingCacheIndex];
                _nextBaseline = cached.FirstBaseline;
                DspChain chain = null;
                bool chainUnchanged = cached.ChainVersion == null || (_graph.TryGetChain(cached.NodeIndex, out chain) && chain.StructureVersion == cached.ChainVersion);
                if (
                    chainUnchanged
                    && (!requireCacheEntry || cached.Warmed)
                    && (!checkAccess || cached.Kind == Classify(cached.NodeIndex, cached.EffectIndex, cached.ResolvedKey, capture: !cached.Confirmed).kind)
                )
                {
                    _lastTarget = existingCacheIndex;
                    bool refresh = (requireCacheEntry || schedule) && (!cached.Confirmed || (chain != null && cached.EffectIndex < 0));
                    nodeIndex = cached.NodeIndex;
                    effectIndex = cached.EffectIndex;
                    resolvedKey = cached.ResolvedKey;
                    targetIndex = existingCacheIndex;
                    return !refresh || RefreshBaselines(existingCacheIndex, chain);
                }
            }

            bool fits = 0 <= existingCacheIndex || _resolvedTargetCount < MaximumParameterBaselines;
            if (!_resolvingParameter && (!requireCacheEntry || fits) && _graph.TryFindNode(address.Node, out int node))
            {
                using DspGraph.ControlScope controls = DspGraph.ControlScope.Enter(_graph);
                DspChain chain = null;
                bool fromSource = _graph.TryGetSource(node, out DspSource source);
                if (!fromSource && _graph.TryGetChain(node, out DspChain found))
                {
                    chain = found;
                }

                using DspChain.ParameterScope stages = new(chain);
                int start = _baselineCount;
                bool resolved = false;
                _resolvingParameter = true;
                try
                {
                    int effect = fromSource ? -1 : address.EffectIndex ?? -1;
                    // To read the key can make a string, so read it only for a new target that the chain has.
                    bool named = fromSource || (chain != null && address.NamesEffectOf(chain));
                    string key =
                        !named ? null
                        : 0 <= existingCacheIndex ? _resolvedTargets[existingCacheIndex].ResolvedKey
                        : fromSource ? address.KeyText
                        : address.Key;
                    bool supported = false;
                    int firstBaseline = start;
                    bool valid = false;
                    if (fromSource)
                    {
                        (bool accepts, float? sample, bool declared) = FindControl(source, null, key);
                        supported = accepts;
                        valid = supported && TryCaptureBaseline(source, null, key, sample, node, declared: declared);
                    }
                    else if (named)
                    {
                        (valid, supported) = CaptureChainBaselines(node, chain, effect, key, Math.Max(0, previewStart));
                        if (valid && TrackLiveParameters)
                        {
                            chain.IndexControls(effect);
                        }
                    }

                    if (supported && !valid)
                    {
                        nodeIndex = node;
                        effectIndex = effect;
                        resolvedKey = key;
                        targetIndex = -1;
                        return false;
                    }

                    if (valid && IsPrepared)
                    {
                        // A key can share a baseline or already have one from an earlier schedule.
                        if (firstBaseline == _baselineCount || (chain != null && effect < 0 && 1 < chain.Count))
                        {
                            firstBaseline = FindBaseline(source, chain?[Math.Max(0, effect)], key);
                        }

                        int slot = -1;
                        if (0 <= previewStart && chain != null && (0 < previewStart || 0 <= _firstPreview || start < _baselineCount))
                        {
                            // Another setter can hide this level before delivery. Only an attempt binds the new stage.
                            if (_firstPreview < 0 && start < _baselineCount)
                            {
                                _firstPreview = start;
                            }

                            for (int i = start; i < _baselineCount; ++i)
                            {
                                _baselines[i].Preview = true;
                            }
                        }
                        else
                        {
                            slot = CacheResolvedTarget(existingCacheIndex, address, node, effect, chain?.StructureVersion, key, requireCacheEntry, firstBaseline);
                        }

                        // Checking readability can call an effect that changes the graph.
                        if (IsPrepared && (!requireCacheEntry || 0 <= slot))
                        {
                            if (previewStart < 0 && chain != null && 0 <= _firstPreview)
                            {
                                // An explicit warmup or schedule can claim a stage during the drain.
                                int end = effect < 0 ? chain.Count : effect + 1;
                                for (int i = Math.Max(0, effect); i < end; ++i)
                                {
                                    BindStage(chain[i], key);
                                }
                            }

                            resolved = true;
                            nodeIndex = node;
                            effectIndex = effect;
                            resolvedKey = key;
                            targetIndex = slot;
                            return true;
                        }
                    }
                }
                finally
                {
                    if (!resolved && start < _baselineCount)
                    {
                        Array.Clear(_baselines, start, _baselineCount - start);
                        _baselineCount = start;
                        _nextBaseline = 0;
                    }

                    _resolvingParameter = false;
                }
            }

            nodeIndex = -1;
            effectIndex = -1;
            resolvedKey = string.Empty;
            targetIndex = -1;
            return false;
        }

        private bool RefreshBaselines(int index, DspChain chain)
        {
            using DspGraph.ControlScope controls = DspGraph.ControlScope.Enter(_graph);
            // A getter can refresh a different warmed key but cannot recursively refresh itself.
            ref ResolvedParameterTarget target = ref _resolvedTargets[index];
            if (target.Refreshing)
            {
                return false;
            }

            bool resolving = _resolvingParameter;
            target.Refreshing = true;
            _resolvingParameter = true;
            try
            {
                _nextBaseline = target.FirstBaseline;
                if (chain == null)
                {
                    _ = HasBaseline(target.Source, null, target.ResolvedKey);
                }
                else
                {
                    using DspChain.ParameterScope stages = new(chain);
                    int end = target.EffectIndex < 0 ? chain.Count : target.EffectIndex + 1;
                    for (int slot = Math.Max(0, target.EffectIndex); slot < end; ++slot)
                    {
                        _ = HasBaseline(null, chain[slot], target.ResolvedKey);
                    }
                }

                return IsPrepared;
            }
            finally
            {
                _resolvingParameter = resolving;
                target.Refreshing = false;
            }
        }

        private int CacheResolvedTarget(
            int existingIndex,
            in DspParameterAddress address,
            int nodeIndex,
            int effectIndex,
            int? chainVersion,
            string resolvedKey,
            bool warmed,
            int firstBaseline
        )
        {
            ResolvedParameterTarget entry = new ResolvedParameterTarget
            {
                Address = address,
                Source = _graph.TryGetSource(nodeIndex, out DspSource source) ? source : null,
                NodeIndex = nodeIndex,
                EffectIndex = effectIndex,
                ChainVersion = chainVersion,
                ResolvedKey = resolvedKey,
                Warmed = warmed,
                FirstBaseline = Math.Max(0, firstBaseline),
            };
            if (TrackLiveParameters)
            {
                _nextBaseline = entry.FirstBaseline;
                (entry.Kind, entry.FirstHit) = Classify(nodeIndex, effectIndex, resolvedKey);
            }
            else if (0 <= firstBaseline && _baselines[firstBaseline].InitialValue.HasValue)
            {
                // Standalone renderers only use this flag to skip the check for a single readable target.
                entry.Kind = LiveParameterKind.Level;
            }

            entry.Confirmed = entry.Kind == LiveParameterKind.Level && 0 <= firstBaseline && _baselines[firstBaseline].Declared;
            if (0 <= existingIndex && existingIndex < _resolvedTargetCount)
            {
                _resolvedTargets[existingIndex] = entry;
                return existingIndex;
            }

            if (MaximumParameterBaselines <= _resolvedTargetCount)
            {
                return -1;
            }

            EnsureResolvedTargetCapacity(_resolvedTargetCount + 1);
            _resolvedTargets[_resolvedTargetCount] = entry;
            if (0 < _targetIndex.Length)
            {
                _targetIndex[FindTargetSlot(address)] = checked((short)(_resolvedTargetCount + 1));
            }

            ++_resolvedTargetCount;
            return _resolvedTargetCount - 1;
        }

        private bool CheckAtWrite(int target)
        {
            // A hidden level can become readable between scheduling and rendering.
            return target < 0 || !_resolvedTargets[target].Confirmed;
        }

        private bool CaptureBeforeWrite(DspSource source, DspEffect stage, string key)
        {
            return HasBaseline(source, stage, key) && !StopPending && IsPrepared;
        }

        private bool TrySetNodeParameter(int nodeIndex, int effectIndex, string parameterKey, float value, bool checkAtWrite, int target)
        {
            if (_graph.TryGetSource(nodeIndex, out DspSource source))
            {
                bool changed = (!checkAtWrite || CaptureBeforeWrite(source, null, parameterKey)) && source.TrySetParameter(parameterKey, value);
                if (changed && TrackLiveParameters)
                {
                    MarkApplied(source, null, parameterKey, value, target);
                }

                return changed;
            }

            if (_graph.TryGetChain(nodeIndex, out DspChain chain))
            {
                using DspChain.ParameterScope stages = new(chain);
                if (effectIndex < 0 && 1 < chain.Count)
                {
                    bool retry = false;
                    Broadcast direct = new();
                    return TryBroadcast(chain, parameterKey, value, null, LiveParameterKind.Hit, ref retry, ref direct);
                }

                int stage = Math.Max(0, effectIndex);
                if (checkAtWrite && stage < chain.Count && !CaptureBeforeWrite(null, chain[stage], parameterKey))
                {
                    return false;
                }

                bool changed = 0 <= effectIndex ? chain.TrySetParameter(effectIndex, parameterKey, value) : chain.TrySetParameter(parameterKey, value);
                if (changed && TrackLiveParameters)
                {
                    MarkApplied(null, chain[stage], parameterKey, value, target);
                }

                return changed;
            }

            return false;
        }

        private bool TryBroadcast(DspChain chain, string key, float value, DspLiveParameterChannel channel, LiveParameterKind phase, ref bool retry, ref Broadcast update)
        {
            bool applied = false;
            for (; update.Next < chain.Count && !StopPending; ++update.Next)
            {
                DspEffect stage = chain[update.Next];
                // A trigger can enable a later stage. Save that level just before writing it.
                bool level = false;
                if (channel == null)
                {
                    // Skip unbound additions until the next warmup. Keep the remaining stages in order.
                    if (!HasBaseline(null, stage, key))
                    {
                        continue;
                    }

                    if (StopPending)
                    {
                        return applied;
                    }
                }
                else
                {
                    LiveParameterKind access = ReadStage(stage, key);
                    if (MustWaitForLevel(access, update.Next, update.RequiredStage))
                    {
                        return applied;
                    }

                    if (access != LiveParameterKind.Level && update.Next < update.RequiredStage)
                    {
                        int bit = chain.RefusalIndex(update.Next);
                        if ((channel.RefusedLevels(update.Slot)[bit / 32] & (1u << (bit % 32))) != 0)
                        {
                            return applied;
                        }
                    }

                    if (access == default)
                    {
                        continue;
                    }

                    level = access == LiveParameterKind.Level;
                    if (phase == LiveParameterKind.Mixed && access == LiveParameterKind.Hit)
                    {
                        return applied;
                    }

                    if (!level && phase == LiveParameterKind.Level)
                    {
                        if (access == LiveParameterKind.Hidden)
                        {
                            RefuseLevel(chain, channel, ref update);
                        }

                        return applied;
                    }
                    else if (access == LiveParameterKind.Hidden)
                    {
                        continue;
                    }
                }

                if (!IsPrepared || (channel != null && (channel.Cancelled || channel.Interrupted)))
                {
                    return applied;
                }

                // A getter may throw before the first trigger. Only the setter can have fired it.
                if (!level)
                {
                    retry = false;
                }

                bool accepted = false;
                if (0 <= _firstPreview)
                {
                    BindStage(stage, key);
                }

                update.Attempted = true;
                bool isGate = !level && IsGate(null, stage, key);
                if (isGate && update.Edge.HasValue && !TrySendEdge(null, stage, key, update.Edge.Value, value, channel))
                {
                    return true;
                }

                try
                {
                    accepted = stage.TrySetParameter(key, value);
                }
                finally
                {
                    if (level && retry && !accepted)
                    {
                        RefuseLevel(chain, channel, ref update);
                    }
                }

                if (accepted)
                {
                    // MarkApplied finds the role of a direct write.
                    _hit = _hit || (channel != null && !level);
                    if (TrackLiveParameters && (channel == null || level || isGate))
                    {
                        MarkApplied(null, stage, key, value);
                    }

                    // A reset or a replacement starts again at zero. Keep every refusal until the hit fires.
                    applied = true;
                }
                else if (retry)
                {
                    return applied;
                }
            }

            retry = false;
            return applied;
        }

        /// <summary>Sends the first of two values to a gate. False if its setter cleared the channel, which cancels the second.</summary>
        private bool TrySendEdge(DspSource source, DspEffect stage, string key, float edge, float value, DspLiveParameterChannel channel)
        {
            bool sent = false;
            try
            {
                SetGate(source, stage, key, edge);
                sent = true;
            }
            finally
            {
                if (!sent && !channel.Cancelled)
                {
                    // A setter that throws must not leave the gate on the wrong side.
                    SetGate(source, stage, key, value);
                }
            }

            return !channel.Cancelled;
        }

        private void SetGate(DspSource source, DspEffect stage, string key, float value)
        {
            if ((source != null ? source.TrySetParameter(key, value) : stage.TrySetParameter(key, value)) && TrackLiveParameters)
            {
                MarkApplied(source, stage, key, value);
            }
        }

        private LiveParameterKind CheckDeclaration(DspSource source, DspEffect stage, string key)
        {
            LiveParameterKind kind = DeclaredKind(source, stage, key);
            if (kind != LiveParameterKind.Level)
            {
                return kind;
            }

            int index = FindBaseline(source, stage, key);
            if (0 <= index)
            {
                _baselines[index].Declared = true;
            }

            return kind;
        }

        private bool ReadLevel(DspSource source, DspEffect stage, string key, bool capture = true)
        {
            if (!(source != null ? source.TryGetParameter(key, out float value) : stage.TryGetParameter(key, out value)))
            {
                return false;
            }

            // A getter can change on the very next call. Keep the sample we actually observed.
            if (capture)
            {
                _ = HasBaseline(source, stage, key, value);
            }

            return true;
        }

        private LiveParameterKind ReadStage(DspEffect stage, string key, bool capture = true, bool finalHit = false)
        {
            if (ReadLevel(null, stage, key, capture))
            {
                return LiveParameterKind.Level;
            }

            // Bypass can hide both the getter and support for a declared level.
            LiveParameterKind declared = CheckDeclaration(null, stage, key);
            if (declared == LiveParameterKind.Level)
            {
                return LiveParameterKind.Hidden;
            }

            // A write-only last stage still checks SupportsParameter so custom stages can hide a hit dynamically.
            if (finalHit && declared == LiveParameterKind.Hit)
            {
                return stage.SupportsParameter(key) ? LiveParameterKind.Hit : default;
            }

            bool supported = DspParameterTable.SupportProbe.Check(null, stage, key, out float? sample);
            if (sample.HasValue)
            {
                _ = HasBaseline(null, stage, key, sample);
            }

            return !supported ? default
                : sample.HasValue ? LiveParameterKind.Level
                : LiveParameterKind.Hit;
        }

        private (LiveParameterKind kind, int firstHit) Classify(int nodeIndex, int effectIndex, string key, int start = 0, bool capture = true, int requiredStage = 0)
        {
            if (_graph.TryGetSource(nodeIndex, out DspSource source))
            {
                if (ReadLevel(source, null, key, capture))
                {
                    return (LiveParameterKind.Level, 0);
                }

                return (CheckDeclaration(source, null, key) == LiveParameterKind.Level ? LiveParameterKind.Hidden : LiveParameterKind.Hit, 0);
            }

            bool readable = false;
            int hidden = 0;
            if (_graph.TryGetChain(nodeIndex, out DspChain chain))
            {
                using DspChain.ParameterScope stages = new(chain);
                // The setter checks the same stages next. Keep its search at the start of this group.
                int first = _nextBaseline;
                int end = effectIndex < 0 ? chain.Count : effectIndex + 1;
                for (int slot = Math.Max(start, effectIndex); slot < end; ++slot)
                {
                    LiveParameterKind access = ReadStage(chain[slot], key, capture || (effectIndex < 0 && 1 < end));
                    if (access == LiveParameterKind.Level)
                    {
                        readable = true;
                    }
                    else if (MustWaitForLevel(access, slot, requiredStage))
                    {
                        // Even a custom level without a descriptor may disappear after a refusal.
                        _nextBaseline = first;
                        return (LiveParameterKind.Waiting, 0);
                    }
                    else if (access == LiveParameterKind.Hit)
                    {
                        // Never replay a broadcast that may already have fired a write-only trigger.
                        _nextBaseline = first;
                        return (readable ? LiveParameterKind.Mixed : LiveParameterKind.Hit, slot);
                    }
                    else if (access == LiveParameterKind.Hidden)
                    {
                        ++hidden;
                    }
                }

                _nextBaseline = first;
            }

            if (0 < hidden)
            {
                return (readable || 1 < hidden ? LiveParameterKind.Waiting : LiveParameterKind.Hidden, 0);
            }

            return (readable ? LiveParameterKind.Level : LiveParameterKind.Hit, 0);
        }

        /// <summary>The value of a gate, or the last scheduled one if that closes it, because a new timeline loses the schedule.</summary>
        private float LastGateValue(in ParameterBaseline gate)
        {
            float last = gate.GateValue.Value;
            for (int index = _eventIndex; index < _eventCount; ++index)
            {
                ref ScheduledEvent item = ref _events[index];
                if (
                    item.NodeIndex == gate.Node
                    && (item.EffectIndex < 0 || item.EffectIndex == gate.Slot)
                    && string.Equals(item.ParameterKey, gate.ParameterKey, StringComparison.Ordinal)
                )
                {
                    last = item.Value;
                }
            }

            return last < 0.5f ? last : gate.GateValue.Value;
        }

        private void MarkApplied(DspSource source, DspEffect effect, string key, float value, int target = -1)
        {
            // Record the effect at delivery. A later rack edit can move it or remove its slot.
            int hint =
                0 <= target ? _resolvedTargets[target].FirstBaseline
                : _nextBaseline == 0 ? _baselineCount - 1
                : _nextBaseline - 1;
            int index = FindBaseline(source, effect, key, hint);
            if (0 <= index)
            {
                ref ParameterBaseline baseline = ref _baselines[index];
                baseline.Applied = baseline.InitialValue.HasValue;
                baseline.GateValue = baseline.Applied ? null : value;
                _hit = _hit || !baseline.Applied;
            }
        }

        private void BindStage(DspEffect stage, string key)
        {
            int index = FindBaseline(null, stage, key);
            if (0 <= index)
            {
                _baselines[index].Preview = false;
            }
        }

        private bool HasBaseline(DspSource source, DspEffect effect, string parameterKey, float? sample = null)
        {
            int index = FindBaseline(source, effect, parameterKey);
            if (index < 0)
            {
                return false;
            }

            ref ParameterBaseline existing = ref _baselines[index];
            if (!existing.InitialValue.HasValue)
            {
                if (!sample.HasValue && existing.TryRead(out float value))
                {
                    sample = value;
                }

                if (sample.HasValue)
                {
                    _baselines[index].InitialValue ??= _graph.UnmodulatedValue(existing.Node, effect, parameterKey, sample);
                }
            }

            if (!existing.Declared && DeclaredKind(source, effect, parameterKey) == LiveParameterKind.Level)
            {
                _baselines[index].Declared = true;
            }

            _nextBaseline = index + 1 < _baselineCount ? index + 1 : 0;
            return true;
        }

        private int FindBaseline(DspSource source, DspEffect effect, string parameterKey, int hint = -1)
        {
            // The saved warmup position can be past the end after a drain discards unbound stages.
            int start = hint < 0 ? _nextBaseline : hint;
            if (_baselineCount <= start)
            {
                start = 0;
            }
            for (int offset = 0; offset < _baselineCount; ++offset)
            {
                int index = start + offset;
                if (_baselineCount <= index)
                {
                    index -= _baselineCount;
                }

                ref ParameterBaseline existing = ref _baselines[index];
                if (
                    ReferenceEquals(existing.Source, source)
                    && ReferenceEquals(existing.Effect, effect)
                    && string.Equals(existing.ParameterKey, parameterKey, StringComparison.Ordinal)
                )
                {
                    return index;
                }
            }

            return -1;
        }

        private (bool supported, float? sample, bool declared) FindControl(DspSource source, DspEffect effect, string key)
        {
            // A custom check can refuse writes even for a readable key.
            float? first = (source != null ? source.TryGetParameter(key, out float value) : effect.TryGetParameter(key, out value)) ? value : null;
            if (first.HasValue)
            {
                return (source != null ? source.SupportsParameter(key) : effect.SupportsParameter(key), first, false);
            }

            bool declared = TrackLiveParameters && CheckDeclaration(source, effect, key) == LiveParameterKind.Level;
            bool supported = declared || DspParameterTable.SupportProbe.Check(source, effect, key, out first);
            return (supported, first, declared);
        }

        private bool TryCaptureBaseline(DspSource source, DspEffect effect, string key, float? sample, int node, int slot = -1, bool declared = false)
        {
            if (HasBaseline(source, effect, key, sample))
            {
                return true;
            }

            if (!sample.HasValue && (source != null ? source.TryGetParameter(key, out float value) : effect.TryGetParameter(key, out value)))
            {
                sample = value;
            }

            if (MaximumParameterBaselines <= _baselineCount)
            {
                return false;
            }

            // Even a write-only key can become readable on a custom stage. Reserve its slot before accepting the key.
            declared = declared || DeclaredKind(source, effect, key) == LiveParameterKind.Level;
            EnsureBaselineCapacity(_baselineCount + 1);
            _baselines[_baselineCount] = new ParameterBaseline
            {
                Source = source,
                Effect = effect,
                Node = checked((byte)node),
                Declared = declared,
                Slot = slot,
                ParameterKey = key,
                InitialValue = _graph.UnmodulatedValue(node, effect, key, sample),
            };
            ++_baselineCount;
            return true;
        }

        private (bool valid, bool supported) CaptureChainBaselines(int node, DspChain chain, int effectIndex, string key, int start)
        {
            if (0 <= effectIndex)
            {
                DspEffect effect = chain[effectIndex];
                (bool accepts, float? initial, bool level) = FindControl(null, effect, key);
                return (accepts && TryCaptureBaseline(null, effect, key, initial, node, effectIndex, level), accepts);
            }

            // Keep the first read even if only a later stage accepts the key.
            bool supported = 0 < start;
            int first = 0;
            bool fits = true;
            float? sample = null;
            bool declared = false;
            for (; !supported && first < chain.Count; ++first)
            {
                DspEffect stage = chain[first];
                (supported, sample, declared) = FindControl(null, stage, key);
                if (supported)
                {
                    break;
                }

                if (fits && sample.HasValue && first + 1 < chain.Count)
                {
                    fits = TryCaptureBaseline(null, stage, key, sample, node, first);
                }
            }

            if (!supported || !fits)
            {
                return (false, supported);
            }

            DspEffect match = chain[first];
            for (int slot = start; slot < chain.Count; ++slot)
            {
                DspEffect stage = chain[slot];
                bool same = ReferenceEquals(stage, match);
                if (!TryCaptureBaseline(null, stage, key, same ? sample : null, node, slot, same && declared))
                {
                    return (false, true);
                }
            }

            return (true, true);
        }

        private bool FindStage(ref ParameterBaseline baseline, out DspChain chain)
        {
            (DspChain found, int node, int slot) = _graph.FindStage(baseline.Effect, baseline.Node, baseline.Slot);
            if (found != null)
            {
                baseline.Node = checked((byte)node);
                baseline.Slot = slot;
            }

            chain = found;
            return found != null;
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

            if (MaximumParameterBaselines < nextCapacity)
            {
                nextCapacity = MaximumParameterBaselines;
            }

            ParameterBaseline[] grown = new ParameterBaseline[nextCapacity];
            if (0 < _baselineCount)
            {
                Array.Copy(_baselines, 0, grown, 0, _baselineCount);
            }

            _baselines = grown;
        }

        private void EnsureResolvedTargetCapacity(int required)
        {
            int currentLength = _resolvedTargets.Length;
            if (required <= currentLength)
            {
                return;
            }

            int nextCapacity = currentLength == 0 ? InitialBaselineCapacity : currentLength * 2;
            if (nextCapacity < required)
            {
                nextCapacity = required;
            }

            if (MaximumParameterBaselines < nextCapacity)
            {
                nextCapacity = MaximumParameterBaselines;
            }

            ResolvedParameterTarget[] grown = new ResolvedParameterTarget[nextCapacity];
            if (0 < _resolvedTargetCount)
            {
                Array.Copy(_resolvedTargets, 0, grown, 0, _resolvedTargetCount);
            }

            _resolvedTargets = grown;
            if (InitialBaselineCapacity < nextCapacity)
            {
                _targetIndex = new short[nextCapacity * 2];
                for (int i = 0; i < _resolvedTargetCount; ++i)
                {
                    ref ResolvedParameterTarget entry = ref _resolvedTargets[i];
                    _targetIndex[FindTargetSlot(entry.Address)] = checked((short)(i + 1));
                }
            }
        }

        private void Invalidate()
        {
            _prepared = false;
            _graphVersion = 0;
            SampleRate = 0;
            BlockFrames = 0;
            Channels = 0;
            Seed = 0UL;
            TotalFrames = 0L;
            RenderedFrames = 0L;
            AppliedEventCount = 0;
            _bufferedOffset = 0;
            _bufferedCount = 0;
            _graphCursorFrame = 0L;
            ClearEvents();
            _graph = null;
            if (0 < _baselineCount)
            {
                Array.Clear(_baselines, 0, _baselineCount);
            }

            _baselineCount = 0;
            _firstPreview = -1;
            _nextBaseline = 0;
            if (0 < _resolvedTargetCount)
            {
                Array.Clear(_resolvedTargets, 0, _resolvedTargetCount);
            }

            _resolvedTargetCount = 0;
            _lastTarget = 0;
            Array.Clear(_targetIndex, 0, _targetIndex.Length);
        }

        internal struct Broadcast
        {
            public bool WaitingForLevel => RequiredStage < 0 || Next < RequiredStage;

            public object Owner;
            public long Pass;
            public int Node;
            public int Version;
            public int Next;
            public int Bits;

            // Last refused stage, one-based. A single target uses -1. Zero means none.
            public int RequiredStage;
            public int RefusedSlot;
            public object RefusedRack;

            // Indexed paths use physical slots. Broadcasts use distinct effects.
            public object[] RefusedControls;
            public int[] RefusedIndices;
            public int Slot;

            // The other side of a gate that changed twice before the drain.
            public float? Edge;

            // Several passes can apply parts of the same update in a single drain.
            public bool Counted;
            public bool Attempted;
            public bool CheckReservations;
        }

        // A parameter callback can run at setup, on a direct write, during modulation or on reset.
        private readonly struct ParameterScope : IDisposable
        {
            private readonly DspRenderer _renderer;

            public ParameterScope(DspRenderer renderer)
            {
                _renderer = renderer;
                ++renderer._parameterDepth;
            }

            public void Dispose()
            {
                if (--_renderer._parameterDepth == 0)
                {
                    _renderer._reservedUntil = 0L;
                }
            }
        }

        private struct ScheduledEvent
        {
            public long Frame;
            public int NodeIndex;
            public int EffectIndex;
            public string ParameterKey;
            public float Value;
            public bool CheckAtWrite;
            public short TargetIndex;
        }

        private struct ParameterBaseline
        {
            public DspSource Source;
            public DspEffect Effect;
            public byte Node;
            public bool Declared;
            public bool RestorePending;
            public bool Preview;
            public bool Applied;
            public int Slot;
            public string ParameterKey;
            public float? InitialValue;

            // The last value of a control that cannot be read. Only a gate keeps it through a device change.
            public float? GateValue;

            public bool TryRead(out float value)
            {
                return Source != null ? Source.TryGetParameter(ParameterKey, out value) : Effect.TryGetParameter(ParameterKey, out value);
            }
        }

        private struct ResolvedParameterTarget
        {
            public DspParameterAddress Address;
            public DspSource Source;
            public int NodeIndex;
            public int EffectIndex;
            public int? ChainVersion;
            public string ResolvedKey;
            public bool Warmed;
            public bool Confirmed;
            public bool Refreshing;
            public int FirstBaseline;
            public int FirstHit;
            public LiveParameterKind Kind;
            public short Successor;
        }
    }

    internal enum LiveParameterKind : byte
    {
        [Obsolete("Only a slot seen during this pass has a known kind.", true)]
        Unknown = 0,
        Level = 1,
        Hidden = 2,
        Hit = 3,
        Waiting = 4,
        Mixed = 5,
    }
}
