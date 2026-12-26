namespace WallstopStudios.DxAudio.Validation
{
    using System;
    using System.Collections;
    using System.Collections.Generic;
    using System.Globalization;
    using UnityEngine;
#if UNITY_WEBGL && !UNITY_EDITOR
    using UnityEngine.SceneManagement;
    using WallstopStudios.DxAudio.Samples;
    using WallstopStudios.DxAudio.WebGL;
#endif

    /*
        The player-side half of the WebGL smoke scene (PLAN.md W-CI and W1, spec map 01). Phase 1 preserves the W-CI
        inertness measurement: one dry cue (amplitude 0.5) and one cue shaped through a chain plus graph (amplitude
        0.25) play in sequence with a silent gap so the shim measures ratio 0.500 on Web. Phase 2 exercises the
        guarded WebGL live-control bridge (Option B: WebLiveAudioSink + LiveAudioPump) with a flush-ahead parameter
        step and live GainNode/StereoPannerNode updates.
    */
    [AddComponentMenu("Wallstop Studios/DxAudio/Validation/Web GL Smoke Player")]
    public sealed class WebGlSmokePlayer : MonoBehaviour
    {
        private const int SampleRate = 44100;
        private const float GapSeconds = 1.2f;
        private const string LogPrefix = "dxaudio-web-smoke";

        private readonly RuntimeObjectScope _ownedObjects = new();
        private SfxCue _dryCue;
        private SfxCue _shapedCue;
        private SfxCue _syntheticCue;
        private float _syntheticExpectedRms;
        private double _syntheticExpectedSeconds;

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

#if UNITY_WEBGL && !UNITY_EDITOR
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
#endif

        private void Awake()
        {
            SfxPlayer player = GetComponent<SfxPlayer>();
            if (player == null)
            {
                Debug.Log($"{LogPrefix} {{\"event\":\"error\",\"reason\":\"missing SfxPlayer\"}}");
                return;
            }

            AudioClip clip = _ownedObjects.Track(MakeTone("SmokeTone", 440f, 0.5f, 0.8f));
            AudioClip shapedClip = _ownedObjects.Track(MakeTone("SmokeToneShaped", 440f, 0.25f, 0.8f));
            DspBitCrusherAsset chainCrusher = _ownedObjects.Track(DspBitCrusherAsset.Create(new DspBitCrusherOptions { Bits = 1 }));
            DspDistortionAsset chainDistortion = _ownedObjects.Track(DspDistortionAsset.Create(new DspDistortionOptions { Drive = 20f }));
            DspChainAsset chain = _ownedObjects.Track(DspChainAsset.Create(new(chainCrusher, chainDistortion)));
            DspBitCrusherAsset branchCrusher = _ownedObjects.Track(DspBitCrusherAsset.Create(new DspBitCrusherOptions { Bits = 1 }));
            DspChainAsset branchChain = _ownedObjects.Track(DspChainAsset.Create(new(branchCrusher)));
            DspGraphAsset graph = _ownedObjects.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[] { new DspGraphNode("in", null), new DspGraphNode("branch", branchChain), new DspGraphNode("out", null) },
                        Edges = new[] { new DspGraphEdge("in", "branch"), new DspGraphEdge("branch", "out") },
                        InputNode = "in",
                        OutputNode = "out",
                    }
                )
            );
            _dryCue = _ownedObjects.Track(
                SfxCue.Create(
                    new SfxCueOptions(new[] { new SfxVariant(clip) })
                    {
                        Key = "smoke-dry",
                        MinimumIntervalSeconds = 0f,
                        Volume = 0.8f,
                    }
                )
            );
            _shapedCue = _ownedObjects.Track(
                SfxCue.Create(
                    new SfxCueOptions(new[] { new SfxVariant(shapedClip) })
                    {
                        Graph = graph,
                        Key = "smoke-shaped",
                        MinimumIntervalSeconds = 0f,
                        Volume = 0.8f,
                        Chain = chain,
                    }
                )
            );
            DspPolyBlepOscillatorAsset syntheticSource = _ownedObjects.Track(
                DspPolyBlepOscillatorAsset.Create(new DspPolyBlepOscillatorOptions { FrequencyHz = 330f, Gain = 0.5f })
            );
            DspFilterAsset syntheticFilter = _ownedObjects.Track(DspFilterAsset.Create(new DspFilterOptions { FrequencyHz = 2_400f }));
            DspChainAsset syntheticChain = _ownedObjects.Track(DspChainAsset.Create(new(syntheticFilter)));
            DspGraphAsset syntheticGraph = _ownedObjects.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[] { DspGraphNode.ForSource("osc", syntheticSource), new DspGraphNode("out", syntheticChain) },
                        Edges = new[] { new DspGraphEdge("osc", "out") },
                        OutputNode = "out",
                    }
                )
            );
            SfxRenderRecipe syntheticRecipe = new(
                new(syntheticGraph)
                {
                    Seed = 7UL,
                    LengthSeconds = 0.6f,
                    SampleRate = SampleRate,
                    Channels = 1,
                }
            );
            // The drive compares the clip buffer Web plays with this render, so a clip that Web fills wrongly fails on its length or level.
            if (DspClipSink.TryRenderPcm(syntheticRecipe, out float[] expectedPcm, out int expectedFrames, out int expectedChannels, out int expectedRate, out _))
            {
                _syntheticExpectedRms = AudioMeasure.MeasureLevel(expectedPcm, expectedChannels).Rms;
                _syntheticExpectedSeconds = expectedFrames / (double)expectedRate;
            }

            _syntheticCue = _ownedObjects.Track(
                SfxCue.Create(
                    new SfxCueOptions(new[] { new SfxVariant(syntheticRecipe) })
                    {
                        Key = "smoke-synthetic",
                        MinimumIntervalSeconds = 0f,
                        Volume = 0.8f,
                    }
                )
            );
            SfxLibrary library = _ownedObjects.Track(SfxLibrary.Create(new(_dryCue, _shapedCue, _syntheticCue) { VoiceCount = 4, LoopingVoiceLimit = 0 }));
            player.Library = library;
        }

        private IEnumerator Start()
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            // Review both states with the same camera and build. Ordinary runs still start the smoke sequence.
            string url = Application.absoluteURL;
            bool empty = url.EndsWith("?review=empty", StringComparison.Ordinal);
            if (empty || url.EndsWith("?review=drums", StringComparison.Ordinal))
            {
                SceneManager.sceneLoaded += OnSampleLoaded;
                SceneManager.LoadScene("Synthesis");
                yield break;

                void OnSampleLoaded(Scene scene, LoadSceneMode mode)
                {
                    SceneManager.sceneLoaded -= OnSampleLoaded;
                    foreach (GameObject root in scene.GetRootGameObjects())
                    {
                        if (root.TryGetComponent(out SynthesisDemo demo))
                        {
                            demo.enabled = !empty;
                            Debug.Log($"Review scene {scene.name} with demo enabled={demo.enabled}");
                            return;
                        }
                    }

                    Debug.LogError("The drum scene has no SynthesisDemo on a root object.");
                }
            }
