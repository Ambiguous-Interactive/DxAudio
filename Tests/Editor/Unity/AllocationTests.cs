namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System;
    using System.Text.RegularExpressions;
    using NUnit.Framework;
    using Unity.Profiling;
    using UnityEngine;
    using UnityEngine.TestTools;
    using WallstopStudios.DxAudio.Editor;
    using Stopwatch = System.Diagnostics.Stopwatch;

    /// <summary>Checks managed allocations during warmed play and render calls.</summary>
    public sealed class AllocationTests
    {
        private const int MeasuredCalls = 100_000;
        private const int WarmupCalls = 1_024;

        internal static long AllocationEvents(Action run, int count)
        {
            // The process heap also includes allocations from other editor threads.
            using ProfilerRecorder recorder = new(
                ProfilerCategory.Internal,
                "GC.Alloc",
                1,
                ProfilerRecorderOptions.SumAllSamplesInFrame | ProfilerRecorderOptions.CollectOnlyOnCurrentThread
            );
            Assert.That(recorder.Valid, Is.True, "Unity must expose the GC.Alloc marker.");
            recorder.Start();
            for (int index = 0; index < count; ++index)
            {
                run();
            }

            recorder.Stop();
            return recorder.Count == 0 ? 0 : recorder.GetSample(0).Count;
        }

        private static SfxPlayer SfxPlayer(MadeObjects made, SfxLibrary library)
        {
            made.Track(library);
            SfxPlayer player = made.Track(new GameObject("sfx")).AddComponent<SfxPlayer>();
            player.Library = library;
            return player;
        }

        private static SfxCue Cue(MadeObjects made, string key = null, SfxPriority priority = SfxPriority.Medium)
        {
            return made.Track(
                SfxCue.Create(new[] { new SfxVariant(Clip(made)), new SfxVariant(Clip(made)) }, key: key, loop: false, minimumIntervalSeconds: 0f, priority: priority)
            );
        }

        private static AudioClip Clip(MadeObjects made)
        {
            return made.Track(AudioClip.Create("test clip", 4_000, 1, 8_000, stream: false));
        }

        private static void AssertPooledPlayDoesNotAllocate(MadeObjects made, SfxCue cue)
        {
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new[] { cue }, voiceCount: 1));
            AudioSource voice = player.GetComponentInChildren<AudioSource>();
            Assert.That(voice != null, Is.True, "The cue must use a pooled source.");
            int started = 0;
            void PlayAndRelease()
            {
                if (player.Play(cue))
                {
                    ++started;
                }

                voice.Stop();
            }

            for (int index = 0; index < WarmupCalls; ++index)
            {
                PlayAndRelease();
            }

            Assert.That(started, Is.EqualTo(WarmupCalls));
            started = 0;
            long allocations = AllocationEvents(PlayAndRelease, MeasuredCalls);

            Assert.That(started, Is.EqualTo(MeasuredCalls), "Every measured play must reach the DSP host.");
            Assert.That(allocations, Is.Zero);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void PlayingACueOnAFullPoolDoesNotAllocate(bool varyPlayback)
        {
            using MadeObjects made = new();
            SfxVariation variation = new(true, -50f, 50f, -1.5f, 0f)
            {
                UseShuffle = true,
                UseLowPass = true,
                MinimumLowPassHertz = 4_000f,
                MaximumLowPassHertz = 12_000f,
            };
            SfxCue cue = varyPlayback
                ? made.Track(
                    SfxCue.CreateWithVariation(
                        new[] { new SfxVariant(Clip(made), 0f, -3f), new SfxVariant(Clip(made)), new SfxVariant(Clip(made)) },
                        variation,
                        minimumIntervalSeconds: 0f
                    )
                )
                : Cue(made);
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new[] { cue }, voiceCount: 4));
            Action play = () => player.Play(cue);
            for (int index = 0; index < WarmupCalls; ++index)
            {
                play();
            }

            long allocations = AllocationEvents(play, MeasuredCalls);

            Assert.That(allocations, Is.Zero, $"Play allocated {allocations} times over {MeasuredCalls:N0} plays.");
        }

        [Test]
        public void PlayingByKeyDoesNotAllocate()
        {
            using MadeObjects made = new();
            SfxCue cue = Cue(made, key: "hit");
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new[] { cue }, voiceCount: 4));
            Action play = () => player.Play("hit");
            for (int index = 0; index < WarmupCalls; ++index)
            {
                play();
            }

            long allocations = AllocationEvents(play, MeasuredCalls);

            Assert.That(allocations, Is.Zero, $"Keyed Play allocated {allocations} times over {MeasuredCalls:N0} plays.");
        }

        [Test]
        public void PlayingWithTheMixMonitorEnabledDoesNotAllocate()
        {
            using MadeObjects made = new();
            SfxCue cue = Cue(made, key: "hit", priority: SfxPriority.Low);
            SfxCue high = Cue(made, key: "high", priority: SfxPriority.High);
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new[] { cue, high }, voiceCount: 1));
            AudioSource voice = player.GetComponentInChildren<AudioSource>();
            Assert.That(voice != null, Is.True, "The cue must use a pooled source.");
            MusicPlayer music = made.Track(new GameObject("music")).AddComponent<MusicPlayer>();
            MusicTrack track = made.Track(MusicTrack.Create(cue.Variants[0].Clip));
            music.Paused = true;
            music.Play(track);
            DxAudioMixMonitorWindow monitor = made.Track(ScriptableObject.CreateInstance<DxAudioMixMonitorWindow>());
            MusicDuck duck = made.Track(MusicDuck.Create(MusicDuckHolders.Many, 0.5f, applySeconds: 0f));
            for (int hold = 0; hold < monitor.Timeline.DuckCapacity; ++hold)
            {
                music.Duck(duck);
            }

            monitor.SelectPlayers(player, music);
            monitor.SetPlayerAudition(forSfx: true, -6f, muted: false, solo: true);
            if (!Application.isBatchMode)
            {
                monitor.Show();
            }

            int steals = 0;
            void PlayStealAndDrop()
            {
                if (
                    player.Play("hit")
                    && player.TryObserveVoiceState(0, out _, out _, out _, out int victim, out _)
                    && player.Play("high")
                    && player.TryObserveVoiceState(0, out _, out _, out _, out _, out int stolenPlaybackId)
                    && victim != 0
                    && stolenPlaybackId == victim
                )
                {
                    ++steals;
                }

                voice.Stop();
                player.Play("missing");
            }

            for (int index = 0; index < WarmupCalls; ++index)
            {
                PlayStealAndDrop();
            }

            monitor.SamplePlayer();
            int before = monitor.Capture.Counts.notPlayable;
            steals = 0;
            long allocations = AllocationEvents(PlayStealAndDrop, MeasuredCalls);
            monitor.SamplePlayer();
            player.Paused = true;
            Assert.That(player.Play(cue), Is.True);
            for (int index = 0; index < WarmupCalls; ++index)
            {
                monitor.SamplePlayer();
            }

            Assert.That(monitor.Timeline.Clip(monitor.Timeline.Count - 1, 0).clip != null, Is.True);
            Assert.That(monitor.Timeline.VoicePeaks(monitor.Timeline.Count - 1, 0) != null, Is.True);
            Assert.That(monitor.Timeline.Deck(monitor.Timeline.Count - 1, 0).track, Is.SameAs(track));
            Assert.That(monitor.Timeline.DuckHold(monitor.Timeline.Count - 1, monitor.Timeline.DuckCapacity - 1).reason, Is.SameAs(duck));
            long samplingAllocations = AllocationEvents(monitor.SamplePlayer, MeasuredCalls);

            Assert.That(steals, Is.EqualTo(MeasuredCalls));
            Assert.That(monitor.Capture.Counts.notPlayable - before, Is.EqualTo(MeasuredCalls));
            Assert.That(allocations, Is.Zero, $"Play and steal allocated {allocations} times over {MeasuredCalls:N0} cue pairs.");
            Assert.That(samplingAllocations, Is.Zero, $"Sampling allocated {samplingAllocations} times over {MeasuredCalls:N0} reads.");
        }

        [Test]
        public void MixMonitorMeasuresOnlyTheSelectedPlayersPlayCalls()
        {
            using MadeObjects made = new();
            SfxCue cue = Cue(made, "hit");
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new[] { cue }, voiceCount: 1));
            SfxPlayer other = SfxPlayer(made, SfxLibrary.Create(new[] { cue }, voiceCount: 1));
            DxAudioMixMonitorWindow monitor = made.Track(ScriptableObject.CreateInstance<DxAudioMixMonitorWindow>());
            monitor.SelectPlayers(player, null);
            AudioSource source = player.GetMonitorSource(0);
            Assert.That(source != null, Is.True);
            int started = 0;
            void PlayAndStop()
            {
                if (player.Play("hit"))
                {
                    ++started;
                }
                source.Stop();
            }

            _ = player.Play("missing");
            _ = player.Play((SfxCue)null, Vector3.zero);
            for (int index = 0; index < WarmupCalls; ++index)
            {
                PlayAndStop();
            }

            Action play = PlayAndStop;
            started = 0;
            Stopwatch elapsed = Stopwatch.StartNew();
            long unmeasured = AllocationEvents(play, MeasuredCalls);
            double unmeasuredMilliseconds = elapsed.Elapsed.TotalMilliseconds;
            Assert.That(started, Is.EqualTo(MeasuredCalls));
            monitor.SetPerformanceCapture(true);
            Assert.That(monitor.PlayAllocationEvents.HasValue, Is.False);
            for (int index = 0; index < WarmupCalls; ++index)
            {
                PlayAndStop();
            }
            started = 0;
            elapsed.Restart();
            long measured = AllocationEvents(play, MeasuredCalls);
            elapsed.Stop();

            monitor.SamplePlayer();
            TestContext.Out.WriteLine(
                $"Mix Monitor Play probe over {MeasuredCalls} single-voice plays on {SystemInfo.processorType}. "
                    + $"Off {unmeasuredMilliseconds:F3} ms, {unmeasured} allocation events. On {elapsed.Elapsed.TotalMilliseconds:F3} ms, {measured} allocation events."
            );
            Assert.That(started, Is.EqualTo(MeasuredCalls));
            Assert.That(unmeasured, Is.Zero);
            Assert.That(measured, Is.Zero);
            Assert.That(monitor.PlayAllocationEvents, Is.Zero);

            const int PayloadBytes = 4_096;
            Action<SfxCue, SfxDropReason> allocate = static (_, _) => GC.KeepAlive(new byte[PayloadBytes]);
            allocate(null, default);
            other.CueDropped += allocate;
            Assert.That(other.Play("missing"), Is.False);
            GC.KeepAlive(new byte[PayloadBytes]);
            monitor.SamplePlayer();
            Assert.That(monitor.PlayAllocationEvents, Is.Zero);

            player.CueDropped += allocate;
            Assert.That(player.Play("missing"), Is.False);
            monitor.SamplePlayer();
            Assert.That(monitor.PlayAllocationEvents, Is.EqualTo(1L));
            Assert.That(player.Play((SfxCue)null, Vector3.zero), Is.False);
            monitor.SamplePlayer();
            Assert.That(monitor.PlayAllocationEvents, Is.EqualTo(2L));

            player.CueDropped -= allocate;
            PlayAndStop();
            monitor.SamplePlayer();
            Assert.That(monitor.PlayAllocationEvents, Is.EqualTo(2L));

            monitor.ToggleCapture();
            player.CueDropped += allocate;
            Assert.That(player.Play("missing"), Is.False);
            monitor.SamplePlayer();
            Assert.That(monitor.PlayAllocationEvents, Is.EqualTo(2L));
            monitor.ToggleCapture();
            Assert.That(monitor.PlayAllocationEvents.HasValue, Is.False);
            PlayAndStop();
            monitor.SamplePlayer();
            Assert.That(monitor.PlayAllocationEvents, Is.Zero);

            made.DestroyNow(monitor);
            DxAudioMixMonitorWindow next = made.Track(ScriptableObject.CreateInstance<DxAudioMixMonitorWindow>());
            next.SelectPlayers(player, null);
            next.SetPerformanceCapture(true);
            PlayAndStop();
            next.SamplePlayer();
            Assert.That(next.PlayAllocationEvents, Is.Zero);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void MixMonitorTimesManagedDspInTheCurrentSampleInterval(bool master)
        {
            using MadeObjects made = new();
            GameObject owner = made.Track(new GameObject("DSP timing probe"));
            owner.SetActive(false);
            DspChainAsset chain = made.Track(DspChainAsset.Create(new[] { made.Track(DspDistortionAsset.Create()) }));
            Action<float[], int> process;
            if (master)
            {
                AudioMixBus bus = owner.AddComponent<AudioMixBus>();
                bus.Chain = chain;
                process = bus.ProcessBuffer;
            }
            else
            {
                AudioFilterHost host = owner.AddComponent<AudioFilterHost>();
                host.BusChain = chain;
                process = host.ProcessBuffer;
            }

            DxAudioMixMonitorWindow monitor = made.Track(ScriptableObject.CreateInstance<DxAudioMixMonitorWindow>());
            const int Channels = 2;
            float[] block = new float[512 * Channels];
            void ProcessSignal()
            {
                Array.Fill(block, 1f);
                process(block, Channels);
            }

            Action run = ProcessSignal;
            run();
            Assert.That(block[0], Is.GreaterThan(0f).And.LessThan(1f));
            for (int index = 0; index < WarmupCalls; ++index)
            {
                run();
            }

            Stopwatch elapsed = Stopwatch.StartNew();
            long unmeasured = AllocationEvents(run, WarmupCalls);
            double unmeasuredMilliseconds = elapsed.Elapsed.TotalMilliseconds;
            monitor.SetPerformanceCapture(true);
            for (int index = 0; index < WarmupCalls; ++index)
            {
                run();
            }
            monitor.SamplePlayer();
            elapsed.Restart();
            long allocations = AllocationEvents(run, WarmupCalls);
            elapsed.Stop();
            monitor.SamplePlayer();
            double dspMilliseconds = monitor.DspMilliseconds;
            TestContext.Out.WriteLine(
                $"Mix Monitor DSP probe over {WarmupCalls} stereo blocks of 512 frames on {SystemInfo.processorType}. Master {master}. "
                    + $"Off {unmeasuredMilliseconds:F3} ms. On {elapsed.Elapsed.TotalMilliseconds:F3} ms. DSP {dspMilliseconds:F3} ms."
            );
            Assert.That(unmeasured, Is.Zero);
            Assert.That(allocations, Is.Zero);
            Assert.That(dspMilliseconds, Is.GreaterThan(0d).And.LessThanOrEqualTo(elapsed.Elapsed.TotalMilliseconds));

            monitor.SamplePlayer();
            Assert.That(monitor.DspMilliseconds, Is.Zero);
            run();
            monitor.SamplePlayer();
            double frozenMilliseconds = monitor.DspMilliseconds;
            monitor.ToggleCapture();
            run();
            monitor.SamplePlayer();
            Assert.That(monitor.DspMilliseconds, Is.EqualTo(frozenMilliseconds));
            monitor.ToggleCapture();
            monitor.SamplePlayer();
            Assert.That(monitor.DspMilliseconds, Is.Zero);
        }

        [TestCase(2, 1f)]
        [TestCase(8, 1f)]
        [TestCase(2, 0.5f)]
        [TestCase(8, 0.5f)]
        public void AListenerPeakTapDoesNotAllocate(int channels, float gain)
        {
            using MadeObjects made = new();
            GameObject host = made.Track(new GameObject("listener tap probe"));
            host.SetActive(false);
            AudioMixBus bus = host.AddComponent<AudioMixBus>();
            Assert.That(bus.TryAttachPeakTap(out StereoPeakTap tap), Is.True);
            tap.AuditionGain = gain;
            float[] block = new float[512 * channels];
            int queuedBlocks = 0;
            bool lostAudio = false;
            float peak = 0f;
            void ProcessBlock()
            {
                block[0] = 0.5f;
                block[1] = -0.25f;
                bus.ProcessBuffer(block, channels);
                if (++queuedBlocks == 16)
                {
                    queuedBlocks = 0;
                    if (tap.TryReadTruePeak(out float value, out bool overrun))
                    {
                        peak = Math.Max(peak, value);
                    }

                    lostAudio = lostAudio || overrun;
                }
            }

            for (int index = 0; index < WarmupCalls; ++index)
            {
                ProcessBlock();
            }

            _ = tap.TryRead(out _, out _);
            peak = 0f;
            Debug.Log($"Measure listener tap allocations over {MeasuredCalls} blocks of 512 frames and {channels} channels.");
            long allocations = AllocationEvents(ProcessBlock, MeasuredCalls);
            Debug.Log($"Listener tap recorded {allocations} allocation events.");
            Assert.That(tap.TryRead(out float left, out float right), Is.True);
            Assert.That(left, Is.EqualTo(0.5f * gain));
            Assert.That(right, Is.EqualTo(0.25f * gain));
            Assert.That(peak, Is.EqualTo(0.5f * gain));
            Assert.That(lostAudio, Is.False);
            Assert.That(allocations, Is.Zero);
        }

        [TestCase("Distortion")]
        [TestCase("Delay")]
        [TestCase("Noise Gate")]
        [TestCase("Chorus")]
        [TestCase("Tremolo")]
        [TestCase("Phaser")]
        [TestCase("Reverb")]
        [TestCase("Stereo Width")]
        public void PlayingACueWithAChainDoesNotAllocate(string stage)
        {
            using MadeObjects made = new();
            DspEffectAsset effect = stage switch
            {
                "Distortion" => made.Track(DspDistortionAsset.Create()),
                "Delay" => made.Track(DspDelayAsset.Create(DspDelay.MaximumDelaySeconds)),
                "Chorus" => made.Track(DspChorusAsset.Create()),
                "Tremolo" => made.Track(DspTremoloAsset.Create()),
                "Phaser" => made.Track(DspPhaserAsset.Create()),
                "Reverb" => made.Track(DspReverbAsset.Create()),
                "Stereo Width" => made.Track(DspStereoWidthAsset.Create(0.5f)),
                _ => made.Track(DspNoiseGateAsset.Create()),
            };
            DspChainAsset chain = made.Track(DspChainAsset.Create(new[] { made.Track(DspLimiterAsset.Create()), effect }));
            SfxCue cue = made.Track(SfxCue.Create(new[] { new SfxVariant(Clip(made)) }, minimumIntervalSeconds: 0f, chain: chain));
            AssertPooledPlayDoesNotAllocate(made, cue);
        }

        [TestCase("Delay", TestName = "Rendering delay across reset and repeat does not allocate")]
        [TestCase("Distortion", TestName = "Rendering distortion across reset and repeat does not allocate")]
        [TestCase("Chorus", TestName = "Rendering chorus across reset and repeat does not allocate")]
        [TestCase("Tremolo", TestName = "Rendering tremolo across reset and repeat does not allocate")]
        [TestCase("Phaser", TestName = "Rendering phaser across reset and repeat does not allocate")]
        [TestCase("Reverb", TestName = "Rendering reverb across reset and repeat does not allocate")]
        [TestCase("Stereo Width", TestName = "Rendering stereo width across reset and repeat does not allocate")]
        public void RenderingAcrossResetAndRepeatDoesNotAllocate(string stage)
        {
            const int Channels = 2;
            const int Frames = 1_024;
            const int Blocks = 128;
            DspEffect effect = stage switch
            {
                "Distortion" => new DspDistortion(),
                "Chorus" => new DspChorus { DepthSeconds = DspChorus.MaximumDepthSeconds },
                "Tremolo" => new DspTremolo { RateHertz = DspTremolo.MaximumRateHertz, Depth = 1f },
                "Phaser" => new DspPhaser { RateHertz = DspPhaser.MaximumRateHertz, Depth = 1f },
                "Reverb" => new DspReverb { DecaySeconds = DspReverb.MaximumDecaySeconds, WetLevel = 1f },
                "Stereo Width" => new DspStereoWidth { Width = 0.5f },
                _ => new DspDelay { DelaySeconds = DspDelay.MaximumDelaySeconds },
            };
            Assert.That(effect.TryPrepare(48_000, Frames, Channels), Is.True);
            float[] audio = new float[Frames * Channels];
            Action render = () =>
            {
                audio[0] = 0.125f;
                effect.Process(audio, 0, audio.Length, Channels);
            };

            for (int index = 0; index < Blocks; ++index)
            {
                render();
            }

            Action resetAndRepeat = () =>
            {
                effect.Reset();
                render();
            };
            resetAndRepeat();
            long resetAllocations = AllocationEvents(resetAndRepeat, Blocks);
            long allocations = AllocationEvents(render, Blocks);

            Assert.That(resetAllocations, Is.Zero, "Reset and the first render must stay allocation-free.");

            Assert.That(allocations, Is.Zero, "Rendering must stay allocation-free after the effect resets.");
        }

        [Test]
        public void RenderingANoiseGateThroughOpenAndCloseDoesNotAllocate()
        {
            const int Frames = 1_024;
            const int Channels = 2;
            DspNoiseGate gate = new();
            Assert.That(gate.TryPrepare(48_000, Frames, Channels), Is.True);
            float[] input = new float[Frames * Channels];
            float[] audio = new float[input.Length];
            for (int frame = 0; frame < Frames; ++frame)
            {
                input[frame * Channels + 1] = frame % 128 < 64 ? 0.001f : 0.25f;
            }

            Action render = () =>
            {
                Array.Copy(input, audio, input.Length);
                gate.Process(audio, 0, audio.Length, Channels);
            };
            for (int index = 0; index < WarmupCalls; ++index)
            {
                render();
            }

            gate.Reset();
            long allocations = AllocationEvents(render, MeasuredCalls);

            Assert.That(allocations, Is.Zero);
        }

        [Test]
        public void GraphAuditionMetersAndSpectrumDoNotAllocateAtFullCapacity()
        {
            const int Rate = 48_000;
            const int Frames = 1_024;
            const int Channels = 2;
            DspGraph graph = new();
            for (int node = 0; node < DspGraph.MaximumNodes; ++node)
            {
                DspChain chain = new();
                chain.Add(new DspLimiter { LookaheadSeconds = 0.001f });
                Assert.That(graph.TryAddNode(chain, out _), Is.True);
            }

            for (int step = 1; graph.EdgeCount < DspGraph.MaximumEdges; ++step)
            {
                for (int from = 0; from + step < DspGraph.MaximumNodes && graph.EdgeCount < DspGraph.MaximumEdges; ++from)
                {
                    Assert.That(graph.TryAddEdge(from, from + step), Is.True);
                }
            }

            Assert.That(graph.TryPrepare(Rate, Frames, Channels, 0, DspGraph.MaximumNodes - 1), Is.True);
            DspGraphSpectrumTap spectrum = new(Rate, Frames);
            spectrum.Select(DspGraph.MaximumNodes / 2);
            DspGraphMeterTap meters = new(Rate, spectrum);
            DspAuditionProcessor processor = new(Rate, Frames, Channels);
            DspAuditionProcessor.Path path = new(Frames, Channels, null, graph, graphMeters: meters);
            processor.Publish(new DspAuditionProcessor.Revision(1, new[] { null, path }));
            float[] pcm = new float[Frames * Channels];

            float[] input = new float[pcm.Length];
            float[] output = new float[pcm.Length];
            int captured = 0;

            void Render()
            {
                Array.Fill(pcm, 0.001f);
                processor.Process(pcm, Channels);
                if (spectrum.TryRead(input, output))
                {
                    ++captured;
                }
            }

            for (int pass = 0; pass < 32; ++pass)
            {
                Render();
            }

            Assert.That(AllocationEvents(Render, 256), Is.Zero);
            Assert.That(processor.ProcessedBlocks, Is.EqualTo(288));
            Assert.That(captured, Is.EqualTo(288));
            Assert.That(output[Frames], Is.Positive);
            Assert.That(meters.ReadNode(DspGraph.MaximumNodes - 1).Right, Is.Positive);
            Assert.That(meters.ReadEdge(DspGraph.MaximumEdges - 1).Left, Is.Positive);
        }

        [TestCase("Distortion", TestName = "Playing a cue with distortion in a graph does not allocate")]
        [TestCase("Chorus", TestName = "Playing a cue with chorus in a graph does not allocate")]
        [TestCase("Tremolo", TestName = "Playing a cue with tremolo in a graph does not allocate")]
        [TestCase("Phaser", TestName = "Playing a cue with phaser in a graph does not allocate")]
        [TestCase("Reverb", TestName = "Playing a cue with reverb in a graph does not allocate")]
        [TestCase("Stereo Width", TestName = "Playing a cue with stereo width in a graph does not allocate")]
        public void PlayingACueWithAGraphDoesNotAllocate(string stage)
        {
            using MadeObjects made = new();
            DspEffectAsset effect = stage switch
            {
                "Chorus" => made.Track(DspChorusAsset.Create()),
                "Tremolo" => made.Track(DspTremoloAsset.Create()),
                "Phaser" => made.Track(DspPhaserAsset.Create()),
                "Reverb" => made.Track(DspReverbAsset.Create()),
                "Stereo Width" => made.Track(DspStereoWidthAsset.Create(0.5f)),
                _ => made.Track(DspDistortionAsset.Create()),
            };
            DspChainAsset branch = made.Track(DspChainAsset.Create(new[] { made.Track(DspLimiterAsset.Create()), effect }));
            DspGraphAsset graph = made.Track(
                DspGraphAsset.Create(
                    new[] { new DspGraphNode("in", null), new DspGraphNode("branch", branch), new DspGraphNode("out", null) },
                    new[] { new DspGraphEdge("in", "branch"), new DspGraphEdge("branch", "out") },
                    "in",
                    "out"
                )
            );
            SfxCue cue = made.Track(SfxCue.CreateWithGraph(new[] { new SfxVariant(Clip(made)) }, graph: graph, minimumIntervalSeconds: 0f));
            AssertPooledPlayDoesNotAllocate(made, cue);
        }

        [Test]
        public void RenderingAMixBusBlockDoesNotAllocate()
        {
            using MadeObjects made = new();
            DspChainAsset chain = made.Track(DspChainAsset.Create(new DspEffectAsset[] { made.Track(DspLimiterAsset.Create()), made.Track(DspCompressorAsset.Create()) }));
            AudioMixBus bus = made.Track(new GameObject("mix bus")).AddComponent<AudioMixBus>();
            bus.Chain = chain;
            float[] block = new float[64];
            void Render()
            {
                for (int index = 0, blockLength = block.Length; index < blockLength; ++index)
                {
                    block[index] = 1f;
                }

                bus.ProcessBuffer(block, 1);
            }

            Action render = Render;
            for (int index = 0; index < WarmupCalls; ++index)
            {
                render();
            }

            // Reselect the prepared slot so recording includes its first block and reset.
            bus.Chain = null;
            bus.Chain = chain;
            long allocations = AllocationEvents(render, MeasuredCalls);

            Assert.That(allocations, Is.Zero, $"The mix bus allocated {allocations} times over {MeasuredCalls:N0} blocks.");
            Assert.That(bus.SkippedBlocks, Is.Zero, "Every block must reach the chain.");
            Assert.That(block[0], Is.GreaterThan(0f).And.LessThan(0.95f), "The chain must attenuate the full-scale block.");
        }

        [Test]
        public void ImpactSourcesAndSourceGraphDoNotAllocatePerBlock()
        {
            const int Rate = 48_000;
            const int Frames = 256;
            const int Channels = 2;

            DspAdEnvelope envelope = new()
            {
                Curve = DspEnvelopeCurve.Exponential,
                AttackSeconds = 0.005f,
                DecaySeconds = 0.25f,
            };
            DspNoise whiteNoise = new() { Color = DspNoiseColor.White };
            whiteNoise.SetSeed(1UL);
            DspNoise pinkNoise = new() { Color = DspNoiseColor.Pink };
            pinkNoise.SetSeed(2UL);
            DspPolyBlepOscillator oscillator = new()
            {
                Waveform = DspWaveform.Saw,
                FrequencyHz = 440f,
                PulseWidth = 0.3f,
            };
            DspResonatorBank resonator = new()
            {
                RatioSet = DspResonatorRatioSet.Metal,
                ModeCount = DspResonatorBank.MaximumModeCount,
                BaseFrequencyHz = 260f,
                DecaySeconds = 0.5f,
                Excitation = DspResonatorExcitation.NoiseBurst,
            };
            resonator.SetSeed(3UL);

            Assert.That(envelope.TryPrepare(Rate, Frames, Channels), Is.True);
            Assert.That(whiteNoise.TryPrepare(Rate, Frames, Channels), Is.True);
            Assert.That(pinkNoise.TryPrepare(Rate, Frames, Channels), Is.True);
            Assert.That(oscillator.TryPrepare(Rate, Frames, Channels), Is.True);
            Assert.That(resonator.TryPrepare(Rate, Frames, Channels), Is.True);

            DspGraph sourceGraph = new();
            DspResonatorBank graphResonator = new() { ModeCount = 12, RatioSet = DspResonatorRatioSet.Stretched };
            graphResonator.SetSeed(4UL);
            DspNoise graphNoise = new() { Color = DspNoiseColor.Pink };
            graphNoise.SetSeed(5UL);
            Assert.That(sourceGraph.TryAddSource(graphResonator, out int resNode), Is.True);
            Assert.That(sourceGraph.TryAddSource(graphNoise, out int noiseNode), Is.True);
            DspChain outputChain = new();
            outputChain.Add(new DspFilter { Mode = DspFilterMode.LowPass, FrequencyHz = 4_000f });
            Assert.That(sourceGraph.TryAddNode(outputChain, out int outNode), Is.True);
            Assert.That(sourceGraph.TryAddEdge(resNode, outNode), Is.True);
            Assert.That(sourceGraph.TryAddEdge(noiseNode, outNode), Is.True);
            Assert.That(sourceGraph.TryPrepare(Rate, Frames, Channels, outNode), Is.True);

            float[] block = new float[Frames * Channels];
            DspWaveform[] waveforms = { DspWaveform.Saw, DspWaveform.Square, DspWaveform.Triangle, DspWaveform.Pulse };
            int step = 0;

            void Render()
            {
                if (step % 64 == 0)
                {
                    envelope.Trigger(0);
                    resonator.Trigger(0, 0.8f);
                    graphResonator.Trigger(0, 0.8f);
                }

                envelope.Process(block, 0, block.Length, Channels);
                whiteNoise.Process(block, 0, block.Length, Channels);
                pinkNoise.Process(block, 0, block.Length, Channels);
                oscillator.Waveform = waveforms[step % waveforms.Length];
                oscillator.Process(block, 0, block.Length, Channels);
                resonator.Process(block, 0, block.Length, Channels);
                sourceGraph.Process(block, 0, block.Length, Channels);
                ++step;
            }

            Action render = Render;
            for (int warmup = 0; warmup < 32; ++warmup)
            {
                render();
            }

            long allocations = AllocationEvents(render, 2_000);
            Assert.That(allocations, Is.Zero, $"Impact sources and source graph allocated {allocations} times over 2,000 blocks.");
        }

        [Test]
        public void OfflineRendererDoesNotAllocateDuringRenderAndReset()
        {
            const int Rate = 48_000;
            const int BlockFrames = 256;
            const int Channels = 2;
            const int TotalFrames = 2_048;

            DspGraph graph = new();
            DspResonatorBank resonator = new()
            {
                RatioSet = DspResonatorRatioSet.Metal,
                ModeCount = 8,
                BaseFrequencyHz = 240f,
                DecaySeconds = 0.35f,
                Excitation = DspResonatorExcitation.NoiseBurst,
            };
            DspNoise noise = new() { Color = DspNoiseColor.Pink, Gain = 0.2f };
            DspPolyBlepOscillator oscillator = new()
            {
                Waveform = DspWaveform.Saw,
                FrequencyHz = 220f,
                Gain = 0.2f,
            };
            Assert.That(graph.TryAddSource(resonator, "hit", out int hitNode), Is.True);
            Assert.That(graph.TryAddSource(noise, "bed", out int noiseNode), Is.True);
            Assert.That(graph.TryAddSource(oscillator, "osc", out int oscNode), Is.True);
            DspChain filterChain = new();
            filterChain.Add(new DspFilter { Mode = DspFilterMode.LowPass, FrequencyHz = 1_200f });
            Assert.That(graph.TryAddNode(filterChain, "filter", out int filterNode), Is.True);
            Assert.That(graph.TryAddEdge(hitNode, filterNode), Is.True);
            Assert.That(graph.TryAddEdge(noiseNode, filterNode), Is.True);
            Assert.That(graph.TryAddEdge(oscNode, filterNode), Is.True);

            DspRenderer renderer = new();
            Assert.That(renderer.TryPrepare(graph, Rate, BlockFrames, Channels, 42UL, TotalFrames), Is.True);
            Assert.That(renderer.TryScheduleParameter(0L, "hit", "trigger", 0.9f), Is.True);
            Assert.That(renderer.TryScheduleParameter(37L, "filter", "frequencyHz", 4_200f), Is.True);
            Assert.That(renderer.TryScheduleParameter(513L, "osc", "frequencyHz", 440f), Is.True);
            Assert.That(renderer.TryScheduleParameter(1_025L, "bed", "gain", 0.05f), Is.True);

            float[] chunk = new float[113 * Channels];
            bool stalled = false;

            void RenderPass()
            {
                renderer.Reset();
                while (!renderer.IsComplete)
                {
                    int wrote = renderer.Render(113, chunk, 0);
                    if (wrote <= 0)
                    {
                        stalled = true;
                        break;
                    }
                }
            }

            Action run = RenderPass;
            for (int warmup = 0; warmup < 8; ++warmup)
            {
                run();
                Assert.That(stalled, Is.False, "warmup Render must make progress");
            }

            long allocations = AllocationEvents(run, 128);
            Assert.That(stalled, Is.False, "measured Render stalled before completion");
            Assert.That(allocations, Is.Zero, $"DspRenderer allocated {allocations} times over 128 render-and-reset passes.");

            DspGraph inputGraph = new();
            DspChain inputChain = new();
            inputChain.Add(new DspFilter { Mode = DspFilterMode.LowPass, FrequencyHz = 1_000f });
            Assert.That(inputGraph.TryAddNode(inputChain, "in", out int inNode), Is.True);
            DspRenderer inputRenderer = new();
            Assert.That(inputRenderer.TryPrepare(inputGraph, inNode, inNode, Rate, BlockFrames, Channels, 9UL, TotalFrames, out _), Is.True);
            Assert.That(inputRenderer.TryScheduleParameter(200L, "in", "frequencyHz", 4_000f), Is.True);
            float[] sourceChunk = new float[113 * Channels];
            bool inputStalled = false;

            void RenderInputPass()
            {
                inputRenderer.Reset();
                while (!inputRenderer.IsComplete)
                {
                    int wrote = inputRenderer.Render(113, sourceChunk, 0, chunk, 0);
                    if (wrote <= 0)
                    {
                        inputStalled = true;
                        break;
                    }
                }
            }

            Action runInput = RenderInputPass;
            for (int warmup = 0; warmup < 8; ++warmup)
            {
                runInput();
                Assert.That(inputStalled, Is.False, "warmup external-input Render must make progress");
            }

            long inputAllocations = AllocationEvents(runInput, 128);
            Assert.That(inputStalled, Is.False, "measured external-input Render stalled before completion");
            Assert.That(inputAllocations, Is.Zero, $"DspRenderer external-input Render allocated {inputAllocations} times over 128 passes.");
        }

        [Test]
        public void ASyntheticCuePlaysWithZeroAllocationsAtPlay()
        {
            using MadeObjects made = new();
            DspResonatorBankAsset resonator = made.Track(
                DspResonatorBankAsset.Create(modeCount: 6, baseFrequencyHz: 260f, ratioSet: DspResonatorRatioSet.Metal, decaySeconds: 0.25f)
            );
            DspFilterAsset filter = made.Track(DspFilterAsset.Create(DspFilterMode.LowPass, frequencyHz: 3_600f));
            DspChainAsset chain = made.Track(DspChainAsset.Create(new DspEffectAsset[] { filter }));
            DspGraphAsset graph = made.Track(
                DspGraphAsset.CreateSourceGraph(new[] { DspGraphNode.ForSource("hit", resonator), new DspGraphNode("out", chain) }, new[] { new DspGraphEdge("hit", "out") }, "out")
            );
            SfxRenderRecipe firstRecipe = new(
                graph,
                seed: 101UL,
                lengthSeconds: 0.1f,
                knobs: new[] { new SfxRenderKnob("hit", "baseFrequencyHz", 240f) },
                sampleRate: 16_000,
                channels: 1
            );
            SfxRenderRecipe secondRecipe = new(
                graph,
                seed: 202UL,
                lengthSeconds: 0.1f,
                knobs: new[] { new SfxRenderKnob("hit", "baseFrequencyHz", 320f) },
                sampleRate: 16_000,
                channels: 1
            );
            SfxVariation variation = new(true, -50f, 50f, -1.5f, 0f)
            {
                UseShuffle = true,
                UseLowPass = true,
                MinimumLowPassHertz = 3_000f,
                MaximumLowPassHertz = 10_000f,
            };
            SfxCue cue = made.Track(
                SfxCue.CreateWithVariation(
                    new[] { SfxVariant.FromRecipe(firstRecipe, startTimeSeconds: 0.01f), SfxVariant.FromRecipe(secondRecipe) },
                    variation,
                    key: "synth-hit",
                    minimumIntervalSeconds: 0f
                )
            );
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new[] { cue }, voiceCount: 1, drawSeed: 42));
            Assert.That(player.WarmClipCacheCount, Is.EqualTo(2), "BuildVoices must pre-render both synthetic takes before Play");

            AudioSource voice = player.GetComponentInChildren<AudioSource>();
            Assert.That(voice != null, Is.True, "The synthetic cue must use a pooled voice.");

            int started = 0;
            bool hadClip = true;
            void PlaySynthetic()
            {
                if (player.Play("synth-hit"))
                {
                    ++started;
                    if (voice.clip == null)
                    {
                        hadClip = false;
                    }
                }

                voice.Stop();
            }

            Action play = PlaySynthetic;
            for (int warmup = 0; warmup < 64; ++warmup)
            {
                play();
            }

            Assert.That(started, Is.EqualTo(64));
            Assert.That(hadClip, Is.True);

            const int Plays = 1_000;
            started = 0;
            long allocations = AllocationEvents(play, Plays);

            Assert.That(started, Is.EqualTo(Plays), "Every warmed synthetic Play must succeed.");
            Assert.That(hadClip, Is.True, "Every synthetic Play must assign a rendered AudioClip.");
            Assert.That(allocations, Is.Zero, $"Warmed synthetic Play allocated {allocations} times over {Plays:N0} plays.");

            // Reference cue warmed via SfxPlayer.Warm(cue) and an invalid-recipe cue must also allocate zero on Play.
            SfxCue referenceCue = made.Track(
                SfxCue.Create(
                    new[] { SfxVariant.FromRecipe(new SfxRenderRecipe(graph, seed: 303UL, lengthSeconds: 0.1f, sampleRate: 16_000, channels: 1)) },
                    minimumIntervalSeconds: 0f
                )
            );
            Assert.That(player.Warm(referenceCue), Is.True);
            int referenceStarted = 0;
            void PlayReference()
            {
                if (player.Play(referenceCue))
                {
                    ++referenceStarted;
                }

                voice.Stop();
            }

            Action playReference = PlayReference;
            for (int warmup = 0; warmup < 16; ++warmup)
            {
                playReference();
            }

            referenceStarted = 0;
            long refAllocations = AllocationEvents(playReference, Plays);
            Assert.That(referenceStarted, Is.EqualTo(Plays));
            Assert.That(refAllocations, Is.Zero, $"Warmed reference synthetic Play allocated {refAllocations} times.");

            SfxCue invalidCue = made.Track(
                SfxCue.Create(
                    new[] { SfxVariant.FromRecipe(new SfxRenderRecipe(graph, seed: 404UL, lengthSeconds: 0.1f, knobs: new[] { new SfxRenderKnob("hit", "missingKnob", 1f) })) },
                    minimumIntervalSeconds: 0f
                )
            );
            LogAssert.Expect(LogType.Warning, new Regex("missingKnob"));
            Assert.That(player.Warm(invalidCue), Is.False);
            int invalidStarted = 0;
            void PlayInvalid()
            {
                if (player.Play(invalidCue))
                {
                    ++invalidStarted;
                }
            }

            Action playInvalid = PlayInvalid;
            for (int warmup = 0; warmup < 16; ++warmup)
            {
                playInvalid();
            }

            long invalidAllocations = AllocationEvents(playInvalid, Plays);
            Assert.That(invalidStarted, Is.Zero);
            Assert.That(invalidAllocations, Is.Zero, $"Playing a failed synthetic cue allocated {invalidAllocations} times.");
        }

        [Test]
        public void R6SourcesAndMultiVariantSyntheticCueAllocateNothingOnHotPath()
        {
            const int sampleRate = 48_000;
            const int blockFrames = 256;
            const int channels = 2;
            float[] block = new float[blockFrames * channels];

            DspKarplusString pluck = new() { FrequencyHz = 330f, DecaySeconds = 0.8f };
            DspFmBell bell = new()
            {
                BaseFrequencyHz = 440f,
                ModulatorRatio = 1.4f,
                ModulationIndex = 3f,
                DecaySeconds = 0.6f,
            };
            DspThud thud = new()
            {
                StartFrequencyHz = 220f,
                FrequencyHz = 55f,
                PitchDecaySeconds = 0.05f,
                DecaySeconds = 0.3f,
            };
            DspDust dust = new() { DensityHz = 80f, Gain = 0.8f };
            DspParticle particle = new()
            {
                BaseFrequencyHz = 1_000f,
                SpreadSemitones = 8f,
                RandomRateHz = 10f,
                DensityHz = 40f,
            };

            DspSource[] sources = { pluck, bell, thud, dust, particle };
            foreach (DspSource source in sources)
            {
                source.SetSeed(88UL);
                Assert.That(source.TryPrepare(sampleRate, blockFrames, channels), Is.True);
                source.Trigger(0);
            }

            void RunSources()
            {
                foreach (DspSource source in sources)
                {
                    source.Process(block, 0, block.Length, channels);
                }
            }

            Action processSources = RunSources;
            for (int warmup = 0; warmup < 16; ++warmup)
            {
                processSources();
            }

            long sourceAllocations = AllocationEvents(processSources, 500);
            Assert.That(sourceAllocations, Is.Zero, $"R6 sources allocated {sourceAllocations} times across 500 blocks.");

            using MadeObjects made = new();
            DspKarplusStringAsset pluckAsset = made.Track(DspKarplusStringAsset.Create(frequencyHz: 260f, decaySeconds: 0.3f));
            DspGraphAsset graph = made.Track(DspGraphAsset.CreateSourceGraph(new[] { DspGraphNode.ForSource("pluck", pluckAsset) }, null, "pluck"));
            SfxRenderRecipe baseRecipe = new(graph, seed: 505UL, lengthSeconds: 0.1f, sampleRate: 16_000, channels: 1);
            SfxVariant[] variants = SfxVariant.FromRecipeVariations(baseRecipe, 4, new[] { new SfxRenderKnobRange("pluck", "frequencyHz", 200f, 340f) });
            SfxCue cue = made.Track(SfxCue.Create(variants, key: "multi-pluck", minimumIntervalSeconds: 0f));
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new[] { cue }, voiceCount: 1));
            AudioSource voice = player.GetComponentInChildren<AudioSource>();
            Assert.That(voice != null, Is.True);

            int started = 0;
            void PlayMulti()
            {
                if (player.Play("multi-pluck"))
                {
                    ++started;
                }

                voice.Stop();
            }

            Action play = PlayMulti;
            for (int warmup = 0; warmup < 32; ++warmup)
            {
                play();
            }

            started = 0;
            long playAllocations = AllocationEvents(play, 1_000);
            Assert.That(started, Is.EqualTo(1_000));
            Assert.That(playAllocations, Is.Zero, $"Multi-variant synthetic Play allocated {playAllocations} times.");
        }

        [Test]
        public void TheProfilerSeesASingleTransientAllocation()
        {
            Action allocate = static () => GC.KeepAlive(new byte[16]);
            allocate();
            long allocations = AllocationEvents(allocate, 1);

            Assert.That(allocations, Is.EqualTo(1));
        }
    }
}
