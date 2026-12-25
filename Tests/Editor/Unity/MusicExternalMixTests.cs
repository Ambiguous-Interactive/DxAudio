namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System;
    using NUnit.Framework;
    using UnityEngine;

    public sealed class MusicExternalMixTests
    {
        private static MusicPlayer Player(MadeObjects made)
        {
            MusicPlayer player = made.Track(new GameObject("external mix")).AddComponent<MusicPlayer>();
            player.Library = made.Track(MusicLibrary.Create(new() { FadeInSeconds = 0f, FadeOutSeconds = 1f }));
            return player;
        }

        private static MusicTrack Track(MadeObjects made, AudioClip shared = null, float trim = 1f, DspChainAsset chain = null)
        {
            AudioClip clip = shared != null ? shared : made.Track(AudioClip.Create("track", 32_000, 1, 8_000, stream: false));
            return made.Track(
                MusicTrack.Create(
                    new MusicTrackOptions(clip)
                    {
                        VolumeScale = trim,
                        StartTimeSeconds = 0.25f,
                        Chain = chain,
                    }
                )
            );
        }

        [Test]
        public void TheNormalPlayerKeepsItsRampAndThreeVoices()
        {
            using MadeObjects made = new();
            MusicPlayer player = Player(made);
            MusicTrack track = Track(made);
            player.Play(track);
            Assert.That(player.TryUseExternalMix(), Is.False);
            player.CurrentVoiceGain = 0.25f;
            Assert.That(player.GetMonitorSource(0).volume, Is.EqualTo(1f));
            player.Play(Track(made));
            player.Play(Track(made));
            player.Play(Track(made));
            Assert.That(player.DeckCount, Is.EqualTo(3));
            player.Stop();
            player.Tick(1f);
            Assert.That(player.TryUseExternalMix(), Is.False);
        }

        [Test]
        public void ExternalGainStartsSilentAndKeepsTheTrimAndPlayerControls()
        {
            using MadeObjects made = new();
            MusicPlayer player = Player(made);
            MusicTrack track = Track(made, trim: 0.5f);
            player.Volume = 0.5f;
            player.Muted = true;
            player.Paused = true;
            Assert.That(player.TryUseExternalMix(), Is.True);
            player.CurrentVoiceGain = 1f;
            Assert.That(player.CurrentVoiceGain, Is.Zero);
            player.Play(track);
            AudioSource source = player.GetMonitorSource(0);
            Assert.That(source.volume, Is.Zero);
            Assert.That(source.mute, Is.True);
            Assert.That(player.TryUseExternalMix(), Is.False);
            player.CurrentVoiceGain = 0.5f;
            player.CurrentVoiceGain = float.NaN;
            player.CurrentVoiceGain = float.PositiveInfinity;
            player.CurrentVoiceGain = float.NegativeInfinity;
            Assert.That(player.CurrentVoiceGain, Is.EqualTo(0.5f));
            Assert.That(source.volume, Is.EqualTo(0.125f));
            player.Paused = false;
            player.Muted = false;
            player.SetAuditionGain(0.5f);
            player.CurrentVoiceGain = 2f;
            Assert.That(player.CurrentVoiceGain, Is.EqualTo(1f));
            Assert.That(source.mute, Is.False);
            Assert.That(source.volume, Is.EqualTo(0.125f));
            player.CurrentVoiceGain = -1f;
            Assert.That(source.volume, Is.Zero);
            made.DestroyNow(track.Clip);
            player.CurrentVoiceGain = 0.5f;
            Assert.That(player.CurrentVoiceGain, Is.Zero);
            player.Tick(0f);
            Assert.That(player.IsPlaying, Is.False);
        }

        [Test]
        public void ExternalMixComposesAndSweepsDucksWithoutChangingTheSources()
        {
            using MadeObjects made = new();
            MusicPlayer player = Player(made);
            MusicDuck menu = made.Track(
                MusicDuck.Create(
                    new(MusicDuckHolders.One)
                    {
                        VolumeScale = 0.5f,
                        LowPassCutoffHz = 1500f,
                        HighPassCutoffHz = 250f,
                        ApplySeconds = 0f,
                    }
                )
            );
            MusicDuck speech = made.Track(MusicDuck.Create(new(MusicDuckHolders.Many) { VolumeScale = 0.25f, LowPassCutoffHz = 900f }));
            GameObject speaker = made.Track(new GameObject("speaker"));
            MusicDuckLease hold = player.Duck(menu);
            Assert.That(player.TryUseExternalMix(), Is.True);
            Assert.That(player.Attenuation, Is.EqualTo(MusicAttenuation.Unattenuated));
            player.Play(Track(made));
            player.CurrentVoiceGain = 0.6f;
            MusicDuckLease dialogue = player.Duck(speech, speaker);
            player.Tick(1f);
            Assert.That(player.TargetAttenuation.volumeScale, Is.EqualTo(0.25f));
            Assert.That(player.TargetAttenuation.lowPassCutoffHz, Is.EqualTo(900f));
            Assert.That(player.TargetAttenuation.highPassCutoffHz, Is.EqualTo(250f));
            AudioSource source = player.GetMonitorSource(0);
            Assert.That(source.volume, Is.EqualTo(0.6f).Within(0.00001f));
            Assert.That(source.GetComponent<AudioLowPassFilter>().enabled, Is.False);
            Assert.That(source.GetComponent<AudioHighPassFilter>().enabled, Is.False);
            made.DestroyNow(speaker);
            player.Tick(0.5f);
            Assert.That(player.IsHeld(dialogue), Is.False);
            Assert.That(player.TargetAttenuation, Is.EqualTo(menu.Attenuation));
            Assert.That(player.Release(hold), Is.True);
            Assert.That(player.TargetAttenuation, Is.EqualTo(MusicAttenuation.Unattenuated));
            Assert.That(player.Attenuation, Is.EqualTo(MusicAttenuation.Unattenuated));
            Assert.That(source.volume, Is.EqualTo(0.6f).Within(0.00001f));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void InterruptingAStopReclaimsTheTrackOrRestartsTheDepartingFade(bool same)
        {
            using MadeObjects made = new();
            MusicPlayer player = Player(made);
            MusicTrack track = Track(made);
            MusicTrack next = same ? track : Track(made, track.Clip);
            Assert.That(player.TryUseExternalMix(), Is.True);
            player.Play(track);
            player.CurrentVoiceGain = 0.8f;
            AudioSource first = player.GetMonitorSource(0);
            player.Stop();
            player.CurrentVoiceGain = 1f;
            player.Tick(0.5f);
            Assert.That(first.volume, Is.EqualTo(0.4f).Within(0.00001f));
            player.Play(next);
            Assert.That(player.CurrentVoiceGain, Is.EqualTo(same ? 0.4f : 0f).Within(0.00001f));
            player.CurrentVoiceGain = 0.75f;
            player.Tick(0.5f);
            Assert.That(first.volume, Is.EqualTo(same ? 0.75f : 0.2f).Within(0.00001f));
            player.Tick(0.5f);
            Assert.That(first.isPlaying, Is.EqualTo(same));
            Assert.That(player.Current, Is.SameAs(next));
            Assert.That(player.IsPlaying, Is.True);
        }

        [Test]
        public void FourOverlappingTracksKeepTheirGainsAndReleaseTheirClipsForReuse()
        {
            using MadeObjects made = new();
            MusicPlayer player = Player(made);
            MusicTrack[] tracks = { Track(made), Track(made), Track(made), Track(made) };
            Assert.That(player.TryUseExternalMix(), Is.True);
            AudioSource spare = null;
            for (int round = 0; round < 2; ++round)
            {
                foreach (MusicTrack track in tracks)
                {
                    player.Play(track);
                    Assert.That(player.CurrentVoiceGain, Is.Zero);
                    player.CurrentVoiceGain = 0.6f;
                }
                Assert.That(player.DeckCount, Is.EqualTo(4));
                if (round == 0)
                {
                    spare = player.GetMonitorSource(3);
                }
                Assert.That(player.GetMonitorSource(3), Is.SameAs(spare));
                player.Tick(0.5f);
                for (int index = 0; index < tracks.Length; ++index)
                {
                    Assert.That(player.TryObserveDeck(index, out MusicTrack sounding, out float fade), Is.True);
                    Assert.That(sounding, Is.SameAs(tracks[index]));
                    Assert.That(fade, Is.EqualTo(index == 3 ? 0.6f : 0.3f).Within(0.00001f));
                }
                player.Play(tracks[0]);
                Assert.That(player.CurrentVoiceGain, Is.EqualTo(0.3f).Within(0.00001f));
                Assert.That(player.DeckCount, Is.EqualTo(4));
                player.Stop();
                player.Tick(1f);
                for (int index = 0; index < player.DeckCount; ++index)
                {
                    Assert.That(player.GetMonitorSource(index).clip == null, Is.True);
                }
            }
        }

        [TestCase(true)]
        [TestCase(false)]
        public void AReplacementFactoryCannotChangeTheOldGain(bool fail)
        {
            using MadeObjects made = new();
            MusicPlayer player = Player(made);
            Assert.That(player.TryUseExternalMix(), Is.True);
            player.Play(Track(made));
            player.CurrentVoiceGain = 0.5f;
            AudioSource old = player.GetMonitorSource(0);
            MusicTrack substitute = Track(made);
            DspChainAsset chain = MusicPlaybackTests.Chain(made, 1f, () =>
            {
                player.CurrentVoiceGain = 1f;
                player.Play(substitute);
                if (fail)
                {
                    throw new InvalidOperationException();
                }
            });
            MusicTrack request = Track(made, chain: chain);
            if (fail)
            {
                Assert.Throws<InvalidOperationException>(() => player.Play(request));
            }
            else
            {
                player.Play(request);
            }
            Assert.That(player.Current, Is.SameAs(substitute));
            Assert.That(player.CurrentVoiceGain, Is.Zero);
            Assert.That(old.volume, Is.EqualTo(0.5f).Within(0.00001f));
            player.Tick(0.5f);
            Assert.That(old.volume, Is.EqualTo(0.25f).Within(0.00001f));
        }

        [Test]
        public void AddingADeckPreservesTheOtherDecksLiveBusAndDelayLine()
        {
            using MadeObjects made = new();
            MusicPlayer player = Player(made);
            Assert.That(player.TryUseExternalMix(), Is.True);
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
            player.BusChain = made.Track(DspChainAsset.Create(new(delay)));
            // Drive the first host with a test signal. It must be disabled before the source starts.
            DspChainAsset setup = MusicPlaybackTests.Chain(made, 1f, () => player.GetMonitorSource(0).GetComponent<AudioFilterHost>().enabled = false);
            player.Play(Track(made, chain: setup));
            player.CurrentVoiceGain = 1f;
            player.Play(Track(made));
            player.CurrentVoiceGain = 1f;
            player.Play(Track(made));
            player.CurrentVoiceGain = 1f;
            AudioFilterHost first = player.GetMonitorSource(0).GetComponent<AudioFilterHost>();
            first.ProcessBuffer(new float[1], 1);
            DspDelay running = (DspDelay)first.LiveBusChain[0];
            running.EchoLevel = 0.75f;
            int rate = 0 < AudioSettings.outputSampleRate ? AudioSettings.outputSampleRate : 48_000;
            int frames = Math.Max(1, (int)Math.Round((double)DspDelay.MinimumDelaySeconds * rate, MidpointRounding.AwayFromZero));
            float[] samples = new float[frames];
            samples[0] = 1f;
            first.ProcessBuffer(samples, 1);

            player.Play(Track(made));
            Assert.That(player.DeckCount, Is.EqualTo(4));
            AudioFilterHost added = player.GetMonitorSource(3).GetComponent<AudioFilterHost>();
            Assert.That(added.BusChain, Is.SameAs(player.BusChain));
            Assert.That(first.LiveBusChain[0], Is.SameAs(running));
            Assert.That(running.EchoLevel, Is.EqualTo(0.75f));
            Array.Clear(samples, 0, samples.Length);
            first.ProcessBuffer(samples, 1);
            Assert.That(samples[0], Is.EqualTo(0.75f).Within(0.00001f));
        }

        [Test]
        public void ATemporaryZeroKeepsItsPlayheadWhenReclaimedDuringAPause()
        {
            using MadeObjects made = new();
            MusicPlayer player = Player(made);
            Assert.That(player.TryUseExternalMix(), Is.True);
            MusicTrack track = Track(made);
            player.Play(track);
            player.Paused = true;
            AudioSource held = player.GetMonitorSource(0);
            held.timeSamples = 8_000;
            player.CurrentVoiceGain = 0f;
            player.Play(Track(made));
            player.CurrentVoiceGain = 0.5f;
            player.Play(track);
            Assert.That(player.CurrentVoiceGain, Is.Zero);
            Assert.That(held.clip, Is.SameAs(track.Clip));
            Assert.That(held.timeSamples, Is.EqualTo(8_000));
            player.CurrentVoiceGain = 1f;
            player.Paused = false;
            Assert.That(held.isPlaying, Is.True);
            Assert.That(held.volume, Is.EqualTo(1f));
        }

        [TestCase(0)]
        [TestCase(1)]
        [TestCase(2)]
        public void ReturningAfterAnInstantFadeStartsSilentAtTheTrackOffset(int route)
        {
            using MadeObjects made = new();
            MusicPlayer player = Player(made);
            player.Library = made.Track(MusicLibrary.Create(new() { FadeOutSeconds = 0f }));
            Assert.That(player.TryUseExternalMix(), Is.True);
            MusicTrack first = Track(made);
            MusicTrack other = Track(made);
            player.Play(first);
            player.Paused = true;
            AudioSource original = player.GetMonitorSource(0);
            original.timeSamples = 8_000;
            player.CurrentVoiceGain = 0.7f;
            if (route == 0)
            {
                player.Stop();
                player.Play(first);
            }
            else if (route == 1)
            {
                player.Play(other);
                player.Play(first);
            }
            else
            {
                MusicOverrideLease lease = player.Override(other);
                lease.Dispose();
            }
            Assert.That(player.Current, Is.SameAs(first));
            Assert.That(original.clip, Is.SameAs(first.Clip));
            Assert.That(original.timeSamples, Is.EqualTo(2_000));
            Assert.That(original.volume, Is.Zero);
            Assert.That(player.CurrentVoiceGain, Is.Zero);
            player.CurrentVoiceGain = 0.5f;
            player.Tick(0.01f);
            Assert.That(original.volume, Is.EqualTo(0.5f));
        }
    }
}
