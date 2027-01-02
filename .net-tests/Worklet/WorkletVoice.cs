namespace WallstopStudios.DxAudio.Worklet
{
    using System;
    using System.Collections.Generic;

    /// <summary>One live graph on the audio thread. It runs the same producer and parameter channel as a voice on the main thread.</summary>
    internal sealed class WorkletVoice
    {
        /// <summary>Whether a source of the graph is active, or the frame of an expected start has not played.</summary>
        public bool HasActiveSources => Frame <= _startFrame || _producer.HasActiveSources;

        /// <summary>The next graph frame that <see cref="Render"/> gives.</summary>
        public long Frame => _producer.RenderedFrames;

        /// <summary>Interleaved samples of the last <see cref="Render"/>.</summary>
        public float[] Block { get; }

        internal DspLiveGraphProducer Producer => _producer;

        private readonly DspLiveGraphProducer _producer = new();
        private readonly DspLiveParameterChannel _channel;
        private readonly List<DspParameterAddress> _parameters = new();

        // For each parameter, the first one with the same node and key. Such addresses can reach the same effect.
        private readonly List<int> _targets = new();

        // For each parameter, whether it is a gate, and whether its last live open waited. The close then waits too, so that the note keeps its length.
        private readonly List<(bool IsGate, bool Waited)> _gates = new();

        // In the order of the frames. The renderer keeps its schedule for a restart and takes a limited number of changes, so this list has the same limit.
        private readonly List<(int Parameter, long Frame, float Value)> _schedule = new();

        private readonly List<int> _repeated = new();

        // Live changes with their frame: the ones of this message, and the ones that apply after a scheduled change before them.
        private readonly List<(int Parameter, long Frame)> _posted = new();
        private readonly List<(int Parameter, long Frame, float Value)> _waiting = new();

        private long _startFrame = -1L;
        private bool _isLate;

        private WorkletVoice(float[] block, int parameterCapacity)
        {
            Block = block;
            _channel = new DspLiveParameterChannel(parameterCapacity);
        }

        /// <summary>Builds the graph of a <c>dxaudio-graph</c> document. On failure, <paramref name="error"/> names the reason.</summary>
        public static bool TryOpen(
            string document,
            int sampleRate,
            int channels,
            int blockFrames,
            ulong seed,
            long totalFrames,
            int parameterCapacity,
            Func<int, float[]> allocateBlock,
            out WorkletVoice voice,
            out string error
        )
        {
            voice = null;
            if (!DspGraphJson.TryImport(document, out DspModuleDefinition definition, out IReadOnlyList<DspGraphJsonError> errors))
            {
                error = errors[0].ToString();
                return false;
            }

            if (!DspModuleFlattener.TryFlatten(definition, out DspGraph graph, out DspModuleFlattenResult flatten))
            {
                error = flatten.Problems[0];
                return false;
            }

            WorkletVoice opened = new(allocateBlock(blockFrames * channels), parameterCapacity);
            if (!opened._producer.TryPrepare(graph, flatten.InputNode, flatten.OutputNode, sampleRate, blockFrames, channels, seed, totalFrames, out error))
            {
                return false;
            }

            voice = opened;
            return true;
        }

        public int AddParameter(in DspParameterAddress address)
        {
            int number = _parameters.Count;
            int target = 0;
            while (target < number && !(_parameters[target].Node.Equals(address.Node) && string.Equals(_parameters[target].Key, address.Key, StringComparison.Ordinal)))
            {
                ++target;
            }

            _parameters.Add(address);
            _targets.Add(target);
            bool isGate =
                _producer.Renderer.Graph.TryFindNode(address.Node, out int node)
                && _producer.Renderer.Graph.TryGetSource(node, out DspSource source)
                && source.TryGetParameterDescriptor(address.Key, out DspParameterDescriptor descriptor)
                && descriptor.IsGate;
            _gates.Add((isGate, false));
            return number;
        }

        /// <summary>Gives the parameter the next place in the order in which <see cref="Drain"/> applies the changes.</summary>
        public void Bind(int parameter)
        {
            _ = _channel.TryBind(_parameters[parameter], out _);
        }

        /// <summary>Counts as active until <paramref name="frame"/>, or the next one when it has passed, has played.</summary>
        public void ExpectStart(long frame)
        {
            // The live change that begins the source can be one that waits.
            int waiting = _waiting.Count;
            frame = 0 < waiting ? Math.Max(frame, _waiting[waiting - 1].Frame) : frame;

            // A live hit can come before a scheduled one that the main thread already told about.
            _startFrame = Math.Max(_startFrame, Math.Min(Math.Max(frame, Frame), _producer.Renderer.TotalFrames - 1L));
        }

        /// <summary>Queues a live change for <see cref="Drain"/>.</summary>
        /// <param name="frame">Where the change comes in the order of the scheduled ones, as on the main thread, or -1 when the order does not matter.</param>
        public void Post(int parameter, float value, long frame)
        {
            if (0L <= frame)
            {
                int first = CountBefore(_producer.NextSchedulableFrame);
                bool isOpen = 0.5f <= value;
                (bool isGate, bool waited) = _gates[parameter];
                bool waits = HasScheduled(parameter, first, CountBefore(frame)) || (isGate && (IsWaiting(parameter) || (!isOpen && waited)));
                _gates[parameter] = (isGate, isOpen ? waits : waited);
                if (!waits)
                {
                    // No scheduled change is before this one, so the older ones need not wait either.
                    ApplyWaiting(parameter, long.MaxValue);
                    _posted.Add((parameter, frame));
                }
                else if (isGate)
                {
                    _waiting.Add((parameter, frame, value));
                    return;
                }
                else
                {
                    // A level applies now, for a note of this message, and again in its place. An older value would only come back.
                    RemoveWaiting(parameter);
                    _waiting.Add((parameter, frame, value));
                }
            }

            _ = _channel.TryWrite(_parameters[parameter], value);
        }

        /// <summary>Applies each posted change to the audio that renders next. A scheduled change that passed and comes after it applies again.</summary>
        public void Drain()
        {
            _ = _producer.DrainParameters(_channel);
            foreach ((int parameter, long frame) in _posted)
            {
                Repeat(parameter, frame);
            }

            _posted.Clear();
        }

        public void Restore(int parameter, float value)
        {
            _ = _producer.TryApplyParameter(_parameters[parameter], value);
        }

        /// <summary>Schedules a change. One that comes late applies to the audio that renders next, and a later change of the same parameter still wins.</summary>
        public void Schedule(int parameter, long frame, float value)
        {
            long next = _producer.NextSchedulableFrame;
            int place = CountBefore(frame + 1L);
            if (next <= frame)
            {
                _ = _producer.TryScheduleParameter(frame, _parameters[parameter], value);
            }
            else
            {
                _isLate = true;
                ApplyLate(place, parameter, value, CountBefore(next + 1L));
            }

            _schedule.Insert(place, (parameter, frame, value));
        }

        /// <summary>Goes back to the first frame and the first levels. Each scheduled change then plays on its own frame, as on the main thread.</summary>
        public void Reset()
        {
            _startFrame = -1L;
            _channel.ClearPending();
            _posted.Clear();
            _waiting.Clear();
            int count = _gates.Count;
            for (int index = 0; index < count; ++index)
            {
                _gates[index] = (_gates[index].IsGate, false);
            }

            _producer.Reset();
            if (!_isLate)
            {
                return;
            }

            _isLate = false;
            _producer.Renderer.ClearEvents();
            foreach ((int parameter, long frame, float value) in _schedule)
            {
                _ = _producer.TryScheduleParameter(frame, _parameters[parameter], value);
            }
        }

        public void Render(int frames)
        {
            _producer.Render(Block, frames, _producer.Channels, _producer.RenderedFrames);
            if (0 < _waiting.Count)
            {
                ApplyWaiting(-1, _producer.NextSchedulableFrame);
            }
        }

        // Applies the waiting changes up to a frame, in their order: the ones of each parameter, or only of the ones that share a target.
        private void ApplyWaiting(int parameter, long last)
        {
            int kept = 0;
            int count = _waiting.Count;
            for (int index = 0; index < count; ++index)
            {
                (int other, long frame, float value) = _waiting[index];
                if (last < frame || (0 <= parameter && _targets[other] != _targets[parameter]))
                {
                    _waiting[kept] = _waiting[index];
                    ++kept;
                    continue;
                }

                _ = _producer.TryApplyParameter(_parameters[other], value);
                Repeat(other, frame);
            }

            _waiting.RemoveRange(kept, count - kept);
        }

        private void RemoveWaiting(int parameter)
        {
            for (int index = _waiting.Count - 1; 0 <= index; --index)
            {
                if (_waiting[index].Parameter == parameter)
                {
                    _waiting.RemoveAt(index);
                }
            }
        }

        private bool IsWaiting(int parameter)
        {
            foreach ((int other, _, _) in _waiting)
            {
                if (_targets[other] == _targets[parameter])
                {
                    return true;
                }
            }

            return false;
        }

        private bool HasScheduled(int parameter, int first, int end)
        {
            for (int index = first; index < end; ++index)
            {
                if (_targets[_schedule[index].Parameter] == _targets[parameter])
                {
                    return true;
                }
            }

            return false;
        }

        private void Repeat(int parameter, long frame)
        {
            int end = CountBefore(_producer.NextSchedulableFrame);
            for (int index = CountBefore(frame); index < end; ++index)
            {
                (int other, _, float value) = _schedule[index];
                if (_targets[other] == _targets[parameter])
                {
                    _ = _producer.TryApplyParameter(_parameters[other], value);
                }
            }
        }

        // The changes from place to end are for later frames, and each of them has applied already or does so with the next frame.
        private void ApplyLate(int place, int parameter, float value, int end)
        {
            int target = _targets[parameter];
            for (int index = place; index < end; ++index)
            {
                int other = _schedule[index].Parameter;
                if (other == parameter || (_targets[other] == target && !_parameters[other].EffectIndex.HasValue))
                {
                    return;
                }
            }

            _ = _producer.TryApplyParameter(_parameters[parameter], value);
            if (_parameters[parameter].EffectIndex.HasValue)
            {
                return;
            }

            // An address without an effect changed each effect of its chain, so the last later change of each single effect applies again.
            _repeated.Clear();
            for (int index = end - 1; place <= index; --index)
            {
                (int other, _, float later) = _schedule[index];
                if (_targets[other] == target && !_repeated.Contains(other))
                {
                    _repeated.Add(other);
                    _ = _producer.TryApplyParameter(_parameters[other], later);
                }
            }
        }

        private int CountBefore(long frame)
        {
            int low = 0;
            int high = _schedule.Count;
            while (low < high)
            {
                int middle = low + ((high - low) / 2);
                if (_schedule[middle].Frame < frame)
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
    }
}
