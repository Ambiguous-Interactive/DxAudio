namespace WallstopStudios.DxAudio.Tests
{
    using System;
    using NUnit.Framework;
    using WallstopStudios.DxAudio.Tests.Editor;

    /// <summary>Checks the bow of a <see cref="DspResonatorBank"/>, and what a new pitch does to modes that ring.</summary>
    [TestFixture]
    public sealed class DspResonatorBowTests
    {
        private const int Rate = 48_000;

        /// <summary>The RMS level that a bow at full speed holds: a sine wave at half of full scale.</summary>
        private static readonly double FullLevel = 0.5d / Math.Sqrt(2d);

        /// <summary>Every parameter of the bank that a wire can move.</summary>
        private static readonly string[] Keys = { "baseFrequencyHz", "decaySeconds", "brightnessTilt", "dampingSpread", "bowPressure", "bowVelocity", "gate", "trigger" };

        private static readonly DspResonatorRatioSet[] RatioSets =
        {
            DspResonatorRatioSet.Harmonic,
            DspResonatorRatioSet.Stretched,
            DspResonatorRatioSet.Metal,
            DspResonatorRatioSet.Wood,
            DspResonatorRatioSet.Glass,
        };

        /// <summary>One mode at 1,000 Hz under a bow at full speed.</summary>
        private static DspResonatorBank OneMode(float decaySeconds = 0.6f, float pressure = 0.5f)
        {
            return new DspResonatorBank
            {
                ModeCount = 1,
                BaseFrequencyHz = 1_000f,
                DecaySeconds = decaySeconds,
                BowPressure = pressure,
                BowVelocity = 1f,
            };
        }

        private static DspResonatorBank Prepared(DspResonatorBank bank, int channels = 1)
        {
            Assert.That(bank.TryPrepare(Rate, 1_024, channels), Is.True);
            return bank;
        }

        private static DspResonatorBank Bowed(DspResonatorBank bank)
        {
            Prepared(bank).SetGate(true);
            return bank;
        }

        private static float[] Render(DspResonatorBank bank, int frames)
        {
            float[] output = new float[frames];
            bank.Process(output, 0, frames, 1);
            return output;
        }

        private static double Peak(float[] samples, int start = 0)
        {
            double peak = 0d;
            for (int index = start, length = samples.Length; index < length; ++index)
            {
                Assert.That(AudioMath.IsFinite(samples[index]), Is.True, $"sample {index}");
                peak = Math.Max(peak, Math.Abs(samples[index]));
            }

            return peak;
        }

        private static double Rms(float[] samples, int start, int length)
        {
            double sum = 0d;
            for (int index = start; index < start + length; ++index)
            {
                sum += (double)samples[index] * samples[index];
            }

            return Math.Sqrt(sum / length);
        }

        private static double Decibels(double level, double reference)
        {
            return 20d * Math.Log10(level / reference);
        }

        /// <summary>The amplitude of one frequency over the whole buffer.</summary>
        private static double LevelAt(float[] samples, double frequencyHz)
        {
            double sine = 0d;
            double cosine = 0d;
            int length = samples.Length;
            for (int index = 0; index < length; ++index)
            {
                double phase = 2d * Math.PI * frequencyHz * index / Rate;
                sine += samples[index] * Math.Sin(phase);
                cosine += samples[index] * Math.Cos(phase);
            }

            return 2d * Math.Sqrt((sine * sine) + (cosine * cosine)) / length;
        }

        /// <summary>Plays random changes of every parameter on the same frames, whatever the size of a block.</summary>
        private static float[] PlayChanges(DspResonatorBank bank, ulong seed, int channels, int blockFrames)
        {
            const int Frames = 24_000;
            const int ChangeFrames = 300;
            float[] output = new float[Frames * channels];
            SfxXoshiro256StarStar random = new(seed);
            for (int change = 0; change < Frames; change += ChangeFrames)
            {
                string key = change == 0 ? "gate" : Keys[Math.Min(Keys.Length - 1, (int)(random.NextDouble() * Keys.Length))];
                Assert.That(bank.TryGetParameterDescriptor(key, out DspParameterDescriptor setting), Is.True, key);
                double share = change == 0 ? 1d : random.NextDouble();
                Assert.That(bank.TrySetParameter(key, setting.MinimumValue + (float)(share * share * (setting.MaximumValue - setting.MinimumValue))), Is.True, key);
                for (int frame = change; frame < change + ChangeFrames; frame += blockFrames)
                {
                    bank.Process(output, frame * channels, Math.Min(blockFrames, change + ChangeFrames - frame) * channels, channels);
                }
            }

            return output;
        }

        [Test]
        public void ABowHoldsItsLoudnessForTenSeconds([ValueSource(nameof(RatioSets))] DspResonatorRatioSet ratioSet, [Values(0f, 0.5f, 1f)] float pressure)
        {
            const int Swell = 3 * Rate;
            const int Window = Rate / 2;
            DspResonatorBank bank = new()
            {
                RatioSet = ratioSet,
                BaseFrequencyHz = 220f,
                BowPressure = pressure,
                BowVelocity = 1f,
            };
            float[] output = Render(Bowed(bank), Swell + (10 * Rate));
            for (int start = Swell; start < output.Length; start += Window)
            {
                Assert.That(Decibels(Rms(output, start, Window), FullLevel), Is.Zero.Within(0.5d), $"frame {start}");
            }

            Assert.That(Peak(output), Is.LessThan(2d));
        }

        [Test]
        public void TheLoudnessIsTheSameForEverySetting([ValueSource(nameof(RatioSets))] DspResonatorRatioSet ratioSet)
        {
            foreach (int modeCount in new int[] { 1, DspResonatorBank.MaximumModeCount })
            {
                foreach (float baseFrequencyHz in new float[] { DspResonatorBank.MinimumBaseFrequencyHz, 440f, 8_000f })
                {
                    // A mode that fades within a few cycles is quieter.
                    foreach (float decaySeconds in new float[] { Math.Max(DspResonatorBank.MinimumDecaySeconds, 4f / baseFrequencyHz), DspResonatorBank.MaximumDecaySeconds })
                    {
                        foreach (float brightnessTilt in new float[] { -1f, 1f })
                        {
                            DspResonatorBank bank = new()
                            {
                                RatioSet = ratioSet,
                                ModeCount = modeCount,
                                BaseFrequencyHz = baseFrequencyHz,
                                DecaySeconds = decaySeconds,
                                BrightnessTilt = brightnessTilt,
                                DampingSpread = 1f,
                                BowPressure = 1f,
                                BowVelocity = 1f,
                            };
                            float[] output = Render(Bowed(bank), Rate / 2);
                            string label = $"{modeCount} modes, {baseFrequencyHz} Hz, {decaySeconds} s, tilt {brightnessTilt}";
                            Assert.That(Decibels(Rms(output, Rate / 4, Rate / 4), FullLevel), Is.Zero.Within(1d), label);
                            Assert.That(Peak(output), Is.LessThan(2d), label);
                        }
                    }
                }
            }
        }

        [TestCase(0.1f)]
        [TestCase(0.6f)]
        [TestCase(2f)]
        public void TheModesFadeInTheirOwnTimeWhenTheGateCloses(float decaySeconds)
        {
            DspResonatorBank bank = Bowed(OneMode(decaySeconds, 1f));
            double held = Peak(Render(bank, Rate), Rate / 2);
            bank.SetGate(false);
            float[] tail = Render(bank, (int)(3f * decaySeconds * Rate));
            int last = Array.FindLastIndex(tail, sample => held * 0.001d <= Math.Abs(sample));
            Assert.That(last / (double)Rate, Is.EqualTo(decaySeconds).Within(3d).Percent);
            Assert.That(bank.IsActive, Is.False);
            Assert.That(Peak(Render(bank, 100)), Is.Zero);
        }

        [TestCase(0f, 2f)]
        [TestCase(0.5f, 0.2f)]
        [TestCase(1f, 0.02f)]
        public void AHarderBowStartsFaster(float pressure, float seconds)
        {
            const int Cycle = Rate / 1_000;
            float[] output = Render(Bowed(OneMode(DspResonatorBank.MaximumDecaySeconds, pressure)), 6 * Rate);
            double held = Peak(output, 5 * Rate);
            int swell = (int)(seconds * Rate);
            double Level(int start)
            {
                return Rms(output, start, Cycle) * Math.Sqrt(2d) / held;
            }

            Assert.That(Level(0), Is.LessThan(0.2d));
            Assert.That(Level(swell / 4), Is.LessThan(0.9d));
            Assert.That(Level(swell), Is.GreaterThan(0.9d));
        }

        [TestCase(1f, 0d)]
        [TestCase(0.5f, -6d)]
        [TestCase(0f, -12d)]
        public void ALighterBowIsDarker(float pressure, double octaveDecibels)
        {
            // This tilt gives every mode of a strike the same level.
            DspResonatorBank bank = OneMode(0.6f, pressure);
            bank.ModeCount = 2;
            bank.BrightnessTilt = 0.5f;
            bank.RatioSet = DspResonatorRatioSet.Harmonic;
            Bowed(bank);
            Render(bank, 3 * Rate);
            float[] held = Render(bank, Rate / 10);
            Assert.That(Decibels(LevelAt(held, 2_000d), LevelAt(held, 1_000d)), Is.EqualTo(octaveDecibels).Within(0.2d));
        }

        [Test]
        public void TheSpeedOfTheBowSetsTheLoudness()
        {
            DspResonatorBank bank = OneMode(0.1f, 1f);
            foreach (float velocity in new float[] { 1f, 0.5f, 0.1f, 0.8f })
            {
                bank.BowVelocity = velocity;
                float[] output = Render(bank.IsActive ? bank : Bowed(bank), Rate / 2);
                Assert.That(Decibels(Rms(output, Rate / 4, Rate / 4), velocity * FullLevel), Is.Zero.Within(0.1d), $"{velocity}");
            }

            // The bow damps the modes faster than they fade alone, and it can start them again.
            bank.DecaySeconds = DspResonatorBank.MaximumDecaySeconds;
            bank.BowVelocity = 0f;
            Assert.That(Peak(Render(bank, Rate), Rate / 2), Is.Zero);
            Assert.That(bank.IsActive, Is.True, "The gate is still open.");
            bank.BowVelocity = 1f;
            Assert.That(Peak(Render(bank, Rate), Rate / 2), Is.EqualTo(0.5d).Within(0.01d));
        }

        [Test]
        public void AVeryQuietBowStillSwells()
        {
            DspResonatorBank bank = OneMode(DspResonatorBank.MaximumDecaySeconds, 0f);
            bank.BowVelocity = 0.0001f;
            float[] output = Render(Bowed(bank), 4 * Rate);
            Assert.That(Decibels(Rms(output, 3 * Rate, Rate), 0.0001d * FullLevel), Is.Zero.Within(0.5d));
        }

        [Test]
        public void ThePeaksOfTheModesDoNotAllMeet()
        {
            DspResonatorBank bank = new()
            {
                RatioSet = DspResonatorRatioSet.Harmonic,
                ModeCount = DspResonatorBank.MaximumModeCount,
                BowPressure = 1f,
                BowVelocity = 1f,
            };
            Assert.That(Peak(Render(Bowed(bank), Rate)), Is.LessThan(0.8d));
        }

        [TestCase(0.49f, false)]
        [TestCase(0.5f, true)]
        [TestCase(1f, true)]
        public void TheGateOpensAtHalf(float value, bool isOpen)
        {
            DspResonatorBank bank = Prepared(OneMode());
            Assert.That(bank.TrySetParameter("gate", value), Is.True);
            Assert.That(bank.IsActive, Is.EqualTo(isOpen));
            Assert.That(0d < Peak(Render(bank, 1_000)), Is.EqualTo(isOpen));
            Assert.That(bank.TrySetParameter("gate", 0f), Is.True);
            Render(bank, 3 * Rate);
            Assert.That(bank.IsActive, Is.False);
        }

        [Test]
        public void TheGateOpensAgain()
        {
            DspResonatorBank bank = Bowed(OneMode());
            float[] first = Render(bank, 1_000);
            bank.Reset();
            Assert.That(bank.IsActive, Is.False, "A reset closes the gate.");
            Assert.That(Peak(Render(bank, 1_000)), Is.Zero);
            bank.SetGate(true);
            Assert.That(Render(bank, 1_000), Is.EqualTo(first));

            bank.Reset();
            bank.SetGate(true);
            Assert.That(Render(bank, 1_000), Is.EqualTo(first), "right after a reset");
            Bowed(bank);
            Assert.That(Render(bank, 1_000), Is.EqualTo(first), "right after a preparation");

            bank.SetGate(false);
            Render(bank, 3 * Rate);
            Assert.That(bank.IsActive, Is.False);
            bank.SetGate(true);
            Assert.That(Render(bank, 1_000), Is.EqualTo(first));
        }

        [Test]
        public void AStrikeSoundsWithTheBow()
        {
            DspResonatorBank bank = OneMode(0.3f);
            bank.BowVelocity = 0.2f;
            Bowed(bank);
            float[] before = Render(bank, Rate);
            bank.Trigger(0, 1f);
            float[] after = Render(bank, Rate);
            double held = Rms(before, Rate / 2, Rate / 2);
            Assert.That(Rms(after, 0, Rate / 100), Is.GreaterThan(1.5d * held));
            Assert.That(Decibels(Rms(after, Rate / 2, Rate / 2), held), Is.Zero.Within(0.01d));
        }

        [TestCase(new float[] { 0.01f, 1f }, TestName = "A mode below 20 Hz gets no bow")]
        [TestCase(new float[] { 1f, 100f }, TestName = "A mode above the reach of the sample rate gets no bow")]
        public void AModeOutOfReachTakesNothingFromTheOthers(float[] ratios)
        {
            DspResonatorBank bank = OneMode();
            bank.ModeCount = ratios.Length;
            Assert.That(bank.TrySetCustomRatios(ratios), Is.True);
            float[] output = Render(Bowed(bank), Rate);
            Assert.That(Decibels(Peak(output, Rate / 2), 0.5d), Is.Zero.Within(0.1d));
        }

        [Test]
        public void EveryModeStaysFiniteAtTheLowestSampleRates([Values(1, 2, 3, 10, 100)] int sampleRate)
        {
            DspResonatorBank bank = new()
            {
                ModeCount = 2,
                BaseFrequencyHz = DspResonatorBank.MinimumBaseFrequencyHz,
                DecaySeconds = DspResonatorBank.MinimumDecaySeconds,
                DampingSpread = 1f,
            };
            Assert.That(bank.TrySetCustomRatios(new float[] { 0.001f, 0.002f }), Is.True);
            Assert.That(bank.TryPrepare(sampleRate, 1_024, 1), Is.True);
            bank.SetGate(true);
            Assert.That(Peak(Render(bank, 100)), Is.LessThan(1d));
        }

        [Test]
        public void ABowOnNoModeIsSilent()
        {
            DspResonatorBank bank = OneMode();
            Assert.That(bank.TrySetCustomRatios(new float[] { 100f }), Is.True);
            Assert.That(Peak(Render(Bowed(bank), 1_000)), Is.Zero);
            bank.ClearCustomRatios();
            Assert.That(Peak(Render(bank, Rate)), Is.GreaterThan(0.4d), "The mode comes back under the bow.");
        }

        [TestCase(1, 1)]
        [TestCase(2, 7)]
        [TestCase(3, 256)]
        public void TheSameLiveChangesGiveTheSameSoundAtEveryBlockSizeAndAfterAReset(int channels, int blockFrames)
        {
            for (ulong seed = 1UL; seed < 9UL; ++seed)
            {
                float[] expected = PlayChanges(Prepared(new DspResonatorBank(), channels), seed, channels, 300);
                Assert.That(Peak(expected), Is.InRange(0.01d, 4d));

                DspResonatorBank bank = Prepared(new DspResonatorBank(), channels);
                Assert.That(PlayChanges(bank, seed, channels, blockFrames), Is.EqualTo(expected));
                DspResonatorBank fresh = new();
                foreach (string key in Keys)
                {
                    if (fresh.TryGetParameter(key, out float value))
                    {
                        Assert.That(bank.TrySetParameter(key, value), Is.True, key);
                    }
                }

                bank.Reset();
                Assert.That(PlayChanges(bank, seed, channels, blockFrames), Is.EqualTo(expected));
            }
        }

        [Test]
        public void AWireMovesTheBow([Values("bowPressure", "bowVelocity", "gate")] string key)
        {
            float[] Play(bool isWired, int blockFrames)
            {
                DspGraph graph = new();
                Assert.That(graph.TryAddSource(new DspResonatorBank { DecaySeconds = 0.05f }, "glass", out int glass), Is.True);
                if (isWired)
                {
                    Assert.That(graph.TryAddSource(new DspLfo { Waveform = DspLfoWaveform.Sine, FrequencyHz = 5f }, "lfo", out int lfo), Is.True);
                    Assert.That(graph.TryAddModulationEdge(lfo, glass, key, 0.5f, 0.5f), Is.True);
                }

                float[] output = new float[Rate];
                DspRenderer renderer = new();
                Assert.That(renderer.TryPrepare(graph, Rate, blockFrames, 1, 42UL, output.Length, out string error), Is.True, error);
                if (!string.Equals(key, "gate", StringComparison.Ordinal))
                {
                    Assert.That(renderer.TryScheduleParameter(0L, new("glass", "gate"), 1f), Is.True);
                }

                Assert.That(renderer.Render(output.Length, output, 0), Is.EqualTo(output.Length));
                return output;
            }

            float[] wired = Play(true, 256);
            Assert.That(Peak(wired, Rate / 2), Is.GreaterThan(0.1d));
            Assert.That(wired, Is.Not.EqualTo(Play(false, 256)));
            Assert.That(Play(true, 113), Is.EqualTo(wired));
        }

        [Test]
        public void AClipDoesNotStrikeABankWithAWireOnItsGate([Values] bool isWired)
        {
            DspGraph graph = new();
            Assert.That(graph.TryAddSource(new DspResonatorBank(), "glass", out int glass), Is.True);
            if (isWired)
            {
                Assert.That(graph.TryAddSource(new DspLfo(), "lfo", out int lfo), Is.True);
                Assert.That(graph.TryAddModulationEdge(lfo, glass, "gate", 0f, 0f), Is.True);
            }

            float[] output = new float[1_000];
            DspRenderer renderer = new();
            Assert.That(renderer.TryPrepare(graph, Rate, 256, 1, 42UL, output.Length, out string error), Is.True, error);
            Assert.That(renderer.TryStartSources(0L, out string refused), Is.True, refused);
            Assert.That(renderer.Render(output.Length, output, 0), Is.EqualTo(output.Length));
            Assert.That(Peak(output) == 0d, Is.EqualTo(isWired));
        }

        [Test]
        public void ANewPitchKeepsTheLoudness([Values] bool isBowed, [Values(110f, 440f, 3_520f)] float pitchHz)
        {
            const int Window = Rate / 10;
            DspResonatorBank bank = OneMode(DspResonatorBank.MaximumDecaySeconds, 1f);
            bank.BaseFrequencyHz = 220f;
            Prepared(bank);
            if (isBowed)
            {
                bank.SetGate(true);
            }
            else
            {
                bank.Trigger(0, 1f);
            }

            float[] before = Render(bank, Rate / 2);
            bank.BaseFrequencyHz = pitchHz;
            float[] after = Render(bank, Window);

            // A mode that rings alone fades by 0.6 dB from one window to the next.
            double fade = isBowed ? 0d : -0.6d;
            Assert.That(Decibels(Rms(after, 0, Window), Rms(before, before.Length - Window, Window)), Is.EqualTo(fade).Within(0.1d));
            Assert.That(Decibels(LevelAt(after, pitchHz), Rms(after, 0, Window) * Math.Sqrt(2d)), Is.Zero.Within(0.1d), "The mode rings at the new pitch.");
        }

        [Test]
        public void AFastFadeIsNotLouderAtANewPitch([Values(20f, 2_000f)] float fromHz, [Values(25f, 200f, 4_000f)] float toHz)
        {
            DspResonatorBank bank = new()
            {
                ModeCount = 1,
                DecaySeconds = DspResonatorBank.MinimumDecaySeconds,
                Excitation = DspResonatorExcitation.Click,
            };
            Prepared(bank);
            for (int frames = 12; frames < 100; frames += 11)
            {
                bank.BaseFrequencyHz = fromHz;
                bank.Reset();
                bank.Trigger(0, 1f);
                double struck = Peak(Render(bank, frames));
                bank.BaseFrequencyHz = toHz;
                Assert.That(Peak(Render(bank, 2_000)), Is.LessThan(1.1d * struck), $"after {frames} frames");
            }
        }

        [Test]
        public void AShorterDecayDoesNotThump([Values] bool isOpen, [Values(20f, 60f, 220f)] float baseFrequencyHz)
        {
            DspResonatorBank bank = new() { BaseFrequencyHz = baseFrequencyHz, BowVelocity = 1f };
            for (int frames = Rate; frames < 2 * Rate; frames += 5_003)
            {
                bank.DecaySeconds = 4f;
                double held = Peak(Render(Bowed(bank), frames));
                bank.SetGate(isOpen);
                bank.DecaySeconds = DspResonatorBank.MinimumDecaySeconds;
                Assert.That(Peak(Render(bank, Rate / 2)), Is.LessThan(1.1d * held), $"after {frames} frames");
            }
        }

        [Test]
        public void AFastFadeDoesNotThumpWhenTheGateCloses([ValueSource(nameof(RatioSets))] DspResonatorRatioSet ratioSet)
        {
            DspResonatorBank bank = new()
            {
                RatioSet = ratioSet,
                BaseFrequencyHz = DspResonatorBank.MinimumBaseFrequencyHz,
                DecaySeconds = DspResonatorBank.MinimumDecaySeconds,
                BowVelocity = 1f,
            };
            Render(Bowed(bank), Rate / 2);
            bank.SetGate(false);
            Assert.That(Peak(Render(bank, Rate / 2)), Is.LessThan(1d));
        }

        [Test]
        public void AGlideOverTheSampleRateLimitDoesNotClick([Values] bool isBowed, [Values(2, 3, 8)] int modeCount)
        {
            DspResonatorBank bank = new()
            {
                ModeCount = modeCount,
                RatioSet = DspResonatorRatioSet.Glass,
                BaseFrequencyHz = 2_000f,
                DecaySeconds = 10f,
                DampingSpread = 0f,
                BowPressure = 1f,
                BowVelocity = 1f,
                Excitation = DspResonatorExcitation.Click,
            };
            if (modeCount == 2)
            {
                // Glass mode 2 is 2.00 (16 kHz at 8 kHz); custom ratio 3 crosses 45% of 48 kHz during the 2 to 8 kHz glide.
                Assert.That(bank.TrySetCustomRatios(new float[] { 1f, 3f }), Is.True);
            }

            Prepared(bank);
            int preFrames = Rate / 2;
            int glideFrames = Rate / 2;
            float[] signal = new float[preFrames + glideFrames];
            if (isBowed)
            {
                bank.SetGate(true);
            }
            else
            {
                bank.Trigger(0, 1f);
            }

            bank.Process(signal, 0, preFrames, 1);
            for (int frame = 0; frame < glideFrames; ++frame)
            {
                bank.BaseFrequencyHz = 2_000f + ((6_000f * frame) / glideFrames);
                bank.Process(signal, preFrames + frame, 1, 1);
            }

            double glidePeak = Peak(signal, preFrames);
            Assert.That(glidePeak, Is.GreaterThan(0.1d));

            float[] low = (float[])signal.Clone();
            for (int pass = 0; pass < 3; ++pass)
            {
                DspFilter lowPass = new() { Mode = DspFilterMode.LowPass, FrequencyHz = 800f };
                Assert.That(lowPass.TryPrepare(Rate, low.Length, 1), Is.True);
                lowPass.Process(low, 0, low.Length, 1);
            }

            // Skip 50 ms at the start of the glide so filter settling from the pre-glide transition does not mask clicks.
            double sub800Peak = Peak(low, preFrames + (Rate / 20));
            Assert.That(Decibels(sub800Peak, glidePeak), Is.LessThanOrEqualTo(-60d), $"isBowed={isBowed}, modeCount={modeCount}");
        }

        [Test]
        public void AModeTakenAwayFadesWithoutTheBowOrNewStrikes([Values] bool isBowed, [Values("modeCount", "ratioSet", "customRatios")] string cause)
        {
            const float Decay = 0.4f;
            DspResonatorBank bank = new()
            {
                ModeCount = 3,
                BaseFrequencyHz = 1_000f,
                DecaySeconds = Decay,
                DampingSpread = 0f,
                BrightnessTilt = 0.5f,
                BowPressure = 1f,
                BowVelocity = 1f,
                Excitation = DspResonatorExcitation.Click,
            };
            Assert.That(bank.TrySetCustomRatios(new float[] { 1f, 2f, 5f }), Is.True);
            Prepared(bank);
            if (isBowed)
            {
                bank.SetGate(true);
            }
            else
            {
                bank.Trigger(0, 1f);
            }

            // Warm up and measure the 5 kHz mode right before it leaves.
            Render(bank, isBowed ? Rate / 2 : Rate / 20);
            float[] before = Render(bank, Rate / 100);
            double fifthBefore = LevelAt(before, 5_000d);
            Assert.That(fifthBefore, Is.GreaterThan(0.05d));

            // Remove the 5 kHz mode while keeping mode 0 ringing.
            if (string.Equals(cause, "modeCount", StringComparison.Ordinal))
            {
                bank.ModeCount = 2;
            }
            else if (string.Equals(cause, "ratioSet", StringComparison.Ordinal))
            {
                // Base 8 kHz with Glass ratios puts mode 2 (ratio 2.81 -> 22.48 kHz) above 45% of 48 kHz.
                bank.BaseFrequencyHz = 8_000f;
                bank.RatioSet = DspResonatorRatioSet.Glass;
            }
            else
            {
                Assert.That(bank.TrySetCustomRatios(new float[] { 1f, 2f, 30f }), Is.True);
            }

            // First 10 ms still carries the fading 5 kHz tone, then decays by ~30 dB over 0.2 s without bow sustain.
            float[] firstWindow = Render(bank, Rate / 100);
            double fifthStart = LevelAt(firstWindow, 5_000d);
            Assert.That(fifthStart, Is.GreaterThan(0.7d * fifthBefore), "Removed mode continues smoothly instead of cutting to zero.");

            Render(bank, (int)(0.19f * Rate));
            float[] midWindow = Render(bank, Rate / 100);
            double fifthMid = LevelAt(midWindow, 5_000d);
            Assert.That(Decibels(fifthMid, fifthStart), Is.EqualTo(-30d).Within(3d), "Removed mode decays at its own T60 without bow sustain.");

            // After the removed mode has faded out, a new strike does not re-excite 5 kHz (Hann-windowed to reject active-mode leakage).
            Render(bank, 2 * Rate);
            bank.Trigger(0, 1f);
            float[] afterLateStrike = Render(bank, Rate / 20);
            int lateLength = afterLateStrike.Length;
            for (int index = 0; index < lateLength; ++index)
            {
                double hann = 0.5d - (0.5d * Math.Cos((2d * Math.PI * index) / (lateLength - 1)));
                afterLateStrike[index] = (float)(afterLateStrike[index] * hann);
            }

            Assert.That(Decibels(LevelAt(afterLateStrike, 5_000d), fifthBefore), Is.LessThan(-60d), "New strikes do not re-excite the removed mode.");

            // When all remaining modes stop (gate closed), the bank falls silent.
            bank.SetGate(false);
            Render(bank, 3 * Rate);
            Assert.That(bank.IsActive, Is.False);
            Assert.That(Peak(Render(bank, 128)), Is.Zero);
        }

        [Test]
        public void AllModesTakenAwayWhileBowedFadeToSilenceAndShorteningDecayDoesNotThump()
        {
            // Mode at 30 Hz is loud under the bow, then leaves above Nyquist while the gate stays open.
            DspResonatorBank bank = OneMode(4f, 1f);
            bank.BaseFrequencyHz = 30f;
            double held = Peak(Render(Bowed(bank), Rate), Rate / 2);
            Assert.That(held, Is.GreaterThan(0.4d));

            // Taking away the only mode lets it fade; shortening DecaySeconds mid-fade must not thump.
            Assert.That(bank.TrySetCustomRatios(new float[] { 1_000f }), Is.True);
            float[] firstFade = Render(bank, 256);
            Assert.That(Peak(firstFade), Is.InRange(0.2d * held, 1.1d * held));

            bank.DecaySeconds = DspResonatorBank.MinimumDecaySeconds;
            float[] shortFade = Render(bank, Rate / 20);
            Assert.That(Peak(shortFade), Is.LessThan(1.1d * held), "Shortening decay on a fading removed mode must not thump.");
            Assert.That(Peak(Render(bank, 128)), Is.Zero, "All removed modes reach exact silence at the silence floor even while the gate stays open.");
            Assert.That(bank.IsActive, Is.True, "The gate is still open.");

            // Bringing the mode back with its original decay restarts singing cleanly.
            bank.DecaySeconds = 4f;
            bank.ClearCustomRatios();
            Assert.That(Peak(Render(bank, Rate), Rate / 2), Is.GreaterThan(0.3d));
        }

        [Test]
        public void RemovingModesAcrossBlockSizesAndResetKeepsBitIdentity([Values(1, 7, 113)] int blockFrames)
        {
            const int TotalFrames = 12_000;
            const int StepFrames = 200;

            float[] Run(DspResonatorBank bank, int size)
            {
                float[] output = new float[TotalFrames];
                SfxXoshiro256StarStar rng = new(17UL);
                for (int start = 0; start < TotalFrames; start += StepFrames)
                {
                    int step = start / StepFrames;
                    bank.SetGate((step % 3) != 2);
                    if (step % 4 == 0)
                    {
                        bank.Trigger(0, 0.8f);
                    }

                    bank.ModeCount = 1 + (int)(rng.NextDouble() * DspResonatorBank.MaximumModeCount);
                    bank.BaseFrequencyHz = 1_000f + (float)(rng.NextDouble() * 7_000d);
                    bank.DecaySeconds = 0.01f + (float)(rng.NextDouble() * 0.4d);
                    if (step % 5 == 0)
                    {
                        bank.RatioSet = RatioSets[step % RatioSets.Length];
                    }
                    else if (step % 5 == 2)
                    {
                        Assert.That(bank.TrySetCustomRatios(new float[] { 1f, 3f, 25f, 2f }), Is.True);
                    }

                    for (int frame = start; frame < start + StepFrames; frame += size)
                    {
                        bank.Process(output, frame, Math.Min(size, start + StepFrames - frame), 1);
                    }
                }

                return output;
            }

            float[] reference = Run(Prepared(new DspResonatorBank()), StepFrames);
            Assert.That(Peak(reference), Is.InRange(0.05d, 4d));

            DspResonatorBank candidate = Prepared(new DspResonatorBank());
            Assert.That(Run(candidate, blockFrames), Is.EqualTo(reference));

            candidate.Reset();
            candidate.ClearCustomRatios();
            candidate.ModeCount = DspResonatorBank.DefaultModeCount;
            candidate.BaseFrequencyHz = DspResonatorBank.DefaultBaseFrequencyHz;
            candidate.DecaySeconds = DspResonatorBank.DefaultDecaySeconds;
            candidate.RatioSet = DspResonatorRatioSet.Metal;
            Assert.That(Run(candidate, blockFrames), Is.EqualTo(reference));
        }

        [Test]
        public void MovingTheBowInEachBlockDoesNotAllocate()
        {
            const int BlockFrames = 256;
            DspResonatorBank bank = Prepared(new DspResonatorBank { ModeCount = DspResonatorBank.MaximumModeCount, RatioSet = DspResonatorRatioSet.Glass }, 2);
            float[] block = new float[BlockFrames * 2];
            float share = 0.25f;
            Action render = () =>
            {
                share = 1f - share;
                bank.SetGate(true);
                bank.BowPressure = share;
                bank.BowVelocity = share;
                bank.ModeCount = share < 0.5f ? 3 : 12;
                bank.BaseFrequencyHz = share < 0.5f ? 2_000f : 7_500f;
                bank.Process(block, 0, block.Length, 2);
                bank.BaseFrequencyHz = 1_000f * share;
                bank.Process(block, 0, block.Length, 2);
                bank.SetGate(false);
                bank.Process(block, 0, block.Length, 2);
            };
            render();
            render();
            AllocationCounter.AssertNoAllocations(render, 256, "A block under a bow that moves");
        }
    }
}
