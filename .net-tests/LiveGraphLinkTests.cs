namespace WallstopStudios.DxAudio.Tests
{
    using System;
    using System.Collections.Generic;
    using NUnit.Framework;
    using WallstopStudios.DxAudio.Tests.Dsp;
    using WallstopStudios.DxAudio.Tests.Editor;
    using WallstopStudios.DxAudio.Worklet;

    /// <summary>A voice that sends its graph to an audio thread, which here is the class that the WebAssembly module runs.</summary>
    [TestFixture]
    public sealed class LiveGraphLinkTests
    {
        private const int SampleRate = 48_000;
        private const int Channels = 2;
        private const int BlockFrames = 128;
        private const int Capacity = 64;
        private const double LeadSeconds = 0.01d;

        private static (DspLiveGraphProducer Producer, DspGraph Graph) Prepare(DspModuleDefinition definition)
        {
            Assert.That(DspModuleFlattener.TryFlatten(definition, out DspGraph graph, out DspModuleFlattenResult flat), Is.True, () => string.Join("\n", flat.Problems));
            DspLiveGraphProducer producer = new();
            Assert.That(producer.TryPrepare(graph, flat.InputNode, flat.OutputNode, SampleRate, BlockFrames, Channels, 7UL, long.MaxValue, out string error), Is.True, () => error);
            return (producer, graph);
        }

        private static List<(DspParameterAddress Address, DspParameterDescriptor Descriptor)> FindParameters(DspGraph graph)
        {
            List<(DspParameterAddress Address, DspParameterDescriptor Descriptor)> found = new();
            for (int node = 0; node < graph.NodeCount; ++node)
            {
                string path = graph.GetNodePath(node);
                if (graph.TryGetSource(node, out DspSource source))
                {
                    for (int index = 0; index < source.ParameterCount && found.Count < Capacity; ++index)
                    {
                        Assert.That(source.TryGetParameterDescriptor(index, out DspParameterDescriptor descriptor), Is.True);
                        found.Add((new DspParameterAddress(path, descriptor.Key), descriptor));
                    }
                }
                else if (graph.TryGetChain(node, out DspChain chain))
                {
                    for (int stage = 0; stage < chain.Count; ++stage)
                    {
                        for (int index = 0; index < chain[stage].ParameterCount && found.Count < Capacity; ++index)
                        {
                            Assert.That(chain[stage].TryGetParameterDescriptor(index, out DspParameterDescriptor descriptor), Is.True);
                            found.Add((new DspParameterAddress(path, descriptor.Key, stage), descriptor));
                        }
                    }
                }
            }

            return found;
        }

        private static bool HasWire(DspGraph graph, in DspParameterAddress address)
        {
            string path = address.Node.ToString();
            int effect = address.EffectIndex ?? -1;
            for (int node = 0; node < graph.NodeCount; ++node)
            {
                if (string.Equals(graph.GetNodePath(node), path, StringComparison.Ordinal))
                {
                    DspEffect stage = 0 <= effect && graph.TryGetChain(node, out DspChain chain) ? chain[effect] : null;
                    return graph.HasWire(node, stage, address.Key);
                }
            }

            return false;
        }

        private static float RandomValue(Random random, in DspParameterDescriptor descriptor)
        {
            return descriptor.IsWriteOnly ? random.Next(2) : descriptor.MinimumValue + ((descriptor.MaximumValue - descriptor.MinimumValue) * (float)random.NextDouble());
        }

        private static DspModuleDefinition CreateTone()
        {
            return new DspModuleDefinition(
                "Tone",
                new[]
                {
                    DspModuleNodeDefinition.ForSource("osc", () => new DspPolyBlepOscillator { Gain = 0.25f }),
                    DspModuleNodeDefinition.ForSource("env", () => new DspControlEnvelope()),
                    DspModuleNodeDefinition.ForJunction("out"),
                },
                new[] { DspModuleEdgeDefinition.ForAudio("osc", "out"), DspModuleEdgeDefinition.ForModulation("env", new("osc", "pulseWidth")) },
                string.Empty,
                "out"
            );
        }

        private static List<(string Path, int Effect, string Key, float Value, bool IsGate)> Capture(DspLiveGraphProducer producer)
        {
            Assert.That(producer.Renderer.TryCaptureParameterChanges(out List<(string path, int effect, string key, float value, bool isGate)> changes), Is.True);
            return changes;
        }

        [Test]
        public void RandomHistoriesSoundTheSameOnBothThreads()
        {
            int audible = 0;
            int changed = 0;
            for (int seed = 0; seed < 60; ++seed)
            {
                Random random = new(seed);
                DspModuleDefinition definition = RandomDspModules.Create(new Random(seed), seed % 3, "m" + seed);
                (DspLiveGraphProducer expected, _) = Prepare(definition);
                (DspLiveGraphProducer copy, DspGraph graph) = Prepare(definition);
                DspLiveParameterChannel expectedChannel = new(Capacity);
                DspLiveParameterChannel channel = new(Capacity);
                HostedSink sink = new();
                LiveGraphLink link = new();
                Assert.That(link.TryOpen(sink, graph, 7UL, long.MaxValue, Capacity, LeadSeconds), Is.True, $"seed {seed}: {sink.Error}");
                sink.GraphState = LiveGraphState.Ready;
                List<(DspParameterAddress Address, DspParameterDescriptor Descriptor)> parameters = FindParameters(graph);
                float[] block = new float[BlockFrames * Channels];
                float peak = 0f;
                bool isPlaying = false;
                for (int step = 0; step < 160; ++step)
                {
                    if (isPlaying && random.Next(50) == 0)
                    {
                        isPlaying = false;
                        sink.Stop();
                        link.Rewind();
                        copy.Reset();
                        expected.Reset();
                    }
                    else if (!isPlaying && random.Next(3) == 0)
                    {
                        isPlaying = true;
                        link.Start();
                    }

                    int writes = parameters.Count == 0 ? 0 : random.Next(5) - 1;
                    for (int write = 0; write < writes; ++write)
                    {
                        (DspParameterAddress address, DspParameterDescriptor descriptor) = parameters[random.Next(parameters.Count)];
                        float value = RandomValue(random, descriptor);
                        if (random.Next(4) == 0)
                        {
                            long frame = link.NextSchedulableFrame(copy) + random.Next(4_000);
                            bool scheduled = link.TrySchedule(copy, frame, address, value);
                            Assert.That(expected.TryScheduleParameter(frame, address, value), Is.EqualTo(scheduled), $"seed {seed}, step {step}");
                            continue;
                        }

                        Assert.That(channel.TryWrite(address, value), Is.EqualTo(expectedChannel.TryWrite(address, value)));
                        ++changed;
                    }

                    link.Pump(copy, channel);
                    _ = expected.DrainParameters(expectedChannel);
                    if (!isPlaying)
                    {
                        continue;
                    }

                    for (int blocks = random.Next(1, 7); 0 < blocks; --blocks)
                    {
                        expected.Render(block, BlockFrames, Channels, expected.RenderedFrames);
                        sink.Voice.Render(BlockFrames);
                        for (int index = 0; index < block.Length; ++index)
                        {
                            peak = Math.Max(peak, Math.Abs(block[index]));
                            if (BitConverter.SingleToInt32Bits(block[index]) != BitConverter.SingleToInt32Bits(sink.Voice.Block[index]))
                            {
                                Assert.Fail($"seed {seed}, step {step}, sample {index}: {block[index]} on the main thread, {sink.Voice.Block[index]} on the audio thread");
                            }
                        }
                    }

                    Assert.That(sink.Voice.HasActiveSources, Is.EqualTo(expected.HasActiveSources), $"seed {seed}, step {step}");
                }

                audible += 0.001f < peak ? 1 : 0;
            }

            Assert.That(audible, Is.GreaterThan(45), "Most of the random graphs must make a sound, or the comparison shows nothing.");
            Assert.That(changed, Is.GreaterThan(5_000));
        }

        [Test]
        public void TheSilentCopyHasTheLevelsOfTheGraphThatPlays()
        {
            int compared = 0;
            int ambiguous = 0;
            for (int seed = 0; seed < 60; ++seed)
            {
                Random random = new(seed);
                (DspLiveGraphProducer copy, DspGraph graph) = Prepare(RandomDspModules.Create(new Random(seed), 1, "m" + seed));
                DspLiveParameterChannel channel = new(Capacity);
                HostedSink sink = new() { GraphState = LiveGraphState.Ready };
                LiveGraphLink link = new();
                Assert.That(link.TryOpen(sink, graph, 7UL, long.MaxValue, Capacity, LeadSeconds), Is.True);
                link.Start();
                List<(DspParameterAddress Address, DspParameterDescriptor Descriptor)> parameters = FindParameters(graph);

                // A graph cannot tell a new knob value from the same value of a wire, and no wire runs on the copy.
                _ = parameters.RemoveAll(item => HasWire(graph, item.Address));
                List<(DspParameterAddress Address, long Frame)> events = new();
                HashSet<(string Path, int Effect, string Key)> unclear = new();
                for (int step = 0; step < 60; ++step)
                {
                    (DspParameterAddress address, DspParameterDescriptor descriptor) = parameters[random.Next(parameters.Count)];
                    float value = RandomValue(random, descriptor);
                    (string Path, int Effect, string Key) name = (address.Node.ToString(), address.EffectIndex ?? -1, address.Key);
                    long next = link.NextSchedulableFrame(copy);
                    if (random.Next(3) == 0)
                    {
                        long frame = next + random.Next(1_000);
                        if (link.TrySchedule(copy, frame, address, value))
                        {
                            events.Add((address, frame));
                            _ = unclear.Remove(name);
                        }
                    }
                    else if (channel.TryWrite(address, value))
                    {
                        // The copy runs one lead ahead, so it has an event from inside the lead before this change, and the sound after it.
                        long playing = sink.Voice.Frame;
                        bool overlaps = events.Exists(item => item.Address.Equals(address) && playing <= item.Frame && item.Frame < next);
                        _ = overlaps ? unclear.Add(name) : unclear.Remove(name);
                    }

                    link.Pump(copy, channel);
                    sink.Voice.Render(BlockFrames);
                }

                // The copy is ahead by the lead, so let the last events come.
                for (int block = 0; block < 20; ++block)
                {
                    sink.Voice.Render(BlockFrames);
                }

                link.Pump(copy, channel);
                List<(string Path, int Effect, string Key, float Value, bool IsGate)> expected = Capture(sink.Voice.Producer);
                List<(string Path, int Effect, string Key, float Value, bool IsGate)> actual = Capture(copy);
                ambiguous += expected.RemoveAll(item => unclear.Contains((item.Path, item.Effect, item.Key)));
                _ = actual.RemoveAll(item => unclear.Contains((item.Path, item.Effect, item.Key)));
                compared += expected.Count;
                Assert.That(actual, Is.EquivalentTo(expected), $"seed {seed}");
            }

            Assert.That(compared, Is.GreaterThan(1_000));
            Assert.That(ambiguous, Is.InRange(1, compared / 20));
        }

        [Test]
        public void ChangesWaitForThePlatformAndArriveBeforeTheStart()
        {
            (DspLiveGraphProducer copy, DspGraph graph) = Prepare(CreateTone());
            DspLiveParameterChannel channel = new(Capacity);
            HostedSink sink = new();
            LiveGraphLink link = new();
            Assert.That(link.TryOpen(sink, graph, 7UL, long.MaxValue, Capacity, LeadSeconds), Is.True);
            Assert.That(link.IsOpen, Is.True);
            Assert.That(link.IsReady, Is.False);

            link.Start();
            Assert.That(channel.TryWrite(new("osc", "gain"), 0.5f), Is.True);
            Assert.That(channel.TryWrite(new("env", "gate"), 1f), Is.True);
            link.Pump(copy, channel);
            Assert.That(sink.Calls, Is.Empty);
            Assert.That(link.HasPlayed, Is.False);

            sink.GraphState = LiveGraphState.Ready;
            sink.IsPaused = true;
            Assert.That(channel.TryWrite(new("osc", "gain"), 0.75f), Is.True);
            link.Pump(copy, channel);
            Assert.That(sink.Calls, Is.Empty, "A page that waits for its first click must not collect messages.");

            sink.IsPaused = false;
            link.Pump(copy, channel);
            Assert.That(sink.Calls, Is.EqualTo(new[] { "add osc gain", "post 0 0.75", "add env gate", "post 1 1", "start" }));
            Assert.That(link.HasPlayed, Is.True);

            link.Pump(copy, channel);
            Assert.That(sink.Calls.Count, Is.EqualTo(5), "Nothing changed.");
            link.Start();
            Assert.That(sink.Calls.Count, Is.EqualTo(5), "It plays already.");
        }

        [Test]
        public void AGateThatOpensAndClosesInOneFrameSendsBothEdges()
        {
            (DspLiveGraphProducer copy, DspGraph graph) = Prepare(CreateTone());
            DspLiveParameterChannel channel = new(Capacity);
            HostedSink sink = new() { GraphState = LiveGraphState.Ready };
            LiveGraphLink link = new();
            Assert.That(link.TryOpen(sink, graph, 7UL, long.MaxValue, Capacity, LeadSeconds), Is.True);

            Assert.That(channel.TryWrite(new("env", "gate"), 1f), Is.True);
            Assert.That(channel.TryWrite(new("env", "gate"), 0f), Is.True);
            link.Pump(copy, channel);

            Assert.That(sink.Calls, Is.EqualTo(new[] { "add env gate", "post 0 1", "post 0 0" }));
        }

        [Test]
        public void AGateThatIsOpenForLessThanAFrameReachesBothGraphs()
        {
            DspModuleDefinition pulse = new(
                "Pulse",
                new[] { DspModuleNodeDefinition.ForSource("env", () => new DspEnvelope()), DspModuleNodeDefinition.ForJunction("out") },
                new[] { DspModuleEdgeDefinition.ForAudio("env", "out") },
                string.Empty,
                "out"
            );
            (DspLiveGraphProducer copy, DspGraph graph) = Prepare(pulse);
            DspLiveParameterChannel channel = new(Capacity);
            HostedSink sink = new() { GraphState = LiveGraphState.Ready };
            LiveGraphLink link = new();
            Assert.That(link.TryOpen(sink, graph, 7UL, long.MaxValue, Capacity, LeadSeconds), Is.True);
            Assert.That(copy.HasActiveSources, Is.False);

            Assert.That(channel.TryWrite(new("env", "gate"), 1f), Is.True);
            Assert.That(channel.TryWrite(new("env", "gate"), 0f), Is.True);
            link.Pump(copy, channel);

            Assert.That(copy.HasActiveSources, Is.True);
            Assert.That(sink.Voice.HasActiveSources, Is.True);
        }

        [Test]
        public void AChangeThatADrainHoldsCannotBeTaken()
        {
            UnregisteredSource own = new();
            DspModuleDefinition custom = new(
                "Custom",
                new[]
                {
                    DspModuleNodeDefinition.ForSource("own", () => own),
                    DspModuleNodeDefinition.ForSource("osc", () => new DspPolyBlepOscillator()),
                    DspModuleNodeDefinition.ForJunction("out"),
                },
                new[] { DspModuleEdgeDefinition.ForAudio("own", "out"), DspModuleEdgeDefinition.ForAudio("osc", "out") },
                string.Empty,
                "out"
            );
            (DspLiveGraphProducer producer, _) = Prepare(custom);
            DspLiveParameterChannel channel = new(Capacity);
            List<bool> taken = new();
            own.OnLevel = () =>
            {
                _ = channel.TryWrite(new("osc", "gain"), 0.5f);
                taken.Add(channel.TryTake(1, out _, out _));
            };
            Assert.That(channel.TryWrite(new("own", "level"), 0.5f), Is.True);
            Assert.That(channel.TryWrite(new("osc", "gain"), 0.25f), Is.True);
            _ = producer.DrainParameters(channel);

            Assert.That(taken, Is.EqualTo(new[] { false }));
            Assert.That(channel.TryWrite(new("osc", "gain"), 0.75f), Is.True);
            Assert.That(channel.TryTake(1, out float? edge, out float value), Is.True);
            Assert.That(value, Is.EqualTo(0.75f));
            Assert.That(edge, Is.Null);
        }

        [Test]
        public void ANewGraphGetsItsOwnLengthAndParameters()
        {
            (DspLiveGraphProducer copy, DspGraph graph) = Prepare(CreateTone());
            DspLiveParameterChannel channel = new(Capacity);
            LiveGraphLink link = new();
            for (long length = 1_000L; length <= 2_000L; length += 1_000L)
            {
                HostedSink sink = new() { GraphState = LiveGraphState.Ready };
                Assert.That(link.TryOpen(sink, graph, 7UL, length, Capacity, LeadSeconds), Is.True);
                Assert.That(sink.Voice.Producer.Renderer.TotalFrames, Is.EqualTo(length));
                Assert.That(channel.TryWrite(new("osc", "gain"), length * 0.0001f), Is.True);
                link.Pump(copy, channel);
                Assert.That(sink.Calls[0], Is.EqualTo("add osc gain"));
            }
        }

        [Test]
        public void AGraphOnTheAudioThreadKeepsEachChangeInItsPlace()
        {
            (_, DspGraph graph) = Prepare(CreateTone());
            HostedSink sink = new();
            Assert.That(new LiveGraphLink().TryOpen(sink, graph, 7UL, long.MaxValue, Capacity, LeadSeconds), Is.True);
            WorkletVoice voice = sink.Voice;
            int gain = voice.AddParameter(new("osc", "gain"));

            voice.Restore(gain, 0.5f);
            Assert.That(Capture(voice.Producer), Has.Some.EqualTo(("osc", -1, "gain", 0.5f, false)));

            for (int block = 0; block < 4; ++block)
            {
                voice.Render(BlockFrames);
            }

            voice.Schedule(gain, 10L, 0.75f);
            voice.Render(BlockFrames);
            Assert.That(Capture(voice.Producer), Has.Some.EqualTo(("osc", -1, "gain", 0.75f, false)), "A late change still arrives.");

            voice.Post(gain, 1f);
            voice.Reset();
            voice.Drain();
            Assert.That(voice.Frame, Is.Zero);
            Assert.That(Capture(voice.Producer), Is.Null, "A change from before a stop must not reach the next start.");
        }

        [Test]
        public void TheScheduleStartsAfterTheLeadOfAGraphThatPlays()
        {
            (DspLiveGraphProducer copy, DspGraph graph) = Prepare(CreateTone());
            DspLiveParameterChannel channel = new(Capacity);
            HostedSink sink = new() { GraphState = LiveGraphState.Ready };
            LiveGraphLink link = new();
            Assert.That(link.TryOpen(sink, graph, 7UL, long.MaxValue, Capacity, LeadSeconds), Is.True);
            DspParameterAddress gain = new("osc", "gain");

            Assert.That(link.NextSchedulableFrame(copy), Is.Zero);
            Assert.That(link.TrySchedule(copy, 0L, gain, 0.5f), Is.True, "Before the start, the first frame is free.");
            link.Start();
            for (int block = 0; block < 10; ++block)
            {
                sink.Voice.Render(BlockFrames);
            }

            link.Pump(copy, channel);
            long next = (10 * BlockFrames) + 480L;
            Assert.That(link.NextSchedulableFrame(copy), Is.EqualTo(next));
            sink.Voice.Render(BlockFrames);
            Assert.That(link.TrySchedule(copy, next - 1L, gain, 0.5f), Is.False, "A message could come too late for this frame.");
            Assert.That(link.TrySchedule(copy, next, gain, 0.6f), Is.True);
            Assert.That(link.TrySchedule(copy, next, new("osc", "missing"), 1f), Is.False);
            Assert.That(sink.Calls, Is.EqualTo(new[] { "add osc gain", "schedule 0 0 0.5", "start", $"schedule 0 {next} 0.6" }));
        }

        [Test]
        public void AVoiceThatWaitsForItsStartOrAChangeIsActive()
        {
            DspModuleDefinition pulse = new(
                "Pulse",
                new[] { DspModuleNodeDefinition.ForSource("env", () => new DspEnvelope()), DspModuleNodeDefinition.ForJunction("out") },
                new[] { DspModuleEdgeDefinition.ForAudio("env", "out") },
                string.Empty,
                "out"
            );
            (DspLiveGraphProducer copy, DspGraph graph) = Prepare(pulse);
            DspLiveParameterChannel channel = new(Capacity);
            HostedSink sink = new();
            LiveGraphLink link = new();
            Assert.That(link.TryOpen(sink, graph, 7UL, long.MaxValue, Capacity, LeadSeconds), Is.True);
            Assert.That(link.HasActiveSources(copy, channel), Is.False);

            link.Start();
            Assert.That(link.HasActiveSources(copy, channel), Is.True, "The asset can start its own notes.");

            sink.GraphState = LiveGraphState.Ready;
            link.Pump(copy, channel);
            Assert.That(link.HasActiveSources(copy, channel), Is.False);

            sink.IsPaused = true;
            Assert.That(channel.TryWrite(new("env", "gate"), 1f), Is.True);
            link.Pump(copy, channel);
            Assert.That(link.HasActiveSources(copy, channel), Is.True, "A hit that waits for the first click.");

            sink.IsPaused = false;
            link.Pump(copy, channel);
            Assert.That(sink.HasActiveSources, Is.True);
            Assert.That(link.HasActiveSources(copy, channel), Is.True);
        }

        [Test]
        public void OfTwoLateChangesTheOneForTheLaterFrameStays()
        {
            for (int lateBlocks = 0; lateBlocks <= 4; lateBlocks += 2)
            {
                (_, DspGraph graph) = Prepare(CreateTone());
                HostedSink sink = new();
                Assert.That(new LiveGraphLink().TryOpen(sink, graph, 7UL, long.MaxValue, Capacity, LeadSeconds), Is.True);
                WorkletVoice voice = sink.Voice;
                int gain = voice.AddParameter(new("osc", "gain"));
                int pulseWidth = voice.AddParameter(new("osc", "pulseWidth"));
                for (int block = 0; block < lateBlocks; ++block)
                {
                    voice.Render(BlockFrames);
                }

                voice.Schedule(gain, 200L, 0.9f);
                voice.Schedule(gain, 100L, 0.1f);
                voice.Schedule(pulseWidth, 100L, 0.25f);
                for (int block = 0; block < 8; ++block)
                {
                    voice.Render(BlockFrames);
                }

                Assert.That(Capture(voice.Producer), Has.Some.EqualTo(("osc", -1, "gain", 0.9f, false)), $"{lateBlocks} blocks late");
                voice.Schedule(gain, 200L, 0.7f);
                voice.Render(BlockFrames);
                Assert.That(Capture(voice.Producer), Has.Some.EqualTo(("osc", -1, "gain", 0.7f, false)), "The same frame again: the last call stays.");

                long future = voice.Frame + (4 * BlockFrames);
                voice.Schedule(gain, future, 0.3f);
                voice.Schedule(gain, voice.Frame, 0.4f);
                for (int block = 0; block < 8; ++block)
                {
                    voice.Render(BlockFrames);
                }

                voice.Schedule(gain, future - 1L, 0.6f);
                voice.Render(BlockFrames);
                Assert.That(Capture(voice.Producer), Has.Some.EqualTo(("osc", -1, "gain", 0.3f, false)), "A later frame has sounded.");
            }
        }

        [Test]
        public void LateChangesInAnyOrderLeaveTheLevelsOfAVoiceThatGotThemInTime()
        {
            const int Blocks = 9;
            int dropped = 0;
            for (int seed = 0; seed < 500; ++seed)
            {
                Random random = new(seed);
                WorkletVoice[] voices = new WorkletVoice[2];
                for (int index = 0; index < voices.Length; ++index)
                {
                    (_, DspGraph graph) = Prepare(CreateTone());
                    HostedSink sink = new();
                    Assert.That(new LiveGraphLink().TryOpen(sink, graph, 7UL, long.MaxValue, Capacity, LeadSeconds), Is.True);
                    voices[index] = sink.Voice;
                    _ = voices[index].AddParameter(new("osc", "gain"));
                    _ = voices[index].AddParameter(new("osc", "pulseWidth"));
                }

                // Frames on a coarse grid make ties and frames at the edge of a block common. A tie keeps the last call in both voices.
                int lateBlocks = random.Next(1, 6);
                (int Parameter, long Frame, float Value)[] changes = new (int, long, float)[random.Next(2, 9)];
                int changeCount = changes.Length;
                for (int index = 0; index < changeCount; ++index)
                {
                    changes[index] = (random.Next(2), random.Next(Blocks * 2) * (BlockFrames / 2), 0.1f + (0.05f * index));
                    voices[0].Schedule(changes[index].Parameter, changes[index].Frame, changes[index].Value);
                }

                for (int block = 0; block <= Blocks; ++block)
                {
                    if (block == lateBlocks)
                    {
                        foreach ((int parameter, long frame, float value) in changes)
                        {
                            voices[1].Schedule(parameter, frame, value);
                        }

                        dropped += changeCount - voices[1].Producer.Renderer.ScheduledEventCount;
                    }

                    voices[0].Render(BlockFrames);
                    voices[1].Render(BlockFrames);
                    if (lateBlocks <= block)
                    {
                        Assert.That(Capture(voices[1].Producer), Is.EqualTo(Capture(voices[0].Producer)), $"seed {seed}, block {block}, {lateBlocks} late");
                    }
                }
            }

            Assert.That(dropped, Is.GreaterThan(100), "The histories must hold changes that come after a later one.");
        }

        [Test]
        public void AStopForgetsTheStartAndTheChangesThatWait()
        {
            (DspLiveGraphProducer copy, DspGraph graph) = Prepare(CreateTone());
            DspLiveParameterChannel channel = new(Capacity);
            HostedSink sink = new();
            LiveGraphLink link = new();
            Assert.That(link.TryOpen(sink, graph, 7UL, long.MaxValue, Capacity, LeadSeconds), Is.True);
            link.Start();
            link.Rewind();
            sink.GraphState = LiveGraphState.Ready;
            link.Pump(copy, channel);
            Assert.That(sink.Calls, Is.Empty);

            link.Start();
            Assert.That(sink.Calls, Is.EqualTo(new[] { "start" }));
            link.Rewind();
            Assert.That(link.HasPlayed, Is.False);
            Assert.That(link.NextSchedulableFrame(copy), Is.Zero);
        }

        [Test]
        public void ASinkThatCannotRenderAGraphLeavesItToTheMainThread()
        {
            (_, DspGraph graph) = Prepare(CreateTone());
            LiveGraphLink link = new();
            Assert.That(link.TryOpen(new NativeLiveAudioRingSink(), graph, 7UL, long.MaxValue, Capacity, LeadSeconds), Is.False);
            Assert.That(link.TryOpen(new HostedSink { Refuses = true }, graph, 7UL, long.MaxValue, Capacity, LeadSeconds), Is.False);
            Assert.That(link.IsOpen, Is.False);
            Assert.That(link.HasFailed, Is.False);

            DspModuleDefinition custom = new(
                "Custom",
                new[] { DspModuleNodeDefinition.ForSource("own", () => new UnregisteredSource()), DspModuleNodeDefinition.ForJunction("out") },
                new[] { DspModuleEdgeDefinition.ForAudio("own", "out") },
                string.Empty,
                "out"
            );
            (_, DspGraph customGraph) = Prepare(custom);
            HostedSink sink = new();
            Assert.That(link.TryOpen(sink, customGraph, 7UL, long.MaxValue, Capacity, LeadSeconds), Is.False, "A module does not hold the code of a game.");
            Assert.That(sink.Voice, Is.Null);
        }

        [Test]
        public void AFailureShowsOnlyWhileTheLinkIsOpen()
        {
            (DspLiveGraphProducer copy, DspGraph graph) = Prepare(CreateTone());
            HostedSink sink = new() { GraphState = LiveGraphState.Ready };
            LiveGraphLink link = new();
            Assert.That(link.TryOpen(sink, graph, 7UL, long.MaxValue, Capacity, LeadSeconds), Is.True);
            link.Start();
            sink.GraphState = LiveGraphState.Failed;
            Assert.That(link.HasFailed, Is.True);
            Assert.That(link.HasPlayed, Is.True);
            Assert.That(link.HasActiveSources(copy, new DspLiveParameterChannel(Capacity)), Is.EqualTo(copy.HasActiveSources));
            link.Close();
            Assert.That(link.HasFailed, Is.False);
            Assert.That(link.HasPlayed, Is.False);
        }

        [Test]
        public void APumpWithChangesAllocatesNothing()
        {
            (DspLiveGraphProducer copy, DspGraph graph) = Prepare(CreateTone());
            DspLiveParameterChannel channel = new(Capacity);
            SilentSink sink = new();
            LiveGraphLink link = new();
            Assert.That(link.TryOpen(sink, graph, 7UL, long.MaxValue, Capacity, LeadSeconds), Is.True);
            DspParameterAddress gain = new("osc", "gain");
            DspParameterAddress gate = new("env", "gate");
            link.Start();
            int step = 0;
            Action tick = () =>
            {
                ++step;
                sink.GraphFrame += 800L;
                _ = channel.TryWrite(gain, (step & 7) * 0.1f);
                _ = channel.TryWrite(gate, step & 1);
                link.Pump(copy, channel);
            };
            for (int warmup = 0; warmup < 64; ++warmup)
            {
                tick();
            }

            AllocationCounter.AssertNoAllocations(tick, 256, "A pump that sends two changes");
            Assert.That(sink.Posts, Is.GreaterThan(600));
        }

        private sealed class UnregisteredSource : DspSource
        {
            public override string DisplayName => "Unregistered";

            public Action OnLevel { get; set; } = () => { };

            private float _level;

            public UnregisteredSource()
            {
                RegisterParameter(
                    "level",
                    () => _level,
                    value =>
                    {
                        _level = value;
                        OnLevel();
                    }
                );
            }

            public override void Process(float[] buffer, int offset, int count, int channels) { }

            protected override void PrepareCore(int sampleRate, int maxBlockSize, int channels) { }
        }

        private class SilentSink : ILiveAudioSink, IPausableLiveAudioSink, ILiveGraphSink
        {
            public bool IsOpen => true;
            public int SampleRate => LiveGraphLinkTests.SampleRate;
            public int Channels => LiveGraphLinkTests.Channels;
            public double BufferedSeconds => 0d;
            public int UnderrunCount => 0;
            public bool IsPaused { get; set; }
            public LiveGraphState GraphState { get; set; } = LiveGraphState.Ready;
            public long GraphFrame { get; set; }
            public bool HasActiveSources => true;
            public int Posts { get; private set; }

            public bool TryPush(float[] interleavedBuffer, int frameCount, out double bufferedSeconds)
            {
                bufferedSeconds = 0d;
                return false;
            }

            public bool TrySetVolume(float volume)
            {
                return true;
            }

            public bool TrySetPan(float pan)
            {
                return true;
            }

            public bool TryFlushAfter(double keepSeconds, out long keptEndFrame)
            {
                keptEndFrame = 0L;
                return false;
            }

            public void Stop() { }

            public bool TryOpenGraph(string document, ulong seed, long totalFrames, int parameterCapacity)
            {
                return true;
            }

            public int AddParameter(in DspParameterAddress address)
            {
                return 0;
            }

            public void PostParameter(int parameter, float value)
            {
                ++Posts;
            }

            public void RestoreParameter(int parameter, float value) { }

            public void ScheduleParameter(int parameter, long frame, float value) { }

            public void StartGraph() { }
        }

        /// <summary>An audio thread that gets each message at once. One message holds the changes of a pump.</summary>
        private sealed class HostedSink : ILiveAudioSink, IPausableLiveAudioSink, ILiveGraphSink
        {
            public bool IsOpen => true;
            public int SampleRate => LiveGraphLinkTests.SampleRate;
            public int Channels => LiveGraphLinkTests.Channels;
            public double BufferedSeconds => 0d;
            public int UnderrunCount => 0;
            public bool IsPaused { get; set; }
            public bool Refuses { get; set; }
            public LiveGraphState GraphState { get; set; } = LiveGraphState.Loading;
            public long GraphFrame => Voice.Frame;
            public bool HasActiveSources => Voice.HasActiveSources;
            public string Error { get; private set; } = string.Empty;
            public List<string> Calls { get; } = new();

            public WorkletVoice Voice
            {
                get
                {
                    if (_posted)
                    {
                        _posted = false;
                        _voice.Drain();
                    }

                    return _voice;
                }
            }

            private WorkletVoice _voice;
            private bool _posted;

            public bool TryPush(float[] interleavedBuffer, int frameCount, out double bufferedSeconds)
            {
                bufferedSeconds = 0d;
                return false;
            }

            public bool TrySetVolume(float volume)
            {
                return true;
            }

            public bool TrySetPan(float pan)
            {
                return true;
            }

            public bool TryFlushAfter(double keepSeconds, out long keptEndFrame)
            {
                keptEndFrame = 0L;
                return false;
            }

            public void Stop()
            {
                Voice.Reset();
            }

            public bool TryOpenGraph(string document, ulong seed, long totalFrames, int parameterCapacity)
            {
                if (Refuses)
                {
                    return false;
                }

                bool opened = WorkletVoice.TryOpen(
                    document,
                    SampleRate,
                    Channels,
                    BlockFrames,
                    seed,
                    totalFrames,
                    parameterCapacity,
                    samples => new float[samples],
                    out _voice,
                    out string error
                );
                Error = error;
                return opened;
            }

            public int AddParameter(in DspParameterAddress address)
            {
                Calls.Add($"add {address.Node} {address.KeyText}");
                return Voice.AddParameter(address);
            }

            public void PostParameter(int parameter, float value)
            {
                Calls.Add(FormattableString.Invariant($"post {parameter} {value}"));
                _voice.Post(parameter, value);
                _posted = true;
            }

            public void RestoreParameter(int parameter, float value)
            {
                Calls.Add(FormattableString.Invariant($"restore {parameter} {value}"));
                Voice.Restore(parameter, value);
            }

            public void ScheduleParameter(int parameter, long frame, float value)
            {
                Calls.Add(FormattableString.Invariant($"schedule {parameter} {frame} {value}"));
                Voice.Schedule(parameter, frame, value);
            }

            public void StartGraph()
            {
                Calls.Add("start");
            }
        }
    }
}
