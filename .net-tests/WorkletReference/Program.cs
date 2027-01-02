namespace WallstopStudios.DxAudio.WorkletReference
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Runtime.InteropServices;
    using System.Text.Json;
    using WallstopStudios.DxAudio.Tests.Dsp;
    using WallstopStudios.DxAudio.Worklet;

    /// <summary>
    /// Renders random graphs with random live changes in .NET, and writes each graph, its changes and its samples. The check of the
    /// WebAssembly module replays them in the processor script and compares each bit.
    /// </summary>
    internal static class Program
    {
        private const int SampleRate = 48_000;
        private const int BlockFrames = 128;
        private const int Quanta = 190;
        private const int ParameterCapacity = 64;

        private static int Main(string[] arguments)
        {
            string folder = arguments[0];
            int count = int.Parse(arguments[1]);
            Directory.CreateDirectory(folder);
            List<(string Name, DspModuleDefinition Definition)> graphs = new()
            {
                ("lofi", DspFactoryVibes.CreateLofi().Template),
                ("atmospheric", DspFactoryVibes.CreateAtmospheric().Template),
                ("dark", DspFactoryVibes.CreateDark().Template),
            };
            for (int seed = 0; seed < count; ++seed)
            {
                graphs.Add(("random-" + seed, RandomDspModules.Create(new Random(seed), seed % 3, "m" + seed)));
            }

            int audible = 0;
            for (int index = 0; index < graphs.Count; ++index)
            {
                audible += Write(folder, graphs[index].Name, graphs[index].Definition, new Random(index)) ? 1 : 0;
            }

            // Silent cases compare equal too, so count the ones that prove something.
            Console.WriteLine($"Wrote {graphs.Count} graphs, {audible} of them audible.");
            return graphs.Count / 2 < audible ? 0 : 1;
        }

        private static bool Write(string folder, string name, DspModuleDefinition definition, Random random)
        {
            Require(DspModuleFlattener.TryFlatten(definition, out DspGraph graph, out DspModuleFlattenResult flat), name + " flattens");
            Require(DspGraphJson.TryExport(graph.ToFlatDefinition(flat.InputNode, flat.OutputNode), out string document, out _), name + " exports");
            int channels = 1 + random.Next(2);
            uint seedLow = (uint)random.Next();
            uint seedHigh = (uint)random.Next();
            ulong seed = ((ulong)seedHigh << 32) | seedLow;
            long totalFrames = random.Next(8) == 0 ? random.Next(1, Quanta * BlockFrames) : long.MaxValue;
            Require(
                WorkletVoice.TryOpen(
                    document,
                    SampleRate,
                    channels,
                    BlockFrames,
                    seed,
                    totalFrames,
                    ParameterCapacity,
                    samples => new float[samples],
                    out WorkletVoice voice,
                    out string error
                ),
                name + ": " + error
            );
            List<(DspParameterAddress Address, DspParameterDescriptor Descriptor)> targets = FindTargets(graph);
            float[] all = new float[Quanta * BlockFrames * channels];
            List<object> steps = new();
            bool isPlaying = false;
            int pass = 0;
            float peak = 0f;
            for (int quantum = 0; quantum < Quanta; ++quantum)
            {
                List<object[]> calls = new();
                if (quantum == 0)
                {
                    foreach ((DspParameterAddress address, _) in targets)
                    {
                        calls.Add(new object[] { "parameter", address.Node.ToString(), address.KeyText });
                        _ = voice.AddParameter(address);
                    }
                }

                if (quantum == 0 || random.Next(6) == 0)
                {
                    ChangeParameters(voice, targets, random, calls);
                }

                if (isPlaying && random.Next(60) == 0)
                {
                    voice.Reset();
                    isPlaying = false;
                    calls.Add(new object[] { "stop", ++pass });
                }
                else if (!isPlaying && (quantum == 0 || random.Next(4) == 0))
                {
                    isPlaying = true;
                    calls.Add(new object[] { "start" });
                }

                if (0 < calls.Count)
                {
                    steps.Add(
                        new
                        {
                            quantum,
                            calls,
                            frame = voice.Frame,
                            isActive = voice.HasActiveSources,
                        }
                    );
                }

                if (isPlaying)
                {
                    voice.Render(BlockFrames);
                    Array.Copy(voice.Block, 0, all, quantum * BlockFrames * channels, voice.Block.Length);
                    foreach (float sample in voice.Block)
                    {
                        peak = Math.Max(peak, Math.Abs(sample));
                    }
                }
            }

            File.WriteAllBytes(Path.Combine(folder, name + ".f32"), MemoryMarshal.AsBytes(all.AsSpan()).ToArray());
            File.WriteAllText(
                Path.Combine(folder, name + ".json"),
                JsonSerializer.Serialize(
                    new
                    {
                        document,
                        sampleRate = SampleRate,
                        channels,
                        blockFrames = BlockFrames,
                        seedLow,
                        seedHigh,
                        totalFrames = totalFrames == long.MaxValue ? 9_007_199_254_740_992d : totalFrames,
                        parameterCapacity = ParameterCapacity,
                        quanta = Quanta,
                        steps,
                    }
                )
            );
            return 0.001f < peak;
        }

        /// <summary>Makes some changes on <paramref name="voice"/>, in the order in which the processor makes them for <paramref name="calls"/>.</summary>
        private static void ChangeParameters(
            WorkletVoice voice,
            List<(DspParameterAddress Address, DspParameterDescriptor Descriptor)> targets,
            Random random,
            List<object[]> calls
        )
        {
            int changes = targets.Count == 0 ? 0 : 1 + random.Next(4);
            for (int change = 0; change < changes; ++change)
            {
                int parameter = random.Next(targets.Count);
                DspParameterDescriptor descriptor = targets[parameter].Descriptor;
                float value = descriptor.IsWriteOnly
                    ? random.Next(2)
                    : descriptor.MinimumValue + ((descriptor.MaximumValue - descriptor.MinimumValue) * (float)random.NextDouble());
                int kind = random.Next(9);
                if (kind < 5)
                {
                    voice.Post(parameter, value);
                    calls.Add(new object[] { "post", parameter, value });
                    continue;
                }

                voice.Drain();
                if (kind == 5)
                {
                    voice.Restore(parameter, value);
                    calls.Add(new object[] { "restore", parameter, value });
                }
                else if (kind == 6)
                {
                    long frame = Math.Max(0L, voice.Frame - random.Next(2_000));
                    voice.Repeat(parameter, frame);
                    calls.Add(new object[] { "repeat", parameter, frame });
                }
                else
                {
                    // Some of these frames have passed.
                    long frame = Math.Max(0L, voice.Frame + random.Next(-500, 5_000));
                    voice.Schedule(parameter, frame, value);
                    calls.Add(new object[] { "schedule", parameter, frame, value });
                }
            }

            voice.Drain();
        }

        private static List<(DspParameterAddress Address, DspParameterDescriptor Descriptor)> FindTargets(DspGraph graph)
        {
            List<(DspParameterAddress Address, DspParameterDescriptor Descriptor)> targets = new();
            for (int node = 0; node < graph.NodeCount && targets.Count < ParameterCapacity; ++node)
            {
                string path = graph.GetNodePath(node);
                if (graph.TryGetSource(node, out DspSource source))
                {
                    for (int index = 0; index < source.ParameterCount && targets.Count < ParameterCapacity; ++index)
                    {
                        if (source.TryGetParameterDescriptor(index, out DspParameterDescriptor descriptor))
                        {
                            targets.Add((new DspParameterAddress(path, descriptor.Key), descriptor));
                        }
                    }
                }
                else if (graph.TryGetChain(node, out DspChain chain))
                {
                    for (int stage = 0; stage < chain.Count; ++stage)
                    {
                        for (int index = 0; index < chain[stage].ParameterCount && targets.Count < ParameterCapacity; ++index)
                        {
                            if (chain[stage].TryGetParameterDescriptor(index, out DspParameterDescriptor descriptor))
                            {
                                targets.Add((new DspParameterAddress(path, descriptor.Key, stage), descriptor));
                            }
                        }
                    }
                }
            }

            return targets;
        }

        private static void Require(bool condition, string message)
        {
            if (!condition)
            {
                throw new InvalidOperationException(message);
            }
        }
    }
}
