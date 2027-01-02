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

        private static DspModuleDefinition CreateRack()
        {
            return new DspModuleDefinition(
                "Rack",
                new[] { DspModuleNodeDefinition.ForSource("osc", () => new DspPolyBlepOscillator { FrequencyHz = 2_000f }), DspModuleNodeDefinition.ForChain("rack", () =>
                    {
                        DspChain chain = new();
                        chain.Add(new DspFilter());
                        chain.Add(new DspFilter());
                        return chain;
                    }) },
                new[] { DspModuleEdgeDefinition.ForAudio("osc", "rack") },
                string.Empty,
                "rack"
            );
        }

        private static DspModuleDefinition CreatePulse()
        {
            return new DspModuleDefinition(
                "Pulse",
                new[] { DspModuleNodeDefinition.ForSource("env", () => new DspEnvelope()), DspModuleNodeDefinition.ForJunction("out") },
                new[] { DspModuleEdgeDefinition.ForAudio("env", "out") },
                string.Empty,
                "out"
            );
        }

        private static List<(string Path, int Effect, string Key, float Value, bool IsGate)> Capture(DspLiveGraphProducer producer)
        {
            Assert.That(producer.Renderer.TryCaptureParameterChanges(out List<(string path, int effect, string key, float value, bool isGate)> changes), Is.True);
            return changes ?? new();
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

                // Longer than each step below. After a longer one, a passed event applies again, which the other tests cover.
                Assert.That(link.TryOpen(sink, graph, 7UL, long.MaxValue, Capacity, 2d * LeadSeconds), Is.True, $"seed {seed}: {sink.Error}");
                sink.GraphState = LiveGraphState.Ready;
                List<(DspParameterAddress Address, DspParameterDescriptor Descriptor)> parameters = FindParameters(graph);
                float[] block = new float[BlockFrames * Channels];
                float peak = 0f;
                bool isPlaying = false;
                List<(string Target, long Frame)> events = new();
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
                        link.Start(copy);
                    }

                    int writes = parameters.Count == 0 ? 0 : random.Next(5) - 1;
                    for (int write = 0; write < writes; ++write)
                    {
                        (DspParameterAddress address, DspParameterDescriptor descriptor) = parameters[random.Next(parameters.Count)];
                        float value = RandomValue(random, descriptor);
                        bool schedules = random.Next(4) == 0;
                        string target = $"{address.Node} {address.Key}";
                        if (!schedules && events.Exists(item => string.Equals(item.Target, target, StringComparison.Ordinal) && sink.Voice.Frame <= item.Frame))
                        {
                            // It would wait for the event, and this voice has no lead. Other tests compare the order with a voice that has one.
                            continue;
                        }

                        if (schedules)
                        {
                            long frame = link.NextSchedulableFrame(copy) + random.Next(4_000);
                            bool scheduled = link.TrySchedule(copy, frame, address, value);
                            Assert.That(expected.TryScheduleParameter(frame, address, value), Is.EqualTo(scheduled), $"seed {seed}, step {step}");
                            events.Add((target, frame));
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
            int overlapping = 0;
            for (int seed = 0; seed < 60; ++seed)
            {
                Random random = new(seed);
                (DspLiveGraphProducer copy, DspGraph graph) = Prepare(RandomDspModules.Create(new Random(seed), 1, "m" + seed));
                DspLiveParameterChannel channel = new(Capacity);
                HostedSink sink = new() { GraphState = LiveGraphState.Ready };
                LiveGraphLink link = new();
                Assert.That(link.TryOpen(sink, graph, 7UL, long.MaxValue, Capacity, LeadSeconds), Is.True);
                link.Start(copy);
                List<(DspParameterAddress Address, DspParameterDescriptor Descriptor)> parameters = FindParameters(graph);

                // A graph cannot tell a new knob value from the same value of a wire, and no wire runs on the copy.
                _ = parameters.RemoveAll(item => HasWire(graph, item.Address));
                List<(DspParameterAddress Address, long Frame)> events = new();
                for (int step = 0; step < 60; ++step)
                {
                    (DspParameterAddress address, DspParameterDescriptor descriptor) = parameters[random.Next(parameters.Count)];
                    float value = RandomValue(random, descriptor);
                    long next = link.NextSchedulableFrame(copy);
                    if (random.Next(3) == 0)
                    {
                        long frame = next + random.Next(1_000);
                        if (link.TrySchedule(copy, frame, address, value))
                        {
                            events.Add((address, frame));
                        }
                    }
                    else if (channel.TryWrite(address, value))
                    {
                        // The copy runs one lead ahead, so it has an event from inside the lead before this change, and the sound after it.
                        long playing = sink.Voice.Frame;
                        overlapping += events.Exists(item => item.Address.Equals(address) && playing <= item.Frame && item.Frame < next) ? 1 : 0;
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
                compared += expected.Count;
                Assert.That(actual, Is.EquivalentTo(expected), $"seed {seed}");
            }

            Assert.That(compared, Is.GreaterThan(1_000));
            Assert.That(overlapping, Is.GreaterThan(20));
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

            link.Start(copy);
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
            Assert.That(sink.Calls, Is.EqualTo(new[] { "add osc gain", "bind 0", "add env gate", "bind 1", "post 0 0.75 at 0", "post 1 1 at 0", "start" }));
            Assert.That(link.HasPlayed, Is.True);

            link.Pump(copy, channel);
            Assert.That(sink.Calls.Count, Is.EqualTo(7), "Nothing changed.");
            link.Start(copy);
            Assert.That(sink.Calls.Count, Is.EqualTo(7), "It plays already.");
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

            Assert.That(sink.Calls, Is.EqualTo(new[] { "add env gate", "bind 0", "post 0 1 at 0", "post 0 0 at 0" }));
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

            voice.Post(gain, 1f, -1L);
            voice.Reset();
            voice.Drain();
            Assert.That(voice.Frame, Is.Zero);
            Assert.That(Capture(voice.Producer), Is.Empty, "A change from before a stop must not reach the next start.");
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
            link.Start(copy);
            for (int block = 0; block < 10; ++block)
            {
                sink.Voice.Render(BlockFrames);
            }

            link.Pump(copy, channel);
            long next = (10 * BlockFrames) + 481L;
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
            (DspLiveGraphProducer copy, DspGraph graph) = Prepare(CreatePulse());
            DspLiveParameterChannel channel = new(Capacity);
            HostedSink sink = new();
            LiveGraphLink link = new();
            Assert.That(link.TryOpen(sink, graph, 7UL, long.MaxValue, Capacity, LeadSeconds), Is.True);
            Assert.That(link.HasActiveSources(copy, channel), Is.False);
            Assert.That(channel.TryWrite(new("env", "gate"), 1f), Is.True);
            Assert.That(link.HasActiveSources(copy, channel), Is.False, "A stopped voice plays no hit, as on the main thread.");
            channel.ClearPending();

            link.Start(copy);
            Assert.That(link.HasActiveSources(copy, channel), Is.True, "The asset can start its own notes.");

            sink.GraphState = LiveGraphState.Ready;
            link.Pump(copy, channel);
            Assert.That(link.HasActiveSources(copy, channel), Is.True, "The first block has not played.");
            sink.Voice.Render(BlockFrames);
            Assert.That(link.HasActiveSources(copy, channel), Is.False);

            Assert.That(channel.TryWrite(new("env", "releaseSeconds"), 0.1f), Is.True);
            Assert.That(link.HasActiveSources(copy, channel), Is.False, "A level begins nothing.");
            sink.IsPaused = true;
            Assert.That(channel.TryWrite(new("env", "gate"), 1f), Is.True);
            link.Pump(copy, channel);
            Assert.That(link.HasActiveSources(copy, channel), Is.True, "A hit that waits for the first click.");
            Assert.That(channel.TryWrite(new("env", "gate"), 0f), Is.True);
            Assert.That(link.HasActiveSources(copy, channel), Is.True, "The gate opens and closes, and both wait.");
            Assert.That(channel.TryWrite(new("env", "gate"), 1f), Is.True);

            sink.IsPaused = false;
            link.Pump(copy, channel);
            Assert.That(sink.HasActiveSources, Is.True);
            Assert.That(link.HasActiveSources(copy, channel), Is.True);
        }

        // The short lead makes the two threads apply most changes in one order. The long one is the default, with many starts on their way.
        [TestCase(LeadSeconds)]
        [TestCase(LiveAudioPump.DefaultTargetLeadSeconds)]
        public void AVoiceIsActiveWhenTheMainThreadSaysSoAndEndsWithItsSound(double leadSeconds)
        {
            int active = 0;
            int idle = 0;
            long lead = (long)Math.Ceiling(leadSeconds * SampleRate) + 1L;
            for (int seed = 0; seed < 150; ++seed)
            {
                Random random = new(seed);
                DspModuleDefinition hit = new(
                    "Hit",
                    new[]
                    {
                        DspModuleNodeDefinition.ForSource("kick", () => new DspKickDrum { DecaySeconds = 0.05f }),
                        DspModuleNodeDefinition.ForSource("env", () => new DspEnvelope { ReleaseSeconds = 0.02f }),
                        DspModuleNodeDefinition.ForSource("pad", () => new DspEnvelope { ReleaseSeconds = 0.02f }),
                        DspModuleNodeDefinition.ForJunction("out"),
                    },
                    new[] { DspModuleEdgeDefinition.ForAudio("kick", "out"), DspModuleEdgeDefinition.ForAudio("env", "out"), DspModuleEdgeDefinition.ForAudio("pad", "out") },
                    string.Empty,
                    "out"
                );
                (DspLiveGraphProducer expected, _) = Prepare(hit);
                (DspLiveGraphProducer copy, DspGraph graph) = Prepare(hit);
                DspLiveParameterChannel expectedChannel = new(Capacity);
                DspLiveParameterChannel channel = new(Capacity);
                HostedSink sink = new() { GraphState = LiveGraphState.Ready };
                LiveGraphLink link = new();
                Assert.That(link.TryOpen(sink, graph, 7UL, long.MaxValue, Capacity, leadSeconds), Is.True);
                link.Start(copy);
                float[] block = new float[BlockFrames * Channels];
                long expectedEnd = 0L;
                for (int step = 0; step < 300; ++step)
                {
                    // A game can move a level in each frame. That alone keeps no voice active.
                    float level = (float)random.NextDouble();
                    Assert.That(channel.TryWrite(new("kick", "tone"), level), Is.EqualTo(expectedChannel.TryWrite(new("kick", "tone"), level)));
                    int choice = random.Next(3);
                    DspParameterAddress address = choice == 0 ? new("kick", "trigger") : new("env", "gate");
                    float value =
                        choice == 0 ? 0.25f * random.Next(3)
                        : choice == 1 && random.Next(3) == 0 ? 1f
                        : 0f;
                    int kind = random.Next(40);
                    bool starts = false;
                    if (kind < 3)
                    {
                        DspParameterAddress scheduled = choice == 0 ? address : new(random.Next(2) == 0 ? "env" : "pad", "gate");
                        float target = choice == 0 ? value : random.Next(2);
                        long frame = link.NextSchedulableFrame(copy) + random.Next(6_000);
                        Assert.That(link.TrySchedule(copy, frame, scheduled, target), Is.EqualTo(expected.TryScheduleParameter(frame, scheduled, target)));
                    }
                    else if (kind < 6 || choice != 0)
                    {
                        Assert.That(channel.TryWrite(address, value), Is.EqualTo(expectedChannel.TryWrite(address, value)));
                        starts = 0f < value;
                    }

                    // The main thread renders one lead ahead of the sound, and the first free frame with it.
                    link.Pump(copy, channel);
                    _ = expected.DrainParameters(expectedChannel);
                    while (expected.RenderedFrames < sink.Voice.Frame + lead)
                    {
                        int frames = (int)Math.Min(BlockFrames, sink.Voice.Frame + lead - expected.RenderedFrames);
                        expected.Render(block, frames, Channels, expected.RenderedFrames);
                    }

                    // This looks at the main thread once in each step, and a note can start and end between two looks.
                    expectedEnd = starts ? expected.RenderedFrames : expectedEnd;
                    bool isActive = link.HasActiveSources(copy, channel);
                    if (expected.HasActiveSources)
                    {
                        ++active;
                        expectedEnd = expected.RenderedFrames;
                        Assert.That(isActive, Is.True, $"seed {seed}, step {step}: a game would release the voice before its sound.");
                    }
                    // A step is up to 6 blocks, and a live change can apply one step earlier or later than on the main thread.
                    else if (expectedEnd + (12 * BlockFrames) < sink.Voice.Frame)
                    {
                        ++idle;
                        Assert.That(isActive, Is.False, $"seed {seed}, step {step}: the sound has ended.");
                    }

                    // In a step longer than the lead, a note can end before its start arrives, and then it has no sound.
                    for (int blocks = random.Next(1, (int)Math.Min(7L, 1L + (lead / BlockFrames))); 0 < blocks; --blocks)
                    {
                        sink.Voice.Render(BlockFrames);
                    }
                }
            }

            Assert.That(active, Is.GreaterThan(5_000));
            Assert.That(idle, Is.GreaterThan(1_000));
        }

        [Test]
        public void AScheduledStartCountsInEachPassUntilItsFramePlays()
        {
            (DspLiveGraphProducer copy, DspGraph graph) = Prepare(CreateTone());
            DspLiveParameterChannel channel = new(Capacity);
            HostedSink sink = new() { GraphState = LiveGraphState.Ready };
            LiveGraphLink link = new();
            Assert.That(link.TryOpen(sink, graph, 7UL, long.MaxValue, Capacity, LeadSeconds), Is.True);
            DspParameterAddress gate = new("env", "gate");
            Assert.That(link.TrySchedule(copy, 2_000L, gate, 1f), Is.True);
            Assert.That(link.TrySchedule(copy, 100L, gate, 1f), Is.True);
            Assert.That(link.TrySchedule(copy, 1_000L, gate, 0.4f), Is.True);
            Assert.That(link.TrySchedule(copy, 481L, gate, 1f), Is.True);
            Assert.That(link.TrySchedule(copy, 1_500L, new("osc", "gain"), 1f), Is.True);
            for (int pass = 0; pass < 2; ++pass)
            {
                sink.Calls.Clear();
                link.Start(copy);
                while (sink.Voice.Frame < 2_400L)
                {
                    sink.Voice.Render(BlockFrames);
                    link.Pump(copy, channel);
                }

                // The lead is 480 frames, so the copy is past frame 100 at the start, and past frame 481 one block later.
                Assert.That(sink.Calls, Is.EqualTo(new[] { "start", "expect 100", "expect 481", "expect 2000" }), $"pass {pass}");
                sink.Stop();
                link.Rewind();
                copy.Reset();
            }
        }

        [Test]
        public void ANewGraphForgetsTheScheduledStartsOfTheOldOne()
        {
            (DspLiveGraphProducer first, DspGraph firstGraph) = Prepare(CreateTone());
            LiveGraphLink link = new();
            Assert.That(link.TryOpen(new HostedSink { GraphState = LiveGraphState.Ready }, firstGraph, 7UL, long.MaxValue, Capacity, LeadSeconds), Is.True);
            Assert.That(link.TrySchedule(first, 100L, new("env", "gate"), 1f), Is.True);

            (DspLiveGraphProducer second, DspGraph secondGraph) = Prepare(CreateTone());
            HostedSink sink = new() { GraphState = LiveGraphState.Ready };
            Assert.That(link.TryOpen(sink, secondGraph, 7UL, long.MaxValue, Capacity, LeadSeconds), Is.True);
            link.Start(second);

            Assert.That(sink.Calls, Is.EqualTo(new[] { "start" }));
        }

        [Test]
        public void AGateThatOpensBeforeTheStartCountsAsActive()
        {
            (DspLiveGraphProducer copy, DspGraph graph) = Prepare(CreatePulse());
            DspLiveParameterChannel channel = new(Capacity);
            SilentSink sink = new() { HasActiveSources = false };
            LiveGraphLink link = new();
            Assert.That(link.TryOpen(sink, graph, 7UL, long.MaxValue, Capacity, LeadSeconds), Is.True);
            Assert.That(link.HasActiveSources(copy, channel), Is.False);

            Assert.That(channel.TryWrite(new("env", "gate"), 1f), Is.True);
            link.Pump(copy, channel);

            Assert.That(link.HasActiveSources(copy, channel), Is.True, "The platform has the change, and no answer came yet.");
        }

        [Test]
        public void AScheduledStartStaysExpectedWhenALiveOneComesFirst()
        {
            (_, DspGraph graph) = Prepare(CreatePulse());
            HostedSink sink = new();
            Assert.That(new LiveGraphLink().TryOpen(sink, graph, 7UL, long.MaxValue, Capacity, LeadSeconds), Is.True);
            WorkletVoice voice = sink.Voice;
            voice.ExpectStart(1_000L);
            voice.ExpectStart(0L);
            while (voice.Frame <= 1_000L)
            {
                Assert.That(voice.HasActiveSources, Is.True, $"frame {voice.Frame}");
                voice.Render(BlockFrames);
            }

            Assert.That(voice.HasActiveSources, Is.False);
        }

        [Test]
        public void ALateChangePlaysOnItsOwnFrameInTheNextPass()
        {
            (_, DspGraph graph) = Prepare(CreateTone());
            HostedSink sink = new();
            Assert.That(new LiveGraphLink().TryOpen(sink, graph, 7UL, long.MaxValue, Capacity, LeadSeconds), Is.True);
            WorkletVoice voice = sink.Voice;
            int gain = voice.AddParameter(new("osc", "gain"));
            for (int block = 0; block < 8; ++block)
            {
                voice.Render(BlockFrames);
            }

            voice.Schedule(gain, 3L * BlockFrames, 0.9f);
            voice.Schedule(gain, 2L * BlockFrames, 0.3f);
            voice.Render(BlockFrames);
            voice.Schedule(gain, 5L * BlockFrames, 0.7f);
            voice.Schedule(gain, 20L * BlockFrames, 0.5f);
            for (int pass = 0; pass < 2; ++pass)
            {
                voice.Reset();
                Assert.That(voice.Producer.Renderer.ScheduledEventCount, Is.EqualTo(4), "Each change plays once.");
                foreach ((int blocks, float level) in new[] { (3, 0.3f), (2, 0.9f), (4, 0.7f), (12, 0.5f) })
                {
                    for (int block = 0; block < blocks; ++block)
                    {
                        voice.Render(BlockFrames);
                    }

                    Assert.That(Capture(voice.Producer), Has.Some.EqualTo(("osc", -1, "gain", level, false)), $"pass {pass}, frame {voice.Frame}");
                }
            }
        }

        [Test]
        public void AnExpectedStartEndsWithItsBlockOrAStop()
        {
            (_, DspGraph graph) = Prepare(CreatePulse());
            HostedSink sink = new();
            Assert.That(new LiveGraphLink().TryOpen(sink, graph, 7UL, long.MaxValue, Capacity, LeadSeconds), Is.True);
            WorkletVoice voice = sink.Voice;
            voice.Render(BlockFrames);
            voice.Render(BlockFrames);

            voice.ExpectStart(100L);
            Assert.That(voice.HasActiveSources, Is.True, "A change for a frame that has passed plays with the next block.");
            voice.Render(BlockFrames);
            Assert.That(voice.HasActiveSources, Is.False);

            voice.ExpectStart(2_000L);
            Assert.That(voice.HasActiveSources, Is.True);
            voice.Reset();
            Assert.That(voice.HasActiveSources, Is.False);
        }

        [Test]
        public void AFiniteVoiceThatHasEndedExpectsNoStart()
        {
            (_, DspGraph graph) = Prepare(CreatePulse());
            HostedSink sink = new();
            Assert.That(new LiveGraphLink().TryOpen(sink, graph, 7UL, 2L * BlockFrames, Capacity, LeadSeconds), Is.True);
            WorkletVoice voice = sink.Voice;
            voice.Render(BlockFrames);
            voice.Render(BlockFrames);

            voice.ExpectStart(0L);

            Assert.That(voice.Frame, Is.EqualTo(2L * BlockFrames));
            Assert.That(voice.HasActiveSources, Is.False);
        }

        [Test]
        public void AChangeOfARackAndOneOfItsEffectApplyInTheOrderOfTheirSlots()
        {
            DspModuleDefinition rack = CreateRack();
            (DspLiveGraphProducer expected, _) = Prepare(rack);
            (DspLiveGraphProducer copy, DspGraph graph) = Prepare(rack);
            HostedSink sink = new() { GraphState = LiveGraphState.Ready };
            LiveGraphLink link = new();
            Assert.That(link.TryOpen(sink, graph, 7UL, long.MaxValue, Capacity, LeadSeconds), Is.True);
            DspLiveParameterChannel expectedChannel = new(Capacity);
            DspLiveParameterChannel channel = new(Capacity);
            link.Start(copy);
            DspParameterAddress all = new("rack", "frequencyHz");
            DspParameterAddress first = new("rack", "0.frequencyHz");
            foreach (DspLiveParameterChannel bound in new[] { expectedChannel, channel })
            {
                Assert.That(bound.TryBind(all, out _), Is.True);
                Assert.That(bound.TryBind(first, out _), Is.True);
            }

            for (int step = 0; step < 2; ++step)
            {
                foreach (DspLiveParameterChannel written in new[] { expectedChannel, channel })
                {
                    Assert.That(written.TryWrite(first, 60f), Is.True);
                    Assert.That(step == 0 || written.TryWrite(all, 8_000f), Is.True);
                }

                link.Pump(copy, channel);
                _ = expected.DrainParameters(expectedChannel);
                Assert.That(Capture(sink.Voice.Producer), Is.EqualTo(Capture(expected)), $"step {step}, on the audio thread");
                Assert.That(Capture(copy), Is.EqualTo(Capture(expected)), $"step {step}, on the copy");
                expected.Render(new float[BlockFrames * Channels], BlockFrames, Channels, expected.RenderedFrames);
                sink.Voice.Render(BlockFrames);
            }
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
                Assert.That(voice.Producer.Renderer.ScheduledEventCount, Is.EqualTo(0 < lateBlocks ? 0 : 2), "A late change takes no place in the schedule.");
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
        public void ALateChangeTouchesNothingThatIsDueWithTheNextFrameOrInAnotherNode()
        {
            DspModuleDefinition pair = new(
                "Pair",
                new[]
                {
                    DspModuleNodeDefinition.ForSource("first", () => new DspPolyBlepOscillator { Gain = 0.25f }),
                    DspModuleNodeDefinition.ForSource("second", () => new DspPolyBlepOscillator { Gain = 0.25f }),
                    DspModuleNodeDefinition.ForJunction("out"),
                },
                new[] { DspModuleEdgeDefinition.ForAudio("first", "out"), DspModuleEdgeDefinition.ForAudio("second", "out") },
                string.Empty,
                "out"
            );
            (_, DspGraph graph) = Prepare(pair);
            HostedSink sink = new();
            Assert.That(new LiveGraphLink().TryOpen(sink, graph, 7UL, long.MaxValue, Capacity, LeadSeconds), Is.True);
            WorkletVoice voice = sink.Voice;
            int first = voice.AddParameter(new("first", "gain"));
            int second = voice.AddParameter(new("second", "gain"));
            voice.Schedule(second, 100L, 0.5f);
            voice.Render(BlockFrames);
            voice.Render(BlockFrames);
            voice.Post(second, 0.8f, -1L);
            voice.Drain();

            voice.Post(first, 0.3f, 0L);
            voice.Drain();
            Assert.That(
                Capture(voice.Producer),
                Is.EquivalentTo(new[] { ("first", -1, "gain", 0.3f, false), ("second", -1, "gain", 0.8f, false) }),
                "A passed event of another node stays replaced."
            );
            voice.Schedule(voice.AddParameter(new("first", "pulseWidth")), 110L, 0.25f);
            voice.Schedule(first, 40L, 0.2f);
            Assert.That(Capture(voice.Producer), Has.Some.EqualTo(("first", -1, "gain", 0.2f, false)), "Later changes of another node and of another key do not replace it.");

            long next = voice.Producer.NextSchedulableFrame;
            voice.Schedule(first, next, 0.6f);
            voice.Schedule(first, 50L, 0.1f);
            Assert.That(Capture(voice.Producer), Has.Some.EqualTo(("first", -1, "gain", 0.2f, false)), "The change that is due with the next frame replaces the late one.");
            voice.Schedule(first, next + (4 * BlockFrames), 0.7f);
            voice.Schedule(first, 60L, 0.1f);
            voice.Render(BlockFrames);
            voice.Render(BlockFrames);
            Assert.That(
                Capture(voice.Producer),
                Is.EquivalentTo(new[] { ("first", -1, "gain", 0.6f, false), ("first", -1, "pulseWidth", 0.25f, false), ("second", -1, "gain", 0.8f, false) })
            );
        }

        [Test]
        public void ALateChangeOfARackLeavesTheLastLaterChangeOfEachEffect()
        {
            (_, DspGraph graph) = Prepare(CreateRack());
            HostedSink sink = new();
            Assert.That(new LiveGraphLink().TryOpen(sink, graph, 7UL, long.MaxValue, Capacity, LeadSeconds), Is.True);
            WorkletVoice voice = sink.Voice;
            int effect = voice.AddParameter(new("rack", "0.frequencyHz"));
            int rack = voice.AddParameter(new("rack", "frequencyHz"));
            for (int block = 0; block < 4; ++block)
            {
                voice.Render(BlockFrames);
            }

            voice.Schedule(effect, 200L, 4_000f);
            voice.Schedule(effect, 300L, 5_000f);
            voice.Schedule(rack, 100L, 8_000f);
            Assert.That(Capture(voice.Producer), Is.EquivalentTo(new[] { ("rack", 0, "frequencyHz", 5_000f, false), ("rack", 1, "frequencyHz", 8_000f, false) }));
        }

        [Test]
        public void ALateSweepOfEachEffectAndTheWholeRackKeepsEachPointAndAddsNone()
        {
            const int Points = 3_000;
            (_, DspGraph graph) = Prepare(CreateRack());
            HostedSink sink = new();
            Assert.That(new LiveGraphLink().TryOpen(sink, graph, 7UL, long.MaxValue, Capacity, LeadSeconds), Is.True);
            WorkletVoice voice = sink.Voice;
            int[] sweeps = { voice.AddParameter(new("rack", "0.frequencyHz")), voice.AddParameter(new("rack", "1.frequencyHz")), voice.AddParameter(new("rack", "frequencyHz")) };
            while (voice.Frame < 48L * Points / 2)
            {
                voice.Render(BlockFrames);
            }

            int sweepCount = sweeps.Length;
            for (int sweep = 0; sweep < sweepCount; ++sweep)
            {
                for (int point = 0; point < Points; ++point)
                {
                    voice.Schedule(sweeps[sweep], (48L * point) + 24L - (8L * sweep), 100f + point + (10_000f * (sweep % 2)));
                }
            }

            Assert.That(voice.Producer.Renderer.ScheduledEventCount, Is.LessThanOrEqualTo(sweeps.Length * Points));
            while (voice.Frame < 48L * (Points + 1))
            {
                voice.Render(BlockFrames);
            }

            Assert.That(
                Capture(voice.Producer),
                Is.SupersetOf(new[] { ("rack", 0, "frequencyHz", 100f + Points - 1, false), ("rack", 1, "frequencyHz", 10_100f + Points - 1, false) })
            );
        }

        [Test]
        public void ANoteThatEndsInALongFrameEndsOnTheAudioThreadToo()
        {
            // The open comes before or after the scheduled close, on a voice that plays or one that starts, or starts again, in the long frame.
            for (int order = 0; order < 6; ++order)
            {
                bool opensFirst = order % 2 == 0;
                bool plays = order < 2;
                bool restarts = 4 <= order;
                (DspLiveGraphProducer copy, DspGraph graph) = Prepare(CreatePulse());
                DspLiveParameterChannel channel = new(Capacity);
                HostedSink sink = new() { GraphState = LiveGraphState.Ready };
                LiveGraphLink link = new();
                Assert.That(link.TryOpen(sink, graph, 7UL, long.MaxValue, Capacity, LeadSeconds), Is.True);
                for (int step = 0; (plays || restarts) && step < 40; ++step)
                {
                    if (step == 0)
                    {
                        link.Start(copy);
                    }

                    link.Pump(copy, channel);
                    sink.Voice.Render(BlockFrames);
                }

                if (restarts)
                {
                    sink.Stop();
                    link.Rewind();
                    copy.Reset();
                }

                DspParameterAddress gate = new("env", "gate");
                long end = link.NextSchedulableFrame(copy) + (plays ? SampleRate / 4 : 100L);
                Assert.That(!opensFirst || channel.TryWrite(gate, 1f), Is.True);
                Assert.That(link.TrySchedule(copy, end, gate, 0f), Is.True);
                Assert.That(opensFirst || channel.TryWrite(gate, 1f), Is.True);
                if (!plays)
                {
                    link.Pump(copy, channel);
                    link.Start(copy);
                }

                for (int frame = 0; frame < SampleRate / 2; frame += BlockFrames)
                {
                    sink.Voice.Render(BlockFrames);
                }

                for (int step = 0; step < 10; ++step)
                {
                    link.Pump(copy, channel);
                    for (int frame = 0; frame < SampleRate / 5; frame += BlockFrames)
                    {
                        sink.Voice.Render(BlockFrames);
                    }
                }

                Assert.That(link.HasActiveSources(copy, channel), Is.False, $"order {order}");
                Assert.That(Capture(sink.Voice.Producer), Has.None.EqualTo(("env", -1, "gate", 1f, true)), $"order {order}");

                // A note after the end of the last one plays, and only a passed event from after the change may end it.
                Assert.That(channel.TryWrite(gate, 1f), Is.True);
                link.Pump(copy, channel);
                sink.Voice.Render(BlockFrames);
                Assert.That(Capture(sink.Voice.Producer), Has.Some.EqualTo(("env", -1, "gate", 1f, true)), $"order {order}");
            }
        }

        [Test]
        public void ACloseOnTheFrameOfTheLiveOpenEndsTheNoteAfterALongFrame()
        {
            (DspLiveGraphProducer copy, DspGraph graph) = Prepare(CreatePulse());
            DspLiveParameterChannel channel = new(Capacity);
            HostedSink sink = new() { GraphState = LiveGraphState.Ready };
            LiveGraphLink link = new();
            Assert.That(link.TryOpen(sink, graph, 7UL, long.MaxValue, Capacity, LeadSeconds), Is.True);
            link.Pump(copy, channel);
            link.Start(copy);
            DspParameterAddress gate = new("env", "gate");
            Assert.That(link.TrySchedule(copy, copy.NextSchedulableFrame, gate, 0f), Is.True);
            Assert.That(channel.TryWrite(gate, 1f), Is.True);
            for (int block = 0; block < 100; ++block)
            {
                sink.Voice.Render(BlockFrames);
            }

            link.Pump(copy, channel);
            sink.Voice.Render(BlockFrames);
            Assert.That(Capture(sink.Voice.Producer), Has.Some.EqualTo(("env", -1, "gate", 0f, true)));
            Assert.That(Capture(copy), Has.Some.EqualTo(("env", -1, "gate", 0f, true)));
        }

        [Test]
        public void ANoteRightAfterAScheduledCloseStaysOpen()
        {
            (DspLiveGraphProducer copy, DspGraph graph) = Prepare(CreatePulse());
            DspLiveParameterChannel channel = new(Capacity);
            HostedSink sink = new() { GraphState = LiveGraphState.Ready };
            LiveGraphLink link = new();
            Assert.That(link.TryOpen(sink, graph, 7UL, long.MaxValue, Capacity, LeadSeconds), Is.True);
            link.Start(copy);
            DspParameterAddress gate = new("env", "gate");
            for (int note = 0; note < 20; ++note)
            {
                long end = link.NextSchedulableFrame(copy) + (note * 10L);
                Assert.That(link.TrySchedule(copy, end, gate, 0f), Is.True);
                while (sink.Voice.Producer.NextSchedulableFrame <= end)
                {
                    link.Pump(copy, channel);
                    sink.Voice.Render(BlockFrames);
                }

                Assert.That(channel.TryWrite(gate, 1f), Is.True);
                link.Pump(copy, channel);
                sink.Voice.Render(BlockFrames);
                Assert.That(Capture(sink.Voice.Producer), Has.Some.EqualTo(("env", -1, "gate", 1f, true)), $"note {note}");
            }
        }

        [Test]
        public void AHitThatPassedInALongFrameSoundsOnce()
        {
            DspModuleDefinition drum = new(
                "Drum",
                new[] { DspModuleNodeDefinition.ForSource("kick", () => new DspKickDrum()), DspModuleNodeDefinition.ForJunction("out") },
                new[] { DspModuleEdgeDefinition.ForAudio("kick", "out") },
                string.Empty,
                "out"
            );
            (DspLiveGraphProducer copy, DspGraph graph) = Prepare(drum);
            DspLiveParameterChannel channel = new(Capacity);
            HostedSink sink = new() { GraphState = LiveGraphState.Ready };
            LiveGraphLink link = new();
            Assert.That(link.TryOpen(sink, graph, 7UL, long.MaxValue, Capacity, LeadSeconds), Is.True);
            link.Start(copy);
            link.Pump(copy, channel);
            DspParameterAddress trigger = new("kick", "trigger");
            Assert.That(link.TrySchedule(copy, link.NextSchedulableFrame(copy), trigger, 1f), Is.True);
            Assert.That(channel.TryWrite(trigger, 1f), Is.True);
            for (int block = 0; block < 100; ++block)
            {
                sink.Voice.Render(BlockFrames);
            }

            link.Pump(copy, channel);
            Assert.That(sink.Calls, Has.Some.EqualTo("post 0 1"), "Without a frame, no passed hit applies again.");
        }

        [Test]
        public void ALongFrameLeavesTheLevelsOfAVoiceOnTheMainThread()
        {
            int passed = 0;
            int waited = 0;
            DspParameterAddress[] parameters = { new("osc", "gain"), new("rack", "frequencyHz"), new("rack", "0.frequencyHz"), new("rack", "1.frequencyHz") };
            for (int seed = 0; seed < 600; ++seed)
            {
                Random random = new(seed);
                (DspLiveGraphProducer expected, _) = Prepare(CreateRack());
                (DspLiveGraphProducer copy, DspGraph graph) = Prepare(CreateRack());
                DspLiveParameterChannel expectedChannel = new(Capacity);
                DspLiveParameterChannel channel = new(Capacity);
                HostedSink sink = new() { GraphState = LiveGraphState.Ready };
                LiveGraphLink link = new();
                Assert.That(link.TryOpen(sink, graph, 7UL, long.MaxValue, Capacity, seed % 2 == 0 ? LeadSeconds : 10d * LeadSeconds), Is.True);
                List<(string Node, long Frame)> events = new();
                int start = random.Next(5);
                for (int step = 0; step < 25; ++step)
                {
                    bool plays = start < step;
                    long order = copy.NextSchedulableFrame;
                    int blocks = random.Next(3) == 0 ? random.Next(100) : 6;
                    blocks = plays ? blocks : 0;
                    int early = random.Next(blocks + 1);
                    for (int index = 0; index < early; ++index)
                    {
                        sink.Voice.Render(BlockFrames);
                    }

                    for (int change = random.Next(4); 0 < change; --change)
                    {
                        int parameter = random.Next(parameters.Length);
                        string node = parameters[parameter].Node.ToString();
                        float value = (float)random.NextDouble() * (0 < parameter ? 10_000f : 1f);
                        long next = link.NextSchedulableFrame(copy);
                        if (random.Next(2) == 0)
                        {
                            long frame = next + random.Next(6_000);
                            Assert.That(link.TrySchedule(copy, frame, parameters[parameter], value), Is.True);
                            Assert.That(expected.TryScheduleParameter(frame, parameters[parameter], value), Is.True);
                            events.Add((node, frame));
                        }
                        else
                        {
                            waited +=
                                plays && events.Exists(item => string.Equals(item.Node, node, StringComparison.Ordinal) && sink.Voice.Frame <= item.Frame && item.Frame < next)
                                    ? 1
                                    : 0;
                            Assert.That(channel.TryWrite(parameters[parameter], value), Is.True);
                            Assert.That(expectedChannel.TryWrite(parameters[parameter], value), Is.True);
                        }
                    }

                    for (int index = early; index < blocks; ++index)
                    {
                        sink.Voice.Render(BlockFrames);
                    }

                    passed += plays && events.Exists(item => order <= item.Frame && item.Frame < sink.Voice.Frame) ? 1 : 0;
                    link.Pump(copy, channel);
                    _ = expected.DrainParameters(expectedChannel);
                    if (step == start)
                    {
                        // A voice updates once before its start, and a change after the start comes after the first lead.
                        link.Start(copy);
                    }

                    expected.Renderer.FollowTo(copy.NextSchedulableFrame);
                    Assert.That(Capture(copy), Is.EquivalentTo(Capture(expected)), $"seed {seed}, step {step}, the copy");
                }

                while (sink.Voice.Frame < copy.NextSchedulableFrame)
                {
                    sink.Voice.Render(BlockFrames);
                }

                link.Pump(copy, channel);
                while (sink.Voice.Frame < copy.NextSchedulableFrame + 6_000L)
                {
                    sink.Voice.Render(BlockFrames);
                }

                expected.Renderer.FollowTo(sink.Voice.Frame);
                Assert.That(Capture(sink.Voice.Producer), Is.EquivalentTo(Capture(expected)), $"seed {seed}");
            }

            Assert.That(passed, Is.GreaterThan(1_000));
            Assert.That(waited, Is.GreaterThan(1_000));
        }

        [Test]
        public void ANoteThatWaitsKeepsItsLength()
        {
            (_, DspGraph graph) = Prepare(CreatePulse());
            HostedSink sink = new();
            Assert.That(new LiveGraphLink().TryOpen(sink, graph, 7UL, long.MaxValue, Capacity, LeadSeconds), Is.True);
            WorkletVoice voice = sink.Voice;
            int gate = voice.AddParameter(new("env", "gate"));

            // The close comes while the open waits for its frame, after it has waited, and on a voice that plays again.
            foreach (int closeBlock in new[] { 2, 6, 2 })
            {
                voice.Reset();
                if (voice.Producer.Renderer.ScheduledEventCount == 0)
                {
                    voice.Schedule(gate, 100L, 0f);
                }

                voice.Post(gate, 1f, 600L);
                voice.Drain();
                int open = 0;
                for (int block = 0; block < 12; ++block)
                {
                    if (block == closeBlock)
                    {
                        voice.Post(gate, 0f, 1_200L);
                        voice.Drain();
                    }

                    voice.Render(BlockFrames);
                    open += Capture(voice.Producer).Contains(("env", -1, "gate", 1f, true)) ? 1 : 0;
                }

                Assert.That(open * BlockFrames, Is.InRange(600 - BlockFrames, 600 + BlockFrames), $"closed in block {closeBlock}");
            }

            // Nothing is before the next note, so it starts and ends at once.
            voice.Post(gate, 1f, 2_000L);
            voice.Drain();
            Assert.That(Capture(voice.Producer), Has.Some.EqualTo(("env", -1, "gate", 1f, true)));
            voice.Render(BlockFrames);
            voice.Post(gate, 0f, 2_400L);
            voice.Drain();
            Assert.That(Capture(voice.Producer), Has.Some.EqualTo(("env", -1, "gate", 0f, true)));
        }

        [Test]
        public void ALiveNoteHasTheLevelOfItsUpdateWhileAScheduledLevelIsToCome()
        {
            DspModuleDefinition bell = new(
                "Bell",
                new[] { DspModuleNodeDefinition.ForSource("bell", () => new DspFmBell { BaseFrequencyHz = 220f }), DspModuleNodeDefinition.ForJunction("out") },
                new[] { DspModuleEdgeDefinition.ForAudio("bell", "out") },
                string.Empty,
                "out"
            );
            (_, DspGraph graph) = Prepare(bell);
            HostedSink sink = new();
            Assert.That(new LiveGraphLink().TryOpen(sink, graph, 7UL, long.MaxValue, Capacity, LeadSeconds), Is.True);
            WorkletVoice voice = sink.Voice;
            int pitch = voice.AddParameter(new("bell", "baseFrequencyHz"));
            int trigger = voice.AddParameter(new("bell", "trigger"));
            voice.Schedule(pitch, 2_000L, 440f);
            voice.Post(pitch, 700f, 2_500L);
            voice.Drain();
            voice.Post(pitch, 880f, 3_500L);
            voice.Post(trigger, 1f, -1L);
            voice.Drain();
            Assert.That(voice.Producer.HasActiveSources, Is.True);
            List<float> pitches = new();
            float last = 0f;
            while (voice.Producer.NextSchedulableFrame < 4_500L)
            {
                float now = Capture(voice.Producer).Find(change => string.Equals(change.Key, "baseFrequencyHz", StringComparison.Ordinal)).Value;
                if (!last.Equals(now))
                {
                    pitches.Add(now);
                    last = now;
                }

                voice.Render(BlockFrames);
            }

            Assert.That(pitches, Is.EqualTo(new[] { 880f, 440f, 880f }), "The older live value does not come back.");
        }

        [Test]
        public void ALiveGateKeepsItsPlaceAmongTheScheduledOnes()
        {
            (_, DspGraph graph) = Prepare(CreatePulse());
            HostedSink sink = new();
            Assert.That(new LiveGraphLink().TryOpen(sink, graph, 7UL, long.MaxValue, Capacity, LeadSeconds), Is.True);
            WorkletVoice voice = sink.Voice;
            int gate = voice.AddParameter(new("env", "gate"));
            void RenderPast(long frame)
            {
                while (voice.Producer.NextSchedulableFrame <= frame)
                {
                    voice.Render(BlockFrames);
                }
            }

            // A scheduled change on the frame of the live one comes after it, so nothing is before the live one.
            voice.Schedule(gate, 600L, 0f);
            voice.Post(gate, 1f, 600L);
            voice.Drain();
            Assert.That(voice.Producer.HasActiveSources, Is.True);
            RenderPast(SampleRate * 2L);
            Assert.That(voice.Producer.HasActiveSources, Is.False, "The scheduled close ends the note.");

            // The open waits for the first close. The second one can play in the same block as the open, and comes after it.
            long next = 0L;
            for (int offset = 0; offset < BlockFrames; offset += 5)
            {
                next = voice.Producer.NextSchedulableFrame;
                voice.Schedule(gate, next + 400L, 0f);
                voice.Schedule(gate, next + 601L + offset, 0f);
                voice.Post(gate, 1f, next + 600L + offset);
                voice.Drain();
                Assert.That(voice.Producer.HasActiveSources, Is.False);
                RenderPast(next + SampleRate);
                Assert.That(voice.Producer.HasActiveSources, Is.False, $"The second close ends the note, offset {offset}.");
            }

            // A stop forgets the change that waits, and that the last open waited.
            next = voice.Producer.NextSchedulableFrame;
            voice.Schedule(gate, next + 400L, 0f);
            voice.Post(gate, 1f, next + 600L);
            voice.Drain();
            voice.Reset();
            while (voice.Producer.NextSchedulableFrame <= next + 1_200L)
            {
                Assert.That(voice.Producer.HasActiveSources, Is.False, $"frame {voice.Frame}");
                voice.Render(BlockFrames);
            }

            next = voice.Producer.NextSchedulableFrame;
            Assert.That(voice.Producer.TryApplyParameter(new("env", "gate"), 1f), Is.True);
            Assert.That(voice.Producer.HasActiveSources, Is.True);
            voice.Post(gate, 0f, next + SampleRate);
            voice.Drain();
            RenderPast(next + (SampleRate / 2));
            Assert.That(voice.Producer.HasActiveSources, Is.False, "This close does not wait.");
        }

        [Test]
        public void ATapInOneUpdateWaitsForTheScheduledChangeBeforeIt()
        {
            (DspLiveGraphProducer copy, DspGraph graph) = Prepare(CreatePulse());
            DspLiveParameterChannel channel = new(Capacity);
            HostedSink sink = new() { GraphState = LiveGraphState.Ready };
            LiveGraphLink link = new();
            Assert.That(link.TryOpen(sink, graph, 7UL, long.MaxValue, Capacity, LeadSeconds), Is.True);
            link.Start(copy);
            DspParameterAddress gate = new("env", "gate");
            long close = link.NextSchedulableFrame(copy);
            Assert.That(link.TrySchedule(copy, close, gate, 0f), Is.True);
            link.Pump(copy, channel);
            Assert.That(channel.TryWrite(gate, 1f), Is.True);
            Assert.That(channel.TryWrite(gate, 0f), Is.True);
            link.Pump(copy, channel);
            while (sink.Voice.Producer.NextSchedulableFrame <= close)
            {
                Assert.That(sink.Voice.Producer.HasActiveSources, Is.False, $"frame {sink.Voice.Frame}");
                sink.Voice.Render(BlockFrames);
            }

            Assert.That(link.HasActiveSources(copy, channel), Is.True, "The tap is still to come.");
        }

        [Test]
        public void ATapEndsItsNoteWhenTheClockOfTheBrowserStandsStill([Values(1, 2, 3)] int held, [Values(128, 512, 1_024, 2_048)] int clockStep)
        {
            for (int start = 0; start < 32; ++start)
            {
                (DspLiveGraphProducer copy, DspGraph graph) = Prepare(CreatePulse());
                DspLiveParameterChannel channel = new(Capacity);
                HostedSink sink = new() { GraphState = LiveGraphState.Ready, Clock = 0L };
                LiveGraphLink link = new();
                Assert.That(link.TryOpen(sink, graph, 7UL, long.MaxValue, Capacity, LeadSeconds), Is.True);
                link.Start(copy);
                DspParameterAddress gate = new("env", "gate");
                for (int update = 0; update < 200; ++update)
                {
                    if (update == start)
                    {
                        Assert.That(link.TrySchedule(copy, link.NextSchedulableFrame(copy), gate, 1f), Is.True);
                    }
                    else if (update == start + held)
                    {
                        Assert.That(channel.TryWrite(gate, 0f), Is.True);
                    }

                    link.Pump(copy, channel);
                    sink.Voice.Render(BlockFrames);
                    sink.Voice.Render(BlockFrames);
                    sink.Clock = sink.Voice.Frame / clockStep * clockStep;
                }

                Assert.That(Capture(sink.Voice.Producer), Has.Some.EqualTo(("env", -1, "gate", 0f, true)), $"opened in update {start}");
                Assert.That(Capture(copy), Has.Some.EqualTo(("env", -1, "gate", 0f, true)), $"opened in update {start}");
            }
        }

        // A script opens a gate for the first free frame and closes it live in a later update, all while the graph loads or the output waits.
        [Test]
        public void ATapEndsItsNoteWhileTheVoiceCannotPlay(
            [Values("load", "pause", "pause in a frame")] string wait,
            [Values(0, 1, 2, 5)] int updatesAfterTheClose,
            [Values(1, 2, 3)] int held,
            [Values] bool opensAgain
        )
        {
            bool loads = string.Equals(wait, "load", StringComparison.Ordinal);
            (DspLiveGraphProducer copy, DspGraph graph) = Prepare(CreatePulse());
            DspLiveParameterChannel channel = new(Capacity);
            HostedSink sink = new() { GraphState = loads ? LiveGraphState.Loading : LiveGraphState.Ready };
            LiveGraphLink link = new();
            Assert.That(link.TryOpen(sink, graph, 7UL, long.MaxValue, Capacity, LeadSeconds), Is.True);
            link.Start(copy);
            DspParameterAddress gate = new("env", "gate");
            if (!loads)
            {
                link.Pump(copy, channel);
                sink.Voice.Render(BlockFrames);
                link.Pump(copy, channel);
                if (string.Equals(wait, "pause in a frame", StringComparison.Ordinal))
                {
                    sink.Voice.Render(BlockFrames);
                }

                sink.IsPaused = true;
            }

            long opened = link.NextSchedulableFrame(copy);
            Assert.That(link.TrySchedule(copy, opened, gate, 1f), Is.True);
            Assert.That(link.NextSchedulableFrame(copy), Is.EqualTo(opened), "The frame stays good for the whole update.");
            for (int update = 0; update < held; ++update)
            {
                link.Pump(copy, channel);
            }

            Assert.That(channel.TryWrite(gate, 0f), Is.True);
            if (opensAgain)
            {
                link.Pump(copy, channel);
                Assert.That(link.TrySchedule(copy, opened, gate, 1f), Is.False, "An earlier update used this frame.");
                Assert.That(link.TrySchedule(copy, link.NextSchedulableFrame(copy), gate, 1f), Is.True);
            }

            for (int update = 0; update < updatesAfterTheClose; ++update)
            {
                link.Pump(copy, channel);
            }

            sink.GraphState = LiveGraphState.Ready;
            sink.IsPaused = false;
            for (int update = 0; update < 200; ++update)
            {
                link.Pump(copy, channel);
                sink.Voice.Render(BlockFrames);
                sink.Voice.Render(BlockFrames);
            }

            Assert.That(link.HasActiveSources(copy, channel), Is.EqualTo(opensAgain));
            Assert.That(Capture(sink.Voice.Producer), Has.Some.EqualTo(("env", -1, "gate", opensAgain ? 1f : 0f, true)));
            Assert.That(Capture(copy), Is.EqualTo(Capture(sink.Voice.Producer)));
        }

        [Test]
        public void ATapEndsItsNoteWhenTheVoiceRestartsWhileItsGraphLoads([Values(0, 1, 2)] int updatesBeforeTheRestart, [Values(0, 1, 2)] int updatesAfterTheRestart)
        {
            (DspLiveGraphProducer copy, DspGraph graph) = Prepare(CreatePulse());
            DspLiveParameterChannel channel = new(Capacity);
            HostedSink sink = new();
            LiveGraphLink link = new();
            Assert.That(link.TryOpen(sink, graph, 7UL, long.MaxValue, Capacity, LeadSeconds), Is.True);
            link.Start(copy);
            DspParameterAddress gate = new("env", "gate");
            DspParameterAddress attack = new("env", "attackSeconds");
            for (int update = 0; update < 3; ++update)
            {
                Assert.That(link.TrySchedule(copy, link.NextSchedulableFrame(copy), attack, 0.02f), Is.True);
                link.Pump(copy, channel);
            }

            Assert.That(link.TrySchedule(copy, link.NextSchedulableFrame(copy), gate, 1f), Is.True);
            for (int update = 0; update < updatesBeforeTheRestart; ++update)
            {
                link.Pump(copy, channel);
            }

            sink.Stop();
            link.Rewind();
            copy.Reset();
            link.Start(copy);

            // The schedule before the restart stays, so the gate still opens some frames after this change.
            Assert.That(link.TrySchedule(copy, link.NextSchedulableFrame(copy), attack, 0.03f), Is.True);
            link.Pump(copy, channel);
            Assert.That(channel.TryWrite(gate, 0f), Is.True);
            for (int update = 0; update < updatesAfterTheRestart; ++update)
            {
                link.Pump(copy, channel);
            }

            sink.GraphState = LiveGraphState.Ready;
            for (int update = 0; update < 200; ++update)
            {
                link.Pump(copy, channel);
                sink.Voice.Render(BlockFrames);
                sink.Voice.Render(BlockFrames);
            }

            Assert.That(link.HasActiveSources(copy, channel), Is.False);

            // A new graph has no schedule, so its first free frame is 0 again.
            sink.GraphState = LiveGraphState.Loading;
            link.Rewind();
            copy.Reset();
            link.Start(copy);
            Assert.That(link.TrySchedule(copy, link.NextSchedulableFrame(copy), gate, 1f), Is.True);
            link.Close();
            (copy, graph) = Prepare(CreatePulse());
            Assert.That(link.TryOpen(sink, graph, 7UL, long.MaxValue, Capacity, LeadSeconds), Is.True);
            link.Start(copy);
            link.Pump(copy, channel);
            Assert.That(link.NextSchedulableFrame(copy), Is.Zero);
        }

        [Test]
        public void AGraphThatLoadsGetsOnlyTheChangesThatNeedAnOrder()
        {
            (DspLiveGraphProducer copy, DspGraph graph) = Prepare(CreatePulse());
            DspLiveParameterChannel channel = new(Capacity);
            HostedSink sink = new();
            LiveGraphLink link = new();
            Assert.That(link.TryOpen(sink, graph, 7UL, long.MaxValue, Capacity, LeadSeconds), Is.True);
            link.Start(copy);
            DspParameterAddress gate = new("env", "gate");

            // Each update uses one frame, so the last note starts some blocks after the first frame.
            const int Updates = 4 * BlockFrames;
            for (int update = 0; update < Updates; ++update)
            {
                Assert.That(link.TrySchedule(copy, link.NextSchedulableFrame(copy), gate, 0f), Is.True);
                link.Pump(copy, channel);
            }

            Assert.That(link.TrySchedule(copy, link.NextSchedulableFrame(copy), gate, 1f), Is.True);
            link.Pump(copy, channel);
            int sent = sink.Calls.Count;
            for (int update = 0; update < 100; ++update)
            {
                Assert.That(channel.TryWrite(new("env", "attackSeconds"), 0.01f + (update * 0.001f)), Is.True);
                link.Pump(copy, channel);
            }

            Assert.That(sink.Calls.Count, Is.EqualTo(sent), "The next value replaces the one that waits.");
            sink.GraphState = LiveGraphState.Ready;
            for (int block = 0; block < 8; ++block)
            {
                link.Pump(copy, channel);
                Assert.That(link.HasActiveSources(copy, channel), Is.True, $"block {block}");
                sink.Voice.Render(BlockFrames);
            }

            Assert.That(sink.Voice.Producer.HasActiveSources, Is.True);
        }

        [Test]
        public void ANoteOfAGraphThatNeverLoadsSoundsOnTheMainThread()
        {
            (DspLiveGraphProducer copy, DspGraph graph) = Prepare(CreatePulse());
            DspLiveParameterChannel channel = new(Capacity);
            LiveGraphLink link = new();
            Assert.That(link.TryOpen(new HostedSink(), graph, 7UL, long.MaxValue, Capacity, LeadSeconds), Is.True);
            link.Start(copy);
            Assert.That(link.TrySchedule(copy, link.NextSchedulableFrame(copy), new("env", "gate"), 1f), Is.True);
            for (int update = 0; update < 10; ++update)
            {
                link.Pump(copy, channel);
            }

            link.Close();
            float[] block = new float[BlockFrames * Channels];
            copy.Render(block, BlockFrames, Channels, 0L);
            copy.Render(block, BlockFrames, Channels, BlockFrames);
            Assert.That(block[block.Length - 1], Is.GreaterThan(0f));
        }

        [Test]
        public void TheCopyWaitsWithAClockThatStandsStill()
        {
            (DspLiveGraphProducer copy, DspGraph graph) = Prepare(CreatePulse());
            DspLiveParameterChannel channel = new(Capacity);
            HostedSink sink = new() { GraphState = LiveGraphState.Ready, Clock = 0L };
            LiveGraphLink link = new();
            Assert.That(link.TryOpen(sink, graph, 7UL, long.MaxValue, Capacity, LeadSeconds), Is.True);
            link.Start(copy);
            long first = link.NextSchedulableFrame(copy);
            Assert.That(link.TrySchedule(copy, first, new("env", "gate"), 1f), Is.True);

            // The voice has started, and its output plays nothing for many updates.
            for (int update = 0; update < 1_000; ++update)
            {
                link.Pump(copy, channel);
            }

            Assert.That(link.NextSchedulableFrame(copy), Is.EqualTo(first + 1L));

            // A restart begins at the first frame again, also after a late schedule.
            sink.Clock = 500_000L;
            link.Pump(copy, channel);
            Assert.That(link.TrySchedule(copy, link.NextSchedulableFrame(copy), new("env", "gate"), 0f), Is.True);
            sink.Stop();
            sink.Clock = 0L;
            link.Rewind();
            copy.Reset();
            link.Start(copy);
            link.Pump(copy, channel);
            Assert.That(link.NextSchedulableFrame(copy), Is.EqualTo(first));
        }

        [Test]
        public void ATapShorterThanTheLeadEndsItsNote()
        {
            for (int held = 1; held < 8; ++held)
            {
                (DspLiveGraphProducer copy, DspGraph graph) = Prepare(CreatePulse());
                DspLiveParameterChannel channel = new(Capacity);
                HostedSink sink = new() { GraphState = LiveGraphState.Ready };
                LiveGraphLink link = new();
                Assert.That(link.TryOpen(sink, graph, 7UL, long.MaxValue, Capacity, 10d * LeadSeconds), Is.True);
                link.Pump(copy, channel);
                link.Start(copy);
                DspParameterAddress gate = new("env", "gate");
                float peak = 0f;
                for (int pump = 0; pump < 100; ++pump)
                {
                    Assert.That(pump != 10 || link.TrySchedule(copy, link.NextSchedulableFrame(copy), gate, 1f), Is.True);
                    Assert.That(pump != 10 + held || channel.TryWrite(gate, 0f), Is.True);
                    link.Pump(copy, channel);
                    for (int block = 0; block < 6; ++block)
                    {
                        sink.Voice.Render(BlockFrames);
                        peak = Math.Max(peak, sink.Voice.Block[0]);
                    }
                }

                Assert.That(link.HasActiveSources(copy, channel), Is.False, $"held for {held} frames");
                Assert.That(peak, Is.GreaterThan(0.1f), $"held for {held} frames");
            }
        }

        [TestCase(0)]
        [TestCase(6)]
        public void ALiveCloseAfterTheStartEndsANoteOfTheFirstLead(int blocksBeforeTheClose)
        {
            (DspLiveGraphProducer copy, DspGraph graph) = Prepare(CreatePulse());
            DspLiveParameterChannel channel = new(Capacity);
            HostedSink sink = new() { GraphState = LiveGraphState.Ready };
            LiveGraphLink link = new();
            Assert.That(link.TryOpen(sink, graph, 7UL, long.MaxValue, Capacity, LeadSeconds), Is.True);
            DspParameterAddress gate = new("env", "gate");
            Assert.That(link.TrySchedule(copy, 0L, gate, 1f), Is.True);
            link.Pump(copy, channel);
            link.Start(copy);
            for (int block = 0; block < blocksBeforeTheClose; ++block)
            {
                sink.Voice.Render(BlockFrames);
            }

            Assert.That(channel.TryWrite(gate, 0f), Is.True);
            for (int pump = 0; pump < 100; ++pump)
            {
                link.Pump(copy, channel);
                for (int block = 0; block < 6; ++block)
                {
                    sink.Voice.Render(BlockFrames);
                }
            }

            Assert.That(link.HasActiveSources(copy, channel), Is.False);
            Assert.That(Capture(sink.Voice.Producer), Has.Some.EqualTo(("env", -1, "gate", 0f, true)));
        }

        [Test]
        public void ALiveLevelSoundsAtOnceAndAgainAfterAScheduledOneBeforeIt()
        {
            (DspLiveGraphProducer copy, DspGraph graph) = Prepare(CreateTone());
            DspLiveParameterChannel channel = new(Capacity);
            HostedSink sink = new() { GraphState = LiveGraphState.Ready };
            LiveGraphLink link = new();
            Assert.That(link.TryOpen(sink, graph, 7UL, long.MaxValue, Capacity, LeadSeconds), Is.True);
            link.Start(copy);
            long frame = 8L * BlockFrames;
            Assert.That(link.TrySchedule(copy, frame, new("osc", "gain"), 0.9f), Is.True);
            while (sink.Voice.Frame < frame)
            {
                link.Pump(copy, channel);
                sink.Voice.Render(BlockFrames);
            }

            // The copy is one lead ahead, so it has passed the event.
            Assert.That(channel.TryWrite(new("osc", "gain"), 0.4f), Is.True);
            Assert.That(channel.TryWrite(new("osc", "pulseWidth"), 0.3f), Is.True);
            link.Pump(copy, channel);
            Assert.That(Capture(copy), Has.Some.EqualTo(("osc", -1, "gain", 0.4f, false)));
            Assert.That(Capture(sink.Voice.Producer), Is.EquivalentTo(new[] { ("osc", -1, "gain", 0.4f, false), ("osc", -1, "pulseWidth", 0.3f, false) }));
            sink.Voice.Render(BlockFrames);
            Assert.That(Capture(sink.Voice.Producer), Has.Some.EqualTo(("osc", -1, "gain", 0.9f, false)));

            // The next change is after the event too, and nothing is before it any more.
            Assert.That(channel.TryWrite(new("osc", "gain"), 0.5f), Is.True);
            link.Pump(copy, channel);
            Assert.That(Capture(sink.Voice.Producer), Has.Some.EqualTo(("osc", -1, "gain", 0.5f, false)), "It applies at once.");
            for (int block = 0; block < 8; ++block)
            {
                sink.Voice.Render(BlockFrames);
            }

            Assert.That(Capture(sink.Voice.Producer), Has.Some.EqualTo(("osc", -1, "gain", 0.5f, false)), "The older change does not come after it.");
            Assert.That(Capture(copy), Has.Some.EqualTo(("osc", -1, "gain", 0.5f, false)));
        }

        [Test]
        public void LateChangesInAnyOrderLeaveTheLevelsOfAVoiceThatGotThemInTime()
        {
            const int Blocks = 9;
            int reordered = 0;
            DspParameterAddress[] parameters = { new("osc", "gain"), new("rack", "frequencyHz"), new("rack", "0.frequencyHz"), new("rack", "1.frequencyHz") };
            for (int seed = 0; seed < 500; ++seed)
            {
                Random random = new(seed);
                WorkletVoice[] voices = new WorkletVoice[2];
                for (int index = 0; index < voices.Length; ++index)
                {
                    (_, DspGraph graph) = Prepare(CreateRack());
                    HostedSink sink = new();
                    Assert.That(new LiveGraphLink().TryOpen(sink, graph, 7UL, long.MaxValue, Capacity, LeadSeconds), Is.True);
                    voices[index] = sink.Voice;
                    foreach (DspParameterAddress parameter in parameters)
                    {
                        _ = voices[index].AddParameter(parameter);
                    }
                }

                // Frames on a coarse grid make ties and frames at the edge of a block common. A tie keeps the last call in both voices.
                int lateBlocks = random.Next(1, 6);
                (int Parameter, long Frame, float Value)[] changes = new (int, long, float)[random.Next(2, 9)];
                int changeCount = changes.Length;
                for (int index = 0; index < changeCount; ++index)
                {
                    int changedParameter = random.Next(parameters.Length);
                    float level = (0.1f + (0.05f * index)) * (0 < changedParameter ? 10_000f : 1f);
                    changes[index] = (changedParameter, random.Next(Blocks * 2) * (BlockFrames / 2), level);
                    reordered += 0 < index && changes[index].Frame < changes[index - 1].Frame ? 1 : 0;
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
                    }

                    voices[0].Render(BlockFrames);
                    voices[1].Render(BlockFrames);
                    if (lateBlocks <= block)
                    {
                        Assert.That(Capture(voices[1].Producer), Is.EqualTo(Capture(voices[0].Producer)), $"seed {seed}, block {block}, {lateBlocks} late");
                    }
                }
            }

            Assert.That(reordered, Is.GreaterThan(500), "The histories must hold changes that come after a later one.");
        }

        [Test]
        public void AStopForgetsTheStartAndTheChangesThatWait()
        {
            (DspLiveGraphProducer copy, DspGraph graph) = Prepare(CreateTone());
            DspLiveParameterChannel channel = new(Capacity);
            HostedSink sink = new();
            LiveGraphLink link = new();
            Assert.That(link.TryOpen(sink, graph, 7UL, long.MaxValue, Capacity, LeadSeconds), Is.True);
            link.Start(copy);
            link.Rewind();
            sink.GraphState = LiveGraphState.Ready;
            link.Pump(copy, channel);
            Assert.That(sink.Calls, Is.Empty);

            link.Start(copy);
            Assert.That(sink.Calls, Is.EqualTo(new[] { "start" }));
            link.Rewind();
            copy.Reset();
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
            link.Start(copy);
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
            link.Start(copy);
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
            public bool HasActiveSources { get; set; } = true;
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

            public void BindParameter(int parameter) { }

            public void ExpectStart(long frame) { }

            public void PostParameter(int parameter, float value, long frame)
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
            public long GraphFrame => Clock ?? Voice.Frame;
            public long? Clock { get; set; }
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

            public void BindParameter(int parameter)
            {
                Calls.Add($"bind {parameter}");
                _voice.Bind(parameter);
            }

            public void ExpectStart(long frame)
            {
                Calls.Add(FormattableString.Invariant($"expect {frame}"));
                Voice.ExpectStart(frame);
            }

            public void PostParameter(int parameter, float value, long frame)
            {
                Calls.Add(frame < 0L ? FormattableString.Invariant($"post {parameter} {value}") : FormattableString.Invariant($"post {parameter} {value} at {frame}"));
                _voice.Post(parameter, value, frame);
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
                Voice.ExpectStart(0L);
            }
        }
    }
}
