namespace WallstopStudios.DxAudio.Tests
{
    using System;
    using System.Threading;
    using NUnit.Framework;
    using WallstopStudios.DxAudio.Tests.Editor;

    [TestFixture]
    public sealed class DspResonatorFilterTests
    {
        private const int Rate = 48_000;

        private static readonly string[] Keys = { "baseFrequencyHz", "decaySeconds", "brightnessTilt", "dampingSpread", "mix" };

        private static readonly DspResonatorRatioSet[] RatioSets =
        {
            DspResonatorRatioSet.Harmonic,
            DspResonatorRatioSet.Stretched,
            DspResonatorRatioSet.Metal,
            DspResonatorRatioSet.Wood,
            DspResonatorRatioSet.Glass,
        };

        /// <summary>One mode at 440 Hz with only its ring in the output.</summary>
        private static DspResonatorFilter OneMode(float decaySeconds = 0.2f, float frequencyHz = 440f)
        {
            return new DspResonatorFilter
            {
                ModeCount = 1,
                BaseFrequencyHz = frequencyHz,
                DecaySeconds = decaySeconds,
                Mix = 1f,
            };
        }

        private static float[] Tone(double frequencyHz, int frames, float level = 1f, int rate = Rate)
        {
            float[] samples = new float[frames];
            for (int frame = 0; frame < frames; ++frame)
            {
                samples[frame] = level * (float)Math.Sin(2d * Math.PI * frequencyHz * frame / rate);
            }

            return samples;
        }

        private static float[] Noise(ulong seed, int samples)
        {
            SfxXoshiro256StarStar random = new(seed);
            float[] noise = new float[samples];
            for (int index = 0; index < samples; ++index)
            {
                noise[index] = (2f * (float)random.NextDouble()) - 1f;
            }

            return noise;
        }

        private static float[] Render(DspResonatorFilter effect, float[] input, int channels = 1, int rate = Rate)
        {
            float[] output = (float[])input.Clone();
            Assert.That(effect.TryPrepare(rate, 1_024, channels), Is.True);
            effect.Process(output, 0, output.Length, channels);
            return output;
        }

        private static float Peak(float[] samples, int start, int length)
        {
            float peak = 0f;
            for (int index = start; index < start + length; ++index)
            {
                float level = Math.Abs(samples[index]);
                Assert.That(AudioMath.IsFinite(level), Is.True, $"sample {index}");
                peak = Math.Max(peak, level);
            }

            return peak;
        }

        private static double Decibels(double level, double reference)
        {
            return 20d * Math.Log10(level / reference);
        }

        /// <summary>The level of a tone at the end of a long input, against the input.</summary>
        private static double SteadyDecibels(DspResonatorFilter effect, double frequencyHz)
        {
            int frames = (int)(Rate * ((1.5f * effect.DecaySeconds) + 0.2f));
            float[] output = Render(effect, Tone(frequencyHz, frames));
            return Decibels(Peak(output, frames - 4_800, 4_800), 1d);
        }

        /// <summary>Sets a random one of the settings that a wire can move.</summary>
        private static void MoveOne(DspResonatorFilter effect, ref SfxXoshiro256StarStar random)
        {
            string key = Keys[Math.Min(Keys.Length - 1, (int)(random.NextDouble() * Keys.Length))];
            Assert.That(effect.TryGetParameterDescriptor(key, out DspParameterDescriptor setting), Is.True, key);
            float share = (float)random.NextDouble();
            Assert.That(effect.TrySetParameter(key, setting.MinimumValue + (share * share * (setting.MaximumValue - setting.MinimumValue))), Is.True, key);
        }

        private static void AssertNoClick(float[] output, int change, float level, float limit = 0.003f)
        {
            // Only a click reaches far above the modes that ring here.
            float[] clicks = (float[])output.Clone();
            for (int pass = 0; pass < 3; ++pass)
            {
                DspFilter filter = new() { Mode = DspFilterMode.HighPass, FrequencyHz = 14_000f };
                Assert.That(filter.TryPrepare(Rate, clicks.Length, 1), Is.True);
                filter.Process(clicks, 0, clicks.Length, 1);
            }

            Assert.That(Peak(output, change, 4_800), Is.GreaterThan(0.01f * level));
            Assert.That(Peak(clicks, change - 100, 9_600), Is.LessThan(limit * level));
        }

