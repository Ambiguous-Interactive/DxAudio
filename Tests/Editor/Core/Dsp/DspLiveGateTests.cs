namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System;
    using System.Collections.Generic;
    using NUnit.Framework;

    /// <summary>
    /// Checks that a live change does not click, that a gate hears both of its edges, and what a new preparation keeps of a
    /// gate. Runs on plain .NET and Unity EditMode.
    /// </summary>
    [TestFixture]
    public sealed class DspLiveGateTests
    {
        private const int SampleRate = 48_000;
        private const int CallbackFrames = 256;

        private static readonly DspParameterAddress Gate = new("note", "gate");
        private static readonly DspParameterAddress Trigger = new("note", "trigger");
        private static readonly DspParameterAddress Gain = new("note", "gain");

        private static IEnumerable<TestCaseData> WritesInOneUpdate()
        {
            yield return Case("ClosedAndOpened", "gate", "0 1", 0f, 1f);
            yield return Case("OpenedAndClosed", "gate", "1 0", 1f, 0f);
            yield return Case("TheLastTwoOfThree", "gate", "1 0", 0f, 1f, 0f);
            yield return Case("ARepeatKeepsTheEdge", "gate", "0 1", 0f, 1f, 1f);
            yield return Case("TheSidesMeetAtHalf", "gate", "0.4 0.5", 0.4f, 0.5f);
            yield return Case("OneSideOnly", "gate", "0.6", 1f, 0.6f);
            yield return Case("OneValue", "gate", "1", 1f);
            yield return Case("ATriggerKeepsTheLast", "trigger", "1", 0f, 1f);
            yield return Case("ALevelKeepsTheLast", "gain", "1", 0f, 1f);

            static TestCaseData Case(string name, string key, string heard, params float[] values)
            {
                return new TestCaseData(key, values).Returns(heard).SetName("Edges." + name);
            }
        }

        private static IEnumerable<TestCaseData> GatesOnAReload()
        {
            yield return Case("Open", "gate=1", 1f);
            yield return Case("Closed", "gate=0", 1f, 0f);
            yield return Case("NeverSet", "");
            yield return Case("AScheduledCloseClosesIt", "gate=0", new[] { 1f }, new[] { 0f });
            yield return Case("ACloseAndOpenKeepsItOpen", "gate=1", new[] { 1f }, new[] { 0f, 1f });
            yield return Case("AScheduledNoteIsLost", "gate=0", new[] { 1f, 0f }, new[] { 1f });
            yield return Case("AScheduledFirstNoteIsLost", "", Array.Empty<float>(), new[] { 1f, 0f });

            static TestCaseData Case(string name, string kept, params object[] values)
            {
                float[] written = values.Length == 2 && values[0] is float[] first ? first : Array.ConvertAll(values, value => (float)value);
                float[] scheduled = values.Length == 2 && values[1] is float[] second ? second : Array.Empty<float>();
                return new TestCaseData(written, scheduled).Returns(kept).SetName("Reload." + name);
            }
        }

        private static DspGraph GraphOf(DspSource source)
        {
            DspGraph graph = new();
            Assert.That(graph.TryAddSource(source, "note", out _), Is.True);
            return graph;
        }

        private static int AddRack(DspGraph graph, params DspEffect[] effects)
        {
            DspChain chain = new();
            foreach (DspEffect effect in effects)
            {
                chain.Add(effect);
            }

            Assert.That(graph.TryAddNode(chain, "rack", out int rack), Is.True);
            Assert.That(graph.TryAddEdge(0, rack), Is.True);
            return rack;
        }

        private static DspLiveGraphProducer PrepareGate(string node, out Tones source, out Shutter shutter)
        {
            source = new Tones();
            shutter = new Shutter();
            DspGraph graph = GraphOf(source);
            if (string.Equals(node, "rack", StringComparison.Ordinal))
            {
                _ = AddRack(graph, shutter, new DspFilter());
            }

            DspLiveGraphProducer producer = new();
            Assert.That(producer.TryPrepare(graph, SampleRate, CallbackFrames, 1, 7UL), Is.True);
            return producer;
        }

        private static float LargestStep(float[] heard, int channels, int channel, int fromFrame = 1)
        {
            float largest = 0f;
            int frames = heard.Length / channels;
            for (int frame = fromFrame; frame < frames; ++frame)
            {
                largest = Math.Max(largest, Math.Abs(heard[(frame * channels) + channel] - heard[((frame - 1) * channels) + channel]));
            }

            return largest;
        }

        // An update takes 800 frames at 48 kHz, as in a game at 60 fps.
        private static float[] Play(
            DspGraph graph,
            int updates,
            Action<int, DspLiveParameterChannel, DspLiveGraphProducer> onUpdate,
            int sampleRate = SampleRate,
            int channels = 1,
            int chunkFrames = LiveAudioPump.DefaultChunkFrames,
            int callbackFrames = CallbackFrames
        )
        {
            DspLiveGraphProducer producer = new();
            Assert.That(producer.TryPrepare(graph, sampleRate, chunkFrames, channels, 7UL), Is.True);
            NativeLiveAudioRingSink sink = new();
            Assert.That(sink.TryOpenVoice(sampleRate, channels, LiveAudioPump.DefaultTargetLeadSeconds, chunkFrames, preserveOutput: false), Is.True);
            LiveAudioPump pump = new();
            Assert.That(pump.TryPrepare(sampleRate, channels, chunkFrames), Is.True);
            DspLiveParameterChannel channel = new(8);
            List<float> heard = new();
            float[] block = new float[callbackFrames * channels];
            int updateFrames = sampleRate / 60;
            for (int update = 0, clock = 0; update < updates; ++update)
            {
                onUpdate(update, channel, producer);
                bool changed = 0 < producer.DrainParameters(channel);
                Assert.That(changed ? pump.TryNotifyParameterChanged(producer, sink, () => 0d) : 0 <= pump.Pump(producer, sink, () => 0d), Is.True);
                for (clock += updateFrames; (heard.Count / channels) + callbackFrames <= clock; )
                {
                    Assert.That(sink.ReadBlock(block, callbackFrames, channels), Is.EqualTo(callbackFrames));
                    heard.AddRange(block);
                }
            }

            Assert.That(sink.UnderrunCount, Is.Zero);
            return heard.ToArray();
        }

        [Test]
        public void ALiveGateNeverStepsMoreThanItsAttack()
        {
            float attack = LargestStep(Play(GraphOf(new DspEnvelope()), 30, (update, channel, _) => Write(channel, update == 2, 1f)), 1, 0);
            Assert.That(attack, Is.GreaterThan(0.001f), "the attack sounds");
            for (int gap = 1; gap <= 12; ++gap)
            {
                int reopen = 32 + gap;
                float[] heard = Play(GraphOf(new DspEnvelope()), 64, (update, channel, _) =>
                {
                    Write(channel, update == 2 || update == reopen, 1f);
                    Write(channel, update == 32, 0f);
                });
                Assert.That(LargestStep(heard, 1, 0), Is.LessThanOrEqualTo(attack), $"opened again {gap} updates after a close");
                Assert.That(heard[^1], Is.EqualTo(DspEnvelope.DefaultSustainLevel).Within(0.01f), "the gate holds after it");

                float[] closed = Play(GraphOf(new DspEnvelope { AttackSeconds = 0.2f }), 64, (update, channel, _) =>
                {
                    Write(channel, update == 2, 1f);
                    Write(channel, update == 2 + gap, 0f);
                });
                Assert.That(LargestStep(closed, 1, 0), Is.LessThanOrEqualTo(attack), $"closed {gap} updates into its attack");
            }

            static void Write(DspLiveParameterChannel channel, bool now, float value)
            {
                if (now)
                {
                    Assert.That(channel.TryWrite(Gate, value), Is.True);
                }
            }
        }

        [TestCase(48_000, 1, 512, 256, TestName = "A live change is smooth in mono")]
        [TestCase(48_000, 2, 512, 256, TestName = "A live change is smooth in stereo")]
        [TestCase(48_000, 2, 64, 256, TestName = "A chunk shorter than the crossfade is smooth")]
        [TestCase(48_000, 2, 4_096, 256, TestName = "A chunk longer than most of the lead is smooth")]
        [TestCase(48_000, 1, 512, 2_048, TestName = "Two changes before the device reads are smooth")]
        [TestCase(192_000, 2, 512, 256, TestName = "A crossfade longer than a chunk at 192 kHz is smooth")]
        [TestCase(8_000, 2, 64, 256, TestName = "A live change at 8 kHz is smooth")]
        public void ALiveChangeDoesNotClick(int sampleRate, int channels, int chunkFrames, int callbackFrames)
        {
            // Every fifth change has a trigger, which takes the other way through the splice, and three changes follow each other.
            float[] heard = Play(
                GraphOf(new Tones()),
                400,
                (update, channel, _) =>
                {
                    Assert.That(update % 7 < 4 || channel.TryWrite(Gain, update % 2 == 0 ? 1f : 0.95f), Is.True);
                    Assert.That(update % 5 != 0 || channel.TryWrite(Trigger, 1f), Is.True);
                },
                sampleRate,
                channels,
                chunkFrames,
                callbackFrames
            );
            int crossfade = Math.Min(sampleRate / 200, chunkFrames);
            for (int channel = 0; channel < channels; ++channel)
            {
                // A crossfade between two signals from -1 to 1 adds at most 2 / frames to the step of a tone. A level beside a trigger steps by 0.05.
                float tone = (float)(Tones.FrequencyHz(channel) * 2d * Math.PI / sampleRate);
                Assert.That(LargestStep(heard, channels, channel), Is.LessThanOrEqualTo(tone + (2f / crossfade) + 0.05f), $"channel {channel}");
                Assert.That(LargestStep(heard, channels, channel), Is.GreaterThan(tone * 0.9f), "the tone sounds");
            }
        }

        [TestCase(1, 512, TestName = "A flush joins the queue to the graph in mono")]
        [TestCase(2, 512, TestName = "A flush joins the queue to the graph in stereo")]
        [TestCase(2, 64, TestName = "A flush joins the queue to a short chunk")]
        [TestCase(1, 4_096, TestName = "A flush joins the queue to a long chunk")]
        public void AFlushJoinsTheQueueToTheGraph(int channels, int chunkFrames)
        {
            const int keptFrames = 480;
            const int lead = 4_800;
            DspLiveGraphProducer producer = new();
            Assert.That(producer.TryPrepare(GraphOf(new Tones()), SampleRate, chunkFrames, channels, 7UL), Is.True);
            NativeLiveAudioRingSink sink = new();
            Assert.That(sink.TryOpen(SampleRate, channels), Is.True);
            LiveAudioPump pump = new();
            Assert.That(pump.TryPrepare(SampleRate, channels, chunkFrames), Is.True);

            // Every frame that the device hears or will hear, against random reads and flushes.
            List<float> stream = new();
            Random random = new(7);
            long graphFrame = 0L;
            int read = 0;
            int flushes = 0;
            int refusals = 0;
            bool isHit = false;
            // A chunk that the ring did not take yet, and whether it starts with a hit.
            bool isWaiting = false;
            bool isWaitingHit = false;
            for (int step = 0; step < 600; ++step)
            {
                int kind = random.Next(3);
                if (kind == 0)
                {
                    _ = pump.Pump(producer, sink, () => 0d);
                    Fill();
                }
                else
                {
                    Assert.That(producer.TryApplyParameter(kind == 1 ? Trigger : Gain, 1f), Is.True);
                    isHit = isHit || kind == 1;
                    if (!isWaiting)
                    {
                        Render();
                    }

                    // The ring refuses a flush until the reader leaves an old segment.
                    if (pump.TryNotifyParameterChanged(producer, sink, () => 0d))
                    {
                        Flush();
                        ++flushes;
                    }
                    else
                    {
                        ++refusals;
                    }
                }

                Assert.That(pump.FrameCursor, Is.EqualTo(stream.Count / channels));
                int frames = random.Next(1, random.Next(2) == 0 ? 300 : (stream.Count / channels) - read);
                float[] heard = new float[frames * channels];
                Assert.That(sink.ReadBlock(heard, frames, channels), Is.EqualTo(frames));
                Assert.That(heard, Is.EqualTo(stream.GetRange(read * channels, heard.Length)).Within(1e-6f), $"step {step}");
                read += frames;
            }

            Assert.That(flushes, Is.GreaterThan(200));
            Assert.That(refusals, Is.GreaterThan(5));

            void Render()
            {
                isWaiting = true;
                isWaitingHit = isHit;
                isHit = false;
            }

            void Fill()
            {
                while ((stream.Count / channels) - read < lead)
                {
                    if (!isWaiting)
                    {
                        Render();
                    }

                    isWaiting = false;
                    for (int index = 0; index < chunkFrames * channels; ++index)
                    {
                        stream.Add(Tones.Sample(index % channels, graphFrame + (index / channels), SampleRate));
                    }

                    graphFrame += chunkFrames;
                }
            }

            void Flush()
            {
                int cut = Math.Min(stream.Count, (read + keptFrames) * channels);
                List<float> old = stream.GetRange(cut, stream.Count - cut);
                int joined = Math.Min((isWaitingHit ? 240 : Math.Min(240, chunkFrames)) * channels, old.Count);
                stream.RemoveRange(cut, old.Count);
                if (isWaitingHit)
                {
                    stream.AddRange(old.GetRange(old.Count - joined, joined));
                }

                Fill();
                for (int index = 0; index < joined; ++index)
                {
                    float share = ((index / channels) + 1f) / ((joined / channels) + 1f);
                    stream[cut + index] = old[index] + ((stream[cut + index] - old[index]) * share);
                }
            }
        }

        [TestCase("note", false, 512, TestName = "A hit keeps its attack 15 ms after the change")]
        [TestCase("note", false, 64, TestName = "A hit keeps its attack with a chunk shorter than the crossfade")]
        [TestCase("note", true, 512, TestName = "A hit scheduled with a level keeps its attack")]
        [TestCase("rack", false, 512, TestName = "A hit on two effects that share a key keeps its attack")]
        public void AHitKeepsItsAttack(string node, bool scheduled, int chunkFrames)
        {
            const int hitUpdate = 9;
            const int heardFrames = hitUpdate * 800 / CallbackFrames * CallbackFrames;
            DspParameterAddress hit = new(node, "trigger");
            DspGraph graph = GraphOf(new Tones { IsPercussion = true });
            if (string.Equals(node, "rack", StringComparison.Ordinal))
            {
                AddRack(graph, new Shutter { IsClosed = true }, new Shutter { IsClosed = true });
                Assert.That(graph.TryGetSource(0, out DspSource drum) && drum.TrySetParameter("trigger", 1f), Is.True);
            }

            float[] heard = Play(
                graph,
                20,
                (update, channel, producer) =>
                {
                    if (update == hitUpdate)
                    {
                        Assert.That(scheduled ? producer.TryScheduleParameter(producer.NextSchedulableFrame, hit, 1f) : channel.TryWrite(hit, 1f), Is.True);
                        Assert.That(!scheduled || channel.TryWrite(Gain, 0.5f), Is.True);
                    }
                },
                chunkFrames: chunkFrames
            );
            int first = Array.FindIndex(heard, sample => sample != 0f);
            Assert.That(first - heardFrames, Is.EqualTo(720), "15 ms after the last callback");
            Assert.That(heard[first], Is.EqualTo(scheduled ? 0.5f : 1f), "the first sample has its full level");
        }

        [TestCase(512, TestName = "A device that reads 11 ms during a flush finds its audio")]
        [TestCase(1_024, TestName = "A device that reads 21 ms during a flush finds its audio")]
        public void ADeviceCanReadWhileAChangeRenders(int callbackFrames)
        {
            Tones source = new();
            DspLiveGraphProducer producer = new();
            Assert.That(producer.TryPrepare(GraphOf(source), SampleRate, LiveAudioPump.DefaultChunkFrames, 1, 7UL), Is.True);
            NativeLiveAudioRingSink sink = new();
            Assert.That(sink.TryOpen(SampleRate, 1), Is.True);
            LiveAudioPump pump = new();
            Assert.That(pump.TryPrepare(SampleRate, 1), Is.True);
            _ = pump.Pump(producer, sink, () => 0d);
            float[] block = new float[callbackFrames];
            int reads = 0;
            source.DuringProcess = () =>
            {
                source.DuringProcess = null;
                Assert.That(sink.ReadBlock(block, callbackFrames, 1), Is.EqualTo(callbackFrames));
                ++reads;
            };
            Assert.That(producer.TryApplyParameter(Gain, 0.5f), Is.True);
            Assert.That(pump.TryNotifyParameterChanged(producer, sink, () => 0d), Is.True);
            Assert.That(reads, Is.EqualTo(1));
            Assert.That(sink.UnderrunCount, Is.Zero);
        }

        [TestCase("note", TestName = "A gate that throws on its first edge ends on the last value")]
        [TestCase("rack", TestName = "A shared gate that throws on its first edge ends on the last value")]
        public void AThrowingGateEndsOnTheLastValue(string node)
        {
            DspLiveGraphProducer producer = PrepareGate(node, out Tones source, out Shutter shutter);
            DspLiveParameterChannel channel = new(8);
            DspParameterAddress gate = new(node, "gate");
            source.OnGate = shutter.OnGate = value =>
            {
                if (0.5f <= value)
                {
                    throw new InvalidOperationException("The gate cannot open");
                }
            };
            Assert.That(channel.TryWrite(gate, 1f), Is.True);
            Assert.That(channel.TryWrite(gate, 0f), Is.True);
            Assert.Throws<InvalidOperationException>(() => producer.DrainParameters(channel));
            Assert.That(source.Heard("gate") + string.Join(" ", shutter.Log), Is.EqualTo("0"));
            Assert.That(producer.Renderer.TryCaptureParameterChanges(out List<(string path, int effect, string key, float value, bool isGate)> kept), Is.True);
            Assert.That(kept[0].value, Is.Zero);
        }

        [TestCase("note", TestName = "A clear in the first edge of a gate cancels the second")]
        [TestCase("rack", TestName = "A clear in the first edge of a shared gate cancels the second")]
        public void AClearInAGateCancelsItsLastValue(string node)
        {
            DspLiveGraphProducer producer = PrepareGate(node, out Tones source, out Shutter shutter);
            DspLiveParameterChannel channel = new(8);
            DspParameterAddress gate = new(node, "gate");
            source.OnGate = shutter.OnGate = _ => channel.ClearPending();
            Assert.That(channel.TryWrite(gate, 0f), Is.True);
            Assert.That(channel.TryWrite(gate, 1f), Is.True);
            Assert.That(producer.DrainParameters(channel), Is.EqualTo(1));
            Assert.That(source.Heard("gate") + string.Join(" ", shutter.Log), Is.EqualTo("0"));
            Assert.That(producer.Renderer.TryCaptureParameterChanges(out List<(string path, int effect, string key, float value, bool isGate)> kept), Is.True);
            Assert.That(kept[0].value, Is.Zero);
            Assert.That(producer.DrainParameters(channel), Is.Zero);
        }

        [TestCase(new[] { 0f }, 1f, ExpectedResult = "0 1", TestName = "An open after a close that the drain holds back")]
        [TestCase(new[] { 1f, 0f }, 1f, ExpectedResult = "0 1", TestName = "An open after two edges that the drain holds back")]
        [TestCase(new[] { 1f, 0f }, 0f, ExpectedResult = "1 0", TestName = "A repeated close keeps the edge that the drain holds back")]
        public string AWriteDuringTheDrainKeepsTheEdgeBeforeIt(float[] first, float during)
        {
            DspLiveGraphProducer producer = PrepareGate("note", out Tones source, out _);
            DspLiveParameterChannel channel = new(8);
            foreach (float value in first)
            {
                Assert.That(channel.TryWrite(Gate, value), Is.True);
            }

            // The drain sets the level first, and already holds the value of the gate.
            Assert.That(channel.TryWrite(Gain, 0.5f), Is.True);
            source.OnGain = () => Assert.That(channel.TryWrite(Gate, during), Is.True);
            Assert.That(producer.DrainParameters(channel), Is.EqualTo(2));
            return source.Heard("gate");
        }

        [TestCase(false, TestName = "A refused chunk does not play after a reset")]
        [TestCase(true, TestName = "A refused chunk does not play for another graph")]
        public void ARefusedChunkBelongsToItsGraph(bool isAnother)
        {
            DspLiveGraphProducer producer = PrepareGate("note", out _, out _);
            DspLiveGraphProducer next = isAnother ? PrepareGate("note", out _, out _) : producer;
            NativeLiveAudioRingSink sink = new();
            Assert.That(sink.TryOpen(SampleRate, 1), Is.True);
            LiveAudioPump pump = new();
            Assert.That(pump.TryPrepare(SampleRate, 1), Is.True);
            int flushes = 0;
            while (flushes < 10 && pump.TryNotifyParameterChanged(producer, sink, () => 0d))
            {
                ++flushes;
            }

            Assert.That(flushes, Is.LessThan(10), "the ring refuses a flush until the device reads");
            float[] queued = new float[(int)Math.Round(sink.BufferedSeconds * SampleRate)];
            Assert.That(sink.ReadBlock(queued, queued.Length, 1), Is.EqualTo(queued.Length));
            if (!isAnother)
            {
                producer.Reset();
                pump.Reset();
            }

            Assert.That(pump.Pump(next, sink, () => 0d), Is.GreaterThan(0));
            float[] heard = new float[CallbackFrames];
            Assert.That(sink.ReadBlock(heard, heard.Length, 1), Is.EqualTo(heard.Length));
            Assert.That(heard[100], Is.EqualTo(Tones.Sample(0, 100L, SampleRate)).Within(1e-6f), "the graph starts at its first frame");
        }

        [Test]
        public void ALevelAfterAnOldHitStillCrossfades()
        {
            float[] heard = Play(GraphOf(new Tones()), 30, (update, channel, producer) =>
            {
                Assert.That(update != 2 || producer.TryScheduleParameter(producer.NextSchedulableFrame, Trigger, 1f), Is.True);
                Assert.That(update != 20 || channel.TryWrite(Gain, 0f), Is.True);
            });
            Assert.That(LargestStep(heard, 1, 0, 19 * 800), Is.LessThanOrEqualTo((float)(Tones.FrequencyHz(0) * 2d * Math.PI / SampleRate) + (2f / 240f)));
            Assert.That(heard[^1], Is.Zero);
        }

        [TestCaseSource(nameof(WritesInOneUpdate))]
        public string AGateHearsBothEdgesOfAnUpdate(string key, float[] values)
        {
            Tones source = new();
            DspLiveGraphProducer producer = new();
            Assert.That(producer.TryPrepare(GraphOf(source), SampleRate, CallbackFrames, 1, 7UL), Is.True);
            DspLiveParameterChannel channel = new(8);
            DspParameterAddress address = new("note", key);
            string heard = Update(values);
            Assert.That(Update(values), Is.EqualTo(heard), "the slot is bound now");

            float last = values[^1];
            string alone = FormattableString.Invariant($"{last}");
            Assert.That(Update(last), Is.EqualTo(alone), "the edge of the update before is gone");
            WriteAll(values);
            channel.ClearPending();
            Assert.That(Update(last), Is.EqualTo(alone), "a clear drops the edge");
            WriteAll(values);
            channel.DiscardPending(0);
            Assert.That(Update(last), Is.EqualTo(alone), "a discard drops the edge");

            channel = new DspLiveParameterChannel(8);
            Assert.That(channel.TryBind(address, out _), Is.True);
            Assert.That(Update(last), Is.EqualTo(alone), "a new slot has no edge");
            return heard;

            void WriteAll(params float[] writes)
            {
                foreach (float value in writes)
                {
                    Assert.That(channel.TryWrite(address, value), Is.True);
                }
            }

            string Update(params float[] writes)
            {
                source.Log.Clear();
                WriteAll(writes);
                Assert.That(producer.DrainParameters(channel), Is.EqualTo(1), "both edges count as one update");
                return source.Heard(key);
            }
        }

        [TestCase("gate", TestName = "Each gate that shares a key hears both edges")]
        [TestCase("1.gate", TestName = "A gate of one effect hears both edges")]
        public void AGateInAChainHearsBothEdges(string key)
        {
            Shutter first = new();
            Shutter second = new();
            DspGraph graph = GraphOf(new Tones());
            _ = AddRack(graph, first, second);
            DspLiveGraphProducer producer = new();
            Assert.That(producer.TryPrepare(graph, SampleRate, CallbackFrames, 1, 7UL), Is.True);
            DspLiveParameterChannel channel = new(8);
            Assert.That(channel.TryWrite(new("rack", key), 0f), Is.True);
            Assert.That(channel.TryWrite(new("rack", key), 1f), Is.True);
            Assert.That(producer.DrainParameters(channel), Is.EqualTo(1));
            Assert.That(second.Log, Is.EqualTo(new[] { 0f, 1f }));
            Assert.That(first.Log, Is.EqualTo(key[0] == '1' ? Array.Empty<float>() : new[] { 0f, 1f }));
            Assert.That(producer.Renderer.TryCaptureParameterChanges(out List<(string path, int effect, string key, float value, bool isGate)> kept), Is.True);
            Assert.That(kept.Count, Is.EqualTo(key[0] == '1' ? 1 : 2));
            Assert.That(kept[^1], Is.EqualTo(("rack", 1, "gate", 1f, true)));
            Assert.That(producer.TryScheduleParameter(producer.NextSchedulableFrame + 4_800, new("rack", "1.gate"), 0f), Is.True);
            Assert.That(producer.Renderer.TryCaptureParameterChanges(out kept), Is.True);
            Assert.That(kept[^1], Is.EqualTo(("rack", 1, "gate", 0f, true)), "a new timeline loses the close");
            Assert.That(kept[0].value, Is.EqualTo(key[0] == '1' ? 0f : 1f), "the close is for the second effect only");
        }

        [TestCaseSource(nameof(GatesOnAReload))]
        public string AReloadKeepsAGate(float[] written, float[] scheduled)
        {
            DspLiveGraphProducer producer = new();
            Assert.That(producer.TryPrepare(GraphOf(new Tones()), SampleRate, CallbackFrames, 1, 7UL), Is.True);
            foreach (float value in written)
            {
                Assert.That(producer.TryApplyParameter(Gate, value), Is.True);
            }

            Assert.That(producer.TryApplyParameter(Trigger, 1f), Is.True);
            for (int index = 0; index < scheduled.Length; ++index)
            {
                Assert.That(producer.TryScheduleParameter(producer.NextSchedulableFrame + 4_800 + index, Gate, scheduled[index]), Is.True);
            }

            Assert.That(producer.TryScheduleParameter(producer.NextSchedulableFrame + 9_600, Trigger, 0f), Is.True);
            Assert.That(producer.TryApplyParameter(Gain, 0.25f), Is.True);
            Assert.That(producer.Renderer.TryCaptureParameterChanges(out List<(string path, int effect, string key, float value, bool isGate)> kept), Is.True);
            Assert.That(kept[0], Is.EqualTo(("note", -1, "gain", 0.25f, false)), "levels come first");
            string gate = kept.Count == 1 ? string.Empty : FormattableString.Invariant($"{kept[1].key}={kept[1].value}");
            Assert.That(kept.Count, Is.LessThanOrEqualTo(2), "a trigger stays spent");
            Assert.That(kept.Count == 1 || kept[1].isGate, Is.True);
            producer.Reset();
            Assert.That(producer.Renderer.TryCaptureParameterChanges(out kept), Is.True);
            Assert.That(kept == null, Is.True, "a reset closes the gate");
            return gate;
        }

        [Test]
        public void OnlyAnEventThatWaitsForTheGateClosesIt()
        {
            DspGraph graph = GraphOf(new Tones());
            Assert.That(graph.TryAddSource(new Tones(), "other", out int other), Is.True);
            Assert.That(graph.TryAddEdge(other, AddRack(graph)), Is.True);
            DspLiveGraphProducer producer = new();
            Assert.That(producer.TryPrepare(graph, SampleRate, CallbackFrames, 1, 7UL), Is.True);
            Assert.That(producer.TryScheduleParameter(producer.NextSchedulableFrame, Gate, 0f), Is.True);
            producer.Render(new float[CallbackFrames], CallbackFrames, 1, 0L);
            Assert.That(producer.TryApplyParameter(Gate, 1f), Is.True);
            Assert.That(producer.TryScheduleParameter(producer.NextSchedulableFrame, new("other", "gate"), 0f), Is.True);
            Assert.That(producer.Renderer.TryCaptureParameterChanges(out List<(string path, int effect, string key, float value, bool isGate)> kept), Is.True);
            Assert.That(kept, Is.EqualTo(new[] { ("note", -1, "gate", 1f, true) }));
        }

        [TestCase(0, "0.gate", ExpectedResult = false, TestName = "A wire opens its own gate again")]
        [TestCase(1, "0.gate", ExpectedResult = true, TestName = "A wire on another effect leaves the gate held")]
        public bool AReloadLeavesAGateToItsWire(int wired, string held)
        {
            DspGraph graph = GraphOf(new Tones());
            int rack = AddRack(graph, new Shutter(), new Shutter());
            Assert.That(graph.TryAddSource(new DspClock(), "clock", out int clock), Is.True);
            Assert.That(graph.TryAddModulationEdge(clock, rack, "gate", targetEffectIndex: wired), Is.True);
            DspLiveGraphProducer producer = new();
            Assert.That(producer.TryPrepare(graph, SampleRate, CallbackFrames, 1, 7UL), Is.True);
            Assert.That(producer.TryApplyParameter(new("rack", held), 1f), Is.True);
            Assert.That(producer.Renderer.TryCaptureParameterChanges(out List<(string path, int effect, string key, float value, bool isGate)> kept), Is.True);
            return kept != null;
        }

        [Test]
        public void ALiveGateAllocatesNothing()
        {
            DspLiveGraphProducer producer = new();
            Assert.That(producer.TryPrepare(GraphOf(new DspEnvelope()), SampleRate, LiveAudioPump.DefaultChunkFrames, 2, 7UL), Is.True);
            NativeLiveAudioRingSink sink = new();
            Assert.That(sink.TryOpen(SampleRate, 2), Is.True);
            LiveAudioPump pump = new();
            Assert.That(pump.TryPrepare(SampleRate, 2), Is.True);
            DspLiveParameterChannel channel = new(8);
            Assert.That(channel.TryBind(Gate, out int slot), Is.True);
            Assert.That(producer.WarmParameter(Gate), Is.True);
            float[] block = new float[CallbackFrames * 2];
            int flushes = 0;
            Action update = () =>
            {
                _ = channel.TryWriteBound(slot, 0f);
                _ = channel.TryWriteBound(slot, 1f);
                flushes += 0 < producer.DrainParameters(channel) && pump.TryNotifyParameterChanged(producer, sink) ? 1 : 0;
                _ = sink.ReadBlock(block, CallbackFrames, 2);
            };
            for (int warmup = 0; warmup < 320; ++warmup)
            {
                update();
            }

            flushes = 0;
            AllocationCounter.AssertNoAllocations(update, 256, "a live gate that closes and opens");
            Assert.That(flushes, Is.EqualTo(256));
            Assert.That(sink.UnderrunCount, Is.Zero);
        }

        /// <summary>A different sine on each channel, or silence that a trigger ends, with a log of each value it takes.</summary>
        private sealed class Tones : DspSource
        {
            public override string DisplayName => "Tones";
            public List<(string Key, float Value)> Log { get; } = new();
            public bool IsPercussion { get; set; }
            public Action DuringProcess { get; set; }
            public Action OnGain { get; set; }
            public Action<float> OnGate { get; set; }

            private float _gain = 1f;
            private bool _hit;
            private int _sampleRate;
            private long _frame;

            public Tones()
            {
                RegisterParameter(
                    "gain",
                    () => _gain,
                    value =>
                    {
                        _gain = value;
                        Log.Add(("gain", value));
                        OnGain?.Invoke();
                    }
                );
                RegisterWriteOnlyParameter("trigger", value =>
                {
                    _hit = true;
                    Log.Add(("trigger", value));
                });
                RegisterWriteOnlyParameter(new DspParameterDescriptor("gate", "Gate", 0f, 1f, 0f, isGate: true), value =>
                {
                    OnGate?.Invoke(value);
                    Log.Add(("gate", value));
                });
            }

            public static double FrequencyHz(int channel)
            {
                return 110d + (channel * 77d);
            }

            public static float Sample(int channel, long frame, int sampleRate)
            {
                return (float)Math.Sin(2d * Math.PI * FrequencyHz(channel) * frame / sampleRate);
            }

            public string Heard(string key)
            {
                List<string> values = new();
                foreach ((string logged, float value) in Log)
                {
                    if (string.Equals(logged, key, StringComparison.Ordinal))
                    {
                        values.Add(FormattableString.Invariant($"{value}"));
                    }
                }

                return string.Join(" ", values);
            }

            public override void Reset()
            {
                _frame = 0L;
            }

            public override void Process(float[] buffer, int offset, int count, int channels)
            {
                DuringProcess?.Invoke();
                for (int index = 0; index < count; ++index)
                {
                    int channel = index % channels;
                    double tone = IsPercussion
                        ? _hit
                            ? 1d
                            : 0d
                        : Math.Sin(2d * Math.PI * FrequencyHz(channel) * _frame / _sampleRate);
                    buffer[offset + index] = (float)(tone * _gain);
                    _frame += channel == channels - 1 ? 1 : 0;
                }
            }

            protected override void PrepareCore(int sampleRate, int maxBlockSize, int channels)
            {
                _sampleRate = sampleRate;
            }
        }

        /// <summary>An effect that logs its gate, and is silent while it is closed. A trigger opens it.</summary>
        private sealed class Shutter : DspEffect
        {
            public override string DisplayName => "Shutter";
            public List<float> Log { get; } = new();
            public bool IsClosed { get; set; }
            public Action<float> OnGate { get; set; }

            public Shutter()
            {
                RegisterWriteOnlyParameter(new DspParameterDescriptor("gate", "Gate", 0f, 1f, 0f, isGate: true), value =>
                {
                    OnGate?.Invoke(value);
                    Log.Add(value);
                });
                RegisterWriteOnlyParameter("trigger", _ => IsClosed = false);
            }

            public override void Reset() { }

            public override void Process(float[] buffer, int offset, int count, int channels)
            {
                if (IsClosed)
                {
                    Array.Clear(buffer, offset, count);
                }
            }

            protected override void PrepareCore(int sampleRate, int maxBlockSize, int channels) { }
        }
    }
}
