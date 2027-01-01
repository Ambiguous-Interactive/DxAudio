namespace WallstopStudios.DxAudio.Tests
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.IO;
    using System.IO.Compression;
    using System.Text;

    /*
        Single source of truth for the cross-platform tier fixtures (#191, queue item A10).
        Tier 1 fixtures pin bit-exact decisions (random streams, take selection, throttle and priority,
        factory vibe selections, graph JSON text, bake hashes, WAV byte order, and NaN guards).
        Tier 2 fixtures pin rendered audio and AudioMath sweeps by exact length, exact bit-identity hash
        (so every non-bit-exact fixture is named), and per-sample bound (2^-20 everywhere, with A17/A18's
        wider editor bound only on #if UNITY_EDITOR for float-feedback paths).
    */
    internal static class CrossPlatformFixtureCatalog
    {
        internal const ulong Seed = 0xA7A7UL;
        internal const int NodeSampleRate = 48_000;
        internal const int NodeChannels = 2;
        internal const int NodeBlockFrames = 256;
        internal const int NodeCallFrames = 240;
        internal const int StandardNodeFrames = 480;
        internal const int ChorusNodeFrames = 1_440;
        internal const int ReverbNodeFrames = 2_400;
        internal const int DrumLoopSampleRate = 12_000;
        internal const int DrumLoopChannels = 1;
        internal const float DrumLoopBpm = 600f;
        internal const int AudioMathSweepCount = 256;

        // 2^-20 (~9.53674316e-7, -120 dBFS): accepted Tier 2 cross-host sample bound (#191).
        internal const float TierTwoBound = 1f / 1_048_576f;

        // 2^-18 (~3.81469727e-6): A17/A18 editor bound for float-feedback paths under Mono -O=-float32.
        internal const float EditorFloatFeedbackBound = 4f / 1_048_576f;

        private const ulong FnvOffsetBasis = 0xCBF29CE484222325UL;
        private const ulong FnvPrime = 0x00000100000001B3UL;

        internal static readonly string[] TierOneIds =
        {
            "tier1.random-streams",
            "tier1.take-selection",
            "tier1.throttle-and-priority",
            "tier1.vibe.lofi",
            "tier1.vibe.atmospheric",
            "tier1.vibe.dark",
            "tier1.graph-json.drum-pattern",
            "tier1.graph-json.composite",
            "tier1.graph-json.schema",
            "tier1.bake-hashes",
            "tier1.wav.edge-pcm16",
            "tier1.wav.edge-pcm24",
            "tier1.wav.stereo-pcm16",
            "tier1.wav.stereo-pcm24",
            "tier1.attenuation-nan-guard",
        };

        internal static readonly TierTwoSpec[] TierTwoSpecs = BuildTierTwoSpecs();

        internal static float ResolveBound(in TierTwoSpec spec)
        {
#if UNITY_EDITOR
            return spec.HasEditorFloatFeedback ? EditorFloatFeedbackBound : TierTwoBound;
#else
            return TierTwoBound;
#endif
        }

        internal static TierOneOutcome RunTierOne(string id)
        {
            switch (id)
            {
                case "tier1.random-streams":
                    return RunRandomStreams();
                case "tier1.take-selection":
                    return RunTakeSelection();
                case "tier1.throttle-and-priority":
                    return RunThrottleAndPriority();
                case "tier1.vibe.lofi":
                    return RunFactoryVibeDecision(DspFactoryVibes.CreateLofi());
                case "tier1.vibe.atmospheric":
                    return RunFactoryVibeDecision(DspFactoryVibes.CreateAtmospheric());
                case "tier1.vibe.dark":
                    return RunFactoryVibeDecision(DspFactoryVibes.CreateDark());
                case "tier1.graph-json.drum-pattern":
                    return RunDrumPatternGraphJson();
                case "tier1.graph-json.composite":
                    return RunCompositeGraphJson();
                case "tier1.graph-json.schema":
                    return RunSchemaJson();
                case "tier1.bake-hashes":
                    return RunBakeHashes();
                case "tier1.wav.edge-pcm16":
                    return RunEdgeWav(DspWavBitDepth.Pcm16);
                case "tier1.wav.edge-pcm24":
                    return RunEdgeWav(DspWavBitDepth.Pcm24);
                case "tier1.wav.stereo-pcm16":
                    return RunDeterministicStereoWav(DspWavBitDepth.Pcm16);
                case "tier1.wav.stereo-pcm24":
                    return RunDeterministicStereoWav(DspWavBitDepth.Pcm24);
                case "tier1.attenuation-nan-guard":
                    return RunAttenuationNanGuard();
                default:
                    throw new ArgumentOutOfRangeException(nameof(id), id, "Unknown Tier 1 fixture.");
            }
        }

        internal static float[] RenderTierTwo(string id)
        {
            if (string.Equals(id, "source.resonator-bank.leaving-mode", StringComparison.Ordinal))
            {
                return RenderResonatorBankLeavingModeFixture();
            }

            if (string.Equals(id, "effect.limiter.true-peak", StringComparison.Ordinal))
            {
                return RenderEffectFixture("effect.limiter", true);
            }

            if (string.Equals(id, "sink.native-live-ring", StringComparison.Ordinal))
            {
                return RenderNativeLiveRingFixture();
            }

            if (string.Equals(id, "loop.drum-pattern", StringComparison.Ordinal))
            {
                return RenderDrumLoopFixture();
            }

            if (string.Equals(id, "math.linear-to-db", StringComparison.Ordinal))
            {
                return RenderAudioMathLinearToDb();
            }

            if (string.Equals(id, "math.db-to-linear", StringComparison.Ordinal))
            {
                return RenderAudioMathDbToLinear();
            }

            if (string.Equals(id, "math.one-pole", StringComparison.Ordinal))
            {
                return RenderAudioMathOnePole();
            }

            if (id.StartsWith("source.", StringComparison.Ordinal))
            {
                return RenderSourceFixture(id);
            }

            if (id.StartsWith("effect.", StringComparison.Ordinal))
            {
                return RenderEffectFixture(id, false);
            }

            throw new ArgumentOutOfRangeException(nameof(id), id, "Unknown Tier 2 fixture.");
        }

        internal static ulong HashFloatBits(float[] samples)
        {
            ulong hash = FnvOffsetBasis;
            foreach (float sample in samples)
            {
                uint bits = unchecked((uint)BitConverter.SingleToInt32Bits(sample));
                unchecked
                {
                    hash ^= bits & 0xFFU;
                    hash *= FnvPrime;
                    hash ^= (bits >> 8) & 0xFFU;
                    hash *= FnvPrime;
                    hash ^= (bits >> 16) & 0xFFU;
                    hash *= FnvPrime;
                    hash ^= (bits >> 24) & 0xFFU;
                    hash *= FnvPrime;
                }
            }

            return hash;
        }

        internal static TierTwoEvaluation EvaluateTierTwo(string id, float[] actual, float[] expected, ulong expectedHash, float bound)
        {
            ulong actualHash = HashFloatBits(actual);
            int actualLength = actual.Length;
            int expectedLength = expected.Length;
            if (actualLength != expectedLength)
            {
                return new TierTwoEvaluation(id, actualLength, expectedLength, actualHash, expectedHash, bound, float.PositiveInfinity, actualLength, 0, false);
            }

            float maxDiff = 0f;
            int diffCount = 0;
            int worstIndex = -1;
            bool hasNonFinite = false;
            for (int index = 0; index < actualLength; ++index)
            {
                float a = actual[index];
                float b = expected[index];
                if (!AudioMath.IsFinite(a) || !AudioMath.IsFinite(b))
                {
                    if (!hasNonFinite)
                    {
                        worstIndex = index;
                    }

                    hasNonFinite = true;
                    maxDiff = float.PositiveInfinity;
                    ++diffCount;
                    continue;
                }

                if (BitConverter.SingleToInt32Bits(a) != BitConverter.SingleToInt32Bits(b))
                {
                    ++diffCount;
                    float diff = Math.Abs(a - b);
                    if (!hasNonFinite && (worstIndex < 0 || maxDiff < diff))
                    {
                        maxDiff = diff;
                        worstIndex = index;
                    }
                }
            }

            return new TierTwoEvaluation(id, actualLength, expectedLength, actualHash, expectedHash, bound, maxDiff, diffCount, worstIndex, hasNonFinite);
        }

        internal static string FormatNonBitExactReport(IReadOnlyList<TierTwoEvaluation> evaluations)
        {
            StringBuilder builder = new();
            int nonExactCount = 0;
            int totalCount = evaluations.Count;
            for (int index = 0; index < totalCount; ++index)
            {
                if (!evaluations[index].IsBitExact)
                {
                    ++nonExactCount;
                }
            }

            builder.Append(
                string.Format(CultureInfo.InvariantCulture, "CrossPlatformTier2: {0}/{1} bit-exact, {2} non-bit-exact.", totalCount - nonExactCount, totalCount, nonExactCount)
            );
            if (nonExactCount == 0)
            {
                builder.Append(" Non-bit-exact fixtures: none.");
                return builder.ToString();
            }

            builder.Append(" Non-bit-exact fixtures:");
            for (int index = 0; index < totalCount; ++index)
            {
                TierTwoEvaluation item = evaluations[index];
                if (item.IsBitExact)
                {
                    continue;
                }

                builder.Append(
                    string.Format(
                        CultureInfo.InvariantCulture,
                        "\n  - {0}: hash={1:x16} (ref={2:x16}) diff={3}/{4} maxDiff={5:e3} bound={6:e3}",
                        item.Id,
                        item.ActualHash,
                        item.ExpectedHash,
                        item.DiffSampleCount,
                        item.ActualLength,
                        item.MaxDifference,
                        item.Bound
                    )
                );
            }

            return builder.ToString();
        }

        internal static byte[] EncodeReferenceBlob(IReadOnlyList<float[]> fixtureSamples, IReadOnlyList<int> channelsList)
        {
            using MemoryStream raw = new();
            int fixtureCount = fixtureSamples.Count;
            WriteInt32(raw, fixtureCount);
            for (int index = 0; index < fixtureCount; ++index)
            {
                float[] samples = fixtureSamples[index];
                int sampleLength = samples.Length;
                int channels = channelsList[index];
                WriteInt32(raw, sampleLength);
                bool duplicateStereo = channels == 2 && AreStereoChannelsIdentical(samples);
                raw.WriteByte(duplicateStereo ? (byte)1 : (byte)0);

                float[] stored;
                if (duplicateStereo)
                {
                    int frames = sampleLength / 2;
                    stored = new float[frames];
                    for (int frame = 0; frame < frames; ++frame)
                    {
                        stored[frame] = samples[frame * 2];
                    }
                }
                else if (channels == 2)
                {
                    int frames = sampleLength / 2;
                    stored = new float[sampleLength];
                    for (int frame = 0; frame < frames; ++frame)
                    {
                        stored[frame] = samples[frame * 2];
                        stored[frames + frame] = samples[(frame * 2) + 1];
                    }
                }
                else
                {
                    stored = samples;
                }

                WriteShuffledFloats(raw, stored);
            }

            byte[] uncompressed = raw.ToArray();
            using MemoryStream compressed = new();
            using (DeflateStream deflate = new(compressed, CompressionLevel.Optimal, leaveOpen: true))
            {
                deflate.Write(uncompressed, 0, uncompressed.Length);
            }

            return compressed.ToArray();
        }

        internal static float[][] DecodeReferenceBlob(string base64, IReadOnlyList<TierTwoSpec> specs)
        {
            byte[] compressed = Convert.FromBase64String(base64);
            using MemoryStream input = new(compressed);
            using DeflateStream deflate = new(input, CompressionMode.Decompress);
            using MemoryStream raw = new();
            deflate.CopyTo(raw);
            byte[] data = raw.ToArray();

            int offset = 0;
            int fixtureCount = ReadInt32(data, ref offset);
            if (fixtureCount != specs.Count)
            {
                throw new InvalidOperationException($"Reference blob contains {fixtureCount} fixture(s), expected {specs.Count}.");
            }

            float[][] decoded = new float[fixtureCount][];
            for (int index = 0; index < fixtureCount; ++index)
            {
                int sampleCount = ReadInt32(data, ref offset);
                bool duplicateStereo = data[offset] != 0;
                ++offset;
                int channels = specs[index].Channels;
                if (duplicateStereo)
                {
                    int frames = sampleCount / 2;
                    float[] mono = ReadShuffledFloats(data, ref offset, frames);
                    float[] stereo = new float[sampleCount];
                    for (int frame = 0; frame < frames; ++frame)
                    {
                        float value = mono[frame];
                        stereo[frame * 2] = value;
                        stereo[(frame * 2) + 1] = value;
                    }

                    decoded[index] = stereo;
                }
                else if (channels == 2)
                {
                    int frames = sampleCount / 2;
                    float[] planar = ReadShuffledFloats(data, ref offset, sampleCount);
                    float[] stereo = new float[sampleCount];
                    for (int frame = 0; frame < frames; ++frame)
                    {
                        stereo[frame * 2] = planar[frame];
                        stereo[(frame * 2) + 1] = planar[frames + frame];
                    }

                    decoded[index] = stereo;
                }
                else
                {
                    decoded[index] = ReadShuffledFloats(data, ref offset, sampleCount);
                }
            }

            return decoded;
        }

        private static TierTwoSpec[] BuildTierTwoSpecs()
        {
            List<TierTwoSpec> list = new();
            IReadOnlyList<DspNodeDescriptor> sources = DspNodeRegistry.SourceNodes;
            for (int index = 0; index < sources.Count; ++index)
            {
                list.Add(new TierTwoSpec(sources[index].TypeId, NodeChannels, false));
            }

            IReadOnlyList<DspNodeDescriptor> effects = DspNodeRegistry.EffectNodes;
            for (int index = 0; index < effects.Count; ++index)
            {
                string typeId = effects[index].TypeId;
                bool editorFeedback =
                    string.Equals(typeId, "effect.phaser", StringComparison.Ordinal)
                    || string.Equals(typeId, "effect.delay", StringComparison.Ordinal)
                    || string.Equals(typeId, "effect.reverb", StringComparison.Ordinal);
                list.Add(new TierTwoSpec(typeId, NodeChannels, editorFeedback));
            }

            list.Add(new TierTwoSpec("source.resonator-bank.leaving-mode", NodeChannels, false));
            list.Add(new TierTwoSpec("effect.limiter.true-peak", NodeChannels, false));
            list.Add(new TierTwoSpec("sink.native-live-ring", NodeChannels, false));
            list.Add(new TierTwoSpec("loop.drum-pattern", DrumLoopChannels, true));
            list.Add(new TierTwoSpec("math.linear-to-db", 1, false));
            list.Add(new TierTwoSpec("math.db-to-linear", 1, false));
            list.Add(new TierTwoSpec("math.one-pole", 1, false));
            return list.ToArray();
        }

        private static TierOneOutcome RunRandomStreams()
        {
            DspBakeHash hash = DspBakeHash.Create();
            SfxXoshiro256StarStar rng = new(Seed);
            for (int index = 0; index < 32; ++index)
            {
                hash.AddUInt64(rng.NextUInt64());
                hash.AddDouble(rng.NextDouble());
            }

            RandomStreamState saved = rng.Capture();
            rng.Reset(Seed ^ 0x5555UL);
            for (int index = 0; index < 8; ++index)
            {
                hash.AddUInt64(rng.NextUInt64());
            }

            rng.Restore(in saved);
            hash.AddUInt64(rng.NextUInt64());

            SfxRandomStream stream = SfxRandomStream.ForNode(Seed, "drums/hat", 3UL);
            for (int index = 0; index < 8; ++index)
            {
                hash.AddDouble(stream.NextDouble());
                hash.AddSingle(stream.NextFloat(-2f, 3.5f));
                hash.AddBool(stream.NextBoolSparing(0.35d));
            }

            ISfxRandomStream forked = stream.Fork();
            hash.AddDouble(forked.NextDouble());
            hash.AddUInt64(SfxRandomSeeds.Mix64(Seed));
            hash.AddUInt64(SfxRandomSeeds.Fnv1a64("drums/hat"));
            hash.AddUInt64(SfxRandomSeeds.Derive(Seed, 17UL, 42UL));
            hash.AddUInt64(SfxRandomSeeds.NodeSeed(Seed, "voice/osc", 5UL));
            return new TierOneOutcome("tier1.random-streams", hash.Value, 102);
        }

        private static TierOneOutcome RunTakeSelection()
        {
            DspBakeHash hash = DspBakeHash.Create();
            SfxXoshiro256StarStar rng = new(Seed ^ 0x1111UL);
            SfxSelection<string> selection = new();
            int steps = 0;
            for (int draw = 0; draw < 48; ++draw)
            {
                string key = (draw % 3) == 0 ? "step" : ((draw % 3) == 1 ? "pickup" : "solo");
                int count = (draw % 3) == 0 ? (draw < 30 ? 5 : 2) : ((draw % 3) == 1 ? 3 : 1);
                float unit = (float)rng.NextDouble();
                bool ok = selection.TryNext(key, count, unit, out int picked);
                hash.AddBool(ok);
                hash.AddInt32(picked);
                ++steps;
            }

            hash.AddBool(selection.TryFollow("reply", "step", 5, out int followed));
            hash.AddInt32(followed);
            selection.Forget("step");
            hash.AddBool(selection.TryNext("step", 4, 0.25f, out int afterForget));
            hash.AddInt32(afterForget);
            selection.Clear();
            hash.AddBool(selection.TryFollow("reply", "pickup", 3, out int afterClear));
            hash.AddInt32(afterClear);
            steps += 3;

            int[] bagCounts = { 1, 2, 3, 5, 17 };
            foreach (int count in bagCounts)
            {
                SfxShuffleBag bag = new();
                bag.Reserve(count);
                int previous = -1;
                for (int draw = 0; draw < count * 3; ++draw)
                {
                    int version = draw < count ? 1 : 2;
                    int next = bag.Next(count, version, previous, (float)rng.NextDouble());
                    hash.AddInt32(next);
                    previous = next;
                    ++steps;
                }
            }

            return new TierOneOutcome("tier1.take-selection", hash.Value, steps);
        }

        private static TierOneOutcome RunThrottleAndPriority()
        {
            DspBakeHash hash = DspBakeHash.Create();
            int checks = 0;
            SfxThrottle<string> throttle = new();

            double[] doubleTimes = { 1_000_000d, 1_000_000.005d, 1_000_000.009d, 1_000_000.01d, 1_000_000.015d, 1_000_000.02d };
            foreach (double time in doubleTimes)
            {
                hash.AddBool(throttle.IsReady("step", time, 0.01d));
                hash.AddBool(throttle.TryBegin("step", time, 0.01d));
                checks += 2;
            }

            // Use binary-exact float timestamps so the legacy float overload does not sit on a Mono -O=-float32 decimal rounding boundary.
            hash.AddBool(throttle.TryBegin("legacy", 0.25f, 0.125f));
            hash.AddBool(throttle.IsReady("legacy", 0.375f, 0.125f));
            hash.AddBool(throttle.IsReady("legacy", 0.3125f, 0.125f));
            hash.AddBool(throttle.TryBegin("zero", 10d, 0d));
            hash.AddBool(throttle.TryBegin("zero", 10d, 0d));
            throttle.Forget("step");
            hash.AddBool(throttle.IsReady("step", 1_000_000.011d, 0.01d));
            throttle.Clear();
            hash.AddBool(throttle.IsReady("legacy", 0.3125f, 0.125f));
            checks += 7;

            SfxVoiceState[] poolA =
            {
                new SfxVoiceState(true, true, false, SfxPriority.High, 1f),
                SfxVoiceState.Idle,
                new SfxVoiceState(true, true, true, SfxPriority.Low, 0.5f),
                SfxVoiceState.Idle,
            };
            SfxVoiceState[] poolB =
            {
                new SfxVoiceState(true, true, false, SfxPriority.Medium, 5f),
                new SfxVoiceState(true, true, false, SfxPriority.Low, 4f),
                new SfxVoiceState(true, true, false, SfxPriority.Low, 2f),
                new SfxVoiceState(true, true, true, SfxPriority.Low, 0.1f),
            };
            SfxVoiceState[] poolC =
            {
                new SfxVoiceState(false, false, false, SfxPriority.Low, 0f),
                new SfxVoiceState(true, false, false, SfxPriority.High, 3f, isPaused: true),
                new SfxVoiceState(true, true, false, SfxPriority.High, 1f),
            };

            SfxVoiceState[][] pools = { poolA, poolB, poolC };
            SfxPriority[] priorities = { SfxPriority.Low, SfxPriority.Medium, SfxPriority.High };
            foreach (SfxVoiceState[] pool in pools)
            {
                foreach (SfxPriority priority in priorities)
                {
                    for (int rr = 0; rr < 4; ++rr)
                    {
                        bool chosen = SfxVoiceArbiter.TryChoose(pool, priority, rr, out int slot, out bool interrupts);
                        hash.AddBool(chosen);
                        hash.AddInt32(slot);
                        hash.AddBool(interrupts);
                        ++checks;
                    }
                }
            }

            return new TierOneOutcome("tier1.throttle-and-priority", hash.Value, checks);
        }

        private static TierOneOutcome RunFactoryVibeDecision(DspVibeDefinition vibe)
        {
            if (!DspVibeGenerator.TryGenerate(vibe, DspVibeAmount.Roll, Seed, 8, out DspVibeBatchResult batch, out string error))
            {
                throw new InvalidOperationException($"Factory vibe {vibe.Name} failed: {error}");
            }

            DspBakeHash hash = DspBakeHash.Create();
            hash.AddInt32(batch.TotalEvaluated);
            hash.AddInt32(batch.Selected.Count);
            for (int index = 0; index < batch.Selected.Count; ++index)
            {
                hash.AddInt32(batch.Selected[index].CandidateIndex);
            }

            HashVibeCandidateDecisions(batch.Accepted, ref hash);
            HashVibeCandidateDecisions(batch.Rejected, ref hash);
            return new TierOneOutcome("tier1.vibe." + vibe.Name.ToLowerInvariant(), hash.Value, batch.TotalEvaluated);
        }

        private static void HashVibeCandidateDecisions(IReadOnlyList<DspVibeCandidate> candidates, ref DspBakeHash hash)
        {
            hash.AddInt32(candidates.Count);
            for (int index = 0; index < candidates.Count; ++index)
            {
                DspVibeCandidate candidate = candidates[index];
                hash.AddInt32(candidate.CandidateIndex);
                hash.AddUInt64(candidate.Seed);
                hash.AddInt32((int)candidate.Rejection);
                hash.AddInt32(candidate.GridCellX);
                hash.AddInt32(candidate.GridCellY);
                hash.AddInt32(candidate.KnobValues.Count);
                for (int knobIndex = 0; knobIndex < candidate.KnobValues.Count; ++knobIndex)
                {
                    hash.AddString(candidate.KnobValues[knobIndex].Knob);
                    hash.AddSingle(candidate.KnobValues[knobIndex].Value);
                }
            }
        }

        private static DspModuleDefinition CreateDrums(float bpm)
        {
            DspDrumPatternOptions options = new()
            {
                Bpm = bpm,
                HatChanceProbability = 0.85f,
                ReverbMix = 0.12f,
            };
            if (!DspLoopRenderer.TryCreateDrumPatternModule(options, out DspModuleDefinition drums, out string error))
            {
                throw new InvalidOperationException($"Drum module failed: {error}");
            }

            return drums;
        }

        private static TierOneOutcome RunDrumPatternGraphJson()
        {
            DspModuleDefinition drum = CreateDrums(120f);
            if (!DspGraphJson.TryExport(drum, out string json, out IReadOnlyList<DspGraphJsonError> errors) || 0 < errors.Count)
            {
                throw new InvalidOperationException("Failed to export drum pattern graph JSON.");
            }

            byte[] utf8 = Encoding.UTF8.GetBytes(json);
            return new TierOneOutcome("tier1.graph-json.drum-pattern", DspBakeHash.ComputeBytes(utf8), utf8.Length);
        }

        private static TierOneOutcome RunCompositeGraphJson()
        {
            const string childGuid = "a1b2c3d4e5f60718293a4b5c6d7e8f90";
            DspModuleNodeDefinition[] childNodes = { DspModuleNodeDefinition.ForSource("bell", () =>
                {
                    DspResonatorBank bank = new()
                    {
                        ModeCount = 4,
                        BaseFrequencyHz = 280f,
                        DecaySeconds = 0.4f,
                    };
                    bank.TrySetCustomRatios(new float[] { 1f, 1.52f, 2.29f, 3.14f });
                    return bank;
                }) };
            DspExposedKnob[] childKnobs = { new DspExposedKnob("pitch", new("bell", "baseFrequencyHz"), 280f, 80f, 880f) };
            DspModuleDefinition child = new("ChildVoice", childNodes, Array.Empty<DspModuleEdgeDefinition>(), string.Empty, "bell", childKnobs, identity: childGuid);

            DspModuleDefinition parent = new(
                "CompositeParity",
                new DspModuleNodeDefinition[]
                {
                    DspModuleNodeDefinition.ForModule("voice", child, new DspKnobValue[] { new DspKnobValue("pitch", 220f) }),
                    DspModuleNodeDefinition.ForSource("pick", () =>
                    {
                        DspPick pick = new() { Temperature = 0.75f };
                        pick.TrySetChoices(new float[] { 0.2f, 0.5f, 0.3f }, 3, new float[] { 100f, 220f, 440f });
                        return pick;
                    }),
                    DspModuleNodeDefinition.ForChain("master", () =>
                    {
                        DspChain chain = new();
                        chain.Add(
                            new DspFilter
                            {
                                Mode = DspFilterMode.LowPass,
                                FrequencyHz = 1_600f,
                                Quality = 1.1f,
                            }
                        );
                        chain.Add(new DspLimiter { CeilingDecibels = -4.5f, TruePeak = true });
                        return chain;
                    }),
                },
                new DspModuleEdgeDefinition[]
                {
                    DspModuleEdgeDefinition.ForAudio("voice", "master"),
                    DspModuleEdgeDefinition.ForModulation("pick", new("master", "frequencyHz", 0), 200f, 800f),
                },
                string.Empty,
                "master",
                new DspExposedKnob[] { new DspExposedKnob("cutoff", new("master", "0.frequencyHz"), 1_600f, 100f, 8_000f) },
                loopLength: DspLoopLength.FromBars(2, 120f)
            );
            parent.InitialParameters = new (string, string, float)[] { ("master", "0.quality", 1.25f) };

            if (!DspGraphJson.TryExport(parent, out string json, out IReadOnlyList<DspGraphJsonError> errors, module =>
                {
                    return ReferenceEquals(module, child) ? (childGuid, "ChildVoice") : (module.Name, module.Name);
                }) || 0 < errors.Count)
            {
                throw new InvalidOperationException("Failed to export composite graph JSON.");
            }

            byte[] utf8 = Encoding.UTF8.GetBytes(json);
            return new TierOneOutcome("tier1.graph-json.composite", DspBakeHash.ComputeBytes(utf8), utf8.Length);
        }

        private static TierOneOutcome RunSchemaJson()
        {
            string spec = DspNodeRegistry.GenerateSpecificationJson();
            byte[] utf8 = Encoding.UTF8.GetBytes(spec);
            return new TierOneOutcome("tier1.graph-json.schema", DspBakeHash.ComputeBytes(utf8), utf8.Length);
        }

        private static TierOneOutcome RunBakeHashes()
        {
            DspBakeHash stream = DspBakeHash.Create();
            stream.AddByte(0x5A);
            stream.AddBool(true);
            stream.AddBool(false);
            stream.AddInt32(-123_456);
            stream.AddInt64(9_876_543_210L);
            stream.AddUInt64(Seed);
            stream.AddSingle(-0f);
            stream.AddSingle(0f);
            stream.AddSingle(float.NaN);
            stream.AddSingle(0.375f);
            stream.AddDouble(-0d);
            stream.AddDouble(Math.PI);
            stream.AddString("Assets/Audio/Kick.asset");
            stream.AddString(null);
            stream.AddSamples(new float[] { -1f, -0f, 0.25f, 0.5f, 1f });

            ulong bytesHash = DspBakeHash.ComputeBytes(new byte[] { 0x00, 0x7F, 0x80, 0xFF, 0x42 });
            string tag = DspBakeHash.FormatTag(stream.Value);
            string upserted = DspBakeHash.UpsertTag("keep=1\n" + tag, DspBakeHash.OutputTagPrefix, bytesHash);
            if (!DspBakeHash.TryParseTag(upserted, DspBakeHash.TagPrefix, out ulong parsedSource) || parsedSource != stream.Value)
            {
                throw new InvalidOperationException("Source bake tag round-trip failed.");
            }

            if (!DspBakeHash.TryParseTag(upserted, DspBakeHash.OutputTagPrefix, out ulong parsedOutput) || parsedOutput != bytesHash)
            {
                throw new InvalidOperationException("Output bake tag round-trip failed.");
            }

            DspBakeHash summary = DspBakeHash.Create();
            summary.AddUInt64(stream.Value);
            summary.AddUInt64(bytesHash);
            summary.AddString(upserted);
            return new TierOneOutcome("tier1.bake-hashes", summary.Value, 3);
        }

        private static TierOneOutcome RunEdgeWav(DspWavBitDepth bitDepth)
        {
            float[] edgeSamples =
            {
                float.NaN,
                float.PositiveInfinity,
                float.NegativeInfinity,
                1.5f,
                -1.5f,
                float.Epsilon,
                -0f,
                0f,
                -1f,
                1f,
                0.5f,
                -0.5f,
                0.12345679f,
                -0.8765432f,
                0.000015258789f,
                -0.000015258789f,
            };

            int sampleCount = edgeSamples.Length;
            int expectedFrames = sampleCount / 2;
            if (!DspWavWriter.TryWriteBytes(edgeSamples, expectedFrames, 2, NodeSampleRate, bitDepth, out byte[] wavBytes, out string error))
            {
                throw new InvalidOperationException($"Edge WAV encode failed: {error}");
            }

            if (!DspWavWriter.TryRead(wavBytes, out float[] decoded, out int frames, out int channels, out int rate, out DspWavBitDepth parsedDepth, out string readError))
            {
                throw new InvalidOperationException($"Edge WAV decode failed: {readError}");
            }

            if (frames != expectedFrames || channels != 2 || rate != NodeSampleRate || parsedDepth != bitDepth || decoded.Length != sampleCount)
            {
                throw new InvalidOperationException("Edge WAV header round-trip mismatch.");
            }

            string id = bitDepth == DspWavBitDepth.Pcm16 ? "tier1.wav.edge-pcm16" : "tier1.wav.edge-pcm24";
            return new TierOneOutcome(id, DspBakeHash.ComputeBytes(wavBytes), wavBytes.Length);
        }

        private static TierOneOutcome RunDeterministicStereoWav(DspWavBitDepth bitDepth)
        {
            const int frames = 256;
            float[] pcm = new float[frames * 2];
            for (int frame = 0; frame < frames; ++frame)
            {
                double phase = (2d * Math.PI * frame) / frames;
                pcm[frame * 2] = (float)(0.75d * Math.Sin(phase * 3d));
                pcm[(frame * 2) + 1] = (float)(-0.85d + ((1.7d * frame) / (frames - 1)));
            }

            if (!DspWavWriter.TryWriteBytes(pcm, frames, 2, NodeSampleRate, bitDepth, out byte[] wavBytes, out string error))
            {
                throw new InvalidOperationException($"Stereo WAV encode failed: {error}");
            }

            if (
                !DspWavWriter.TryRead(
                    wavBytes,
                    out float[] decoded,
                    out int decodedFrames,
                    out int decodedChannels,
                    out int decodedRate,
                    out DspWavBitDepth decodedDepth,
                    out string readError
                )
            )
            {
                throw new InvalidOperationException($"Stereo WAV decode failed: {readError}");
            }

            if (decodedFrames != frames || decodedChannels != 2 || decodedRate != NodeSampleRate || decodedDepth != bitDepth || decoded.Length != pcm.Length)
            {
                throw new InvalidOperationException("Stereo WAV header round-trip mismatch.");
            }

            string id = bitDepth == DspWavBitDepth.Pcm16 ? "tier1.wav.stereo-pcm16" : "tier1.wav.stereo-pcm24";
            return new TierOneOutcome(id, DspBakeHash.ComputeBytes(wavBytes), wavBytes.Length);
        }

        private static TierOneOutcome RunAttenuationNanGuard()
        {
            MusicAttenuation[] cases =
            {
                new MusicAttenuation(float.NaN, 1_000f, 100f),
                new MusicAttenuation(float.PositiveInfinity, float.NaN, 100f),
                new MusicAttenuation(float.NegativeInfinity, 2_000f, float.NaN),
                new MusicAttenuation(0.5f, float.PositiveInfinity, float.NegativeInfinity),
                new MusicAttenuation(-2f, 50_000f, -100f),
                new MusicAttenuation(0.4f, 400f, 900f),
                MusicAttenuation.Unattenuated,
                MusicAttenuation.Silent,
            };

            DspBakeHash hash = DspBakeHash.Create();
            foreach (MusicAttenuation item in cases)
            {
                hash.AddSingle(item.volumeScale);
                hash.AddSingle(item.lowPassCutoffHz);
                hash.AddSingle(item.highPassCutoffHz);
                hash.AddBool(item.IsUnattenuated);
                foreach (MusicAttenuation other in cases)
                {
                    hash.AddBool(item.Equals(other));
                    MusicAttenuation combined = MusicAttenuation.MostRestrictive(item, other);
                    hash.AddSingle(combined.volumeScale);
                    hash.AddSingle(combined.lowPassCutoffHz);
                    hash.AddSingle(combined.highPassCutoffHz);
                }
            }

            return new TierOneOutcome("tier1.attenuation-nan-guard", hash.Value, cases.Length);
        }

        private static float[] RenderResonatorBankLeavingModeFixture()
        {
            DspGraph graph = new();
            DspResonatorBank bank = new()
            {
                ModeCount = 3,
                RatioSet = DspResonatorRatioSet.Glass,
                BaseFrequencyHz = 2_000f,
                DecaySeconds = 0.2f,
                Excitation = DspResonatorExcitation.Click,
            };
            if (!graph.TryAddSource(bank, "src", out int sourceId))
            {
                throw new InvalidOperationException("Failed to add source.resonator-bank.leaving-mode.");
            }

            if (!graph.TryPrepare(NodeSampleRate, NodeBlockFrames, NodeChannels, -1, sourceId, out string graphError))
            {
                throw new InvalidOperationException($"source.resonator-bank.leaving-mode: {graphError}");
            }

            DspRenderer renderer = new();
            if (!renderer.TryPrepare(graph, NodeSampleRate, NodeBlockFrames, NodeChannels, Seed, StandardNodeFrames, out string renderError))
            {
                throw new InvalidOperationException($"source.resonator-bank.leaving-mode: {renderError}");
            }

            // Strike at 2 kHz, then jump baseFrequencyHz to 8 kHz so Glass mode 2 (ratio 2.81 -> 22.48 kHz) leaves above 45% of the sample rate and fades.
            if (
                !renderer.TryScheduleParameter(0L, new("src", "trigger"), 1f)
                || !renderer.TryScheduleParameter(120L, new("src", "baseFrequencyHz"), 8_000f)
                || !renderer.TryScheduleParameter(240L, new("src", "gate"), 1f)
                || !renderer.TryScheduleParameter(420L, new("src", "gate"), 0f)
            )
            {
                throw new InvalidOperationException("Failed to schedule source.resonator-bank.leaving-mode parameters.");
            }
            return RenderInNonAlignedCalls(renderer, StandardNodeFrames, NodeChannels, NodeCallFrames);
        }

        private static float[] RenderSourceFixture(string typeId)
        {
            if (!DspNodeRegistry.TryGetByTypeId(typeId, out DspNodeDescriptor descriptor) || !descriptor.IsSource)
            {
                throw new ArgumentOutOfRangeException(nameof(typeId), typeId, "Unknown registered DSP source.");
            }

            DspGraph graph = new();
            DspSource source = CreateSource(typeId, descriptor);
            int outputNode;
            if (descriptor.Category == DspNodeCategory.AudioSource)
            {
                if (!graph.TryAddSource(source, "src", out int sourceId))
                {
                    throw new InvalidOperationException($"Failed to add source {typeId}.");
                }

                outputNode = sourceId;
            }
            else
            {
                DspPolyBlepOscillator carrier = new()
                {
                    Waveform = DspWaveform.Saw,
                    FrequencyHz = 110f,
                    Gain = 0.5f,
                };
                DspChain chain = new();
                chain.Add(
                    new DspFilter
                    {
                        Mode = DspFilterMode.LowPass,
                        FrequencyHz = 1_200f,
                        Quality = 1.2f,
                    }
                );
                if (
                    !graph.TryAddSource(source, "src", out int ctrlId)
                    || !graph.TryAddSource(carrier, "carrier", out int carrierId)
                    || !graph.TryAddNode(chain, "fx", out int fxId)
                )
                {
                    throw new InvalidOperationException($"Failed to build control source graph for {typeId}.");
                }

                if (!graph.TryAddEdge(carrierId, fxId) || !graph.TryAddModulationEdge(ctrlId, fxId, "frequencyHz", 400f, 1_200f, 0))
                {
                    throw new InvalidOperationException($"Failed to wire control source graph for {typeId}.");
                }

                outputNode = fxId;
            }

            if (!graph.TryPrepare(NodeSampleRate, NodeBlockFrames, NodeChannels, -1, outputNode, out string graphError))
            {
                throw new InvalidOperationException($"{typeId}: {graphError}");
            }

            DspRenderer renderer = new();
            if (!renderer.TryPrepare(graph, NodeSampleRate, NodeBlockFrames, NodeChannels, Seed, StandardNodeFrames, out string renderError))
            {
                throw new InvalidOperationException($"{typeId}: {renderError}");
            }

            renderer.TryScheduleParameter(0L, new("src", "trigger"), 1f);
            renderer.TryScheduleParameter(StandardNodeFrames / 2, new("src", "trigger"), 1f);
            if (source.TryGetParameterDescriptor("gate", out DspParameterDescriptor gate) && gate.IsGate)
            {
                // Open from the hold of the second trigger to the end of a sustain, so that the last frames release.
                renderer.TryScheduleParameter(StandardNodeFrames * 3 / 5, new("src", "gate"), 1f);
                renderer.TryScheduleParameter(StandardNodeFrames * 9 / 10, new("src", "gate"), 0f);
            }

            return RenderInNonAlignedCalls(renderer, StandardNodeFrames, NodeChannels, NodeCallFrames);
        }

        private static float[] RenderEffectFixture(string typeId, bool truePeak)
        {
            if (!DspNodeRegistry.TryGetByTypeId(typeId, out DspNodeDescriptor descriptor) || !descriptor.IsEffect)
            {
                throw new ArgumentOutOfRangeException(nameof(typeId), typeId, "Unknown registered DSP effect.");
            }

            int totalFrames = string.Equals(typeId, "effect.reverb", StringComparison.Ordinal)
                ? ReverbNodeFrames
                : (string.Equals(typeId, "effect.chorus", StringComparison.Ordinal) ? ChorusNodeFrames : StandardNodeFrames);
            DspGraph graph = new();
            DspPolyBlepOscillator saw = new()
            {
                Waveform = DspWaveform.Saw,
                FrequencyHz = 110f,
                Gain = 0.55f,
            };
            DspNoise pink = new() { Color = DspNoiseColor.Pink, Gain = 0.25f };
            DspChain sum = new();
            DspChain fx = new();
            fx.Add(CreateEffect(typeId, descriptor, truePeak));

            if (
                !graph.TryAddSource(saw, "saw", out int sawId)
                || !graph.TryAddSource(pink, "pink", out int pinkId)
                || !graph.TryAddNode(sum, "sum", out int sumId)
                || !graph.TryAddNode(fx, "fx", out int fxId)
            )
            {
                throw new InvalidOperationException($"Failed to build effect graph for {typeId}.");
            }

            if (!graph.TryAddEdge(sawId, sumId) || !graph.TryAddEdge(pinkId, sumId) || !graph.TryAddEdge(sumId, fxId))
            {
                throw new InvalidOperationException($"Failed to wire effect graph for {typeId}.");
            }

            if (!graph.TryPrepare(NodeSampleRate, NodeBlockFrames, NodeChannels, -1, fxId, out string graphError))
            {
                throw new InvalidOperationException($"{typeId}: {graphError}");
            }

            DspRenderer renderer = new();
            if (!renderer.TryPrepare(graph, NodeSampleRate, NodeBlockFrames, NodeChannels, Seed, totalFrames, out string renderError))
            {
                throw new InvalidOperationException($"{typeId}: {renderError}");
            }

            return RenderInNonAlignedCalls(renderer, totalFrames, NodeChannels, NodeCallFrames);
        }

        private static float[] RenderNativeLiveRingFixture()
        {
            NativeLiveAudioRingSink sink = new();
            if (!sink.TryOpen(NodeSampleRate, NodeChannels, 0.25d))
            {
                throw new InvalidOperationException("Failed to open NativeLiveAudioRingSink.");
            }

            float[] input = new float[StandardNodeFrames * NodeChannels];
            for (int frame = 0; frame < StandardNodeFrames; ++frame)
            {
                double t = frame / (double)NodeSampleRate;
                input[frame * 2] = (float)(0.65d * Math.Sin(2d * Math.PI * 220d * t));
                input[(frame * 2) + 1] = (float)(0.55d * Math.Cos(2d * Math.PI * 330d * t));
            }

            if (!sink.TryPush(input, StandardNodeFrames, out _))
            {
                throw new InvalidOperationException("Failed to push NativeLiveAudioRingSink frames.");
            }

            if (!sink.TrySetVolume(0.45f) || !sink.TrySetPan(-0.6f))
            {
                throw new InvalidOperationException("Failed to set NativeLiveAudioRingSink volume and pan.");
            }

            float[] output = new float[StandardNodeFrames * NodeChannels];
            float[] chunk = new float[NodeCallFrames * NodeChannels];
            int done = 0;
            while (done < StandardNodeFrames)
            {
                int step = Math.Min(NodeCallFrames, StandardNodeFrames - done);
                int read = sink.ReadBlock(chunk, step, NodeChannels);
                if (read != step)
                {
                    throw new InvalidOperationException($"Short NativeLiveAudioRingSink read: expected {step}, got {read}.");
                }

                Array.Copy(chunk, 0, output, done * NodeChannels, step * NodeChannels);
                done += step;
            }

            sink.Close();
            return output;
        }

        private static float[] RenderDrumLoopFixture()
        {
            DspModuleDefinition module = CreateDrums(DrumLoopBpm);
            if (!DspLoopRenderer.TryRenderLoop(module, DrumLoopSampleRate, DrumLoopChannels, Seed, out float[] samples, out string error, NodeBlockFrames, 1))
            {
                throw new InvalidOperationException($"Drum loop render failed: {error}");
            }

            return samples;
        }

        private static float[] RenderAudioMathLinearToDb()
        {
            float[] values = new float[AudioMathSweepCount];
            for (int index = 0; index < AudioMathSweepCount; ++index)
            {
                double t = index / (double)(AudioMathSweepCount - 1);
                values[index] = AudioMath.LinearToDecibels((float)(t * 2d));
            }

            return values;
        }

        private static float[] RenderAudioMathDbToLinear()
        {
            float[] values = new float[AudioMathSweepCount];
            for (int index = 0; index < AudioMathSweepCount; ++index)
            {
                double t = index / (double)(AudioMathSweepCount - 1);
                values[index] = AudioMath.DecibelsToLinear((float)(-85d + (t * 95d)));
            }

            return values;
        }

        private static float[] RenderAudioMathOnePole()
        {
            float[] values = new float[AudioMathSweepCount];
            for (int index = 0; index < AudioMathSweepCount; ++index)
            {
                double t = index / (double)(AudioMathSweepCount - 1);
                values[index] = AudioMath.OnePoleCoefficient((float)(t * 2d), NodeSampleRate);
            }

            return values;
        }

        private static DspSource CreateSource(string typeId, DspNodeDescriptor descriptor)
        {
            switch (typeId)
            {
                case "source.ad-envelope":
                    return new DspAdEnvelope { AttackSeconds = 0.002f, DecaySeconds = 0.008f };
                case "source.envelope":
                    return new DspEnvelope
                    {
                        AttackSeconds = 0.001f,
                        HoldSeconds = 0.0005f,
                        DecaySeconds = 0.001f,
                        SustainLevel = 0.5f,
                        ReleaseSeconds = 0.002f,
                    };
                case "source.control-envelope":
                    return new DspControlEnvelope
                    {
                        AttackSeconds = 0.001f,
                        HoldSeconds = 0.0005f,
                        DecaySeconds = 0.001f,
                        SustainLevel = 0.5f,
                        ReleaseSeconds = 0.002f,
                        Curve = DspEnvelopeCurve.Linear,
                    };
                case "source.dust":
                    return new DspDust { DensityHz = 1_200f, Gain = 0.7f };
                case "source.hi-hat":
                    return new DspHiHat
                    {
                        DecaySeconds = 0.025f,
                        Tone = 0.65f,
                        Accent = 0.9f,
                    };
                case "source.noise":
                    return new DspNoise { Color = DspNoiseColor.Pink, Gain = 0.6f };
                case "source.particle":
                    return new DspParticle
                    {
                        DensityHz = 240f,
                        BaseFrequencyHz = 600f,
                        SpreadSemitones = 10f,
                        Gain = 0.7f,
                    };
                case "source.tone-bank":
                    return new DspToneBank
                    {
                        BaseFrequencyHz = 440f,
                        DetuneCents = 9f,
                        DriftDepth = 1f,
                        DriftSeconds = 0.5f,
                        StereoWidth = 0.7f,
                    };
                case "source.chance":
                    return new DspChance
                    {
                        Mode = DspChanceMode.Pity,
                        Probability = 0.45f,
                        PityStep = 0.2f,
                        HoldResult = true,
                    };
                case "source.clock":
                    return new DspClock
                    {
                        Bpm = 600f,
                        Division = 16,
                        PulseWidth = 0.4f,
                    };
                case "source.lfo":
                    return new DspLfo
                    {
                        Waveform = DspLfoWaveform.Sine,
                        FrequencyHz = 40f,
                        Depth = 0.9f,
                    };
                case "source.pick":
                    DspPick pick = new() { Temperature = 0.8f };
                    pick.TrySetChoices(new float[] { 0.2f, 0.5f, 0.3f }, 3, new float[] { -0.5f, 0.25f, 0.9f });
                    return pick;
                case "source.quantizer":
                    DspQuantizer quantizer = new() { InputSemitones = 5.4f, BaseSemitones = 2f };
                    quantizer.TrySetScale(DspScale.MinorPentatonic);
                    return quantizer;
                case "source.sample-hold":
                    return new DspSampleHold
                    {
                        RateHz = 200f,
                        MinimumValue = -0.8f,
                        MaximumValue = 0.8f,
                        UseRandomInput = true,
                        SlewSeconds = 0.003f,
                    };
                case "source.step-sequencer":
                    DspStepSequencer sequencer = new()
                    {
                        MinimumValue = -0.6f,
                        MaximumValue = 0.9f,
                        OutputMode = DspStepSequencerOutputMode.Value,
                    };
                    sequencer.TrySetSteps(new float[] { 0.1f, 0.8f, 0.3f, 1f }, 4);
                    return sequencer;
                default:
                    if (descriptor.SourceFactory == null)
                    {
                        throw new InvalidOperationException($"Registered source \"{typeId}\" has no factory.");
                    }

                    return descriptor.SourceFactory();
            }
        }

        private static DspEffect CreateEffect(string typeId, DspNodeDescriptor descriptor, bool truePeak)
        {
            switch (typeId)
            {
                case "effect.bit-crusher":
                    return new DspBitCrusher { Bits = 6, RateReduction = 3 };
                case "effect.chorus":
                    return new DspChorus
                    {
                        RateHertz = 3f,
                        DepthSeconds = 0.004f,
                        Mix = 0.5f,
                    };
                case "effect.compressor":
                    return new DspCompressor
                    {
                        ThresholdDecibels = -18f,
                        Ratio = 4.5f,
                        AttackSeconds = 0.001f,
                        ReleaseSeconds = 0.006f,
                        MakeupDecibels = 2f,
                    };
                case "effect.delay":
                    return new DspDelay
                    {
                        DelaySeconds = 0.0025f,
                        Feedback = 0.65f,
                        EchoLevel = 0.5f,
                    };
                case "effect.distortion":
                    return new DspDistortion { Drive = 8f, ToneHz = 3_200f };
                case "effect.filter":
                    return new DspFilter
                    {
                        Mode = DspFilterMode.LowPass,
                        FrequencyHz = 120f,
                        Quality = 12f,
                    };
                case "effect.limiter":
                    return new DspLimiter
                    {
                        CeilingDecibels = -9.118639f,
                        LookaheadSeconds = 0.002f,
                        ReleaseSeconds = 0.006f,
                        TruePeak = truePeak,
                    };
                case "effect.noise-gate":
                    return new DspNoiseGate
                    {
                        ThresholdDecibels = -12f,
                        AttackSeconds = 0.001f,
                        ReleaseSeconds = 0.006f,
                    };
                case "effect.phaser":
                    return new DspPhaser { RateHertz = 5f, Depth = 1f };
                case "effect.pitch-shifter":
                    return new DspPitchShifter { Semitones = 5f, WindowSeconds = 0.005f };
                case "effect.resonator":
                    return new DspResonatorFilter
                    {
                        BaseFrequencyHz = 330f,
                        RatioSet = DspResonatorRatioSet.Glass,
                        DecaySeconds = 0.01f,
                        BrightnessTilt = 0.2f,
                        DampingSpread = 0.5f,
                        Mix = 0.8f,
                    };
                case "effect.reverb":
                    return new DspReverb
                    {
                        DecaySeconds = 1.5f,
                        HighDecayRatio = 0.4f,
                        WetLevel = 0.5f,
                    };
                case "effect.stereo-width":
                    return new DspStereoWidth { Width = 1.45f };
                case "effect.tremolo":
                    return new DspTremolo { RateHertz = 25f, Depth = 0.7f };
                default:
                    if (descriptor.EffectFactory == null)
                    {
                        throw new InvalidOperationException($"Registered effect \"{typeId}\" has no factory.");
                    }

                    return descriptor.EffectFactory();
            }
        }

        private static float[] RenderInNonAlignedCalls(DspRenderer renderer, int totalFrames, int channels, int callFrames)
        {
            float[] output = new float[totalFrames * channels];
            int done = 0;
            while (done < totalFrames)
            {
                int step = Math.Min(callFrames, totalFrames - done);
                int rendered = renderer.Render(step, output, done * channels);
                if (rendered != step)
                {
                    throw new InvalidOperationException($"Short render: expected {step} frames, got {rendered}.");
                }

                done += rendered;
            }

            return output;
        }

        private static bool AreStereoChannelsIdentical(float[] samples)
        {
            int count = samples.Length;
            for (int index = 0; index < count; index += 2)
            {
                if (BitConverter.SingleToInt32Bits(samples[index]) != BitConverter.SingleToInt32Bits(samples[index + 1]))
                {
                    return false;
                }
            }

            return true;
        }

        private static void WriteInt32(Stream stream, int value)
        {
            uint bits = unchecked((uint)value);
            stream.WriteByte((byte)(bits & 0xFFU));
            stream.WriteByte((byte)((bits >> 8) & 0xFFU));
            stream.WriteByte((byte)((bits >> 16) & 0xFFU));
            stream.WriteByte((byte)((bits >> 24) & 0xFFU));
        }

        private static int ReadInt32(byte[] data, ref int offset)
        {
            uint bits = (uint)data[offset] | ((uint)data[offset + 1] << 8) | ((uint)data[offset + 2] << 16) | ((uint)data[offset + 3] << 24);
            offset += 4;
            return unchecked((int)bits);
        }

        private static void WriteShuffledFloats(Stream stream, float[] values)
        {
            int count = values.Length;
            byte[] shuffled = new byte[count * 4];
            for (int index = 0; index < count; ++index)
            {
                uint bits = unchecked((uint)BitConverter.SingleToInt32Bits(values[index]));
                shuffled[index] = (byte)((bits >> 24) & 0xFFU);
                shuffled[count + index] = (byte)((bits >> 16) & 0xFFU);
                shuffled[(count * 2) + index] = (byte)((bits >> 8) & 0xFFU);
                shuffled[(count * 3) + index] = (byte)(bits & 0xFFU);
            }

            stream.Write(shuffled, 0, shuffled.Length);
        }

        private static float[] ReadShuffledFloats(byte[] data, ref int offset, int count)
        {
            float[] values = new float[count];
            int plane1 = offset + count;
            int plane2 = plane1 + count;
            int plane3 = plane2 + count;
            for (int index = 0; index < count; ++index)
            {
                uint bits = ((uint)data[offset + index] << 24) | ((uint)data[plane1 + index] << 16) | ((uint)data[plane2 + index] << 8) | data[plane3 + index];
                values[index] = BitConverter.Int32BitsToSingle(unchecked((int)bits));
            }

            offset += count * 4;
            return values;
        }

        internal readonly struct TierOneOutcome
        {
            internal readonly string Id;
            internal readonly ulong Hash;
            internal readonly int ItemCount;

            internal TierOneOutcome(string id, ulong hash, int itemCount)
            {
                Id = id;
                Hash = hash;
                ItemCount = itemCount;
            }
        }

        internal readonly struct TierTwoSpec
        {
            internal readonly string Id;
            internal readonly int Channels;
            internal readonly bool HasEditorFloatFeedback;

            internal TierTwoSpec(string id, int channels, bool hasEditorFloatFeedback)
            {
                Id = id;
                Channels = channels;
                HasEditorFloatFeedback = hasEditorFloatFeedback;
            }
        }

        internal readonly struct TierTwoEvaluation
        {
            internal readonly string Id;
            internal readonly int ActualLength;
            internal readonly int ExpectedLength;
            internal readonly ulong ActualHash;
            internal readonly ulong ExpectedHash;
            internal readonly float Bound;
            internal readonly float MaxDifference;
            internal readonly int DiffSampleCount;
            internal readonly int WorstSampleIndex;
            internal readonly bool HasNonFinite;
            internal readonly bool IsBitExact;
            internal readonly bool WithinBound;

            internal TierTwoEvaluation(
                string id,
                int actualLength,
                int expectedLength,
                ulong actualHash,
                ulong expectedHash,
                float bound,
                float maxDifference,
                int diffSampleCount,
                int worstSampleIndex,
                bool hasNonFinite
            )
            {
                Id = id;
                ActualLength = actualLength;
                ExpectedLength = expectedLength;
                ActualHash = actualHash;
                ExpectedHash = expectedHash;
                Bound = bound;
                MaxDifference = maxDifference;
                DiffSampleCount = diffSampleCount;
                WorstSampleIndex = worstSampleIndex;
                HasNonFinite = hasNonFinite;
                IsBitExact = actualLength == expectedLength && actualHash == expectedHash && diffSampleCount == 0 && !hasNonFinite;
                WithinBound = actualLength == expectedLength && !hasNonFinite && maxDifference <= bound;
            }
        }
    }
}
