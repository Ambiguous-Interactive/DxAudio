namespace WallstopStudios.DxAudio.Validation
{
    using System.Collections;
    using System.Diagnostics;
    using System.Globalization;
    using UnityEngine;
#if UNITY_WEBGL && !UNITY_EDITOR
    using WallstopStudios.DxAudio.WebGL;
#endif

    /*
        The player-side half of the WebGL smoke scene (PLAN.md W-CI and W1, spec map 01). Phase 1 preserves the W-CI
        inertness measurement: one dry cue (amplitude 0.5) and one cue shaped through a chain plus graph (amplitude
        0.25) play in sequence with a silent gap so the shim measures ratio 0.500 on Web. Phase 2 measures Option A
        (alternating PlayScheduled runtime clips) as the W1 spike control, and Phase 3 exercises the guarded WebGL
        bridge (Option B: WebLiveAudioSink + LiveAudioPump) with a flush-ahead parameter step and live gain/pan.
    */
    [AddComponentMenu("Wallstop Studios/DxAudio/Validation/Web GL Smoke Player")]
    public sealed class WebGlSmokePlayer : MonoBehaviour
    {
        private const int SampleRate = 44100;
        private const float GapSeconds = 1.2f;
        private const string LogPrefix = "dxaudio-web-smoke";

        private AudioClip _clip;
        private AudioClip _shapedClip;
        private SfxCue _dryCue;
        private SfxCue _shapedCue;
        private SfxLibrary _library;

        private static AudioClip MakeTone(string name, float frequencyHz, float amplitude, float seconds)
        {
            int sampleCount = Mathf.Max(1, Mathf.RoundToInt(SampleRate * seconds));
            float[] samples = new float[sampleCount];
            for (int index = 0; index < sampleCount; ++index)
            {
                float position = index / (float)sampleCount;
                float envelope = Mathf.Min(position * 20f, (1f - position) * 20f, 1f);
                float secondsAtSample = index / (float)SampleRate;
                samples[index] = Mathf.Sin(2f * Mathf.PI * frequencyHz * secondsAtSample) * amplitude * envelope;
            }

            AudioClip clip = AudioClip.Create(name, sampleCount, 1, SampleRate, false);
            clip.SetData(samples, 0);
            return clip;
        }

        private static double Percentile95(double[] values, int count)
        {
            if (count <= 0)
            {
                return 0d;
            }

            System.Array.Sort(values, 0, count);
            int index = Mathf.Clamp(Mathf.CeilToInt(count * 0.95f) - 1, 0, count - 1);
            return values[index];
        }

        private static string FormatInvariant(double value)
        {
            return value.ToString("F2", CultureInfo.InvariantCulture);
        }

        private static void DestroyRuntimeObject(UnityEngine.Object target)
        {
            if (target == null)
            {
                return;
            }

            if (Application.isPlaying)
            {
                Destroy(target);
                return;
            }

            DestroyImmediate(target);
        }

        private void Awake()
        {
            SfxPlayer player = GetComponent<SfxPlayer>();
            if (player == null)
            {
                UnityEngine.Debug.Log($"{LogPrefix} {{\"event\":\"error\",\"reason\":\"missing SfxPlayer\"}}");
                return;
            }

            _clip = MakeTone("SmokeTone", 440f, 0.5f, 0.8f);
            _shapedClip = MakeTone("SmokeToneShaped", 440f, 0.25f, 0.8f);
            DspChainAsset chain = DspChainAsset.Create(new DspEffectAsset[] { DspBitCrusherAsset.Create(bits: 1), DspDistortionAsset.Create(drive: 20f) });
            DspGraphAsset graph = DspGraphAsset.Create(
                new[]
                {
                    new DspGraphNode("in", null),
                    new DspGraphNode("branch", DspChainAsset.Create(new DspEffectAsset[] { DspBitCrusherAsset.Create(bits: 1) })),
                    new DspGraphNode("out", null),
                },
                new[] { new DspGraphEdge("in", "branch"), new DspGraphEdge("branch", "out") },
                "in",
                "out"
            );
            _dryCue = SfxCue.Create(new[] { new SfxVariant(_clip) }, key: "smoke-dry", volume: 0.8f, minimumIntervalSeconds: 0f);
            _shapedCue = SfxCue.CreateWithGraph(new[] { new SfxVariant(_shapedClip) }, graph, key: "smoke-shaped", volume: 0.8f, minimumIntervalSeconds: 0f, chain: chain);
            _library = SfxLibrary.Create(new[] { _dryCue, _shapedCue }, voiceCount: 4, loopingVoiceLimit: 0);
            player.Library = _library;
        }

        private void Start()
        {
            SfxPlayer player = GetComponent<SfxPlayer>();
            if (player == null)
            {
                return;
            }

            StartCoroutine(PlaySequence(player));
        }

        private IEnumerator PlaySequence(SfxPlayer player)
        {
            bool dry = player.Play(_dryCue);
            UnityEngine.Debug.Log($"{LogPrefix} {{\"event\":\"played\",\"cue\":\"dry\",\"ok\":{(dry ? "true" : "false")}}}");
            yield return new WaitForSeconds(GapSeconds);
            bool shaped = player.Play(_shapedCue);
            UnityEngine.Debug.Log($"{LogPrefix} {{\"event\":\"played\",\"cue\":\"shaped\",\"ok\":{(shaped ? "true" : "false")}}}");
            yield return new WaitForSeconds(GapSeconds);

            yield return RunOptionASpike();
            yield return RunOptionBLive();

            UnityEngine.Debug.Log($"{LogPrefix} {{\"event\":\"done\",\"voices\":{player.VoiceCount},\"held\":{player.HeldVoiceCount}}}");
        }

        private IEnumerator RunOptionASpike()
        {
            UnityEngine.Debug.Log($"{LogPrefix} {{\"event\":\"phase\",\"name\":\"spike-a\"}}");
            const double chunkSeconds = 0.200d;
            const double leadSeconds = 0.100d;
            int chunkFrames = Mathf.RoundToInt((float)(SampleRate * chunkSeconds));
            float[] scratch = new float[chunkFrames];
            AudioSource sourceA = gameObject.AddComponent<AudioSource>();
            AudioSource sourceB = gameObject.AddComponent<AudioSource>();
            sourceA.playOnAwake = false;
            sourceB.playOnAwake = false;
            AudioClip[] slotClips = new AudioClip[2];
            AudioSource[] sources = { sourceA, sourceB };
            double[] cpuSamples = new double[256];
            int cpuCount = 0;

            double startWall = Time.realtimeSinceStartupAsDouble;
            double nextStart = AudioSettings.dspTime + leadSeconds;
            double scheduledUntil = nextStart;
            double maxLeadMs = 0d;
            double paramChangeDsp = -1d;
            double paramAudibleDsp = -1d;
            long sampleCursor = 0L;
            int clipsCreated = 0;
            int slot = 0;
            float amplitude = 0.20f;

            while (Time.realtimeSinceStartupAsDouble - startWall < 1.8d)
            {
                long frameStart = Stopwatch.GetTimestamp();
                double now = AudioSettings.dspTime;
                if (paramChangeDsp < 0d && 0.5d <= Time.realtimeSinceStartupAsDouble - startWall)
                {
                    paramChangeDsp = now;
                    amplitude = 0.75f;
                }

                while (scheduledUntil - now <= leadSeconds + (chunkSeconds * 0.5d))
                {
                    double phaseStep = (2d * System.Math.PI * 440d) / SampleRate;
                    for (int index = 0; index < chunkFrames; ++index)
                    {
                        scratch[index] = (float)(System.Math.Sin((sampleCursor + index) * phaseStep) * amplitude);
                    }

                    sampleCursor += chunkFrames;
                    DestroyRuntimeObject(slotClips[slot]);
                    AudioClip clip = AudioClip.Create($"SpikeA_{clipsCreated}", chunkFrames, 1, SampleRate, false);
                    clip.SetData(scratch, 0);
                    slotClips[slot] = clip;
                    sources[slot].clip = clip;
                    sources[slot].PlayScheduled(nextStart);
                    if (0d <= paramChangeDsp && paramAudibleDsp < 0d && 0.5f < amplitude)
                    {
                        paramAudibleDsp = nextStart;
                    }

                    ++clipsCreated;
                    slot = 1 - slot;
                    nextStart += chunkSeconds;
                    scheduledUntil = nextStart;
                }

                double leadMs = System.Math.Max(0d, (scheduledUntil - AudioSettings.dspTime) * 1000d);
                if (maxLeadMs < leadMs)
                {
                    maxLeadMs = leadMs;
                }

                if (cpuCount < cpuSamples.Length)
                {
                    cpuSamples[cpuCount] = (Stopwatch.GetTimestamp() - frameStart) * (1000d / Stopwatch.Frequency);
                    ++cpuCount;
                }

                yield return null;
            }

            sourceA.Stop();
            sourceB.Stop();
            DestroyRuntimeObject(slotClips[0]);
            DestroyRuntimeObject(slotClips[1]);
            DestroyRuntimeObject(sourceA);
            DestroyRuntimeObject(sourceB);

            double paramLatencyMs = 0d <= paramAudibleDsp && 0d <= paramChangeDsp ? (paramAudibleDsp - paramChangeDsp) * 1000d : -1d;
            double p95CpuMs = Percentile95(cpuSamples, cpuCount);
            UnityEngine.Debug.Log(
                $"{LogPrefix} {{\"event\":\"spike\",\"option\":\"A\",\"chunkMs\":200,\"leadMs\":100,\"clips\":{clipsCreated},\"maxLeadMs\":{FormatInvariant(maxLeadMs)},\"paramLatencyMs\":{FormatInvariant(paramLatencyMs)},\"p95CpuMs\":{FormatInvariant(p95CpuMs)}}}"
            );
            yield return new WaitForSeconds(0.25f);
        }

        private IEnumerator RunOptionBLive()
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            UnityEngine.Debug.Log($"{LogPrefix} {{\"event\":\"phase\",\"name\":\"live\"}}");
            LiveAudioPump pump = new LiveAudioPump();
            bool prepared = pump.TryPrepare(
                SampleRate,
                channels: 1,
                chunkFrames: LiveAudioPump.DefaultChunkFrames,
                targetLeadSeconds: LiveAudioPump.DefaultTargetLeadSeconds,
                frameBudgetMilliseconds: LiveAudioPump.DefaultFrameBudgetMilliseconds,
                flushKeepSeconds: LiveAudioPump.DefaultFlushKeepSeconds
            );
            if (!prepared || !WebLiveAudioSink.TryCreate(SampleRate, 1, LiveAudioPump.DefaultTargetLeadSeconds, out WebLiveAudioSink sink))
            {
                UnityEngine.Debug.Log($"{LogPrefix} {{\"event\":\"live\",\"ok\":false,\"option\":\"B\"}}");
                yield break;
            }

            SineLiveProducer producer = new SineLiveProducer(SampleRate, 440d, 0.20f);
            double[] cpuSamples = new double[512];
            int cpuCount = 0;
            bool changedParam = false;
            bool changedOutput = false;
            double startWall = Time.realtimeSinceStartupAsDouble;

            try
            {
                while (Time.realtimeSinceStartupAsDouble - startWall < 3.0d)
                {
                    double elapsed = Time.realtimeSinceStartupAsDouble - startWall;
                    if (!changedParam && 1.0d <= elapsed)
                    {
                        changedParam = true;
                        producer.Amplitude = 0.75f;
                        UnityEngine.Debug.Log($"{LogPrefix} {{\"event\":\"live-param-change\"}}");
                        pump.TryNotifyParameterChanged(producer, sink);
                    }
                    else
                    {
                        pump.Pump(producer, sink);
                    }

                    if (!changedOutput && 2.0d <= elapsed)
                    {
                        changedOutput = true;
                        pump.TrySetVolume(sink, 0.85f);
                        pump.TrySetPan(sink, 0.25f);
                    }

                    if (cpuCount < cpuSamples.Length)
                    {
                        cpuSamples[cpuCount] = pump.LastPumpMilliseconds;
                        ++cpuCount;
                    }

                    yield return null;
                }

                double maxLeadMs = pump.PeakBufferedSeconds * 1000d;
                double p95CpuMs = Percentile95(cpuSamples, cpuCount);
                int underruns = sink.UnderrunCount;
                sink.Stop();
                UnityEngine.Debug.Log(
                    $"{LogPrefix} {{\"event\":\"live\",\"ok\":true,\"option\":\"B\",\"chunks\":{pump.ChunksPushed},\"underruns\":{underruns},\"flushes\":{pump.FlushCount},\"maxLeadMs\":{FormatInvariant(maxLeadMs)},\"p95CpuMs\":{FormatInvariant(p95CpuMs)}}}"
                );
            }
            finally
            {
                sink.Dispose();
            }
#else
            yield break;
#endif
        }

        private void OnDestroy()
        {
            DestroyRuntimeObject(_library);
            DestroyRuntimeObject(_dryCue);
            DestroyRuntimeObject(_shapedCue);
            DestroyRuntimeObject(_clip);
            DestroyRuntimeObject(_shapedClip);
        }

#if UNITY_WEBGL && !UNITY_EDITOR
        private sealed class SineLiveProducer : ILiveAudioProducer
        {
            public float Amplitude { get; set; }

            private readonly double _phaseStep;

            public SineLiveProducer(int sampleRate, double frequencyHz, float amplitude)
            {
                _phaseStep = (2d * System.Math.PI * frequencyHz) / sampleRate;
                Amplitude = amplitude;
            }

            public void Render(float[] interleavedBuffer, int frameCount, int channels, long startFrame)
            {
                float gain = Amplitude;
                for (int frame = 0; frame < frameCount; ++frame)
                {
                    float sample = (float)(System.Math.Sin((startFrame + frame) * _phaseStep) * gain);
                    int offset = frame * channels;
                    for (int channel = 0; channel < channels; ++channel)
                    {
                        interleavedBuffer[offset + channel] = sample;
                    }
                }
            }
        }
#endif
    }
}
