namespace WallstopStudios.DxAudio.Tests
{
    using System;
    using System.Collections.Generic;
    using NUnit.Framework;

    public sealed class DspVibeTests
    {
        private static DspModuleDefinition CreateSimplePluckTemplate()
        {
            DspModuleNodeDefinition[] nodes = { DspModuleNodeDefinition.ForSource("pluck", () =>
                {
                    DspKarplusString source = new();
                    source.FrequencyHz = 220f;
                    source.Damping = 0.25f;
                    source.DecaySeconds = 0.35f;
                    source.Velocity = 0.7f;
                    return source;
                }), DspModuleNodeDefinition.ForChain("tone", () =>
                {
                    DspFilter filter = new();
                    filter.Mode = DspFilterMode.LowPass;
                    filter.FrequencyHz = 3200f;
                    filter.Quality = 0.8f;
                    DspChain chain = new();
                    chain.Add(filter);
                    return chain;
                }) };

            DspModuleEdgeDefinition[] edges = { DspModuleEdgeDefinition.ForAudio("pluck", "tone") };

            DspExposedKnob[] knobs =
            {
                new("pitch", new("pluck", "frequencyHz"), 220f, 80f, 880f),
                new("damping", new("pluck", "damping"), 0.25f, 0.05f, 0.85f),
                new("cutoff", new("tone", "frequencyHz"), 3200f, 400f, 12000f),
                new("velocity", new("pluck", "velocity"), 0.7f, 0.2f, 0.9f),
            };

            return new DspModuleDefinition("SimplePluck", nodes, edges, string.Empty, "tone", knobs);
        }

        private static DspVibeDefinition CreateSimplePluckVibe(int candidateCount = 24)
        {
            DspModuleDefinition template = CreateSimplePluckTemplate();
            DspKnobRange[] ranges =
            {
                new("pluck", "pitch", 110f, 440f, DspKnobRangeShape.LowBiased),
                new("pluck", "damping", 0.1f, 0.7f, DspKnobRangeShape.Centered),
                new("tone", "cutoff", 800f, 6000f, DspKnobRangeShape.Uniform),
            };
            DspKnobLock[] locks = { new("pluck", "velocity", 0.65f) };

            return new DspVibeDefinition(
                "SimplePluckVibe",
                template,
                ranges,
                locks,
                renderSeconds: 0.35f,
                sampleRate: 24000,
                channels: 1,
                candidateCount: candidateCount,
                gridAxisX: DspVibeFeatureAxis.CentroidHz,
                gridAxisY: DspVibeFeatureAxis.T60Seconds,
                gridResolution: 4,
                qualityGate: DspVibeQualityGate.Default
            );
        }

        private static void AssertCandidateMatchesRangesAndLocks(DspVibeCandidate candidate, DspKnobValue[] mutateBaseline)
        {
            Dictionary<string, float> values = new(StringComparer.Ordinal);
            foreach (DspKnobValue kv in candidate.KnobValues)
            {
                values[kv.Knob] = kv.Value;
            }

            Assert.That(values.TryGetValue("pitch", out float pitch), Is.True);
            Assert.That(110f <= pitch && pitch <= 440f, Is.True, $"pitch {pitch} out of [110, 440]");

            Assert.That(values.TryGetValue("damping", out float damping), Is.True);
            Assert.That(0.1f <= damping && damping <= 0.7f, Is.True, $"damping {damping} out of [0.1, 0.7]");

            Assert.That(values.TryGetValue("cutoff", out float cutoff), Is.True);
            Assert.That(800f <= cutoff && cutoff <= 6000f, Is.True, $"cutoff {cutoff} out of [800, 6000]");

            Assert.That(values.TryGetValue("velocity", out float velocity), Is.True);
            Assert.That(velocity, Is.EqualTo(0.65f).Within(1e-6f));

            if (mutateBaseline != null)
            {
                Assert.That(Math.Abs(pitch - 220f), Is.LessThanOrEqualTo((440f - 110f) * 0.15f + 1e-4f));
                Assert.That(Math.Abs(damping - 0.35f), Is.LessThanOrEqualTo((0.7f - 0.1f) * 0.15f + 1e-4f));
                Assert.That(Math.Abs(cutoff - 2400f), Is.LessThanOrEqualTo((6000f - 800f) * 0.15f + 1e-4f));
            }
        }

