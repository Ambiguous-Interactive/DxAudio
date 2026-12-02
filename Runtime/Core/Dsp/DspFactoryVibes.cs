namespace WallstopStudios.DxAudio
{
    /// <summary>Engine-free factory vibes for lofi, atmospheric, and dark procedural synthesis.</summary>
    public static class DspFactoryVibes
    {
        /// <summary>
        /// Creates the <c>Lofi</c> factory vibe: plucked voice with slow pitch drift, subtle pink hiss, bit-crush and
        /// sample-rate reduction, soft saturation, warm low-pass (3-8 kHz), and a short room reverb.
        /// </summary>
        public static DspVibeDefinition CreateLofi(int candidateCount = DspVibeDefinition.DefaultCandidateCount)
        {
            DspModuleNodeDefinition[] nodes =
            {
                DspModuleNodeDefinition.ForSource(
                    "drift",
                    () =>
                    {
                        DspDrift drift = new();
                        drift.Center = 0f;
                        drift.Speed = 0.6f;
                        drift.MemorySeconds = 1.5f;
                        return drift;
                    }
                ),
                DspModuleNodeDefinition.ForSource(
                    "voice",
                    () =>
                    {
                        DspKarplusString pluck = new();
                        pluck.FrequencyHz = 220f;
                        pluck.Damping = 0.35f;
                        pluck.DecaySeconds = 0.45f;
                        pluck.Brightness = 0.45f;
                        pluck.Velocity = 0.65f;
                        return pluck;
                    }
                ),
                DspModuleNodeDefinition.ForSource(
                    "hiss",
                    () =>
                    {
                        DspNoise noise = new();
                        noise.Color = DspNoiseColor.Pink;
                        noise.Gain = 0.015f;
                        return noise;
                    }
                ),
                DspModuleNodeDefinition.ForJunction("sum"),
                DspModuleNodeDefinition.ForChain(
                    "lofi",
                    () =>
                    {
                        DspBitCrusher crusher = new();
                        crusher.Bits = 11;
                        crusher.RateReduction = 3;

                        DspDistortion saturation = new();
                        saturation.Drive = 1.6f;
                        saturation.ToneHz = 6000f;

                        DspFilter lowPass = new();
                        lowPass.Mode = DspFilterMode.LowPass;
                        lowPass.FrequencyHz = 4500f;
                        lowPass.Quality = 0.75f;

                        DspReverb room = new();
                        room.DecaySeconds = 0.35f;
                        room.WetLevel = 0.18f;

                        return BuildChain(crusher, saturation, lowPass, room);
                    }
                ),
            };

            DspModuleEdgeDefinition[] edges =
            {
                DspModuleEdgeDefinition.ForModulation("drift", "voice", "frequencyHz", 0.5f),
                DspModuleEdgeDefinition.ForAudio("voice", "sum"),
                DspModuleEdgeDefinition.ForAudio("hiss", "sum"),
                DspModuleEdgeDefinition.ForAudio("sum", "lofi"),
            };

            DspExposedKnob[] knobs =
            {
                new("pitch", "voice", "frequencyHz", 220f, 110f, 520f),
                new("damping", "voice", "damping", 0.35f, 0.15f, 0.75f),
                new("brightness", "voice", "brightness", 0.45f, 0.15f, 0.75f),
                new("hissLevel", "hiss", "gain", 0.015f, 0.004f, 0.03f),
                new("driftSpeed", "drift", "speed", 0.6f, 0.15f, 1.5f),
                new("cutoffHz", "lofi", "2.frequencyHz", 4500f, 3000f, 8000f),
                new("velocity", "voice", "velocity", 0.65f, 0.2f, 0.85f),
            };

            DspModuleDefinition template = new("LofiPluck", nodes, edges, string.Empty, "lofi", knobs);

            DspKnobRange[] ranges =
            {
                new("voice", "pitch", 140f, 440f, DspKnobRangeShape.Centered),
                new("voice", "damping", 0.2f, 0.65f, DspKnobRangeShape.Centered),
                new("voice", "brightness", 0.2f, 0.7f, DspKnobRangeShape.LowBiased),
                new("hiss", "hissLevel", 0.005f, 0.025f, DspKnobRangeShape.LowBiased),
                new("drift", "driftSpeed", 0.2f, 1.2f, DspKnobRangeShape.Uniform),
                new("lofi", "cutoffHz", 3000f, 8000f, DspKnobRangeShape.Centered),
            };

            DspKnobLock[] locks = { new("voice", "velocity", 0.62f) };

            return new DspVibeDefinition(
                "Lofi",
                template,
                ranges,
                locks,
                renderSeconds: 0.45f,
                sampleRate: DspVibeDefinition.DefaultSampleRate,
                channels: 1,
                candidateCount: candidateCount,
                gridAxisX: DspVibeFeatureAxis.CentroidHz,
                gridAxisY: DspVibeFeatureAxis.T60Seconds,
                gridResolution: DspVibeDefinition.DefaultGridResolution,
                qualityGate: DspVibeQualityGate.Default
            );
        }

        /// <summary>
        /// Creates the <c>Atmospheric</c> factory vibe: detuned bell/pad harmonic source with pink noise bed, drifting
        /// low-pass filter, delay, and long damped reverb.
        /// </summary>
        public static DspVibeDefinition CreateAtmospheric(int candidateCount = DspVibeDefinition.DefaultCandidateCount)
        {
            DspModuleNodeDefinition[] nodes =
            {
                DspModuleNodeDefinition.ForSource(
                    "drift",
                    () =>
                    {
                        DspDrift drift = new();
                        drift.Center = 0f;
                        drift.Speed = 0.35f;
                        drift.MemorySeconds = 2.0f;
                        return drift;
                    }
                ),
                DspModuleNodeDefinition.ForSource(
                    "pad",
                    () =>
                    {
                        DspFmBell bell = new();
                        bell.BaseFrequencyHz = 260f;
                        bell.ModulatorRatio = 2.01f;
                        bell.ModulationIndex = 1.4f;
                        bell.DecaySeconds = 1.2f;
                        bell.Velocity = 0.55f;
                        return bell;
                    }
                ),
                DspModuleNodeDefinition.ForSource(
                    "bed",
                    () =>
                    {
                        DspNoise noise = new();
                        noise.Color = DspNoiseColor.Pink;
                        noise.Gain = 0.05f;
                        return noise;
                    }
                ),
                DspModuleNodeDefinition.ForJunction("sum"),
                DspModuleNodeDefinition.ForChain(
                    "space",
                    () =>
                    {
                        DspFilter lowPass = new();
                        lowPass.Mode = DspFilterMode.LowPass;
                        lowPass.FrequencyHz = 2200f;
                        lowPass.Quality = 0.9f;

                        DspDelay delay = new();
                        delay.DelaySeconds = 0.16f;
                        delay.Feedback = 0.35f;
                        delay.EchoLevel = 0.3f;

                        DspReverb reverb = new();
                        reverb.DecaySeconds = 2.4f;
                        reverb.WetLevel = 0.45f;

                        return BuildChain(lowPass, delay, reverb);
                    }
                ),
            };

            DspModuleEdgeDefinition[] edges =
            {
                DspModuleEdgeDefinition.ForAudio("pad", "sum"),
                DspModuleEdgeDefinition.ForAudio("bed", "sum"),
                DspModuleEdgeDefinition.ForAudio("sum", "space"),
                DspModuleEdgeDefinition.ForModulation("drift", "space", "frequencyHz", 350f, 0f, 0),
            };

            DspExposedKnob[] knobs =
            {
                new("pitch", "pad", "baseFrequencyHz", 260f, 130f, 660f),
                new("modIndex", "pad", "modulationIndex", 1.4f, 0.3f, 3.5f),
                new("decay", "pad", "decaySeconds", 1.2f, 0.5f, 2.5f),
                new("bedLevel", "bed", "gain", 0.05f, 0.02f, 0.12f),
                new("cutoffHz", "space", "0.frequencyHz", 2200f, 700f, 4800f),
                new("driftSpeed", "drift", "speed", 0.35f, 0.1f, 1.0f),
                new("velocity", "pad", "velocity", 0.55f, 0.2f, 0.8f),
            };

            DspModuleDefinition template = new("AtmosphericSpace", nodes, edges, string.Empty, "space", knobs);

            DspKnobRange[] ranges =
            {
                new("pad", "pitch", 160f, 520f, DspKnobRangeShape.Centered),
                new("pad", "modIndex", 0.4f, 2.6f, DspKnobRangeShape.LowBiased),
                new("pad", "decay", 0.7f, 2.0f, DspKnobRangeShape.Uniform),
                new("bed", "bedLevel", 0.025f, 0.09f, DspKnobRangeShape.LowBiased),
                new("space", "cutoffHz", 900f, 4000f, DspKnobRangeShape.Centered),
                new("drift", "driftSpeed", 0.12f, 0.8f, DspKnobRangeShape.Uniform),
            };

            DspKnobLock[] locks = { new("pad", "velocity", 0.52f) };

            return new DspVibeDefinition(
                "Atmospheric",
                template,
                ranges,
                locks,
                renderSeconds: 0.55f,
                sampleRate: DspVibeDefinition.DefaultSampleRate,
                channels: 1,
                candidateCount: candidateCount,
                gridAxisX: DspVibeFeatureAxis.CentroidHz,
                gridAxisY: DspVibeFeatureAxis.SpectralFlatness,
                gridResolution: DspVibeDefinition.DefaultGridResolution,
                qualityGate: DspVibeQualityGate.Default
            );
        }

        /// <summary>
        /// Creates the <c>Dark</c> factory vibe: low sub thud paired with metallic inharmonic resonances, slow deep
        /// filter drift, low-centroid filtering, and long dark reverb.
        /// </summary>
        public static DspVibeDefinition CreateDark(int candidateCount = DspVibeDefinition.DefaultCandidateCount)
        {
            DspModuleNodeDefinition[] nodes =
            {
                DspModuleNodeDefinition.ForSource(
                    "drift",
                    () =>
                    {
                        DspDrift drift = new();
                        drift.Center = 0f;
                        drift.Speed = 0.25f;
                        drift.MemorySeconds = 2.5f;
                        return drift;
                    }
                ),
                DspModuleNodeDefinition.ForSource(
                    "sub",
                    () =>
                    {
                        DspThud thud = new();
                        thud.FrequencyHz = 72f;
                        thud.DecaySeconds = 0.35f;
                        thud.ClickAmount = 0.12f;
                        thud.Velocity = 0.55f;
                        return thud;
                    }
                ),
                DspModuleNodeDefinition.ForSource(
                    "metal",
                    () =>
                    {
                        DspResonatorBank bank = new();
                        bank.RatioSet = DspResonatorRatioSet.Metal;
                        bank.BaseFrequencyHz = 130f;
                        bank.DecaySeconds = 0.85f;
                        bank.BrightnessTilt = -0.55f;
                        bank.DampingSpread = 0.65f;
                        bank.Velocity = 0.45f;
                        return bank;
                    }
                ),
                DspModuleNodeDefinition.ForJunction("sum"),
                DspModuleNodeDefinition.ForChain(
                    "darkVerb",
                    () =>
                    {
                        DspFilter lowPass = new();
                        lowPass.Mode = DspFilterMode.LowPass;
                        lowPass.FrequencyHz = 950f;
                        lowPass.Quality = 0.85f;

                        DspReverb reverb = new();
                        reverb.DecaySeconds = 2.6f;
                        reverb.WetLevel = 0.42f;

                        return BuildChain(lowPass, reverb);
                    }
                ),
            };

            DspModuleEdgeDefinition[] edges =
            {
                DspModuleEdgeDefinition.ForAudio("sub", "sum"),
                DspModuleEdgeDefinition.ForAudio("metal", "sum"),
                DspModuleEdgeDefinition.ForAudio("sum", "darkVerb"),
                DspModuleEdgeDefinition.ForModulation("drift", "darkVerb", "frequencyHz", 160f, 0f, 0),
            };

            DspExposedKnob[] knobs =
            {
                new("subHz", "sub", "frequencyHz", 72f, 45f, 120f),
                new("subDecay", "sub", "decaySeconds", 0.35f, 0.18f, 0.65f),
                new("metalHz", "metal", "baseFrequencyHz", 130f, 75f, 280f),
                new("metalDecay", "metal", "decaySeconds", 0.85f, 0.35f, 1.8f),
                new("brightness", "metal", "brightnessTilt", -0.55f, -0.95f, -0.1f),
                new("cutoffHz", "darkVerb", "0.frequencyHz", 950f, 350f, 1800f),
                new("subVelocity", "sub", "velocity", 0.55f, 0.2f, 0.75f),
            };

            DspModuleDefinition template = new("DarkImpact", nodes, edges, string.Empty, "darkVerb", knobs);

            DspKnobRange[] ranges =
            {
                new("sub", "subHz", 50f, 105f, DspKnobRangeShape.LowBiased),
                new("sub", "subDecay", 0.2f, 0.55f, DspKnobRangeShape.Centered),
                new("metal", "metalHz", 85f, 240f, DspKnobRangeShape.LowBiased),
                new("metal", "metalDecay", 0.45f, 1.5f, DspKnobRangeShape.Uniform),
                new("metal", "brightness", -0.9f, -0.2f, DspKnobRangeShape.LowBiased),
                new("darkVerb", "cutoffHz", 400f, 1500f, DspKnobRangeShape.LowBiased),
            };

            DspKnobLock[] locks = { new("sub", "subVelocity", 0.52f) };

            return new DspVibeDefinition(
                "Dark",
                template,
                ranges,
                locks,
                renderSeconds: 0.55f,
                sampleRate: DspVibeDefinition.DefaultSampleRate,
                channels: 1,
                candidateCount: candidateCount,
                gridAxisX: DspVibeFeatureAxis.CentroidHz,
                gridAxisY: DspVibeFeatureAxis.T60Seconds,
                gridResolution: DspVibeDefinition.DefaultGridResolution,
                qualityGate: DspVibeQualityGate.Default
            );
        }

        private static DspChain BuildChain(params DspEffect[] effects)
        {
            DspChain chain = new();
            foreach (DspEffect effect in effects)
            {
                chain.Add(effect);
            }

            return chain;
        }
    }
}
