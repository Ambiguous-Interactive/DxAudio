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

        [TestCase(float.NaN)]
        [TestCase(float.PositiveInfinity)]
        [TestCase(float.NegativeInfinity)]
        public void ANonFiniteOffsetOrLengthPlaysFromTheStart(float invalid)
        {
            using MadeObjects made = new();
            AudioClip clip = Clip(made);
            MusicTrack track = made.Track(MusicTrack.Create(clip, startTimeSeconds: invalid));
            SfxVariant take = new(clip, invalid);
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
        public void AnSfxLibraryFindsPlayableCuesByKey()
        {
            using MadeObjects made = new();
            SfxCue step = made.Track(SfxCue.Create(new[] { Variant(made) }, key: "step"));
            SfxCue silent = made.Track(SfxCue.Create(new[] { new SfxVariant() }, key: "silent"));
            SfxLibrary library = made.Track(SfxLibrary.Create(new[] { step, silent, null }));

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
            SfxCue first = made.Track(SfxCue.Create(new[] { Variant(made) }, key: "step"));
            SfxCue second = made.Track(SfxCue.Create(new[] { Variant(made) }, key: "step"));
            SfxLibrary library = made.Track(SfxLibrary.Create(new[] { first, second }));

            LogAssert.Expect(LogType.Warning, new Regex("share the key 'step'"));
            Assert.That(library.TryGetCue("step", out SfxCue found), Is.True);
            Assert.That(found, Is.SameAs(first), "the first listed wins");
        }

        [Test]
        public void AMusicLibraryFindsTracksByContextAndWarnsAboutUnreachableOnes()
        {
            using MadeObjects made = new();
            MusicTrack town = made.Track(MusicTrack.Create(Clip(made), context: "town"));
            MusicTrack nowhere = made.Track(MusicTrack.Create(Clip(made)));
            MusicLibrary library = made.Track(MusicLibrary.Create(new[] { town, nowhere }));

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
            MusicTrack town = made.Track(MusicTrack.Create(clip, context: "town"));
            MusicTrack shop = made.Track(MusicTrack.Create(clip, context: "shop"));
            MusicTrack quieter = made.Track(MusicTrack.Create(clip, context: "town", volumeScale: 0.5f));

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
            SfxVariant overshoot = new(clip, startTimeSeconds: 5f);
            SfxCue oneShot = made.Track(SfxCue.Create(new[] { overshoot }));
            SfxCue loop = made.Track(SfxCue.Create(new[] { overshoot }, loop: true));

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
            SfxVariant[] variants = { Variant(made), new SfxVariant(), Variant(made), Variant(made) };
            SfxCue empty = made.Track(SfxCue.Create(new[] { new SfxVariant() }));
            SfxCue cue = made.Track(SfxCue.CreateWithVariation(variants, new SfxVariation(false, 0f, 0f, -12f, 0f), pitchJitter: Jitter, minimumIntervalSeconds: 0f));
            SfxPlayer player = made.Track(new GameObject("variation player")).AddComponent<SfxPlayer>();
            player.Library = made.Track(SfxLibrary.Create(new[] { cue }, voiceCount: 1, drawSeed: Seed));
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
            SfxVariant[] variants = { new(Clip(made), 0.1f), new(Clip(made), 0.2f) };
            SfxCue lead = made.Track(SfxCue.Create(variants));
            SfxCue loop = made.Track(SfxCue.Create(variants, loop: true, followsTakeOf: lead));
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
            SfxCue first = made.Track(SfxCue.CreateWithVariation(variants, shuffle));
            SfxCue second = made.Track(SfxCue.CreateWithVariation(variants, shuffle));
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

        [Test]
        public void FollowingAValidTakeRestartsTheFallbackShuffle()
        {
            using MadeObjects made = new();
            SfxVariant[] variants = { Variant(made), Variant(made), Variant(made), Variant(made) };
            SfxVariation shuffle = new() { UseShuffle = true };
            SfxCue leader = made.Track(SfxCue.Create(variants));
            SfxCue follower = made.Track(SfxCue.CreateWithVariation(new[] { variants[0], variants[1], variants[2] }, shuffle, followsTakeOf: leader));
            SfxPlaybackResolver resolver = new();
            resolver.SetSeed(81, _ => new FixedRandom(0.99));
            Assert.That(resolver.TryResolve(follower, out SfxPlayback fallback), Is.True);
            Assert.That(fallback.FollowedTake, Is.False);
            Assert.That(resolver.TryResolve(leader, out _), Is.True);
            Assert.That(resolver.TryResolve(leader, out SfxPlayback matched), Is.True);
            Assert.That(resolver.TryResolve(follower, out SfxPlayback followed), Is.True);
            Assert.That(followed.FollowedTake, Is.True);
            Assert.That(followed.Variant, Is.SameAs(matched.Variant));

            Assert.That(resolver.TryResolve(leader, out _), Is.True);
            Assert.That(resolver.TryResolve(follower, out SfxPlayback next), Is.True);
            Assert.That(next.FollowedTake, Is.False);
            Assert.That(next.Variant, Is.Not.SameAs(followed.Variant));
        }

        [Test]
        public void AReusedVoiceAppliesTakeGainAndClearsThePreviousCutoff()
        {
            using MadeObjects made = new();
            AudioClip clip = Clip(made);
            SfxVariant take = new(clip, 0f, -6f);
            SfxVariation variation = new(true, 0f, 0f, -3f, -3f)
            {
                UseLowPass = true,
                MinimumLowPassHertz = 2_000f,
                MaximumLowPassHertz = 2_000f,
            };
            SfxCue low = made.Track(SfxCue.CreateWithVariation(new[] { take }, variation, minimumIntervalSeconds: 0f, volume: 0.5f));
            SfxCue dry = made.Track(SfxCue.Create(new[] { new SfxVariant(clip) }, minimumIntervalSeconds: 0f));
            SfxPlayer player = made.Track(new GameObject("cue player")).AddComponent<SfxPlayer>();
            player.Library = made.Track(SfxLibrary.Create(new[] { low, dry }, voiceCount: 1));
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
            SfxCue cue = made.Track(SfxCue.CreateWithVariation(new[] { Variant(made), Variant(made) }, variation));
            SfxPlayer player = made.Track(new GameObject("variation player")).AddComponent<SfxPlayer>();
            FixedRandom takeAndPitch = new(0.75);
            FixedRandom level = new(0.0);
            player.RandomFactory = seed => seed == Seed ? takeAndPitch : level;
            player.Library = made.Track(SfxLibrary.Create(new[] { cue }, voiceCount: 1, drawSeed: Seed));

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
        public void SfxCueOptionsMatchesLegacyFactoriesAndDefaults()
        {
            using MadeObjects made = new();
            SfxCue legacyDefault = made.Track(SfxCue.Create(null));
            SfxCueOptions zeroOptions = new();
            SfxCue fromZero = made.Track(SfxCue.Create(in zeroOptions));
            SfxCueOptions defaultOptions = SfxCueOptions.Default;
            SfxCue fromDefault = made.Track(SfxCue.Create(in defaultOptions));

            foreach (SfxCue candidate in new[] { fromZero, fromDefault })
            {
                Assert.That(candidate.Key, Is.EqualTo(legacyDefault.Key));
                Assert.That(candidate.Variants.Count, Is.EqualTo(legacyDefault.Variants.Count));
                Assert.That(candidate.Priority, Is.EqualTo(legacyDefault.Priority));
                Assert.That(candidate.MinimumIntervalSeconds, Is.EqualTo(legacyDefault.MinimumIntervalSeconds));
                Assert.That(candidate.IsLooping, Is.EqualTo(legacyDefault.IsLooping));
                Assert.That(candidate.Volume, Is.EqualTo(legacyDefault.Volume));
                Assert.That(candidate.PitchJitter, Is.EqualTo(legacyDefault.PitchJitter));
                Assert.That(candidate.Variation, Is.EqualTo(legacyDefault.Variation));
                Assert.That(candidate.SpatialBlend, Is.EqualTo(legacyDefault.SpatialBlend));
                Assert.That(candidate.FalloffStartUnits, Is.EqualTo(legacyDefault.FalloffStartUnits));
                Assert.That(candidate.FalloffEndUnits, Is.EqualTo(legacyDefault.FalloffEndUnits));
                Assert.That(candidate.IsHeardCentred, Is.EqualTo(legacyDefault.IsHeardCentred));
                Assert.That(candidate.FollowsTakeOf == legacyDefault.FollowsTakeOf, Is.True);
                Assert.That(candidate.IgnoresListenerPause, Is.EqualTo(legacyDefault.IgnoresListenerPause));
                Assert.That(candidate.MixerGroupOverride == legacyDefault.MixerGroupOverride, Is.True);
                Assert.That(candidate.Chain == legacyDefault.Chain, Is.True);
                Assert.That(candidate.Graph == legacyDefault.Graph, Is.True);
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
            SfxCue leader = made.Track(SfxCue.Create(new[] { Variant(made) }, key: "leader"));
            DspChainAsset chain = made.Track(DspChainAsset.Create(new[] { made.Track(DspLimiterAsset.Create()) }));
            DspGraphAsset graph = made.Track(
                DspGraphAsset.Create(new[] { new DspGraphNode("in", null), new DspGraphNode("out", null) }, new[] { new DspGraphEdge("in", "out") }, "in", "out")
            );
            SfxVariation variation = new(true, -120f, 180f, -6f, -1f)
            {
                UseShuffle = true,
                UseLowPass = true,
                MinimumLowPassHertz = 3_000f,
                MaximumLowPassHertz = 9_000f,
            };

            SfxCue legacyFull = made.Track(
                SfxCue.CreateWithVariation(
                    variants,
                    variation,
                    key: "full-cue",
                    priority: SfxPriority.High,
                    minimumIntervalSeconds: 0.25f,
                    loop: true,
                    volume: 0.65f,
                    pitchJitter: 0.15f,
                    spatialBlend: 1.5f,
                    falloffStartUnits: -4f,
                    falloffEndUnits: 55f,
                    heardCentred: true,
                    followsTakeOf: leader,
                    ignoresListenerPause: true,
                    mixerGroupOverride: null,
                    chain: chain,
                    graph: graph
                )
            );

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

            Assert.That(fromFullOptions.Key, Is.EqualTo(legacyFull.Key));
            Assert.That(fromFullOptions.Variants.Count, Is.EqualTo(legacyFull.Variants.Count));
            Assert.That(fromFullOptions.Variants[0].Clip == legacyFull.Variants[0].Clip, Is.True);
            Assert.That(fromFullOptions.Variants[1].Clip == legacyFull.Variants[1].Clip, Is.True);
            Assert.That(fromFullOptions.Priority, Is.EqualTo(legacyFull.Priority));
            Assert.That(fromFullOptions.MinimumIntervalSeconds, Is.EqualTo(legacyFull.MinimumIntervalSeconds));
            Assert.That(fromFullOptions.IsLooping, Is.EqualTo(legacyFull.IsLooping));
            Assert.That(fromFullOptions.Volume, Is.EqualTo(legacyFull.Volume));
            Assert.That(fromFullOptions.PitchJitter, Is.EqualTo(legacyFull.PitchJitter));
            Assert.That(fromFullOptions.Variation, Is.EqualTo(legacyFull.Variation));
            Assert.That(fromFullOptions.SpatialBlend, Is.EqualTo(1f));
            Assert.That(fromFullOptions.SpatialBlend, Is.EqualTo(legacyFull.SpatialBlend));
            Assert.That(fromFullOptions.FalloffStartUnits, Is.Zero);
            Assert.That(fromFullOptions.FalloffStartUnits, Is.EqualTo(legacyFull.FalloffStartUnits));
            Assert.That(fromFullOptions.FalloffEndUnits, Is.EqualTo(legacyFull.FalloffEndUnits));
            Assert.That(fromFullOptions.IsHeardCentred, Is.EqualTo(legacyFull.IsHeardCentred));
            Assert.That(fromFullOptions.FollowsTakeOf == legacyFull.FollowsTakeOf, Is.True);
            Assert.That(fromFullOptions.IgnoresListenerPause, Is.EqualTo(legacyFull.IgnoresListenerPause));
            Assert.That(fromFullOptions.MixerGroupOverride == legacyFull.MixerGroupOverride, Is.True);
            Assert.That(fromFullOptions.Chain == legacyFull.Chain, Is.True);
            Assert.That(fromFullOptions.Graph == legacyFull.Graph, Is.True);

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
        public void MusicTrackOptionsMatchesLegacyFactoriesAndDefaults()
        {
            using MadeObjects made = new();
            MusicTrack legacyDefault = made.Track(MusicTrack.Create(null));
            MusicTrackOptions zeroOptions = new();
            MusicTrack fromZero = made.Track(MusicTrack.Create(in zeroOptions));
            MusicTrackOptions defaultOptions = MusicTrackOptions.Default;
            MusicTrack fromDefault = made.Track(MusicTrack.Create(in defaultOptions));

            foreach (MusicTrack candidate in new[] { fromZero, fromDefault })
            {
                Assert.That(candidate.Clip == legacyDefault.Clip, Is.True);
                Assert.That(candidate.Context, Is.EqualTo(legacyDefault.Context));
                Assert.That(candidate.Loop, Is.True);
                Assert.That(candidate.Loop, Is.EqualTo(legacyDefault.Loop));
                Assert.That(candidate.VolumeScale, Is.EqualTo(1f));
                Assert.That(candidate.VolumeScale, Is.EqualTo(legacyDefault.VolumeScale));
                Assert.That(candidate.StartTimeSeconds, Is.Zero);
                Assert.That(candidate.ClipLoadType, Is.EqualTo(MusicClipLoadType.Auto));
                Assert.That(candidate.ClipLoadType, Is.EqualTo(legacyDefault.ClipLoadType));
                Assert.That(candidate.Chain == legacyDefault.Chain, Is.True);
                Assert.That(candidate.Graph == legacyDefault.Graph, Is.True);
            }

            // Explicit false and zero values must override non-zero defaults.
            AudioClip clip = Clip(made, seconds: 1f);
            MusicTrackOptions explicitZero = new(clip) { Loop = false, VolumeScale = 0f };
            MusicTrack nonLoopingSilent = made.Track(MusicTrack.Create(in explicitZero));
            Assert.That(nonLoopingSilent.Loop, Is.False);
            Assert.That(nonLoopingSilent.VolumeScale, Is.Zero);
            Assert.That(nonLoopingSilent.ClipLoadType, Is.EqualTo(MusicClipLoadType.Auto));

            DspChainAsset chain = made.Track(DspChainAsset.Create(new[] { made.Track(DspLimiterAsset.Create()) }));
            DspGraphAsset graph = made.Track(
                DspGraphAsset.Create(new[] { new DspGraphNode("in", null), new DspGraphNode("out", null) }, new[] { new DspGraphEdge("in", "out") }, "in", "out")
            );

            MusicTrack legacyFull = made.Track(
                MusicTrack.CreateWithGraph(
                    clip,
                    graph,
                    context: "boss",
                    loop: false,
                    volumeScale: 1.5f,
                    startTimeSeconds: 0.25f,
                    clipLoadType: MusicClipLoadType.Streaming,
                    chain: chain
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

            Assert.That(MusicTrack.SameMusic(fromFullOptions, legacyFull), Is.True);
            Assert.That(fromFullOptions.Context, Is.EqualTo(legacyFull.Context));
            Assert.That(fromFullOptions.Loop, Is.EqualTo(legacyFull.Loop));
            Assert.That(fromFullOptions.VolumeScale, Is.EqualTo(1f));
            Assert.That(fromFullOptions.VolumeScale, Is.EqualTo(legacyFull.VolumeScale));
            Assert.That(fromFullOptions.StartTimeSeconds, Is.EqualTo(legacyFull.StartTimeSeconds));
            Assert.That(fromFullOptions.ClipLoadType, Is.EqualTo(legacyFull.ClipLoadType));
            Assert.That(fromFullOptions.Chain == legacyFull.Chain, Is.True);
            Assert.That(fromFullOptions.Graph == legacyFull.Graph, Is.True);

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

        private sealed class FixedRandom : ISfxRandom
        {
            internal int Draws { get; private set; }
            private readonly double _value;

            internal FixedRandom(double value)
            {
                _value = value;
            }

            public double NextDouble()
            {
                ++Draws;
                return _value;
            }
        }
    }
}
