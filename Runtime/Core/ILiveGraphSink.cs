namespace WallstopStudios.DxAudio
{
    /// <summary>A platform sink that can render a graph on its own audio thread, so that a busy main thread cannot interrupt it.</summary>
    internal interface ILiveGraphSink
    {
        /// <summary>How far the platform is with the graph of the last <see cref="TryOpenGraph"/>.</summary>
        LiveGraphState GraphState { get; }

        /// <summary>The graph frame that plays about now, or 0 before the start.</summary>
        long GraphFrame { get; }

        /// <summary>Whether a source of the graph is active, or a start of <see cref="ExpectStart"/> has not played yet.</summary>
        bool HasActiveSources { get; }

        /// <summary>Gives the platform a <c>dxaudio-graph</c> document to render. Returns false when it never can.</summary>
        bool TryOpenGraph(string document, ulong seed, long totalFrames, int parameterCapacity);

        /// <summary>Names a parameter for the calls below and returns its number.</summary>
        int AddParameter(in DspParameterAddress address);

        /// <summary>Gives a parameter the next place in the order of live changes. Of two that reach one value, the later one wins.</summary>
        void BindParameter(int parameter);

        /// <summary>Queues a live change of a bound parameter. All the changes of one frame arrive together.</summary>
        /// <param name="frame">Where the change comes in the order of the scheduled ones, or -1 when the order does not matter. A gate waits for a scheduled change before that frame. A level applies at once, and again after such a change.</param>
        void PostParameter(int parameter, float value, long frame);

        /// <summary>Sets a parameter back to the value it had on an earlier output.</summary>
        void RestoreParameter(int parameter, float value);

        /// <summary>Sets a parameter on a graph frame, or on the next one that renders when the frame has passed.</summary>
        void ScheduleParameter(int parameter, long frame, float value);

        /// <summary>Tells that a change which can begin a source applies on <paramref name="frame"/>, or on the next one that renders when the frame has passed.</summary>
        void ExpectStart(long frame);

        /// <summary>Plays the graph from its first frame. <see cref="ILiveAudioSink.Stop"/> stops and rewinds it.</summary>
        void StartGraph();
    }
}
