namespace WallstopStudios.DxAudio.Tests
{
    using System;
    using System.Collections.Generic;
    using System.Reflection;
    using NUnit.Framework;

    [TestFixture]
    public sealed class DspGraphJsonTests
    {
        private const int SampleRate = 48_000;
        private const int Channels = 2;
        private const int RenderFrames = 2_048;
        private const ulong TestSeed = 0x51A7_9921_C0DE_1337UL;

        private static IEnumerable<TestCaseData> AllSourceCases()
        {
            yield return new TestCaseData(
                "source.ad-envelope",
                (Func<DspSource>)(
                    () =>
                        new DspAdEnvelope
                        {
                            AttackSeconds = 0.015f,
                            DecaySeconds = 0.12f,
                            Curve = DspEnvelopeCurve.Linear,
                        }
                ),
                true
            ).SetName("RoundTripSourceAdEnvelope");

            yield return new TestCaseData(
                "source.envelope",
                (Func<DspSource>)(
                    () =>
                        new DspEnvelope
                        {
                            AttackSeconds = 0.004f,
                            HoldSeconds = 0.002f,
                            DecaySeconds = 0.006f,
                            SustainLevel = 0.35f,
                            ReleaseSeconds = 0.02f,
                            Curve = DspEnvelopeCurve.Linear,
                        }
                ),
                true
            ).SetName("RoundTripSourceEnvelope");

            yield return new TestCaseData(
                "source.dust",
                (Func<DspSource>)(
                    () =>
                        new DspDust
                        {
                            DensityHz = 240f,
                            Gain = 0.7f,
                            Bipolar = false,
                        }
                ),
                false
            ).SetName("RoundTripSourceDust");

            yield return new TestCaseData(
                "source.fm-bell",
                (Func<DspSource>)(
                    () =>
                        new DspFmBell
                        {
                            BaseFrequencyHz = 330f,
                            ModulatorRatio = 2.41f,
                            ModulationIndex = 4.5f,
                            DecaySeconds = 0.4f,
                            IndexDecaySeconds = 0.15f,
                            Velocity = 0.85f,
                        }
                ),
                true
            ).SetName("RoundTripSourceFmBell");

            yield return new TestCaseData(
                "source.hi-hat",
                (Func<DspSource>)(
                    () =>
                        new DspHiHat
                        {
                            DecaySeconds = 0.08f,
                            Tone = 0.72f,
                            Accent = 0.9f,
                        }
                ),
                true
            ).SetName("RoundTripSourceHiHat");

            yield return new TestCaseData(
                "source.karplus-string",
                (Func<DspSource>)(
                    () =>
                        new DspKarplusString
                        {
                            FrequencyHz = 196f,
                            DecaySeconds = 0.8f,
                            Brightness = 0.65f,
                            Damping = 0.25f,
                            ExcitationDurationSeconds = 0.005f,
                            Velocity = 0.9f,
                            Feedback = 0.992f,
                        }
                ),
                true
            ).SetName("RoundTripSourceKarplusString");

            yield return new TestCaseData(
                "source.kick-drum",
                (Func<DspSource>)(
                    () =>
                        new DspKickDrum
                        {
                            FrequencyHz = 52f,
                            StartFrequencyHz = 180f,
                            PitchDecaySeconds = 0.04f,
                            DecaySeconds = 0.28f,
                            Tone = 0.4f,
                            Click = 0.6f,
                            Accent = 0.95f,
                        }
                ),
                true
            ).SetName("RoundTripSourceKickDrum");

            yield return new TestCaseData("source.noise", (Func<DspSource>)(() => new DspNoise { Color = DspNoiseColor.Pink, Gain = 0.6f }), false).SetName("RoundTripSourceNoise");

            yield return new TestCaseData(
                "source.particle",
                (Func<DspSource>)(
                    () =>
                        new DspParticle
                        {
                            DensityHz = 150f,
                            BaseFrequencyHz = 600f,
                            SpreadSemitones = 10f,
                            RandomRateHz = 3f,
                            Resonance = 0.8f,
                            Gain = 0.7f,
                        }
                ),
                false
            ).SetName("RoundTripSourceParticle");

            yield return new TestCaseData(
                "source.particle",
                (Func<DspSource>)(
                    () =>
                    {
                        DspParticle particle = new() { DensityHz = 150f, BaseFrequencyHz = 600f };
                        particle.TrySetScale(new(0f, 1.955f, 3.8631f, 7.01955f));
                        return particle;
                    }
                ),
                false
            ).SetName("RoundTripSourceParticleOnAScale");

            yield return new TestCaseData(
                "source.oscillator",
                (Func<DspSource>)(
                    () =>
                        new DspPolyBlepOscillator
                        {
                            Waveform = DspWaveform.Pulse,
                            FrequencyHz = 261.625f,
                            PulseWidth = 0.31f,
                            Gain = 0.75f,
                        }
                ),
                false
            ).SetName("RoundTripSourceOscillator");

            yield return new TestCaseData(
                "source.oscillator",
                (Func<DspSource>)(() => new DspPolyBlepOscillator { Waveform = DspWaveform.Sine, FrequencyHz = 392f }),
                false
            ).SetName("RoundTripSourceOscillatorSine");

            yield return new TestCaseData(
                "source.tone-bank",
                (Func<DspSource>)(
                    () =>
                    {
                        DspToneBank bank = new()
                        {
                            Waveform = DspWaveform.Pulse,
                            BaseFrequencyHz = 146.83f,
                            PulseWidth = 0.3f,
                            Gain = 0.6f,
                            DetuneCents = 7f,
                            DriftDepth = 0.8f,
                            DriftSeconds = 3f,
                            StereoWidth = 0.75f,
                        };
                        bank.TrySetTones(new DspTone[] { new DspTone(1f, 0.9f), new DspTone(1.498f, 0.4f) }, 2);
                        return bank;
                    }
                ),
                false
            ).SetName("RoundTripSourceToneBank");

            yield return new TestCaseData(
                "source.resonator-bank",
                (Func<DspSource>)(
                    () =>
                    {
                        DspResonatorBank bank = new()
                        {
                            ModeCount = 4,
                            BaseFrequencyHz = 310f,
                            DecaySeconds = 0.35f,
                            BrightnessTilt = -0.25f,
                            DampingSpread = 0.4f,
                            Excitation = DspResonatorExcitation.Click,
                            ExcitationDurationSeconds = 0.003f,
                            Velocity = 0.8f,
                        };
                        bank.TrySetCustomRatios(new float[] { 1f, 1.53f, 2.31f, 3.17f });
                        return bank;
                    }
                ),
                true
            ).SetName("RoundTripSourceResonatorBankCustomRatios");

            yield return new TestCaseData(
                "source.snare-drum",
                (Func<DspSource>)(
                    () =>
                        new DspSnareDrum
                        {
                            FrequencyHz = 195f,
                            DecaySeconds = 0.22f,
                            Snappy = 0.7f,
                            Tone = 0.55f,
                            Accent = 0.9f,
                        }
                ),
                true
            ).SetName("RoundTripSourceSnareDrum");

            yield return new TestCaseData(
                "source.thud",
                (Func<DspSource>)(
                    () =>
                        new DspThud
                        {
                            FrequencyHz = 65f,
                            StartFrequencyHz = 160f,
                            PitchDecaySeconds = 0.03f,
                            DecaySeconds = 0.18f,
                            ClickAmount = 0.4f,
                            ClickDurationSeconds = 0.004f,
                            Velocity = 0.85f,
                        }
                ),
                true
            ).SetName("RoundTripSourceThud");

            yield return new TestCaseData(
                "source.chance",
                (Func<DspSource>)(
                    () =>
                        new DspChance
                        {
                            Mode = DspChanceMode.Pity,
                            Probability = 0.35f,
                            PityStep = 0.15f,
                            PityMaxMisses = 4,
                            HoldResult = true,
                        }
                ),
                true
            ).SetName("RoundTripSourceChance");

            yield return new TestCaseData(
                "source.control-envelope",
                (Func<DspSource>)(
                    () =>
                        new DspControlEnvelope
                        {
                            AttackSeconds = 0.004f,
                            HoldSeconds = 0.002f,
                            DecaySeconds = 0.006f,
                            SustainLevel = 0.35f,
                            ReleaseSeconds = 0.02f,
                            Curve = DspEnvelopeCurve.Linear,
                        }
                ),
                true
            ).SetName("RoundTripSourceControlEnvelope");

            yield return new TestCaseData(
                "source.clock",
                (Func<DspSource>)(
                    () =>
                        new DspClock
                        {
                            Bpm = 132f,
                            Division = 8,
                            PulseWidth = 0.25f,
                        }
                ),
                false
            ).SetName("RoundTripSourceClock");

            yield return new TestCaseData(
                "source.drift",
                (Func<DspSource>)(
                    () =>
                        new DspDrift
                        {
                            Center = 0.2f,
                            Speed = 1.4f,
                            MemorySeconds = 0.5f,
                            Octaves = 3,
                            Lacunarity = 2,
                            Persistence = 0.45f,
                            FractalAmount = 0.6f,
                            LoopPeriodSeconds = 2f,
                        }
                ),
                false
            ).SetName("RoundTripSourceDrift");

            yield return new TestCaseData(
                "source.lfo",
                (Func<DspSource>)(
                    () =>
                        new DspLfo
                        {
                            Waveform = DspLfoWaveform.Triangle,
                            FrequencyHz = 5.5f,
                            TempoSync = false,
                            TempoBpm = 120f,
                            BeatsPerCycle = 2f,
                            PhaseOffset = 0.25f,
                            Depth = 0.8f,
                            Offset = 0.1f,
                        }
                ),
                false
            ).SetName("RoundTripSourceLfo");

            yield return new TestCaseData(
                "source.pick",
                (Func<DspSource>)(
                    () =>
                    {
                        DspPick pick = new() { Temperature = 0.75f };
                        pick.TrySetChoices(new float[] { 0.2f, 0.5f, 0.3f }, 3, new float[] { 100f, 200f, 350f });
                        return pick;
                    }
                ),
                true
            ).SetName("RoundTripSourcePick");

            yield return new TestCaseData(
                "source.quantizer",
                (Func<DspSource>)(
                    () =>
                    {
                        DspQuantizer q = new() { InputSemitones = 5.4f, BaseSemitones = 2f };
                        q.TrySetScale(DspScale.MinorPentatonic);
                        return q;
                    }
                ),
                false
            ).SetName("RoundTripSourceQuantizer");

            yield return new TestCaseData(
                "source.sample-hold",
                (Func<DspSource>)(
                    () =>
                        new DspSampleHold
                        {
                            InputValue = 0.4f,
                            RateHz = 12f,
                            MinimumValue = -0.5f,
                            MaximumValue = 0.75f,
                            UseRandomInput = true,
                            SlewSeconds = 0.005f,
                        }
                ),
                false
            ).SetName("RoundTripSourceSampleHold");

            yield return new TestCaseData(
                "source.step-sequencer",
                (Func<DspSource>)(
                    () =>
                    {
                        DspStepSequencer seq = new()
                        {
                            MinimumValue = 100f,
                            MaximumValue = 800f,
                            OutputMode = DspStepSequencerOutputMode.Value,
                            GatePulseFrames = 8,
                        };
                        seq.TrySetSteps(new float[] { 0f, 0.25f, 0.75f, 1f }, 4);
                        return seq;
                    }
                ),
                true
            ).SetName("RoundTripSourceStepSequencer");
        }

