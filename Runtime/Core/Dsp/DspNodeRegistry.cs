namespace WallstopStudios.DxAudio
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;

    /// <summary>
    /// Single source of truth for every DSP graph node and effect type: drives the editor add-node menu,
    /// <see cref="DspGraphJson"/> validation and serialization, and the generated schema specification.
    /// </summary>
    public static class DspNodeRegistry
    {
        /// <summary>Canonical type ID for a pass-through junction node.</summary>
        public const string JunctionTypeId = "junction";

        /// <summary>Canonical type ID for an effect-chain container node.</summary>
        public const string ChainTypeId = "chain";

        /// <summary>Canonical type ID for a reusable module reference node.</summary>
        public const string ModuleTypeId = "module";

        /// <summary>All registered node and effect descriptors in canonical order.</summary>
        public static IReadOnlyList<DspNodeDescriptor> All => AllReadOnly;

        /// <summary>Registered structural graph node descriptors (<c>junction</c>, <c>chain</c>, <c>module</c>).</summary>
        public static IReadOnlyList<DspNodeDescriptor> StructuralNodes => StructuralReadOnly;

        /// <summary>Registered audio and control source descriptors.</summary>
        public static IReadOnlyList<DspNodeDescriptor> SourceNodes => SourceReadOnly;

        /// <summary>Registered effect stage descriptors for chain nodes.</summary>
        public static IReadOnlyList<DspNodeDescriptor> EffectNodes => EffectReadOnly;

        private static readonly DspNodeDescriptor[] AllDescriptors = BuildDescriptors();
        private static readonly DspNodeDescriptor[] StructuralDescriptors = FilterByCategory(AllDescriptors, DspNodeCategory.Structural);
        private static readonly DspNodeDescriptor[] SourceDescriptors = FilterSources(AllDescriptors);
        private static readonly DspNodeDescriptor[] EffectDescriptors = FilterByCategory(AllDescriptors, DspNodeCategory.Effect);
        private static readonly IReadOnlyList<DspNodeDescriptor> AllReadOnly = Array.AsReadOnly(AllDescriptors);
        private static readonly IReadOnlyList<DspNodeDescriptor> StructuralReadOnly = Array.AsReadOnly(StructuralDescriptors);
        private static readonly IReadOnlyList<DspNodeDescriptor> SourceReadOnly = Array.AsReadOnly(SourceDescriptors);
        private static readonly IReadOnlyList<DspNodeDescriptor> EffectReadOnly = Array.AsReadOnly(EffectDescriptors);
        private static readonly Dictionary<string, DspNodeDescriptor> ByTypeId = BuildByTypeId(AllDescriptors);
        private static readonly Dictionary<Type, DspNodeDescriptor> ByRuntimeType = BuildByRuntimeType(AllDescriptors);

        /// <summary>Whether <paramref name="typeId"/> is registered in this registry.</summary>
        public static bool ContainsTypeId(string typeId)
        {
            return !string.IsNullOrEmpty(typeId) && ByTypeId.ContainsKey(typeId);
        }

        /// <summary>Looks up a descriptor by canonical schema <paramref name="typeId"/>.</summary>
        public static bool TryGetByTypeId(string typeId, out DspNodeDescriptor descriptor)
        {
            if (!string.IsNullOrEmpty(typeId) && ByTypeId.TryGetValue(typeId, out DspNodeDescriptor found))
            {
                descriptor = found;
                return true;
            }

            descriptor = null;
            return false;
        }

        /// <summary>Looks up a descriptor by runtime <see cref="DspSource"/> or <see cref="DspEffect"/> type.</summary>
        public static bool TryGetByRuntimeType(Type runtimeType, out DspNodeDescriptor descriptor)
        {
            if (runtimeType != null && ByRuntimeType.TryGetValue(runtimeType, out DspNodeDescriptor found))
            {
                descriptor = found;
                return true;
            }

            descriptor = null;
            return false;
        }

        /// <summary>Generates the machine-readable JSON specification of the <c>dxaudio-graph</c> schema from this registry.</summary>
        /// <remarks>
        /// The <c>objects</c> are the parts of a document, and the first one is the document itself. Each lists every key that
        /// it takes, and an import refuses another key or a missing one that is <c>required</c>. Where a key takes an object
        /// or an array of them, its <c>objects</c> name what each can be, except for the settings of a node.
        /// Each of the <c>nodes</c> names the <c>object</c> that holds it, and lists its <c>properties</c>, the settings that a
        /// document holds, and its <c>parameters</c>, the sockets that an edge or a live change names. A setting has a type, a
        /// default, and a range and a unit where there is one. An import moves a number outside its range to the nearest end,
        /// and refuses a value of another type. A <c>description</c> is a rule that the rest of the entry does not show, and a
        /// <c>deprecated</c> setting is one that only an older document has. A parameter with a <c>gate</c> also hears the fall
        /// of a wire.
        /// </remarks>
        public static string GenerateSpecificationJson()
        {
            DspJsonValue root = DspJsonValue.Object();
            root.Set("format", DspJsonValue.FromString(DspGraphJson.Format));
            root.Set("version", DspJsonValue.FromInt(DspGraphJson.CurrentVersion));

            root.Set("objects", DspGraphSchema.Describe());

            DspJsonValue nodesArray = DspJsonValue.Array();
            foreach (DspNodeDescriptor descriptor in AllDescriptors)
            {
                DspJsonValue entry = DspJsonValue.Object();
                entry.Set("type", DspJsonValue.FromString(descriptor.TypeId));
                entry.Set("object", DspJsonValue.FromString(DspGraphSchema.ObjectOf(descriptor).Name));
                entry.Set("displayName", DspJsonValue.FromString(descriptor.DisplayName));
                entry.Set("category", DspJsonValue.FromString(FormatCategory(descriptor.Category)));
                entry.Set("outputKind", DspJsonValue.FromString(FormatPortKind(descriptor.OutputKind)));

                DspJsonValue parametersArray = DspJsonValue.Array();
                IReadOnlyList<DspParameterDescriptor> parameters = descriptor.Parameters;
                for (int paramIndex = 0; paramIndex < parameters.Count; ++paramIndex)
                {
                    DspParameterDescriptor param = parameters[paramIndex];
                    DspJsonValue paramObj = DspJsonValue.Object();
                    paramObj.Set("key", DspJsonValue.FromString(param.Key));
                    paramObj.Set("displayName", DspJsonValue.FromString(param.DisplayName));
                    paramObj.Set("min", DspJsonValue.FromFloat(param.MinimumValue));
                    paramObj.Set("max", DspJsonValue.FromFloat(param.MaximumValue));
                    paramObj.Set("default", DspJsonValue.FromFloat(param.DefaultValue));
                    paramObj.Set("unit", DspJsonValue.FromString(param.UnitLabel));
                    paramObj.Set("kind", DspJsonValue.FromString(FormatPortKind(param.Kind)));
                    paramObj.Set("writeOnly", DspJsonValue.FromBool(param.IsWriteOnly));
                    if (param.IsGate)
                    {
                        paramObj.Set("gate", DspJsonValue.FromBool(true));
                    }

                    parametersArray.Add(paramObj);
                }

                entry.Set("parameters", parametersArray);
                entry.Set("choices", DescribeChoices(descriptor));
                entry.Set("properties", descriptor.DescribeProperties());
                nodesArray.Add(entry);
            }

            root.Set("nodes", nodesArray);
            return root.ToFormattedJson();
        }

        /// <summary>Generates a Markdown reference document of all registered node types directly from this registry.</summary>
        public static string GenerateSpecificationMarkdown()
        {
            StringBuilder builder = new();
            builder.Append("# DxAudio Graph Schema (`").Append(DspGraphJson.Format).Append("`, version ").Append(DspGraphJson.CurrentVersion).Append(")\n\n");
            builder.Append("Generated from `DspNodeRegistry`.\n\n");
            builder.Append("| Type | Display Name | Category | Output | Parameters |\n");
            builder.Append("| --- | --- | --- | --- | --- |\n");

            foreach (DspNodeDescriptor descriptor in AllDescriptors)
            {
                builder
                    .Append("| `")
                    .Append(descriptor.TypeId)
                    .Append("` | ")
                    .Append(descriptor.DisplayName)
                    .Append(" | ")
                    .Append(FormatCategory(descriptor.Category))
                    .Append(" | ")
                    .Append(FormatPortKind(descriptor.OutputKind))
                    .Append(" | ")
                    .Append(descriptor.Parameters.Count.ToString(CultureInfo.InvariantCulture))
                    .Append(" |\n");
            }

            return builder.ToString();
        }

        internal static string FormatPortKind(DspPortKind kind)
        {
            return kind == DspPortKind.Control ? "control" : "audio";
        }

        /// <summary>Lists each JSON property that takes a name instead of a number, with the names it accepts.</summary>
        private static DspJsonValue DescribeChoices(DspNodeDescriptor descriptor)
        {
            DspJsonValue choices = DspJsonValue.Array();
            foreach (DspJsonProperty property in descriptor.Properties)
            {
                if (property.Schema.TryGetProperty("values", out DspJsonValue values))
                {
                    DspJsonValue choice = DspJsonValue.Object();
                    choice.Set("key", DspJsonValue.FromString(property.Key));
                    choice.Set("values", values);
                    choices.Add(choice);
                }
            }

            return choices;
        }

        private static string FormatCategory(DspNodeCategory category)
        {
            switch (category)
            {
                case DspNodeCategory.Structural:
                    return "structural";
                case DspNodeCategory.AudioSource:
                    return "audio-source";
                case DspNodeCategory.ControlSource:
                    return "control-source";
                case DspNodeCategory.Effect:
                    return "effect";
                default:
                    return "structural";
            }
        }

        private static DspNodeDescriptor[] FilterByCategory(DspNodeDescriptor[] all, DspNodeCategory category)
        {
            List<DspNodeDescriptor> filtered = new();
            foreach (DspNodeDescriptor descriptor in all)
            {
                if (descriptor.Category == category)
                {
                    filtered.Add(descriptor);
                }
            }

            return filtered.ToArray();
        }

        private static DspNodeDescriptor[] FilterSources(DspNodeDescriptor[] all)
        {
            List<DspNodeDescriptor> filtered = new();
            foreach (DspNodeDescriptor descriptor in all)
            {
                if (descriptor.IsSource)
                {
                    filtered.Add(descriptor);
                }
            }

            return filtered.ToArray();
        }

        private static Dictionary<string, DspNodeDescriptor> BuildByTypeId(DspNodeDescriptor[] all)
        {
            Dictionary<string, DspNodeDescriptor> map = new(all.Length, StringComparer.Ordinal);
            foreach (DspNodeDescriptor descriptor in all)
            {
                map[descriptor.TypeId] = descriptor;
            }

            return map;
        }

        private static Dictionary<Type, DspNodeDescriptor> BuildByRuntimeType(DspNodeDescriptor[] all)
        {
            Dictionary<Type, DspNodeDescriptor> map = new(all.Length);
            foreach (DspNodeDescriptor descriptor in all)
            {
                if (descriptor.RuntimeType != null)
                {
                    map[descriptor.RuntimeType] = descriptor;
                }
            }

            return map;
        }

        private static DspNodeBuilder<TSource> Source<TSource>(string typeId, Func<TSource> factory)
            where TSource : DspSource
        {
            return new DspNodeBuilder<TSource>(properties => new DspNodeDescriptor(typeId, factory, properties));
        }

        private static DspNodeBuilder<TEffect> Effect<TEffect>(string typeId, Func<TEffect> factory)
            where TEffect : DspEffect
        {
            return new DspNodeBuilder<TEffect>(properties => new DspNodeDescriptor(typeId, factory, properties));
        }

        private static DspNodeDescriptor Envelope(string typeId, Func<DspEnvelope> factory)
        {
            return Source(typeId, factory)
                .Float("attackSeconds", node => node.AttackSeconds, (node, value) => node.AttackSeconds = value)
                .Float("holdSeconds", node => node.HoldSeconds, (node, value) => node.HoldSeconds = value)
                .Float("decaySeconds", node => node.DecaySeconds, (node, value) => node.DecaySeconds = value)
                .Float("sustainLevel", node => node.SustainLevel, (node, value) => node.SustainLevel = value)
                .Float("releaseSeconds", node => node.ReleaseSeconds, (node, value) => node.ReleaseSeconds = value)
                .Choice("curve", node => node.Curve, (node, value) => node.Curve = value)
                .Build();
        }

        /// <summary>Gives the choices of <paramref name="pick"/> their values. Without weights, every value is equally likely.</summary>
        private static bool TrySetPickValues(DspPick pick, float[] values)
        {
            bool isWeighted = 0 < pick.ChoiceCount;
            int count = values.Length;
            float[] weights = new float[count];
            for (int index = 0; index < count; ++index)
            {
                weights[index] = isWeighted ? pick.GetChoiceWeight(index) : 1f;
            }

            return (!isWeighted || pick.ChoiceCount == count) && pick.TrySetChoices(weights, count, values);
        }

        private static DspJsonValue WriteTone(DspTone tone)
        {
            DspJsonValue value = DspJsonValue.Object();
            value.Set("ratio", DspJsonValue.FromFloat(tone.Ratio));
            value.Set("amplitude", DspJsonValue.FromFloat(tone.Amplitude));
            return value;
        }

        private static bool TryReadTone(DspJsonValue value, out DspTone tone)
        {
            if (
                !value.IsObject
                || value.ObjectEntries.Count != 2
                || !value.TryGetProperty("ratio", out DspJsonValue ratio)
                || !ratio.TryGetSingle(out float ratioValue)
                || !value.TryGetProperty("amplitude", out DspJsonValue amplitude)
                || !amplitude.TryGetSingle(out float amplitudeValue)
            )
            {
                tone = new DspTone();
                return false;
            }

            tone = new DspTone(ratioValue, amplitudeValue);
            return true;
        }

        private static DspNodeDescriptor[] BuildDescriptors()
        {
            return new DspNodeDescriptor[]
            {
                new DspNodeDescriptor(JunctionTypeId, "Junction"),
                new DspNodeDescriptor(ChainTypeId, "Effect Chain"),
                new DspNodeDescriptor(ModuleTypeId, "Module"),
                // Audio sources
                Source("source.ad-envelope", () => new DspAdEnvelope())
                    .Float("attackSeconds", node => node.AttackSeconds, (node, value) => node.AttackSeconds = value)
                    .Float("decaySeconds", node => node.DecaySeconds, (node, value) => node.DecaySeconds = value)
                    .Choice("curve", node => node.Curve, (node, value) => node.Curve = value)
                    .Build(),
                Envelope("source.envelope", () => new DspEnvelope()),
                Source("source.dust", () => new DspDust())
                    .Float("densityHz", node => node.DensityHz, (node, value) => node.DensityHz = value)
                    .Float("gain", node => node.Gain, (node, value) => node.Gain = value)
                    .Bool("bipolar", node => node.Bipolar, (node, value) => node.Bipolar = value)
                    .Build(),
                Source("source.fm-bell", () => new DspFmBell())
                    .Float("baseFrequencyHz", node => node.BaseFrequencyHz, (node, value) => node.BaseFrequencyHz = value)
                    .Float("modulatorRatio", node => node.ModulatorRatio, (node, value) => node.ModulatorRatio = value)
                    .Float("modulationIndex", node => node.ModulationIndex, (node, value) => node.ModulationIndex = value)
                    .Float("decaySeconds", node => node.DecaySeconds, (node, value) => node.DecaySeconds = value)
                    .Float("indexDecaySeconds", node => node.IndexDecaySeconds, (node, value) => node.IndexDecaySeconds = value)
                    .Float("velocity", node => node.Velocity, (node, value) => node.Velocity = value)
                    .Build(),
                Source("source.hi-hat", () => new DspHiHat())
                    .Float("decaySeconds", node => node.DecaySeconds, (node, value) => node.DecaySeconds = value)
                    .Float("tone", node => node.Tone, (node, value) => node.Tone = value)
                    .Float("accent", node => node.Accent, (node, value) => node.Accent = value)
                    .Build(),
                Source("source.karplus-string", () => new DspKarplusString())
                    .Float("frequencyHz", node => node.FrequencyHz, (node, value) => node.FrequencyHz = value)
                    .Float("decaySeconds", node => node.DecaySeconds, (node, value) => node.DecaySeconds = value)
                    .Float("brightness", node => node.Brightness, (node, value) => node.Brightness = value)
                    .Float("damping", node => node.Damping, (node, value) => node.Damping = value)
                    .Float("excitationDurationSeconds", node => node.ExcitationDurationSeconds, (node, value) => node.ExcitationDurationSeconds = value)
                    .Float("velocity", node => node.Velocity, (node, value) => node.Velocity = value)
                    .Float("feedback", node => node.Feedback, (node, value) => node.Feedback = value)
                    .Build(),
                Source("source.kick-drum", () => new DspKickDrum())
                    .Float("frequencyHz", node => node.FrequencyHz, (node, value) => node.FrequencyHz = value)
                    .Float("startFrequencyHz", node => node.StartFrequencyHz, (node, value) => node.StartFrequencyHz = value)
                    .Float("pitchDecaySeconds", node => node.PitchDecaySeconds, (node, value) => node.PitchDecaySeconds = value)
                    .Float("decaySeconds", node => node.DecaySeconds, (node, value) => node.DecaySeconds = value)
                    .Float("tone", node => node.Tone, (node, value) => node.Tone = value)
                    .Float("click", node => node.Click, (node, value) => node.Click = value)
                    .Float("accent", node => node.Accent, (node, value) => node.Accent = value)
                    .Build(),
                Source("source.noise", () => new DspNoise())
                    .Choice("color", node => node.Color, (node, value) => node.Color = value)
                    .Float("gain", node => node.Gain, (node, value) => node.Gain = value)
                    .Build(),
                Source("source.particle", () => new DspParticle())
                    .Float("densityHz", node => node.DensityHz, (node, value) => node.DensityHz = value)
                    .Float("baseFrequencyHz", node => node.BaseFrequencyHz, (node, value) => node.BaseFrequencyHz = value)
                    .Float("spreadSemitones", node => node.SpreadSemitones, (node, value) => node.SpreadSemitones = value)
                    .Scale(node => node.Scale, (node, scale) => node.TrySetScale(scale), "baseFrequencyHz", "; leave it out for any pitch")
                    .Float("randomRateHz", node => node.RandomRateHz, (node, value) => node.RandomRateHz = value)
                    .Float("resonance", node => node.Resonance, (node, value) => node.Resonance = value)
                    .Float("gain", node => node.Gain, (node, value) => node.Gain = value)
                    .Build(),
                Source("source.oscillator", () => new DspPolyBlepOscillator())
                    .Choice("waveform", node => node.Waveform, (node, value) => node.Waveform = value)
                    .Float("frequencyHz", node => node.FrequencyHz, (node, value) => node.FrequencyHz = value)
                    .Float("pulseWidth", node => node.PulseWidth, (node, value) => node.PulseWidth = value)
                    .Float("gain", node => node.Gain, (node, value) => node.Gain = value)
                    .Build(),
                Source("source.tone-bank", () => new DspToneBank())
                    .Choice("waveform", node => node.Waveform, (node, value) => node.Waveform = value)
                    .Float("baseFrequencyHz", node => node.BaseFrequencyHz, (node, value) => node.BaseFrequencyHz = value)
                    .Float("pulseWidth", node => node.PulseWidth, (node, value) => node.PulseWidth = value)
                    .Float("gain", node => node.Gain, (node, value) => node.Gain = value)
                    .List(
                        "tones",
                        "object",
                        "objects with only a finite \"ratio\" and a finite \"amplitude\"",
                        node => node.CopyTones(),
                        WriteTone,
                        TryReadTone,
                        (node, tones) => node.TrySetTones(tones, tones.Length),
                        DspToneBank.MaximumTones,
                        "tones with only a \"ratio\" above 0 and an \"amplitude\" of at least 0, and one amplitude above 0"
                    )
                    .Float("detuneCents", node => node.DetuneCents, (node, value) => node.DetuneCents = value)
                    .Float("driftDepth", node => node.DriftDepth, (node, value) => node.DriftDepth = value)
                    .Float("driftSeconds", node => node.DriftSeconds, (node, value) => node.DriftSeconds = value)
                    .Float("stereoWidth", node => node.StereoWidth, (node, value) => node.StereoWidth = value)
                    .Build(),
                Source("source.resonator-bank", () => new DspResonatorBank())
                    .Int(
                        "modeCount",
                        node => node.ModeCount,
                        (node, value) => node.ModeCount = value,
                        "the number of ratios that play, from \"customRatios\" or else from \"ratioSet\"; a shorter list gets more ratios"
                    )
                    .Float("baseFrequencyHz", node => node.BaseFrequencyHz, (node, value) => node.BaseFrequencyHz = value)
                    // The ratio set turns custom ratios off, so it comes before them.
                    .Choice("ratioSet", node => node.RatioSet, (node, value) => node.RatioSet = value)
                    .FloatArray(
                        "customRatios",
                        node => node.UsesCustomRatios ? node.ModeCount : 0,
                        (node, index) => node.GetRatio(index),
                        (node, values) => node.TrySetCustomRatios(values),
                        DspResonatorBank.MaximumModeCount,
                        $"ratios above 0 that stay finite when the bank extends the list to {DspResonatorBank.MaximumModeCount}"
                    )
                    .Float("decaySeconds", node => node.DecaySeconds, (node, value) => node.DecaySeconds = value)
                    .Float("brightnessTilt", node => node.BrightnessTilt, (node, value) => node.BrightnessTilt = value)
                    .Float("dampingSpread", node => node.DampingSpread, (node, value) => node.DampingSpread = value)
                    .Choice("excitation", node => node.Excitation, (node, value) => node.Excitation = value)
                    .Float("excitationDurationSeconds", node => node.ExcitationDurationSeconds, (node, value) => node.ExcitationDurationSeconds = value)
                    .Float("velocity", node => node.Velocity, (node, value) => node.Velocity = value)
                    .Build(),
                Source("source.snare-drum", () => new DspSnareDrum())
                    .Float("frequencyHz", node => node.FrequencyHz, (node, value) => node.FrequencyHz = value)
                    .Float("decaySeconds", node => node.DecaySeconds, (node, value) => node.DecaySeconds = value)
                    .Float("snappy", node => node.Snappy, (node, value) => node.Snappy = value)
                    .Float("tone", node => node.Tone, (node, value) => node.Tone = value)
                    .Float("accent", node => node.Accent, (node, value) => node.Accent = value)
                    .Build(),
                Source("source.thud", () => new DspThud())
                    .Float("frequencyHz", node => node.FrequencyHz, (node, value) => node.FrequencyHz = value)
                    .Float("startFrequencyHz", node => node.StartFrequencyHz, (node, value) => node.StartFrequencyHz = value)
                    .Float("pitchDecaySeconds", node => node.PitchDecaySeconds, (node, value) => node.PitchDecaySeconds = value)
                    .Float("decaySeconds", node => node.DecaySeconds, (node, value) => node.DecaySeconds = value)
                    .Float("clickAmount", node => node.ClickAmount, (node, value) => node.ClickAmount = value)
                    .Float("clickDurationSeconds", node => node.ClickDurationSeconds, (node, value) => node.ClickDurationSeconds = value)
                    .Float("velocity", node => node.Velocity, (node, value) => node.Velocity = value)
                    .Build(),
                // Control sources
                Source("source.chance", () => new DspChance())
                    .Choice("mode", node => node.Mode, (node, value) => node.Mode = value)
                    .Float("probability", node => node.Probability, (node, value) => node.Probability = value)
                    .Float("pityStep", node => node.PityStep, (node, value) => node.PityStep = value)
                    .Int("pityMaxMisses", node => node.PityMaxMisses, (node, value) => node.PityMaxMisses = value)
                    .Bool("holdResult", node => node.HoldResult, (node, value) => node.HoldResult = value)
                    .Build(),
                Envelope("source.control-envelope", () => new DspControlEnvelope()),
                Source("source.clock", () => new DspClock())
                    .Float("bpm", node => node.Bpm, (node, value) => node.Bpm = value)
                    .Float("secondsPerPulse", node => node.SecondsPerPulse, (node, value) => node.SecondsPerPulse = value)
                    .Int("division", node => node.Division, (node, value) => node.Division = value, "a power of two; another number becomes the nearest one")
                    .Float("pulseWidth", node => node.PulseWidth, (node, value) => node.PulseWidth = value)
                    .Build(),
                Source("source.drift", () => new DspDrift())
                    .Float("center", node => node.Center, (node, value) => node.Center = value)
                    .Float("speed", node => node.Speed, (node, value) => node.Speed = value)
                    .Float("memorySeconds", node => node.MemorySeconds, (node, value) => node.MemorySeconds = value)
                    .Int("octaves", node => node.Octaves, (node, value) => node.Octaves = value)
                    .Int("lacunarity", node => node.Lacunarity, (node, value) => node.Lacunarity = value)
                    .Float("persistence", node => node.Persistence, (node, value) => node.Persistence = value)
                    .Float("fractalAmount", node => node.FractalAmount, (node, value) => node.FractalAmount = value)
                    .Float("loopPeriodSeconds", node => node.LoopPeriodSeconds, (node, value) => node.LoopPeriodSeconds = value)
                    .Build(),
                Source("source.lfo", () => new DspLfo())
                    .Choice("waveform", node => node.Waveform, (node, value) => node.Waveform = value)
                    .Float("frequencyHz", node => node.FrequencyHz, (node, value) => node.FrequencyHz = value)
                    .Bool("tempoSync", node => node.TempoSync, (node, value) => node.TempoSync = value)
                    .Float("tempoBpm", node => node.TempoBpm, (node, value) => node.TempoBpm = value)
                    .Float("beatsPerCycle", node => node.BeatsPerCycle, (node, value) => node.BeatsPerCycle = value)
                    .Float("phaseOffset", node => node.PhaseOffset, (node, value) => node.PhaseOffset = value)
                    .Float("depth", node => node.Depth, (node, value) => node.Depth = value)
                    .Float("offset", node => node.Offset, (node, value) => node.Offset = value)
                    .Build(),
                Source("source.pick", () => new DspPick())
                    .Float("temperature", node => node.Temperature, (node, value) => node.Temperature = value)
                    .FloatArray(
                        "weights",
                        node => node.ChoiceCount,
                        (node, index) => node.GetChoiceWeight(index),
                        (node, values) => node.TrySetChoices(values, values.Length),
                        DspPick.MaximumChoices,
                        "finite values"
                    )
                    .FloatArray(
                        "values",
                        node => node.ChoiceCount,
                        (node, index) => node.GetChoiceValue(index),
                        TrySetPickValues,
                        DspPick.MaximumChoices,
                        "finite values and must match \"weights\" in length if both are present"
                    )
                    .Build(),
                Source("source.quantizer", () => new DspQuantizer())
                    .Float("inputSemitones", node => node.InputSemitones, (node, value) => node.InputSemitones = value)
                    .Float("baseSemitones", node => node.BaseSemitones, (node, value) => node.BaseSemitones = value)
                    .Scale(node => node.Scale, (node, scale) => node.TrySetScale(scale), "baseSemitones")
                    .Build(),
                Source("source.sample-hold", () => new DspSampleHold())
                    .Float("inputValue", node => node.InputValue, (node, value) => node.InputValue = value)
                    .Float("rateHz", node => node.RateHz, (node, value) => node.RateHz = value)
                    .Float("minimumValue", node => node.MinimumValue, (node, value) => node.MinimumValue = value)
                    .Float("maximumValue", node => node.MaximumValue, (node, value) => node.MaximumValue = value)
                    .Bool("useRandomInput", node => node.UseRandomInput, (node, value) => node.UseRandomInput = value)
                    .Float("slewSeconds", node => node.SlewSeconds, (node, value) => node.SlewSeconds = value)
                    .Build(),
                Source("source.step-sequencer", () => new DspStepSequencer())
                    .Float("minimumValue", node => node.MinimumValue, (node, value) => node.MinimumValue = value)
                    .Float("maximumValue", node => node.MaximumValue, (node, value) => node.MaximumValue = value)
                    .Choice("outputMode", node => node.OutputMode, (node, value) => node.OutputMode = value)
                    .Int("gatePulseFrames", node => node.GatePulseFrames, (node, value) => node.GatePulseFrames = value)
                    .FloatArray(
                        "steps",
                        node => node.StepCount,
                        (node, index) => node.GetStep(index),
                        (node, values) => node.TrySetSteps(values, values.Length),
                        DspStepSequencer.MaximumSteps,
                        "finite values from 0 to 1"
                    )
                    .Build(),
                // Effects
                Effect("effect.bit-crusher", () => new DspBitCrusher())
                    .Int("bits", node => node.Bits, (node, value) => node.Bits = value)
                    .Int("rateReduction", node => node.RateReduction, (node, value) => node.RateReduction = value)
                    .Build(),
                Effect("effect.chorus", () => new DspChorus())
                    .Float("rateHertz", node => node.RateHertz, (node, value) => node.RateHertz = value)
                    .Float("depthSeconds", node => node.DepthSeconds, (node, value) => node.DepthSeconds = value)
                    .Float("mix", node => node.Mix, (node, value) => node.Mix = value)
                    .Build(),
                Effect("effect.compressor", () => new DspCompressor())
                    .Float("thresholdDecibels", node => node.ThresholdDecibels, (node, value) => node.ThresholdDecibels = value)
                    .Float("ratio", node => node.Ratio, (node, value) => node.Ratio = value)
                    .Float("attackSeconds", node => node.AttackSeconds, (node, value) => node.AttackSeconds = value)
                    .Float("releaseSeconds", node => node.ReleaseSeconds, (node, value) => node.ReleaseSeconds = value)
                    .Float("makeupDecibels", node => node.MakeupDecibels, (node, value) => node.MakeupDecibels = value)
                    .Build(),
                Effect("effect.delay", () => new DspDelay())
                    .Float("delaySeconds", node => node.DelaySeconds, (node, value) => node.DelaySeconds = value)
                    .Float("feedback", node => node.Feedback, (node, value) => node.Feedback = value)
                    .Float("echoLevel", node => node.EchoLevel, (node, value) => node.EchoLevel = value)
                    .Build(),
                Effect("effect.distortion", () => new DspDistortion())
                    .Float("drive", node => node.Drive, (node, value) => node.Drive = value)
                    .Float("toneHz", node => node.ToneHz, (node, value) => node.ToneHz = value)
                    .Build(),
                Effect("effect.filter", () => new DspFilter())
                    .Choice("mode", node => node.Mode, (node, value) => node.Mode = value)
                    .Float("frequencyHz", node => node.FrequencyHz, (node, value) => node.FrequencyHz = value)
                    .Float("quality", node => node.Quality, (node, value) => node.Quality = value)
                    .Float("peakDecibels", node => node.PeakDecibels, (node, value) => node.PeakDecibels = value)
                    .Build(),
                Effect("effect.limiter", () => new DspLimiter())
                    // Up to 0.8.0, a document held the ceiling as a linear gain.
                    .OldFloat("ceiling", (node, value) => node.CeilingDecibels = AudioMath.LinearToDecibels(value))
                    .Float("ceilingDecibels", node => node.CeilingDecibels, (node, value) => node.CeilingDecibels = value)
                    .Float("lookaheadSeconds", node => node.LookaheadSeconds, (node, value) => node.LookaheadSeconds = value)
                    .Float("releaseSeconds", node => node.ReleaseSeconds, (node, value) => node.ReleaseSeconds = value)
                    .Bool("truePeak", node => node.TruePeak, (node, value) => node.TruePeak = value)
                    .Build(),
                Effect("effect.noise-gate", () => new DspNoiseGate())
                    .Float("thresholdDecibels", node => node.ThresholdDecibels, (node, value) => node.ThresholdDecibels = value)
                    .Float("attackSeconds", node => node.AttackSeconds, (node, value) => node.AttackSeconds = value)
                    .Float("releaseSeconds", node => node.ReleaseSeconds, (node, value) => node.ReleaseSeconds = value)
                    .Build(),
                Effect("effect.phaser", () => new DspPhaser())
                    .Float("rateHertz", node => node.RateHertz, (node, value) => node.RateHertz = value)
                    .Float("depth", node => node.Depth, (node, value) => node.Depth = value)
                    .Build(),
                Effect("effect.pitch-shifter", () => new DspPitchShifter())
                    .Float("semitones", node => node.Semitones, (node, value) => node.Semitones = value)
                    .Float("windowSeconds", node => node.WindowSeconds, (node, value) => node.WindowSeconds = value)
                    .Build(),
                Effect("effect.reverb", () => new DspReverb())
                    .Float("decaySeconds", node => node.DecaySeconds, (node, value) => node.DecaySeconds = value)
                    .Float("highDecayRatio", node => node.HighDecayRatio, (node, value) => node.HighDecayRatio = value)
                    .Float("crossoverHz", node => node.CrossoverHz, (node, value) => node.CrossoverHz = value)
                    .Float("wetLevel", node => node.WetLevel, (node, value) => node.WetLevel = value)
                    .Build(),
                Effect("effect.stereo-width", () => new DspStereoWidth()).Float("width", node => node.Width, (node, value) => node.Width = value).Build(),
                Effect("effect.tremolo", () => new DspTremolo())
                    .Float("rateHertz", node => node.RateHertz, (node, value) => node.RateHertz = value)
                    .Float("depth", node => node.Depth, (node, value) => node.Depth = value)
                    .Build(),
            };
        }
    }
}