        [TestCase(1, 440f)]
        [TestCase(8, 440f)]
        [TestCase(16, 440f)]
        [TestCase(16, 110f)]
        public void ATonePlaysItsModeAtTheSameLevelForAnyDecayAndNumberOfModes(int modeCount, float frequencyHz)
        {
            foreach (DspResonatorRatioSet ratioSet in RatioSets)
            {
                foreach (float decaySeconds in new float[] { 0.1f, 0.6f, 3f, 10f })
                {
                    DspResonatorFilter effect = OneMode(decaySeconds, frequencyHz);
                    effect.ModeCount = modeCount;
                    effect.RatioSet = ratioSet;
                    Assert.That(SteadyDecibels(effect, frequencyHz), Is.Zero.Within(1d), $"{ratioSet}, {decaySeconds} s");
                }
            }
        }

        [TestCase(new float[] { 0.5f, 1f, 2f }, 30f, 30f, TestName = "A mode below 20 Hz is left out")]
        [TestCase(new float[] { 100f, 1f, 2f }, 440f, 440f, TestName = "A mode above the reach of the sample rate is left out")]
        public void AModeOutOfReachLeavesTheOthersAlone(float[] ratios, float baseFrequencyHz, float toneHz)
        {
            DspResonatorFilter effect = OneMode(1f, baseFrequencyHz);
            effect.ModeCount = ratios.Length;
            Assert.That(effect.TrySetCustomRatios(ratios), Is.True);
            Assert.That(SteadyDecibels(effect, toneHz), Is.Zero.Within(0.25d));
            Assert.That(SteadyDecibels(effect, 15d), Is.LessThan(-20d));
        }

        [Test]
        public void ToneAwayFromEveryModeStaysQuiet()
        {
            DspResonatorFilter effect = OneMode();
            Assert.That(SteadyDecibels(effect, 880d), Is.LessThan(-25d));
            Assert.That(SteadyDecibels(effect, 0d), Is.EqualTo(double.NegativeInfinity));
            float[] steady = new float[Rate];
            Array.Fill(steady, 1f);
            Assert.That(Peak(Render(effect, steady), Rate / 2, Rate / 2), Is.LessThan(1e-6f), "a constant level");
        }

        [TestCase(0.1f, 440f)]
        [TestCase(0.6f, 440f)]
        [TestCase(0.6f, 110f)]
        [TestCase(4f, 2_000f)]
        public void TheModeSettlesAndFadesInItsDecay(float decaySeconds, float frequencyHz)
        {
            int decayFrames = (int)(decaySeconds * Rate);
            int period = (int)(Rate / frequencyHz) + 1;
            int stop = 3 * decayFrames;
            float[] input = Tone(frequencyHz, stop + (2 * decayFrames));
            Array.Clear(input, stop, input.Length - stop);
            float[] output = Render(OneMode(decaySeconds, frequencyHz), input);

            float steady = Peak(output, stop - period, period);
            Assert.That(Decibels(Peak(output, (decayFrames * 3 / 2) - period, period), steady), Is.Zero.Within(1d));
            Assert.That(Decibels(Peak(output, stop + (int)(0.95f * decayFrames) - period, period), steady), Is.GreaterThan(-60d));
            Assert.That(Decibels(Peak(output, stop + (int)(1.05f * decayFrames), period), steady), Is.LessThan(-60d));
        }

        [Test]
        public void HigherModesFadeFasterWithMoreDampingSpread()
        {
            // The last mode takes a quarter of the decay at a spread of one.
            double Level(float dampingSpread)
            {
                DspResonatorFilter effect = OneMode(0.8f);
                effect.ModeCount = 2;
                effect.RatioSet = DspResonatorRatioSet.Harmonic;
                effect.DampingSpread = dampingSpread;
                float[] input = Tone(880d, 2 * Rate);
                Array.Clear(input, Rate, Rate);
                float[] output = Render(effect, input);
                return Decibels(Peak(output, Rate + (Rate / 10), 200), Peak(output, Rate, 200));
            }

            Assert.That(Level(0f), Is.EqualTo(-7.5d).Within(0.5d));
            Assert.That(Level(1f), Is.EqualTo(-30d).Within(0.5d));
        }