#endif
            SfxPlayer player = GetComponent<SfxPlayer>();
            if (player == null)
            {
                yield break;
            }

            bool dry = player.Play(_dryCue);
            Debug.Log($"{LogPrefix} {{\"event\":\"played\",\"cue\":\"dry\",\"ok\":{(dry ? "true" : "false")}}}");
            yield return new WaitForSeconds(GapSeconds);
            bool shaped = player.Play(_shapedCue);
            Debug.Log($"{LogPrefix} {{\"event\":\"played\",\"cue\":\"shaped\",\"ok\":{(shaped ? "true" : "false")}}}");
            yield return new WaitForSeconds(GapSeconds);

            Debug.Log($"{LogPrefix} {{\"event\":\"phase\",\"name\":\"synthetic\"}}");
            int warmClipsBeforePlay = player.WarmClipCacheCount;
            bool synthetic = player.Play(_syntheticCue);
            bool perBlockDsp = DxAudioAudioCapabilities.SupportsPerBlockDsp;
            string expectedRms = _syntheticExpectedRms.ToString("R", CultureInfo.InvariantCulture);
            string expectedSeconds = _syntheticExpectedSeconds.ToString("R", CultureInfo.InvariantCulture);
            Debug.Log(
                $"{LogPrefix} {{\"event\":\"played\",\"cue\":\"synthetic\",\"ok\":{(synthetic ? "true" : "false")},\"supportsPerBlockDsp\":{(perBlockDsp ? "true" : "false")},\"warmClips\":{warmClipsBeforePlay},\"expectedRms\":{expectedRms},\"expectedSeconds\":{expectedSeconds}}}"
            );
            yield return new WaitForSeconds(GapSeconds);

            yield return RunLiveControl();
