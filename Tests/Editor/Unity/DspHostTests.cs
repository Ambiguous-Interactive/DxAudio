namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Runtime.InteropServices;
    using System.Threading;
    using System.Threading.Tasks;
    using NUnit.Framework;
    using UnityEngine;

    /// <summary>
    /// Keeps the Unity attachment honest: a chain reaches its voice, and a reused voice starts clean.
    /// </summary>
    /// <remarks>
    /// Synthetic blocks use the same processing path as Unity's audio thread. Only one caller can drive a host at a time.
    /// </remarks>
    public sealed class DspHostTests
    {
        internal static (long Ticks, ulong? Cycles) MeasureDspRenderPass(DspRenderWorkload workload, int voices)
        {
            // Thread cycles include the input copies outside the DSP stopwatch windows.
            bool haveStart = TryReadThreadCycles(out ulong cycleStart);
            long ticks = 0;
            for (int voice = 0; voice < voices; ++voice)
            {
                workload.CopyInput();
                long start = Stopwatch.GetTimestamp();
                workload.Process(voice);
                ticks += Stopwatch.GetTimestamp() - start;
            }

            bool haveEnd = TryReadThreadCycles(out ulong cycleEnd);
            return (ticks, haveStart && haveEnd && cycleStart <= cycleEnd ? cycleEnd - cycleStart : null);
        }

        private static bool TryReadThreadCycles(out ulong cycles)
        {
#if UNITY_EDITOR_WIN
            return QueryThreadCycleTime(GetCurrentThread(), out cycles);
#else
            cycles = 0;
            return false;
#endif
        }

#if UNITY_EDITOR_WIN
        [DllImport("kernel32.dll", ExactSpelling = true)]
        private static extern IntPtr GetCurrentThread();

        [DllImport("kernel32.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool QueryThreadCycleTime(IntPtr thread, out ulong cycles);
#endif

        private static IEnumerable<object[]> RenderCases()
        {
            foreach ((int voices, string effect, bool bursts) in DspRenderWorkload.Cases)
            {
                yield return new object[] { voices, effect, bursts };
            }
        }

        private static DspChainAsset Chain(MadeObjects made, params DspEffectAsset[] effects)
        {
            return made.Track(DspChainAsset.Create(new(effects)));
        }

        /// <summary>A graph that runs one branch of <paramref name="effects" /> between an input and an output junction.</summary>
        private static DspGraphAsset Graph(MadeObjects made, params DspEffectAsset[] effects)
        {
            DspChainAsset branch = Chain(made, effects);
            return made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[] { new DspGraphNode("in", null), new DspGraphNode("branch", branch), new DspGraphNode("out", null) },
                        Edges = new[] { new DspGraphEdge("in", "branch"), new DspGraphEdge("branch", "out") },
                        InputNode = "in",
                        OutputNode = "out",
                    }
                )
            );
        }

        private static AudioFilterHost Host(MadeObjects made, DspChainAsset chain)
        {
            AudioFilterHost host = made.Track(new GameObject("host")).AddComponent<AudioFilterHost>();
            host.Chain = chain;
            return host;
        }

        /// <summary>The rate a host prepares with: the device rate, or its 48 kHz fallback when the device reports none.</summary>
        private static int OutputSampleRate()
        {
            return 0 < AudioSettings.outputSampleRate ? AudioSettings.outputSampleRate : 48_000;
        }

        private static AudioFilterHost HostOf(MonoBehaviour player)
        {
            IReadOnlyList<AudioFilterHost> hosts = player.GetComponentsInChildren<AudioFilterHost>();
            Assert.That(hosts.Count, Is.GreaterThan(0), "a player builds one host per voice");
            return hosts[0];
        }

        private static AudioFilterHost SyntheticVoiceHost(SfxPlayer player)
        {
            AudioFilterHost host = HostOf(player);
            // Disable before Play so Unity cannot start a callback on the host the test drives.
            host.enabled = false;
            return host;
        }

        private static SfxPlayer Player(MadeObjects made, SfxLibrary library)
        {
            made.Track(library);
            SfxPlayer player = made.Track(new GameObject("sfx")).AddComponent<SfxPlayer>();
            player.Library = library;
            return player;
        }

        private static DspEffectAsset Stage(MadeObjects made, string tag, List<string> trace)
        {
            StageRecorderAsset stage = made.Track(ScriptableObject.CreateInstance<StageRecorderAsset>());
            stage.Tag = tag;
            stage.Trace = trace;
            return stage;
        }

        private static float[] FullScale(int count)
        {
            float[] block = new float[count];
            for (int index = 0; index < count; ++index)
            {
                block[index] = 1f;
            }

            return block;
        }

        private static float[] Quiet(float level, int count)
        {
            float[] block = new float[count];
            for (int index = 0; index < count; ++index)
            {
                block[index] = level;
            }

            return block;
        }

        private static float Peak(float[] samples)
        {
            float peak = 0f;
            foreach (float sample in samples)
            {
                float magnitude = Mathf.Abs(sample);
                if (peak < magnitude)
                {
                    peak = magnitude;
                }
            }

            return peak;
        }

        private static AudioClip Clip(MadeObjects made)
        {
            return made.Track(AudioClip.Create("test clip", 4_000, 1, 8_000, stream: false));
        }

        /// <summary>An input and an oscillator that both feed a two-filter branch, so a graph has a source node and a chain node.</summary>
        private static DspGraphAsset SourceAndBranchGraph(MadeObjects made)
        {
            DspChainAsset branch = Chain(
                made,
                made.Track(DspFilterAsset.Create(new DspFilterOptions { FrequencyHz = 1_500f, Quality = 0.7f })),
                made.Track(DspFilterAsset.Create(new DspFilterOptions { FrequencyHz = 3_500f, Quality = 1.1f }))
            );
            DspPolyBlepOscillatorAsset osc = made.Track(DspPolyBlepOscillatorAsset.Create(new DspPolyBlepOscillatorOptions { FrequencyHz = 220f, Gain = 0.25f }));
            return made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[] { new DspGraphNode("in", null), DspGraphNode.ForSource("osc", osc), new DspGraphNode("branch", branch), new DspGraphNode("out", null) },
                        Edges = new[] { new DspGraphEdge("in", "branch"), new DspGraphEdge("osc", "branch"), new DspGraphEdge("branch", "out") },
                        InputNode = "in",
                        OutputNode = "out",
                    }
                )
            );
        }

        /// <summary>Mono, and stereo when the output layout prepares it: the shapes a parameter call has to reach.</summary>
        private static int[] Shapes(AudioFilterHost host)
        {
            return 2 <= host.ChannelCount ? new[] { 1, 2 } : new[] { 1 };
        }

        private static float ChainValue(DspChain chain, int effectIndex, string parameterKey)
        {
            Assert.That(chain != null, Is.True, "the stage runs");
            Assert.That(chain.TryGetParameter(effectIndex, parameterKey, out float value), Is.True, parameterKey);
            return value;
        }

        private static float GraphChainValue(DspGraph graph, string nodePath, int effectIndex, string parameterKey)
        {
            Assert.That(graph != null, Is.True, "the graph runs");
            Assert.That(graph.TryFindNode(nodePath, out int node), Is.True, nodePath);
            Assert.That(graph.TryGetChain(node, out DspChain chain), Is.True, nodePath);
            return ChainValue(chain, effectIndex, parameterKey);
        }

        private static float GraphSourceValue(DspGraph graph, string nodePath, string parameterKey)
        {
            Assert.That(graph != null, Is.True, "the graph runs");
            Assert.That(graph.TryFindNode(nodePath, out int node), Is.True, nodePath);
            Assert.That(graph.TryGetSource(node, out DspSource source), Is.True, nodePath);
            Assert.That(source.TryGetParameter(parameterKey, out float value), Is.True, parameterKey);
            return value;
        }

        /// <summary>Runs one block at each shape and checks the value every stage of a restore test holds there.</summary>
        private static void AssertStages(AudioFilterHost host, in StageValues expected, string because)
        {
            foreach (int channels in Shapes(host))
            {
                host.ProcessBuffer(new float[64 * channels], channels);
                string shape = $"{because}, at {channels} channels: ";
                Assert.That(ChainValue(host.LiveChain, 0, "frequencyHz"), Is.EqualTo(expected.Chain).Within(1e-3f), shape + "chain");
                Assert.That(ChainValue(host.LiveChain, 1, "customGain"), Is.EqualTo(expected.Custom).Within(1e-3f), shape + "custom effect");
                Assert.That(ChainValue(host.LivePlayChain, 0, "frequencyHz"), Is.EqualTo(expected.PlayChain).Within(1e-3f), shape + "play chain");
                Assert.That(ChainValue(host.LiveBusChain, 0, "frequencyHz"), Is.EqualTo(expected.Bus).Within(1e-3f), shape + "bus");
                Assert.That(GraphChainValue(host.LiveGraph, "branch", 0, "frequencyHz"), Is.EqualTo(expected.GraphChain).Within(1e-3f), shape + "graph chain");
                Assert.That(GraphSourceValue(host.LiveGraph, "osc", "gain"), Is.EqualTo(expected.GraphSource).Within(1e-3f), shape + "graph source");
            }
        }

        [Test]
        public void AHostRunsItsChainOnASyntheticBlockWithoutAnAudioDevice()
        {
            using MadeObjects made = new();
            AudioFilterHost host = Host(made, Chain(made, made.Track(DspLimiterAsset.Create(new DspLimiterOptions { CeilingDecibels = -6f, LookaheadSeconds = 0f }))));
            float[] block = FullScale(host.ChannelCount * 64);

            host.OnAudioFilterRead(block, host.ChannelCount);

            Assert.That(Peak(block), Is.GreaterThan(0.45f), "a limiter never lifts, and it does pass the signal");
            Assert.That(Peak(block), Is.LessThanOrEqualTo(0.51f), "the ceiling holds");
            Assert.That(host.GainReductionDecibels, Is.LessThan(-4f), "a full-scale peak sits about 6 dB over the ceiling");
        }

        [Test]
        public void AHostRunsItsChainOnANarrowerBlock()
        {
            using MadeObjects made = new();
            AudioFilterHost host = Host(made, Chain(made, made.Track(DspLimiterAsset.Create(new DspLimiterOptions { CeilingDecibels = -6f, LookaheadSeconds = 0f }))));
            float[] block = FullScale(32);

            host.OnAudioFilterRead(block, 1);

            Assert.That(Peak(block), Is.LessThanOrEqualTo(0.51f), "a mono filter block must not bypass the chain");
            Assert.That(host.SkippedBlocks, Is.Zero);
        }

        [Test]
        public void AHostSkipsAndCountsABlockWiderThanItsLayout()
        {
            using MadeObjects made = new();
            AudioFilterHost host = Host(made, Chain(made, made.Track(DspLimiterAsset.Create(new DspLimiterOptions { CeilingDecibels = -6f, LookaheadSeconds = 0f }))));
            float[] block = FullScale(12);
            int tooWide = host.ChannelCount + 1;

            host.OnAudioFilterRead(block, tooWide);

            Assert.That(block, Is.EqualTo(FullScale(12)), "a chain prepared for a narrower block would index past its state");
            Assert.That(host.GainReductionDecibels, Is.Zero);
            Assert.That(host.SkippedBlocks, Is.EqualTo(1), "a block that never reached the chain must be visible, not silent");
        }

        [Test]
        public void AHostReportsTheLatencyItsChainsAdd()
        {
            using MadeObjects made = new();
            AudioFilterHost host = Host(made, Chain(made, made.Track(DspLimiterAsset.Create(new DspLimiterOptions { LookaheadSeconds = 0.005f }))));
            int expected = Mathf.RoundToInt(0.005f * OutputSampleRate());

            Assert.That(host.LatencySamples, Is.EqualTo(expected));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void RestartClearsThePreviousPassInTheVoiceGraphAndBus(bool duringReset)
        {
            using MadeObjects made = new();
            DspDelayAsset delay = made.Track(
                DspDelayAsset.Create(
                    new DspDelayOptions
                    {
                        DelaySeconds = DspDelay.MinimumDelaySeconds,
                        Feedback = 0f,
                        EchoLevel = 0.5f,
                    }
                )
            );
            DspChainAsset chain = Chain(made, delay);
            SfxCue cue = made.Track(
                SfxCue.Create(
                    new SfxCueOptions(new[] { new SfxVariant(Clip(made)) })
                    {
                        Graph = Graph(made, delay),
                        Loop = true,
                        Chain = chain,
                    }
                )
            );
            SfxPlayer player = Player(made, SfxLibrary.Create(new(cue) { VoiceCount = 1 }));
            player.BusChain = chain;
            AudioFilterHost host = SyntheticVoiceHost(player);
            int frames = Math.Max(1, (int)Math.Round((double)DspDelay.MinimumDelaySeconds * OutputSampleRate(), MidpointRounding.AwayFromZero));
            float[] block = new float[frames];
            Assert.That(player.TryPlayDrivenLoop(cue, out SfxVoiceHandle loop), Is.True);
            bool restarted = false;
            if (duringReset)
            {
                host.LiveChain.Add(new SignalOnce { signal = () => restarted = player.RestartLoop(loop) });
            }
            block[0] = 1f;
            host.ProcessBuffer(block, 1);
            if (!duringReset)
            {
                restarted = player.RestartLoop(loop);
            }
            Assert.That(restarted, Is.True);
            host.ProcessBuffer(block, 1);
            Assert.That(block[0], Is.EqualTo(1f));
            block[0] = 0f;
            host.ProcessBuffer(block, 1);
            Assert.That(block[0], Is.EqualTo(1.5f), "All three delays echo the current impulse.");
            Assert.That(player.Stop(loop), Is.True);
        }

        [Test]
        public void ADelayAssetAddsEchoInAHostChainOrGraph()
        {
            using MadeObjects made = new();
            DspDelayAsset delay = made.Track(
                DspDelayAsset.Create(
                    new DspDelayOptions
                    {
                        DelaySeconds = DspDelay.MinimumDelaySeconds,
                        Feedback = 0f,
                        EchoLevel = 0.5f,
                    }
                )
            );
            AudioFilterHost chainHost = Host(made, Chain(made, delay));
            AudioFilterHost graphHost = Host(made, null);
            graphHost.Graph = Graph(made, delay);
            int delayFrames = Math.Max(1, (int)Math.Round((double)DspDelay.MinimumDelaySeconds * OutputSampleRate(), MidpointRounding.AwayFromZero));
            float[] chainBlock = new float[delayFrames + 1];
            float[] graphBlock = new float[delayFrames + 1];
            chainBlock[0] = 1f;
            graphBlock[0] = 1f;

            chainHost.OnAudioFilterRead(chainBlock, 1);
            graphHost.OnAudioFilterRead(graphBlock, 1);

            Assert.That(chainBlock[0], Is.EqualTo(1f));
            Assert.That(chainBlock[delayFrames], Is.EqualTo(0.5f));
            Assert.That(graphBlock, Is.EqualTo(chainBlock));
            Assert.That(chainHost.LatencySamples, Is.Zero);
            Assert.That(graphHost.LatencySamples, Is.Zero);
            Assert.That(chainHost.SkippedBlocks, Is.Zero);
            Assert.That(graphHost.SkippedBlocks, Is.Zero);
        }

        [Test]
        public void ANoiseGateAssetClosesQuietFramesInAHostChainOrGraph()
        {
            using MadeObjects made = new();
            DspNoiseGateAsset gate = made.Track(
                DspNoiseGateAsset.Create(
                    new DspNoiseGateOptions
                    {
                        ThresholdDecibels = -20f,
                        AttackSeconds = 0f,
                        ReleaseSeconds = 0f,
                    }
                )
            );
            AudioFilterHost chainHost = Host(made, Chain(made, gate));
            AudioFilterHost graphHost = Host(made, null);
            graphHost.Graph = Graph(made, gate);
            float[] chainBlock = { 0.05f, 0.2f, 0.08f, 0.04f };
            float[] graphBlock = (float[])chainBlock.Clone();

            chainHost.OnAudioFilterRead(chainBlock, 1);
            graphHost.OnAudioFilterRead(graphBlock, 1);

            Assert.That(chainBlock, Is.EqualTo(new[] { 0f, 0.2f, 0.08f, 0f }));
            Assert.That(graphBlock, Is.EqualTo(chainBlock));
            Assert.That(chainHost.LatencySamples, Is.Zero);
            Assert.That(graphHost.LatencySamples, Is.Zero);
            Assert.That(chainHost.SkippedBlocks, Is.Zero);
            Assert.That(graphHost.SkippedBlocks, Is.Zero);
        }

        [Test]
        public void AChorusAssetReachesTheHostChainAndGraph()
        {
            using MadeObjects made = new();
            DspChorusAsset chorus = made.Track(DspChorusAsset.Create(new DspChorusOptions { DepthSeconds = 0f, Mix = 0.5f }));
            AudioFilterHost chainHost = Host(made, Chain(made, chorus));
            AudioFilterHost graphHost = Host(made, null);
            graphHost.Graph = Graph(made, chorus);
            float[] chainBlock = { 1f, 0f, 0f, 0f };
            float[] graphBlock = (float[])chainBlock.Clone();

            chainHost.OnAudioFilterRead(chainBlock, 1);
            graphHost.OnAudioFilterRead(graphBlock, 1);

            Assert.That(chainBlock, Is.EqualTo(new[] { 0.5f, 0f, 0f, 0f }));
            Assert.That(graphBlock, Is.EqualTo(chainBlock));
            Assert.That(chainHost.LatencySamples, Is.Zero);
            Assert.That(graphHost.LatencySamples, Is.Zero);
            Assert.That(chainHost.SkippedBlocks, Is.Zero);
            Assert.That(graphHost.SkippedBlocks, Is.Zero);
        }

        [Test]
        public void AChainOrGraphCanApplyAnAuthoredTremolo()
        {
            using MadeObjects made = new();
            const float Rate = 10f;
            const float Depth = 0.75f;
            DspTremoloAsset tremolo = made.Track(DspTremoloAsset.Create(new DspTremoloOptions { RateHertz = Rate, Depth = Depth }));
            AudioFilterHost chainHost = Host(made, Chain(made, tremolo));
            AudioFilterHost graphHost = Host(made, null);
            graphHost.Graph = Graph(made, tremolo);
            float[] chainBlock = FullScale(16);
            float[] graphBlock = (float[])chainBlock.Clone();

            chainHost.OnAudioFilterRead(chainBlock, 1);
            graphHost.OnAudioFilterRead(graphBlock, 1);

            Assert.That(chainBlock[0], Is.EqualTo(1f));
            Assert.That(chainBlock[15], Is.EqualTo(1f - 2f * Depth * (15f * Rate / OutputSampleRate())).Within(0.000001f));
            Assert.That(graphBlock, Is.EqualTo(chainBlock));
            Assert.That(chainHost.LatencySamples, Is.Zero);
            Assert.That(graphHost.LatencySamples, Is.Zero);
            Assert.That(chainHost.SkippedBlocks, Is.Zero);
            Assert.That(graphHost.SkippedBlocks, Is.Zero);
        }

        [Test]
        public void AChainOrGraphCanApplyAnAuthoredPhaser()
        {
            using MadeObjects made = new();
            const float Rate = 2f;
            const float Depth = 0.6f;
            DspPhaserAsset phaser = made.Track(DspPhaserAsset.Create(new DspPhaserOptions { RateHertz = Rate, Depth = Depth }));
            AudioFilterHost chainHost = Host(made, Chain(made, phaser));
            AudioFilterHost graphHost = Host(made, null);
            graphHost.Graph = Graph(made, phaser);
            float[] chainBlock = { 1f, 0f, 0f, 0f };
            float[] graphBlock = (float[])chainBlock.Clone();
            float[] reference = (float[])chainBlock.Clone();
            DspPhaser effect = new() { RateHertz = Rate, Depth = Depth };
            Assert.That(effect.TryPrepare(OutputSampleRate(), reference.Length, 1), Is.True);
            effect.Process(reference, 0, reference.Length, 1);

            chainHost.OnAudioFilterRead(chainBlock, 1);
            graphHost.OnAudioFilterRead(graphBlock, 1);

            Assert.That(chainBlock[0], Is.LessThan(1f));
            Assert.That(chainBlock, Is.EqualTo(reference));
            Assert.That(graphBlock, Is.EqualTo(reference));
            Assert.That(chainHost.LatencySamples, Is.Zero);
            Assert.That(graphHost.LatencySamples, Is.Zero);
            Assert.That(chainHost.SkippedBlocks, Is.Zero);
            Assert.That(graphHost.SkippedBlocks, Is.Zero);
        }

        [Test]
        public void AChainOrGraphCanApplyAndResetAnAuthoredReverb()
        {
            using MadeObjects made = new();
            const float Decay = 1.3f;
            const float HighRatio = 0.5f;
            const float Crossover = 2_000f;
            const float Wet = 0.4f;
            const int Frames = 128;
            DspReverbAsset asset = made.Track(
                DspReverbAsset.Create(
                    new DspReverbOptions
                    {
                        DecaySeconds = Decay,
                        HighDecayRatio = HighRatio,
                        CrossoverHz = Crossover,
                        WetLevel = Wet,
                    }
                )
            );
            Assert.That(asset.Describe(), Does.Contain("above 2000 Hz"));
            Assert.That(made.Track(DspReverbAsset.Create(DspReverbOptions.Default)).Describe(), Does.Not.Contain("above"));
            DspChainAsset chain = Chain(made, asset);
            DspGraphAsset graph = Graph(made, asset);
            AudioFilterHost chainHost = Host(made, chain);
            AudioFilterHost graphHost = Host(made, null);
            graphHost.Graph = graph;
            int rate = OutputSampleRate();
            DspReverb effect = new()
            {
                DecaySeconds = Decay,
                HighDecayRatio = HighRatio,
                CrossoverHz = Crossover,
                WetLevel = Wet,
            };
            Assert.That(effect.TryPrepare(rate, Frames, 1), Is.True);
            float[] chainBlock = new float[Frames];
            float[] graphBlock = new float[Frames];
            float[] reference = new float[Frames];
            float peakReflection = 0f;
            int blocks = rate / (5 * Frames) + 1;
            for (int block = 0; block < blocks; ++block)
            {
                Array.Clear(chainBlock, 0, Frames);
                Array.Clear(graphBlock, 0, Frames);
                Array.Clear(reference, 0, Frames);
                if (block == 0)
                {
                    chainBlock[0] = 1f;
                    graphBlock[0] = 1f;
                    reference[0] = 1f;
                }

                chainHost.OnAudioFilterRead(chainBlock, 1);
                graphHost.OnAudioFilterRead(graphBlock, 1);
                effect.Process(reference, 0, Frames, 1);
                Assert.That(chainBlock, Is.EqualTo(reference));
                Assert.That(graphBlock, Is.EqualTo(reference));

                for (int frame = block == 0 ? 1 : 0; frame < Frames; ++frame)
                {
                    peakReflection = Math.Max(peakReflection, Math.Abs(chainBlock[frame]));
                }
            }

            Assert.That(peakReflection, Is.Positive);
            chainHost.Chain = chain;
            graphHost.Graph = graph;
            Array.Clear(chainBlock, 0, Frames);
            Array.Clear(graphBlock, 0, Frames);
            chainHost.OnAudioFilterRead(chainBlock, 1);
            graphHost.OnAudioFilterRead(graphBlock, 1);
            Assert.That(chainBlock, Is.All.EqualTo(0f));
            Assert.That(graphBlock, Is.All.EqualTo(0f));
            Assert.That(chainHost.LatencySamples, Is.Zero);
            Assert.That(graphHost.LatencySamples, Is.Zero);
            Assert.That(chainHost.SkippedBlocks, Is.Zero);
            Assert.That(graphHost.SkippedBlocks, Is.Zero);
        }

        [Test]
        public void AChainOrGraphCanApplyAuthoredStereoWidth()
        {
            using MadeObjects made = new();
            DspStereoWidthAsset width = made.Track(ScriptableObject.CreateInstance<DspStereoWidthAsset>());
            JsonUtility.FromJsonOverwrite("{\"_width\":2}", width);
            AudioFilterHost chainHost = Host(made, Chain(made, width));
            AudioFilterHost graphHost = Host(made, null);
            graphHost.Graph = Graph(made, width);
            Assume.That(1 < chainHost.ChannelCount, "The editor must prepare stereo callbacks for this test.");
            float[] chainBlock = { 0.5f, 0f, 0.25f, 0.25f };
            float[] graphBlock = (float[])chainBlock.Clone();

            chainHost.OnAudioFilterRead(chainBlock, 2);
            graphHost.OnAudioFilterRead(graphBlock, 2);

            Assert.That(chainBlock, Is.EqualTo(new[] { 0.75f, -0.25f, 0.25f, 0.25f }));
            Assert.That(graphBlock, Is.EqualTo(chainBlock));
            Assert.That(chainHost.LatencySamples, Is.Zero);
            Assert.That(graphHost.LatencySamples, Is.Zero);
            Assert.That(chainHost.SkippedBlocks, Is.Zero);
            Assert.That(graphHost.SkippedBlocks, Is.Zero);
        }

        [TestCaseSource(nameof(RenderCases))]
        public void RecordDspRenderWallTime(int voices, string effect, bool bursts)
        {
            const int Passes = DspRenderWorkload.Passes;
            DspRenderWorkload baseline = new(voices, effect, bursts, enabled: false);
            DspRenderWorkload candidate = new(voices, effect, bursts, enabled: true);
            long[] baselineTicks = new long[Passes];
            long[] candidateTicks = new long[Passes];
            ulong[] baselineCycles = new ulong[Passes];
            ulong[] candidateCycles = new ulong[Passes];
            bool haveCycles = true;
            void Measure(DspRenderWorkload workload, long[] elapsed, ulong[] cycles, int pass)
            {
                (long ticks, ulong? measuredCycles) = MeasureDspRenderPass(workload, voices);
                elapsed[pass] = ticks;
                haveCycles = haveCycles && measuredCycles.HasValue;
                cycles[pass] = measuredCycles.GetValueOrDefault();
            }

            for (int pass = 0; pass < DspRenderWorkload.WarmupPasses; ++pass)
            {
                Measure(baseline, baselineTicks, baselineCycles, 0);
                Measure(candidate, candidateTicks, candidateCycles, 0);
            }

            for (int pass = 0; pass < Passes; ++pass)
            {
                if (pass % 2 == 0)
                {
                    Measure(baseline, baselineTicks, baselineCycles, pass);
                    Measure(candidate, candidateTicks, candidateCycles, pass);
                }
                else
                {
                    Measure(candidate, candidateTicks, candidateCycles, pass);
                    Measure(baseline, baselineTicks, baselineCycles, pass);
                }
            }

            Array.Sort(baselineTicks, baselineCycles);
            Array.Sort(candidateTicks, candidateCycles);
            double tickMicroseconds = 1_000_000d / Stopwatch.Frequency;
            int p95 = Passes * 95 / 100 - 1;
            int p99 = (Passes * 99 + 99) / 100 - 1;
            double addedP95 = (candidateTicks[p95] - baselineTicks[p95]) * tickMicroseconds;
            int budgetPercent = string.Equals(effect, "Delay", StringComparison.Ordinal) ? 1 : 2;
            double budget = DspRenderWorkload.Frames * 10_000d * budgetPercent / DspRenderWorkload.Rate;
            string Distribution(long[] ticks)
            {
                double median = (ticks[(Passes - 1) / 2] + (double)ticks[Passes / 2]) * 0.5d * tickMicroseconds;
                return $"{median:F2}/{ticks[p95] * tickMicroseconds:F2}/{ticks[p99] * tickMicroseconds:F2}/{ticks[Passes - 1] * tickMicroseconds:F2}";
            }

            string CyclesAtElapsedRanks(ulong[] cycles)
            {
                double median = (cycles[(Passes - 1) / 2] + (double)cycles[Passes / 2]) * 0.5d;
                return $"{median:0.#}/{cycles[p95]}/{cycles[p99]}/{cycles[Passes - 1]}";
            }

            string threadCycles = haveCycles
                ? $" Pass thread cycles at elapsed ranks, baseline {CyclesAtElapsedRanks(baselineCycles)}, candidate {CyclesAtElapsedRanks(candidateCycles)}."
                : " Pass thread cycles unavailable.";
            TestContext.Out.WriteLine(
                $"DxAudio DSP render: {effect} (bursts {bursts}), {voices} stereo voices at {DspRenderWorkload.Rate} Hz, {DspRenderWorkload.Frames} frames, {Passes} passes on {SystemInfo.processorType}: "
                    + $"p50/p95/p99/max in us, baseline {Distribution(baselineTicks)}, candidate {Distribution(candidateTicks)}, "
                    + $"added p95 {addedP95:F2} us, wall-time reference {budget:F2} us ({(budget < addedP95 ? "over" : "within")}).{threadCycles}"
            );
        }

        [Test]
        public void AChainAssetBuildsAFilterFromItsFields()
        {
            using MadeObjects made = new();
            DspFilterAsset asset = made.Track(
                DspFilterAsset.Create(
                    new DspFilterOptions
                    {
                        Mode = DspFilterMode.BandPass,
                        FrequencyHz = 1_200f,
                        Quality = 2f,
                    }
                )
            );

            DspFilter filter = (DspFilter)asset.CreateEffect();

            Assert.That(asset.Describe(), Does.Contain("band pass").And.Contain("1200 Hz").And.Contain("Q 2"));
            Assert.That(filter.Mode, Is.EqualTo(DspFilterMode.BandPass));
            Assert.That(filter.FrequencyHz, Is.EqualTo(1_200f));
            Assert.That(filter.Quality, Is.EqualTo(2f));

            DspFilterAsset peak = made.Track(
                DspFilterAsset.Create(
                    new DspFilterOptions
                    {
                        Mode = DspFilterMode.Peak,
                        FrequencyHz = float.NaN,
                        Quality = 0f,
                        PeakDecibels = 6f,
                    }
                )
            );
            Assert.That(peak.Describe(), Does.Contain("+6 dB"), "a peak names its lift in the inspector");
            Assert.That(peak.FrequencyHz, Is.EqualTo(DspFilter.DefaultFrequencyHz), "a non-number falls back rather than reaching the effect");
            Assert.That(peak.Quality, Is.EqualTo(DspFilter.MinimumQuality));

            DspFilterAsset bell = made.Track(DspFilterAsset.Create(new DspFilterOptions { Mode = DspFilterMode.Bell, PeakDecibels = -9f }));
            Assert.That(bell.Describe(), Does.Contain("bell").And.Contain("-9 dB"), "a bell names its cut in the inspector");
        }

        [Test]
        public void AChainAssetBuildsAPitchShifterFromItsFields()
        {
            using MadeObjects made = new();
            DspPitchShifterAsset asset = made.Track(DspPitchShifterAsset.Create(new DspPitchShifterOptions { Semitones = 7f, WindowSeconds = 0.01f }));

            DspPitchShifter shifter = (DspPitchShifter)asset.CreateEffect();

            Assert.That(asset.Describe(), Does.Contain("7 st").And.Contain("10 ms"));
            Assert.That(shifter.Semitones, Is.EqualTo(7f));
            Assert.That(shifter.WindowSeconds, Is.EqualTo(0.01f));

            DspPitchShifterAsset fallback = made.Track(DspPitchShifterAsset.Create(new DspPitchShifterOptions { Semitones = float.NaN, WindowSeconds = float.PositiveInfinity }));
            Assert.That(fallback.Semitones, Is.Zero, "a non-number falls back to unison rather than reaching the effect");
            Assert.That(fallback.WindowSeconds, Is.EqualTo(DspPitchShifter.DefaultWindowSeconds));
        }

        [Test]
        public void AHostRunsAPitchShifterAndReportsItsDelay()
        {
            using MadeObjects made = new();
            AudioFilterHost host = Host(made, Chain(made, made.Track(DspPitchShifterAsset.Create(new DspPitchShifterOptions { WindowSeconds = 0.005f }))));
            int window = Mathf.RoundToInt(0.005f * OutputSampleRate());
            if (window < 2)
            {
                window = 2;
            }

            if (0 < (window & 1))
            {
                ++window;
            }

            int expected = (window / 2) + 1;
            float[] block = new float[host.ChannelCount * (expected + 16)];
            for (int channel = 0; channel < host.ChannelCount; ++channel)
            {
                block[channel] = 0.5f;
            }

            host.OnAudioFilterRead(block, host.ChannelCount);

            Assert.That(host.LatencySamples, Is.EqualTo(expected));
            Assert.That(block[(expected - 1) * host.ChannelCount], Is.Zero, "the step has not arrived one frame early");
            Assert.That(block[expected * host.ChannelCount], Is.EqualTo(0.5f).Within(0.0001f), "unison delays the block by the reported figure");
        }

        [Test]
        public void AChainAssetBuildsOneEffectPerAuthoredStageInOrder()
        {
            using MadeObjects made = new();
            DspChainAsset asset = DspChainAsset.Create(
                new(made.Track(DspBitCrusherAsset.Create(DspBitCrusherOptions.Default)), null, made.Track(DspDistortionAsset.Create(DspDistortionOptions.Default)))
            );

            DspChain chain = asset.CreateChain();

            Assert.That(chain.Count, Is.EqualTo(2), "an empty slot is skipped, not played as silence");
            Assert.That(chain[0], Is.TypeOf<DspBitCrusher>());
            Assert.That(chain[1], Is.TypeOf<DspDistortion>());
        }

        [Test]
        public void ACueCarriesItsChainToTheVoiceThatPlaysIt()
        {
            using MadeObjects made = new();
            DspChainAsset chain = Chain(made, made.Track(DspBitCrusherAsset.Create(new DspBitCrusherOptions { Bits = 4 })));
            SfxCue cue = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(Clip(made)) }) { Chain = chain }));
            SfxPlayer player = Player(made, SfxLibrary.Create(new(cue) { VoiceCount = 1 }));

            Assert.That(player.Play(cue), Is.True);

            AudioFilterHost host = HostOf(player);
            Assert.That(host.Chain == chain);
            Assert.That(host.LiveChain.Count, Is.EqualTo(1));
        }

        [Test]
        public void ANewPlayStartsItsChainClean()
        {
            using MadeObjects made = new();
            // A slow release leaves the last play's gain in the chain long enough to see it if it survives.
            DspChainAsset chain = Chain(
                made,
                made.Track(
                    DspLimiterAsset.Create(
                        new DspLimiterOptions
                        {
                            CeilingDecibels = -6f,
                            LookaheadSeconds = 0f,
                            ReleaseSeconds = 10f,
                        }
                    )
                )
            );
            SfxCue cue = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(Clip(made)) }) { MinimumIntervalSeconds = 0f, Chain = chain }));
            SfxPlayer player = Player(made, SfxLibrary.Create(new(cue) { VoiceCount = 1 }));
            AudioFilterHost host = SyntheticVoiceHost(player);
            Assert.That(player.Play(cue), Is.True);
            host.ProcessBuffer(FullScale(host.ChannelCount * 16), host.ChannelCount);
            float[] held = Quiet(0.1f, host.ChannelCount * 16);
            host.ProcessBuffer(held, host.ChannelCount);
            Assert.That(Peak(held), Is.LessThan(0.06f), "the held gain stays down for the rest of this play");

            player.StopAll();
            Assert.That(player.Play(cue), Is.True, "the pool holds one voice, so this is the same voice");

            float[] fresh = Quiet(0.1f, host.ChannelCount * 16);
            host.ProcessBuffer(fresh, host.ChannelCount);
            Assert.That(Peak(fresh), Is.EqualTo(0.1f).Within(0.001f), "a new play must not inherit the last play's gain");
        }

        [Test]
        public void ACueWithNoChainLeavesTheVoiceUnshaped()
        {
            using MadeObjects made = new();
            DspChainAsset chain = Chain(made, made.Track(DspLimiterAsset.Create(DspLimiterOptions.Default)));
            SfxCue loud = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(Clip(made)) }) { Priority = SfxPriority.Low, Chain = chain }));
            SfxCue bare = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(Clip(made)) }) { Priority = SfxPriority.High }));
            SfxPlayer player = Player(made, SfxLibrary.Create(new(loud, bare) { VoiceCount = 1 }));
            Assert.That(player.Play(loud), Is.True);
            AudioFilterHost host = HostOf(player);

            Assert.That(player.Play(bare), Is.True, "the higher cue takes the one voice");

            Assert.That(host.LiveChain == null, Is.True, "a cue with no chain must not keep the last cue's chain");
        }

        [Test]
        public void ThePlayerBusRunsAfterTheCuesOwnChain()
        {
            using MadeObjects made = new();
            DspChainAsset cueChain = Chain(made, made.Track(DspDistortionAsset.Create(new DspDistortionOptions { Drive = 30f })));
            SfxCue cue = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(Clip(made)) }) { Chain = cueChain }));
            SfxPlayer player = Player(made, SfxLibrary.Create(new(cue) { VoiceCount = 1 }));
            player.BusChain = Chain(made, made.Track(DspLimiterAsset.Create(new DspLimiterOptions { CeilingDecibels = -8f, LookaheadSeconds = 0f })));
            AudioFilterHost host = SyntheticVoiceHost(player);
            Assert.That(player.Play(cue), Is.True);
            Assert.That(host.LiveBusChain.Count, Is.EqualTo(1), "the bus reaches the voice");

            float[] block = FullScale(host.ChannelCount * 64);
            host.ProcessBuffer(block, host.ChannelCount);

            Assert.That(Peak(block), Is.LessThanOrEqualTo(0.41f), "a bus limiter after the shaper holds the output, one before it would not");
            Assert.That(host.GainReductionDecibels, Is.LessThan(-7f), "the bus's reduction is part of the reading");
            Assert.That(host.SkippedBlocks, Is.Zero);
        }

        [Test]
        public void ThePlayerBusShapesEveryVoiceAfterItsCuesOwnChain()
        {
            using MadeObjects made = new();
            SfxCue cue = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(Clip(made)) })));
            SfxPlayer player = Player(made, SfxLibrary.Create(new(cue) { VoiceCount = 1 }));
            player.BusChain = Chain(made, made.Track(DspBitCrusherAsset.Create(new DspBitCrusherOptions { Bits = 1 })));
            AudioFilterHost host = SyntheticVoiceHost(player);
            Assert.That(player.Play(cue), Is.True);
            float[] block = new float[host.ChannelCount * 4];
            for (int index = 0, blockLength = block.Length; index < blockLength; ++index)
            {
                block[index] = 0.3f;
            }

            host.ProcessBuffer(block, host.ChannelCount);

            Assert.That(Peak(block), Is.EqualTo(1f).Within(0.0001f), "one bit keeps only the ends of the range, so 0.3 leaves as 1");
        }

        [Test]
        public void ARateChangeRepreparesTheChain()
        {
            using MadeObjects made = new();
            AudioFilterHost host = Host(made, Chain(made, made.Track(DspLimiterAsset.Create(new DspLimiterOptions { CeilingDecibels = -6f, LookaheadSeconds = 0f }))));
            host.OnAudioFilterRead(FullScale(host.ChannelCount * 64), host.ChannelCount);

            host.OnAudioConfigurationChanged(deviceChanged: true);

            Assert.That(host.LiveChain.Count, Is.EqualTo(1), "the chain is rebuilt for the new device instead of kept at the old rate");
            float[] block = FullScale(host.ChannelCount * 64);
            host.OnAudioFilterRead(block, host.ChannelCount);
            Assert.That(Peak(block), Is.LessThanOrEqualTo(0.51f), "the rebuilt chain runs");
            Assert.That(host.SkippedBlocks, Is.Zero);
        }

        [Test]
        public void EachVoiceHoldsItsOwnChainAndTheListedOnesArePrepared()
        {
            using MadeObjects made = new();
            DspChainAsset chain = Chain(made, made.Track(DspCompressorAsset.Create(DspCompressorOptions.Default)));
            SfxCue cue = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(Clip(made)) }) { MinimumIntervalSeconds = 0f, Chain = chain }));
            SfxPlayer player = Player(made, SfxLibrary.Create(new(cue) { VoiceCount = 2 }));
            IReadOnlyList<AudioFilterHost> hosts = player.GetComponentsInChildren<AudioFilterHost>();
            Assert.That(hosts[0].IsPrepared(chain), Is.True, "a listed cue's chain is prepared with the pool, so its first play allocates nothing");

            Assert.That(player.Play(cue), Is.True);
            Assert.That(player.Play(cue), Is.True);

            Assert.That(ReferenceEquals(hosts[0].LiveChain, hosts[1].LiveChain), Is.False, "two voices must not share delay lines");
        }

        [Test]
        public void AMusicTrackRunsItsChainAndItsPlayerBus()
        {
            using MadeObjects made = new();
            DspChainAsset chain = Chain(made, made.Track(DspCompressorAsset.Create(new DspCompressorOptions { ThresholdDecibels = -20f })));
            MusicTrack track = made.Track(MusicTrack.Create(new MusicTrackOptions(Clip(made)) { Chain = chain }));
            MusicPlayer player = made.Track(new GameObject("music")).AddComponent<MusicPlayer>();
            player.Library = made.Track(MusicLibrary.Create(new(track) { FadeInSeconds = 0f, FadeOutSeconds = 0f }));
            player.BusChain = Chain(made, made.Track(DspLimiterAsset.Create(DspLimiterOptions.Default)));

            player.Play(track);

            AudioFilterHost host = player.GetComponentInChildren<AudioFilterHost>();
            Assert.That(host != null);
            Assert.That(host.Chain == chain);
            Assert.That(host.LiveChain.Count, Is.EqualTo(1));
            Assert.That(host.LiveBusChain.Count, Is.EqualTo(1), "the music bus reaches the voice");
        }

        [TestCase(false)]
        [TestCase(true)]
        public void AGameCanWarmAReferenceCueBeforePlayingIt(bool loseFirstVoice)
        {
            using MadeObjects made = new();
            DspChainAsset chain = Chain(made, made.Track(DspDistortionAsset.Create(new DspDistortionOptions { Drive = 4f })));
            SfxCue cue = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(Clip(made)) }) { Chain = chain }));
            SfxPlayer player = Player(made, SfxLibrary.Create(new() { VoiceCount = 2 }));
            if (loseFirstVoice)
            {
                made.DestroyNow(made.Track(player.GetMonitorSource(0).gameObject));
            }

            Assert.That(player.Warm(cue), Is.True, "the pool warms what the library lists; a reference cue needs this call");

            IReadOnlyList<AudioFilterHost> hosts = player.GetComponentsInChildren<AudioFilterHost>();
            Assert.That(hosts.Count, Is.EqualTo(loseFirstVoice ? 1 : 2));
            for (int index = 0; index < hosts.Count; ++index)
            {
                Assert.That(hosts[index].IsPrepared(chain), Is.True, "every voice is ready before the first play");
            }

            Assert.That(player.Play(cue), Is.True);
        }

        [Test]
        public void ACueWithAGraphRunsItsBranchThroughItsVoice()
        {
            using MadeObjects made = new();
            DspGraphAsset graph = Graph(made, made.Track(DspBitCrusherAsset.Create(new DspBitCrusherOptions { Bits = 1 })));
            SfxCue cue = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(Clip(made)) }) { Graph = graph }));
            SfxPlayer player = Player(made, SfxLibrary.Create(new(cue) { VoiceCount = 1 }));
            AudioFilterHost host = SyntheticVoiceHost(player);
            Assert.That(player.Play(cue), Is.True);
            Assert.That(host.Graph == graph);
            Assert.That(host.LiveGraph != null);
            Assert.That(host.LiveGraph.IsPrepared, Is.True, "an unprepared graph would pass the block through");

            float[] block = Quiet(0.3f, host.ChannelCount * 4);
            host.ProcessBuffer(block, host.ChannelCount);

            Assert.That(Peak(block), Is.EqualTo(1f).Within(0.0001f), "one bit keeps only the ends of the range, so 0.3 leaves as 1");
            Assert.That(host.SkippedBlocks, Is.Zero);
        }

        [Test]
        public void AHostReportsTheDelayItsGraphAdds()
        {
            using MadeObjects made = new();
            AudioFilterHost host = made.Track(new GameObject("host")).AddComponent<AudioFilterHost>();
            host.Graph = Graph(made, made.Track(DspLimiterAsset.Create(new DspLimiterOptions { LookaheadSeconds = 0.005f })));

            Assert.That(host.LiveGraph != null);
            Assert.That(host.LiveGraph.IsPrepared, Is.True, "only a prepared graph reports a delay");
            Assert.That(host.LatencySamples, Is.EqualTo(Mathf.RoundToInt(0.005f * OutputSampleRate())));
        }

        [Test]
        public void ACueWithNoGraphLeavesTheVoiceUnbranched()
        {
            using MadeObjects made = new();
            DspGraphAsset graph = Graph(made, made.Track(DspDistortionAsset.Create(DspDistortionOptions.Default)));
            SfxCue branched = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(Clip(made)) }) { Graph = graph, Priority = SfxPriority.Low }));
            SfxCue bare = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(Clip(made)) }) { Priority = SfxPriority.High }));
            SfxPlayer player = Player(made, SfxLibrary.Create(new(branched, bare) { VoiceCount = 1 }));
            Assert.That(player.Play(branched), Is.True);
            AudioFilterHost host = HostOf(player);

            Assert.That(player.Play(bare), Is.True, "the higher cue takes the one voice");

            Assert.That(host.LiveGraph == null, Is.True, "a cue with no graph must not keep the last cue's graph");
        }

        [Test]
        public void EachVoiceHoldsItsOwnGraphAndTheListedOnesArePrepared()
        {
            using MadeObjects made = new();
            DspGraphAsset graph = Graph(made, made.Track(DspBitCrusherAsset.Create(new DspBitCrusherOptions { Bits = 4 })));
            SfxCue cue = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(Clip(made)) }) { Graph = graph, MinimumIntervalSeconds = 0f }));
            SfxPlayer player = Player(made, SfxLibrary.Create(new(cue) { VoiceCount = 2 }));
            IReadOnlyList<AudioFilterHost> hosts = player.GetComponentsInChildren<AudioFilterHost>();
            Assert.That(hosts[0].IsPrepared(graph), Is.True, "a listed cue's graph is prepared with the pool, so its first play allocates nothing");

            Assert.That(player.Play(cue), Is.True);
            Assert.That(player.Play(cue), Is.True);

            Assert.That(ReferenceEquals(hosts[0].LiveGraph, hosts[1].LiveGraph), Is.False, "two voices must not share a graph's buffers");
        }

        [Test]
        public void AGameCanWarmAReferenceCuesGraphBeforePlayingIt()
        {
            using MadeObjects made = new();
            DspGraphAsset graph = Graph(made, made.Track(DspDistortionAsset.Create(new DspDistortionOptions { Drive = 4f })));
            SfxCue cue = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(Clip(made)) }) { Graph = graph }));
            SfxPlayer player = Player(made, SfxLibrary.Create(new() { VoiceCount = 2 }));

            Assert.That(player.Warm(cue), Is.True, "the pool warms what the library lists; a reference cue needs this call");

            IReadOnlyList<AudioFilterHost> hosts = player.GetComponentsInChildren<AudioFilterHost>();
            for (int index = 0; index < hosts.Count; ++index)
            {
                Assert.That(hosts[index].IsPrepared(graph), Is.True, "every voice is ready before the first play");
            }

            Assert.That(player.Play(cue), Is.True);
            Assert.That(HostOf(player).LiveGraph != null);
            Assert.That(HostOf(player).LiveGraph.IsPrepared, Is.True);
        }

        [Test]
        public void AMusicTrackPreparesItsGraphOnItsVoice()
        {
            using MadeObjects made = new();
            DspGraphAsset graph = Graph(made, made.Track(DspBitCrusherAsset.Create(new DspBitCrusherOptions { Bits = 1 })));
            MusicTrack track = made.Track(MusicTrack.Create(new MusicTrackOptions(Clip(made)) { Graph = graph }));
            MusicPlayer player = made.Track(new GameObject("music")).AddComponent<MusicPlayer>();
            player.Library = made.Track(MusicLibrary.Create(new(track) { FadeInSeconds = 0f, FadeOutSeconds = 0f }));

            player.Play(track);

            AudioFilterHost host = player.GetComponentInChildren<AudioFilterHost>();
            Assert.That(host != null);
            Assert.That(host.Graph == graph);
            Assert.That(host.LiveGraph?.IsPrepared, Is.True, "the music voice prepares the selected graph");

            // Music creates its hosts as it starts playback. Render its selected graph on a host without a source.
            AudioFilterHost synthetic = Host(made, null);
            synthetic.Graph = host.Graph;
            float[] block = Quiet(0.3f, synthetic.ChannelCount * 4);
            synthetic.ProcessBuffer(block, synthetic.ChannelCount);
            Assert.That(Peak(block), Is.EqualTo(1f).Within(0.0001f), "the selected graph runs the track's effect");
        }

        [Test]
        public void ATriggerKnobOfAModuleStartsItsSourceAtEachPlayThroughAGraph()
        {
            using MadeObjects made = new();
            DspEnvelopeAsset envelope = made.Track(
                DspEnvelopeAsset.Create(
                    new DspEnvelopeOptions
                    {
                        AttackSeconds = 0f,
                        DecaySeconds = 0f,
                        SustainLevel = 0.5f,
                        ReleaseSeconds = 0f,
                        HoldSeconds = 0.0001f,
                    }
                )
            );
            DspGraphAsset hit = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[] { DspGraphNode.ForSource("envelope", envelope) },
                        OutputNode = "envelope",
                        ExposedKnobs = new[] { new DspExposedKnob("start", new("envelope", "trigger"), 0f, 0f, 1f) },
                    }
                )
            );
            DspGraphAsset graph = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[] { new DspGraphNode("in", null), DspGraphNode.ForModule("hit", hit, new[] { new DspKnobValue("start", 1f) }), new DspGraphNode("out", null) },
                        Edges = new[] { new DspGraphEdge("in", "out"), new DspGraphEdge("hit", "out") },
                        InputNode = "in",
                        OutputNode = "out",
                    }
                )
            );
            AudioFilterHost host = Host(made, null);
            host.Graph = graph;
            int channels = host.ChannelCount;
            for (int play = 0; play < 3; ++play)
            {
                float[] start = new float[64 * channels];
                host.ProcessBuffer(start, channels);
                Assert.That(start[0], Is.EqualTo(1f), $"play {play}");

                float[] rest = new float[64 * channels];
                host.ProcessBuffer(rest, channels);
                Assert.That(Peak(rest), Is.Zero, $"play {play} starts its source once");
                host.RestartEffects();
            }
        }

        [Test]
        public void AHostCountsABlockNoPreparedGraphRan()
        {
            using MadeObjects made = new();
            DspGraphAsset broken = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[] { new DspGraphNode("in", null), new DspGraphNode("out", null) },
                        Edges = new[] { new DspGraphEdge("in", "nowhere") },
                        InputNode = "in",
                        OutputNode = "out",
                    }
                )
            );
            AudioFilterHost host = made.Track(new GameObject("host")).AddComponent<AudioFilterHost>();
            host.Graph = broken;
            float[] block = Quiet(0.3f, host.ChannelCount * 4);

            host.OnAudioFilterRead(block, host.ChannelCount);

            Assert.That(Peak(block), Is.EqualTo(0.3f).Within(0.0001f), "a graph that cannot build never touches the block");
            Assert.That(host.SkippedBlocks, Is.EqualTo(1), "a bypass nobody counts is the failure this package rejects");
        }

        [Test]
        public void ANewPlayClearsEveryBlockShapeItPrepared()
        {
            using MadeObjects made = new();
            // A slow release keeps the last play's gain long enough to see it if the other prepared width survives.
            DspEffectAsset held = made.Track(
                DspLimiterAsset.Create(
                    new DspLimiterOptions
                    {
                        CeilingDecibels = -6f,
                        LookaheadSeconds = 0f,
                        ReleaseSeconds = 10f,
                    }
                )
            );
            DspChainAsset chain = Chain(made, held);
            DspGraphAsset graph = Graph(made, held);
            SfxCue cue = made.Track(
                SfxCue.Create(
                    new SfxCueOptions(new[] { new SfxVariant(Clip(made)) })
                    {
                        Graph = graph,
                        MinimumIntervalSeconds = 0f,
                        Chain = chain,
                    }
                )
            );
            SfxPlayer player = Player(made, SfxLibrary.Create(new(cue) { VoiceCount = 1 }));
            AudioFilterHost host = SyntheticVoiceHost(player);
            Assert.That(player.Play(cue), Is.True);
            Assume.That(1 < host.ChannelCount, "the voice needs two prepared widths to show a stale one");

            host.ProcessBuffer(FullScale(16), 1);
            player.StopAll();
            Assert.That(player.Play(cue), Is.True, "the pool holds one voice, so this is the same voice");
            host.ProcessBuffer(Quiet(0.1f, host.ChannelCount * 16), host.ChannelCount);
            float[] mono = Quiet(0.1f, 16);
            host.ProcessBuffer(mono, 1);

            Assert.That(Peak(mono), Is.EqualTo(0.1f).Within(0.001f), "a new play clears every width, not only the one its first block used");
        }

        [TestCase(false)]
        [TestCase(true)]
        public void AReentrantFactorySelectionWinsOnHostAndListener(bool clearToNull)
        {
            using MadeObjects made = new();
            CallbackGainAsset secondAsset = made.Track(ScriptableObject.CreateInstance<CallbackGainAsset>());
            secondAsset.Gain = 0.75f;
            DspChainAsset secondChain = Chain(made, secondAsset);
            DspGraphAsset secondGraph = Graph(made, secondAsset);

            CallbackGainAsset firstAsset = made.Track(ScriptableObject.CreateInstance<CallbackGainAsset>());
            firstAsset.Gain = 0.5f;
            DspChainAsset firstChain = Chain(made, firstAsset);
            DspGraphAsset firstGraph = Graph(made, firstAsset);

            AudioFilterHost host = Host(made, null);
            bool switched = false;
            firstAsset.OnCreate = () =>
            {
                if (!switched)
                {
                    switched = true;
                    host.Chain = clearToNull ? null : secondChain;
                }
            };
            host.Chain = firstChain;
            Assert.That(host.Chain == (clearToNull ? null : secondChain), Is.True);
            float[] block = FullScale(host.ChannelCount * 4);
            host.ProcessBuffer(block, host.ChannelCount);
            Assert.That(block[0], Is.EqualTo(clearToNull ? 1f : 0.75f).Within(0.0001f));

            AudioFilterHost busHost = Host(made, null);
            switched = false;
            firstAsset.OnCreate = () =>
            {
                if (!switched)
                {
                    switched = true;
                    busHost.BusChain = clearToNull ? null : secondChain;
                }
            };
            busHost.BusChain = firstChain;
            Assert.That(busHost.BusChain == (clearToNull ? null : secondChain), Is.True);
            block = FullScale(busHost.ChannelCount * 4);
            busHost.ProcessBuffer(block, busHost.ChannelCount);
            Assert.That(block[0], Is.EqualTo(clearToNull ? 1f : 0.75f).Within(0.0001f));

            AudioFilterHost graphHost = Host(made, null);
            switched = false;
            firstAsset.OnCreate = () =>
            {
                if (!switched)
                {
                    switched = true;
                    graphHost.Graph = clearToNull ? null : secondGraph;
                }
            };
            graphHost.Graph = firstGraph;
            Assert.That(graphHost.Graph == (clearToNull ? null : secondGraph), Is.True);
            block = FullScale(graphHost.ChannelCount * 4);
            graphHost.ProcessBuffer(block, graphHost.ChannelCount);
            Assert.That(block[0], Is.EqualTo(clearToNull ? 1f : 0.75f).Within(0.0001f));

            AudioMixBus mixBus = made.Track(new GameObject("listener")).AddComponent<AudioMixBus>();
            switched = false;
            firstAsset.OnCreate = () =>
            {
                if (!switched)
                {
                    switched = true;
                    mixBus.Chain = clearToNull ? null : secondChain;
                }
            };
            mixBus.Chain = firstChain;
            Assert.That(mixBus.Chain == (clearToNull ? null : secondChain), Is.True);
            block = FullScale(mixBus.ChannelCount * 4);
            mixBus.ProcessBuffer(block, mixBus.ChannelCount);
            Assert.That(block[0], Is.EqualTo(clearToNull ? 1f : 0.75f).Within(0.0001f));
        }

        [Test]
        public void ADeviceRefreshDuringEffectSetupRebuildsHostAndListener()
        {
            using MadeObjects made = new();
            CallbackGainAsset effectAsset = made.Track(ScriptableObject.CreateInstance<CallbackGainAsset>());
            DspChainAsset chain = Chain(made, effectAsset);
            DspGraphAsset graph = Graph(made, effectAsset);

            AudioFilterHost host = Host(made, null);
            int calls = 0;
            effectAsset.Gain = 0.5f;
            effectAsset.OnCreate = () =>
            {
                if (++calls == 1)
                {
                    effectAsset.Gain = 0.25f;
                    host.OnAudioConfigurationChanged(deviceChanged: true);
                }
            };
            host.Chain = chain;
            Assert.That(host.Chain == chain, Is.True);
            Assert.That(host.ChannelCount < calls, Is.True);
            float[] block = FullScale(host.ChannelCount * 4);
            host.ProcessBuffer(block, host.ChannelCount);
            Assert.That(block[0], Is.EqualTo(0.25f).Within(0.0001f));

            AudioFilterHost graphHost = Host(made, null);
            calls = 0;
            effectAsset.Gain = 0.5f;
            effectAsset.OnCreate = () =>
            {
                if (++calls == 1)
                {
                    effectAsset.Gain = 0.25f;
                    graphHost.OnAudioConfigurationChanged(deviceChanged: true);
                }
            };
            graphHost.Graph = graph;
            Assert.That(graphHost.Graph == graph, Is.True);
            Assert.That(graphHost.ChannelCount < calls, Is.True);
            block = FullScale(graphHost.ChannelCount * 4);
            graphHost.ProcessBuffer(block, graphHost.ChannelCount);
            Assert.That(block[0], Is.EqualTo(0.25f).Within(0.0001f));

            AudioMixBus mixBus = made.Track(new GameObject("listener-refresh")).AddComponent<AudioMixBus>();
            calls = 0;
            effectAsset.Gain = 0.5f;
            effectAsset.OnCreate = () =>
            {
                if (++calls == 1)
                {
                    effectAsset.Gain = 0.25f;
                    mixBus.OnAudioConfigurationChanged(deviceChanged: true);
                }
            };
            mixBus.Chain = chain;
            Assert.That(mixBus.Chain == chain, Is.True);
            Assert.That(mixBus.ChannelCount < calls, Is.True);
            block = FullScale(mixBus.ChannelCount * 4);
            mixBus.ProcessBuffer(block, mixBus.ChannelCount);
            Assert.That(block[0], Is.EqualTo(0.25f).Within(0.0001f));
        }

        [Test]
        public void AFailedReplacementAfterDeviceRefreshKeepsThePreviousStageRunning()
        {
            using MadeObjects made = new();
            CallbackGainAsset keptAsset = made.Track(ScriptableObject.CreateInstance<CallbackGainAsset>());
            keptAsset.Gain = 0.5f;
            DspChainAsset keptChain = Chain(made, keptAsset);
            DspGraphAsset keptGraph = Graph(made, keptAsset);

            CallbackGainAsset failingAsset = made.Track(ScriptableObject.CreateInstance<CallbackGainAsset>());
            DspChainAsset failingChain = Chain(made, failingAsset);
            DspGraphAsset failingGraph = Graph(made, failingAsset);

            AudioFilterHost host = Host(made, keptChain);
            failingAsset.OnCreate = () =>
            {
                host.OnAudioConfigurationChanged(deviceChanged: true);
                throw new InvalidOperationException("replacement failed");
            };
            Assert.Throws<InvalidOperationException>(() => host.Chain = failingChain);
            Assert.That(host.Chain == keptChain, Is.True);
            float[] block = FullScale(host.ChannelCount * 4);
            host.ProcessBuffer(block, host.ChannelCount);
            Assert.That(block[0], Is.EqualTo(0.5f).Within(0.0001f));

            AudioFilterHost graphHost = Host(made, null);
            graphHost.Graph = keptGraph;
            failingAsset.OnCreate = () =>
            {
                graphHost.OnAudioConfigurationChanged(deviceChanged: true);
                throw new InvalidOperationException("graph replacement failed");
            };
            Assert.Throws<InvalidOperationException>(() => graphHost.Graph = failingGraph);
            Assert.That(graphHost.Graph == keptGraph, Is.True);
            block = FullScale(graphHost.ChannelCount * 4);
            graphHost.ProcessBuffer(block, graphHost.ChannelCount);
            Assert.That(block[0], Is.EqualTo(0.5f).Within(0.0001f));

            AudioMixBus mixBus = made.Track(new GameObject("listener-recovery")).AddComponent<AudioMixBus>();
            mixBus.Chain = keptChain;
            failingAsset.OnCreate = () =>
            {
                mixBus.OnAudioConfigurationChanged(deviceChanged: true);
                throw new InvalidOperationException("bus replacement failed");
            };
            Assert.Throws<InvalidOperationException>(() => mixBus.Chain = failingChain);
            Assert.That(mixBus.Chain == keptChain, Is.True);
            block = FullScale(mixBus.ChannelCount * 4);
            mixBus.ProcessBuffer(block, mixBus.ChannelCount);
            Assert.That(block[0], Is.EqualTo(0.5f).Within(0.0001f));
        }

        [Test]
        public void ADestroyedEffectAssetDuringSetupIsNotCachedOrPublished()
        {
            using MadeObjects made = new();
            CallbackGainAsset doomedAsset = made.Track(ScriptableObject.CreateInstance<CallbackGainAsset>());
            doomedAsset.Gain = 0.25f;
            DspChainAsset doomedChain = Chain(made, doomedAsset);
            DspGraphAsset doomedGraph = Graph(made, doomedAsset);

            AudioFilterHost host = Host(made, null);
            doomedAsset.OnCreate = () =>
            {
                if (doomedChain != null)
                {
                    made.DestroyNow(doomedChain);
                }
            };
            host.Chain = doomedChain;
            Assert.That(host.Chain == null, Is.True);
            Assert.That(host.LiveChain == null, Is.True);

            AudioFilterHost graphHost = Host(made, null);
            doomedAsset.OnCreate = () =>
            {
                if (doomedGraph != null)
                {
                    made.DestroyNow(doomedGraph);
                }
            };
            graphHost.Graph = doomedGraph;
            Assert.That(graphHost.Graph == null, Is.True);
            Assert.That(graphHost.LiveGraph == null, Is.True);

            DspChainAsset doomedBusChain = Chain(made, doomedAsset);
            AudioMixBus mixBus = made.Track(new GameObject("listener-destroyed")).AddComponent<AudioMixBus>();
            doomedAsset.OnCreate = () =>
            {
                if (doomedBusChain != null)
                {
                    made.DestroyNow(doomedBusChain);
                }
            };
            mixBus.Chain = doomedBusChain;
            Assert.That(mixBus.Chain == null, Is.True);
            Assert.That(mixBus.LiveChain == null, Is.True);
        }

        [Test]
        public void DspVoicePoolWarmupReducesInstancesOnMultiCueLibraries()
        {
            using MadeObjects made = new();
            const int Voices = 16;
            const int CueCount = 20;
            AudioClip clip = Clip(made);
            SfxCue[] chainCues = new SfxCue[CueCount];
            DspChainAsset[] chains = new DspChainAsset[CueCount];
            for (int index = 0; index < CueCount; ++index)
            {
                DspChainAsset chain = Chain(
                    made,
                    made.Track(
                        DspDelayAsset.Create(
                            new DspDelayOptions
                            {
                                DelaySeconds = 0.1f,
                                Feedback = 0.2f,
                                EchoLevel = 0.4f,
                            }
                        )
                    ),
                    made.Track(DspLimiterAsset.Create(DspLimiterOptions.Default))
                );
                chains[index] = chain;
                chainCues[index] = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(clip) }) { MinimumIntervalSeconds = 0f, Chain = chain }));
            }

            SfxPlayer chainPlayer = Player(made, SfxLibrary.Create(new(chainCues) { VoiceCount = Voices }));
            int channelCount = chainPlayer.DspPool.ChannelCount;
            Assert.That(channelCount, Is.GreaterThan(0));
            Assert.That(chainPlayer.DspPool.PreparedChainSlotCount, Is.EqualTo(CueCount * 2), "multi-cue warmup must pool 2 slots per cue rather than VoiceCount per cue");
            Assert.That(chainPlayer.DspPool.PreparedChainInstanceCount, Is.EqualTo(CueCount * 2 * channelCount));
            Assert.That(chainPlayer.DspPool.PreparedChainInstanceCount, Is.LessThan(Voices * CueCount * channelCount));

            AudioFilterHost chainHost = HostOf(chainPlayer);
            foreach (DspChainAsset chain in chains)
            {
                Assert.That(chainHost.IsPrepared(chain), Is.True);
                Assert.That(chainPlayer.DspPool.GetPreparedSlotCount(chain), Is.EqualTo(2));
            }

            SfxCue[] graphCues = new SfxCue[CueCount];
            DspGraphAsset[] graphs = new DspGraphAsset[CueCount];
            for (int index = 0; index < CueCount; ++index)
            {
                DspGraphAsset graph = Graph(made, made.Track(DspDistortionAsset.Create(new DspDistortionOptions { Drive = 2f })));
                graphs[index] = graph;
                graphCues[index] = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(clip) }) { Graph = graph, MinimumIntervalSeconds = 0f }));
            }

            SfxPlayer graphPlayer = Player(made, SfxLibrary.Create(new(graphCues) { VoiceCount = Voices }));
            Assert.That(graphPlayer.DspPool.PreparedGraphSlotCount, Is.EqualTo(CueCount * 2));
            Assert.That(graphPlayer.DspPool.PreparedGraphInstanceCount, Is.EqualTo(CueCount * 2 * graphPlayer.DspPool.ChannelCount));

            AudioFilterHost graphHost = HostOf(graphPlayer);
            foreach (DspGraphAsset graph in graphs)
            {
                Assert.That(graphHost.IsPrepared(graph), Is.True);
                Assert.That(graphPlayer.DspPool.GetPreparedSlotCount(graph), Is.EqualTo(2));
            }
        }

        [Test]
        public void WarmChainAndWarmGraphRespectVoiceCountAndValidation()
        {
            using MadeObjects made = new();
            DspChainAsset chain = Chain(made, made.Track(DspDistortionAsset.Create(new DspDistortionOptions { Drive = 3f })));
            DspGraphAsset graph = Graph(made, made.Track(DspBitCrusherAsset.Create(new DspBitCrusherOptions { Bits = 4 })));
            SfxPlayer unready = made.Track(new GameObject("unready-sfx")).AddComponent<SfxPlayer>();

            Assert.That(unready.Warm((DspChainAsset)null), Is.False);
            Assert.That(unready.Warm((DspGraphAsset)null), Is.False);
            Assert.That(unready.Warm(chain), Is.False, "no voices exist before assigning a library");
            Assert.That(unready.Warm(graph), Is.False, "no voices exist before assigning a library");

            SfxLibrary library = SfxLibrary.Create(new() { VoiceCount = 6 });
            SfxPlayer player = Player(made, library);
            Assert.That(player.Warm(chain, -1), Is.False);
            Assert.That(player.Warm(graph, -1), Is.False);

            Assert.That(player.Warm(chain, 3), Is.True);
            Assert.That(player.DspPool.GetPreparedSlotCount(chain), Is.EqualTo(3));
            Assert.That(player.Warm(chain, 1), Is.True);
            Assert.That(player.DspPool.GetPreparedSlotCount(chain), Is.EqualTo(3), "Warm must never shrink already prepared slots");
            Assert.That(player.Warm(chain), Is.True);
            Assert.That(player.DspPool.GetPreparedSlotCount(chain), Is.EqualTo(6), "default voiceCount 0 warms every live voice");

            Assert.That(player.Warm(graph, 2), Is.True);
            Assert.That(player.DspPool.GetPreparedSlotCount(graph), Is.EqualTo(2));
            Assert.That(player.Warm(graph), Is.True);
            Assert.That(player.DspPool.GetPreparedSlotCount(graph), Is.EqualTo(6));

            // Reentrant Warm, library swap during Warm, and destroyed asset during Warm all return false cleanly.
            CallbackGainAsset reentrantEffect = made.Track(ScriptableObject.CreateInstance<CallbackGainAsset>());
            DspChainAsset reentrantChain = Chain(made, reentrantEffect);
            bool nestedWarmReturned = true;
            reentrantEffect.OnCreate = () =>
            {
                nestedWarmReturned = player.Warm(chain, 1);
            };
            Assert.That(player.Warm(reentrantChain, 1), Is.True);
            Assert.That(nestedWarmReturned, Is.False, "reentrant Warm inside a factory must be refused");

            CallbackGainAsset swapEffect = made.Track(ScriptableObject.CreateInstance<CallbackGainAsset>());
            DspChainAsset swapChain = Chain(made, swapEffect);
            bool swapped = false;
            swapEffect.OnCreate = () =>
            {
                if (!swapped)
                {
                    swapped = true;
                    player.Library = library;
                }
            };
            Assert.That(player.Warm(swapChain, 1), Is.False, "replacing the library during Warm invalidates the warmed pool");

            CallbackGainAsset destroyEffect = made.Track(ScriptableObject.CreateInstance<CallbackGainAsset>());
            DspChainAsset doomedChain = Chain(made, destroyEffect);
            destroyEffect.OnCreate = () =>
            {
                if (doomedChain != null)
                {
                    made.DestroyNow(doomedChain);
                }
            };
            Assert.That(player.Warm(doomedChain, 1), Is.False);
            Assert.That(player.DspPool.IsPrepared(doomedChain), Is.False);
        }

        [Test]
        public void ConcurrentProcessBufferPreventsLendingInFlightChainAndGraphSlots()
        {
            using MadeObjects made = new();
            using ManualResetEventSlim entered = new(false);
            using ManualResetEventSlim release = new(false);

            BlockingGainAsset chainBlockingAsset = made.Track(ScriptableObject.CreateInstance<BlockingGainAsset>());
            chainBlockingAsset.Entered = entered;
            chainBlockingAsset.Release = release;
            DspChainAsset chain = Chain(made, chainBlockingAsset);

            BlockingGainAsset graphBlockingAsset = made.Track(ScriptableObject.CreateInstance<BlockingGainAsset>());
            DspGraphAsset graph = Graph(made, graphBlockingAsset);

            SfxCue cue = made.Track(
                SfxCue.Create(
                    new SfxCueOptions(new[] { new SfxVariant(Clip(made)) })
                    {
                        Graph = graph,
                        Loop = true,
                        Chain = chain,
                    }
                )
            );
            SfxPlayer player = Player(made, SfxLibrary.Create(new(cue) { VoiceCount = 2, LoopingVoiceLimit = 2 }));
            AudioFilterHost[] hosts = player.GetComponentsInChildren<AudioFilterHost>();
            Assert.That(hosts.Length, Is.EqualTo(2));
            foreach (AudioFilterHost host in hosts)
            {
                host.enabled = false;
            }

            Assert.That(player.DspPool.GetPreparedSlotCount(chain), Is.EqualTo(2));
            Assert.That(player.DspPool.GetPreparedSlotCount(graph), Is.EqualTo(2));

            Assert.That(player.TryPlayLooping(cue, out SfxVoiceHandle firstLoop), Is.True);
            AudioFilterHost firstHost = hosts[firstLoop.voice];
            DspChain firstLiveChain = firstHost.LiveChain;
            DspGraph firstLiveGraph = firstHost.LiveGraph;
            Assert.That(firstLiveChain != null && firstLiveGraph != null, Is.True);

            int width = firstHost.ChannelCount;
            float[] block = FullScale(width * 32);
            Task audioBlock = Task.Run(() => firstHost.ProcessBuffer(block, width));
            try
            {
                Assert.That(entered.Wait(TimeSpan.FromSeconds(5)), Is.True, "background ProcessBuffer must enter the first slot");

                // Stop voice 0 while ProcessBuffer is still in flight on slot 0.
                Assert.That(player.Stop(firstLoop), Is.True);
                Assert.That(firstHost.LiveChain == null, Is.True);
                Assert.That(firstHost.LiveGraph == null, Is.True);

                // Starting a new voice must skip busy slot 0 and lend slot 1 instead.
                Assert.That(player.TryPlayLooping(cue, out SfxVoiceHandle secondLoop), Is.True);
                AudioFilterHost secondHost = hosts[secondLoop.voice];
                Assert.That(secondHost.LiveChain != null, Is.True);
                Assert.That(secondHost.LiveGraph != null, Is.True);
                Assert.That(ReferenceEquals(firstLiveChain, secondHost.LiveChain), Is.False, "TryRent must not lend a chain slot while an audio block is in flight");
                Assert.That(ReferenceEquals(firstLiveGraph, secondHost.LiveGraph), Is.False, "TryRent must not lend a graph slot while an audio block is in flight");
                Assert.That(player.DspPool.GetPreparedSlotCount(chain), Is.EqualTo(2), "second pre-warmed slot must serve the concurrent play without allocating a third");
                Assert.That(player.DspPool.GetPreparedSlotCount(graph), Is.EqualTo(2));

                release.Set();
                Assert.That(audioBlock.Wait(TimeSpan.FromSeconds(5)), Is.True);

                // Once the first audio block completes, slot 0 is free and reusable without creating a third slot.
                chainBlockingAsset.Entered = null;
                chainBlockingAsset.Release = null;
                Assert.That(player.TryPlayLooping(cue, out SfxVoiceHandle thirdLoop), Is.True);
                Assert.That(ReferenceEquals(firstLiveChain, hosts[thirdLoop.voice].LiveChain), Is.True, "slot 0 must be reused once its audio block finishes");
                Assert.That(player.DspPool.GetPreparedSlotCount(chain), Is.EqualTo(2));
                Assert.That(player.DspPool.GetPreparedSlotCount(graph), Is.EqualTo(2));

                Assert.That(player.Stop(secondLoop), Is.True);
                Assert.That(player.Stop(thirdLoop), Is.True);
                Assert.That(player.DspPool.LentCount, Is.Zero);
            }
            finally
            {
                release.Set();
                _ = audioBlock.Wait(TimeSpan.FromSeconds(5));
                player.StopAll();
            }
        }

        [Test]
        public void ReleasedPooledSlotClearsDelayLinesAcrossWidthsBeforeAnotherVoiceReusesIt()
        {
            using MadeObjects made = new();
            DspEffectAsset held = made.Track(
                DspLimiterAsset.Create(
                    new DspLimiterOptions
                    {
                        CeilingDecibels = -6f,
                        LookaheadSeconds = 0f,
                        ReleaseSeconds = 10f,
                    }
                )
            );
            DspEffectAsset delay = made.Track(
                DspDelayAsset.Create(
                    new DspDelayOptions
                    {
                        DelaySeconds = DspDelay.MinimumDelaySeconds,
                        Feedback = 0f,
                        EchoLevel = 0.5f,
                    }
                )
            );
            DspChainAsset chain = Chain(made, held, delay);
            DspGraphAsset graph = Graph(made, held, delay);
            SfxCue cue = made.Track(
                SfxCue.Create(
                    new SfxCueOptions(new[] { new SfxVariant(Clip(made)) })
                    {
                        Graph = graph,
                        Loop = true,
                        Chain = chain,
                    }
                )
            );
            SfxPlayer player = Player(made, SfxLibrary.Create(new() { VoiceCount = 2, LoopingVoiceLimit = 2 }));
            AudioFilterHost[] hosts = player.GetComponentsInChildren<AudioFilterHost>();
            foreach (AudioFilterHost host in hosts)
            {
                host.enabled = false;
            }

            Assume.That(1 < hosts[0].ChannelCount, "two prepared widths are required to verify multi-shape reset");
            Assert.That(player.Warm(chain, 1), Is.True);
            Assert.That(player.Warm(graph, 1), Is.True);

            int delayFrames = Math.Max(1, (int)Math.Round((double)DspDelay.MinimumDelaySeconds * OutputSampleRate(), MidpointRounding.AwayFromZero));
            int width = hosts[0].ChannelCount;

            Assert.That(player.TryPlayLooping(cue, out SfxVoiceHandle first), Is.True);
            AudioFilterHost firstHost = hosts[first.voice];
            DspChain rentedChain = firstHost.LiveChain;
            DspGraph rentedGraph = firstHost.LiveGraph;
            firstHost.ProcessBuffer(FullScale(delayFrames), 1);
            firstHost.ProcessBuffer(FullScale(width * delayFrames), width);
            Assert.That(player.Stop(first), Is.True);

            Assert.That(player.TryPlayLooping(cue, out SfxVoiceHandle second), Is.True);
            Assert.That(second.voice, Is.Not.EqualTo(first.voice), "round-robin moves to the second voice");
            AudioFilterHost secondHost = hosts[second.voice];
            Assert.That(ReferenceEquals(rentedChain, secondHost.LiveChain), Is.True, "the second voice must reuse the single pooled chain slot");
            Assert.That(ReferenceEquals(rentedGraph, secondHost.LiveGraph), Is.True, "the second voice must reuse the single pooled graph slot");

            float[] stereo = Quiet(0.1f, width * delayFrames);
            secondHost.ProcessBuffer(stereo, width);
            Assert.That(Peak(stereo), Is.EqualTo(0.1f).Within(0.001f), "reused pooled slots must clear stereo delay and envelope history");

            float[] mono = Quiet(0.1f, delayFrames);
            secondHost.ProcessBuffer(mono, 1);
            Assert.That(Peak(mono), Is.EqualTo(0.1f).Within(0.001f), "reused pooled slots must clear mono delay and envelope history");
            Assert.That(player.Stop(second), Is.True);
        }

        [Test]
        public void FinishedOneShotVoicesReclaimPooledDspSlotsOnDemand()
        {
            using MadeObjects made = new();
            DspChainAsset chain = Chain(made, made.Track(DspDistortionAsset.Create(new DspDistortionOptions { Drive = 2f })));
            SfxCue cue = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(Clip(made)) }) { MinimumIntervalSeconds = 0f, Chain = chain }));
            SfxPlayer player = Player(made, SfxLibrary.Create(new() { VoiceCount = 2 }));
            Assert.That(player.Warm(chain, 1), Is.True);

            Assert.That(player.Play(cue), Is.True);
            Assert.That(player.DspPool.LentCount, Is.EqualTo(1));
            player.GetMonitorSource(0).Stop();

            // Playing again moves round-robin to voice 1 and must reclaim idle voice 0's slot rather than allocating a second.
            Assert.That(player.Play(cue), Is.True);
            Assert.That(player.DspPool.GetPreparedSlotCount(chain), Is.EqualTo(1));
            Assert.That(player.DspPool.LentCount, Is.EqualTo(1));
            player.StopAll();
            Assert.That(player.DspPool.LentCount, Is.Zero);
        }

        [Test]
        public void DeviceChangeRepreparesBothActiveAndIdlePooledSlots()
        {
            using MadeObjects made = new();
            CallbackGainAsset activeChainEffect = made.Track(ScriptableObject.CreateInstance<CallbackGainAsset>());
            activeChainEffect.Gain = 0.5f;
            DspChainAsset activeChain = Chain(made, activeChainEffect);

            CallbackGainAsset activeGraphEffect = made.Track(ScriptableObject.CreateInstance<CallbackGainAsset>());
            activeGraphEffect.Gain = 0.5f;
            DspGraphAsset activeGraph = Graph(made, activeGraphEffect);

            CallbackGainAsset idleChainEffect = made.Track(ScriptableObject.CreateInstance<CallbackGainAsset>());
            idleChainEffect.Gain = 0.8f;
            DspChainAsset idleChain = Chain(made, idleChainEffect);

            CallbackGainAsset idleGraphEffect = made.Track(ScriptableObject.CreateInstance<CallbackGainAsset>());
            idleGraphEffect.Gain = 0.8f;
            DspGraphAsset idleGraph = Graph(made, idleGraphEffect);

            SfxCue activeCue = made.Track(
                SfxCue.Create(
                    new SfxCueOptions(new[] { new SfxVariant(Clip(made)) })
                    {
                        Graph = activeGraph,
                        Loop = true,
                        Chain = activeChain,
                    }
                )
            );
            SfxCue idleCue = made.Track(
                SfxCue.Create(
                    new SfxCueOptions(new[] { new SfxVariant(Clip(made)) })
                    {
                        Graph = idleGraph,
                        Loop = true,
                        Chain = idleChain,
                    }
                )
            );

            SfxPlayer player = Player(made, SfxLibrary.Create(new(activeCue) { VoiceCount = 2, LoopingVoiceLimit = 2 }));
            AudioFilterHost[] hosts = player.GetComponentsInChildren<AudioFilterHost>();
            foreach (AudioFilterHost host in hosts)
            {
                host.enabled = false;
            }

            Assert.That(player.Warm(idleChain, 2), Is.True);
            Assert.That(player.Warm(idleGraph, 2), Is.True);

            Assert.That(player.TryPlayLooping(activeCue, out SfxVoiceHandle activeLoop), Is.True);
            AudioFilterHost activeHost = hosts[activeLoop.voice];
            DspChain oldChain = activeHost.LiveChain;
            DspGraph oldGraph = activeHost.LiveGraph;

            float[] beforeBlock = FullScale(activeHost.ChannelCount * 4);
            activeHost.ProcessBuffer(beforeBlock, activeHost.ChannelCount);
            Assert.That(beforeBlock[0], Is.EqualTo(0.25f).Within(0.0001f), "0.5 chain x 0.5 graph before device change");

            activeChainEffect.Gain = 0.25f;
            activeGraphEffect.Gain = 0.5f;
            idleChainEffect.Gain = 0.4f;
            idleGraphEffect.Gain = 0.5f;

            player.OnAudioConfigurationChanged(deviceChanged: true);

            Assert.That(activeHost.LiveChain != null && !ReferenceEquals(oldChain, activeHost.LiveChain), Is.True, "active chain slot must be replaced on device change");
            Assert.That(activeHost.LiveGraph != null && !ReferenceEquals(oldGraph, activeHost.LiveGraph), Is.True, "active graph slot must be replaced on device change");
            Assert.That(player.DspPool.GetPreparedSlotCount(idleChain), Is.EqualTo(2), "idle pooled chain slots must remain warmed after device change");
            Assert.That(player.DspPool.GetPreparedSlotCount(idleGraph), Is.EqualTo(2), "idle pooled graph slots must remain warmed after device change");

            float[] afterActive = FullScale(activeHost.ChannelCount * 4);
            activeHost.ProcessBuffer(afterActive, activeHost.ChannelCount);
            Assert.That(afterActive[0], Is.EqualTo(0.125f).Within(0.0001f), "rebuilt active chain (0.25) x rebuilt active graph (0.5)");

            // Play the previously-idle warmed cue and confirm its idle slots were re-prepared with the updated gains.
            Assert.That(player.TryPlayLooping(idleCue, out SfxVoiceHandle idleLoop), Is.True);
            AudioFilterHost idleHost = hosts[idleLoop.voice];
            float[] afterIdle = FullScale(idleHost.ChannelCount * 4);
            idleHost.ProcessBuffer(afterIdle, idleHost.ChannelCount);
            Assert.That(afterIdle[0], Is.EqualTo(0.2f).Within(0.0001f), "rebuilt idle chain (0.4) x rebuilt idle graph (0.5)");
            Assert.That(player.DspPool.GetPreparedSlotCount(idleChain), Is.EqualTo(2));
            Assert.That(player.DspPool.GetPreparedSlotCount(idleGraph), Is.EqualTo(2));

            // Nested device change inside a factory during rebuild converges to the latest layout.
            int rebuildCalls = 0;
            activeChainEffect.OnCreate = () =>
            {
                if (++rebuildCalls == 1)
                {
                    activeChainEffect.Gain = 0.75f;
                    player.OnAudioConfigurationChanged(deviceChanged: true);
                }
            };
            player.OnAudioConfigurationChanged(deviceChanged: true);
            activeChainEffect.OnCreate = null;
            float[] afterNested = FullScale(activeHost.ChannelCount * 4);
            activeHost.ProcessBuffer(afterNested, activeHost.ChannelCount);
            Assert.That(afterNested[0], Is.EqualTo(0.375f).Within(0.0001f), "nested device change must converge to 0.75 x 0.5");

            // A failing factory during device rebuild detaches stale slots cleanly instead of leaving stale-rate DSP attached.
            activeChainEffect.OnCreate = () => throw new InvalidOperationException("rebuild failure");
            Assert.Throws<InvalidOperationException>(() => player.OnAudioConfigurationChanged(deviceChanged: true));
            activeChainEffect.OnCreate = null;
            Assert.That(activeHost.LiveChain == null, Is.True);
            Assert.That(activeHost.LiveGraph == null, Is.True);
            Assert.That(player.DspPool.PreparedChainSlotCount, Is.Zero);
            Assert.That(player.DspPool.PreparedGraphSlotCount, Is.Zero);

            player.StopAll();
        }

        [Test]
        public void ColdOrPoolExhaustedCueWithBothChainAndGraphKeepsBothStagesAttached()
        {
            using MadeObjects made = new();
            CallbackGainAsset chainEffect = made.Track(ScriptableObject.CreateInstance<CallbackGainAsset>());
            chainEffect.Gain = 0.5f;
            DspChainAsset chain = Chain(made, chainEffect);

            CallbackGainAsset graphEffect = made.Track(ScriptableObject.CreateInstance<CallbackGainAsset>());
            graphEffect.Gain = 0.5f;
            DspGraphAsset graph = Graph(made, graphEffect);

            // Cold reference cue with both Chain and Graph (not listed in library).
            SfxCue coldCue = made.Track(
                SfxCue.Create(
                    new SfxCueOptions(new[] { new SfxVariant(Clip(made)) })
                    {
                        Graph = graph,
                        MinimumIntervalSeconds = 0f,
                        Chain = chain,
                    }
                )
            );
            SfxPlayer coldPlayer = Player(made, SfxLibrary.Create(new() { VoiceCount = 1 }));
            AudioFilterHost coldHost = SyntheticVoiceHost(coldPlayer);
            Assert.That(coldPlayer.Play(coldCue), Is.True);
            Assert.That(coldHost.LiveChain != null, Is.True, "graph miss during cold play must not reclaim the just-attached chain");
            Assert.That(coldHost.LiveGraph != null, Is.True);
            float[] coldBlock = FullScale(coldHost.ChannelCount * 4);
            coldHost.ProcessBuffer(coldBlock, coldHost.ChannelCount);
            Assert.That(coldBlock[0], Is.EqualTo(0.25f).Within(0.0001f));
            coldPlayer.StopAll();

            // 3-voice library cue with both Chain and Graph: 3rd concurrent play exhausts the 2 prewarmed slots.
            SfxCue listedLoop = made.Track(
                SfxCue.Create(
                    new SfxCueOptions(new[] { new SfxVariant(Clip(made)) })
                    {
                        Graph = graph,
                        Loop = true,
                        Chain = chain,
                    }
                )
            );
            SfxPlayer pooledPlayer = Player(made, SfxLibrary.Create(new(listedLoop) { VoiceCount = 3, LoopingVoiceLimit = 3 }));
            AudioFilterHost[] hosts = pooledPlayer.GetComponentsInChildren<AudioFilterHost>();
            foreach (AudioFilterHost host in hosts)
            {
                host.enabled = false;
            }

            Assert.That(pooledPlayer.TryPlayLooping(listedLoop, out SfxVoiceHandle first), Is.True);
            Assert.That(pooledPlayer.TryPlayLooping(listedLoop, out SfxVoiceHandle second), Is.True);
            Assert.That(pooledPlayer.TryPlayLooping(listedLoop, out SfxVoiceHandle third), Is.True);

            AudioFilterHost thirdHost = hosts[third.voice];
            Assert.That(thirdHost.LiveChain != null, Is.True, "3rd concurrent voice must keep its chain when graph allocation expands the pool");
            Assert.That(thirdHost.LiveGraph != null, Is.True);
            float[] thirdBlock = FullScale(thirdHost.ChannelCount * 4);
            thirdHost.ProcessBuffer(thirdBlock, thirdHost.ChannelCount);
            Assert.That(thirdBlock[0], Is.EqualTo(0.25f).Within(0.0001f));

            Assert.That(pooledPlayer.Stop(first), Is.True);
            Assert.That(pooledPlayer.Stop(second), Is.True);
            Assert.That(pooledPlayer.Stop(third), Is.True);
            Assert.That(pooledPlayer.DspPool.LentCount, Is.Zero);
        }

        [Test]
        public void DeviceRebuildGuardsReentrantPlayerMutationsAndDestroyedHosts()
        {
            using MadeObjects made = new();
            CallbackGainAsset effect = made.Track(ScriptableObject.CreateInstance<CallbackGainAsset>());
            effect.Gain = 0.5f;
            DspChainAsset chain = Chain(made, effect);
            DspChainAsset extraChain = Chain(made, made.Track(DspDistortionAsset.Create(DspDistortionOptions.Default)));
            SfxCue loopCue = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(Clip(made)) }) { Loop = true, Chain = chain }));
            SfxCue oneShot = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(Clip(made)) }) { MinimumIntervalSeconds = 0f }));

            SfxLibrary firstLibrary = SfxLibrary.Create(new(loopCue, oneShot) { VoiceCount = 3, LoopingVoiceLimit = 3 });
            SfxLibrary replacementLibrary = made.Track(SfxLibrary.Create(new(oneShot) { VoiceCount = 1 }));
            SfxPlayer player = Player(made, firstLibrary);
            AudioFilterHost[] hosts = player.GetComponentsInChildren<AudioFilterHost>();
            foreach (AudioFilterHost host in hosts)
            {
                host.enabled = false;
            }

            Assert.That(player.TryPlayLooping(loopCue, out SfxVoiceHandle firstLoop), Is.True);
            Assert.That(player.TryPlayLooping(loopCue, out SfxVoiceHandle secondLoop), Is.True);
            Assert.That(player.DspPool.LentCount, Is.EqualTo(2));

            bool reentrantPlayResult = true;
            bool reentrantWarmResult = true;
            bool acted = false;
            effect.OnCreate = () =>
            {
                if (acted)
                {
                    return;
                }

                acted = true;
                reentrantPlayResult = player.Play(oneShot);
                reentrantWarmResult = player.Warm(extraChain, 1);
                // Stop firstLoop and destroy secondLoop's host mid-rebuild.
                _ = player.Stop(firstLoop);
                made.DestroyNow(made.Track(hosts[secondLoop.voice]));
            };

            player.OnAudioConfigurationChanged(deviceChanged: true);
            effect.OnCreate = null;

            Assert.That(reentrantPlayResult, Is.False, "reentrant Play during device rebuild must be refused");
            Assert.That(reentrantWarmResult, Is.False, "reentrant Warm during device rebuild must be refused");
            Assert.That(hosts[firstLoop.voice].LiveChain == null, Is.True, "voice stopped mid-rebuild must not receive a rebuilt slot");
            Assert.That(player.DspPool.LentCount, Is.Zero, "stopped and destroyed hosts must not leak lent slots during rebuild");

            // Swapping Library during rebuild defers cleanly until FinishSetup runs.
            Assert.That(player.TryPlayLooping(loopCue, out SfxVoiceHandle swapLoop), Is.True);
            bool swapped = false;
            effect.OnCreate = () =>
            {
                if (!swapped)
                {
                    swapped = true;
                    player.Library = replacementLibrary;
                }
            };
            player.OnAudioConfigurationChanged(deviceChanged: true);
            effect.OnCreate = null;
            Assert.That(player.VoiceCount, Is.EqualTo(1), "deferred library replacement must take effect cleanly after rebuild");
            Assert.That(player.DspPool.PreparedChainSlotCount, Is.Zero, "replacement library has no DSP cues");
            Assert.That(player.Stop(swapLoop), Is.False, "old loop handle was invalidated by library rebuild");
        }

        [Test]
        public void FailedColdGraphAndMidWarmupAssetDestructionLeakNoSlotsOrBuckets()
        {
            using MadeObjects made = new();
            DspChainAsset goodChain = Chain(made, made.Track(DspDistortionAsset.Create(DspDistortionOptions.Default)));
            CallbackGainAsset throwingEffect = made.Track(ScriptableObject.CreateInstance<CallbackGainAsset>());
            throwingEffect.OnCreate = () => throw new InvalidOperationException("cold graph failed");
            DspGraphAsset throwingGraph = Graph(made, throwingEffect);
            SfxCue brokenCue = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(Clip(made)) }) { Graph = throwingGraph, Chain = goodChain }));

            SfxPlayer player = Player(made, SfxLibrary.Create(new() { VoiceCount = 1 }));
            Assert.That(player.Warm(goodChain, 1), Is.True);
            AudioFilterHost host = HostOf(player);

            Assert.Throws<InvalidOperationException>(() => player.Play(brokenCue));
            Assert.That(host.LiveChain == null, Is.True, "chain attached before throwing graph must be detached");
            Assert.That(host.LiveGraph == null, Is.True);
            Assert.That(player.DspPool.LentCount, Is.Zero, "no lent slot may leak when PrepareEffects throws");

            // Destroy an asset on the second slot of Warm(chain, 2) and confirm the partially built bucket is purged.
            CallbackGainAsset destroyOnSecondSlot = made.Track(ScriptableObject.CreateInstance<CallbackGainAsset>());
            DspChainAsset doomedChain = Chain(made, destroyOnSecondSlot);
            int slotCreates = 0;
            int shapes = host.ChannelCount;
            destroyOnSecondSlot.OnCreate = () =>
            {
                if (++slotCreates == shapes + 1 && doomedChain != null)
                {
                    made.DestroyNow(doomedChain);
                }
            };
            int slotsBefore = player.DspPool.PreparedChainSlotCount;
            Assert.That(player.Warm(doomedChain, 2), Is.False);
            Assert.That(player.DspPool.PreparedChainSlotCount, Is.EqualTo(slotsBefore), "destroying an asset mid-warmup must remove its partially prepared bucket");
        }

        [Test]
        public void PlayChainRunsBetweenChainAndGraphInExactSignalOrder()
        {
            using MadeObjects made = new();
            List<string> trace = new();
            float chainEntryPeak = 0f;

            StageRecorderAsset chainStage = made.Track(ScriptableObject.CreateInstance<StageRecorderAsset>());
            chainStage.Tag = "Chain";
            chainStage.Trace = trace;
            chainStage.OnEnter = buffer => chainEntryPeak = Peak(buffer);

            StageRecorderAsset playChainStage = made.Track(ScriptableObject.CreateInstance<StageRecorderAsset>());
            playChainStage.Tag = "PlayChain";
            playChainStage.Trace = trace;

            StageRecorderAsset graphStage = made.Track(ScriptableObject.CreateInstance<StageRecorderAsset>());
            graphStage.Tag = "Graph";
            graphStage.Trace = trace;

            StageRecorderAsset busStage = made.Track(ScriptableObject.CreateInstance<StageRecorderAsset>());
            busStage.Tag = "BusChain";
            busStage.Trace = trace;

            AudioFilterHost host = made.Track(new GameObject("order-host")).AddComponent<AudioFilterHost>();
            host.enabled = false;
            host.PrepareCueLowPass();
            host.SetCueLowPass(300f);
            host.Chain = Chain(made, chainStage);
            host.PlayChain = Chain(made, playChainStage);
            host.Graph = Graph(made, graphStage);
            host.BusChain = Chain(made, busStage);

            int channels = host.ChannelCount;
            int samples = 128 * channels;
            float[] block = new float[samples];
            for (int index = 0; index < samples; ++index)
            {
                block[index] = ((index / channels) & 1) == 0 ? 1f : -1f;
            }

            host.ProcessBuffer(block, channels);

            Assert.That(chainEntryPeak, Is.LessThan(0.5f), "SfxLowPass must attenuate Nyquist energy before Chain runs");
            Assert.That(trace, Is.EqualTo(new[] { "Chain", "PlayChain", "Graph", "BusChain" }));
        }

        [Test]
        public void PlayChainContributesToLatencyGainReductionDeviceRebuildAndClearProtocol()
        {
            using MadeObjects made = new();
            DspChainAsset chain = Chain(made, made.Track(DspLimiterAsset.Create(new DspLimiterOptions { CeilingDecibels = -6f, LookaheadSeconds = 0.002f })));
            DspChainAsset playChain = Chain(made, made.Track(DspLimiterAsset.Create(new DspLimiterOptions { CeilingDecibels = -12f, LookaheadSeconds = 0.003f })));
            DspGraphAsset graph = Graph(made, made.Track(DspLimiterAsset.Create(new DspLimiterOptions { CeilingDecibels = -6f, LookaheadSeconds = 0.004f })));
            DspChainAsset bus = Chain(made, made.Track(DspLimiterAsset.Create(new DspLimiterOptions { CeilingDecibels = -18f, LookaheadSeconds = 0.005f })));

            AudioFilterHost host = made.Track(new GameObject("playchain-metrics")).AddComponent<AudioFilterHost>();
            host.enabled = false;
            host.Chain = chain;
            host.PlayChain = playChain;
            host.Graph = graph;
            host.BusChain = bus;

            int expectedLatency = host.LiveChain.LatencySamples + host.LivePlayChain.LatencySamples + host.LiveGraph.LatencySamples + host.LiveBusChain.LatencySamples;
            Assert.That(host.LivePlayChain.LatencySamples, Is.GreaterThan(0));
            Assert.That(host.LatencySamples, Is.EqualTo(expectedLatency));

            // The lookahead is set in seconds, so the play chain hears the signal only after Chain's latency at this rate.
            int channels = host.ChannelCount;
            int warmFrames = host.LatencySamples + 256;
            for (int frames = 0; frames < warmFrames; frames += 64)
            {
                host.ProcessBuffer(FullScale(64 * channels), channels);
            }

            Assert.That(host.LivePlayChain.GainReductionDecibels, Is.LessThan(0f));
            float expectedReduction = host.LiveChain.GainReductionDecibels + host.LivePlayChain.GainReductionDecibels + host.LiveBusChain.GainReductionDecibels;
            Assert.That(host.GainReductionDecibels, Is.EqualTo(expectedReduction).Within(1e-4f));

            // Sharing one asset between Chain and PlayChain must allocate distinct slots so states never collide.
            host.PlayChain = chain;
            Assert.That(host.LivePlayChain != null, Is.True);
            Assert.That(ReferenceEquals(host.LiveChain, host.LivePlayChain), Is.False, "Chain and PlayChain must never share a stateful DspChain instance");

            // Device configuration change must rebuild PlayChain into a fresh instance while keeping the asset selected.
            DspChain beforeRebuild = host.LivePlayChain;
            host.OnAudioConfigurationChanged(deviceChanged: true);
            Assert.That(host.PlayChain == chain, Is.True);
            Assert.That(host.LivePlayChain != null, Is.True);
            Assert.That(ReferenceEquals(beforeRebuild, host.LivePlayChain), Is.False, "device change must rebuild PlayChain");

            // Generation clear on re-assignment and RestartEffects must wipe PlayChain delay history.
            DspChainAsset delayChain = Chain(
                made,
                made.Track(
                    DspDelayAsset.Create(
                        new DspDelayOptions
                        {
                            DelaySeconds = 0.002f,
                            Feedback = 0.6f,
                            EchoLevel = 1f,
                        }
                    )
                )
            );
            host.Chain = null;
            host.Graph = null;
            host.BusChain = null;
            host.PlayChain = delayChain;

            float[] burst = FullScale(128 * channels);
            host.ProcessBuffer(burst, channels);

            // The echo arrives after the delay time, which spans more frames at a higher rate.
            int echoFrames = (int)Math.Ceiling(0.002 * OutputSampleRate()) + 128;
            float tailPeak = 0f;
            for (int frames = 0; frames < echoFrames; frames += 64)
            {
                float[] tail = new float[64 * channels];
                host.ProcessBuffer(tail, channels);
                tailPeak = Math.Max(tailPeak, Peak(tail));
            }

            Assert.That(tailPeak, Is.GreaterThan(0.1f), "delay tail must be present before clear");

            host.PlayChain = delayChain;
            float[] afterReassign = new float[128 * channels];
            host.ProcessBuffer(afterReassign, channels);
            Assert.That(Peak(afterReassign), Is.EqualTo(0f).Within(1e-6f), "re-assigning PlayChain must clear delay history at the next block");

            burst = FullScale(128 * channels);
            host.ProcessBuffer(burst, channels);
            host.RestartEffects();
            float[] afterRestart = new float[128 * channels];
            host.ProcessBuffer(afterRestart, channels);
            Assert.That(Peak(afterRestart), Is.EqualTo(0f).Within(1e-6f), "RestartEffects must clear PlayChain delay history at the next block");

            // Clearing PlayChain drops its latency contribution.
            host.PlayChain = null;
            Assert.That(host.LivePlayChain == null, Is.True);
            Assert.That(host.LatencySamples, Is.Zero);
        }

        [TestCase(SfxDspOverrideMode.UseCue, SfxDspOverrideMode.UseCue, "CueChain,CueGraph,Bus")]
        [TestCase(SfxDspOverrideMode.ReplaceCue, SfxDspOverrideMode.UseCue, "OptionChain,CueGraph,Bus")]
        [TestCase(SfxDspOverrideMode.AppendAfterCue, SfxDspOverrideMode.UseCue, "CueChain,OptionChain,CueGraph,Bus")]
        [TestCase(SfxDspOverrideMode.BypassCue, SfxDspOverrideMode.UseCue, "CueGraph,Bus")]
        [TestCase(SfxDspOverrideMode.UseCue, SfxDspOverrideMode.ReplaceCue, "CueChain,OptionGraph,Bus")]
        [TestCase(SfxDspOverrideMode.UseCue, SfxDspOverrideMode.BypassCue, "CueChain,Bus")]
        [TestCase(SfxDspOverrideMode.AppendAfterCue, SfxDspOverrideMode.ReplaceCue, "CueChain,OptionChain,OptionGraph,Bus")]
        [TestCase(SfxDspOverrideMode.BypassCue, SfxDspOverrideMode.BypassCue, "Bus")]
        public void PerPlayDspModesRunTheirStagesInSignalOrder(SfxDspOverrideMode chainMode, SfxDspOverrideMode graphMode, string expected)
        {
            using MadeObjects made = new();
            List<string> trace = new();
            DspChainAsset cueChain = Chain(made, Stage(made, "CueChain", trace));
            DspChainAsset optionChain = Chain(made, Stage(made, "OptionChain", trace));
            DspGraphAsset cueGraph = Graph(made, Stage(made, "CueGraph", trace));
            DspGraphAsset optionGraph = Graph(made, Stage(made, "OptionGraph", trace));
            SfxCue cue = made.Track(
                SfxCue.Create(
                    new SfxCueOptions(new[] { new SfxVariant(Clip(made)) })
                    {
                        Graph = cueGraph,
                        MinimumIntervalSeconds = 0f,
                        Chain = cueChain,
                    }
                )
            );
            SfxPlayer player = Player(made, SfxLibrary.Create(new(cue) { VoiceCount = 1 }));
            player.BusChain = Chain(made, Stage(made, "Bus", trace));
            AudioFilterHost host = SyntheticVoiceHost(player);
            SfxPlayOptions options = new()
            {
                Chain = optionChain,
                ChainMode = chainMode,
                Graph = optionGraph,
                GraphMode = graphMode,
            };

            Assert.That(player.Play(cue, options), Is.True);
            host.ProcessBuffer(FullScale(host.ChannelCount * 4), host.ChannelCount);
            Assert.That(string.Join(",", trace), Is.EqualTo(expected));
            bool appended = chainMode == SfxDspOverrideMode.AppendAfterCue;
            Assert.That(host.PlayChain == (appended ? optionChain : null), Is.True, "only AppendAfterCue fills the play-chain insert");

            // Unset modes run the cue as authored, and so does the voice's next default play.
            foreach (
                SfxPlayOptions authored in new[]
                {
                    new SfxPlayOptions { Chain = optionChain, Graph = optionGraph },
                    SfxPlayOptions.Default,
                }
            )
            {
                player.StopAll();
                trace.Clear();
                Assert.That(player.Play(cue, authored), Is.True);
                host.ProcessBuffer(FullScale(host.ChannelCount * 4), host.ChannelCount);
                Assert.That(string.Join(",", trace), Is.EqualTo("CueChain,CueGraph,Bus"));
                Assert.That(host.LivePlayChain == null, Is.True, "a play without an insert clears the last one");
            }

            player.StopAll();
            Assert.That(player.DspPool.LentCount, Is.Zero, "every stage returns its slot");
        }

        [TestCase(SfxDspOverrideMode.UseCue, SfxDspOverrideMode.AppendAfterCue)]
        [TestCase((SfxDspOverrideMode)0, SfxDspOverrideMode.UseCue)]
        [TestCase((SfxDspOverrideMode)99, SfxDspOverrideMode.UseCue)]
        [TestCase(SfxDspOverrideMode.UseCue, (SfxDspOverrideMode)(-1))]
        public void AGraphAppendOrAModeThatNamesNoMemberDropsThePlay(SfxDspOverrideMode chainMode, SfxDspOverrideMode graphMode)
        {
            using MadeObjects made = new();
            DspChainAsset chain = Chain(made, made.Track(DspDistortionAsset.Create(DspDistortionOptions.Default)));
            DspGraphAsset graph = Graph(made, made.Track(DspDistortionAsset.Create(DspDistortionOptions.Default)));
            SfxCue cue = made.Track(
                SfxCue.Create(
                    new SfxCueOptions(new[] { new SfxVariant(Clip(made)) })
                    {
                        Graph = graph,
                        MinimumIntervalSeconds = 0f,
                        Chain = chain,
                    }
                )
            );
            SfxPlayer player = Player(made, SfxLibrary.Create(new(cue) { VoiceCount = 1 }));
            List<SfxDropReason> drops = new();
            player.CueDropped += (_, reason) => drops.Add(reason);
            SfxPlayOptions options = new()
            {
                Chain = chain,
                ChainMode = chainMode,
                Graph = graph,
                GraphMode = graphMode,
            };

            Assert.That(player.Play(cue, options), Is.False);
            Assert.That(drops, Is.EqualTo(new[] { SfxDropReason.NotPlayable }));
            Assert.That(player.DspPool.LentCount, Is.Zero);
            Assert.That(HostOf(player).LiveChain == null, Is.True, "a dropped play claims no voice");
        }

        [Test]
        public void AStolenVoiceMovesItsOwnBusyChainsBetweenStagesWithoutANewSlot()
        {
            using MadeObjects made = new();
            using ManualResetEventSlim entered = new(false);
            using ManualResetEventSlim release = new(false);
            List<string> trace = new();
            BlockingGainAsset blocker = made.Track(ScriptableObject.CreateInstance<BlockingGainAsset>());
            DspChainAsset first = Chain(made, Stage(made, "X", trace), blocker);
            DspChainAsset second = Chain(made, Stage(made, "Y", trace));
            SfxCue firstCue = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(Clip(made)) }) { MinimumIntervalSeconds = 0f, Chain = first }));
            SfxCue secondCue = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(Clip(made)) }) { MinimumIntervalSeconds = 0f, Chain = second }));
            SfxPlayer player = Player(made, SfxLibrary.Create(new(firstCue, secondCue) { VoiceCount = 1 }));
            AudioFilterHost host = SyntheticVoiceHost(player);
            int width = host.ChannelCount;
            Assert.That(player.DspPool.GetPreparedSlotCount(first), Is.EqualTo(1));
            Assert.That(player.DspPool.GetPreparedSlotCount(second), Is.EqualTo(1));

            // Each play after the first steals the voice while an audio block still holds both of its chains.
            (SfxCue Cue, DspChainAsset Option, SfxDspOverrideMode Mode, SfxPriority Priority, string Expected)[] plays =
            {
                (firstCue, second, SfxDspOverrideMode.AppendAfterCue, SfxPriority.Low, "X,Y"),
                (secondCue, first, SfxDspOverrideMode.AppendAfterCue, SfxPriority.Medium, "Y,X"),
                (secondCue, first, SfxDspOverrideMode.ReplaceCue, SfxPriority.High, "X"),
            };
            Task audioBlock = Task.CompletedTask;
            try
            {
                foreach ((SfxCue cue, DspChainAsset option, SfxDspOverrideMode mode, SfxPriority priority, string expected) in plays)
                {
                    bool stealing = 0 < trace.Count;
                    if (stealing)
                    {
                        entered.Reset();
                        release.Reset();
                        blocker.Entered = entered;
                        blocker.Release = release;
                        float[] inFlight = FullScale(width * 4);
                        audioBlock = Task.Run(() => host.ProcessBuffer(inFlight, width));
                        Assert.That(entered.Wait(TimeSpan.FromSeconds(5)), Is.True, "the last play's block holds both of its chains");
                    }

                    SfxPlayOptions options = new()
                    {
                        Chain = option,
                        ChainMode = mode,
                        PriorityOverride = priority,
                    };
                    Assert.That(player.Play(cue, options), Is.True, expected);
                    Assert.That(player.DspPool.GetPreparedSlotCount(first), Is.EqualTo(1), expected + ": the voice's own busy slot moves stages");
                    Assert.That(player.DspPool.GetPreparedSlotCount(second), Is.EqualTo(1), expected + ": the voice's own busy slot moves stages");
                    release.Set();
                    Assert.That(audioBlock.Wait(TimeSpan.FromSeconds(5)), Is.True);
                    blocker.Entered = null;
                    blocker.Release = null;

                    trace.Clear();
                    host.ProcessBuffer(FullScale(width * 4), width);
                    Assert.That(string.Join(",", trace), Is.EqualTo(expected));
                }
            }
            finally
            {
                release.Set();
                _ = audioBlock.Wait(TimeSpan.FromSeconds(5));
            }

            player.StopAll();
            Assert.That(player.DspPool.LentCount, Is.Zero);
        }

        [Test]
        public void APerPlayChainRentsPooledSlotsThatSurviveADeviceChangeAndReturnOnStop()
        {
            using MadeObjects made = new();
            CallbackGainAsset cueEffect = made.Track(ScriptableObject.CreateInstance<CallbackGainAsset>());
            cueEffect.Gain = 0.5f;
            DspChainAsset cueChain = Chain(made, cueEffect);
            CallbackGainAsset insertEffect = made.Track(ScriptableObject.CreateInstance<CallbackGainAsset>());
            insertEffect.Gain = 0.5f;
            DspChainAsset insert = Chain(made, insertEffect);
            SfxCue hum = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(Clip(made)) }) { Loop = true, Chain = cueChain }));
            SfxCue sameChain = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(Clip(made)) }) { Loop = true, Chain = insert }));
            SfxPlayer player = Player(made, SfxLibrary.Create(new(hum) { VoiceCount = 1, LoopingVoiceLimit = 1 }));
            AudioFilterHost host = SyntheticVoiceHost(player);
            Assert.That(player.Warm(insert, 2), Is.True);
            SfxPlayOptions appended = SfxPlayOptions.Default.WithChain(insert).WithChainMode(SfxDspOverrideMode.AppendAfterCue);

            Assert.That(player.TryPlayLooping(hum, appended, out SfxVoiceHandle loop), Is.True);
            Assert.That(player.DspPool.GetPreparedSlotCount(insert), Is.EqualTo(2), "a warmed slot serves the insert");
            Assert.That(player.DspPool.LentCount, Is.EqualTo(2), "the cue's chain and the insert");
            float[] before = FullScale(host.ChannelCount * 4);
            host.ProcessBuffer(before, host.ChannelCount);
            Assert.That(before[0], Is.EqualTo(0.25f).Within(0.0001f), "0.5 chain x 0.5 insert");

            // The player's handler and the host's own may run in either order; neither may detach the pooled insert.
            DspChain oldInsert = host.LivePlayChain;
            insertEffect.Gain = 0.25f;
            player.OnAudioConfigurationChanged(deviceChanged: true);
            host.OnAudioConfigurationChanged(deviceChanged: true);
            Assert.That(host.LivePlayChain != null && !ReferenceEquals(oldInsert, host.LivePlayChain), Is.True, "a device change rebuilds the insert");
            Assert.That(host.PlayChain == insert, Is.True);
            float[] after = FullScale(host.ChannelCount * 4);
            host.ProcessBuffer(after, host.ChannelCount);
            Assert.That(after[0], Is.EqualTo(0.125f).Within(0.0001f), "0.5 chain x rebuilt 0.25 insert");
            Assert.That(player.DspPool.GetPreparedSlotCount(insert), Is.EqualTo(2));
            Assert.That(player.DspPool.LentCount, Is.EqualTo(2));

            Assert.That(player.Stop(loop), Is.True);
            Assert.That(player.DspPool.LentCount, Is.Zero, "stopping returns the insert's slot");
            Assert.That(host.LivePlayChain == null, Is.True);

            // A cue that names the insert's own chain gives each stage a separate slot, so their states never mix.
            Assert.That(player.TryPlayLooping(sameChain, appended, out SfxVoiceHandle twice), Is.True);
            Assert.That(host.LiveChain != null && host.LivePlayChain != null && !ReferenceEquals(host.LiveChain, host.LivePlayChain), Is.True);
            Assert.That(player.DspPool.GetPreparedSlotCount(insert), Is.EqualTo(2), "the two warmed slots serve both stages");
            float[] stacked = FullScale(host.ChannelCount * 4);
            host.ProcessBuffer(stacked, host.ChannelCount);
            Assert.That(stacked[0], Is.EqualTo(0.0625f).Within(0.0001f), "0.25 chain x 0.25 insert");
            Assert.That(player.Stop(twice), Is.True);
            Assert.That(player.DspPool.LentCount, Is.Zero);
        }

        [Test]
        public void ParameterCallsReachEveryPreparedShapeOfEachStage()
        {
            using MadeObjects made = new();
            AudioFilterHost host = made.Track(new GameObject("parameter-host")).AddComponent<AudioFilterHost>();
            host.enabled = false;

            Assert.That(host.TrySetChainParameter("frequencyHz", 500f), Is.False, "no chain runs yet");
            Assert.That(host.TrySetPlayChainParameter("frequencyHz", 500f), Is.False);
            Assert.That(host.TrySetBusParameter("frequencyHz", 500f), Is.False);
            Assert.That(host.TrySetGraphParameter(new("branch", "frequencyHz"), 500f), Is.False);

            host.Chain = Chain(
                made,
                made.Track(DspFilterAsset.Create(new DspFilterOptions { FrequencyHz = 2_000f, Quality = 0.7f })),
                made.Track(DspFilterAsset.Create(new DspFilterOptions { FrequencyHz = 4_000f, Quality = 1.2f }))
            );
            host.PlayChain = Chain(made, made.Track(DspFilterAsset.Create(new DspFilterOptions { FrequencyHz = 3_000f, Quality = 0.8f })));
            host.BusChain = Chain(made, made.Track(DspFilterAsset.Create(new DspFilterOptions { FrequencyHz = 5_000f, Quality = 0.9f })));
            host.Graph = SourceAndBranchGraph(made);

            Assert.That(host.TrySetChainParameter("frequencyHz", 900f), Is.True);
            Assert.That(host.TrySetChainParameter(1, "frequencyHz", 1_800f), Is.True);
            Assert.That(host.TrySetPlayChainParameter("frequencyHz", 700f), Is.True);
            Assert.That(host.TrySetPlayChainParameter(0, "quality", 2.5f), Is.True);
            Assert.That(host.TrySetBusParameter("frequencyHz", 600f), Is.True);
            Assert.That(host.TrySetBusParameter(0, "quality", 1.75f), Is.True);
            Assert.That(host.TrySetGraphParameter(new("branch", "frequencyHz"), 1_100f), Is.True);
            Assert.That(host.TrySetGraphParameter(new("branch", "frequencyHz", 1), 2_200f), Is.True);
            Assert.That(host.TrySetGraphParameter(new("branch", "quality"), 0.9f), Is.True);
            Assert.That(host.TrySetGraphParameter(new("branch", "0.quality"), 1.4f), Is.True, "text can name the effect");
            Assert.That(host.TrySetGraphParameter(new("osc", "gain"), 0.65f), Is.True);

            foreach (int channels in Shapes(host))
            {
                host.ProcessBuffer(new float[64 * channels], channels);
                string shape = $" at {channels} channels";
                Assert.That(ChainValue(host.LiveChain, 0, "frequencyHz"), Is.EqualTo(900f).Within(1e-3f), "chain effect 0" + shape);
                Assert.That(ChainValue(host.LiveChain, 1, "frequencyHz"), Is.EqualTo(1_800f).Within(1e-3f), "chain effect 1" + shape);
                Assert.That(ChainValue(host.LivePlayChain, 0, "frequencyHz"), Is.EqualTo(700f).Within(1e-3f), "play chain frequency" + shape);
                Assert.That(ChainValue(host.LivePlayChain, 0, "quality"), Is.EqualTo(2.5f).Within(1e-3f), "play chain quality" + shape);
                Assert.That(ChainValue(host.LiveBusChain, 0, "frequencyHz"), Is.EqualTo(600f).Within(1e-3f), "bus frequency" + shape);
                Assert.That(ChainValue(host.LiveBusChain, 0, "quality"), Is.EqualTo(1.75f).Within(1e-3f), "bus quality" + shape);
                Assert.That(GraphChainValue(host.LiveGraph, "branch", 0, "frequencyHz"), Is.EqualTo(1_100f).Within(1e-3f), "graph effect 0" + shape);
                Assert.That(GraphChainValue(host.LiveGraph, "branch", 1, "frequencyHz"), Is.EqualTo(2_200f).Within(1e-3f), "graph effect 1" + shape);
                Assert.That(GraphChainValue(host.LiveGraph, "branch", 0, "quality"), Is.EqualTo(1.4f).Within(1e-3f), "graph quality 0" + shape);
                Assert.That(GraphChainValue(host.LiveGraph, "branch", 1, "quality"), Is.EqualTo(0.9f).Within(1e-3f), "graph quality 1" + shape);
                Assert.That(GraphSourceValue(host.LiveGraph, "osc", "gain"), Is.EqualTo(0.65f).Within(1e-3f), "graph source" + shape);
            }

            Assert.That(host.TrySetChainParameter(null, 500f), Is.False);
            Assert.That(host.TrySetChainParameter(" ", 500f), Is.False);
            Assert.That(host.TrySetChainParameter("missing", 500f), Is.False);
            Assert.That(host.TrySetChainParameter("frequencyHz", float.NaN), Is.False);
            Assert.That(host.TrySetChainParameter("frequencyHz", float.PositiveInfinity), Is.False);
            Assert.That(host.TrySetChainParameter(-1, "frequencyHz", 500f), Is.False);
            Assert.That(host.TrySetChainParameter(2, "frequencyHz", 500f), Is.False);
            Assert.That(host.TrySetPlayChainParameter(1, "frequencyHz", 500f), Is.False);
            Assert.That(host.TrySetBusParameter("frequencyHz", float.NegativeInfinity), Is.False);
            Assert.That(host.TrySetGraphParameter(new("missing", "frequencyHz"), 500f), Is.False);
            Assert.That(host.TrySetGraphParameter(new(null, "frequencyHz"), 500f), Is.False);
            Assert.That(host.TrySetGraphParameter(new("branch", "frequencyHz", 2), 500f), Is.False);
            Assert.That(host.TrySetGraphParameter(new("branch", "frequencyHz", -1), 500f), Is.False, "-1 is not each effect");
            Assert.That(host.TrySetGraphParameter(new("osc", "gain", 0), 0.5f), Is.False, "a source node has no effect index");
            Assert.That(host.TrySetGraphParameter(new("branch", "frequencyHz"), float.NaN), Is.False);
            Assert.That(ChainValue(host.LiveChain, 0, "frequencyHz"), Is.EqualTo(900f).Within(1e-3f), "a refused call leaves the value");
        }

        [Test]
        public void AssigningAStageAgainRestoresItsAuthoredParametersAndARestartKeepsThem()
        {
            using MadeObjects made = new();
            CustomParamAsset custom = made.Track(ScriptableObject.CreateInstance<CustomParamAsset>());
            custom.InitialValue = 0.75f;
            DspChainAsset chain = Chain(made, made.Track(DspFilterAsset.Create(new DspFilterOptions { FrequencyHz = 2_400f, Quality = 0.75f })), custom);
            DspChainAsset playChain = Chain(made, made.Track(DspFilterAsset.Create(new DspFilterOptions { FrequencyHz = 3_200f, Quality = 0.9f })));
            DspChainAsset busChain = Chain(made, made.Track(DspFilterAsset.Create(new DspFilterOptions { FrequencyHz = 4_800f, Quality = 1f })));
            DspGraphAsset graph = SourceAndBranchGraph(made);
            AudioFilterHost host = made.Track(new GameObject("restore-host")).AddComponent<AudioFilterHost>();
            host.enabled = false;
            host.Chain = chain;
            host.PlayChain = playChain;
            host.BusChain = busChain;
            host.Graph = graph;

            Assert.That(host.TrySetChainParameter("frequencyHz", 550f), Is.True);
            Assert.That(host.TrySetChainParameter(0, "frequencyHz", 650f), Is.True, "a second change must not replace the authored value kept by the first");
            Assert.That(host.TrySetChainParameter(1, "customGain", 0.2f), Is.True, "an effect with its own parameter methods takes part");
            Assert.That(host.TrySetPlayChainParameter("frequencyHz", 420f), Is.True);
            Assert.That(host.TrySetBusParameter("frequencyHz", 610f), Is.True);
            Assert.That(host.TrySetGraphParameter(new("branch", "frequencyHz"), 380f), Is.True);
            Assert.That(host.TrySetGraphParameter(new("osc", "gain"), 0.6f), Is.True);

            host.RestartEffects();
            AssertStages(host, new StageValues(650f, 0.2f, 420f, 610f, 380f, 0.6f), "a restart keeps the play's changes");

            host.Chain = chain;
            host.PlayChain = playChain;
            host.Graph = graph;
            AssertStages(host, new StageValues(2_400f, 0.75f, 3_200f, 610f, 1_500f, 0.25f), "a new play restores its stages, and the bus keeps its change");

            host.BusChain = busChain;
            AssertStages(host, new StageValues(2_400f, 0.75f, 3_200f, 4_800f, 1_500f, 0.25f), "assigning the bus restores it");

            Assert.That(host.TrySetChainParameter(0, "frequencyHz", 900f), Is.True);
            AssertStages(host, new StageValues(900f, 0.75f, 3_200f, 4_800f, 1_500f, 0.25f), "a change after the assignment belongs to the new play");

            host.Chain = null;
            host.Chain = chain;
            AssertStages(host, new StageValues(2_400f, 0.75f, 3_200f, 4_800f, 1_500f, 0.25f), "a chain selected again after none ran starts from its authored values");

            Assert.That(host.TrySetChainParameter(0, "frequencyHz", 900f), Is.True);
            Assert.That(host.TrySetChainParameter(1, "customGain", 0.3f), Is.True);
            Assert.That(host.TrySetPlayChainParameter("frequencyHz", 440f), Is.True);
            Assert.That(host.TrySetBusParameter("frequencyHz", 610f), Is.True);
            Assert.That(host.TrySetGraphParameter(new("branch", "frequencyHz"), 390f), Is.True);
            Assert.That(host.TrySetGraphParameter(new("osc", "gain"), 0.55f), Is.True);
            DspChain chainBefore = host.LiveChain;
            DspChain playChainBefore = host.LivePlayChain;
            DspChain busBefore = host.LiveBusChain;
            DspGraph graphBefore = host.LiveGraph;

            host.OnAudioConfigurationChanged(deviceChanged: true);
            Assert.That(host.LiveChain, Is.Not.SameAs(chainBefore), "a device change rebuilds the chain");
            Assert.That(host.LivePlayChain, Is.Not.SameAs(playChainBefore), "a device change rebuilds the play chain");
            Assert.That(host.LiveBusChain, Is.Not.SameAs(busBefore), "a device change rebuilds the bus");
            Assert.That(host.LiveGraph, Is.Not.SameAs(graphBefore), "a device change rebuilds the graph");
            AssertStages(host, new StageValues(900f, 0.3f, 440f, 610f, 390f, 0.55f), "live changes survive a configuration change in every prepared shape");

            host.Chain = chain;
            host.PlayChain = playChain;
            host.Graph = graph;
            AssertStages(host, new StageValues(2_400f, 0.75f, 3_200f, 610f, 1_500f, 0.25f), "a later assignment still restores authored values after a device change");

            host.BusChain = busChain;
            AssertStages(host, new StageValues(2_400f, 0.75f, 3_200f, 4_800f, 1_500f, 0.25f), "assigning the bus restores its authored value after a device change");
        }

        [Test]
        public void AStageWhoseLiveShapeLostAnEffectRestoresOtherShapesAndLeavesTheMovedEffectAlone()
        {
            using MadeObjects made = new();
            DspChainAsset chain = Chain(
                made,
                made.Track(DspFilterAsset.Create(new DspFilterOptions { FrequencyHz = 2_400f })),
                made.Track(DspFilterAsset.Create(new DspFilterOptions { FrequencyHz = 5_000f }))
            );
            DspGraphAsset graph = SourceAndBranchGraph(made);
            AudioFilterHost host = made.Track(new GameObject("edited-host")).AddComponent<AudioFilterHost>();
            host.enabled = false;
            host.Chain = chain;
            host.Graph = graph;

            Assert.That(host.TrySetChainParameter(0, "frequencyHz", 700f), Is.True);
            Assert.That(host.TrySetGraphParameter(new("branch", "frequencyHz", 0), 800f), Is.True);
            int editedWidth = host.ChannelCount;
            host.ProcessBuffer(new float[64 * editedWidth], editedWidth);
            DspChain liveChain = host.LiveChain;
            Assert.That(liveChain.Remove(liveChain[0]), Is.True);
            Assert.That(host.LiveGraph.TryFindNode("branch", out int branch), Is.True);
            Assert.That(host.LiveGraph.TryGetChain(branch, out DspChain liveBranch), Is.True);
            Assert.That(liveBranch.Remove(liveBranch[0]), Is.True);

            host.Chain = chain;
            host.Graph = graph;

            host.ProcessBuffer(new float[64 * editedWidth], editedWidth);
            Assert.That(ChainValue(host.LiveChain, 0, "frequencyHz"), Is.EqualTo(5_000f).Within(1e-3f), "the chain effect that moved keeps its value");
            Assert.That(GraphChainValue(host.LiveGraph, "branch", 0, "frequencyHz"), Is.EqualTo(3_500f).Within(1e-3f), "the graph effect that moved keeps its value");
            if (1 < editedWidth)
            {
                host.ProcessBuffer(new float[64], 1);
                Assert.That(ChainValue(host.LiveChain, 0, "frequencyHz"), Is.EqualTo(2_400f).Within(1e-3f), "the unedited mono chain shape restores its authored value");
                Assert.That(
                    GraphChainValue(host.LiveGraph, "branch", 0, "frequencyHz"),
                    Is.EqualTo(1_500f).Within(1e-3f),
                    "the unedited mono graph shape restores its authored value"
                );
            }
        }

        [Test]
        public void AppendingAStageToOneShapeStillRestoresEveryShapeForChainAndGraph()
        {
            using MadeObjects made = new();
            DspChainAsset chain = Chain(
                made,
                made.Track(DspFilterAsset.Create(new DspFilterOptions { FrequencyHz = 2_400f })),
                made.Track(DspFilterAsset.Create(new DspFilterOptions { FrequencyHz = 5_000f }))
            );
            DspGraphAsset graph = SourceAndBranchGraph(made);
            AudioFilterHost host = made.Track(new GameObject("appended-host")).AddComponent<AudioFilterHost>();
            host.enabled = false;
            host.Chain = chain;
            host.Graph = graph;

            Assert.That(host.TrySetChainParameter(0, "frequencyHz", 700f), Is.True);
            Assert.That(host.TrySetGraphParameter(new("branch", "frequencyHz", 0), 800f), Is.True);
            DspFilter appendedChainEffect = new() { FrequencyHz = 6_200f };
            host.LiveChain.Add(appendedChainEffect);
            Assert.That(host.LiveGraph.TryFindNode("branch", out int branch), Is.True);
            Assert.That(host.LiveGraph.TryGetChain(branch, out DspChain liveBranch), Is.True);
            DspFilter appendedGraphEffect = new() { FrequencyHz = 6_400f };
            liveBranch.Add(appendedGraphEffect);

            host.Chain = chain;
            host.Graph = graph;

            foreach (int channels in Shapes(host))
            {
                host.ProcessBuffer(new float[64 * channels], channels);
                Assert.That(ChainValue(host.LiveChain, 0, "frequencyHz"), Is.EqualTo(2_400f).Within(1e-3f), $"chain restores at {channels}ch after append");
                Assert.That(GraphChainValue(host.LiveGraph, "branch", 0, "frequencyHz"), Is.EqualTo(1_500f).Within(1e-3f), $"graph restores at {channels}ch after append");
            }

            Assert.That(appendedChainEffect.FrequencyHz, Is.EqualTo(6_200f));
            Assert.That(appendedGraphEffect.FrequencyHz, Is.EqualTo(6_400f));
        }

        [TestCase(float.NaN, 0, TestName = "A chain or graph slot does not remember a NaN authored value")]
        [TestCase(float.PositiveInfinity, 0, TestName = "A chain or graph slot does not remember an infinite authored value")]
        [TestCase(float.NegativeInfinity, 0, TestName = "A chain or graph slot does not remember a negative infinite authored value")]
        [TestCase(0.25f, 1, TestName = "A chain or graph slot remembers a finite authored value")]
        public void ASlotRemembersOnlyAFiniteAuthoredValue(float authored, int remembered)
        {
            using MadeObjects made = new();
            CustomParamAsset stage = made.Track(ScriptableObject.CreateInstance<CustomParamAsset>());
            stage.InitialValue = authored;
            DspChainSlot chainSlot = new(Chain(made, stage));
            chainSlot.Prepare(48_000, 256, 2);
            DspGraphSlot graphSlot = new(Graph(made, stage));
            graphSlot.Prepare(48_000, 256, 2);

            Assert.That(chainSlot.TrySetParameter(0, "customGain", 0.5f), Is.True, "the chain change lands");
            Assert.That(graphSlot.TrySetParameter(new("branch", "customGain", 0), 0.5f), Is.True, "the graph change lands");

            Assert.That(chainSlot.ChangedParameterCount, Is.EqualTo(remembered), "the chain slot");
            Assert.That(graphSlot.ChangedParameterCount, Is.EqualTo(remembered), "the graph slot");
        }

        [Test]
        public void ARestoreReturnsAWiredGraphParameterToItsKnobRatherThanTheWiredValue()
        {
            using MadeObjects made = new();
            DspChainAsset branch = Chain(made, made.Track(DspFilterAsset.Create(new DspFilterOptions { FrequencyHz = 1_000f })));
            DspGraphAsset graph = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[]
                        {
                            new DspGraphNode("in", null),
                            DspGraphNode.ForSource("clock", made.Track(DspClockAsset.Create(DspClockOptions.Default))),
                            new DspGraphNode("branch", branch),
                            new DspGraphNode("out", null),
                        },
                        Edges = new[]
                        {
                            new DspGraphEdge("in", "branch"),
                            DspGraphEdge.ForModulation("clock", new("branch", "frequencyHz"), 1f, 3_000f),
                            new DspGraphEdge("branch", "out"),
                        },
                        InputNode = "in",
                        OutputNode = "out",
                    }
                )
            );
            AudioFilterHost host = made.Track(new GameObject("wired-host")).AddComponent<AudioFilterHost>();
            host.enabled = false;
            host.Graph = graph;

            host.ProcessBuffer(new float[64], 1);
            Assert.That(GraphChainValue(host.LiveGraph, "branch", 0, "frequencyHz"), Is.GreaterThanOrEqualTo(3_000f), "the wire drives the cutoff of the shape that ran");
            Assert.That(host.TrySetGraphParameter(new("branch", "frequencyHz"), 800f), Is.True);

            // Process again so the wire updates its baseline to the live knob (800 Hz) and modulates the effect back >= 3,000 Hz.
            host.ProcessBuffer(new float[64], 1);
            Assert.That(GraphChainValue(host.LiveGraph, "branch", 0, "frequencyHz"), Is.GreaterThanOrEqualTo(3_000f));

            host.OnAudioConfigurationChanged(deviceChanged: true);
            Assert.That(GraphChainValue(host.LiveGraph, "branch", 0, "frequencyHz"), Is.EqualTo(800f).Within(1e-3f), "device change carries the live knob before any block runs");
            foreach (int channels in Shapes(host))
            {
                host.ProcessBuffer(new float[64 * channels], channels);
                DspGraph rebuilt = host.LiveGraph;
                Assert.That(rebuilt.TryFindNode("branch", out int branchNode), Is.True);
                Assert.That(rebuilt.TryGetChain(branchNode, out DspChain branchChain), Is.True);
                Assert.That(branchChain.TryGetParameter(0, "frequencyHz", out float liveVal), Is.True);
                float knob = rebuilt.UnmodulatedValue(branchNode, branchChain[0], "frequencyHz", liveVal) ?? liveVal;
                Assert.That(knob, Is.EqualTo(800f).Within(1e-3f), $"device change keeps the live knob under the wire at {channels}ch");
            }

            host.Graph = graph;
            Assert.That(GraphChainValue(host.LiveGraph, "branch", 0, "frequencyHz"), Is.EqualTo(1_000f).Within(1e-3f), "a new play starts from the knob under the wire");
        }

        [Test]
        public void DeviceRefreshDuringWarmStillPreservesLiveChangesOnRunningChainAndMixBus()
        {
            using MadeObjects made = new();
            DspChainAsset running = Chain(made, made.Track(DspFilterAsset.Create(new DspFilterOptions { FrequencyHz = 2_400f })));
            CallbackGainAsset warmEffect = made.Track(ScriptableObject.CreateInstance<CallbackGainAsset>());
            DspChainAsset warmed = Chain(made, warmEffect);

            AudioFilterHost host = made.Track(new GameObject("warm-refresh-host")).AddComponent<AudioFilterHost>();
            host.enabled = false;
            host.Chain = running;
            Assert.That(host.TrySetChainParameter(0, "frequencyHz", 720f), Is.True);
            DspChain hostBefore = host.LiveChain;

            bool fired = false;
            warmEffect.OnCreate = () =>
            {
                if (!fired)
                {
                    fired = true;
                    host.OnAudioConfigurationChanged(deviceChanged: true);
                }
            };
            host.Warm(warmed);
            Assert.That(fired, Is.True, "Warm must trigger the nested device refresh");
            Assert.That(host.LiveChain, Is.Not.SameAs(hostBefore), "Warm-triggered refresh must replace the running host chain");
            foreach (int channels in Shapes(host))
            {
                host.ProcessBuffer(new float[64 * channels], channels);
                Assert.That(ChainValue(host.LiveChain, 0, "frequencyHz"), Is.EqualTo(720f).Within(1e-3f), $"host keeps live change across Warm refresh at {channels}ch");
            }

            host.Chain = running;
            Assert.That(ChainValue(host.LiveChain, 0, "frequencyHz"), Is.EqualTo(2_400f).Within(1e-3f), "host still restores authored value after Warm refresh");

            AudioMixBus mixBus = made.Track(new GameObject("warm-refresh-bus")).AddComponent<AudioMixBus>();
            mixBus.Chain = running;
            Assert.That(mixBus.TrySetParameter(0, "frequencyHz", 680f), Is.True);
            DspChain busBefore = mixBus.LiveChain;
            fired = false;
            warmEffect.OnCreate = () =>
            {
                if (!fired)
                {
                    fired = true;
                    mixBus.OnAudioConfigurationChanged(deviceChanged: true);
                }
            };
            mixBus.Warm(warmed);
            Assert.That(fired, Is.True, "Warm must trigger the nested mix bus device refresh");
            Assert.That(mixBus.LiveChain, Is.Not.SameAs(busBefore), "Warm-triggered refresh must replace the running mix bus chain");
            foreach (int channels in Shapes(host))
            {
                mixBus.ProcessBuffer(new float[64 * channels], channels);
                Assert.That(ChainValue(mixBus.LiveChain, 0, "frequencyHz"), Is.EqualTo(680f).Within(1e-3f), $"mix bus keeps live change across Warm refresh at {channels}ch");
            }
        }

        [Test]
        public void ReentrantDeviceRefreshDuringPooledCopyLiveChangesPreservesEveryVoice()
        {
            using MadeObjects made = new();
            CallbackGainAsset effectAsset = made.Track(ScriptableObject.CreateInstance<CallbackGainAsset>());
            DspChainAsset cueChain = Chain(made, effectAsset);
            SfxCue cue = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(Clip(made)) }) { Loop = true, Chain = cueChain }));
            SfxPlayer player = made.Track(new GameObject("reentrant-copy-sfx")).AddComponent<SfxPlayer>();
            player.Library = made.Track(SfxLibrary.Create(new(cue) { VoiceCount = 2, LoopingVoiceLimit = 2 }));
            AudioFilterHost firstHost = player.GetMonitorSource(0).GetComponent<AudioFilterHost>();
            AudioFilterHost secondHost = player.GetMonitorSource(1).GetComponent<AudioFilterHost>();
            firstHost.enabled = false;
            secondHost.enabled = false;

            Assert.That(player.TryPlayLooping(cue, out SfxVoiceHandle first), Is.True);
            Assert.That(player.TryPlayLooping(cue, out SfxVoiceHandle second), Is.True);
            Assert.That(player.TrySetDspParameter(first, 0, "gain", 0.35f), Is.True);
            Assert.That(player.TrySetDspParameter(second, 0, "gain", 0.65f), Is.True);

            firstHost = player.GetMonitorSource(first.voice).GetComponent<AudioFilterHost>();
            secondHost = player.GetMonitorSource(second.voice).GetComponent<AudioFilterHost>();
            DspChain firstBefore = firstHost.LiveChain;
            DspChain secondBefore = secondHost.LiveChain;

            bool reentered = false;
            effectAsset.OnSetParameter = () =>
            {
                if (!reentered)
                {
                    reentered = true;
                    player.OnAudioConfigurationChanged(deviceChanged: true);
                }
            };

            player.OnAudioConfigurationChanged(deviceChanged: true);
            Assert.That(reentered, Is.True, "first CopyLiveChangesTo pass triggered a nested device refresh");
            Assert.That(firstHost.LiveChain, Is.Not.SameAs(firstBefore));
            Assert.That(secondHost.LiveChain, Is.Not.SameAs(secondBefore));

            foreach (int channels in Shapes(firstHost))
            {
                firstHost.ProcessBuffer(new float[64 * channels], channels);
                secondHost.ProcessBuffer(new float[64 * channels], channels);
                Assert.That(ChainValue(firstHost.LiveChain, 0, "gain"), Is.EqualTo(0.35f).Within(1e-3f), $"voice 0 keeps live gain across reentrant rebuild at {channels}ch");
                Assert.That(ChainValue(secondHost.LiveChain, 0, "gain"), Is.EqualTo(0.65f).Within(1e-3f), $"voice 1 keeps live gain across reentrant rebuild at {channels}ch");
            }

            // A live parameter tweak made to voice 0 while CopyLiveChangesTo is running must also survive publication.
            bool mutatedDuringCopy = false;
            effectAsset.OnSetParameter = () =>
            {
                if (!mutatedDuringCopy)
                {
                    mutatedDuringCopy = true;
                    Assert.That(player.TrySetDspParameter(first, 0, "gain", 0.85f), Is.True);
                }
            };

            player.OnAudioConfigurationChanged(deviceChanged: true);
            Assert.That(mutatedDuringCopy, Is.True);
            foreach (int channels in Shapes(firstHost))
            {
                firstHost.ProcessBuffer(new float[64 * channels], channels);
                Assert.That(ChainValue(firstHost.LiveChain, 0, "gain"), Is.EqualTo(0.85f).Within(1e-3f), $"mid-copy live tweak on voice 0 survives publication at {channels}ch");
            }

            // If a setter keeps mutating the source slot on every copy pass, abort publication instead of overwriting the newest accepted value.
            DspChain beforeAbortedRebuild = firstHost.LiveChain;
            int continuousMutations = 0;
            bool inSetter = false;
            effectAsset.OnSetParameter = () =>
            {
                if (inSetter)
                {
                    return;
                }

                inSetter = true;
                try
                {
                    ++continuousMutations;
                    float nextGain = 0.90f + (continuousMutations * 0.001f);
                    Assert.That(player.TrySetDspParameter(first, 0, "gain", nextGain), Is.True);
                }
                finally
                {
                    inSetter = false;
                }
            };

            player.OnAudioConfigurationChanged(deviceChanged: true);
            effectAsset.OnSetParameter = null;
            Assert.That(continuousMutations, Is.GreaterThanOrEqualTo(4), "all four copy passes observed a mid-copy source mutation");
            Assert.That(firstHost.LiveChain, Is.SameAs(beforeAbortedRebuild), "aborted rebuild must not publish a stale replacement over a newly accepted value");
            float expectedFinalGain = 0.90f + (continuousMutations * 0.001f);
            foreach (int channels in Shapes(firstHost))
            {
                firstHost.ProcessBuffer(new float[64 * channels], channels);
                Assert.That(
                    ChainValue(firstHost.LiveChain, 0, "gain"),
                    Is.EqualTo(expectedFinalGain).Within(1e-3f),
                    $"aborted rebuild preserves the latest accepted live gain at {channels}ch"
                );
            }

            player.StopAll();
        }

        [Test]
        public void PooledVoiceLiveDspChangesSurviveDeviceChangeInEveryShapeAndRestoreOnNextPlay()
        {
            using MadeObjects made = new();
            DspChainAsset cueChain = Chain(made, made.Track(DspFilterAsset.Create(new DspFilterOptions { FrequencyHz = 2_400f })));
            DspChainAsset playChain = Chain(made, made.Track(DspFilterAsset.Create(new DspFilterOptions { FrequencyHz = 3_200f })));
            DspChainAsset busChain = Chain(made, made.Track(DspFilterAsset.Create(new DspFilterOptions { FrequencyHz = 4_800f })));
            DspGraphAsset graph = SourceAndBranchGraph(made);
            SfxCue cue = made.Track(
                SfxCue.Create(
                    new SfxCueOptions(new[] { new SfxVariant(Clip(made)) })
                    {
                        Loop = true,
                        Chain = cueChain,
                        Graph = graph,
                    }
                )
            );
            SfxPlayer player = Player(made, SfxLibrary.Create(new(cue) { VoiceCount = 1, LoopingVoiceLimit = 1 }));
            player.BusChain = busChain;
            Assert.That(player.Warm(playChain, 1), Is.True);
            AudioFilterHost host = SyntheticVoiceHost(player);
            SfxPlayOptions options = SfxPlayOptions.Default.WithChain(playChain).WithChainMode(SfxDspOverrideMode.AppendAfterCue);

            Assert.That(player.TryPlayLooping(cue, options, out SfxVoiceHandle first), Is.True);
            Assert.That(player.TrySetDspParameter(first, 0, "frequencyHz", 620f), Is.True);
            Assert.That(player.TrySetDspParameter(first, 1, "frequencyHz", 740f), Is.True);
            Assert.That(player.TrySetGraphParameter(first, new("branch", "frequencyHz", 0), 860f), Is.True);
            Assert.That(player.TrySetGraphParameter(first, new("osc", "gain"), 0.55f), Is.True);
            Assert.That(host.TrySetBusParameter("frequencyHz", 980f), Is.True);

            DspChain oldChain = host.LiveChain;
            DspChain oldPlayChain = host.LivePlayChain;
            DspChain oldBus = host.LiveBusChain;
            DspGraph oldGraph = host.LiveGraph;

            // Both handlers may run in either order; test player then host, then host then player.
            player.OnAudioConfigurationChanged(deviceChanged: true);
            host.OnAudioConfigurationChanged(deviceChanged: true);
            Assert.That(host.LiveChain, Is.Not.SameAs(oldChain));
            Assert.That(host.LivePlayChain, Is.Not.SameAs(oldPlayChain));
            Assert.That(host.LiveBusChain, Is.Not.SameAs(oldBus));
            Assert.That(host.LiveGraph, Is.Not.SameAs(oldGraph));

            foreach (int channels in Shapes(host))
            {
                host.ProcessBuffer(new float[64 * channels], channels);
                string width = $" at {channels}ch";
                Assert.That(ChainValue(host.LiveChain, 0, "frequencyHz"), Is.EqualTo(620f).Within(1e-3f), "pooled chain survives rebuild" + width);
                Assert.That(ChainValue(host.LivePlayChain, 0, "frequencyHz"), Is.EqualTo(740f).Within(1e-3f), "pooled play chain survives rebuild" + width);
                Assert.That(GraphChainValue(host.LiveGraph, "branch", 0, "frequencyHz"), Is.EqualTo(860f).Within(1e-3f), "pooled graph chain survives rebuild" + width);
                Assert.That(GraphSourceValue(host.LiveGraph, "osc", "gain"), Is.EqualTo(0.55f).Within(1e-3f), "pooled graph source survives rebuild" + width);
                Assert.That(ChainValue(host.LiveBusChain, 0, "frequencyHz"), Is.EqualTo(980f).Within(1e-3f), "player bus survives rebuild" + width);
            }

            host.OnAudioConfigurationChanged(deviceChanged: true);
            player.OnAudioConfigurationChanged(deviceChanged: true);
            foreach (int channels in Shapes(host))
            {
                host.ProcessBuffer(new float[64 * channels], channels);
                Assert.That(ChainValue(host.LiveChain, 0, "frequencyHz"), Is.EqualTo(620f).Within(1e-3f), "second rebuild in reverse order keeps pooled chain");
                Assert.That(ChainValue(host.LivePlayChain, 0, "frequencyHz"), Is.EqualTo(740f).Within(1e-3f), "second rebuild in reverse order keeps pooled play chain");
                Assert.That(GraphChainValue(host.LiveGraph, "branch", 0, "frequencyHz"), Is.EqualTo(860f).Within(1e-3f), "second rebuild in reverse order keeps pooled graph");
                Assert.That(ChainValue(host.LiveBusChain, 0, "frequencyHz"), Is.EqualTo(980f).Within(1e-3f), "second rebuild in reverse order keeps player bus");
            }

            Assert.That(player.Stop(first), Is.True);
            Assert.That(player.TryPlayLooping(cue, options, out SfxVoiceHandle second), Is.True);
            foreach (int channels in Shapes(host))
            {
                host.ProcessBuffer(new float[64 * channels], channels);
                string width = $" at {channels}ch";
                Assert.That(ChainValue(host.LiveChain, 0, "frequencyHz"), Is.EqualTo(2_400f).Within(1e-3f), "next play restores chain" + width);
                Assert.That(ChainValue(host.LivePlayChain, 0, "frequencyHz"), Is.EqualTo(3_200f).Within(1e-3f), "next play restores play chain" + width);
                Assert.That(GraphChainValue(host.LiveGraph, "branch", 0, "frequencyHz"), Is.EqualTo(1_500f).Within(1e-3f), "next play restores graph chain" + width);
                Assert.That(GraphSourceValue(host.LiveGraph, "osc", "gain"), Is.EqualTo(0.25f).Within(1e-3f), "next play restores graph source" + width);
                Assert.That(ChainValue(host.LiveBusChain, 0, "frequencyHz"), Is.EqualTo(980f).Within(1e-3f), "bus stays changed until reassigned" + width);
            }

            player.BusChain = busChain;
            foreach (int channels in Shapes(host))
            {
                host.ProcessBuffer(new float[64 * channels], channels);
                Assert.That(ChainValue(host.LiveBusChain, 0, "frequencyHz"), Is.EqualTo(4_800f).Within(1e-3f), $"reassigning bus restores authored cutoff at {channels}ch");
            }

            Assert.That(player.Stop(second), Is.True);
        }

        [Test]
        public void APooledVoiceStartsEachPlayFromTheAuthoredParameters()
        {
            using MadeObjects made = new();
            DspChainAsset chain = Chain(made, made.Track(DspFilterAsset.Create(new DspFilterOptions { FrequencyHz = 2_400f, Quality = 0.75f })));
            DspGraphAsset graph = Graph(made, made.Track(DspFilterAsset.Create(new DspFilterOptions { FrequencyHz = 1_900f, Quality = 0.85f })));
            SfxCue cue = made.Track(
                SfxCue.Create(
                    new SfxCueOptions(new[] { new SfxVariant(Clip(made)) })
                    {
                        Graph = graph,
                        Loop = true,
                        Chain = chain,
                    }
                )
            );
            SfxPlayer player = Player(made, SfxLibrary.Create(new(cue) { VoiceCount = 1 }));
            AudioFilterHost host = SyntheticVoiceHost(player);

            DspChainAsset muffle = Chain(made, made.Track(DspFilterAsset.Create(new DspFilterOptions { FrequencyHz = 600f })));
            Assert.That(player.TryPlayDrivenLoop(cue, out SfxVoiceHandle first), Is.True);
            host.PlayChain = muffle;
            Assert.That(host.TrySetChainParameter("frequencyHz", 333f), Is.True);
            Assert.That(host.TrySetGraphParameter(new("branch", "frequencyHz", 0), 444f), Is.True);
            Assert.That(player.RestartLoop(first), Is.True);
            Assert.That(host.PlayChain == muffle, Is.True, "a restart keeps the play's own chain");
            foreach (int channels in Shapes(host))
            {
                host.ProcessBuffer(new float[64 * channels], channels);
                Assert.That(ChainValue(host.LiveChain, 0, "frequencyHz"), Is.EqualTo(333f).Within(1e-3f), $"a restarted loop keeps its change at {channels} channels");
            }

            Assert.That(player.Stop(first), Is.True);
            Assert.That(player.TryPlayDrivenLoop(cue, out SfxVoiceHandle second), Is.True);
            Assert.That(host.PlayChain == null, Is.True, "a new play clears the last play's own chain");
            Assert.That(host.LivePlayChain == null, Is.True);
            foreach (int channels in Shapes(host))
            {
                host.ProcessBuffer(new float[64 * channels], channels);
                Assert.That(ChainValue(host.LiveChain, 0, "frequencyHz"), Is.EqualTo(2_400f).Within(1e-3f), $"the chain change ended with its play at {channels} channels");
                Assert.That(
                    GraphChainValue(host.LiveGraph, "branch", 0, "frequencyHz"),
                    Is.EqualTo(1_900f).Within(1e-3f),
                    $"the graph change ended with its play at {channels} channels"
                );
            }

            Assert.That(player.Stop(second), Is.True);
        }

        [Test]
        public void AMusicPlayClearsThePlayChainOfTheVoiceItStarts()
        {
            using MadeObjects made = new();
            MusicTrack first = made.Track(MusicTrack.Create(new MusicTrackOptions(Clip(made))));
            MusicTrack second = made.Track(MusicTrack.Create(new MusicTrackOptions(Clip(made))));
            MusicPlayer player = made.Track(new GameObject("music")).AddComponent<MusicPlayer>();
            player.Library = made.Track(MusicLibrary.Create(new(first, second) { FadeInSeconds = 0f, FadeOutSeconds = 0f }));
            DspChainAsset muffle = Chain(made, made.Track(DspFilterAsset.Create(new DspFilterOptions { FrequencyHz = 600f })));

            player.Play(first);
            AudioFilterHost[] hosts = player.GetComponentsInChildren<AudioFilterHost>();
            Assert.That(hosts.Length, Is.GreaterThan(1), "a music player keeps several voices");
            foreach (AudioFilterHost host in hosts)
            {
                host.PlayChain = muffle;
            }

            player.Play(second);

            int cleared = 0;
            foreach (AudioFilterHost host in hosts)
            {
                if (host.PlayChain == null)
                {
                    ++cleared;
                }
            }

            Assert.That(cleared, Is.EqualTo(1), "only the voice that starts the track clears its play chain");
        }

        private readonly struct StageValues
        {
            public readonly float Chain;
            public readonly float Custom;
            public readonly float PlayChain;
            public readonly float Bus;
            public readonly float GraphChain;
            public readonly float GraphSource;

            public StageValues(float chain, float custom, float playChain, float bus, float graphChain, float graphSource)
            {
                Chain = chain;
                Custom = custom;
                PlayChain = playChain;
                Bus = bus;
                GraphChain = graphChain;
                GraphSource = graphSource;
            }
        }

        private sealed class StageRecorderAsset : DspEffectAsset
        {
            public string Tag { get; set; }
            public List<string> Trace { get; set; }
            public Action<float[]> OnEnter { get; set; }

            public override DspEffect CreateEffect()
            {
                return new StageRecorderEffect(Tag, Trace, OnEnter);
            }

            public override string Describe()
            {
                return Tag ?? "Stage Recorder";
            }
        }

        private sealed class StageRecorderEffect : DspEffect
        {
            public override string DisplayName => _tag ?? "Stage Recorder";

            private readonly string _tag;
            private readonly List<string> _trace;
            private readonly Action<float[]> _onEnter;

            public StageRecorderEffect(string tag, List<string> trace, Action<float[]> onEnter)
            {
                _tag = tag;
                _trace = trace;
                _onEnter = onEnter;
            }

            public override void Process(float[] buffer, int offset, int count, int channels)
            {
                _onEnter?.Invoke(buffer);
                _trace?.Add(_tag);
            }

            protected override void PrepareCore(int sampleRate, int maxBlockSize, int channels) { }
        }

        private sealed class CustomParamAsset : DspEffectAsset
        {
            public float InitialValue { get; set; } = 1f;

            public override DspEffect CreateEffect()
            {
                return new CustomParamEffect(InitialValue);
            }

            public override string Describe()
            {
                return "Custom Param";
            }
        }

        private sealed class CustomParamEffect : DspEffect
        {
            public override string DisplayName => "Custom Param";

            private float _gain;

            public CustomParamEffect(float initialValue)
            {
                _gain = initialValue;
            }

            public override void Process(float[] buffer, int offset, int count, int channels)
            {
                int end = offset + count;
                for (int index = offset; index < end; ++index)
                {
                    buffer[index] *= _gain;
                }
            }

            public override bool TrySetParameter(string parameterKey, float value)
            {
                if (!string.Equals(parameterKey, "customGain", StringComparison.Ordinal) || !AudioMath.IsFinite(value))
                {
                    return false;
                }

                _gain = value;
                return true;
            }

            public override bool TryGetParameter(string parameterKey, out float value)
            {
                if (string.Equals(parameterKey, "customGain", StringComparison.Ordinal))
                {
                    value = _gain;
                    return true;
                }

                value = 0f;
                return false;
            }

            protected override void PrepareCore(int sampleRate, int maxBlockSize, int channels) { }
        }

        private sealed class BlockingGainAsset : DspEffectAsset
        {
            public ManualResetEventSlim Entered { get; set; }
            public ManualResetEventSlim Release { get; set; }

            public override DspEffect CreateEffect()
            {
                return new BlockingGainEffect(this);
            }

            public override string Describe()
            {
                return "Blocking Gain";
            }
        }

        private sealed class BlockingGainEffect : DspEffect
        {
            public override string DisplayName => "Blocking Gain";

            private readonly BlockingGainAsset _owner;

            public BlockingGainEffect(BlockingGainAsset owner)
            {
                _owner = owner;
            }

            public override void Process(float[] buffer, int offset, int count, int channels)
            {
                ManualResetEventSlim entered = _owner.Entered;
                ManualResetEventSlim release = _owner.Release;
                if (entered != null && release != null)
                {
                    entered.Set();
                    _ = release.Wait(TimeSpan.FromSeconds(5));
                }
            }

            protected override void PrepareCore(int sampleRate, int maxBlockSize, int channels) { }
        }

        private sealed class CallbackGainAsset : DspEffectAsset
        {
            public float Gain { get; set; } = 1f;
            public Action OnCreate { get; set; }
            public Action OnSetParameter { get; set; }

            public override DspEffect CreateEffect()
            {
                OnCreate?.Invoke();
                return new GainEffect(Gain, this);
            }

            public override string Describe()
            {
                return "Callback Gain";
            }
        }

        private sealed class GainEffect : DspEffect
        {
            public override string DisplayName => "Gain";

            private readonly CallbackGainAsset _owner;
            private float _gain;

            public GainEffect(float gain, CallbackGainAsset owner = null)
            {
                _gain = gain;
                _owner = owner;
            }

            public override bool TryGetParameter(string parameterKey, out float value)
            {
                if (string.Equals(parameterKey, "gain", StringComparison.Ordinal))
                {
                    value = _gain;
                    return true;
                }

                value = 0f;
                return false;
            }

            public override bool TrySetParameter(string parameterKey, float value)
            {
                if (!string.Equals(parameterKey, "gain", StringComparison.Ordinal))
                {
                    return false;
                }

                _gain = value;
                if (_owner != null)
                {
                    _owner.OnSetParameter?.Invoke();
                }

                return true;
            }

            public override void Process(float[] buffer, int offset, int count, int channels)
            {
                int end = offset + count;
                for (int index = offset; index < end; ++index)
                {
                    buffer[index] *= _gain;
                }
            }

            protected override void PrepareCore(int sampleRate, int maxBlockSize, int channels) { }
        }

        // In this test the main thread drives ProcessBuffer, so it can send a real signal during the old block.
        private sealed class SignalOnce : DspEffect
        {
            public override string DisplayName => "Signal";

            public Action signal;

            public override void Process(float[] buffer, int offset, int count, int channels) { }

            public override void Reset()
            {
                Action once = signal;
                signal = null;
                once?.Invoke();
            }

            protected override void PrepareCore(int sampleRate, int maxBlockSize, int channels) { }
        }
    }
}