        [TestCase(-1f, -1.5d)]
        [TestCase(0f, -0.5d)]
        [TestCase(0.5f, 0d)]
        [TestCase(1f, 0.5d)]
        public void TheTiltSetsTheLevelOfTheHigherModes(float brightnessTilt, double octavePower)
        {
            // The second mode of a harmonic set is one octave up, so its level is 2 to the power of the tilt less a half.
            DspResonatorFilter effect = OneMode(1f);
            effect.ModeCount = 2;
            effect.RatioSet = DspResonatorRatioSet.Harmonic;
            effect.BrightnessTilt = brightnessTilt;
            double expected = Decibels(Math.Pow(2d, octavePower), 1d);
            Assert.That(SteadyDecibels(effect, 880d) - SteadyDecibels(effect, 440d), Is.EqualTo(expected).Within(0.1d));
        }

        [Test]
        public void TheMixGoesFromTheDrySoundToTheRingAlone()
        {
            float[] input = Noise(3UL, Rate / 4);
            float[] ring = Render(OneMode(), input);
            DspResonatorFilter effect = OneMode();
            effect.Mix = 0f;
            Assert.That(Render(effect, input), Is.EqualTo(input));
            effect.Mix = 0.25f;
            float[] mixed = Render(effect, input);
            for (int index = 0, length = input.Length; index < length; ++index)
            {
                Assert.That(mixed[index], Is.EqualTo((0.75f * input[index]) + (0.25f * ring[index])).Within(1e-6f), $"sample {index}");
            }
        }

        [Test]
        public void NoSoundComesOutMoreThanFourTimesAsLoud([ValueSource(nameof(RatioSets))] DspResonatorRatioSet ratioSet)
        {
            // The worst input has the sign of each sample of the response, played backwards, so its peak is the sum of the response.
            foreach (float frequencyHz in new float[] { 20f, 110f, 220f, 440f, 8_000f })
            {
                foreach (int modeCount in new int[] { 1, 2, 11, 16 })
                {
                    foreach (float decaySeconds in new float[] { 0.01f, 0.1f, 0.6f })
                    {
                        foreach (float brightnessTilt in new float[] { -1f, 0f, 0.5f, 1f })
                        {
                            foreach (float dampingSpread in new float[] { 0f, DspResonatorBank.DefaultDampingSpread, 1f })
                            {
                                DspResonatorFilter effect = OneMode(decaySeconds, frequencyHz);
                                effect.ModeCount = modeCount;
                                effect.RatioSet = ratioSet;
                                effect.BrightnessTilt = brightnessTilt;
                                effect.DampingSpread = dampingSpread;
                                float[] response = new float[(int)(Rate * ((1.2f * decaySeconds) + 0.06f))];
                                response[0] = 1f;
                                double worst = 0d;
                                foreach (float sample in Render(effect, response))
                                {
                                    worst += Math.Abs(sample);
                                }

                                Assert.That(worst, Is.InRange(1d, 4d), $"{frequencyHz} Hz, {modeCount} modes, {decaySeconds} s, {brightnessTilt}, {dampingSpread}");
                            }
                        }
                    }
                }
            }
        }

        [Test]
        public void FastChangesOfEverySettingStayBoundedAndFadeOut([Values(1, 7, 32, 480)] int blockFrames)
        {
            const int Loud = Rate / 2;
            SfxXoshiro256StarStar random = new(5UL);
            DspResonatorFilter effect = OneMode();
            effect.ModeCount = DspResonatorBank.MaximumModeCount;
            Assert.That(effect.TryPrepare(Rate, blockFrames, 1), Is.True);
            float[] input = Noise(6UL, Loud);
            float[] output = new float[5 * Rate];
            Array.Copy(input, output, Loud);
            for (int frame = 0; frame < Loud; frame += blockFrames)
            {
                int block = frame / blockFrames;
                MoveOne(effect, ref random);
                effect.Mix = 1f;
                effect.RatioSet = RatioSets[block % RatioSets.Length];
                effect.ModeCount = 1 + (block % DspResonatorBank.MaximumModeCount);
                effect.Process(output, frame, Math.Min(blockFrames, Loud - frame), 1);
            }

            effect.DecaySeconds = 0.5f;
            effect.Process(output, Loud, output.Length - Loud, 1);
            Assert.That(Peak(output, 0, output.Length), Is.LessThan(4f));
            Assert.That(Peak(output, output.Length - Rate, Rate), Is.LessThan(1e-6f));
        }

