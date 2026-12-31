namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System;
    using NUnit.Framework;
    using UnityEditor;
    using UnityEngine;

    public sealed class MusicIntroTests
    {
        private static AudioClip Clip(MadeObjects made, string name, int samples = 32_000, int frequency = 8_000)
        {
            return made.Track(AudioClip.Create(name, samples, 1, frequency, stream: false));
        }

        private static MusicTrack IntroTrack(
            MadeObjects made,
            string context,
            AudioClip introClip,
            AudioClip loopClip,
            bool loop = true,
            float startTimeSeconds = 0f,
            float volumeScale = 1f,
            DspChainAsset chain = null
        )
        {
            return made.Track(
                MusicTrack.Create(
                    new MusicTrackOptions(loopClip)
                    {
                        IntroClip = introClip,
                        Context = context,
                        Loop = loop,
                        StartTimeSeconds = startTimeSeconds,
                        VolumeScale = volumeScale,
                        Chain = chain,
                    }
                )
            );
        }

        private static MusicPlayer Player(MadeObjects made, float fadeIn = 0f, float fadeOut = 0f, params MusicTrack[] tracks)
        {
            MusicPlayer player = made.Track(new GameObject("music-intro")).AddComponent<MusicPlayer>();
            player.Library = made.Track(
                MusicLibrary.Create(
                    new(tracks)
                    {
                        FadeInSeconds = fadeIn,
                        FadeInEase = MusicEase.Linear,
                        FadeOutSeconds = fadeOut,
                        FadeOutEase = MusicEase.Linear,
                    }
                )
            );
            return player;
        }

        private static DspChainAsset GainChain(MadeObjects made, float gain)
        {
            ScaleStage stage = made.Track(ScriptableObject.CreateInstance<ScaleStage>());
            stage.gain = gain;
            return made.Track(DspChainAsset.Create(new(stage)));
        }

        [Test]
        public void SameMusicComparesIntroClipAndSurvivesDestroyedTrackAsset()
        {
            using MadeObjects made = new();
            AudioClip introA = Clip(made, "intro-a", samples: 16_000);
            AudioClip introB = Clip(made, "intro-b", samples: 16_000);
            AudioClip loop = Clip(made, "loop", samples: 32_000);

            MusicTrack withIntroA = IntroTrack(made, "boss-1", introA, loop);
            MusicTrack sameWithOtherContext = IntroTrack(made, "boss-2", introA, loop);
            MusicTrack withIntroB = IntroTrack(made, "boss-3", introB, loop);
            MusicTrack withoutIntro = IntroTrack(made, "boss-4", null, loop);

            Assert.That(MusicTrack.SameMusic(withIntroA, sameWithOtherContext), Is.True);
            Assert.That(MusicTrack.SameMusic(withIntroA, withIntroB), Is.False);
            Assert.That(MusicTrack.SameMusic(withIntroA, withoutIntro), Is.False);

            // Context switch to equivalent intro track keeps playing without restarting.
            MusicPlayer player = Player(made, fadeIn: 0f, fadeOut: 0f, withIntroA, sameWithOtherContext, withoutIntro);
            int changes = 0;
            player.TrackChanged += _ => ++changes;
            player.Play(withIntroA);
            Assert.That(player.TryGetIntroSchedule(0, out double firstIntroDsp, out double firstMainDsp), Is.True);

            player.Play(sameWithOtherContext);
            Assert.That(changes, Is.EqualTo(1), "equivalent intro+loop track does not fire TrackChanged");
            Assert.That(player.TryGetIntroSchedule(0, out double keptIntroDsp, out double keptMainDsp), Is.True);
            Assert.That(keptIntroDsp, Is.EqualTo(firstIntroDsp));
            Assert.That(keptMainDsp, Is.EqualTo(firstMainDsp));

            // Destroying the active track asset and requesting an equivalent track preserves PlaybackIdentity.
            made.DestroyNow(sameWithOtherContext);
            MusicTrack replacement = IntroTrack(made, "boss-copy", introA, loop);
            player.Play(replacement);
            Assert.That(changes, Is.EqualTo(1), "destroyed track identity still matches equivalent intro+loop");

            // Switching to the same loop clip WITHOUT an intro is NOT SameMusic and restarts without intro.
            player.Play(withoutIntro);
            Assert.That(changes, Is.EqualTo(2));
            Assert.That(player.TryGetIntroSchedule(0, out _, out _), Is.False);
            player.Stop(0f);
        }

        [Test]
        public void PlaySchedulesIntroAndLoopWithExactDurationAndCompletesHandOffCleanly()
        {
            using MadeObjects made = new();
            AudioClip intro = Clip(made, "intro", samples: 20_000, frequency: 8_000); // exact 2.5 s
            AudioClip loop = Clip(made, "loop", samples: 32_000, frequency: 8_000);
            MusicTrack track = IntroTrack(made, "level", intro, loop);
            MusicPlayer player = Player(made, fadeIn: 0f, fadeOut: 0f, track);

            int stops = 0;
            player.Stopped += () => ++stops;

            player.Play(track);
            Assert.That(player.IsPlaying, Is.True);
            Assert.That(player.Current, Is.SameAs(track));
            Assert.That(player.TryGetIntroSchedule(0, out double introStartDsp, out double mainStartDsp), Is.True);
            Assert.That(mainStartDsp - introStartDsp, Is.EqualTo(2.5d).Within(1e-9d), "main clip is scheduled at exact intro end");

            AudioSource introSource = player.GetIntroMonitorSource(0);
            AudioSource mainSource = player.GetMainMonitorSource(0);
            Assert.That(introSource != null, Is.True);
            Assert.That(mainSource != null, Is.True);
            Assert.That(introSource.clip == intro, Is.True);
            Assert.That(introSource.loop, Is.False);
            Assert.That(introSource.isPlaying, Is.True);
            Assert.That(mainSource.clip == loop, Is.True);
            Assert.That(mainSource.loop, Is.True);
            Assert.That(mainSource.isPlaying, Is.True);
            Assert.That(player.GetMonitorSource(0), Is.SameAs(introSource), "monitor targets intro while intro is active");

            // While still before hand-off, Tick keeps the intro pending.
            player.Tick(0.1f, introStartDsp + 1d);
            Assert.That(player.TryGetIntroSchedule(0, out _, out _), Is.True);
            Assert.That(player.IsPlaying, Is.True);
            Assert.That(stops, Is.Zero);

            // Once DSP time passes the hand-off window, intro cleans up and loop continues seamlessly.
            player.Tick(0.1f, mainStartDsp + 0.25d);
            Assert.That(player.TryGetIntroSchedule(0, out _, out _), Is.False);
            Assert.That(introSource.isPlaying, Is.False);
            Assert.That(introSource.clip == null, Is.True);
            Assert.That(mainSource.isPlaying, Is.True);
            Assert.That(player.IsPlaying, Is.True);
            Assert.That(player.GetMonitorSource(0), Is.SameAs(mainSource), "monitor switches to loop source after hand-off");
            Assert.That(stops, Is.Zero);

            // Destroying the intro clip AFTER hand-off does not interrupt the playing loop.
            made.DestroyNow(intro);
            player.Tick(0.1f, mainStartDsp + 0.5d);
            Assert.That(player.IsPlaying, Is.True);
            Assert.That(stops, Is.Zero);

            player.Stop(0f);
        }

        [Test]
        public void DestroyingIntroClipMidIntroEndsPlaybackCleanly()
        {
            using MadeObjects made = new();
            AudioClip intro = Clip(made, "intro", samples: 16_000, frequency: 8_000);
            AudioClip loop = Clip(made, "loop", samples: 32_000, frequency: 8_000);
            MusicTrack track = IntroTrack(made, "level", intro, loop);
            MusicPlayer player = Player(made, fadeIn: 0f, fadeOut: 0f, track);

            int stops = 0;
            player.Stopped += () => ++stops;

            player.Play(track);
            Assert.That(player.IsPlaying, Is.True);

            made.DestroyNow(intro);
            player.Tick(0.05f);

            Assert.That(stops, Is.EqualTo(1));
            Assert.That(player.IsPlaying, Is.False);
            Assert.That(player.GetMainMonitorSource(0).isPlaying, Is.False);

            // Destroying IntroClip AFTER main has already started advancing (before Tick clears hasPendingIntro) keeps the loop playing.
            AudioClip intro2 = Clip(made, "intro-2", samples: 16_000, frequency: 8_000);
            MusicTrack track2 = IntroTrack(made, "level-2", intro2, loop);
            player.Play(track2);
            AudioSource intro2Source = player.GetIntroMonitorSource(0);
            AudioSource main2Source = player.GetMainMonitorSource(0);
            intro2Source.Stop();
            main2Source.timeSamples = 4_000;
            made.DestroyNow(intro2);
            player.Tick(0.05f);
            Assert.That(stops, Is.EqualTo(1), "destroying intro after main began advancing must not fire Stopped");
            Assert.That(player.IsPlaying, Is.True);
            Assert.That(main2Source.isPlaying, Is.True);
            Assert.That(player.TryGetIntroSchedule(0, out _, out _), Is.False);
            player.Stop(0f);

            // Destroying the companion intro voice GameObject BEFORE hand-off must retire the voice via HasLostSound instead of clearing hasPendingIntro early.
            AudioClip intro3 = Clip(made, "intro-3", samples: 16_000, frequency: 8_000);
            MusicTrack track3 = IntroTrack(made, "level-3", intro3, loop);
            stops = 0;
            player.Play(track3);
            AudioSource intro3Source = player.GetIntroMonitorSource(0);
            AudioSource main3Source = player.GetMainMonitorSource(0);
            Assert.That(intro3Source != null, Is.True);
            made.DestroyNow(made.Track(intro3Source.gameObject));
            Assert.That(intro3Source == null, Is.True, "companion intro AudioSource must actually be destroyed");
            player.Tick(0.05f);
            Assert.That(stops, Is.EqualTo(1), "destroying intro source before hand-off must retire the voice");
            Assert.That(player.IsPlaying, Is.False);
            Assert.That(main3Source.isPlaying, Is.False);
        }

        [Test]
        public void NonLoopingTrackWithIntroFiresStoppedOnlyAfterMainEndsAndCanReplay()
        {
            using MadeObjects made = new();
            AudioClip intro = Clip(made, "intro", samples: 8_000, frequency: 8_000);
            AudioClip body = Clip(made, "body", samples: 16_000, frequency: 8_000);
            MusicTrack fanfare = IntroTrack(made, "fanfare", intro, body, loop: false);
            MusicPlayer player = Player(made, fadeIn: 0f, fadeOut: 0f, fanfare);

            int stops = 0;
            player.Stopped += () => ++stops;

            player.Play(fanfare);
            Assert.That(player.TryGetIntroSchedule(0, out _, out double mainStartDsp), Is.True);
            AudioSource mainSource = player.GetMainMonitorSource(0);
            Assert.That(mainSource.loop, Is.False);

            // Hand-off from intro to main does not fire Stopped.
            player.Tick(0.1f, mainStartDsp + 0.25d);
            Assert.That(player.TryGetIntroSchedule(0, out _, out _), Is.False);
            Assert.That(stops, Is.Zero);
            Assert.That(player.IsPlaying, Is.True);

            // Main clip ending fires Stopped once.
            mainSource.Stop();
            player.Tick(0.1f, mainStartDsp + 0.5d);
            Assert.That(stops, Is.EqualTo(1));
            Assert.That(player.IsPlaying, Is.False);

            // Replaying the same non-looping track restarts from the intro.
            player.Play(fanfare);
            Assert.That(player.TryGetIntroSchedule(0, out _, out _), Is.True);
            Assert.That(player.IsPlaying, Is.True);
            player.Stop(0f);
        }

        [Test]
        public void StartTimeSecondsSplitsAcrossIntroAndLoopAndCanSkipIntro()
        {
            using MadeObjects made = new();
            AudioClip intro = Clip(made, "intro", samples: 16_000, frequency: 8_000); // 2.0 s
            AudioClip loop = Clip(made, "loop", samples: 32_000, frequency: 8_000); // 4.0 s
            MusicTrack authoredInIntro = IntroTrack(made, "mid-intro", intro, loop, startTimeSeconds: 0.5f);
            MusicPlayer player = Player(made, fadeIn: 0f, fadeOut: 0f, authoredInIntro);

            // Authored 0.5 s offset inside 2.0 s intro leaves 1.5 s before loop hand-off.
            Assert.That(authoredInIntro.StartTimeSeconds, Is.EqualTo(0.5f).Within(0.0001f));
            player.Play(authoredInIntro);
            Assert.That(player.TryGetIntroSchedule(0, out double introStartDsp, out double mainStartDsp), Is.True);
            Assert.That(mainStartDsp - introStartDsp, Is.EqualTo(1.5d).Within(1e-9d));
            Assert.That(player.GetIntroMonitorSource(0).timeSamples, Is.EqualTo(4_000));
            player.Stop(0f);

            // Per-call offset of 3.0 s skips the 2.0 s intro and starts 1.0 s (8,000 samples) into loop.
            player.Play(authoredInIntro, MusicPlayOptions.Default.WithStartTimeSeconds(3f));
            Assert.That(player.TryGetIntroSchedule(0, out _, out _), Is.False);
            Assert.That(player.GetIntroMonitorSource(0).isPlaying, Is.False);
            AudioSource mainSource = player.GetMainMonitorSource(0);
            Assert.That(mainSource.isPlaying, Is.True);
            Assert.That(mainSource.timeSamples, Is.EqualTo(8_000));
            player.Stop(0f);

            // Per-call offset of 0 s overrides authored 0.5 s and starts at intro sample 0.
            player.Play(authoredInIntro, MusicPlayOptions.Default.WithStartTimeSeconds(0f));
            Assert.That(player.TryGetIntroSchedule(0, out introStartDsp, out mainStartDsp), Is.True);
            Assert.That(mainStartDsp - introStartDsp, Is.EqualTo(2d).Within(1e-9d));
            Assert.That(player.GetIntroMonitorSource(0).timeSamples, Is.Zero);
            player.Stop(0f);
        }

        [Test]
        public void CrossfadeAndReclaimKeepIntroAndLoopSynchronizedAcrossHandOff()
        {
            using MadeObjects made = new();
            AudioClip introA = Clip(made, "intro-a", samples: 16_000, frequency: 8_000);
            AudioClip loopA = Clip(made, "loop-a", samples: 32_000, frequency: 8_000);
            AudioClip introB = Clip(made, "intro-b", samples: 16_000, frequency: 8_000);
            AudioClip loopB = Clip(made, "loop-b", samples: 32_000, frequency: 8_000);
            MusicTrack trackA = IntroTrack(made, "a", introA, loopA);
            MusicTrack trackB = IntroTrack(made, "b", introB, loopB);
            MusicPlayer player = Player(made, fadeIn: 1f, fadeOut: 1f, trackA, trackB);

            // Fade-in ramps both intro and loop sources equally.
            player.Play(trackA);
            Assert.That(player.TryGetIntroSchedule(0, out double aIntroDsp, out double aMainDsp), Is.True);
            AudioSource aIntro = player.GetIntroMonitorSource(0);
            AudioSource aMain = player.GetMainMonitorSource(0);
            Assert.That(aIntro.volume, Is.Zero);
            Assert.That(aMain.volume, Is.Zero);

            player.Tick(0.5f, aIntroDsp + 0.5d);
            Assert.That(aIntro.volume, Is.EqualTo(0.5f).Within(0.001f));
            Assert.That(aMain.volume, Is.EqualTo(0.5f).Within(0.001f));
            player.Tick(0.5f, aIntroDsp + 1d);
            Assert.That(aIntro.volume, Is.EqualTo(1f).Within(0.001f));
            Assert.That(aMain.volume, Is.EqualTo(1f).Within(0.001f));

            // Crossfade from A (mid-intro) to B (also with intro).
            player.Play(trackB);
            Assert.That(player.TryGetIntroSchedule(1, out double bIntroDsp, out _), Is.True);
            AudioSource bIntro = player.GetIntroMonitorSource(1);
            AudioSource bMain = player.GetMainMonitorSource(1);

            player.Tick(0.5f, bIntroDsp + 0.5d);
            Assert.That(aIntro.volume, Is.EqualTo(0.5f).Within(0.001f));
            Assert.That(aMain.volume, Is.EqualTo(0.5f).Within(0.001f));
            Assert.That(bIntro.volume, Is.EqualTo(0.5f).Within(0.001f));
            Assert.That(bMain.volume, Is.EqualTo(0.5f).Within(0.001f));

            // Reclaim outgoing A before its fade completes: keeps A's existing intro schedule without restarting.
            player.Play(trackA);
            Assert.That(player.TryGetIntroSchedule(0, out double reclaimedIntroDsp, out double reclaimedMainDsp), Is.True);
            Assert.That(reclaimedIntroDsp, Is.EqualTo(aIntroDsp));
            Assert.That(reclaimedMainDsp, Is.EqualTo(aMainDsp));

            // Crossfade B out across A's hand-off boundary: A finishes its 1 s reclaim fade-in on main while B retires cleanly.
            player.Tick(1f, aMainDsp + 0.25d);
            Assert.That(player.TryGetIntroSchedule(0, out _, out _), Is.False);
            Assert.That(aMain.volume, Is.EqualTo(1f).Within(0.001f));
            Assert.That(aMain.isPlaying, Is.True);
            Assert.That(bIntro.isPlaying, Is.False);
            Assert.That(bMain.isPlaying, Is.False);
            player.Stop(0f);
        }

        [Test]
        public void DuckMuteVolumeAndAuditionGainApplyAcrossIntroAndLoopHandOff()
        {
            using MadeObjects made = new();
            AudioClip intro = Clip(made, "intro", samples: 16_000, frequency: 8_000);
            AudioClip loop = Clip(made, "loop", samples: 32_000, frequency: 8_000);
            MusicTrack track = IntroTrack(made, "level", intro, loop, volumeScale: 0.8f);
            MusicDuck duck = made.Track(
                MusicDuck.Create(
                    new(MusicDuckHolders.One)
                    {
                        VolumeScale = 0.5f,
                        LowPassCutoffHz = 1_200f,
                        HighPassCutoffHz = 300f,
                        ApplySeconds = 0f,
                        ReleaseSeconds = 0f,
                    }
                )
            );
            MusicPlayer player = Player(made, fadeIn: 0f, fadeOut: 0f, track);

            player.Volume = 0.5f;
            player.Play(track);
            Assert.That(player.TryGetIntroSchedule(0, out double introDsp, out double mainDsp), Is.True);
            AudioSource introSource = player.GetIntroMonitorSource(0);
            AudioSource mainSource = player.GetMainMonitorSource(0);

            MusicDuckLease lease = player.Duck(duck);
            player.Tick(0.01f, introDsp + 0.1d);

            // Expected gain = trim (0.8) * fade (1.0) * duck (0.5) * volume (0.5) = 0.2.
            Assert.That(introSource.volume, Is.EqualTo(0.2f).Within(0.0005f));
            Assert.That(mainSource.volume, Is.EqualTo(0.2f).Within(0.0005f));
            Assert.That(introSource.GetComponent<AudioLowPassFilter>().enabled, Is.True);
            Assert.That(introSource.GetComponent<AudioLowPassFilter>().cutoffFrequency, Is.EqualTo(1_200f).Within(0.5f));
            Assert.That(introSource.GetComponent<AudioHighPassFilter>().enabled, Is.True);
            Assert.That(introSource.GetComponent<AudioHighPassFilter>().cutoffFrequency, Is.EqualTo(300f).Within(0.5f));
            Assert.That(mainSource.GetComponent<AudioLowPassFilter>().enabled, Is.True);
            Assert.That(mainSource.GetComponent<AudioLowPassFilter>().cutoffFrequency, Is.EqualTo(1_200f).Within(0.5f));
            Assert.That(mainSource.GetComponent<AudioHighPassFilter>().enabled, Is.True);
            Assert.That(mainSource.GetComponent<AudioHighPassFilter>().cutoffFrequency, Is.EqualTo(300f).Within(0.5f));

            // Audition gain scales both sources.
            player.SetAuditionGain(0.5f);
            Assert.That(introSource.volume, Is.EqualTo(0.1f).Within(0.0005f));
            Assert.That(mainSource.volume, Is.EqualTo(0.1f).Within(0.0005f));
            player.SetAuditionGain(1f);

            // Mute reaches both sources and survives hand-off.
            player.Muted = true;
            Assert.That(introSource.mute, Is.True);
            Assert.That(mainSource.mute, Is.True);

            player.Tick(0.05f, mainDsp + 0.25d);
            Assert.That(player.TryGetIntroSchedule(0, out _, out _), Is.False);
            Assert.That(mainSource.mute, Is.True);
            Assert.That(mainSource.volume, Is.EqualTo(0.2f).Within(0.0005f));
            Assert.That(mainSource.GetComponent<AudioLowPassFilter>().enabled, Is.True);

            // Unmute and release duck after hand-off.
            player.Muted = false;
            Assert.That(player.Release(lease), Is.True);
            player.Tick(0.05f, mainDsp + 0.35d);
            Assert.That(mainSource.mute, Is.False);
            Assert.That(mainSource.volume, Is.EqualTo(0.4f).Within(0.0005f));
            Assert.That(mainSource.GetComponent<AudioLowPassFilter>().enabled, Is.False);
            Assert.That(mainSource.GetComponent<AudioHighPassFilter>().enabled, Is.False);
            player.Stop(0f);
        }

        [Test]
        public void PauseAndResumeDuringIntroReschedulesCleanlyWithoutPrematureLoopStart()
        {
            using MadeObjects made = new();
            AudioClip intro = Clip(made, "intro", samples: 16_000, frequency: 8_000); // 2.0 s
            AudioClip loop = Clip(made, "loop", samples: 32_000, frequency: 8_000);
            MusicTrack track = IntroTrack(made, "level", intro, loop);
            MusicPlayer player = Player(made, fadeIn: 0f, fadeOut: 0f, track);

            int stops = 0;
            player.Stopped += () => ++stops;

            // Starting while already paused holds both sources stopped until unpaused.
            player.Paused = true;
            player.Play(track);
            AudioSource introSource = player.GetIntroMonitorSource(0);
            AudioSource mainSource = player.GetMainMonitorSource(0);
            Assert.That(player.Current, Is.SameAs(track));
            Assert.That(player.IsPlaying, Is.False);
            Assert.That(introSource.isPlaying, Is.False);
            Assert.That(mainSource.isPlaying, Is.False);

            // Unpausing schedules intro -> loop cleanly.
            player.Paused = false;
            Assert.That(player.IsPlaying, Is.True);
            Assert.That(player.TryGetIntroSchedule(0, out double initialIntroDsp, out double initialMainDsp), Is.True);
            Assert.That(initialMainDsp - initialIntroDsp, Is.EqualTo(2d).Within(1e-9d));

            // Simulate advancing 0.5 s (4,000 samples) into intro, then pausing.
            introSource.timeSamples = 4_000;
            player.Paused = true;
            Assert.That(player.IsPlaying, Is.False);
            Assert.That(introSource.isPlaying, Is.False);
            Assert.That(mainSource.isPlaying, Is.False, "main source is stopped while paused so advancing dspTime cannot trigger overlap");
            Assert.That(introSource.timeSamples, Is.EqualTo(4_000));

            // Ticking far past the original mainStartDsp while paused must not complete hand-off or fire Stopped.
            player.Tick(10f, initialMainDsp + 30d);
            Assert.That(stops, Is.Zero);
            Assert.That(player.TryGetIntroSchedule(0, out _, out _), Is.True);
            Assert.That(mainSource.isPlaying, Is.False);

            // Unpausing reschedules from sample 4,000 with exact 1.5 s remaining intro duration.
            player.Paused = false;
            Assert.That(player.IsPlaying, Is.True);
            Assert.That(player.TryGetIntroSchedule(0, out double resumedIntroDsp, out double resumedMainDsp), Is.True);
            Assert.That(introSource.timeSamples, Is.EqualTo(4_000));
            Assert.That(resumedMainDsp - resumedIntroDsp, Is.EqualTo(1.5d).Within(1e-9d));
            Assert.That(introSource.isPlaying, Is.True);
            Assert.That(mainSource.isPlaying, Is.True);

            // Complete hand-off, then pause and resume during loop normally.
            player.Tick(0.1f, resumedMainDsp + 0.25d);
            Assert.That(player.TryGetIntroSchedule(0, out _, out _), Is.False);
            mainSource.timeSamples = 10_000;
            player.Paused = true;
            Assert.That(mainSource.isPlaying, Is.False);
            player.Paused = false;
            Assert.That(mainSource.isPlaying, Is.True);
            Assert.That(mainSource.timeSamples, Is.GreaterThanOrEqualTo(10_000));
            Assert.That(introSource.isPlaying, Is.False, "resuming after hand-off never replays intro");
            Assert.That(stops, Is.Zero);
            player.Stop(0f);
        }

        [Test]
        public void StopAndHardCutCancelBothIntroAndLoopSources()
        {
            using MadeObjects made = new();
            AudioClip intro = Clip(made, "intro", samples: 16_000, frequency: 8_000);
            AudioClip loop = Clip(made, "loop", samples: 32_000, frequency: 8_000);
            MusicTrack track = IntroTrack(made, "level", intro, loop);
            MusicPlayer player = Player(made, fadeIn: 0f, fadeOut: 1f, track);

            int stops = 0;
            player.Stopped += () => ++stops;

            // Hard cut stops both sources immediately.
            player.Play(track);
            AudioSource introSource = player.GetIntroMonitorSource(0);
            AudioSource mainSource = player.GetMainMonitorSource(0);
            player.Stop(0f);
            Assert.That(stops, Is.EqualTo(1));
            Assert.That(introSource.isPlaying, Is.False);
            Assert.That(introSource.clip == null, Is.True);
            Assert.That(mainSource.isPlaying, Is.False);
            Assert.That(player.TryGetIntroSchedule(0, out _, out _), Is.False);

            // Faded stop fades both sources smoothly and retires both on completion.
            player.Play(track);
            Assert.That(player.TryGetIntroSchedule(0, out double introDsp, out _), Is.True);
            player.Stop(0.5f, MusicEase.Linear);
            Assert.That(stops, Is.EqualTo(2));
            player.Tick(0.25f, introDsp + 0.25d);
            Assert.That(introSource.volume, Is.EqualTo(0.5f).Within(0.001f));
            Assert.That(mainSource.volume, Is.EqualTo(0.5f).Within(0.001f));
            player.Tick(0.25f, introDsp + 0.5d);
            Assert.That(introSource.isPlaying, Is.False);
            Assert.That(mainSource.isPlaying, Is.False);
            Assert.That(player.TryGetIntroSchedule(0, out _, out _), Is.False);
        }

        [Test]
        public void PitchAndSetPitchReschedulePendingIntroToMatchPlaybackRate()
        {
            using MadeObjects made = new();
            AudioClip intro = Clip(made, "intro", samples: 16_000, frequency: 8_000); // 2.0 s at pitch 1
            AudioClip loop = Clip(made, "loop", samples: 32_000, frequency: 8_000);
            MusicTrack track = IntroTrack(made, "level", intro, loop);
            MusicPlayer player = Player(made, fadeIn: 0f, fadeOut: 0f, track);

            // Initial pitch = 2.0 halves the scheduled intro duration (2.0 s -> 1.0 s).
            player.Pitch = 2f;
            player.Play(track);
            AudioSource introSource = player.GetIntroMonitorSource(0);
            AudioSource mainSource = player.GetMainMonitorSource(0);
            Assert.That(introSource.pitch, Is.EqualTo(2f));
            Assert.That(mainSource.pitch, Is.EqualTo(2f));
            Assert.That(player.TryGetIntroSchedule(0, out double introDsp, out double mainDsp), Is.True);
            Assert.That(mainDsp - introDsp, Is.EqualTo(1d).Within(1e-9d));

            // Changing pitch to 0.5 during the lead-in window extends remaining intro duration to 4.0 s.
            player.Pitch = 0.5f;
            Assert.That(introSource.pitch, Is.EqualTo(0.5f));
            Assert.That(mainSource.pitch, Is.EqualTo(0.5f));
            Assert.That(player.TryGetIntroSchedule(0, out double updatedIntroDsp, out double updatedMainDsp), Is.True);
            Assert.That(updatedMainDsp - updatedIntroDsp, Is.EqualTo(4d).Within(0.05d));

            // Ramping pitch via SetPitch updates both sources and adjusts hand-off schedule.
            player.SetPitch(2f, 1f, MusicEase.Linear);
            introSource.timeSamples = 8_000; // 1.0 s of samples left at unity pitch
            double tickDsp = updatedIntroDsp + 0.5d;
            player.Tick(0.5f, tickDsp);
            Assert.That(introSource.pitch, Is.EqualTo(1.25f).Within(0.001f));
            Assert.That(mainSource.pitch, Is.EqualTo(1.25f).Within(0.001f));
            Assert.That(player.TryGetIntroSchedule(0, out _, out double rampedMainDsp), Is.True);
            Assert.That(rampedMainDsp, Is.EqualTo(tickDsp + (1d / 1.25d)).Within(1e-6d));
            player.Stop(0f);
        }

        [Test]
        public void DspChainAndBusChainApplyToBothIntroAndLoopFilterHosts()
        {
            using MadeObjects made = new();
            AudioClip intro = Clip(made, "intro", samples: 16_000, frequency: 8_000);
            AudioClip loop = Clip(made, "loop", samples: 32_000, frequency: 8_000);
            DspChainAsset trackChain = GainChain(made, 0.5f);
            DspChainAsset busChain = GainChain(made, 0.25f);
            MusicTrack track = IntroTrack(made, "boss", intro, loop, chain: trackChain);
            MusicPlayer player = Player(made, fadeIn: 0f, fadeOut: 0f, track);
            player.BusChain = busChain;

            player.Play(track);
            AudioFilterHost introHost = player.GetIntroMonitorSource(0).GetComponent<AudioFilterHost>();
            AudioFilterHost mainHost = player.GetMainMonitorSource(0).GetComponent<AudioFilterHost>();
            Assert.That(introHost != null, Is.True);
            Assert.That(mainHost != null, Is.True);

            float[] introBlock = { 1f, -1f };
            float[] mainBlock = { 1f, -1f };
            introHost.ProcessBuffer(introBlock, 1);
            mainHost.ProcessBuffer(mainBlock, 1);
            Assert.That(introBlock, Is.EqualTo(new[] { 0.125f, -0.125f }));
            Assert.That(mainBlock, Is.EqualTo(new[] { 0.125f, -0.125f }));
            player.Stop(0f);
        }

        [Test]
        public void AudioConfigurationResetMidIntroRecoversAndReschedulesLoop()
        {
            using MadeObjects made = new();
            AudioClip intro = Clip(made, "intro", samples: 16_000, frequency: 8_000); // 2.0 s
            AudioClip loop = Clip(made, "loop", samples: 32_000, frequency: 8_000);
            MusicTrack track = IntroTrack(made, "level", intro, loop);
            MusicPlayer player = Player(made, fadeIn: 0f, fadeOut: 0f, track);

            int stops = 0;
            player.Stopped += () => ++stops;

            player.Play(track);
            AudioSource introSource = player.GetIntroMonitorSource(0);
            AudioSource mainSource = player.GetMainMonitorSource(0);
            introSource.timeSamples = 6_000; // 0.75 s elapsed -> 1.25 s remaining
            player.Tick(0.05f);

            // Simulate Unity stopping both sources during an audio device reset.
            introSource.Stop();
            mainSource.Stop();
            introSource.timeSamples = 0;
            mainSource.timeSamples = 0;

            player.OnAudioConfigurationChanged(deviceChanged: true);
            Assert.That(stops, Is.Zero);
            Assert.That(player.IsPlaying, Is.True);
            Assert.That(introSource.isPlaying, Is.True);
            Assert.That(mainSource.isPlaying, Is.True);
            Assert.That(introSource.timeSamples, Is.EqualTo(6_000));
            Assert.That(player.TryGetIntroSchedule(0, out double recoveredIntroDsp, out double recoveredMainDsp), Is.True);
            Assert.That(recoveredMainDsp - recoveredIntroDsp, Is.EqualTo(1.25d).Within(1e-9d));
            player.Stop(0f);
        }

        [Test]
        public void ExternalMixAppliesGainAcrossIntroAndLoopAndClearsBothClipsOnRetire()
        {
            using MadeObjects made = new();
            AudioClip intro = Clip(made, "intro", samples: 16_000, frequency: 8_000);
            AudioClip loop = Clip(made, "loop", samples: 32_000, frequency: 8_000);
            MusicTrack track = IntroTrack(made, "ext", intro, loop, volumeScale: 0.5f);
            MusicPlayer player = Player(made, fadeIn: 0f, fadeOut: 1f, track);

            Assert.That(player.TryUseExternalMix(), Is.True);
            player.Play(track);
            AudioSource introSource = player.GetIntroMonitorSource(0);
            AudioSource mainSource = player.GetMainMonitorSource(0);
            Assert.That(introSource.volume, Is.Zero);
            Assert.That(mainSource.volume, Is.Zero);

            player.CurrentVoiceGain = 0.6f;
            Assert.That(introSource.volume, Is.EqualTo(0.3f).Within(0.0005f));
            Assert.That(mainSource.volume, Is.EqualTo(0.3f).Within(0.0005f));

            player.Stop(0f);
            Assert.That(introSource.clip == null, Is.True);
            Assert.That(mainSource.clip == null, Is.True);
        }

        [Test]
        public void TracksWithoutIntroClipCreateNoExtraVoicesOrFilterHosts()
        {
            using MadeObjects made = new();
            AudioClip loop = Clip(made, "plain-loop", samples: 32_000, frequency: 8_000);
            MusicTrack plain = IntroTrack(made, "plain", null, loop);
            MusicPlayer player = Player(made, fadeIn: 0f, fadeOut: 0f, plain);

            player.Play(plain);
            Assert.That(player.GetComponentsInChildren<AudioFilterHost>().Length, Is.EqualTo(MusicPlayer.VoiceCount));
            Assert.That(player.GetComponentsInChildren<AudioSource>().Length, Is.EqualTo(MusicPlayer.VoiceCount));
            Assert.That(player.GetIntroMonitorSource(0) == null, Is.True);
            player.Stop(0f);
        }

        [Test]
        public void PitchChangeAtOrAfterHandOffDoesNotPushLoopIntoTheFuture()
        {
            using MadeObjects made = new();
            AudioClip intro = Clip(made, "intro", samples: 16_000, frequency: 8_000); // 2.0 s
            AudioClip loop = Clip(made, "loop", samples: 32_000, frequency: 8_000);
            MusicTrack track = IntroTrack(made, "level", intro, loop);
            MusicPlayer player = Player(made, fadeIn: 0f, fadeOut: 0f, track);

            player.Play(track);
            Assert.That(player.TryGetIntroSchedule(0, out double introDsp, out double mainDsp), Is.True);
            AudioSource introSource = player.GetIntroMonitorSource(0);
            AudioSource mainSource = player.GetMainMonitorSource(0);

            // Simulate FMOD finishing the intro slightly before mainDsp while a pitch ramp is active.
            introSource.Stop();
            player.SetPitch(1.5f, 1f, MusicEase.Linear);
            player.Tick(0.1f, mainDsp - 0.005d);
            Assert.That(player.TryGetIntroSchedule(0, out _, out double afterEarlyTickMainDsp), Is.True);
            Assert.That(afterEarlyTickMainDsp, Is.EqualTo(mainDsp), "ended intro must not reschedule loop forward by full intro duration");

            // Passing mainDsp completes the hand-off cleanly while pitch still applies to mainSource.
            player.Tick(0.1f, mainDsp + 0.01d);
            Assert.That(player.TryGetIntroSchedule(0, out _, out _), Is.False);
            Assert.That(mainSource.isPlaying, Is.True);
            Assert.That(mainSource.pitch, Is.GreaterThan(1f));
            Assert.That(introDsp, Is.LessThan(mainDsp));
            player.Stop(0f);
        }

        [Test]
        public void AudioConfigurationResetAfterIntroFinishesRecoversLoopWithoutReplayingIntro()
        {
            using MadeObjects made = new();
            AudioClip intro = Clip(made, "intro", samples: 16_000, frequency: 8_000);
            AudioClip loop = Clip(made, "loop", samples: 32_000, frequency: 8_000);
            MusicTrack track = IntroTrack(made, "level", intro, loop);
            MusicPlayer player = Player(made, fadeIn: 0f, fadeOut: 0f, track);

            player.Play(track);
            AudioSource introSource = player.GetIntroMonitorSource(0);
            AudioSource mainSource = player.GetMainMonitorSource(0);

            // Simulate intro having finished and loop having started before Tick could clear hasPendingIntro.
            introSource.Stop();
            mainSource.timeSamples = 4_000;
            player.OnAudioConfigurationChanged(deviceChanged: true);

            Assert.That(player.TryGetIntroSchedule(0, out _, out _), Is.False, "completed intro is cleared instead of replayed on reset");
            Assert.That(introSource.isPlaying, Is.False);
            Assert.That(mainSource.isPlaying, Is.True);
            player.Stop(0f);

            // Simulate a real device reset stopping BOTH sources after main had already started advancing.
            player.Play(track);
            introSource = player.GetIntroMonitorSource(0);
            mainSource = player.GetMainMonitorSource(0);
            introSource.Stop();
            mainSource.Stop();
            mainSource.timeSamples = 6_000;
            player.OnAudioConfigurationChanged(deviceChanged: true);

            Assert.That(player.TryGetIntroSchedule(0, out _, out _), Is.False, "stopped post-hand-off reset recovers loop instead of replaying intro");
            Assert.That(introSource.isPlaying, Is.False);
            Assert.That(mainSource.isPlaying, Is.True);
            player.Stop(0f);
        }

        [Test]
        public void PitchChangeWhileExternallyPausedReschedulesOnceIntroResumes()
        {
            using MadeObjects made = new();
            AudioClip intro = Clip(made, "intro", samples: 16_000, frequency: 8_000); // 2.0 s
            AudioClip loop = Clip(made, "loop", samples: 32_000, frequency: 8_000);
            MusicTrack track = IntroTrack(made, "level", intro, loop);
            MusicPlayer player = Player(made, fadeIn: 0f, fadeOut: 0f, track);

            player.Play(track);
            Assert.That(player.TryGetIntroSchedule(0, out double introDsp, out double initialMainDsp), Is.True);
            AudioSource introSource = player.GetIntroMonitorSource(0);

            // Externally pause mid-intro (4,000 samples = 0.5 s elapsed -> 1.5 s remaining at pitch 1).
            introSource.timeSamples = 4_000;
            introSource.Pause();

            // Changing pitch while paused must NOT stamp scheduledPitch prematurely.
            player.Pitch = 2f;
            Assert.That(player.TryGetIntroSchedule(0, out _, out double pausedMainDsp), Is.True);
            Assert.That(pausedMainDsp, Is.EqualTo(initialMainDsp));

            // Once intro unpauses, Tick reschedules mainStartDspTime to match the 2x pitch (1.5 s / 2 = 0.75 s remaining).
            introSource.UnPause();
            double resumeDsp = introDsp + 0.6d;
            player.Tick(0.05f, resumeDsp);
            Assert.That(player.TryGetIntroSchedule(0, out _, out double rescheduledMainDsp), Is.True);
            Assert.That(rescheduledMainDsp, Is.EqualTo(resumeDsp + 0.75d).Within(1e-6d));
            player.Stop(0f);
        }

        [Test]
        public void ExternalPauseAndListenerPauseDoNotKillIntroAcrossDspTime()
        {
            using MadeObjects made = new();
            AudioClip intro = Clip(made, "intro", samples: 16_000, frequency: 8_000); // 2.0 s
            AudioClip loop = Clip(made, "loop", samples: 32_000, frequency: 8_000);
            MusicTrack track = IntroTrack(made, "level", intro, loop);
            MusicPlayer player = Player(made, fadeIn: 0f, fadeOut: 0f, track);
            int stops = 0;
            player.Stopped += () => ++stops;

            // External AudioSource.Pause() mid-intro must survive ticks past mainStartDspTime + margin.
            player.Play(track);
            Assert.That(player.TryGetIntroSchedule(0, out _, out double mainDsp), Is.True);
            AudioSource introSource = player.GetIntroMonitorSource(0);
            introSource.timeSamples = 4_000;
            introSource.Pause();

            player.Tick(0.1f, mainDsp + 5d);
            Assert.That(stops, Is.Zero);
            Assert.That(player.TryGetIntroSchedule(0, out _, out _), Is.True, "externally paused intro must not be cleared by wall dspTime");
            Assert.That(introSource.clip == intro, Is.True);
            Assert.That(introSource.timeSamples, Is.EqualTo(4_000));
            player.Stop(0f);
            stops = 0;

            // AudioListener.pause with _playsWhilePaused == false suspends intro and reschedules cleanly on resume.
            bool originalListenerPause = AudioListener.pause;
            try
            {
                using SerializedObject serialized = new(player);
                serialized.FindProperty("_playsWhilePaused").boolValue = false;
                serialized.ApplyModifiedPropertiesWithoutUndo();

                AudioListener.pause = false;
                player.Play(track);
                Assert.That(player.TryGetIntroSchedule(0, out _, out double initialMainDsp), Is.True);
                introSource = player.GetIntroMonitorSource(0);
                AudioSource mainSource = player.GetMainMonitorSource(0);
                introSource.timeSamples = 6_000; // 1.25 s remaining

                AudioListener.pause = true;
                player.Tick(0.1f, initialMainDsp + 10d);
                Assert.That(stops, Is.Zero);
                Assert.That(player.TryGetIntroSchedule(0, out _, out _), Is.True);
                Assert.That(introSource.isPlaying, Is.False);
                Assert.That(mainSource.isPlaying, Is.False);

                AudioListener.pause = false;
                player.Tick(0.1f, initialMainDsp + 11d);
                Assert.That(player.TryGetIntroSchedule(0, out double resumedIntroDsp, out double resumedMainDsp), Is.True);
                Assert.That(resumedMainDsp - resumedIntroDsp, Is.EqualTo(1.25d).Within(1e-9d));
                Assert.That(introSource.timeSamples, Is.EqualTo(6_000));
                Assert.That(introSource.isPlaying, Is.True);
                Assert.That(mainSource.isPlaying, Is.True);
                player.Stop(0f);
            }
            finally
            {
                AudioListener.pause = originalListenerPause;
            }
        }

        [Test]
        public void DestroyingIntroClipWhilePausedEndsPlaybackOnUnpauseInsteadOfSkippingToLoop()
        {
            using MadeObjects made = new();
            AudioClip intro = Clip(made, "intro", samples: 16_000, frequency: 8_000);
            AudioClip loop = Clip(made, "loop", samples: 32_000, frequency: 8_000);
            MusicTrack track = IntroTrack(made, "level", intro, loop);
            MusicPlayer player = Player(made, fadeIn: 0f, fadeOut: 0f, track);

            int stops = 0;
            player.Stopped += () => ++stops;

            player.Play(track);
            player.Paused = true;
            made.DestroyNow(intro);
            player.Paused = false;

            Assert.That(stops, Is.EqualTo(1), "destroyed intro clip while paused must fire Stopped on unpause");
            Assert.That(player.IsPlaying, Is.False);
            Assert.That(player.GetMainMonitorSource(0).isPlaying, Is.False);
        }

        [Test]
        public void StackedOverridesAndExternalMixScaleWithIntroTracksAndBusChain()
        {
            using MadeObjects made = new();
            MusicTrack town = IntroTrack(made, "town", Clip(made, "town-intro", 16_000), Clip(made, "town-loop", 32_000));
            MusicTrack boss = IntroTrack(made, "boss", Clip(made, "boss-intro", 16_000), Clip(made, "boss-loop", 32_000));
            MusicTrack victory = IntroTrack(made, "victory", Clip(made, "victory-intro", 16_000), Clip(made, "victory-loop", 32_000));
            MusicPlayer player = Player(made, fadeIn: 0f, fadeOut: 0f, town, boss, victory);

            player.Play(town);
            MusicOverrideLease bossLease = player.Override(boss);
            MusicOverrideLease victoryLease = player.Override(victory);
            Assert.That(player.Current, Is.SameAs(victory));
            Assert.That(player.IsPlaying, Is.True);

            Assert.That(player.ReleaseOverride(victoryLease), Is.True);
            Assert.That(player.Current, Is.SameAs(boss));
            Assert.That(player.IsPlaying, Is.True);

            Assert.That(player.ReleaseOverride(bossLease), Is.True);
            Assert.That(player.Current, Is.SameAs(town));
            Assert.That(player.IsPlaying, Is.True);
            player.Stop(0f);

            // External mix scaling past VoiceCount (4 simultaneous intro tracks) applies BusChain to every intro host.
            MusicPlayer external = made.Track(new GameObject("ext-intro-4")).AddComponent<MusicPlayer>();
            MusicTrack[] four = new MusicTrack[4];
            for (int index = 0; index < 4; ++index)
            {
                four[index] = IntroTrack(made, $"t{index}", Clip(made, $"i{index}", 16_000), Clip(made, $"l{index}", 32_000));
            }
            external.Library = made.Track(MusicLibrary.Create(new(four) { FadeInSeconds = 0f, FadeOutSeconds = 1f }));
            Assert.That(external.TryUseExternalMix(), Is.True);
            DspChainAsset bus = GainChain(made, 0.5f);
            external.BusChain = bus;

            for (int index = 0; index < 4; ++index)
            {
                external.Play(four[index]);
                external.CurrentVoiceGain = 0.8f;
            }

            Assert.That(external.DeckCount, Is.EqualTo(4));
            for (int index = 0; index < 4; ++index)
            {
                AudioFilterHost introHost = external.GetIntroMonitorSource(index).GetComponent<AudioFilterHost>();
                float[] block = { 1f, -1f };
                introHost.ProcessBuffer(block, 1);
                Assert.That(block, Is.EqualTo(new[] { 0.5f, -0.5f }), $"deck {index} intro host carries BusChain");
            }
            external.Stop(0f);
        }

        private sealed class ScaleStage : DspEffectAsset
        {
            internal float gain;

            public override string Describe()
            {
                return "Scale each sample";
            }

            public override DspEffect CreateEffect()
            {
                return new ScaleEffect(gain);
            }
        }

        private sealed class ScaleEffect : DspEffect
        {
            public override string DisplayName => "Scale";
            private readonly float _gain;

            public ScaleEffect(float gain)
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
