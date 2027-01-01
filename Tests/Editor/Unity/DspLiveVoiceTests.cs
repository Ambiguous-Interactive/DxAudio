namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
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

            DspPolyBlepOscillatorAsset oscAsset = made.Track(DspPolyBlepOscillatorAsset.Create(new DspPolyBlepOscillatorOptions { FrequencyHz = 220f, Gain = 0.4f }));
            DspGraphNode[] nodes = { DspGraphNode.ForSource("osc", oscAsset), new("out", null) };
            DspGraphEdge[] edges = { new("osc", "out") };
            DspGraphAsset graphAsset = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = nodes,
                        Edges = edges,
                        OutputNode = "out",
                    }
                )
            );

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

            DspPolyBlepOscillatorAsset oscAsset = made.Track(DspPolyBlepOscillatorAsset.Create(new DspPolyBlepOscillatorOptions { FrequencyHz = 220f, Gain = 0.05f }));
            DspGraphNode[] nodes = { DspGraphNode.ForSource("osc", oscAsset), new("out", null) };
            DspGraphEdge[] edges = { new("osc", "out") };
            DspGraphAsset graphAsset = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = nodes,
                        Edges = edges,
                        OutputNode = "out",
                    }
                )
            );

            GameObject go = made.Track(new GameObject("LiveVoiceControlTest"));
            DspLiveVoice voice = go.AddComponent<DspLiveVoice>();

            Assert.That(voice.TryPrepare(graphAsset, 99UL, long.MaxValue, out string error), Is.True, error);
            Assert.That(voice.TryBindParameter(new("osc", "gain"), out int gainSlot), Is.True);
            Assert.That(voice.StartLive(), Is.True);

            int sampleRate = voice.SampleRate;
            int channels = voice.Channels;
            const int callbackFrames = 256;
            float[] block = new float[callbackFrames * channels];

            voice.ProcessBuffer(block, channels);
            Assert.That(AudioMeasure.MeasureLevel(block, channels).Peak, Is.LessThan(0.1f));

            // Push a gain jump and measure latency in frames.
            Assert.That(voice.TrySetBoundParameter(gainSlot, 0.9f), Is.True);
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
                    _ = voice.TrySetBoundParameter(gainSlot, 0.4f + ((step & 15) * 0.03f));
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
            Assert.That(voice.TryBindParameter(new("osc", "trigger"), out int hit), Is.True);
            Assert.That(voice.TrySetVolume(0.5f), Is.True);
            Assert.That(voice.TrySetParameter(new("osc", "gain"), 0.25f), Is.True);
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
            Assert.That(voice.TrySetParameter(new("osc", "gain"), 0.75f), Is.True);
            Assert.That(voice.TrySetBoundParameter(hit, 1f), Is.True);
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
        [TestCase(false, true, 0.5f, -1f, TestName = "An asset keeps left pan and the latest gain")]
        [TestCase(true, false, 0.25f, 1f, TestName = "A graph in code keeps right pan and applied gain")]
        [TestCase(false, false, 1f, 0f, TestName = "An asset keeps an applied gain")]
        [TestCase(true, true, 1f, 0f, TestName = "A graph in code keeps the latest gain")]
        public void DeviceReloadMatchesAFreshVoiceFromTheFirstSample(bool direct, bool pending, float volume, float pan)
        {
            using MadeObjects made = new();
            DspLiveVoice voice = CreateVoice(made);
            DspLiveVoice reference = CreateVoice(made);
            DspPolyBlepOscillatorAsset osc = made.Track(DspPolyBlepOscillatorAsset.Create(new DspPolyBlepOscillatorOptions { FrequencyHz = 220f, Gain = 0.125f }));
            DspGraphAsset asset = made.Track(DspGraphAsset.Create(new DspGraphOptions { Nodes = new[] { DspGraphNode.ForSource("osc", osc) }, OutputNode = "osc" }));
            if (direct)
            {
                Assert.That(asset.TryCreateGraph(out DspGraph graph), Is.True);
                Assert.That(voice.TryPrepare(graph, 192_000, 2, 1UL, long.MaxValue, out string error), Is.True, error);
            }
            else
            {
                Assert.That(voice.TryPrepare(asset, 1UL), Is.True);
            }

            Assert.That(voice.TryBindParameter(new("osc", "gain"), out int slot), Is.True);
            Assert.That(voice.TrySetBoundParameter(slot, 0.75f), Is.True);
            Assert.That(voice.TrySetPan(pending ? -pan : pan), Is.True);
            Assert.That(voice.TrySetVolume(pending ? 1f - volume : volume), Is.True);
            Assert.That(voice.StartLive(), Is.True);
            voice.ProcessBuffer(new float[64 * voice.Channels], voice.Channels);
            if (pending)
            {
                Assert.That(voice.TrySetPan(pan), Is.True);
                Assert.That(voice.TrySetVolume(volume), Is.True);
                Assert.That(voice.TrySetBoundParameter(slot, 0f), Is.True);
                Assert.That(voice.TrySetBoundParameter(slot, 0.5f), Is.True);
            }

            voice.OnAudioConfigurationChanged(deviceChanged: true);
            Assert.That(voice.IsPlaying, Is.True);
            Assert.That(voice.TryBindParameter(new("osc", "gain"), out int stillBound), Is.True);
            Assert.That(stillBound, Is.EqualTo(slot));
            Assert.That(reference.TryPrepare(asset, 1UL), Is.True);
            Assert.That(reference.TrySetParameter(new("osc", "gain"), pending ? 0.5f : 0.75f), Is.True);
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
        public void ReloadKeepsTheKnobBehindTheModulationSignal(bool pending)
        {
            using MadeObjects made = new();
            DspLiveVoice voice = CreateVoice(made);
            DspGraph graph = new();
            Assert.That(graph.TryAddSource(new CallbackSource(), "osc", out int osc), Is.True);
            Assert.That(graph.TryAddSource(new DspLfo(), "lfo", out int lfo), Is.True);
            Assert.That(graph.TryAddModulationEdge(lfo, osc, "gain", 0f, 0.5f), Is.True);
            Assert.That(voice.TryPrepare(graph, 48_000, 2, 1UL, long.MaxValue, out string error), Is.True, error);
            Assert.That(voice.TrySetParameter(new("osc", "gain"), 0f), Is.True);
            Assert.That(voice.StartLive(), Is.True);
            if (pending)
            {
                Assert.That(voice.TrySetParameter(new("osc", "gain"), 0.25f), Is.True);
            }

            voice.OnAudioConfigurationChanged(deviceChanged: true);
            Assert.That(voice.IsPlaying, Is.True);
            Assert.That(graph.TryGetModulationSocket(osc, "gain", out DspModulationSocket socket), Is.True);
            Assert.That(socket.KnobValue, Is.EqualTo(pending ? 0.25f : 0f));
            voice.StopLive();
            Assert.That(graph.TryGetModulationSocket(osc, "gain", out socket), Is.True);
            Assert.That(socket.KnobValue, Is.EqualTo(1f));
        }

        [TestCase("code", "gate 1", ExpectedResult = true, TestName = "A held gate in a graph from code stays open")]
        [TestCase("asset", "gate 1", ExpectedResult = true, TestName = "A held gate in an asset stays open")]
        [TestCase("module", "gate 1", ExpectedResult = true, TestName = "A held gate in a module stays open")]
        [TestCase("module", "", ExpectedResult = true, TestName = "A gate that a module knob opens starts again")]
        [TestCase("module", "gate 0", ExpectedResult = false, TestName = "A closed gate stays closed although a module knob opens it")]
        [TestCase("asset", "gate 1,gate 0", ExpectedResult = false, TestName = "A closed gate stays closed")]
        [TestCase("asset", "trigger 1", ExpectedResult = false, TestName = "A spent trigger of an envelope stays spent")]
        [TestCase("asset", "gate 1,stop", ExpectedResult = false, TestName = "A stop closes the gate for the next start")]
        public bool AHeldGateSurvivesADeviceChange(string origin, string before)
        {
            using MadeObjects made = new();
            DspLiveVoice voice = CreateVoice(made);
            DspEnvelopeAsset envelope = made.Track(DspEnvelopeAsset.Create(new() { SustainLevel = 0.5f }));
            DspGraphAsset asset = made.Track(
                DspGraphAsset.Create(
                    new()
                    {
                        Nodes = new[] { DspGraphNode.ForSource("note", envelope) },
                        OutputNode = "note",
                        ExposedKnobs = new[] { new DspExposedKnob("hold", new("note", "gate"), 0f, 0f, 1f) },
                    }
                )
            );
            bool isModule = string.Equals(origin, "module", StringComparison.Ordinal);
            if (isModule)
            {
                asset = made.Track(
                    DspGraphAsset.Create(new() { Nodes = new[] { DspGraphNode.ForModule("pad", asset, new[] { new DspKnobValue("hold", 1f) }) }, OutputNode = "pad" })
                );
            }

            if (string.Equals(origin, "code", StringComparison.Ordinal))
            {
                Assert.That(asset.TryCreateGraph(out DspGraph graph), Is.True);
                Assert.That(voice.TryPrepare(graph, 32_000, 2, 1UL, long.MaxValue, out string error), Is.True, error);
            }
            else
            {
                Assert.That(voice.TryPrepare(asset, 1UL), Is.True);
            }

            Assert.That(voice.StartLive(), Is.True);
            foreach (string step in before.Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                string[] words = step.Split(' ');
                if (words.Length == 1)
                {
                    voice.StopLive();
                    continue;
                }

                Assert.That(voice.TrySetParameter(new(isModule ? "pad/note" : "note", words[0]), words[1][0] - '0'), Is.True);
                _ = SecondsLater(voice);
            }

            voice.OnAudioConfigurationChanged(deviceChanged: true);
            Assert.That(voice.StartLive(), Is.True);
            float level = SecondsLater(voice);
            Assert.That(level, Is.EqualTo(level == 0f ? 0f : 0.5f).Within(0.01f));
            voice.StopLive();
            return 0f < level;

            static float SecondsLater(DspLiveVoice voice)
            {
                float[] block = new float[256 * voice.Channels];
                for (int frame = 0; frame < voice.SampleRate; frame += 256)
                {
                    _ = voice.Pump();
                    voice.ProcessBuffer(block, voice.Channels);
                }

                return block[^1];
            }
        }

        [TestCase(true, false, ExpectedResult = 0, TestName = "A pending gate does not fire a trigger")]
        [TestCase(false, true, ExpectedResult = 0, TestName = "A pending trigger does not open a gate")]
        [TestCase(true, true, ExpectedResult = 1, TestName = "A pending gate still opens a gate")]
        [TestCase(false, false, ExpectedResult = 1, TestName = "A pending trigger still fires a trigger")]
        public int AReloadChecksTheRoleOfAPendingWrite(bool wasAGate, bool isAGate)
        {
            using MadeObjects made = new();
            DspLiveVoice voice = CreateVoice(made);
            CallbackSource source = new();
            source.RegisterHit(wasAGate);
            DspGraph graph = new();
            Assert.That(graph.TryAddSource(source, "osc", out _), Is.True);
            Assert.That(voice.TryPrepare(graph, 32_000, 2, 1UL, long.MaxValue, out string error), Is.True, error);
            Assert.That(voice.TrySetParameter(new("osc", "hit"), 1f), Is.True);
            source.DuringSetup = () => source.RegisterHit(isAGate);
            voice.OnAudioConfigurationChanged(deviceChanged: true);
            Assert.That(voice.StartLive(), Is.True);
            int hits = source.Hits;
            voice.StopLive();
            return hits;
        }

        [TestCase(true, ExpectedResult = "gate gate", TestName = "A pending shared gate still opens both gates")]
        [TestCase(false, ExpectedResult = "", TestName = "A pending shared gate does not fire a trigger of the second effect")]
        public string AReloadChecksEveryRoleOfASharedKey(bool isAGate)
        {
            using MadeObjects made = new();
            DspLiveVoice voice = CreateVoice(made);
            List<string> heard = new();
            HitEffect second = new(heard);
            DspChain rack = new();
            rack.Add(new HitEffect(heard));
            rack.Add(second);
            DspGraph graph = new();
            Assert.That(graph.TryAddSource(new CallbackSource(), "osc", out int source), Is.True);
            Assert.That(graph.TryAddNode(rack, "rack", out int node), Is.True);
            Assert.That(graph.TryAddEdge(source, node), Is.True);
            Assert.That(voice.TryPrepare(graph, 32_000, 2, 1UL, long.MaxValue, out string error), Is.True, error);
            Assert.That(voice.TrySetParameter(new("rack", "hit"), 1f), Is.True);
            second.DuringSetup = () => second.RegisterHit(isAGate);
            voice.OnAudioConfigurationChanged(deviceChanged: true);
            Assert.That(voice.StartLive(), Is.True);
            voice.StopLive();
            return string.Join(" ", heard);
        }

        [TestCase("", ExpectedResult = 2, TestName = "A gate that stays a gate opens again")]
        [TestCase("trigger", ExpectedResult = 1, TestName = "A gate that became a trigger does not fire")]
        [TestCase("unknown", ExpectedResult = 1, TestName = "A gate that lost its descriptor does not fire")]
        [TestCase("gain", ExpectedResult = 2, TestName = "A level that became a trigger does not fire")]
        public int AReloadChecksTheRoleOfAControl(string change)
        {
            using MadeObjects made = new();
            DspLiveVoice voice = CreateVoice(made);
            CallbackSource source = new();
            source.RegisterHit(isGate: true);
            DspGraph graph = new();
            Assert.That(graph.TryAddSource(source, "osc", out _), Is.True);
            Assert.That(voice.TryPrepare(graph, 32_000, 2, 1UL, long.MaxValue, out string error), Is.True, error);
            Assert.That(voice.StartLive(), Is.True);
            Assert.That(voice.TrySetParameter(new("osc", "hit"), 1f), Is.True);
            Assert.That(!string.Equals(change, "gain", StringComparison.Ordinal) || voice.TrySetParameter(new("osc", "gain"), 0.5f), Is.True);
            _ = voice.Pump();
            Assert.That(source.Hits, Is.EqualTo(1));
            source.DuringSetup = change switch
            {
                "trigger" => () => source.RegisterHit(isGate: false),
                "unknown" => () => source.HideDescriptor = source.Hidden = true,
                "gain" => source.MakeGainWriteOnly,
                _ => null,
            };
            voice.OnAudioConfigurationChanged(deviceChanged: true);
            Assert.That(voice.IsPlaying, Is.True);
            _ = voice.Pump();
            int hits = source.Hits;
            voice.StopLive();
            return hits;
        }

        [TestCase(true)]
        [TestCase(false)]
        public void ReloadGettersCannotReplaceTheVoiceLayout(bool prepareSource)
        {
            using MadeObjects made = new();
            DspLiveVoice voice = CreateVoice(made);
            CallbackSource source = new();
            DspGraph graph = new();
            Assert.That(graph.TryAddSource(source, "osc", out int output), Is.True);
            Assert.That(voice.TryPrepare(graph, 48_000, 2, 1UL, long.MaxValue, out string error), Is.True, error);
            Assert.That(voice.TryBindParameter(new("osc", "gain"), out int slot), Is.True);
            Assert.That(voice.TrySetBoundParameter(slot, 0.25f), Is.True);
            Assert.That(voice.StartLive(), Is.True);

            int reads = 0;
            source.DuringRead = () =>
            {
                ++reads;
                bool replaced = prepareSource ? source.TryPrepare(32_000, 256, 1) : graph.TryPrepare(32_000, 256, 1, output);
                Assert.That(replaced, Is.False);
            };
            voice.OnAudioConfigurationChanged(deviceChanged: true);
            source.DuringRead = null;
            Assert.That(reads, Is.Positive);
            Assert.That(voice.IsPlaying, Is.True);
            Assert.That(graph.SampleRate, Is.EqualTo(voice.SampleRate));
            float[] frame = new float[voice.Channels];
            voice.ProcessBuffer(frame, voice.Channels);
            Assert.That(frame[0], Is.EqualTo(0.25f));
            voice.StopLive();
        }

        [TestCase(false, false)]
        [TestCase(true, false)]
        [TestCase(false, true)]
        [TestCase(true, true)]
        public void ADeviceChangeCannotPlayAStartThatThrew(bool duringReload, bool alreadyPlaying)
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
            if (alreadyPlaying)
            {
                Assert.That(voice.StartLive(), Is.True);
            }

            Assert.That(voice.TrySetParameter(new("osc", "gain"), 0f), Is.True);
            Assert.That(voice.TrySetParameter(new("osc", "hit"), 1f), Is.True);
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
            Assert.That(source.Hits, Is.Zero);
            Assert.That(voice.StartLive(), Is.True);
            Assert.That(source.Hits, Is.EqualTo(1));
            Assert.That(source.GainAtHit, Is.Zero);
            voice.StopLive();
        }

        [Test]
        public void ADeviceChangeAfterAFailedStartWaitsForAnExplicitRetry()
        {
            using MadeObjects made = new();
            DspLiveVoice voice = CreateVoice(made);
            CallbackSource source = new();
            DspGraph graph = new();
            Assert.That(graph.TryAddSource(source, "osc", out _), Is.True);
            Assert.That(voice.TryPrepare(graph, 48_000, 2, 1UL, long.MaxValue, out string error), Is.True, error);
            Assert.That(voice.TrySetParameter(new("osc", "gain"), 0f), Is.True);
            Assert.That(voice.StartLive(), Is.True);
            source.RefuseReset = true;
            voice.StopLive();
            Assert.That(voice.TrySetParameter(new("osc", "hit"), 1f), Is.True);
            Assert.That(voice.StartLive(), Is.False);
            source.RefuseReset = false;
            voice.OnAudioConfigurationChanged(deviceChanged: true);
            Assert.That(voice.IsPlaying, Is.False);
            Assert.That(source.Hits, Is.Zero);
            Assert.That(voice.StartLive(), Is.True);
            Assert.That(source.Hits, Is.EqualTo(1));
            Assert.That(source.GainAtHit, Is.EqualTo(1f));
            voice.StopLive();
        }

        [TestCase(true, true, false)]
        [TestCase(false, true, false)]
        [TestCase(false, false, false)]
        [TestCase(false, true, true)]
        public void RejectingAnInvalidGraphKeepsThePreviousVoiceStopped(bool missing, bool direct, bool sinkOnly)
        {
            using MadeObjects made = new();
            DspLiveVoice voice = CreateVoice(made);
            DspGraph graph = new();
            CallbackSource source = new();
            Assert.That(graph.TryAddSource(source, "osc", out _), Is.True);
            AudioLayout layout = new();
            layout.Refresh();
            int original = layout.SampleRate == 32_000 ? 44_100 : 32_000;
            Assert.That(voice.TryPrepare(graph, original, 2, 1UL, long.MaxValue, out string error), Is.True, error);
            Assert.That(voice.TryBindParameter(new("osc", "gain"), out int slot), Is.True);
            Assert.That(voice.TrySetBoundParameter(slot, 0.25f), Is.True);
            Assert.That(voice.TrySetVolume(0.5f), Is.True);
            Assert.That(voice.StartLive(), Is.True);

            source.DuringRead = () =>
            {
                source.DuringRead = null;
                voice.OnAudioConfigurationChanged(deviceChanged: true);
            };
            Assert.That(graph.TryGetModulationSocket(0, "gain", out _), Is.True);
            if (direct)
            {
                DspGraph invalid = missing ? null : new DspGraph();
                if (sinkOnly)
                {
                    Assert.That(invalid.TryAddNode(new DspChain(), "out", out _), Is.True);
                }
                Assert.That(voice.TryPrepare(invalid, 32_000, 1, 2UL, 1L, out error), Is.False);
            }
            else
            {
                DspGraphAsset invalid = made.Track(DspGraphAsset.Create(new DspGraphOptions { OutputNode = "missing" }));
                Assert.That(voice.TryPrepare(invalid, 2UL, 1L, out error), Is.False);
                Assert.That(voice.GraphAsset == null, Is.True);
            }
            Assert.That(error, Is.Not.Empty);
            Assert.That(voice.IsPrepared, Is.True);
            Assert.That(voice.IsPlaying, Is.False);
            voice.Update();
            Assert.That(voice.SampleRate, Is.EqualTo(layout.SampleRate));
            Assert.That(voice.IsPlaying, Is.False);
            Assert.That(voice.TrySetBoundParameter(slot, 0.75f), Is.True);
            Assert.That(voice.StartLive(), Is.True);
            float[] block = new float[8];
            voice.ProcessBuffer(block, voice.Channels);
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
            DspGraphAsset graph = made.Track(DspGraphAsset.Create(new DspGraphOptions { Nodes = new[] { DspGraphNode.ForSource("osc", asset) }, OutputNode = "osc" }));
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
            Assert.That(voice.TrySetParameter(new("osc", "gain"), 0f), Is.True);
            Assert.That(voice.TrySetParameter(new("osc", "hit"), 1f), Is.True);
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

        [TestCase(true)]
        [TestCase(false)]
        public void ADeferredChangeToTheSameLayoutKeepsTheMute(bool setter)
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
            void Notify()
            {
                source.DuringGain = source.DuringRead = null;
                Assert.That(voice.TrySetVolume(0f), Is.True);
                voice.OnAudioConfigurationChanged(deviceChanged: true);
                voice.ProcessBuffer(audio, channels);
                Assert.That(audio, Is.All.Zero);
            }

            if (setter)
            {
                source.DuringGain = Notify;
                Assert.That(voice.TrySetParameter(new("osc", "gain"), 0.5f), Is.True);
                voice.Pump();
            }
            else
            {
                source.DuringRead = Notify;
                Assert.That(graph.TryGetModulationSocket(0, "gain", out _), Is.True);
                voice.ProcessBuffer(audio, channels);
                Assert.That(audio, Is.All.Zero);
                voice.Update();
            }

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

        [Test]
        public void ADeviceChangeDoesNotReplayAThrowingWriteBeforeTheCallerCanRetry()
        {
            using MadeObjects made = new();
            DspLiveVoice voice = CreateVoice(made);
            DspGraph graph = new();
            CallbackSource source = new();
            Assert.That(graph.TryAddSource(source, "osc", out _), Is.True);
            Assert.That(voice.TryPrepare(graph, 48_000, 2, 1UL, long.MaxValue, out string error), Is.True, error);
            Assert.That(voice.StartLive(), Is.True);
            Assert.That(voice.TrySetParameter(new("osc", "gain"), 0f), Is.True);
            Assert.That(voice.TrySetParameter(new("osc", "hit"), 1f), Is.True);
            source.DuringGain = () =>
            {
                source.DuringGain = null;
                voice.OnAudioConfigurationChanged(deviceChanged: true);
                throw new InvalidOperationException("Interrupted");
            };

            Assert.Throws<InvalidOperationException>(() => voice.Pump());
            Assert.That(source.Hits, Is.Zero);
            Assert.That(voice.IsPlaying, Is.False);
            float[] block = new float[8];
            voice.ProcessBuffer(block, 2);
            Assert.That(block, Is.All.Zero);
            Assert.That(voice.TrySetParameter(new("osc", "gain"), 0.5f), Is.True);
            voice.Pump();
            Assert.That(voice.IsPlaying, Is.True);
            Assert.That(source.Hits, Is.EqualTo(1));
            Assert.That(source.GainAtHit, Is.EqualTo(0.5f));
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
            Assert.That(voice.TryBindParameter(new("osc", "gain"), out _), Is.True);
            Assert.That(voice.TryBindParameter(new("osc", "hit"), out int hit), Is.True);
            Assert.That(voice.StartLive(), Is.True);
            bool? posted = null;
            source.DuringRead = () =>
            {
                posted = voice.TrySetBoundParameter(hit, 1f);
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

        [TestCase(true, false, "start")]
        [TestCase(false, false, "start")]
        [TestCase(true, true, "start")]
        [TestCase(false, true, "start")]
        [TestCase(true, true, "prepare")]
        [TestCase(false, true, "prepare")]
        [TestCase(true, true, "schedule")]
        [TestCase(false, true, "bind")]
        [TestCase(true, false, "pump")]
        [TestCase(true, true, "connect")]
        public void RetryAnInterruptedDeviceChange(bool playing, bool withInput, string operation)
        {
            using MadeObjects made = new();
            DspLiveVoice voice = CreateVoice(made);
            DspGraph graph = new();
            CallbackSource source = new();
            Assert.That(graph.TryAddSource(source, "osc", out int osc), Is.True);
            AudioLayout layout = new();
            layout.Refresh();
            int rate = layout.SampleRate == 32_000 ? 44_100 : 32_000;
            int input = -1;
            if (withInput)
            {
                Assert.That(graph.TryAddNode(new DspChain(), "in", out input), Is.True);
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
            float expected = 0.5f;
            if (string.Equals(operation, "connect", StringComparison.Ordinal))
            {
                Assert.That(graph.TryAddEdge(osc, input), Is.True);
                expected = 1f;
            }
            else if (string.Equals(operation, "schedule", StringComparison.Ordinal))
            {
                Assert.That(voice.TryScheduleParameter(0L, new("osc", "gain"), 0.25f), Is.True);
                expected = 0.125f;
            }
            else if (string.Equals(operation, "bind", StringComparison.Ordinal))
            {
                Assert.That(voice.TryBindParameter(new("osc", "gain"), out _), Is.True);
            }
            else if (string.Equals(operation, "pump", StringComparison.Ordinal))
            {
                Assert.That(voice.Pump(), Is.GreaterThan(0));
            }
            else if (string.Equals(operation, "prepare", StringComparison.Ordinal))
            {
                Assert.That(voice.TryPrepare(graph, layout.SampleRate, Math.Min(2, layout.Channels), 7UL, long.MaxValue, out error), Is.True, error);
                Assert.That(voice.TrySetVolume(0.5f), Is.True);
            }

            Assert.That(voice.IsPlaying, Is.False);
            Assert.That(voice.StartLive(), Is.True);
            float[] audio = new float[8];
            voice.ProcessBuffer(audio, voice.Channels);
            Assert.That(audio, Is.All.EqualTo(expected));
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
            DspGraphAsset graph = made.Track(DspGraphAsset.Create(new DspGraphOptions { Nodes = new[] { DspGraphNode.ForSource("osc", asset) }, OutputNode = "osc" }));
            Assert.That(voice.TryPrepare(graph, 1UL), Is.True);
            Assert.That(voice.TrySetParameter(new("osc", "gain"), 0.5f), Is.True);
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
            DspGraphAsset graph = made.Track(DspGraphAsset.Create(new DspGraphOptions { Nodes = new[] { DspGraphNode.ForSource("osc", asset) }, OutputNode = "osc" }));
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
            Assert.That(voice.TryBindParameter(new("osc", "gain"), out int slot), Is.True);
            Assert.That(voice.TrySetBoundParameter(slot, 0.25f), Is.True);
            DspPolyBlepOscillatorAsset osc = made.Track(DspPolyBlepOscillatorAsset.Create(new DspPolyBlepOscillatorOptions { FrequencyHz = 220f, Gain = 0.125f }));
            DspGraphAsset asset = made.Track(DspGraphAsset.Create(new DspGraphOptions { Nodes = new[] { DspGraphNode.ForSource("osc", osc) }, OutputNode = "osc" }));
            Assert.That(voice.TryPrepare(asset, 2UL, -1L), Is.False);
            voice.OnAudioConfigurationChanged(deviceChanged: true);
            Assert.That(voice.IsPrepared, Is.True);
            Assert.That(voice.GraphAsset == null, Is.True);
            Assert.That(voice.TrySetBoundParameter(slot, 0.5f), Is.True);
            Assert.That(voice.TryPrepare(asset, 2UL), Is.True);
            Assert.That(voice.TrySetBoundParameter(slot, 0.75f), Is.False);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ANewTriggerCannotInheritAnUnknownKey(bool duringLookup)
        {
            using MadeObjects made = new();
            DspLiveVoice voice = CreateVoice(made);
            AudioLayout layout = new();
            layout.Refresh();
            CallbackSource source = new();
            DspGraph graph = new();
            Assert.That(graph.TryAddSource(source, "osc", out _), Is.True);
            int original = layout.SampleRate == 32_000 ? 44_100 : 32_000;
            Assert.That(voice.TryPrepare(graph, original, 2, 1UL, long.MaxValue, out string error), Is.True, error);
            if (duringLookup)
            {
                Assert.That(voice.TryBindParameter(new("osc", "gain"), out _), Is.True);
                Assert.That(voice.StartLive(), Is.True);
                source.DuringRead = () =>
                {
                    source.DuringRead = null;
                    bool posted = false;
                    Thread worker = new(() => posted = voice.TrySetParameter(new("osc", "accent"), 1f));
                    worker.Start();
                    Assert.That(worker.Join(TimeSpan.FromSeconds(5)), Is.True);
                    Assert.That(posted, Is.True);
                };
            }
            else
            {
                Assert.That(voice.TrySetParameter(new("osc", "accent"), 1f), Is.True);
            }

            source.DuringSetup = source.AddAccent;
            voice.OnAudioConfigurationChanged(deviceChanged: true);
            Assert.That(source.DuringRead == null, Is.True);
            Assert.That(voice.StartLive(), Is.True);
            Assert.That(source.Hits, Is.Zero);
            Assert.That(voice.TrySetParameter(new("osc", "accent"), 1f), Is.True);
            _ = voice.Pump();
            Assert.That(source.Hits, Is.EqualTo(1));
            voice.StopLive();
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
            source.DuringSetup = () =>
            {
                voice.OnAudioConfigurationChanged(deviceChanged: true);
                throw new InvalidOperationException("Interrupted preparation");
            };
            Assert.Throws<InvalidOperationException>(() => voice.TryPrepare(graph, original, 2, 1UL, long.MaxValue, out _));
            source.DuringSetup = null;
            Assert.That(voice.StartLive(), Is.True);
            Assert.That(voice.SampleRate, Is.EqualTo(layout.SampleRate));
            Assert.That(voice.TryBindParameter(new("osc", "hit"), out int slot), Is.True);
            Assert.That(voice.TrySetBoundParameter(slot, 1f), Is.True);
            Assert.That(voice.StartLive(), Is.True);
            voice.OnAudioConfigurationChanged(deviceChanged: true);
            Assert.That(source.Hits, Is.EqualTo(1));
            Assert.That(voice.TrySetBoundParameter(slot, 1f), Is.True);
            voice.OnAudioConfigurationChanged(deviceChanged: true);
            Assert.That(source.Hits, Is.EqualTo(2));
            voice.StopLive();
        }

        [TestCase(Reload.Direct, false)]
        [TestCase(Reload.NotPlaying, false)]
        [TestCase(Reload.Throw, false)]
        [TestCase(Reload.Refuse, false)]
        [TestCase(Reload.BeforeCapture, false)]
        [TestCase(Reload.BeforeRestore, false)]
        [TestCase(Reload.BeforeCapture, true)]
        [TestCase(Reload.BeforeRestore, true)]
        public void ADeviceChangeKeepsTheMuteAndFiresTheHitOnce(Reload scenario, bool hideDescriptor)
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
            Assert.That(voice.TryBindParameter(new("osc", "hit"), out int hit), Is.True);
            Assert.That(voice.TryBindParameter(new("osc", "gain"), out int gain), Is.True);
            bool playing = scenario != Reload.NotPlaying;
            bool recover = scenario is Reload.Refuse or Reload.BeforeCapture or Reload.BeforeRestore;
            if (recover)
            {
                Assert.That(voice.TrySetBoundParameter(gain, 0f), Is.True);
            }

            if (playing)
            {
                Assert.That(voice.StartLive(), Is.True);
            }

            Assert.That(voice.TrySetBoundParameter(hit, 1f), Is.True);
            if (recover)
            {
                source.RefuseMute = scenario == Reload.Refuse;
                source.HideDescriptor = hideDescriptor;
                source.Hidden = scenario == Reload.BeforeCapture;
                source.DuringSetup = () => source.Hidden = scenario == Reload.BeforeRestore;
                voice.OnAudioConfigurationChanged(deviceChanged: true);
                Assert.That(voice.IsPrepared, Is.False);
                Assert.That(voice.IsPlaying, Is.False);
                Assert.That(source.Hits, Is.Zero);
                source.RefuseMute = source.Hidden = false;
                source.DuringSetup = null;
            }
            else if (scenario == Reload.Direct)
            {
                Assert.That(source.TrySetParameter("gain", 0f), Is.True);
            }
            else
            {
                Assert.That(voice.TrySetBoundParameter(gain, 0f), Is.True);
                if (scenario == Reload.Throw)
                {
                    source.RejectMute = true;
                    Assert.Throws<InvalidOperationException>(() => voice.OnAudioConfigurationChanged(deviceChanged: true));
                    Assert.That(source.Hits, Is.Zero);
                    source.RejectMute = false;
                }
            }

            voice.OnAudioConfigurationChanged(deviceChanged: true);
            Assert.That(voice.IsPlaying, Is.EqualTo(playing));
            if (!playing)
            {
                Assert.That(source.Hits, Is.Zero);
                Assert.That(voice.StartLive(), Is.True);
            }
            Assert.That(source.Hits, Is.EqualTo(1));
            Assert.That(source.GainAtHit, Is.Zero);
            float[] block = new float[128 * voice.Channels];
            voice.ProcessBuffer(block, voice.Channels);
            Assert.That(AudioMeasure.MeasureLevel(block, voice.Channels).Peak, Is.EqualTo(0f));
            Assert.That(voice.UnderrunCount, Is.Zero);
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
            Assert.That(voice.TryBindParameter(new("osc", "trigger"), out int hit), Is.True);
            Assert.That(voice.TrySetParameter(new("osc", "gain"), 0.25f), Is.True);
            Assert.That(voice.StartLive(), Is.True);
            source.DuringGain = () =>
            {
                Assert.That(voice.TrySetBoundParameter(hit, 1f), Is.True);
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
                Assert.That(voice.TrySetParameter(new("osc", "gain"), 0.5f), Is.True);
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
            Assert.That(voice.TrySetBoundParameter(hit, 1f), Is.True);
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
            Assert.That(voice.TrySetParameter(new("osc", "gain"), 0.25f), Is.True);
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
        [TestCase("invalid")]
        public void AStopFromASocketReadRewindsBeforeTheNextVoiceUpdate(string operation)
        {
            using MadeObjects made = new();
            DspLiveVoice voice = CreateVoice(made);
            CallbackSource source = new();
            DspGraph graph = new();
            Assert.That(graph.TryAddSource(source, "osc", out int node), Is.True);
            Assert.That(voice.TryPrepare(graph, 48_000, 1, 1UL, 32L, out _), Is.True);
            Assert.That(voice.TrySetParameter(new("osc", "gain"), 0.25f), Is.True);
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
                if (string.Equals(operation, "invalid", StringComparison.Ordinal))
                {
                    voice.OnAudioConfigurationChanged(deviceChanged: true);
                }
                Assert.That(voice.TrySetParameter(new("osc", "trigger"), 1f), Is.False);
            };

            float expected = 0.5f;
            switch (operation)
            {
                case "schedule":
                    Assert.That(voice.TryScheduleParameter(0, new("osc", "gain"), expected), Is.True);
                    break;
                case "invalid":
                    Assert.That(voice.TryPrepare(graph, 0, 3, 1UL, 32L, out string refusal), Is.False);
                    Assert.That(refusal, Is.Not.Empty);
                    expected = 1f;
                    break;
                case "post":
                    Assert.That(voice.TrySetParameter(new("osc", "gain"), expected), Is.True);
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
            AudioLayout layout = new();
            layout.Refresh();
            int originalRate = layout.SampleRate == 48_000 ? 44_100 : 48_000;
            Assert.That(voice.TryPrepare(graph, originalRate, 2, 7UL, frames, out string error), Is.True, error);
            Assert.That(voice.TryBindParameter(new("osc", "trigger"), out int hit), Is.True);
            Assert.That(voice.TrySetParameter(new("osc", "gain"), 0.25f), Is.True);
            Assert.That(voice.StartLive(), Is.True);
            if (throws)
            {
                source.DuringGain = () =>
                {
                    voice.OnAudioConfigurationChanged(deviceChanged: true);
                    throw new InvalidOperationException("Restoring gain failed.");
                };
                Assert.Throws<InvalidOperationException>(voice.StopLive);
                voice.Update();
                source.DuringGain = () =>
                {
                    Assert.That(voice.TrySetBoundParameter(hit, 1f), Is.False);
                    throw new InvalidOperationException("Still restoring.");
                };
                Assert.Throws<InvalidOperationException>(() => voice.TryPrepare(graph, originalRate, 2, 7UL, frames, out _));
                Assert.Throws<InvalidOperationException>(() => voice.StartLive());
            }
            else
            {
                source.RefuseReset = true;
                voice.StopLive();
                Assert.That(voice.TrySetBoundParameter(hit, 1f), Is.True);
                Assert.That(voice.TryPrepare((DspGraphAsset)null, 1UL, frames, out string reason), Is.False);
                Assert.That(reason, Does.Contain("reset").IgnoreCase);
                Assert.That(voice.TryPrepare(graph, originalRate, 2, 7UL, frames, out _), Is.False);
                voice.OnAudioConfigurationChanged(true);
                Assert.That(voice.StartLive(), Is.False);
                source.RefuseReset = false;
                source.DuringGain = () => Assert.Fail("A stopped voice retried the refused reset without a request.");
                voice.Update();
                source.DuringGain = null;
            }

            Assert.That(voice.IsPlaying, Is.False);
            Assert.That(voice.BufferedSeconds, Is.Zero);
            if (throws)
            {
                Assert.That(voice.TrySetBoundParameter(hit, 1f), Is.True);
            }

            source.DuringGain = () => Assert.That(voice.TrySetParameter(new("osc", "trigger"), 0f), Is.False);
            if (!throws)
            {
                Assert.That(voice.TryScheduleParameter(0, new("osc", "trigger"), 1f), Is.True);
            }

            Assert.That(voice.StartLive(), Is.True);
            source.DuringGain = null;
            layout.Refresh();
            Assert.That(voice.SampleRate, Is.EqualTo(layout.SampleRate));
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
            Assert.That(voice.TryBindParameter(new("osc", "gain"), out _), Is.True);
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
                Assert.That(voice.TryScheduleParameter(0, new("osc", "gain"), 0.5f), Is.True);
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
        public void VoiceReportsTheFirstUnrenderedFrameOnItsTimeline()
        {
            using MadeObjects made = new();
            DspLiveVoice voice = CreateVoice(made);
            CallbackSource source = new();
            DspGraph graph = new();
            Assert.That(graph.TryAddSource(source, "note", out _), Is.True);
            Assert.That(voice.NextSchedulableFrame, Is.Zero);
            Assert.That(voice.TryPrepare(graph, 48_000, 1, 7UL, long.MaxValue, out string error), Is.True, error);
            Assert.That(voice.StartLive(), Is.True);

            long frame = voice.NextSchedulableFrame;
            Assert.That(frame, Is.Positive);
            Assert.That(voice.TryScheduleParameter(frame - 1, new("note", "trigger"), 1f), Is.False);
            Assert.That(voice.TryScheduleParameter(frame, new("note", "trigger"), 1f), Is.True);
            voice.StopLive();
            Assert.That(voice.NextSchedulableFrame, Is.Zero);
        }

        [Test]
        public void LiveVoiceReloadsOnAudioConfigurationChangedAndHandlesDisableEnable()
        {
            using MadeObjects made = new();

            DspPolyBlepOscillatorAsset oscAsset = made.Track(DspPolyBlepOscillatorAsset.Create(new DspPolyBlepOscillatorOptions { FrequencyHz = 220f, Gain = 0.4f }));
            DspGraphNode[] nodes = { DspGraphNode.ForSource("osc", oscAsset), new("out", null) };
            DspGraphEdge[] edges = { new("osc", "out") };
            DspGraphAsset graphAsset = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = nodes,
                        Edges = edges,
                        OutputNode = "out",
                    }
                )
            );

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
            Assert.That(voice.TryScheduleParameter(0, new("note", "gain"), 0.25f), Is.True);
            Assert.That(voice.TryScheduleParameter(delay, new("note", "trigger"), 1f), Is.True);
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

        [TestCase(false)]
        [TestCase(true)]
        public void ARejectedDirectGraphKeepsADeviceChangeFromThePriorRewind(bool throwInSetup)
        {
            using MadeObjects made = new();
            DspLiveVoice voice = CreateVoice(made);
            CallbackSource source = new();
            DspGraph graph = new();
            AudioLayout device = new();
            device.Refresh();
            int originalRate = device.SampleRate == 48_000 ? 44_100 : 48_000;
            Assert.That(graph.TryAddSource(source, "osc", out _), Is.True);
            Assert.That(voice.TryPrepare(graph, originalRate, 1, 7UL, long.MaxValue, out string error), Is.True, error);
            Assert.That(voice.TryBindParameter(new("osc", "gain"), out _), Is.True);
            Assert.That(voice.TryScheduleParameter(0, new("osc", "gain"), 0.5f), Is.True);
            Assert.That(0 < voice.Pump(), Is.True);
            source.RefuseReset = true;
            voice.StopLive();
            source.RefuseReset = false;
            int notifications = 0;
            source.DuringGain = () =>
            {
                ++notifications;
                source.DuringGain = null;
                voice.OnAudioConfigurationChanged(true);
            };

            DspGraph bad = new();
            if (throwInSetup)
            {
                CallbackSource failing = new() { DuringSetup = () => throw new InvalidOperationException("Setup failed.") };
                Assert.That(bad.TryAddSource(failing, "bad", out _), Is.True);
                Assert.Throws<InvalidOperationException>(() => voice.TryPrepare(bad, originalRate, 1, 7UL, long.MaxValue, out _));
            }
            else
            {
                Assert.That(bad.TryAddNode(new DspChain(), "out", out _), Is.True);
                Assert.That(voice.TryPrepare(bad, originalRate, 1, 7UL, long.MaxValue, out _), Is.False);
            }

            Assert.That(notifications, Is.EqualTo(1));
            Assert.That(voice.IsPrepared, Is.True);
            Assert.That(voice.StartLive(), Is.True);
            Assert.That(voice.SampleRate, Is.EqualTo(device.SampleRate));
            voice.StopLive();
        }

        [Test]
        public void AnOversizedReplacementRingPreservesThePreviousVoiceAndSlots()
        {
            using MadeObjects made = new();
            DspLiveVoice voice = CreateVoice(made);
            CallbackSource first = new();
            DspGraph original = new();
            Assert.That(original.TryAddSource(first, "osc", out _), Is.True);
            Assert.That(voice.TryPrepare(original, 48_000, 2, 7UL, long.MaxValue, out string error), Is.True, error);
            Assert.That(voice.TryBindParameter(new("osc", "gain"), out int slot), Is.True);

            DspGraph oversized = new();
            Assert.That(oversized.TryAddSource(new CallbackSource(), "next", out _), Is.True);
            // Default lead (60 ms) at 1,200,000 Hz exceeds MaximumCapacityFrames (65,536).
            Assert.That(voice.TryPrepare(oversized, 1_200_000, 2, 9UL, long.MaxValue, out string refusal), Is.False);
            Assert.That(refusal, Does.Contain("buffer"));
            Assert.That(voice.IsPrepared, Is.True);
            Assert.That(voice.SampleRate, Is.EqualTo(48_000));
            Assert.That(voice.TrySetBoundParameter(slot, 0.375f), Is.True);
            Assert.That(voice.StartLive(), Is.True);
            float[] block = new float[8];
            voice.ProcessBuffer(block, 2);
            Assert.That(block, Is.All.EqualTo(0.375f));
            voice.StopLive();
        }

        [Test]
        public void SchedulingReturnsFalseWhenAGetterTriggersADeviceReload()
        {
            using MadeObjects made = new();
            DspLiveVoice voice = CreateVoice(made);
            CallbackSource source = new();
            DspGraph graph = new();
            Assert.That(graph.TryAddSource(source, "osc", out _), Is.True);
            AudioLayout device = new();
            device.Refresh();
            int originalRate = device.SampleRate == 48_000 ? 44_100 : 48_000;
            Assert.That(voice.TryPrepare(graph, originalRate, 1, 7UL, long.MaxValue, out string error), Is.True, error);
            Assert.That(voice.StartLive(), Is.True);
            source.DuringRead = () =>
            {
                source.DuringRead = null;
                voice.OnAudioConfigurationChanged(true);
            };
            Assert.That(voice.TryScheduleParameter(0, new("osc", "gain"), 0.25f), Is.False);
            voice.StopLive();
        }

        [Test]
        public void DiscardingARefusedLevelLetsLaterTriggersFire()
        {
            using MadeObjects made = new();
            DspLiveVoice voice = CreateVoice(made);
            CallbackAsset sourceAsset = made.Track(ScriptableObject.CreateInstance<CallbackAsset>());
            bool asTrigger = false;
            CallbackSource current = null;
            sourceAsset.OnCreate = created =>
            {
                current = created;
                if (asTrigger)
                {
                    created.MakeGainWriteOnly();
                }
                else
                {
                    created.RefuseMute = true;
                }
            };
            DspGraphAsset graphAsset = made.Track(DspGraphAsset.Create(new DspGraphOptions { Nodes = new[] { DspGraphNode.ForSource("osc", sourceAsset) }, OutputNode = "osc" }));
            Assert.That(voice.TryPrepare(graphAsset, 7UL, long.MaxValue, out string error), Is.True, error);
            Assert.That(voice.TryBindParameter(new("osc", "gain"), out int slot), Is.True);
            Assert.That(voice.TrySetBoundParameter(slot, 0f), Is.True);
            Assert.That(voice.StartLive(), Is.True);

            asTrigger = true;
            voice.OnAudioConfigurationChanged(true);
            Assert.That(voice.TrySetBoundParameter(slot, 1f), Is.True);
            Assert.That(voice.TrySetParameter(new("osc", "hit"), 1f), Is.True);
            _ = voice.Pump();
            Assert.That(current.Hits, Is.EqualTo(2));
            voice.StopLive();
        }

        [Test]
        public void AMixedChainStopsBeforeItsTrailingTriggerOnDeviceChange()
        {
            using MadeObjects made = new();
            DspLiveVoice voice = CreateVoice(made);
            CallbackSource source = new();
            MixedEffect level = new(writeOnly: false);
            MixedEffect trigger = new(writeOnly: true);
            DspChain rack = new();
            rack.Add(level);
            rack.Add(trigger);
            DspGraph graph = new();
            Assert.That(graph.TryAddSource(source, "osc", out int src), Is.True);
            Assert.That(graph.TryAddNode(rack, "rack", out int dst), Is.True);
            Assert.That(graph.TryAddEdge(src, dst), Is.True);
            AudioLayout device = new();
            device.Refresh();
            int originalRate = device.SampleRate == 48_000 ? 44_100 : 48_000;
            Assert.That(voice.TryPrepare(graph, originalRate, 1, 7UL, long.MaxValue, out string error), Is.True, error);
            Assert.That(voice.StartLive(), Is.True);

            bool notified = false;
            level.OnWrite = () =>
            {
                if (!notified)
                {
                    notified = true;
                    voice.OnAudioConfigurationChanged(true);
                }
            };

            Assert.That(voice.TrySetParameter(new("rack", "gain"), 0.25f), Is.True);
            _ = voice.Pump();
            Assert.That(notified, Is.True);
            Assert.That(trigger.Hits, Is.EqualTo(1));
            Assert.That(trigger.PreparationsAtLastHit, Is.EqualTo(2));
            Assert.That(level.Gain, Is.EqualTo(0.25f));
            voice.StopLive();
        }

        [Test]
        public void AWorkerPostDuringAssetRebuildStillChecksItsOldRole()
        {
            using MadeObjects made = new();
            DspLiveVoice voice = CreateVoice(made);
            CallbackAsset sourceAsset = made.Track(ScriptableObject.CreateInstance<CallbackAsset>());
            bool rebuild = false;
            CallbackSource current = null;
            sourceAsset.OnCreate = created =>
            {
                current = created;
                if (rebuild)
                {
                    created.AddAccent();
                    System.Threading.Thread worker = new(() => _ = voice.TrySetParameter(new("osc", "accent"), 1f));
                    worker.Start();
                    worker.Join();
                }
            };
            DspGraphAsset graphAsset = made.Track(DspGraphAsset.Create(new DspGraphOptions { Nodes = new[] { DspGraphNode.ForSource("osc", sourceAsset) }, OutputNode = "osc" }));
            Assert.That(voice.TryPrepare(graphAsset, 7UL, long.MaxValue, out string error), Is.True, error);

            rebuild = true;
            voice.OnAudioConfigurationChanged(true);
            Assert.That(voice.StartLive(), Is.True);
            Assert.That(current.Hits, Is.Zero);
            voice.StopLive();
        }

        [Test]
        public void LiveVoiceUsesRegisteredPlatformSinkAndPumpsFromUpdateWithoutAllocating()
        {
            using MadeObjects made = new();
            List<FakePlatformSink> created = new();
            LiveAudioSinks.Register(
                (int sampleRate, int channels, double leadSeconds, out ILiveAudioSink sink) =>
                {
                    FakePlatformSink createdSink = new(sampleRate, channels, leadSeconds);
                    created.Add(createdSink);
                    sink = createdSink;
                    return true;
                }
            );
            try
            {
                DspPolyBlepOscillatorAsset oscAsset = made.Track(DspPolyBlepOscillatorAsset.Create(new DspPolyBlepOscillatorOptions { FrequencyHz = 220f, Gain = 0.05f }));
                DspGraphAsset graphAsset = made.Track(
                    DspGraphAsset.Create(
                        new DspGraphOptions
                        {
                            Nodes = new[] { DspGraphNode.ForSource("osc", oscAsset), new("out", null) },
                            Edges = new[] { new DspGraphEdge("osc", "out") },
                            OutputNode = "out",
                        }
                    )
                );

                GameObject go = made.Track(new GameObject("PlatformSinkLiveVoice"));
                AudioSource audioSource = go.AddComponent<AudioSource>();
                // A source without a clip can report that it does not play, also after Play.
                audioSource.clip = made.Track(AudioClip.Create("silence", 48_000, 1, 48_000, false));
                DspLiveVoice voice = go.AddComponent<DspLiveVoice>();

                Assert.That(voice.TryPrepare(graphAsset, 17UL, long.MaxValue, out string error), Is.True, error);
                Assert.That(created.Count, Is.EqualTo(1));
                FakePlatformSink sink = created[0];

                Assert.That(voice.Pump(), Is.EqualTo(0), "a platform sink plays at once, so a stopped voice pushes nothing");
                Assert.That(sink.PushCount, Is.EqualTo(0));
                Assert.That(voice.TryBindParameter(new("osc", "gain"), out int gainSlot), Is.True);
                Assert.That(voice.TrySetVolume(0.75f), Is.True);
                Assert.That(voice.TrySetPan(-0.25f), Is.True);
                Assert.That(sink.Volume, Is.EqualTo(0.75f).Within(1e-5f));
                Assert.That(sink.Pan, Is.EqualTo(-0.25f).Within(1e-5f));

                Assert.That(voice.StartLive(), Is.True);
                Assert.That(audioSource.isPlaying, Is.False, "platform sink playback must not start Unity's AudioSource");
                Assert.That(0 < sink.PushCount, Is.True);
                Assert.That(voice.BufferedSeconds, Is.GreaterThanOrEqualTo(voice.TargetLeadSeconds));

                // Audio-thread ProcessBuffer stays silent while the platform sink owns output.
                float[] callbackBlock = new float[256 * voice.Channels];
                int callbackLength = callbackBlock.Length;
                for (int i = 0; i < callbackLength; ++i)
                {
                    callbackBlock[i] = 1f;
                }

                voice.ProcessBuffer(callbackBlock, voice.Channels);
                Assert.That(AudioMeasure.MeasureLevel(callbackBlock, voice.Channels).Peak, Is.EqualTo(0f));

                // Advance platform playback and verify Update pumps and delivers a parameter change within two frames.
                sink.Advance(1.0d / 60.0d);
                voice.Update();
                float prePeak = sink.LastChunkPeak;
                Assert.That(prePeak, Is.LessThan(0.1f));

                Assert.That(voice.TrySetBoundParameter(gainSlot, 0.85f), Is.True);
                voice.Update();
                Assert.That(voice.FlushCount, Is.EqualTo(1));
                Assert.That(sink.LastFlushKeepSeconds, Is.LessThanOrEqualTo(DspLiveVoice.MaximumFlushKeepSeconds));
                Assert.That(sink.LastChunkPeak, Is.GreaterThan(0.5f));
                Assert.That(voice.UnderrunCount, Is.EqualTo(0));
                Assert.That(voice.PeakPumpMilliseconds, Is.GreaterThanOrEqualTo(0d));

                // Warmed updates and bound parameter writes allocate nothing.
                int step = 0;
                Action tick = () =>
                {
                    sink.Advance(1.0d / 60.0d);
                    if ((step & 7) == 0)
                    {
                        _ = voice.TrySetBoundParameter(gainSlot, 0.4f + ((step & 15) * 0.03f));
                    }

                    voice.Update();
                    ++step;
                };

                for (int warmup = 0; warmup < 32; ++warmup)
                {
                    tick();
                }

                AllocationCounter.AssertNoAllocations(tick, 64, "An update of a live voice on a platform sink");

                voice.OnDestroy();
                Assert.That(sink.Disposed, Is.True);
                Assert.That(voice.IsPrepared, Is.False);
            }
            finally
            {
                LiveAudioSinks.Register(null);
            }
        }

        [Test]
        public void LiveVoicePausesPumpingWhileHiddenAndRefillsCleanlyWhenVisible()
        {
            using MadeObjects made = new();
            FakePlatformSink sink = null;
            LiveAudioSinks.Register(
                (int sampleRate, int channels, double leadSeconds, out ILiveAudioSink created) =>
                {
                    sink = new FakePlatformSink(sampleRate, channels, leadSeconds);
                    created = sink;
                    return true;
                }
            );
            try
            {
                DspPolyBlepOscillatorAsset oscAsset = made.Track(
                    DspPolyBlepOscillatorAsset.Create(
                        new DspPolyBlepOscillatorOptions
                        {
                            Waveform = DspWaveform.Sine,
                            FrequencyHz = 220f,
                            Gain = 0.10f,
                        }
                    )
                );
                DspGraphAsset graphAsset = made.Track(
                    DspGraphAsset.Create(
                        new DspGraphOptions
                        {
                            Nodes = new[] { DspGraphNode.ForSource("osc", oscAsset), new("out", null) },
                            Edges = new[] { new DspGraphEdge("osc", "out") },
                            OutputNode = "out",
                        }
                    )
                );

                DspLiveVoice voice = CreateVoice(made);
                Assert.That(voice.TryPrepare(graphAsset, 23UL, long.MaxValue, out string error), Is.True, error);
                Assert.That(voice.StartLive(), Is.True);
                Assert.That(sink != null, Is.True);

                // A hidden tab stops the graph, and a parameter change waits.
                sink.Hide();
                int pushesAtHide = sink.PushCount;
                long frameAtHide = voice.NextSchedulableFrame;
                Assert.That(voice.TrySetParameter(new("osc", "gain"), 0.80f), Is.True);
                for (int frame = 0; frame < 10; ++frame)
                {
                    voice.Update();
                }

                Assert.That(voice.Pump(), Is.EqualTo(0));
                Assert.That(sink.PushCount, Is.EqualTo(pushesAtHide));
                Assert.That(voice.NextSchedulableFrame, Is.EqualTo(frameAtHide), "the graph waits for the tab");
                Assert.That(voice.UnderrunCount, Is.EqualTo(0));

                // The graph goes on with the change in a new queue.
                sink.Show();
                voice.Update();
                Assert.That(pushesAtHide < sink.PushCount, Is.True);
                Assert.That(voice.BufferedSeconds, Is.GreaterThanOrEqualTo(voice.TargetLeadSeconds));
                Assert.That(sink.LastChunkPeak, Is.GreaterThan(0.5f), "the change from the hidden time is in the new queue");
                Assert.That(voice.UnderrunCount, Is.EqualTo(0));

                // A later change joins this queue, and not the audio from before the hide.
                sink.Advance(1.0d / 60.0d);
                int flushes = voice.FlushCount;
                Assert.That(voice.TrySetParameter(new("osc", "gain"), 0.25f), Is.True);
                voice.Update();
                Assert.That(voice.FlushCount, Is.EqualTo(flushes + 1));
                Assert.That(sink.LargestStep(), Is.LessThan(0.05f));

                // Starting while hidden arms playback without pushing until visible.
                voice.StopLive();
                sink.Hide();
                int pushesBeforeHiddenStart = sink.PushCount;
                Assert.That(voice.StartLive(), Is.True);
                Assert.That(sink.PushCount, Is.EqualTo(pushesBeforeHiddenStart));
                sink.Show();
                voice.Update();
                Assert.That(pushesBeforeHiddenStart < sink.PushCount, Is.True);

                voice.OnDestroy();
            }
            finally
            {
                LiveAudioSinks.Register(null);
            }
        }

        [Test]
        public void LiveVoiceOnAPlatformSinkFollowsTheAudioListener()
        {
            using MadeObjects made = new();
            FakePlatformSink sink = null;
            float listenerVolume = AudioListener.volume;
            LiveAudioSinks.Register(
                (int sampleRate, int channels, double leadSeconds, out ILiveAudioSink created) =>
                {
                    sink = new FakePlatformSink(sampleRate, channels, leadSeconds);
                    created = sink;
                    return true;
                }
            );
            try
            {
                DspPolyBlepOscillatorAsset oscAsset = made.Track(DspPolyBlepOscillatorAsset.Create(new DspPolyBlepOscillatorOptions { FrequencyHz = 220f, Gain = 0.10f }));
                DspGraphAsset graphAsset = made.Track(DspGraphAsset.Create(new DspGraphOptions { Nodes = new[] { DspGraphNode.ForSource("osc", oscAsset) }, OutputNode = "osc" }));
                DspLiveVoice voice = CreateVoice(made);
                AudioSource source = voice.GetComponent<AudioSource>();
                AudioListener.volume = 0.5f;
                Assert.That(voice.TryPrepare(graphAsset, 29UL, long.MaxValue, out string error), Is.True, error);
                Assert.That(sink.Volume, Is.EqualTo(0.5f).Within(1e-5f), "prepare");
                Assert.That(voice.TrySetVolume(0.8f), Is.True);
                Assert.That(sink.Volume, Is.EqualTo(0.4f).Within(1e-5f), "set volume");

                AudioListener.volume = 0.25f;
                Assert.That(voice.StartLive(), Is.True);
                Assert.That(sink.VolumeAtFirstPush, Is.EqualTo(0.2f).Within(1e-5f), "start");

                AssertFollows(0.4f, "listener volume", () => AudioListener.volume = 0.5f);
                AssertFollows(0f, "pause", () => AudioListener.pause = true);
                AssertFollows(0.4f, "a source that ignores the pause", () => source.ignoreListenerPause = true);
                AssertFollows(0.8f, "a source that ignores the volume", () => source.ignoreListenerVolume = true);

                void AssertFollows(float expected, string label, Action change)
                {
                    change();
                    voice.Update();
                    Assert.That(sink.Volume, Is.EqualTo(expected).Within(1e-5f), label);
                }
            }
            finally
            {
                AudioListener.pause = false;
                AudioListener.volume = listenerVolume;
                LiveAudioSinks.Register(null);
            }
        }

        [Test]
        public void DestroyingAVoiceClosesThePlatformSinkWhenTheStopFails()
        {
            using MadeObjects made = new();
            FakePlatformSink sink = null;
            LiveAudioSinks.Register(
                (int sampleRate, int channels, double leadSeconds, out ILiveAudioSink created) =>
                {
                    sink = new FakePlatformSink(sampleRate, channels, leadSeconds);
                    created = sink;
                    return true;
                }
            );
            try
            {
                DspLiveVoice voice = CreateVoice(made);
                CallbackSource source = new();
                DspGraph graph = new();
                Assert.That(graph.TryAddSource(source, "osc", out _), Is.True);
                Assert.That(voice.TryPrepare(graph, 48_000, 2, 7UL, long.MaxValue, out string error), Is.True, error);
                Assert.That(voice.TrySetParameter(new("osc", "gain"), 0.25f), Is.True);
                Assert.That(voice.StartLive(), Is.True);
                source.DuringGain = () => throw new InvalidOperationException("Gain restore failed.");
                Assert.Throws<InvalidOperationException>(voice.OnDestroy);
                source.DuringGain = null;
                Assert.That(sink.Disposed, Is.True);
            }
            finally
            {
                LiveAudioSinks.Register(null);
            }
        }

        [Test]
        public void LiveVoicePreservesVolumePanAndDisposesPlatformSinkOnReloadAndFailure()
        {
            using MadeObjects made = new();
            List<FakePlatformSink> created = new();
            bool allowCreate = true;
            LiveAudioSinks.Register(
                (int sampleRate, int channels, double leadSeconds, out ILiveAudioSink sink) =>
                {
                    if (!allowCreate)
                    {
                        sink = null;
                        return false;
                    }

                    FakePlatformSink next = new(sampleRate, channels, leadSeconds);
                    created.Add(next);
                    sink = next;
                    return true;
                }
            );
            try
            {
                DspPolyBlepOscillatorAsset oscAsset = made.Track(DspPolyBlepOscillatorAsset.Create(new DspPolyBlepOscillatorOptions { FrequencyHz = 220f, Gain = 0.25f }));
                DspGraphAsset graphAsset = made.Track(
                    DspGraphAsset.Create(
                        new DspGraphOptions
                        {
                            Nodes = new[] { DspGraphNode.ForSource("osc", oscAsset), new("out", null) },
                            Edges = new[] { new DspGraphEdge("osc", "out") },
                            OutputNode = "out",
                        }
                    )
                );

                DspLiveVoice voice = CreateVoice(made);
                Assert.That(voice.TryPrepare(graphAsset, 31UL, long.MaxValue, out string error), Is.True, error);
                Assert.That(voice.TrySetVolume(0.4f), Is.True);
                Assert.That(voice.TrySetPan(0.6f), Is.True);
                Assert.That(voice.StartLive(), Is.True);

                // Device configuration change disposes the old platform sink and reapplies volume/pan on the new one.
                voice.OnAudioConfigurationChanged(deviceChanged: true);
                Assert.That(created.Count, Is.EqualTo(2));
                Assert.That(created[0].Disposed, Is.True);
                Assert.That(created[1].Disposed, Is.False);
                Assert.That(created[1].Volume, Is.EqualTo(0.4f).Within(1e-5f));
                Assert.That(created[1].Pan, Is.EqualTo(0.6f).Within(1e-5f));
                Assert.That(voice.IsPlaying, Is.True);

                // Factory refusal fails TryPrepare instead of silently falling back to the native ring sink.
                allowCreate = false;
                Assert.That(voice.TryPrepare(graphAsset, 32UL, long.MaxValue, out string failError), Is.False);
                Assert.That(failError, Does.Contain("platform live audio sink"));
                Assert.That(voice.IsPrepared, Is.False);
                Assert.That(created[1].Disposed, Is.True);
            }
            finally
            {
                LiveAudioSinks.Register(null);
            }
        }

        public enum Reload
        {
            [Obsolete("Choose a reload case.", true)]
            Unknown = 0,
            Direct = 1,
            NotPlaying = 2,
            Throw = 3,
            Refuse = 4,
            BeforeCapture = 5,
            BeforeRestore = 6,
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
            public int Hits { get; private set; }
            public bool RefuseReset { get; set; }
            public float GainAtHit { get; private set; }
            public bool RejectMute { get; set; }
            public bool RefuseMute { get; set; }
            public bool Hidden { get; set; }
            public bool HideDescriptor { get; set; }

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
                        _gain = RejectMute && value == 0f ? throw new InvalidOperationException("Mute failed") : value;
                    }
                );
                RegisterHit(isGate: false);
            }

            public void RegisterHit(bool isGate)
            {
                RegisterWriteOnlyParameter(new DspParameterDescriptor("hit", "Hit", 0f, 1f, 0f, isGate: isGate), _ =>
                {
                    ++Hits;
                    GainAtHit = _gain;
                });
            }

            public override bool TryGetParameter(string parameterKey, out float value)
            {
                return base.TryGetParameter(parameterKey, out value) && !Hidden;
            }

            public override bool TryGetParameterDescriptor(string parameterKey, out DspParameterDescriptor descriptor)
            {
                return base.TryGetParameterDescriptor(parameterKey, out descriptor) && !(HideDescriptor && Hidden);
            }

            public override bool TrySetParameter(string parameterKey, float value)
            {
                return !((RefuseReset || (RefuseMute && value == 0f)) && string.Equals(parameterKey, "gain", StringComparison.Ordinal))
                    && base.TrySetParameter(parameterKey, value);
            }

            public void AddAccent()
            {
                RegisterWriteOnlyParameter("accent", _ => ++Hits);
            }

            public void MakeGainWriteOnly()
            {
                RegisterWriteOnlyParameter("gain", _ => ++Hits);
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

        private sealed class HitEffect : DspEffect
        {
            public override string DisplayName => "Hit";
            public Action DuringSetup { get; set; }

            private readonly List<string> _heard;

            public HitEffect(List<string> heard)
            {
                _heard = heard;
                RegisterHit(isGate: true);
            }

            public void RegisterHit(bool isGate)
            {
                RegisterWriteOnlyParameter(new DspParameterDescriptor("hit", "Hit", 0f, 1f, 0f, isGate: isGate), _ => _heard.Add(isGate ? "gate" : "trigger"));
            }

            public override void Reset() { }

            public override void Process(float[] buffer, int offset, int count, int channels) { }

            protected override void PrepareCore(int sampleRate, int maxBlockSize, int channels)
            {
                DuringSetup?.Invoke();
            }
        }

        private sealed class MixedEffect : DspEffect
        {
            public override string DisplayName => "Mixed";
            public Action OnWrite { get; set; }
            public float Gain { get; private set; } = 1f;
            public int Hits { get; private set; }
            public int Preparations { get; private set; }
            public int PreparationsAtLastHit { get; private set; }

            public MixedEffect(bool writeOnly)
            {
                if (writeOnly)
                {
                    RegisterWriteOnlyParameter("gain", _ =>
                    {
                        ++Hits;
                        PreparationsAtLastHit = Preparations;
                    });
                }
                else
                {
                    RegisterParameter(
                        "gain",
                        () => Gain,
                        value =>
                        {
                            OnWrite?.Invoke();
                            Gain = value;
                        }
                    );
                }
            }

            public override void Process(float[] buffer, int offset, int count, int channels) { }

            protected override void PrepareCore(int sampleRate, int maxBlockSize, int channels)
            {
                ++Preparations;
            }
        }

        private sealed class FakePlatformSink : ILiveAudioSink, IPausableLiveAudioSink, IDisposable
        {
            public bool IsOpen => !Disposed;
            public int SampleRate { get; }
            public int Channels { get; }
            public double BufferedSeconds => IsOpen ? Math.Max(0d, (_queue.Count / (double)SampleRate) - _playedSeconds) : -1d;
            public int UnderrunCount { get; private set; }
            public bool IsPaused { get; private set; }
            public bool Disposed { get; private set; }
            public float Volume { get; private set; } = 1f;
            public float VolumeAtFirstPush { get; private set; } = -1f;
            public float Pan { get; private set; }
            public int PushCount { get; private set; }
            public double LastFlushKeepSeconds { get; private set; }
            public float LastChunkPeak { get; private set; }

            // The left channel from the start of this queue. The capacity keeps an allocation check clean.
            private readonly List<float> _queue = new(1 << 18);
            private double _playedSeconds;
            private long _firstFrame;

            public FakePlatformSink(int sampleRate, int channels, double leadSeconds)
            {
                SampleRate = sampleRate;
                Channels = channels;
                _ = leadSeconds;
            }

            public bool TryPush(float[] interleavedBuffer, int frameCount, out double bufferedSeconds)
            {
                if (!IsOpen || IsPaused || interleavedBuffer == null || frameCount <= 0)
                {
                    bufferedSeconds = -1d;
                    return false;
                }

                float peak = 0f;
                for (int frame = 0; frame < frameCount; ++frame)
                {
                    float sample = interleavedBuffer[frame * Channels];
                    _queue.Add(sample);
                    peak = Math.Max(peak, Math.Abs(sample));
                }

                LastChunkPeak = peak;
                VolumeAtFirstPush = PushCount == 0 ? Volume : VolumeAtFirstPush;
                ++PushCount;
                bufferedSeconds = BufferedSeconds;
                return true;
            }

            public bool TrySetVolume(float volume)
            {
                if (!IsOpen)
                {
                    return false;
                }

                Volume = volume;
                return true;
            }

            public bool TrySetPan(float pan)
            {
                if (!IsOpen)
                {
                    return false;
                }

                Pan = pan;
                return true;
            }

            public bool TryFlushAfter(double keepSeconds, out long keptEndFrame)
            {
                if (!IsOpen)
                {
                    keptEndFrame = 0L;
                    return false;
                }

                LastFlushKeepSeconds = keepSeconds;
                int kept = Math.Min(_queue.Count, AudioMath.CeilingToInt((_playedSeconds + keepSeconds) * SampleRate, 0, int.MaxValue));
                _queue.RemoveRange(kept, _queue.Count - kept);
                keptEndFrame = _firstFrame + kept;
                return true;
            }

            public void Stop()
            {
                DropQueue();
                _firstFrame = 0L;
            }

            public float LargestStep()
            {
                float largest = 0f;
                int count = _queue.Count;
                for (int index = 1; index < count; ++index)
                {
                    largest = Math.Max(largest, Math.Abs(_queue[index] - _queue[index - 1]));
                }

                return largest;
            }

            public void Hide()
            {
                IsPaused = true;
                DropQueue();
            }

            public void Show()
            {
                IsPaused = false;
            }

            public void Advance(double seconds)
            {
                _playedSeconds += seconds;
                if (_queue.Count < _playedSeconds * SampleRate)
                {
                    ++UnderrunCount;
                }
            }

            public void Dispose()
            {
                Disposed = true;
                Stop();
            }

            private void DropQueue()
            {
                _firstFrame += _queue.Count;
                _queue.Clear();
                _playedSeconds = 0d;
            }
        }
    }
}
