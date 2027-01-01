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
        The player-side half of the WebGL smoke scene. Phase 1 preserves the inertness measurement: one dry cue
        (amplitude 0.5) and one cue shaped through a chain plus graph (amplitude 0.25) play in sequence with a
        silent gap so the shim measures ratio 0.500 on Web. Phase 2 verifies warmed synthetic clip playback.
        Phase 3 runs DspLiveVoice through the auto-registered WebLiveAudioSink bridge, measuring parameter-change
        latency, pump cost per frame, underruns, and click-free tab hide/show recovery.
    */
    [AddComponentMenu("Wallstop Studios/DxAudio/Validation/Web GL Smoke Player")]
    public sealed class WebGlSmokePlayer : MonoBehaviour
    {
        private const int SampleRate = 44100;
        private const float GapSeconds = 1.2f;
        private const string LogPrefix = "dxaudio-web-smoke";
        private const double DefaultLiveSeconds = 3.0d;
        private const double DefaultHideSeconds = 30.0d;

        private readonly RuntimeObjectScope _ownedObjects = new();
        private SfxCue _dryCue;
        private SfxCue _shapedCue;
        private SfxCue _syntheticCue;
        private float _syntheticExpectedRms;
        private double _syntheticExpectedSeconds;
#if UNITY_WEBGL && !UNITY_EDITOR
        private DspLiveVoice _activeLiveVoice;
        private double _liveStartWall;
        private bool _liveParamChanged;
        private bool _liveOutputChanged;
        private DspLiveVoice _visVoice;
        private bool _visSawHidden;
        private double _visResumedAt = -1d;
#endif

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
        private static double ParseQueryDouble(string url, string key, double fallback, double minimum, double maximum)
        {
            if (string.IsNullOrEmpty(url) || string.IsNullOrEmpty(key))
            {
                return fallback;
            }

            int queryStart = url.IndexOf('?');
            if (queryStart < 0 || url.Length <= queryStart + 1)
            {
                return fallback;
            }

            string query = url.Substring(queryStart + 1);
            int fragment = query.IndexOf('#');
            if (0 <= fragment)
            {
                query = query.Substring(0, fragment);
            }

            string prefix = key + "=";
            int offset = 0;
            while (offset < query.Length)
            {
                int amp = query.IndexOf('&', offset);
                int length = 0 <= amp ? amp - offset : query.Length - offset;
                if (prefix.Length < length && string.Compare(query, offset, prefix, 0, prefix.Length, StringComparison.Ordinal) == 0)
                {
                    string raw = query.Substring(offset + prefix.Length, length - prefix.Length);
                    if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed) && AudioMath.IsFinite(parsed))
                    {
                        if (parsed < minimum)
                        {
                            return minimum;
                        }

                        if (maximum < parsed)
                        {
                            return maximum;
                        }

                        return parsed;
                    }
                }

                if (amp < 0)
                {
                    break;
                }

                offset = amp + 1;
            }

            return fallback;
        }

        private static double HistogramPercentile95(int[] buckets, int totalSamples, double binWidthMs)
        {
            if (totalSamples <= 0)
            {
                return 0d;
            }

            int target = Mathf.Clamp(Mathf.CeilToInt(totalSamples * 0.95f), 1, totalSamples);
            int seen = 0;
            for (int index = 0; index < buckets.Length; ++index)
            {
                seen += buckets[index];
                if (target <= seen)
                {
                    return index * binWidthMs;
                }
            }

            return (buckets.Length - 1) * binWidthMs;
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
            string url = Application.absoluteURL;
            double liveSeconds = ParseQueryDouble(url, "liveSeconds", DefaultLiveSeconds, 1.5d, 900.0d);
            double hideSeconds = ParseQueryDouble(url, "hideSeconds", DefaultHideSeconds, 0.0d, 120.0d);
            bool hasFactory = LiveAudioSinks.HasFactory;

            DspPolyBlepOscillatorAsset liveOsc = _ownedObjects.Track(
                DspPolyBlepOscillatorAsset.Create(
                    new DspPolyBlepOscillatorOptions
                    {
                        Waveform = DspWaveform.Sine,
                        FrequencyHz = 440f,
                        Gain = 0.20f,
                    }
                )
            );
            DspGraphAsset liveGraph = _ownedObjects.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[] { DspGraphNode.ForSource("osc", liveOsc), new DspGraphNode("out", null) },
                        Edges = new[] { new DspGraphEdge("osc", "out") },
                        OutputNode = "out",
                    }
                )
            );

            GameObject voiceObject = new("WebLiveVoice");
            DspLiveVoice voice = voiceObject.AddComponent<DspLiveVoice>();
            string prepareError = string.Empty;
            if (!hasFactory || !voice.TryPrepare(liveGraph, 17UL, long.MaxValue, out prepareError) || !voice.StartLive())
            {
                if (!string.IsNullOrEmpty(prepareError))
                {
                    Debug.LogError($"WebGlSmokePlayer live voice prepare failed: {prepareError}");
                }

                Destroy(voiceObject);
                Debug.Log($"{LogPrefix} {{\"event\":\"live\",\"ok\":false,\"option\":\"DspLiveVoice\",\"hasFactory\":{(hasFactory ? "true" : "false")}}}");
                yield break;
            }

            const double binWidthMs = 0.01d;
            int[] cpuHistogram = new int[4096];
            int cpuSampleCount = 0;
            double maxLeadMs = voice.BufferedSeconds * 1000d;
            double startWall = Time.realtimeSinceStartupAsDouble;
            _activeLiveVoice = voice;
            _liveStartWall = startWall;
            _liveParamChanged = false;
            _liveOutputChanged = false;

            try
            {
                while (Time.realtimeSinceStartupAsDouble - startWall < liveSeconds)
                {
                    double bufferedMs = voice.BufferedSeconds * 1000d;
                    if (maxLeadMs < bufferedMs)
                    {
                        maxLeadMs = bufferedMs;
                    }

                    double pumpMs = voice.LastPumpMilliseconds;
                    if (AudioMath.IsFinite(pumpMs) && 0d <= pumpMs)
                    {
                        int bucket = AudioMath.TruncateToInt(pumpMs / binWidthMs, 0, cpuHistogram.Length - 1);
                        ++cpuHistogram[bucket];
                        ++cpuSampleCount;
                    }

                    yield return null;
                }

                _activeLiveVoice = null;
                double durationSeconds = Time.realtimeSinceStartupAsDouble - startWall;
                double p95CpuMs = HistogramPercentile95(cpuHistogram, cpuSampleCount, binWidthMs);
                int underruns = voice.UnderrunCount;
                Debug.Log(
                    $"{LogPrefix} {{\"event\":\"live\",\"ok\":true,\"option\":\"DspLiveVoice\",\"hasFactory\":true,\"underruns\":{underruns},\"flushes\":{voice.FlushCount},\"maxLeadMs\":{FormatInvariant(maxLeadMs)},\"p95CpuMs\":{FormatInvariant(p95CpuMs)},\"peakCpuMs\":{FormatInvariant(voice.PeakPumpMilliseconds)},\"durationSeconds\":{FormatInvariant(durationSeconds)}}}"
                );

                if (0d < hideSeconds)
                {
                    Debug.Log($"{LogPrefix} {{\"event\":\"phase\",\"name\":\"live-visibility\"}}");
                    _visVoice = voice;
                    _visSawHidden = false;
                    _visResumedAt = -1d;
                    Debug.Log($"{LogPrefix} {{\"event\":\"visibility-ready\",\"hideSeconds\":{FormatInvariant(hideSeconds)},\"underrunsBefore\":{underruns}}}");
                    double visStart = Time.realtimeSinceStartupAsDouble;
                    double maxVisWindow = hideSeconds + 15.0d;
                    while (Time.realtimeSinceStartupAsDouble - visStart < maxVisWindow)
                    {
                        if (0d <= _visResumedAt && 1.2d <= Time.realtimeSinceStartupAsDouble - _visResumedAt)
                        {
                            break;
                        }

                        yield return null;
                    }

                    bool visOk = _visSawHidden && 0d <= _visResumedAt;
                    _visVoice = null;
                    Debug.Log(
                        $"{LogPrefix} {{\"event\":\"live-visibility\",\"ok\":{(visOk ? "true" : "false")},\"underrunsAfter\":{voice.UnderrunCount},\"peakCpuMs\":{FormatInvariant(voice.PeakPumpMilliseconds)},\"bufferedMs\":{FormatInvariant(voice.BufferedSeconds * 1000d)}}}"
                    );
                }

                voice.StopLive();
            }
            finally
            {
                _activeLiveVoice = null;
                _visVoice = null;
                Destroy(voiceObject);
            }
