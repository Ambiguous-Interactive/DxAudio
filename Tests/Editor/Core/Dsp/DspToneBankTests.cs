namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using NUnit.Framework;

    /// <summary>Tuning, level, drift and determinism tests for <see cref="DspToneBank"/>. Runs on plain .NET and Unity EditMode.</summary>
    public sealed class DspToneBankTests
    {
        private const int SampleRate = 48_000;
        private const int BlockFrames = 512;

        private static IEnumerable<TestCaseData> RefusedToneCases()
        {
            DspTone tonic = new(1f, 1f);
            const int tooMany = DspToneBank.MaximumTones + 1;
            DspTone[] oneTooMany = new DspTone[tooMany];
            Array.Fill(oneTooMany, tonic);

            yield return new TestCaseData(null, 1).SetName("ToneBank.Refuses.NullArray");
            yield return new TestCaseData(new DspTone[] { tonic }, 0).SetName("ToneBank.Refuses.NoTones");
            yield return new TestCaseData(new DspTone[] { tonic }, 2).SetName("ToneBank.Refuses.CountPastTheArray");
            yield return new TestCaseData(oneTooMany, tooMany).SetName("ToneBank.Refuses.OneToneTooMany");
            yield return new TestCaseData(new DspTone[] { tonic, new DspTone() }, 2).SetName("ToneBank.Refuses.UnsetTone");
            yield return new TestCaseData(new DspTone[] { tonic, new DspTone(-1f, 1f) }, 2).SetName("ToneBank.Refuses.NegativeRatio");
            yield return new TestCaseData(new DspTone[] { tonic, new DspTone(float.NaN, 1f) }, 2).SetName("ToneBank.Refuses.NanRatio");
            yield return new TestCaseData(new DspTone[] { tonic, new DspTone(2f, -0.1f) }, 2).SetName("ToneBank.Refuses.NegativeAmplitude");
            yield return new TestCaseData(new DspTone[] { tonic, new DspTone(2f, float.PositiveInfinity) }, 2).SetName("ToneBank.Refuses.InfiniteAmplitude");
            yield return new TestCaseData(new DspTone[] { new DspTone(1f, 0f), new DspTone(2f, 0f) }, 2).SetName("ToneBank.Refuses.AllSilent");
        }

        private static DspToneBank Bank(params DspTone[] tones)
        {
            DspToneBank bank = new();
            Assert.That(bank.TrySetTones(tones, tones.Length), Is.True);
            return bank;
        }

        /// <summary>A bank of copies of one tone, spread evenly over 12 cents to each side.</summary>
        private static DspToneBank Unison(DspWaveform waveform, int count)
        {
            DspTone[] tones = new DspTone[count];
            Array.Fill(tones, new DspTone(1f, 1f));
            DspToneBank bank = Bank(tones);
            bank.Waveform = waveform;
            bank.DetuneCents = 12f;
            return bank;
        }

        private static DspToneBank FullBank()
        {
            DspTone[] tones = new DspTone[DspToneBank.MaximumTones];
            for (int index = 0; index < DspToneBank.MaximumTones; ++index)
            {
                tones[index] = new DspTone(index + 1f, 1f / (index + 1f));
            }

            return Bank(tones);
        }

        private static DspToneBank DriftingPair(float detuneCents, DspWaveform waveform = DspWaveform.Sine)
        {
            DspToneBank bank = Bank(new DspTone(1f, 1f), new DspTone(1f, 1f));
            bank.Waveform = waveform;
            bank.DetuneCents = detuneCents;
            bank.DriftDepth = 1f;
            bank.DriftSeconds = DspToneBank.MinimumDriftSeconds;
            return bank;
        }

        private static float[] Render(DspSource source, int frames, int blockFrames = BlockFrames, int channels = 1)
        {
            float[] output = new float[frames * channels];
            for (int frame = 0; frame < frames; frame += blockFrames)
            {
                source.Process(output, frame * channels, Math.Min(blockFrames, frames - frame) * channels, channels);
            }

            return output;
        }

        /// <summary>The next <paramref name="frames"/> frames of a bank that plays in stereo.</summary>
        private static (float[] Left, float[] Right) RenderSides(DspToneBank bank, int frames)
        {
            float[] samples = Render(bank, frames, BlockFrames, 2);
            return (Side(samples, 0), Side(samples, 1));
        }

        private static float[] Side(float[] stereo, int channel)
        {
            int frames = stereo.Length / 2;
            float[] side = new float[frames];
            for (int frame = 0; frame < frames; ++frame)
            {
                side[frame] = stereo[(frame * 2) + channel];
            }

            return side;
        }

        private static float Peak(float[] samples, int start, int count)
        {
            return AudioMeasure.MeasureLevel(samples, start, count).Peak;
        }

        private static double LevelDecibels(float[] samples, int start, int count)
        {
            return 20d * Math.Log10(AudioMeasure.MeasureLevel(samples, start, count).Rms);
        }

        /// <summary>The mean level of a stack: tones with unrelated phases add their power, and the bank divides each by the count.</summary>
        private static double StackLevelDecibels(DspWaveform waveform, int count)
        {
            DspToneBank one = Unison(waveform, 1);
            Assert.That(one.TryPrepare(SampleRate, BlockFrames, 1), Is.True);
            return LevelDecibels(Render(one, SampleRate), 0, SampleRate) - (10d * Math.Log10(count));
        }

        /// <summary>What a mono speaker, or a cue in 3D, plays of a wide bank.</summary>
        private static float[] MonoMix(float[] left, float[] right)
        {
            int frames = left.Length;
            float[] mix = new float[frames];
            for (int frame = 0; frame < frames; ++frame)
            {
                mix[frame] = 0.5f * (left[frame] + right[frame]);
            }

            return mix;
        }

        /// <summary>The energy within 50 Hz of <paramref name="noteHz"/> in the first 50 ms.</summary>
        private static double StartEnergy(DspToneBank bank, float noteHz)
        {
            Assert.That(bank.TryPrepare(SampleRate, BlockFrames, 1), Is.True);
            float[] samples = Render(bank, SampleRate / 20);
            Assert.That(AudioMeasure.TryMeasureBandEnergyFraction(samples, SampleRate, noteHz - 50f, noteHz + 50f, out float fraction), Is.True);
            double rms = AudioMeasure.MeasureLevel(samples, 0, samples.Length).Rms;
            return fraction * rms * rms;
        }

        private static float LargestDifference(float[] first, float[] second)
        {
            float largest = 0f;
            int count = Math.Min(first.Length, second.Length);
            for (int index = 0; index < count; ++index)
            {
                largest = Math.Max(largest, Math.Abs(first[index] - second[index]));
            }

            return largest;
        }

        private static float[] Difference(float[] first, float[] second)
        {
            int count = first.Length;
            float[] difference = new float[count];
            for (int index = 0; index < count; ++index)
            {
                difference[index] = first[index] - second[index];
            }

            return difference;
        }

        /// <summary>The peak of each window in turn, which follows the level of a tone that has a whole cycle in each.</summary>
        private static float[] Swell(float[] samples, int windowFrames)
        {
            int windows = samples.Length / windowFrames;
            float[] peaks = new float[windows];
            for (int window = 0; window < windows; ++window)
            {
                peaks[window] = Peak(samples, window * windowFrames, windowFrames);
            }

            return peaks;
        }

        private static float LargestStep(float[] samples, int start, int count)
        {
            float largest = 0f;
            for (int index = start + 1; index < start + count; ++index)
            {
                largest = Math.Max(largest, Math.Abs(samples[index] - samples[index - 1]));
            }

            return largest;
        }

        [Test]
        public void OneToneMatchesTheOscillator(
            [Values(DspWaveform.Saw, DspWaveform.Square, DspWaveform.Triangle, DspWaveform.Pulse, DspWaveform.Sine)] DspWaveform waveform,
            [Values(55f, 440f, 7_993f)] float frequencyHz
        )
        {
            DspToneBank bank = Bank(new DspTone(1f, 0.3f));
            bank.Waveform = waveform;
            bank.BaseFrequencyHz = frequencyHz;
            bank.PulseWidth = 0.2f;
            DspPolyBlepOscillator oscillator = new()
            {
                Waveform = waveform,
                FrequencyHz = frequencyHz,
                PulseWidth = 0.2f,
            };
            Assert.That(bank.TryPrepare(SampleRate, BlockFrames, 1), Is.True);
            Assert.That(oscillator.TryPrepare(SampleRate, BlockFrames, 1), Is.True);

            const int frames = SampleRate * 10;
            Assert.That(LargestDifference(Render(bank, frames), Render(oscillator, frames)), Is.LessThan(1e-5f));
            Assert.That(bank.LatencySamples, Is.EqualTo(oscillator.LatencySamples));
        }

        [TestCase(DspWaveform.Saw, 7)]
        [TestCase(DspWaveform.Square, 16)]
        [TestCase(DspWaveform.Triangle, 3)]
        [TestCase(DspWaveform.Sine, 2)]
        [TestCase(DspWaveform.Sine, 7)]
        [TestCase(DspWaveform.Sine, 64)]
        public void ADetunedStackStartsAsLoudAsItGoesOn(DspWaveform waveform, int count)
        {
            DspToneBank bank = Unison(waveform, count);
            const int startFrames = SampleRate / 20;
            double expected = StackLevelDecibels(waveform, count);
            foreach (float stereoWidth in new float[] { 0f, 1f })
            {
                bank.StereoWidth = stereoWidth;
                for (ulong seed = 0UL; seed < 40UL; ++seed)
                {
                    bank.SetSeed(seed);
                    Assert.That(bank.TryPrepare(SampleRate, BlockFrames, 2), Is.True);
                    (float[] left, float[] right) = RenderSides(bank, bank.LatencySamples + startFrames);
                    foreach (float[] side in new float[][] { left, right })
                    {
                        double start = LevelDecibels(side, bank.LatencySamples, startFrames) - expected;
                        Assert.That(start, Is.InRange(-3.5d, 3d), $"width {stereoWidth}, seed {seed}: equal phases start {10d * Math.Log10(count):0.#} dB too loud");
                    }
                }
            }
        }

        [TestCase(DspWaveform.Saw, 7, 3.5d, 220f)]
        [TestCase(DspWaveform.Sine, 5, 25d, 40f)]
        [TestCase(DspWaveform.Triangle, 4, 49d, 30f)]
        public void AStackDetunedByItsRatiosStartsAsLoudAsItGoesOn(DspWaveform waveform, int count, double centsApart, float baseFrequencyHz)
        {
            // The outer tones can be more than half a semitone apart, and the tones are not in the order of their pitch.
            DspTone[] tones = new DspTone[count];
            for (int index = 0; index < count; ++index)
            {
                double cents = centsApart * ((index * 3 % count) - (0.5d * (count - 1)));
                tones[index] = new DspTone((float)Math.Pow(2d, cents / 1_200d), 1f);
            }

            DspToneBank bank = Bank(tones);
            bank.Waveform = waveform;
            bank.BaseFrequencyHz = baseFrequencyHz;
            const int startFrames = SampleRate / 20;
            double expected = StackLevelDecibels(waveform, count);
            for (ulong seed = 0UL; seed < 40UL; ++seed)
            {
                bank.SetSeed(seed);
                Assert.That(bank.TryPrepare(SampleRate, BlockFrames, 1), Is.True);
                double start = LevelDecibels(Render(bank, bank.LatencySamples + startFrames), bank.LatencySamples, startFrames);
                Assert.That(start - expected, Is.InRange(-3d, 3d), $"seed {seed}: equal phases start {10d * Math.Log10(count):0.#} dB too loud");
            }
        }

        [TestCase(DspWaveform.Square, new float[] { 0.25f, 1f, 1f, 0.25f })]
        [TestCase(DspWaveform.Triangle, new float[] { 1f, 0.3f, 0.3f, 0.3f, 0.3f, 0.3f, 1f })]
        [TestCase(DspWaveform.Saw, new float[] { 0.3f, 0.5f, 0.7f, 1f, 0.7f, 0.5f, 0.3f })]
        [TestCase(DspWaveform.Sine, new float[] { 1f, 0.1f, 0.1f, 1f })]
        public void AStackOfUnequalLevelsStartsAsLoudAsItGoesOn(DspWaveform waveform, float[] amplitudes)
        {
            int count = amplitudes.Length;
            DspTone[] tones = new DspTone[count];
            double sum = 0d;
            double power = 0d;
            for (int index = 0; index < count; ++index)
            {
                tones[index] = new DspTone(1f, amplitudes[index]);
                sum += amplitudes[index];
                power += amplitudes[index] * amplitudes[index];
            }

            // Without detuning nothing beats, so the level at the start is the work of the phases alone.
            DspToneBank bank = Bank(tones);
            bank.Waveform = waveform;
            const int startFrames = SampleRate / 20;
            double expected = StackLevelDecibels(waveform, 1) + (10d * Math.Log10(power / (sum * sum)));
            for (ulong seed = 0UL; seed < 40UL; ++seed)
            {
                bank.SetSeed(seed);
                Assert.That(bank.TryPrepare(SampleRate, BlockFrames, 1), Is.True);
                double start = LevelDecibels(Render(bank, bank.LatencySamples + startFrames), bank.LatencySamples, startFrames);
                Assert.That(start - expected, Is.InRange(-1.5d, 0.5d), $"seed {seed}: two loud tones half a cycle apart cancel");
            }
        }

        [Test]
        public void AChordOfSineStacksStartsWithoutAClick([Values(0f, 1f)] float driftDepth)
        {
            const int count = 15;
            DspTone[] tones = new DspTone[count];
            for (int index = 0; index < count; ++index)
            {
                tones[index] = new DspTone(1f + (0.5f * (index % 3)), 1f / (1 + index));
            }

            DspToneBank bank = Bank(tones);
            bank.DetuneCents = 12f;
            bank.DriftDepth = driftDepth;
            for (ulong seed = 0UL; seed < 40UL; ++seed)
            {
                bank.SetSeed(seed);
                Assert.That(bank.TryPrepare(SampleRate, BlockFrames, 1), Is.True);
                float[] samples = Render(bank, SampleRate / 100);

                Assert.That(Peak(samples, 0, samples.Length), Is.GreaterThan(0.02f));
                Assert.That(Math.Abs(samples[0]), Is.LessThan(1e-6f), $"seed {seed}: spread phases must still add up to zero");
            }
        }

        [Test]
        public void AWideChordOfSineStacksStartsWithoutAClickOnEitherSide()
        {
            DspTone[] tones = new DspTone[15];
            for (int index = 0; index < 15; ++index)
            {
                tones[index] = new DspTone(1f + (0.5f * (index % 3)), 1f / (1 + index));
            }

            DspToneBank bank = Bank(tones);
            bank.DetuneCents = 12f;
            bank.StereoWidth = 1f;
            for (ulong seed = 0UL; seed < 40UL; ++seed)
            {
                bank.SetSeed(seed);
                Assert.That(bank.TryPrepare(SampleRate, BlockFrames, 2), Is.True);
                (float[] left, float[] right) = RenderSides(bank, SampleRate / 10);

                Assert.That(LargestDifference(left, right), Is.GreaterThan(0.05f));
                Assert.That(Math.Max(Math.Abs(left[0]), Math.Abs(right[0])), Is.LessThan(1e-6f), $"seed {seed}: the phases add up to zero only for both sides together");
            }
        }

        [TestCase(1, 1f, 7)]
        [TestCase(2, 0f, 7)]
        [TestCase(2, 1f, 1)]
        [TestCase(4, 1f, 7)]
        public void OnlyAStereoOutputOfSeveralTonesCanBeWide(int channels, float stereoWidth, int count)
        {
            foreach (DspWaveform waveform in new DspWaveform[] { DspWaveform.Sine, DspWaveform.Saw })
            {
                DspToneBank mono = Unison(waveform, count);
                DspToneBank bank = Unison(waveform, count);
                bank.StereoWidth = stereoWidth;
                Assert.That(mono.TryPrepare(SampleRate, BlockFrames, 1), Is.True);
                Assert.That(bank.TryPrepare(SampleRate, BlockFrames, channels), Is.True);
                float[] expected = Render(mono, SampleRate);
                float[] actual = Render(bank, SampleRate, BlockFrames, channels);

                int differences = 0;
                int length = actual.Length;
                for (int index = 0; index < length; ++index)
                {
                    differences += actual[index] == expected[index / channels] ? 0 : 1;
                }

                Assert.That(differences, Is.EqualTo(0), $"{waveform}");
            }
        }

        [TestCase(DspWaveform.Sine)]
        [TestCase(DspWaveform.Saw)]
        public void AtFullWidthTwoEqualTonesPlayOnOppositeSides(DspWaveform waveform)
        {
            // The higher tone is listed first, and the lower one still goes to the left.
            DspToneBank bank = Bank(new DspTone(1.5f, 1f), new DspTone(1f, 1f));
            bank.Waveform = waveform;
            bank.StereoWidth = 1f;
            Assert.That(bank.TryPrepare(SampleRate, BlockFrames, 2), Is.True);
            (float[] left, float[] right) = RenderSides(bank, SampleRate);

            foreach ((float[] side, float frequencyHz) in new (float[], float)[] { (left, 220f), (right, 330f) })
            {
                // On both sides together a tone has the power of half of the gain. On one side it has it all.
                DspPolyBlepOscillator alone = new()
                {
                    Waveform = waveform,
                    FrequencyHz = frequencyHz,
                    Gain = (float)Math.Sqrt(0.5d),
                };
                Assert.That(alone.TryPrepare(SampleRate, BlockFrames, 1), Is.True);
                float[] expected = Render(alone, SampleRate);

                // The tones move apart during the first 10 ms.
                const int apart = SampleRate / 50;
                Assert.That(LargestDifference(side.AsSpan(apart).ToArray(), expected.AsSpan(apart).ToArray()), Is.LessThan(1e-5f), $"{frequencyHz} Hz");
            }
        }

        [TestCase(DspWaveform.Sine, 12f, 0f, new float[] { 1f, 1.5f, 2.25f }, new float[] { 1f, 0.5f, 0.25f })]
        [TestCase(DspWaveform.Triangle, 12f, 0f, new float[] { 2f, 1f }, new float[] { 0.1f, 1f })]
        [TestCase(DspWaveform.Square, 12f, 0f, new float[] { 1f, 1f, 1f, 1f, 1f }, new float[] { 0.2f, 0.4f, 1f, 0.6f, 0.2f })]
        [TestCase(DspWaveform.Saw, 12f, 0f, new float[] { 1f, 1f, 1f, 1f, 1f, 1f, 1f }, new float[] { 1f, 1f, 1f, 1f, 1f, 1f, 1f })]
        [TestCase(DspWaveform.Saw, 0f, 0f, new float[] { 1f, 1f, 1f, 1f, 1f, 1f, 1f }, new float[] { 1f, 1f, 1f, 1f, 1f, 1f, 1f })]
        [TestCase(DspWaveform.Sine, 0f, 0f, new float[] { 1f, 1f, 1f, 1f, 1f }, new float[] { 1f, 0.2f, 0.3f, 0.9f, 0.6f })]
        [TestCase(DspWaveform.Sine, 0f, 1f, new float[] { 1f, 1.5f }, new float[] { 1f, 1f })]
        [TestCase(DspWaveform.Saw, 12f, 1f, new float[] { 1f, 1f, 1f, 1f, 1f, 1f, 1f }, new float[] { 1f, 1f, 1f, 1f, 1f, 1f, 1f })]
        public void AWidthKeepsBothSidesAsLoudAsTheCenter(DspWaveform waveform, float detuneCents, float driftDepth, float[] ratios, float[] amplitudes)
        {
            int count = ratios.Length;
            DspTone[] tones = new DspTone[count];
            for (int index = 0; index < count; ++index)
            {
                tones[index] = new DspTone(ratios[index], amplitudes[index]);
            }

            DspToneBank bank = Bank(tones);
            bank.Waveform = waveform;
            bank.DetuneCents = detuneCents;
            bank.DriftDepth = driftDepth;
            const int frames = SampleRate * 10;
            Assert.That(bank.TryPrepare(SampleRate, BlockFrames, 2), Is.True);
            double center = LevelDecibels(RenderSides(bank, frames).Left, 0, frames);
            foreach (float stereoWidth in new float[] { 0.5f, 1f })
            {
                bank.StereoWidth = stereoWidth;
                bank.Reset();
                (float[] left, float[] right) = RenderSides(bank, frames);
                double leftLevel = LevelDecibels(left, 0, frames);
                double rightLevel = LevelDecibels(right, 0, frames);

                Assert.That(LevelDecibels(Difference(left, right), 0, frames) - center, Is.GreaterThan(-30d), $"width {stereoWidth}: the sides must differ");
                Assert.That(leftLevel - rightLevel, Is.InRange(-0.5d, 0.5d), $"width {stereoWidth}: the sides must be equally loud");
                Assert.That(leftLevel - center, Is.InRange(-1.2d, 0.5d), $"width {stereoWidth}: a width must not change the loudness");
            }
        }

        [Test]
        public void AWideBankWithNoToneInTheBandIsSilentUntilOneReturns()
        {
            DspToneBank bank = Bank(new DspTone(0.001f, 1f), new DspTone(0.002f, 1f));
            bank.StereoWidth = 1f;
            Assert.That(bank.TryPrepare(SampleRate, BlockFrames, 2), Is.True);
            Assert.That(Render(bank, SampleRate / 10, BlockFrames, 2), Is.All.EqualTo(0f));

            bank.BaseFrequencyHz = DspToneBank.MaximumBaseFrequencyHz;
            AudioLevelSummary level = AudioMeasure.MeasureLevel(Render(bank, SampleRate, BlockFrames, 2));

            Assert.That(level.HasNonFinite, Is.False);
            Assert.That(level.Peak, Is.GreaterThan(0.3f));
        }

        [Test]
        public void SinesLeaveNothingOldInTheFilters()
        {
            DspToneBank bank = Unison(DspWaveform.Triangle, 7);
            bank.StereoWidth = 1f;
            Assert.That(bank.TryPrepare(SampleRate, BlockFrames, 2), Is.True);
            (float[] left, float[] right) = RenderSides(bank, SampleRate / 10);
            Assert.That(Math.Max(Peak(left, 0, left.Length), Peak(right, 0, right.Length)), Is.GreaterThan(0.3f));

            bank.Waveform = DspWaveform.Sine;
            Render(bank, SampleRate / 10, BlockFrames, 2);
            bank.Waveform = DspWaveform.Triangle;
            (left, right) = RenderSides(bank, 1);

            // An empty filter takes 8 samples to pass on its first input.
            Assert.That(Math.Abs(left[0] + right[0]), Is.LessThan(1e-3f), "the average of the channels");
            Assert.That(Math.Abs(left[0] - right[0]), Is.LessThan(1e-3f), "the difference of the channels");
        }

        [Test]
        public void EachNoteOfAWideChordStaysInTheCenter()
        {
            // Without detuning nothing beats, so a short render shows the place of each note.
            DspToneBank bank = Bank(new DspTone(1f, 1f), new DspTone(2.5f, 1f), new DspTone(4f, 1f), new DspTone(1f, 1f), new DspTone(2.5f, 1f), new DspTone(4f, 1f));
            bank.StereoWidth = 1f;
            Assert.That(bank.TryPrepare(SampleRate, BlockFrames, 2), Is.True);
            (float[] left, float[] right) = RenderSides(bank, SampleRate);
            double leftPower = Math.Pow(10d, LevelDecibels(left, 0, SampleRate) / 10d);
            double rightPower = Math.Pow(10d, LevelDecibels(right, 0, SampleRate) / 10d);

            Assert.That(LargestDifference(left, right), Is.GreaterThan(0.1f));
            foreach (float noteHz in new float[] { 220f, 550f, 880f })
            {
                Assert.That(AudioMeasure.TryMeasureBandEnergyFraction(left, SampleRate, noteHz - 50f, noteHz + 50f, out float leftFraction), Is.True);
                Assert.That(AudioMeasure.TryMeasureBandEnergyFraction(right, SampleRate, noteHz - 50f, noteHz + 50f, out float rightFraction), Is.True);
                Assert.That(10d * Math.Log10(leftFraction * leftPower / (rightFraction * rightPower)), Is.InRange(-0.5d, 0.5d), $"{noteHz} Hz");
            }
        }

        [Test]
        public void NoWidthPeaksAboveOneTone([Values(0.25f, 0.5f, 1f)] float stereoWidth)
        {
            // The tones of a pair meet twice a second, so each peak holds the whole level of both.
            DspToneBank loudLeft = Bank(new DspTone(1f, 1f), new DspTone(1.01f, 0.5f));
            DspToneBank loudRight = Bank(new DspTone(1f, 0.5f), new DspTone(1.01f, 1f));
            DspToneBank full = FullBank();
            full.BaseFrequencyHz = 110f;
            foreach (DspToneBank bank in new DspToneBank[] { loudLeft, loudRight, full })
            {
                bank.StereoWidth = stereoWidth;
                Assert.That(bank.TryPrepare(SampleRate, BlockFrames, 2), Is.True);
                (float[] left, float[] right) = RenderSides(bank, SampleRate * 4);

                Assert.That(Peak(left, 0, left.Length), Is.InRange(0.25f, 1f), $"{bank.ToneCount} tones, left");
                Assert.That(Peak(right, 0, right.Length), Is.InRange(0.25f, 1f), $"{bank.ToneCount} tones, right");
            }
        }

        [TestCase(DspWaveform.Sine)]
        [TestCase(DspWaveform.Triangle)]
        public void AWidthChangesDuringPlaybackWithoutAClick(DspWaveform waveform)
        {
            DspToneBank changed = Unison(waveform, 7);
            DspToneBank center = Unison(waveform, 7);
            foreach (DspToneBank bank in new DspToneBank[] { changed, center })
            {
                bank.BaseFrequencyHz = 101f;
                Assert.That(bank.TryPrepare(SampleRate, BlockFrames, 2), Is.True);
            }

            // The change is in the middle of a 10 ms segment, and one tone alone is the steepest that the stack can be.
            DspToneBank one = Unison(waveform, 1);
            one.BaseFrequencyHz = 101f;
            Assert.That(one.TryPrepare(SampleRate, BlockFrames, 1), Is.True);
            float steepest = LargestStep(Render(one, SampleRate), SampleRate / 100, SampleRate / 2);
            const int frames = (SampleRate / 10) + 100;
            (float[] left, float[] right) = RenderSides(changed, frames);
            Render(center, frames, BlockFrames, 2);
            foreach (float stereoWidth in new float[] { 1f, 0f })
            {
                (float lastLeft, float lastRight) = (left[frames - 1], right[frames - 1]);
                Assert.That(changed.TrySetParameter("stereoWidth", stereoWidth), Is.True);
                (left, right) = RenderSides(changed, frames);
                (float[] centerLeft, float[] _) = RenderSides(center, frames);

                Assert.That(Math.Abs(left[0] - lastLeft), Is.LessThan(steepest), $"width {stereoWidth}: a step at the change, left");
                Assert.That(Math.Abs(right[0] - lastRight), Is.LessThan(steepest), $"width {stereoWidth}: a step at the change, right");
                Assert.That(LargestStep(left, 0, frames), Is.LessThan(steepest), $"width {stereoWidth}: left");
                Assert.That(LargestStep(right, 0, frames), Is.LessThan(steepest), $"width {stereoWidth}: right");

                if (stereoWidth == 0f)
                {
                    // The fade ends one whole segment after the next segment starts.
                    const int segmentFrames = SampleRate / 100;
                    const int fadeEnd = (2 * segmentFrames) - (2 * frames % segmentFrames);
                    Assert.That(LargestStep(Difference(left, right), fadeEnd - 10, 40), Is.LessThan(0.002f), "the filter plays out the end of the fade");
                }

                // 30 ms later the change is over: at a width of 0 the bank is back to the bits of one that never was wide.
                const int settled = SampleRate * 3 / 100;
                float[] rest = left.AsSpan(settled).ToArray();
                Assert.That(LargestDifference(rest, right.AsSpan(settled).ToArray()), stereoWidth == 0f ? Is.EqualTo(0f) : Is.GreaterThan(0.1f));
                Assert.That(LargestDifference(rest, centerLeft.AsSpan(settled).ToArray()), stereoWidth == 0f ? Is.EqualTo(0f) : Is.GreaterThan(0.05f));
            }
        }

        [Test]
        public void EveryNoteOfAChordOfStacksIsThereFromTheStart()
        {
            const int count = 14;
            DspTone[] tones = new DspTone[count];
            for (int index = 0; index < count; ++index)
            {
                tones[index] = new DspTone(index % 2 == 0 ? 1f : 2.5f, 1f);
            }

            DspToneBank one = Bank(tones[0], tones[1]);
            DspToneBank stacks = Bank(tones);
            foreach (DspToneBank bank in new DspToneBank[] { one, stacks })
            {
                bank.Waveform = DspWaveform.Saw;
            }

            // Without detuning nothing beats, so the level at the start is the work of the phases alone.
            for (ulong seed = 0UL; seed < 40UL; ++seed)
            {
                stacks.SetSeed(seed);
                foreach (float noteHz in new float[] { 220f, 550f })
                {
                    double start = StartEnergy(stacks, noteHz) * 7d / StartEnergy(one, noteHz);
                    Assert.That(10d * Math.Log10(start), Is.InRange(-0.5d, 0.5d), $"seed {seed}, {noteHz} Hz: phases spread over both notes can cancel one");
                }
            }
        }

        [TestCase(DspWaveform.Saw, 1.0595f)]
        [TestCase(DspWaveform.Sine, 1.0595f)]
        [TestCase(DspWaveform.Sine, 1.0295f)]
        public void NotesMoreThanHalfASemitoneApartEachStartLikeTheOscillator(DspWaveform waveform, float ratio)
        {
            DspToneBank bank = Bank(new DspTone(ratio, 1f), new DspTone(1f, 1f));
            bank.Waveform = waveform;
            Assert.That(bank.TryPrepare(SampleRate, BlockFrames, 1), Is.True);
            const int frames = SampleRate / 10;
            float[] expected = new float[frames];
            foreach (float frequencyHz in new float[] { 220f, 220f * ratio })
            {
                DspPolyBlepOscillator oscillator = new()
                {
                    Waveform = waveform,
                    FrequencyHz = frequencyHz,
                    Gain = 0.5f,
                };
                Assert.That(oscillator.TryPrepare(SampleRate, BlockFrames, 1), Is.True);
                float[] note = Render(oscillator, frames);
                for (int frame = 0; frame < frames; ++frame)
                {
                    expected[frame] += note[frame];
                }
            }

            Assert.That(LargestDifference(Render(bank, frames), expected), Is.LessThan(1e-3f));
        }

        [Test]
        public void ASineStackThatTurnsIntoSawsDoesNotSpike()
        {
            const int frames = SampleRate / 20;
            double expected = StackLevelDecibels(DspWaveform.Saw, 7);
            for (ulong seed = 0UL; seed < 40UL; ++seed)
            {
                DspToneBank bank = Unison(DspWaveform.Sine, 7);
                bank.SetSeed(seed);
                Assert.That(bank.TryPrepare(SampleRate, BlockFrames, 1), Is.True);
                Render(bank, frames);
                bank.Waveform = DspWaveform.Saw;
                double changed = LevelDecibels(Render(bank, frames), 0, frames);
                Assert.That(changed - expected, Is.LessThan(3d), $"seed {seed}: saws at one phase are 8 dB louder");
            }
        }

        [TestCase(DspWaveform.Triangle)]
        [TestCase(DspWaveform.Sine)]
        public void TonesThatJoinTogetherDoNotSpike(DspWaveform waveform)
        {
            DspTone[] all = new DspTone[17];
            Array.Fill(all, new DspTone(1f, 1f));
            double expected = StackLevelDecibels(waveform, all.Length);
            for (ulong seed = 0UL; seed < 40UL; ++seed)
            {
                DspToneBank bank = Unison(waveform, 1);
                bank.SetSeed(seed);
                Assert.That(bank.TryPrepare(SampleRate, BlockFrames, 1), Is.True);
                Render(bank, SampleRate / 10);
                Assert.That(bank.TrySetTones(all, all.Length), Is.True);
                Render(bank, SampleRate / 50);

                // The new tones have faded in by now.
                double joined = LevelDecibels(Render(bank, SampleRate / 20), 0, SampleRate / 20);
                Assert.That(joined - expected, Is.LessThan(5d), $"seed {seed}: 16 new tones at one phase are 12 dB louder");
            }
        }

        [TestCase(DspWaveform.Sine, 2, 0f)]
        [TestCase(DspWaveform.Sine, 3, 0f)]
        [TestCase(DspWaveform.Sine, 7, 0f)]
        [TestCase(DspWaveform.Sine, 64, 0f)]
        [TestCase(DspWaveform.Triangle, 3, 0f)]
        [TestCase(DspWaveform.Square, 2, 0f)]
        [TestCase(DspWaveform.Saw, 7, 0f)]
        [TestCase(DspWaveform.Sine, 2, 1e-4f)]
        public void AStackThatLosesItsDetuningDoesNotCancel(DspWaveform waveform, int count, float detuneCents)
        {
            // Only the fundamentals find their level. Harmonics add a little to it, or take a little away.
            bool isSine = waveform == DspWaveform.Sine;
            double lowest = isSine ? -0.3d : -1.5d;
            double highest = isSine ? 0.3d : 3d;
            double expected = StackLevelDecibels(waveform, count);
            foreach (float stereoWidth in new float[] { 0f, 1f })
            {
                for (ulong seed = 0UL; seed < 20UL; ++seed)
                {
                    DspToneBank bank = Unison(waveform, count);
                    bank.StereoWidth = stereoWidth;
                    bank.SetSeed(seed);
                    Assert.That(bank.TryPrepare(SampleRate, BlockFrames, 2), Is.True);

                    // Each seed stops at another moment of its beat.
                    RenderSides(bank, SampleRate + ((int)seed * 1_000));
                    bank.DetuneCents = detuneCents;
                    RenderSides(bank, SampleRate);

                    const int frames = SampleRate / 2;
                    (float[] left, float[] right) = RenderSides(bank, frames);
                    string message = $"width {stereoWidth}, seed {seed}";
                    Assert.That(LevelDecibels(left, 0, frames) - expected, Is.InRange(lowest, highest), $"{message}: left");
                    Assert.That(LevelDecibels(right, 0, frames) - expected, Is.InRange(lowest, highest), $"{message}: right");
                    Assert.That(LevelDecibels(MonoMix(left, right), 0, frames) - expected, Is.InRange(lowest - 3.1d, highest), $"{message}: mono");
                }
            }
        }

        [Test]
        public void TonesThatFindTheirLevelKeepTheirPitch()
        {
            // 240 frames for each cycle, so a steady sound repeats after one second.
            DspToneBank bank = Unison(DspWaveform.Sine, 7);
            bank.BaseFrequencyHz = 200f;
            Assert.That(bank.TryPrepare(SampleRate, BlockFrames, 1), Is.True);
            Render(bank, SampleRate / 3);
            bank.DetuneCents = 0f;
            float[] turning = Render(bank, SampleRate);
            Assert.That(AudioMeasure.TryMeasureBandEnergyFraction(turning, SampleRate, 1_000f, 20_000f, out float noise), Is.True);
            Assert.That(noise, Is.LessThan(1e-9f), "the tones must turn without a step");
            Render(bank, SampleRate * 10);
            Assert.That(LargestDifference(Render(bank, SampleRate), Render(bank, SampleRate)), Is.LessThan(1e-5f), "the turn must end");

            bank.Reset();
            Assert.That(LargestDifference(Render(bank, SampleRate), Render(bank, SampleRate)), Is.LessThan(1e-6f), "tones that start at one pitch have nothing to turn");
        }

        [Test]
        public void ATurnGoesOnWhileThePitchMoves()
        {
            double expected = StackLevelDecibels(DspWaveform.Sine, 2);
            DspToneBank bank = Unison(DspWaveform.Sine, 2);
            Assert.That(bank.TryPrepare(SampleRate, BlockFrames, 1), Is.True);
            const int step = BlockFrames / 8;
            float[] block = new float[step];
            double level = 0d;

            // The pair beats three times in one second, and each beat passes through silence.
            for (int frame = 0; frame < SampleRate && -20d <= level; frame += step)
            {
                bank.Process(block, 0, step, 1);
                level = LevelDecibels(block, 0, step) - expected;
            }

            Assert.That(level, Is.LessThan(-20d));
            bank.DetuneCents = 0f;
            for (int frame = 0; frame < SampleRate; frame += step)
            {
                bank.BaseFrequencyHz = 220f + (20f * frame / SampleRate);
                bank.Process(block, 0, step, 1);
            }

            Assert.That(LevelDecibels(Render(bank, SampleRate / 10), 0, SampleRate / 10) - expected, Is.InRange(-0.5d, 0.5d));
        }

        [Test]
        public void ATurnNeverRunsASlowWaveBackward()
        {
            // At about 1 Hz a turn is faster than the pitch. With this seed, one saw has just started its cycle at that moment.
            DspToneBank bank = new()
            {
                Waveform = DspWaveform.Saw,
                BaseFrequencyHz = DspToneBank.MinimumBaseFrequencyHz,
                DetuneCents = 100f,
            };
            DspTone[] tones = new DspTone[DspToneBank.MaximumTones];
            Array.Fill(tones, new DspTone(0.0532f, 1f));
            Assert.That(bank.TrySetTones(tones, tones.Length), Is.True);
            bank.SetSeed(56UL);
            Assert.That(bank.TryPrepare(SampleRate, BlockFrames, 1), Is.True);
            Render(bank, 492 * 512);
            bank.DetuneCents = 0f;
            const int frames = 200 * 512;
            Assert.That(Peak(Render(bank, frames), 0, frames), Is.LessThan(bank.Gain));
        }

        [TestCase(DspWaveform.Saw, 1_500f, 1)]
        [TestCase(DspWaveform.Square, 750f, 1)]
        [TestCase(DspWaveform.Sine, 375f, 2)]
        [TestCase(DspWaveform.Triangle, 750f, 2)]
        public void AStackThatDoublesDoesNotStayInPhase(DspWaveform waveform, float frequencyHz, int count)
        {
            // Whole or half cycles fit into the time before the new tones start, so they start exactly in phase or exactly opposite.
            DspToneBank one = Unison(waveform, 1);
            one.BaseFrequencyHz = frequencyHz;
            Assert.That(one.TryPrepare(SampleRate, BlockFrames, 1), Is.True);
            double expected = LevelDecibels(Render(one, SampleRate), 0, SampleRate) - (10d * Math.Log10(2 * count));
            foreach (float stereoWidth in new float[] { 0f, 1f })
            {
                for (ulong seed = 0UL; seed < 4UL; ++seed)
                {
                    DspToneBank bank = Unison(waveform, count);
                    bank.BaseFrequencyHz = frequencyHz;
                    bank.DetuneCents = 0f;
                    bank.StereoWidth = stereoWidth;
                    bank.SetSeed(seed);
                    Assert.That(bank.TryPrepare(SampleRate, BlockFrames, 2), Is.True);
                    RenderSides(bank, SampleRate);
                    DspTone[] tones = new DspTone[2 * count];
                    Array.Fill(tones, new DspTone(1f, 1f));
                    Assert.That(bank.TrySetTones(tones, tones.Length), Is.True);
                    RenderSides(bank, SampleRate * 2);
                    (float[] left, float[] right) = RenderSides(bank, SampleRate);
                    string message = $"width {stereoWidth}, seed {seed}";
                    Assert.That(LevelDecibels(left, 0, SampleRate) - expected, Is.InRange(-1d, 1d), $"{message}: left");
                    Assert.That(LevelDecibels(right, 0, SampleRate) - expected, Is.InRange(-1d, 1d), $"{message}: right");
                    Assert.That(LevelDecibels(MonoMix(left, right), 0, SampleRate) - expected, Is.EqualTo(-3d * stereoWidth).Within(1d), $"{message}: mono");
                }
            }
        }

        [Test]
        public void TonesThatMeetAcrossAnotherToneDoNotCancel()
        {
            // At 50 cents of detuning, the first and the last tone share one pitch. The quiet one between them has another.
            for (int step = 0; step < 20; ++step)
            {
                DspToneBank bank = Bank(new DspTone(1f, 1f), new DspTone(0.98f, 0.01f), new DspTone(0.9438743f, 1f));
                bank.DetuneCents = 20f;
                Assert.That(bank.TryPrepare(SampleRate, BlockFrames, 1), Is.True);
                Render(bank, SampleRate + (step * 480));
                bank.DetuneCents = 50f;
                Render(bank, SampleRate * 2);

                // The bank divides the gain by the sum of the amplitudes.
                double expected = 20d * Math.Log10(bank.Gain / 2.01d);
                Assert.That(LevelDecibels(Render(bank, SampleRate), 0, SampleRate) - expected, Is.InRange(-1d, 1d), $"step {step}");
            }
        }

        [TestCase(0.5f)]
        [TestCase(8f)]
        public void DriftingTonesAtOnePitchStayBalanced(float driftSeconds)
        {
            const int frames = SampleRate * 30;
            for (ulong seed = 0UL; seed < 8UL; ++seed)
            {
                DspToneBank bank = Unison(DspWaveform.Sine, 7);
                bank.DriftDepth = 1f;
                bank.DriftSeconds = driftSeconds;
                bank.StereoWidth = 1f;
                bank.SetSeed(seed);
                Assert.That(bank.TryPrepare(SampleRate, BlockFrames, 2), Is.True);
                double detuned = LevelDecibels(RenderSides(bank, frames).Left, 0, frames);
                bank.DetuneCents = 0f;
                bank.Reset();
                (float[] left, float[] right) = RenderSides(bank, frames);
                double leftLevel = LevelDecibels(left, 0, frames);
                Assert.That(leftLevel - detuned, Is.InRange(-1d, 1d), $"seed {seed}: the same drift at one pitch");
                Assert.That(leftLevel - LevelDecibels(right, 0, frames), Is.InRange(-0.2d, 0.2d), $"seed {seed}");
                Assert.That(LevelDecibels(MonoMix(left, right), 0, frames) - leftLevel, Is.InRange(-3.2d, 0d), $"seed {seed}: mono");
            }
        }

        [TestCase(DspWaveform.Sine)]
        [TestCase(DspWaveform.Saw)]
        public void AWideStackInMonoIsTheNarrowOne(DspWaveform waveform)
        {
            const int frames = SampleRate * 2;
            DspToneBank bank = Unison(waveform, 8);
            Assert.That(bank.TryPrepare(SampleRate, BlockFrames, 2), Is.True);
            float[] narrow = RenderSides(bank, frames).Left;
            bank.StereoWidth = 1f;
            bank.Reset();
            (float[] left, float[] right) = RenderSides(bank, frames);
            float[] mono = MonoMix(left, right);

            // Far left and far right, each tone is 3 dB quieter in mono. The tones move apart during the first 10 ms.
            for (int frame = 0; frame < frames; ++frame)
            {
                narrow[frame] *= (float)Math.Sqrt(0.5d);
            }

            const int apart = SampleRate / 50;
            Assert.That(LargestDifference(mono.AsSpan(apart).ToArray(), narrow.AsSpan(apart).ToArray()), Is.LessThan(1e-6f));
        }

        [TestCase(2, 2)]
        [TestCase(7, 10)]
        public void TheSeedChoosesHowADetunedStackBeats(int count, int expectedWays)
        {
            DspToneBank bank = Unison(DspWaveform.Saw, count);
            Assert.That(bank.TryPrepare(SampleRate, BlockFrames, 1), Is.True);
            List<float[]> ways = new();
            for (ulong seed = 0UL; seed < 10UL; ++seed)
            {
                bank.SetSeed(seed);
                bank.Reset();
                float[] render = Render(bank, SampleRate);
                bool isNew = true;
                foreach (float[] way in ways)
                {
                    float difference = LargestDifference(render, way);
                    Assert.That(difference, Is.EqualTo(0f).Or.GreaterThan(0.1f));
                    isNew = isNew && 0f < difference;
                }

                if (isNew)
                {
                    ways.Add(render);
                }
            }

            Assert.That(ways.Count, Is.EqualTo(expectedWays), "two tones can beat in two ways, and seven in hundreds");
        }

        [TestCase(DspWaveform.Saw)]
        [TestCase(DspWaveform.Square)]
        [TestCase(DspWaveform.Triangle)]
        [TestCase(DspWaveform.Pulse)]
        public void AStackPeaksNoHigherThanOneTone(DspWaveform waveform)
        {
            DspToneBank one = Unison(waveform, 1);
            Assert.That(one.TryPrepare(SampleRate, BlockFrames, 1), Is.True);
            const int frames = SampleRate * 2;
            float limit = Peak(Render(one, frames), 0, frames);

            foreach (int count in new int[] { 2, 7, DspToneBank.MaximumTones })
            {
                DspToneBank stack = Unison(waveform, count);
                Assert.That(stack.TryPrepare(SampleRate, BlockFrames, 1), Is.True);
                float peak = Peak(Render(stack, frames), 0, frames);

                Assert.That(peak, Is.LessThan(limit * 1.001f), $"{count} tones");
                Assert.That(peak, Is.GreaterThan(0.15f), $"{count} tones must still be loud enough to test the limit");
            }
        }

        [TestCase(DspWaveform.Saw)]
        [TestCase(DspWaveform.Square)]
        [TestCase(DspWaveform.Triangle)]
        [TestCase(DspWaveform.Pulse)]
        public void AStackAliasesNoMoreThanItsWaveformAllows(DspWaveform waveform)
        {
            DspToneBank bank = Unison(waveform, 7);
            bank.BaseFrequencyHz = 1_999f;
            bank.DetuneCents = 0f;
            bank.PulseWidth = 0.3f;
            Assert.That(bank.TryPrepare(SampleRate, BlockFrames, 1), Is.True);
            float[] samples = Render(bank, SampleRate * 2);

            Assert.That(AudioMeasure.TryMeasureAliasFloorDecibels(samples, SampleRate, 1_999f, out float aliasDecibels), Is.True);
            Assert.That(aliasDecibels, Is.LessThan(-50f));
        }

        [Test]
        public void PulseWidthShapesOnlyThePulse()
        {
            foreach (DspWaveform waveform in new DspWaveform[] { DspWaveform.Saw, DspWaveform.Square, DspWaveform.Triangle, DspWaveform.Pulse, DspWaveform.Sine })
            {
                DspToneBank even = Unison(waveform, 3);
                DspToneBank narrow = Unison(waveform, 3);
                Assert.That(even.TryPrepare(SampleRate, BlockFrames, 1), Is.True);
                Assert.That(narrow.TryPrepare(SampleRate, BlockFrames, 1), Is.True);
                Assert.That(narrow.TrySetParameter("pulseWidth", 0.1f), Is.True);

                float difference = LargestDifference(Render(even, SampleRate / 4), Render(narrow, SampleRate / 4));
                Assert.That(difference, waveform == DspWaveform.Pulse ? Is.GreaterThan(0.1f) : Is.EqualTo(0f), $"{waveform}");
            }
        }

        [TestCase(-1f, 0f)]
        [TestCase(2f, 1f)]
        [TestCase(float.NaN, 0f)]
        public void AWidthStaysInItsRange(float stereoWidth, float expected)
        {
            DspToneBank bank = new() { StereoWidth = 0.5f };
            bank.StereoWidth = stereoWidth;

            Assert.That(bank.StereoWidth, Is.EqualTo(expected));
        }

        [Test]
        public void AnUnsetWaveformIsIgnored()
        {
            DspToneBank bank = new() { Waveform = DspWaveform.Square };
            bank.Waveform = 0;
            bank.Waveform = (DspWaveform)99;

            Assert.That(bank.Waveform, Is.EqualTo(DspWaveform.Square));
        }

        [Test]
        public void TheLastToneOfAFullBankSounds()
        {
            DspTone[] tones = new DspTone[DspToneBank.MaximumTones];
            Array.Fill(tones, new DspTone(1f, 0f));
            tones[DspToneBank.MaximumTones - 1] = new DspTone(1f, 1f);
            DspToneBank full = Bank(tones);
            DspToneBank lone = Bank(new DspTone(1f, 1f));
            Assert.That(full.TryPrepare(SampleRate, BlockFrames, 1), Is.True);
            Assert.That(lone.TryPrepare(SampleRate, BlockFrames, 1), Is.True);

            Assert.That(Render(full, SampleRate), Is.EqualTo(Render(lone, SampleRate)));
        }

        [TestCase(DspWaveform.Sine, 1, 12f)]
        [TestCase(DspWaveform.Saw, 1, 12f)]
        [TestCase(DspWaveform.Sine, 2, 12f)]
        [TestCase(DspWaveform.Saw, 2, 12f)]
        [TestCase(DspWaveform.Sine, 2, 0f)]
        [TestCase(DspWaveform.Saw, 2, 0f)]
        public void ASeedReplaysExactlyWhateverTheBlockSize(DspWaveform waveform, int channels, float detuneCents)
        {
            const int frames = SampleRate * 2;
            DspToneBank bank = detuneCents == 0f ? Unison(waveform, 5) : FullBank();
            bank.Waveform = waveform;
            bank.DetuneCents = detuneCents;
            bank.DriftDepth = 1f;
            bank.DriftSeconds = 0.5f;
            bank.StereoWidth = 0.8f;
            bank.SetSeed(41UL);
            Assert.That(bank.TryPrepare(SampleRate, 1_024, channels), Is.True);
            float[] expected = Render(bank, frames, BlockFrames, channels);

            foreach (int blockFrames in new int[] { 1, 37, 64, 1_024 })
            {
                bank.Reset();
                Assert.That(Render(bank, frames, blockFrames, channels), Is.EqualTo(expected), $"{blockFrames}-frame blocks");
            }

            bank.SetSeed(42UL);
            bank.Reset();
            Assert.That(Render(bank, frames, BlockFrames, channels), Is.Not.EqualTo(expected), "another seed drifts differently");
        }

        [TestCase(0f)]
        [TestCase(1f)]
        public void AFullBankNeverExceedsFullScale(float driftDepth)
        {
            DspToneBank bank = FullBank();
            bank.BaseFrequencyHz = 110f;
            bank.DetuneCents = DspToneBank.MaximumDetuneCents;
            bank.DriftDepth = driftDepth;
            bank.DriftSeconds = DspToneBank.MinimumDriftSeconds;
            Assert.That(bank.TryPrepare(SampleRate, BlockFrames, 1), Is.True);

            AudioLevelSummary level = AudioMeasure.MeasureLevel(Render(bank, SampleRate * 60));

            Assert.That(level.HasNonFinite, Is.False);
            Assert.That(level.Peak, Is.LessThanOrEqualTo(1f));
            Assert.That(level.Peak, Is.GreaterThan(0.3f), "the bank must still be loud enough to test the limit");
        }

        [Test]
        public void DriftMovesTheLevelButAddsNoNoiseAroundAPureTone()
        {
            DspToneBank bank = Bank(new DspTone(1f, 1f));
            bank.BaseFrequencyHz = 440f;
            bank.DriftDepth = 1f;
            bank.DriftSeconds = DspToneBank.MinimumDriftSeconds;
            Assert.That(bank.TryPrepare(SampleRate, BlockFrames, 1), Is.True);
            const int seconds = 20;
            float[] samples = Render(bank, SampleRate * seconds);

            float quietest = 1f;
            float loudest = 0f;
            float worstNoiseDecibels = float.NegativeInfinity;
            for (int second = 0; second < seconds; ++second)
            {
                float[] window = new float[SampleRate];
                Array.Copy(samples, second * SampleRate, window, 0, SampleRate);
                float peak = Peak(window, 0, SampleRate / 100);
                quietest = Math.Min(quietest, peak);
                loudest = Math.Max(loudest, peak);
                Assert.That(AudioMeasure.TryMeasureAliasFloorDecibels(window, SampleRate, 440f, out float noiseDecibels), Is.True);
                worstNoiseDecibels = Math.Max(worstNoiseDecibels, noiseDecibels);
            }

            Assert.That(quietest, Is.LessThan(0.35f), "full drift reaches a soft level");
            Assert.That(loudest, Is.GreaterThan(0.65f), "full drift reaches a loud level");
            Assert.That(worstNoiseDecibels, Is.LessThan(-60f), "a rough level walk would add noise around the tone");
        }

        [Test]
        public void AToneKeepsItsDriftWhenOthersAreAdded()
        {
            DspToneBank alone = Bank(new DspTone(1f, 1f));
            DspToneBank joined = Bank(new DspTone(1f, 1f), new DspTone(500f, 1f), new DspTone(500f, 2f));
            foreach (DspToneBank bank in new DspToneBank[] { alone, joined })
            {
                bank.DriftDepth = 1f;
                bank.SetSeed(9UL);
                Assert.That(bank.TryPrepare(SampleRate, BlockFrames, 1), Is.True);
            }

            // The added tones sit above the band, so they are silent and only the shared level sum tells the two apart.
            alone.Gain = 0.25f;
            float[] expected = Render(alone, SampleRate);

            Assert.That(LargestDifference(Render(joined, SampleRate), expected), Is.LessThan(1e-6f));
            Assert.That(Peak(expected, 0, SampleRate), Is.GreaterThan(0.02f));
        }

        [TestCase(DspWaveform.Sine, 0, -30d, 1e-3f)]
        [TestCase(DspWaveform.Sine, 1, 0d, 1e-3f)]
        [TestCase(DspWaveform.Sine, 2, 30d, 1e-3f)]
        [TestCase(DspWaveform.Saw, 0, -30d, 0.02f)]
        [TestCase(DspWaveform.Saw, 1, 0d, 0.02f)]
        [TestCase(DspWaveform.Saw, 2, 30d, 0.02f)]
        public void DetuneRunsEvenlyFromBelowPitchToAbove(DspWaveform waveform, int audible, double expectedCents, float tolerance)
        {
            // Every tone shares one ratio and only one is audible, so its pitch is the detuning of its place.
            DspTone[] tones = { new DspTone(1f, 0f), new DspTone(1f, 0f), new DspTone(1f, 0f) };
            tones[audible] = new DspTone(1f, 1f);
            DspToneBank bank = Bank(tones);
            bank.Waveform = waveform;
            bank.BaseFrequencyHz = 1_000f;
            bank.DetuneCents = 30f;
            DspPolyBlepOscillator oscillator = new() { Waveform = waveform, FrequencyHz = (float)(1_000d * Math.Pow(2d, expectedCents / 1_200d)) };
            Assert.That(bank.TryPrepare(SampleRate, BlockFrames, 1), Is.True);
            Assert.That(oscillator.TryPrepare(SampleRate, BlockFrames, 1), Is.True);

            // A saw that is 0.1 cent off is 0.06 cycles late after a second, which differs by the whole height of its edge.
            Assert.That(LargestDifference(Render(bank, SampleRate), Render(oscillator, SampleRate)), Is.LessThan(tolerance));
        }

        [TestCase(0.001f, 100f)]
        [TestCase(6f, 3_700f)]
        public void AToneOutsideTheBandFadesOutAndLeavesTheOthersAlone(float ratio, float outsideHz)
        {
            // The second tone starts in the band, at 6 Hz or 18 kHz, and the new base takes it to 0.1 Hz or 22.2 kHz.
            float insideHz = ratio < 1f ? 6_000f : 3_000f;
            DspToneBank bank = Bank(new DspTone(1f, 1f), new DspTone(ratio, 1f));
            DspToneBank lone = Bank(new DspTone(1f, 1f));
            foreach (DspToneBank each in new DspToneBank[] { bank, lone })
            {
                each.BaseFrequencyHz = insideHz;
                Assert.That(each.TryPrepare(SampleRate, BlockFrames, 1), Is.True);
            }

            // One tone alone at half the gain renders the first tone's share, so the rest is the second tone.
            lone.Gain = 0.5f;
            const int beforeFrames = 1_997;
            float[] before = Difference(Render(bank, beforeFrames), Render(lone, beforeFrames));
            Assert.That(Peak(before, 0, beforeFrames), Is.GreaterThan(0.4f));

            bank.BaseFrequencyHz = outsideHz;
            lone.BaseFrequencyHz = outsideHz;
            float[] after = Difference(Render(bank, SampleRate / 10), Render(lone, SampleRate / 10));

            Assert.That(Peak(after, 0, SampleRate / 400), Is.GreaterThan(0.2f), "the tone fades and does not stop at once");
            Assert.That(Peak(after, SampleRate / 40, SampleRate / 20), Is.LessThan(1e-6f), "only the tone inside the band is left");
        }

        [Test]
        public void ALevelChangeIsAStraightLineInEveryWaveform(
            [Values(DspWaveform.Saw, DspWaveform.Square, DspWaveform.Triangle, DspWaveform.Pulse, DspWaveform.Sine)] DspWaveform waveform
        )
        {
            DspToneBank bank = Bank(new DspTone(1f, 1f));
            bank.Waveform = waveform;
            DspPolyBlepOscillator steady = new() { Waveform = waveform, FrequencyHz = bank.BaseFrequencyHz };
            Assert.That(bank.TryPrepare(SampleRate, BlockFrames, 1), Is.True);
            Assert.That(steady.TryPrepare(SampleRate, BlockFrames, 1), Is.True);
            const int segmentFrames = SampleRate / 100;
            Assert.That(LargestDifference(Render(bank, segmentFrames), Render(steady, segmentFrames)), Is.LessThan(1e-5f));

            // The second tone is above the band, so it is silent, but it takes half of the level from the first.
            Assert.That(bank.TrySetTones(new DspTone[] { new DspTone(1f, 1f), new DspTone(500f, 1f) }, 2), Is.True);
            float[] changed = Render(bank, segmentFrames * 2);
            float[] expected = Render(steady, segmentFrames * 2);
            for (int frame = 0; frame < segmentFrames * 2; ++frame)
            {
                double progress = Math.Max(0d, Math.Min(1d, (frame - bank.LatencySamples) / (double)segmentFrames));
                expected[frame] *= (float)(1d - (0.5d * progress));
            }

            Assert.That(LargestDifference(changed, expected), Is.LessThan(0.01f));
        }

        [TestCase(DspWaveform.Sine)]
        [TestCase(DspWaveform.Triangle)]
        public void NewTonesFadeInWithoutAClick(DspWaveform waveform)
        {
            DspToneBank bank = Bank(new DspTone(1f, 1f));
            bank.Waveform = waveform;
            bank.BaseFrequencyHz = 101f;
            Assert.That(bank.TryPrepare(SampleRate, BlockFrames, 1), Is.True);
            float[] before = Render(bank, SampleRate / 4 / BlockFrames * BlockFrames);
            float steady = LargestStep(before, SampleRate / 100, before.Length - (SampleRate / 100));

            // A triangle has only odd harmonics, so the first tone adds nothing at the pitch of the second.
            Assert.That(bank.TrySetTones(new DspTone[] { new DspTone(1f, 0.5f), new DspTone(4f, 0.5f) }, 2), Is.True);
            float[] after = Render(bank, SampleRate);

            Assert.That(bank.ToneCount, Is.EqualTo(2));
            Assert.That(Math.Abs(after[0] - before[before.Length - 1]), Is.LessThan(steady * 1.05f), "no step at the change");
            Assert.That(LargestStep(after, 0, after.Length), Is.LessThan(steady * 2.6f), "no step above the new tones' own slope");
            Assert.That(AudioMeasure.TryMeasureBandEnergyFraction(after, SampleRate, 354f, 454f, out float fraction), Is.True);
            Assert.That(fraction, Is.EqualTo(0.5f).Within(0.02f), "the new tone takes half of the level");
        }

        [TestCase(DspWaveform.Sine, 20f, 0f)]
        [TestCase(DspWaveform.Triangle, 20f, 0f)]
        [TestCase(DspWaveform.Sine, 200f, 1f)]
        [TestCase(DspWaveform.Triangle, 200f, 1f)]
        public void ASilencedToneFadesAtItsLastPitch(DspWaveform waveform, float ratio, float amplitude)
        {
            DspToneBank bank = Bank(new DspTone(1f, 1f));
            bank.Waveform = waveform;
            bank.BaseFrequencyHz = 203f;
            Assert.That(bank.TryPrepare(SampleRate, BlockFrames, 1), Is.True);
            float[] before = Render(bank, SampleRate / 10);

            // The old tone gets a ratio for 4 kHz with no level, or for 41 kHz, past the band. A new one takes over at 203 Hz.
            Assert.That(bank.TrySetTones(new DspTone[] { new DspTone(ratio, amplitude), new DspTone(1f, 1f) }, 2), Is.True);
            float[] fade = Render(bank, SampleRate / 25);

            float steady = LargestStep(before, SampleRate / 100, before.Length - (SampleRate / 100));
            Assert.That(Math.Abs(fade[0] - before[before.Length - 1]), Is.LessThan(steady * 1.05f), "no step at the change");
            Assert.That(LargestStep(fade, 0, fade.Length), Is.LessThan(steady * 1.5f), "the new pitch moves at least 20 times as fast");
        }

        [TestCase(DspWaveform.Sine)]
        [TestCase(DspWaveform.Saw)]
        public void AReusedBankMatchesAFreshOne(DspWaveform waveform)
        {
            DspToneBank reused = DriftingPair(0f, waveform);
            Assert.That(reused.TryPrepare(44_100, BlockFrames, 1), Is.True);
            Render(reused, BlockFrames);

            Assert.That(reused.TryPrepare(SampleRate, BlockFrames, 1), Is.True);
            DspToneBank fresh = DriftingPair(0f, waveform);
            Assert.That(fresh.TryPrepare(SampleRate, BlockFrames, 1), Is.True);
            Assert.That(Render(reused, BlockFrames), Is.EqualTo(Render(fresh, BlockFrames)), "prepared again at another rate");

            reused.StereoWidth = 1f;
            Assert.That(reused.TryPrepare(SampleRate, BlockFrames, 2), Is.True);
            RenderSides(reused, BlockFrames);
            Assert.That(reused.TryPrepare(SampleRate, BlockFrames, 1), Is.True);
            fresh.Reset();
            Assert.That(Render(reused, SampleRate / 200), Is.EqualTo(Render(fresh, SampleRate / 200)), "prepared for a mono output while it was wide");
            reused.StereoWidth = 0f;

            reused.DetuneCents = 20f;
            reused.Reset();
            fresh = DriftingPair(20f, waveform);
            Assert.That(fresh.TryPrepare(SampleRate, BlockFrames, 1), Is.True);
            Assert.That(Render(reused, SampleRate), Is.EqualTo(Render(fresh, SampleRate)), "detuned and reset");

            Assert.That(reused.TrySetTones(new DspTone[] { new DspTone(1f, 1f) }, 1), Is.True);
            reused.Reset();
            fresh = Bank(new DspTone(1f, 1f));
            fresh.Waveform = waveform;
            fresh.DetuneCents = reused.DetuneCents;
            fresh.DriftDepth = reused.DriftDepth;
            fresh.DriftSeconds = reused.DriftSeconds;
            Assert.That(fresh.TryPrepare(SampleRate, BlockFrames, 1), Is.True);
            Assert.That(Render(reused, SampleRate), Is.EqualTo(Render(fresh, SampleRate)), "a removed tone leaves nothing behind after a reset");

            DspTone[] pair = { new DspTone(1f, 1f), new DspTone(1f, 1f) };
            Assert.That(reused.TrySetTones(pair, 2) && fresh.TrySetTones(pair, 2), Is.True);
            Assert.That(Render(reused, SampleRate), Is.EqualTo(Render(fresh, SampleRate)), "it drifts from the start of its stream when it returns");
        }

        [Test]
        public void TonesSetFromAnotherThreadNeverBreakTheLevel()
        {
            // A half-finished write can leave both tones silent, or make a quiet tone loud between two reads.
            DspTone[] first = { new DspTone(1f, 1f), new DspTone(1.5f, 0f) };
            DspTone[] second = { new DspTone(1f, 0f), new DspTone(1.5f, 1f) };
            DspTone[] quiet = { new DspTone(1f, 0.001f) };
            DspToneBank bank = Bank(first);
            Assert.That(bank.TryPrepare(8_000, 80, 1), Is.True);
            float[] block = new float[80];
            bank.Process(block, 0, block.Length, 1);

            using ManualResetEventSlim done = new(false);
            Thread writer = new(() =>
            {
                while (!done.IsSet)
                {
                    bank.TrySetTones(first, 2);
                    bank.TrySetTones(second, 2);
                    bank.TrySetTones(quiet, 1);
                }
            });
            writer.Start();

            /*
                Each block tunes the bank again and is one 10 ms segment long, so every broken tuning reaches the output.
                Its last 8 frames hold most of a cycle at the final level, which is near 0 only when the bank drops out.
            */
            int brokenBlocks = 0;
            int silentBlocks = 0;
            try
            {
                for (int index = 0; index < 40_000; ++index)
                {
                    bank.BaseFrequencyHz = 1_000f + (index % 100);
                    bank.Process(block, 0, block.Length, 1);
                    AudioLevelSummary level = AudioMeasure.MeasureLevel(block);
                    brokenBlocks += level.HasNonFinite || 1f < level.Peak ? 1 : 0;
                    silentBlocks += Peak(block, 72, 8) < 0.2f ? 1 : 0;
                }
            }
            finally
            {
                done.Set();
                writer.Join();
            }

            Assert.That(brokenBlocks, Is.EqualTo(0));
            Assert.That(silentBlocks, Is.EqualTo(0));
        }

        [Test]
        public void ASeedSwellsTheSameWayAtEverySampleRate()
        {
            List<float[]> swells = new();
            foreach (int sampleRate in new int[] { 44_100, SampleRate, 96_000 })
            {
                DspToneBank bank = Bank(new DspTone(1f, 1f));
                bank.BaseFrequencyHz = 1_000f;
                bank.DriftDepth = 1f;
                bank.DriftSeconds = DspToneBank.MinimumDriftSeconds;
                bank.SetSeed(5UL);
                Assert.That(bank.TryPrepare(sampleRate, BlockFrames, 1), Is.True);
                swells.Add(Swell(Render(bank, sampleRate * 10), sampleRate / 100));
            }

            Assert.That(LargestDifference(swells[0], swells[1]), Is.LessThan(0.01f));
            Assert.That(LargestDifference(swells[2], swells[1]), Is.LessThan(0.01f));
        }

        [Test]
        public void EachToneDriftsOnItsOwn()
        {
            List<float[]> swells = new();
            for (int audible = 0; audible < 2; ++audible)
            {
                DspTone[] tones = { new DspTone(1f, 0f), new DspTone(1f, 0f) };
                tones[audible] = new DspTone(1f, 1f);
                DspToneBank bank = Bank(tones);
                bank.BaseFrequencyHz = 1_000f;
                bank.DriftDepth = 1f;
                bank.DriftSeconds = DspToneBank.MinimumDriftSeconds;
                Assert.That(bank.TryPrepare(SampleRate, BlockFrames, 1), Is.True);
                swells.Add(Swell(Render(bank, SampleRate * 10), SampleRate / 100));
            }

            Assert.That(LargestDifference(swells[0], swells[1]), Is.GreaterThan(0.2f));
        }

        [Test]
        public void ASeedChangedDuringPlaybackSteersTheDriftWithoutAClick()
        {
            DspToneBank changed = DriftingPair(0f);
            DspToneBank unchanged = DriftingPair(0f);
            foreach (DspToneBank bank in new DspToneBank[] { changed, unchanged })
            {
                bank.BaseFrequencyHz = 1_003f;
                Assert.That(bank.TryPrepare(SampleRate, BlockFrames, 1), Is.True);
            }

            Assert.That(Render(changed, SampleRate), Is.EqualTo(Render(unchanged, SampleRate)));
            changed.SetSeed(77UL);
            float[] after = Render(changed, SampleRate * 5);
            float[] expected = Render(unchanged, SampleRate * 5);

            Assert.That(LargestDifference(after, expected), Is.GreaterThan(0.1f), "the new seed takes effect");
            Assert.That(Peak(Difference(after, expected), 0, SampleRate / 100), Is.LessThan(0.05f), "the level moves on from where it was");
        }

        [Test]
        public void ALongerDriftTimeSwellsMoreSlowly()
        {
            float[] driftSeconds = { 0.5f, 8f };
            float[] travel = new float[2];
            for (int index = 0; index < 2; ++index)
            {
                DspToneBank bank = Bank(new DspTone(1f, 1f));
                bank.BaseFrequencyHz = 1_000f;
                bank.DriftDepth = 1f;
                bank.DriftSeconds = driftSeconds[index];
                Assert.That(bank.TryPrepare(SampleRate, BlockFrames, 1), Is.True);
                float[] swell = Swell(Render(bank, SampleRate * 20), SampleRate / 100);
                int windows = swell.Length;
                for (int window = 1; window < windows; ++window)
                {
                    travel[index] += Math.Abs(swell[window] - swell[window - 1]);
                }
            }

            Assert.That(travel[1] * 4f, Is.LessThan(travel[0]), "16 times the drift time moves the level far less");
        }

        [TestCaseSource(nameof(RefusedToneCases))]
        public void UnusableTonesAreRefusedAndChangeNothing(DspTone[] tones, int count)
        {
            DspToneBank bank = Bank(new DspTone(2f, 0.5f));

            Assert.That(bank.TrySetTones(tones, count), Is.False);

            Assert.That(bank.ToneCount, Is.EqualTo(1));
            Assert.That(bank.CopyTones(), Is.EqualTo(new DspTone[] { new DspTone(2f, 0.5f) }));
        }

        [Test]
        public void OptionsStartAtTheDefaultsOfTheBank()
        {
            DspToneBank bank = new();
            DspToneBankOptions options = new();

            Assert.That(options.Tones == null, Is.True);
            Assert.That(options.Waveform, Is.EqualTo(bank.Waveform));
            Assert.That(options.PulseWidth, Is.EqualTo(bank.PulseWidth));
            Assert.That(options.BaseFrequencyHz, Is.EqualTo(bank.BaseFrequencyHz));
            Assert.That(options.Gain, Is.EqualTo(bank.Gain));
            Assert.That(options.DetuneCents, Is.EqualTo(bank.DetuneCents));
            Assert.That(options.DriftDepth, Is.EqualTo(bank.DriftDepth));
            Assert.That(options.DriftSeconds, Is.EqualTo(bank.DriftSeconds));
            Assert.That(options.StereoWidth, Is.EqualTo(bank.StereoWidth));

            DspToneBankOptions silent = options.WithGain(0f).WithBaseFrequencyHz(0f).WithPulseWidth(0f).WithDriftSeconds(0f);
            Assert.That(silent.Gain, Is.EqualTo(0f), "an explicit zero replaces a default");
            Assert.That(silent.BaseFrequencyHz, Is.EqualTo(0f));
            Assert.That(silent.PulseWidth, Is.EqualTo(0f));
            Assert.That(silent.DriftSeconds, Is.EqualTo(0f));
        }

        [Test]
        public void FluentOptionsMatchInitializersAndLeaveTheTemplateAsItWas()
        {
            DspTone[] tones = { new DspTone(1f, 1f) };
            DspToneBankOptions template = DspToneBankOptions.Default;
            DspToneBankOptions[] steps =
            {
                template.WithTones(tones),
                template.WithWaveform(DspWaveform.Saw),
                template.WithBaseFrequencyHz(147f),
                template.WithPulseWidth(0.2f),
                template.WithGain(0.6f),
                template.WithDetuneCents(7f),
                template.WithDriftDepth(0.5f),
                template.WithDriftSeconds(3f),
                template.WithStereoWidth(0.75f),
            };
            DspToneBankOptions[] expected =
            {
                new DspToneBankOptions(tones),
                new DspToneBankOptions { Waveform = DspWaveform.Saw },
                new DspToneBankOptions { BaseFrequencyHz = 147f },
                new DspToneBankOptions { PulseWidth = 0.2f },
                new DspToneBankOptions { Gain = 0.6f },
                new DspToneBankOptions { DetuneCents = 7f },
                new DspToneBankOptions { DriftDepth = 0.5f },
                new DspToneBankOptions { DriftSeconds = 3f },
                new DspToneBankOptions { StereoWidth = 0.75f },
            };

            int count = steps.Length;
            for (int index = 0; index < count; ++index)
            {
                Assert.That(steps[index], Is.EqualTo(expected[index]), $"step {index}");
                Assert.That(steps[index].GetHashCode(), Is.EqualTo(expected[index].GetHashCode()), $"step {index}");
                Assert.That(steps[index].Equals(template), Is.False, $"step {index} must differ from the template");
                Assert.That(steps[index].GetHashCode(), Is.Not.EqualTo(template.GetHashCode()), $"step {index}");
            }

            Assert.That(template, Is.EqualTo(new DspToneBankOptions()));
        }

        [Test]
        public void FluentOptionsAllocateNothing()
        {
            DspTone[] tones = { new DspTone(1f, 1f) };
            DspToneBankOptions expected = new(tones)
            {
                Waveform = DspWaveform.Pulse,
                BaseFrequencyHz = 147f,
                PulseWidth = 0.2f,
                Gain = 0f,
                DetuneCents = 7f,
                DriftDepth = 0.5f,
                DriftSeconds = 3f,
                StereoWidth = 0.75f,
            };
            int matches = 0;
            Action build = () =>
            {
                DspToneBankOptions options = DspToneBankOptions
                    .Default.WithTones(tones)
                    .WithWaveform(DspWaveform.Pulse)
                    .WithBaseFrequencyHz(147f)
                    .WithPulseWidth(0.2f)
                    .WithGain(0f)
                    .WithDetuneCents(7f)
                    .WithDriftDepth(0.5f)
                    .WithDriftSeconds(3f)
                    .WithStereoWidth(0.75f);
                if (options.Equals(expected))
                {
                    ++matches;
                }
            };
            build();

            AllocationCounter.AssertNoAllocations(build, 1_000, "Fluent DspToneBankOptions");
            Assert.That(matches, Is.EqualTo(1_001));
        }

        [Test]
        public void TonesCompareAndHashByValue()
        {
            DspTone tone = new(1.5f, 0.25f);

            Assert.That(tone.Equals((object)new DspTone(1.5f, 0.25f)), Is.True);
            Assert.That(tone.GetHashCode(), Is.EqualTo(new DspTone(1.5f, 0.25f).GetHashCode()));
            Assert.That(tone.Equals(new DspTone(1.25f, 0.25f)), Is.False);
            Assert.That(tone.Equals(new DspTone(1.5f, 0.5f)), Is.False);
            Assert.That(tone.Equals(null), Is.False);
        }
    }
}
