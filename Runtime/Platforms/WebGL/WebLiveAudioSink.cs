namespace WallstopStudios.DxAudio.WebGL
{
    using System;
    using System.Runtime.InteropServices;
    using System.Text;
    using UnityEngine;
    using UnityEngine.Scripting;

    /// <summary>
    /// WebGL live-audio sink backed by a single-clock Web Audio <c>.jslib</c> bridge.
    /// <see cref="DspLiveVoice"/> uses it in WebGL players without any setup.
    /// </summary>
    [Preserve]
    public sealed class WebLiveAudioSink : ILiveAudioSink, IPausableLiveAudioSink, ILiveGraphSink, IDisposable
    {
        // A double holds each integer up to this, and no page plays that long.
        private const long MaximumExactFrames = 1L << 53;

        /// <summary>Whether the underlying Web Audio stream handle is open.</summary>
        public bool IsOpen => 0 < _handle;

        /// <summary>Sample rate the stream was created with, in hertz.</summary>
        public int SampleRate { get; }

        /// <summary>Interleaved channel count (1 for mono, 2 for stereo).</summary>
        public int Channels { get; }

        /// <summary>Current buffered audio ahead of the browser audio clock, in seconds.</summary>
        public double BufferedSeconds => IsOpen ? DxAudioWebGetBufferedSeconds(_handle) : -1d;

        /// <summary>Total late-chunk underruns observed by the Web Audio bridge.</summary>
        public int UnderrunCount => IsOpen ? DxAudioWebGetUnderrunCount(_handle) : 0;

        /// <summary>Current Web Audio <c>AudioContext.currentTime</c>, or negative when closed.</summary>
        public double ContextTime => IsOpen ? DxAudioWebGetContextTime(_handle) : -1d;

        bool IPausableLiveAudioSink.IsPaused => DxAudioWebIsPaused() != 0;

        LiveGraphState ILiveGraphSink.GraphState => IsOpen ? (LiveGraphState)DxAudioWebGetGraphState(_handle) : LiveGraphState.Failed;

        long ILiveGraphSink.GraphFrame => IsOpen ? AudioMath.RoundToInt64(DxAudioWebGetGraphFrame(_handle), 0L, long.MaxValue) : 0L;

        bool ILiveGraphSink.HasActiveSources => IsOpen && DxAudioWebIsGraphActive(_handle) != 0;

        private int _handle;
        private int _parameterCount;

        private WebLiveAudioSink(int handle, int sampleRate, int channels)
        {
            _handle = handle;
            SampleRate = sampleRate;
            Channels = channels;
        }

        /// <summary>Opens a new Web Audio stream with the given format and lead target.</summary>
        public static bool TryCreate(int sampleRate, int channels, double leadSeconds, out WebLiveAudioSink sink)
        {
            if (
                sampleRate <= 0
                || channels < 1
                || 2 < channels
                || !AudioMath.IsFinite(leadSeconds)
                || leadSeconds < LiveAudioPump.MinimumLeadSeconds
                || LiveAudioPump.MaximumPreparedLeadSeconds < leadSeconds
            )
            {
                sink = null;
                return false;
            }

            int handle = DxAudioWebCreateStream(sampleRate, channels, leadSeconds);
            if (handle <= 0)
            {
                sink = null;
                return false;
            }

            sink = new WebLiveAudioSink(handle, sampleRate, channels);
            return true;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        [Preserve]
        private static void RegisterPlatformSink()
        {
            LiveAudioSinks.Register(TryCreatePlatformSink);
            // The build step puts the files there. The query keeps a browser from using the files of an older build.
            DxAudioWebSetWorkletFolder(Application.streamingAssetsPath + "/DxAudio/", "?build=" + Application.buildGUID);
            Application.focusChanged += OnFocusChanged;
        }

        // Without the focus, a player that does not run in the background gets no frames, so its voices must wait too.
        [Preserve]
        private static void OnFocusChanged(bool hasFocus)
        {
            DxAudioWebSetFrozen(hasFocus || Application.runInBackground ? 0 : 1);
        }

        private static bool TryCreatePlatformSink(int sampleRate, int channels, double leadSeconds, out ILiveAudioSink sink)
        {
            if (TryCreate(sampleRate, channels, leadSeconds, out WebLiveAudioSink webSink))
            {
                sink = webSink;
                return true;
            }

            sink = null;
            return false;
        }

        [DllImport("__Internal")]
        private static extern int DxAudioWebCreateStream(int sampleRate, int channels, double leadSeconds);

        [DllImport("__Internal")]
        private static extern double DxAudioWebPushInterleaved(int handle, float[] interleavedBuffer, int frameCount, int channels);

        [DllImport("__Internal")]
        private static extern double DxAudioWebGetBufferedSeconds(int handle);

        [DllImport("__Internal")]
        private static extern int DxAudioWebGetUnderrunCount(int handle);

        [DllImport("__Internal")]
        private static extern double DxAudioWebGetContextTime(int handle);

        [DllImport("__Internal")]
        private static extern int DxAudioWebIsPaused();

        [DllImport("__Internal")]
        private static extern void DxAudioWebSetFrozen(int frozen);

        [DllImport("__Internal")]
        private static extern int DxAudioWebSetVolume(int handle, float volume);

        [DllImport("__Internal")]
        private static extern int DxAudioWebSetPan(int handle, float pan);

        [DllImport("__Internal")]
        private static extern double DxAudioWebFlushAfter(int handle, double keepSeconds);

        [DllImport("__Internal")]
        private static extern void DxAudioWebStopStream(int handle);

        [DllImport("__Internal")]
        private static extern void DxAudioWebDestroyStream(int handle);

        [DllImport("__Internal")]
        private static extern void DxAudioWebSetWorkletFolder(string folder, string query);

        [DllImport("__Internal")]
        private static extern int DxAudioWebOpenGraph(int handle, byte[] document, int documentLength, int seedLow, int seedHigh, double totalFrames, int parameterCapacity);

        [DllImport("__Internal")]
        private static extern int DxAudioWebGetGraphState(int handle);

        [DllImport("__Internal")]
        private static extern double DxAudioWebGetGraphFrame(int handle);

        [DllImport("__Internal")]
        private static extern int DxAudioWebIsGraphActive(int handle);

        [DllImport("__Internal")]
        private static extern void DxAudioWebAddGraphParameter(int handle, byte[] node, int nodeLength, byte[] key, int keyLength);

        [DllImport("__Internal")]
        private static extern void DxAudioWebBindGraph(int handle, int parameter);

        [DllImport("__Internal")]
        private static extern void DxAudioWebExpectGraphStart(int handle, double frame);

        [DllImport("__Internal")]
        private static extern void DxAudioWebPostGraph(int handle, int parameter, float value);

        [DllImport("__Internal")]
        private static extern void DxAudioWebRepeatGraph(int handle, int parameter, double frame);

        [DllImport("__Internal")]
        private static extern void DxAudioWebRestoreGraph(int handle, int parameter, float value);

        [DllImport("__Internal")]
        private static extern void DxAudioWebScheduleGraph(int handle, int parameter, double frame, float value);

        [DllImport("__Internal")]
        private static extern void DxAudioWebStartGraph(int handle);

        /// <summary>Pushes one interleaved PCM block onto the single Web Audio clock.</summary>
        public bool TryPush(float[] interleavedBuffer, int frameCount, out double bufferedSeconds)
        {
            if (!IsOpen || interleavedBuffer == null || frameCount <= 0 || interleavedBuffer.Length / Channels < frameCount)
            {
                bufferedSeconds = -1d;
                return false;
            }

            double result = DxAudioWebPushInterleaved(_handle, interleavedBuffer, frameCount, Channels);
            if (!AudioMath.IsFinite(result) || result < 0d)
            {
                bufferedSeconds = -1d;
                return false;
            }

            bufferedSeconds = result;
            return true;
        }

        /// <summary>Ramps the stream's <c>GainNode</c> directly on the audio thread.</summary>
        public bool TrySetVolume(float volume)
        {
            if (!IsOpen || !AudioMath.IsFinite(volume))
            {
                return false;
            }

            return DxAudioWebSetVolume(_handle, AudioMath.Clamp01(volume)) != 0;
        }

        /// <summary>Turns one side down on the audio thread. The center keeps both sides at full level, as in a native player.</summary>
        public bool TrySetPan(float pan)
        {
            if (!IsOpen || !AudioMath.IsFinite(pan))
            {
                return false;
            }

            return DxAudioWebSetPan(_handle, AudioMath.Clamp(pan, -1f, 1f)) != 0;
        }

        /// <summary>Cancels future queued chunks after <paramref name="keepSeconds"/> and returns the kept sample boundary.</summary>
        public bool TryFlushAfter(double keepSeconds, out long keptEndFrame)
        {
            if (!IsOpen || !AudioMath.IsFinite(keepSeconds) || keepSeconds < 0d)
            {
                keptEndFrame = 0L;
                return false;
            }

            double kept = DxAudioWebFlushAfter(_handle, keepSeconds);
            if (!AudioMath.IsFinite(kept) || kept < 0d || AudioMath.ExclusiveMaximumInt64AsDouble <= kept)
            {
                keptEndFrame = 0L;
                return false;
            }

            keptEndFrame = AudioMath.RoundToInt64(kept, 0L, long.MaxValue);
            return true;
        }

        /// <summary>Stops and disconnects all active Web Audio sources for this stream.</summary>
        public void Stop()
        {
            if (!IsOpen)
            {
                return;
            }

            DxAudioWebStopStream(_handle);
        }

        /// <summary>Stops playback and releases the underlying Web Audio nodes and handle.</summary>
        public void Dispose()
        {
            if (!IsOpen)
            {
                return;
            }

            int handle = _handle;
            _handle = 0;
            DxAudioWebDestroyStream(handle);
        }

        bool ILiveGraphSink.TryOpenGraph(string document, ulong seed, long totalFrames, int parameterCapacity)
        {
            _parameterCount = 0;
            byte[] bytes = Encoding.UTF8.GetBytes(document);
            double frames = Math.Min(totalFrames, MaximumExactFrames);
            return IsOpen && DxAudioWebOpenGraph(_handle, bytes, bytes.Length, unchecked((int)seed), unchecked((int)(seed >> 32)), frames, parameterCapacity) != 0;
        }

        int ILiveGraphSink.AddParameter(in DspParameterAddress address)
        {
            byte[] node = Encoding.UTF8.GetBytes(address.Node.Text);
            byte[] key = Encoding.UTF8.GetBytes(address.KeyText);
            DxAudioWebAddGraphParameter(_handle, node, node.Length, key, key.Length);
            return _parameterCount++;
        }

        void ILiveGraphSink.BindParameter(int parameter)
        {
            DxAudioWebBindGraph(_handle, parameter);
        }

        void ILiveGraphSink.PostParameter(int parameter, float value)
        {
            DxAudioWebPostGraph(_handle, parameter, value);
        }

        void ILiveGraphSink.RepeatParameter(int parameter, long frame)
        {
            DxAudioWebRepeatGraph(_handle, parameter, frame);
        }

        void ILiveGraphSink.RestoreParameter(int parameter, float value)
        {
            DxAudioWebRestoreGraph(_handle, parameter, value);
        }

        void ILiveGraphSink.ScheduleParameter(int parameter, long frame, float value)
        {
            DxAudioWebScheduleGraph(_handle, parameter, frame, value);
        }

        void ILiveGraphSink.ExpectStart(long frame)
        {
            DxAudioWebExpectGraphStart(_handle, frame);
        }

        void ILiveGraphSink.StartGraph()
        {
            DxAudioWebStartGraph(_handle);
        }
    }
}