        [Test]
        public void ALiveChangeOfASettingDoesNotClick([ValueSource(nameof(Keys))] string key, [Values] bool rises)
        {
            const float ToneHz = 440f;
            const int Change = 24_010;
            DspResonatorFilter effect = OneMode(0.5f, ToneHz);
            effect.ModeCount = DspResonatorBank.DefaultModeCount;
            Assert.That(effect.TryGetParameterDescriptor(key, out DspParameterDescriptor setting), Is.True);

            // Modes from a higher base would ring above the tone, where only a click belongs here. A lower one would not ring.
            bool isFrequency = string.Equals(key, "baseFrequencyHz", StringComparison.Ordinal);
            float lowest = isFrequency ? ToneHz : setting.MinimumValue;
            float highest = isFrequency ? 2f * ToneHz : setting.MaximumValue;
            float from = rises ? lowest : highest;
            float to = rises ? highest : lowest;
            Assert.That(effect.TrySetParameter(key, from), Is.True);
            Assert.That(effect.TryPrepare(Rate, 1_024, 1), Is.True);
            float[] output = Tone(ToneHz, Rate, 0.5f);
            effect.Process(output, 0, Change, 1);
            Assert.That(effect.TrySetParameter(key, to), Is.True);
            effect.Process(output, Change, 200, 1);
            Assert.That(effect.TrySetParameter(key, from), Is.True);
            effect.Process(output, Change + 200, Rate - Change - 200, 1);

            // A jump of an octave bends the wave, which reaches a little higher than the tone.
            AssertNoClick(output, Change, 0.5f, isFrequency ? 0.008f : 0.003f);
        }

        [Test]
        public void AWireMovesEachSettingWithoutClicks([ValueSource(nameof(Keys))] string key)
        {
            const float ToneHz = 440f;
            float[] Play(bool isWired, int blockFrames)
            {
                DspResonatorFilter effect = OneMode(0.3f, ToneHz);
                effect.ModeCount = DspResonatorBank.DefaultModeCount;
                DspChain chain = new();
                chain.Add(effect);
                DspGraph graph = new();
                DspPolyBlepOscillator tone = new()
                {
                    Waveform = DspWaveform.Sine,
                    FrequencyHz = ToneHz,
                    Gain = 0.5f,
                };
                Assert.That(graph.TryAddSource(tone, "tone", out int source), Is.True);
                Assert.That(graph.TryAddNode(chain, "ring", out int output), Is.True);
                Assert.That(graph.TryAddEdge(source, output), Is.True);
                if (isWired)
                {
                    DspLfo lfo = new() { Waveform = DspLfoWaveform.Sine, FrequencyHz = 5f };
                    Assert.That(graph.TryAddSource(lfo, "lfo", out int wave), Is.True);
                    Assert.That(effect.TryGetParameterDescriptor(key, out DspParameterDescriptor setting), Is.True);
                    float highest = string.Equals(key, "baseFrequencyHz", StringComparison.Ordinal) ? 2f * ToneHz : setting.MaximumValue;
                    float half = (highest - setting.MinimumValue) * 0.5f;
                    Assert.That(graph.TryAddModulationEdge(wave, output, key, half, setting.MinimumValue + half), Is.True);
                }

                float[] rendered = new float[Rate / 2];
                DspRenderer renderer = new();
                Assert.That(renderer.TryPrepare(graph, Rate, blockFrames, 1, 42UL, rendered.Length, out string error), Is.True, error);
                Assert.That(renderer.Render(rendered.Length, rendered, 0), Is.EqualTo(rendered.Length));
                return rendered;
            }

            float[] wired = Play(true, 256);
            Assert.That(wired, Is.Not.EqualTo(Play(false, 256)));
            Assert.That(Play(true, 113), Is.EqualTo(wired));
            AssertNoClick(wired, Rate / 4, 0.5f);
        }

        [Test]
        public void AModeThatIsTakenAwayFadesOut([Values] bool isOutOfReach)
        {
            // The third mode plays alone, and then it has no place in the bank or no room below the sample rate.
            const int Change = 24_010;
            DspResonatorFilter effect = OneMode(0.4f, 200f);
            effect.ModeCount = 3;
            Assert.That(effect.TrySetCustomRatios(new float[] { 1f, 2f, 5f }), Is.True);
            Assert.That(effect.TryPrepare(Rate, 1_024, 1), Is.True);
            float[] output = Tone(1_000d, 2 * Rate, 0.5f);
            Array.Clear(output, Change, output.Length - Change);
            effect.Process(output, 0, Change, 1);
            float before = Peak(output, Change - 100, 100);
            if (isOutOfReach)
            {
                effect.BaseFrequencyHz = 5_000f;
            }
            else
            {
                effect.ModeCount = 1;
            }

            effect.Process(output, Change, output.Length - Change, 1);
            Assert.That(Peak(output, Change, 100), Is.EqualTo(before).Within(0.1f * before));
            AssertNoClick(output, Change, before);
            Assert.That(Peak(output, output.Length - 100, 100), Is.LessThan(1e-3f * before));

            // It was the last mode, so it goes on with the decay of the last mode.
            double decaySeconds = 0.4d / (1d + (3d * DspResonatorBank.DefaultDampingSpread));
            Assert.That(Decibels(Peak(output, Change + 4_800, 100), before), Is.EqualTo(-60d * 0.1d / decaySeconds).Within(1d));
        }

