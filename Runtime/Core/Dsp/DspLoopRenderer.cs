namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>
    /// Engine-free loop renderer with tail wrap (renders one or more warm-up loops continuously and keeps the final
    /// loop so delay lines, reverbs, and envelopes cross the seam in steady state), plus a factory for the standard
    /// rhythmic drum-pattern module.
    /// </summary>
    public static class DspLoopRenderer
    {
        public const int DefaultBlockFrames = 256;
        public const int DefaultWarmupLoops = 1;
        public const int MaximumWarmupLoops = 8;

        /// <summary>
        /// Renders <paramref name="graph"/> continuously for <c>warmupLoops + 1</c> loops of
        /// <paramref name="loopFrames"/> frames and returns the final loop in <paramref name="loopSamples"/>.
        /// </summary>
        public static bool TryRenderLoop(
            DspGraph graph,
            int sampleRate,
            int channels,
            ulong seed,
            long loopFrames,
            out float[] loopSamples,
            out string error,
            int blockFrames = DefaultBlockFrames,
            int warmupLoops = DefaultWarmupLoops
        )
        {
            if (graph == null)
            {
                loopSamples = null;
                error = "Graph must not be null.";
                return false;
            }

            if (sampleRate <= 0 || channels <= 0 || blockFrames <= 0)
            {
                loopSamples = null;
                error = "Sample rate, channels, and block frames must be positive.";
                return false;
            }

            if (loopFrames <= 0L)
            {
                loopSamples = null;
                error = "Loop frames must be positive.";
                return false;
            }

            if (warmupLoops < 0 || MaximumWarmupLoops < warmupLoops)
            {
                loopSamples = null;
                error = $"Warm-up loop count must be between 0 and {MaximumWarmupLoops}.";
                return false;
            }

            if (int.MaxValue / channels < loopFrames)
            {
                loopSamples = null;
                error = "Loop buffer exceeds supported sample count.";
                return false;
            }

            int loopSampleCount = (int)(loopFrames * channels);
            long totalLoops = (long)warmupLoops + 1L;
            if (long.MaxValue / totalLoops < loopFrames)
            {
                loopSamples = null;
                error = "Total render frames overflow 64-bit integer range.";
                return false;
            }

            long totalFrames = loopFrames * totalLoops;
            DspRenderer renderer = new();
            if (!renderer.TryPrepare(graph, sampleRate, blockFrames, channels, seed, totalFrames, out string prepareError))
            {
                loopSamples = null;
                error = prepareError;
                return false;
            }

            long warmupFrames = loopFrames * warmupLoops;
            if (0L < warmupFrames)
            {
                float[] discard = new float[blockFrames * channels];
                long skipped = 0L;
                while (skipped < warmupFrames)
                {
                    long remaining = warmupFrames - skipped;
                    int step = remaining < blockFrames ? (int)remaining : blockFrames;
                    int wrote = renderer.Render(step, discard, 0);
                    if (wrote <= 0)
                    {
                        loopSamples = null;
                        error = "Loop renderer stalled during warm-up pass.";
                        return false;
                    }

                    skipped += wrote;
                }
            }

            float[] kept = new float[loopSampleCount];
            long captured = 0L;
            while (captured < loopFrames)
            {
                long remaining = loopFrames - captured;
                int step = remaining < blockFrames ? (int)remaining : blockFrames;
                int wrote = renderer.Render(step, kept, (int)(captured * channels));
                if (wrote <= 0)
                {
                    loopSamples = null;
                    error = "Loop renderer stalled during capture pass.";
                    return false;
                }

                captured += wrote;
            }

            loopSamples = kept;
            error = string.Empty;
            return true;
        }

        /// <summary>
        /// Flattens a looped <see cref="DspModuleDefinition"/> and renders its declared <see cref="DspLoopLength"/>
        /// with tail wrap.
        /// </summary>
        public static bool TryRenderLoop(
            DspModuleDefinition definition,
            int sampleRate,
            int channels,
            ulong seed,
            out float[] loopSamples,
            out string error,
            int blockFrames = DefaultBlockFrames,
            int warmupLoops = DefaultWarmupLoops
        )
        {
            if (definition == null)
            {
                loopSamples = null;
                error = "Module definition must not be null.";
                return false;
            }

            if (!definition.LoopLength.TryGetLoopFrames(sampleRate, out long loopFrames))
            {
                loopSamples = null;
                error = $"Module \"{definition.Name}\" does not declare a valid loop length.";
                return false;
            }

            if (!DspModuleFlattener.TryFlatten(definition, out DspGraph graph, out DspModuleFlattenResult flatten))
            {
                loopSamples = null;
                error = 0 < flatten.Problems.Count ? flatten.Problems[0] : "Module failed to flatten.";
                return false;
            }

            if (!graph.TryPrepare(sampleRate, blockFrames, channels, flatten.InputNode, flatten.OutputNode, out string prepareError))
            {
                loopSamples = null;
                error = prepareError;
                return false;
            }

            return TryRenderLoop(graph, sampleRate, channels, seed, loopFrames, out loopSamples, out error, blockFrames, warmupLoops);
        }

        /// <summary>
        /// Builds a reusable engine-free drum-pattern module: clock, kick/snare/hi-hat step sequencers, optional hat
        /// chance gate, three drum sources, and a summing output chain (with optional reverb tail), declaring its
        /// musical <see cref="DspLoopLength"/> and exposed knobs.
        /// </summary>
        public static DspModuleDefinition CreateDrumPatternModule(
            float bpm = 120f,
            int bars = 1,
            int stepsPerBeat = 4,
            string kickPattern = "1 0 0 0 1 0 0 0 1 0 0 0 1 0 0 0",
            string snarePattern = "0 0 0 0 1 0 0 0 0 0 0 0 1 0 0 0",
            string hatPattern = "1 0 1 0 1 0 1 0 1 0 1 0 1 0 1 0",
            float hatChanceProbability = 1f,
            float reverbMix = 0f,
            bool deterministicDrums = false
        )
        {
            float clampedBpm = AudioMath.ClampFinite(bpm, DspClock.MinimumBpm, DspClock.MaximumBpm, DspClock.DefaultBpm);
            int clampedBars = bars < 1 ? 1 : (DspLoopLength.MaximumBars < bars ? DspLoopLength.MaximumBars : bars);
            int clampedSteps = DspClock.SnapDivision(stepsPerBeat);
            float clampedHatChance = AudioMath.ClampFinite(hatChanceProbability, 0f, 1f, 1f);
            float clampedReverbMix = AudioMath.ClampFinite(reverbMix, 0f, 1f, 0f);

            DspModuleNodeDefinition[] nodes =
            {
                DspModuleNodeDefinition.ForSource(
                    "clock",
                    () =>
                        new DspClock
                        {
                            Bpm = clampedBpm,
                            Division = clampedSteps,
                            PulseWidth = 0.5f,
                        }
                ),
                DspModuleNodeDefinition.ForSource("kickSeq", () => CreateSequencer(kickPattern)),
                DspModuleNodeDefinition.ForSource("snareSeq", () => CreateSequencer(snarePattern)),
                DspModuleNodeDefinition.ForSource("hatSeq", () => CreateSequencer(hatPattern)),
                DspModuleNodeDefinition.ForSource(
                    "hatChance",
                    () =>
                        new DspChance
                        {
                            Mode = DspChanceMode.Plain,
                            Probability = clampedHatChance,
                            HoldResult = false,
                        }
                ),
                DspModuleNodeDefinition.ForSource(
                    "kick",
                    () =>
                        new DspKickDrum
                        {
                            FrequencyHz = 50f,
                            StartFrequencyHz = 160f,
                            PitchDecaySeconds = 0.05f,
                            DecaySeconds = 0.25f,
                            Click = deterministicDrums ? 0f : 0.25f,
                            Accent = 0.85f,
                        }
                ),
                DspModuleNodeDefinition.ForSource(
                    "snare",
                    () =>
                        new DspSnareDrum
                        {
                            FrequencyHz = 185f,
                            DecaySeconds = 0.16f,
                            Snappy = deterministicDrums ? 0f : 0.7f,
                            Tone = 0.55f,
                            Accent = 0.75f,
                        }
                ),
                DspModuleNodeDefinition.ForSource(
                    "hat",
                    () =>
                        new DspHiHat
                        {
                            DecaySeconds = 0.045f,
                            Tone = 0.55f,
                            Accent = 0.6f,
                        }
                ),
                DspModuleNodeDefinition.ForChain(
                    "mix",
                    () =>
                    {
                        DspChain chain = new();
                        if (0f < clampedReverbMix)
                        {
                            DspReverb reverb = new() { DecaySeconds = 0.65f, WetLevel = clampedReverbMix };
                            chain.Add(reverb);
                        }

                        return chain;
                    }
                ),
            };

            DspModuleEdgeDefinition[] edges =
            {
                DspModuleEdgeDefinition.ForModulation("clock", "kickSeq", "trigger"),
                DspModuleEdgeDefinition.ForModulation("clock", "snareSeq", "trigger"),
                DspModuleEdgeDefinition.ForModulation("clock", "hatSeq", "trigger"),
                DspModuleEdgeDefinition.ForModulation("kickSeq", "kick", "trigger"),
                DspModuleEdgeDefinition.ForModulation("snareSeq", "snare", "trigger"),
                DspModuleEdgeDefinition.ForModulation("hatSeq", "hatChance", "trigger"),
                DspModuleEdgeDefinition.ForModulation("hatChance", "hat", "trigger"),
                DspModuleEdgeDefinition.ForAudio("kick", "mix"),
                DspModuleEdgeDefinition.ForAudio("snare", "mix"),
                DspModuleEdgeDefinition.ForAudio("hat", "mix"),
            };

            DspExposedKnob[] exposedKnobs =
            {
                new DspExposedKnob("bpm", "clock", "bpm", clampedBpm, DspClock.MinimumBpm, DspClock.MaximumBpm),
                new DspExposedKnob("kickDecay", "kick", "decay", 0.25f, DspKickDrum.MinimumDecaySeconds, DspKickDrum.MaximumDecaySeconds),
                new DspExposedKnob("snareSnappy", "snare", "snappy", deterministicDrums ? 0f : 0.7f, 0f, 1f),
                new DspExposedKnob("hatDecay", "hat", "decay", 0.045f, DspHiHat.MinimumDecaySeconds, DspHiHat.MaximumDecaySeconds),
                new DspExposedKnob("hatChance", "hatChance", "probability", clampedHatChance, 0f, 1f),
            };

            int ticksPerBar = DspLoopLength.DefaultBeatsPerBar * clampedSteps;
            int kickSteps = DspStepSequencer.TryValidatePattern(kickPattern, out int parsedKickSteps) ? parsedKickSteps : 4;
            int snareSteps = DspStepSequencer.TryValidatePattern(snarePattern, out int parsedSnareSteps) ? parsedSnareSteps : 4;
            int hatSteps = DspStepSequencer.TryValidatePattern(hatPattern, out int parsedHatSteps) ? parsedHatSteps : 4;
            int cycleSteps = LeastCommonMultiple(kickSteps, LeastCommonMultiple(snareSteps, hatSteps));
            int effectiveBars = AlignBarsToStepCycle(clampedBars, ticksPerBar, cycleSteps);

            DspLoopLength loopLength = DspLoopLength.FromBars(effectiveBars, clampedBpm, clampedSteps, DspLoopLength.DefaultBeatsPerBar);
            return new DspModuleDefinition("DrumPattern", nodes, edges, string.Empty, "mix", exposedKnobs, null, loopLength);
        }

        private static int GreatestCommonDivisor(int a, int b)
        {
            int x = a < 0 ? -a : a;
            int y = b < 0 ? -b : b;
            while (y != 0)
            {
                int rem = x % y;
                x = y;
                y = rem;
            }

            return x == 0 ? 1 : x;
        }

        private static int LeastCommonMultiple(int a, int b)
        {
            if (a <= 0 || b <= 0)
            {
                return 1;
            }

            return (a / GreatestCommonDivisor(a, b)) * b;
        }

        private static int AlignBarsToStepCycle(int requestedBars, int ticksPerBar, int cycleSteps)
        {
            if (ticksPerBar <= 0 || cycleSteps <= 0)
            {
                return requestedBars;
            }

            int barStep = cycleSteps / GreatestCommonDivisor(ticksPerBar, cycleSteps);
            if (barStep <= 1)
            {
                return requestedBars;
            }

            long aligned = (((long)requestedBars + barStep - 1L) / barStep) * barStep;
            return int.MaxValue < aligned ? DspLoopLength.MaximumBars + 1 : (int)aligned;
        }

        private static DspStepSequencer CreateSequencer(string pattern)
        {
            DspStepSequencer sequencer = new() { OutputMode = DspStepSequencerOutputMode.Gate, GatePulseFrames = 1 };
            _ = sequencer.TrySetPattern(pattern);
            return sequencer;
        }
    }
}
