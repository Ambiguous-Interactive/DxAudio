namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System;
    using NUnit.Framework;
    using UnityEditor.Compilation;
    using UnityEngine;
    using WallstopStudios.DxAudio.Editor;
    using static WallstopStudios.DxAudio.Editor.DxAudioValidation;
    using Stopwatch = System.Diagnostics.Stopwatch;

    /// <summary>Checks managed allocations in editor-only monitoring, audition and validation code.</summary>
    /// <remarks><see cref="AllocationTests"/> keeps the runtime cases, so a player build can run them (#272).</remarks>
    public sealed class EditorAllocationTests
    {
        private const int MeasuredCalls = AllocationTests.MeasuredCalls;
        private const int WarmupCalls = AllocationTests.WarmupCalls;

        [TestCase(2, 1f)]
        [TestCase(8, 1f)]
        [TestCase(2, 0.5f)]
        [TestCase(8, 0.5f)]
        [Category(AllocationTests.IntegrationCategory)]
        public void AListenerPeakTapDoesNotAllocate(int channels, float gain)
        {
            /*
                Even at two channels the queue wraps eight times in 256 drains. The deadline test uses 512 frames.
                Keep the longer play and steal windows for the voice pool.
            */
            const int Frames = 128;
            const int BlocksPerRead = 16;
            const int MeasuredBlocks = 256 * BlocksPerRead;
            using MadeObjects made = new();
            GameObject host = made.Track(new GameObject("listener tap probe"));
            host.SetActive(false);
            AudioMixBus bus = host.AddComponent<AudioMixBus>();
            Assert.That(bus.TryAttachPeakTap(out StereoPeakTap tap), Is.True);
            tap.AuditionGain = gain;
            float[] block = new float[Frames * channels];
            int queuedBlocks = 0;
            bool lostAudio = false;
            float peak = 0f;
            void ProcessBlock()
            {
                block[0] = 0.5f;
                block[1] = -0.25f;
                bus.ProcessBuffer(block, channels);
                if (++queuedBlocks == BlocksPerRead)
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
            Debug.Log($"Measure listener tap allocations over {MeasuredBlocks} blocks of {Frames} frames and {channels} channels.");
            AllocationCounter.AssertNoAllocations(ProcessBlock, MeasuredBlocks, "A listener peak tap block");
            Assert.That(tap.TryRead(out float left, out float right), Is.True);
            Assert.That(left, Is.EqualTo(0.5f * gain));
            Assert.That(right, Is.EqualTo(0.25f * gain));
            Assert.That(peak, Is.EqualTo(0.5f * gain));
            Assert.That(lostAudio, Is.False);
        }

        [Test]
        [Category(AllocationTests.IntegrationCategory)]
        public void PlayingWithTheMixMonitorEnabledDoesNotAllocate()
        {
            using MadeObjects made = new();
            SfxCue cue = AllocationTests.Cue(made, key: "hit", priority: SfxPriority.Low);
            SfxCue high = AllocationTests.Cue(made, key: "high", priority: SfxPriority.High);
            SfxPlayer player = AllocationTests.SfxPlayer(made, SfxLibrary.Create(new(cue, high) { VoiceCount = 1 }));
            AudioSource voice = player.GetComponentInChildren<AudioSource>();
            Assert.That(voice != null, Is.True, "The cue must use a pooled source.");
            MusicPlayer music = made.Track(new GameObject("music")).AddComponent<MusicPlayer>();
            MusicTrack track = made.Track(MusicTrack.Create(new MusicTrackOptions(cue.Variants[0].Clip)));
            music.Paused = true;
            music.Play(track);
            DxAudioMixMonitorWindow monitor = made.Track(ScriptableObject.CreateInstance<DxAudioMixMonitorWindow>());
            MusicDuck duck = made.Track(MusicDuck.Create(new(MusicDuckHolders.Many) { VolumeScale = 0.5f, ApplySeconds = 0f }));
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
            AllocationCounter.AssertNoAllocations(PlayStealAndDrop, MeasuredCalls, "A monitored play, steal and drop");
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
            AllocationCounter.AssertNoAllocations(monitor.SamplePlayer, MeasuredCalls, "A Mix Monitor sample");

            Assert.That(steals, Is.EqualTo(MeasuredCalls));
            Assert.That(monitor.Capture.Counts.notPlayable - before, Is.EqualTo(MeasuredCalls));
        }

        [Test]
        public void MixMonitorMeasuresOnlyTheSelectedPlayersPlayCalls()
        {
            using MadeObjects made = new();
            SfxCue cue = AllocationTests.Cue(made, "hit");
            SfxPlayer player = AllocationTests.SfxPlayer(made, SfxLibrary.Create(new(cue) { VoiceCount = 1 }));
            SfxPlayer other = AllocationTests.SfxPlayer(made, SfxLibrary.Create(new(cue) { VoiceCount = 1 }));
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
            long unmeasured = AllocationCounter.Count(play, MeasuredCalls);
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
            long measured = AllocationCounter.Count(play, MeasuredCalls);
            elapsed.Stop();

            monitor.SamplePlayer();
            TestContext.Out.WriteLine(
                $"Mix Monitor Play probe over {MeasuredCalls} single-voice plays on {SystemInfo.processorType}. "
                    + $"Optimization {CompilationPipeline.codeOptimization}. "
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
            DspChainAsset chain = made.Track(DspChainAsset.Create(new(made.Track(DspDistortionAsset.Create(DspDistortionOptions.Default)))));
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
            long unmeasured = AllocationCounter.Count(run, WarmupCalls);
            double unmeasuredMilliseconds = elapsed.Elapsed.TotalMilliseconds;
            monitor.SetPerformanceCapture(true);
            for (int index = 0; index < WarmupCalls; ++index)
            {
                run();
            }
            monitor.SamplePlayer();
            elapsed.Restart();
            long allocations = AllocationCounter.Count(run, WarmupCalls);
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

        [Test]
        public void EditingARecipeKnobInvalidatesTheAuditionComparison()
        {
            using MadeObjects made = new();
            DspNoiseAsset noise = made.Track(DspNoiseAsset.Create(DspNoiseOptions.Default));
            DspGraphAsset graph = made.Track(DspGraphAsset.Create(new DspGraphOptions { Nodes = new[] { DspGraphNode.ForSource("noise", noise) }, OutputNode = "noise" }));
            SfxRenderRecipe recipe = new(new(graph) { Knobs = new[] { new SfxRenderKnob(new("noise", "gain"), 0.25f) } });
            SfxCue cue = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(recipe) })));
            DspAuditionPanel panel = new(null, null);
            panel.SetTarget(cue);
            Assert.That(panel.TryCaptureBaseline(), Is.True);
            bool matches = false;
            Action compare = () => matches = panel.CanPlayComparison;
            for (int index = 0; index < WarmupCalls; ++index)
            {
                compare();
            }

            Assert.That(matches, Is.True);
            AllocationCounter.AssertNoAllocations(compare, MeasuredCalls, "Comparing a recipe with its audition baseline");
            Assert.That(matches, Is.True, "The comparison must still match after measuring.");

            recipe.KnobsList[0] = new SfxRenderKnob(new("noise", "gain"), 0.5f);

            Assert.That(panel.CanPlayComparison, Is.False);
        }

        [Test]
        public void HashingEditorValuesAndAuditionContentDoesNotAllocate()
        {
            using MadeObjects made = new();
            AudioClip clip = made.Track(AudioClip.Create("step", 400, 1, 8_000, false));
            DspAssetBaker.WebClipSwap swap = new("Assets/Step.asset", 3, clip);
            Finding finding = new(Rule.ClipLoadType, clip, "Load type");
            SharedSilence silence = new(Rule.ClipLoadType, "asset", 3L, "Muted");
            DspEqCurveFit.Band band = new(440f, 1.5f, -6f);
            DspChainAsset chain = made.Track(DspChainAsset.Create(new(made.Track(DspDistortionAsset.Create(DspDistortionOptions.Default)))));
            DspGraphAsset graph = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[] { new DspGraphNode("fx", chain) },
                        InputNode = "fx",
                        OutputNode = "fx",
                    }
                )
            );
            DspAuditionPanel panel = new(null, null);
            panel.SetTarget(graph);
            int[] hashes = new int[5];
            Action hash = () =>
            {
                hashes[0] = swap.GetHashCode();
                hashes[1] = finding.GetHashCode();
                hashes[2] = silence.GetHashCode();
                hashes[3] = band.GetHashCode();
                hashes[4] = panel.ContentHash();
            };
            for (int index = 0; index < WarmupCalls; ++index)
            {
                hash();
            }

            AllocationCounter.AssertNoAllocations(hash, MeasuredCalls, "Editor values and graph audition");
            Assert.That(hashes[4], Is.EqualTo(panel.ContentHash()));
        }

        [Test]
        [Category(AllocationTests.IntegrationCategory)]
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

            AllocationCounter.AssertNoAllocations(Render, 256, "A full-capacity audition render with meters and spectrum");
            Assert.That(processor.ProcessedBlocks, Is.EqualTo(288));
            Assert.That(captured, Is.EqualTo(288));
            Assert.That(output[Frames], Is.Positive);
            Assert.That(meters.ReadNode(DspGraph.MaximumNodes - 1).Right, Is.Positive);
            Assert.That(meters.ReadEdge(DspGraph.MaximumEdges - 1).Left, Is.Positive);
        }
    }
}