        [Test]
        public void AModeThatIsTakenAwayGetsNoMoreSound([Values] bool isOutOfReach)
        {
            // The tone goes on at the pitch of the third mode.
            DspResonatorFilter effect = OneMode(0.2f, 200f);
            effect.ModeCount = 3;
            Assert.That(effect.TrySetCustomRatios(new float[] { 1f, 2f, 5f }), Is.True);
            Assert.That(effect.TryPrepare(Rate, 1_024, 1), Is.True);
            float[] output = Tone(1_000d, 2 * Rate, 0.5f);
            effect.Process(output, 0, Rate, 1);
            float before = Peak(output, Rate - 100, 100);
            if (isOutOfReach)
            {
                effect.BaseFrequencyHz = 5_000f;
            }
            else
            {
                effect.ModeCount = 1;
            }

            effect.Process(output, Rate, Rate, 1);
            Assert.That(Decibels(Peak(output, (2 * Rate) - 100, 100), before), Is.LessThan(-20d));
        }

        [Test]
        public void AFastDecayOfALowModeStillRingsForAboutOneCycle()
        {
            // The mode has a cycle of 50 ms, and its decay asks for 10 ms.
            float[] input = new float[Rate];
            input[0] = 1f;
            float[] output = Render(OneMode(DspResonatorBank.MinimumDecaySeconds, DspResonatorBank.MinimumBaseFrequencyHz), input);
            float start = Peak(output, 1, 200);
            Assert.That(Decibels(Peak(output, 1_200, 200), start), Is.GreaterThan(-40d));
            Assert.That(Decibels(Peak(output, 3_600, 2_400), start), Is.LessThan(-60d));
        }

        [Test]
        public void ANewSampleRateKeepsThePitchAndTheDecay()
        {
            const int NewRate = Rate / 2;
            const float DecaySeconds = 0.4f;
            DspResonatorFilter effect = OneMode(DecaySeconds);
            Render(effect, Tone(440d, Rate / 4));

            // The tone of the mode keeps its level only at the right pitch, and falls by 30 dB in half the decay.
            float[] input = Tone(440d, 2 * NewRate, 1f, NewRate);
            Array.Clear(input, NewRate, NewRate);
            float[] output = Render(effect, input, 1, NewRate);
            float steady = Peak(output, NewRate - 200, 200);
            Assert.That(Decibels(steady, 1d), Is.Zero.Within(0.25d));
            int half = NewRate + (int)(0.5f * DecaySeconds * NewRate);
            Assert.That(Decibels(Peak(output, half - 30, 60), steady), Is.EqualTo(-30d).Within(1d));
        }

        [TestCase(1, 1)]
        [TestCase(2, 3)]
        [TestCase(2, 257)]
        [TestCase(3, 1_000)]
        public void TheSameLiveChangesGiveTheSameSoundAtEveryBlockSizeAndAfterAReset(int channels, int blockFrames)
        {
            const int Frames = 12_000;
            const int ChangeFrames = 300;
            float[] input = Noise(9UL, Frames * channels);
            Array.Clear(input, Frames / 2 * channels, Frames / 2 * channels);

            void Play(DspResonatorFilter effect, float[] samples, int size)
            {
                SfxXoshiro256StarStar random = new(4UL);
                for (int change = 0; change < Frames; change += ChangeFrames)
                {
                    for (int frame = change; frame < change + ChangeFrames; frame += size)
                    {
                        effect.Process(samples, frame * channels, Math.Min(size, change + ChangeFrames - frame) * channels, channels);
                    }

                    MoveOne(effect, ref random);
                }
            }

            DspResonatorFilter Prepared()
            {
                DspResonatorFilter effect = new() { DecaySeconds = 0.02f };
                Assert.That(effect.TryPrepare(Rate, 1_024, channels), Is.True);
                return effect;
            }

            float[] expected = (float[])input.Clone();
            float[] split = (float[])input.Clone();
            float[] again = (float[])input.Clone();
            Play(Prepared(), expected, ChangeFrames);
            DspResonatorFilter reused = Prepared();
            Play(reused, split, blockFrames);
            Assert.That(split, Is.EqualTo(expected));

            DspResonatorFilter fresh = Prepared();
            foreach (string key in Keys)
            {
                Assert.That(fresh.TryGetParameter(key, out float value) && reused.TrySetParameter(key, value), Is.True, key);
            }

            reused.Reset();
            Play(reused, again, blockFrames);
            Assert.That(again, Is.EqualTo(expected));
        }