#else
            yield break;
#endif
        }

#if UNITY_WEBGL && !UNITY_EDITOR
        private void Update()
        {
            if (_visVoice != null)
            {
                double buffered = _visVoice.BufferedSeconds;
                if (!_visSawHidden && buffered <= 0.001d)
                {
                    _visSawHidden = true;
                }
                else if (_visSawHidden && _visResumedAt < 0d && 0.05d <= buffered)
                {
                    _visResumedAt = Time.realtimeSinceStartupAsDouble;
                }
            }

            if (_activeLiveVoice == null)
            {
                return;
            }

            double elapsed = Time.realtimeSinceStartupAsDouble - _liveStartWall;
            if (!_liveParamChanged && 1.0d <= elapsed)
            {
                _liveParamChanged = true;
                Debug.Log($"{LogPrefix} {{\"event\":\"live-param-change\"}}");
                _ = _activeLiveVoice.TrySetParameter(new DspParameterAddress("osc", "gain"), 0.75f);
            }

            if (!_liveOutputChanged && 2.0d <= elapsed)
            {
                _liveOutputChanged = true;
                _ = _activeLiveVoice.TrySetVolume(0.85f);
                _ = _activeLiveVoice.TrySetPan(0.25f);
            }
        }
#endif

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
    }
}