        private static IEnumerable<TestCaseData> AllEffectCases()
        {
            yield return new TestCaseData("effect.bit-crusher", (Func<DspEffect>)(() => new DspBitCrusher { Bits = 6, RateReduction = 3 })).SetName("RoundTripEffectBitCrusher");
            yield return new TestCaseData(
                "effect.chorus",
                (Func<DspEffect>)(
                    () =>
                        new DspChorus
                        {
                            RateHertz = 1.8f,
                            DepthSeconds = 0.004f,
                            Mix = 0.45f,
                        }
                )
            ).SetName("RoundTripEffectChorus");
            yield return new TestCaseData(
                "effect.compressor",
                (Func<DspEffect>)(
                    () =>
                        new DspCompressor
                        {
                            ThresholdDecibels = -14f,
                            Ratio = 4.5f,
                            AttackSeconds = 0.008f,
                            ReleaseSeconds = 0.08f,
                            MakeupDecibels = 2f,
                        }
                )
            ).SetName("RoundTripEffectCompressor");
            yield return new TestCaseData(
                "effect.delay",
                (Func<DspEffect>)(
                    () =>
                        new DspDelay
                        {
                            DelaySeconds = 0.015f,
                            Feedback = 0.35f,
                            EchoLevel = 0.5f,
                        }
                )
            ).SetName("RoundTripEffectDelay");
            yield return new TestCaseData("effect.distortion", (Func<DspEffect>)(() => new DspDistortion { Drive = 4.5f, ToneHz = 3_200f })).SetName("RoundTripEffectDistortion");
            yield return new TestCaseData(
                "effect.filter",
                (Func<DspEffect>)(
                    () =>
                        new DspFilter
                        {
                            Mode = DspFilterMode.Bell,
                            FrequencyHz = 950f,
                            Quality = 1.4f,
                            PeakDecibels = 4.5f,
                        }
                )
            ).SetName("RoundTripEffectFilter");
            yield return new TestCaseData(
                "effect.limiter",
                (Func<DspEffect>)(
                    () =>
                        new DspLimiter
                        {
                            CeilingDecibels = -2.5f,
                            LookaheadSeconds = 0.003f,
                            ReleaseSeconds = 0.04f,
                        }
                )
            ).SetName("RoundTripEffectLimiter");
            yield return new TestCaseData(
                "effect.limiter",
                (Func<DspEffect>)(
                    () =>
                        new DspLimiter
                        {
                            TruePeak = true,
                            CeilingDecibels = -6f,
                            LookaheadSeconds = 0.003f,
                        }
                )
            ).SetName("RoundTripEffectTruePeakLimiter");
            yield return new TestCaseData(
                "effect.noise-gate",
                (Func<DspEffect>)(
                    () =>
                        new DspNoiseGate
                        {
                            ThresholdDecibels = -32f,
                            AttackSeconds = 0.002f,
                            ReleaseSeconds = 0.06f,
                        }
                )
            ).SetName("RoundTripEffectNoiseGate");
            yield return new TestCaseData("effect.phaser", (Func<DspEffect>)(() => new DspPhaser { RateHertz = 2.1f, Depth = 0.65f })).SetName("RoundTripEffectPhaser");
            yield return new TestCaseData("effect.pitch-shifter", (Func<DspEffect>)(() => new DspPitchShifter { Semitones = 5f, WindowSeconds = 0.03f })).SetName(
                "RoundTripEffectPitchShifter"
            );
            yield return new TestCaseData(
                "effect.resonator",
                (Func<DspEffect>)(
                    () =>
                    {
                        DspResonatorFilter resonator = new()
                        {
                            ModeCount = 4,
                            BaseFrequencyHz = 310f,
                            DecaySeconds = 0.35f,
                            BrightnessTilt = -0.25f,
                            DampingSpread = 0.4f,
                            Mix = 0.8f,
                        };
                        resonator.TrySetCustomRatios(new float[] { 1f, 1.53f, 2.31f, 3.17f });
                        return resonator;
                    }
                )
            ).SetName("RoundTripEffectResonatorCustomRatios");
            yield return new TestCaseData(
                "effect.reverb",
                (Func<DspEffect>)(
                    () =>
                        new DspReverb
                        {
                            DecaySeconds = 0.75f,
                            HighDecayRatio = 0.35f,
                            CrossoverHz = 2_200f,
                            WetLevel = 0.4f,
                        }
                )
            ).SetName("RoundTripEffectReverb");
            yield return new TestCaseData("effect.stereo-width", (Func<DspEffect>)(() => new DspStereoWidth { Width = 1.45f })).SetName("RoundTripEffectStereoWidth");
            yield return new TestCaseData("effect.tremolo", (Func<DspEffect>)(() => new DspTremolo { RateHertz = 6.5f, Depth = 0.55f })).SetName("RoundTripEffectTremolo");
        }