        [Test]
        public void EachChannelRingsAlone()
        {
            float[] left = Tone(440d, Rate / 4);
            float[] both = new float[left.Length * 2];
            for (int frame = 0, length = left.Length; frame < length; ++frame)
            {
                both[2 * frame] = left[frame];
            }

            float[] mono = Render(OneMode(), left);
            float[] stereo = Render(OneMode(), both, 2);
            for (int frame = 0, length = left.Length; frame < length; ++frame)
            {
                Assert.That(stereo[2 * frame], Is.EqualTo(mono[frame]));
                Assert.That(stereo[(2 * frame) + 1], Is.Zero);
            }
        }

        [Test]
        public void ARingEndsInTheSameSilenceAtEveryBlockSize([Values(1, 480, 2 * Rate)] int blockFrames)
        {
            float[] output = Tone(440d, 2 * Rate);
            Array.Clear(output, 1_000, output.Length - 1_000);
            DspResonatorFilter effect = OneMode(DspResonatorBank.MinimumDecaySeconds);
            Assert.That(effect.TryPrepare(Rate, blockFrames, 1), Is.True);
            for (int frame = 0; frame < 2 * Rate; frame += blockFrames)
            {
                effect.Process(output, frame, blockFrames, 1);
            }

            // The ring is below the smallest float here, but it still has a sign.
            for (int index = Rate / 4; index < 2 * Rate; ++index)
            {
                Assert.That(BitConverter.SingleToInt32Bits(output[index]), Is.Zero, $"sample {index}");
            }
        }

        [Test]
        public void ChangingEverySettingInEachBlockDoesNotAllocate()
        {
            const int BlockFrames = 256;
            DspResonatorFilter effect = new() { ModeCount = DspResonatorBank.MaximumModeCount };
            Assert.That(effect.TryPrepare(Rate, BlockFrames, 2), Is.True);
            float[] block = new float[BlockFrames * 2];
            float share = 0.25f;
            int refused = 0;
            Action render = () =>
            {
                share = 1f - share;
                block[0] = 1f;
                refused += effect.TrySetParameter("baseFrequencyHz", 1_000f * share) ? 0 : 1;
                refused += effect.TrySetParameter("decaySeconds", share) ? 0 : 1;
                refused += effect.TrySetParameter("brightnessTilt", share) ? 0 : 1;
                refused += effect.TrySetParameter("dampingSpread", share) ? 0 : 1;
                refused += effect.TrySetParameter("mix", share) ? 0 : 1;
                effect.Process(block, 0, block.Length, 2);
                effect.RatioSet = DspResonatorRatioSet.Glass;
                effect.ModeCount = share < 0.5f ? 5 : 12;
                effect.Process(block, 0, block.Length, 2);
            };
            render();
            render();
            AllocationCounter.AssertNoAllocations(render, 256, "A block after a change of each setting");
            Assert.That(refused, Is.Zero);
        }