#if UNITY_WEBGL && !UNITY_EDITOR
            yield return RunDrums("tight", false);
            yield return RunDrums("open", true);
#endif

            Debug.Log($"{LogPrefix} {{\"event\":\"done\",\"voices\":{player.VoiceCount},\"held\":{player.HeldVoiceCount}}}");
        }

#if UNITY_WEBGL && !UNITY_EDITOR
        private IEnumerator RunDrums(string name, bool open)
        {
            if (
                !DrumGroove.TryRender(open, DrumGroove.Seed, out float[] pcm, out string error)
                || !DspWavWriter.TryWriteBytes(pcm, pcm.Length, 1, DrumGroove.SampleRate, DspWavBitDepth.Pcm24, out byte[] wav, out error)
                || !DspWavWriter.TryRead(wav, out float[] baked, out int frames, out int channels, out int rate, out _, out error)
            )
            {
                Debug.LogError($"Drum render failed for {name}. {error}");
                yield break;
            }

            AudioClip clip = _ownedObjects.Track(AudioClip.Create(name, frames, channels, rate, false));
            if (clip == null || !clip.SetData(baked, 0))
            {
                Debug.LogError($"Could not load baked drum loop {name}.");
                yield break;
            }

            AudioSource voice = gameObject.AddComponent<AudioSource>();
            voice.playOnAwake = false;
            voice.clip = clip;
            Debug.Log($"{LogPrefix} {{\"event\":\"phase\",\"name\":\"{name}-baked\"}}");
            voice.Play();
            yield return new WaitForSeconds(2.1f);
            voice.Stop();

            Debug.Log($"{LogPrefix} {{\"event\":\"phase\",\"name\":\"{name}-bridge\"}}");
            if (!WebLiveAudioSink.TryCreate(DrumGroove.SampleRate, 1, LiveAudioPump.DefaultTargetLeadSeconds, out WebLiveAudioSink sink))
            {
                Debug.LogError("Could not open the drum bridge.");
                yield break;
            }
            using (sink)
            {
                if (!sink.TryPush(pcm, pcm.Length, out _))
                {
                    Debug.LogError($"Could not send drum loop {name}.");
                    yield break;
                }
                yield return new WaitForSeconds(2.1f);
            }
        }
#endif

        private IEnumerator RunLiveControl()
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            Debug.Log($"{LogPrefix} {{\"event\":\"phase\",\"name\":\"live\"}}");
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
                Debug.Log($"{LogPrefix} {{\"event\":\"live\",\"ok\":false,\"option\":\"B\"}}");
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
                        Debug.Log($"{LogPrefix} {{\"event\":\"live-param-change\"}}");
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
                Debug.Log(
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
            _ownedObjects.Dispose();
        }

        private sealed class RuntimeObjectScope : IDisposable
        {
            private readonly List<UnityEngine.Object> _tracked = new();

            public T Track<T>(T target)
                where T : UnityEngine.Object
            {
                if (target != null)
                {
                    _tracked.Add(target);
                }

                return target;
            }

            public void Dispose()
            {
                for (int index = _tracked.Count - 1; 0 <= index; --index)
                {
                    UnityEngine.Object target = _tracked[index];
                    if (target == null)
                    {
                        continue;
                    }

                    if (Application.isPlaying)
                    {
                        Destroy(target);
                    }
                    else
                    {
                        DestroyImmediate(target);
                    }
                }

                _tracked.Clear();
            }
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