        private static IEnumerable<TestCaseData> RefusedJsonCases()
        {
            (string Name, string Tones, string Reason)[] refusedTones =
            {
                ("NotAnArray", "1", "\"tones\" must be an array"),
                ("NoAmplitude", "[{\"ratio\": 1}]", "\"tones[0]\""),
                ("UnknownKey", "[{\"ratio\": 1, \"amplitude\": 1, \"phase\": 0}]", "\"tones[0]\""),
                ("TextRatio", "[{\"ratio\": 1, \"amplitude\": 1}, {\"ratio\": \"high\", \"amplitude\": 1}]", "\"tones[1]\""),
                ("NoTones", "[]", "1 to 64 tones"),
                ("ZeroRatio", "[{\"ratio\": 0, \"amplitude\": 1}]", "\"ratio\" above 0"),
            };
            foreach ((string name, string tones, string reason) in refusedTones)
            {
                yield return new TestCaseData(
                    "{\"format\": \"dxaudio-graph\", \"version\": 1, \"outputNode\": \"pad\", \"nodes\": [{\"name\": \"pad\", \"type\": \"source.tone-bank\", \"properties\": {\"tones\": "
                        + tones
                        + "}}], \"edges\": []}",
                    "pad",
                    reason
                ).SetName("RefusesTones" + name);
            }

            const string chainKeys = "for \"chain\", which takes \"name\", \"type\", \"effects\".";
            const string audioEdgeKeys = "for \"audio edge\", which takes \"from\", \"to\", \"kind\".";
            (string Name, string Items, string Node, string Reason)[] misplacedKeys =
            {
                (
                    "EffectsOfAChainInItsProperties",
                    "{\"name\": \"n\", \"type\": \"chain\", \"properties\": {\"effects\": [{\"type\": \"effect.reverb\"}]}}",
                    "n",
                    $"\"properties\" {chainKeys}"
                ),
                ("AMisspelledListOfEffects", "{\"name\": \"n\", \"type\": \"chain\", \"effect\": [{\"type\": \"effect.reverb\"}]}", "n", $"\"effect\" {chainKeys}"),
                ("SettingsOfAJunction", "{\"name\": \"n\", \"type\": \"junction\", \"properties\": {\"gain\": 2}}", "n", "\"properties\" for \"junction\""),
                (
                    "ASettingBesideTheType",
                    "{\"name\": \"n\", \"type\": \"source.noise\", \"gain\": 0.5}",
                    "n",
                    "\"gain\" for \"source\", which takes \"name\", \"type\", \"properties\"."
                ),
                ("SettingsThatAreNotAnObject", "{\"name\": \"n\", \"type\": \"source.noise\", \"properties\": 3}", "n", "Property \"properties\" must be an object, not 3."),
                (
                    "AWrongSettingOfTheSecondEffect",
                    "{\"name\": \"n\", \"type\": \"chain\", \"effects\": [{\"type\": \"effect.reverb\"}, {\"type\": \"effect.reverb\", \"properties\": {\"wetLevel\": \"1\"}}]}",
                    "n",
                    "effects[1]: Property \"wetLevel\" must be a finite number."
                ),
                ("ANullEffect", "{\"name\": \"n\", \"type\": \"chain\", \"effects\": [null]}", "n", "effects[0] must be an object."),
            };
            foreach ((string name, string item, string node, string reason) in misplacedKeys)
            {
                yield return new TestCaseData(
                    $"{{\"format\": \"dxaudio-graph\", \"version\": 1, \"outputNode\": \"n\", \"nodes\": [{item}], \"edges\": []}}",
                    node,
                    reason
                ).SetName("Refuses" + name);
            }

            (string Name, string Edge, string Node, string Reason)[] refusedEdges =
            {
                ("AControlEdgeWithNoKind", "\"from\": \"a\", \"to\": \"b\", \"parameterKey\": \"gain\"", "b", $"edges[0]: Unknown property \"parameterKey\" {audioEdgeKeys}"),
                ("AnEdgeOfAnUnknownKind", "\"from\": \"a\", \"to\": \"b\", \"kind\": \"midi\"", "b", "edges[0]: Property \"kind\" must be \"audio\" or \"control\", not \"midi\"."),
                ("AnEdgeWithNoStart", "\"to\": \"b\"", "b", "edges[0]: Missing required property \"from\", which must be a non-empty string."),
                ("AnEdgeWithNoEnd", "\"from\": \"a\"", "<root>", "edges[0]: Missing required property \"to\", which must be a non-empty string."),
                ("AnEdgeFromAnUnknownNode", "\"from\": \"ghost\", \"to\": \"b\"", "ghost", "edges[0]: The edge names an unknown node \"ghost\"."),
            };
            foreach ((string name, string edge, string node, string reason) in refusedEdges)
            {
                yield return new TestCaseData(
                    "{\"format\": \"dxaudio-graph\", \"version\": 1, \"inputNode\": \"a\", \"outputNode\": \"b\", \"nodes\": [{\"name\": \"a\", \"type\": \"junction\"}, {\"name\": \"b\", \"type\": \"junction\"}], \"edges\": [{"
                        + edge
                        + "}]}",
                    node,
                    reason
                ).SetName("Refuses" + name);
            }

            yield return new TestCaseData("", "<root>", "empty").SetName("RefusesEmptyDocument");
            yield return new TestCaseData("{ not valid json", "<root>", "syntax").SetName("RefusesMalformedJson");
            yield return new TestCaseData("[]", "<root>", "object").SetName("RefusesNonObjectRoot");
            yield return new TestCaseData("{\"version\": 1, \"nodes\": [], \"edges\": []}", "<root>", "format").SetName("RefusesMissingFormat");
            yield return new TestCaseData("{\"format\": \"other-graph\", \"version\": 1, \"nodes\": [], \"edges\": []}", "<root>", "other-graph").SetName("RefusesWrongFormat");
            yield return new TestCaseData("{\"format\": \"dxaudio-graph\", \"version\": 2, \"nodes\": [], \"edges\": []}", "<root>", "version").SetName(
                "RefusesUnsupportedVersion"
            );
            yield return new TestCaseData(
                "{\"format\": \"dxaudio-graph\", \"version\": 1, \"outputNode\": \"bad\", \"nodes\": [{\"name\": \"bad\", \"type\": \"source.does-not-exist\"}], \"edges\": []}",
                "bad",
                "Unknown node type"
            ).SetName("RefusesUnknownNodeType");
            yield return new TestCaseData(
                "{\"format\": \"dxaudio-graph\", \"version\": 1, \"outputNode\": \"bad\", \"nodes\": [{\"name\": \"bad\", \"type\": \"effect.filter\"}], \"edges\": []}",
                "bad",
                "chain"
            ).SetName("RefusesEffectAsTopLevelNode");
            yield return new TestCaseData(
                "{\"format\": \"dxaudio-graph\", \"version\": 1, \"inputNode\": \"fx\", \"outputNode\": \"fx\", \"nodes\": [{\"name\": \"fx\", \"type\": \"chain\", \"effects\": [{\"type\": \"effect.imaginary\"}]}], \"edges\": []}",
                "fx",
                "unknown effect type"
            ).SetName("RefusesUnknownEffectTypeInChain");
            yield return new TestCaseData(
                "{\"format\": \"dxaudio-graph\", \"version\": 1, \"outputNode\": \"osc\", \"nodes\": [{\"name\": \"osc\", \"type\": \"source.oscillator\", \"properties\": {\"notARealKnob\": 42}}], \"edges\": []}",
                "osc",
                "notARealKnob"
            ).SetName("RefusesUnknownNodeProperty");
            yield return new TestCaseData(
                "{\"format\": \"dxaudio-graph\", \"version\": 1, \"outputNode\": \"osc\", \"nodes\": [{\"name\": \"osc\", \"type\": \"source.oscillator\", \"properties\": {\"waveform\": \"Unknown\"}}], \"edges\": []}",
                "osc",
                "Unknown"
            ).SetName("RefusesUnknownEnumValue");
            yield return new TestCaseData(
                "{\"format\": \"dxaudio-graph\", \"version\": 1, \"outputNode\": \"osc\", \"nodes\": [{\"name\": \"osc\", \"type\": \"source.oscillator\", \"properties\": {\"frequencyHz\": \"loud\"}}], \"edges\": []}",
                "osc",
                "finite number"
            ).SetName("RefusesWrongPropertyType");
            yield return new TestCaseData(
                "{\"format\": \"dxaudio-graph\", \"version\": 1, \"outputNode\": \"sub\", \"nodes\": [{\"name\": \"sub\", \"type\": \"module\", \"module\": \"missing-guid-123\"}], \"edges\": []}",
                "sub",
                "missing-guid-123"
            ).SetName("RefusesUnresolvedModuleReference");
            yield return new TestCaseData(
                "{\"format\": \"dxaudio-graph\", \"version\": 1, \"outputNode\": \"a\", \"nodes\": [{\"name\": \"a\", \"type\": \"junction\"}, {\"name\": \"a\", \"type\": \"junction\"}], \"edges\": []}",
                "a",
                "Duplicate"
            ).SetName("RefusesDuplicateNodeName");
            yield return new TestCaseData(
                "{\"format\": \"dxaudio-graph\", \"version\": 1, \"inputNode\": \"a\", \"outputNode\": \"a\", \"nodes\": [{\"name\": \"a\", \"type\": \"junction\"}], \"edges\": [{\"from\": \"a\", \"to\": \"ghost\"}]}",
                "ghost",
                "unknown"
            ).SetName("RefusesEdgeToUnknownNode");
            yield return new TestCaseData(
                "{\"format\": \"dxaudio-graph\", \"version\": 1, \"inputNode\": \"a\", \"outputNode\": \"b\", \"nodes\": [{\"name\": \"a\", \"type\": \"junction\"}, {\"name\": \"b\", \"type\": \"junction\"}], \"edges\": [{\"from\": \"a\", \"to\": \"b\", \"kind\": \"control\"}]}",
                "b",
                "parameterKey"
            ).SetName("RefusesControlEdgeWithoutParameterKey");
            yield return new TestCaseData(
                "{\"format\": \"dxaudio-graph\", \"version\": 1, \"outputNode\": \"osc\", \"nodes\": [{\"name\": \"osc\", \"type\": \"source.oscillator\", \"properties\": {\"waveform\": \"1\"}}], \"edges\": []}",
                "osc",
                "named"
            ).SetName("RefusesNumericEnumString");
            yield return new TestCaseData(
                "{\"format\": \"dxaudio-graph\", \"version\": 1, \"outputNode\": \"pick\", \"nodes\": [{\"name\": \"pick\", \"type\": \"source.pick\", \"properties\": {\"weights\": [1, 2, 3], \"values\": [10, 20]}}], \"edges\": []}",
                "pick",
                "must match"
            ).SetName("RefusesPickWeightsValuesLengthMismatch");
            yield return new TestCaseData(
                "{\"format\": \"dxaudio-graph\", \"version\": 1, \"outputNode\": \"pick\", \"nodes\": [{\"name\": \"pick\", \"type\": \"source.pick\", \"properties\": {\"weights\": []}}], \"edges\": []}",
                "pick",
                "weights"
            ).SetName("RefusesPickEmptyWeights");
            yield return new TestCaseData(
                "{\"format\": \"dxaudio-graph\", \"version\": 1, \"inputNode\": \"in\", \"outputNode\": \"b\", \"nodes\": [{\"name\": \"in\", \"type\": \"junction\"}, {\"name\": \"a\", \"type\": \"junction\"}, {\"name\": \"b\", \"type\": \"junction\"}], \"edges\": [{\"from\": \"in\", \"to\": \"a\"}, {\"from\": \"a\", \"to\": \"b\"}, {\"from\": \"b\", \"to\": \"a\"}]}",
                "b",
                "cycle"
            ).SetName("RefusesAudioFeedbackCycle");
        }