        [Test]
        public void NoSettingFromAnotherThreadIsLost()
        {
            // The effect reads its settings while the other thread sets two of them, one after the other.
            const int Rounds = 10_000;
            DspResonatorFilter effect = OneMode(0.01f, 440f);
            Assert.That(effect.TryPrepare(Rate, 16, 1), Is.True);
            DspResonatorFilter expected = OneMode(0.01f, 440f);
            Assert.That(expected.TryPrepare(Rate, 16, 1), Is.True);
            float[] silence = new float[16];
            float[] block = new float[16];
            float[] reference = new float[16];
            int asked = 0;
            int done = 0;
            Thread setter = new(() =>
            {
                for (int round = 1; round <= Rounds; ++round)
                {
                    SpinWait wait = new();
                    while (Volatile.Read(ref asked) < round)
                    {
                        wait.SpinOnce();
                    }

                    effect.DecaySeconds = (round & 1) == 0 ? 0.01f : 0.02f;
                    effect.BaseFrequencyHz = (round & 1) == 0 ? 440f : 550f;
                    Volatile.Write(ref done, round);
                }
            })
            {
                IsBackground = true,
            };
            setter.Start();
            int lost = 0;
            for (int round = 1; round <= Rounds; ++round)
            {
                Volatile.Write(ref asked, round);
                while (Volatile.Read(ref done) < round)
                {
                    effect.Process(silence, 0, 16, 1);
                }

                effect.Process(silence, 0, 16, 1);
                effect.Reset();
                expected.DecaySeconds = effect.DecaySeconds;
                expected.BaseFrequencyHz = effect.BaseFrequencyHz;
                expected.Reset();
                Array.Clear(block, 0, 16);
                Array.Clear(reference, 0, 16);
                block[0] = reference[0] = 1f;
                effect.Process(block, 0, 16, 1);
                expected.Process(reference, 0, 16, 1);
                lost += block[8].Equals(reference[8]) ? 0 : 1;
            }

            setter.Join();
            Assert.That(lost, Is.Zero);
        }

        [Test]
        public void AListOfRatiosFromAnotherThreadIsNeverMixedWithTheOldOne()
        {
            // Every ratio of a list is the same, so modes with two pitches come from two lists.
            const int Rounds = 100_000;
            DspModes modes = new() { ModeCount = DspResonatorBank.MaximumModeCount };
            float[] low = new float[DspResonatorBank.MaximumModeCount];
            float[] high = new float[DspResonatorBank.MaximumModeCount];
            Array.Fill(low, 1f);
            Array.Fill(high, 2f);
            Assert.That(modes.TrySetCustomRatios(low), Is.True);
            bool isDone = false;
            Thread setter = new(() =>
            {
                for (int round = 0; round < Rounds; ++round)
                {
                    modes.TrySetCustomRatios((round & 1) == 0 ? high : low);
                }

                Volatile.Write(ref isDone, true);
            })
            {
                IsBackground = true,
            };
            setter.Start();
            int mixed = 0;
            while (!Volatile.Read(ref isDone))
            {
                if (modes.TryUpdate(Rate, out DspModes.Mode[] updated))
                {
                    mixed += updated[0].Turn.Equals(updated[DspResonatorBank.MaximumModeCount - 1].Turn) ? 0 : 1;
                }
            }

            setter.Join();
            Assert.That(mixed, Is.Zero);
        }

        [Test]
        public void ARefusedBlockPassesUnchanged()
        {
            DspResonatorFilter effect = OneMode();
            float[] block = Noise(1UL, 64);
            float[] untouched = (float[])block.Clone();
            effect.Process(block, 0, block.Length, 1);
            Assert.That(block, Is.EqualTo(untouched), "not prepared");
            Assert.That(effect.TryPrepare(Rate, 64, 2), Is.True);
            effect.Process(block, 0, block.Length, 1);
            effect.Process(block, 0, 63, 2);
            effect.Process(block, -1, 2, 2);
            effect.Process(block, 2, block.Length, 2);
            effect.Process(block, 0, 0, 2);
            effect.Process(null, 0, 2, 2);
            effect.Process(block, 0, block.Length, 0);
            Assert.That(block, Is.EqualTo(untouched));
            effect.Process(block, 0, block.Length, 2);
            Assert.That(block, Is.Not.EqualTo(untouched));
        }

