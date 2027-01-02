namespace WallstopStudios.DxAudio
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;

    /// <summary>
    /// Keeps a graph on a platform's audio thread in step with a copy on the main thread. The copy makes no sound. It checks the
    /// parameters, and it holds the levels and the schedule for a device change or for a platform that fails.
    /// </summary>
    internal sealed class LiveGraphLink
    {
        /// <summary>Whether the platform renders the graph or still loads.</summary>
        public bool IsOpen => _sink != null;

        /// <summary>Whether the platform's audio thread renders the graph.</summary>
        public bool IsReady => _sink != null && _sink.GraphState == LiveGraphState.Ready;

        /// <summary>Whether the platform gave up, so that the main thread must render.</summary>
        public bool HasFailed => _sink != null && _sink.GraphState == LiveGraphState.Failed;

        /// <summary>Whether the platform played a part of the graph.</summary>
        public bool HasPlayed { get; private set; }

        /// <summary>Wall time of the last <see cref="Pump"/>, in milliseconds.</summary>
        public double LastPumpMilliseconds { get; private set; }

        /// <summary>Longest wall time of a <see cref="Pump"/> since the start, in milliseconds.</summary>
        public double PeakPumpMilliseconds { get; private set; }

        private readonly Dictionary<DspParameterAddress, LinkedParameter> _parameters = new();

        // The parameters in the slot order of the voice's channel.
        private readonly List<LinkedParameter> _slots = new();

        // The frames of the scheduled changes that can begin a source, in order. The copy keeps its schedule for a restart, so these stay too.
        private readonly List<long> _startFrames = new();
        private ILiveGraphSink _sink;
        private IPausableLiveAudioSink _pausable;

        // The copy drains its own channel, so that a value from another thread cannot reach only one of the two graphs.
        private DspLiveParameterChannel _copies;
        private long _leadFrames;

        // Where a live change of this update applies on the main thread, and the last frame with a scheduled change.
        private long _changeFrame;
        private long _lastScheduledFrame = -1L;
        private bool _startPending;
        private bool _started;

        /// <summary>Gives <paramref name="graph"/> to <paramref name="sink"/>. False when the sink cannot take it, or when the document format does not know a node.</summary>
        public bool TryOpen(ILiveAudioSink sink, DspGraph graph, ulong seed, long totalFrames, int parameterCapacity, double leadSeconds)
        {
            Close();
            if (
                sink is not ILiveGraphSink graphSink
                || !DspGraphJson.TryExport(graph.ToFlatDefinition(graph.InputNode, graph.OutputNode), out string document, out _)
                || !graphSink.TryOpenGraph(document, seed, totalFrames, parameterCapacity)
            )
            {
                return false;
            }

            _sink = graphSink;
            _pausable = sink as IPausableLiveAudioSink;
            _copies = new DspLiveParameterChannel(parameterCapacity);
            _leadFrames = AudioMath.CeilingToInt(leadSeconds * sink.SampleRate, 0, int.MaxValue);
            return true;
        }

        public void Close()
        {
            _sink = null;
            _pausable = null;
            _copies = null;
            _parameters.Clear();
            _slots.Clear();
            _startFrames.Clear();
            _lastScheduledFrame = -1L;
            Rewind();
        }

        /// <summary>Forgets the start and the changes that wait. The sink's own stop rewinds the graph.</summary>
        public void Rewind()
        {
            _copies?.ClearPending();
            _startPending = false;
            _started = false;
            _changeFrame = 0L;
            HasPlayed = false;
            LastPumpMilliseconds = 0d;
            PeakPumpMilliseconds = 0d;
        }

        /// <summary>Starts the graph now, or with the first <see cref="Pump"/> that finds the platform ready.</summary>
        public void Start(DspLiveGraphProducer copy)
        {
            _startPending = IsOpen && !_started;
            StartWhenReady(copy);
            _changeFrame = _started ? copy.NextSchedulableFrame : 0L;
        }

        /// <summary>The first graph frame that a new change can still reach.</summary>
        public long NextSchedulableFrame(DspLiveGraphProducer copy)
        {
            return Math.Max(copy.NextSchedulableFrame, _started ? _sink.GraphFrame + _leadFrames : 0L);
        }

        /// <summary>Sends the changes of <paramref name="channel"/> to the platform and applies them to <paramref name="copy"/>.</summary>
        public void Pump(DspLiveGraphProducer copy, DspLiveParameterChannel channel)
        {
            if (!CanSend())
            {
                return;
            }

            long startTimestamp = Stopwatch.GetTimestamp();
            Follow(copy);
            int boundCount = channel.BoundCount;

            // A change of a whole rack and one of a single effect in it apply in slot order, so all three channels need the same slots.
            for (int slot = _copies.BoundCount; slot < boundCount; ++slot)
            {
                LinkedParameter bound = FindSlot(copy, channel, slot);
                _sink.BindParameter(NumberOf(bound));
                _ = _copies.TryBind(bound.Address, out _);
            }

            bool begins = false;
            bool repeats = false;
            for (int slot = 0; slot < boundCount; ++slot)
            {
                if (!channel.TryTake(slot, out float? edge, out float value))
                {
                    continue;
                }

                LinkedParameter parameter = _slots[slot];
                if (edge.HasValue)
                {
                    _sink.PostParameter(parameter.Number, edge.Value);
                    _ = _copies.TryWriteBound(slot, edge.Value);
                }

                _sink.PostParameter(parameter.Number, value);
                _ = _copies.TryWriteBound(slot, value);
                begins = begins || parameter.Begins(edge, value);
                parameter.Repeats = _started && _changeFrame <= _lastScheduledFrame && !parameter.IsTrigger;
                repeats = repeats || parameter.Repeats;
            }

            // After a long frame, the sound can be past an event that comes after these changes, such as the end of a note that starts now.
            for (int slot = 0; repeats && slot < boundCount; ++slot)
            {
                LinkedParameter parameter = _slots[slot];
                if (parameter.Repeats)
                {
                    parameter.Repeats = false;
                    _sink.RepeatParameter(parameter.Number, _changeFrame);
                }
            }

            if (0 < copy.DrainParameters(_copies) && _started)
            {
                // The sound comes to these events after the live changes, except to one that plays while the message is on its way.
                copy.Renderer.RepeatEventsSince(Math.Min(_changeFrame, _sink.GraphFrame));
            }

            if (begins && _started)
            {
                _sink.ExpectStart(0L);
            }

            StartWhenReady(copy);
            _changeFrame = _started ? copy.NextSchedulableFrame : 0L;
            LastPumpMilliseconds = (Stopwatch.GetTimestamp() - startTimestamp) * 1000d / Stopwatch.Frequency;
            PeakPumpMilliseconds = Math.Max(PeakPumpMilliseconds, LastPumpMilliseconds);
        }

        /// <summary>Schedules a change on both graphs, when <paramref name="copy"/> accepts it.</summary>
        /// <remarks>
        /// The copy moves only with <see cref="Pump"/>, so a frame from <see cref="NextSchedulableFrame"/> stays good for the whole update.
        /// The sound goes on in that time. A change that comes more than one lead late applies to the audio that renders next.
        /// </remarks>
        public bool TrySchedule(DspLiveGraphProducer copy, long frame, in DspParameterAddress address, float value)
        {
            if (!copy.TryScheduleParameter(frame, address, value))
            {
                return false;
            }

            LinkedParameter parameter = FindParameter(copy, address);
            _sink.ScheduleParameter(NumberOf(parameter), frame, value);
            _lastScheduledFrame = Math.Max(_lastScheduledFrame, frame);
            if (parameter.Begins(value))
            {
                _startFrames.Insert(CountStartsBefore(frame), frame);
            }

            return true;
        }

        /// <summary>Sends a value that the main thread put back on its copy after a device change.</summary>
        public void Restore(DspLiveGraphProducer copy, in DspParameterAddress address, float value)
        {
            _sink?.RestoreParameter(NumberOf(FindParameter(copy, address)), value);
        }

        /// <summary>Whether a source is active, or the voice waits for its start or for a change that begins a source.</summary>
        public bool HasActiveSources(DspLiveGraphProducer copy, DspLiveParameterChannel channel)
        {
            // The copy does not render, so its sources never end: right until the start. A stopped voice sends no hit that waits.
            return _startPending || (_started && HasWaitingStart(copy, channel)) || (_started && IsReady ? _sink.HasActiveSources : copy.HasActiveSources);
        }

        // A change that waits in the channel is replaced by the next one. A message to a paused audio thread would only pile up.
        private bool CanSend()
        {
            return IsReady && !(_pausable != null && _pausable.IsPaused);
        }

        private void StartWhenReady(DspLiveGraphProducer copy)
        {
            if (_startPending && CanSend())
            {
                _startPending = false;
                _started = true;
                HasPlayed = true;
                _sink.StartGraph();
                Follow(copy);
            }
        }

        // A level that changes in each frame always waits here, so only a change that begins a source counts.
        private bool HasWaitingStart(DspLiveGraphProducer copy, DspLiveParameterChannel channel)
        {
            int boundCount = IsOpen ? channel.BoundCount : 0;
            for (int slot = 0; slot < boundCount; ++slot)
            {
                if (channel.TryPeek(slot, out float? edge, out float value) && FindSlot(copy, channel, slot).Begins(edge, value))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>Runs <paramref name="copy"/> to one lead ahead of the sound, where a scheduled change still arrives in time.</summary>
        private void Follow(DspLiveGraphProducer copy)
        {
            if (!_started)
            {
                return;
            }

            long from = copy.NextSchedulableFrame;
            copy.Renderer.FollowTo(NextSchedulableFrame(copy));
            int passed = CountStartsBefore(copy.NextSchedulableFrame);
            if (0 < passed && from <= _startFrames[passed - 1])
            {
                _sink.ExpectStart(_startFrames[passed - 1]);
            }
        }

        private int CountStartsBefore(long frame)
        {
            int low = 0;
            int high = _startFrames.Count;
            while (low < high)
            {
                int middle = low + ((high - low) / 2);
                if (_startFrames[middle] < frame)
                {
                    low = middle + 1;
                }
                else
                {
                    high = middle;
                }
            }

            return low;
        }

        private LinkedParameter FindSlot(DspLiveGraphProducer copy, DspLiveParameterChannel channel, int slot)
        {
            int next = _slots.Count;
            while (next <= slot && channel.TryGetBoundSlot(next, out DspParameterAddress address))
            {
                _slots.Add(FindParameter(copy, address));
                ++next;
            }

            return _slots[slot];
        }

        private LinkedParameter FindParameter(DspLiveGraphProducer copy, in DspParameterAddress address)
        {
            if (!_parameters.TryGetValue(address, out LinkedParameter parameter))
            {
                parameter = new LinkedParameter(copy.Renderer.Graph, address);
                _parameters.Add(address, parameter);
            }

            return parameter;
        }

        private int NumberOf(LinkedParameter parameter)
        {
            if (parameter.Number < 0)
            {
                parameter.Number = _sink.AddParameter(parameter.Address);
            }

            return parameter.Number;
        }

        private sealed class LinkedParameter
        {
            public DspParameterAddress Address { get; }

            /// <summary>The platform's number of the parameter, or -1 before it has one.</summary>
            public int Number { get; set; } = -1;

            /// <summary>Whether the scheduled changes that have passed apply again after the live ones of this update.</summary>
            public bool Repeats { get; set; }

            /// <summary>Whether each value above 0 is a hit, so that a second one sounds twice.</summary>
            public bool IsTrigger { get; }

            private readonly bool _isGate;

            public LinkedParameter(DspGraph graph, in DspParameterAddress address)
            {
                Address = address;
                if (
                    graph.TryFindNode(address.Node, out int node)
                    && graph.TryGetSource(node, out DspSource source)
                    && source.TryGetParameterDescriptor(address.Key, out DspParameterDescriptor descriptor)
                )
                {
                    _isGate = descriptor.IsGate;
                    IsTrigger = descriptor.IsWriteOnly && !descriptor.IsGate;
                }
            }

            /// <summary>Whether a live change begins a source, with the value that it replaced on the other side of 0.5.</summary>
            public bool Begins(float? edge, float value)
            {
                return Begins(value) || (edge.HasValue && Begins(edge.Value));
            }

            /// <summary>Whether a value begins a source: a trigger above 0, or an open gate. No level does, and an open gate keeps its source active.</summary>
            public bool Begins(float value)
            {
                return _isGate ? 0.5f <= value : IsTrigger && 0f < value;
            }
        }
    }
}
