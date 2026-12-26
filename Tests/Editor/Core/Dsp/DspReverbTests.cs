namespace WallstopStudios.DxAudio.Tests
{
    using System;
    using NUnit.Framework;
    using WallstopStudios.DxAudio.Tests.Editor;

    [TestFixture]
    public sealed class DspReverbTests
    {
        private const int Rate = 48_000;

        private static readonly string[] Keys = { "decaySeconds", "highDecayRatio", "crossoverHz", "wetLevel" };

        private static DspReverb Prepare(int channels, float decay = 0.9f, float wetLevel = 1f, int rate = Rate)
        {
            DspReverb effect = new() { DecaySeconds = decay, WetLevel = wetLevel };
            Assert.That(effect.TryPrepare(rate, 1_024, channels), Is.True);
            return effect;
        }

        private static float[] Impulse(int length)
        {
            float[] samples = new float[length];
            samples[0] = 1f;
            return samples;
        }

        private static double Energy(float[] block, int start, int length)
        {
            double sum = 0d;
            for (int i = start; i < start + length; ++i)
            {
                sum += (double)block[i] * block[i];
            }

            return sum;
        }

        /// <summary>Moves a setting to one end of its range, the way a wire or a live voice does.</summary>
        private static void MoveToEnd(DspReverb effect, string key, bool highest)
        {
            Assert.That(effect.TryGetParameterDescriptor(key, out DspParameterDescriptor setting), Is.True, key);
            Assert.That(effect.TrySetParameter(key, highest ? setting.MaximumValue : setting.MinimumValue), Is.True, key);
        }

        /// <summary>Passes a signal through one filter three times, for steep edges.</summary>
        private static float[] Filter(float[] samples, int rate, DspFilterMode mode, float frequencyHz, float quality)
        {
            float[] filtered = (float[])samples.Clone();
            for (int pass = 0; pass < 3; ++pass)
            {
                DspFilter filter = new()
                {
                    Mode = mode,
                    FrequencyHz = frequencyHz,
                    Quality = quality,
                };
                Assert.That(filter.TryPrepare(rate, filtered.Length, 1), Is.True);
                filter.Process(filtered, 0, filtered.Length, 1);
            }

            return filtered;
        }

        /// <summary>The tail of a click, in one octave.</summary>
        private static float[] Octave(DspReverb effect, float seconds, float centerHz)
        {
            float[] tail = Impulse((int)(seconds * Rate));
            tail[1] = 1f;
            Assert.That(effect.TryPrepare(Rate, 1_024, 1), Is.True);
            effect.Process(tail, 0, tail.Length, 1);
            tail[0] = 0f;
            tail[1] = 0f;
            return Filter(tail, Rate, DspFilterMode.BandPass, centerHz, 1.4142f);
        }

        [TestCase(48_000, 0.3f)]
        [TestCase(48_000, 0.9f)]
        [TestCase(48_000, 1.8f)]
        [TestCase(44_100, 0.9f)]
        [TestCase(96_000, 0.9f)]
        public void AnImpulseDevelopsADenseTailWithTheRequestedDecay(int rate, float decay)
        {
            float[] block = Impulse(rate * 3);
            DspReverb effect = Prepare(1, decay, 1f, rate);
            effect.Process(block, 0, block.Length, 1);

            Assert.That(effect.LatencySamples, Is.Zero);
            Assert.That(block[0], Is.EqualTo(1f));
            Assert.That(block[1], Is.Zero);
            int early = rate / 10;
            int window = rate / 10;
            int late = early + (int)Math.Round(decay * rate);
            double earlyEnergy = Energy(block, early, window);
            Assert.That(earlyEnergy, Is.GreaterThan(0.00001d));
            double drop = 10d * Math.Log10(Energy(block, late, window) / earlyEnergy);
            Assert.That(drop, Is.EqualTo(-60d).Within(5d));

            int reflectionCount = 0;
            for (int i = early; i < early + window; ++i)
            {
                if (0.000001f < Math.Abs(block[i]))
                {
                    ++reflectionCount;
                }
            }

            Assert.That(reflectionCount, Is.GreaterThan(24));
        }

        [Test]
        public void WetLevelScalesTheTailWhileDryAudioPassesUnchanged()
        {
            float[] dry = Impulse(Rate / 2);
            float[] silentWet = (float[])dry.Clone();
            float[] fullWet = (float[])dry.Clone();
            float[] halfWet = (float[])dry.Clone();
            Prepare(1, 0.9f, 0f).Process(silentWet, 0, silentWet.Length, 1);
            Prepare(1, 0.9f, 1f).Process(fullWet, 0, fullWet.Length, 1);
            Prepare(1, 0.9f, 0.5f).Process(halfWet, 0, halfWet.Length, 1);

            Assert.That(silentWet, Is.EqualTo(dry));
            Assert.That(Energy(fullWet, 1, fullWet.Length - 1), Is.Positive);
            int length = dry.Length;
            for (int i = 0; i < length; ++i)
            {
                fullWet[i] = dry[i] + 0.5f * (fullWet[i] - dry[i]);
            }

            Assert.That(halfWet, Is.EqualTo(fullWet));
        }

        [TestCase(4f, 0.25f, 125f, 4f, 0.1f)]
        [TestCase(4f, 0.25f, 8_000f, 1f, 0.15f)]
        [TestCase(4f, 0.25f, 3_000f, 1.77f, 0.05f)]
        [TestCase(10f, 1f, 125f, 10f, 0.1f)]
        [TestCase(10f, 1f, 8_000f, 10f, 0.1f)]
        public void TheLowsAndTheHighsEachTakeTheirOwnTimeToFade(float decay, float ratio, float centerHz, float expected, float tolerance)
        {
            DspReverb effect = new()
            {
                DecaySeconds = decay,
                HighDecayRatio = ratio,
                WetLevel = 1f,
            };
            float[] band = Octave(effect, decay * 1.2f, centerHz);
            Assert.That(AudioMeasure.TryMeasureT60Seconds(band, Rate, out float seconds), Is.True);
            Assert.That(seconds, Is.EqualTo(expected).Within(expected * tolerance));
        }

        [TestCase(500f)]
        [TestCase(3_000f)]
        [TestCase(10_000f)]
        public void TheTailKeepsFadingAtTheCrossover(float crossoverHz)
        {
            DspReverb effect = new()
            {
                DecaySeconds = 4f,
                HighDecayRatio = 0.25f,
                CrossoverHz = crossoverHz,
                WetLevel = 1f,
            };
            const int Window = Rate / 2;
            float[] band = Octave(effect, 4f, crossoverHz);
            double before = Energy(band, 0, Window);
            for (int start = Window; start < band.Length; start += Window)
            {
                double energy = Energy(band, start, Window);
                Assert.That(energy, Is.GreaterThan(0d).And.LessThan(before), $"{start / (float)Rate} s");
                before = energy;
            }
        }

        [TestCase(1f, 3_000f)]
        [TestCase(0.1f, 500f)]
        [TestCase(0.9f, 10_000f)]
        public void ATailEndsInExactSilence(float ratio, float crossoverHz)
        {
            DspReverb effect = new()
            {
                DecaySeconds = DspReverb.MinimumDecaySeconds,
                HighDecayRatio = ratio,
                CrossoverHz = crossoverHz,
                WetLevel = 1f,
            };
            Assert.That(effect.TryPrepare(Rate, 1_024, 1), Is.True);
            float[] tail = Impulse(3 * Rate);
            effect.Process(tail, 0, tail.Length, 1);
            Assert.That(Energy(tail, 1, Rate), Is.GreaterThan(0d));
            Assert.That(Energy(tail, 2 * Rate, Rate), Is.Zero);
        }

        [TestCase(8_000)]
        [TestCase(44_100)]
        [TestCase(96_000)]
        public void AChangeTakesTenMilliseconds(int rate)
        {
            float[] expected = new float[rate];
            Array.Fill(expected, 0.5f);
            float[] actual = (float[])expected.Clone();
            DspReverb steady = new() { WetLevel = 1f };
            DspReverb changed = new() { WetLevel = 0.5f };
            Assert.That(steady.TryPrepare(rate, 1_024, 1), Is.True);
            Assert.That(changed.TryPrepare(rate, 1_024, 1), Is.True);
            steady.Process(expected, 0, rate, 1);
            int change = rate / 4 * 2;
            changed.Process(actual, 0, change, 1);
            changed.WetLevel = 1f;
            changed.Process(actual, change, rate - change, 1);

            int last = change;
            for (int frame = change; frame < rate; ++frame)
            {
                if (actual[frame] != expected[frame])
                {
                    last = frame;
                }
            }

            Assert.That(last - change, Is.EqualTo(rate * 0.01f).Within(2f));
        }

        [Test]
        public void TheSampleRateCapsTheCrossover()
        {
            const int LowRate = 8_000;
            float[] Render(float crossoverHz)
            {
                float[] tail = Impulse(LowRate);
                DspReverb effect = new()
                {
                    HighDecayRatio = 0.25f,
                    CrossoverHz = crossoverHz,
                    WetLevel = 1f,
                };
                Assert.That(effect.TryPrepare(LowRate, 1_024, 1), Is.True);
                effect.Process(tail, 0, tail.Length, 1);
                return tail;
            }

            float[] capped = Render(0.225f * LowRate);
            Assert.That(Render(DspReverb.MaximumCrossoverHz), Is.EqualTo(capped));
            Assert.That(Render(0.22f * LowRate), Is.Not.EqualTo(capped));
        }

        [Test]
        public void AChangeOfTheDecayAfterTheTailEndedBringsBackNoOldSound()
        {
            DspReverb effect = new()
            {
                DecaySeconds = DspReverb.MinimumDecaySeconds,
                HighDecayRatio = 0.5f,
                WetLevel = 1f,
            };
            Assert.That(effect.TryPrepare(Rate, 1_024, 1), Is.True);
            float[] sound = new float[Rate / 5];
            Array.Fill(sound, 0.5f);
            effect.Process(sound, 0, sound.Length, 1);

            // The filters stop here, while the tail is loud.
            effect.HighDecayRatio = 1f;
            float[] tail = new float[3 * Rate];
            effect.Process(tail, 0, tail.Length, 1);
            Assert.That(Energy(tail, 0, Rate), Is.GreaterThan(0.001d));
            Assert.That(Energy(tail, 2 * Rate, Rate), Is.Zero);

            effect.HighDecayRatio = 0.5f;
            float[] silence = new float[Rate / 2];
            effect.Process(silence, 0, silence.Length, 1);
            Assert.That(silence, Is.All.EqualTo(0f));
        }

        [Test]
        public void TheCrossoverWaitsForARatioBelowOne()
        {
            const int Part = Rate / 3;
            DspReverb steady = new() { CrossoverHz = DspReverb.MaximumCrossoverHz, WetLevel = 1f };
            DspReverb changed = new() { CrossoverHz = DspReverb.MinimumCrossoverHz, WetLevel = 1f };
            Assert.That(steady.TryPrepare(Rate, 1_024, 1), Is.True);
            Assert.That(changed.TryPrepare(Rate, 1_024, 1), Is.True);
            float[] expected = Impulse(3 * Part);
            float[] actual = Impulse(3 * Part);
            steady.Process(expected, 0, 2 * Part, 1);
            changed.Process(actual, 0, Part, 1);
            changed.CrossoverHz = DspReverb.MaximumCrossoverHz;
            changed.Process(actual, Part, Part, 1);

            steady.HighDecayRatio = 0.5f;
            changed.HighDecayRatio = 0.5f;
            steady.Process(expected, 2 * Part, Part, 1);
            changed.Process(actual, 2 * Part, Part, 1);
            Assert.That(actual, Is.EqualTo(expected));
        }

        [TestCase(2_400f)]
        [TestCase(3_000f)]
        [TestCase(DspReverb.MaximumCrossoverHz)]
        public void ACrossoverAboveTheReachOfALowSampleRateStillFades(float crossoverHz)
        {
            const int LowRate = 8_000;
            DspReverb effect = new()
            {
                HighDecayRatio = DspReverb.MinimumHighDecayRatio,
                CrossoverHz = crossoverHz,
                WetLevel = 1f,
            };
            Assert.That(effect.TryPrepare(LowRate, 1_024, 1), Is.True);
            float[] tail = Impulse(LowRate * 2);
            effect.Process(tail, 0, tail.Length, 1);
            Assert.That(Energy(tail, 1, LowRate - 1), Is.GreaterThan(0.001d));
            Assert.That(Energy(tail, LowRate, LowRate), Is.LessThan(Energy(tail, 1, LowRate - 1) * 0.001d));
        }

        [Test]
        public void ALiveChangeOfASettingDoesNotClick([ValueSource(nameof(Keys))] string key, [Values] bool rises)
        {
            const float ToneHz = 1_000f;
            const int Change = 24_010;
            DspReverb effect = new()
            {
                DecaySeconds = 1f,
                HighDecayRatio = DspReverb.MinimumHighDecayRatio,
                WetLevel = 1f,
            };
            MoveToEnd(effect, key, !rises);
            Assert.That(effect.TryPrepare(Rate, 1_024, 1), Is.True);
            float[] dry = new float[Rate];
            for (int frame = 0; frame < Rate; ++frame)
            {
                dry[frame] = 0.2f * (float)Math.Sin(2d * Math.PI * ToneHz * frame / Rate);
            }

            float[] output = (float[])dry.Clone();
            effect.Process(output, 0, Change, 1);

            // The second change comes in the middle of the first one, and the third one after the second ends.
            MoveToEnd(effect, key, rises);
            effect.Process(output, Change, 200, 1);
            MoveToEnd(effect, key, !rises);
            effect.Process(output, Change + 200, 4_000, 1);
            MoveToEnd(effect, key, rises);
            effect.Process(output, Change + 4_200, Rate - Change - 4_200, 1);

            // The network holds each sample for two frames, so every second one is its whole output.
            float[] tail = new float[Rate / 2];
            float peak = 0f;
            for (int index = 0, length = tail.Length; index < length; ++index)
            {
                int frame = (2 * index) + 1;
                tail[index] = output[frame] - dry[frame];
                peak = Math.Max(peak, Math.Abs(tail[index]));
            }

            // A click is the only thing here that reaches far above the tone.
            float[] clicks = Filter(tail, Rate / 2, DspFilterMode.HighPass, 6f * ToneHz, DspFilter.DefaultQuality);
            float loudest = 0f;
            for (int index = Change / 2, length = clicks.Length; index < length; ++index)
            {
                loudest = Math.Max(loudest, Math.Abs(clicks[index]));
            }

            Assert.That(peak, Is.GreaterThan(0.02f));
            Assert.That(loudest, Is.LessThan(peak * 0.003f));
        }

        [Test]
        public void FastChangesOfTheFiltersNeverMakeTheTailLouder([Values(1, 7, 32, 480)] int blockFrames)
        {
            const int Window = Rate / 2;
            SfxXoshiro256StarStar random = new(5UL);
            DspReverb effect = new() { DecaySeconds = DspReverb.MaximumDecaySeconds, WetLevel = 1f };
            Assert.That(effect.TryPrepare(Rate, blockFrames, 1), Is.True);
            float[] block = new float[blockFrames];
            double before = double.MaxValue;
            double energy = 0d;
            int next = 2 * Window;
            for (int frame = 0; frame < 8 * Window; frame += blockFrames)
            {
                for (int index = 0; index < blockFrames; ++index)
                {
                    block[index] = frame < Window ? (float)random.NextDouble() - 0.5f : 0f;
                }

                effect.CrossoverHz = random.NextDouble() < 0.5d ? DspReverb.MinimumCrossoverHz : DspReverb.MaximumCrossoverHz;
                effect.HighDecayRatio = random.NextDouble() < 0.5d ? 0.9f : 1f;
                effect.Process(block, 0, blockFrames, 1);
                if (Window + blockFrames <= frame)
                {
                    energy += Energy(block, 0, blockFrames);
                }

                if (next <= frame)
                {
                    Assert.That(energy, Is.GreaterThan(0d).And.LessThan(before), $"{frame / (float)Rate} s");
                    before = energy;
                    energy = 0d;
                    next += Window;
                }
            }
        }

        [TestCase(1, 1)]
        [TestCase(2, 3)]
        [TestCase(2, 257)]
        [TestCase(3, 1_000)]
        public void TheSameLiveChangesGiveTheSameTailAtEveryBlockSizeAndAfterAReset(int channels, int blockFrames)
        {
            // An odd count leaves half a step of the network at the reset.
            const int Frames = 12_001;
            const int ChangeFrames = 301;
            float[] input = new float[Frames * channels];
            SfxXoshiro256StarStar random = new(9UL);
            for (int sample = 0, half = input.Length / 2; sample < half; ++sample)
            {
                input[sample] = (float)random.NextDouble() - 0.5f;
            }

            void Render(DspReverb effect, float[] samples, int size)
            {
                int change = 0;
                for (int frame = 0; frame < Frames; )
                {
                    if (frame == change * ChangeFrames)
                    {
                        // A ramp takes 480 frames, so most changes meet one that is under way. After every fourth one it ends, half the time with an even decay.
                        MoveToEnd(effect, Keys[change % Keys.Length], change % 8 < 4);
                        ++change;
                    }

                    int length = Math.Min(size, Math.Min(Frames, change * ChangeFrames) - frame);
                    effect.Process(samples, frame * channels, length * channels, channels);
                    frame += length;
                }
            }

            DspReverb Make()
            {
                return new DspReverb { HighDecayRatio = 0.3f, WetLevel = 0.7f };
            }

            float[] whole = (float[])input.Clone();
            DspReverb first = Make();
            Assert.That(first.TryPrepare(Rate, Frames, channels), Is.True);
            Render(first, whole, Frames);

            float[] split = (float[])input.Clone();
            DspReverb second = Make();
            Assert.That(second.TryPrepare(Rate, blockFrames, channels), Is.True);
            Render(second, split, blockFrames);
            Assert.That(split, Is.EqualTo(whole));

            // The last change is still under way at the reset.
            DspReverb authored = Make();
            foreach (string key in Keys)
            {
                Assert.That(authored.TryGetParameter(key, out float value), Is.True);
                Assert.That(second.TrySetParameter(key, value), Is.True);
            }

            second.Reset();
            float[] again = (float[])input.Clone();
            Render(second, again, blockFrames);
            Assert.That(again, Is.EqualTo(whole));
        }

        [Test]
        public void AWireMovesEachSettingWhileTheTailPlays([ValueSource(nameof(Keys))] string key)
        {
            float[] Render(bool isWired, int blockFrames)
            {
                DspReverb effect = new() { HighDecayRatio = 0.5f, WetLevel = 0.5f };
                DspChain room = new();
                room.Add(effect);
                DspLfo lfo = new() { Waveform = DspLfoWaveform.Sine, FrequencyHz = 5f };
                DspGraph graph = new();
                Assert.That(graph.TryAddSource(new DspNoise { Gain = 0.3f }, "noise", out int noise), Is.True);
                Assert.That(graph.TryAddNode(room, "room", out int output), Is.True);
                Assert.That(graph.TryAddEdge(noise, output), Is.True);
                if (isWired)
                {
                    Assert.That(graph.TryAddSource(lfo, "lfo", out int wave), Is.True);
                    Assert.That(effect.TryGetParameterDescriptor(key, out DspParameterDescriptor setting), Is.True);
                    float half = (setting.MaximumValue - setting.MinimumValue) * 0.5f;
                    Assert.That(graph.TryAddModulationEdge(wave, output, key, half, setting.MinimumValue + half), Is.True);
                }

                float[] rendered = new float[Rate / 2];
                DspRenderer renderer = new();
                Assert.That(renderer.TryPrepare(graph, Rate, blockFrames, 1, 42UL, rendered.Length, out string error), Is.True, error);
                Assert.That(renderer.Render(rendered.Length, rendered, 0), Is.EqualTo(rendered.Length));
                return rendered;
            }

            float[] wired = Render(true, 256);
            Assert.That(wired, Is.Not.EqualTo(Render(false, 256)));
            Assert.That(Render(true, 113), Is.EqualTo(wired));
        }

        [Test]
        public void ChangingEverySettingInEachBlockDoesNotAllocate()
        {
            const int BlockFrames = 256;
            DspReverb effect = Prepare(2);
            float[] block = new float[BlockFrames * 2];
            float ratio = DspReverb.MinimumHighDecayRatio;
            int refused = 0;
            Action render = () =>
            {
                ratio = 1.1f - ratio;
                block[0] = 1f;
                refused += effect.TrySetParameter("decaySeconds", 1f + ratio) ? 0 : 1;
                refused += effect.TrySetParameter("highDecayRatio", ratio) ? 0 : 1;
                refused += effect.TrySetParameter("crossoverHz", 5_000f * ratio) ? 0 : 1;
                refused += effect.TrySetParameter("wetLevel", ratio) ? 0 : 1;
                effect.Process(block, 0, block.Length, 2);
            };
            render();
            render();
            AllocationCounter.AssertNoAllocations(render, 256, "A block after a change of each setting");
            Assert.That(refused, Is.Zero);
        }

        [Test]
        public void ARoomAtZeroLevelFillsUntilTheLevelRises()
        {
            DspReverb effect = Prepare(1, wetLevel: 0f);
            float[] silent = Impulse(Rate / 5);
            effect.Process(silent, 0, silent.Length, 1);
            Assert.That(silent, Is.EqualTo(Impulse(Rate / 5)));

            effect.WetLevel = 1f;
            float[] tail = new float[Rate / 5];
            effect.Process(tail, 0, tail.Length, 1);
            Assert.That(Energy(tail, 0, tail.Length), Is.GreaterThan(0.001d));
        }

        [Test]
        public void PreparingAgainAppliesTheSettingsAtOnceAndDiscardsTheOldTail()
        {
            DspReverb effect = Prepare(1);
            float[] first = Impulse(Rate / 5);
            effect.Process(first, 0, first.Length, 1);
            Assert.That(Energy(first, 1, first.Length - 1), Is.Positive);

            effect.HighDecayRatio = 0.5f;
            effect.WetLevel = 0.5f;
            Assert.That(effect.TryPrepare(Rate, 1_024, 1), Is.True);
            float[] silence = new float[Rate / 5];
            effect.Process(silence, 0, silence.Length, 1);
            Assert.That(silence, Is.All.EqualTo(0f));

            Assert.That(effect.TryPrepare(Rate, 1_024, 1), Is.True);
            DspReverb fresh = new() { HighDecayRatio = 0.5f, WetLevel = 0.5f };
            Assert.That(fresh.TryPrepare(Rate, 1_024, 1), Is.True);
            float[] actual = Impulse(Rate / 5);
            float[] expected = Impulse(Rate / 5);
            effect.Process(actual, 0, actual.Length, 1);
            fresh.Process(expected, 0, expected.Length, 1);
            Assert.That(actual, Is.EqualTo(expected));
        }

        [Test]
        public void TheWetPathRejectsTheHighestFrequencyWhileTheDryPathKeepsIt()
        {
            // At Nyquist, each pair contains equal and opposite samples.
            const int Length = Rate / 5;
            float[] input = new float[Length];
            for (int frame = 0; frame < Length; ++frame)
            {
                input[frame] = frame % 2 == 0 ? 1f : -1f;
            }

            float[] output = (float[])input.Clone();
            Prepare(1).Process(output, 0, Length, 1);
            Assert.That(output, Is.EqualTo(input));
        }

        [TestCase(2, 1, TestName = "Single-frame stereo blocks preserve both halves of a pair")]
        [TestCase(2, 257)]
        [TestCase(8, 257)]
        public void ChannelsMatchMonoAndSplitBlocksMatchWholeBlocks(int channels, int blockFrames)
        {
            const int Frames = 9923;
            float[] whole = new float[Frames * channels];
            float[] mono = Impulse(Frames);
            float[] split = new float[whole.Length + 2];
            whole[channels - 1] = 1f;
            Array.Copy(whole, 0, split, 1, whole.Length);
            split[0] = -1f;
            split[split.Length - 1] = -1f;

            Prepare(1).Process(mono, 0, mono.Length, 1);
            Prepare(channels).Process(whole, 0, whole.Length, channels);
            DspReverb effect = Prepare(channels);
            for (int frame = 0; frame < Frames; frame += blockFrames)
            {
                int length = Math.Min(blockFrames, Frames - frame);
                effect.Process(split, 1 + frame * channels, length * channels, channels);
            }

            Assert.That(split[0], Is.EqualTo(-1f));
            Assert.That(split[split.Length - 1], Is.EqualTo(-1f));
            for (int frame = 0; frame < Frames; ++frame)
            {
                int start = frame * channels;
                for (int channel = 0; channel < channels; ++channel)
                {
                    float expected = channel == channels - 1 ? mono[frame] : 0f;
                    Assert.That(whole[start + channel], Is.EqualTo(expected));
                    Assert.That(split[start + channel + 1], Is.EqualTo(expected));
                }
            }
        }

        [Test]
        public void InvalidBuffersLeaveTheTailIntactAndResetClearsIt()
        {
            float[] impulse = Impulse(4001);
            DspReverb effect = Prepare(1);
            DspReverb reference = Prepare(1);
            float[] first = (float[])impulse.Clone();
            effect.Process(first, 0, first.Length, 1);
            reference.Process(impulse, 0, impulse.Length, 1);

            float[] rejected = { 1f, 2f, 3f };
            effect.Process(null, 0, 3, 1);
            effect.Process(rejected, 0, 2, 2);
            effect.Process(rejected, -1, 3, 1);
            effect.Process(rejected, 1, int.MaxValue, 1);
            effect.Process(rejected, 0, -1, 1);
            Assert.That(rejected, Is.EqualTo(new[] { 1f, 2f, 3f }));

            float[] tail = new float[3_000];
            float[] expected = new float[tail.Length];
            effect.Process(tail, 0, tail.Length, 1);
            reference.Process(expected, 0, expected.Length, 1);
            Assert.That(Energy(expected, 0, expected.Length), Is.Positive);
            Assert.That(tail, Is.EqualTo(expected));

            effect.Reset();
            Array.Clear(tail, 0, tail.Length);
            effect.Process(tail, 0, tail.Length, 1);
            Assert.That(tail, Is.All.EqualTo(0f));
        }
    }
}
