namespace WallstopStudios.DxAudio.Tests
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using NUnit.Framework;

    /*
        Cross-platform tier tests (#191, queue item A10).
        Tier 1 asserts bit-exact decisions everywhere (zero tolerance).
        Tier 2 asserts rendered audio and AudioMath sweeps match length and stay within 2^-20 per sample
        (or 2^-18 under #if UNITY_EDITOR for the A17/A18 float-feedback paths), and names every fixture
        that is not bit-exact on the current runtime and host.
    */
    [TestFixture]
    public sealed class CrossPlatformTierTests
    {
        private const int ExpectedRenderVersion = 2;
        private const ulong ExpectedPinnedRenderDigest = 0x1B2C6223CD354E5FUL;

        private static readonly object EvaluationLock = new();
        private static CrossPlatformFixtureCatalog.TierTwoEvaluation[] _cachedTierTwoEvaluations;

        private static IEnumerable<TestCaseData> TierOneCases()
        {
            CrossPlatformFixtureReferences.TierOneReference[] references = CrossPlatformFixtureReferences.TierOne;
            foreach (CrossPlatformFixtureReferences.TierOneReference reference in references)
            {
                yield return new TestCaseData(reference.Id, reference.Hash, reference.ItemCount).SetName("Tier1_" + reference.Id);
            }
        }

        private static IEnumerable<TestCaseData> TierTwoCases()
        {
            CrossPlatformFixtureCatalog.TierTwoSpec[] specs = CrossPlatformFixtureCatalog.TierTwoSpecs;
            int specCount = specs.Length;
            for (int index = 0; index < specCount; ++index)
            {
                yield return new TestCaseData(index, specs[index].Id).SetName("Tier2_" + specs[index].Id);
            }
        }

        private static CrossPlatformFixtureCatalog.TierTwoEvaluation[] GetTierTwoEvaluations()
        {
            lock (EvaluationLock)
            {
                if (_cachedTierTwoEvaluations != null)
                {
                    return _cachedTierTwoEvaluations;
                }

                CrossPlatformFixtureCatalog.TierTwoSpec[] specs = CrossPlatformFixtureCatalog.TierTwoSpecs;
                int specCount = specs.Length;
                CrossPlatformFixtureReferences.TierTwoReference[] references = CrossPlatformFixtureReferences.TierTwo;
                float[][] expectedBuffers = CrossPlatformFixtureReferences.DecodedTierTwoSamples;
                CrossPlatformFixtureCatalog.TierTwoEvaluation[] results = new CrossPlatformFixtureCatalog.TierTwoEvaluation[specCount];

                for (int index = 0; index < specCount; ++index)
                {
                    CrossPlatformFixtureCatalog.TierTwoSpec spec = specs[index];
                    CrossPlatformFixtureReferences.TierTwoReference reference = references[index];
                    float[] actual = CrossPlatformFixtureCatalog.RenderTierTwo(spec.Id);
                    float bound = CrossPlatformFixtureCatalog.ResolveBound(in spec);
                    results[index] = CrossPlatformFixtureCatalog.EvaluateTierTwo(spec.Id, actual, expectedBuffers[index], reference.Hash, bound);
                }

                _cachedTierTwoEvaluations = results;
                return _cachedTierTwoEvaluations;
            }
        }

        [Test]
        public void PinnedRenderReferencesMatchRenderVersion()
        {
            Assert.That(
                CrossPlatformFixtureReferences.RenderVersion,
                Is.EqualTo(DspRenderer.RenderVersion),
                $"CrossPlatformFixtureReferences.RenderVersion ({CrossPlatformFixtureReferences.RenderVersion}) does not match DspRenderer.RenderVersion ({DspRenderer.RenderVersion})."
            );
            Assert.That(
                DspRenderer.RenderVersion,
                Is.EqualTo(ExpectedRenderVersion),
                $"DspRenderer.RenderVersion ({DspRenderer.RenderVersion}) changed; update ExpectedRenderVersion and ExpectedPinnedRenderDigest together."
            );

            DspBakeHash digest = DspBakeHash.Create();
            foreach (CrossPlatformFixtureReferences.TierTwoReference reference in CrossPlatformFixtureReferences.TierTwo)
            {
                digest.AddString(reference.Id);
                digest.AddUInt64(reference.Hash);
                digest.AddInt32(reference.SampleCount);
            }

            Assert.That(
                digest.Value,
                Is.EqualTo(ExpectedPinnedRenderDigest),
                string.Format(
                    CultureInfo.InvariantCulture,
                    "Pinned Tier 2 render references changed (digest 0x{0:X16} != 0x{1:X16}) while DspRenderer.RenderVersion stayed at {2}. "
                        + "Raise DspRenderer.RenderVersion so DspAssetBaker re-bakes stored WAVs, or update ExpectedPinnedRenderDigest if only new fixtures were added.",
                    digest.Value,
                    ExpectedPinnedRenderDigest,
                    DspRenderer.RenderVersion
                )
            );
        }

        [Test]
        public void CatalogAndReferencesCoverEveryTierOneAndRegisteredNodeFixture()
        {
            string[] tierOneIds = CrossPlatformFixtureCatalog.TierOneIds;
            CrossPlatformFixtureReferences.TierOneReference[] tierOneRefs = CrossPlatformFixtureReferences.TierOne;
            int tierOneCount = tierOneIds.Length;
            Assert.That(tierOneRefs.Length, Is.EqualTo(tierOneCount));
            HashSet<string> seenTierOne = new(StringComparer.Ordinal);
            for (int index = 0; index < tierOneCount; ++index)
            {
                Assert.That(tierOneRefs[index].Id, Is.EqualTo(tierOneIds[index]));
                Assert.That(seenTierOne.Add(tierOneIds[index]), Is.True, $"Duplicate Tier 1 fixture id \"{tierOneIds[index]}\".");
            }

            CrossPlatformFixtureCatalog.TierTwoSpec[] specs = CrossPlatformFixtureCatalog.TierTwoSpecs;
            CrossPlatformFixtureReferences.TierTwoReference[] references = CrossPlatformFixtureReferences.TierTwo;
            float[][] decodedBuffers = CrossPlatformFixtureReferences.DecodedTierTwoSamples;
            int specCount = specs.Length;
            Assert.That(references.Length, Is.EqualTo(specCount));
            Assert.That(decodedBuffers.Length, Is.EqualTo(specCount));

            HashSet<string> pinnedIds = new(StringComparer.Ordinal);
            for (int index = 0; index < specCount; ++index)
            {
                Assert.That(references[index].Id, Is.EqualTo(specs[index].Id));
                Assert.That(pinnedIds.Add(specs[index].Id), Is.True, $"Duplicate Tier 2 fixture id \"{specs[index].Id}\".");
                Assert.That(decodedBuffers[index].Length, Is.EqualTo(references[index].SampleCount), $"Decoded reference length mismatch for \"{specs[index].Id}\".");
                Assert.That(
                    CrossPlatformFixtureCatalog.HashFloatBits(decodedBuffers[index]),
                    Is.EqualTo(references[index].Hash),
                    $"Decoded reference hash mismatch for \"{specs[index].Id}\"."
                );
            }

            IReadOnlyList<DspNodeDescriptor> sources = DspNodeRegistry.SourceNodes;
            int sourceCount = sources.Count;
            for (int index = 0; index < sourceCount; ++index)
            {
                Assert.That(pinnedIds.Contains(sources[index].TypeId), Is.True, $"Unpinned registered source \"{sources[index].TypeId}\".");
            }

            IReadOnlyList<DspNodeDescriptor> effects = DspNodeRegistry.EffectNodes;
            int effectCount = effects.Count;
            for (int index = 0; index < effectCount; ++index)
            {
                Assert.That(pinnedIds.Contains(effects[index].TypeId), Is.True, $"Unpinned registered effect \"{effects[index].TypeId}\".");
            }
        }

        [Test]
        public void OnlyA17FloatFeedbackFixturesCarryEditorExceptionBound()
        {
            HashSet<string> allowedEditorFeedback = new(StringComparer.Ordinal) { "effect.delay", "effect.phaser", "effect.reverb", "loop.drum-pattern" };
            int matched = 0;
            foreach (CrossPlatformFixtureCatalog.TierTwoSpec spec in CrossPlatformFixtureCatalog.TierTwoSpecs)
            {
                bool expectedFeedback = allowedEditorFeedback.Contains(spec.Id);
                Assert.That(spec.HasEditorFloatFeedback, Is.EqualTo(expectedFeedback), $"Unexpected editor feedback policy for \"{spec.Id}\".");
                if (expectedFeedback)
                {
                    ++matched;
                }

                float resolved = CrossPlatformFixtureCatalog.ResolveBound(in spec);
#if UNITY_EDITOR
                float expectedBound = expectedFeedback ? CrossPlatformFixtureCatalog.EditorFloatFeedbackBound : CrossPlatformFixtureCatalog.TierTwoBound;
#else
                float expectedBound = CrossPlatformFixtureCatalog.TierTwoBound;
#endif
                Assert.That(resolved, Is.EqualTo(expectedBound), $"Unexpected bound for \"{spec.Id}\".");
            }

            Assert.That(matched, Is.EqualTo(allowedEditorFeedback.Count));
        }

        [TestCaseSource(nameof(TierOneCases))]
        public void TierOneDecisionMatchesPinnedBitsExactly(string id, ulong expectedHash, int expectedItemCount)
        {
            CrossPlatformFixtureCatalog.TierOneOutcome actual = CrossPlatformFixtureCatalog.RunTierOne(id);
            Assert.That(actual.ItemCount, Is.EqualTo(expectedItemCount), $"Tier 1 fixture \"{id}\" changed item count.");
            Assert.That(
                actual.Hash,
                Is.EqualTo(expectedHash),
                string.Format(CultureInfo.InvariantCulture, "Tier 1 fixture \"{0}\" drifted: actual={1:x16}, expected={2:x16}.", id, actual.Hash, expectedHash)
            );
        }

        [TestCaseSource(nameof(TierTwoCases))]
        public void TierTwoRenderedOutputStaysWithinBound(int index, string id)
        {
            CrossPlatformFixtureCatalog.TierTwoEvaluation evaluation = GetTierTwoEvaluations()[index];
            Assert.That(evaluation.Id, Is.EqualTo(id));
            Assert.That(evaluation.ActualLength, Is.EqualTo(evaluation.ExpectedLength), $"Tier 2 fixture \"{id}\" length mismatch.");
            Assert.That(evaluation.HasNonFinite, Is.False, $"Tier 2 fixture \"{id}\" produced a non-finite sample at index {evaluation.WorstSampleIndex}.");

            if (!evaluation.IsBitExact)
            {
                TestContext.Out.WriteLine(
                    string.Format(
                        CultureInfo.InvariantCulture,
                        "Tier2 non-bit-exact: {0} hash={1:x16} ref={2:x16} diff={3}/{4} maxDiff={5:e3} worstIndex={6} bound={7:e3}",
                        evaluation.Id,
                        evaluation.ActualHash,
                        evaluation.ExpectedHash,
                        evaluation.DiffSampleCount,
                        evaluation.ActualLength,
                        evaluation.MaxDifference,
                        evaluation.WorstSampleIndex,
                        evaluation.Bound
                    )
                );
            }

            Assert.That(
                evaluation.WithinBound,
                Is.True,
                string.Format(
                    CultureInfo.InvariantCulture,
                    "Tier 2 fixture \"{0}\" exceeded bound {1:e3}: maxDiff={2:e3} at sample {3} ({4}/{5} samples differ, hash={6:x16}, ref={7:x16}). "
                        + "If this render change is intentional, regenerate CrossPlatformFixtureReferences and raise DspRenderer.RenderVersion (currently {8}).",
                    evaluation.Id,
                    evaluation.Bound,
                    evaluation.MaxDifference,
                    evaluation.WorstSampleIndex,
                    evaluation.DiffSampleCount,
                    evaluation.ActualLength,
                    evaluation.ActualHash,
                    evaluation.ExpectedHash,
                    DspRenderer.RenderVersion
                )
            );
        }

        [Test]
        public void DrumPatternWavRoundTripStaysWithinQuantizationAndTierTwoBound()
        {
            int drumIndex = -1;
            CrossPlatformFixtureCatalog.TierTwoSpec[] specs = CrossPlatformFixtureCatalog.TierTwoSpecs;
            int specCount = specs.Length;
            for (int index = 0; index < specCount; ++index)
            {
                if (string.Equals(specs[index].Id, "loop.drum-pattern", StringComparison.Ordinal))
                {
                    drumIndex = index;
                    break;
                }
            }

            Assert.That(0 <= drumIndex, Is.True, "Missing loop.drum-pattern fixture spec.");
            float[] pinnedReference = CrossPlatformFixtureReferences.DecodedTierTwoSamples[drumIndex];
            float drumBound = CrossPlatformFixtureCatalog.ResolveBound(in specs[drumIndex]);

            float[] loopSamples = CrossPlatformFixtureCatalog.RenderTierTwo("loop.drum-pattern");
            int sampleCount = loopSamples.Length;
            Assert.That(sampleCount, Is.EqualTo(pinnedReference.Length));
            int frameCount = sampleCount / CrossPlatformFixtureCatalog.DrumLoopChannels;

            DspWavBitDepth[] depths = { DspWavBitDepth.Pcm16, DspWavBitDepth.Pcm24 };
            float[] quantizationBounds = { 1f / 32_767f, 1f / 8_388_607f };
            int depthCount = depths.Length;
            for (int depthIndex = 0; depthIndex < depthCount; ++depthIndex)
            {
                DspWavBitDepth depth = depths[depthIndex];
                Assert.That(
                    DspWavWriter.TryWriteBytes(
                        loopSamples,
                        frameCount,
                        CrossPlatformFixtureCatalog.DrumLoopChannels,
                        CrossPlatformFixtureCatalog.DrumLoopSampleRate,
                        depth,
                        out byte[] wavBytes,
                        out string writeError
                    ),
                    Is.True,
                    writeError
                );
                Assert.That(
                    DspWavWriter.TryRead(
                        wavBytes,
                        out float[] decoded,
                        out int decodedFrames,
                        out int decodedChannels,
                        out int decodedRate,
                        out DspWavBitDepth decodedDepth,
                        out string readError
                    ),
                    Is.True,
                    readError
                );
                Assert.That(decodedFrames, Is.EqualTo(frameCount));
                Assert.That(decodedChannels, Is.EqualTo(CrossPlatformFixtureCatalog.DrumLoopChannels));
                Assert.That(decodedRate, Is.EqualTo(CrossPlatformFixtureCatalog.DrumLoopSampleRate));
                Assert.That(decodedDepth, Is.EqualTo(depth));

                float maxSelfError = 0f;
                float maxRefError = 0f;
                for (int sample = 0; sample < sampleCount; ++sample)
                {
                    float clampedSelf = AudioMath.Clamp(loopSamples[sample], -1f, 1f);
                    float selfDiff = Math.Abs(clampedSelf - decoded[sample]);
                    if (maxSelfError < selfDiff)
                    {
                        maxSelfError = selfDiff;
                    }

                    float clampedRef = AudioMath.Clamp(pinnedReference[sample], -1f, 1f);
                    float refDiff = Math.Abs(clampedRef - decoded[sample]);
                    if (maxRefError < refDiff)
                    {
                        maxRefError = refDiff;
                    }
                }

                float selfLimit = quantizationBounds[depthIndex];
                float refLimit = quantizationBounds[depthIndex] + drumBound;
                Assert.That(maxSelfError <= selfLimit, Is.True, $"Drum loop {depth} WAV self round-trip error {maxSelfError:e3} exceeded {selfLimit:e3}.");
                Assert.That(maxRefError <= refLimit, Is.True, $"Drum loop {depth} WAV reference parity error {maxRefError:e3} exceeded {refLimit:e3}.");
            }
        }

        [Test]
        public void NonBitExactTierTwoFixturesAreReported()
        {
            CrossPlatformFixtureCatalog.TierTwoEvaluation[] evaluations = GetTierTwoEvaluations();
            string report = CrossPlatformFixtureCatalog.FormatNonBitExactReport(evaluations);
            TestContext.Out.WriteLine(report);

            foreach (CrossPlatformFixtureCatalog.TierTwoEvaluation evaluation in evaluations)
            {
                Assert.That(evaluation.WithinBound, Is.True, $"Fixture \"{evaluation.Id}\" exceeded its Tier 2 bound.");
            }
        }

        [Test]
        public void TierTwoEvaluatorRejectsChangesAboveBoundAndNamesNonBitExactWithinBound()
        {
            float[] reference = { 0f, 0.25f, -0.5f, 0.75f };
            ulong referenceHash = CrossPlatformFixtureCatalog.HashFloatBits(reference);

            float[] within = (float[])reference.Clone();
            within[2] += CrossPlatformFixtureCatalog.TierTwoBound * 0.5f;
            CrossPlatformFixtureCatalog.TierTwoEvaluation withinEval = CrossPlatformFixtureCatalog.EvaluateTierTwo(
                "control.within",
                within,
                reference,
                referenceHash,
                CrossPlatformFixtureCatalog.TierTwoBound
            );
            Assert.That(withinEval.IsBitExact, Is.False);
            Assert.That(withinEval.WithinBound, Is.True);
            Assert.That(withinEval.DiffSampleCount, Is.EqualTo(1));
            Assert.That(withinEval.WorstSampleIndex, Is.EqualTo(2));

            string report = CrossPlatformFixtureCatalog.FormatNonBitExactReport(new CrossPlatformFixtureCatalog.TierTwoEvaluation[] { withinEval });
            Assert.That(report, Does.Contain("control.within"));

            float[] above = (float[])reference.Clone();
            above[1] += CrossPlatformFixtureCatalog.TierTwoBound * 2f;
            CrossPlatformFixtureCatalog.TierTwoEvaluation aboveEval = CrossPlatformFixtureCatalog.EvaluateTierTwo(
                "control.above",
                above,
                reference,
                referenceHash,
                CrossPlatformFixtureCatalog.TierTwoBound
            );
            Assert.That(aboveEval.IsBitExact, Is.False);
            Assert.That(aboveEval.WithinBound, Is.False);
            Assert.That(aboveEval.WorstSampleIndex, Is.EqualTo(1));

            float[] wrongLength = { 0f, 0.25f };
            CrossPlatformFixtureCatalog.TierTwoEvaluation lengthEval = CrossPlatformFixtureCatalog.EvaluateTierTwo(
                "control.length",
                wrongLength,
                reference,
                referenceHash,
                CrossPlatformFixtureCatalog.TierTwoBound
            );
            Assert.That(lengthEval.WithinBound, Is.False);

            float[] nonFinite = (float[])reference.Clone();
            nonFinite[3] = float.NaN;
            CrossPlatformFixtureCatalog.TierTwoEvaluation nanEval = CrossPlatformFixtureCatalog.EvaluateTierTwo(
                "control.nan",
                nonFinite,
                reference,
                referenceHash,
                CrossPlatformFixtureCatalog.TierTwoBound
            );
            Assert.That(nanEval.HasNonFinite, Is.True);
            Assert.That(nanEval.WithinBound, Is.False);
        }
    }
}