        private static float[] RenderModule(DspModuleDefinition definition, string triggerNodePath)
        {
            Assert.That(DspModuleFlattener.TryFlatten(definition, out DspGraph graph, out DspModuleFlattenResult flatten), Is.True);
            Assert.That(graph.TryPrepare(SampleRate, 256, Channels, flatten.InputNode, flatten.OutputNode), Is.True);

            DspRenderer renderer = new();
            Assert.That(renderer.TryPrepare(graph, SampleRate, 256, Channels, TestSeed, RenderFrames), Is.True);
            if (!string.IsNullOrEmpty(triggerNodePath))
            {
                Assert.That(renderer.TryScheduleParameter(0L, new(triggerNodePath, "trigger"), 1f), Is.True);
            }

            float[] output = new float[RenderFrames * Channels];
            Assert.That(renderer.Render(RenderFrames, output, 0), Is.EqualTo(RenderFrames));
            return output;
        }

        [Test]
        public void RegistryCoversEveryConcreteDspSourceAndEffect()
        {
            Assembly assembly = typeof(DspSource).Assembly;
            Type[] types = assembly.GetTypes();
            HashSet<string> seenIds = new(StringComparer.Ordinal);

            IReadOnlyList<DspNodeDescriptor> all = DspNodeRegistry.All;
            for (int index = 0; index < all.Count; ++index)
            {
                DspNodeDescriptor descriptor = all[index];
                Assert.That(string.IsNullOrWhiteSpace(descriptor.TypeId), Is.False);
                Assert.That(seenIds.Add(descriptor.TypeId), Is.True, $"Duplicate TypeId \"{descriptor.TypeId}\".");
                Assert.That(DspNodeRegistry.TryGetByTypeId(descriptor.TypeId, out DspNodeDescriptor lookedUp), Is.True);
                Assert.That(lookedUp, Is.SameAs(descriptor));
            }

            foreach (Type type in types)
            {
                if (type.IsAbstract || !type.IsPublic || !string.Equals(type.Namespace, "WallstopStudios.DxAudio", StringComparison.Ordinal))
                {
                    continue;
                }

                if (typeof(DspSource).IsAssignableFrom(type))
                {
                    Assert.That(DspNodeRegistry.TryGetByRuntimeType(type, out DspNodeDescriptor descriptor), Is.True, $"Unregistered DspSource: {type.Name}");
                    Assert.That(descriptor.IsSource, Is.True);
                }
                else if (typeof(DspEffect).IsAssignableFrom(type))
                {
                    Assert.That(DspNodeRegistry.TryGetByRuntimeType(type, out DspNodeDescriptor descriptor), Is.True, $"Unregistered DspEffect: {type.Name}");
                    Assert.That(descriptor.IsEffect, Is.True);
                }
            }
        }

