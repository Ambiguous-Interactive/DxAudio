namespace WallstopStudios.DxAudio.Tests
{
    using System;
    using System.Collections.Generic;
    using NUnit.Framework;
    using AllocationCounter = WallstopStudios.DxAudio.Tests.Editor.AllocationCounter;

    public sealed class DspClockPatternLoopTests
    {
        private const int SampleRate = 48_000;

        private static float[] RenderClock(float bpm, int division, int totalFrames, int blockFrames, float secondsPerPulse = 0f)
        {
            DspClock clock = new()
            {
                Bpm = bpm,
                Division = division,
                PulseWidth = 0.5f,
                SecondsPerPulse = secondsPerPulse,
            };
            Assert.That(clock.TryPrepare(SampleRate, blockFrames, 1), Is.True);
            float[] output = new float[totalFrames];
            int offset = 0;
            while (offset < totalFrames)
            {
                int remaining = totalFrames - offset;
                int step = remaining < blockFrames ? remaining : blockFrames;
                clock.Process(output, offset, step, 1);
                offset += step;
            }

            return output;
        }

        private static float[] RenderOneShot(DspSource source, ulong seed, int totalFrames, int blockFrames = 256)
        {
            source.SetSeed(seed);
            Assert.That(source.TryPrepare(SampleRate, blockFrames, 1), Is.True);
            source.Trigger(0);
            float[] output = new float[totalFrames];
            int offset = 0;
            while (offset < totalFrames)
            {
                int remaining = totalFrames - offset;
                int step = remaining < blockFrames ? remaining : blockFrames;
                source.Process(output, offset, step, 1);
                offset += step;
            }

            return output;
        }

        private static List<int> FindRisingEdges(float[] gate)
        {
            List<int> edges = new();
            bool prevHigh = false;
            int length = gate.Length;
            for (int i = 0; i < length; ++i)
            {
                bool high = 0.5f <= gate[i];
                if (high && !prevHigh)
                {
                    edges.Add(i);
                }

                prevHigh = high;
            }

            return edges;
        }

        [Test]
        public void ClockTicksLandOnIdenticalSamplesAcrossBlockSizes()
        {
            const int totalFrames = SampleRate * 2;
            float[] block64 = RenderClock(127.5f, 4, totalFrames, 64);
            float[] block256 = RenderClock(127.5f, 4, totalFrames, 256);
            float[] block1024 = RenderClock(127.5f, 4, totalFrames, 1_024);

            Assert.That(block256, Is.EqualTo(block64));
            Assert.That(block1024, Is.EqualTo(block64));

            List<int> rising64 = FindRisingEdges(block64);
            List<int> rising256 = FindRisingEdges(block256);
            List<int> rising1024 = FindRisingEdges(block1024);

            Assert.That(rising64.Count, Is.EqualTo(17));
            Assert.That(rising256, Is.EqualTo(rising64));
            Assert.That(rising1024, Is.EqualTo(rising64));
            Assert.That(rising64[0], Is.EqualTo(0));
        }

        [Test]
        public void ClockSnapsDivisionToPowersOfTwoAndSupportsSecondsPerPulse()
        {
            Assert.That(DspClock.SnapDivision(0), Is.EqualTo(1));
            Assert.That(DspClock.SnapDivision(1), Is.EqualTo(1));
            Assert.That(DspClock.SnapDivision(3), Is.EqualTo(2));
            Assert.That(DspClock.SnapDivision(5), Is.EqualTo(4));
            Assert.That(DspClock.SnapDivision(12), Is.EqualTo(8));
            Assert.That(DspClock.SnapDivision(20), Is.EqualTo(16));
            Assert.That(DspClock.SnapDivision(64), Is.EqualTo(32));

            float[] fixedInterval = RenderClock(120f, 4, SampleRate, 128, 0.25f);
            List<int> edges = FindRisingEdges(fixedInterval);
            Assert.That(edges.Count, Is.EqualTo(4));
            Assert.That(edges[0], Is.EqualTo(0));
            Assert.That(edges[1], Is.EqualTo(12_000));
            Assert.That(edges[2], Is.EqualTo(24_000));
            Assert.That(edges[3], Is.EqualTo(36_000));
        }

        [SetCulture("de-DE")]
        [TestCase(null, "1 0 0 0")]
        [TestCase("0.333333343 0 1", "0.333333343 0 1")]
        [TestCase(" .5\t2  -1 ", "0.5 1 0")]
        [TestCase("0 1 0 1 0 1 0 1 0 1 0 1 0 1 0 0.1", "0 1 0 1 0 1 0 1 0 1 0 1 0 1 0 0.100000001")]
        public void StepsFormatAsAPatternThatGivesTheSameSteps(string pattern, string expected)
        {
            DspStepSequencer sequencer = new();
            Assert.That(pattern == null || sequencer.TrySetPattern(pattern), Is.True);
            Assert.That(sequencer.FormatPattern(), Is.EqualTo(expected));

            DspStepSequencer copy = new();
            Assert.That(copy.TrySetPattern(expected), Is.True);
            Assert.That(copy.StepCount, Is.EqualTo(sequencer.StepCount));
            for (int step = 0; step < sequencer.StepCount; ++step)
            {
                Assert.That(copy.GetStep(step), Is.EqualTo(sequencer.GetStep(step)), $"Step {step}");
            }
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase(" \t")]
        public void ABlankPatternOptionIsTheDefaultPattern(string blank)
        {
            DspStepSequencerOptions options = DspStepSequencerOptions.Default.WithPattern("1 1").WithPattern(blank);
            Assert.That(options.Pattern, Is.EqualTo("1 0 0 0"));
            Assert.That(options, Is.EqualTo(DspStepSequencerOptions.Default));
            Assert.That(options.GetHashCode(), Is.EqualTo(DspStepSequencerOptions.Default.GetHashCode()));
        }

        [Test]
        public void PatternOptionsCompareByTheirText()
        {
            DspStepSequencerOptions options = DspStepSequencerOptions.Default.WithPattern("1 1");
            DspStepSequencerOptions sameText = DspStepSequencerOptions.Default.WithPattern(new string("1 1".ToCharArray()));
            Assert.That(sameText, Is.EqualTo(options));
            Assert.That(sameText.GetHashCode(), Is.EqualTo(options.GetHashCode()));
        }

        [Test]
        public void StepSequencerParsesPatternScalesValuesEmitsGatePulsesAndResets()
        {
            DspStepSequencer sequencer = new()
            {
                MinimumValue = 100f,
                MaximumValue = 500f,
                OutputMode = DspStepSequencerOutputMode.Value,
            };

            Assert.That(sequencer.TrySetPattern(string.Empty), Is.False);
            Assert.That(sequencer.TrySetPattern("1 0 abc"), Is.False);
            Assert.That(sequencer.TrySetPattern("1 0 1 0 1 0 1 0 1 0 1 0 1 0 1 0 1"), Is.False);
            Assert.That(sequencer.TrySetPattern("0 0.5 1 0.25"), Is.True);
            Assert.That(sequencer.StepCount, Is.EqualTo(4));
            Assert.That(sequencer.TryPrepare(SampleRate, 64, 1), Is.True);

            float[] buffer = new float[16];
            sequencer.Trigger(0);
            sequencer.Process(buffer, 0, 4, 1);
            Assert.That(sequencer.CurrentStep, Is.EqualTo(0));
            Assert.That(buffer[0], Is.EqualTo(100f).Within(1e-4f));

            sequencer.Trigger(0);
            sequencer.Process(buffer, 0, 4, 1);
            Assert.That(sequencer.CurrentStep, Is.EqualTo(1));
            Assert.That(buffer[0], Is.EqualTo(300f).Within(1e-4f));

            sequencer.TriggerReset(0);
            sequencer.Trigger(1);
            sequencer.Process(buffer, 0, 4, 1);
            Assert.That(sequencer.CurrentStep, Is.EqualTo(0));
            Assert.That(buffer[1], Is.EqualTo(100f).Within(1e-4f));

            // Consecutive active steps in Gate mode emit separate rising edges.
            sequencer.OutputMode = DspStepSequencerOutputMode.Gate;
            sequencer.GatePulseFrames = 1;
            Assert.That(sequencer.TrySetPattern("1 1 0 1"), Is.True);
            sequencer.Reset();
            float[] gateOut = new float[16];
            for (int tick = 0; tick < 4; ++tick)
            {
                sequencer.Trigger(0);
                sequencer.Process(gateOut, tick * 4, 4, 1);
            }

            List<int> rising = FindRisingEdges(gateOut);
            Assert.That(rising, Is.EqualTo(new[] { 0, 4, 12 }));

            sequencer.OutputMode = DspStepSequencerOutputMode.StepIndex;
            sequencer.Reset();
            float[] stepOut = new float[16];
            for (int tick = 0; tick < 4; ++tick)
            {
                sequencer.Trigger(0);
                sequencer.Process(stepOut, tick * 4, 4, 1);
                Assert.That(stepOut[tick * 4], Is.EqualTo(tick).Within(1e-4f));
            }
        }

        [Test]
        public void QuantizerSnapsSemitonesAcrossOctavesAndBaseOffset()
        {
            float[] pentatonic = { 0f, 2f, 4f, 7f, 9f };
            Assert.That(DspQuantizer.QuantizeSemitones(0.3f, pentatonic, pentatonic.Length), Is.EqualTo(0f).Within(1e-4f));
            Assert.That(DspQuantizer.QuantizeSemitones(3.6f, pentatonic, pentatonic.Length), Is.EqualTo(4f).Within(1e-4f));
            Assert.That(DspQuantizer.QuantizeSemitones(11.6f, pentatonic, pentatonic.Length), Is.EqualTo(12f).Within(1e-4f));
            Assert.That(DspQuantizer.QuantizeSemitones(-0.4f, pentatonic, pentatonic.Length), Is.EqualTo(0f).Within(1e-4f));
            Assert.That(DspQuantizer.QuantizeSemitones(14.1f, pentatonic, pentatonic.Length, 2f), Is.EqualTo(14f).Within(1e-4f));

            DspQuantizer quantizer = new();
            Assert.That(quantizer.TrySetScale(pentatonic, pentatonic.Length), Is.True);
            quantizer.BaseSemitones = 12f;
            quantizer.InputSemitones = 15.2f;
            Assert.That(quantizer.TryPrepare(SampleRate, 32, 1), Is.True);
            float[] output = new float[8];
            quantizer.Process(output, 0, 8, 1);
            Assert.That(output[0], Is.EqualTo(16f).Within(1e-4f));

            // Invalid scale containing NaN must fail without mutating the active pentatonic scale.
            float[] invalidScale = { 1f, 3f, float.NaN };
            Assert.That(quantizer.TrySetScale(invalidScale, invalidScale.Length), Is.False);
            Assert.That(quantizer.ScaleCount, Is.EqualTo(pentatonic.Length));
            Assert.That(quantizer.QuantizedSemitones, Is.EqualTo(16f).Within(1e-4f));
        }

        [Test]
        public void KickDrumHasPitchEnvelopeDropAndReproducesDeterministically()
        {
            DspKickDrum kickA = new()
            {
                FrequencyHz = 50f,
                StartFrequencyHz = 180f,
                PitchDecaySeconds = 0.06f,
                DecaySeconds = 0.35f,
                Click = 0.2f,
                Tone = 0.1f,
                Accent = 0.9f,
            };
            DspKickDrum kickB = new()
            {
                FrequencyHz = 50f,
                StartFrequencyHz = 180f,
                PitchDecaySeconds = 0.06f,
                DecaySeconds = 0.35f,
                Click = 0.2f,
                Tone = 0.1f,
                Accent = 0.9f,
            };

            float[] renderA = RenderOneShot(kickA, 101UL, SampleRate / 2);
            float[] renderB = RenderOneShot(kickB, 101UL, SampleRate / 2);
            Assert.That(renderB, Is.EqualTo(renderA));

            Assert.That(AudioMeasure.TryMeasureSpectralCentroid(renderA, 0, 2_048, SampleRate, out float earlyCentroid, 1), Is.True);
            Assert.That(AudioMeasure.TryMeasureSpectralCentroid(renderA, 4_800, 8_192, SampleRate, out float lateCentroid, 1), Is.True);
            Assert.That(lateCentroid * 1.4f < earlyCentroid, Is.True, $"Expected kick pitch/centroid drop: early={earlyCentroid:0.#} Hz, late={lateCentroid:0.#} Hz.");
        }

        [Test]
        public void SnareDrumSnappyIncreasesNoiseFractionAndReproducesDeterministically()
        {
            DspSnareDrum dryBody = new()
            {
                FrequencyHz = 185f,
                DecaySeconds = 0.22f,
                Snappy = 0f,
                Tone = 0.6f,
                Accent = 0.85f,
            };
            DspSnareDrum snappySnare = new()
            {
                FrequencyHz = 185f,
                DecaySeconds = 0.22f,
                Snappy = 0.95f,
                Tone = 0.6f,
                Accent = 0.85f,
            };
            DspSnareDrum snappyClone = new()
            {
                FrequencyHz = 185f,
                DecaySeconds = 0.22f,
                Snappy = 0.95f,
                Tone = 0.6f,
                Accent = 0.85f,
            };

            float[] bodyPcm = RenderOneShot(dryBody, 202UL, SampleRate / 2);
            float[] snappyPcm = RenderOneShot(snappySnare, 202UL, SampleRate / 2);
            float[] clonePcm = RenderOneShot(snappyClone, 202UL, SampleRate / 2);
            Assert.That(clonePcm, Is.EqualTo(snappyPcm));

            Assert.That(AudioMeasure.TryMeasureBandEnergyFraction(bodyPcm, SampleRate, 1_000f, 10_000f, out float bodyHighFraction, 1), Is.True);
            Assert.That(AudioMeasure.TryMeasureBandEnergyFraction(snappyPcm, SampleRate, 1_000f, 10_000f, out float snappyHighFraction, 1), Is.True);
            Assert.That(
                bodyHighFraction + 0.25f < snappyHighFraction,
                Is.True,
                $"Expected snappy snare to add high-band noise: body={bodyHighFraction:0.###}, snappy={snappyHighFraction:0.###}."
            );
        }

        [Test]
        public void HiHatConcentratesEnergyAboveFiveKilohertzAndSupportsClosedAndOpenDecay()
        {
            DspHiHat closed = new()
            {
                DecaySeconds = 0.04f,
                Tone = 0.55f,
                Accent = 0.85f,
            };
            DspHiHat closedClone = new()
            {
                DecaySeconds = 0.04f,
                Tone = 0.55f,
                Accent = 0.85f,
            };
            DspHiHat open = new()
            {
                DecaySeconds = 0.4f,
                Tone = 0.55f,
                Accent = 0.85f,
            };

            float[] closedPcm = RenderOneShot(closed, 303UL, SampleRate / 2);
            float[] closedClonePcm = RenderOneShot(closedClone, 303UL, SampleRate / 2);
            float[] openPcm = RenderOneShot(open, 303UL, SampleRate / 2);

            Assert.That(closedClonePcm, Is.EqualTo(closedPcm));
            Assert.That(AudioMeasure.TryMeasureBandEnergyFraction(openPcm, SampleRate, 5_000f, 22_000f, out float highEnergyFraction, 1), Is.True);
            Assert.That(0.70f < highEnergyFraction, Is.True, $"Expected hi-hat energy above 5 kHz > 70%, measured {highEnergyFraction:P1}.");

            AudioLevelSummary closedTail = AudioMeasure.MeasureLevel(closedPcm, 4_800, 9_600, 1);
            AudioLevelSummary openTail = AudioMeasure.MeasureLevel(openPcm, 4_800, 9_600, 1);
            Assert.That(closedTail.Rms * 4f < openTail.Rms, Is.True, $"Expected open hat tail RMS ({openTail.Rms}) >> closed ({closedTail.Rms}).");

            // Calling SetSeed after TryPrepare without an explicit Reset must match a hi-hat seeded before TryPrepare.
            DspHiHat postPrepareSeeded = new()
            {
                DecaySeconds = 0.04f,
                Tone = 0.55f,
                Accent = 0.85f,
            };
            Assert.That(postPrepareSeeded.TryPrepare(SampleRate, 256, 1), Is.True);
            postPrepareSeeded.SetSeed(303UL);
            postPrepareSeeded.Trigger(0);
            float[] postPreparePcm = new float[SampleRate / 2];
            int postPrepareLength = postPreparePcm.Length;
            for (int offset = 0; offset < postPrepareLength; offset += 256)
            {
                int remaining = postPrepareLength - offset;
                int step = remaining < 256 ? remaining : 256;
                postPrepareSeeded.Process(postPreparePcm, offset, step, 1);
            }

            Assert.That(postPreparePcm, Is.EqualTo(closedPcm));
        }

        [Test]
        public void DrumPatternRendersIdenticallyAcrossBlockSizes()
        {
            DspModuleDefinition module = DspLoopRenderer.CreateDrumPatternModule(bpm: 120f, bars: 1, stepsPerBeat: 4, hatChanceProbability: 1f, reverbMix: 0.12f);

            Assert.That(DspLoopRenderer.TryRenderLoop(module, SampleRate, 1, 1337UL, out float[] loop64, out string err64, 64), Is.True, err64);
            Assert.That(DspLoopRenderer.TryRenderLoop(module, SampleRate, 1, 1337UL, out float[] loop256, out string err256, 256), Is.True, err256);
            Assert.That(DspLoopRenderer.TryRenderLoop(module, SampleRate, 1, 1337UL, out float[] loop1024, out string err1024, 1_024), Is.True, err1024);

            Assert.That(loop256, Is.EqualTo(loop64));
            Assert.That(loop1024, Is.EqualTo(loop64));
        }

        [Test]
        public void LoopRenderWithTailWrapMeetsSeamAndPeriodicityContracts()
        {
            DspModuleDefinition module = DspLoopRenderer.CreateDrumPatternModule(bpm: 120f, bars: 1, stepsPerBeat: 4, hatChanceProbability: 1f, reverbMix: 0.2f);

            Assert.That(DspLoopRenderer.TryRenderLoop(module, SampleRate, 1, 42UL, out float[] loop2, out string err2, 256, 1), Is.True, err2);
            AudioLevelSummary level = AudioMeasure.MeasureLevel(loop2, 1);
            Assert.That(level.HasNonFinite, Is.False);
            Assert.That(0.01f < level.Rms, Is.True);

            Assert.That(AudioMeasure.TryMeasureLoopSeam(loop2, out AudioLoopSeam seam, 1), Is.True);
            Assert.That(seam.SeamStep <= seam.Percentile99Step, Is.True, $"Seam step {seam.SeamStep} exceeded p99 step {seam.Percentile99Step}.");

            DspModuleDefinition dryModule = DspLoopRenderer.CreateDrumPatternModule(
                bpm: 120f,
                bars: 1,
                stepsPerBeat: 4,
                hatChanceProbability: 1f,
                reverbMix: 0f,
                deterministicDrums: true
            );
            Assert.That(DspLoopRenderer.TryRenderLoop(dryModule, SampleRate, 1, 42UL, out float[] dryLoop2, out string dryErr2, 256, 1), Is.True, dryErr2);
            Assert.That(DspLoopRenderer.TryRenderLoop(dryModule, SampleRate, 1, 42UL, out float[] dryLoop3, out string dryErr3, 256, 2), Is.True, dryErr3);
            Assert.That(dryLoop3, Is.EqualTo(dryLoop2));

            // With stepsPerBeat=2 and default 16-step patterns, declared bars align to 2 bars so the loop finishes a complete pattern cycle.
            DspModuleDefinition halfRateModule = DspLoopRenderer.CreateDrumPatternModule(
                bpm: 120f,
                bars: 1,
                stepsPerBeat: 2,
                hatChanceProbability: 1f,
                reverbMix: 0f,
                deterministicDrums: true
            );
            Assert.That(halfRateModule.LoopLength.Bars, Is.EqualTo(2));
            Assert.That(DspLoopRenderer.TryRenderLoop(halfRateModule, SampleRate, 1, 42UL, out float[] halfLoop2, out string halfErr2, 256, 1), Is.True, halfErr2);
            Assert.That(DspLoopRenderer.TryRenderLoop(halfRateModule, SampleRate, 1, 42UL, out float[] halfLoop3, out string halfErr3, 256, 2), Is.True, halfErr3);
            Assert.That(halfLoop3, Is.EqualTo(halfLoop2));

            // Coprime patterns (13, 14, 15 steps) need 1,365 bars > MaximumBars (256) and must be refused rather than silently truncated.
            DspModuleDefinition oversizedCycle = DspLoopRenderer.CreateDrumPatternModule(
                bpm: 120f,
                bars: 1,
                stepsPerBeat: 4,
                kickPattern: "1 0 0 0 1 0 0 0 1 0 0 0 0",
                snarePattern: "0 0 0 0 1 0 0 0 0 0 0 0 1 0",
                hatPattern: "1 0 1 0 1 0 1 0 1 0 1 0 1 0 1"
            );
            Assert.That(oversizedCycle.LoopLength.IsValid, Is.False);
            Assert.That(DspLoopRenderer.TryRenderLoop(oversizedCycle, SampleRate, 1, 42UL, out _, out _, 256, 1), Is.False);
        }

        [Test]
        public void ModuleFlattenerValidatesLoopLengthMultiplesAndRejectsInvalidDeclarations()
        {
            DspModuleDefinition twoBarDrums = DspLoopRenderer.CreateDrumPatternModule(bpm: 120f, bars: 2, stepsPerBeat: 4);

            DspModuleDefinition validFourBarParent = new(
                "FourBarBed",
                new[] { DspModuleNodeDefinition.ForModule("drums", twoBarDrums), DspModuleNodeDefinition.ForJunction("out") },
                new[] { DspModuleEdgeDefinition.ForAudio("drums", "out") },
                string.Empty,
                "out",
                null,
                null,
                DspLoopLength.FromBars(4, 120f, 4, 4)
            );
            Assert.That(DspModuleFlattener.TryFlatten(validFourBarParent, out _, out DspModuleFlattenResult validResult), Is.True);
            Assert.That(validResult.Problems.Count, Is.EqualTo(0));

            DspModuleDefinition nonMultipleParent = new(
                "ThreeBarBed",
                new[] { DspModuleNodeDefinition.ForModule("drums", twoBarDrums), DspModuleNodeDefinition.ForJunction("out") },
                new[] { DspModuleEdgeDefinition.ForAudio("drums", "out") },
                string.Empty,
                "out",
                null,
                null,
                DspLoopLength.FromBars(3, 120f, 4, 4)
            );
            Assert.That(DspModuleFlattener.TryFlatten(nonMultipleParent, out _, out DspModuleFlattenResult mismatchResult), Is.False);
            Assert.That(0 < mismatchResult.Problems.Count, Is.True);

            DspModuleDefinition unloopedParent = new(
                "UnloopedBed",
                new[] { DspModuleNodeDefinition.ForModule("drums", twoBarDrums), DspModuleNodeDefinition.ForJunction("out") },
                new[] { DspModuleEdgeDefinition.ForAudio("drums", "out") },
                string.Empty,
                "out"
            );
            Assert.That(DspModuleFlattener.TryFlatten(unloopedParent, out _, out DspModuleFlattenResult unloopedResult), Is.False);
            Assert.That(0 < unloopedResult.Problems.Count, Is.True);

            DspLoopLength conflicting = new()
            {
                Bars = 1,
                Bpm = 120f,
                LoopSeconds = 2f,
            };
            Assert.That(conflicting.IsValid, Is.False);
        }

        [Test]
        public void WarmedDrumPatternGraphProcessesWithoutAllocations()
        {
            DspModuleDefinition module = DspLoopRenderer.CreateDrumPatternModule(bpm: 120f, bars: 1, stepsPerBeat: 4, hatChanceProbability: 0.75f, reverbMix: 0.15f);
            Assert.That(DspModuleFlattener.TryFlatten(module, out DspGraph graph, out DspModuleFlattenResult flatten), Is.True);
            Assert.That(graph.TryPrepare(SampleRate, 256, 2, flatten.InputNode, flatten.OutputNode, out string error), Is.True, error);

            float[] buffer = new float[512];
            Action block = () =>
            {
                Array.Clear(buffer, 0, buffer.Length);
                graph.Process(buffer, 0, buffer.Length, 2);
            };
            // Warm up more than one full bar (96,000 frames) so kick, snare, hat, chance, and reverb all execute.
            for (int warm = 0; warm < 400; ++warm)
            {
                block();
            }

            AllocationCounter.AssertNoAllocations(block, 400, "A drum-pattern block");
            Assert.That(AudioMeasure.MeasureLevel(buffer, 2).HasNonFinite, Is.False);
        }
    }
}
