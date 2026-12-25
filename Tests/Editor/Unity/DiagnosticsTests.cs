namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System;
    using System.Collections.Generic;
    using NUnit.Framework;
    using UnityEditor;
    using UnityEngine;
    using WallstopStudios.DxAudio.Editor;

    public sealed class DiagnosticsTests
    {
        /// <summary>Samples per heap probe. Unity's Mono reports nothing for a few hundred KB, so the loop is long.</summary>
        private const int SampleCount = 20_000;

        /// <summary>
        /// The heap growth of <paramref name="samples"/> samples of an enabled overlay, after a collection. Unity's Mono
        /// reports no per-thread allocated bytes, so this probe reads the live bytes that the kept reports hold.
        /// </summary>
        /// <remarks>
        /// Every sampled report is kept and both ends of the window force a collection, so the probe reads live bytes.
        /// A plain heap reading was order dependent: a full suite run reported 0 to 16 KB for the same work. Unity's
        /// Mono also reports nothing for a few hundred KB of new strings, so the loop runs 20,000 samples.
        /// </remarks>
        private static long HeapGrowth(AudioDiagnosticsOverlay overlay, int samples)
        {
            string[] kept = new string[samples];
            GC.Collect();
            GC.WaitForPendingFinalizers();
            long before = GC.GetTotalMemory(forceFullCollection: true);
            for (int index = 0; index < samples; ++index)
            {
                overlay.Sample();
                kept[index] = overlay.Text;
            }

            long growth = GC.GetTotalMemory(forceFullCollection: true) - before;
            GC.KeepAlive(kept);
            return growth;
        }

        private static AudioDiagnosticsOverlay Overlay(MadeObjects made, SfxPlayer sfx, MusicPlayer music)
        {
            AudioDiagnosticsOverlay overlay = made.Track(new GameObject("diagnostics")).AddComponent<AudioDiagnosticsOverlay>();
            overlay.Sfx = sfx;
            overlay.Music = music;
            return overlay;
        }

        private static SfxPlayer SfxPlayer(MadeObjects made, SfxLibrary library)
        {
            made.Track(library);
            SfxPlayer player = made.Track(new GameObject("sfx")).AddComponent<SfxPlayer>();
            player.Library = library;
            return player;
        }

        private static SfxCue Cue(MadeObjects made, bool loop, SfxPriority priority = SfxPriority.Medium, float minimumIntervalSeconds = 0f)
        {
            return made.Track(
                SfxCue.Create(
                    new SfxCueOptions(new[] { new SfxVariant(Clip(made)) })
                    {
                        Priority = priority,
                        MinimumIntervalSeconds = minimumIntervalSeconds,
                        Loop = loop,
                    }
                )
            );
        }

        private static AudioClip Clip(MadeObjects made)
        {
            return made.Track(AudioClip.Create("test clip", 4_000, 1, 8_000, stream: false));
        }

        [Test]
        public void DroppedCuesAreCountedByReason()
        {
            using MadeObjects made = new();
            SfxCue hit = Cue(made, loop: false, minimumIntervalSeconds: 1_000f);
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(hit) { VoiceCount = 1 }));

            Assert.That(player.Play((SfxCue)null), Is.False);
            Assert.That(player.Play("missing"), Is.False);
            Assert.That(player.Play(hit), Is.True);
            Assert.That(player.Play(hit), Is.False);

            SfxDropCounts counts = player.DropCounts;
            Assert.That(counts[SfxDropReason.NotPlayable], Is.EqualTo(2), "a null cue and a missing key");
            Assert.That(counts[SfxDropReason.Throttled], Is.EqualTo(1));
            Assert.That(counts.Total, Is.EqualTo(3));
        }

        [Test]
        public void VoiceStateCarriesItsPriorityAndLoopLease()
        {
            using MadeObjects made = new();
            SfxCue hum = Cue(made, loop: true, priority: SfxPriority.High);
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(hum) { VoiceCount = 2 }));

            Assert.That(player.TryPlayLooping(hum, out SfxLoopHandle handle), Is.True);
            Assert.That(player.TryGetVoiceState(handle.voice, out SfxVoiceState state, out int lease), Is.True);
            Assert.That(player.StopLoop(handle), Is.True);
            Assert.That(state.isHeld, Is.True);
            Assert.That(state.priority, Is.EqualTo(SfxPriority.High));
            Assert.That(lease, Is.EqualTo(handle.lease), "the lease is the handle's loop lease");

            Assert.That(player.TryGetVoiceState(7, out _, out int outOfRange), Is.False);
            Assert.That(outOfRange, Is.Zero);
        }

        [Test]
        public void MixMonitorCapturesAHeldVoiceAndDropMarkersFromItsSelectedPlayer()
        {
            using MadeObjects made = new();
            SfxCue hum = Cue(made, loop: true);
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(hum) { VoiceCount = 1 }));
            DxAudioMixMonitorWindow monitor = made.Track(ScriptableObject.CreateInstance<DxAudioMixMonitorWindow>());
            monitor.SelectPlayers(player, null);

            Assert.That(player.TryPlayLooping(hum, out SfxLoopHandle handle), Is.True);
            Assert.That(player.Play("missing"), Is.False);
            monitor.SamplePlayer();
            monitor.ToggleCapture();
            Assert.That(player.StopLoop(handle), Is.True);
            monitor.SamplePlayer();

            MixMonitorTimeline<AudioClip, MusicTrack> timeline = monitor.Timeline;
            Assert.That(timeline.Count, Is.EqualTo(2));
            Assert.That(timeline.Voice(1, handle.voice).isHeld, Is.True);
            Assert.That(timeline.Drops(1).notPlayable, Is.EqualTo(1));

            monitor.ToggleCapture();

            Assert.That(timeline.Count, Is.EqualTo(3));
            Assert.That(timeline.StartsSegment(2), Is.True);
            Assert.That(timeline.Voice(2, handle.voice).IsFree, Is.True);

            SfxPlayer other = SfxPlayer(made, SfxLibrary.Create(new(hum) { VoiceCount = 1 }));
            monitor.SelectPlayers(other, null);

            Assert.That(timeline.Count, Is.EqualTo(1));
            Assert.That(timeline.Drops(0).Total, Is.Zero);
            Assert.That(monitor.Capture.Counts.Total, Is.Zero);
        }

        [Test]
        public void ScriptsCanReadFrozenHistoryWithoutWritingToTheClipboard()
        {
            using MadeObjects made = new();
            DxAudioMixMonitorWindow monitor = made.Track(ScriptableObject.CreateInstance<DxAudioMixMonitorWindow>());
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new() { VoiceCount = 1 }));
            Assert.That(monitor.SelectPlayers(player, null), Is.True);
            Assert.That(monitor.SetPlayerAudition(true, -6f, true, false), Is.True);
            Assert.That(monitor.SetPlayerAudition(true, 0f, false, true), Is.False);
            Assert.That(monitor.SetPlayerAudition(true, float.NaN, false, false), Is.False);
            Assert.That(monitor.SfxAudition, Is.EqualTo((-6f, true, false)));
            Assert.That(monitor.MasterMeter.SetAudition(0f, false), Is.False);

            monitor.SetPaused(true);
            monitor.SetPaused(true);
            Assert.That(monitor.SelectPlayers(null, null), Is.False);
            Assert.That(monitor.Sfx, Is.SameAs(player));
            Assert.That(monitor.Capture.Paused, Is.True);
            Assert.That(monitor.Capture.IsSilenced(SfxDropReason.Throttled), Is.True);
            Assert.That(monitor.Capture.SetSilenced(SfxDropReason.Throttled, false), Is.True);
            Assert.That(monitor.Capture.SetSilenced((SfxDropReason)int.MaxValue, true), Is.False);
            Assert.That(monitor.Capture.IsSilenced(SfxDropReason.Throttled), Is.False);
            Assert.That(monitor.Scrub(0), Is.True);
            Assert.That(monitor.TryGetFrame(0, out var sample), Is.True);
            Assert.That(sample.voices, Is.Zero);
            Assert.That(monitor.TryGetVoice(0, 0, out _), Is.False);
            Assert.That(monitor.SelectedVoiceStart, Is.EqualTo(-1));
            Assert.That(monitor.PingSelectedClip(), Is.False);
            Assert.That(monitor.ShowIdleVoices, Is.False);
            monitor.ShowIdleVoices = true;
            Assert.That(monitor.ShowIdleVoices, Is.True);
            Assert.That(monitor.SetHistoryLoop(true), Is.False);

            string clipboard = EditorGUIUtility.systemCopyBuffer;
            string report = monitor.ExportJson();
            Assert.That(EditorGUIUtility.systemCopyBuffer, Is.EqualTo(clipboard));
            Assert.That(report, Is.EqualTo(JsonUtility.ToJson(new MixMonitorCaptureExport(monitor.Timeline, monitor.Capture, monitor.Cursor))));
            monitor.SetPaused(false);
            monitor.SetPaused(false);
            Assert.That(monitor.FrameCount, Is.EqualTo(2));
            Assert.That(monitor.SelectPlayers(null, null), Is.True);
            Assert.That(monitor.FrameCount, Is.Zero);
            Assert.That(monitor.SfxAudition, Is.EqualTo((0f, false, false)));
        }

        [Test]
        public void MixMonitorCapturesBothMusicFadesAndTheAppliedDuckRamp()
        {
            using MadeObjects made = new();
            MusicTrack cave = made.Track(MusicTrack.Create(new MusicTrackOptions(Clip(made)) { Context = "cave" }));
            MusicTrack boss = made.Track(MusicTrack.Create(new MusicTrackOptions(Clip(made)) { Context = "boss" }));
            MusicPlayer music = made.Track(new GameObject("music")).AddComponent<MusicPlayer>();
            music.Library = made.Track(MusicLibrary.Create(new(cave, boss) { FadeInSeconds = 1f, FadeOutSeconds = 1f }));
            music.Paused = true;
            music.Play(cave);
            music.Tick(1f);

            DxAudioMixMonitorWindow monitor = made.Track(ScriptableObject.CreateInstance<DxAudioMixMonitorWindow>());
            monitor.SelectPlayers(null, music);
            MusicDuck duck = made.Track(MusicDuck.Create(new(MusicDuckHolders.One) { VolumeScale = 0.25f, ApplySeconds = 1f }));
            MusicDuckLease lease = music.Duck(duck);
            music.Play(boss);
            music.Tick(0.25f);
            monitor.SamplePlayer();
            monitor.ToggleCapture();
            music.Tick(1f);
            monitor.SamplePlayer();

            MixMonitorTimeline<AudioClip, MusicTrack> timeline = monitor.Timeline;
            Assert.That(timeline.Count, Is.EqualTo(2));
            Assert.That(timeline.Deck(0, 0), Is.EqualTo((cave, 1f)));
            Assert.That(timeline.Deck(0, 1).track == null, Is.True);
            Assert.That(timeline.Deck(1, 0).track, Is.SameAs(cave));
            Assert.That(timeline.Deck(1, 0).fade, Is.EqualTo(1f - MusicEasing.Evaluate(music.Library.FadeOutEase, 0.25f)).Within(0.0001f));
            Assert.That(timeline.Deck(1, 1).track, Is.SameAs(boss));
            Assert.That(monitor.TryGetDeck(0, 1, out _), Is.False);
            Assert.That(monitor.TryGetDeck(1, 1, out var deck), Is.True);
            Assert.That(deck, Is.EqualTo(timeline.Deck(1, 1)));
            Assert.That(monitor.TryGetDeck(0, monitor.DeckCount, out _), Is.False);
            Assert.That(monitor.TryGetFrame(1, out var frame), Is.True);
            Assert.That(frame.duckGain, Is.EqualTo(timeline.DuckGain(1)));
            Assert.That(timeline.Deck(1, 1).fade, Is.EqualTo(MusicEasing.Evaluate(music.Library.FadeInEase, 0.25f)).Within(0.0001f));
            Assert.That(timeline.DuckGain(0), Is.EqualTo(1f));
            Assert.That(timeline.DuckGain(1), Is.InRange(0.251f, 0.999f));
            Assert.That(music.Current, Is.SameAs(boss));

            monitor.ToggleCapture();
            Assert.That(timeline.StartsSegment(2), Is.True);
            Assert.That(timeline.Deck(2, 0).track == null, Is.True);
            Assert.That(timeline.Deck(2, 1), Is.EqualTo((boss, 1f)));
            Assert.That(timeline.DuckGain(2), Is.EqualTo(0.25f));
            Assert.That(music.Release(lease), Is.True);
            music.Stop();
            music.Tick(1f);
        }

        [Test]
        public void MixMonitorKeepsReleasedDuckHoldsInPausedHistory()
        {
            using MadeObjects made = new();
            MusicPlayer music = made.Track(new GameObject("music")).AddComponent<MusicPlayer>();
            MusicDuck dialogue = made.Track(
                MusicDuck.Create(
                    new(MusicDuckHolders.Many)
                    {
                        VolumeScale = 0.25f,
                        ApplySeconds = 0f,
                        ReleaseSeconds = 0f,
                    }
                )
            );
            MusicDuck pause = made.Track(
                MusicDuck.Create(
                    new(MusicDuckHolders.One)
                    {
                        VolumeScale = 0.5f,
                        ApplySeconds = 0f,
                        ReleaseSeconds = 0f,
                    }
                )
            );
            MusicDuckLease menu = music.Duck(pause);

            DxAudioMixMonitorWindow monitor = made.Track(ScriptableObject.CreateInstance<DxAudioMixMonitorWindow>());
            monitor.SelectPlayers(null, music);
            MusicDuckLease first = music.Duck(dialogue, made.Track(new GameObject("first speaker")));
            MusicDuckLease second = music.Duck(dialogue, made.Track(new GameObject("second speaker")));
            monitor.SamplePlayer();
            monitor.ToggleCapture();
            music.Release(first);
            music.Release(second);
            monitor.SamplePlayer();

            MixMonitorTimeline<AudioClip, MusicTrack> timeline = monitor.Timeline;
            Assert.That(timeline.Count, Is.EqualTo(2));
            Assert.That(timeline.DuckHold(1, 0), Is.EqualTo(((IMusicDuckReason)pause, menu.Id)));
            Assert.That(timeline.DuckHold(1, 1), Is.EqualTo(((IMusicDuckReason)dialogue, first.Id)));
            Assert.That(monitor.TryGetDuckHold(1, 1, out var hold), Is.True);
            Assert.That(hold, Is.EqualTo(timeline.DuckHold(1, 1)));
            Assert.That(monitor.TryGetDuckHold(0, monitor.DuckCapacity, out _), Is.False);
            Assert.That(timeline.DuckHold(1, 2), Is.EqualTo(((IMusicDuckReason)dialogue, second.Id)));
            Assert.That(timeline.DuckGain(1), Is.EqualTo(0.25f));

            monitor.ToggleCapture();
            Assert.That(timeline.StartsSegment(2), Is.True);
            Assert.That(timeline.DuckHold(2, 0), Is.EqualTo(((IMusicDuckReason)pause, menu.Id)));
            Assert.That(timeline.DuckHold(2, 1).reason == null, Is.True);
            Assert.That(timeline.DuckHold(2, 2).reason == null, Is.True);
            Assert.That(timeline.DuckGain(2), Is.EqualTo(0.5f));
            Assert.That(music.Release(menu), Is.True);
            monitor.SamplePlayer();
            Assert.That(timeline.DuckHold(3, 0).reason == null, Is.True);
            Assert.That(timeline.DuckGain(3), Is.EqualTo(1f));
        }

        [Test]
        public void MonitorKeepsTheChosenFrameAtTheStartOfEachLap()
        {
            using MadeObjects made = new();
            DxAudioMixMonitorWindow monitor = made.Track(ScriptableObject.CreateInstance<DxAudioMixMonitorWindow>());
            monitor.Timeline.Reset(1);
            monitor.Timeline.Sample(0d, SfxDropCounts.None);
            monitor.Timeline.Sample(0.05d, SfxDropCounts.None);
            monitor.Timeline.Sample(0.1d, SfxDropCounts.None);
            Assert.That(monitor.Scrub(1), Is.False);
            monitor.ToggleCapture();
            Assert.That(monitor.Scrub(1), Is.True);
            monitor.SetHistoryLoop(true, 1000d);
            Assert.That(monitor.Scrub(-1), Is.False);
            Assert.That(monitor.Scrub(3), Is.False);
            Assert.That(monitor.IsHistoryLooping, Is.True);
            foreach (int lap in new[] { 0, 1, 1000 })
            {
                double boundary = 1000d + lap * 0.15d;
                monitor.AdvanceHistoryLoop(boundary - 0.0000001d);
                Assert.That(monitor.Cursor, Is.Zero);
                monitor.AdvanceHistoryLoop(boundary);
                Assert.That(monitor.Cursor, Is.EqualTo(1));
            }
        }

        [Test]
        public void MixMonitorSelectsTheRecordedClipAfterItsVoiceIsReused()
        {
            using MadeObjects made = new();
            SfxCue first = Cue(made, loop: false);
            SfxCue second = Cue(made, loop: false);
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(first, second) { VoiceCount = 1 }));
            AudioSource source = player.GetComponentInChildren<AudioSource>();
            Assert.That(source != null, Is.True);
            DxAudioMixMonitorWindow monitor = made.Track(ScriptableObject.CreateInstance<DxAudioMixMonitorWindow>());
            monitor.SelectPlayers(player, null);

            Assert.That(monitor.SelectClip(0, 0), Is.False);
            Assert.That(monitor.Capture.Paused, Is.False);

            player.Paused = true;
            Assert.That(player.Play(first), Is.True);
            AudioClip firstClip = source.clip;
            float[] samples = new float[firstClip.samples];
            samples[1_000] = -0.75f;
            Assert.That(firstClip.SetData(samples, 0), Is.True);
            source.timeSamples = 1_000;
            monitor.SamplePlayer();
            player.StopAll();
            Assert.That(player.Play(second), Is.True);
            monitor.SamplePlayer();

            Assert.That(monitor.SelectClip(1, 0), Is.True);
            Assert.That(monitor.Capture.Paused, Is.True);
            Assert.That(monitor.SelectedClip(), Is.EqualTo((firstClip, 0.125f)));
            float[] peaks = monitor.Timeline.VoicePeaks(1, 0);
            Assert.That(peaks != null, Is.True);
            Assert.That(MixMonitorWaveforms.Peak(peaks, 0.25f, 0.25f), Is.EqualTo(0.75f));
            Assert.That(MixMonitorWaveforms.Peak(peaks, 0.5f, 0.5f), Is.Zero);
            Assert.That(monitor.Timeline.Clip(2, 0).clip, Is.SameAs(source.clip));
            Assert.That(monitor.TryGetVoice(1, 0, out var take), Is.True);
            Assert.That(take.clip, Is.SameAs(firstClip));
            Assert.That(monitor.SelectedVoiceStart, Is.EqualTo(1));
            Assert.That(take.continues, Is.False);
            Assert.That(take.seconds, Is.EqualTo(0.125f));
            Assert.That(monitor.SelectedWaveform().Length, Is.EqualTo(peaks.Length));
            Assert.That(monitor.TryGetVoice(0, monitor.VoiceCount, out _), Is.False);
            Assert.That(monitor.TryGetVoice(int.MaxValue, 0, out _), Is.False);
            Assert.That(monitor.TryGetFrame(-1, out _), Is.False);
            Assert.That(monitor.FrameCount, Is.EqualTo(3));
            Assert.That(monitor.SelectedVoice, Is.Zero);
            Assert.That(source.clip, Is.Not.SameAs(firstClip));
            Assert.That(monitor.SelectClip(0, 1), Is.False);
            Assert.That(monitor.SelectClip(2, -1), Is.False);
            Assert.That(monitor.SelectClip(-1, 0), Is.False);
            Assert.That(monitor.SelectClip(int.MaxValue, 0), Is.False);
            Assert.That(monitor.Cursor, Is.EqualTo(1));
            Assert.That(monitor.SelectedClip(), Is.EqualTo((firstClip, 0.125f)));

            monitor.ToggleCapture();
            Assert.That(monitor.SelectedClip().clip == null, Is.True);
        }

        [Test]
        public void MixMonitorWaveformReadsStereoPeaksThroughThePartialLastChunk()
        {
            using MadeObjects made = new();
            const int Frames = 4_100;
            AudioClip clip = made.Track(AudioClip.Create("stereo", Frames, 2, 8_000, stream: false));
            float[] samples = new float[Frames * 2];
            samples[1] = -0.9f;
            samples[samples.Length - 2] = 0.6f;
            Assert.That(clip.SetData(samples, 0), Is.True);
            MixMonitorWaveforms waveforms = new();
            bool canRead = true;

            MixMonitorWaveforms.Waveform waveform = waveforms.Observe(clip, ref canRead);

            Assert.That(waveform != null, Is.True);
            float[] peaks = waveform.Peaks;
            Assert.That(peaks[0], Is.EqualTo(0.9f));
            Assert.That(peaks[peaks.Length - 1], Is.EqualTo(0.6f));
            Assert.That(MixMonitorWaveforms.Peak(peaks, 0.99f, 1.01f), Is.EqualTo(0.9f));
            Assert.That(canRead, Is.False);
            Assert.That(waveforms.Observe(clip, ref canRead), Is.SameAs(waveform));
        }

        [Test]
        public void MixMonitorLeavesOversizedClipsAsBars()
        {
            using MadeObjects made = new();
            AudioClip clip = made.Track(AudioClip.Create("large", 1_000_001, 2, 48_000, stream: false));
            MixMonitorWaveforms waveforms = new();
            bool canRead = true;

            Assert.That(waveforms.Observe(clip, ref canRead) == null, Is.True);
            Assert.That(canRead, Is.True);
        }

        [Test]
        public void MixMonitorLeavesLostVoiceRepairToThePlayer()
        {
            using MadeObjects made = new();
            SfxCue hit = Cue(made, loop: false);
            SfxPlayer player = SfxPlayer(made, SfxLibrary.Create(new(hit) { VoiceCount = 1 }));
            AudioSource voice = player.GetComponentInChildren<AudioSource>();
            Assert.That(voice != null, Is.True);
            player.Paused = true;
            Assert.That(player.Play(hit), Is.True);
            voice.clip = null;

            DxAudioMixMonitorWindow monitor = made.Track(ScriptableObject.CreateInstance<DxAudioMixMonitorWindow>());
            monitor.SelectPlayers(player, null);

            Assert.That(monitor.Timeline.Voice(0, 0).isPaused, Is.True);
            Assert.That(player.TryGetVoiceState(0, out SfxVoiceState repaired, out _), Is.True);
            Assert.That(repaired.IsFree, Is.True);
        }

        [Test]
        public void TheOverlayReportsVoicesDucksAndDrops()
        {
            using MadeObjects made = new();
            SfxCue hum = Cue(made, loop: true, priority: SfxPriority.High);
            SfxPlayer sfx = SfxPlayer(made, SfxLibrary.Create(new(hum) { VoiceCount = 2 }));
            Assert.That(sfx.TryPlayLooping(hum, out SfxLoopHandle handle), Is.True);
            Assert.That(sfx.Play("missing"), Is.False);

            MusicPlayer music = made.Track(new GameObject("music")).AddComponent<MusicPlayer>();
            MusicDuck dialogue = made.Track(MusicDuck.Create(new(MusicDuckHolders.Many) { VolumeScale = 0.5f }));
            GameObject speaker = made.Track(new GameObject("Speaker"));
            _ = music.Duck(dialogue, speaker);

            AudioDiagnosticsOverlay overlay = Overlay(made, sfx, music);
            overlay.Enabled = true;
            overlay.Sample();

            string text = overlay.Text;
            Assert.That(sfx.StopLoop(handle), Is.True);
            Assert.That(text, Does.Contain($"loop lease {handle.lease}"));
            Assert.That(text, Does.Contain("High"));
            Assert.That(text, Does.Contain("Dropped: 1 (NotPlayable 1)"));
            Assert.That(text, Does.Contain("Ducks: 1"));
            Assert.That(text, Does.Contain("held by Speaker"));
        }

        [Test]
        public void SamplingRebuildsTheReportOnlyWhileTheOverlayIsEnabled()
        {
            using MadeObjects made = new();
            SfxCue hum = Cue(made, loop: true, priority: SfxPriority.High);
            SfxPlayer sfx = SfxPlayer(made, SfxLibrary.Create(new(hum) { VoiceCount = 2 }));
            Assert.That(sfx.TryPlayLooping(hum, out SfxLoopHandle handle), Is.True);
            MusicPlayer music = made.Track(new GameObject("music")).AddComponent<MusicPlayer>();
            AudioDiagnosticsOverlay overlay = Overlay(made, sfx, music);

            Assert.That(overlay.Enabled, Is.False);
            for (int index = 0; index < 32; ++index)
            {
                overlay.Sample();
                Assert.That(overlay.Text, Is.SameAs(string.Empty), "a switched-off overlay rebuilds no report");
            }

            overlay.Enabled = true;
            for (int index = 0; index < 32; ++index)
            {
                overlay.Sample();
            }

            long enabledGrowth = HeapGrowth(overlay, samples: SampleCount);
            Assert.That(enabledGrowth, Is.GreaterThan(1_048_576L), $"the probe must see the enabled path allocate; {SampleCount} samples grew the heap by {enabledGrowth} bytes");

            Assert.That(sfx.StopLoop(handle), Is.True);
            overlay.Enabled = false;
            Assert.That(overlay.Text, Is.Empty);
        }

        [Test]
        public void TheOverlaySkipsTheLayoutPhaseWhileItIsOff()
        {
            using MadeObjects made = new();
            SfxCue hit = Cue(made, loop: false);
            SfxPlayer sfx = SfxPlayer(made, SfxLibrary.Create(new(hit) { VoiceCount = 1 }));
            AudioDiagnosticsOverlay overlay = Overlay(made, sfx, null);

            Assert.That(overlay.useGUILayout, Is.False, "an overlay that is off must not run a layout pass");
            overlay.Enabled = true;
            Assert.That(overlay.useGUILayout, Is.True, "the open overlay lays out its label and scroll view");
            overlay.Sample();
            Assert.That(overlay.Text, Is.Not.Empty);

            using SerializedObject serialized = new(overlay);
            SerializedProperty enabled = serialized.FindProperty("_enabled");
            Assert.That(enabled != null, "the overlay keeps an _enabled field for the Inspector");
            enabled.boolValue = false;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            Assert.That(overlay.useGUILayout, Is.False, "an Inspector edit to Enabled stops the layout pass too");
            Assert.That(overlay.Text, Is.Empty, "and it clears the report");
        }
    }
}
