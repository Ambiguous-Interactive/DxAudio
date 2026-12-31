namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System;
    using System.Collections;
    using System.Reflection;
    using NUnit.Framework;
    using Unity.Collections;
    using UnityEditor;
    using UnityEngine;
    using UnityEngine.TestTools;
    using WallstopStudios.DxAudio.Editor;

    public sealed class MixMonitorNativeAudioTests
    {
        private const int LowBin = 8;
        private const int HighBin = 128;
        private const int OutputPeak = 2;

        private static IEnumerator CheckDuckResponse(MadeObjects made)
        {
            made.Track(new GameObject("Meter listener")).AddComponent<AudioListener>();
            MusicPlayer music = made.Track(new GameObject("Meter music")).AddComponent<MusicPlayer>();
            MusicTrack track = made.Track(MusicTrack.Create(new MusicTrackOptions(CreateStereoTone(made))));
            MusicDuck gain = made.Track(
                MusicDuck.Create(
                    new(MusicDuckHolders.Many)
                    {
                        VolumeScale = 0.5f,
                        ApplySeconds = 0f,
                        ReleaseSeconds = 0f,
                    }
                )
            );
            MusicDuck filter = made.Track(
                MusicDuck.Create(
                    new(MusicDuckHolders.Many)
                    {
                        VolumeScale = 1f,
                        LowPassCutoffHz = 1000f,
                        ApplySeconds = 0f,
                        ReleaseSeconds = 0f,
                    }
                )
            );
            DxAudioMixMonitorWindow window = made.Track(ScriptableObject.CreateInstance<DxAudioMixMonitorWindow>());
            window.SelectPlayers(null, music);
            window.ToggleCapture();
            int frozenTimelineCount = window.Timeline.Count;

            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            Type windowType = typeof(DxAudioMixMonitorWindow);
            MethodInfo poll = windowType.GetMethod("SamplePlayerMeters", flags);
            MixMonitorPlayerMeter meter = (MixMonitorPlayerMeter)windowType.GetField("_musicMeter", flags).GetValue(window);
            float[] peaks = new float[3];
            AudioLayout layout = new();
            layout.Refresh();
            music.Play(track);

            try
            {
                yield return RenderAndSample(window, poll, meter, peaks, layout.Channels);
                float dryLow = peaks[0];
                float dryHigh = peaks[1];
                Assert.That(dryLow, Is.GreaterThan(0.05f), "Expected the monitor to sample the left tone.");
                Assert.That(dryHigh, Is.GreaterThan(0.025f), "Expected the monitor to sample the right tone.");
                Assert.That(meter.Left.Level, Is.GreaterThan(meter.Right.Level * 1.5f), "Expected distinct left and right peaks.");

                MusicDuckLease lease = music.Duck(gain);
                yield return RenderAndSample(window, poll, meter, peaks, layout.Channels);
                float gainLow = peaks[0] / dryLow;
                float gainHigh = peaks[1] / dryHigh;
                music.Release(lease);

                lease = music.Duck(filter);
                yield return RenderAndSample(window, poll, meter, peaks, layout.Channels);
                float filteredLow = peaks[0] / dryLow;
                float filteredHigh = peaks[1] / dryHigh;
                bool gainMatches = Math.Abs(gainLow - 0.5f) <= 0.1f && Math.Abs(gainHigh - 0.5f) <= 0.1f;
                bool filterMatches = 0.6f < filteredLow && filteredHigh < 0.2f;
                Assert.That(gainMatches && filterMatches, Is.True, $"Dry-relative ratios. Gain {gainLow}, {gainHigh}. Low-pass {filteredLow}, {filteredHigh}.");
                Assert.That(window.Timeline.Count, Is.EqualTo(frozenTimelineCount));
                music.Release(lease);
            }
            finally
            {
                music.Stop();
            }
        }

        private static IEnumerator CheckSfxPan(MadeObjects made)
        {
            SfxPlayer sfx = made.Track(new GameObject("Meter SFX")).AddComponent<SfxPlayer>();
            const int sampleCount = MixMonitorPlayerMeter.SampleCount;
            AudioClip clip = made.Track(AudioClip.Create("Mono meter tone", sampleCount, 1, AudioSettings.outputSampleRate, stream: false));
            float[] pcm = new float[sampleCount];
            for (int index = 0; index < sampleCount; ++index)
            {
                pcm[index] = 0.5f * (float)Math.Sin(2d * Math.PI * LowBin * index / sampleCount);
            }
            Assert.That(clip.SetData(pcm, 0), Is.True);

            SfxCue cue = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(clip) }) { Loop = true }));
            sfx.Library = made.Track(SfxLibrary.Create(new(cue) { VoiceCount = 1, LoopingVoiceLimit = 1 }));
            DxAudioMixMonitorWindow window = made.Track(ScriptableObject.CreateInstance<DxAudioMixMonitorWindow>());
            window.SelectPlayers(sfx, null);
            AudioLayout layout = new();
            layout.Refresh();
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            Type windowType = typeof(DxAudioMixMonitorWindow);
            MethodInfo poll = windowType.GetMethod("SamplePlayerMeters", flags);
            MixMonitorPlayerMeter meter = (MixMonitorPlayerMeter)windowType.GetField("_sfxMeter", flags).GetValue(window);
            Assert.That(sfx.TryPlayLooping(cue, out SfxVoiceHandle loop), Is.True);
            AudioSource source = sfx.GetMonitorSource(0);
            float[] peaks = new float[3];

            try
            {
                source.panStereo = -1f;
                yield return RenderAndSample(window, poll, meter, peaks, layout.Channels);
                Assert.That(meter.Left.Level, Is.GreaterThan(0.1f), "Hard-left mono signal.");
                Assert.That(meter.Right.Level, Is.Zero, "Hard-left mono must not register on the right.");
                float full = peaks[OutputPeak];
                Assert.That(sfx.TrySetVolume(loop, 0.5f), Is.True);
                yield return RenderAndSample(window, poll, meter, peaks, layout.Channels);
                float ratio = peaks[OutputPeak] / full;
                Assert.That(ratio, Is.EqualTo(0.5f).Within(0.05f));
                TestContext.Out.WriteLine($"Held loop output peak ratio {ratio:F6} at half gain.");
                source.panStereo = 1f;
                yield return RenderAndSample(window, poll, meter, peaks, layout.Channels);
                Assert.That(meter.Left.Level, Is.Zero, "Hard-right mono must not register on the left.");
                Assert.That(meter.Right.Level, Is.GreaterThan(0.1f), "Hard-right mono signal.");
            }
            finally
            {
                sfx.Stop(loop);
            }

            yield return CheckDrivenLoop(made, sfx, layout.Channels);
        }

        private static IEnumerator CheckDrivenLoop(MadeObjects made, SfxPlayer sfx, int channels)
        {
            float peak = 0f;
            IEnumerator Render(int frames)
            {
                peak = 0f;
                int samples = 0;
                for (int frame = 0; frame < frames; ++frame)
                {
                    yield return null;
                    float level = RenderPeak(channels, out int count);
                    if (frames * 2 / 3 <= frame)
                    {
                        samples += count;
                        peak = Math.Max(peak, level);
                    }
                }

                Assert.That(samples, Is.Positive);
            }

            // A second of silence followed by a second of tone. A missed seek or missed early restart will land in silence.
            int rate = AudioSettings.outputSampleRate;
            int length = rate * 2;
            float[] pcm = new float[length];
            for (int index = rate; index < length; ++index)
            {
                pcm[index] = 0.5f * (float)Math.Sin(2d * Math.PI * 440d * (index - rate) / rate);
            }
            AudioClip clip = made.Track(AudioClip.Create("Cycle", length, 1, rate, stream: false));
            Assert.That(clip.SetData(pcm, 0), Is.True);
            SfxCue cue = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(new(clip) { StartTimeSeconds = 1f }) }) { Loop = true }));
            Assert.That(sfx.TryPlayDrivenLoop(cue, out SfxVoiceHandle loop), Is.True);
            try
            {
                // At 30 frames per second each pass sounds for 30 frames. Restart before the first pass ends.
                yield return Render(23);
                Assert.That(peak, Is.GreaterThan(0.1f));
                float initial = peak;
                Assert.That(sfx.RestartLoop(loop), Is.True);
                yield return Render(23);
                Assert.That(peak, Is.GreaterThan(0.1f));
                float early = peak;
                yield return Render(45);
                Assert.That(peak, Is.LessThan(0.001f));
                float gap = peak;
                Assert.That(sfx.TryGetVoiceState(loop.voice, out SfxVoiceState state, out int lease), Is.True);
                Assert.That(state.isPlaying, Is.False);
                Assert.That(state.isHeld, Is.True);
                Assert.That(lease, Is.EqualTo(loop.lease));
                Assert.That(sfx.Play(made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(clip) })))), Is.False);
                Assert.That(sfx.RestartLoop(loop), Is.True);
                yield return Render(23);
                Assert.That(peak, Is.GreaterThan(0.1f));
                TestContext.Out.WriteLine($"Held loop output peaks {initial:F6} at start, {early:F6} early, {gap:F6} in the gap and {peak:F6} late.");
            }
            finally
            {
                _ = sfx.Stop(loop);
            }
        }

        private static IEnumerator CheckStudioPeak(MadeObjects made)
        {
            int rate = AudioSettings.outputSampleRate;
            AudioClip clip = made.Track(AudioClip.Create("Right channel", 2 * rate, 2, rate, false));
            float[] pcm = new float[clip.samples * 2];
            for (int index = 0; index < clip.samples; ++index)
            {
                pcm[2 * index + 1] = 0.5f * (float)Math.Sin(2d * Math.PI * 440d * index / rate);
            }
            Assert.That(clip.SetData(pcm, 0), Is.True);
            SfxCue cue = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(clip) })));
            SfxLibrary bank = made.Track(SfxLibrary.Create(new(cue)));
            DxAudioStudio studio = new();
            AudioLayout layout = new();
            layout.Refresh();
            studio.Load(new UnityEngine.Object[] { bank });
            Assert.That(studio.TrySelect(cue, bank), Is.True);
            try
            {
                Assert.That(studio.Play() != null, Is.True);
                float source = 0f;
                float output = 0f;
                for (int frame = 0; frame < 20; ++frame)
                {
                    yield return null;
                    float rendered = RenderPeak(layout.Channels, out int frames);
                    if (5 <= frame && 0 < frames)
                    {
                        Assert.That(studio.TrySamplePeak(out float peak), Is.True);
                        source = Math.Max(source, peak);
                        output = Math.Max(output, rendered);
                    }
                }
                TestContext.Out.WriteLine($"Studio right channel source peak {source:F6} and output peak {output:F6}.");
                Assert.That(output, Is.GreaterThan(0.1f));
                Assert.That(source, Is.EqualTo(output).Within(0.01f));
            }
            finally
            {
                studio.Stop();
            }
            Assert.That(studio.TrySamplePeak(out float after), Is.False);
            Assert.That(after, Is.Zero);
        }

        private static IEnumerator CheckTimedStarts(MadeObjects made)
        {
            int rate = AudioSettings.outputSampleRate;
            int length = rate * 2;
            float[] pcm = new float[length];
            for (int index = 0; index < length; ++index)
            {
                pcm[index] = 0.5f * (float)Math.Sin(2d * Math.PI * 440d * index / rate);
            }
            AudioClip clip = made.Track(AudioClip.Create("Timed tone", length, 1, rate, stream: false));
            Assert.That(clip.SetData(pcm, 0), Is.True);
            SfxCue cue = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(clip) }) { MinimumIntervalSeconds = 0f }));
            SfxPlayer sfx = made.Track(new GameObject("Timed SFX")).AddComponent<SfxPlayer>();
            sfx.Library = made.Track(SfxLibrary.Create(new(cue) { VoiceCount = 2 }));
            AudioLayout layout = new();
            layout.Refresh();
            const float Wait = 0.5f;
            long expected = rate / 2;
            long tolerance = rate / 10;
            long[] starts = new long[2];

            // The left voice starts at once and the right one waits, so the gap between their first samples cancels render latency.
            IEnumerator Measure(SfxPlayOptions waiting)
            {
                starts[0] = -1;
                starts[1] = -1;
                Assert.That(sfx.Play(cue, new SfxPlayOptions { PanStereo = -1f }), Is.True);
                Assert.That(sfx.Play(cue, waiting.WithPanStereo(1f)), Is.True);
                long rendered = 0;
                for (int frame = 0; frame < 45 && (starts[0] < 0 || starts[1] < 0); ++frame)
                {
                    yield return null;
                    rendered += RenderStarts(layout.Channels, rendered, starts);
                }

                sfx.StopAll();
                Assert.That(starts[0], Is.Not.Negative, "The immediate voice must sound.");
                Assert.That(starts[1], Is.Not.Negative, "The waiting voice must sound within 1.5 s.");
            }

            yield return Measure(SfxPlayOptions.Default.WithDelaySeconds(Wait));
            long delayed = starts[1] - starts[0];
            yield return Measure(SfxPlayOptions.Default.WithStartDspTime(AudioSettings.dspTime + Wait));
            long scheduled = starts[1] - starts[0];
            TestContext.Out.WriteLine($"Timed start gaps at {rate} Hz: {delayed} samples for a {Wait} s delay and {scheduled} for a DSP start {Wait} s ahead.");
            Assert.That(delayed, Is.EqualTo(expected).Within(tolerance), "PlayDelayed must start the voice after the delay.");
            Assert.That(scheduled, Is.EqualTo(expected).Within(tolerance), "PlayScheduled must start the voice at the DSP time.");
        }

        private static IEnumerator CheckMusicIntroHandOff(MadeObjects made)
        {
            int rate = AudioSettings.outputSampleRate;
            const int Period = 8;
            int introFrames = (rate / 4) - ((rate / 4) % Period);
            int loopFrames = introFrames;
            float[] introPcm = new float[introFrames * 2];
            float[] loopPcm = new float[loopFrames * 2];
            for (int index = 0; index < introFrames; ++index)
            {
                float sample = 0.6f * (float)Math.Sin(2d * Math.PI * index / Period);
                introPcm[index * 2] = sample;
                introPcm[(index * 2) + 1] = sample;
            }
            for (int index = 0; index < loopFrames; ++index)
            {
                float sample = 0.3f * (float)Math.Sin(2d * Math.PI * index / Period);
                loopPcm[index * 2] = sample;
                loopPcm[(index * 2) + 1] = sample;
            }

            AudioClip introClip = made.Track(AudioClip.Create("Intro tone", introFrames, 2, rate, stream: false));
            AudioClip loopClip = made.Track(AudioClip.Create("Loop tone", loopFrames, 2, rate, stream: false));
            Assert.That(introClip.SetData(introPcm, 0), Is.True);
            Assert.That(loopClip.SetData(loopPcm, 0), Is.True);

            MusicTrack track = made.Track(MusicTrack.Create(new MusicTrackOptions(loopClip) { IntroClip = introClip, Loop = true }));
            MusicPlayer music = made.Track(new GameObject("Intro music")).AddComponent<MusicPlayer>();
            music.Library = made.Track(MusicLibrary.Create(new(track) { FadeInSeconds = 0f, FadeOutSeconds = 0f }));
            AudioLayout layout = new();
            layout.Refresh();

            // Drain two frames so previous checks cannot contaminate this capture.
            for (int drain = 0; drain < 2; ++drain)
            {
                yield return null;
                _ = RenderPeak(layout.Channels, out _);
            }

            System.Collections.Generic.List<float> captured = new(rate);
            int targetSamples = (int)(rate * 0.85d);
            music.Play(track);
            try
            {
                for (int frame = 0; frame < 120 && captured.Count < targetSamples; ++frame)
                {
                    yield return null;
                    int count = AudioRenderer.GetSampleCountForCaptureFrame();
                    using NativeArray<float> output = new(count * layout.Channels, Allocator.Temp);
                    bool done = AudioRenderer.Render(output);
                    if (0 < count)
                    {
                        Assert.That(done, Is.True);
                        for (int sample = 0; sample < count; ++sample)
                        {
                            captured.Add(output[sample * layout.Channels]);
                        }
                    }
                }

                // Tick once after capturing past the hand-off so MusicPlayer clears the finished intro state.
                music.Tick(0.05f);
                Assert.That(music.IsPlaying, Is.True, "music keeps playing after intro hand-off");
                Assert.That(music.TryGetIntroSchedule(0, out _, out _), Is.False, "pending intro completed after hand-off");
            }
            finally
            {
                music.Stop(0f);
            }

            int firstAudible = -1;
            for (int index = 0; index < captured.Count; ++index)
            {
                if (0.05f < Math.Abs(captured[index]))
                {
                    firstAudible = index;
                    break;
                }
            }

            Assert.That(firstAudible, Is.GreaterThanOrEqualTo(0), "intro clip must become audible");
            int analysisEnd = firstAudible + introFrames + loopFrames - Period;
            Assert.That(analysisEnd, Is.LessThan(captured.Count), "capture must cover full intro plus one full loop");

            float minWindowPeak = float.MaxValue;
            float maxWindowPeak = 0f;
            float introBodyMin = float.MaxValue;
            float loopBodyMax = 0f;
            int introBodyStart = firstAudible + Period;
            int introBodyEnd = firstAudible + introFrames - (2 * Period);
            int loopBodyStart = firstAudible + introFrames + (2 * Period);
            for (int window = firstAudible; window <= analysisEnd; window += Period)
            {
                float peak = 0f;
                for (int offset = 0; offset < Period; ++offset)
                {
                    float magnitude = Math.Abs(captured[window + offset]);
                    if (peak < magnitude)
                    {
                        peak = magnitude;
                    }
                }

                if (peak < minWindowPeak)
                {
                    minWindowPeak = peak;
                }
                if (maxWindowPeak < peak)
                {
                    maxWindowPeak = peak;
                }
                if (introBodyStart <= window && window < introBodyEnd && peak < introBodyMin)
                {
                    introBodyMin = peak;
                }
                if (loopBodyStart <= window && loopBodyMax < peak)
                {
                    loopBodyMax = peak;
                }
            }

            TestContext.Out.WriteLine(
                $"Music intro->loop hand-off at {rate} Hz: firstAudible={firstAudible}, minWindowPeak={minWindowPeak:F4}, maxWindowPeak={maxWindowPeak:F4}, introMin={introBodyMin:F4}, loopMax={loopBodyMax:F4}."
            );
            Assert.That(minWindowPeak, Is.GreaterThan(0.15f), "no silent gap across intro->loop hand-off");
            Assert.That(maxWindowPeak, Is.LessThan(0.72f), "no summed overlap across intro->loop hand-off");
            Assert.That(introBodyMin, Is.GreaterThan(0.45f), "intro clip played at expected 0.6 amplitude");
            Assert.That(loopBodyMax, Is.LessThan(0.42f), "loop clip took over at expected 0.3 amplitude");
        }

        private static IEnumerator CheckVoiceEnds(MadeObjects made)
        {
            int rate = AudioSettings.outputSampleRate;
            int length = rate / 4;
            float[] pcm = new float[length];
            for (int index = 0; index < length; ++index)
            {
                pcm[index] = 0.5f * (float)Math.Sin(2d * Math.PI * 440d * index / rate);
            }
            AudioClip clip = made.Track(AudioClip.Create("Short tone", length, 1, rate, stream: false));
            Assert.That(clip.SetData(pcm, 0), Is.True);
            SfxCue shot = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(new(clip) { StartTimeSeconds = 0.05f }) }) { MinimumIntervalSeconds = 0f }));
            SfxCue hum = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(clip) }) { Loop = true }));
            GameObject rig = made.Track(new GameObject("Rig"));
            SfxPlayer sfx = made.Track(new GameObject("Ending SFX")).AddComponent<SfxPlayer>();
            sfx.transform.SetParent(rig.transform, worldPositionStays: false);
            // The render outruns the unscaled time of Update and of rate limits, so the test moves the fades and sets no limit.
            sfx.enabled = false;
            sfx.Library = made.Track(SfxLibrary.Create(new(shot, hum) { VoiceCount = 1, LoopingVoiceLimit = 1 }));
            AudioLayout layout = new();
            layout.Refresh();
            int ends = 0;
            SfxVoiceHandle ended = SfxVoiceHandle.Invalid;
            float loudest = 0f;
            float last = 0f;
            sfx.VoiceStopped += (play, _) =>
            {
                ++ends;
                ended = play;
            };

            IEnumerator Render(int most, SfxVoiceHandle play)
            {
                loudest = 0f;
                last = 0f;
                for (int frame = 0; frame < most && sfx.IsPlaying(play); ++frame)
                {
                    yield return null;
                    float peak = RenderPeak(layout.Channels, out _);
                    loudest = Math.Max(loudest, peak);
                    last = 0.001f < peak ? peak : last;
                    sfx.Tick(1f / Time.captureFramerate);
                }
            }

            IEnumerator RenderFrames(int frames)
            {
                loudest = 0f;
                for (int frame = 0; frame < frames; ++frame)
                {
                    yield return null;
                    loudest = Math.Max(loudest, RenderPeak(layout.Channels, out _));
                    sfx.Tick(1f / Time.captureFramerate);
                }
            }

            Assert.That(sfx.TryPlay(shot, out SfxVoiceHandle first), Is.True);
            yield return Render(45, first);
            Assert.That(loudest, Is.GreaterThan(0.1f));
            Assert.That(sfx.IsPlaying(first), Is.False);
            Assert.That(sfx.Stop(first), Is.False, "a clip that runs out ends its play in that frame");
            Assert.That(ends, Is.EqualTo(1));
            Assert.That(ended, Is.EqualTo(first));

            // Unity moves the playhead of a clip that ran out in the next frame, here to the position of the seek.
            Assert.That(sfx.TryPlay(shot, out SfxVoiceHandle sought), Is.True);
            Assert.That(sfx.TrySeekFromStart(sought, 0.05f), Is.True);
            AudioSource source = sfx.GetMonitorSource(0);
            for (int frame = 0; frame < 45 && source.isPlaying; ++frame)
            {
                yield return null;
                _ = RenderPeak(layout.Channels, out _);
            }

            int atEnd = source.timeSamples;
            yield return null;
            _ = RenderPeak(layout.Channels, out _);
            Assert.That(source.isPlaying, Is.False);
            Assert.That(sfx.Stop(sought), Is.False, "it stays ended in the frames after");
            TestContext.Out.WriteLine($"Held loop output comes after a clip of {length} samples that read {atEnd} at its end and {source.timeSamples} in the next frame.");

            Assert.That(sfx.TryPlayLooping(hum, out SfxVoiceHandle loop), Is.True);
            yield return Render(15, loop);
            Assert.That(sfx.IsPlaying(loop), Is.True, "a loop goes on past the end of its clip");
            Assert.That(ends, Is.EqualTo(2));
            Assert.That(ended, Is.EqualTo(sought));
            float level = loudest;
            Assert.That(sfx.TrySetPaused(loop, true), Is.True, "a loop that sounds can pause");
            yield return RenderFrames(1);
            Assert.That(sfx.TryGetPlaybackTime(loop, out float held), Is.True, "a paused loop has a time");
            yield return RenderFrames(15);
            Assert.That(loudest, Is.LessThan(0.001f), "a paused loop is silent");
            Assert.That(sfx.TryGetPlaybackTime(loop, out float after), Is.True, "a paused loop keeps its time");
            Assert.That(after, Is.EqualTo(held), "a pause holds the playhead");
            Assert.That(sfx.TrySetPaused(loop, false), Is.True, "a paused loop can go on");
            yield return Render(3, loop);
            Assert.That(loudest, Is.GreaterThan(0.5f * level), "the loop goes on after the pause");
            Assert.That(sfx.Stop(loop, 0.5f, MusicEase.Linear), Is.True);
            yield return Render(45, loop);
            Assert.That(sfx.IsPlaying(loop), Is.False, "the fade ends the loop");
            Assert.That(ends, Is.EqualTo(3));
            Assert.That(ended, Is.EqualTo(loop));
            TestContext.Out.WriteLine($"Held loop output peak {level:F6} faded from {loudest:F6} to {last:F6} in its last audible frame.");
            Assert.That(loudest, Is.GreaterThan(0.5f * level), "the fade starts at the level of the loop");
            Assert.That(last, Is.LessThan(0.25f * level), "the source stops after the sound has faded, not at its full level");

            Assert.That(sfx.TryPlay(shot, SfxPlayOptions.Default.WithDelaySeconds(0.2f), out SfxVoiceHandle waiting), Is.True);
            Assert.That(sfx.TrySetPaused(waiting, true), Is.True, "a sound can pause before its start");
            yield return RenderFrames(15);
            Assert.That(loudest, Is.LessThan(0.001f), "a sound that was paused before its start stays silent past it");
            Assert.That(sfx.TryGetPlaybackTime(waiting, out float unheard), Is.True, "it has a time before its first sample");
            Assert.That(unheard, Is.Zero, "nothing of it has played");
            Assert.That(sfx.TrySetPaused(waiting, false), Is.True, "it can go on");
            yield return RenderFrames(20);
            Assert.That(loudest, Is.GreaterThan(0.1f), "it sounds after the pause");
            Assert.That(ends, Is.EqualTo(4), "and then it ends");
            Assert.That(ended, Is.EqualTo(waiting), "with its own report");

            Assert.That(sfx.TryPlayLooping(hum, out SfxVoiceHandle silenced), Is.True);
            yield return RenderFrames(3);
            Assert.That(loudest, Is.GreaterThan(0.5f * level));
            rig.SetActive(false);
            rig.SetActive(true);
            yield return RenderFrames(2);
            Assert.That(loudest, Is.LessThan(0.001f), "Unity does not start a loop again after its parent was inactive");
            Assert.That(sfx.HeldVoiceCount, Is.Zero, "the player does not hold that loop");
            Assert.That(ends, Is.EqualTo(5), "it reports the loop");
            Assert.That(ended, Is.EqualTo(silenced), "with its own handle");

            Assert.That(sfx.TryPlayDrivenLoop(hum, out SfxVoiceHandle driven), Is.True);
            yield return RenderFrames(3);
            Assert.That(loudest, Is.GreaterThan(0.5f * level));
            rig.SetActive(false);
            rig.SetActive(true);
            yield return RenderFrames(2);
            Assert.That(loudest, Is.LessThan(0.001f), "Unity ends the pass of a driven loop");
            Assert.That(sfx.RestartLoop(driven), Is.True, "the next signal plays it again");
            yield return RenderFrames(3);
            Assert.That(loudest, Is.GreaterThan(0.5f * level), "with its sound");
            Assert.That(ends, Is.EqualTo(5), "a driven loop goes on");
            Assert.That(sfx.Stop(driven), Is.True);

            source.GetComponent<AudioFilterHost>().enabled = false;
            Assert.That(sfx.TryPlayLooping(hum, out SfxVoiceHandle untold), Is.True);
            yield return RenderFrames(3);
            Assert.That(loudest, Is.GreaterThan(0.5f * level));
            rig.SetActive(false);
            rig.SetActive(true);
            yield return RenderFrames(2);
            Assert.That(sfx.HeldVoiceCount, Is.Zero, "a loop also ends when its host was disabled before");
            Assert.That(ends, Is.EqualTo(7));
            Assert.That(ended, Is.EqualTo(untold));
        }

        private static AudioClip CreateStereoTone(MadeObjects made)
        {
            const int sampleCount = MixMonitorPlayerMeter.SampleCount;
            int rate = Math.Max(1, AudioSettings.outputSampleRate);
            AudioClip clip = made.Track(AudioClip.Create("Meter tones", sampleCount, 2, rate, stream: false));
            float[] pcm = new float[sampleCount * 2];
            for (int index = 0; index < sampleCount; ++index)
            {
                double phase = 2d * Math.PI * index / sampleCount;
                pcm[2 * index] = 0.5f * (float)Math.Sin(LowBin * phase);
                pcm[2 * index + 1] = 0.25f * (float)Math.Sin(HighBin * phase);
            }
            Assert.That(clip.SetData(pcm, 0), Is.True);
            return clip;
        }

        private static float RenderPeak(int channels, out int renderedSamples)
        {
            int count = AudioRenderer.GetSampleCountForCaptureFrame();
            using NativeArray<float> output = new(count * channels, Allocator.Temp);
            bool rendered = AudioRenderer.Render(output);
            if (0 < count)
            {
                Assert.That(rendered, Is.True);
            }
            float peak = 0f;
            foreach (float sample in output)
            {
                peak = Math.Max(peak, Math.Abs(sample));
            }
            renderedSamples = count;
            return peak;
        }

        /// <summary>Renders one capture frame and records the first sample at which each stereo side sounds.</summary>
        private static int RenderStarts(int channels, long rendered, long[] starts)
        {
            int count = AudioRenderer.GetSampleCountForCaptureFrame();
            using NativeArray<float> output = new(count * channels, Allocator.Temp);
            bool done = AudioRenderer.Render(output);
            if (0 < count)
            {
                Assert.That(done, Is.True);
            }

            for (int sample = 0; sample < count; ++sample)
            {
                for (int side = 0; side < 2; ++side)
                {
                    if (starts[side] < 0 && 0.001f < Math.Abs(output[(sample * channels) + side]))
                    {
                        starts[side] = rendered + sample;
                    }
                }
            }

            return count;
        }

        private static IEnumerator RenderAndSample(DxAudioMixMonitorWindow window, MethodInfo poll, MixMonitorPlayerMeter meter, float[] peaks, int channels)
        {
            Array.Clear(peaks, 0, peaks.Length);
            for (int frame = 0; frame < 45; ++frame)
            {
                yield return null;
                float peak = RenderPeak(channels, out _);
                poll.Invoke(window, new object[] { Time.realtimeSinceStartupAsDouble });
                if (frame < 30)
                {
                    continue;
                }

                peaks[OutputPeak] = Math.Max(peaks[OutputPeak], peak);
                if (0 < meter.Spectrum.Length)
                {
                    peaks[0] = Math.Max(peaks[0], meter.Spectrum[LowBin]);
                    peaks[1] = Math.Max(peaks[1], meter.Spectrum[HighBin]);
                }
            }

            Assert.That(peaks[OutputPeak], Is.GreaterThan(0.01f), "Offline render must contain the fixture signal.");
        }

        [UnityTest]
        public IEnumerator TransportLoopsCapturedFramesAndCopiesTheirDataInPlayMode()
        {
            yield return new EnterPlayMode();

            using MadeObjects made = new();
            made.Track(new GameObject("Transport listener")).AddComponent<AudioListener>();
            SfxPlayer sfx = made.Track(new GameObject("Transport SFX")).AddComponent<SfxPlayer>();
            AudioClip clip = made.Track(AudioClip.Create("Loop \"fixture\"", 1024, 1, 48000, stream: false));
            SfxCue cue = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(clip) }) { Loop = true }));
            sfx.Library = made.Track(SfxLibrary.Create(new(cue) { VoiceCount = 1, LoopingVoiceLimit = 1 }));
            DxAudioMixMonitorWindow window = made.Track(ScriptableObject.CreateInstance<DxAudioMixMonitorWindow>());
            window.SelectPlayers(sfx, null);
            double start = window.Timeline.Time(0);
            Assert.That(window.Follow, Is.True);
            Assert.That(window.Cursor, Is.Zero);
            Assert.That(window.Timeline.OccupiedVoiceCount(window.Cursor), Is.Zero);
            Assert.That(sfx.TryPlayLooping(cue, out SfxVoiceHandle loop), Is.True);

            try
            {
                window.SamplePlayer(start + 1d);
                Assert.That(window.Cursor, Is.EqualTo(1));
                window.SetFollow(false);
                Assert.That(sfx.Play(cue), Is.False);
                window.SamplePlayer(start + 2d);
                Assert.That(window.Cursor, Is.EqualTo(1));
                Assert.That(window.Timeline.ElapsedSeconds(window.Cursor), Is.EqualTo(1d).Within(0.0001d));
                Assert.That(window.Timeline.OccupiedVoiceCount(window.Cursor), Is.EqualTo(1));

                window.ToggleCapture();
                window.SetHistoryLoop(true, start + 3d);
                window.AdvanceHistoryLoop(start + 4.01d);
                Assert.That(window.Cursor, Is.EqualTo(2));
                window.AdvanceHistoryLoop(start + 4.1d);
                Assert.That(window.Cursor, Is.Zero);
                window.SamplePlayer(start + 5d);
                Assert.That(window.Timeline.Count, Is.EqualTo(3));
                Assert.That(sfx.TryObserveVoiceState(0, out SfxVoiceState state, out _, out _, out _, out _), Is.True);
                Assert.That(state.isHeld, Is.True);

                window.Scrub(1);
                Assert.That(window.IsHistoryLooping, Is.False);
                string clipboard = EditorGUIUtility.systemCopyBuffer;
                try
                {
                    window.CopyCapture();
                    MixMonitorCaptureExport export = JsonUtility.FromJson<MixMonitorCaptureExport>(EditorGUIUtility.systemCopyBuffer);
                    Assert.That(export.version, Is.EqualTo(1));
                    Assert.That(export.cursor, Is.EqualTo(1));
                    Assert.That(export.voiceSlots, Is.EqualTo(1));
                    Assert.That(export.frames, Has.Length.EqualTo(3));
                    Assert.That(export.frames[0].startsSegment, Is.True);
                    Assert.That(export.frames[0].voices, Is.Empty);
                    Assert.That(export.frames[1].seconds, Is.EqualTo(1d).Within(0.0001d));
                    Assert.That(export.frames[1].voices[0].clip, Is.EqualTo(clip.name));
                    Assert.That(export.frames[1].voices[0].held, Is.True);
                    Assert.That(export.frames[2].drops[0].reason, Is.EqualTo("WrongPlayMethod"));
                    Assert.That(export.dropTotals[0].count, Is.EqualTo(1));
                    Assert.That(export.silencedReasons, Does.Contain("Throttled"));
                }
                finally
                {
                    EditorGUIUtility.systemCopyBuffer = clipboard;
                }

                window.SetHistoryLoop(true, start + 5d);
                window.ToggleCapture(start + 6d);
                Assert.That(window.IsHistoryLooping, Is.False);
                Assert.That(window.Timeline.StartsSegment(3), Is.True);
                window.SamplePlayer(start + 10.5d);
                Assert.That(window.Cursor, Is.Zero);
                Assert.That(window.Timeline.ElapsedSeconds(window.Cursor), Is.EqualTo(1d).Within(0.0001d));
                window.SamplePlayer(start + 11.5d);
                Assert.That(window.Cursor, Is.Zero);
                Assert.That(window.Timeline.ElapsedSeconds(window.Cursor), Is.EqualTo(2d).Within(0.0001d));
                window.SetFollow(true);
                Assert.That(window.Cursor, Is.EqualTo(window.Timeline.Count - 1));
            }
            finally
            {
                sfx.Stop(loop);
            }
        }

        [UnityTest]
        public IEnumerator LiveMusicMetersFollowNewDecksWhileHistoryIsPaused()
        {
            yield return new EnterPlayMode();

            using MadeObjects made = new();
            made.Track(new GameObject("Meter listener")).AddComponent<AudioListener>();
            MusicPlayer music = made.Track(new GameObject("Meter music")).AddComponent<MusicPlayer>();
            Assert.That(music.TryUseExternalMix(), Is.True);
            AudioClip clip = CreateStereoTone(made);
            MusicTrack[] tracks = new MusicTrack[4];
            int count = tracks.Length;
            for (int deck = 0; deck < count; ++deck)
            {
                tracks[deck] = made.Track(MusicTrack.Create(new MusicTrackOptions(clip)));
            }
            music.Library = made.Track(MusicLibrary.Create(new(tracks) { FadeOutSeconds = 2f }));
            DxAudioMixMonitorWindow window = made.Track(ScriptableObject.CreateInstance<DxAudioMixMonitorWindow>());
            for (int deck = 0; deck < 3; ++deck)
            {
                music.Play(tracks[deck]);
                music.CurrentVoiceGain = 0.5f;
            }
            Assert.That(window.SelectPlayers(null, music), Is.True);
            Assert.That(window.Sample(), Is.True);
            window.SetPaused(true);
            int frozen = window.FrameCount;
            music.Play(tracks[3]);
            music.CurrentVoiceGain = 0.75f;
            Assert.That(music.DeckCount, Is.EqualTo(4));
            Assert.That(window.Sample(), Is.True);
            Assert.That(window.FrameCount, Is.EqualTo(frozen));
            Assert.That(window.DeckCount, Is.EqualTo(3));
            MusicMeterTap[] taps = new MusicMeterTap[count];
            for (int deck = 0; deck < count; ++deck)
            {
                Assert.That(music.GetMonitorSource(deck).TryGetComponent(out taps[deck]), Is.True, $"Meter tap for deck {deck + 1}.");
                Assert.That(taps[deck].enabled, Is.True);
            }

            window.SetPaused(false);
            Assert.That(window.FrameCount, Is.EqualTo(frozen + 1));
            Assert.That(window.DeckCount, Is.EqualTo(4));
            Assert.That(window.TryGetDeck(frozen - 1, 2, out (MusicTrack track, float fade) previous), Is.True);
            Assert.That(previous, Is.EqualTo((tracks[2], 0.5f)));
            Assert.That(window.TryGetDeck(frozen - 1, 3, out _), Is.False);
            Assert.That(window.TryGetDeck(frozen, 3, out (MusicTrack track, float fade) current), Is.True);
            Assert.That(current, Is.EqualTo((tracks[3], 0.75f)));

            MusicPlayer replacement = made.Track(new GameObject("Replacement")).AddComponent<MusicPlayer>();
            Assert.That(window.SelectPlayers(null, replacement), Is.True);
            Assert.That(window.FrameCount, Is.EqualTo(1));
            Assert.That(window.DeckCount, Is.EqualTo(3));
            Assert.That(window.TryGetDeck(0, 0, out _), Is.False);
            foreach (MusicMeterTap tap in taps)
            {
                Assert.That(tap.enabled, Is.False);
            }
            music.Stop();
        }

        [Test]
        public void CaptureJsonPreservesMusicFadesAndDuckHolds()
        {
            using MadeObjects made = new();
            MusicTrack track = made.Track(ScriptableObject.CreateInstance<MusicTrack>());
            track.name = "Cave";
            MusicDuckReasonTable<string> reasons = new(_ => MusicDuckHolders.Many);
            IMusicDuckReason reason = reasons.Of("Dialogue");
            MixMonitorTimeline<AudioClip, MusicTrack> timeline = new(2, deckCount: 2, duckCapacity: 1);
            timeline.Sample(10d, SfxDropCounts.None, duckGain: 0.4f);
            timeline.SetDeck(1, track, 0.75f);
            timeline.SetDuckHolds(new[] { reason }, new[] { 19L }, 2);
            timeline.Sample(11d, SfxDropCounts.None);

            string json = JsonUtility.ToJson(new MixMonitorCaptureExport(timeline, new MixMonitorDropCapture(), 1));
            MixMonitorCaptureExport export = JsonUtility.FromJson<MixMonitorCaptureExport>(json);
            Assert.That(export.frames[0].decks[0].slot, Is.EqualTo(2));
            Assert.That(export.frames[0].decks[0].track, Is.EqualTo("Cave"));
            Assert.That(export.frames[0].decks[0].fade, Is.EqualTo(0.75f));
            Assert.That(export.frames[0].hasDuckGain, Is.True);
            Assert.That(export.frames[0].duckGain, Is.EqualTo(0.4f));
            Assert.That(export.frames[0].duckHolds[0].id, Is.EqualTo(19L));
            Assert.That(export.frames[0].duckHolds[0].reason, Is.EqualTo("Dialogue"));
            Assert.That(export.frames[0].omittedDuckHolds, Is.EqualTo(1));
            Assert.That(export.frames[1].decks, Is.Empty);
            Assert.That(export.frames[1].duckHolds, Is.Empty);
            Assert.That(export.frames[1].hasDuckGain, Is.False);
        }

        [UnityTest]
        public IEnumerator MusicSpectrumRespondsToDucksAndSfxMeterFollowsPan()
        {
            if (!Application.isBatchMode)
            {
                Assert.Ignore("This probe requires a disposable batchmode project.");
            }

            yield return new EnterPlayMode();

            if (AudioSettings.speakerMode == AudioSpeakerMode.Mono)
            {
                Assert.Ignore("The stereo fixture requires left and right output channels.");
            }

            using MadeObjects made = new();
            int frameRate = Time.captureFramerate;
            Time.captureFramerate = 30;
            try
            {
                if (!AudioRenderer.Start())
                {
                    Assert.Ignore("Unity could not start an offline audio capture.");
                }

                try
                {
                    yield return CheckDuckResponse(made);
                    yield return CheckSfxPan(made);
                    yield return CheckStudioPeak(made);
                    yield return CheckTimedStarts(made);
                    yield return CheckMusicIntroHandOff(made);
                    yield return CheckVoiceEnds(made);
                }
                finally
                {
                    AudioRenderer.Stop();
                }
            }
            finally
            {
                Time.captureFramerate = frameRate;
            }
        }

        [UnityTest]
        public IEnumerator AudioSettingsResetKeepsContinuousLoopPausedLoopAndMusicGoing()
        {
            if (!Application.isBatchMode)
            {
                Assert.Ignore("This probe requires a disposable batchmode project.");
            }

            yield return new EnterPlayMode();

            AudioConfiguration originalConfig = AudioSettings.GetConfiguration();
            int originalFrameRate = Time.captureFramerate;
            bool originalListenerPause = AudioListener.pause;
            Time.captureFramerate = 30;
            bool rendererStarted = false;

            try
            {
                using MadeObjects made = new();
                made.Track(new GameObject("Reset listener")).AddComponent<AudioListener>();
                AudioLayout layout = new();
                layout.Refresh();
                // Use an imported clip for looping/music recovery: AudioSettings.Reset clears script-created AudioClip PCM data.
                string importedPath = AssetDatabase.GUIDToAssetPath("5081b21fa3e1420dbfaac900a77b4b24");
                AudioClip importedClip = importedPath.Length == 0 ? null : AssetDatabase.LoadAssetAtPath<AudioClip>(importedPath);
                Assert.That(importedClip != null, Is.True, "Tests/Editor/Unity/Data/TestTone.wav is missing or was not imported as an AudioClip.");
                Assert.That(importedClip.LoadAudioData(), Is.True, "the imported fixture clip loads its audio data");
                Assert.That(importedClip.loadState, Is.EqualTo(AudioDataLoadState.Loaded));

                // Keep a long one-shot clip so it is still mid-playback when the reset fires and ends cleanly on reset.
                int rate = Math.Max(1, AudioSettings.outputSampleRate);
                int clipSamples = rate * 4;
                AudioClip shotClip = made.Track(AudioClip.Create("Reset shot", clipSamples, 1, rate, stream: false));
                float[] pcm = new float[clipSamples];
                for (int index = 0; index < clipSamples; ++index)
                {
                    pcm[index] = 0.5f * (float)Math.Sin(2d * Math.PI * 440d * index / rate);
                }

                Assert.That(shotClip.SetData(pcm, 0), Is.True);

                if (!AudioRenderer.Start())
                {
                    Assert.Ignore("Unity could not start an offline audio capture.");
                }

                rendererStarted = true;

                IEnumerator RenderFrames(int count, Action<float> observePeak = null)
                {
                    float maxPeak = 0f;
                    for (int frame = 0; frame < count; ++frame)
                    {
                        yield return null;
                        float peak = RenderPeak(layout.Channels, out _);
                        maxPeak = Math.Max(maxPeak, peak);
                    }

                    observePeak?.Invoke(maxPeak);
                }

                void ResetAudioConfiguration(AudioConfiguration config)
                {
                    if (rendererStarted)
                    {
                        _ = AudioRenderer.Stop();
                        rendererStarted = false;
                    }

                    Assert.That(AudioSettings.Reset(config), Is.True);
                    rendererStarted = AudioRenderer.Start();
                    Assert.That(rendererStarted, Is.True, "offline audio renderer restarts after AudioSettings.Reset");
                    layout.Invalidate();
                    layout.Refresh();
                }

                SfxPlayer sfx = made.Track(new GameObject("Reset SFX")).AddComponent<SfxPlayer>();
                SfxCue loopCue = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(importedClip) }) { Loop = true, MinimumIntervalSeconds = 0f }));
                SfxCue shotCue = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(shotClip) }) { Loop = false, MinimumIntervalSeconds = 0f }));
                sfx.Library = made.Track(SfxLibrary.Create(new(loopCue, shotCue) { VoiceCount = 3, LoopingVoiceLimit = 2 }));

                int endedCount = 0;
                SfxVoiceHandle lastEnded = new();
                sfx.VoiceStopped += (handle, _) =>
                {
                    ++endedCount;
                    lastEnded = handle;
                };

                MusicPlayer music = made.Track(new GameObject("Reset Music")).AddComponent<MusicPlayer>();
                MusicTrack musicTrack = made.Track(MusicTrack.Create(new MusicTrackOptions(importedClip) { Loop = true }));
                int musicStops = 0;
                music.Stopped += () => ++musicStops;

                // 1. Start a continuous loop, a loop that will be paused, a one-shot, and a looping music track.
                Assert.That(sfx.TryPlayLooping(loopCue, out SfxVoiceHandle contLoop), Is.True);
                Assert.That(sfx.TryPlayLooping(loopCue, out SfxVoiceHandle pausedLoop), Is.True);
                Assert.That(sfx.TryPlay(shotCue, out SfxVoiceHandle shot), Is.True);
                music.Play(musicTrack);

                float peakBefore = 0f;
                yield return RenderFrames(4, p => peakBefore = p);
                Assert.That(peakBefore, Is.GreaterThan(0.01f), "all sources render audio before reset");

                AudioSource contSource = sfx.GetMonitorSource(contLoop.voice);
                AudioSource pausedSource = sfx.GetMonitorSource(pausedLoop.voice);
                AudioSource musicSource = music.GetMonitorSource(0);
                for (int attempt = 0; attempt < 8 && (contSource.timeSamples == 0 || pausedSource.timeSamples == 0 || musicSource.timeSamples == 0); ++attempt)
                {
                    yield return RenderFrames(1);
                }

                Assert.That(sfx.TrySetPaused(pausedLoop, true), Is.True);
                int contSamplesBefore = contSource.timeSamples;
                int pausedSamplesBefore = pausedSource.timeSamples;
                int musicSamplesBefore = musicSource.timeSamples;
                Assert.That(contSamplesBefore, Is.GreaterThan(0), "continuous loop advanced before reset");
                Assert.That(pausedSamplesBefore, Is.GreaterThan(0), "paused loop advanced before pausing");
                Assert.That(musicSamplesBefore, Is.GreaterThan(0), "music advanced before reset");
                Assert.That(sfx.TryGetPlaybackTime(pausedLoop, out float pausedTimeBefore), Is.True);

                // Let both players record the current frame's playheads right before the configuration reset.
                sfx.Tick(0f);
                music.Tick(0f);

                // 2. Reset audio configuration with a changed DSP buffer size so both device-config change and source reset run.
                AudioConfiguration changedConfig = originalConfig;
                changedConfig.dspBufferSize = originalConfig.dspBufferSize == 1024 ? 512 : 1024;
                ResetAudioConfiguration(changedConfig);

                // Immediately after reset, active loops restarted and the paused loop stayed at its exact saved playhead.
                Assert.That(contSource.isPlaying, Is.True, "continuous loop restarted immediately in OnAudioConfigurationChanged");
                Assert.That(musicSource.isPlaying, Is.True, "music deck restarted immediately in OnAudioConfigurationChanged");
                Assert.That(pausedSource.isPlaying, Is.False, "paused loop stayed paused immediately after reset");
                Assert.That(pausedSource.timeSamples, Is.EqualTo(pausedSamplesBefore), "paused loop kept its saved playhead");

                // Let Update() run so any ended one-shot reports via VoiceStopped and recovered sources render audible samples.
                float peakAfter = 0f;
                yield return RenderFrames(4, p => peakAfter = p);
                Assert.That(peakAfter, Is.GreaterThan(0.01f), "recovered audio continues sounding after reset");

                // The playing one-shot ended cleanly with its report.
                Assert.That(sfx.IsPlaying(shot), Is.False);
                Assert.That(endedCount, Is.EqualTo(1), "only the one-shot reported its end");
                Assert.That(lastEnded, Is.EqualTo(shot), "the one-shot handle was reported");

                // The continuous loop stays held and playing.
                Assert.That(sfx.IsLoopHeld(contLoop), Is.True, "continuous loop stays held after reset");
                Assert.That(sfx.IsPlaying(contLoop), Is.True, "continuous loop keeps playing after reset");

                // The music track stays playing with no spurious Stopped event.
                Assert.That(music.IsPlaying, Is.True, "music track keeps playing after reset");
                Assert.That(musicStops, Is.Zero, "music did not report Stopped");

                // Verify the continuous loop itself makes sound in isolation (music muted).
                music.Muted = true;
                float contOnlyPeak = 0f;
                yield return RenderFrames(3, p => contOnlyPeak = p);
                Assert.That(contOnlyPeak, Is.GreaterThan(0.01f), "continuous loop produces audible signal after reset");
                Assert.That(sfx.Stop(contLoop), Is.True);
                yield return RenderFrames(2);
                Assert.That(endedCount, Is.EqualTo(2));

                // Verify the music track itself makes sound in isolation (no SFX running).
                music.Muted = false;
                float musicOnlyPeak = 0f;
                yield return RenderFrames(3, p => musicOnlyPeak = p);
                Assert.That(musicOnlyPeak, Is.GreaterThan(0.01f), "music track produces audible signal after reset");

                // Pause the music track at a non-zero sample, run another reset, verify it stays silent while paused and resumes audibly on unpause.
                for (int attempt = 0; attempt < 8 && musicSource.timeSamples == 0; ++attempt)
                {
                    yield return RenderFrames(1);
                }

                music.Paused = true;
                yield return RenderFrames(1);
                int pausedMusicSamples = musicSource.timeSamples;
                Assert.That(pausedMusicSamples, Is.GreaterThan(0));

                ResetAudioConfiguration(originalConfig);

                float silentPeak = 0f;
                yield return RenderFrames(4, p => silentPeak = p);
                Assert.That(silentPeak, Is.LessThan(0.001f), "paused loop and paused music stay silent after reset");
                Assert.That(sfx.IsLoopHeld(pausedLoop), Is.True, "paused loop stays held across two resets");
                Assert.That(sfx.IsPlaying(pausedLoop), Is.False, "paused loop stays paused");
                Assert.That(sfx.TryGetPlaybackTime(pausedLoop, out float pausedTimeAfter), Is.True);
                Assert.That(pausedTimeAfter, Is.EqualTo(pausedTimeBefore).Within(0.001f), "paused loop kept its exact playhead across resets");
                Assert.That(music.IsPlaying, Is.False, "paused music stays paused");
                Assert.That(musicStops, Is.Zero, "paused music did not report Stopped");
                Assert.That(musicSource.timeSamples, Is.EqualTo(pausedMusicSamples), "paused music kept its exact playhead across reset");

                // Unpause the paused loop and verify audible recovery.
                Assert.That(sfx.TrySetPaused(pausedLoop, false), Is.True);
                float resumedLoopPeak = 0f;
                yield return RenderFrames(4, p => resumedLoopPeak = p);
                Assert.That(resumedLoopPeak, Is.GreaterThan(0.01f), "paused loop resumes audible output after reset");
                Assert.That(sfx.IsPlaying(pausedLoop), Is.True);
                Assert.That(sfx.Stop(pausedLoop), Is.True);
                yield return RenderFrames(2);

                // Unpause the paused music track and verify audible recovery.
                music.Paused = false;
                float resumedMusicPeak = 0f;
                yield return RenderFrames(4, p => resumedMusicPeak = p);
                Assert.That(resumedMusicPeak, Is.GreaterThan(0.01f), "paused music resumes audible output after reset");
                Assert.That(music.IsPlaying, Is.True);
                music.Stop();
            }
            finally
            {
                AudioListener.pause = originalListenerPause;
                if (rendererStarted)
                {
                    _ = AudioRenderer.Stop();
                }

                _ = AudioSettings.Reset(originalConfig);
                Time.captureFramerate = originalFrameRate;
            }
        }

        [UnityTearDown]
        public IEnumerator LeavePlayMode()
        {
            if (Application.isPlaying)
            {
                yield return new ExitPlayMode();
            }
        }
    }
}
