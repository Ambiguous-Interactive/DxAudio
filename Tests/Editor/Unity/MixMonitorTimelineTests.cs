namespace WallstopStudios.DxAudio.Tests.Editor
{
    using NUnit.Framework;
    using WallstopStudios.DxAudio.Editor;

    public sealed class MixMonitorTimelineTests
    {
        [TestCase(true)]
        [TestCase(false)]
        public void ATrackKeepsThePreviousPlayUntilItsLastFrameLeavesHistory(bool interrupted)
        {
            MixMonitorTimeline<int, string> timeline = new(3);
            timeline.Reset(2);
            SfxVoiceState active = new(true, true, false, SfxPriority.Medium, 0f);
            for (int frame = 0; frame < 3; ++frame)
            {
                if (frame == 2 && interrupted)
                {
                    timeline.Interrupt();
                }
                timeline.Sample(frame * 0.05d, SfxDropCounts.None);
                timeline.SetVoice(0, active, 7, playbackId: interrupted || frame < 2 ? 1 : 2);
            }

            Assert.That(timeline.HasRecordedVoice(0), Is.True);
            Assert.That(timeline.HasRecordedVoice(1), Is.False);
            Assert.That(timeline.VoiceStart(1, 0, 0.1d), Is.Zero);
            Assert.That(timeline.VoiceStart(2, 0, 0.1d), Is.EqualTo(2));
            timeline.Sample(0.15d, SfxDropCounts.None);
            timeline.SetVoice(0, SfxVoiceState.Idle);
            Assert.That(timeline.HasRecordedVoice(0), Is.True);
            Assert.That(timeline.VoiceStart(1, 0, 0.1d), Is.EqualTo(1));
            timeline.Sample(12d, SfxDropCounts.None);
            Assert.That(timeline.HasRecordedVoice(0), Is.False);
        }

        [Test]
        public void TimeLookupClampsToRetainedSamplesWithoutMovingTheCaptureOrigin()
        {
            MixMonitorTimeline<int, string> timeline = new(3);
            timeline.Sample(10d, SfxDropCounts.None);
            timeline.Sample(11d, SfxDropCounts.None);
            timeline.Sample(12d, SfxDropCounts.None);
            Assert.That(timeline.Sample(13d, SfxDropCounts.None), Is.EqualTo(1));

            Assert.That(timeline.FrameAt(10d), Is.Zero);
            Assert.That(timeline.FrameAt(12.5d), Is.EqualTo(1));
            Assert.That(timeline.FrameAt(14d), Is.EqualTo(2));
            Assert.That(timeline.ElapsedSeconds(0), Is.EqualTo(1d));
            Assert.That(timeline.ElapsedSeconds(2), Is.EqualTo(3d));

            Assert.That(timeline.Sample(24d, SfxDropCounts.None), Is.EqualTo(3));
            Assert.That(timeline.Count, Is.EqualTo(1));
            Assert.That(timeline.ElapsedSeconds(0), Is.EqualTo(14d));

            timeline.Reset(0);
            timeline.Sample(25d, SfxDropCounts.None);
            Assert.That(timeline.ElapsedSeconds(0), Is.Zero);
        }

        [TestCase(-0.0000001d, 0)]
        [TestCase(0d, 0)]
        [TestCase(0.0000001d, 1)]
        public void TenSecondHistoryIncludesTheExactStart(double offset, int evictions)
        {
            MixMonitorTimeline<int, string> timeline = new(3);
            const double First = 0.007733501d;
            timeline.Sample(First, SfxDropCounts.None);
            Assert.That(timeline.Sample(First + 10d + offset, SfxDropCounts.None), Is.EqualTo(evictions));
            Assert.That(timeline.Count, Is.EqualTo(2 - evictions));
        }

        [TestCase(-0.0000001d, true)]
        [TestCase(0d, true)]
        [TestCase(0.0000001d, false)]
        public void CutIncludesTheExactGap(double offset, bool cut)
        {
            MixMonitorTimeline<int, string> timeline = new(2);
            timeline.Reset(1);
            timeline.Sample(1.25d, SfxDropCounts.None);
            timeline.SetVoice(0, SfxVoiceState.Idle, playbackId: 8);
            timeline.Sample(1.35d + offset, SfxDropCounts.None);
            timeline.SetVoice(0, SfxVoiceState.Idle, stolenPlaybackId: 8);
            Assert.That(timeline.VoiceWasStolen(0, 0, 0.1d), Is.EqualTo(cut));
        }

        [TestCase(48000, 0, 14400, true)]
        [TestCase(48000, 0, 14401, false)]
        [TestCase(44100, 1999999, 13230, true)]
        [TestCase(44100, 1999999, 13231, false)]
        [TestCase(11025, 1968000, 3307, true)]
        [TestCase(11025, 1968000, 3308, false)]
        public void WaveformStopsAtTheLastSampleInsideThePitchLimit(int frequency, int start, int advance, bool continuous)
        {
            MixMonitorTimeline<int, string> timeline = new(2);
            timeline.Reset(1);
            const int Length = 2_000_000;
            SfxVoiceState state = new(true, true, true, SfxPriority.Medium, 1f);
            float seconds = (float)start / frequency;
            timeline.Sample(0d, SfxDropCounts.None);
            timeline.SetVoice(0, state, clip: 7, clipSeconds: seconds);
            timeline.Sample(0.05d, SfxDropCounts.None);
            timeline.SetVoice(0, state, clip: 7, clipSeconds: (float)((start + advance) % Length) / frequency);
            float end = timeline.VoiceClipEnd(0, 0, (float)Length / frequency, frequency, 0.1d);
            Assert.That(seconds < end, Is.EqualTo(continuous));
        }

        [TestCase(false, false, false, 0.8f, 0.9f, 0.9f, TestName = "Waveform follows the observed playhead")]
        [TestCase(false, false, false, 0.2f, 0.35f, 0.35f, TestName = "Waveform covers fast playback")]
        [TestCase(false, false, false, 0.2f, 0.8f, 0.2f, TestName = "Waveform does not span a large forward seek")]
        [TestCase(true, false, false, 0.98f, 0.03f, 1.03f, TestName = "Loop waveform wraps past the end")]
        [TestCase(true, false, false, 0.8f, 0.6f, 0.8f, TestName = "Waveform does not treat a large backward seek as a wrap")]
        [TestCase(false, false, false, 0.98f, 0.03f, 0.98f, TestName = "One-shot waveform does not wrap on a seek")]
        [TestCase(true, true, false, 0.8f, 0.9f, 0.8f, TestName = "Paused waveform stays at the saved playhead")]
        [TestCase(true, false, true, 0.8f, 0.9f, 0.8f, TestName = "Waveform does not interpolate across a capture interruption")]
        public void WaveformSpanFollowsOnlyContinuousPlayback(bool held, bool paused, bool interrupted, float first, float second, float expectedEnd)
        {
            MixMonitorTimeline<int, string> timeline = new(2);
            timeline.Reset(1);
            SfxVoiceState state = new(true, !paused, held, SfxPriority.Medium, 1f, isPaused: paused);
            timeline.Sample(1d, SfxDropCounts.None);
            timeline.SetVoice(0, state, clip: 17, clipSeconds: first);
            if (interrupted)
            {
                timeline.Interrupt();
            }

            timeline.Sample(1.05d, SfxDropCounts.None);
            timeline.SetVoice(0, state, clip: 17, clipSeconds: second);

            Assert.That(timeline.VoiceClipEnd(0, 0, 1f, 48000, 0.1d), Is.EqualTo(expectedEnd).Within(0.0001f));
            Assert.That(timeline.VoiceClipEnd(1, 0, 1f, 48000, 0.1d), Is.EqualTo(second));
        }

        [TestCase(17, 2, 1.05d, TestName = "A same-tick replay of the same clip uses a separate waveform span")]
        [TestCase(31, 1, 1.05d, TestName = "Voice reuse separates different clips")]
        [TestCase(17, 1, 2d, TestName = "A long editor tick separates waveform spans")]
        public void WaveformSpanEndsAtTheLastObservedPosition(int nextClip, int nextPlayback, double nextTime)
        {
            MixMonitorTimeline<int, string> timeline = new(2);
            timeline.Reset(1);
            timeline.Sample(1d, SfxDropCounts.None);
            SfxVoiceState state = new(true, true, false, SfxPriority.Medium, 1f);
            timeline.SetVoice(0, state, clip: 17, clipSeconds: 0.2f, playbackId: 1);
            timeline.Sample(nextTime, SfxDropCounts.None);
            timeline.SetVoice(0, state, clip: nextClip, clipSeconds: 0.4f, playbackId: nextPlayback);

            Assert.That(timeline.VoiceClipEnd(0, 0, 1f, 48000, 0.1d), Is.EqualTo(0.2f));
        }

        [TestCase(17, false, 1.05d, true, TestName = "A stolen clip ends with a cut edge")]
        [TestCase(0, false, 1.05d, false, TestName = "An idle slot can be reused without a cut")]
        [TestCase(19, false, 1.05d, false, TestName = "An unobserved victim does not mark an earlier clip")]
        [TestCase(17, true, 1.05d, false, TestName = "A cut does not bridge a capture pause")]
        [TestCase(17, false, 2d, false, TestName = "A cut does not bridge a long editor tick")]
        public void CutEdgeBelongsToTheObservedVictim(int stolenPlaybackId, bool interrupted, double secondTime, bool cut)
        {
            MixMonitorTimeline<int, string> timeline = new(2);
            timeline.Reset(1);
            SfxVoiceState playing = new(true, true, false, SfxPriority.Low, 1f);
            timeline.Sample(1d, SfxDropCounts.None);
            timeline.SetVoice(0, playing, clip: 1, playbackId: 17);
            if (interrupted)
            {
                timeline.Interrupt();
            }

            timeline.Sample(secondTime, SfxDropCounts.None);
            timeline.SetVoice(0, SfxVoiceState.Idle, stolenPlaybackId: stolenPlaybackId);

            Assert.That(timeline.VoiceWasStolen(0, 0, 0.1d), Is.EqualTo(cut));
            Assert.That(timeline.VoiceWasStolen(1, 0, 0.1d), Is.False);
        }

        [Test]
        public void OverlappingDuckHoldsKeepTheirLanesWhenAnotherHolderReleases()
        {
            MixMonitorTimeline<int, string> timeline = new(3, duckCapacity: 2);
            MusicDuckReasonTable<string> reasons = new(_ => MusicDuckHolders.Many);
            IMusicDuckReason dialogue = reasons.Of("Dialogue");
            IMusicDuckReason pause = reasons.Of("Pause");
            timeline.Sample(1d, SfxDropCounts.None);
            timeline.SetDuckHolds(new[] { dialogue, dialogue }, new[] { 1L, 2L }, 2);

            timeline.Sample(1.0625d, SfxDropCounts.None);
            timeline.SetDuckHolds(new[] { dialogue, pause }, new[] { 2L, 3L }, 2);

            timeline.Interrupt();
            timeline.Sample(2d, SfxDropCounts.None);
            timeline.SetDuckHolds(new[] { dialogue }, new[] { 2L }, 1);

            Assert.That(timeline.DuckHold(0, 0), Is.EqualTo((dialogue, 1L)));
            Assert.That(timeline.DuckHold(0, 1), Is.EqualTo((dialogue, 2L)));
            Assert.That(timeline.DuckHold(1, 0), Is.EqualTo((pause, 3L)));
            Assert.That(timeline.DuckHold(1, 1), Is.EqualTo((dialogue, 2L)));
            Assert.That(timeline.DuckHold(2, 0).reason == null, Is.True);
            Assert.That(timeline.DuckHold(2, 1), Is.EqualTo((dialogue, 2L)));
            Assert.That(timeline.CanJoin(1, 0.125d), Is.True);
            Assert.That(timeline.CanJoin(2, 0.125d), Is.False);
        }

        [Test]
        public void DuckOverflowAndLanesExpireWithTheirSamples()
        {
            MixMonitorTimeline<int, string> timeline = new(2, duckCapacity: 1);
            MusicDuckReasonTable<string> reasons = new(_ => MusicDuckHolders.One);
            IMusicDuckReason pause = reasons.Of("Pause");
            timeline.Sample(1d, SfxDropCounts.None);
            timeline.SetDuckHolds(new[] { pause }, new[] { 1L }, 3);
            timeline.Sample(2d, SfxDropCounts.None);

            Assert.That(timeline.OmittedDuckHolds(0), Is.EqualTo(2));
            Assert.That(timeline.OmittedDuckHolds(1), Is.Zero);
            Assert.That(timeline.DuckHold(0, 0), Is.EqualTo((pause, 1L)));

            timeline.Sample(12d, SfxDropCounts.None);
            Assert.That(timeline.Count, Is.EqualTo(2));
            Assert.That(timeline.DuckHold(1, 0).reason == null, Is.True);
            Assert.That(timeline.OmittedDuckHolds(1), Is.Zero);

            timeline.SetDuckHolds(new[] { pause }, new[] { 2L }, 1);
            timeline.Reset(0);
            timeline.Sample(13d, SfxDropCounts.None);
            Assert.That(timeline.DuckHold(0, 0).reason == null, Is.True);
        }

        [Test]
        public void MusicDeckFadesAndDuckGainStayWithTheirFrames()
        {
            MixMonitorTimeline<int, string> timeline = new(2, deckCount: 2);
            timeline.Reset(0);
            timeline.Sample(1d, SfxDropCounts.None, duckGain: 1f);
            timeline.SetDeck(0, "Cave", 1f);

            timeline.Sample(2d, SfxDropCounts.None, duckGain: 0.4f);
            timeline.SetDeck(0, "Cave", 0.75f);
            timeline.SetDeck(1, "Boss", 0.25f);

            timeline.Interrupt();
            timeline.Sample(3d, SfxDropCounts.None);
            timeline.SetDeck(1, "Boss", 1f);

            Assert.That(timeline.Deck(0, 0), Is.EqualTo(("Cave", 0.75f)));
            Assert.That(timeline.Deck(0, 1), Is.EqualTo(("Boss", 0.25f)));
            Assert.That(timeline.DuckGain(0), Is.EqualTo(0.4f));
            Assert.That(timeline.Deck(1, 0), Is.EqualTo(((string)null, 0f)));
            Assert.That(timeline.Deck(1, 1), Is.EqualTo(("Boss", 1f)));
            Assert.That(timeline.DuckGain(1).HasValue, Is.False);
            Assert.That(timeline.CanJoin(1, 2d), Is.False);

            timeline.Reset(0);
            timeline.Sample(4d, SfxDropCounts.None);
            Assert.That(timeline.Deck(0, 0), Is.EqualTo(((string)null, 0f)));
            Assert.That(timeline.Deck(0, 1), Is.EqualTo(((string)null, 0f)));
            Assert.That(timeline.DuckGain(0).HasValue, Is.False);
        }

        [Test]
        public void NewDecksKeepTheRetainedFramesAfterHistoryWraps()
        {
            MixMonitorTimeline<int, string> timeline = new(2, deckCount: 3);
            timeline.Sample(1d, SfxDropCounts.None);
            timeline.SetDeck(2, "Cave", 1f);
            timeline.Sample(2d, SfxDropCounts.None);
            timeline.SetDeck(2, "Cave", 0.75f);
            timeline.Sample(3d, SfxDropCounts.None);
            timeline.SetDeck(2, "Cave", 0.5f);

            timeline.ResizeDecks(4);
            Assert.That(timeline.Deck(0, 2), Is.EqualTo(("Cave", 0.75f)));
            Assert.That(timeline.Deck(1, 2), Is.EqualTo(("Cave", 0.5f)));
            Assert.That(timeline.Deck(0, 3).track == null, Is.True);
            timeline.SetDeck(3, "Boss", 0.25f);
            timeline.Sample(4d, SfxDropCounts.None);
            Assert.That(timeline.Deck(0, 3), Is.EqualTo(("Boss", 0.25f)));
            Assert.That(timeline.Deck(1, 2).track == null, Is.True);
            timeline.Sample(5d, SfxDropCounts.None);
            Assert.That(timeline.Deck(1, 3).track == null, Is.True);
        }

        [Test]
        public void CurvesJoinOnlyAcrossObservedIntervals()
        {
            MixMonitorTimeline<int, string> timeline = new(3);
            timeline.Sample(1d, SfxDropCounts.None);
            timeline.Sample(1.0625d, SfxDropCounts.None);
            timeline.Sample(2d, SfxDropCounts.None);

            Assert.That(timeline.CanJoin(1, 0.125d), Is.True);
            Assert.That(timeline.CanJoin(2, 0.125d), Is.False);
        }

        [Test]
        public void OldSamplesExpireAndVoiceRowsStayWithTheirFrames()
        {
            MixMonitorTimeline<int, string> timeline = new(2);
            timeline.Reset(2);
            timeline.Sample(1d, SfxDropCounts.None);
            timeline.Sample(2d, SfxDropCounts.None);
            timeline.SetVoice(1, new SfxVoiceState(true, false, true, SfxPriority.Medium, 0f));
            timeline.Sample(3d, SfxDropCounts.None);
            timeline.SetVoice(0, new SfxVoiceState(true, false, false, SfxPriority.High, 1f, isPaused: true));

            Assert.That(timeline.Count, Is.EqualTo(2));
            Assert.That(timeline.Time(0), Is.EqualTo(2d));
            Assert.That(timeline.Time(1), Is.EqualTo(3d));
            Assert.That(timeline.Voice(0, 1).isHeld, Is.True);
            Assert.That(timeline.Voice(1, 0).isPaused, Is.True);
            Assert.That(timeline.Voice(1, 1).isUsable, Is.False);
        }

        [Test]
        public void ClipDetailsStayWithTheSampleAfterAVoiceIsReused()
        {
            MixMonitorTimeline<int, string> timeline = new(2);
            timeline.Reset(1);
            timeline.Sample(1d, SfxDropCounts.None);
            timeline.Sample(2d, SfxDropCounts.None);
            SfxVoiceState playing = new(true, true, false, SfxPriority.Medium, 0f);
            timeline.SetVoice(0, playing, clip: 17, clipSeconds: 0.25f);
            timeline.Sample(3d, SfxDropCounts.None);
            timeline.SetVoice(0, playing, clip: 31, clipSeconds: 0.125f);

            Assert.That(timeline.Clip(0, 0), Is.EqualTo((17, 0.25f)));
            Assert.That(timeline.Clip(1, 0), Is.EqualTo((31, 0.125f)));

            timeline.Sample(4d, SfxDropCounts.None);
            Assert.That(timeline.Clip(1, 0), Is.EqualTo((0, 0f)));

            timeline.Reset(1);
            timeline.Sample(5d, SfxDropCounts.None);
            Assert.That(timeline.Clip(0, 0), Is.EqualTo((0, 0f)));
        }

        [Test]
        public void DropMarkersCountNewDropsAndKeepTheirCountsAfterWraparound()
        {
            MixMonitorTimeline<int, string> timeline = new(2);
            timeline.Reset(0);
            timeline.Sample(1d, new SfxDropCounts(10, 0, 6, 0, 0));
            Assert.That(timeline.Drops(0).Total, Is.Zero);

            timeline.Sample(2d, new SfxDropCounts(13, 0, 7, 0, 0));
            timeline.Sample(3d, new SfxDropCounts(13, 0, 7, 0, 0));

            Assert.That(timeline.Drops(0).notPlayable, Is.EqualTo(3));
            Assert.That(timeline.Drops(0).noVoice, Is.EqualTo(1));
            Assert.That(timeline.Drops(1).Total, Is.Zero);
        }

        [Test]
        public void ResumeLeavesAGapAndStartsANewDropBaseline()
        {
            MixMonitorTimeline<int, string> timeline = new(4);
            timeline.Reset(0);
            timeline.Sample(1d, SfxDropCounts.None);
            timeline.Interrupt();
            timeline.Sample(10d, new SfxDropCounts(3, 0, 0, 0, 0));
            timeline.Sample(11d, new SfxDropCounts(4, 0, 0, 0, 0));

            Assert.That(timeline.StartsSegment(1), Is.True);
            Assert.That(timeline.Drops(1).Total, Is.Zero);
            Assert.That(timeline.StartsSegment(2), Is.False);
            Assert.That(timeline.Drops(2).notPlayable, Is.EqualTo(1));
        }

        [Test]
        public void SamplesOlderThanTheVisibleTimeRangeExpire()
        {
            MixMonitorTimeline<int, string> timeline = new(4);
            timeline.Reset(0);
            timeline.Sample(1d, SfxDropCounts.None);
            timeline.Sample(2d, SfxDropCounts.None);
            timeline.Sample(12d, SfxDropCounts.None);

            Assert.That(timeline.Count, Is.EqualTo(2));
            Assert.That(timeline.Time(0), Is.EqualTo(2d));
        }

        [Test]
        public void ResetClearsTheHistoryAndBaselinesTheNextPlayer()
        {
            MixMonitorTimeline<int, string> timeline = new(2);
            timeline.Reset(2);
            timeline.Sample(1d, new SfxDropCounts(3, 0, 0, 0, 0));
            timeline.SetVoice(0, new SfxVoiceState(true, true, false, SfxPriority.High, 1f));

            timeline.Reset(1);
            Assert.That(timeline.Count, Is.Zero);
            Assert.That(timeline.VoiceCount, Is.EqualTo(1));
            timeline.Sample(2d, new SfxDropCounts(8, 0, 0, 0, 0));
            Assert.That(timeline.Voice(0, 0).isPlaying, Is.False);
            Assert.That(timeline.Drops(0).Total, Is.Zero);
        }
    }
}
