namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System;
    using System.Reflection;
    using NUnit.Framework;
    using UnityEngine;

    public sealed class MusicPlaybackTests
    {
        private static MusicTrack Track(MadeObjects made, string context, DspChainAsset chain = null, bool loop = true)
        {
            AudioClip clip = made.Track(AudioClip.Create(context, 32_000, 1, 8_000, stream: false));
            return made.Track(MusicTrack.Create(clip, context, loop, startTimeSeconds: 0.25f, chain: chain));
        }

        private static MusicPlayer Player(MadeObjects made, MusicTrack track, float fade = 1.2f)
        {
            MusicPlayer player = made.Track(new GameObject("music")).AddComponent<MusicPlayer>();
            player.Library = made.Track(MusicLibrary.Create(new[] { track }, fadeInSeconds: 0f, fadeOutSeconds: fade));
            return player;
        }

        private static DspChainAsset Chain(MadeObjects made, float gain, Action create = null)
        {
            Stage stage = made.Track(ScriptableObject.CreateInstance<Stage>());
            stage.gain = gain;
            stage.create = create;
            return made.Track(DspChainAsset.Create(new[] { stage }));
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
        public void AnOverrideThatFailsDuringSetupReturnsToTheContext(bool paused)
        {
            using MadeObjects made = new();
            MusicTrack town = Track(made, "town");
            MusicPlayer player = Player(made, town);
            player.Paused = paused;
            player.Play(town);
            if (paused)
            {
                _ = player.Override(Track(made, "bridge"));
            }

            MusicTrack broken = Track(made, "cave", Chain(made, 0.5f, () => throw new InvalidOperationException()));
            Assert.Throws<InvalidOperationException>(() => player.Override(broken));
            Assert.That(player.Current, Is.SameAs(town));
            Assert.That(player.IsOverridden, Is.False);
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
            _ = player.Override(bridge);
            player.Tick(2f);
            MusicOverrideLease active = player.Override(Track(made, "battle"));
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
                Assert.Throws<InvalidOperationException>(() => player.Override(town));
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
                DspGraphAsset.Create(new[] { new DspGraphNode("in", reset), new DspGraphNode("out", null) }, new[] { new DspGraphEdge("in", "out") }, "in", "out")
            );
            MusicTrack next = made.Track(MusicTrack.CreateWithGraph(town.Clip, graph, chain: chain));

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