        [TestCase("0 0 0 0", 4_800, false)]
        [TestCase("0 1 0 0", 4_800, false)]
        [TestCase("0 1 0 0", 6_000, false)]
        [TestCase("0 1 0 0", 12_000, true)]
        [TestCase("1 0 0 0", 4_800, true)]
        public void CandidateRespectsSequencerTiming(string pattern, int frames, bool hit)
        {
            DspDrumPatternOptions options = new()
            {
                KickPattern = pattern,
                SnarePattern = "0",
                HatPattern = "0",
            };
            Assert.That(DspLoopRenderer.TryCreateDrumPatternModule(options, out DspModuleDefinition drums, out string moduleError), Is.True, moduleError);
            DspKnobRange[] ranges = { new("kick", "kickDecay", 0.09f, 0.1f) };
            // At 120 bpm and four steps per beat the second step starts at frame 6,000.
            const int SampleRate = 48_000;
            DspVibeDefinition vibe = new("Beat", drums, ranges, renderSeconds: frames / (float)SampleRate, sampleRate: SampleRate, candidateCount: 1);
            bool generated = DspVibeGenerator.TryGenerate(vibe, DspVibeAmount.Roll, 81UL, 1, out DspVibeBatchResult batch, out string error);
            Assert.That(generated, Is.True, error);
            DspVibeCandidate take = batch.AcceptedCount == 1 ? batch.Accepted[0] : batch.Rejected[0];

            // Keep the original node path so the seeded kick click uses the same random stream.
            Assert.That(DspModuleFlattener.TryFlatten(drums, out DspGraph graph, out _), Is.True);
            Assert.That(graph.TryFindNode("kick", out int kick), Is.True);
            Assert.That(graph.TryGetSource(kick, out DspSource source), Is.True);
            Assert.That(source.TrySetParameter("decay", take.KnobValues[0].Value), Is.True);
            bool rendered = DspLoopRenderer.TryRenderLoop(graph, vibe.SampleRate, 1, take.Seed, frames, out float[] pcm, out string renderError, warmupLoops: 0);
            Assert.That(rendered, Is.True, renderError);
            AudioLevelSummary first = AudioMeasure.MeasureLevel(pcm);
            Assert.That(0f < first.Peak, Is.EqualTo(hit));
            Assert.That(take.Features.Level.Peak, Is.EqualTo(first.Peak));
            Assert.That(take.Features.Level.Rms, Is.EqualTo(first.Rms));
            Assert.That(take.Rejection, Is.EqualTo(hit ? DspVibeRejectionReason.Accepted : DspVibeRejectionReason.Silent));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void AnUnwiredDrumStartsUnlessTheVibeMutesItsTrigger(bool muted)
        {
            DspModuleNodeDefinition drum = DspModuleNodeDefinition.ForSource("kick", () => new DspKickDrum());
            DspExposedKnob[] knobs = { new("strike", new("kick", "trigger"), 1f, 0f, 1f), new("decay", new("kick", "decay"), 0.2f, 0.1f, 0.3f) };
            DspModuleDefinition graph = new("One hit", new[] { drum }, Array.Empty<DspModuleEdgeDefinition>(), string.Empty, "kick", knobs);
            DspKnobLock[] locks = muted ? new[] { new DspKnobLock("kick", "strike", 0f) } : Array.Empty<DspKnobLock>();
            DspVibeDefinition vibe = new("Kick", graph, new[] { new DspKnobRange("kick", "decay", 0.1f, 0.2f) }, locks, candidateCount: 1);
            bool generated = DspVibeGenerator.TryGenerate(vibe, DspVibeAmount.Roll, 81UL, 1, out DspVibeBatchResult batch, out string error);
            Assert.That(generated, Is.True, error);
            Assert.That(batch.AcceptedCount, Is.EqualTo(muted ? 0 : 1));
            if (muted)
            {
                Assert.That(batch.Rejected[0].Rejection, Is.EqualTo(DspVibeRejectionReason.Silent));
            }
        }

        [Test]
        public void EveryCandidateStaysInsideRangesAndHonorsLocksAcrossAllAmounts()
        {
            DspVibeDefinition vibe = CreateSimplePluckVibe(candidateCount: 16);
            DspKnobValue[] baseline = { new("pitch", 220f), new("damping", 0.35f), new("cutoff", 2400f), new("velocity", 0.3f) };

            DspVibeAmount[] amounts = { DspVibeAmount.Mutate, DspVibeAmount.Explore, DspVibeAmount.Roll };
            foreach (DspVibeAmount amount in amounts)
            {
                bool ok = DspVibeGenerator.TryGenerate(vibe, amount, 12345UL, 8, out DspVibeBatchResult result, out string error, baseline);
                Assert.That(ok, Is.True, $"Amount {amount} failed: {error}");
                Assert.That(result != null, Is.True);
                Assert.That(result.TotalEvaluated, Is.EqualTo(16));
                Assert.That(0 < result.Selected.Count, Is.True);

                foreach (DspVibeCandidate candidate in result.Accepted)
                {
                    AssertCandidateMatchesRangesAndLocks(candidate, amount == DspVibeAmount.Mutate ? baseline : null);
                }

                foreach (DspVibeCandidate candidate in result.Rejected)
                {
                    AssertCandidateMatchesRangesAndLocks(candidate, amount == DspVibeAmount.Mutate ? baseline : null);
                }
            }
        }

        [Test]
        public void SameSeedProducesIdenticalBatch()
        {
            DspVibeDefinition vibe = CreateSimplePluckVibe(candidateCount: 12);

            bool firstOk = DspVibeGenerator.TryGenerate(vibe, DspVibeAmount.Roll, 987654321UL, 6, out DspVibeBatchResult first, out string firstError);
            bool secondOk = DspVibeGenerator.TryGenerate(vibe, DspVibeAmount.Roll, 987654321UL, 6, out DspVibeBatchResult second, out string secondError);

            Assert.That(firstOk, Is.True, firstError);
            Assert.That(secondOk, Is.True, secondError);
            Assert.That(second.Selected.Count, Is.EqualTo(first.Selected.Count));
            Assert.That(second.AcceptedCount, Is.EqualTo(first.AcceptedCount));
            Assert.That(second.RejectedCount, Is.EqualTo(first.RejectedCount));

            for (int i = 0; i < first.Selected.Count; ++i)
            {
                DspVibeCandidate a = first.Selected[i];
                DspVibeCandidate b = second.Selected[i];
                Assert.That(b.CandidateIndex, Is.EqualTo(a.CandidateIndex));
                Assert.That(b.Seed, Is.EqualTo(a.Seed));
                Assert.That(b.Features, Is.EqualTo(a.Features));
                Assert.That(b.KnobValues.Count, Is.EqualTo(a.KnobValues.Count));
                for (int k = 0; k < a.KnobValues.Count; ++k)
                {
                    Assert.That(b.KnobValues[k], Is.EqualTo(a.KnobValues[k]));
                }
            }
        }

        [Test]
        public void RejectionFiltersCatchPlantedDefects()
        {
            const int sampleRate = 24000;
            const int frameCount = 12000;
            DspVibeQualityGate gate = DspVibeQualityGate.Default;

            float[] silent = new float[frameCount];
            DspVibeFeatures silentFeatures = DspVibeGenerator.MeasureFeatures(silent, sampleRate, 1);
            Assert.That(DspVibeGenerator.EvaluateRejection(in silentFeatures, in gate), Is.EqualTo(DspVibeRejectionReason.Silent));

            float[] dcBiased = new float[frameCount];
            for (int i = 0; i < frameCount; ++i)
            {
                double env = Math.Exp(-4.0d * i / frameCount);
                dcBiased[i] = 0.08f + (float)(0.2d * env * Math.Sin(2d * Math.PI * 220d * i / sampleRate));
            }

            DspVibeFeatures dcFeatures = DspVibeGenerator.MeasureFeatures(dcBiased, sampleRate, 1);
            Assert.That(DspVibeGenerator.EvaluateRejection(in dcFeatures, in gate), Is.EqualTo(DspVibeRejectionReason.DcOffset));

            float[] clipped = new float[frameCount];
            for (int i = 0; i < frameCount; ++i)
            {
                double env = Math.Exp(-4.0d * i / frameCount);
                clipped[i] = (float)(1.35d * env * Math.Sin(2d * Math.PI * 220d * i / sampleRate));
            }

            DspVibeFeatures clippedFeatures = DspVibeGenerator.MeasureFeatures(clipped, sampleRate, 1);
            Assert.That(DspVibeGenerator.EvaluateRejection(in clippedFeatures, in gate), Is.EqualTo(DspVibeRejectionReason.Clipped));

            float[] nonFinite = new float[frameCount];
            nonFinite[100] = float.NaN;
            DspVibeFeatures nanFeatures = DspVibeGenerator.MeasureFeatures(nonFinite, sampleRate, 1);
            Assert.That(DspVibeGenerator.EvaluateRejection(in nanFeatures, in gate), Is.EqualTo(DspVibeRejectionReason.NonFinite));

            float[] overLoud = new float[frameCount];
            for (int i = 0; i < frameCount; ++i)
            {
                overLoud[i] = (i % 60) < 30 ? 0.95f : -0.95f;
            }

            DspVibeFeatures overLoudFeatures = DspVibeGenerator.MeasureFeatures(overLoud, sampleRate, 1);
            Assert.That(DspVibeGenerator.EvaluateRejection(in overLoudFeatures, in gate), Is.EqualTo(DspVibeRejectionReason.OverLoud));

            float[] staticSquare = new float[frameCount];
            for (int i = 0; i < frameCount; ++i)
            {
                staticSquare[i] = (i % 60) < 30 ? 0.25f : -0.25f;
            }

            DspVibeFeatures staticFeatures = DspVibeGenerator.MeasureFeatures(staticSquare, sampleRate, 1);
            Assert.That(DspVibeGenerator.EvaluateRejection(in staticFeatures, in gate), Is.EqualTo(DspVibeRejectionReason.Static));

            float[] healthy = new float[frameCount];
            for (int i = 0; i < frameCount; ++i)
            {
                double env = Math.Exp(-5.0d * i / frameCount);
                healthy[i] = (float)(0.5d * env * Math.Sin(2d * Math.PI * 330d * i / sampleRate));
            }

            DspVibeFeatures healthyFeatures = DspVibeGenerator.MeasureFeatures(healthy, sampleRate, 1);
            Assert.That(DspVibeGenerator.EvaluateRejection(in healthyFeatures, in gate), Is.EqualTo(DspVibeRejectionReason.Accepted));
        }

        [Test]
        public void RejectedCandidatesAreRecordedAndNotSilentlyRetried()
        {
            DspModuleNodeDefinition[] nodes = { DspModuleNodeDefinition.ForSource("osc", () =>
                {
                    DspPolyBlepOscillator osc = new();
                    osc.Waveform = DspWaveform.Saw;
                    osc.FrequencyHz = 220f;
                    osc.Gain = 0f;
                    return osc;
                }) };

            DspExposedKnob[] knobs = { new("gain", new("osc", "gain"), 0f, 0f, 1f) };
            DspModuleDefinition silentTemplate = new("SilentTemplate", nodes, Array.Empty<DspModuleEdgeDefinition>(), string.Empty, "osc", knobs);
            DspVibeDefinition vibe = new(
                "AlwaysSilent",
                silentTemplate,
                Array.Empty<DspKnobRange>(),
                new[] { new DspKnobLock("osc", "gain", 0f) },
                renderSeconds: 0.2f,
                sampleRate: 24000,
                channels: 1,
                candidateCount: 6
            );

            bool ok = DspVibeGenerator.TryGenerate(vibe, DspVibeAmount.Roll, 77UL, 4, out DspVibeBatchResult result, out string error);
            Assert.That(ok, Is.True, error);
            Assert.That(result.TotalEvaluated, Is.EqualTo(6));
            Assert.That(result.AcceptedCount, Is.EqualTo(0));
            Assert.That(result.RejectedCount, Is.EqualTo(6));
            Assert.That(result.Selected.Count, Is.EqualTo(0));

            foreach (DspVibeCandidate rejected in result.Rejected)
            {
                Assert.That(rejected.IsAccepted, Is.False);
                Assert.That(rejected.Rejection, Is.EqualTo(DspVibeRejectionReason.Silent));
            }
        }

        [Test]
        public void FactoryVibesPassTwentyCandidateBatches()
        {
            DspVibeDefinition[] factories =
            {
                DspFactoryVibes.CreateLofi(candidateCount: 20),
                DspFactoryVibes.CreateAtmospheric(candidateCount: 20),
                DspFactoryVibes.CreateDark(candidateCount: 20),
            };

            foreach (DspVibeDefinition vibe in factories)
            {
                bool ok = DspVibeGenerator.TryGenerate(vibe, DspVibeAmount.Roll, 20261202UL, 8, out DspVibeBatchResult result, out string error);
                Assert.That(ok, Is.True, $"{vibe.Name} failed: {error}");
                Assert.That(result.TotalEvaluated, Is.EqualTo(20), vibe.Name);
                Assert.That(
                    result.AcceptedCount,
                    Is.EqualTo(20),
                    $"{vibe.Name} had {result.RejectedCount} rejections (first: {(0 < result.Rejected.Count ? result.Rejected[0].Rejection.ToString() : "none")})"
                );
                Assert.That(0 < result.Selected.Count && result.Selected.Count <= 8, Is.True, vibe.Name);

                HashSet<int> occupiedCells = new();
                foreach (DspVibeCandidate picked in result.Selected)
                {
                    int cellKey = (picked.GridCellY * vibe.GridResolution) + picked.GridCellX;
                    Assert.That(occupiedCells.Add(cellKey), Is.True, $"{vibe.Name} selected duplicate grid cell ({picked.GridCellX}, {picked.GridCellY}).");
                }
            }
        }

        [Test]
        public void FarthestPointSelectionProducesDistinctCandidates()
        {
            DspVibeDefinition vibe = CreateSimplePluckVibe(candidateCount: 24);
            bool ok = DspVibeGenerator.TryGenerate(vibe, DspVibeAmount.Roll, 424242UL, 6, out DspVibeBatchResult result, out string error);
            Assert.That(ok, Is.True, error);
            Assert.That(result.Selected.Count, Is.EqualTo(6));

            HashSet<int> indices = new();
            foreach (DspVibeCandidate candidate in result.Selected)
            {
                Assert.That(indices.Add(candidate.CandidateIndex), Is.True);
            }

            float minCentroid = float.MaxValue;
            float maxCentroid = float.MinValue;
            foreach (DspVibeCandidate candidate in result.Selected)
            {
                if (candidate.Features.SpectralCentroidHz < minCentroid)
                {
                    minCentroid = candidate.Features.SpectralCentroidHz;
                }

                if (maxCentroid < candidate.Features.SpectralCentroidHz)
                {
                    maxCentroid = candidate.Features.SpectralCentroidHz;
                }
            }

            Assert.That(200f < (maxCentroid - minCentroid), Is.True, $"Expected centroid spread across selected batch, got [{minCentroid}, {maxCentroid}] Hz.");
        }

        [Test]
        public void DistributionShapesFollowExpectedBiasAndBounds()
        {
            const int draws = 2000;
            SfxXoshiro256StarStar uniformRng = new(101UL);
            SfxXoshiro256StarStar centeredRng = new(101UL);
            SfxXoshiro256StarStar lowRng = new(101UL);

            double uniformSum = 0d;
            double centeredSum = 0d;
            double lowSum = 0d;
            double uniformSqDiff = 0d;
            double centeredSqDiff = 0d;

            for (int i = 0; i < draws; ++i)
            {
                float u = DspVibeGenerator.SampleValue(ref uniformRng, 10f, 110f, DspKnobRangeShape.Uniform);
                float c = DspVibeGenerator.SampleValue(ref centeredRng, 10f, 110f, DspKnobRangeShape.Centered);
                float l = DspVibeGenerator.SampleValue(ref lowRng, 10f, 110f, DspKnobRangeShape.LowBiased);

                Assert.That(10f <= u && u <= 110f, Is.True);
                Assert.That(10f <= c && c <= 110f, Is.True);
                Assert.That(10f <= l && l <= 110f, Is.True);

                uniformSum += u;
                centeredSum += c;
                lowSum += l;
                uniformSqDiff += (u - 60d) * (u - 60d);
                centeredSqDiff += (c - 60d) * (c - 60d);
            }

            double uniformMean = uniformSum / draws;
            double centeredMean = centeredSum / draws;
            double lowMean = lowSum / draws;

            Assert.That(55d < uniformMean && uniformMean < 65d, Is.True, $"Uniform mean {uniformMean}");
            Assert.That(55d < centeredMean && centeredMean < 65d, Is.True, $"Centered mean {centeredMean}");
            Assert.That(lowMean < 50d, Is.True, $"LowBiased mean {lowMean} should be below midpoint");
            Assert.That(centeredSqDiff < (uniformSqDiff * 0.6d), Is.True, "Centered variance should be materially tighter than Uniform.");
        }

        [Test]
        public void LockOverridesRangeForSameKnob()
        {
            DspModuleDefinition template = CreateSimplePluckTemplate();
            DspKnobRange[] ranges = { new("pluck", "pitch", 110f, 440f, DspKnobRangeShape.Uniform) };
            DspKnobLock[] locks = { new("pluck", "pitch", 300f) };
            DspVibeDefinition vibe = new("LockWins", template, ranges, locks, renderSeconds: 0.25f, sampleRate: 24000, channels: 1, candidateCount: 6);

            bool ok = DspVibeGenerator.TryGenerate(vibe, DspVibeAmount.Roll, 555UL, 4, out DspVibeBatchResult result, out string error);
            Assert.That(ok, Is.True, error);
            Assert.That(result.AcceptedCount, Is.EqualTo(6));
            foreach (DspVibeCandidate candidate in result.Accepted)
            {
                Assert.That(candidate.KnobValues.Count, Is.EqualTo(1));
                Assert.That(candidate.KnobValues[0].Knob, Is.EqualTo("pitch"));
                Assert.That(candidate.KnobValues[0].Value, Is.EqualTo(300f).Within(1e-6f));
            }
        }

        [Test]
        public void InvalidVibeDefinitionsAreRefusedWithClearErrors()
        {
            DspModuleDefinition template = CreateSimplePluckTemplate();

            DspVibeDefinition unknownKnob = new("BadKnob", template, new[] { new DspKnobRange("pluck", "missing", 0f, 1f) });
            Assert.That(DspVibeGenerator.TryValidate(unknownKnob, out string unknownError), Is.False);
            Assert.That(unknownError, Does.Contain("missing"));

            DspVibeDefinition badPath = new("BadPath", template, new[] { new DspKnobRange("wrongNode", "pitch", 110f, 440f) });
            Assert.That(DspVibeGenerator.TryValidate(badPath, out string pathError), Is.False);
            Assert.That(pathError, Does.Contain("wrongNode"));

            DspVibeDefinition outOfBounds = new("OutOfBounds", template, new[] { new DspKnobRange("pluck", "pitch", 20f, 440f) });
            Assert.That(DspVibeGenerator.TryValidate(outOfBounds, out string boundsError), Is.False);
            Assert.That(boundsError, Does.Contain("exceeds exposed bounds"));

            DspVibeDefinition duplicateRange = new("DupRange", template, new[] { new DspKnobRange("pluck", "pitch", 110f, 220f), new DspKnobRange("pluck", "pitch", 220f, 440f) });
            Assert.That(DspVibeGenerator.TryValidate(duplicateRange, out string dupError), Is.False);
            Assert.That(dupError, Does.Contain("duplicate"));

            DspExposedKnob[] aliasedKnobs = { new("pitchA", new("pluck", "frequencyHz"), 220f, 80f, 880f), new("pitchB", new("pluck", "frequencyHz"), 220f, 80f, 880f) };
            DspModuleDefinition aliasedTemplate = new("Aliased", template.Nodes, template.Edges, template.InputNode, template.OutputNode, aliasedKnobs);
            DspVibeDefinition aliasedVibe = new(
                "AliasedVibe",
                aliasedTemplate,
                new[] { new DspKnobRange("pluck", "pitchA", 110f, 440f), new DspKnobRange("pluck", "pitchB", 110f, 440f) }
            );
            Assert.That(DspVibeGenerator.TryValidate(aliasedVibe, out string aliasError), Is.False);
            Assert.That(aliasError, Does.Contain("pluck.frequencyHz"));

            DspModuleDefinition sourceless = new("Sourceless", new[] { DspModuleNodeDefinition.ForJunction("io") }, Array.Empty<DspModuleEdgeDefinition>(), "io", "io");
            DspVibeDefinition sourcelessVibe = new("NoSource", sourceless, Array.Empty<DspKnobRange>());
            Assert.That(DspVibeGenerator.TryValidate(sourcelessVibe, out string sourceError), Is.False);
            Assert.That(sourceError, Does.Contain("source"));
        }

        [Test]
        public void ReferenceFeaturesPreferClosestCandidateFirst()
        {
            DspVibeDefinition baseVibe = CreateSimplePluckVibe(candidateCount: 12);
            bool seedOk = DspVibeGenerator.TryGenerate(baseVibe, DspVibeAmount.Roll, 31415UL, 4, out DspVibeBatchResult baseline, out string seedError);
            Assert.That(seedOk, Is.True, seedError);
            Assert.That(2 <= baseline.Accepted.Count, Is.True);

            DspVibeCandidate target = baseline.Accepted[baseline.Accepted.Count - 1];
            DspVibeDefinition guided = new(
                "GuidedPluck",
                baseVibe.Template,
                baseVibe.Ranges,
                baseVibe.Locks,
                baseVibe.RenderSeconds,
                baseVibe.SampleRate,
                baseVibe.Channels,
                baseVibe.CandidateCount,
                baseVibe.GridAxisX,
                baseVibe.GridAxisY,
                baseVibe.GridResolution,
                baseVibe.QualityGate,
                target.Features
            );

            bool guidedOk = DspVibeGenerator.TryGenerate(guided, DspVibeAmount.Roll, 31415UL, 4, out DspVibeBatchResult guidedResult, out string guidedError);
            Assert.That(guidedOk, Is.True, guidedError);
            Assert.That(guidedResult.Selected[0].CandidateIndex, Is.EqualTo(target.CandidateIndex));
        }

        [Test]
        public void BatchedCandidateFeaturesMatchFreshSingleRender()
        {
            DspVibeDefinition vibe = CreateSimplePluckVibe(candidateCount: 8);
            bool ok = DspVibeGenerator.TryGenerate(vibe, DspVibeAmount.Roll, 7777UL, 4, out DspVibeBatchResult batch, out string error);
            Assert.That(ok, Is.True, error);
            Assert.That(batch.AcceptedCount, Is.EqualTo(8));

            DspVibeCandidate last = batch.Accepted[batch.Accepted.Count - 1];

            DspKnobLock[] lockedToLast = new DspKnobLock[last.KnobValues.Count];
            for (int i = 0; i < last.KnobValues.Count; ++i)
            {
                lockedToLast[i] = new DspKnobLock(string.Empty, last.KnobValues[i].Knob, last.KnobValues[i].Value);
            }

            DspVibeDefinition single = new(
                "SingleReplay",
                vibe.Template,
                Array.Empty<DspKnobRange>(),
                lockedToLast,
                vibe.RenderSeconds,
                vibe.SampleRate,
                vibe.Channels,
                candidateCount: 1
            );

            bool replayOk = DspVibeGenerator.TryGenerate(single, DspVibeAmount.Mutate, last.Seed, 1, out DspVibeBatchResult replay, out string replayError);
            Assert.That(replayOk, Is.True, replayError);
            Assert.That(replay.AcceptedCount, Is.EqualTo(1));
            Assert.That(replay.Accepted[0].Features, Is.EqualTo(last.Features));
        }
    }
}
