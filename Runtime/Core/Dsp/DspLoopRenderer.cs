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

            int nodeCount = graph.NodeCount;
            for (int node = 0; node < nodeCount; ++node)
            {
                for (int loop = 1; loop <= warmupLoops; ++loop)
                {
                    if (!renderer.TryRepeatTrigger(node, loopFrames * loop))
                    {
                        loopSamples = null;
                        error = $"The loop could not trigger the source \"{graph.GetNodePath(node)}\" again.";
                        return false;
                    }
                }
            }

            float[] kept = new float[loopSampleCount];
            if (!DspRenderStream.TryFill(renderer, loopFrames * warmupLoops, 1f, kept, out string renderError))
            {
                loopSamples = null;
                error = renderError;
                return false;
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
        /// Builds a reusable drum loop: a clock, a step sequencer for each of the kick, snare and hi-hat, and a mix with optional reverb.
        /// The module declares its <see cref="DspLoopLength"/> and exposes the tempo and drum sounds as knobs.
        /// </summary>
        /// <param name="options">The patterns and settings. A number out of range moves to the nearest limit.</param>
        /// <param name="error">Which pattern is not valid, or how many <see cref="DspDrumPatternOptions.Bars"/> the patterns need to repeat together.</param>
        public static bool TryCreateDrumPatternModule(DspDrumPatternOptions options, out DspModuleDefinition module, out string error)
        {
            float bpm = AudioMath.ClampFinite(options.Bpm, DspClock.MinimumBpm, DspClock.MaximumBpm, DspClock.DefaultBpm);
            int bars = Math.Min(Math.Max(options.Bars, 1), DspLoopLength.MaximumBars);
            int stepsPerBeat = DspClock.SnapDivision(options.StepsPerBeat);
            DspStepPattern kickPattern = options.KickPattern;
            DspStepPattern snarePattern = options.SnarePattern;
            DspStepPattern hatPattern = options.HatPattern;
            float hatChance = AudioMath.ClampFinite(options.HatChanceProbability, 0f, 1f, 1f);
            float reverbMix = AudioMath.ClampFinite(options.ReverbMix, 0f, 1f, 0f);
            float kickClick = options.DeterministicDrums ? 0f : 0.25f;
            float snareSnappy = options.DeterministicDrums ? 0f : 0.7f;

            string problem = FindPatternProblem(kickPattern, snarePattern, hatPattern, bars, stepsPerBeat);
            if (problem != null)
            {
                module = null;
                error = problem;
                return false;
            }

            DspModuleNodeDefinition[] nodes =
            {
                DspModuleNodeDefinition.ForSource("clock", () =>
                    new DspClock
                    {
                        Bpm = bpm,
                        Division = stepsPerBeat,
                        PulseWidth = 0.5f,
                    }
                ),
                DspModuleNodeDefinition.ForSource("kickSeq", () => CreateSequencer(kickPattern)),
                DspModuleNodeDefinition.ForSource("snareSeq", () => CreateSequencer(snarePattern)),
                DspModuleNodeDefinition.ForSource("hatSeq", () => CreateSequencer(hatPattern)),
                DspModuleNodeDefinition.ForSource("hatChance", () =>
                    new DspChance
                    {
                        Mode = DspChanceMode.Plain,
                        Probability = hatChance,
                        HoldResult = false,
                    }
                ),
                DspModuleNodeDefinition.ForSource("kick", () =>
                    new DspKickDrum
                    {
                        FrequencyHz = 50f,
                        StartFrequencyHz = 160f,
                        PitchDecaySeconds = 0.05f,
                        DecaySeconds = 0.25f,
                        Click = kickClick,
                        Accent = 0.85f,
                    }
                ),
                DspModuleNodeDefinition.ForSource("snare", () =>
                    new DspSnareDrum
                    {
                        FrequencyHz = 185f,
                        DecaySeconds = 0.16f,
                        Snappy = snareSnappy,
                        Tone = 0.55f,
                        Accent = 0.75f,
                    }
                ),
                DspModuleNodeDefinition.ForSource("hat", () =>
                    new DspHiHat
                    {
                        DecaySeconds = 0.045f,
                        Tone = 0.55f,
                        Accent = 0.6f,
                    }
                ),
                DspModuleNodeDefinition.ForChain("mix", () =>
                {
                    DspChain chain = new();
                    if (0f < reverbMix)
                    {
                        DspReverb reverb = new() { DecaySeconds = 0.65f, WetLevel = reverbMix };
                        chain.Add(reverb);
                    }

                    return chain;
                }),
            };

            DspModuleEdgeDefinition[] edges =
            {
                DspModuleEdgeDefinition.ForModulation("clock", new("kickSeq", "trigger")),
                DspModuleEdgeDefinition.ForModulation("clock", new("snareSeq", "trigger")),
                DspModuleEdgeDefinition.ForModulation("clock", new("hatSeq", "trigger")),
                DspModuleEdgeDefinition.ForModulation("kickSeq", new("kick", "trigger")),
                DspModuleEdgeDefinition.ForModulation("snareSeq", new("snare", "trigger")),
                DspModuleEdgeDefinition.ForModulation("hatSeq", new("hatChance", "trigger")),
                DspModuleEdgeDefinition.ForModulation("hatChance", new("hat", "trigger")),
                DspModuleEdgeDefinition.ForAudio("kick", "mix"),
                DspModuleEdgeDefinition.ForAudio("snare", "mix"),
                DspModuleEdgeDefinition.ForAudio("hat", "mix"),
            };

            DspExposedKnob[] exposedKnobs =
            {
                new DspExposedKnob("bpm", new("clock", "bpm"), bpm, DspClock.MinimumBpm, DspClock.MaximumBpm),
                new DspExposedKnob("kickDecay", new("kick", "decay"), 0.25f, DspKickDrum.MinimumDecaySeconds, DspKickDrum.MaximumDecaySeconds),
                new DspExposedKnob("snareSnappy", new("snare", "snappy"), snareSnappy, 0f, 1f),
                new DspExposedKnob("hatDecay", new("hat", "decay"), 0.045f, DspHiHat.MinimumDecaySeconds, DspHiHat.MaximumDecaySeconds),
                new DspExposedKnob("hatChance", new("hatChance", "probability"), hatChance, 0f, 1f),
            };

            DspLoopLength loopLength = DspLoopLength.FromBars(bars, bpm, stepsPerBeat, DspLoopLength.DefaultBeatsPerBar);
            module = new DspModuleDefinition("DrumPattern", nodes, edges, string.Empty, "mix", exposedKnobs, null, loopLength);
            error = string.Empty;
            return true;
        }

        /// <summary>Why the patterns cannot play in a loop of <paramref name="bars"/>, or null when they can.</summary>
        private static string FindPatternProblem(DspStepPattern kick, DspStepPattern snare, DspStepPattern hat, int bars, int stepsPerBeat)
        {
            foreach ((string drum, DspStepPattern pattern) in new[] { ("kick", kick), ("snare", snare), ("hi-hat", hat) })
            {
                if (!pattern.IsValid)
                {
                    return $"The {drum} pattern is not valid. {pattern.Problem}";
                }
            }

            int stepsPerBar = DspLoopLength.DefaultBeatsPerBar * stepsPerBeat;
            int evenBars = 1;
            int steps = stepsPerBar;
            while (evenBars <= DspLoopLength.MaximumBars && (steps % kick.StepCount != 0 || steps % snare.StepCount != 0 || steps % hat.StepCount != 0))
            {
                ++evenBars;
                steps += stepsPerBar;
            }

            if (bars % evenBars == 0)
            {
                return null;
            }

            string counts = $"The kick, snare and hi-hat patterns have {kick.StepCount}, {snare.StepCount} and {hat.StepCount} steps";
            return DspLoopLength.MaximumBars < evenBars
                ? $"{counts}, which do not repeat together within {DspLoopLength.MaximumBars} bars of {stepsPerBar} steps."
                : $"{counts}, which repeat together only in a multiple of {evenBars} bars of {stepsPerBar} steps. The loop has {bars}.";
        }

        private static DspStepSequencer CreateSequencer(DspStepPattern pattern)
        {
            DspStepSequencer sequencer = new() { OutputMode = DspStepSequencerOutputMode.Gate, GatePulseFrames = 1 };
            sequencer.TrySetPattern(pattern);
            return sequencer;
        }
    }
}
