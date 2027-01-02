namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System;
    using System.Collections.Generic;
    using NUnit.Framework;
    using UnityEngine;

    /// <summary>A <see cref="DspLiveVoice"/> on a platform whose audio thread renders the graph, as a browser's does.</summary>
    public sealed class DspLiveVoiceAudioThreadTests
    {
        private GraphSink Sink => _sinks[_sinks.Count - 1];

        private readonly List<GraphSink> _sinks = new();
        private LiveGraphState _firstState;
        private bool _refuses;

        private static DspGraphAsset CreateAsset(MadeObjects made)
        {
            DspPolyBlepOscillatorAsset tone = made.Track(DspPolyBlepOscillatorAsset.Create(new DspPolyBlepOscillatorOptions { FrequencyHz = 220f, Gain = 0.25f }));
            DspEnvelopeAsset envelope = made.Track(DspEnvelopeAsset.Create(new DspEnvelopeOptions { Output = DspPortKind.Control }));
            return made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[] { DspGraphNode.ForSource("osc", tone), DspGraphNode.ForSource("env", envelope), new("out", null) },
                        Edges = new[] { new DspGraphEdge("osc", "out"), DspGraphEdge.ForModulation("env", new("osc", "pulseWidth")) },
                        OutputNode = "out",
                    }
                )
            );
        }

        private static DspLiveVoice CreateVoice(MadeObjects made)
        {
            GameObject go = made.Track(new GameObject("Live voice"));
            go.AddComponent<AudioSource>().enabled = false;
            return go.AddComponent<DspLiveVoice>();
        }

        private static DspLiveVoice Prepare(MadeObjects made)
        {
            DspLiveVoice voice = CreateVoice(made);
            Assert.That(voice.TryPrepare(CreateAsset(made), 7UL, long.MaxValue, out string error), Is.True, error);
            return voice;
        }

        [SetUp]
        public void UseGraphSinks()
        {
            _sinks.Clear();
            _firstState = LiveGraphState.Ready;
            _refuses = false;
            LiveAudioSinks.Register(
                (int sampleRate, int channels, double leadSeconds, out ILiveAudioSink sink) =>
                {
                    GraphSink created = new(sampleRate, channels) { GraphState = _firstState, Refuses = _refuses };
                    _sinks.Add(created);
                    sink = created;
                    return true;
                }
            );
        }

        [TearDown]
        public void RemoveGraphSinks()
        {
            LiveAudioSinks.Register(null);
        }

        [Test]
        public void AVoiceWithAnAssetRendersOnTheAudioThread()
        {
            using MadeObjects made = new();
            DspLiveVoice voice = Prepare(made);

            Assert.That(voice.RendersOnAudioThread, Is.True);
            Assert.That(Sink.Document, Does.Contain("source.oscillator"));
            Assert.That(voice.TrySetVolume(0.5f), Is.True);
            Assert.That(Sink.Volume, Is.EqualTo(0.5f * AudioListener.volume).Within(1e-5f));
            Assert.That(voice.StartLive(), Is.True);
            Assert.That(voice.TrySetParameter(new("osc", "gain"), 0.75f), Is.True);
            voice.Update();
            voice.Update();

            Assert.That(Sink.Calls, Is.EqualTo(new[] { "start", "add osc gain", "bind 0", "post 0 0.75" }));
            Assert.That(Sink.PushCount, Is.Zero, "The main thread must not render too.");
            Assert.That(voice.FlushCount, Is.Zero);
            Assert.That(voice.BufferedSeconds, Is.Zero);
            Sink.UnderrunCount = 3;
            Assert.That(voice.UnderrunCount, Is.EqualTo(3));
            Sink.HasActiveSources = false;
            Assert.That(voice.HasActiveSources, Is.False);
            Sink.HasActiveSources = true;
            Assert.That(voice.HasActiveSources, Is.True);

            voice.OnDestroy();
            Assert.That(Sink.IsDisposed, Is.True);
            Assert.That(voice.RendersOnAudioThread, Is.False);
        }

        [Test]
        public void AGraphFromCodeStaysOnTheMainThread()
        {
            using MadeObjects made = new();
            DspLiveVoice voice = CreateVoice(made);
            Assert.That(CreateAsset(made).TryCreateGraph(out DspGraph graph), Is.True);
            Assert.That(voice.TryPrepare(graph, 48_000, 2, 7UL, long.MaxValue, out string error), Is.True, error);

            Assert.That(voice.StartLive(), Is.True);
            voice.Update();

            Assert.That(Sink.Document == null, Is.True);
            Assert.That(voice.RendersOnAudioThread, Is.False);
            Assert.That(Sink.PushCount, Is.GreaterThan(0));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void AGameCanChangeTheNodeOfItsOwnAssetClassWhileItPlays(bool inModule)
        {
            using MadeObjects made = new();
            KeptToneAsset own = made.Track(ScriptableObject.CreateInstance<KeptToneAsset>());
            DspGraphAsset asset = made.Track(DspGraphAsset.Create(new DspGraphOptions { Nodes = new[] { DspGraphNode.ForSource("own", own) }, OutputNode = "own" }));
            if (inModule)
            {
                asset = made.Track(DspGraphAsset.Create(new DspGraphOptions { Nodes = new[] { DspGraphNode.ForModule("inner", asset) }, OutputNode = "inner" }));
            }

            DspLiveVoice voice = CreateVoice(made);
            Assert.That(voice.TryPrepare(asset, 7UL, long.MaxValue, out string error), Is.True, error);
            Assert.That(voice.StartLive(), Is.True);
            Assert.That(voice.RendersOnAudioThread, Is.False, "The audio thread would not hear the change.");
            Assert.That(Sink.Peak, Is.LessThan(0.2f));

            own.Tone.Gain = 0.9f;
            Sink.Play(4_800);
            voice.Update();

            Assert.That(Sink.Peak, Is.GreaterThan(0.5f));
        }

        [Test]
        public void AGraphWithAnEffectClassOfAGameStaysOnTheMainThread()
        {
            using MadeObjects made = new();
            DspPolyBlepOscillatorAsset tone = made.Track(DspPolyBlepOscillatorAsset.Create(new DspPolyBlepOscillatorOptions()));
            foreach (bool own in new[] { false, true })
            {
                DspEffectAsset effect = own ? made.Track(ScriptableObject.CreateInstance<OwnFilterAsset>()) : made.Track(ScriptableObject.CreateInstance<DspFilterAsset>());
                DspChainAsset chain = made.Track(DspChainAsset.Create(new DspChainOptions { Effects = new[] { effect } }));
                DspGraphAsset asset = made.Track(
                    DspGraphAsset.Create(
                        new DspGraphOptions
                        {
                            Nodes = new[] { DspGraphNode.ForSource("tone", tone), new("chain", chain) },
                            Edges = new[] { new DspGraphEdge("tone", "chain") },
                            OutputNode = "chain",
                        }
                    )
                );
                DspLiveVoice voice = CreateVoice(made);

                Assert.That(voice.TryPrepare(asset, 7UL, long.MaxValue, out string error), Is.True, error);

                Assert.That(voice.RendersOnAudioThread, Is.EqualTo(!own));
            }
        }

        [Test]
        public void ASinkThatRefusesTheGraphPlaysFromTheMainThread()
        {
            using MadeObjects made = new();
            _refuses = true;
            DspLiveVoice voice = Prepare(made);

            Assert.That(voice.StartLive(), Is.True);

            Assert.That(voice.RendersOnAudioThread, Is.False);
            Assert.That(Sink.PushCount, Is.GreaterThan(0));
            Assert.That(_sinks.Count, Is.EqualTo(1));
        }

        [Test]
        public void AVoiceThatStartsWhileThePlatformLoadsPlaysWhenItIsReady()
        {
            using MadeObjects made = new();
            _firstState = LiveGraphState.Loading;
            DspLiveVoice voice = Prepare(made);
            Assert.That(voice.StartLive(), Is.True);
            Assert.That(voice.TrySetParameter(new("osc", "gain"), 0.5f), Is.True);
            voice.Update();
            Assert.That(voice.IsPlaying, Is.True);
            Assert.That(voice.RendersOnAudioThread, Is.False);
            Assert.That(Sink.Calls, Is.Empty);
            Assert.That(Sink.PushCount, Is.Zero);

            Sink.GraphState = LiveGraphState.Ready;
            voice.Update();

            Assert.That(Sink.Calls, Is.EqualTo(new[] { "add osc gain", "bind 0", "post 0 0.5", "start" }), "The change belongs to the first sound.");
        }

        [Test]
        public void AVoiceThatStopsWhileThePlatformLoadsStaysSilent()
        {
            using MadeObjects made = new();
            _firstState = LiveGraphState.Loading;
            DspLiveVoice voice = Prepare(made);
            Assert.That(voice.StartLive(), Is.True);
            voice.StopLive();
            Sink.GraphState = LiveGraphState.Ready;
            voice.Update();

            Assert.That(Sink.Calls, Has.None.EqualTo("start"));
        }

        [Test]
        public void AFailureWhileItLoadsPlaysEachChangeFromTheMainThread()
        {
            using MadeObjects made = new();
            _firstState = LiveGraphState.Loading;
            DspLiveVoice voice = Prepare(made);
            Assert.That(voice.StartLive(), Is.True);
            Assert.That(voice.TrySetParameter(new("osc", "gain"), 0.8f), Is.True);
            voice.Update();

            Sink.GraphState = LiveGraphState.Failed;
            voice.Update();

            Assert.That(_sinks.Count, Is.EqualTo(1), "Nothing played, so the same graph goes on.");
            Assert.That(voice.IsPlaying, Is.True);
            Assert.That(Sink.PushCount, Is.GreaterThan(0));
            Assert.That(Sink.Peak, Is.InRange(0.7f, 0.95f));
            Assert.That(voice.BufferedSeconds, Is.GreaterThanOrEqualTo(voice.TargetLeadSeconds));
        }

        [Test]
        public void AFailureWhileItPlaysGoesOnFromTheMainThreadWithTheLastLevels()
        {
            using MadeObjects made = new();
            DspLiveVoice voice = Prepare(made);
            Assert.That(voice.StartLive(), Is.True);
            Assert.That(voice.TrySetParameter(new("osc", "gain"), 0.8f), Is.True);
            Assert.That(voice.TrySetParameter(new("env", "gate"), 1f), Is.True);
            voice.Update();
            GraphSink first = Sink;

            _refuses = true;
            first.GraphState = LiveGraphState.Failed;
            voice.Update();
            voice.Update();

            Assert.That(_sinks.Count, Is.EqualTo(2));
            Assert.That(first.IsDisposed, Is.True);
            Assert.That(first.PushCount, Is.Zero);
            Assert.That(voice.IsPlaying, Is.True);
            Assert.That(voice.RendersOnAudioThread, Is.False);
            Assert.That(Sink.Peak, Is.InRange(0.7f, 0.95f));
            Assert.That(voice.HasActiveSources, Is.True, "The held gate stays open.");
        }

        [TestCase("a graph from code")]
        [TestCase("a sink that refuses")]
        [TestCase("a failure while it loads")]
        [TestCase("a failure while it plays")]
        public void AHitThatTheMainThreadRendersEnds(string reason)
        {
            using MadeObjects made = new();
            _refuses = string.Equals(reason, "a sink that refuses", StringComparison.Ordinal);
            _firstState = string.Equals(reason, "a failure while it loads", StringComparison.Ordinal) ? LiveGraphState.Loading : LiveGraphState.Ready;
            DspEnvelopeAsset envelope = made.Track(DspEnvelopeAsset.Create(new DspEnvelopeOptions { ReleaseSeconds = 0.05f }));
            DspGraphAsset asset = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[] { DspGraphNode.ForSource("env", envelope), new("out", null) },
                        Edges = new[] { new DspGraphEdge("env", "out") },
                        OutputNode = "out",
                    }
                )
            );
            DspLiveVoice voice = CreateVoice(made);
            string error;
            if (string.Equals(reason, "a graph from code", StringComparison.Ordinal))
            {
                Assert.That(asset.TryCreateGraph(out DspGraph graph), Is.True);
                Assert.That(voice.TryPrepare(graph, 48_000, 2, 7UL, long.MaxValue, out error), Is.True, error);
            }
            else
            {
                Assert.That(voice.TryPrepare(asset, 7UL, long.MaxValue, out error), Is.True, error);
            }

            Assert.That(voice.StartLive(), Is.True);
            if (reason.StartsWith("a failure", StringComparison.Ordinal))
            {
                _refuses = true;
                Sink.GraphState = LiveGraphState.Failed;
                voice.Update();
                voice.Update();
            }

            Assert.That(voice.RendersOnAudioThread, Is.False);
            Assert.That(voice.HasActiveSources, Is.False, "Nothing plays yet.");
            Assert.That(voice.TrySetParameter(new("env", "gate"), 1f), Is.True);
            voice.Update();
            Assert.That(voice.HasActiveSources, Is.True);
            Assert.That(voice.TrySetParameter(new("env", "gate"), 0f), Is.True);
            for (int update = 0; update < 100; ++update)
            {
                Sink.Play(1_024);
                voice.Update();
            }

            Assert.That(voice.HasActiveSources, Is.False, "The note ended.");
        }

        [Test]
        public void AStopRewindsAndTheNextStartPlaysFromTheFirstFrame()
        {
            using MadeObjects made = new();
            DspLiveVoice voice = Prepare(made);
            Assert.That(voice.StartLive(), Is.True);
            Sink.GraphFrame = 48_000L;
            Assert.That(voice.NextSchedulableFrame, Is.GreaterThan(48_000L));

            voice.StopLive();
            Assert.That(Sink.StopCount, Is.EqualTo(1));
            Assert.That(voice.NextSchedulableFrame, Is.Zero);
            Assert.That(voice.StartLive(), Is.True);

            Assert.That(Sink.Calls, Is.EqualTo(new[] { "start", "start" }));
        }

        [Test]
        public void AScheduledChangeKeepsTheLeadOfAMessage()
        {
            using MadeObjects made = new();
            DspLiveVoice voice = Prepare(made);
            DspParameterAddress gain = new("osc", "gain");
            Assert.That(voice.TryScheduleParameter(0L, gain, 0.5f), Is.True);
            Assert.That(voice.StartLive(), Is.True);
            Sink.GraphFrame = 4_800L;
            _ = voice.Pump();
            long next = voice.NextSchedulableFrame;
            // The sound goes on while a script schedules its notes from one frame.
            Sink.GraphFrame += 128L;

            Assert.That(voice.TryScheduleParameter(next - 1L, gain, 0.6f), Is.False);
            Assert.That(voice.TryScheduleParameter(next, gain, 0.7f), Is.True);

            Assert.That(next, Is.EqualTo(4_800L + (long)Math.Ceiling(voice.TargetLeadSeconds * voice.SampleRate)));
            Assert.That(Sink.Calls, Is.EqualTo(new[] { "add osc gain", "schedule 0 0 0.5", "start", $"schedule 0 {next} 0.7" }));
        }

        [Test]
        public void ADeviceChangeSendsTheLevelsBeforeTheStart()
        {
            using MadeObjects made = new();
            DspLiveVoice voice = Prepare(made);
            Assert.That(voice.StartLive(), Is.True);
            Assert.That(voice.TrySetParameter(new("osc", "gain"), 0.8f), Is.True);
            voice.Update();

            voice.OnAudioConfigurationChanged(deviceChanged: true);

            Assert.That(_sinks.Count, Is.EqualTo(2));
            Assert.That(voice.RendersOnAudioThread, Is.True);
            Assert.That(Sink.Calls, Is.EqualTo(new[] { "add osc gain", "restore 0 0.8", "bind 0", "start" }));
        }

        [Test]
        public void AHiddenPageGetsOnlyTheLastChange()
        {
            using MadeObjects made = new();
            DspLiveVoice voice = Prepare(made);
            Assert.That(voice.StartLive(), Is.True);
            Sink.IsPaused = true;
            for (int frame = 1; frame <= 5; ++frame)
            {
                Assert.That(voice.TrySetParameter(new("osc", "gain"), 0.5f + (frame * 0.05f)), Is.True);
                voice.Update();
            }

            Assert.That(Sink.Calls, Is.EqualTo(new[] { "start" }));
            Sink.IsPaused = false;
            voice.Update();

            Assert.That(Sink.Calls, Is.EqualTo(new[] { "start", "add osc gain", "bind 0", "post 0 0.75" }));
        }

        [Test]
        public void AnUpdateWithAChangeAllocatesNothing()
        {
            using MadeObjects made = new();
            DspLiveVoice voice = Prepare(made);
            Assert.That(voice.TryBindParameter(new("osc", "gain"), out int slot), Is.True);
            Assert.That(voice.StartLive(), Is.True);
            voice.Update();
            Sink.RecordsCalls = false;
            int step = 0;
            Action tick = () =>
            {
                ++step;
                Sink.GraphFrame += 800L;
                _ = voice.TrySetBoundParameter(slot, 0.1f + ((step & 7) * 0.1f));
                voice.Update();
            };
            for (int warmup = 0; warmup < 32; ++warmup)
            {
                tick();
            }

            int before = Sink.PostCount;
            AllocationCounter.AssertNoAllocations(tick, 64, "An update of a live voice on the audio thread");
            Assert.That(Sink.PostCount, Is.GreaterThanOrEqualTo(before + 64));
        }

        private sealed class OwnFilterAsset : DspEffectAsset
        {
            public override string Describe()
            {
                return "a filter that the game keeps";
            }

            public override DspEffect CreateEffect()
            {
                return new DspFilter();
            }
        }

        private sealed class KeptToneAsset : DspSourceAsset
        {
            public DspPolyBlepOscillator Tone { get; private set; }

            public override string Describe()
            {
                return "a tone that the game keeps";
            }

            public override DspSource CreateSource()
            {
                Tone = new DspPolyBlepOscillator { Waveform = DspWaveform.Sine, Gain = 0.1f };
                return Tone;
            }
        }

        /// <summary>Notes each call for the audio thread. It also takes chunks, for a voice that the main thread renders.</summary>
        private sealed class GraphSink : ILiveAudioSink, IPausableLiveAudioSink, ILiveGraphSink, IDisposable
        {
            public bool IsOpen => !IsDisposed;
            public int SampleRate { get; }
            public int Channels { get; }
            public double BufferedSeconds => IsOpen ? (_queuedFrames - _playedFrames) / (double)SampleRate : -1d;
            public int UnderrunCount { get; set; }
            public bool IsPaused { get; set; }
            public bool IsDisposed { get; private set; }
            public bool Refuses { get; set; }
            public bool RecordsCalls { get; set; } = true;
            public LiveGraphState GraphState { get; set; }
            public long GraphFrame { get; set; }
            public bool HasActiveSources { get; set; } = true;
            public string Document { get; private set; }
            public List<string> Calls { get; } = new();
            public float Volume { get; private set; } = 1f;
            public float Peak { get; private set; }
            public int PushCount { get; private set; }
            public int PostCount { get; private set; }
            public int ExpectCount { get; private set; }
            public int StopCount { get; private set; }

            private long _queuedFrames;
            private long _playedFrames;
            private int _parameters;

            public GraphSink(int sampleRate, int channels)
            {
                SampleRate = sampleRate;
                Channels = channels;
            }

            public void Play(int frames)
            {
                _playedFrames = Math.Min(_queuedFrames, _playedFrames + frames);
            }

            public bool TryPush(float[] interleavedBuffer, int frameCount, out double bufferedSeconds)
            {
                int samples = frameCount * Channels;
                for (int index = 0; index < samples; ++index)
                {
                    Peak = Math.Max(Peak, Math.Abs(interleavedBuffer[index]));
                }

                ++PushCount;
                _queuedFrames += frameCount;
                bufferedSeconds = BufferedSeconds;
                return true;
            }

            public bool TrySetVolume(float volume)
            {
                Volume = volume;
                return true;
            }

            public bool TrySetPan(float pan)
            {
                return true;
            }

            public bool TryFlushAfter(double keepSeconds, out long keptEndFrame)
            {
                keptEndFrame = _queuedFrames;
                return true;
            }

            public void Stop()
            {
                ++StopCount;
                GraphFrame = 0L;
                _queuedFrames = 0L;
                _playedFrames = 0L;
            }

            public bool TryOpenGraph(string document, ulong seed, long totalFrames, int parameterCapacity)
            {
                Document = document;
                return !Refuses;
            }

            public int AddParameter(in DspParameterAddress address)
            {
                Calls.Add($"add {address.Node} {address.Key}");
                return _parameters++;
            }

            public void BindParameter(int parameter)
            {
                Calls.Add($"bind {parameter}");
            }

            public void ExpectStart(long frame)
            {
                ++ExpectCount;
            }

            public void PostParameter(int parameter, float value)
            {
                ++PostCount;
                if (RecordsCalls)
                {
                    Calls.Add(FormattableString.Invariant($"post {parameter} {value}"));
                }
            }

            public void RepeatParameter(int parameter, long frame)
            {
                Calls.Add(FormattableString.Invariant($"repeat {parameter} {frame}"));
            }

            public void RestoreParameter(int parameter, float value)
            {
                Calls.Add(FormattableString.Invariant($"restore {parameter} {value}"));
            }

            public void ScheduleParameter(int parameter, long frame, float value)
            {
                Calls.Add(FormattableString.Invariant($"schedule {parameter} {frame} {value}"));
            }

            public void StartGraph()
            {
                Calls.Add("start");
            }

            public void Dispose()
            {
                IsDisposed = true;
            }
        }
    }
}
