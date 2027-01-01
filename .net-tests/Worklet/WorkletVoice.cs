namespace WallstopStudios.DxAudio.Worklet
{
    using System;
    using System.Collections.Generic;

    /// <summary>One live graph on the audio thread. It runs the same producer and parameter channel as a voice on the main thread.</summary>
    internal sealed class WorkletVoice
    {
        /// <summary>Whether a source of the graph is active.</summary>
        public bool HasActiveSources => _producer.HasActiveSources;

        /// <summary>The next graph frame that <see cref="Render"/> gives.</summary>
        public long Frame => _producer.RenderedFrames;

        /// <summary>Interleaved samples of the last <see cref="Render"/>.</summary>
        public float[] Block { get; }

        internal DspLiveGraphProducer Producer => _producer;

        private readonly DspLiveGraphProducer _producer = new();
        private readonly DspLiveParameterChannel _channel;
        private readonly List<DspParameterAddress> _parameters = new();
        private readonly List<long> _lastFrames = new();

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
            _parameters.Add(address);
            _lastFrames.Add(-1L);
            return _parameters.Count - 1;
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

        /// <summary>Schedules a change. One that comes late applies to the audio that renders next.</summary>
        public void Schedule(int parameter, long frame, float value)
        {
            long next = _producer.NextSchedulableFrame;
            long last = _lastFrames[parameter];
            if (frame < last && last < next)
            {
                // Both frames have passed, and the value of the later one stays.
                return;
            }

            _lastFrames[parameter] = Math.Max(frame, last);
            _ = _producer.TryScheduleParameter(Math.Max(frame, next), _parameters[parameter], value);
        }

        /// <summary>Goes back to the first frame and the first levels. The schedule stays, as on the main thread.</summary>
        public void Reset()
        {
            _channel.ClearPending();
            _producer.Reset();
        }

        public void Render(int frames)
        {
            _producer.Render(Block, frames, _producer.Channels, _producer.RenderedFrames);
        }
    }
}
