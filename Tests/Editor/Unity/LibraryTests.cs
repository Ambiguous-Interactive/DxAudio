namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System.Text.RegularExpressions;
    using NUnit.Framework;
    using UnityEngine;
    using UnityEngine.TestTools;

    public sealed class LibraryTests
    {
        private static SfxVariant Variant(MadeObjects made)
        {
            return new SfxVariant(Clip(made));
        }

        private static AudioClip Clip(MadeObjects made, float seconds = 0.5f)
        {
            const int Frequency = 8_000;
            int samples = Mathf.Max(1, (int)(seconds * Frequency));
            return made.Track(AudioClip.Create("test clip", samples, 1, Frequency, stream: false));
        }

        private static SfxCueOptions DeriveCueOptions(in SfxCueOptions template, DspChainAsset chain, DspGraphAsset graph)
        {
            return template.WithKey("branch-b").WithPriority(SfxPriority.High).WithVolume(0.9f).WithChain(chain).WithGraph(graph);
        }

        private static MusicTrackOptions DeriveTrackOptions(in MusicTrackOptions template, DspGraphAsset graph)
        {
            return template.WithContext("stealth").WithClipLoadType(MusicClipLoadType.Streaming).WithGraph(graph);
        }

        [TestCase(float.NaN)]
        [TestCase(float.PositiveInfinity)]
        [TestCase(float.NegativeInfinity)]
        public void ANonFiniteOffsetOrLengthPlaysFromTheStart(float invalid)
        {
            using MadeObjects made = new();
            AudioClip clip = Clip(made);
            MusicTrack track = made.Track(MusicTrack.Create(new MusicTrackOptions(clip) { StartTimeSeconds = invalid }));
            SfxVariant take = new(new(clip) { StartTimeSeconds = invalid });
            Assert.That(track.StartTimeSeconds, Is.Zero);
            Assert.That(take.PlaybackStartSeconds, Is.Zero);
            Assert.That(AudioClipStart.Clamped(invalid, 0.2f), Is.Zero);
        }

        [TestCase(1f, 0.6f, 0.6f)]
        [TestCase(1f, 6f, 0.99f)]
        [TestCase(0.005f, 0.1f, 0f)]
        public void FiniteStartsLeaveRoomForAudio(float length, float offset, float expected)
        {
            Assert.That(AudioClipStart.Clamped(length, offset), Is.EqualTo(expected));
        }

        [Test]
        public void ClearingTheLibraryDisconnectsThePoolUntilTheNextAssignment()
        {
            using MadeObjects made = new();
            SfxCue cue = made.Track(SfxCue.Create(new SfxCueOptions(new[] { Variant(made) }) { MinimumIntervalSeconds = 0f }));
            SfxLibrary bank = made.Track(SfxLibrary.Create(new(cue) { VoiceCount = 1 }));
            SfxPlayer player = made.Track(new GameObject("library owner")).AddComponent<SfxPlayer>();
            Assert.That(player.ObservesPoolChanges, Is.False);
            for (int pass = 0; pass < 2; ++pass)
            {
                player.Library = bank;
                Assert.That(player.ObservesPoolChanges, Is.True);
                Assert.That(player.Play(cue), Is.True);
                AudioSource voice = player.GetMonitorSource(0);
                player.Library = null;
                Assert.That(player.ObservesPoolChanges, Is.False);
                Assert.That(player.VoiceCount, Is.Zero);
                Assert.That(voice == null, Is.True);
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void AnAbandonedPoolBuildLeavesNoSubscriptions(bool throws)
        {
            using MadeObjects made = new();
            SfxPlayer player = made.Track(new GameObject("abandoned pool")).AddComponent<SfxPlayer>();
            SfxLibrary bank = made.Track(SfxLibrary.Create(new() { VoiceCount = 1 }));
            player.RandomFactory = seed =>
            {
                if (throws)
                {
                    throw new System.InvalidOperationException();
                }
                player.Library = null;
                return new SfxRandomStream(unchecked((ulong)seed));
            };
            if (throws)
            {
                Assert.Throws<System.InvalidOperationException>(() => player.Library = bank);
            }
            else
            {
                player.Library = bank;
            }

            Assert.That(player.ObservesPoolChanges, Is.False);
            Assert.That(player.VoiceCount, Is.Zero);
            player.RandomFactory = null;
            player.Library = bank;
            Assert.That(player.ObservesPoolChanges, Is.True);
            Assert.That(player.VoiceCount, Is.EqualTo(1));
        }

        [Test]
        public void AnSfxLibraryFindsPlayableCuesByKey()
        {
            using MadeObjects made = new();
            SfxCue step = made.Track(SfxCue.Create(new SfxCueOptions(new[] { Variant(made) }) { Key = "step" }));
            SfxCue silent = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(new()) }) { Key = "silent" }));
            SfxLibrary library = made.Track(SfxLibrary.Create(new(step, silent, null)));

            Assert.That(library.TryGetCue("step", out SfxCue found), Is.True);
            Assert.That(found, Is.SameAs(step));
            Assert.That(library.TryGetCue("silent", out _), Is.False, "a cue with no clip is not listed");
            Assert.That(library.TryGetCue("missing", out _), Is.False);
            Assert.That(library.TryGetCue(" ", out _), Is.False);
        }

        [Test]
        public void AnSfxLibraryWarnsAboutADuplicateKey()
        {
            using MadeObjects made = new();
            SfxCue first = made.Track(SfxCue.Create(new SfxCueOptions(new[] { Variant(made) }) { Key = "step" }));
            SfxCue second = made.Track(SfxCue.Create(new SfxCueOptions(new[] { Variant(made) }) { Key = "step" }));
            SfxLibrary library = made.Track(SfxLibrary.Create(new(first, second)));

            LogAssert.Expect(LogType.Warning, new Regex("share the key 'step'"));
            Assert.That(library.TryGetCue("step", out SfxCue found), Is.True);
            Assert.That(found, Is.SameAs(first), "the first listed wins");
        }

        [Test]
        public void AMusicLibraryFindsTracksByContextAndWarnsAboutUnreachableOnes()
        {
            using MadeObjects made = new();
            MusicTrack town = made.Track(MusicTrack.Create(new MusicTrackOptions(Clip(made)) { Context = "town" }));
            MusicTrack nowhere = made.Track(MusicTrack.Create(new MusicTrackOptions(Clip(made))));
            MusicLibrary library = made.Track(MusicLibrary.Create(new(town, nowhere)));

            LogAssert.Expect(LogType.Warning, new Regex("names no context"));
            Assert.That(library.TryGetTrack("town", out MusicTrack found), Is.True);
            Assert.That(found, Is.SameAs(town));
            Assert.That(library.TryGetTrack("cave", out _), Is.False);
        }

        [Test]
        public void SameMusicComparesWhatIsHeard()
        {
            using MadeObjects made = new();
            AudioClip clip = Clip(made);
            MusicTrack town = made.Track(MusicTrack.Create(new MusicTrackOptions(clip) { Context = "town" }));
            MusicTrack shop = made.Track(MusicTrack.Create(new MusicTrackOptions(clip) { Context = "shop" }));
            MusicTrack quieter = made.Track(MusicTrack.Create(new MusicTrackOptions(clip) { Context = "town", VolumeScale = 0.5f }));

            Assert.That(MusicTrack.SameMusic(town, shop), Is.True, "two contexts sharing a clip keep it playing");
            Assert.That(MusicTrack.SameMusic(town, quieter), Is.False);
            Assert.That(MusicTrack.SameMusic(town, null), Is.False);
            Assert.That(MusicTrack.SameMusic(null, null), Is.True);
        }

        [Test]
        public void ACueClampsItsStartAndIgnoresItForAnEngineLoop()
        {
            using MadeObjects made = new();
            AudioClip clip = Clip(made, seconds: 1f);
            SfxVariant overshoot = new(new(clip) { StartTimeSeconds = 5f });
            SfxCue oneShot = made.Track(SfxCue.Create(new SfxCueOptions(new[] { overshoot })));
            SfxCue loop = made.Track(SfxCue.Create(new SfxCueOptions(new[] { overshoot }) { Loop = true }));

            Assert.That(oneShot.PlaybackStartSecondsFor(overshoot), Is.LessThan(clip.length), "never at or past the end");
            Assert.That(loop.PlaybackStartSecondsFor(overshoot), Is.Zero);
            Assert.That(oneShot.PitchFor(0.5f), Is.EqualTo(1f));
        }

        [Test]
        public void ARejectedPlayLeavesTheSeededTakeAndPitchSequenceIntact()
        {
            const int Seed = 81;
            const float Jitter = 0.08f;
            using MadeObjects made = new();
            SfxVariant[] variants = { Variant(made), new SfxVariant(new()), Variant(made), Variant(made) };
            SfxCue empty = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(new()) })));
            SfxCue cue = made.Track(
                SfxCue.Create(
                    new SfxCueOptions(variants)
                    {
                        Variation = new SfxVariation(false, 0f, 0f, -12f, 0f),
                        MinimumIntervalSeconds = 0f,
                        PitchJitter = Jitter,
                    }
                )
            );
            SfxPlayer player = made.Track(new GameObject("variation player")).AddComponent<SfxPlayer>();
            player.Library = made.Track(SfxLibrary.Create(new(cue) { VoiceCount = 1, DrawSeed = Seed }));
            AudioSource voice = player.GetComponentInChildren<AudioSource>();
            SfxPlaybackResolver preview = new();
            preview.Reset(Seed);
            SfxSelection<SfxCue> legacy = new();
            System.Random originalRandom = new(Seed);
            for (int index = 0; index < 12; ++index)
            {
                Assert.That(player.Play(empty), Is.False);
                Assert.That(preview.TryResolve(empty, out _), Is.False);
                Assert.That(player.Play(cue), Is.True);
                Assert.That(preview.TryResolve(cue, out SfxPlayback play), Is.True);
                Assert.That(legacy.TryNext(cue, 3, (float)originalRandom.NextDouble(), out int take), Is.True);
                Assert.That(cue.TryGetPlayableVariant(take, out SfxVariant expected), Is.True);
                float pitch = 1f + Mathf.Lerp(-Jitter, Jitter, (float)originalRandom.NextDouble());
                Assert.That(voice.clip == expected.Clip, Is.True);
                Assert.That(voice.clip == play.Variant.Clip, Is.True);
                Assert.That(voice.pitch, Is.EqualTo(pitch).Within(0.000001f));
                Assert.That(voice.pitch, Is.EqualTo(play.Pitch));
                Assert.That(voice.volume, Is.EqualTo(play.Volume));
                voice.Stop();
            }
        }

        [Test]
        public void ALoopFollowsTheLeaderWhenItsTakeIsKnown()
        {
            using MadeObjects made = new();
            SfxVariant[] variants = { new(new(Clip(made)) { StartTimeSeconds = 0.1f }), new(new(Clip(made)) { StartTimeSeconds = 0.2f }) };
            SfxCue lead = made.Track(SfxCue.Create(new SfxCueOptions(variants)));
            SfxCue loop = made.Track(SfxCue.Create(new SfxCueOptions(variants) { Loop = true, FollowsTakeOf = lead }));
            SfxPlaybackResolver resolver = new();
            resolver.Reset(81);

            Assert.That(resolver.TryResolve(loop, out SfxPlayback fallback), Is.True);
            Assert.That(fallback.FollowedTake, Is.False);
            Assert.That(resolver.TryResolve(lead, out SfxPlayback leader), Is.True);
            Assert.That(resolver.TryResolve(loop, out SfxPlayback follower), Is.True);
            Assert.That(follower.FollowedTake, Is.True);
            Assert.That(follower.Variant, Is.SameAs(leader.Variant));
            Assert.That(leader.StartSeconds, Is.EqualTo(leader.Variant.StartTimeSeconds));
            Assert.That(follower.StartSeconds, Is.Zero);
        }

        [Test]
        public void InterleavedShuffleCuesKeepTheirOwnTakeCycles()
        {
            using MadeObjects made = new();
            SfxVariant[] variants = { Variant(made), null, Variant(made), Variant(made) };
            SfxVariation shuffle = new() { UseShuffle = true };
            SfxCue first = made.Track(SfxCue.Create(new SfxCueOptions(variants) { Variation = shuffle }));
            SfxCue second = made.Track(SfxCue.Create(new SfxCueOptions(variants) { Variation = shuffle }));
            SfxPlaybackResolver resolver = new();
            resolver.Reset(81);
            Assert.That(resolver.TryResolve(first, out SfxPlayback a), Is.True);
            Assert.That(resolver.TryResolve(second, out SfxPlayback b), Is.True);
            Assert.That(resolver.TryResolve(first, out SfxPlayback c), Is.True);
            Assert.That(resolver.TryResolve(first, out SfxPlayback d), Is.True);
            Assert.That(resolver.TryResolve(second, out SfxPlayback e), Is.True);
            Assert.That(resolver.TryResolve(second, out SfxPlayback f), Is.True);
            SfxVariant[] expected = { variants[0], variants[2], variants[3] };
            Assert.That(new[] { a.Variant, c.Variant, d.Variant }, Is.EquivalentTo(expected));
            Assert.That(new[] { b.Variant, e.Variant, f.Variant }, Is.EquivalentTo(expected));
        }

        [TestCase(0f, false)]
        [TestCase(0f, true)]
        [TestCase(0.125f, false)]
        [TestCase(0.125f, true)]
        public void APlayerCanKeepThePitchAndNextTakeInStepWhenFollowing(float jitter, bool byKey)
        {
            const int Seed = 81;
            using MadeObjects made = new();
            SfxCue leader = made.Track(SfxCue.Create(new SfxCueOptions(new[] { Variant(made), Variant(made) })));
            SfxCue follower = made.Track(
                SfxCue.Create(
                    new SfxCueOptions(new[] { Variant(made), Variant(made) })
                    {
                        Key = "answer",
                        FollowsTakeOf = leader,
                        MinimumIntervalSeconds = 30f,
                        PitchJitter = jitter,
                    }
                )
            );
            SfxCue next = made.Track(SfxCue.Create(new SfxCueOptions(new[] { Variant(made), Variant(made) }) { PitchJitter = 0.125f }));
            SfxLibrary library = made.Track(SfxLibrary.Create(new(leader, follower, next) { VoiceCount = 1, DrawSeed = Seed }));
            SfxPlayer original = made.Track(new GameObject("original")).AddComponent<SfxPlayer>();
            SfxPlayer paired = made.Track(new GameObject("paired")).AddComponent<SfxPlayer>();
            paired.ConsumeTakeDrawOnFollow = true;
            Check(original, false);
            Check(paired, true);

            void Check(SfxPlayer player, bool consume)
            {
                FixedRandom takeAndPitch = new(0.875, 0.125, 0.0, 0.75, 0.25, 0.625);
                FixedRandom level = new(0.5);
                player.Library = library;
                player.RandomFactory = seed => seed == Seed ? takeAndPitch : level;
                Assert.That(player.ConsumeTakeDrawOnFollow, Is.EqualTo(consume));
                AudioSource voice = player.GetComponentInChildren<AudioSource>();
                Assert.That(player.Play(leader), Is.True);
                Assert.That(voice.clip == leader.Variants[1].Clip, Is.True);
                voice.Stop();

                Assert.That(byKey ? player.Play("answer") : player.Play(follower), Is.True);
                Assert.That(voice.clip == follower.Variants[1].Clip, Is.True);
                Assert.That(voice.pitch, Is.EqualTo(consume ? 1f + jitter * 0.5f : 1f - jitter));
                voice.Stop();
                Assert.That(player.Play(follower), Is.False);
                Assert.That(player.DropCounts.throttled, Is.EqualTo(1));
                Assert.That(takeAndPitch.Draws, Is.EqualTo(consume ? 4 : 3));
                Assert.That(level.Draws, Is.EqualTo(2));

                Assert.That(player.Play(next), Is.True);
                Assert.That(voice.clip == next.Variants[consume ? 0 : 1].Clip, Is.True);
                Assert.That(voice.pitch, Is.EqualTo(consume ? 1.03125f : 0.9375f));
                Assert.That(takeAndPitch.Draws, Is.EqualTo(consume ? 6 : 5));
                Assert.That(level.Draws, Is.EqualTo(3));
                player.StopAll();
                Assert.That(player.ConsumeTakeDrawOnFollow, Is.EqualTo(consume));
                Assert.That(player.Play(leader), Is.True);
                voice.Stop();
                int before = takeAndPitch.Draws;
                Assert.That(player.Play(follower, SfxPlayOptions.Default.WithVariantIndex(0)), Is.True);
                Assert.That(voice.clip == follower.Variants[0].Clip, Is.True);
                Assert.That(takeAndPitch.Draws, Is.EqualTo(before + 1));
            }
        }

        [Test]
        public void AnExtraTakeDrawLeavesTheLevelAndBrightnessStreamsAlone()
        {
            using MadeObjects made = new();
            SfxCue leader = made.Track(SfxCue.Create(new SfxCueOptions(new[] { Variant(made) })));
            SfxVariation variation = new(false, 0f, 0f, -6f, 0f)
            {
                UseLowPass = true,
                MinimumLowPassHertz = 2_000f,
                MaximumLowPassHertz = 8_000f,
            };
            SfxCue follower = made.Track(SfxCue.Create(new SfxCueOptions(new[] { Variant(made) }) { FollowsTakeOf = leader, Variation = variation }));
            SfxPlaybackResolver original = new();
            SfxPlaybackResolver paired = new() { ConsumeTakeDrawOnFollow = true };
            original.Reset(81);
            paired.Reset(81);
            Assert.That(paired.ConsumeTakeDrawOnFollow, Is.True);
            Assert.That(original.TryResolve(leader, out _), Is.True);
            Assert.That(paired.TryResolve(leader, out _), Is.True);
            for (int index = 0; index < 3; ++index)
            {
                Assert.That(original.TryResolve(follower, out SfxPlayback expected), Is.True);
                Assert.That(paired.TryResolve(follower, out SfxPlayback actual), Is.True);
                Assert.That(actual.FollowedTake, Is.True);
                Assert.That(actual.LevelDecibels, Is.EqualTo(expected.LevelDecibels));
                Assert.That(actual.LowPassHertz, Is.EqualTo(expected.LowPassHertz));
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void FollowingAValidTakeRestartsTheFallbackShuffle(bool consume)
        {
            const int Seed = 81;
            using MadeObjects made = new();
            SfxVariant[] variants = { Variant(made), Variant(made), Variant(made), Variant(made) };
            SfxVariation shuffle = new() { UseShuffle = true };
            SfxCue leader = made.Track(SfxCue.Create(new SfxCueOptions(variants)));
            SfxCue follower = made.Track(SfxCue.Create(new SfxCueOptions(new[] { variants[0], variants[1], variants[2] }) { Variation = shuffle, FollowsTakeOf = leader }));
            SfxPlaybackResolver resolver = new() { ConsumeTakeDrawOnFollow = consume };
            FixedRandom takeAndPitch = new(0.99);
            resolver.SetSeed(Seed, seed => seed == Seed ? takeAndPitch : new FixedRandom(0.99));
            Assert.That(resolver.TryResolve(follower, out SfxPlayback fallback), Is.True);
            Assert.That(fallback.FollowedTake, Is.False);
            Assert.That(takeAndPitch.Draws, Is.EqualTo(2), "The leader has not played yet.");
            Assert.That(resolver.TryResolve(leader, out _), Is.True);
            Assert.That(resolver.TryResolve(leader, out SfxPlayback matched), Is.True);
            Assert.That(resolver.TryResolve(follower, out SfxPlayback followed), Is.True);
            Assert.That(followed.FollowedTake, Is.True);
            Assert.That(followed.Variant, Is.SameAs(matched.Variant));
            Assert.That(takeAndPitch.Draws, Is.EqualTo(consume ? 8 : 7));

            Assert.That(resolver.TryResolve(leader, out _), Is.True);
            int before = takeAndPitch.Draws;
            Assert.That(resolver.TryResolve(follower, out SfxPlayback next), Is.True);
            Assert.That(next.FollowedTake, Is.False);
            Assert.That(next.Variant, Is.Not.SameAs(followed.Variant));
            Assert.That(takeAndPitch.Draws, Is.EqualTo(before + 2), "The follower has too few takes.");
            Assert.That(resolver.TryResolve(follower, out SfxPlayback second), Is.True);
            Assert.That(resolver.TryResolve(follower, out SfxPlayback third), Is.True);
            Assert.That(new[] { next.Variant, second.Variant, third.Variant }, Is.EquivalentTo(follower.Variants));
        }

        [Test]
        public void AReusedVoiceAppliesTakeGainAndClearsThePreviousCutoff()
        {
            using MadeObjects made = new();
            AudioClip clip = Clip(made);
            SfxVariant take = new(new(clip) { AttenuationDecibels = -6f });
            SfxVariation variation = new(true, 0f, 0f, -3f, -3f)
            {
                UseLowPass = true,
                MinimumLowPassHertz = 2_000f,
                MaximumLowPassHertz = 2_000f,
            };
            SfxCue low = made.Track(
                SfxCue.Create(
                    new SfxCueOptions(new[] { take })
                    {
                        Variation = variation,
                        MinimumIntervalSeconds = 0f,
                        Volume = 0.5f,
                    }
                )
            );
            SfxCue dry = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(clip) }) { MinimumIntervalSeconds = 0f }));
            SfxPlayer player = made.Track(new GameObject("cue player")).AddComponent<SfxPlayer>();
            player.Library = made.Track(SfxLibrary.Create(new(low, dry) { VoiceCount = 1 }));
            AudioSource voice = player.GetComponentInChildren<AudioSource>();
            AudioFilterHost host = voice.GetComponent<AudioFilterHost>();
            host.enabled = false;

            Assert.That(player.Play(low), Is.True);
            Assert.That(voice.volume, Is.EqualTo(0.1774067f).Within(0.000001f));
            float[] impulse = { 1f, 0f, 0f, 0f };
            host.ProcessBuffer(impulse, 1);
            Assert.That(impulse[0], Is.InRange(0.001f, 0.1f));
            voice.Stop();

            Assert.That(player.Play(dry), Is.True);
            Assert.That(voice.volume, Is.EqualTo(1f));
            float[] dryImpulse = { 1f, 0f, 0f, 0f };
            host.ProcessBuffer(dryImpulse, 1);
            Assert.That(dryImpulse, Is.EqualTo(new[] { 1f, 0f, 0f, 0f }));
            voice.Stop();
        }

        [Test]
        public void OldCueAndTakeDataKeepTheirPlaybackDefaults()
        {
            using MadeObjects made = new();
            SfxCue cue = made.Track(ScriptableObject.CreateInstance<SfxCue>());
            JsonUtility.FromJsonOverwrite("{\"_pitchJitter\":0.08,\"_variation\":{\"UsePitchCents\":false}}", cue);
            SfxVariant take = JsonUtility.FromJson<SfxVariant>("{\"_startTimeSeconds\":0.125}");
            Assert.That(cue.Variation.UseShuffle, Is.False);
            Assert.That(cue.Variation.UseLowPass, Is.False);
            Assert.That(cue.PitchFor(0f), Is.EqualTo(0.92f));
            Assert.That(take.StartTimeSeconds, Is.EqualTo(0.125f));
            Assert.That(take.Gain, Is.EqualTo(1f));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void APlayerUsesIndependentInjectedStreamsForPlayback(bool lowPass)
        {
            const int Seed = 81;
            using MadeObjects made = new();
            SfxVariation variation = new(true, -1200f, 1200f, -6f, 0f)
            {
                UseLowPass = lowPass,
                MinimumLowPassHertz = 2_000f,
                MaximumLowPassHertz = 8_000f,
            };
            SfxCue cue = made.Track(SfxCue.Create(new SfxCueOptions(new[] { Variant(made), Variant(made) }) { Variation = variation }));
            SfxPlayer player = made.Track(new GameObject("variation player")).AddComponent<SfxPlayer>();
            FixedRandom takeAndPitch = new(0.75);
            FixedRandom level = new(0.0);
            player.RandomFactory = seed => seed == Seed ? takeAndPitch : level;
            player.Library = made.Track(SfxLibrary.Create(new(cue) { VoiceCount = 1, DrawSeed = Seed }));

            Assert.That(player.Play(cue), Is.True);
            AudioSource voice = player.GetComponentInChildren<AudioSource>();
            Assert.That(voice.clip == cue.Variants[1].Clip, Is.True);
            Assert.That(voice.pitch, Is.EqualTo(1.414214f).Within(0.000001f));
            Assert.That(voice.volume, Is.EqualTo(0.501187f).Within(0.000001f));
            Assert.That(takeAndPitch.Draws, Is.EqualTo(2));
            Assert.That(level.Draws, Is.EqualTo(1));
            Assert.That(player.Play(cue), Is.False);
            Assert.That(takeAndPitch.Draws, Is.EqualTo(2));
            Assert.That(level.Draws, Is.EqualTo(1));
        }

        [Test]
        public void SfxCueOptionsBuildCuesWithTheirDefaultsAndExplicitValues()
        {
            using MadeObjects made = new();
            SfxCueOptions zeroOptions = new();
            SfxCue fromZero = made.Track(SfxCue.Create(in zeroOptions));
            SfxCueOptions defaultOptions = SfxCueOptions.Default;
            SfxCue fromDefault = made.Track(SfxCue.Create(in defaultOptions));

            foreach (SfxCue candidate in new[] { fromZero, fromDefault })
            {
                Assert.That(candidate.Key == null, Is.True);
                Assert.That(candidate.Variants.Count, Is.Zero);
                Assert.That(candidate.Priority, Is.EqualTo(SfxPriority.Medium));
                Assert.That(candidate.MinimumIntervalSeconds, Is.EqualTo(0.05f));
                Assert.That(candidate.IsLooping, Is.False);
                Assert.That(candidate.Volume, Is.EqualTo(1f));
                Assert.That(candidate.PitchJitter, Is.Zero);
                Assert.That(candidate.Variation, Is.EqualTo(new SfxVariation()));
                Assert.That(candidate.SpatialBlend, Is.Zero);
                Assert.That(candidate.FalloffStartUnits, Is.EqualTo(10f));
                Assert.That(candidate.FalloffEndUnits, Is.EqualTo(40f));
                Assert.That(candidate.IsHeardCentred, Is.False);
                Assert.That(candidate.FollowsTakeOf == null, Is.True);
                Assert.That(candidate.IgnoresListenerPause, Is.False);
                Assert.That(candidate.MixerGroupOverride == null, Is.True);
                Assert.That(candidate.Chain == null, Is.True);
                Assert.That(candidate.Graph == null, Is.True);
            }

            // Explicit zero values must override non-zero defaults.
            SfxCueOptions explicitZero = new()
            {
                Volume = 0f,
                MinimumIntervalSeconds = 0f,
                FalloffStartUnits = 0f,
                FalloffEndUnits = 0f,
            };
            SfxCue silentZero = made.Track(SfxCue.Create(in explicitZero));
            Assert.That(silentZero.Volume, Is.Zero);
            Assert.That(silentZero.MinimumIntervalSeconds, Is.Zero);
            Assert.That(silentZero.FalloffStartUnits, Is.Zero);
            Assert.That(silentZero.FalloffEndUnits, Is.Zero);

            SfxVariant[] variants = { Variant(made), Variant(made) };
            SfxCue leader = made.Track(SfxCue.Create(new SfxCueOptions(new[] { Variant(made) }) { Key = "leader" }));
            DspChainAsset chain = made.Track(DspChainAsset.Create(new(made.Track(DspLimiterAsset.Create(DspLimiterOptions.Default)))));
            DspGraphAsset graph = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[] { new DspGraphNode("in", null), new DspGraphNode("out", null) },
                        Edges = new[] { new DspGraphEdge("in", "out") },
                        InputNode = "in",
                        OutputNode = "out",
                    }
                )
            );
            SfxVariation variation = new(true, -120f, 180f, -6f, -1f)
            {
                UseShuffle = true,
                UseLowPass = true,
                MinimumLowPassHertz = 3_000f,
                MaximumLowPassHertz = 9_000f,
            };

            SfxCueOptions fullOptions = new(variants)
            {
                Key = "full-cue",
                Priority = SfxPriority.High,
                MinimumIntervalSeconds = 0.25f,
                Loop = true,
                Volume = 0.65f,
                PitchJitter = 0.15f,
                Variation = variation,
                SpatialBlend = 1.5f,
                FalloffStartUnits = -4f,
                FalloffEndUnits = 55f,
                HeardCentred = true,
                FollowsTakeOf = leader,
                IgnoresListenerPause = true,
                MixerGroupOverride = null,
                Chain = chain,
                Graph = graph,
            };
            SfxCue fromFullOptions = made.Track(SfxCue.Create(in fullOptions));

            Assert.That(fromFullOptions.Key, Is.EqualTo("full-cue"));
            Assert.That(fromFullOptions.Variants.Count, Is.EqualTo(2));
            Assert.That(fromFullOptions.Variants[0].Clip == variants[0].Clip, Is.True);
            Assert.That(fromFullOptions.Variants[1].Clip == variants[1].Clip, Is.True);
            Assert.That(fromFullOptions.Priority, Is.EqualTo(SfxPriority.High));
            Assert.That(fromFullOptions.MinimumIntervalSeconds, Is.EqualTo(0.25f));
            Assert.That(fromFullOptions.IsLooping, Is.True);
            Assert.That(fromFullOptions.Volume, Is.EqualTo(0.65f));
            Assert.That(fromFullOptions.PitchJitter, Is.EqualTo(0.15f));
            Assert.That(fromFullOptions.Variation, Is.EqualTo(variation));
            Assert.That(fromFullOptions.SpatialBlend, Is.EqualTo(1f));
            Assert.That(fromFullOptions.FalloffStartUnits, Is.Zero);
            Assert.That(fromFullOptions.FalloffEndUnits, Is.EqualTo(55f));
            Assert.That(fromFullOptions.IsHeardCentred, Is.True);
            Assert.That(fromFullOptions.FollowsTakeOf == leader, Is.True);
            Assert.That(fromFullOptions.IgnoresListenerPause, Is.True);
            Assert.That(fromFullOptions.MixerGroupOverride == null, Is.True);
            Assert.That(fromFullOptions.Chain == chain, Is.True);
            Assert.That(fromFullOptions.Graph == graph, Is.True);

            SfxCueOptions explicitDefault = new()
            {
                Priority = SfxPriority.Medium,
                MinimumIntervalSeconds = 0.05f,
                Volume = 1f,
                FalloffStartUnits = 10f,
                FalloffEndUnits = 40f,
            };
            Assert.That(zeroOptions, Is.EqualTo(defaultOptions));
            Assert.That(zeroOptions, Is.EqualTo(explicitDefault));
            Assert.That(zeroOptions.GetHashCode(), Is.EqualTo(explicitDefault.GetHashCode()));
            Assert.That(zeroOptions, Is.Not.EqualTo(explicitZero));
        }

        [Test]
        public void MusicTrackOptionsBuildTracksWithTheirDefaultsAndExplicitValues()
        {
            using MadeObjects made = new();
            MusicTrackOptions zeroOptions = new();
            MusicTrack fromZero = made.Track(MusicTrack.Create(in zeroOptions));
            MusicTrackOptions defaultOptions = MusicTrackOptions.Default;
            MusicTrack fromDefault = made.Track(MusicTrack.Create(in defaultOptions));

            foreach (MusicTrack candidate in new[] { fromZero, fromDefault })
            {
                Assert.That(candidate.Clip == null, Is.True);
                Assert.That(candidate.Context == null, Is.True);
                Assert.That(candidate.Loop, Is.True);
                Assert.That(candidate.VolumeScale, Is.EqualTo(1f));
                Assert.That(candidate.StartTimeSeconds, Is.Zero);
                Assert.That(candidate.ClipLoadType, Is.EqualTo(MusicClipLoadType.Auto));
                Assert.That(candidate.Chain == null, Is.True);
                Assert.That(candidate.Graph == null, Is.True);
            }

            // Explicit false and zero values must override non-zero defaults.
            AudioClip clip = Clip(made, seconds: 1f);
            MusicTrackOptions explicitZero = new(clip) { Loop = false, VolumeScale = 0f };
            MusicTrack nonLoopingSilent = made.Track(MusicTrack.Create(in explicitZero));
            Assert.That(nonLoopingSilent.Loop, Is.False);
            Assert.That(nonLoopingSilent.VolumeScale, Is.Zero);
            Assert.That(nonLoopingSilent.ClipLoadType, Is.EqualTo(MusicClipLoadType.Auto));

            DspChainAsset chain = made.Track(DspChainAsset.Create(new(made.Track(DspLimiterAsset.Create(DspLimiterOptions.Default)))));
            DspGraphAsset graph = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[] { new DspGraphNode("in", null), new DspGraphNode("out", null) },
                        Edges = new[] { new DspGraphEdge("in", "out") },
                        InputNode = "in",
                        OutputNode = "out",
                    }
                )
            );

            MusicTrackOptions fullOptions = new(clip)
            {
                Context = "boss",
                Loop = false,
                VolumeScale = 1.5f,
                StartTimeSeconds = 0.25f,
                ClipLoadType = MusicClipLoadType.Streaming,
                Chain = chain,
                Graph = graph,
            };
            MusicTrack fromFullOptions = made.Track(MusicTrack.Create(in fullOptions));

            Assert.That(fromFullOptions.Clip == clip, Is.True);
            Assert.That(fromFullOptions.Context, Is.EqualTo("boss"));
            Assert.That(fromFullOptions.Loop, Is.False);
            Assert.That(fromFullOptions.VolumeScale, Is.EqualTo(1f), "a volume scale above one clamps to one");
            Assert.That(fromFullOptions.StartTimeSeconds, Is.EqualTo(0.25f));
            Assert.That(fromFullOptions.ClipLoadType, Is.EqualTo(MusicClipLoadType.Streaming));
            Assert.That(fromFullOptions.Chain == chain, Is.True);
            Assert.That(fromFullOptions.Graph == graph, Is.True);

            MusicTrackOptions negativeStart = new(clip) { StartTimeSeconds = -5f, VolumeScale = -0.5f };
            MusicTrack clamped = made.Track(MusicTrack.Create(in negativeStart));
            Assert.That(clamped.StartTimeSeconds, Is.Zero);
            Assert.That(clamped.VolumeScale, Is.Zero);

            MusicTrackOptions explicitDefault = new()
            {
                Loop = true,
                VolumeScale = 1f,
                ClipLoadType = MusicClipLoadType.Auto,
            };
            Assert.That(zeroOptions, Is.EqualTo(defaultOptions));
            Assert.That(zeroOptions, Is.EqualTo(explicitDefault));
            Assert.That(zeroOptions.GetHashCode(), Is.EqualTo(explicitDefault.GetHashCode()));
            Assert.That(zeroOptions, Is.Not.EqualTo(explicitZero));
        }

        [Test]
        public void SfxCueOptionsFluentBuildersMatchInitializersAndDoNotMutateTemplate()
        {
            using MadeObjects made = new();
            SfxVariant[] variants = { Variant(made), Variant(made) };
            SfxVariant[] otherVariants = { Variant(made) };
            SfxCue leader = made.Track(SfxCue.Create(new SfxCueOptions(new[] { Variant(made) }) { Key = "leader" }));
            DspChainAsset chain = made.Track(DspChainAsset.Create(new(made.Track(DspLimiterAsset.Create(DspLimiterOptions.Default)))));
            DspGraphAsset graph = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[] { new DspGraphNode("in", null), new DspGraphNode("out", null) },
                        Edges = new[] { new DspGraphEdge("in", "out") },
                        InputNode = "in",
                        OutputNode = "out",
                    }
                )
            );
            SfxVariation variation = new(true, -120f, 180f, -6f, -1f)
            {
                UseShuffle = true,
                UseLowPass = true,
                MinimumLowPassHertz = 3_000f,
                MaximumLowPassHertz = 9_000f,
            };

            SfxCueOptions initializerFull = new(variants)
            {
                Key = "full-cue",
                Priority = SfxPriority.High,
                MinimumIntervalSeconds = 0.25f,
                Loop = true,
                Volume = 0.65f,
                PitchJitter = 0.15f,
                Variation = variation,
                SpatialBlend = 1.5f,
                FalloffStartUnits = -4f,
                FalloffEndUnits = 55f,
                HeardCentred = true,
                FollowsTakeOf = leader,
                IgnoresListenerPause = true,
                MixerGroupOverride = null,
                Chain = chain,
                Graph = graph,
            };

            SfxCueOptions fluentFull = SfxCueOptions
                .Default.WithVariants(variants)
                .WithKey("full-cue")
                .WithPriority(SfxPriority.High)
                .WithMinimumIntervalSeconds(0.25f)
                .WithLoop()
                .WithVolume(0.65f)
                .WithPitchJitter(0.15f)
                .WithVariation(in variation)
                .WithSpatialBlend(1.5f)
                .WithFalloffStartUnits(-4f)
                .WithFalloffEndUnits(55f)
                .WithHeardCentred()
                .WithFollowsTakeOf(leader)
                .WithIgnoresListenerPause()
                .WithMixerGroupOverride(null)
                .WithChain(chain)
                .WithGraph(graph);

            Assert.That(fluentFull, Is.EqualTo(initializerFull));
            Assert.That(fluentFull.GetHashCode(), Is.EqualTo(initializerFull.GetHashCode()));

            SfxCue fromFluent = made.Track(SfxCue.Create(in fluentFull));
            Assert.That(fromFluent.Key, Is.EqualTo("full-cue"));
            Assert.That(fromFluent.Variants.Count, Is.EqualTo(2));
            Assert.That(fromFluent.Variants[0].Clip == variants[0].Clip, Is.True);
            Assert.That(fromFluent.Variants[1].Clip == variants[1].Clip, Is.True);
            Assert.That(fromFluent.Priority, Is.EqualTo(SfxPriority.High));
            Assert.That(fromFluent.MinimumIntervalSeconds, Is.EqualTo(0.25f));
            Assert.That(fromFluent.IsLooping, Is.True);
            Assert.That(fromFluent.Volume, Is.EqualTo(0.65f));
            Assert.That(fromFluent.PitchJitter, Is.EqualTo(0.15f));
            Assert.That(fromFluent.Variation, Is.EqualTo(variation));
            Assert.That(fromFluent.SpatialBlend, Is.EqualTo(1f));
            Assert.That(fromFluent.FalloffStartUnits, Is.Zero);
            Assert.That(fromFluent.FalloffEndUnits, Is.EqualTo(55f));
            Assert.That(fromFluent.IsHeardCentred, Is.True);
            Assert.That(fromFluent.FollowsTakeOf == leader, Is.True);
            Assert.That(fromFluent.IgnoresListenerPause, Is.True);
            Assert.That(fromFluent.MixerGroupOverride == null, Is.True);
            Assert.That(fromFluent.Chain == chain, Is.True);
            Assert.That(fromFluent.Graph == graph, Is.True);

            // Explicit zero and false fluent overrides must replace non-zero defaults.
            SfxCueOptions explicitZero = SfxCueOptions
                .Default.WithPriority(SfxPriority.Low)
                .WithMinimumIntervalSeconds(0f)
                .WithLoop(false)
                .WithVolume(0f)
                .WithFalloffStartUnits(0f)
                .WithFalloffEndUnits(0f)
                .WithHeardCentred(false)
                .WithIgnoresListenerPause(false);
            SfxCue silentZero = made.Track(SfxCue.Create(in explicitZero));
            Assert.That(silentZero.Priority, Is.EqualTo(SfxPriority.Low));
            Assert.That(silentZero.MinimumIntervalSeconds, Is.Zero);
            Assert.That(silentZero.IsLooping, Is.False);
            Assert.That(silentZero.Volume, Is.Zero);
            Assert.That(silentZero.FalloffStartUnits, Is.Zero);
            Assert.That(silentZero.FalloffEndUnits, Is.Zero);
            Assert.That(silentZero.IsHeardCentred, Is.False);
            Assert.That(silentZero.IgnoresListenerPause, Is.False);

            SfxCueOptions explicitDefault = SfxCueOptions
                .Default.WithPriority(SfxPriority.Medium)
                .WithMinimumIntervalSeconds(SfxCue.DefaultMinimumIntervalSeconds)
                .WithVolume(1f)
                .WithFalloffStartUnits(SfxCue.DefaultFalloffStartUnits)
                .WithFalloffEndUnits(SfxCue.DefaultFalloffEndUnits);
            Assert.That(explicitDefault, Is.EqualTo(SfxCueOptions.Default));
            Assert.That(explicitDefault.GetHashCode(), Is.EqualTo(SfxCueOptions.Default.GetHashCode()));

            // Fluent chaining and object initializers compose cleanly and never mutate a shared template.
            SfxCueOptions template = new SfxCueOptions(variants) { Key = "base", Volume = 0.5f }
                .WithPriority(SfxPriority.Low)
                .WithLoop()
                .WithHeardCentred()
                .WithIgnoresListenerPause();

            SfxCueOptions branchA = template.WithVariants(otherVariants).WithKey("branch-a").WithVolume(0f).WithLoop(false).WithHeardCentred(false).WithIgnoresListenerPause(false);

            SfxCueOptions branchB = DeriveCueOptions(in template, chain, graph);

            Assert.That(ReferenceEquals(template.Variants, variants), Is.True);
            Assert.That(template.Key, Is.EqualTo("base"));
            Assert.That(template.Volume, Is.EqualTo(0.5f));
            Assert.That(template.Priority, Is.EqualTo(SfxPriority.Low));
            Assert.That(template.Loop, Is.True);
            Assert.That(template.HeardCentred, Is.True);
            Assert.That(template.IgnoresListenerPause, Is.True);
            Assert.That(template.Chain == null, Is.True);
            Assert.That(template.Graph == null, Is.True);

            Assert.That(ReferenceEquals(branchA.Variants, otherVariants), Is.True);
            Assert.That(branchA.Key, Is.EqualTo("branch-a"));
            Assert.That(branchA.Volume, Is.Zero);
            Assert.That(branchA.Priority, Is.EqualTo(SfxPriority.Low));
            Assert.That(branchA.Loop, Is.False);
            Assert.That(branchA.HeardCentred, Is.False);
            Assert.That(branchA.IgnoresListenerPause, Is.False);

            Assert.That(ReferenceEquals(branchB.Variants, variants), Is.True);
            Assert.That(branchB.Key, Is.EqualTo("branch-b"));
            Assert.That(branchB.Priority, Is.EqualTo(SfxPriority.High));
            Assert.That(branchB.Volume, Is.EqualTo(0.9f));
            Assert.That(branchB.Loop, Is.True);
            Assert.That(branchB.Chain == chain, Is.True);
            Assert.That(branchB.Graph == graph, Is.True);

            SfxCue inlineCue = made.Track(SfxCue.Create(new SfxCueOptions(variants).WithKey("inline").WithVolume(0.4f).WithLoop(true)));
            Assert.That(inlineCue.Key, Is.EqualTo("inline"));
            Assert.That(inlineCue.Volume, Is.EqualTo(0.4f));
            Assert.That(inlineCue.IsLooping, Is.True);
        }

        [Test]
        public void MusicTrackOptionsFluentBuildersMatchInitializersAndDoNotMutateTemplate()
        {
            using MadeObjects made = new();
            AudioClip clip = Clip(made, seconds: 1f);
            AudioClip otherClip = Clip(made, seconds: 2f);
            DspChainAsset chain = made.Track(DspChainAsset.Create(new(made.Track(DspLimiterAsset.Create(DspLimiterOptions.Default)))));
            DspGraphAsset graph = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[] { new DspGraphNode("in", null), new DspGraphNode("out", null) },
                        Edges = new[] { new DspGraphEdge("in", "out") },
                        InputNode = "in",
                        OutputNode = "out",
                    }
                )
            );

            MusicTrackOptions initializerFull = new(clip)
            {
                Context = "boss",
                Loop = false,
                VolumeScale = 1.5f,
                StartTimeSeconds = 0.25f,
                ClipLoadType = MusicClipLoadType.Streaming,
                Chain = chain,
                Graph = graph,
            };
            MusicTrackOptions fluentFull = MusicTrackOptions
                .Default.WithClip(clip)
                .WithContext("boss")
                .WithLoop(false)
                .WithVolumeScale(1.5f)
                .WithStartTimeSeconds(0.25f)
                .WithClipLoadType(MusicClipLoadType.Streaming)
                .WithChain(chain)
                .WithGraph(graph);

            Assert.That(fluentFull, Is.EqualTo(initializerFull));
            Assert.That(fluentFull.GetHashCode(), Is.EqualTo(initializerFull.GetHashCode()));

            MusicTrack fromFluent = made.Track(MusicTrack.Create(in fluentFull));
            MusicTrack fromInitializer = made.Track(MusicTrack.Create(in initializerFull));
            Assert.That(MusicTrack.SameMusic(fromFluent, fromInitializer), Is.True);
            Assert.That(fromFluent.Clip == clip, Is.True);
            Assert.That(fromFluent.Context, Is.EqualTo("boss"));
            Assert.That(fromFluent.Loop, Is.False);
            Assert.That(fromFluent.VolumeScale, Is.EqualTo(1f));
            Assert.That(fromFluent.StartTimeSeconds, Is.EqualTo(0.25f));
            Assert.That(fromFluent.ClipLoadType, Is.EqualTo(MusicClipLoadType.Streaming));
            Assert.That(fromFluent.Chain == chain, Is.True);
            Assert.That(fromFluent.Graph == graph, Is.True);

            // Explicit false and zero fluent overrides must replace non-zero defaults.
            MusicTrackOptions explicitZero = new MusicTrackOptions(clip).WithLoop(false).WithVolumeScale(0f).WithClipLoadType(MusicClipLoadType.DecompressOnLoad);
            MusicTrack nonLoopingSilent = made.Track(MusicTrack.Create(in explicitZero));
            Assert.That(nonLoopingSilent.Loop, Is.False);
            Assert.That(nonLoopingSilent.VolumeScale, Is.Zero);
            Assert.That(nonLoopingSilent.ClipLoadType, Is.EqualTo(MusicClipLoadType.DecompressOnLoad));

            MusicTrackOptions reenabledLoop = explicitZero.WithLoop();
            Assert.That(reenabledLoop.Loop, Is.True);
            Assert.That(explicitZero.Loop, Is.False);

            MusicTrackOptions explicitDefault = MusicTrackOptions.Default.WithLoop().WithVolumeScale(1f).WithClipLoadType(MusicClipLoadType.Auto);
            Assert.That(explicitDefault, Is.EqualTo(MusicTrackOptions.Default));
            Assert.That(explicitDefault.GetHashCode(), Is.EqualTo(MusicTrackOptions.Default.GetHashCode()));

            // Fluent chaining and object initializers compose cleanly and never mutate a shared template.
            MusicTrackOptions template = new MusicTrackOptions(clip) { Context = "explore", VolumeScale = 0.7f }
                .WithLoop(false)
                .WithStartTimeSeconds(0.1f);

            MusicTrackOptions branchA = template.WithClip(otherClip).WithContext("combat").WithLoop().WithVolumeScale(0f).WithChain(chain);

            MusicTrackOptions branchB = DeriveTrackOptions(in template, graph);

            Assert.That(template.Clip == clip, Is.True);
            Assert.That(template.Context, Is.EqualTo("explore"));
            Assert.That(template.VolumeScale, Is.EqualTo(0.7f));
            Assert.That(template.Loop, Is.False);
            Assert.That(template.StartTimeSeconds, Is.EqualTo(0.1f));
            Assert.That(template.ClipLoadType, Is.EqualTo(MusicClipLoadType.Auto));
            Assert.That(template.Chain == null, Is.True);
            Assert.That(template.Graph == null, Is.True);

            Assert.That(branchA.Clip == otherClip, Is.True);
            Assert.That(branchA.Context, Is.EqualTo("combat"));
            Assert.That(branchA.Loop, Is.True);
            Assert.That(branchA.VolumeScale, Is.Zero);
            Assert.That(branchA.StartTimeSeconds, Is.EqualTo(0.1f));
            Assert.That(branchA.Chain == chain, Is.True);
            Assert.That(branchA.Graph == null, Is.True);

            Assert.That(branchB.Clip == clip, Is.True);
            Assert.That(branchB.Context, Is.EqualTo("stealth"));
            Assert.That(branchB.Loop, Is.False);
            Assert.That(branchB.VolumeScale, Is.EqualTo(0.7f));
            Assert.That(branchB.ClipLoadType, Is.EqualTo(MusicClipLoadType.Streaming));
            Assert.That(branchB.Graph == graph, Is.True);

            MusicTrack inlineTrack = made.Track(MusicTrack.Create(new MusicTrackOptions(clip).WithContext("inline").WithLoop(false).WithVolumeScale(0.25f)));
            Assert.That(inlineTrack.Context, Is.EqualTo("inline"));
            Assert.That(inlineTrack.Loop, Is.False);
            Assert.That(inlineTrack.VolumeScale, Is.EqualTo(0.25f));
        }

        private sealed class FixedRandom : ISfxRandom
        {
            internal int Draws { get; private set; }
            private readonly double[] _values;

            internal FixedRandom(params double[] values)
            {
                _values = values;
            }

            public double NextDouble()
            {
                return _values[Draws++ % _values.Length];
            }
        }
    }
}
