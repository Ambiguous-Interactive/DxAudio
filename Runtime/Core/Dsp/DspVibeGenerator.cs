namespace WallstopStudios.DxAudio
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Engine-free vibe generator: samples constrained knob values, renders candidates offline via
    /// <see cref="DspRenderer"/>, measures acoustic features via <see cref="AudioMeasure"/>, records rejections
    /// without silent retry, keeps the best candidate per 2D feature grid cell, and selects the most diverse subset
    /// via farthest-point sampling.
    /// </summary>
    public static class DspVibeGenerator
    {
        private const int RenderBlockFrames = 256;
        private const float MutateFraction = 0.15f;
        private const ulong MutateRngDomain = 0x4D55544154453031UL;
        private const ulong ExploreRngDomain = 0x4558504C4F524532UL;
        private const ulong RollRngDomain = 0x524F4C4C524E4733UL;
        private const ulong RollAudioSeedDomain = 0x524F4C4C41554434UL;
        private const ulong ExploreAudioSeedDomain = 0x4558504C41554435UL;

        /// <summary>Validates <paramref name="vibe"/>, including template flattening and source presence, without rendering any audio.</summary>
        public static bool TryValidate(DspVibeDefinition vibe, out string error)
        {
            if (!TryBuildKnobPlans(vibe, null, out _, out string planError))
            {
                error = planError;
                return false;
            }

            if (!DspModuleFlattener.TryFlatten(vibe.Template, out _, out DspModuleFlattenResult flattened))
            {
                error = 0 < flattened.Problems.Count ? flattened.Problems[0] : "Template graph failed to flatten.";
                return false;
            }

            if (!flattened.HasSources)
            {
                error = "Vibe template graph must contain at least one source node.";
                return false;
            }

            error = string.Empty;
            return true;
        }

        /// <summary>Samples one value inside [<paramref name="minimum"/>, <paramref name="maximum"/>] using <paramref name="shape"/>.</summary>
        public static float SampleValue(ref SfxXoshiro256StarStar rng, float minimum, float maximum, DspKnobRangeShape shape)
        {
            if (!AudioMath.IsFinite(minimum) || !AudioMath.IsFinite(maximum) || maximum <= minimum)
            {
                return minimum;
            }

            double unit;
            switch (shape)
            {
                case DspKnobRangeShape.Uniform:
                    unit = rng.NextDouble();
                    break;
                case DspKnobRangeShape.Centered:
                    unit = (rng.NextDouble() + rng.NextDouble() + rng.NextDouble()) / 3.0d;
                    break;
                case DspKnobRangeShape.LowBiased:
                    double raw = rng.NextDouble();
                    unit = raw * raw;
                    break;
                default:
                    unit = rng.NextDouble();
                    break;
            }

            double span = (double)maximum - minimum;
            float value = (float)(minimum + (span * unit));
            if (value < minimum)
            {
                return minimum;
            }

            if (maximum < value)
            {
                return maximum;
            }

            return value;
        }

        /// <summary>Measures time-domain and spectral acoustic features from an interleaved PCM buffer.</summary>
        public static DspVibeFeatures MeasureFeatures(float[] samples, int sampleRate, int channels = 1)
        {
            AudioLevelSummary level = AudioMeasure.MeasureLevel(samples, channels);
            if (level.FrameCount <= 0 || level.HasNonFinite)
            {
                return new DspVibeFeatures(level, 0f, false, 0f, false, 0f, false, 0f, false);
            }

            bool hasCentroid = AudioMeasure.TryMeasureSpectralCentroid(samples, sampleRate, out float centroidHz, channels);
            bool hasFlatness = AudioMeasure.TryMeasureSpectralFlatness(samples, sampleRate, out float flatness, channels);
            bool hasT60 = AudioMeasure.TryMeasureT60Seconds(samples, sampleRate, out float t60Seconds, channels);
            bool hasAttack = AudioMeasure.TryMeasureAttackSeconds(samples, sampleRate, out float attackSeconds, channels);

            return new DspVibeFeatures(
                level,
                hasCentroid ? centroidHz : 0f,
                hasCentroid,
                hasFlatness ? flatness : 0f,
                hasFlatness,
                hasT60 ? t60Seconds : 0f,
                hasT60,
                hasAttack ? attackSeconds : 0f,
                hasAttack
            );
        }

        /// <summary>Evaluates <paramref name="features"/> against <paramref name="gate"/> and returns the primary rejection reason or <see cref="DspVibeRejectionReason.Accepted"/>.</summary>
        public static DspVibeRejectionReason EvaluateRejection(in DspVibeFeatures features, in DspVibeQualityGate gate)
        {
            AudioLevelSummary level = features.Level;
            if (level.HasNonFinite || !AudioMath.IsFinite(level.Rms) || !AudioMath.IsFinite(level.Peak) || !AudioMath.IsFinite(level.DcOffset))
            {
                return DspVibeRejectionReason.NonFinite;
            }

            if (level.FrameCount <= 0 || level.Rms <= 0f || level.RmsDecibels < gate.MinimumRmsDecibels)
            {
                return DspVibeRejectionReason.Silent;
            }

            if (gate.MaximumPeak < level.Peak)
            {
                return DspVibeRejectionReason.Clipped;
            }

            if (gate.MaximumDcOffset < Math.Abs(level.DcOffset))
            {
                return DspVibeRejectionReason.DcOffset;
            }

            if (gate.MaximumRmsDecibels < level.RmsDecibels)
            {
                return DspVibeRejectionReason.OverLoud;
            }

            if (gate.RequireDecayOrCrest && !features.HasT60 && level.CrestDecibels < gate.MinimumStaticCrestDecibels)
            {
                return DspVibeRejectionReason.Static;
            }

            return DspVibeRejectionReason.Accepted;
        }

        /// <summary>Generates, renders, measures, filters, grids, and diversity-selects candidates for <paramref name="vibe"/>.</summary>
        public static bool TryGenerate(
            DspVibeDefinition vibe,
            DspVibeAmount amount,
            ulong seed,
            int selectCount,
            out DspVibeBatchResult result,
            out string error,
            IReadOnlyList<DspKnobValue> currentValues = null
        )
        {
            if (amount != DspVibeAmount.Mutate && amount != DspVibeAmount.Explore && amount != DspVibeAmount.Roll)
            {
                result = null;
                error = "Vibe amount must be Mutate, Explore, or Roll.";
                return false;
            }

            if (selectCount < 1)
            {
                result = null;
                error = "Select count must be at least 1.";
                return false;
            }

            if (!TryBuildKnobPlans(vibe, currentValues, out KnobPlan[] plans, out string planError))
            {
                result = null;
                error = planError;
                return false;
            }

            if (!DspModuleFlattener.TryFlatten(vibe.Template, out DspGraph graph, out DspModuleFlattenResult flattened))
            {
                string firstProblem = 0 < flattened.Problems.Count ? flattened.Problems[0] : "Template graph failed to flatten.";
                result = null;
                error = firstProblem;
                return false;
            }

            if (!flattened.HasSources)
            {
                result = null;
                error = "Vibe template graph must contain at least one source node.";
                return false;
            }

            long totalFramesLong = (long)Math.Round((double)vibe.RenderSeconds * vibe.SampleRate, MidpointRounding.AwayFromZero);
            if (totalFramesLong < 1L)
            {
                totalFramesLong = 1L;
            }

            long totalSamplesLong = totalFramesLong * vibe.Channels;
            if (int.MaxValue < totalSamplesLong)
            {
                result = null;
                error = "Render duration exceeds supported PCM buffer size.";
                return false;
            }

            int totalFrames = (int)totalFramesLong;
            float[] pcm = new float[(int)totalSamplesLong];
            DspRenderer renderer = new();
            DspVibeQualityGate gate = vibe.QualityGate;
            int nodeCount = graph.NodeCount;
            bool[] explicitlyTriggered = new bool[nodeCount];
            bool[] hasVelocityOverride = new bool[nodeCount];
            float[] velocityOverrides = new float[nodeCount];

            List<DspVibeCandidate> accepted = new(vibe.CandidateCount);
            List<DspVibeCandidate> rejected = new();

            for (int candidateIndex = 0; candidateIndex < vibe.CandidateCount; ++candidateIndex)
            {
                ulong candidateSeed = DeriveCandidateAudioSeed(seed, amount, candidateIndex);
                DspKnobValue[] knobValues = SampleCandidateKnobs(plans, seed, amount, candidateIndex);

                if (0 < candidateIndex && renderer.IsPrepared)
                {
                    renderer.Reset();
                }

                renderer.ClearEvents();

                bool prepared = renderer.TryPrepare(
                    graph,
                    flattened.InputNode,
                    flattened.OutputNode,
                    vibe.SampleRate,
                    RenderBlockFrames,
                    vibe.Channels,
                    candidateSeed,
                    totalFrames,
                    out _
                );

                if (!prepared)
                {
                    rejected.Add(
                        new DspVibeCandidate(
                            candidateIndex,
                            candidateSeed,
                            knobValues,
                            new DspVibeFeatures(),
                            DspVibeRejectionReason.RenderFailed,
                            float.NegativeInfinity,
                            -1,
                            -1,
                            vibe.RenderSeconds,
                            vibe.SampleRate,
                            vibe.Channels
                        )
                    );
                    continue;
                }

                Array.Clear(explicitlyTriggered, 0, nodeCount);
                Array.Clear(hasVelocityOverride, 0, nodeCount);
                Array.Clear(velocityOverrides, 0, nodeCount);

                bool scheduledAll = true;
                int planCount = plans.Length;
                for (int planIndex = 0; planIndex < planCount; ++planIndex)
                {
                    KnobPlan plan = plans[planIndex];
                    float knobValue = knobValues[planIndex].Value;
                    if (!renderer.TryScheduleParameter(0L, plan.Exposed.NodePath, plan.Exposed.ParameterKey, knobValue))
                    {
                        scheduledAll = false;
                        break;
                    }

                    if (graph.TryFindNode(plan.Exposed.NodePath, out int nodeIndex) && graph.TryGetSource(nodeIndex, out _))
                    {
                        if (string.Equals(plan.Exposed.ParameterKey, "trigger", StringComparison.Ordinal))
                        {
                            explicitlyTriggered[nodeIndex] = true;
                        }
                        else if (string.Equals(plan.Exposed.ParameterKey, "velocity", StringComparison.Ordinal))
                        {
                            hasVelocityOverride[nodeIndex] = true;
                            velocityOverrides[nodeIndex] = knobValue;
                        }
                    }
                }

                if (scheduledAll)
                {
                    for (int nodeIndex = 0; nodeIndex < nodeCount; ++nodeIndex)
                    {
                        if (explicitlyTriggered[nodeIndex] || !graph.TryGetSource(nodeIndex, out DspSource source))
                        {
                            continue;
                        }

                        float triggerValue = hasVelocityOverride[nodeIndex]
                            ? velocityOverrides[nodeIndex]
                            : (source.TryGetParameter("velocity", out float velocity) ? velocity : 1f);
                        if (0f < triggerValue)
                        {
                            string sourcePath = graph.GetNodePath(nodeIndex);
                            if (!renderer.TryScheduleParameter(0L, sourcePath, "trigger", triggerValue))
                            {
                                scheduledAll = false;
                                break;
                            }
                        }
                    }
                }

                if (!scheduledAll || !TryRenderIntoBuffer(renderer, pcm, totalFrames, vibe.Channels))
                {
                    rejected.Add(
                        new DspVibeCandidate(
                            candidateIndex,
                            candidateSeed,
                            knobValues,
                            new DspVibeFeatures(),
                            DspVibeRejectionReason.RenderFailed,
                            float.NegativeInfinity,
                            -1,
                            -1,
                            vibe.RenderSeconds,
                            vibe.SampleRate,
                            vibe.Channels
                        )
                    );
                    continue;
                }

                DspVibeFeatures features = MeasureFeatures(pcm, vibe.SampleRate, vibe.Channels);
                DspVibeRejectionReason rejection = EvaluateRejection(in features, in gate);
                if (rejection != DspVibeRejectionReason.Accepted)
                {
                    rejected.Add(
                        new DspVibeCandidate(
                            candidateIndex,
                            candidateSeed,
                            knobValues,
                            features,
                            rejection,
                            float.NegativeInfinity,
                            -1,
                            -1,
                            vibe.RenderSeconds,
                            vibe.SampleRate,
                            vibe.Channels
                        )
                    );
                    continue;
                }

                DspVibeFeatures referenceFeatures = vibe.ReferenceFeatures;
                float score = ComputeQualityScore(in features, in gate, vibe.HasReferenceFeatures, in referenceFeatures);
                accepted.Add(
                    new DspVibeCandidate(
                        candidateIndex,
                        candidateSeed,
                        knobValues,
                        features,
                        DspVibeRejectionReason.Accepted,
                        score,
                        -1,
                        -1,
                        vibe.RenderSeconds,
                        vibe.SampleRate,
                        vibe.Channels
                    )
                );
            }

            List<DspVibeCandidate> griddedAccepted = AssignGridCells(accepted, vibe.GridAxisX, vibe.GridAxisY, vibe.GridResolution, out List<DspVibeCandidate> elites);
            List<DspVibeCandidate> selected = SelectDiverse(elites, griddedAccepted, selectCount);

            result = new DspVibeBatchResult(seed, amount, selected, griddedAccepted, rejected);
            error = string.Empty;
            return true;
        }

        private static ulong DeriveCandidateAudioSeed(ulong rootSeed, DspVibeAmount amount, int candidateIndex)
        {
            ulong indexKey = (ulong)candidateIndex;
            switch (amount)
            {
                case DspVibeAmount.Mutate:
                    return rootSeed;
                case DspVibeAmount.Explore:
                    return SfxRandomSeeds.Derive(rootSeed, ExploreAudioSeedDomain, indexKey);
                case DspVibeAmount.Roll:
                    return SfxRandomSeeds.Derive(rootSeed, RollAudioSeedDomain, indexKey);
                default:
                    return SfxRandomSeeds.Derive(rootSeed, indexKey);
            }
        }

        private static DspKnobValue[] SampleCandidateKnobs(KnobPlan[] plans, ulong rootSeed, DspVibeAmount amount, int candidateIndex)
        {
            ulong domain = amount == DspVibeAmount.Mutate ? MutateRngDomain : (amount == DspVibeAmount.Explore ? ExploreRngDomain : RollRngDomain);
            ulong streamSeed = SfxRandomSeeds.Derive(rootSeed, domain, (ulong)candidateIndex);
            SfxXoshiro256StarStar rng = new(streamSeed);

            int planCount = plans.Length;
            DspKnobValue[] values = new DspKnobValue[planCount];
            for (int index = 0; index < planCount; ++index)
            {
                KnobPlan plan = plans[index];
                float sampled;
                if (plan.IsLocked)
                {
                    sampled = plan.LockedValue;
                }
                else if (amount == DspVibeAmount.Mutate)
                {
                    double span = (double)plan.MaximumValue - plan.MinimumValue;
                    double maxDelta = span * MutateFraction;
                    double offset = ((rng.NextDouble() * 2.0d) - 1.0d) * maxDelta;
                    double nudged = plan.BaselineValue + offset;
                    if (nudged < plan.MinimumValue)
                    {
                        sampled = plan.MinimumValue;
                    }
                    else if (plan.MaximumValue < nudged)
                    {
                        sampled = plan.MaximumValue;
                    }
                    else
                    {
                        sampled = (float)nudged;
                    }
                }
                else if (amount == DspVibeAmount.Explore)
                {
                    sampled = SampleValue(ref rng, plan.MinimumValue, plan.MaximumValue, DspKnobRangeShape.Uniform);
                }
                else
                {
                    sampled = SampleValue(ref rng, plan.MinimumValue, plan.MaximumValue, plan.Shape);
                }

                values[index] = new DspKnobValue(plan.Exposed.Name, sampled);
            }

            return values;
        }

        private static bool TryRenderIntoBuffer(DspRenderer renderer, float[] buffer, int totalFrames, int channels)
        {
            int rendered = 0;
            while (!renderer.IsComplete && rendered < totalFrames)
            {
                int remaining = totalFrames - rendered;
                int wrote = renderer.Render(remaining, buffer, rendered * channels);
                if (wrote <= 0)
                {
                    return false;
                }

                rendered += wrote;
            }

            return rendered == totalFrames;
        }

        private static float ComputeQualityScore(in DspVibeFeatures features, in DspVibeQualityGate gate, bool hasReference, in DspVibeFeatures reference)
        {
            if (hasReference)
            {
                double distance = ComputeFeatureDistance(in features, in reference);
                return (float)(-distance);
            }

            AudioLevelSummary level = features.Level;
            double headroomScore = Math.Max(0d, (double)gate.MaximumPeak - level.Peak);
            double dcScore = Math.Max(0d, 1d - (Math.Abs(level.DcOffset) / Math.Max(1e-5d, gate.MaximumDcOffset)));
            double rmsMidpoint = 0.5d * ((double)gate.MinimumRmsDecibels + gate.MaximumRmsDecibels);
            double rmsSpan = Math.Max(1d, 0.5d * ((double)gate.MaximumRmsDecibels - gate.MinimumRmsDecibels));
            double rmsScore = Math.Max(0d, 1d - (Math.Abs(level.RmsDecibels - rmsMidpoint) / rmsSpan));
            double crestScore = Math.Min(1d, Math.Max(0d, level.CrestDecibels / 18d));

            return (float)(headroomScore + dcScore + rmsScore + crestScore);
        }

        private static double ComputeFeatureDistance(in DspVibeFeatures a, in DspVibeFeatures b)
        {
            double centroid = (a.GetAxisValue(DspVibeFeatureAxis.CentroidHz) - b.GetAxisValue(DspVibeFeatureAxis.CentroidHz)) / 4000d;
            double t60 = (a.GetAxisValue(DspVibeFeatureAxis.T60Seconds) - b.GetAxisValue(DspVibeFeatureAxis.T60Seconds)) / 1.5d;
            double flatness = a.GetAxisValue(DspVibeFeatureAxis.SpectralFlatness) - b.GetAxisValue(DspVibeFeatureAxis.SpectralFlatness);
            double crest = (a.GetAxisValue(DspVibeFeatureAxis.CrestDecibels) - b.GetAxisValue(DspVibeFeatureAxis.CrestDecibels)) / 18d;
            double attack = (a.GetAxisValue(DspVibeFeatureAxis.AttackSeconds) - b.GetAxisValue(DspVibeFeatureAxis.AttackSeconds)) / 0.25d;
            double rms = (a.GetAxisValue(DspVibeFeatureAxis.RmsDecibels) - b.GetAxisValue(DspVibeFeatureAxis.RmsDecibels)) / 30d;

            return Math.Sqrt((centroid * centroid) + (t60 * t60) + (flatness * flatness) + (crest * crest) + (attack * attack) + (rms * rms));
        }

        private static List<DspVibeCandidate> AssignGridCells(
            List<DspVibeCandidate> accepted,
            DspVibeFeatureAxis axisX,
            DspVibeFeatureAxis axisY,
            int resolution,
            out List<DspVibeCandidate> elites
        )
        {
            int count = accepted.Count;
            if (count == 0)
            {
                elites = new List<DspVibeCandidate>();
                return new List<DspVibeCandidate>();
            }

            float minX = float.MaxValue;
            float maxX = float.MinValue;
            float minY = float.MaxValue;
            float maxY = float.MinValue;

            foreach (DspVibeCandidate candidate in accepted)
            {
                float x = candidate.Features.GetAxisValue(axisX);
                float y = candidate.Features.GetAxisValue(axisY);
                if (x < minX)
                {
                    minX = x;
                }

                if (maxX < x)
                {
                    maxX = x;
                }

                if (y < minY)
                {
                    minY = y;
                }

                if (maxY < y)
                {
                    maxY = y;
                }
            }

            double spanX = (double)maxX - minX;
            double spanY = (double)maxY - minY;
            DspVibeCandidate[] cellBest = new DspVibeCandidate[resolution * resolution];
            List<DspVibeCandidate> updated = new(count);

            foreach (DspVibeCandidate candidate in accepted)
            {
                int cellX = BucketIndex(candidate.Features.GetAxisValue(axisX), minX, spanX, resolution);
                int cellY = BucketIndex(candidate.Features.GetAxisValue(axisY), minY, spanY, resolution);
                DspVibeCandidate placed = candidate.WithGridCell(cellX, cellY);
                updated.Add(placed);

                int cellIndex = (cellY * resolution) + cellX;
                DspVibeCandidate existing = cellBest[cellIndex];
                if (existing == null || existing.QualityScore < placed.QualityScore)
                {
                    cellBest[cellIndex] = placed;
                }
            }

            List<DspVibeCandidate> eliteList = new();
            foreach (DspVibeCandidate winner in cellBest)
            {
                if (winner != null)
                {
                    eliteList.Add(winner);
                }
            }

            elites = eliteList;
            return updated;
        }

        private static List<DspVibeCandidate> SelectDiverse(List<DspVibeCandidate> elites, List<DspVibeCandidate> allAccepted, int selectCount)
        {
            if (elites.Count == 0)
            {
                return new List<DspVibeCandidate>();
            }

            FeatureBounds bounds = ComputeNormalizedBounds(allAccepted);
            int targetCount = Math.Min(selectCount, elites.Count);
            List<DspVibeCandidate> selected = new(targetCount);
            HashSet<int> chosenIndices = new();

            AddByFarthestPoint(elites, selected, chosenIndices, targetCount, in bounds);
            return selected;
        }

        private static void AddByFarthestPoint(List<DspVibeCandidate> pool, List<DspVibeCandidate> selected, HashSet<int> chosenIndices, int targetCount, in FeatureBounds bounds)
        {
            while (selected.Count < targetCount)
            {
                DspVibeCandidate best = null;
                double bestDistance = -1d;

                foreach (DspVibeCandidate candidate in pool)
                {
                    if (chosenIndices.Contains(candidate.CandidateIndex))
                    {
                        continue;
                    }

                    if (selected.Count == 0)
                    {
                        if (
                            best == null
                            || best.QualityScore < candidate.QualityScore
                            || (best.QualityScore.Equals(candidate.QualityScore) && candidate.CandidateIndex < best.CandidateIndex)
                        )
                        {
                            best = candidate;
                        }

                        continue;
                    }

                    double minDistance = double.MaxValue;
                    foreach (DspVibeCandidate picked in selected)
                    {
                        double distance = NormalizedDistance(candidate.Features, picked.Features, in bounds);
                        if (distance < minDistance)
                        {
                            minDistance = distance;
                        }
                    }

                    if (
                        best == null
                        || bestDistance < minDistance
                        || (
                            Math.Abs(minDistance - bestDistance) <= 1e-9d
                            && (best.QualityScore < candidate.QualityScore || (best.QualityScore.Equals(candidate.QualityScore) && candidate.CandidateIndex < best.CandidateIndex))
                        )
                    )
                    {
                        best = candidate;
                        bestDistance = minDistance;
                    }
                }

                if (best == null)
                {
                    break;
                }

                selected.Add(best);
                chosenIndices.Add(best.CandidateIndex);
            }
        }

        private static FeatureBounds ComputeNormalizedBounds(List<DspVibeCandidate> candidates)
        {
            double[] mins = { double.MaxValue, double.MaxValue, double.MaxValue, double.MaxValue, double.MaxValue, double.MaxValue };
            double[] maxs = { double.MinValue, double.MinValue, double.MinValue, double.MinValue, double.MinValue, double.MinValue };

            foreach (DspVibeCandidate candidate in candidates)
            {
                DspVibeFeatures f = candidate.Features;
                UpdateMinMax(0, f.GetAxisValue(DspVibeFeatureAxis.CentroidHz), mins, maxs);
                UpdateMinMax(1, f.GetAxisValue(DspVibeFeatureAxis.T60Seconds), mins, maxs);
                UpdateMinMax(2, f.GetAxisValue(DspVibeFeatureAxis.SpectralFlatness), mins, maxs);
                UpdateMinMax(3, f.GetAxisValue(DspVibeFeatureAxis.CrestDecibels), mins, maxs);
                UpdateMinMax(4, f.GetAxisValue(DspVibeFeatureAxis.AttackSeconds), mins, maxs);
                UpdateMinMax(5, f.GetAxisValue(DspVibeFeatureAxis.RmsDecibels), mins, maxs);
            }

            return new FeatureBounds(
                SpanOrOne(mins[0], maxs[0]),
                SpanOrOne(mins[1], maxs[1]),
                SpanOrOne(mins[2], maxs[2]),
                SpanOrOne(mins[3], maxs[3]),
                SpanOrOne(mins[4], maxs[4]),
                SpanOrOne(mins[5], maxs[5])
            );
        }

        private static void UpdateMinMax(int index, float value, double[] mins, double[] maxs)
        {
            if (value < mins[index])
            {
                mins[index] = value;
            }

            if (maxs[index] < value)
            {
                maxs[index] = value;
            }
        }

        private static double SpanOrOne(double min, double max)
        {
            double span = max - min;
            return 1e-6d < span ? span : 1d;
        }

        private static double NormalizedDistance(in DspVibeFeatures a, in DspVibeFeatures b, in FeatureBounds bounds)
        {
            double d0 = (a.GetAxisValue(DspVibeFeatureAxis.CentroidHz) - b.GetAxisValue(DspVibeFeatureAxis.CentroidHz)) / bounds.SpanCentroid;
            double d1 = (a.GetAxisValue(DspVibeFeatureAxis.T60Seconds) - b.GetAxisValue(DspVibeFeatureAxis.T60Seconds)) / bounds.SpanT60;
            double d2 = (a.GetAxisValue(DspVibeFeatureAxis.SpectralFlatness) - b.GetAxisValue(DspVibeFeatureAxis.SpectralFlatness)) / bounds.SpanFlatness;
            double d3 = (a.GetAxisValue(DspVibeFeatureAxis.CrestDecibels) - b.GetAxisValue(DspVibeFeatureAxis.CrestDecibels)) / bounds.SpanCrest;
            double d4 = (a.GetAxisValue(DspVibeFeatureAxis.AttackSeconds) - b.GetAxisValue(DspVibeFeatureAxis.AttackSeconds)) / bounds.SpanAttack;
            double d5 = (a.GetAxisValue(DspVibeFeatureAxis.RmsDecibels) - b.GetAxisValue(DspVibeFeatureAxis.RmsDecibels)) / bounds.SpanRms;
            return Math.Sqrt((d0 * d0) + (d1 * d1) + (d2 * d2) + (d3 * d3) + (d4 * d4) + (d5 * d5));
        }

        private static int BucketIndex(float value, float min, double span, int resolution)
        {
            if (span <= 1e-9d || resolution <= 1)
            {
                return 0;
            }

            double normalized = ((double)value - min) / span;
            int bucket = (int)Math.Floor(normalized * resolution);
            if (bucket < 0)
            {
                return 0;
            }

            if (resolution <= bucket)
            {
                return resolution - 1;
            }

            return bucket;
        }

        private static bool TryBuildKnobPlans(DspVibeDefinition vibe, IReadOnlyList<DspKnobValue> currentValues, out KnobPlan[] plans, out string error)
        {
            if (vibe == null)
            {
                plans = null;
                error = "Vibe definition must not be null.";
                return false;
            }

            if (vibe.Template == null)
            {
                plans = null;
                error = "Vibe template graph must not be null.";
                return false;
            }

            if (!AudioMath.IsFinite(vibe.RenderSeconds) || vibe.RenderSeconds < 0.01f || 30f < vibe.RenderSeconds)
            {
                plans = null;
                error = "Vibe render duration must be between 0.01 and 30 seconds.";
                return false;
            }

            if (vibe.SampleRate < 8_000 || 192_000 < vibe.SampleRate)
            {
                plans = null;
                error = "Vibe sample rate must be between 8,000 and 192,000 Hz.";
                return false;
            }

            if (vibe.Channels < 1 || 2 < vibe.Channels)
            {
                plans = null;
                error = "Vibe channel count must be 1 or 2.";
                return false;
            }

            if (vibe.CandidateCount < 1 || DspVibeDefinition.MaximumCandidateCount < vibe.CandidateCount)
            {
                plans = null;
                error = $"Vibe candidate count must be between 1 and {DspVibeDefinition.MaximumCandidateCount}.";
                return false;
            }

            if (vibe.GridResolution < 1 || DspVibeDefinition.MaximumGridResolution < vibe.GridResolution)
            {
                plans = null;
                error = $"Vibe grid resolution must be between 1 and {DspVibeDefinition.MaximumGridResolution}.";
                return false;
            }

            if (!IsValidAxis(vibe.GridAxisX) || !IsValidAxis(vibe.GridAxisY))
            {
                plans = null;
                error = "Vibe grid axes must be valid feature axes.";
                return false;
            }

            if (!vibe.QualityGate.IsValid)
            {
                plans = null;
                error = "Vibe quality gate thresholds are invalid.";
                return false;
            }

            Dictionary<string, DspExposedKnob> exposedByName = new(StringComparer.Ordinal);
            IReadOnlyList<DspExposedKnob> exposedKnobs = vibe.Template.ExposedKnobs;
            for (int index = 0; index < exposedKnobs.Count; ++index)
            {
                DspExposedKnob knob = exposedKnobs[index];
                if (string.IsNullOrWhiteSpace(knob.Name))
                {
                    continue;
                }

                exposedByName[knob.Name] = knob;
            }

            Dictionary<string, float> currentByName = new(StringComparer.Ordinal);
            if (currentValues != null)
            {
                for (int index = 0; index < currentValues.Count; ++index)
                {
                    DspKnobValue value = currentValues[index];
                    if (!string.IsNullOrWhiteSpace(value.Knob) && AudioMath.IsFinite(value.Value))
                    {
                        currentByName[value.Knob] = value.Value;
                    }
                }
            }

            Dictionary<string, KnobPlan> planByName = new(StringComparer.Ordinal);
            List<string> orderedNames = new();

            IReadOnlyList<DspKnobRange> ranges = vibe.Ranges;
            for (int index = 0; index < ranges.Count; ++index)
            {
                DspKnobRange range = ranges[index];
                if (string.IsNullOrWhiteSpace(range.Knob))
                {
                    plans = null;
                    error = $"Vibe range at index {index} has an empty knob name.";
                    return false;
                }

                if (!exposedByName.TryGetValue(range.Knob, out DspExposedKnob exposed))
                {
                    plans = null;
                    error = $"Vibe range references unknown exposed knob \"{range.Knob}\".";
                    return false;
                }

                if (!string.IsNullOrWhiteSpace(range.NodePath) && !string.Equals(range.NodePath, exposed.NodePath, StringComparison.Ordinal))
                {
                    plans = null;
                    error = $"Vibe range for knob \"{range.Knob}\" specifies node path \"{range.NodePath}\", but the exposed knob targets \"{exposed.NodePath}\".";
                    return false;
                }

                if (!range.HasValidBounds)
                {
                    plans = null;
                    error = $"Vibe range for knob \"{range.Knob}\" has invalid bounds [{range.MinimumValue}, {range.MaximumValue}].";
                    return false;
                }

                if (!exposed.Contains(range.MinimumValue) || !exposed.Contains(range.MaximumValue))
                {
                    plans = null;
                    error =
                        $"Vibe range [{range.MinimumValue}, {range.MaximumValue}] for knob \"{range.Knob}\" exceeds exposed bounds [{exposed.MinimumValue}, {exposed.MaximumValue}].";
                    return false;
                }

                if (!IsValidShape(range.Shape))
                {
                    plans = null;
                    error = $"Vibe range for knob \"{range.Knob}\" has an invalid distribution shape.";
                    return false;
                }

                if (planByName.ContainsKey(range.Knob))
                {
                    plans = null;
                    error = $"Vibe defines duplicate range for knob \"{range.Knob}\".";
                    return false;
                }

                float baseline = currentByName.TryGetValue(range.Knob, out float current)
                    ? Clamp(current, range.MinimumValue, range.MaximumValue)
                    : Clamp(exposed.DefaultValue, range.MinimumValue, range.MaximumValue);
                planByName[range.Knob] = new KnobPlan(exposed, false, 0f, range.MinimumValue, range.MaximumValue, range.Shape, baseline);
                orderedNames.Add(range.Knob);
            }

            HashSet<string> seenLocks = new(StringComparer.Ordinal);
            IReadOnlyList<DspKnobLock> locks = vibe.Locks;
            for (int index = 0; index < locks.Count; ++index)
            {
                DspKnobLock knobLock = locks[index];
                if (string.IsNullOrWhiteSpace(knobLock.Knob))
                {
                    plans = null;
                    error = $"Vibe lock at index {index} has an empty knob name.";
                    return false;
                }

                if (!exposedByName.TryGetValue(knobLock.Knob, out DspExposedKnob exposed))
                {
                    plans = null;
                    error = $"Vibe lock references unknown exposed knob \"{knobLock.Knob}\".";
                    return false;
                }

                if (!string.IsNullOrWhiteSpace(knobLock.NodePath) && !string.Equals(knobLock.NodePath, exposed.NodePath, StringComparison.Ordinal))
                {
                    plans = null;
                    error = $"Vibe lock for knob \"{knobLock.Knob}\" specifies node path \"{knobLock.NodePath}\", but the exposed knob targets \"{exposed.NodePath}\".";
                    return false;
                }

                if (!exposed.Contains(knobLock.Value))
                {
                    plans = null;
                    error = $"Vibe lock value {knobLock.Value} for knob \"{knobLock.Knob}\" exceeds exposed bounds [{exposed.MinimumValue}, {exposed.MaximumValue}].";
                    return false;
                }

                if (!seenLocks.Add(knobLock.Knob))
                {
                    plans = null;
                    error = $"Vibe defines duplicate lock for knob \"{knobLock.Knob}\".";
                    return false;
                }

                if (!planByName.ContainsKey(knobLock.Knob))
                {
                    orderedNames.Add(knobLock.Knob);
                }

                planByName[knobLock.Knob] = new KnobPlan(exposed, true, knobLock.Value, knobLock.Value, knobLock.Value, DspKnobRangeShape.Uniform, knobLock.Value);
            }

            KnobPlan[] built = new KnobPlan[orderedNames.Count];
            HashSet<string> seenTargets = new(StringComparer.Ordinal);
            int writeIndex = 0;
            foreach (string name in orderedNames)
            {
                if (planByName.TryGetValue(name, out KnobPlan builtPlan))
                {
                    string targetKey = $"{builtPlan.Exposed.NodePath}\0{builtPlan.Exposed.ParameterKey}";
                    if (!seenTargets.Add(targetKey))
                    {
                        plans = null;
                        error = $"Vibe plans multiple exposed knobs targeting \"{builtPlan.Exposed.NodePath}.{builtPlan.Exposed.ParameterKey}\".";
                        return false;
                    }

                    built[writeIndex++] = builtPlan;
                }
            }

            plans = built;
            error = string.Empty;
            return true;
        }

        private static bool IsValidShape(DspKnobRangeShape shape)
        {
            return shape == DspKnobRangeShape.Uniform || shape == DspKnobRangeShape.Centered || shape == DspKnobRangeShape.LowBiased;
        }

        private static bool IsValidAxis(DspVibeFeatureAxis axis)
        {
            return axis == DspVibeFeatureAxis.CentroidHz
                || axis == DspVibeFeatureAxis.T60Seconds
                || axis == DspVibeFeatureAxis.SpectralFlatness
                || axis == DspVibeFeatureAxis.CrestDecibels
                || axis == DspVibeFeatureAxis.AttackSeconds
                || axis == DspVibeFeatureAxis.RmsDecibels;
        }

        private static float Clamp(float value, float minimum, float maximum)
        {
            if (value < minimum)
            {
                return minimum;
            }

            return maximum < value ? maximum : value;
        }

        private readonly struct KnobPlan
        {
            public readonly DspExposedKnob Exposed;
            public readonly bool IsLocked;
            public readonly float LockedValue;
            public readonly float MinimumValue;
            public readonly float MaximumValue;
            public readonly DspKnobRangeShape Shape;
            public readonly float BaselineValue;

            public KnobPlan(DspExposedKnob exposed, bool isLocked, float lockedValue, float minimumValue, float maximumValue, DspKnobRangeShape shape, float baselineValue)
            {
                Exposed = exposed;
                IsLocked = isLocked;
                LockedValue = lockedValue;
                MinimumValue = minimumValue;
                MaximumValue = maximumValue;
                Shape = shape;
                BaselineValue = baselineValue;
            }
        }

        private readonly struct FeatureBounds
        {
            public readonly double SpanCentroid;
            public readonly double SpanT60;
            public readonly double SpanFlatness;
            public readonly double SpanCrest;
            public readonly double SpanAttack;
            public readonly double SpanRms;

            public FeatureBounds(double spanCentroid, double spanT60, double spanFlatness, double spanCrest, double spanAttack, double spanRms)
            {
                SpanCentroid = spanCentroid;
                SpanT60 = spanT60;
                SpanFlatness = spanFlatness;
                SpanCrest = spanCrest;
                SpanAttack = spanAttack;
                SpanRms = spanRms;
            }
        }
    }
}