        [Test]
        public void GeneratedSpecificationsIncludeHeaderAndEveryRegisteredNode()
        {
            string specJson = DspNodeRegistry.GenerateSpecificationJson();
            Assert.That(specJson, Does.Contain("\"format\": \"dxaudio-graph\""));
            Assert.That(specJson, Does.Contain("\"version\": 1"));

            string specMarkdown = DspNodeRegistry.GenerateSpecificationMarkdown();
            Assert.That(specMarkdown, Does.Contain("dxaudio-graph"));

            IReadOnlyList<DspNodeDescriptor> all = DspNodeRegistry.All;
            for (int index = 0; index < all.Count; ++index)
            {
                string typeId = all[index].TypeId;
                Assert.That(specJson, Does.Contain($"\"{typeId}\""));
                Assert.That(specMarkdown, Does.Contain($"`{typeId}`"));
            }
        }

        [Test]
        public void TheSpecificationNamesEveryChoiceButTheUnsetOne()
        {
            Assert.That(DspJsonValue.TryParse(DspNodeRegistry.GenerateSpecificationJson(), out DspJsonValue root, out _), Is.True);
            Assert.That(root.TryGetProperty("nodes", out DspJsonValue nodes), Is.True);
            List<string> described = new();
            foreach (DspJsonValue node in nodes.ArrayItems)
            {
                Assert.That(node.TryGetProperty("type", out DspJsonValue type), Is.True);
                Assert.That(node.TryGetProperty("choices", out DspJsonValue choices), Is.True);
                foreach (DspJsonValue choice in choices.ArrayItems)
                {
                    Assert.That(choice.TryGetProperty("key", out DspJsonValue key), Is.True);
                    Assert.That(choice.TryGetProperty("values", out DspJsonValue values), Is.True);
                    List<string> names = new();
                    foreach (DspJsonValue value in values.ArrayItems)
                    {
                        names.Add(value.StringValue);
                    }

                    described.Add($"{type.StringValue} {key.StringValue}: {string.Join(" ", names)}");
                }
            }

            Assert.That(described, Does.Contain("source.oscillator waveform: Saw Square Triangle Pulse Sine"));
            Assert.That(described, Does.Contain("source.tone-bank waveform: Saw Square Triangle Pulse Sine"));
            Assert.That(string.Join(" ", described), Does.Not.Contain("Unknown"));

            // Every exported name must be a described choice, so a new enum property cannot miss the specification.
            int exportedNames = 0;
            foreach (DspNodeDescriptor descriptor in DspNodeRegistry.All)
            {
                object prototype = descriptor.CreateNode();
                if (prototype == null)
                {
                    continue;
                }

                DspJsonValue properties = DspJsonValue.Object();
                descriptor.ExportProperties(prototype, properties);
                foreach (KeyValuePair<string, DspJsonValue> property in properties.ObjectEntries)
                {
                    exportedNames += property.Value.IsString ? 1 : 0;
                }
            }

            Assert.That(described.Count, Is.EqualTo(exportedNames));
            Assert.That(exportedNames, Is.GreaterThan(0));
        }

