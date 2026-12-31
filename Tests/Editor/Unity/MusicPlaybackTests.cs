namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System;
    using System.Reflection;
    using NUnit.Framework;
    using UnityEngine;

    public sealed class MusicPlaybackTests
    {
        internal static DspChainAsset Chain(MadeObjects made, float gain, Action create = null)
        {
            Stage stage = made.Track(ScriptableObject.CreateInstance<Stage>());
            stage.gain = gain;
            stage.create = create;
            return made.Track(DspChainAsset.Create(new(stage)));
        }

        private static MusicTrack Track(MadeObjects made, string context, DspChainAsset chain = null, bool loop = true)
        {
            AudioClip clip = made.Track(AudioClip.Create(context, 32_000, 1, 8_000, stream: false));
            return made.Track(
                MusicTrack.Create(
                    new MusicTrackOptions(clip)
                    {
                        Context = context,
                        Loop = loop,
                        StartTimeSeconds = 0.25f,
                        Chain = chain,
                    }
                )
            );
        }

        private static MusicPlayer Player(MadeObjects made, MusicTrack track, float fade = 1.2f)
        {
            MusicPlayer player = made.Track(new GameObject("music")).AddComponent<MusicPlayer>();
            player.Library = made.Track(MusicLibrary.Create(new(track) { FadeInSeconds = 0f, FadeOutSeconds = fade }));
            return player;
        }

        private static void CheckBus(MusicPlayer player, DspChainAsset bus, float gain, int count = MusicPlayer.VoiceCount)
        {
            AudioFilterHost[] voices = player.GetComponentsInChildren<AudioFilterHost>();
            Assert.That(voices.Length, Is.EqualTo(count));
            foreach (AudioFilterHost host in voices)
            {
                float[] block = { 1f, -1f };
                host.ProcessBuffer(block, 1);
                Assert.That(block, Is.EqualTo(new[] { gain, -gain }));
                Assert.That(host.BusChain, Is.SameAs(bus));
            }
            Assert.That(player.BusChain, Is.SameAs(bus));
        }

        private static void AssertPlaying(MusicPlayer player, AudioClip expected)
        {
            int sounding = 0;
            foreach (AudioSource voice in player.GetComponentsInChildren<AudioSource>())
            {
                if (voice.isPlaying)
                {
                    Assert.That(voice.clip, Is.SameAs(expected));
                    ++sounding;
                }
            }
            Assert.That(sounding, Is.EqualTo(expected == null ? 0 : 1));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ARemovedBusLeavesEveryVoiceDry(bool replaceWhilePlaying)
        {
            using MadeObjects made = new();
            MusicTrack track = Track(made, "town");
            MusicPlayer player = Player(made, track);
            if (replaceWhilePlaying)
            {
                player.BusChain = Chain(made, 0.25f);
                player.Play(track);
            }

            DspChainAsset bus = Chain(made, 0.5f);
            ((Stage)bus.Effects[0]).create = () => made.DestroyNow(bus);
            player.BusChain = bus;
            if (!replaceWhilePlaying)
            {
                player.Play(track);
            }

            Assert.That(bus == null);
            CheckBus(player, null, 1f);
            AssertPlaying(player, track.Clip);
            player.Stop();
            player.Tick(2f);
        }

        [TestCase(true, true, false)]
        [TestCase(true, true, true)]
        [TestCase(false, true, false)]
        [TestCase(false, true, true)]
        [TestCase(false, false, false)]
        [TestCase(false, false, true)]
        public void RemovingTheBusWhileAddingAVoiceLeavesEveryVoiceDry(bool busFactory, bool listed, bool fail)
        {
            using MadeObjects made = new();
            DspChainAsset setup = Chain(made, 1f);
            MusicTrack next = Track(made, "next", setup);
            MusicPlayer player = Player(made, listed ? next : Track(made, "other"));
            Assert.That(player.TryUseExternalMix(), Is.True);
            DspChainAsset bus = Chain(made, 0.5f);
            player.BusChain = bus;
            for (int index = 0; index < MusicPlayer.VoiceCount; ++index)
            {
                player.Play(Track(made, "forest"));
                player.CurrentVoiceGain = 1f;
            }

            CheckBus(player, bus, 0.5f);
            Stage stage = (Stage)(busFactory ? bus : setup).Effects[0];
            stage.create = () => made.DestroyNow(bus);
            if (fail)
            {
                stage.create += () => throw new InvalidOperationException();
                Assert.Throws<InvalidOperationException>(() => player.Play(next));
            }
            else
            {
                player.Play(next);
            }

            Assert.That(bus == null, Is.True);
            CheckBus(player, null, 1f, MusicPlayer.VoiceCount + 1);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void AFactoryCanReplaceTheBusOnEveryMusicVoice(bool playing)
        {
            using MadeObjects made = new();
            MusicTrack first = Track(made, "town");
            MusicPlayer player = Player(made, first);
            if (playing)
            {
                player.Play(first);
                player.Play(Track(made, "forest"));
            }

            DspChainAsset wanted = Chain(made, 0.25f);
            player.BusChain = Chain(made, 0.5f, () => player.BusChain = wanted);
            if (!playing)
            {
                player.Play(first);
            }

            CheckBus(player, wanted, 0.25f);

            AudioFilterHost output = player.GetComponentInChildren<AudioFilterHost>();
            DspChain initial = output.LiveBusChain;
            output.OnAudioConfigurationChanged(deviceChanged: true);
            DspChain rebuilt = output.LiveBusChain;
            Assert.That(rebuilt, Is.Not.SameAs(initial));
            output.BusChain = wanted;
            Assert.That(output.LiveBusChain, Is.SameAs(rebuilt));
            player.Stop();
            player.Tick(2f);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ARejectedBusCannotBreakTheNextPlay(bool replace)
        {
            using MadeObjects made = new();
            MusicTrack town = Track(made, "town");
            MusicPlayer player = Player(made, town);
            DspChainAsset original = Chain(made, 0.5f);
            DspChainAsset next = Chain(made, 0.25f);
            player.BusChain = original;
            player.Play(town);
            int attempts = 0;
            DspChainAsset broken = Chain(made, 0.75f, () =>
            {
                ++attempts;
                if (replace)
                {
                    player.BusChain = next;
                }
                throw new InvalidOperationException();
            });
            Assert.Throws<InvalidOperationException>(() => player.BusChain = broken);
            player.Play(town);
            Assert.That(attempts, Is.EqualTo(1));
            Assert.That(player.IsPlaying, Is.True);
            CheckBus(player, replace ? next : original, replace ? 0.25f : 0.5f);
            player.BusChain = broken;
            CheckBus(player, broken, 0.75f);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ARejectedBusLeavesNewVoicesOnTheSameBusAsTheFirst(bool failOnNewVoice)
        {
            using MadeObjects made = new();
            DspChainAsset loading = Chain(made, 1f, () => throw new InvalidOperationException());
            MusicPlayer player = Player(made, Track(made, "forest", loading));
            MusicTrack town = Track(made, "town");
            DspChainAsset previous = Chain(made, 0.5f);
            player.BusChain = previous;
            Assert.Throws<InvalidOperationException>(() => player.Play(town));

            DspChainAsset broken = Chain(made, 0.25f);
            Stage stage = (Stage)broken.Effects[0];
            int calls = 0;
            void Reject()
            {
                int channels = player.GetComponentInChildren<AudioFilterHost>().ChannelCount;
                if (++calls == (failOnNewVoice ? channels + 1 : 1))
                {
                    throw new InvalidOperationException();
                }
                stage.create = Reject;
            }

            stage.create = Reject;
            ((Stage)loading.Effects[0]).create = () => player.BusChain = broken;
            Assert.Throws<InvalidOperationException>(() => player.Play(town));
            player.Play(town);
            CheckBus(player, previous, 0.5f);
            AssertPlaying(player, town.Clip);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void AFactoryCanReplayTheSameOneShotAndItsStopCanChangeTheBus(bool fail)
        {
            using MadeObjects made = new();
            MusicTrack intro = Track(made, "intro", loop: false);
            MusicPlayer player = Player(made, intro);
            player.Play(intro);
            player.GetMonitorSource(0).Stop();
            player.Tick(1f);

            player.BusChain = Chain(made, 0.5f, () => player.Play(intro));
            Assert.That(player.IsPlaying, Is.True);
            DspChainAsset next = Chain(made, 0.25f);
            player.Stopped += () => player.BusChain = next;
            player.GetMonitorSource(0).Stop();
            if (fail)
            {
                player.Stopped += () => throw new InvalidOperationException();
                Assert.Throws<InvalidOperationException>(player.Stop);
            }
            else
            {
                player.Stop();
            }
            CheckBus(player, next, 0.25f);
        }

        [Test]
        public void AValidBusDoesNotRetryAFailedTrack()
        {
            using MadeObjects made = new();
            MusicTrack town = Track(made, "town");
            MusicPlayer player = Player(made, town);
            player.Play(town);
            MusicTrack rejected = Track(made, "cave", Chain(made, 0.5f, () => throw new InvalidOperationException()));
            Assert.Throws<InvalidOperationException>(() => player.Play(rejected));
            DspChainAsset next = Chain(made, 0.25f);
            player.BusChain = next;
            CheckBus(player, next, 0.25f);
            Assert.That(player.GetMonitorSource(0).isPlaying, Is.True);
        }

        [Test]
        public void AStopWhileRebuildingTheTrackAfterARefreshLeavesNoSound()
        {
            using MadeObjects made = new();
            MusicPlayer player = Player(made, Track(made, "town"));
            DspChainAsset chain = Chain(made, 0.5f);
            player.BusChain = Chain(made, 0.25f, () =>
            {
                player.GetComponentInChildren<AudioFilterHost>().OnAudioConfigurationChanged(deviceChanged: true);
                ((Stage)chain.Effects[0]).create = player.Stop;
            });
            player.Play(Track(made, "cave", chain));
            player.Tick(2f);
            Assert.That(player.Current == null);
            Assert.That(player.IsPlaying, Is.False);
            Assert.That(player.TryObserveDeck(0, out _, out _), Is.False);
        }

        [Test]
        public void ADeviceRefreshDuringBusSetupKeepsTheLastRequest()
        {
            using MadeObjects made = new();
            MusicTrack town = Track(made, "town");
            MusicPlayer player = Player(made, town);
            player.BusChain = Chain(made, 0.125f);
            player.Play(town);
            AudioFilterHost[] voices = player.GetComponentsInChildren<AudioFilterHost>();
            DspChainAsset wanted = Chain(made, 0.25f);
            DspChainAsset replacement = Chain(made, 0.5f);
            Stage stage = (Stage)replacement.Effects[0];
            int calls = 0;
            int channels = voices[0].ChannelCount;
            void Prepare()
            {
                ++calls;
                if (calls == channels + 1)
                {
                    voices[0].OnAudioConfigurationChanged(deviceChanged: true);
                }
                if (calls == channels * voices.Length + 1)
                {
                    player.BusChain = wanted;
                }
                stage.create = Prepare;
            }

            stage.create = Prepare;
            player.BusChain = replacement;
            CheckBus(player, wanted, 0.25f);
            player.Stop();
            player.Tick(2f);
        }

        [Test]
        public void ADestroyedRunningBusDuringAThrowingReplacementClearsOnTheNextRequest()
        {
            using MadeObjects made = new();
            MusicTrack town = Track(made, "town");
            MusicPlayer player = Player(made, town);
            DspChainAsset original = Chain(made, 0.25f);
            player.BusChain = original;
            player.Play(town);
            CheckBus(player, original, 0.25f);

            DspChainAsset failing = Chain(made, 0.5f, () =>
            {
                if (original != null)
                {
                    made.DestroyNow(original);
                }
                throw new InvalidOperationException("replacement bus failed");
            });
            Assert.Throws<InvalidOperationException>(() => player.BusChain = failing);
            Assert.That(player.BusChain == null, Is.True);

            player.Play(town);
            CheckBus(player, null, 1f);
            player.Stop();
            player.Tick(2f);
        }

        [TestCase(true, false)]
        [TestCase(false, false)]
        [TestCase(true, true)]
        [TestCase(false, true)]
        public void AStopHandlerCanReplaceACompletedTrackAndStopItAgain(bool takeOverride, bool throwAfterRequest)
        {
            using MadeObjects made = new();
            MusicTrack intro = Track(made, "intro", loop: false);
            MusicTrack theme = Track(made, "theme");
            MusicPlayer player = Player(made, intro);
            player.Play(intro);
            player.GetMonitorSource(0).Stop();
            MusicOverrideLease held = new();
            int stops = 0;
            player.Stopped += () =>
            {
                ++stops;
                if (stops == 1)
                {
                    if (takeOverride)
                    {
                        held = player.Override(theme);
                    }
                    else
                    {
                        player.Play(theme);
                    }
                    if (throwAfterRequest)
                    {
                        throw new InvalidOperationException();
                    }
                }
            };
            if (throwAfterRequest)
            {
                Assert.Throws<InvalidOperationException>(() => player.Play(theme));
            }
            else
            {
                player.Stop();
            }
            player.Tick(2f);
            Assert.That(player.Current, Is.SameAs(theme));
            Assert.That(player.IsPlaying, Is.True);
            Assert.That(held.IsValid, Is.EqualTo(takeOverride));
            held.Dispose();
            Assert.That(player.IsOverridden, Is.False);
            player.Stop();
            player.Tick(2f);
            Assert.That(stops, Is.EqualTo(2));
            AssertPlaying(player, null);
        }

        [TestCase(false, false)]
        [TestCase(false, true)]
        [TestCase(true, false)]
        [TestCase(true, true)]
        public void ARequestAfterAOneShotEndsStartsItAgainBeforeTheNextTick(bool pause, bool reclaim)
        {
            using MadeObjects made = new();
            MusicTrack start = Track(made, "start", loop: false);
            MusicPlayer player = Player(made, start);
            player.Play(start);
            if (reclaim)
            {
                player.Play(Track(made, "other"));
            }

            player.GetMonitorSource(0).Stop();
            player.Paused = pause;
            player.Play(start);
            player.Paused = false;
            player.Tick(2f);
            Assert.That(player.IsPlaying, Is.True);
            Assert.That(player.Current, Is.SameAs(start));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void AFactoryCanReturnToThePausedTrackWithoutRestartingIt(bool fail)
        {
            using MadeObjects made = new();
            MusicTrack first = Track(made, "town");
            MusicPlayer player = Player(made, first);
            player.Play(first);
            player.Paused = true;
            AudioSource source = player.GetMonitorSource(0);
            source.timeSamples = 8_000;
            int changes = 0;
            player.TrackChanged += _ => ++changes;
            MusicTrack second = Track(made, "battle", Chain(made, 0.5f, () =>
                {
                    player.Play(first);
                    if (fail)
                    {
                        throw new InvalidOperationException();
                    }
                }));
            if (fail)
            {
                Assert.Throws<InvalidOperationException>(() => player.Play(second));
            }
            else
            {
                player.Play(second);
            }

            player.Tick(2f);
            Assert.That(player.Current, Is.SameAs(first));
            Assert.That(changes, Is.Zero);
            Assert.That(source.timeSamples, Is.EqualTo(8_000));
            player.Paused = false;
            Assert.That(source.isPlaying, Is.True);
        }

        [TestCase(false, false)]
        [TestCase(false, true)]
        [TestCase(true, false)]
        [TestCase(true, true)]
        public void ReturningToAFadingTrackUsesItsOwnPreparedVoice(bool paused, bool addThird)
        {
            using MadeObjects made = new();
            MusicTrack second = Track(made, "bridge");
            MusicPlayer player = Player(made, second);
            DspChainAsset chain = Chain(made, 0.5f);
            MusicTrack first = Track(made, "town", chain);
            player.Play(first);
            player.Paused = paused;
            AudioSource voice = player.GetMonitorSource(0);
            if (paused)
            {
                voice.timeSamples = 8_000;
            }
            int rebuilds = 0;
            ((Stage)chain.Effects[0]).create = () => ++rebuilds;
            player.Play(second);
            if (addThird)
            {
                player.Play(Track(made, "forest"));
            }

            Assert.That(voice.clip, Is.SameAs(first.Clip));
            player.Play(first);
            Assert.That(rebuilds, Is.Zero);
            if (paused)
            {
                Assert.That(voice.timeSamples, Is.EqualTo(8_000));
            }
            player.Paused = false;
            player.Tick(2f);
            Assert.That(voice.isPlaying, Is.True);
        }

        [Test]
        public void ATrackUsesTheVoiceItPreparedEvenIfAnEarlierFadeEnds()
        {
            using MadeObjects made = new();
            MusicTrack first = Track(made, "town");
            MusicPlayer player = Player(made, first);
            player.Play(first);
            player.Play(Track(made, "bridge"));
            AudioSource outgoing = player.GetMonitorSource(0);
            AudioSource free = player.GetMonitorSource(2);
            MusicTrack next = Track(made, "forest", Chain(made, 0.5f, () => outgoing.Stop()));
            player.Play(next);
            Assert.That(free.clip, Is.SameAs(next.Clip));
            Assert.That(free.isPlaying, Is.True);
        }

        [TestCase(21_600f, 144, false)]
        [TestCase(21_600f, 240, true)]
        [TestCase(524_288f, 60, true)]
        public void AVoiceLeavesOnTheLastFadeStepAtAnyUptime(float uptime, int rate, bool paused)
        {
            using MadeObjects made = new();
            MusicTrack town = Track(made, "town");
            MusicPlayer player = Player(made, town);
            player.Tick(uptime);
            player.Play(town);
            player.Paused = paused;
            player.Stop();
            MusicRamp expected = new(1f, 0f, player.Library.FadeOutSeconds, player.Library.FadeOutEase);
            float step = 1f / rate;
            for (int tick = 0; tick < 2 * rate && !expected.IsFinished; ++tick)
            {
                float gain = expected.Advance(step);
                player.Tick(step);
                Assert.That(player.TryObserveDeck(0, out _, out float fade), Is.EqualTo(!expected.IsFinished));
                Assert.That(fade, Is.EqualTo(gain));
            }
            Assert.That(expected.IsFinished, Is.True);
        }

        [TestCase(true)]
        [TestCase(false)]
        public void ASecondFactoryCanStopOrReplaceTheMusicEvenIfItThrows(bool stop)
        {
            using MadeObjects made = new();
            MusicTrack town = Track(made, "town");
            MusicTrack winner = Track(made, "forest");
            MusicPlayer player = Player(made, town);
            player.Play(town);
            MusicTrack middle = Track(made, "bridge", Chain(made, 0.5f, () =>
                {
                    if (stop)
                    {
                        player.Stop();
                    }
                    else
                    {
                        player.Play(winner);
                    }

                    throw new InvalidOperationException();
                }));
            MusicTrack first = Track(made, "battle", Chain(made, 0.25f, () => player.Play(middle)));
            Assert.Throws<InvalidOperationException>(() => player.Play(first));
            player.Tick(2f);
            Assert.That(player.IsPlaying, Is.EqualTo(!stop));
            AssertPlaying(player, stop ? null : winner.Clip);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void AnOverrideThatFailsDuringSetupReturnsToThePreviousSelection(bool paused)
        {
            using MadeObjects made = new();
            MusicTrack town = Track(made, "town");
            MusicTrack bridge = Track(made, "bridge");
            MusicPlayer player = Player(made, town);
            player.Paused = paused;
            player.Play(town);
            MusicOverrideLease prior = new();
            if (paused)
            {
                prior = player.Override(bridge);
            }

            MusicTrack broken = Track(made, "cave", Chain(made, 0.5f, () => throw new InvalidOperationException()));
            Assert.Throws<InvalidOperationException>(() => player.Override(broken));
            Assert.That(player.Current, Is.SameAs(paused ? bridge : town));
            Assert.That(player.IsOverridden, Is.EqualTo(paused));
            if (paused)
            {
                prior.Dispose();
                Assert.That(player.Current, Is.SameAs(town));
                Assert.That(player.IsOverridden, Is.False);
            }

            player.Paused = false;
            player.Tick(2f);
            Assert.That(player.GetMonitorSource(0).clip, Is.SameAs(town.Clip));
            Assert.That(player.GetMonitorSource(0).isPlaying, Is.True);
        }

        [TestCase(false, false, false)]
        [TestCase(true, false, false)]
        [TestCase(false, true, false)]
        [TestCase(true, true, false)]
        [TestCase(false, false, true)]
        [TestCase(true, true, true)]
        public void AReleasedOverrideFadesEvenWhenTheContextEffectThrows(bool paused, bool replaceWithContext, bool requestAgain)
        {
            using MadeObjects made = new();
            MusicTrack bridge = Track(made, "bridge");
            MusicPlayer player = Player(made, bridge);
            DspChainAsset chain = Chain(made, 0.5f);
            MusicTrack town = Track(made, "town", chain);
            player.Play(town);
            MusicOverrideLease bridgeLease = player.Override(bridge);
            player.Tick(2f);
            MusicOverrideLease active = player.Override(Track(made, "battle"));
            bridgeLease.Dispose();
            player.Tick(2f);
            player.Paused = paused;
            Stage stage = (Stage)chain.Effects[0];
            void Fail()
            {
                if (requestAgain)
                {
                    stage.create = Fail;
                    player.Play(town);
                }
                throw new InvalidOperationException();
            }
            stage.create = Fail;
            if (replaceWithContext)
            {
                Assert.Throws<InvalidOperationException>(() => player.Play(town));
            }
            else
            {
                Assert.Throws<InvalidOperationException>(() => active.Dispose());
            }
            Assert.That(player.IsOverridden, Is.False);
            Assert.That(player.Current, Is.SameAs(town));
            stage.create = null;
            player.Tick(2f);
            player.Paused = false;
            AssertPlaying(player, null);
            player.Play(town);
            player.Tick(2f);
            Assert.That(player.IsPlaying, Is.True);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ADeviceChangeDuringGraphSetupCannotLoseAStop(bool paused)
        {
            using MadeObjects made = new();
            MusicTrack town = Track(made, "town");
            MusicPlayer player = Player(made, town);
            player.Play(town);
            player.Paused = paused;
            DspChainAsset chain = Chain(made, 1f);
            DspChainAsset reset = Chain(made, 1f, () =>
            {
                foreach (AudioFilterHost host in player.GetComponentsInChildren<AudioFilterHost>())
                {
                    host.OnAudioConfigurationChanged(true);
                }
                ((Stage)chain.Effects[0]).create = player.Stop;
            });
            DspGraphAsset graph = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[] { new DspGraphNode("in", reset), new DspGraphNode("out", null) },
                        Edges = new[] { new DspGraphEdge("in", "out") },
                        InputNode = "in",
                        OutputNode = "out",
                    }
                )
            );
            MusicTrack next = made.Track(MusicTrack.Create(new MusicTrackOptions(town.Clip) { Graph = graph, Chain = chain }));

            player.Play(next);
            player.Paused = false;
            player.Tick(2f);
            Assert.That(player.Current == null);
            Assert.That(player.IsPlaying, Is.False);
            AssertPlaying(player, null);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void AThrowingStopHandlerCannotDelayAFadeOrLoseAReplay(bool replay)
        {
            using MadeObjects made = new();
            MusicTrack intro = Track(made, "intro", loop: false);
            MusicPlayer player = Player(made, intro, fade: 0.25f);
            player.Play(intro);
            player.Play(Track(made, "theme"));
            player.Play(intro);
            AudioSource outgoing = player.GetMonitorSource(1);
            Assert.That(outgoing.isPlaying, Is.True);
            AudioSource first = player.GetMonitorSource(0);
            first.Stop();
            if (replay)
            {
                first.ignoreListenerPause = false;
                bool paused = AudioListener.pause;
                try
                {
                    AudioListener.pause = true;
                    player.Play(intro);
                }
                finally
                {
                    AudioListener.pause = paused;
                }
            }
            player.Stopped += () => throw new InvalidOperationException();
            Assert.Throws<InvalidOperationException>(() => player.Tick(0.25f));
            Assert.That(outgoing.isPlaying, Is.False);
            Assert.That(player.IsPlaying, Is.EqualTo(replay));
        }

        [Test]
        public void AnOverrideThatEndsDuringItsCallbackWaitsForAnotherRequest()
        {
            using MadeObjects made = new();
            MusicTrack sting = Track(made, "sting", loop: false);
            MusicPlayer player = Player(made, sting);
            int changes = 0;
            player.TrackChanged += _ =>
            {
                if (++changes == 1)
                {
                    player.GetMonitorSource(0).Stop();
                }
            };
            using MusicOverrideLease first = player.Override(sting);
            player.Tick(0.01f);
            Assert.That(changes, Is.EqualTo(1));
            Assert.That(player.IsPlaying, Is.False);

            using MusicOverrideLease second = player.Override(sting);
            Assert.That(changes, Is.EqualTo(2));
            Assert.That(player.IsPlaying, Is.True);
        }

        [Test]
        public void AnOverrideCannotStickIfRestartingItsTrackThrows()
        {
            using MadeObjects made = new();
            MusicTrack town = Track(made, "town", loop: false);
            MusicPlayer player = Player(made, town);
            player.Play(town);
            player.GetMonitorSource(0).Stop();
            player.TrackChanged += _ => throw new InvalidOperationException();
            Assert.Throws<InvalidOperationException>(() => player.Override(town));
            Assert.That(player.IsOverridden, Is.False);
            Assert.That(player.Current, Is.SameAs(town));
        }

        [TestCase(false, false, false)]
        [TestCase(true, false, false)]
        [TestCase(false, true, false)]
        [TestCase(true, true, false)]
        [TestCase(false, false, true)]
        [TestCase(true, false, true)]
        [TestCase(false, true, true)]
        [TestCase(true, true, true)]
        public void AReplayDuringListenerPauseRestartsOnlyAFinishedTrack(bool ended, bool localPause, bool pauseAgain)
        {
            using MadeObjects made = new();
            MusicTrack intro = Track(made, "intro", loop: false);
            MusicPlayer player = Player(made, intro);
            FieldInfo keepPlaying = typeof(MusicPlayer).GetField("_playsWhilePaused", BindingFlags.NonPublic | BindingFlags.Instance);
            keepPlaying.SetValue(player, false);
            bool paused = AudioListener.pause;
            try
            {
                AudioListener.pause = false;
                int changes = 0;
                int stops = 0;
                player.TrackChanged += _ => ++changes;
                player.Stopped += () => ++stops;
                player.Play(intro);
                if (ended)
                {
                    player.GetMonitorSource(0).Stop();
                }
                AudioListener.pause = true;
                player.Paused = localPause;
                player.Tick(0.05f);
                player.Play(intro);
                player.Tick(0.05f);
                player.Tick(0.05f);
                Assert.That(changes, Is.EqualTo(1));
                Assert.That(stops, Is.Zero);
                Assert.That(player.TryObserveDeck(0, out MusicTrack held, out _), Is.True);
                Assert.That(held, Is.SameAs(intro));
                AudioListener.pause = false;
                if (localPause)
                {
                    player.Play(intro);
                    player.Paused = false;
                }
                if (pauseAgain)
                {
                    player.Paused = true;
                    player.Tick(0.05f);
                    player.Paused = false;
                }
                player.Tick(0.05f);
                Assert.That(changes, Is.EqualTo(ended ? 2 : 1));
                Assert.That(stops, Is.EqualTo(ended ? 1 : 0));
                Assert.That(player.IsPlaying, Is.True);
            }
            finally
            {
                AudioListener.pause = paused;
                player.Stop();
                player.Tick(2f);
            }
        }

        [TestCase(0, TestName = "Releasing equivalent music by lease keeps the context")]
        [TestCase(1, TestName = "Disposing an equivalent track keeps the context")]
        [TestCase(2, TestName = "Two contexts can share music")]
        [TestCase(3, TestName = "Reclaiming a fade adopts the new asset")]
        [TestCase(4, TestName = "A factory can replace and retire a track before returning")]
        [TestCase(5, TestName = "A factory can reclaim and retire a track before returning")]
        public void RetiringAnEquivalentTrackKeepsTheDeckAndPlayhead(int route)
        {
            using MadeObjects made = new();
            AudioClip clip = made.Track(AudioClip.Create("theme", 32_000, 1, 8_000, stream: false));
            MusicTrack town = made.Track(MusicTrack.Create(new MusicTrackOptions(clip) { Context = "town", VolumeScale = 0.25f }));
            MusicTrack old = made.Track(MusicTrack.Create(new MusicTrackOptions(clip) { Context = "temporary", VolumeScale = 0.25f }));
            MusicTrack bridge = Track(made, "bridge");
            MusicPlayer player = Player(made, town);
            MusicOverrideLease active = new();
            MusicOverrideLease stale = new();
            if (route < 2)
            {
                player.Play(town);
                stale = player.Override(bridge);
                player.Tick(2f);
                active = player.Override(old);
                player.Tick(2f);
            }
            else
            {
                player.Play(old);
            }

            AudioSource held = player.GetMonitorSource(0);
            Assert.That(held.clip, Is.SameAs(clip));
            player.Paused = true;
            held.timeSamples = 8_000;
            bool reclaim = route == 3 || route == 5;
            if (reclaim)
            {
                player.Play(bridge);
            }

            int changes = 0;
            player.TrackChanged += _ => ++changes;
            if (route == 0)
            {
                stale.Dispose();
                player.ReleaseOverride(active);
            }
            else if (route == 1)
            {
                stale.Dispose();
                active.Dispose();
            }
            else if (route < 4)
            {
                player.Play(town);
            }
            else
            {
                DspChainAsset chain = Chain(made, 1f, () =>
                {
                    player.Play(town);
                    made.DestroyNow(old);
                });
                player.Play(Track(made, "temporary", chain));
            }
            if (route < 4)
            {
                made.DestroyNow(old);
            }

            if (2 <= route)
            {
                stale.Dispose();
            }
            player.Tick(0.1f);
            Assert.That(player.Current, Is.SameAs(town));
            Assert.That(player.TryObserveDeck(0, out MusicTrack selected, out _), Is.True);
            Assert.That(selected, Is.SameAs(town));
            Assert.That(held.volume, Is.EqualTo(0.25f).Within(0.001f));
            player.Play(town);
            player.Tick(2f);
            Assert.That(changes, Is.EqualTo(reclaim ? 1 : 0));
            Assert.That(held.timeSamples, Is.EqualTo(8_000));
            player.Paused = false;
            AssertPlaying(player, clip);
        }

        [TestCase(false, TestName = "Destroying the playing track before Play keeps the playhead and gain")]
        [TestCase(true, TestName = "Destroying an override before release keeps the playhead and gain")]
        public void DestroyingAnOldTrackFirstStillKeepsEquivalentPlayback(bool releaseOverride)
        {
            using MadeObjects made = new();
            AudioClip clip = made.Track(AudioClip.Create("theme-first", 32_000, 1, 8_000, stream: false));
            MusicTrack town = made.Track(MusicTrack.Create(new MusicTrackOptions(clip) { Context = "town", VolumeScale = 0.25f }));
            MusicTrack old = made.Track(MusicTrack.Create(new MusicTrackOptions(clip) { Context = "temporary", VolumeScale = 0.25f }));
            MusicPlayer player = Player(made, town);
            MusicOverrideLease active = new();
            if (releaseOverride)
            {
                player.Play(town);
                active = player.Override(old);
            }
            else
            {
                player.Play(old);
            }

            AudioSource held = player.GetMonitorSource(0);
            Assert.That(held.clip == clip, Is.True);
            player.Paused = true;
            held.timeSamples = 8_000;

            int changes = 0;
            player.TrackChanged += _ => ++changes;
            made.DestroyNow(old);
            if (releaseOverride)
            {
                Assert.That(player.ReleaseOverride(active), Is.False);
            }
            else
            {
                player.Play(town);
            }

            player.Tick(0.1f);
            Assert.That(player.Current == town, Is.True);
            Assert.That(player.TryObserveDeck(0, out MusicTrack selected, out _), Is.True);
            Assert.That(selected == town, Is.True);
            Assert.That(held.volume, Is.EqualTo(0.25f).Within(0.001f));
            Assert.That(changes, Is.Zero);
            Assert.That(held.timeSamples, Is.EqualTo(8_000));
            player.Paused = false;
            AssertPlaying(player, clip);
        }

        [TestCase(0f)]
        [TestCase(0.25f)]
        public void DestroyingTheTrackAssetKeepsTheFadeAndVolumeRamp(float gain)
        {
            using MadeObjects made = new();
            MusicTrack bridge = Track(made, "bridge");
            MusicTrack theme = made.Track(MusicTrack.Create(new MusicTrackOptions(bridge.Clip) { VolumeScale = gain }));
            MusicPlayer player = Player(made, bridge, fade: 1f);
            player.Play(theme);
            AudioSource retired = player.GetMonitorSource(0);
            player.Stop();
            made.DestroyNow(theme);
            player.Volume = 0f;
            player.Tick(0.005f);
            float fade = 1f - MusicEasing.Evaluate(player.Library.FadeOutEase, 0.005f);
            Assert.That(retired.volume, Is.EqualTo(gain * 0.5f * fade).Within(0.0001f));
            player.Play(bridge);
            Assert.That(player.GetMonitorSource(1).isPlaying, Is.True);
            Assert.That(retired.isPlaying, Is.True);
            player.Tick(1f);
            Assert.That(retired.isPlaying, Is.False);
        }

        [Test]
        public void ConfigurationResetRecoversActivePausedAndCrossfadingDecksAndEndsLostOnes()
        {
            using MadeObjects made = new();
            MusicTrack theme = Track(made, "theme");
            MusicTrack bridge = Track(made, "bridge");
            MusicPlayer player = Player(made, theme, fade: 1f);
            int stoppedCount = 0;
            player.Stopped += () => ++stoppedCount;

            // Active looping deck stopped by AudioSettings.Reset resumes at its last observed sample.
            player.Play(theme);
            AudioSource deck0 = player.GetMonitorSource(0);
            deck0.timeSamples = 1_234;
            player.Tick(0.05f);
            deck0.Stop();
            deck0.timeSamples = 0;

            player.OnAudioConfigurationChanged(deviceChanged: false);

            Assert.That(player.IsPlaying, Is.True);
            Assert.That(deck0.isPlaying, Is.True);
            Assert.That(deck0.timeSamples, Is.EqualTo(1_234));
            Assert.That(stoppedCount, Is.Zero);

            // Crossfading outgoing deck also recovers alongside the new current deck.
            player.Play(bridge);
            AudioSource deck1 = player.GetMonitorSource(1);
            deck1.timeSamples = 567;
            player.Tick(0.1f);
            deck0.Stop();
            deck0.timeSamples = 0;
            deck1.Stop();
            deck1.timeSamples = 0;

            player.OnAudioConfigurationChanged(deviceChanged: true);

            Assert.That(deck0.isPlaying, Is.True, "outgoing crossfade deck recovers");
            Assert.That(deck1.isPlaying, Is.True, "incoming current deck recovers");
            Assert.That(deck1.timeSamples, Is.EqualTo(567));
            Assert.That(stoppedCount, Is.Zero);

            // Finish crossfade, pause, simulate reset zeroing the paused source, and verify unpause resumes at the saved playhead.
            player.Tick(1f);
            deck1.timeSamples = 2_048;
            player.Paused = true;
            deck1.Stop();
            deck1.timeSamples = 0;

            player.OnAudioConfigurationChanged(deviceChanged: false);

            Assert.That(deck1.isPlaying, Is.False, "paused deck stays paused after reset");
            Assert.That(deck1.timeSamples, Is.EqualTo(2_048), "paused deck keeps its saved playhead");
            Assert.That(stoppedCount, Is.Zero);

            player.Paused = false;
            Assert.That(deck1.isPlaying, Is.True, "unpausing after reset resumes the deck");

            // A deck whose clip disappeared during reset ends cleanly with Stopped.
            deck1.Stop();
            deck1.clip = null;
            player.OnAudioConfigurationChanged(deviceChanged: false);

            Assert.That(player.IsPlaying, Is.False);
            Assert.That(stoppedCount, Is.EqualTo(1));
        }

        [Test]
        public void ConfigurationResetIsolatesStoppedHandlerExceptionsSoOtherListenersStillRun()
        {
            using MadeObjects made = new();
            MusicTrack theme = Track(made, "theme");
            MusicPlayer player = Player(made, theme, fade: 0f);
            player.Play(theme);
            AudioSource deck = player.GetMonitorSource(0);
            deck.Stop();
            deck.clip = null;

            player.Stopped += () => throw new InvalidOperationException("listener failure");
            bool nextListenerRan = false;
            AudioSettings.AudioConfigurationChangeHandler multicast = player.OnAudioConfigurationChanged;
            multicast += _ => nextListenerRan = true;

            UnityEngine.TestTools.LogAssert.Expect(LogType.Exception, "InvalidOperationException: listener failure");
            Assert.That(() => multicast(false), Throws.Nothing);
            Assert.That(nextListenerRan, Is.True, "a throwing Stopped handler must not abort subsequent configuration-change listeners");
            Assert.That(player.IsPlaying, Is.False);
        }

        private sealed class Stage : DspEffectAsset
        {
            internal Action create;
            internal float gain;

            public override string Describe()
            {
                return "Scale each sample";
            }

            public override DspEffect CreateEffect()
            {
                Action first = create;
                create = null;
                first?.Invoke();
                return new Scale(gain);
            }
        }

        private sealed class Scale : DspEffect
        {
            public override string DisplayName => "Scale";
            private readonly float _gain;

            public Scale(float gain)
            {
                _gain = gain;
            }

            public override void Process(float[] buffer, int offset, int count, int channels)
            {
                for (int index = offset; index < offset + count; ++index)
                {
                    buffer[index] *= _gain;
                }
            }

            protected override void PrepareCore(int sampleRate, int maxBlockSize, int channels) { }
        }
    }
}
