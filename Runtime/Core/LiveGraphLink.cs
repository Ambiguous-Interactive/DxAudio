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

        private readonly Dictionary<DspParameterAddress, int> _parameters = new();
        private ILiveGraphSink _sink;
        private IPausableLiveAudioSink _pausable;

        // The copy drains its own channel, so that a value from another thread cannot reach only one of the two graphs.
        private DspLiveParameterChannel _copies;
        private long _leadFrames;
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
            Rewind();
        }

        /// <summary>Forgets the start and the changes that wait. The sink's own stop rewinds the graph.</summary>
        public void Rewind()
        {
            _copies?.ClearPending();
            _startPending = false;
            _started = false;
            HasPlayed = false;
            LastPumpMilliseconds = 0d;
            PeakPumpMilliseconds = 0d;
        }

        /// <summary>Starts the graph now, or with the first <see cref="Pump"/> that finds the platform ready.</summary>
        public void Start()
        {
            _startPending = IsOpen && !_started;
            StartWhenReady();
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
            for (int slot = 0; slot < boundCount; ++slot)
            {
                if (!channel.TryTake(slot, out float? edge, out float value) || !channel.TryGetBoundSlot(slot, out DspParameterAddress address))
                {
                    continue;
                }

                int parameter = FindParameter(address);
                if (edge.HasValue)
                {
                    _sink.PostParameter(parameter, edge.Value);
                    _ = _copies.TryWrite(address, edge.Value);
                }

                _sink.PostParameter(parameter, value);
                _ = _copies.TryWrite(address, value);
            }

            _ = copy.DrainParameters(_copies);
            StartWhenReady();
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

            _sink.ScheduleParameter(FindParameter(address), frame, value);
            return true;
        }

        /// <summary>Sends a value that the main thread put back on its copy after a device change.</summary>
        public void Restore(in DspParameterAddress address, float value)
        {
            _sink?.RestoreParameter(FindParameter(address), value);
        }

        /// <summary>Whether the platform's graph has an active source, or waits for a start or for a change that can begin one.</summary>
        public bool HasActiveSources(DspLiveGraphProducer copy, DspLiveParameterChannel channel)
        {
            return _startPending || (IsOpen && 0 < channel.PendingCount) || (IsReady ? _sink.HasActiveSources : copy.HasActiveSources);
        }

        // A change that waits in the channel is replaced by the next one. A message to a paused audio thread would only pile up.
        private bool CanSend()
        {
            return IsReady && !(_pausable != null && _pausable.IsPaused);
        }

        private void StartWhenReady()
        {
            if (_startPending && CanSend())
            {
                _startPending = false;
                _started = true;
                HasPlayed = true;
                _sink.StartGraph();
            }
        }

        /// <summary>Runs <paramref name="copy"/> to one lead ahead of the sound, where a scheduled change still arrives in time.</summary>
        /// <remarks>
        /// A live change less than one lead before a scheduled change of the same parameter comes after it on the copy, and before
        /// it in the sound. That is only heard when the device changes, or the platform fails, before the next change.
        /// </remarks>
        private void Follow(DspLiveGraphProducer copy)
        {
            if (_started)
            {
                copy.Renderer.FollowTo(NextSchedulableFrame(copy));
            }
        }

        private int FindParameter(in DspParameterAddress address)
        {
            if (!_parameters.TryGetValue(address, out int parameter))
            {
                parameter = _sink.AddParameter(address);
                _parameters.Add(address, parameter);
            }

            return parameter;
        }
    }
}