        [TestCaseSource(nameof(AllSourceCases))]
        public void RoundTripPreservesEveryRegisteredSourceTypeBitIdentically(string expectedTypeId, Func<DspSource> sourceFactory, bool trigger)
        {
            DspModuleDefinition original = new(
                "SourceTest",
                new DspModuleNodeDefinition[] { DspModuleNodeDefinition.ForSource("gen", sourceFactory) },
                Array.Empty<DspModuleEdgeDefinition>(),
                string.Empty,
                "gen"
            );

            Assert.That(DspGraphJson.TryExport(original, out string json, out IReadOnlyList<DspGraphJsonError> exportErrors), Is.True);
            Assert.That(exportErrors, Is.Empty);
            Assert.That(json, Does.Contain($"\"type\": \"{expectedTypeId}\""));

            Assert.That(DspGraphJson.TryImport(json, out DspModuleDefinition imported, out IReadOnlyList<DspGraphJsonError> importErrors), Is.True);
            Assert.That(importErrors, Is.Empty);

            float[] expectedSamples = RenderModule(original, trigger ? "gen" : null);
            float[] actualSamples = RenderModule(imported, trigger ? "gen" : null);
            Assert.That(actualSamples, Is.EqualTo(expectedSamples));
        }

        [TestCaseSource(nameof(AllEffectCases))]
        public void RoundTripPreservesEveryRegisteredEffectTypeBitIdentically(string expectedTypeId, Func<DspEffect> effectFactory)
        {
            DspModuleDefinition original = new(
                "EffectTest",
                new DspModuleNodeDefinition[]
                {
                    DspModuleNodeDefinition.ForSource("osc", () =>
                        new DspPolyBlepOscillator
                        {
                            Waveform = DspWaveform.Saw,
                            FrequencyHz = 220f,
                            Gain = 0.7f,
                        }
                    ),
                    DspModuleNodeDefinition.ForChain("fx", () =>
                    {
                        DspChain chain = new();
                        chain.Add(effectFactory());
                        return chain;
                    }),
                },
                new DspModuleEdgeDefinition[] { DspModuleEdgeDefinition.ForAudio("osc", "fx") },
                string.Empty,
                "fx"
            );

            Assert.That(DspGraphJson.TryExport(original, out string json, out IReadOnlyList<DspGraphJsonError> exportErrors), Is.True);
            Assert.That(exportErrors, Is.Empty);
            Assert.That(json, Does.Contain($"\"type\": \"{expectedTypeId}\""));

            Assert.That(DspGraphJson.TryImport(json, out DspModuleDefinition imported, out IReadOnlyList<DspGraphJsonError> importErrors), Is.True);
            Assert.That(importErrors, Is.Empty);

            float[] expectedSamples = RenderModule(original, null);
            float[] actualSamples = RenderModule(imported, null);
            Assert.That(actualSamples, Is.EqualTo(expectedSamples));
        }