        [Test]
        public void TheModesHaveTheRangesAndTheDefaultsOfTheBank()
        {
            DspResonatorBank bank = new();
            DspResonatorFilter effect = new();
            Assert.That(effect.DisplayName, Is.EqualTo("Resonator"));
            Assert.That(effect.LatencySamples, Is.Zero);
            Assert.That(effect.Mix, Is.EqualTo(DspResonatorFilter.DefaultMix));
            foreach (float value in new float[] { float.NaN, float.NegativeInfinity, -5f, 0f, 0.3f, 1f, 50f, 1e9f, float.PositiveInfinity })
            {
                effect.BaseFrequencyHz = bank.BaseFrequencyHz = value;
                effect.DecaySeconds = bank.DecaySeconds = value;
                effect.BrightnessTilt = bank.BrightnessTilt = value;
                effect.DampingSpread = bank.DampingSpread = value;
                effect.ModeCount = bank.ModeCount = AudioMath.RoundToInt(value, -5, 50);
                Assert.That(effect.BaseFrequencyHz, Is.EqualTo(bank.BaseFrequencyHz).And.InRange(DspResonatorBank.MinimumBaseFrequencyHz, DspResonatorBank.MaximumBaseFrequencyHz));
                Assert.That(effect.DecaySeconds, Is.EqualTo(bank.DecaySeconds).And.InRange(DspResonatorBank.MinimumDecaySeconds, DspResonatorBank.MaximumDecaySeconds));
                Assert.That(effect.BrightnessTilt, Is.EqualTo(bank.BrightnessTilt).And.InRange(-1f, 1f));
                Assert.That(effect.DampingSpread, Is.EqualTo(bank.DampingSpread).And.InRange(0f, 1f));
                Assert.That(effect.ModeCount, Is.EqualTo(bank.ModeCount).And.InRange(DspResonatorBank.MinimumModeCount, DspResonatorBank.MaximumModeCount));
                effect.Mix = value;
                Assert.That(effect.Mix, Is.EqualTo(float.IsNaN(value) || float.IsInfinity(value) ? DspResonatorFilter.DefaultMix : Math.Max(0f, Math.Min(value, 1f))));
            }
        }

        [Test]
        public void CustomRatiosReplaceTheRatioSetUntilTheyAreCleared([Values] bool isClearedByTheRatioSet)
        {
            float[] Ratios(DspResonatorFilter resonator)
            {
                float[] ratios = new float[8];
                Assert.That(resonator.CopyModeRatios(ratios), Is.EqualTo(resonator.ModeCount));
                return ratios;
            }

            DspResonatorFilter effect = new() { ModeCount = 5, RatioSet = DspResonatorRatioSet.Harmonic };
            float[] custom = { 1f, 2.5f, 4f };
            Assert.That(effect.TrySetCustomRatios(custom), Is.True);
            custom[0] = 9f;
            effect.Modes.CopyCustomRatios()[0] = 9f;

            // A short list goes on from its last ratio in steps of a quarter of it.
            Assert.That(Ratios(effect), Is.EqualTo(new float[] { 1f, 2.5f, 4f, 5f, 6f, 0f, 0f, 0f }));
            Assert.That(effect.TrySetCustomRatios(new float[] { 1f, 0f }), Is.False);
            Assert.That(effect.TrySetCustomRatios(Array.Empty<float>()), Is.False);
            Assert.That(Ratios(effect), Is.EqualTo(new float[] { 1f, 2.5f, 4f, 5f, 6f, 0f, 0f, 0f }));
            if (isClearedByTheRatioSet)
            {
                effect.RatioSet = DspResonatorRatioSet.Harmonic;
            }
            else
            {
                effect.ClearCustomRatios();
            }

            Assert.That(Ratios(effect), Is.EqualTo(new float[] { 1f, 2f, 3f, 4f, 5f, 0f, 0f, 0f }));
            Assert.That(effect.RatioSet, Is.EqualTo(DspResonatorRatioSet.Harmonic));
        }

        [Test]
        public void ALiveChangeOfTheRatiosIsHeardAtOnce()
        {
            float[] input = Noise(8UL, 2_000);
            float[] Play(DspResonatorFilter resonator)
            {
                float[] output = (float[])input.Clone();
                resonator.Reset();
                resonator.Process(output, 0, output.Length, 1);
                return output;
            }

            DspResonatorFilter effect = new() { RatioSet = DspResonatorRatioSet.Glass };
            float[] glass = Render(effect, input);
            effect.RatioSet = DspResonatorRatioSet.Wood;
            Assert.That(Play(effect), Is.EqualTo(Render(new DspResonatorFilter { RatioSet = DspResonatorRatioSet.Wood }, input)).And.Not.EqualTo(glass));
            effect.RatioSet = DspResonatorRatioSet.Glass;
            Assert.That(Play(effect), Is.EqualTo(glass));
            Assert.That(effect.TrySetCustomRatios(new float[] { 1f, 1.5f }), Is.True);
            Assert.That(Play(effect), Is.Not.EqualTo(glass));
            effect.ClearCustomRatios();
            Assert.That(Play(effect), Is.EqualTo(glass));
        }
    }
}
