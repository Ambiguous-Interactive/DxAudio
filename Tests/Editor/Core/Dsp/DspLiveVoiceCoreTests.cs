namespace WallstopStudios.DxAudio.Tests
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using NUnit.Framework;
    using AllocationCounter = WallstopStudios.DxAudio.Tests.Editor.AllocationCounter;

    public sealed class DspLiveVoiceCoreTests
    {
        public static IEnumerable<TestCaseData> CallbackBlockSizes()
        {
            yield return new TestCaseData(128).SetName("Callback128FramesMatchesOfflineBitForBit");
            yield return new TestCaseData(256).SetName("Callback256FramesMatchesOfflineBitForBit");
            yield return new TestCaseData(512).SetName("Callback512FramesMatchesOfflineBitForBit");
            yield return new TestCaseData(1024).SetName("Callback1024FramesMatchesOfflineBitForBit");
        }

#if !UNITY_5_3_OR_NEWER
        // Unity's conservative collector can keep old stack references alive.
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static WeakReference DropUnpreparedEffect(DspGraph graph, bool failRead)
        {
            HitEffect level = new();
            DspChain chain = new();
            chain.Add(level);
            Assert.That(graph.TryAddNode(chain, out int rack), Is.True);
            Assert.That(graph.TryAddSource(new DspLfo(), out int lfo), Is.True);
            Assert.That(graph.TryAddModulationEdge(lfo, rack, "gain", 0f, 0.25f), Is.True);
            if (failRead)
            {
                level.OnRead = () => throw new InvalidOperationException();
                Assert.Throws<InvalidOperationException>(() => graph.TryPrepare(48_000, 256, 1, rack, rack));
            }
            else
            {
                Assert.That(graph.TryPrepare(48_000, int.MaxValue, 1, rack, rack), Is.False);
            }

            chain.Clear();
            return new WeakReference(level);
        }
#endif

        private static DspGraph BuildOscFilterGraph()
        {
            DspGraph graph = new();
            DspPolyBlepOscillator osc = new();
            osc.Waveform = DspWaveform.Saw;
            osc.FrequencyHz = 180f;
            osc.Gain = 0.4f;

            DspFilter filter = new();
            filter.Mode = DspFilterMode.LowPass;
            filter.FrequencyHz = 1_800f;
            filter.Quality = 1.1f;

            DspChain chain = new();
            chain.Add(filter);

            Assert.That(graph.TryAddSource(osc, "osc", out int oscNode), Is.True);
            Assert.That(graph.TryAddNode(chain, "filter", out int filterNode), Is.True);
            Assert.That(graph.TryAddEdge(oscNode, filterNode), Is.True);
            Assert.That(graph.TryPrepare(48_000, 512, 2, -1, filterNode, out string error), Is.True, error);
            return graph;
        }

        private static DspLiveGraphProducer PrepareHit(out HitSource source, DspChain chain = null)
        {
            DspGraph graph = new();
            source = new HitSource();
            Assert.That(graph.TryAddSource(source, "note", out int note), Is.True);
            if (chain != null)
            {
                Assert.That(graph.TryAddNode(chain, "rack", out int rack), Is.True);
                Assert.That(graph.TryAddEdge(note, rack), Is.True);
            }

            DspLiveGraphProducer producer = new();
            Assert.That(producer.TryPrepare(graph, 48_000, 256, 1, 7UL), Is.True);
            return producer;
        }

        private static float[] RenderLiveNoise(int sampleRate, int channels, int totalFrames, ulong seed)
        {
            DspGraph graph = new();
            DspNoise noise = new();
            noise.Color = DspNoiseColor.Pink;
            noise.Gain = 0.5f;
            Assert.That(graph.TryAddSource(noise, "noise", out int node), Is.True);
            Assert.That(graph.TryPrepare(sampleRate, 256, channels, -1, node, out string error), Is.True, error);

            DspLiveGraphProducer producer = new();
            Assert.That(producer.TryPrepare(graph, sampleRate, 256, channels, seed, totalFrames, out string prodError), Is.True, prodError);

            NativeLiveAudioRingSink sink = new();
            Assert.That(sink.TryOpen(sampleRate, channels), Is.True);

            LiveAudioPump pump = new();
            Assert.That(pump.TryPrepare(sampleRate, channels, 256, 0.080d), Is.True);

            float[] output = new float[totalFrames * channels];
            float[] block = new float[256 * channels];
            int cursor = 0;
            while (cursor < totalFrames)
            {
                _ = pump.Pump(producer, sink, () => 0d);
                int want = Math.Min(256, totalFrames - cursor);
                _ = sink.ReadBlock(block, want, channels);
                Array.Copy(block, 0, output, cursor * channels, want * channels);
                cursor += want;
            }

            return output;
        }

        [TestCaseSource(nameof(CallbackBlockSizes))]
        public void BakeEqualsLiveBitIdenticalAcrossCallbackBlockSizes(int callbackFrames)
        {
            const int sampleRate = 48_000;
            const int channels = 2;
            const int totalFrames = 9_600;
            const ulong seed = 0x51A2_BEEF_9901UL;

            DspGraph offlineGraph = BuildOscFilterGraph();
            DspRenderer offline = new();
            Assert.That(offline.TryPrepare(offlineGraph, sampleRate, 256, channels, seed, totalFrames, out string offlineError), Is.True, offlineError);
            float[] baked = new float[totalFrames * channels];
            int bakedFrames = offline.Render(totalFrames, baked, 0);
            Assert.That(bakedFrames, Is.EqualTo(totalFrames));

            DspGraph liveGraph = BuildOscFilterGraph();
            DspLiveGraphProducer producer = new();
            Assert.That(producer.TryPrepare(liveGraph, sampleRate, LiveAudioPump.DefaultChunkFrames, channels, seed, totalFrames, out string liveError), Is.True, liveError);

            NativeLiveAudioRingSink sink = new();
            Assert.That(sink.TryOpen(sampleRate, channels), Is.True);

            LiveAudioPump pump = new();
            Assert.That(pump.TryPrepare(sampleRate, channels, LiveAudioPump.DefaultChunkFrames, LiveAudioPump.DefaultTargetLeadSeconds), Is.True);

            float[] live = new float[totalFrames * channels];
            float[] callbackBuffer = new float[callbackFrames * channels];
            int consumedFrames = 0;

            while (consumedFrames < totalFrames)
            {
                _ = pump.Pump(producer, sink, () => 0d);
                int readFrames = Math.Min(callbackFrames, totalFrames - consumedFrames);
                int got = sink.ReadBlock(callbackBuffer, readFrames, channels);
                Assert.That(got, Is.EqualTo(readFrames));
                Array.Copy(callbackBuffer, 0, live, consumedFrames * channels, readFrames * channels);
                consumedFrames += readFrames;
            }

            Assert.That(sink.UnderrunCount, Is.EqualTo(0));
            int sampleCount = baked.Length;
            for (int index = 0; index < sampleCount; ++index)
            {
                int bakedBits = BitConverter.SingleToInt32Bits(baked[index]);
                int liveBits = BitConverter.SingleToInt32Bits(live[index]);
                Assert.That(liveBits, Is.EqualTo(bakedBits), $"Mismatch at sample {index}: baked={baked[index]} live={live[index]}");
            }
        }

        [Test]
        public void SameSeedProducesIdenticalLiveOutputAndDifferentSeedsDiverge()
        {
            const int sampleRate = 48_000;
            const int channels = 1;
            const int totalFrames = 4_096;

            float[] first = RenderLiveNoise(sampleRate, channels, totalFrames, seed: 12345UL);
            float[] second = RenderLiveNoise(sampleRate, channels, totalFrames, seed: 12345UL);
            float[] different = RenderLiveNoise(sampleRate, channels, totalFrames, seed: 99999UL);

            int sampleCount = first.Length;
            for (int index = 0; index < sampleCount; ++index)
            {
                Assert.That(BitConverter.SingleToInt32Bits(second[index]), Is.EqualTo(BitConverter.SingleToInt32Bits(first[index])));
            }

            bool diverged = false;
            for (int index = 0; index < sampleCount; ++index)
            {
                if (BitConverter.SingleToInt32Bits(different[index]) != BitConverter.SingleToInt32Bits(first[index]))
                {
                    diverged = true;
                    break;
                }
            }

            Assert.That(diverged, Is.True);
        }

        [Test]
        public void LiveParameterChangeReachesOutputWithinTwoSixtyFpsFrames()
        {
            const int sampleRate = 48_000;
            const int channels = 1;
            const int blockFrames = 256;
            const double twoFramesSeconds = 2.0d / 60.0d;
            int twoFramesSamples = (int)Math.Floor(twoFramesSeconds * sampleRate);

            DspGraph graph = new();
            DspPolyBlepOscillator osc = new();
            osc.Waveform = DspWaveform.Saw;
            osc.FrequencyHz = 220f;
            osc.Gain = 0.05f;
            Assert.That(graph.TryAddSource(osc, "osc", out int oscNode), Is.True);
            Assert.That(graph.TryPrepare(sampleRate, LiveAudioPump.DefaultChunkFrames, channels, -1, oscNode, out string graphError), Is.True, graphError);

            DspLiveGraphProducer producer = new();
            Assert.That(producer.TryPrepare(graph, sampleRate, blockFrames, channels, 77UL, long.MaxValue, out string prodError), Is.True, prodError);

            DspLiveParameterChannel channel = new(16);
            Assert.That(channel.TryBind(new("osc", "gain"), out int gainSlot), Is.True);
            Assert.That(producer.WarmParameter(new("osc", "gain")), Is.True);

            NativeLiveAudioRingSink sink = new();
            Assert.That(sink.TryOpen(sampleRate, channels), Is.True);

            LiveAudioPump pump = new();
            Assert.That(
                pump.TryPrepare(
                    sampleRate,
                    channels,
                    chunkFrames: blockFrames,
                    targetLeadSeconds: 0.100d,
                    frameBudgetMilliseconds: 4.0d,
                    flushKeepSeconds: LiveAudioPump.DefaultFlushKeepSeconds
                ),
                Is.True
            );

            // Prime steady-state lead (~100 ms buffered ahead).
            _ = pump.Pump(producer, sink, () => 0d);
            float[] block = new float[blockFrames];
            _ = sink.ReadBlock(block, blockFrames, channels);
            Assert.That(AudioMeasure.MeasureLevel(block, channels).Peak, Is.LessThan(0.1f));

            // Push multiple rapid updates in one frame: latest-wins should apply 0.9f.
            Assert.That(channel.TryWriteBound(gainSlot, 0.2f), Is.True);
            Assert.That(channel.TryWriteBound(gainSlot, 0.5f), Is.True);
            Assert.That(channel.TryWriteBound(gainSlot, 0.9f), Is.True);
            Assert.That(channel.CoalescedCount, Is.EqualTo(2));

            int applied = producer.DrainParameters(channel);
            Assert.That(applied, Is.EqualTo(1));
            Assert.That(pump.TryNotifyParameterChanged(producer, sink, () => 0d), Is.True);

            // Measure exact sample offset until the new gain (> 0.5) appears in the audio callback.
            int firstChangedSample = -1;
            int scannedFrames = 0;
            while (scannedFrames < sampleRate / 4 && firstChangedSample < 0)
            {
                _ = pump.Pump(producer, sink, () => 0d);
                _ = sink.ReadBlock(block, blockFrames, channels);
                for (int i = 0; i < blockFrames; ++i)
                {
                    if (0.5f < Math.Abs(block[i]))
                    {
                        firstChangedSample = scannedFrames + i;
                        break;
                    }
                }

                scannedFrames += blockFrames;
            }

            Assert.That(firstChangedSample, Is.GreaterThanOrEqualTo(0), "Parameter change was never observed in live output.");
            Assert.That(
                firstChangedSample,
                Is.LessThanOrEqualTo(twoFramesSamples),
                $"Parameter latency {firstChangedSample} frames ({1000.0 * firstChangedSample / sampleRate:F2} ms) exceeded 2-frame budget ({twoFramesSamples} frames)."
            );
            Assert.That(sink.UnderrunCount, Is.EqualTo(0));
        }

        [Test]
        public void WarmedLiveAudioPathAllocatesZeroBytesAcrossPumpControlAndCallback()
        {
            const int sampleRate = 48_000;
            const int channels = 2;
            const int blockFrames = 256;

            DspGraph graph = BuildOscFilterGraph();
            DspLiveGraphProducer producer = new();
            Assert.That(producer.TryPrepare(graph, sampleRate, blockFrames, channels, 42UL, long.MaxValue, out string error), Is.True, error);

            DspLiveParameterChannel channel = new(16);
            Assert.That(channel.TryBind(new("filter", "0.frequencyHz"), out int cutoffSlot), Is.True);
            Assert.That(producer.WarmParameter(new("filter", "0.frequencyHz")), Is.True);

            NativeLiveAudioRingSink sink = new();
            Assert.That(sink.TryOpen(sampleRate, channels), Is.True);

            LiveAudioPump pump = new();
            Assert.That(pump.TryPrepare(sampleRate, channels, blockFrames, LiveAudioPump.DefaultTargetLeadSeconds), Is.True);

            float[] callbackBuffer = new float[blockFrames * channels];

            float cutoffHz = 0f;
            int drained = 0;
            int notified = 0;
            Action write = () => _ = channel.TryWriteBound(cutoffSlot, cutoffHz);
            Action drain = () => drained = producer.DrainParameters(channel);
            Action notify = () =>
            {
                if (0 < drained && pump.TryNotifyParameterChanged(producer, sink))
                {
                    ++notified;
                }
            };
            Action pumpBlock = () => _ = pump.Pump(producer, sink);
            Action read = () => _ = sink.ReadBlock(callbackBuffer, blockFrames, channels);
            long writeCount = 0L;
            long drainCount = 0L;
            long notifyCount = 0L;
            long pumpCount = 0L;
            long readCount = 0L;
            long compiled = 0L;

            long CountPhase(Action phase)
            {
                long counted = AllocationCounter.Count(phase, 1, out long compiledInPhase);
                compiled += compiledInPhase;
                return counted;
            }

            // One game-loop step and one audio callback. Each phase is counted alone, so a failure names the phase that allocated.
            void Step(int step, float cutoff)
            {
                if ((step & 7) == 0)
                {
                    cutoffHz = cutoff;
                    writeCount += CountPhase(write);
                    drainCount += CountPhase(drain);
                    notifyCount += CountPhase(notify);
                }
                else
                {
                    pumpCount += CountPhase(pumpBlock);
                }

                readCount += CountPhase(read);
            }

            // Warm every path, its delegate and the counter.
            for (int step = 0; step < 320; ++step)
            {
                Step(step, 1_000f + (step * 10f));
            }

            Assert.That(notified, Is.EqualTo(40), "every warm-up write reaches the producer and notifies the pump");
            notified = 0;
            writeCount = 0L;
            drainCount = 0L;
            notifyCount = 0L;
            pumpCount = 0L;
            readCount = 0L;
            compiled = 0L;
            // Warm-up wrote 1,000-4,120 Hz, so these 900-2,100 Hz writes are new values, as in a game, and a per-value allocation shows.
            for (int step = 0; step < 256; ++step)
            {
                Step(step, 900f + ((step & 31) * 50f));
            }

            long counted = writeCount + drainCount + notifyCount + pumpCount + readCount;
            Assert.That(notified, Is.EqualTo(32), "every measured write reaches the producer and notifies the pump");
            AllocationCounter.AssertNoAllocations(
                counted,
                compiled,
                $"256 live-audio steps ({AllocationCounter.Unit} by phase: write={writeCount}, drain={drainCount}, notify={notifyCount}, pump={pumpCount}, read={readCount})"
            );
            Assert.That(sink.UnderrunCount, Is.EqualTo(0));
        }

        [Test]
        public void ReloadKeepsTheKnobWhenAnotherSlotModulatesIt()
        {
            HitEffect level = new();
            DspChain rack = new();
            rack.Add(level);
            rack.Add(level);
            DspGraph graph = new();
            Assert.That(graph.TryAddNode(rack, "rack", out int node), Is.True);
            Assert.That(graph.TryAddSource(new DspLfo(), "lfo", out int lfo), Is.True);
            Assert.That(graph.TryAddModulationEdge(lfo, node, "gain", 0f, 0.5f, 1), Is.True);
            DspLiveGraphProducer producer = new();
            Assert.That(producer.TryPrepare(graph, node, node, 48_000, 256, 1, 7UL, long.MaxValue, out string error), Is.True, error);
            Assert.That(producer.TryApplyParameter(new("rack", "0.gain"), 0f), Is.True);
            producer.Render(new float[256], 256, 1, 0);
            Assert.That(producer.Renderer.TryCaptureParameterChanges(out List<(string path, int effect, string key, float value, bool isGate)> changes), Is.True);
            Assert.That(changes.Count, Is.EqualTo(1));
            Assert.That(changes[0], Is.EqualTo(("rack", 0, "gain", 0f, false)));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ReloadFollowsTheEffectThatAcceptedTheLevel(bool removed)
        {
            DspChain rack = new();
            HitEffect first = new();
            HitEffect second = new();
            rack.Add(first);
            rack.Add(second);
            DspLiveGraphProducer producer = PrepareHit(out _, rack);
            Assert.That(producer.TryApplyParameter(new("rack", "1.gain"), 0f), Is.True);
            Assert.That(rack.Remove(removed ? second : first), Is.True);
            Assert.That(producer.Renderer.TryCaptureParameterChanges(out List<(string path, int effect, string key, float value, bool isGate)> changes), Is.True);
            Assert.That(changes == null, Is.EqualTo(removed));
            if (!removed)
            {
                Assert.That(changes.Count, Is.EqualTo(1));
                Assert.That(changes[0], Is.EqualTo(("rack", 0, "gain", 0f, false)));
            }
        }

        [Test]
        public void LiveReloadKeepsAnAppliedMuteEvenWhenTheDefaultWasZero()
        {
            DspGraph graph = new();
            Assert.That(graph.TryAddSource(new DspPolyBlepOscillator { Gain = 0f }, "osc", out _), Is.True);
            DspLiveGraphProducer producer = new();
            Assert.That(producer.TryPrepare(graph, 48_000, 512, 2, 1UL), Is.True);
            Assert.That(producer.WarmParameter(new("osc", "frequencyHz")), Is.True);
            Assert.That(producer.TryScheduleParameter(0, new("osc", "gain"), 0f), Is.True);
            Assert.That(producer.TryScheduleParameter(1_024, new("osc", "gain"), 0.5f), Is.True);
            Assert.That(producer.Renderer.TryCaptureParameterChanges(out List<(string path, int effect, string key, float value, bool isGate)> changes), Is.True);
            Assert.That(changes == null, Is.True);
            producer.Render(new float[1024], 512, 2, 0);
            Assert.That(producer.Renderer.TryCaptureParameterChanges(out changes), Is.True);
            Assert.That(changes.Count, Is.EqualTo(1));
            Assert.That(changes[0], Is.EqualTo(("osc", -1, "gain", 0f, false)));
            producer.Reset();
            Assert.That(producer.Renderer.TryCaptureParameterChanges(out changes), Is.True);
            Assert.That(changes == null, Is.True);
        }

        [TestCase(8_000, 0.1d, 4_096, 8_192, TestName = "A 4096 frame chunk fits just below the lead at 8 kHz")]
        [TestCase(48_000, 0.1d, 512, 8_192, TestName = "Default playback at 48 kHz uses 8192 frames per segment")]
        [TestCase(176_400, 0.1d, 512, 32_768, TestName = "The default lead fits at 176.4 kHz")]
        [TestCase(192_000, 0.1d, 512, 32_768, TestName = "The default lead fits at 192 kHz")]
        [TestCase(130_050, 0.5d, 512, 65_536, TestName = "A final chunk ending exactly at the ring limit fits")]
        [TestCase(130_051, 0.5d, 512, 0, TestName = "One frame past the ring limit is refused")]
        public void LiveRingFitsAFullChunkJustBelowItsLead(int rate, double seconds, int chunk, int capacity)
        {
            NativeLiveAudioRingSink sink = new();
            Assert.That(sink.TryOpenVoice(rate, 2, seconds, chunk, preserveOutput: false), Is.EqualTo(0 < capacity));
            Assert.That(sink.CapacityFrames, Is.EqualTo(capacity));
            if (0 < capacity)
            {
                int lead = (int)Math.Ceiling(rate * seconds);
                float[] data = new float[Math.Max(lead, chunk) * 2];
                Assert.That(sink.TryPush(data, lead - 1, out double buffered), Is.True);
                Assert.That(buffered, Is.LessThan(seconds));
                Assert.That(sink.TryPush(data, chunk, out buffered), Is.True);
                Assert.That(buffered, Is.EqualTo((lead - 1 + chunk) / (double)rate));
            }

            Assert.That(sink.TryOpen(192_000, 2), Is.False, "The direct sink still requires its full half second.");
            Assert.That(sink.IsOpen, Is.False);
        }

        [Test]
        public void OnlyDeviceReloadsRetainMuteAndPan()
        {
            NativeLiveAudioRingSink sink = new();
            Assert.That(sink.TryOpen(48_000, 2), Is.True);
            Assert.That(sink.TrySetVolume(0f), Is.True);
            float[] input = { 1f, 1f };
            float[] output = new float[2];
            CheckFirstFrame(0f, 0f);
            Assert.That(sink.TrySetVolume(0.5f), Is.True);
            Assert.That(sink.TrySetPan(-1f), Is.True);
            CheckFirstFrame(0.5f, 0f);
            Assert.That(sink.TryOpen(48_000, 2), Is.True);
            Assert.That(sink.TryPush(input, 1, out _), Is.True);
            Assert.That(sink.ReadBlock(output, 1, 2), Is.EqualTo(1));
            Assert.That(output, Is.EqualTo(input));

            void CheckFirstFrame(float left, float right)
            {
                Assert.That(sink.TryOpenVoice(192_000, 2, 0.1d, 512, preserveOutput: true), Is.True);
                Assert.That(sink.TryPush(input, 1, out _), Is.True);
                Assert.That(sink.ReadBlock(output, 1, 2), Is.EqualTo(1));
                Assert.That(output[0], Is.EqualTo(left));
                Assert.That(output[1], Is.EqualTo(right));
            }
        }

        [TestCase(true, 0, TestName = "A hit bound first hears the queued mute")]
        [TestCase(false, 0, TestName = "A hit bound last hears the queued mute")]
        [TestCase(true, 1, TestName = "An update from a setter reaches the hit")]
        [TestCase(false, 32, TestName = "A setter cannot keep a drain running indefinitely")]
        public void AQueuedHitUsesTheLatestLevel(bool hitFirst, int followUps)
        {
            DspLiveGraphProducer producer = PrepareHit(out HitSource source);
            DspLiveParameterChannel channel = new(2);
            if (hitFirst)
            {
                Assert.That(channel.TryBind(new("note", "trigger"), out _), Is.True);
            }

            Assert.That(channel.TryBind(new("note", "gain"), out int slot), Is.True);
            Assert.That(channel.TryWriteBound(slot, followUps), Is.True);
            Assert.That(channel.TryWrite(new("note", "trigger"), 1f), Is.True);
            source.BeforeGain = gain =>
            {
                if (0f < gain)
                {
                    Assert.That(channel.TryWriteBound(slot, gain - 1f), Is.True);
                }
            };

            int applied = 0;
            for (int call = 0; call <= followUps && 0 < channel.PendingCount; ++call)
            {
                int before = source.Changes;
                applied += producer.DrainParameters(channel);
                Assert.That(source.Changes - before, Is.LessThanOrEqualTo(3));
            }

            Assert.That(applied, Is.EqualTo(followUps + 2));
            Assert.That(source.Hits, Is.EqualTo(1));
            Assert.That(channel.PendingCount, Is.Zero);
            float[] samples = new float[256];
            producer.Render(samples, samples.Length, 1, 0);
            Assert.That(samples, Is.All.Zero);
        }

        [TestCase(false, false, TestName = "A worker updating the level cannot starve an earlier hit")]
        [TestCase(true, false, TestName = "A new hit arriving during a setter waits for its level")]
        [TestCase(true, true, TestName = "A worker replacing a pending trigger cannot overtake its level")]
        public void AWorkerCanPostDuringADrain(bool newHit, bool replace)
        {
            DspLiveGraphProducer producer = PrepareHit(out HitSource source);
            DspLiveParameterChannel channel = new(3);
            if (replace)
            {
                Assert.That(channel.TryWrite(new("note", "trigger"), 0f), Is.True);
            }
            else if (newHit)
            {
                Assert.That(channel.TryWrite(new("note", "tick"), 1f), Is.True);
                Assert.That(channel.TryBind(new("note", "trigger"), out _), Is.True);
            }
            else
            {
                Assert.That(channel.TryWrite(new("note", "trigger"), 1f), Is.True);
            }

            Assert.That(channel.TryWrite(new("note", "gain"), 0.25f), Is.True);
            source.BeforeGain = _ =>
            {
                if (4 <= source.Changes)
                {
                    return;
                }

                bool posted = false;
                Thread worker = new(() => posted = channel.TryWrite(new("note", "gain"), 0.5f) && (!newHit || channel.TryWrite(new("note", "trigger"), 1f)));
                worker.Start();
                Assert.That(worker.Join(TimeSpan.FromSeconds(5)), Is.True);
                Assert.That(posted, Is.True);
            };

            Assert.That(producer.DrainParameters(channel), Is.EqualTo(2));
            Assert.That(source.Hits, Is.EqualTo(newHit ? 0 : 1));
            source.BeforeGain = null;
            Assert.That(producer.DrainParameters(channel), Is.EqualTo(newHit ? 2 : 1));
            Assert.That(source.Hits, Is.EqualTo(1));
            Assert.That(source.GainAtHit, Is.EqualTo(newHit ? 0.5f : 0.25f));
            Assert.That(channel.PendingCount, Is.Zero);
        }

        [Test]
        public void ARepeatingHitCannotBlockAnotherHit()
        {
            DspLiveGraphProducer producer = PrepareHit(out HitSource source);
            DspLiveParameterChannel channel = new(2);
            Assert.That(channel.TryWrite(new("note", "trigger"), 1f), Is.True);
            Assert.That(channel.TryWrite(new("note", "tick"), 1f), Is.True);
            source.AfterHit = () =>
            {
                if (source.Hits < 8)
                {
                    Assert.That(channel.TryWrite(new("note", "trigger"), 1f), Is.True);
                    Assert.That(producer.DrainParameters(channel), Is.Zero);
                }
            };

            Assert.That(producer.DrainParameters(channel), Is.EqualTo(4));
            Assert.That(source.Ticks, Is.EqualTo(1));
            Assert.That(source.Hits, Is.EqualTo(3));
            Assert.That(channel.PendingCount, Is.EqualTo(1));
        }

        [TestCase(false, 0f, 0, TestName = "A failed mute stays ahead of a queued hit")]
        [TestCase(true, 0.25f, 1, TestName = "A newer value supersedes a failed mute")]
        public void FailedLevelsStayPendingUnlessReplaced(bool replace, float expected, int coalesced)
        {
            DspLiveGraphProducer producer = PrepareHit(out HitSource source);
            DspLiveParameterChannel channel = new(2);
            Assert.That(channel.TryWrite(new("note", "gain"), 0f), Is.True);
            Assert.That(channel.TryWrite(new("note", "trigger"), 1f), Is.True);
            source.BeforeGain = _ =>
            {
                if (replace)
                {
                    Assert.That(channel.TryWrite(new("note", "gain"), 0.25f), Is.True);
                }

                throw new InvalidOperationException("Could not apply the mute.");
            };

            Assert.Throws<InvalidOperationException>(() => producer.DrainParameters(channel));
            Assert.That(source.Hits, Is.Zero);
            Assert.That(channel.CoalescedCount, Is.EqualTo(coalesced));
            source.BeforeGain = null;
            Assert.That(producer.DrainParameters(channel), Is.EqualTo(2));
            Assert.That(source.Hits, Is.EqualTo(1));
            Assert.That(source.GainAtHit, Is.EqualTo(expected));
            Assert.That(channel.PendingCount, Is.Zero);
        }

        [TestCase(false, false, null)]
        [TestCase(true, false, null)]
        [TestCase(false, true, null)]
        [TestCase(true, true, null)]
        [TestCase(false, false, 0.25f)]
        [TestCase(true, false, 0.25f)]
        [TestCase(false, true, 0.25f)]
        [TestCase(true, true, 0.25f)]
        [TestCase(true, false, 1f, TestName = "Modulation at the initial level cannot revive a later gain on reset")]
        public void ARetryWaitsForResetBeforeDeliveringAHit(bool queued, bool edit, float? modulation)
        {
            DspGraph graph = new();
            HitSource source = new();
            Assert.That(graph.TryAddSource(source, "note", out int note), Is.True);
            if (modulation.HasValue)
            {
                Assert.That(graph.TryAddSource(new DspLfo(), "lfo", out int lfo), Is.True);
                Assert.That(graph.TryAddModulationEdge(lfo, note, "gain", 0f, modulation.Value), Is.True);
            }

            DspLiveGraphProducer producer = new();
            Assert.That(producer.TryPrepare(graph, 48_000, 256, 1, 7UL), Is.True);
            if (!modulation.HasValue || modulation == 1f)
            {
                Assert.That(producer.TryApplyParameter(new("note", "gain"), 0.25f), Is.True);
            }

            if (modulation.HasValue)
            {
                producer.Render(new float[1], 1, 1, 0);
                if (queued)
                {
                    Assert.That(producer.WarmParameter(new("note", "gain")), Is.True);
                }
            }

            source.RejectGain = true;
            producer.Reset();
            DspGraph replacement = new();
            Assert.That(replacement.TryAddSource(new HitSource(), "new", out _), Is.True);
            Assert.That(producer.TryPrepare(replacement, 44_100, 256, 2, 1UL, 512, out string error), Is.False);
            Assert.That(error, Does.Contain("Reset"));
            Assert.That(producer.TryPrepare(graph, 44_100, 256, 2, 1UL), Is.False);
            Assert.That(producer.HasActiveSources, Is.True);
            DspLiveParameterChannel channel = new(2);
            if (queued)
            {
                Assert.That(channel.TryWrite(new("note", "trigger"), 1f), Is.True);
                Assert.That(producer.DrainParameters(channel), Is.Zero);
                Assert.That(channel.PendingCount, Is.EqualTo(1));
            }
            else
            {
                Assert.That(producer.TryApplyParameter(new("note", "trigger"), 1f), Is.False);
            }

            float[] audio = new float[16];
            producer.Render(audio, 16, 1, 0);
            Assert.That(producer.RenderedFrames, Is.Zero);
            Assert.That(source.Hits, Is.Zero);
            if (edit)
            {
                Assert.That(graph.TrySetNodePath(0, "note", 3UL), Is.True);
                Assert.That(producer.TryPrepare(null, 48_000, 256, 1, 7UL), Is.False);
                Assert.That(producer.TryPrepare(graph, 48_000, 256, 1, 7UL), Is.False);
            }

            source.Hidden = false;
            source.RejectGain = false;
            if (edit)
            {
                Assert.That(producer.TryPrepare(graph, 48_000, 256, 1, 7UL), Is.True);
            }

            if (queued)
            {
                Assert.That(producer.DrainParameters(channel), Is.EqualTo(1));
            }
            else
            {
                Assert.That(producer.TryApplyParameter(new("note", "trigger"), 1f), Is.True);
            }

            producer.Render(audio, 16, 1, 0);
            Assert.That(audio, Is.All.EqualTo(1f));
            Assert.That(source.Hits, Is.EqualTo(1));
        }

        [TestCase(false, false, TestName = "A direct live write cannot replace its graph")]
        [TestCase(true, false, TestName = "A scheduled write cannot replace its graph")]
        [TestCase(false, true, TestName = "A reset callback cannot replace its graph")]
        public void AParameterCallbackLeavesItsGraphInPlace(bool scheduled, bool reset)
        {
            DspLiveGraphProducer producer = PrepareHit(out HitSource source);
            DspGraph next = new();
            Assert.That(next.TryAddSource(new HitSource(), "next", out _), Is.True);
            Assert.That(producer.WarmParameter(new("note", "gain")), Is.True);
            int attempts = 0;
            source.BeforeGain = _ =>
            {
                ++attempts;
                Assert.That(producer.TryPrepare(next, 44_100, 128, 2, 5UL), Is.False);
                Assert.That(producer.TryPrepare(null, 44_100, 128, 2, 5UL), Is.False);
                if (reset)
                {
                    Assert.That(producer.TryScheduleParameter(0, new("note", "trigger"), 1f), Is.False);
                }

                throw new InvalidOperationException("Setter failed.");
            };

            if (reset)
            {
                Assert.Throws<InvalidOperationException>(() => producer.Reset());
            }
            else if (scheduled)
            {
                Assert.That(producer.TryScheduleParameter(0, new("note", "gain"), 0f), Is.True);
                Assert.Throws<InvalidOperationException>(() => producer.Render(new float[256], 256, 1, 0));
            }
            else
            {
                Assert.Throws<InvalidOperationException>(() => producer.TryApplyParameter(new("note", "gain"), 0f));
            }

            Assert.That(attempts, Is.EqualTo(1));
            Assert.That(producer.SampleRate, Is.EqualTo(48_000));
            Assert.That(producer.Channels, Is.EqualTo(1));
            source.BeforeGain = null;
            Assert.That(producer.TryPrepare(next, 44_100, 128, 2, 5UL), Is.True);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void AnEditOnRetryLeavesTheRendererIdle(bool input)
        {
            DspGraph graph = new();
            HitSource source = new();
            Assert.That(graph.TryAddSource(source, "note", out int node), Is.True);
            DspRenderer renderer = new();
            Assert.That(renderer.TryPrepare(graph, 48_000, 256, 1, 7UL, 32), Is.True);
            Assert.That(renderer.TryApplyParameterNow(new("note", "gain"), 0.25f), Is.True);
            Assert.That(renderer.TryScheduleParameter(0, new("note", "trigger"), 1f), Is.True);
            source.RejectGain = true;
            renderer.Reset();
            source.RejectGain = false;
            source.Hidden = false;
            source.BeforeGain = _ => Assert.That(graph.TrySetNodePath(node, "note", 1UL), Is.True);
            float[] sample = { 91f };
            Assert.That(input ? renderer.Render(1, new float[1], 0, sample, 0) : renderer.Render(1, sample, 0), Is.Zero);
            Assert.That(sample[0], Is.EqualTo(91f));
            Assert.That(source.Hits, Is.Zero);
        }

        [Test]
        public void AnEarlierLevelCanBecomeReadableBeforeAnUnrelatedHit()
        {
            DspChain chain = new();
            HitEffect effect = new();
            chain.Add(effect);
            DspLiveGraphProducer producer = PrepareHit(out HitSource source, chain);
            Assert.That(producer.WarmParameter(new("rack", "0.gain")), Is.True);
            effect.Bypassed = true;
            DspLiveParameterChannel channel = new(3);
            Assert.That(channel.TryWrite(new("note", "trigger"), 1f), Is.True);
            Assert.That(channel.TryWrite(new("rack", "0.gain"), 0f), Is.True);
            Assert.That(channel.TryWrite(new("note", "gain"), 1f), Is.True);
            float seen = -1f;
            source.BeforeGain = _ => effect.Bypassed = false;
            source.AfterHit = () => Assert.That(effect.TryGetParameter("gain", out seen), Is.True);
            Assert.That(producer.DrainParameters(channel), Is.EqualTo(3));
            Assert.That(seen, Is.Zero);
        }

        [Test]
        public void ABypassedGainKeepsItsReservedSlotAtTheBaselineLimit()
        {
            DspChain chain = new();
            HitEffect effect = new() { Bypassed = true };
            chain.Add(effect);
            DspLiveGraphProducer producer = PrepareHit(out HitSource source, chain);
            Assert.That(producer.WarmParameter(new("rack", "0.gain")), Is.True);
            Assert.That(producer.WarmParameter(new("rack", "accent")), Is.True);
            for (int index = 2; index <= DspRenderer.MaximumParameterBaselines; ++index)
            {
                string key = $"level{index}";
                source.AddLevel(key);
                Assert.That(producer.WarmParameter(new("note", key)), Is.EqualTo(index < DspRenderer.MaximumParameterBaselines));
            }

            effect.Bypassed = false;
            DspLiveParameterChannel channel = new(2);
            Assert.That(channel.TryWrite(new("rack", "accent"), 1f), Is.True);
            Assert.That(channel.TryWrite(new("rack", "0.gain"), 0f), Is.True);
            Assert.That(producer.DrainParameters(channel), Is.EqualTo(2));
            Assert.That(effect.GainAtHit, Is.Zero);
        }

        [TestCase(false, TestName = "A new getter can use its reserved slot after the last warmup")]
        [TestCase(true, TestName = "An unwarmed mute at the limit holds the hit until the next prepare")]
        public void AHitCannotOvertakeAMuteAtTheLimit(bool overLimit)
        {
            DspGraph graph = new();
            HitSource source = new();
            Assert.That(graph.TryAddSource(source, "note", out _), Is.True);
            DspLiveGraphProducer producer = new();
            Assert.That(producer.TryPrepare(graph, 48_000, 256, 1, 7UL), Is.True);
            if (!overLimit)
            {
                source.AddControl("gain");
                Assert.That(producer.WarmParameter(new("note", "gain")), Is.True);
            }

            Assert.That(producer.WarmParameter(new("note", "trigger")), Is.True);
            for (int index = overLimit ? 1 : 2; index < DspRenderer.MaximumParameterBaselines; ++index)
            {
                string key = $"control{index}";
                source.AddControl(key);
                Assert.That(producer.WarmParameter(new("note", key)), Is.True);
            }

            source.AddLevel("gain");
            DspLiveParameterChannel channel = new(2);
            Assert.That(channel.TryWrite(new("note", "trigger"), 1f), Is.True);
            Assert.That(channel.TryWrite(new("note", "gain"), 0f), Is.True);
            if (overLimit)
            {
                Assert.That(producer.DrainParameters(channel), Is.Zero);
                Assert.That(channel.PendingCount, Is.EqualTo(2));
                Assert.That(producer.TryPrepare(graph, 48_000, 256, 1, 7UL), Is.True);
            }

            Assert.That(producer.DrainParameters(channel), Is.EqualTo(2));
            Assert.That(source.Hits, Is.EqualTo(1));
            Assert.That(source.GainAtHit, Is.Zero);
        }

        [Test]
        public void AnEarlierStageCanTurnALaterLevelIntoAHit()
        {
            DspChain chain = new();
            HitEffect first = new();
            HitEffect second = new();
            chain.Add(first);
            chain.Add(second);
            DspLiveGraphProducer producer = PrepareHit(out _, chain);
            Assert.That(producer.WarmParameter(new("rack", "gain")), Is.True);
            DspLiveParameterChannel channel = new(1);
            Assert.That(channel.TryWrite(new("rack", "gain"), 0f), Is.True);
            first.OnWrite = second.MakeGainWriteOnly;
            int hits = 0;
            second.OnWrite = () =>
            {
                ++hits;
                throw new InvalidOperationException("After the hit.");
            };

            Assert.Throws<InvalidOperationException>(() => producer.DrainParameters(channel));
            Assert.That(producer.DrainParameters(channel), Is.Zero);
            Assert.That(hits, Is.EqualTo(1));
        }

        [TestCase(true)]
        [TestCase(false)]
        public void AWorkerCanReplaceAPreviouslyUnreadableLevel(bool bypassed)
        {
            DspChain chain = new();
            HitEffect effect = new() { Bypassed = bypassed };
            chain.Add(effect);
            DspLiveGraphProducer producer = PrepareHit(out HitSource source, chain);
            Assert.That(producer.WarmParameter(new("rack", "0.gain")), Is.True);
            DspLiveParameterChannel channel = new(3);
            Assert.That(channel.TryWrite(new("rack", "accent"), 1f), Is.True);
            Assert.That(channel.TryWrite(new("rack", "0.gain"), 0f), Is.True);
            Assert.That(channel.TryWrite(new("note", "trigger"), 1f), Is.True);
            effect.Bypassed = false;
            source.OnTriggerLookup = () =>
            {
                source.OnTriggerLookup = null;
                bool posted = false;
                Thread worker = new(() => posted = channel.TryWrite(new("rack", "0.gain"), 0.75f));
                worker.Start();
                Assert.That(worker.Join(TimeSpan.FromSeconds(5)), Is.True);
                Assert.That(posted, Is.True);
            };
            Assert.That(producer.DrainParameters(channel), Is.EqualTo(3));
            Assert.That(effect.Hits, Is.EqualTo(1));
            Assert.That(effect.GainAtHit, Is.EqualTo(0.75f));
        }

        [TestCase(false, TestName = "A graph edit in a level setter leaves the hit pending")]
        [TestCase(true, TestName = "A graph edit during an uncached lookup leaves the hit pending")]
        public void AGraphEditLeavesUnsentHitsPendingUntilTheNextPrepare(bool uncached)
        {
            DspGraph graph = new();
            HitSource source = new();
            Assert.That(graph.TryAddSource(source, "note", out int node), Is.True);
            DspLiveGraphProducer producer = new();
            Assert.That(producer.TryPrepare(graph, 48_000, 256, 1, 7UL), Is.True);
            DspLiveParameterChannel channel = new(2);
            Assert.That(channel.TryWrite(new("note", "gain"), 0.25f), Is.True);
            Assert.That(channel.TryWrite(new("note", "trigger"), 1f), Is.True);
            Action edit = () => Assert.That(graph.TrySetNodePath(node, "note", 1UL), Is.True);
            if (uncached)
            {
                Assert.That(producer.WarmParameter(new("note", "gain")), Is.True);
                for (int index = 1; index < DspRenderer.MaximumParameterBaselines; ++index)
                {
                    string key = $"control{index}";
                    source.AddControl(key);
                    Assert.That(producer.WarmParameter(new("note", key)), Is.True);
                }

                source.BeforeGain = _ => source.OnTriggerLookup = edit;
            }
            else
            {
                source.BeforeGain = _ => edit();
            }

            Assert.That(producer.DrainParameters(channel), Is.EqualTo(1));
            Assert.That(producer.IsPrepared, Is.False);
            Assert.That(source.Hits, Is.Zero);
            Assert.That(channel.PendingCount, Is.EqualTo(1));
            source.OnTriggerLookup = null;
            Assert.That(producer.TryPrepare(graph, 48_000, 256, 1, 7UL), Is.True);
            Assert.That(producer.DrainParameters(channel), Is.EqualTo(1));
            Assert.That(source.Hits, Is.EqualTo(1));
        }

        [Test]
        public void ClearingDuringALevelChangeAlsoCancelsUnsentHits()
        {
            DspLiveGraphProducer producer = PrepareHit(out HitSource source);
            DspLiveParameterChannel channel = new(2);
            Assert.That(channel.TryWrite(new("note", "trigger"), 1f), Is.True);
            Assert.That(channel.TryWrite(new("note", "gain"), 0f), Is.True);
            source.BeforeGain = _ => channel.ClearPending();
            Assert.That(producer.DrainParameters(channel), Is.EqualTo(1));
            Assert.That(producer.DrainParameters(channel), Is.Zero);
            Assert.That(source.Hits, Is.Zero);
        }

        [Test]
        public void ALevelThatBecomesAHitIsNeverRetried()
        {
            DspChain chain = new();
            HitEffect effect = new() { OnWrite = () => throw new InvalidOperationException("Already fired.") };
            chain.Add(effect);
            DspLiveGraphProducer producer = PrepareHit(out HitSource source, chain);
            DspLiveParameterChannel channel = new(2);
            Assert.That(channel.TryWrite(new("note", "gain"), 1f), Is.True);
            Assert.That(channel.TryWrite(new("rack", "0.gain"), 1f), Is.True);
            source.BeforeGain = _ => effect.MakeGainWriteOnly();
            Assert.Throws<InvalidOperationException>(() => producer.DrainParameters(channel));
            Assert.That(channel.PendingCount, Is.Zero);
        }

        [TestCase("0.accent")]
        [TestCase("accent")]
        public void ReplacingAnEffectAtTheSameIndexCanTurnALevelIntoAHit(string key)
        {
            DspChain chain = new();
            HitEffect old = new();
            old.MakeAccentReadable();
            chain.Add(old);
            DspLiveGraphProducer producer = PrepareHit(out _, chain);
            Assert.That(producer.WarmParameter(new("rack", key)), Is.True);
            Assert.That(chain.Remove(old), Is.True);
            HitEffect next = new();
            chain.Add(next);
            DspLiveParameterChannel channel = new(2);
            Assert.That(channel.TryWrite(new("rack", key), 1f), Is.True);
            Assert.That(channel.TryWrite(new("rack", "gain"), 0.25f), Is.True);
            Assert.That(producer.DrainParameters(channel), Is.EqualTo(2));
            Assert.That(next.GainAtHit, Is.EqualTo(0.25f));
            Assert.That(next.Hits, Is.EqualTo(1));
        }

        [TestCase(true)]
        [TestCase(false)]
        public void ALevelAndItsHitReachTheSameEffect(bool levelFirst)
        {
            DspChain chain = new();
            HitEffect effect = new();
            chain.Add(effect);
            DspLiveGraphProducer producer = PrepareHit(out HitSource source, chain);
            DspLiveParameterChannel channel = new(3);
            if (levelFirst)
            {
                Assert.That(channel.TryBind(new("rack", "gain"), out _), Is.True);
            }

            Assert.That(channel.TryWrite(new("note", "gain"), 0f), Is.True);
            Assert.That(channel.TryWrite(new("rack", "accent"), 1f), Is.True);
            Assert.That(channel.TryWrite(new("rack", "gain"), 0f), Is.True);
            source.BeforeGain = _ => chain.Clear();
            Assert.Throws<InvalidOperationException>(() => producer.DrainParameters(channel));
            Assert.That(effect.Hits, Is.Zero);
            source.BeforeGain = _ =>
            {
                Assert.Throws<InvalidOperationException>(() => chain.Remove(effect));
                Assert.Throws<InvalidOperationException>(() => chain.Add(effect));
            };
            Assert.That(producer.DrainParameters(channel), Is.EqualTo(levelFirst ? 2 : 3));
            Assert.That(effect.Hits, Is.EqualTo(1));
            Assert.That(effect.GainAtHit, Is.Zero);
            chain.Clear();
            Assert.That(chain.Count, Is.Zero);
        }

        [Test]
        public void ASharedKeyThatFiresAnEffectDoesNotRepeatAfterALaterEffectThrows()
        {
            DspChain chain = new();
            HitEffect first = new();
            chain.Add(first);
            HitEffect second = new();
            second.MakeAccentReadable(_ => throw new InvalidOperationException("After the hit."));
            chain.Add(second);
            DspLiveGraphProducer producer = PrepareHit(out _, chain);
            DspLiveParameterChannel channel = new(2);
            Assert.That(channel.TryWrite(new("rack", "accent"), 1f), Is.True);
            Assert.That(channel.TryWrite(new("rack", "gain"), 0.25f), Is.True);

            Assert.Throws<InvalidOperationException>(() => producer.DrainParameters(channel));
            Assert.That(first.GainAtHit, Is.EqualTo(0.25f));
            Assert.That(producer.DrainParameters(channel), Is.Zero);
            Assert.That(first.Hits, Is.EqualTo(1));
        }

        [Test]
        public void CouldBeLevelDetectsLastStageHidingWriteOnlySupport()
        {
            DspChain chain = new();
            HitEffect levels = new();
            levels.MakeAccentReadable();
            HitEffect end = new();
            end.DeclareAccentWriteOnly();
            chain.Add(levels);
            chain.Add(end);
            DspLiveGraphProducer producer = PrepareHit(out _, chain);
            Assert.That(producer.WarmParameter(new("rack", "accent")), Is.True);
            (_, _, _, LiveParameterKind kind, int targetIndex) = producer.Renderer.ResolveLiveTarget(0, new("rack", "accent"));
            Assert.That(kind, Is.EqualTo(LiveParameterKind.Mixed));
            Assert.That(producer.Renderer.CouldBeLevel(targetIndex, mixed: true), Is.False);
            end.HideAccentSupport = true;
            Assert.That(producer.Renderer.CouldBeLevel(targetIndex, mixed: true), Is.True);
        }

        [TestCase(1)]
        [TestCase(256)]
        public void AFailedResetStillRewindsTheTimeline(int frames)
        {
            HitSource source = new();
            DspGraph graph = new();
            Assert.That(graph.TryAddSource(source, "note", out _), Is.True);
            DspRenderer renderer = new();
            Assert.That(renderer.TryPrepare(graph, 48_000, 256, 1, 7UL, frames), Is.True);
            Assert.That(renderer.TryScheduleParameter(0, new("note", "gain"), 0.25f), Is.True);
            float[] samples = new float[frames];
            Assert.That(renderer.Render(frames, samples, 0), Is.EqualTo(frames));
            source.BeforeGain = _ => throw new InvalidOperationException("Restoring gain failed.");
            Assert.Throws<InvalidOperationException>(renderer.Reset);
            Assert.That(renderer.RenderedFrames, Is.Zero);
            Assert.That(renderer.GraphFrameCursor, Is.Zero);
            Assert.That(renderer.AppliedEventCount, Is.Zero);
            source.BeforeGain = null;
            Assert.That(renderer.Render(frames, samples, 0), Is.EqualTo(frames));
            Assert.That(renderer.AppliedEventCount, Is.EqualTo(1));
        }

        [TestCase(false, TestName = "A setter cannot invalidate its own producer")]
        [TestCase(true, TestName = "A setter cannot send the next hit to a different graph")]
        public void ADrainStaysOnOneGraph(bool replace)
        {
            DspLiveGraphProducer producer = PrepareHit(out HitSource source);
            DspGraph next = new();
            Assert.That(next.TryAddSource(new HitSource(), "note", out int node), Is.True);
            DspLiveParameterChannel channel = new(2);
            Assert.That(channel.TryWrite(new("note", "gain"), 0.25f), Is.True);
            Assert.That(channel.TryWrite(new("note", "trigger"), 1f), Is.True);
            source.BeforeGain = gain =>
            {
                bool changed = replace ? producer.TryPrepare(next, -1, node, 44_100, 256, 2, 1UL, long.MaxValue, out _) : producer.TryPrepare(null, 44_100, 256, 2, 1UL);
                Assert.That(changed, Is.False);
            };

            Assert.That(producer.DrainParameters(channel), Is.EqualTo(2));
            Assert.That(source.Hits, Is.EqualTo(1));
            Assert.That(source.GainAtHit, Is.EqualTo(0.25f));
            Assert.That(producer.TryPrepare(next, 44_100, 256, 2, 1UL), Is.True);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ReadingAControlCannotReplaceItsGraph(bool valid)
        {
            DspLiveGraphProducer producer = PrepareHit(out HitSource source);
            DspGraph graph = new();
            Assert.That(graph.TryAddSource(new HitSource(), "note", out _), Is.True);
            bool changed = true;
            source.OnRead = () => changed = producer.TryPrepare(valid ? graph : null, 48_000, 256, 1, 2UL);
            Assert.That(producer.WarmParameter(new("note", "gain")), Is.True);
            Assert.That(changed, Is.False);
            Assert.That(producer.IsPrepared, Is.True);
            Assert.That(producer.TryPrepare(graph, 48_000, 256, 1, 2UL), Is.True);
        }

        [TestCase(-1, true)]
        [TestCase(-1, false)]
        [TestCase(0, true)]
        [TestCase(0, false)]
        public void AModulationWireFollowsItsEffectUntilRemoved(int target, bool remove)
        {
            HitEffect gain = new();
            DspChain chain = new();
            chain.Add(gain);
            DspGraph graph = new();
            Assert.That(graph.TryAddNode(chain, "rack", out int rack), Is.True);
            Assert.That(graph.TryAddSource(new DspLfo(), "lfo", out int lfo), Is.True);
            Assert.That(graph.TryAddModulationEdge(lfo, rack, "gain", 0f, 0.25f, target), Is.True);
            Assert.That(graph.TryPrepare(48_000, 256, 1, rack, rack, out string error), Is.True, error);
            float[] data = new float[256];
            graph.Process(data, 0, data.Length, 1);
            Assert.That(chain.Remove(gain), Is.True);
            HitEffect replacement = new();
            replacement.MakeGainWriteOnly();
            replacement.OnWrite = () => Assert.Fail("A replacement received the old modulation wire.");
            chain.Add(replacement);
            if (!remove)
            {
                chain.Add(gain);
                Assert.That(graph.TryGetModulationSocket(rack, "gain", out DspModulationSocket moved, 1), Is.True);
                Assert.That(moved.IsWired, Is.True);
                Assert.That(moved.KnobValue, Is.EqualTo(1f));
            }

            Assert.That(graph.TryGetModulationSocket(rack, "gain", out DspModulationSocket other, 0), Is.True);
            Assert.That(other.IsWired, Is.False);
            graph.Process(data, 0, data.Length, 1);
            graph.Reset();
            Assert.That(gain.TryGetParameter("gain", out float value), Is.True);
            Assert.That(value, Is.EqualTo(remove ? 0.25f : 1f));
        }

        [Test]
        public void AnOldTriggerWireCannotDriveANewLevel()
        {
            HitEffect effect = new();
            DspChain chain = new();
            chain.Add(effect);
            DspGraph graph = new();
            Assert.That(graph.TryAddNode(chain, "rack", out int rack), Is.True);
            Assert.That(graph.TryAddSource(new DspLfo(), "lfo", out int lfo), Is.True);
            Assert.That(graph.TryAddModulationEdge(lfo, rack, "accent", 0f, 1f), Is.True);
            Assert.That(graph.TryPrepare(48_000, 256, 1, rack, rack, out string error), Is.True, error);
            effect.MakeAccentReadable();
            graph.Process(new float[256], 0, 256, 1);
            Assert.That(effect.GainAtHit, Is.Zero);
        }

        [TestCase(true, false, TestName = "A modulation getter cannot replace the graph during setup")]
        [TestCase(false, false, TestName = "A modulation setter cannot replace the graph during rendering")]
        [TestCase(false, true, TestName = "A modulation setter cannot replace the input graph during rendering")]
        public void ModulationKeepsThePreparedGraph(bool setup, bool input)
        {
            DspGraph graph = new();
            HitEffect gain = new();
            DspChain chain = new();
            chain.Add(gain);
            Assert.That(graph.TryAddNode(chain, "rack", out int rack), Is.True);
            Assert.That(graph.TryAddSource(new DspLfo(), "lfo", out int lfo), Is.True);
            Assert.That(graph.TryAddModulationEdge(lfo, rack, "gain", 0.2f, 0.5f), Is.True);
            DspRenderer renderer = new();
            int attempts = 0;
            void TryReplace()
            {
                ++attempts;
                Assert.That(renderer.TryPrepare(null, 44_100, 256, 2, 3UL, 512), Is.False);
                Assert.Throws<InvalidOperationException>(() => chain.Clear());
            }

            if (setup)
            {
                gain.OnRead = TryReplace;
            }

            Assert.That(renderer.TryPrepare(graph, rack, rack, 48_000, 256, 1, 7UL, 512, out string error), Is.True, error);
            gain.OnRead = null;
            if (!setup)
            {
                gain.OnWrite = TryReplace;
            }

            float[] data = new float[256];
            Assert.That(input ? renderer.Render(256, data, 0, data, 0) : renderer.Render(256, data, 0), Is.EqualTo(256));
            Assert.That(attempts, Is.GreaterThan(0));
            Assert.That(renderer.IsPrepared, Is.True);
            Assert.That(renderer.SampleRate, Is.EqualTo(48_000));
            gain.MakeGainWriteOnly();
            gain.OnWrite = () => Assert.Fail("Restoring a modulation level fired a trigger.");
            renderer.Reset();
            chain.Clear();
        }

        [TestCase(true, TestName = "A stage cannot remove itself while reading the level to restore")]
        [TestCase(false, TestName = "A stage cannot remove itself while writing the level to restore")]
        public void ResetFindsAMovedStageAndSkipsARemovedStage(bool read)
        {
            DspChain chain = new();
            HitEffect removed = new();
            HitEffect kept = new();
            chain.Add(removed);
            chain.Add(kept);
            DspLiveGraphProducer producer = PrepareHit(out _, chain);
            Assert.That(producer.TryApplyParameter(new("rack", "gain"), 0.4f), Is.True);
            Assert.That(chain.Remove(removed), Is.True);
            removed.OnRead = () => Assert.Fail("Reset read a removed effect.");
            removed.OnWrite = () => Assert.Fail("Reset changed a removed effect.");
            if (read)
            {
                kept.OnRead = chain.Clear;
            }
            else
            {
                kept.OnWrite = chain.Clear;
            }

            Assert.Throws<InvalidOperationException>(() => producer.Reset());
            kept.OnRead = null;
            kept.OnWrite = null;
            producer.Reset();
            Assert.That(kept.TryGetParameter("gain", out float value), Is.True);
            Assert.That(value, Is.EqualTo(1f));
            chain.Clear();
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ResetSkipsLevelsThatHaveBecomeWriteOnly(bool duringRead)
        {
            DspChain chain = new();
            HitEffect effect = new();
            chain.Add(effect);
            DspLiveGraphProducer producer = PrepareHit(out _, chain);
            Assert.That(producer.TryApplyParameter(new("rack", "gain"), 0.5f), Is.True);
            if (duringRead)
            {
                effect.OnRead = effect.MakeGainWriteOnly;
            }
            else
            {
                effect.MakeGainWriteOnly();
            }

            effect.OnWrite = () => Assert.Fail("Restoring the old level fired a trigger.");
            producer.Reset();
        }

        [TestCase("gain")]
        [TestCase("0.gain")]
        public void AnEffectCannotRemoveItsOwnSlotFromAGetterOrSetter(string key)
        {
            DspChain chain = new();
            HitEffect effect = new() { OnRead = chain.Clear };
            chain.Add(effect);
            DspLiveGraphProducer producer = PrepareHit(out _, chain);
            Assert.Throws<InvalidOperationException>(() => producer.WarmParameter(new("rack", key)));
            Assert.That(chain.Count, Is.EqualTo(1));
            effect.OnRead = null;
            Assert.That(producer.WarmParameter(new("rack", key)), Is.True);
            effect.OnWrite = chain.Clear;
            Assert.Throws<InvalidOperationException>(() => producer.TryApplyParameter(new("rack", key), 0f));
            Assert.That(chain.Count, Is.EqualTo(1));
            chain.Clear();
            Assert.That(chain.Count, Is.Zero);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void SharedModulationKnobsRestoreOnceAcrossDuplicateSlots(bool separateChains)
        {
            HitEffect shared = new();
            DspChain firstRack = new();
            firstRack.Add(shared);
            DspChain secondRack = separateChains ? new DspChain() : firstRack;
            secondRack.Add(shared);
            DspGraph graph = new();
            Assert.That(graph.TryAddSource(new DspLfo(), "lfo", out int lfo), Is.True);
            Assert.That(graph.TryAddNode(firstRack, "rack0", out int rackNode0), Is.True);
            int rackNode1 = rackNode0;
            if (separateChains)
            {
                Assert.That(graph.TryAddNode(secondRack, "rack1", out rackNode1), Is.True);
                Assert.That(graph.TryAddEdge(rackNode0, rackNode1), Is.True);
            }

            Assert.That(graph.TryAddModulationEdge(lfo, rackNode0, "gain", 0f, 0.25f, 0), Is.True);
            Assert.That(graph.TryAddModulationEdge(lfo, rackNode1, "gain", 0f, 0.5f, separateChains ? 0 : 1), Is.True);
            Assert.That(graph.TryPrepare(48_000, 32, 1, rackNode0, rackNode1, out string error), Is.True, error);
            graph.Process(new float[32], 0, 32, 1);
            Assert.That(graph.UnmodulatedValue(rackNode0, shared, "gain", 0.5f), Is.EqualTo(1f));
            shared.RejectGain = true;
            Assert.That(graph.TryRestoreModulation(), Is.False);
            shared.RejectGain = false;
            graph.Reset();
            Assert.That(shared.TryGetParameter("gain", out float restored), Is.True);
            Assert.That(restored, Is.EqualTo(1f));
        }

        [TestCase(false, TestName = "A live write that throws still closes its chain's parameter scope")]
        [TestCase(true, TestName = "A live read that throws still closes its chain's parameter scope")]
        public void AThrowingLiveParameterCallLeavesItsChainOpenForEdits(bool throwOnRead)
        {
            HitEffect effect = new();
            DspChain chain = new();
            chain.Add(effect);
            DspGraph graph = new();
            Assert.That(graph.TryAddSource(new HitSource(), "note", out int note), Is.True);
            Assert.That(graph.TryAddNode(chain, "rack", out int rack), Is.True);
            Assert.That(graph.TryAddEdge(note, rack), Is.True);
            DspRenderer renderer = new();
            Assert.That(renderer.TryPrepare(graph, -1, rack, 48_000, 32, 1, 7UL, long.MaxValue, out string error), Is.True, error);
            if (throwOnRead)
            {
                effect.OnRead = Fail;
            }
            else
            {
                effect.OnWrite = Fail;
            }

            _ = Assert.Throws<InvalidOperationException>(() => renderer.TryApplyParameterNow(new("rack", "gain"), 0.5f));
            effect.OnRead = null;
            effect.OnWrite = null;

            Assert.DoesNotThrow(() => chain.Add(new HitEffect()), "an edit after the failed call is allowed");
            Assert.That(renderer.TryApplyParameterNow(new("rack", "gain"), 0.5f), Is.True, "the next call lands");

            static void Fail()
            {
                throw new InvalidOperationException("A planted parameter failure.");
            }
        }

        [Test]
        public void ADrainThatThrowsLeavesEveryChainOpenForEdits()
        {
            HitEffect effect = new();
            DspChain chain = new();
            chain.Add(effect);
            DspGraph graph = new();
            Assert.That(graph.TryAddSource(new HitSource(), "note", out int note), Is.True);
            Assert.That(graph.TryAddNode(chain, "rack", out int rack), Is.True);
            Assert.That(graph.TryAddEdge(note, rack), Is.True);
            DspLiveGraphProducer producer = new();
            Assert.That(producer.TryPrepare(graph, -1, rack, 48_000, 32, 1, 7UL, long.MaxValue, out string error), Is.True, error);
            DspLiveParameterChannel channel = new(2);
            Assert.That(channel.TryWrite(new("rack", "gain"), 0.5f), Is.True);
            effect.OnWrite = () => throw new InvalidOperationException("A planted parameter failure.");

            _ = Assert.Throws<InvalidOperationException>(() => producer.DrainParameters(channel));
            effect.OnWrite = null;

            Assert.DoesNotThrow(() => chain.Add(new HitEffect()), "an edit after the failed drain is allowed");
        }

        [Test]
        public void ControlCallbacksRefuseGraphAndModuleSetupWithoutLosingBuffers()
        {
            HitEffect effect = new();
            DspChain chain = new();
            chain.Add(effect);
            HitSource source = new();
            DspGraph graph = new();
            Assert.That(graph.TryAddSource(source, "note", out int src), Is.True);
            Assert.That(graph.TryAddNode(chain, "rack", out int dst), Is.True);
            Assert.That(graph.TryAddEdge(src, dst), Is.True);
            DspRenderer renderer = new();
            Assert.That(renderer.TryPrepare(graph, -1, dst, 48_000, 32, 1, 7UL, long.MaxValue, out string error), Is.True, error);

            DspGraph sharingGraph = new();
            Assert.That(sharingGraph.TryAddNode(chain, "shared", out int sharedNode), Is.True);
            DspRenderer secondRenderer = new();
            DspGraph unrelated = new();
            Assert.That(unrelated.TryAddSource(new HitSource(), "other", out int otherNode), Is.True);

            bool callbackRan = false;
            effect.OnWrite = () =>
            {
                callbackRan = true;
                Assert.That(graph.TryPrepare(44_100, 32, 2, -1, dst, out _), Is.False);
                Assert.That(graph.TryPrepare(-1, 32, 1, -1, dst, out _), Is.False);
                Assert.That(secondRenderer.TryPrepare(sharingGraph, sharedNode, sharedNode, 48_000, 32, 1, 1UL, long.MaxValue, out _), Is.False);
                Assert.That(chain.TryPrepare(44_100, 32, 2), Is.False);
                Assert.That(effect.TryPrepare(44_100, 32, 2), Is.False);
                Assert.That(source.TryPrepare(44_100, 32, 2), Is.False);
                Assert.That(unrelated.TryPrepare(44_100, 32, 1, -1, otherNode, out _), Is.True);
            };

            Assert.That(renderer.TryApplyParameterNow(new("rack", "gain"), 0.5f), Is.True);
            Assert.That(callbackRan, Is.True);
            Assert.That(graph.IsPrepared, Is.True);
            Assert.That(graph.SampleRate, Is.EqualTo(48_000));
            Assert.That(graph.Channels, Is.EqualTo(1));
            Assert.That(renderer.IsPrepared, Is.True);
            Assert.That(renderer.Render(32, new float[32], 0), Is.EqualTo(32));
        }

        [Test]
        public void ControlScopeSurvivesConcurrentThreadsWithoutCorruptingStack()
        {
            HitEffect effect = new();
            DspChain chain = new();
            chain.Add(effect);
            DspGraph graph = new();
            Assert.That(graph.TryAddNode(chain, "rack", out int dst), Is.True);
            Assert.That(graph.TryAddSource(new DspLfo(), "lfo", out int lfo), Is.True);
            Assert.That(graph.TryAddModulationEdge(lfo, dst, "gain", 0f, 0.5f, 0), Is.True);
            Assert.That(graph.TryPrepare(48_000, 32, 1, dst, dst, out string error), Is.True, error);

            using System.Threading.ManualResetEventSlim entered = new(false);
            using System.Threading.ManualResetEventSlim release = new(false);
            System.Threading.Thread other = new(() =>
            {
                using DspGraph.ControlScope scope = DspGraph.ControlScope.Enter(graph);
                entered.Set();
                release.Wait(2000);
            });
            other.Start();
            Assert.That(entered.Wait(2000), Is.True);
            using (DspGraph.ControlScope mainScope = DspGraph.ControlScope.Enter(graph))
            {
                release.Set();
                other.Join(2000);
            }

            DspGraph unrelated = new();
            Assert.That(unrelated.TryAddSource(new HitSource(), "other", out int otherNode), Is.True);
            Assert.That(unrelated.TryPrepare(48_000, 32, 1, -1, otherNode, out error), Is.True, error);
        }

        [Test]
        public void InspectingACachedChainGuardsAgainstChainClearInGetter()
        {
            HitEffect first = new();
            HitEffect second = new();
            DspChain chain = new();
            chain.Add(first);
            chain.Add(second);
            DspLiveGraphProducer producer = PrepareHit(out _, chain);
            Assert.That(producer.WarmParameter(new("rack", "gain")), Is.True);
            first.OnRead = chain.Clear;
            Assert.Throws<InvalidOperationException>(() => _ = producer.Renderer.ResolveLiveTarget(0, new("rack", "gain"), inspectOnly: true));
            Assert.That(chain.Count, Is.EqualTo(2));
        }

        [TestCase("0.gain", false)]
        [TestCase("gain", false)]
        [TestCase("0.gain", true)]
        [TestCase("gain", true)]
        public void AHitWaitsForItsNewlyReadableMute(string key, bool activateWithTrigger)
        {
            DspChain chain = new();
            HitEffect effect = new() { Bypassed = true };
            chain.Add(effect);
            DspLiveGraphProducer producer = PrepareHit(out HitSource source, chain);
            Assert.That(producer.WarmParameter(new("rack", key)), Is.True);
            DspLiveParameterChannel channel = new(3);
            if (activateWithTrigger)
            {
                Assert.That(channel.TryWrite(new("note", "trigger"), 1f), Is.True);
                source.AfterHit = () => effect.Bypassed = false;
            }
            else
            {
                Assert.That(channel.TryWrite(new("note", "gain"), 1f), Is.True);
                source.BeforeGain = value =>
                {
                    effect.Bypassed = false;
                    Assert.That(channel.TryWrite(new("note", "gain"), value), Is.True);
                };
            }

            Assert.That(channel.TryWrite(new("rack", "accent"), 1f), Is.True);
            Assert.That(channel.TryWrite(new("rack", key), 0f), Is.True);
            Assert.That(producer.DrainParameters(channel), Is.EqualTo(activateWithTrigger ? 3 : 5));
            Assert.That(source.Changes, Is.EqualTo(activateWithTrigger ? 0 : 3));
            Assert.That(effect.GainAtHit, Is.Zero);
            Assert.That(producer.DrainParameters(channel), Is.EqualTo(activateWithTrigger ? 0 : 3));
            Assert.That(effect.Hits, Is.EqualTo(1));
        }

        [TestCase("0.gain")]
        [TestCase("gain")]
        public void AHiddenLevelWaitsForItsGetterAndSurvivesASetterFailure(string key)
        {
            DspChain chain = new();
            HitEffect effect = new() { Bypassed = true, OnWrite = () => throw new InvalidOperationException("Cannot set the level.") };
            chain.Add(effect);
            DspLiveGraphProducer producer = PrepareHit(out HitSource source, chain);
            Assert.That(producer.WarmParameter(new("rack", key)), Is.True);
            DspLiveParameterChannel channel = new(3);
            Assert.That(channel.TryWrite(new("rack", key), 0f), Is.True);
            Assert.That(producer.DrainParameters(channel), Is.Zero);
            Assert.That(channel.PendingCount, Is.EqualTo(1));

            source.AfterHit = () => effect.Bypassed = false;
            Assert.That(channel.TryWrite(new("note", "trigger"), 1f), Is.True);
            Assert.Throws<InvalidOperationException>(() => producer.DrainParameters(channel));
            Assert.That(channel.PendingCount, Is.EqualTo(1));
            effect.OnWrite = null;
            Assert.That(channel.TryWrite(new("rack", "accent"), 1f), Is.True);
            Assert.That(producer.DrainParameters(channel), Is.EqualTo(2));
            Assert.That(effect.GainAtHit, Is.Zero);
            Assert.That(source.Hits, Is.EqualTo(1));
        }

        [TestCase("rack", "gain", "accent", false)]
        [TestCase("rack", "0.gain", "accent", false)]
        [TestCase("note", "gain", "trigger", false)]
        [TestCase("rack", "gain", "accent", true)]
        [TestCase("rack", "0.gain", "accent", true)]
        [TestCase("note", "gain", "trigger", true)]
        public void ADeclaredLevelSurvivesAnotherPassWhileSupportIsHidden(string node, string key, string hit, bool warmHidden)
        {
            DspChain chain = new();
            HitEffect effect = new() { HideSupport = true };
            chain.Add(effect);
            DspLiveGraphProducer producer = PrepareHit(out HitSource source, chain);
            DspLiveParameterChannel channel = new(3);
            bool note = string.Equals(node, "note", StringComparison.Ordinal);
            string other = note ? "rack" : "note";
            source.Hidden = note && warmHidden;
            effect.Bypassed = !note && warmHidden;
            Assert.That(producer.WarmParameter(new(node, key)), Is.True);
            Assert.That(producer.WarmParameter(new(node, hit)), Is.True);
            Assert.That(producer.WarmParameter(new(other, "gain")), Is.True);
            source.Hidden = note;
            effect.Bypassed = !note;
            Assert.That(channel.TryWrite(new(node, key), 0f), Is.True);
            Assert.That(channel.TryWrite(new(other, "gain"), 0.5f), Is.True);
            void FollowUp()
            {
                effect.OnWrite = null;
                source.BeforeGain = null;
                Assert.That(channel.TryWrite(new(other, "gain"), 1f), Is.True);
            }

            if (note)
            {
                effect.OnWrite = FollowUp;
            }
            else
            {
                source.BeforeGain = _ => FollowUp();
            }

            Assert.That(producer.DrainParameters(channel), Is.EqualTo(2));
            Assert.That(channel.PendingCount, Is.EqualTo(1));
            source.Hidden = false;
            effect.Bypassed = false;
            Assert.That(channel.TryWrite(new(node, hit), 1f), Is.True);
            Assert.That(producer.DrainParameters(channel), Is.EqualTo(2));
            Assert.That(note ? source.Hits : effect.Hits, Is.EqualTo(1));
            Assert.That(note ? source.GainAtHit : effect.GainAtHit, Is.Zero);
        }

        [TestCase("note", "gain")]
        [TestCase("rack", "gain")]
        [TestCase("rack", "0.gain")]
        public void ResetRestoresAControlThatWasHiddenDuringWarmup(string node, string key)
        {
            DspChain chain = new();
            HitEffect effect = new() { HideSupport = true, Bypassed = true };
            chain.Add(effect);
            DspLiveGraphProducer producer = PrepareHit(out HitSource source, chain);
            source.Hidden = true;
            Assert.That(producer.WarmParameter(new(node, key)), Is.True);
            Assert.That(producer.TryScheduleParameter(0, new(node, key), 0f), Is.True);
            source.Hidden = false;
            effect.Bypassed = false;
            producer.Render(new float[256], 256, 1, 0);
            bool note = string.Equals(node, "note", StringComparison.Ordinal);
            float Gain()
            {
                Assert.That(note ? source.TryGetParameter("gain", out float value) : effect.TryGetParameter("gain", out value), Is.True);
                return value;
            }

            Assert.That(Gain(), Is.Zero);
            producer.Reset();
            Assert.That(Gain(), Is.EqualTo(1f));
        }

        [TestCase("0.accent", false)]
        [TestCase("1.accent", true)]
        public void ASharedMuteWaitsForBothStages(string hit, bool hiddenFirst)
        {
            DspChain chain = new();
            HitEffect visible = new();
            HitEffect hidden = new() { Bypassed = true };
            chain.Add(hiddenFirst ? hidden : visible);
            chain.Add(hiddenFirst ? visible : hidden);
            DspLiveGraphProducer producer = PrepareHit(out _, chain);
            DspLiveParameterChannel channel = new(2);
            Assert.That(channel.TryWrite(new("rack", hit), 1f), Is.True);
            Assert.That(channel.TryWrite(new("rack", "gain"), 0f), Is.True);
            Assert.That(producer.DrainParameters(channel), Is.Zero);
            Assert.That(channel.PendingCount, Is.EqualTo(2));
            hidden.Bypassed = false;
            Assert.That(producer.DrainParameters(channel), Is.EqualTo(2));
            Assert.That(visible.GainAtHit, Is.Zero);
            Assert.That(visible.Hits, Is.EqualTo(1));
        }

        [TestCase(false, true, false, TestName = "A shared hit preserves a level enabled after warmup")]
        [TestCase(true, false, false, TestName = "A shared hit preserves a level enabled by another stage")]
        [TestCase(false, false, false, TestName = "A shared hit skips a level still hidden at its turn")]
        [TestCase(true, false, true, TestName = "A stage can support a shared level after warmup")]
        public void ResetRestoresTheFirstReadableValueOfASharedKey(bool hitFirst, bool visible, bool dynamicSupport)
        {
            DspChain chain = new();
            HitEffect level = new() { Bypassed = true, HideSupport = dynamicSupport };
            HitEffect trigger = new();
            int calls = 0;
            trigger.MakeGainWriteOnly();
            trigger.OnWrite = () =>
            {
                ++calls;
                level.Bypassed = false;
            };
            chain.Add(hitFirst ? trigger : level);
            chain.Add(hitFirst ? level : trigger);
            DspLiveGraphProducer producer = PrepareHit(out _, chain);
            Assert.That(producer.WarmParameter(new("rack", "gain")), Is.True);
            level.Bypassed = !visible;
            DspLiveParameterChannel channel = new(1);
            Assert.That(channel.TryWrite(new("rack", "gain"), 0.25f), Is.True);
            Assert.That(producer.DrainParameters(channel), Is.EqualTo(1));
            Assert.That(level.TryGetParameter("gain", out float gain), Is.True);
            Assert.That(gain, Is.EqualTo(visible || hitFirst ? 0.25f : 1f));
            producer.Reset();
            Assert.That(level.TryGetParameter("gain", out gain), Is.True);
            Assert.That(gain, Is.EqualTo(1f));
            Assert.That(calls, Is.EqualTo(1));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void AnExplicitBroadcastCanStillSetAHiddenLevel(bool scheduled)
        {
            DspChain chain = new();
            HitEffect hidden = new() { Bypassed = true };
            HitEffect visible = new();
            chain.Add(hidden);
            chain.Add(visible);
            DspLiveGraphProducer producer = PrepareHit(out _, chain);
            Assert.That(producer.WarmParameter(new("rack", "gain")), Is.True);
            DspGraph next = new();
            Assert.That(next.TryAddSource(new HitSource(), "next", out _), Is.True);
            hidden.OnRead = () => Assert.That(producer.TryPrepare(next, 44_100, 256, 1, 7UL), Is.False);
            if (scheduled)
            {
                Assert.That(producer.TryScheduleParameter(0, new("rack", "gain"), 0f), Is.True);
                producer.Render(new float[256], 256, 1, 0);
            }
            else
            {
                Assert.That(producer.TryApplyParameter(new("rack", "gain"), 0f), Is.True);
            }

            hidden.OnRead = null;
            hidden.Bypassed = false;
            Assert.That(hidden.TryGetParameter("gain", out float first), Is.True);
            Assert.That(visible.TryGetParameter("gain", out float second), Is.True);
            Assert.That(first, Is.Zero);
            Assert.That(second, Is.Zero);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ASharedHitSurvivesAFailureBeforeItsFirstTrigger(bool getter)
        {
            DspChain chain = new();
            HitEffect first = new();
            int writes = 0;
            first.OnWrite = () => ++writes;
            HitEffect level = new();
            HitEffect trigger = new();
            int calls = 0;
            trigger.MakeGainWriteOnly();
            trigger.OnWrite = () => ++calls;
            chain.Add(first);
            chain.Add(level);
            chain.Add(trigger);
            DspLiveGraphProducer producer = PrepareHit(out _, chain);
            Assert.That(producer.WarmParameter(new("rack", "gain")), Is.True);
            DspLiveParameterChannel channel = new(1);
            Assert.That(channel.TryWrite(new("rack", "gain"), 0.25f), Is.True);
            if (getter)
            {
                level.OnRead = () =>
                {
                    if (0 < writes)
                    {
                        throw new InvalidOperationException("Cannot read the level.");
                    }
                };
            }
            else
            {
                level.OnWrite = () => throw new InvalidOperationException("Cannot write the level.");
            }

            Assert.Throws<InvalidOperationException>(() => producer.DrainParameters(channel));
            Assert.That(channel.PendingCount, Is.EqualTo(1));
            Assert.That(calls, Is.Zero);
            level.OnRead = null;
            level.OnWrite = null;
            Assert.That(producer.DrainParameters(channel), Is.EqualTo(1));
            Assert.That(calls, Is.EqualTo(1));
            Assert.That(writes, Is.EqualTo(1));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void AWorkerCanClearAnUnsentHitAndPostTheSameValueAgain(bool replace)
        {
            DspLiveGraphProducer producer = PrepareHit(out HitSource source);
            DspLiveParameterChannel channel = new(2);
            Assert.That(channel.TryWrite(new("note", "trigger"), 1f), Is.True);
            Assert.That(channel.TryWrite(new("note", "gain"), 0f), Is.True);
            source.BeforeGain = gain =>
            {
                Thread worker = new(() =>
                {
                    channel.ClearPending();
                    if (replace)
                    {
                        channel.TryWrite(new("note", "trigger"), 1f);
                        channel.TryWrite(new("note", "gain"), 0.25f);
                    }
                });
                worker.Start();
                Assert.That(worker.Join(TimeSpan.FromSeconds(5)), Is.True);
                Assert.That(channel.TryReadNext(out _, out _), Is.False);
                throw new InvalidOperationException("Interrupted level.");
            };
            Assert.Throws<InvalidOperationException>(() => producer.DrainParameters(channel));
            Assert.That(source.Hits, Is.Zero);
            Assert.That(channel.PendingCount, Is.EqualTo(replace ? 2 : 0));
            Assert.That(channel.CoalescedCount, Is.Zero);
            source.BeforeGain = null;
            Assert.That(producer.DrainParameters(channel), Is.EqualTo(replace ? 2 : 0));
            Assert.That(source.Hits, Is.EqualTo(replace ? 1 : 0));
            if (replace)
            {
                Assert.That(source.GainAtHit, Is.EqualTo(0.25f));
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ClearingASharedUpdateCountsTheStageThatAcceptedIt(bool hit)
        {
            DspChain chain = new();
            HitEffect first = new();
            HitEffect second = new();
            if (hit)
            {
                first.MakeGainWriteOnly();
                second.MakeGainWriteOnly();
            }

            chain.Add(first);
            chain.Add(second);
            DspLiveGraphProducer producer = PrepareHit(out _, chain);
            DspLiveParameterChannel channel = new(1);
            int writes = 0;
            first.OnWrite = () =>
            {
                ++writes;
                Thread worker = new(channel.ClearPending);
                worker.Start();
                Assert.That(worker.Join(TimeSpan.FromSeconds(5)), Is.True);
            };
            second.OnWrite = () => Assert.Fail("A cleared value reached the second stage.");
            Assert.That(channel.TryWrite(new("rack", "gain"), 0f), Is.True);
            Assert.That(producer.DrainParameters(channel), Is.EqualTo(1));
            Assert.That(channel.PendingCount, Is.Zero);
            Assert.That(producer.DrainParameters(channel), Is.Zero);
            Assert.That(writes, Is.EqualTo(1));
        }

        [TestCase(false, false)]
        [TestCase(true, false)]
        [TestCase(false, true)]
        [TestCase(true, true)]
        public void APartlyAppliedMuteStaysPendingUntilTheOtherStageIsReady(bool hideBoth, bool hideSupport)
        {
            DspChain chain = new();
            HitEffect first = new();
            HitEffect second = new();
            chain.Add(first);
            chain.Add(second);
            DspLiveGraphProducer producer = PrepareHit(out _, chain);
            DspLiveParameterChannel channel = new(2);
            first.HideSupport = hideSupport;
            second.HideSupport = hideSupport;
            first.OnWrite = () =>
            {
                first.Bypassed = hideBoth;
                second.Bypassed = true;
            };
            Assert.That(channel.TryWrite(new("rack", "accent"), 1f), Is.True);
            Assert.That(channel.TryWrite(new("rack", "gain"), 0f), Is.True);
            Assert.That(producer.DrainParameters(channel), Is.EqualTo(1));
            Assert.That(channel.PendingCount, Is.EqualTo(2));
            Assert.That(first.Hits, Is.Zero);
            Assert.That(producer.DrainParameters(channel), Is.Zero);
            first.Bypassed = false;
            second.Bypassed = false;
            Assert.That(producer.DrainParameters(channel), Is.EqualTo(2));
            Assert.That(first.GainAtHit, Is.Zero);
            Assert.That(second.GainAtHit, Is.Zero);
            Assert.That(second.Hits, Is.EqualTo(1));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ReplacingOrEditingAPartialBroadcastStartsAtTheFirstStage(bool replace)
        {
            DspChain chain = new();
            HitEffect first = new();
            HitEffect second = new();
            chain.Add(first);
            chain.Add(second);
            DspLiveGraphProducer producer = PrepareHit(out _, chain);
            DspLiveParameterChannel channel = new(1);
            first.OnWrite = () => second.Bypassed = true;
            Assert.That(channel.TryWrite(new("rack", "gain"), 0f), Is.True);
            Assert.That(producer.DrainParameters(channel), Is.EqualTo(1));
            second.Bypassed = false;
            int calls = 0;
            first.OnWrite = () => ++calls;
            if (replace)
            {
                Assert.That(channel.TryWrite(new("rack", "gain"), 0f), Is.True);
            }
            else
            {
                chain.Add(first);
            }

            Assert.That(producer.DrainParameters(channel), Is.EqualTo(1));
            Assert.That(calls, Is.EqualTo(replace ? 1 : 2));
        }

        [TestCase("gain", false, false)]
        [TestCase("0.gain", false, false)]
        [TestCase("gain", true, false)]
        [TestCase("gain", true, true)]
        [TestCase("0.gain", true, false)]
        public void AHiddenLevelKeepsTheFirstSuccessfulRead(string key, bool visibleDuringWarmup, bool shared)
        {
            DspChain chain = new();
            HitEffect effect = new() { Bypassed = true, HideSupport = true };
            HitEffect hidden = new() { Bypassed = true, HideSupport = true };
            chain.Add(effect);
            if (shared)
            {
                chain.Add(hidden);
            }

            DspLiveGraphProducer producer = PrepareHit(out _, chain);
            int reads = 0;
            effect.OnRead = () =>
            {
                if (visibleDuringWarmup)
                {
                    effect.Bypassed = false;
                }

                if (!effect.Bypassed && ++reads == 2)
                {
                    Assert.That(effect.TrySetParameter("gain", 0.5f), Is.True);
                }
            };
            Assert.That(producer.WarmParameter(new("rack", key)), Is.True);
            effect.Bypassed = false;
            hidden.Bypassed = false;
            DspLiveParameterChannel channel = new(1);
            Assert.That(channel.TryWrite(new("rack", key), 0.25f), Is.True);
            Assert.That(producer.DrainParameters(channel), Is.EqualTo(1));
            effect.OnRead = null;
            Assert.That(effect.TryGetParameter("gain", out float gain), Is.True);
            Assert.That(gain, Is.EqualTo(0.25f));
            producer.Reset();
            Assert.That(effect.TryGetParameter("gain", out gain), Is.True);
            Assert.That(gain, Is.EqualTo(1f));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ResetKeepsTheFirstGainReportedByTheDefaultSupportCheck(bool shared)
        {
            DspChain chain = new();
            if (shared)
            {
                chain.Add(new HitEffect());
            }

            CustomGain gain = new() { Enabled = !shared };
            chain.Add(gain);
            DspLiveGraphProducer producer = PrepareHit(out _, chain);
            Assert.That(producer.WarmParameter(new("rack", "gain")), Is.True);
            gain.Enabled = true;
            DspLiveParameterChannel channel = new(1);
            Assert.That(channel.TryWrite(new("rack", "gain"), 0.25f), Is.True);
            Assert.That(producer.DrainParameters(channel), Is.EqualTo(1));
            Assert.That(gain.Level, Is.EqualTo(0.25f));
            producer.Reset();
            Assert.That(gain.Level, Is.EqualTo(1f));

            Assert.That(producer.TryApplyParameter(new("rack", "gain"), 0.25f), Is.True);
            gain.Reject = true;
            producer.Reset();
            Assert.That(producer.TryApplyParameter(new("note", "trigger"), 1f), Is.False);
            gain.Enabled = true;
            gain.Reject = false;
            Assert.That(producer.TryApplyParameter(new("note", "trigger"), 1f), Is.True);
            Assert.That(gain.Level, Is.EqualTo(1f));
        }

        [TestCase("direct")]
        [TestCase("scheduled")]
        [TestCase("queued")]
        public void ResetRestoresAGainThatBecomesReadableDuringWarmup(string mode)
        {
            DspChain chain = new();
            HitEffect effect = new();
            chain.Add(effect);
            DspLiveGraphProducer producer = PrepareHit(out _, chain);
            int reads = 0;
            effect.OnRead = () => effect.Bypassed = ++reads == 1;
            Assert.That(producer.WarmParameter(new("rack", "0.gain")), Is.True);
            if (string.Equals(mode, "direct", StringComparison.Ordinal))
            {
                Assert.That(producer.TryApplyParameter(new("rack", "0.gain"), 0f), Is.True);
            }
            else if (string.Equals(mode, "scheduled", StringComparison.Ordinal))
            {
                Assert.That(producer.TryScheduleParameter(0, new("rack", "0.gain"), 0f), Is.True);
                producer.Render(new float[256], 256, 1, 0);
            }
            else
            {
                DspLiveParameterChannel channel = new(1);
                Assert.That(channel.TryWrite(new("rack", "0.gain"), 0f), Is.True);
                Assert.That(producer.DrainParameters(channel), Is.EqualTo(1));
            }

            Assert.That(effect.TryGetParameter("gain", out float gain), Is.True);
            Assert.That(gain, Is.Zero);
            producer.Reset();
            Assert.That(effect.TryGetParameter("gain", out gain), Is.True);
            Assert.That(gain, Is.EqualTo(1f));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ASharedDescriptorStillAppliesWhenSupportIsTemporarilyHidden(bool both)
        {
            DspChain chain = new();
            HitEffect first = new();
            HitEffect second = new();
            first.HideSupport = true;
            first.Bypassed = true;
            second.HideSupport = true;
            second.Bypassed = both;
            chain.Add(first);
            chain.Add(second);
            DspLiveGraphProducer producer = PrepareHit(out _, chain);
            DspLiveParameterChannel channel = new(2);
            second.OnWrite = () => first.Bypassed = false;
            Assert.That(channel.TryWrite(new("rack", "gain"), 0f), Is.True);
            Assert.That(channel.TryWrite(new("rack", "accent"), 1f), Is.True);
            Assert.That(producer.DrainParameters(channel), Is.Zero);
            Assert.That(channel.PendingCount, Is.EqualTo(2));
            first.Bypassed = false;
            second.Bypassed = false;
            Assert.That(producer.DrainParameters(channel), Is.EqualTo(2));
            Assert.That(first.Hits, Is.EqualTo(1));
            Assert.That(first.GainAtHit, Is.Zero);
            Assert.That(second.GainAtHit, Is.Zero);
        }

        [Test]
        public void ARejectedSourceLevelKeepsItsHitPendingUntilTheLatestValueIsAccepted()
        {
            DspLiveGraphProducer producer = PrepareHit(out HitSource source);
            Assert.That(producer.WarmParameter(new("note", "gain")), Is.True);
            DspLiveParameterChannel channel = new(2);
            Assert.That(channel.TryWrite(new("note", "trigger"), 1f), Is.True);
            Assert.That(channel.TryWrite(new("note", "gain"), 0f), Is.True);
            source.RejectGain = true;
            Assert.That(producer.DrainParameters(channel), Is.Zero);
            Assert.That(source.Hits, Is.Zero);
            Assert.That(channel.PendingCount, Is.EqualTo(2));
            Assert.That(channel.TryWrite(new("note", "gain"), 0.25f), Is.True);
            Assert.That(producer.DrainParameters(channel), Is.Zero);
            Assert.That(channel.PendingCount, Is.EqualTo(2));
            Assert.That(source.Hits, Is.Zero);
            source.RejectGain = false;
            source.Hidden = false;
            Assert.That(producer.DrainParameters(channel), Is.EqualTo(2));
            Assert.That(source.Hits, Is.EqualTo(1));
            Assert.That(source.GainAtHit, Is.EqualTo(0.25f));
            Assert.That(channel.PendingCount, Is.Zero);
        }

        [TestCase(false, TestName = "A rejected stage holds the rack hit and lets another node play")]
        [TestCase(true, TestName = "A rejected stage holds a trigger that shares its key")]
        public void ARejectedBroadcastResumesAtTheFirstUnfinishedStage(bool mixed)
        {
            DspChain chain = new();
            int writes = 0;
            HitEffect first = new() { OnWrite = () => ++writes };
            HitEffect second = new() { RejectGain = true };
            chain.Add(first);
            chain.Add(second);
            int triggers = 0;
            if (mixed)
            {
                HitEffect last = new() { OnWrite = () => ++triggers };
                last.MakeGainWriteOnly();
                chain.Add(last);
            }

            DspLiveGraphProducer producer = PrepareHit(out HitSource source, chain);
            DspLiveParameterChannel channel = new(3);
            if (mixed)
            {
                first.Bypassed = second.Bypassed = true;
                Assert.That(producer.WarmParameter(new("rack", "gain")), Is.True);
                first.Bypassed = second.Bypassed = false;
            }

            Assert.That(channel.TryWrite(new("rack", "accent"), 1f), Is.True);
            Assert.That(channel.TryWrite(new("rack", "gain"), 0f), Is.True);
            Assert.That(channel.TryWrite(new("note", "trigger"), 1f), Is.True);
            Assert.That(producer.DrainParameters(channel), Is.EqualTo(2));
            Assert.That(channel.PendingCount, Is.EqualTo(2));
            Assert.That(source.Hits, Is.EqualTo(1));
            Assert.That(triggers + second.Hits, Is.Zero);
            second.RejectGain = false;
            Assert.That(producer.DrainParameters(channel), Is.EqualTo(2));
            Assert.That(channel.PendingCount, Is.Zero);
            Assert.That(writes, Is.EqualTo(1));
            Assert.That(triggers, Is.EqualTo(mixed ? 1 : 0));
            Assert.That(second.Hits, Is.EqualTo(1));
            Assert.That(second.GainAtHit, Is.Zero);
            Assert.That(second.TryGetParameter("gain", out float gain), Is.True);
            Assert.That(gain, Is.Zero);
        }

        [Test]
        public void ReplacingALevelKeepsEveryRefusalUntilItsStageRecovers()
        {
            DspChain chain = new();
            HitEffect first = new();
            HitEffect second = new() { RejectGain = true };
            int hits = 0;
            HitEffect trigger = new() { OnWrite = () => ++hits };
            trigger.MakeGainWriteOnly();
            chain.Add(first);
            chain.Add(second);
            chain.Add(trigger);
            DspLiveGraphProducer producer = PrepareHit(out _, chain);
            DspLiveParameterChannel channel = new(2);
            Assert.That(channel.TryWrite(new("rack", "gain"), 0f), Is.True);
            Assert.That(channel.TryWrite(new("rack", "accent"), 1f), Is.True);
            Assert.That(producer.DrainParameters(channel), Is.EqualTo(1));
            first.RejectGain = true;
            Assert.That(channel.TryWrite(new("rack", "gain"), 0.25f), Is.True);
            Assert.That(producer.DrainParameters(channel), Is.Zero);
            first.RejectGain = false;
            second.Bypassed = true;
            producer.DrainParameters(channel);
            Assert.That(channel.PendingCount, Is.EqualTo(2));
            Assert.That(hits + second.Hits, Is.Zero);
            second.Bypassed = second.RejectGain = false;
            Assert.That(producer.DrainParameters(channel), Is.EqualTo(2));
            Assert.That(first.GainAtHit, Is.EqualTo(0.25f));
            Assert.That(second.GainAtHit, Is.EqualTo(0.25f));
            Assert.That(hits, Is.EqualTo(1));
            Assert.That(channel.PendingCount, Is.Zero);
        }

        [TestCase(false, false)]
        [TestCase(false, true)]
        [TestCase(true, false)]
        [TestCase(true, true)]
        public void TwoSharedHitsWaitForBothRefusedLevels(bool reverse, bool replace)
        {
            DspChain chain = new();
            HitEffect levels = new() { RejectGain = true, RejectAccent = true };
            levels.MakeAccentReadable();
            float heard = -1f;
            HitEffect triggers = new() { OnWrite = () => heard = levels.GainAtHit };
            triggers.MakeGainWriteOnly();
            chain.Add(levels);
            chain.Add(triggers);
            DspLiveGraphProducer producer = PrepareHit(out HitSource source, chain);
            DspLiveParameterChannel channel = new(3);
            Assert.That(channel.TryBind(new("rack", reverse ? "accent" : "gain"), out _), Is.True);
            Assert.That(channel.TryWrite(new("rack", "gain"), 0f), Is.True);
            Assert.That(channel.TryWrite(new("rack", "accent"), 0.5f), Is.True);
            Assert.That(producer.DrainParameters(channel), Is.Zero);
            levels.RejectGain = false;
            if (replace)
            {
                Assert.That(channel.TryWrite(new("rack", "accent"), 0.25f), Is.True);
            }

            Assert.That(channel.TryWrite(new("note", "trigger"), 1f), Is.True);
            producer.DrainParameters(channel);
            Assert.That(source.Hits, Is.EqualTo(1));
            Assert.That(heard, Is.EqualTo(-1f));
            Assert.That(channel.PendingCount, Is.EqualTo(2));
            if (replace)
            {
                Assert.That(producer.TryScheduleParameter(1, new("rack", "gain"), 0.75f), Is.True);
                Assert.That(chain.Remove(triggers), Is.True);
                triggers = new HitEffect { OnWrite = triggers.OnWrite };
                triggers.MakeGainWriteOnly();
                chain.Add(triggers);
                producer.DrainParameters(channel);
                Assert.That(channel.PendingCount, Is.EqualTo(2));
                producer.Render(new float[4], 4, 1, 0);
                Assert.That(producer.RenderedFrames, Is.EqualTo(4L));
                Assert.That(levels.TryGetParameter("gain", out float gain), Is.True);
                Assert.That(gain, Is.EqualTo(0.75f));
                Assert.That(heard, Is.EqualTo(-1f));
            }

            levels.RejectAccent = false;
            Assert.That(producer.DrainParameters(channel), Is.EqualTo(2));
            Assert.That(heard, Is.EqualTo(replace ? 0.25f : 0.5f));
            Assert.That(triggers.Hits, Is.EqualTo(1));
            Assert.That(channel.PendingCount, Is.Zero);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ARepostCannotSkipAnotherSharedLevel(bool refuse)
        {
            DspChain chain = new();
            DspLiveParameterChannel channel = new(2);
            HitEffect levels = new() { RejectAccent = refuse };
            levels.MakeAccentReadable();
            levels.OnWrite = () =>
            {
                levels.OnWrite = null;
                Assert.That(channel.TryWrite(new("rack", "gain"), 0.25f), Is.True);
            };
            int hits = 0;
            HitEffect triggers = new()
            {
                OnWrite = () =>
                {
                    ++hits;
                    Assert.That(levels.GainAtHit, Is.EqualTo(0.5f));
                },
            };
            triggers.MakeGainWriteOnly();
            chain.Add(levels);
            chain.Add(triggers);
            DspLiveGraphProducer producer = PrepareHit(out _, chain);
            Assert.That(channel.TryWrite(new("rack", "gain"), 0f), Is.True);
            Assert.That(channel.TryWrite(new("rack", "accent"), 0.5f), Is.True);
            producer.DrainParameters(channel);
            if (refuse)
            {
                Assert.That(hits, Is.Zero);
                levels.RejectAccent = false;
                producer.DrainParameters(channel);
            }

            Assert.That(hits, Is.EqualTo(refuse ? 1 : 2));
            Assert.That(triggers.Hits, Is.EqualTo(1));
            Assert.That(channel.PendingCount, Is.Zero);
        }

        [Test]
        public void ARefusedLevelHoldsTheNextSharedHitAcrossRetries()
        {
            DspChain chain = new();
            HitEffect first = new();
            first.MakeAccentReadable();
            HitEffect second = new() { RejectGain = true };
            HitEffect last = new();
            last.MakeGainWriteOnly();
            chain.Add(first);
            chain.Add(second);
            chain.Add(last);
            DspLiveGraphProducer producer = PrepareHit(out _, chain);
            DspLiveParameterChannel channel = new(2);
            Assert.That(channel.TryWrite(new("rack", "gain"), 0f), Is.True);
            Assert.That(channel.TryWrite(new("rack", "accent"), 1f), Is.True);
            Assert.That(producer.DrainParameters(channel), Is.EqualTo(1));
            Assert.That(second.Hits, Is.Zero);
            Assert.That(channel.PendingCount, Is.EqualTo(2));
            second.RejectGain = false;
            Assert.That(producer.DrainParameters(channel), Is.EqualTo(2));
            Assert.That(second.Hits, Is.EqualTo(1));
            Assert.That(second.GainAtHit, Is.Zero);
            Assert.That(channel.PendingCount, Is.Zero);
        }

        [TestCase(true, TestName = "A shared hit resumes past a skipped stage")]
        [TestCase(false, TestName = "A resumed hit can skip a later hidden stage")]
        public void ARefusedLevelCanRecoverWhileAnotherStageStaysHidden(bool skipFirst)
        {
            DspChain chain = new();
            HitEffect hidden = new() { Bypassed = true };
            HitEffect level = new() { RejectGain = true };
            int hits = 0;
            HitEffect trigger = new() { OnWrite = () => ++hits };
            trigger.MakeGainWriteOnly();
            chain.Add(skipFirst ? hidden : level);
            chain.Add(skipFirst ? level : hidden);
            chain.Add(trigger);
            DspLiveGraphProducer producer = PrepareHit(out _, chain);
            DspLiveParameterChannel channel = new(2);
            Assert.That(channel.TryWrite(new("rack", "gain"), 0f), Is.True);
            Assert.That(channel.TryWrite(new("rack", "accent"), 1f), Is.True);
            Assert.That(producer.DrainParameters(channel), Is.Zero);
            Assert.That(channel.PendingCount, Is.EqualTo(2));
            level.RejectGain = false;
            level.AddSharedKey("gain", () => ++hits);
            producer.Reset();
            Assert.That(producer.DrainParameters(channel), Is.Zero);
            Assert.That(hits, Is.Zero);
            level.AddSharedKey("gain");
            Assert.That(producer.DrainParameters(channel), Is.EqualTo(2));
            Assert.That(hits, Is.EqualTo(1));
            Assert.That(level.Hits, Is.EqualTo(1));
            Assert.That(level.GainAtHit, Is.Zero);
            Assert.That(channel.PendingCount, Is.Zero);
        }

        [TestCase(false, TestName = "One broadcast can unlock its next stage")]
        [TestCase(true, TestName = "Separate stage keys set the later level before the earlier hit")]
        public void IndexedControlsSetTheLevelFirstWhileABroadcastKeepsStageOrder(bool separate)
        {
            HitEffect level = new() { RejectGain = !separate };
            HitEffect trigger = new();
            trigger.MakeGainWriteOnly();
            float heard = -1f;
            trigger.OnWrite = () =>
            {
                Assert.That(level.TryGetParameter("gain", out heard), Is.True);
                level.RejectGain = false;
            };
            DspChain chain = new();
            chain.Add(trigger);
            chain.Add(level);
            DspLiveGraphProducer producer = PrepareHit(out _, chain);
            DspLiveParameterChannel channel = new(2);
            if (separate)
            {
                Assert.That(channel.TryWrite(new("rack", "0.gain"), 0f), Is.True);
            }

            Assert.That(channel.TryWrite(new("rack", separate ? "1.gain" : "gain"), 0f), Is.True);
            Assert.That(producer.DrainParameters(channel), Is.EqualTo(separate ? 2 : 1));
            Assert.That(heard, Is.EqualTo(separate ? 0f : 1f));
            Assert.That(level.TryGetParameter("gain", out float gain), Is.True);
            Assert.That(gain, Is.Zero);
            Assert.That(channel.PendingCount, Is.Zero);
        }

        [Test]
        public void ARejectedNewLevelCannotBlockAnotherNode()
        {
            DspLiveParameterChannel channel = new(4);
            HitEffect levels = new();
            levels.MakeAccentReadable();
            levels.AddSharedKey("other");
            HitEffect middle = new();
            middle.AddSharedKey("other", () => Assert.Fail("This stage became a level."));
            middle.MakeGainWriteOnly();
            HitEffect end = new();
            int otherHits = 0;
            end.AddSharedKey("other", () => ++otherHits);
            end.MakeGainWriteOnly();
            DspChain chain = new();
            chain.Add(levels);
            chain.Add(middle);
            chain.Add(end);
            DspLiveGraphProducer producer = PrepareHit(out HitSource source, chain);
            levels.OnWrite = () =>
            {
                middle.MakeAccentReadable();
                middle.AddSharedKey("other");
                middle.RejectAccent = true;
            };
            Assert.That(channel.TryWrite(new("rack", "accent"), 0.25f), Is.True);
            Assert.That(channel.TryWrite(new("rack", "other"), 0.5f), Is.True);
            Assert.That(channel.TryWrite(new("rack", "gain"), 0.75f), Is.True);
            Assert.That(channel.TryWrite(new("note", "trigger"), 1f), Is.True);
            producer.DrainParameters(channel);
            Assert.That(source.Hits, Is.EqualTo(1));
            Assert.That(end.Hits, Is.Zero);
            Assert.That(channel.PendingCount, Is.EqualTo(3));
            middle.RejectAccent = false;
            producer.DrainParameters(channel);
            Assert.That(source.Hits, Is.EqualTo(1));
            Assert.That(otherHits, Is.EqualTo(1));
            Assert.That(end.Hits, Is.EqualTo(1));
            Assert.That(channel.PendingCount, Is.Zero);
        }

        [Test]
        public void AResetInsideAFailedDrainCannotUndoAMuteBeforeItsHit()
        {
            DspLiveParameterChannel channel = new(3);
            HitEffect level = new();
            DspChain chain = new();
            chain.Add(level);
            DspLiveGraphProducer producer = PrepareHit(out HitSource source, chain);
            level.OnWrite = () =>
            {
                level.OnWrite = null;
                producer.Reset();
                throw new InvalidOperationException("setter");
            };
            Assert.That(channel.TryWrite(new("note", "trigger"), 1f), Is.True);
            Assert.That(channel.TryWrite(new("note", "gain"), 0f), Is.True);
            Assert.That(channel.TryWrite(new("rack", "gain"), 0.25f), Is.True);
            Assert.Throws<InvalidOperationException>(() => producer.DrainParameters(channel));
            Assert.That(channel.PendingCount, Is.EqualTo(2));
            Assert.That(producer.DrainParameters(channel), Is.EqualTo(2));
            Assert.That(source.Hits, Is.EqualTo(1));
            Assert.That(source.GainAtHit, Is.Zero);
        }

        [TestCase(16)]
        [TestCase(17)]
        [TestCase(32)]
        [TestCase(33)]
        [TestCase(256)]
        public void KeysKeepTheirSettersAfterGrowthAndChangesInOrder(int count)
        {
            HitEffect effect = new();
            string[] keys = new string[count];
            int last = -1;
            for (int i = 0; i < count; ++i)
            {
                int slot = i;
                string key = $"music/swell/velocity/{slot}";
                effect.AddSharedKey(key, () => last = slot);
                keys[i] = new string(key.ToCharArray());
            }

            for (int pass = 0; pass < 3; ++pass)
            {
                if (pass == 2)
                {
                    effect.AddSharedKey(keys[1], () => last = count);
                }

                int stride =
                    pass == 0 ? 1
                    : pass == 1 ? 5
                    : count - 1;
                for (int i = 0; i < count; ++i)
                {
                    int index = i * stride % count;
                    string key = keys[index];
                    Assert.That(effect.TryGetParameterDescriptor(key, out DspParameterDescriptor descriptor), Is.True);
                    Assert.That(descriptor.Key, Is.EqualTo(key));
                    Assert.That(effect.TrySetParameter(key, 0.5f), Is.True);
                    Assert.That(last, Is.EqualTo(pass == 2 && index == 1 ? count : index));
                    Assert.That(effect.SupportsParameter("music/swell/velocity/missing"), Is.False);
                }
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ReusingSlotsChecksTheCurrentGraphAndItsLastStage(bool refuse)
        {
            DspLiveParameterChannel channel = new(3);
            string[] keys = { "arm", "hear", "accent" };
            for (int pass = 0; pass < 2; ++pass)
            {
                channel.ClearPending();
                HitEffect levels = new();
                levels.AddSharedKey("arm");
                levels.AddSharedKey("hear");
                levels.MakeAccentReadable();
                HitEffect end = new();
                float heard = -1f;
                end.AddSharedKey("arm", () => end.MakeAccentReadable());
                end.AddSharedKey("hear", () => heard = end.GainAtHit);
                end.RejectAccent = refuse;
                DspChain chain = new();
                chain.Add(levels);
                chain.Add(end);
                DspLiveGraphProducer producer = PrepareHit(out _, chain);
                for (int i = 0; i < keys.Length; ++i)
                {
                    string key = keys[pass == 0 ? i : keys.Length - i - 1];
                    Assert.That(producer.WarmParameter(new("rack", key)), Is.True);
                }

                for (int i = 0; i < keys.Length; ++i)
                {
                    string copy = new(keys[i].ToCharArray());
                    Assert.That(channel.TryBind(new("rack", copy), out int slot), Is.True);
                    Assert.That(slot, Is.EqualTo(i));
                    Assert.That(channel.TryWriteBound(slot, i == 2 ? 0.25f : 1f), Is.True);
                }

                producer.DrainParameters(channel);
                if (refuse)
                {
                    Assert.That(heard, Is.EqualTo(-1f));
                    end.RejectAccent = false;
                    producer.DrainParameters(channel);
                }

                Assert.That(heard, Is.EqualTo(0.25f));
                Assert.That(end.Hits, Is.Zero);
                Assert.That(channel.PendingCount, Is.Zero);
                producer.Reset();
                Assert.That(end.GainAtHit, Is.Zero);
            }
        }

        [Test]
        public void ASharedHitWaitsForANewLevelInFrontOfAnotherTrigger()
        {
            DspLiveParameterChannel channel = new(3);
            HitEffect levels = new();
            levels.AddSharedKey("first");
            levels.MakeAccentReadable();
            HitEffect middle = new();
            float heard = -1f;
            middle.AddSharedKey("first", () => heard = middle.GainAtHit);
            middle.MakeGainWriteOnly();
            HitEffect end = new();
            end.MakeGainWriteOnly();
            DspChain chain = new();
            chain.Add(levels);
            chain.Add(middle);
            chain.Add(end);
            DspLiveGraphProducer producer = PrepareHit(out _, chain);
            levels.OnWrite = () => middle.MakeAccentReadable();
            Assert.That(channel.TryWrite(new("rack", "first"), 0.25f), Is.True);
            Assert.That(channel.TryWrite(new("rack", "accent"), 0.5f), Is.True);
            Assert.That(channel.TryWrite(new("rack", "gain"), 0.75f), Is.True);
            Assert.That(producer.DrainParameters(channel), Is.EqualTo(3));
            Assert.That(heard, Is.EqualTo(0.5f));
            Assert.That(end.Hits, Is.EqualTo(1));
            Assert.That(channel.PendingCount, Is.Zero);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void AResetFromTheLastOfThreeSharedLevelsCannotUndoTheOthers(bool fail)
        {
            DspLiveParameterChannel channel = new(3);
            HitEffect levels = new();
            levels.AddSharedKey("first");
            levels.MakeAccentReadable();
            HitEffect triggers = new();
            float heard = -1f;
            triggers.AddSharedKey("first", () => heard = levels.GainAtHit);
            triggers.MakeGainWriteOnly();
            DspChain chain = new();
            chain.Add(levels);
            chain.Add(triggers);
            DspLiveGraphProducer producer = PrepareHit(out _, chain);
            levels.OnWrite = () =>
            {
                levels.OnWrite = null;
                producer.Reset();
                if (fail)
                {
                    throw new InvalidOperationException("setter");
                }
            };

            Assert.That(channel.TryWrite(new("rack", "first"), 0.25f), Is.True);
            Assert.That(channel.TryWrite(new("rack", "accent"), 0.5f), Is.True);
            Assert.That(channel.TryWrite(new("rack", "gain"), 0.75f), Is.True);
            if (fail)
            {
                Assert.Throws<InvalidOperationException>(() => producer.DrainParameters(channel));
                Assert.That(heard, Is.EqualTo(-1f));
                Assert.That(levels.GainAtHit, Is.EqualTo(0.5f));
            }

            Assert.That(producer.DrainParameters(channel), Is.EqualTo(3));
            Assert.That(heard, Is.EqualTo(0.5f));
            Assert.That(levels.GainAtHit, Is.EqualTo(0.5f));
            producer.Reset();
            Assert.That(levels.GainAtHit, Is.Zero);
            Assert.That(channel.PendingCount, Is.Zero);
        }

        [TestCase("accent")]
        [TestCase("gain")]
        public void ResetDuringABroadcastKeepsTheValueWhenATriggerBecomesALevel(string key)
        {
            DspLiveParameterChannel channel = new(2);
            DspChain chain = new();
            HitEffect levels = new();
            levels.MakeAccentReadable();
            HitEffect triggers = new();
            triggers.MakeGainWriteOnly();
            chain.Add(levels);
            chain.Add(triggers);
            DspLiveGraphProducer producer = PrepareHit(out _, chain);
            float? first = null;
            levels.OnWrite = () =>
            {
                levels.OnWrite = null;
                producer.Reset();
                triggers.RecordLevel(key, value => first ??= value);
            };
            Assert.That(channel.TryWrite(new("rack", "accent"), 0.25f), Is.True);
            Assert.That(channel.TryWrite(new("rack", "gain"), 0.75f), Is.True);
            producer.DrainParameters(channel);
            Assert.That(first, Is.EqualTo(string.Equals(key, "gain", StringComparison.Ordinal) ? 0.75f : 0.25f));
            Assert.That(channel.PendingCount, Is.Zero);
        }

        [TestCase(false, false, TestName = "A repeating shared hit lets the next hit play")]
        [TestCase(true, false, TestName = "A shared trigger can repost its key as a level")]
        [TestCase(true, true, TestName = "An earlier stage can repost a shared key as a level")]
        public void ARepostedKeyCanChangeBeforeTheNextHit(bool disable, bool fromLevel)
        {
            DspLiveParameterChannel channel = new(2);
            DspChain chain = new();
            HitEffect level = new();
            HitEffect trigger = new() { HideSupport = true };
            trigger.MakeGainWriteOnly();
            HitEffect sender = fromLevel ? level : trigger;
            sender.OnWrite = () =>
            {
                if (disable)
                {
                    trigger.Bypassed = true;
                    sender.OnWrite = null;
                }

                Assert.That(channel.TryWrite(new("rack", "gain"), 0f), Is.True);
            };
            chain.Add(level);
            chain.Add(trigger);
            DspLiveGraphProducer producer = PrepareHit(out _, chain);
            Assert.That(channel.TryWrite(new("rack", "gain"), 0.75f), Is.True);
            Assert.That(channel.TryWrite(new("rack", "accent"), 1f), Is.True);
            Assert.That(producer.DrainParameters(channel), Is.EqualTo(disable ? 3 : 4));
            Assert.That(level.Hits, Is.EqualTo(1));
            Assert.That(level.GainAtHit, Is.EqualTo(disable ? 0f : 0.75f));
            Assert.That(channel.PendingCount, Is.EqualTo(disable ? 0 : 1));
        }

        [Test]
        public void RepeatingSharedKeysCannotKeepAnAccentWaitingAcrossDrains()
        {
            DspLiveParameterChannel channel = new(5);
            DspChain chain = new();
            HitEffect levels = new();
            HitEffect hits = new();
            int repeats = 0;
            for (int index = 0; index < 4; ++index)
            {
                string key = "key" + index;
                levels.AddSharedKey(key);
                hits.AddSharedKey(key, () =>
                {
                    ++repeats;
                    Assert.That(channel.TryWrite(new("rack", key), 0.25f), Is.True);
                });
                Assert.That(channel.TryWrite(new("rack", key), 0.25f), Is.True);
            }

            chain.Add(levels);
            chain.Add(hits);
            DspLiveGraphProducer producer = PrepareHit(out _, chain);
            Assert.That(channel.TryWrite(new("rack", "accent"), 1f), Is.True);
            for (int pass = 0; pass < 3; ++pass)
            {
                producer.DrainParameters(channel);
            }

            Assert.That(repeats, Is.EqualTo(9));
            Assert.That(levels.Hits, Is.EqualTo(1));
            Assert.That(channel.PendingCount, Is.EqualTo(4));
            Assert.That(channel.TryReadNext(out _, out float value), Is.True);
            Assert.That(value, Is.EqualTo(0.25f));
        }

        [TestCase("0.gain")]
        [TestCase("gain")]
        public void ARefusedCustomLevelCanDisappearUntilTheNextPump(string key)
        {
            DspChain chain = new();
            CustomGain gain = new() { Enabled = true, Reject = true };
            HitEffect hits = new();
            hits.MakeGainWriteOnly();
            chain.Add(gain);
            chain.Add(hits);
            DspLiveGraphProducer producer = PrepareHit(out _, chain);
            Assert.That(producer.WarmParameter(new("rack", key)), Is.True);
            DspLiveParameterChannel channel = new(2);
            Assert.That(channel.TryWrite(new("rack", key), 0f), Is.True);
            Assert.That(channel.TryWrite(new("rack", "accent"), 1f), Is.True);
            Assert.That(producer.DrainParameters(channel), Is.Zero);
            Assert.That(channel.PendingCount, Is.EqualTo(2));
            Assert.That(hits.Hits, Is.Zero);
            Assert.That(channel.TryWrite(new("rack", key), 0.25f), Is.True);
            Assert.That(producer.DrainParameters(channel), Is.Zero);
            Assert.That(channel.PendingCount, Is.EqualTo(2));
            Assert.That(hits.Hits, Is.Zero);
            gain.Reject = false;
            gain.Enabled = true;
            Assert.That(producer.DrainParameters(channel), Is.EqualTo(2));
            Assert.That(gain.Level, Is.EqualTo(0.25f));
            Assert.That(hits.Hits, Is.EqualTo(1));
            Assert.That(channel.PendingCount, Is.Zero);
        }

        [Test]
        public void AThrowAfterTheHitDoesNotReplayIt()
        {
            DspLiveGraphProducer producer = PrepareHit(out HitSource source);
            DspLiveParameterChannel channel = new(1);
            Assert.That(channel.TryWrite(new("note", "trigger"), 1f), Is.True);
            source.AfterHit = () => throw new InvalidOperationException("After the hit.");
            Assert.Throws<InvalidOperationException>(() => producer.DrainParameters(channel));
            Assert.That(producer.DrainParameters(channel), Is.Zero);
            Assert.That(source.Hits, Is.EqualTo(1));
        }

        [Test]
        public void BoundedLatestWinsChannelCoalescesDuplicatesAndDropsOverflow()
        {
            DspLiveParameterChannel channel = new(capacity: 2);
            Assert.That(channel.Capacity, Is.EqualTo(2));

            Assert.That(channel.TryWrite(new("osc", "frequencyHz"), 220f), Is.True);
            Assert.That(channel.TryWrite(new("osc", "frequencyHz"), 440f), Is.True);
            Assert.That(channel.TryWrite(new("filter", "frequencyHz"), 1200f), Is.True);
            Assert.That(channel.TryWrite(new("env", "decaySeconds"), 0.5f), Is.False);
            Assert.That(channel.DroppedCount, Is.EqualTo(1));
            Assert.That(channel.CoalescedCount, Is.EqualTo(1));
            Assert.That(channel.PendingCount, Is.EqualTo(2));

            // Invalid inputs are refused without incrementing dropped count.
            Assert.That(channel.TryWrite(new("", "frequencyHz"), 100f), Is.False);
            Assert.That(channel.TryWrite(new("osc", " "), 100f), Is.False);
            Assert.That(channel.TryWrite(new("osc", "frequencyHz"), float.NaN), Is.False);
            Assert.That(channel.TryWrite(new("osc", "frequencyHz"), float.PositiveInfinity), Is.False);

            List<(DspParameterAddress Address, float Value)> drained = new();
            while (channel.TryReadNext(out DspParameterAddress address, out float value))
            {
                drained.Add((address, value));
            }

            Assert.That(drained.Count, Is.EqualTo(2));
            Assert.That(drained[0].Address, Is.EqualTo(new DspParameterAddress("osc", "frequencyHz")));
            Assert.That(drained[0].Value, Is.EqualTo(440f));
            Assert.That(drained[1].Address, Is.EqualTo(new DspParameterAddress("filter", "frequencyHz")));
            Assert.That(drained[1].Value, Is.EqualTo(1200f));
            Assert.That(channel.PendingCount, Is.EqualTo(0));

            // Bound slot identities stay immutable after draining: overflow keys are dropped and never hijack bound slots.
            Assert.That(channel.TryWrite(new("env", "decaySeconds"), 0.5f), Is.False);
            Assert.That(channel.DroppedCount, Is.EqualTo(2));
            Assert.That(channel.TryBind(new("osc", "frequencyHz"), out int oscSlot), Is.True);
            Assert.That(channel.TryWriteBound(oscSlot, 880f), Is.True);
            Assert.That(channel.TryReadNext(out DspParameterAddress bound, out float boundValue), Is.True);
            Assert.That(bound, Is.EqualTo(new DspParameterAddress("osc", "frequencyHz")));
            Assert.That(boundValue, Is.EqualTo(880f));
        }

        [TestCase(2f)]
        [TestCase(3f)]
        public void ClearingARepeatedHitCannotChangeTheNextValue(float replacement)
        {
            DspLiveGraphProducer producer = PrepareHit(out HitSource source);
            DspLiveParameterChannel channel = new(1);
            Assert.That(channel.TryBind(new("note", "tick"), out int slot), Is.True);
            Assert.That(producer.WarmParameter(new("note", "tick")), Is.True);
            float last = 0f;
            source.OnTick = value =>
            {
                last = value;
                if (source.Ticks == 1)
                {
                    Assert.That(channel.TryWriteBound(slot, 2f), Is.True);
                    Thread worker = new(() =>
                    {
                        channel.ClearPending();
                        _ = channel.TryWriteBound(slot, replacement);
                    });
                    worker.Start();
                    Assert.That(worker.Join(TimeSpan.FromSeconds(5)), Is.True);
                }
            };
            Assert.That(channel.TryWriteBound(slot, 1f), Is.True);
            Assert.That(producer.DrainParameters(channel), Is.EqualTo(1));
            Assert.That(last, Is.EqualTo(1f));
            Assert.That(channel.PendingCount, Is.EqualTo(1));
            Assert.That(producer.DrainParameters(channel), Is.EqualTo(1));
            Assert.That(last, Is.EqualTo(replacement));
            Assert.That(channel.PendingCount, Is.Zero);
        }

        [Test]
        public void ConcurrentTriggersCanCoalesceButNeverRepeat()
        {
            const int Writes = 100_000;
            DspLiveParameterChannel channel = new(1);
            Assert.That(channel.TryBind(new("osc", "hit"), out int slot), Is.True);
            Assert.That(channel.TryWriteBound(slot, 1f), Is.True);
            int finished = 0;
            int consumed = 0;
            int repeated = 0;
            float last = 0f;
            Thread reader = new(() =>
            {
                while (Volatile.Read(ref finished) == 0 || 0 < channel.PendingCount)
                {
                    if (!channel.TryReadNext(out _, out float value))
                    {
                        Thread.Yield();
                        continue;
                    }

                    if (value <= last)
                    {
                        ++repeated;
                    }

                    last = value;
                    ++consumed;
                }
            });
            reader.Start();
            try
            {
                // Start the burst only after the reader has taken the first value.
                Assert.That(SpinWait.SpinUntil(() => channel.PendingCount == 0, TimeSpan.FromSeconds(5)), Is.True);
                for (int sequence = 2; sequence <= Writes; ++sequence)
                {
                    _ = channel.TryWriteBound(slot, sequence);
                    if ((sequence & 31) == 0)
                    {
                        Thread.Yield();
                    }
                }
            }
            finally
            {
                Volatile.Write(ref finished, 1);
                Assert.That(reader.Join(TimeSpan.FromSeconds(5)), Is.True);
            }

            Assert.That(last, Is.EqualTo((float)Writes));
            Assert.That(repeated, Is.Zero);
            Assert.That(consumed + channel.CoalescedCount, Is.EqualTo(Writes));
            Assert.That(channel.PendingCount, Is.Zero);
        }

        [Test]
        public void AnEmptySlotIsDistinctFromEveryFiniteValue()
        {
            DspLiveParameterChannel channel = new(1);
            Assert.That(channel.TryBind(new("osc", "gain"), out int slot), Is.True);
            Assert.That(channel.TryReadNext(out _, out _), Is.False);
            int[] values = { 0, int.MinValue, 1, int.MinValue + 1, 0x7F7FFFFF, unchecked((int)0xFF7FFFFF) };
            foreach (int bits in values)
            {
                Assert.That(channel.TryWriteBound(slot, 1f), Is.True);
                Assert.That(channel.TryWrite(new("osc", "gain"), BitConverter.Int32BitsToSingle(bits)), Is.True);
                Assert.That(channel.TryWriteBound(slot, float.NaN), Is.False);
                Assert.That(channel.TryWriteBound(slot, float.NegativeInfinity), Is.False);
                Assert.That(channel.TryReadNext(out _, out float value), Is.True);
                Assert.That(BitConverter.SingleToInt32Bits(value), Is.EqualTo(bits));
                Assert.That(channel.TryReadNext(out _, out _), Is.False);
            }

            Assert.That(channel.CoalescedCount, Is.EqualTo(values.Length));
            Assert.That(channel.TryWriteBound(slot, 0f), Is.True);
            channel.ClearPending();
            Assert.That(channel.TryReadNext(out _, out _), Is.False);
            Assert.That(channel.CoalescedCount, Is.Zero);
        }

        [Test]
        public void RingSinkShapesChannelLayoutsHandlesBusyStopLargeKeepAndConcurrentReopen()
        {
            // Mono -> stereo upmix and stereo -> 6-channel surround front L/R mapping.
            NativeLiveAudioRingSink monoSink = new();
            Assert.That(monoSink.TryOpen(48_000, 1), Is.True);
            float[] monoIn = new float[64];
            for (int i = 0; i < 64; ++i)
            {
                monoIn[i] = 0.75f;
            }

            Assert.That(monoSink.TryPush(monoIn, 64, out _), Is.True);
            float[] stereoOut = new float[64 * 2];
            Assert.That(monoSink.ReadBlock(stereoOut, 64, 2), Is.EqualTo(64));
            Assert.That(stereoOut[0], Is.EqualTo(0.75f).Within(1e-5f));
            Assert.That(stereoOut[1], Is.EqualTo(0.75f).Within(1e-5f));

            NativeLiveAudioRingSink stereoSink = new();
            Assert.That(stereoSink.TryOpen(48_000, 2), Is.True);
            float[] stereoIn = new float[64 * 2];
            for (int i = 0; i < 64; ++i)
            {
                stereoIn[i * 2] = 0.25f;
                stereoIn[(i * 2) + 1] = 0.75f;
            }

            Assert.That(stereoSink.TryPush(stereoIn, 64, out _), Is.True);
            float[] surroundOut = new float[64 * 6];
            Assert.That(stereoSink.ReadBlock(surroundOut, 64, 6), Is.EqualTo(64));
            Assert.That(surroundOut[0], Is.EqualTo(0.25f).Within(1e-5f));
            Assert.That(surroundOut[1], Is.EqualTo(0.75f).Within(1e-5f));
            Assert.That(surroundOut[2], Is.EqualTo(0f));
            Assert.That(surroundOut[5], Is.EqualTo(0f));

            // Stereo -> mono downmix.
            Assert.That(stereoSink.TryPush(stereoIn, 64, out _), Is.True);
            float[] monoOut = new float[64];
            Assert.That(stereoSink.ReadBlock(monoOut, 64, 1), Is.EqualTo(64));
            Assert.That(monoOut[0], Is.EqualTo(0.5f).Within(1e-5f));

            // Large keepSeconds must not overflow int and discard buffered frames.
            Assert.That(stereoSink.TryPush(stereoIn, 64, out _), Is.True);
            Assert.That(stereoSink.TryFlushAfter(1e9d, out long keptLarge), Is.True);
            Assert.That(0L < keptLarge, Is.True);
            Assert.That(stereoSink.BufferedSeconds, Is.GreaterThan(0d));

            // Exhaust all four segments, then restart before the audio thread reads again.
            Assert.That(stereoSink.TryOpen(48_000, 2), Is.True);
            for (int flush = 0; flush < 3; ++flush)
            {
                Assert.That(stereoSink.TryPush(stereoIn, 64, out _), Is.True);
                Assert.That(stereoSink.TryFlushAfter(0.001d, out _), Is.True);
            }

            Assert.That(stereoSink.TryPush(stereoIn, 64, out _), Is.True);
            Assert.That(stereoSink.TryFlushAfter(0.001d, out _), Is.False);
            stereoSink.Stop();
            Assert.That(stereoSink.BufferedSeconds, Is.Zero);
            Assert.That(stereoSink.TryPush(stereoOut, 64, out double recoveredBuffered), Is.True);
            Assert.That(recoveredBuffered, Is.EqualTo(64d / 48_000d));
            const int sampleCount = 256 * 2;
            float[] drained = new float[sampleCount];
            Assert.That(stereoSink.ReadBlock(drained, 256, 2), Is.EqualTo(64));
            for (int sample = 0; sample < sampleCount; ++sample)
            {
                Assert.That(drained[sample], Is.EqualTo(sample < stereoOut.Length ? 0.75f : 0f));
            }

            Assert.That(stereoSink.BufferedSeconds, Is.Zero);

            // Back-to-back flushes enforce keepSeconds from the playback cursor across predecessor segments.
            Assert.That(stereoSink.TryOpen(48_000, 1), Is.True);
            float[] firstSeg = new float[2_400];
            float[] secondSeg = new float[2_400];
            for (int i = 0; i < 2_400; ++i)
            {
                firstSeg[i] = 0.25f;
                secondSeg[i] = 0.75f;
            }

            Assert.That(stereoSink.TryPush(firstSeg, 2_400, out _), Is.True);
            Assert.That(stereoSink.TryFlushAfter(0.030d, out _), Is.True);
            Assert.That(stereoSink.TryPush(secondSeg, 2_400, out _), Is.True);
            // Second flush with 0.005s (240 frames) must trim the first segment too, never stacking > 240 frames.
            Assert.That(stereoSink.TryFlushAfter(0.005d, out _), Is.True);
            Assert.That(stereoSink.BufferedSeconds, Is.LessThanOrEqualTo((240d / 48_000d) + 1e-9d));

            // Stop() clears predecessor segments too so freshly pushed audio is heard immediately.
            stereoSink.Stop();
            Assert.That(stereoSink.BufferedSeconds, Is.EqualTo(0d));
            Assert.That(stereoSink.TryPush(secondSeg, 64, out _), Is.True);
            float[] afterStop = new float[64];
            Assert.That(stereoSink.ReadBlock(afterStop, 64, 1), Is.EqualTo(64));
            Assert.That(afterStop[0], Is.EqualTo(0.75f).Within(1e-5f));

            // Concurrent Close/TryOpen vs ReadBlock must never throw on the audio thread.
            int stopFlag = 0;
            int exceptions = 0;
            Exception caughtException = null;
            Thread reader = new Thread(() =>
            {
                float[] audioBuf = new float[128 * 2];
                while (Volatile.Read(ref stopFlag) == 0)
                {
                    try
                    {
                        _ = stereoSink.ReadBlock(audioBuf, 128, 2);
                    }
                    catch (Exception ex)
                    {
                        caughtException = ex;
                        Interlocked.Increment(ref exceptions);
                    }

                    Thread.Yield();
                }
            });
            reader.Start();
            try
            {
                for (int cycle = 0; cycle < 80; ++cycle)
                {
                    int ch = (cycle & 1) == 0 ? 2 : 1;
                    Assert.That(stereoSink.TryOpen(48_000, ch, 0.1d + ((cycle & 3) * 0.05d)), Is.True);
                    _ = stereoSink.TryPush(ch == 2 ? stereoIn : monoIn, 64, out _);
                    if ((cycle & 3) == 0)
                    {
                        stereoSink.Close();
                    }

                    Thread.Yield();
                }
            }
            finally
            {
                Volatile.Write(ref stopFlag, 1);
                Assert.That(reader.Join(TimeSpan.FromSeconds(5)), Is.True);
            }

            Assert.That(exceptions, Is.EqualTo(0), caughtException != null ? caughtException.ToString() : string.Empty);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void AReadFromThePreviousPlaybackLeavesTheNextNoteQueued(bool reopen)
        {
            NativeLiveAudioRingSink sink = new();
            Assert.That(sink.TryOpen(48_000, 1), Is.True);
            int previous = sink.PlaybackVersion;
            if (reopen)
            {
                Assert.That(sink.TryOpen(44_100, 1), Is.True);
            }
            else
            {
                sink.Stop();
            }

            float[] sample = { 0.75f };
            Assert.That(sink.ReadBlock(sample, 1, 1, previous), Is.Zero);
            Assert.That(sample[0], Is.Zero);
            sample[0] = 0.75f;
            Assert.That(sink.TryPush(sample, 1, out _), Is.True);
            Assert.That(sink.ReadBlock(sample, 1, 1, previous), Is.Zero);
            Assert.That(sample[0], Is.Zero);
            Assert.That(sink.ReadBlock(sample, 1, 1), Is.EqualTo(1));
            Assert.That(sample[0], Is.EqualTo(0.75f));
            Assert.That(sink.UnderrunCount, Is.Zero);
        }

        [Test]
        public void SuspendingPlaybackSilencesAnEarlierCallbackVersion()
        {
            NativeLiveAudioRingSink sink = new();
            Assert.That(sink.TryOpen(48_000, 1), Is.True);
            float[] sample = { 0.5f };
            Assert.That(sink.TryPush(sample, 1, out _), Is.True);
            int previous = sink.PlaybackVersion;
            sink.SuspendPlayback();
            Assert.That(sink.ReadBlock(sample, 1, 1, previous), Is.Zero);
            Assert.That(sample[0], Is.Zero);
            Assert.That(sink.UnderrunCount, Is.Zero);
            Assert.That(sink.ReadBlock(sample, 1, 1), Is.EqualTo(1));
            Assert.That(sample[0], Is.EqualTo(0.5f));
        }

        [Test]
        public void ShortReadsCountAcrossReusedSegmentsUntilTheDeviceReopens()
        {
            NativeLiveAudioRingSink sink = new();
            Assert.That(sink.TryOpen(48_000, 1), Is.True);
            float[] note = { 0.75f };
            float[] output = new float[2];
            for (int pass = 0; pass < 8; ++pass)
            {
                int flushes = pass % 4;
                for (int index = 0; index < flushes; ++index)
                {
                    Assert.That(sink.TryFlushAfter(0d, out _), Is.True);
                }

                Assert.That(sink.TryPush(note, 1, out _), Is.True);
                Assert.That(sink.ReadBlock(output, 2, 1), Is.EqualTo(1));
                Assert.That(output[0], Is.EqualTo(0.75f));
                Assert.That(output[1], Is.Zero);
                sink.Stop();
                Assert.That(sink.UnderrunCount, Is.EqualTo(pass + 1));
            }

            Assert.That(sink.TryOpen(44_100, 2), Is.True);
            Assert.That(sink.UnderrunCount, Is.Zero);
        }

        [Test]
        public void RingSinkHandlesUnderrunStopVolumePanAndConcurrentThreadsWithoutCorruptSamples()
        {
            NativeLiveAudioRingSink sink = new();
            Assert.That(sink.TryOpen(0, 2), Is.False);
            Assert.That(sink.TryOpen(48_000, 0), Is.False);
            Assert.That(sink.TryOpen(48_000, 3), Is.False);
            Assert.That(sink.TryOpen(48_000, 2), Is.True);

            // Underrun zero-fills destination and increments UnderrunCount.
            float[] outBlock = new float[256 * 2];
            int outLength = outBlock.Length;
            for (int i = 0; i < outLength; ++i)
            {
                outBlock[i] = 99f;
            }

            int read = sink.ReadBlock(outBlock, 256, 2);
            Assert.That(read, Is.EqualTo(0));
            Assert.That(sink.UnderrunCount, Is.EqualTo(1));
            Assert.That(AudioMeasure.MeasureLevel(outBlock, 2).Peak, Is.EqualTo(0f));

            // Volume and pan apply cleanly.
            Assert.That(sink.TrySetVolume(0.5f), Is.True);
            Assert.That(sink.TrySetPan(-1f), Is.True);
            float[] ones = new float[512 * 2];
            int onesLength = ones.Length;
            for (int i = 0; i < onesLength; ++i)
            {
                ones[i] = 1f;
            }

            Assert.That(sink.TryPush(ones, 512, out double buffered), Is.True);
            Assert.That(buffered, Is.GreaterThan(0d));
            Assert.That(sink.TryPush(ones, 512, out _), Is.True);
            Assert.That(sink.TryPush(ones, 512, out _), Is.True);
            for (int blockIndex = 0; blockIndex < 6; ++blockIndex)
            {
                _ = sink.ReadBlock(outBlock, 256, 2);
            }

            // Hard left pan with volume 0.5: after 1,536 frames (> 6 time constants at 48 kHz), left settles to 0.5 and right to 0.
            Assert.That(outBlock[outLength - 2], Is.EqualTo(0.5f).Within(0.01f));
            Assert.That(Math.Abs(outBlock[outLength - 1]), Is.LessThan(0.01f));

            // Concurrent producer/consumer + flush stress test.
            Assert.That(sink.TrySetVolume(1f), Is.True);
            Assert.That(sink.TrySetPan(0f), Is.True);
            sink.Stop();
            Assert.That(sink.BufferedSeconds, Is.EqualTo(0d));

            int stopFlag = 0;
            int badSamples = 0;
            Thread consumer = new Thread(() =>
            {
                float[] audioBuf = new float[256 * 2];
                while (Volatile.Read(ref stopFlag) == 0)
                {
                    _ = sink.ReadBlock(audioBuf, 256, 2);
                    foreach (float sample in audioBuf)
                    {
                        if (!AudioMath.IsFinite(sample) || 2f < Math.Abs(sample))
                        {
                            Interlocked.Increment(ref badSamples);
                        }
                    }

                    Thread.Yield();
                }
            });
            consumer.Start();
            try
            {
                for (int step = 0; step < 300; ++step)
                {
                    _ = sink.TryPush(ones, 256, out _);
                    if ((step % 25) == 10)
                    {
                        _ = sink.TryFlushAfter(0.010d, out _);
                    }

                    Thread.Yield();
                }
            }
            finally
            {
                Volatile.Write(ref stopFlag, 1);
                Assert.That(consumer.Join(TimeSpan.FromSeconds(5)), Is.True);
            }

            Assert.That(badSamples, Is.EqualTo(0));
        }

        [Test]
        public void OneShotSourceReportsInactiveOnceEnvelopeCompletes()
        {
            const int sampleRate = 48_000;
            const int channels = 1;
            const int chunkFrames = 256;

            DspGraph graph = new();
            DspKickDrum kick = new();
            kick.DecaySeconds = 0.04f;
            Assert.That(graph.TryAddSource(kick, "kick", out int kickNode), Is.True);
            Assert.That(graph.TryPrepare(sampleRate, chunkFrames, channels, -1, kickNode, out string error), Is.True, error);

            DspLiveGraphProducer producer = new();
            Assert.That(producer.TryPrepare(graph, sampleRate, chunkFrames, channels, 11UL, long.MaxValue, out string prodError), Is.True, prodError);
            kick.Trigger(0);
            Assert.That(producer.HasActiveSources, Is.True);

            float[] buffer = new float[chunkFrames];
            for (int block = 0; block < 40 && producer.HasActiveSources; ++block)
            {
                producer.Render(buffer, chunkFrames, channels, block * (long)chunkFrames);
            }

            Assert.That(producer.HasActiveSources, Is.False);
        }

#if !UNITY_5_3_OR_NEWER
        [TestCase(true)]
        [TestCase(false)]
        public void FailedPreparationReleasesRetiredModulationTargets(bool failRead)
        {
            DspGraph graph = new();
            WeakReference retired = DropUnpreparedEffect(graph, failRead);
            GC.Collect();
            Assert.That(retired.IsAlive, Is.False);
            GC.KeepAlive(graph);
        }
#endif

        [TestCase(false, false, false, "accent")]
        [TestCase(false, false, true, "0.accent")]
        [TestCase(false, true, false, "0.accent")]
        [TestCase(false, true, true, "accent")]
        [TestCase(true, false, false, "0.accent")]
        [TestCase(true, false, true, "accent")]
        [TestCase(true, true, false, "accent")]
        [TestCase(true, true, true, "0.accent")]
        public void ANewLevelRewindsToItsFirstReadableValue(bool live, bool warm, bool scheduled, string key)
        {
            HitEffect level = new();
            DspChain chain = new();
            chain.Add(level);
            DspGraph graph = new();
            Assert.That(graph.TryAddNode(chain, "rack", out int rack), Is.True);
            DspRenderer renderer = new() { TrackLiveParameters = live };
            Assert.That(renderer.TryPrepare(graph, rack, rack, 48_000, 256, 1, 7UL, 128, out string error), Is.True, error);
            if (warm)
            {
                Assert.That(renderer.TryWarmParameter(new("rack", key)), Is.True);
            }

            if (scheduled)
            {
                Assert.That(renderer.TryScheduleParameter(1, new("rack", key), 0.25f), Is.True);
            }
            else if (!warm)
            {
                Assert.That(renderer.TryApplyParameterNow(new("rack", key), 1f), Is.True);
            }

            int hits = level.Hits;
            level.MakeAccentReadable();
            Assert.That(level.TrySetParameter("accent", 0.75f), Is.True);
            if (scheduled)
            {
                Assert.That(renderer.Render(2, new float[2], 0), Is.EqualTo(2));
            }
            else
            {
                Assert.That(renderer.TryApplyParameterNow(new("rack", key), 0.25f), Is.True);
            }

            Assert.That(level.GainAtHit, Is.EqualTo(0.25f));
            renderer.ClearEvents();
            renderer.Reset();
            Assert.That(level.GainAtHit, Is.EqualTo(0.75f));
            Assert.That(level.Hits, Is.EqualTo(hits));
        }

        [TestCase(false, false)]
        [TestCase(false, true)]
        [TestCase(true, false)]
        [TestCase(true, true)]
        public void ReorderingTwoRefusedLevelsKeepsTheLatestHitPending(bool reverse, bool replace)
        {
            DspChain chain = new();
            HitEffect filler = new();
            HitEffect a = new();
            HitEffect b = new() { RejectGain = true };
            HitEffect hit = new();
            int hits = 0;
            hit.AddSharedKey("gain", () => ++hits);
            chain.Add(filler);
            chain.Add(filler);
            chain.Add(a);
            chain.Add(b);
            chain.Add(hit);
            DspLiveGraphProducer producer = PrepareHit(out _, chain);
            DspLiveParameterChannel channel = new(1);
            Assert.That(channel.TryWrite(new("rack", "gain"), 0.5f), Is.True);
            producer.DrainParameters(channel);
            a.RejectGain = true;
            Assert.That(channel.TryWrite(new("rack", "gain"), 0.25f), Is.True);
            producer.DrainParameters(channel);
            Assert.That(channel.PendingCount, Is.EqualTo(1));

            if (reverse)
            {
                a.RejectGain = false;
                producer.DrainParameters(channel);
                Assert.That(channel.PendingCount, Is.EqualTo(1));
            }

            DspChain interim = new();
            interim.Add(new HitEffect { Bypassed = true });
            interim.Add(new HitEffect { Bypassed = true });
            interim.Add(new HitEffect());
            interim.Add(hit);
            Assert.That(PrepareHit(out _, interim).DrainParameters(channel), Is.Zero);

            chain.Clear();
            chain.Add(reverse ? b : a);
            chain.Add(reverse ? a : b);
            chain.Add(hit);
            // The old index points to the later copy. The first copy can take the level before the hit.
            chain.Add(b);
            b.RejectGain = a.RejectGain = false;
            a.Bypassed = true;
            Assert.That(producer.WarmParameter(new("rack", "gain")), Is.True);
            if (replace)
            {
                Assert.That(channel.TryWrite(new("rack", "gain"), 0f), Is.True);
            }

            producer.DrainParameters(channel);
            Assert.That(hits, Is.Zero);
            Assert.That(channel.PendingCount, Is.EqualTo(1));
            a.Bypassed = false;
            producer.DrainParameters(channel);
            producer.DrainParameters(channel);
            Assert.That(hits, Is.EqualTo(1));
            Assert.That(channel.PendingCount, Is.Zero);
            Assert.That(a.TryGetParameter("gain", out float left), Is.True);
            Assert.That(b.TryGetParameter("gain", out float right), Is.True);
            Assert.That(left, Is.EqualTo(replace ? 0f : 0.25f));
            Assert.That(right, Is.EqualTo(left));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ARefusedLevelCanBecomeTheOnlyStageOrLeaveTheFirstSlot(bool startAlone)
        {
            DspChain chain = new();
            HitEffect level = new() { RejectGain = true };
            DspStereoWidth before = new();
            if (!startAlone)
            {
                chain.Add(before);
            }

            chain.Add(level);
            DspLiveGraphProducer producer = PrepareHit(out _, chain);
            DspLiveParameterChannel channel = new(1);
            Assert.That(channel.TryWrite(new("rack", "gain"), 0.25f), Is.True);
            producer.DrainParameters(channel);
            Assert.That(channel.PendingCount, Is.EqualTo(1));
            chain.Clear();
            if (startAlone)
            {
                chain.Add(before);
            }

            chain.Add(level);
            HitEffect tail = new();
            if (startAlone)
            {
                chain.Add(tail);
            }

            Assert.That(producer.DrainParameters(channel), Is.Zero);
            Assert.That(channel.PendingCount, Is.EqualTo(1));
            level.RejectGain = false;
            producer.DrainParameters(channel);
            Assert.That(channel.PendingCount, Is.Zero);
            Assert.That(level.TryGetParameter("gain", out float gain), Is.True);
            Assert.That(gain, Is.EqualTo(0.25f));
            if (startAlone)
            {
                Assert.That(tail.TryGetParameter("gain", out gain), Is.True);
                Assert.That(gain, Is.EqualTo(0.25f));
                producer.Reset();
                Assert.That(tail.TryGetParameter("gain", out gain), Is.True);
                Assert.That(gain, Is.EqualTo(1f));
            }
        }

        [TestCase(false, false)]
        [TestCase(false, true)]
        [TestCase(true, false)]
        [TestCase(true, true)]
        public void InspectingARefusedLevelOnAnotherProducerKeepsItsDestination(bool removePrefix, bool replace)
        {
            DspChain original = new();
            DspStereoWidth prefix = new();
            HitEffect level = new() { RejectGain = true };
            HitEffect hit = new();
            int accents = 0;
            hit.AddSharedKey("gain", () => ++accents);
            original.Add(prefix);
            original.Add(prefix);
            original.Add(level);
            original.Add(hit);
            DspLiveGraphProducer first = PrepareHit(out HitSource note, original);
            Assert.That(first.WarmParameter(new("rack", "gain")), Is.True);
            DspLiveParameterChannel channel = new(1);
            Assert.That(channel.TryWrite(new("rack", "gain"), 0.5f), Is.True);
            Assert.That(first.DrainParameters(channel), Is.Zero);

            DspChain other = new();
            other.Add(new DspStereoWidth());
            other.Add(new HitEffect());
            other.Add(new HitEffect { Bypassed = true });
            other.Add(hit);
            DspGraph graph = new();
            Assert.That(graph.TryAddNode(other, "rack", out int rack), Is.True);
            Assert.That(graph.TryAddSource(new HitSource(), "note", out int source), Is.True);
            Assert.That(graph.TryAddEdge(source, rack), Is.True);
            DspLiveGraphProducer second = new();
            Assert.That(second.TryPrepare(graph, 44_100, 128, 2, 1UL), Is.True);
            Assert.That(second.DrainParameters(channel), Is.Zero);
            if (removePrefix)
            {
                Assert.That(original.Remove(prefix), Is.True);
            }

            if (replace)
            {
                Assert.That(channel.TryWrite(new("rack", "gain"), 0f), Is.True);
            }

            level.RejectGain = false;
            Assert.That(first.DrainParameters(channel), Is.EqualTo(1));
            Assert.That(channel.PendingCount, Is.Zero);
            Assert.That(level.TryGetParameter("gain", out float value), Is.True);
            Assert.That(value, Is.EqualTo(replace ? 0f : 0.5f));
            Assert.That(accents, Is.EqualTo(1));
            Assert.That(note.Changes, Is.Zero);
        }

        [TestCase("gain", false)]
        [TestCase("0.gain", false)]
        [TestCase("gain", true)]
        public void OfflineResetKeepsTheSampleReadDuringSupportLookup(string key, bool decline)
        {
            CustomGain gain = new()
            {
                Enabled = true,
                Decline = decline,
                ProbeGetter = key[0] == '0',
            };
            DspChain chain = new();
            chain.Add(gain);
            if (decline)
            {
                chain.Add(new HitEffect());
            }

            DspGraph graph = new();
            Assert.That(graph.TryAddNode(chain, "rack", out int rack), Is.True);
            DspRenderer renderer = new();
            Assert.That(renderer.TryPrepare(graph, rack, rack, 48_000, 128, 1, 1UL, 256, out string error), Is.True, error);
            // The first answer is hidden. The next two are 1 and 0.5.
            Assert.That(gain.TryGetParameter("gain", out _), Is.False);
            Assert.That(renderer.TryApplyParameterNow(new("rack", key), 0.25f), Is.True);
            Assert.That(gain.Level, Is.EqualTo(0.25f));
            renderer.Reset();
            Assert.That(gain.Level, Is.EqualTo(1f));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void SchedulingAWarmedTriggerSavesItsNewLevel(bool nested)
        {
            HitEffect effect = new();
            DspChain chain = new();
            chain.Add(effect);
            DspLiveGraphProducer producer = PrepareHit(out _, chain);
            Assert.That(producer.WarmParameter(new("rack", "accent")), Is.True);
            effect.MakeAccentReadable();
            Assert.That(effect.TrySetParameter("accent", 0.75f), Is.True);
            void Schedule()
            {
                effect.OnRead = null;
                Assert.That(producer.TryScheduleParameter(1, new("rack", "accent"), 0.25f), Is.True);
            }

            if (nested)
            {
                effect.OnRead = Schedule;
                Assert.That(producer.WarmParameter(new("rack", "0.gain")), Is.True);
            }
            else
            {
                Schedule();
            }

            Assert.That(effect.TrySetParameter("accent", 0.5f), Is.True);
            producer.Render(new float[4], 4, 1, 0);
            Assert.That(effect.GainAtHit, Is.EqualTo(0.25f));
            producer.Reset();
            Assert.That(effect.GainAtHit, Is.EqualTo(0.75f));
        }

        [TestCase("gain")]
        [TestCase("0.gain")]
        public void ALevelHiddenLaterInTheSameBatchLeavesAnAddedStageUnbound(string key)
        {
            HitEffect original = new() { RejectGain = true };
            DspChain sender = new();
            sender.Add(original);
            DspLiveGraphProducer first = PrepareHit(out _, sender);
            DspLiveParameterChannel channel = new(2);
            Assert.That(channel.TryBind(new("rack", "0.gate"), out int gate), Is.True);
            Assert.That(channel.TryWrite(new("rack", key), 0.5f), Is.True);
            Assert.That(first.DrainParameters(channel), Is.Zero);

            DspChain rack = new();
            rack.Add(new HitEffect());
            DspLiveGraphProducer second = PrepareHit(out _, rack);
            Assert.That(second.TryScheduleParameter(4, new("rack", key), 0.25f), Is.True);
            HitEffect replacement = new();
            replacement.RecordLevel("gate", _ => replacement.Bypassed = true);
            rack.Clear();
            rack.Add(replacement);
            Assert.That(channel.TryWriteBound(gate, 0f), Is.True);
            Assert.That(second.DrainParameters(channel), Is.EqualTo(1));
            Assert.That(channel.PendingCount, Is.EqualTo(1));
            channel.ClearPending();
            replacement.Bypassed = false;
            second.Render(new float[16], 16, 1, 0);
            Assert.That(replacement.TryGetParameter("gain", out float gain), Is.True);
            Assert.That(gain, Is.EqualTo(1f));
        }

        [TestCase("gain", false, false)]
        [TestCase("gain", false, true)]
        [TestCase("gain", true, false)]
        [TestCase("gain", true, true)]
        [TestCase("0.gain", false, false)]
        [TestCase("0.gain", false, true)]
        [TestCase("0.gain", true, false)]
        [TestCase("0.gain", true, true)]
        public void ScheduledValuesOnlyReachStagesThatCanRewind(string key, bool trigger, bool rebind)
        {
            HitEffect original = new();
            DspChain chain = new();
            chain.Add(original);
            DspLiveGraphProducer producer = PrepareHit(out _, chain);
            Assert.That(producer.TryScheduleParameter(4, new("rack", key), 0.25f), Is.True);
            DspLiveParameterChannel channel = new(1);
            DspLiveGraphProducer sender = producer;
            if (trigger && key[0] == '0')
            {
                DspChain other = new();
                other.Add(original);
                sender = PrepareHit(out _, other);
            }

            original.RejectGain = true;
            Assert.That(channel.TryWrite(new("rack", key), 0.5f), Is.True);
            Assert.That(sender.DrainParameters(channel), Is.Zero);
            original.RejectGain = false;
            HitEffect replacement = new();
            Assert.That(replacement.TrySetParameter("gain", 0.75f), Is.True);
            int writes = 0;
            if (trigger)
            {
                replacement.MakeGainWriteOnly();
            }

            replacement.OnWrite = () => ++writes;
            chain.Clear();
            chain.Add(replacement);
            if (trigger && key[0] != '0')
            {
                chain.Add(original);
            }

            Assert.That(producer.DrainParameters(channel), Is.Zero);
            Assert.That(channel.PendingCount, Is.EqualTo(1));
            channel.ClearPending();
            if (chain.Count == 1)
            {
                chain.Add(original);
            }

            if (rebind)
            {
                Assert.That(producer.WarmParameter(new("rack", key)), Is.True);
            }
            else if (!trigger)
            {
                int reads = 0;
                replacement.OnRead = () =>
                {
                    if (++reads == 2)
                    {
                        throw new InvalidOperationException();
                    }
                };
                Assert.Throws<InvalidOperationException>(() => producer.WarmParameter(new("rack", key)));
                replacement.OnRead = null;
            }

            producer.Render(new float[16], 16, 1, 0);
            Assert.That(writes, Is.EqualTo(rebind ? 1 : 0));
            Assert.That(original.TryGetParameter("gain", out float gain), Is.True);
            Assert.That(gain, Is.EqualTo(string.Equals(key, "gain", StringComparison.Ordinal) ? 0.25f : 1f));
            producer.Reset();
            Assert.That(original.TryGetParameter("gain", out gain), Is.True);
            Assert.That(gain, Is.EqualTo(1f));
            if (trigger)
            {
                Assert.That(writes, Is.EqualTo(rebind ? 1 : 0));
            }
            else
            {
                Assert.That(replacement.TryGetParameter("gain", out gain), Is.True);
                Assert.That(gain, Is.EqualTo(0.75f));
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ASupportCheckCannotDiscardAnEarlierSharedLevel(bool scheduled)
        {
            DspChain chain = new();
            CustomGain first = new() { Enabled = true, HideSecondRead = true };
            CustomGain second = new() { Enabled = true, HideSecondRead = true };
            CustomGain delayed = new()
            {
                Enabled = true,
                Decline = true,
                HiddenReads = 2,
            };
            chain.Add(first);
            chain.Add(second);
            chain.Add(new HitEffect());
            chain.Add(delayed);
            DspLiveGraphProducer producer = PrepareHit(out _, chain);
            if (scheduled)
            {
                Assert.That(producer.TryScheduleParameter(1, new("rack", "gain"), 0.25f), Is.True);
                producer.Render(new float[2], 2, 1, 0);
            }
            else
            {
                Assert.That(producer.TryApplyParameter(new("rack", "gain"), 0.25f), Is.True);
            }

            Assert.That(first.Level, Is.EqualTo(0.25f));
            Assert.That(second.Level, Is.EqualTo(0.25f));
            producer.Reset();
            Assert.That(first.Level, Is.EqualTo(1f));
            Assert.That(second.Level, Is.EqualTo(1f));
            Assert.That(delayed.Level, Is.EqualTo(1f));
        }

        [TestCase("gain", false, false)]
        [TestCase("gain", false, true)]
        [TestCase("gain", true, false)]
        [TestCase("gain", true, true)]
        [TestCase("0.gain", false, false)]
        [TestCase("0.gain", false, true)]
        [TestCase("0.gain", true, false)]
        [TestCase("0.gain", true, true)]
        public void ARefusedLevelCannotMoveToAnotherEffectWithoutCancellation(string key, bool alone, bool replace)
        {
            DspChain rack = new();
            HitEffect level = new() { RejectGain = true };
            HitEffect hit = new();
            HitEffect replacement = new();
            int hits = 0;
            hit.AddSharedKey("gain", () => ++hits);
            bool indexed = key[0] == '0';
            rack.Add(level);
            if (!alone)
            {
                rack.Add(indexed && replace ? replacement : hit);
            }

            DspLiveGraphProducer producer = PrepareHit(out _, rack);
            DspLiveParameterChannel channel = new(2);
            if (indexed)
            {
                Assert.That(channel.TryWrite(new("rack", "accent"), 1f), Is.True);
            }

            Assert.That(channel.TryWrite(new("rack", key), 0.5f), Is.True);
            producer.DrainParameters(channel);
            bool move = indexed && !alone;
            DspChain next = move ? new() : rack;
            next.Clear();
            next.Add(replacement);
            next.Add(move && !replace ? level : hit);
            if (move)
            {
                producer = PrepareHit(out _, next);
            }

            Assert.That(producer.WarmParameter(new("rack", key)), Is.True);
            if (replace)
            {
                Assert.That(channel.TryWrite(new("rack", key), 0.25f), Is.True);
            }

            producer.DrainParameters(channel);
            Assert.That(channel.PendingCount, Is.EqualTo(indexed ? 2 : 1));
            Assert.That(hits, Is.Zero);
            Assert.That(replacement.Hits, Is.Zero);
            Assert.That(replacement.TryGetParameter("gain", out float current), Is.True);
            Assert.That(current, Is.EqualTo(1f));
            channel.ClearPending();
            Assert.That(channel.TryWrite(new("rack", key), 0.25f), Is.True);
            producer.DrainParameters(channel);
            Assert.That(replacement.TryGetParameter("gain", out current), Is.True);
            Assert.That(current, Is.EqualTo(0.25f));
            Assert.That(channel.PendingCount, Is.Zero);
            Assert.That(hits, Is.EqualTo(indexed ? 0 : 1));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ARefusedLevelCannotMoveBetweenASourceAndARack(bool fromRack)
        {
            DspChain rack = new();
            HitEffect level = new() { RejectGain = fromRack };
            rack.Add(level);
            DspLiveGraphProducer stages = PrepareHit(out _, rack);
            HitSource note = new() { RejectGain = !fromRack };
            DspGraph graph = new();
            Assert.That(graph.TryAddSource(note, "rack", out _), Is.True);
            DspLiveGraphProducer source = new();
            Assert.That(source.TryPrepare(graph, 48_000, 256, 1, 7UL), Is.True);
            DspLiveParameterChannel channel = new(1);
            Assert.That(channel.TryWrite(new("rack", "gain"), 0f), Is.True);
            Assert.That((fromRack ? stages : source).DrainParameters(channel), Is.Zero);
            DspLiveGraphProducer other = fromRack ? source : stages;
            Assert.That(other.DrainParameters(channel), Is.Zero);
            Assert.That(channel.PendingCount, Is.EqualTo(1));
            channel.ClearPending();
            Assert.That(channel.TryWrite(new("rack", "gain"), 0f), Is.True);
            Assert.That(other.DrainParameters(channel), Is.EqualTo(1));
        }

        [Test]
        public void TheFirstLevelDeclarationProtectsALaterReset()
        {
            HitEffect level = new() { Bypassed = true, Descriptions = 1 };
            DspChain rack = new();
            rack.Add(level);
            DspLiveGraphProducer producer = PrepareHit(out _, rack);
            Assert.That(producer.WarmParameter(new("rack", "gain")), Is.True);
            level.Bypassed = false;
            Assert.That(producer.TryApplyParameter(new("rack", "gain"), 0.25f), Is.True);
            level.Bypassed = true;
            producer.Reset();
            Assert.That(producer.TryApplyParameter(new("rack", "accent"), 1f), Is.False);
            level.Bypassed = false;
            Assert.That(producer.TryApplyParameter(new("rack", "accent"), 1f), Is.True);
            Assert.That(level.GainAtHit, Is.EqualTo(1f));
        }

        [Test]
        public void AFullPathCacheCannotClaimAnotherLevelOnFailedWarmup()
        {
            DspChain rack = new();
            HitEffect level = new();
            level.MakeAccentReadable();
            for (int index = 0; index < DspRenderer.MaximumParameterBaselines; ++index)
            {
                rack.Add(level);
            }

            DspLiveGraphProducer producer = PrepareHit(out _, rack);
            for (int index = 0; index < rack.Count; ++index)
            {
                Assert.That(producer.WarmParameter(new("rack", $"{index}.gain")), Is.True);
            }

            Assert.That(producer.WarmParameter(new("rack", "0.accent")), Is.False);
            Assert.That(level.TrySetParameter("accent", 0.75f), Is.True);
            producer.Reset();
            Assert.That(level.GainAtHit, Is.EqualTo(0.75f));
        }

        private sealed class CustomGain : DspEffect
        {
            public override string DisplayName => "Custom gain";
            public bool Enabled { get; set; }
            public bool Reject { get; set; }
            public int HiddenReads { get; set; } = 1;
            public bool HideSecondRead { get; set; }
            public bool Decline { get; set; }
            public bool ProbeGetter { get; set; }
            public float Level { get; private set; } = 1f;

            private int _reads;

            public override bool SupportsParameter(string parameterKey)
            {
                return ProbeGetter ? TryGetParameter(parameterKey, out _) : base.SupportsParameter(parameterKey) && !Decline;
            }

            public override bool TryGetParameter(string parameterKey, out float value)
            {
                if (Enabled && ++_reads == HiddenReads + 2)
                {
                    Level = 0.5f;
                }

                value = Level;
                return Enabled && (HideSecondRead ? _reads != 2 : HiddenReads < _reads) && string.Equals(parameterKey, "gain", StringComparison.Ordinal);
            }

            public override bool TrySetParameter(string parameterKey, float value)
            {
                if (Reject)
                {
                    Enabled = false;
                    return false;
                }

                Level = value;
                return true;
            }

            public override void Process(float[] buffer, int offset, int count, int channels) { }

            protected override void PrepareCore(int sampleRate, int maxBlockSize, int channels) { }
        }

        private sealed class HitEffect : DspEffect
        {
            public override string DisplayName => "Accent";
            public int Hits { get; private set; }
            public float GainAtHit { get; private set; }

            public bool Bypassed { get; set; }
            public bool HideSupport { get; set; }
            public bool HideAccentSupport { get; set; }
            public int Descriptions { get; set; } = int.MaxValue;
            public Action OnWrite { get; set; }
            public Action OnRead { get; set; }

            public bool RejectGain { get; set; }
            public bool RejectAccent { get; set; }

            private float _gain = 1f;

            public HitEffect()
            {
                RegisterParameter(
                    "gain",
                    () =>
                    {
                        OnRead?.Invoke();
                        return _gain;
                    },
                    value =>
                    {
                        OnWrite?.Invoke();
                        _gain = value;
                    }
                );
                RegisterWriteOnlyParameter("accent", _ =>
                {
                    ++Hits;
                    GainAtHit = _gain;
                });
            }

            public void AddSharedKey(string key, Action repost = null)
            {
                if (repost == null)
                {
                    RegisterParameter(key, () => _gain, value => _gain = value);
                }
                else
                {
                    RegisterWriteOnlyParameter(key, _ => repost());
                }
            }

            public void RecordLevel(string key, Action<float> write)
            {
                RegisterParameter(key, () => _gain, write);
            }

            public void MakeAccentReadable(Action<float> setter = null)
            {
                RegisterParameter("accent", () => GainAtHit, setter ?? (value => GainAtHit = value));
            }

            public void MakeGainWriteOnly()
            {
                RegisterWriteOnlyParameter("gain", _ => OnWrite?.Invoke());
            }

            public void DeclareAccentWriteOnly()
            {
                RegisterWriteOnlyParameter(new DspParameterDescriptor("accent", "Accent", 0f, 1f, 0f, isWriteOnly: true), _ =>
                {
                    ++Hits;
                    GainAtHit = _gain;
                });
            }

            public override bool TrySetParameter(string parameterKey, float value)
            {
                return (!RejectGain || !string.Equals(parameterKey, "gain", StringComparison.Ordinal))
                    && (!RejectAccent || !string.Equals(parameterKey, "accent", StringComparison.Ordinal))
                    && base.TrySetParameter(parameterKey, value);
            }

            public override bool TryGetParameterDescriptor(string parameterKey, out DspParameterDescriptor descriptor)
            {
                return base.TryGetParameterDescriptor(parameterKey, out descriptor) && 0 < Descriptions--;
            }

            public override bool SupportsParameter(string parameterKey)
            {
                return (!Bypassed || !HideSupport || !string.Equals(parameterKey, "gain", StringComparison.Ordinal))
                    && (!HideAccentSupport || !string.Equals(parameterKey, "accent", StringComparison.Ordinal))
                    && base.SupportsParameter(parameterKey);
            }

            public override bool TryGetParameter(string parameterKey, out float value)
            {
                return base.TryGetParameter(parameterKey, out value) && !Bypassed;
            }

            public override void Process(float[] buffer, int offset, int count, int channels) { }

            protected override void PrepareCore(int sampleRate, int maxBlockSize, int channels) { }
        }

        private sealed class HitSource : DspSource
        {
            public override string DisplayName => "Note";
            public bool Hidden { get; set; }
            public Action<float> BeforeGain { get; set; }
            public Action<float> OnTick { get; set; }
            public Action OnTriggerLookup { get; set; }
            public Action AfterHit { get; set; }
            public int Changes { get; private set; }
            public int Hits { get; private set; }
            public int Ticks { get; private set; }
            public float GainAtHit { get; private set; }

            public Action OnRead { get; set; }

            public bool RejectGain { get; set; }

            private float _gain = 1f;

            public HitSource()
            {
                RegisterWriteOnlyParameter("tick", value =>
                {
                    ++Ticks;
                    OnTick?.Invoke(value);
                });
                RegisterParameter(
                    "gain",
                    () =>
                    {
                        OnRead?.Invoke();
                        return _gain;
                    },
                    value =>
                    {
                        BeforeGain?.Invoke(value);
                        _gain = value;
                        ++Changes;
                    }
                );
            }

            public override bool TrySetParameter(string parameterKey, float value)
            {
                if (RejectGain && string.Equals(parameterKey, "gain", StringComparison.Ordinal))
                {
                    Hidden = true;
                    return false;
                }

                return base.TrySetParameter(parameterKey, value);
            }

            public override bool SupportsParameter(string parameterKey)
            {
                if (string.Equals(parameterKey, "trigger", StringComparison.Ordinal))
                {
                    OnTriggerLookup?.Invoke();
                }

                return (!Hidden || !string.Equals(parameterKey, "gain", StringComparison.Ordinal)) && base.SupportsParameter(parameterKey);
            }

            public override bool TryGetParameter(string parameterKey, out float value)
            {
                return base.TryGetParameter(parameterKey, out value) && !Hidden;
            }

            public override bool TryGetParameterDescriptor(string parameterKey, out DspParameterDescriptor descriptor)
            {
                return base.TryGetParameterDescriptor(parameterKey, out descriptor) && !(Hidden && RejectGain);
            }

            public void AddLevel(string key)
            {
                RegisterParameter(key, () => _gain, value => _gain = value);
            }

            public void AddControl(string key)
            {
                RegisterWriteOnlyParameter(key, _ => { });
            }

            public override void Trigger(int sampleOffset)
            {
                ++Hits;
                GainAtHit = _gain;
                AfterHit?.Invoke();
            }

            public override void Process(float[] buffer, int offset, int count, int channels)
            {
                for (int sample = offset; sample < offset + count; ++sample)
                {
                    buffer[sample] = GainAtHit;
                }
            }

            protected override void PrepareCore(int sampleRate, int maxBlockSize, int channels) { }
        }
    }
}