        [Test]
        public void RoundTripPreservesModulesModulationKnobsLoopLengthAndInitialParameters()
        {
            const string moduleGuid = "a1b2c3d4e5f60718293a4b5c6d7e8f90";

            DspModuleDefinition voiceModule = new(
                "VoiceModule",
                new DspModuleNodeDefinition[]
                {
                    DspModuleNodeDefinition.ForSource("osc", () =>
                        new DspPolyBlepOscillator
                        {
                            Waveform = DspWaveform.Saw,
                            FrequencyHz = 110f,
                            Gain = 0.5f,
                        }
                    ),
                    DspModuleNodeDefinition.ForChain("tone", () =>
                    {
                        DspChain chain = new();
                        chain.Add(
                            new DspFilter
                            {
                                Mode = DspFilterMode.LowPass,
                                FrequencyHz = 1_200f,
                                Quality = 0.9f,
                            }
                        );
                        return chain;
                    }),
                },
                new DspModuleEdgeDefinition[] { DspModuleEdgeDefinition.ForAudio("osc", "tone") },
                string.Empty,
                "tone",
                new DspExposedKnob[] { new DspExposedKnob("pitch", new("osc", "frequencyHz"), 110f, 40f, 880f) },
                identity: moduleGuid
            );

            DspModuleDefinition parent = new(
                "LayeredSynth",
                new DspModuleNodeDefinition[]
                {
                    DspModuleNodeDefinition.ForModule("low", voiceModule, new DspKnobValue[] { new DspKnobValue("pitch", 82.4f) }),
                    DspModuleNodeDefinition.ForModule("high", voiceModule, new DspKnobValue[] { new DspKnobValue("pitch", 220f) }),
                    DspModuleNodeDefinition.ForSource("lfo", () =>
                        new DspLfo
                        {
                            Waveform = DspLfoWaveform.Sine,
                            FrequencyHz = 4f,
                            Depth = 1f,
                        }
                    ),
                    DspModuleNodeDefinition.ForChain("bus", () =>
                    {
                        DspChain chain = new();
                        chain.Add(
                            new DspFilter
                            {
                                Mode = DspFilterMode.LowPass,
                                FrequencyHz = 1_400f,
                                Quality = 0.8f,
                            }
                        );
                        return chain;
                    }),
                },
                new DspModuleEdgeDefinition[]
                {
                    DspModuleEdgeDefinition.ForAudio("low", "bus"),
                    DspModuleEdgeDefinition.ForAudio("high", "bus"),
                    DspModuleEdgeDefinition.ForModulation("lfo", new("bus", "frequencyHz", 0), 300f, 1_200f),
                },
                string.Empty,
                "bus",
                new DspExposedKnob[] { new DspExposedKnob("cutoff", new("bus", "0.frequencyHz"), 1_400f, 100f, 10_000f) },
                loopLength: DspLoopLength.FromBars(2, 120f)
            );
            parent.InitialParameters = new (string, string, float)[] { ("bus", "0.quality", 1.15f) };

            Assert.That(
                DspGraphJson.TryExport(parent, out string json, out IReadOnlyList<DspGraphJsonError> exportErrors, mod =>
                    ReferenceEquals(mod, voiceModule) ? (moduleGuid, "VoiceModule") : (mod.Name, mod.Name)
                ),
                Is.True
            );
            Assert.That(exportErrors, Is.Empty);
            Assert.That(json, Does.Contain($"\"module\": \"{moduleGuid}\""));
            Assert.That(json, Does.Contain("\"moduleName\": \"VoiceModule\""));

            Assert.That(
                DspGraphJson.TryImport(json, out DspModuleDefinition imported, out IReadOnlyList<DspGraphJsonError> importErrors, id =>
                    string.Equals(id, moduleGuid, StringComparison.Ordinal) ? voiceModule : null
                ),
                Is.True
            );
            Assert.That(importErrors, Is.Empty);
            Assert.That(imported.LoopLength, Is.EqualTo(parent.LoopLength));
            Assert.That(imported.ExposedKnobs.Count, Is.EqualTo(1));
            Assert.That(imported.ExposedKnobs[0], Is.EqualTo(parent.ExposedKnobs[0]));
            DspModuleEdgeDefinition modulation = imported.Edges[2];
            Assert.That((modulation.ParameterKey, modulation.TargetEffectIndex), Is.EqualTo(("frequencyHz", 0)));

            float[] expectedSamples = RenderModule(parent, null);
            float[] actualSamples = RenderModule(imported, null);
            Assert.That(actualSamples, Is.EqualTo(expectedSamples));

            float peak = 0f;
            foreach (float sample in actualSamples)
            {
                float abs = Math.Abs(sample);
                if (peak < abs)
                {
                    peak = abs;
                }
            }

            Assert.That(0.01f < peak, Is.True, "Rendered round-tripped graph should produce audible output.");
        }

