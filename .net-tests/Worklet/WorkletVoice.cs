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

        // In the order of the frames. The renderer keeps its schedule for a restart and takes a limited number of changes, so this list has the same limit.
        private readonly List<(int Parameter, long Frame, float Value)> _schedule = new();

        private readonly List<int> _repeated = new();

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
            // A live hit can come before a scheduled one that the main thread already told about.
            _startFrame = Math.Max(_startFrame, Math.Min(Math.Max(frame, Frame), _producer.Renderer.TotalFrames - 1L));
        }

        public void Post(int parameter, float value)
        {
            _ = _channel.TryWrite(_parameters[parameter], value);
        }

        /// <summary>Applies each posted change to the audio that renders next.</summary>
        public void Drain()
        {
            _ = _producer.DrainParameters(_channel);
        }

        public void Restore(int parameter, float value)
        {
            _ = _producer.TryApplyParameter(_parameters[parameter], value);
        }

        /// <summary>Applies the scheduled changes of a parameter from <paramref name="frame"/> again, when they have passed. They come after a live change that arrived late.</summary>
        public void Repeat(int parameter, long frame)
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
