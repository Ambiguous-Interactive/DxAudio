namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System;
    using NUnit.Framework;
    using UnityEditor;
    using UnityEngine;

    public sealed class DspLiveVoiceTests
    {
        private static DspLiveVoice CreateVoice(MadeObjects made)
        {
            GameObject go = made.Track(new GameObject("Live voice"));
            go.AddComponent<AudioSource>().enabled = false;
            return go.AddComponent<DspLiveVoice>();
        }

        [Test]
        public void LiveVoiceMatchesOfflineRendererBitForBitFromGraphAsset()
        {
            using MadeObjects made = new();

            DspPolyBlepOscillatorAsset oscAsset = made.Track(DspPolyBlepOscillatorAsset.Create(DspWaveform.Saw, 220f, 0.5f, 0.4f));
            DspGraphNode[] nodes = { DspGraphNode.ForSource("osc", oscAsset), new("out", null) };
            DspGraphEdge[] edges = { new("osc", "out") };
            DspGraphAsset graphAsset = made.Track(DspGraphAsset.CreateSourceGraph(nodes, edges, "out"));

            GameObject go = made.Track(new GameObject("LiveVoiceParityTest"));
            DspLiveVoice voice = go.AddComponent<DspLiveVoice>();

            const ulong seed = 4242UL;
            const int totalFrames = 4_096;
            Assert.That(voice.TryPrepare(graphAsset, seed, totalFrames, out string error), Is.True, error);
            Assert.That(voice.StartLive(), Is.True);

            int sampleRate = voice.SampleRate;
            int channels = voice.Channels;
            Assert.That(0 < sampleRate, Is.True);
            Assert.That(1 <= channels && channels <= 2, Is.True);

            Assert.That(graphAsset.TryCreateGraph(out DspGraph offlineGraph, out DspModuleFlattenResult flatten), Is.True);
            DspRenderer offline = new();
            Assert.That(
                offline.TryPrepare(offlineGraph, flatten.InputNode, flatten.OutputNode, sampleRate, 256, channels, seed, totalFrames, out string offlineError),
                Is.True,
                offlineError
            );
            float[] baked = new float[totalFrames * channels];
            Assert.That(offline.Render(totalFrames, baked, 0), Is.EqualTo(totalFrames));

            float[] live = new float[totalFrames * channels];
            const int callbackFrames = 256;
            float[] block = new float[callbackFrames * channels];
            int consumed = 0;
            while (consumed < totalFrames)
            {
                _ = voice.Pump();
                int want = Math.Min(callbackFrames, totalFrames - consumed);
                if (want == callbackFrames)
                {
                    voice.ProcessBuffer(block, channels);
                    Array.Copy(block, 0, live, consumed * channels, want * channels);
                }
                else
                {
                    float[] tail = new float[want * channels];
                    voice.ProcessBuffer(tail, channels);
                    Array.Copy(tail, 0, live, consumed * channels, want * channels);
                }

                consumed += want;
            }

            Assert.That(voice.UnderrunCount, Is.EqualTo(0));
            int sampleCount = baked.Length;
            for (int index = 0; index < sampleCount; ++index)
            {
                Assert.That(BitConverter.SingleToInt32Bits(live[index]), Is.EqualTo(BitConverter.SingleToInt32Bits(baked[index])));
            }
        }

        [Test]
        public void LiveVoiceAppliesBoundParameterWithinTwoFramesAndAllocatesZeroBytes()
        {
            using MadeObjects made = new();

            DspPolyBlepOscillatorAsset oscAsset = made.Track(DspPolyBlepOscillatorAsset.Create(DspWaveform.Saw, 220f, 0.5f, 0.05f));
            DspGraphNode[] nodes = { DspGraphNode.ForSource("osc", oscAsset), new("out", null) };
            DspGraphEdge[] edges = { new("osc", "out") };
            DspGraphAsset graphAsset = made.Track(DspGraphAsset.CreateSourceGraph(nodes, edges, "out"));

            GameObject go = made.Track(new GameObject("LiveVoiceControlTest"));
            DspLiveVoice voice = go.AddComponent<DspLiveVoice>();

            Assert.That(voice.TryPrepare(graphAsset, 99UL, long.MaxValue, out string error), Is.True, error);
            Assert.That(voice.TryBindParameter("osc", "gain", out int gainSlot), Is.True);
            Assert.That(voice.StartLive(), Is.True);

            int sampleRate = voice.SampleRate;
            int channels = voice.Channels;
            const int callbackFrames = 256;
            float[] block = new float[callbackFrames * channels];

            voice.ProcessBuffer(block, channels);
            Assert.That(AudioMeasure.MeasureLevel(block, channels).Peak, Is.LessThan(0.1f));

            // Push a gain jump and measure latency in frames.
            Assert.That(voice.TrySetParameter(gainSlot, 0.9f), Is.True);
            _ = voice.Pump();

            int twoFramesSamples = (int)Math.Floor((2.0d / 60.0d) * sampleRate);
            int firstChangedFrame = -1;
            int scannedFrames = 0;
            while (scannedFrames < sampleRate / 4 && firstChangedFrame < 0)
            {
                _ = voice.Pump();
                voice.ProcessBuffer(block, channels);
                for (int frame = 0; frame < callbackFrames; ++frame)
                {
                    if (0.5f < Math.Abs(block[frame * channels]))
                    {
                        firstChangedFrame = scannedFrames + frame;
                        break;
                    }
                }

                scannedFrames += callbackFrames;
            }

            Assert.That(firstChangedFrame, Is.GreaterThanOrEqualTo(0));
            Assert.That(firstChangedFrame, Is.LessThanOrEqualTo(twoFramesSamples));

            // Warmed steady-state allocation check: 0 GC.Alloc events across parameter write, Pump, and ProcessBuffer.
            int step = 0;
            Action runOne = () =>
            {
                if ((step & 7) == 0)
                {
                    _ = voice.TrySetParameter(gainSlot, 0.4f + ((step & 15) * 0.03f));
                }

                _ = voice.Pump();
                voice.ProcessBuffer(block, channels);
                ++step;
            };
            for (int i = 0; i < 32; ++i)
            {
                runOne();
            }

            AllocationCounter.AssertNoAllocations(runOne, 128, "A live-voice control write, pump and callback");

            // StopLive outputs silence without incrementing UnderrunCount.
            int underrunsBeforeStop = voice.UnderrunCount;
            voice.StopLive();
            voice.ProcessBuffer(block, channels);
            Assert.That(AudioMeasure.MeasureLevel(block, channels).Peak, Is.EqualTo(0f));
            Assert.That(voice.UnderrunCount, Is.EqualTo(underrunsBeforeStop));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void RestartBeforeTheNextCallbackPlaysTheFirstFrameOnce(bool startBetweenStops)
        {
            using MadeObjects made = new();
            DspLiveVoice voice = CreateVoice(made);
            CallbackSource source = new();
            DspGraph graph = new();
            Assert.That(graph.TryAddSource(source, "osc", out _), Is.True);
            Assert.That(voice.TryPrepare(graph, 48_000, 2, 7UL, 1L, out string error), Is.True, error);
            Assert.That(voice.TryBindParameter("osc", "trigger", out int hit), Is.True);
            Assert.That(voice.TrySetVolume(0.5f), Is.True);
            Assert.That(voice.TrySetParameter("osc", "gain", 0.25f), Is.True);
            Assert.That(voice.StartLive(), Is.True);
            for (int repeat = 0; repeat < 8; ++repeat)
            {
                voice.StopLive();
                if (startBetweenStops)
                {
                    Assert.That(voice.StartLive(), Is.True);
                }
            }

            voice.StopLive();
            Assert.That(voice.TrySetParameter("osc", "gain", 0.75f), Is.True);
            Assert.That(voice.TrySetParameter(hit, 1f), Is.True);
            Assert.That(voice.StartLive(), Is.True);
            float[] block = new float[2];
            voice.ProcessBuffer(block, 2);
            Assert.That(source.Hits, Is.EqualTo(1));
            Assert.That(block, Is.All.EqualTo(0.375f));
            Assert.That(voice.UnderrunCount, Is.Zero);
        }

        [Test]
        public void LeadAndChunkMustFitEvenWhenTheDeviceRunsAtHighRates()
        {
            using MadeObjects made = new();
            DspLiveVoice voice = CreateVoice(made);
            using SerializedObject edit = new(voice);
            SerializedProperty lead = edit.FindProperty("_targetLeadSeconds");
            lead.floatValue = 0.5f;
            edit.ApplyModifiedPropertiesWithoutUndo();
            DspGraph graph = new();
            Assert.That(graph.TryAddSource(new DspPolyBlepOscillator(), "osc", out _), Is.True);
            Assert.That(voice.TryPrepare(graph, 192_000, 2, 4UL, long.MaxValue, out string error), Is.False);
            Assert.That(error, Does.Contain("lead").And.Contain("chunk"));
            Assert.That(voice.IsPrepared, Is.False);
            lead.floatValue = 0.01f;
            edit.ApplyModifiedPropertiesWithoutUndo();
            Assert.That(voice.TryPrepare(graph, 192_000, 2, 4UL, long.MaxValue, out error), Is.True, error);
            Assert.That(voice.TargetLeadSeconds, Is.EqualTo(LiveAudioPump.MinimumLeadSeconds));
            Assert.That(voice.StartLive(), Is.True);
            float[] block = new float[512];
            for (int i = 0; i < 80; ++i)
            {
                _ = voice.Pump();
                voice.ProcessBuffer(block, 2);
            }

            Assert.That(voice.UnderrunCount, Is.EqualTo(0));
            Assert.That(AudioMeasure.MeasureLevel(block, 2).Peak, Is.GreaterThan(0f));
            voice.StopLive();
        }

        [TestCase(false, false, 0f, 0f, TestName = "An asset stays muted on reload")]
        [TestCase(true, true, 0f, 0f, TestName = "A graph in code stays muted with a pending write")]
        [TestCase(false, true, 0.5f, -1f, TestName = "An asset keeps left pan and the latest volume")]
        [TestCase(true, false, 0.25f, 1f, TestName = "A graph in code keeps right pan and applied volume")]
        [TestCase(false, false, 1f, 0f, TestName = "An asset keeps an applied volume")]
        [TestCase(true, true, 1f, 0f, TestName = "A graph in code keeps the latest volume")]
        public void DeviceReloadKeepsTheOutputTargetsFromTheFirstSample(bool direct, bool pending, float volume, float pan)
        {
            using MadeObjects made = new();
            DspLiveVoice voice = CreateVoice(made);
            DspLiveVoice reference = CreateVoice(made);
            DspPolyBlepOscillatorAsset osc = made.Track(DspPolyBlepOscillatorAsset.Create(DspWaveform.Saw, 220f, 0.5f, 0.125f));
            DspGraphAsset asset = made.Track(DspGraphAsset.CreateSourceGraph(new[] { DspGraphNode.ForSource("osc", osc) }, null, "osc"));
            if (direct)
            {
                Assert.That(asset.TryCreateGraph(out DspGraph graph), Is.True);
                Assert.That(voice.TryPrepare(graph, 192_000, 2, 1UL, long.MaxValue, out string error), Is.True, error);
            }
            else
            {
                Assert.That(voice.TryPrepare(asset, 1UL), Is.True);
            }

            Assert.That(voice.TrySetPan(pending ? -pan : pan), Is.True);
            Assert.That(voice.TrySetVolume(pending ? 1f - volume : volume), Is.True);
            Assert.That(voice.StartLive(), Is.True);
            voice.ProcessBuffer(new float[64 * voice.Channels], voice.Channels);
            if (pending)
            {
                Assert.That(voice.TrySetPan(pan), Is.True);
                Assert.That(voice.TrySetVolume(volume), Is.True);
            }

            voice.OnAudioConfigurationChanged(deviceChanged: true);
            Assert.That(voice.IsPlaying, Is.True);
            Assert.That(reference.TryPrepare(asset, 1UL), Is.True);
            Assert.That(reference.TrySetPan(pan), Is.True);
            Assert.That(reference.TrySetVolume(volume), Is.True);
            Assert.That(reference.StartLive(), Is.True);
            Assert.That(voice.SampleRate, Is.EqualTo(reference.SampleRate));
            Assert.That(voice.Channels, Is.EqualTo(reference.Channels));
            float[] actual = new float[128 * voice.Channels];
            float[] expected = new float[actual.Length];
            voice.ProcessBuffer(actual, voice.Channels);
            reference.ProcessBuffer(expected, reference.Channels);
            Assert.That(actual, Is.EqualTo(expected));
            Assert.That(AudioMeasure.MeasureLevel(actual, voice.Channels).Peak == 0f, Is.EqualTo(volume == 0f));
            reference.StopLive();
            voice.StopLive();
            voice.OnAudioConfigurationChanged(deviceChanged: false);
            Assert.That(voice.IsPlaying, Is.False);
            voice.ProcessBuffer(actual, voice.Channels);
            Assert.That(AudioMeasure.MeasureLevel(actual, voice.Channels).Peak, Is.EqualTo(0f));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ADeviceChangeCannotPlayAStartThatThrew(bool duringReload)
        {
            using MadeObjects made = new();
            DspLiveVoice voice = CreateVoice(made);
            CallbackSource source = new();
            DspGraph graph = new();
            Assert.That(graph.TryAddSource(source, "osc", out _), Is.True);
            AudioLayout layout = new();
            layout.Refresh();
            int original = layout.SampleRate == 32_000 ? 44_100 : 32_000;
            Assert.That(voice.TryPrepare(graph, original, 2, 1UL, long.MaxValue, out string error), Is.True, error);
            Assert.That(voice.TrySetParameter("osc", "gain", 0f), Is.True);
            source.DuringGain = () =>
            {
                source.DuringGain = null;
                voice.OnAudioConfigurationChanged(deviceChanged: true);
                if (!duringReload)
                {
                    throw new InvalidOperationException("Start interrupted");
                }

                source.DuringSetup = () => throw new InvalidOperationException("Reload interrupted");
            };

            Assert.Throws<InvalidOperationException>(() => voice.StartLive());
            Assert.That(voice.IsPlaying, Is.False);
            source.DuringSetup = null;
            voice.OnAudioConfigurationChanged(deviceChanged: true);
            Assert.That(voice.IsPlaying, Is.False);
            Assert.That(voice.StartLive(), Is.True);
            voice.StopLive();
        }

        [TestCase(true, true)]
        [TestCase(false, true)]
        [TestCase(false, false)]
        public void RejectingAGraphWithoutAnOutputLeavesThePreviousVoiceStopped(bool missing, bool direct)
        {
            using MadeObjects made = new();
            DspLiveVoice voice = CreateVoice(made);
            DspGraph graph = new();
            Assert.That(graph.TryAddSource(new CallbackSource(), "osc", out _), Is.True);
            Assert.That(voice.TryPrepare(graph, 48_000, 2, 1UL, long.MaxValue, out string error), Is.True, error);
            Assert.That(voice.TryBindParameter("osc", "gain", out int slot), Is.True);
            Assert.That(voice.TrySetParameter(slot, 0.25f), Is.True);
            Assert.That(voice.TrySetVolume(0.5f), Is.True);
            Assert.That(voice.StartLive(), Is.True);

            if (direct)
            {
                DspGraph invalid = missing ? null : new DspGraph();
                Assert.That(voice.TryPrepare(invalid, 32_000, 1, 2UL, 1L, out error), Is.False);
            }
            else
            {
                DspGraphAsset invalid = made.Track(DspGraphAsset.CreateSourceGraph(null, null, "missing"));
                Assert.That(voice.TryPrepare(invalid, 2UL, 1L, out error), Is.False);
                Assert.That(voice.GraphAsset == null, Is.True);
            }
            Assert.That(error, Is.Not.Empty);
            Assert.That(voice.IsPrepared, Is.True);
            Assert.That(voice.IsPlaying, Is.False);
            Assert.That(voice.TrySetParameter(slot, 0.75f), Is.True);
            Assert.That(voice.StartLive(), Is.True);
            float[] block = new float[8];
            voice.ProcessBuffer(block, 2);
            Assert.That(block, Is.All.EqualTo(0.375f));
            voice.StopLive();
        }

        [TestCase(true)]
        [TestCase(false)]
        public void ChangingDeviceDuringAnAssetGainWriteKeepsTheHitAtThatGain(bool starting)
        {
            using MadeObjects made = new();
            DspLiveVoice voice = CreateVoice(made);
            CallbackAsset asset = made.Track(ScriptableObject.CreateInstance<CallbackAsset>());
            CallbackSource current = null;
            asset.OnCreate = source => current = source;
            DspGraphAsset graph = made.Track(DspGraphAsset.CreateSourceGraph(new[] { DspGraphNode.ForSource("osc", asset) }, null, "osc"));
            Assert.That(voice.TryPrepare(graph, 1UL), Is.True);
            if (!starting)
            {
                Assert.That(voice.StartLive(), Is.True);
            }

            CallbackSource first = current;
            first.DuringGain = () =>
            {
                first.DuringGain = null;
                voice.OnAudioConfigurationChanged(deviceChanged: true);
            };
            Assert.That(voice.TrySetParameter("osc", "gain", 0f), Is.True);
            Assert.That(voice.TrySetParameter("osc", "hit", 1f), Is.True);
            if (starting)
            {
                Assert.That(voice.StartLive(), Is.True);
            }
            else
            {
                voice.Pump();
            }

            Assert.That(current, Is.Not.SameAs(first));
            Assert.That(first.Hits + current.Hits, Is.EqualTo(1));
            Assert.That((first.Hits == 1 ? first : current).GainAtHit, Is.Zero);
            voice.StopLive();
        }

        [Test]
        public void AChangeToTheSameLayoutDuringASetterKeepsTheMute()
        {
            using MadeObjects made = new();
            DspLiveVoice voice = CreateVoice(made);
            AudioLayout layout = new();
            layout.Refresh();
            int channels = Math.Min(2, layout.Channels);
            CallbackSource source = new();
            DspGraph graph = new();
            Assert.That(graph.TryAddSource(source, "osc", out _), Is.True);
            Assert.That(voice.TryPrepare(graph, layout.SampleRate, channels, 1UL, long.MaxValue, out string error), Is.True, error);
            Assert.That(voice.StartLive(), Is.True);
            float[] audio = new float[8];
            voice.ProcessBuffer(audio, channels);
            Assert.That(audio, Is.All.EqualTo(1f));
            source.DuringGain = () =>
            {
                source.DuringGain = null;
                Assert.That(voice.TrySetVolume(0f), Is.True);
                voice.OnAudioConfigurationChanged(deviceChanged: true);
            };
            Assert.That(voice.TrySetParameter("osc", "gain", 0.5f), Is.True);
            voice.Pump();
            Assert.That(voice.IsPlaying, Is.True);
            voice.ProcessBuffer(audio, channels);
            Assert.That(audio, Is.All.Zero);
            voice.StopLive();
        }

        [Test]
        public void AStopDuringSetupLeavesTheNewGraphPrepared()
        {
            using MadeObjects made = new();
            DspLiveVoice voice = CreateVoice(made);
            DspGraph graph = new();
            CallbackSource source = new() { DuringSetup = voice.StopLive };
            Assert.That(graph.TryAddSource(source, "osc", out _), Is.True);
            Assert.That(voice.TryPrepare(graph, 48_000, 2, 1UL, long.MaxValue, out string error), Is.True, error);
            Assert.That(voice.IsPrepared, Is.True);
            Assert.That(voice.IsPlaying, Is.False);
            Assert.That(voice.StartLive(), Is.True);
            voice.StopLive();
        }

        [TestCase(true)]
        [TestCase(false)]
        public void WarmingASlotOnAPlayingVoiceCannotPostAHit(bool edit)
        {
            using MadeObjects made = new();
            DspLiveVoice voice = CreateVoice(made);
            DspGraph graph = new();
            CallbackSource source = new();
            Assert.That(graph.TryAddSource(source, "osc", out int osc), Is.True);
            AudioLayout layout = new();
            layout.Refresh();
            int original = layout.SampleRate == 32_000 ? 44_100 : 32_000;
            Assert.That(voice.TryPrepare(graph, original, 2, 1UL, long.MaxValue, out string error), Is.True, error);
            Assert.That(voice.TryBindParameter("osc", "gain", out _), Is.True);
            Assert.That(voice.TryBindParameter("osc", "hit", out int hit), Is.True);
            Assert.That(voice.StartLive(), Is.True);
            bool? posted = null;
            source.DuringRead = () =>
            {
                posted = voice.TrySetParameter(hit, 1f);
                if (edit && voice.SampleRate == layout.SampleRate)
                {
                    Assert.That(graph.TrySetNodePath(osc, "moved"), Is.True);
                }
            };
            voice.OnAudioConfigurationChanged(deviceChanged: true);
            source.DuringRead = null;
            Assert.That(posted, Is.False);
            Assert.That(voice.IsPlaying, Is.EqualTo(!edit));
            Assert.That(voice.IsPrepared, Is.EqualTo(!edit));
            Assert.That(voice.StartLive(), Is.True);
            Assert.That(source.Hits, Is.Zero);
            voice.StopLive();
        }

        [TestCase(true, false, false)]
        [TestCase(false, false, false)]
        [TestCase(true, true, false)]
        [TestCase(false, true, false)]
        [TestCase(true, true, true)]
        [TestCase(false, true, true)]
        public void RetryAnInterruptedDeviceChange(bool playing, bool withInput, bool prepareAgain)
        {
            using MadeObjects made = new();
            DspLiveVoice voice = CreateVoice(made);
            DspGraph graph = new();
            CallbackSource source = new();
            Assert.That(graph.TryAddSource(source, "osc", out int osc), Is.True);
            AudioLayout layout = new();
            layout.Refresh();
            int rate = layout.SampleRate == 32_000 ? 44_100 : 32_000;
            if (withInput)
            {
                Assert.That(graph.TryAddNode(new DspChain(), "in", out int input), Is.True);
                Assert.That(graph.TryAddNode(new DspChain(), "out", out int output), Is.True);
                Assert.That(graph.TryAddEdge(input, output), Is.True);
                Assert.That(graph.TryAddEdge(osc, output), Is.True);
                Assert.That(graph.TryPrepare(rate, 512, 2, input, output, out string reason), Is.True, reason);
            }

            Assert.That(voice.TryPrepare(graph, rate, 2, 7UL, long.MaxValue, out string error), Is.True, error);
            Assert.That(voice.TrySetVolume(0.5f), Is.True);
            if (playing)
            {
                Assert.That(voice.StartLive(), Is.True);
            }

            source.DuringSetup = () => throw new InvalidOperationException("Reload failed.");
            Assert.Throws<InvalidOperationException>(() => voice.OnAudioConfigurationChanged(deviceChanged: true));
            Assert.That(voice.IsPlaying, Is.False);
            source.DuringSetup = null;
            if (prepareAgain)
            {
                Assert.That(voice.TryPrepare(graph, layout.SampleRate, Math.Min(2, layout.Channels), 7UL, long.MaxValue, out error), Is.True, error);
                Assert.That(voice.TrySetVolume(0.5f), Is.True);
            }

            Assert.That(voice.StartLive(), Is.True);
            float[] audio = new float[8];
            voice.ProcessBuffer(audio, voice.Channels);
            Assert.That(audio, Is.All.EqualTo(0.5f));
            voice.StopLive();
        }

        [Test]
        public void AFailedFactoryCannotRestartItselfFromTheStopCallback()
        {
            using MadeObjects made = new();
            DspLiveVoice voice = CreateVoice(made);
            CallbackAsset asset = made.Track(ScriptableObject.CreateInstance<CallbackAsset>());
            CallbackSource first = null;
            asset.OnCreate = source => first = source;
            DspGraphAsset graph = made.Track(DspGraphAsset.CreateSourceGraph(new[] { DspGraphNode.ForSource("osc", asset) }, null, "osc"));
            Assert.That(voice.TryPrepare(graph, 1UL), Is.True);
            Assert.That(voice.TrySetParameter("osc", "gain", 0.5f), Is.True);
            Assert.That(voice.StartLive(), Is.True);
            int calls = 0;
            first.DuringGain = () =>
            {
                first.DuringGain = null;
                voice.OnAudioConfigurationChanged(deviceChanged: true);
            };
            asset.OnCreate = _ =>
            {
                ++calls;
                voice.StopLive();
                throw new InvalidOperationException("Factory failed.");
            };

            Assert.Throws<InvalidOperationException>(() => voice.OnAudioConfigurationChanged(deviceChanged: true));
            Assert.That(calls, Is.EqualTo(1));
            Assert.That(voice.IsPlaying, Is.False);
            asset.OnCreate = null;
            Assert.That(voice.StartLive(), Is.True);
            voice.StopLive();
        }

        [TestCase(false)]
        [TestCase(true)]
        public void AFailedAutomaticStartStaysStoppedWhenTheDeviceChanges(bool render)
        {
            using MadeObjects made = new();
            DspLiveVoice voice = CreateVoice(made);
            voice.OnDisable();
            CallbackAsset asset = made.Track(ScriptableObject.CreateInstance<CallbackAsset>());
            DspGraphAsset graph = made.Track(DspGraphAsset.CreateSourceGraph(new[] { DspGraphNode.ForSource("osc", asset) }, null, "osc"));
            using SerializedObject edit = new(voice);
            edit.FindProperty("_graph").objectReferenceValue = graph;
            edit.FindProperty("_playOnEnable").boolValue = true;
            edit.ApplyModifiedPropertiesWithoutUndo();
            asset.OnCreate = source =>
            {
                if (render)
                {
                    source.DuringRender = Fail;
                }
                else
                {
                    source.DuringSetup = Fail;
                }
            };

            Assert.Throws<InvalidOperationException>(voice.OnEnable);
            asset.OnCreate = null;
            voice.OnAudioConfigurationChanged(deviceChanged: true);
            Assert.That(voice.IsPlaying, Is.False);
            Assert.That(voice.StartLive(), Is.True);
            voice.StopLive();

            static void Fail()
            {
                throw new InvalidOperationException("Automatic start failed.");
            }
        }

        [Test]
        public void AFailedAssetSwitchCannotInheritSlotsOrFrameLimitsFromAnotherGraph()
        {
            using MadeObjects made = new();
            DspLiveVoice voice = CreateVoice(made);
            DspGraph graph = new();
            Assert.That(graph.TryAddSource(new CallbackSource(), "osc", out _), Is.True);
            Assert.That(voice.TryPrepare(graph, 48_000, 2, 1UL, long.MaxValue, out string error), Is.True, error);
            Assert.That(voice.TryBindParameter("osc", "gain", out int slot), Is.True);
            Assert.That(voice.TrySetParameter(slot, 0.25f), Is.True);
            DspPolyBlepOscillatorAsset osc = made.Track(DspPolyBlepOscillatorAsset.Create(DspWaveform.Saw, 220f, 0.5f, 0.125f));
            DspGraphAsset asset = made.Track(DspGraphAsset.CreateSourceGraph(new[] { DspGraphNode.ForSource("osc", osc) }, null, "osc"));
            Assert.That(voice.TryPrepare(asset, 2UL, -1L), Is.False);
            voice.OnAudioConfigurationChanged(deviceChanged: true);
            Assert.That(voice.IsPrepared, Is.False);
            Assert.That(voice.TryPrepare(asset, 2UL), Is.True);
            Assert.That(voice.TrySetParameter(slot, 0.75f), Is.False);
        }

        [Test]
        public void ADeviceChangeDuringSetupUsesTheLatestRateAndDoesNotReplayATrigger()
        {
            using MadeObjects made = new();
            DspLiveVoice voice = CreateVoice(made);
            AudioLayout layout = new();
            layout.Refresh();
            int original = layout.SampleRate == 32_000 ? 44_100 : 32_000;
            CallbackSource source = new() { DuringSetup = () => voice.OnAudioConfigurationChanged(deviceChanged: true) };
            DspGraph graph = new();
            Assert.That(graph.TryAddSource(source, "osc", out _), Is.True);
            Assert.That(voice.TryPrepare(graph, original, 2, 1UL, long.MaxValue, out string error), Is.True, error);
            Assert.That(voice.SampleRate, Is.EqualTo(layout.SampleRate));
            Assert.That(source.Preparations, Is.EqualTo(2));
            Assert.That(voice.TryBindParameter("osc", "hit", out int slot), Is.True);
            Assert.That(voice.TrySetParameter(slot, 1f), Is.True);
            Assert.That(voice.StartLive(), Is.True);
            voice.OnAudioConfigurationChanged(deviceChanged: true);
            Assert.That(source.Hits, Is.EqualTo(1));
            Assert.That(voice.TrySetParameter(slot, 1f), Is.True);
            voice.OnAudioConfigurationChanged(deviceChanged: true);
            Assert.That(source.Hits, Is.EqualTo(2));
            voice.StopLive();
        }

        [TestCase(false, false)]
        [TestCase(false, true)]
        [TestCase(true, false)]
        [TestCase(true, true)]
        public void StoppingDiscardsHitsPostedWhileRestoringLevels(bool inSetter, bool fail)
        {
            using MadeObjects made = new();
            DspLiveVoice voice = CreateVoice(made);
            CallbackSource source = new();
            DspGraph graph = new();
            Assert.That(graph.TryAddSource(source, "osc", out _), Is.True);
            Assert.That(voice.TryPrepare(graph, 48_000, 2, 7UL, long.MaxValue, out string error), Is.True, error);
            Assert.That(voice.TryBindParameter("osc", "trigger", out int hit), Is.True);
            Assert.That(voice.TrySetParameter("osc", "gain", 0.25f), Is.True);
            Assert.That(voice.StartLive(), Is.True);
            source.DuringGain = () =>
            {
                Assert.That(voice.TrySetParameter(hit, 1f), Is.True);
                if (fail)
                {
                    throw new InvalidOperationException("Gain restore failed.");
                }
            };
            void Stop()
            {
                if (!inSetter)
                {
                    voice.StopLive();
                    return;
                }

                Action restore = source.DuringGain;
                source.DuringGain = () =>
                {
                    source.DuringGain = restore;
                    voice.StopLive();
                };
                Assert.That(voice.TrySetParameter("osc", "gain", 0.5f), Is.True);
                voice.Pump();
            }

            if (fail)
            {
                Assert.Throws<InvalidOperationException>(Stop);
            }
            else
            {
                Stop();
            }

            source.DuringGain = null;
            Assert.That(voice.StartLive(), Is.True);
            Assert.That(source.Hits, Is.Zero);
            Assert.That(voice.TrySetParameter(hit, 1f), Is.True);
            voice.Pump();
            Assert.That(source.Hits, Is.EqualTo(1));
            voice.StopLive();
        }

        [TestCase(true, TestName = "Stopping in a live setter restores the original gain")]
        [TestCase(false, TestName = "Stopping in the first render discards the block")]
        public void AStopDuringTheFirstPumpDiscardsTheInFlightBlock(bool inSetter)
        {
            using MadeObjects made = new();
            DspLiveVoice voice = CreateVoice(made);
            CallbackSource source = new();
            if (inSetter)
            {
                source.DuringGain = voice.StopLive;
            }
            else
            {
                source.DuringRender = voice.StopLive;
            }
            DspGraph graph = new();
            Assert.That(graph.TryAddSource(source, "osc", out _), Is.True);
            Assert.That(voice.TryPrepare(graph, 48_000, 2, 1UL, long.MaxValue, out string error), Is.True, error);
            Assert.That(voice.TrySetParameter("osc", "gain", 0.25f), Is.True);
            Assert.That(voice.StartLive(), Is.False);
            Assert.That(voice.IsPlaying, Is.False);
            Assert.That(voice.BufferedSeconds, Is.EqualTo(0d));
            source.DuringGain = source.DuringRender = null;
            Assert.That(voice.StartLive(), Is.True);
            float[] first = new float[2];
            voice.ProcessBuffer(first, 2);
            Assert.That(first[0], Is.EqualTo(1f));
            voice.StopLive();
        }

        [TestCase("schedule")]
        [TestCase("post")]
        [TestCase("prepare")]
        [TestCase("rename")]
        [TestCase("stopTwice")]
        [TestCase("disable")]
        public void AStopFromASocketReadRewindsBeforeTheNextVoiceUpdate(string operation)
        {
            using MadeObjects made = new();
            DspLiveVoice voice = CreateVoice(made);
            CallbackSource source = new();
            DspGraph graph = new();
            Assert.That(graph.TryAddSource(source, "osc", out int node), Is.True);
            Assert.That(voice.TryPrepare(graph, 48_000, 1, 1UL, 32L, out _), Is.True);
            Assert.That(voice.TrySetParameter("osc", "gain", 0.25f), Is.True);
            Assert.That(voice.StartLive(), Is.True);
            source.DuringRead = () =>
            {
                source.DuringRead = null;
                voice.StopLive();
                Assert.That(voice.StartLive(), Is.False);
                Assert.That(voice.Pump(), Is.Zero);
            };
            Assert.That(graph.TryGetModulationSocket(node, "gain", out _), Is.True);
            Assert.That(voice.IsPlaying, Is.False);
            Assert.That(voice.BufferedSeconds, Is.Zero);
            source.DuringGain = () =>
            {
                source.DuringGain = null;
                Assert.That(voice.TrySetParameter("osc", "trigger", 1f), Is.False);
            };

            float expected = 0.5f;
            switch (operation)
            {
                case "schedule":
                    Assert.That(voice.TryScheduleParameter(0, "osc", "gain", expected), Is.True);
                    break;
                case "post":
                    Assert.That(voice.TrySetParameter("osc", "gain", expected), Is.True);
                    break;
                default:
                    if (!string.Equals(operation, "prepare", StringComparison.Ordinal))
                    {
                        Assert.That(graph.TrySetNodePath(node, "new"), Is.True);
                        if (string.Equals(operation, "stopTwice", StringComparison.Ordinal))
                        {
                            voice.StopLive();
                        }
                        else if (string.Equals(operation, "disable", StringComparison.Ordinal))
                        {
                            voice.OnDisable();
                        }
                    }

                    Assert.That(voice.TryPrepare(graph, 48_000, 1, 1UL, 32L, out _), Is.True);
                    expected = 1f;
                    break;
            }
            Assert.That(voice.StartLive(), Is.True);
            float[] first = new float[1];
            voice.ProcessBuffer(first, 1);
            Assert.That(first[0], Is.EqualTo(expected));
            Assert.That(source.Hits, Is.Zero);
            voice.StopLive();
        }

        [TestCase(false, 1L)]
        [TestCase(true, 1L)]
        [TestCase(false, long.MaxValue)]
        [TestCase(true, long.MaxValue)]
        public void RestartRetriesAFailedResetBeforeTheFirstSample(bool throws, long frames)
        {
            using MadeObjects made = new();
            DspLiveVoice voice = CreateVoice(made);
            CallbackSource source = new();
            DspGraph graph = new();
            Assert.That(graph.TryAddSource(source, "osc", out _), Is.True);
            Assert.That(voice.TryPrepare(graph, 48_000, 2, 7UL, frames, out string error), Is.True, error);
            Assert.That(voice.TryBindParameter("osc", "trigger", out int hit), Is.True);
            Assert.That(voice.TrySetParameter("osc", "gain", 0.25f), Is.True);
            Assert.That(voice.StartLive(), Is.True);
            if (throws)
            {
                source.DuringGain = () => throw new InvalidOperationException("Restoring gain failed.");
                Assert.Throws<InvalidOperationException>(voice.StopLive);
                source.DuringGain = () =>
                {
                    Assert.That(voice.TrySetParameter(hit, 1f), Is.False);
                    throw new InvalidOperationException("Still restoring.");
                };
                Assert.Throws<InvalidOperationException>(() => voice.TryPrepare(graph, 48_000, 2, 7UL, frames, out _));
                Assert.Throws<InvalidOperationException>(() => voice.StartLive());
            }
            else
            {
                source.RefuseReset = true;
                voice.StopLive();
                Assert.That(voice.TryPrepare(graph, 48_000, 2, 7UL, frames, out _), Is.False);
                voice.OnAudioConfigurationChanged(true);
                Assert.That(voice.StartLive(), Is.False);
                source.RefuseReset = false;
                source.DuringGain = () => Assert.Fail("A stopped voice retried the refused reset without a request.");
                voice.Update();
                source.DuringGain = null;
            }

            Assert.That(voice.IsPlaying, Is.False);
            Assert.That(voice.BufferedSeconds, Is.Zero);
            Assert.That(voice.TrySetParameter(hit, 1f), Is.True);
            source.DuringGain = () => Assert.That(voice.TrySetParameter("osc", "trigger", 0f), Is.False);
            if (!throws)
            {
                Assert.That(voice.TryScheduleParameter(0, "osc", "trigger", 1f), Is.True);
            }

            Assert.That(voice.StartLive(), Is.True);
            source.DuringGain = null;
            AudioLayout layout = new();
            layout.Refresh();
            Assert.That(voice.SampleRate, Is.EqualTo(throws ? 48_000 : layout.SampleRate));
            float[] first = new float[voice.Channels];
            voice.ProcessBuffer(first, voice.Channels);
            Assert.That(first, Is.All.EqualTo(1f));
            Assert.That(source.Hits, Is.EqualTo(throws ? 1 : 2));
            voice.StopLive();
        }

        [TestCase(false, TestName = "A scheduled setter cannot replace the voice")]
        [TestCase(true, TestName = "Restoring gain on stop cannot replace the voice")]
        public void AVoiceCanSwitchGraphsAfterItsSetterReturns(bool stop)
        {
            using MadeObjects made = new();
            DspLiveVoice voice = CreateVoice(made);
            CallbackSource source = new();
            DspGraph graph = new();
            DspGraph next = new();
            AudioLayout device = new();
            device.Refresh();
            int originalRate = device.SampleRate == 48_000 ? 44_100 : 48_000;
            Assert.That(graph.TryAddSource(source, "osc", out _), Is.True);
            Assert.That(next.TryAddSource(new DspPolyBlepOscillator(), "next", out _), Is.True);
            Assert.That(voice.TryPrepare(graph, originalRate, 2, 7UL, long.MaxValue, out string error), Is.True, error);
            Assert.That(voice.TryBindParameter("osc", "gain", out _), Is.True);
            int attempts = 0;
            source.DuringGain = () =>
            {
                ++attempts;
                voice.OnAudioConfigurationChanged(true);
                Assert.That(voice.SampleRate, Is.EqualTo(originalRate));
                Assert.That(voice.Channels, Is.EqualTo(2));
                Assert.That(voice.TryPrepare(next, 44_100, 1, 1UL, long.MaxValue, out string refusal), Is.False);
                Assert.That(refusal, Does.Contain("parameter"));
                throw new InvalidOperationException("Gain update failed.");
            };
            if (stop)
            {
                Assert.Throws<InvalidOperationException>(() => voice.StopLive());
            }
            else
            {
                Assert.That(voice.TryScheduleParameter(0, "osc", "gain", 0.5f), Is.True);
                Assert.Throws<InvalidOperationException>(() => voice.Pump());
            }

            source.DuringGain = null;
            Assert.That(attempts, Is.EqualTo(1));
            Assert.That(voice.IsPrepared, Is.True);
            Assert.That(voice.StartLive(), Is.True);
            Assert.That(voice.SampleRate, Is.EqualTo(device.SampleRate));
            voice.StopLive();
            Assert.That(voice.TryPrepare(next, 44_100, 1, 1UL, long.MaxValue, out error), Is.True, error);
            Assert.That(voice.SampleRate, Is.EqualTo(44_100));
            Assert.That(voice.Channels, Is.EqualTo(1));
        }

        [Test]
        public void LiveVoiceReloadsOnAudioConfigurationChangedAndHandlesDisableEnable()
        {
            using MadeObjects made = new();

            DspPolyBlepOscillatorAsset oscAsset = made.Track(DspPolyBlepOscillatorAsset.Create(DspWaveform.Saw, 220f, 0.5f, 0.4f));
            DspGraphNode[] nodes = { DspGraphNode.ForSource("osc", oscAsset), new("out", null) };
            DspGraphEdge[] edges = { new("osc", "out") };
            DspGraphAsset graphAsset = made.Track(DspGraphAsset.CreateSourceGraph(nodes, edges, "out"));

            GameObject go = made.Track(new GameObject("LiveVoiceLifecycleTest"));
            DspLiveVoice voice = go.AddComponent<DspLiveVoice>();

            Assert.That(voice.TryPrepare(graphAsset, 123UL, long.MaxValue, out string error), Is.True, error);
            Assert.That(voice.StartLive(), Is.True);
            Assert.That(voice.IsPlaying, Is.True);

            voice.OnAudioConfigurationChanged(deviceChanged: true);
            Assert.That(voice.IsPrepared, Is.True);
            Assert.That(voice.IsPlaying, Is.True);

            float[] block = new float[256 * voice.Channels];
            voice.ProcessBuffer(block, voice.Channels);
            Assert.That(0.01f < AudioMeasure.MeasureLevel(block, voice.Channels).Peak, Is.True);

            voice.OnDisable();
            Assert.That(voice.IsPlaying, Is.False);
            voice.OnEnable();
            Assert.That(voice.IsPrepared, Is.True);
        }

        [TestCase(0, false, false)]
        [TestCase(0, true, true)]
        [TestCase(1, true, false)]
        [TestCase(1, false, true)]
        [TestCase(1024, false, false)]
        [TestCase(1024, true, true)]
        public void StoppingInAScheduledSetterLeavesTheNextHitForRestart(int delay, bool disable, bool fail)
        {
            using MadeObjects made = new();
            DspLiveVoice voice = CreateVoice(made);
            CallbackSource source = new();
            DspGraph graph = new();
            Assert.That(graph.TryAddSource(source, "note", out _), Is.True);
            Assert.That(voice.TryPrepare(graph, 48_000, 1, 7UL, 2048, out string error), Is.True, error);
            Assert.That(voice.TryScheduleParameter(0, "note", "gain", 0.25f), Is.True);
            Assert.That(voice.TryScheduleParameter(delay, "note", "trigger", 1f), Is.True);
            source.DuringGain = () =>
            {
                source.DuringGain = null;
                if (disable)
                {
                    voice.OnDisable();
                }
                else
                {
                    voice.StopLive();
                }

                if (fail)
                {
                    throw new InvalidOperationException("Interrupted setter.");
                }
            };

            if (fail)
            {
                Assert.Throws<InvalidOperationException>(() => voice.StartLive());
            }
            else
            {
                Assert.That(voice.StartLive(), Is.False);
            }

            Assert.That(source.Hits, Is.Zero);
            Assert.That(voice.BufferedSeconds, Is.Zero);
            Assert.That(voice.StartLive(), Is.True);
            // A busy editor may stop after one 512-frame chunk per pump.
            voice.Pump();
            voice.Pump();
            Assert.That(source.Hits, Is.EqualTo(1));
            float[] audio = new float[2];
            voice.ProcessBuffer(audio, 1);
            Assert.That(audio, Is.All.EqualTo(0.25f));
            voice.StopLive();
        }

        private sealed class CallbackAsset : DspSourceAsset
        {
            public Action<CallbackSource> OnCreate { get; set; }

            public override string Describe()
            {
                return "Test source";
            }

            public override DspSource CreateSource()
            {
                CallbackSource source = new();
                OnCreate?.Invoke(source);
                return source;
            }
        }

        private sealed class CallbackSource : DspSource
        {
            public override string DisplayName => "Callback";
            public Action DuringRead { get; set; }
            public Action DuringSetup { get; set; }
            public Action DuringGain { get; set; }
            public Action DuringRender { get; set; }
            public int Preparations { get; private set; }
            public float GainAtHit { get; private set; }
            public int Hits { get; private set; }
            public bool RefuseReset { get; set; }

            private float _gain = 1f;

            public CallbackSource()
            {
                RegisterParameter(
                    "gain",
                    () =>
                    {
                        DuringRead?.Invoke();
                        return _gain;
                    },
                    value =>
                    {
                        DuringGain?.Invoke();
                        _gain = value;
                    }
                );
                RegisterWriteOnlyParameter("hit", _ =>
                {
                    ++Hits;
                    GainAtHit = _gain;
                });
            }

            public override bool TrySetParameter(string parameterKey, float value)
            {
                return !(RefuseReset && string.Equals(parameterKey, "gain", StringComparison.Ordinal)) && base.TrySetParameter(parameterKey, value);
            }

            public override void Trigger(int sampleOffset)
            {
                ++Hits;
            }

            public override void Process(float[] buffer, int offset, int count, int channels)
            {
                DuringRender?.Invoke();
                for (int i = offset; i < offset + count; ++i)
                {
                    buffer[i] = _gain;
                }
            }

            protected override void PrepareCore(int sampleRate, int maxBlockSize, int channels)
            {
                ++Preparations;
                DuringSetup?.Invoke();
            }
        }
    }
}