        [TestCase(
            "\"nodes\": [{\"name\": \"a\", \"type\": \"source.noise\"}, null], \"edges\": [{\"from\": \"a\", \"to\": \"a\"}]",
            "Node \"<root>\": nodes[1] must be an object."
        )]
        [TestCase("\"nodes\": 3, \"edges\": [{\"from\": \"a\", \"to\": \"b\"}]", "Node \"<root>\": Property \"nodes\" must be an array of objects, not 3.")]
        [TestCase("\"nodes\": {\"name\": \"a\"}, \"edges\": []", "Node \"<root>\": Property \"nodes\" must be an array of objects.")]
        [TestCase("\"nodes\": [{\"name\": \"a\", \"type\": \"source.noise\"}]", "Node \"<root>\": Missing required property \"edges\", which must be an array of objects.")]
        [TestCase(
            "\"nodes\": [{\"type\": \"junction\", \"gain\": 1}], \"edges\": []",
            "Node \"nodes[0]\": Missing required property \"name\", which must be a non-empty string.\n"
                + "Node \"nodes[0]\": Unknown property \"gain\" for \"junction\", which takes \"name\", \"type\"."
        )]
        [TestCase("\"nodes\": [{\"name\": \"a\"}], \"edges\": []", "Node \"a\": Missing required property \"type\", which must be a non-empty string.")]
        [TestCase(
            "\"nodes\": [{\"name\": \"a\", \"type\": \"module\", \"knobValues\": [{\"knob\": \"k\", \"value\": 1}, {\"value\": \"1\"}]}], \"edges\": []",
            "Node \"a\": knobValues[1]: Missing required property \"knob\", which must be a non-empty string.\n"
                + "Node \"a\": knobValues[1]: Property \"value\" must be a finite number, not \"1\".\n"
                + "Node \"a\": Missing required property \"module\", which must be a non-empty string."
        )]
        [TestCase(
            "\"nodes\": [{\"name\": \"a\", \"type\": \"chain\", \"effects\": [{}, \"effect.reverb\", {\"type\": \"source.noise\"}, {\"type\": \"effect.ghost\"}]}], \"edges\": []",
            "Node \"a\": effects[1] must be an object.\n"
                + "Node \"a\": effects[0]: Missing required property \"type\", which must be a non-empty string.\n"
                + "Node \"a\": effects[2]: Type \"source.noise\" is not an effect.\n"
                + "Node \"a\": effects[3]: Unknown effect type \"effect.ghost\"."
        )]
        [TestCase(
            "\"nodes\": [{\"name\": \"a\", \"type\": \"source.noise\"}], \"edges\": [3, {\"from\": \"a\", \"to\": \"a\", \"kind\": \"midi\", \"offset\": 1}, {}]",
            "Node \"<root>\": edges[0] must be an object.\n"
                + "Node \"a\": edges[1]: Property \"kind\" must be \"audio\" or \"control\", not \"midi\".\n"
                + "Node \"<root>\": edges[2]: Missing required property \"to\", which must be a non-empty string.\n"
                + "Node \"<root>\": edges[2]: Missing required property \"from\", which must be a non-empty string."
        )]
        [TestCase(
            "\"nodes\": [{\"name\": \"a\", \"type\": \"source.noise\"}], \"edges\": [], \"exposedKnobs\": [{\"name\": \"k\", \"nodePath\": \"a\", \"parameterKey\": \"gain\", \"defaultValue\": 2, \"minimumValue\": \"0\", \"maximumValue\": 1}]",
            "Node \"exposedKnobs[0]\": Property \"minimumValue\" must be a finite number, not \"0\"."
        )]
        [TestCase(
            "\"nodes\": [{\"name\": \"a\", \"type\": \"source.noise\"}], \"edges\": [], \"loopLength\": {\"bars\": 1, \"bpm\": 60, \"loopSeconds\": 4}",
            "Node \"Graph\": The graph declares an invalid loop length (set either positive bars with valid BPM or positive loop seconds, not both)."
        )]
        public void AnImportNamesEachProblemOnce(string members, string expected)
        {
            string json = $"{{\"format\": \"dxaudio-graph\", \"version\": 1, \"outputNode\": \"a\", {members}}}";
            Assert.That(DspGraphJson.TryImport(json, out DspModuleDefinition definition, out IReadOnlyList<DspGraphJsonError> errors), Is.False);
            Assert.That(definition == null, Is.True);
            Assert.That(string.Join("\n", errors), Is.EqualTo(expected));
        }

        [Test]
        public void ADocumentCanLeaveOutWhatHasADefault()
        {
            const string json =
                "{\"format\": \"dxaudio-graph\", \"version\": 1, \"outputNode\": \"chain\", \"nodes\": [{\"name\": \"noise\", \"type\": \"source.noise\"}, {\"name\": \"lfo\", \"type\": \"source.lfo\"}, {\"name\": \"chain\", \"type\": \"chain\"}], "
                + "\"edges\": [{\"from\": \"noise\", \"to\": \"chain\"}, {\"from\": \"lfo\", \"to\": \"noise\", \"kind\": \"control\", \"parameterKey\": \"gain\"}]}";
            Assert.That(DspGraphJson.TryImport(json, out DspModuleDefinition definition, out IReadOnlyList<DspGraphJsonError> errors), Is.True, string.Join(" ", errors));
            Assert.That(definition.Name, Is.EqualTo("Graph"));
            Assert.That(definition.InputNode, Is.Empty);
            Assert.That(definition.LoopLength.IsLooped, Is.False);
            Assert.That(definition.ExposedKnobs, Is.Empty);
            Assert.That(definition.InitialParameters, Is.Empty);
            Assert.That(definition.Edges[0].Kind, Is.EqualTo(DspPortKind.Audio));
            Assert.That(definition.Edges[1].Kind, Is.EqualTo(DspPortKind.Control));
            Assert.That(definition.Edges[1].Attenuator, Is.EqualTo(1f));
            Assert.That(definition.Edges[1].Offset, Is.EqualTo(0f));
            Assert.That(definition.Edges[1].TargetEffectIndex, Is.EqualTo(-1));
        }

        [TestCase("\"format\": \"dxaudio-graph\", \"version\": 2", "Node \"<root>\": Property \"version\" must be 1, not 2.")]
        [TestCase("\"format\": \"dxaudio-sound\", \"version\": 1", "Node \"<root>\": Property \"format\" must be \"dxaudio-graph\", not \"dxaudio-sound\".")]
        public void AnotherFormatOrVersionIsTheOnlyProblem(string header, string expected)
        {
            Assert.That(DspGraphJson.TryImport($"{{{header}, \"tracks\": []}}", out _, out IReadOnlyList<DspGraphJsonError> errors), Is.False);
            Assert.That(string.Join("\n", errors), Is.EqualTo(expected));
        }

        [TestCaseSource(nameof(RefusedJsonCases))]
        public void RefusedJsonAlwaysNamesNodeAndReason(string json, string expectedNodeFragment, string expectedReasonFragment)
        {
            bool ok = DspGraphJson.TryImport(json, out DspModuleDefinition definition, out IReadOnlyList<DspGraphJsonError> errors);
            Assert.That(ok, Is.False);
            Assert.That(definition == null, Is.True);
            Assert.That(errors, Is.Not.Empty);

            bool matched = false;
            for (int index = 0; index < errors.Count; ++index)
            {
                DspGraphJsonError error = errors[index];
                Assert.That(string.IsNullOrWhiteSpace(error.NodeName), Is.False);
                Assert.That(string.IsNullOrWhiteSpace(error.Reason), Is.False);
                if (
                    0 <= error.NodeName.IndexOf(expectedNodeFragment, StringComparison.OrdinalIgnoreCase)
                    && 0 <= error.Reason.IndexOf(expectedReasonFragment, StringComparison.OrdinalIgnoreCase)
                )
                {
                    matched = true;
                    break;
                }
            }

            Assert.That(matched, Is.True, $"Expected error mentioning \"{expectedNodeFragment}\" and \"{expectedReasonFragment}\", got: {errors[0]}");
        }
    }
}
