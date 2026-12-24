namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System;
    using NUnit.Framework;

    public sealed class AudioMeasureTests
    {
        private const int SampleRate = 48_000;

        private static float[] GenerateSine(float frequencyHz, float amplitude, int frames, int sampleRate = SampleRate, double phaseOffset = 0d)
        {
            float[] buffer = new float[frames];
            double step = 2d * Math.PI * frequencyHz / sampleRate;
            for (int index = 0; index < frames; ++index)
            {
                buffer[index] = (float)(amplitude * Math.Sin((step * index) + phaseOffset));
            }

            return buffer;
        }

        private static float[] GenerateBandlimitedSawtooth(float frequencyHz, int frames, int sampleRate = SampleRate)
        {
            float[] buffer = new float[frames];
            int maxHarmonic = (int)Math.Floor((sampleRate * 0.5d) / frequencyHz);
            double baseStep = 2d * Math.PI * frequencyHz / sampleRate;
            for (int index = 0; index < frames; ++index)
            {
                double sum = 0d;
                for (int harmonic = 1; harmonic <= maxHarmonic; ++harmonic)
                {
                    sum += Math.Sin(baseStep * harmonic * index) / harmonic;
                }

                buffer[index] = (float)(sum * (2d / Math.PI));
            }

            return buffer;
        }

        private static float[] GenerateNaiveSawtooth(float frequencyHz, int frames, int sampleRate = SampleRate)
        {
            float[] buffer = new float[frames];
            double phase = 0d;
            double increment = frequencyHz / (double)sampleRate;
            for (int index = 0; index < frames; ++index)
            {
                buffer[index] = (float)((2d * phase) - 1d);
                phase += increment;
                if (1d <= phase)
                {
                    phase -= 1d;
                }
            }

            return buffer;
        }

        private static float[] GenerateWhiteNoise(ulong seed, int frames)
        {
            SfxXoshiro256StarStar rng = new(seed);
            float[] buffer = new float[frames];
            for (int index = 0; index < frames; ++index)
            {
                buffer[index] = (float)((rng.NextDouble() * 2d) - 1d);
            }

            return buffer;
        }

        private static float[] GenerateKelletPinkNoise(ulong seed, int frames)
        {
            SfxXoshiro256StarStar rng = new(seed);
            float[] buffer = new float[frames];
            double b0 = 0d;
            double b1 = 0d;
            double b2 = 0d;
            double b3 = 0d;
            double b4 = 0d;
            double b5 = 0d;
            double b6 = 0d;
            for (int index = 0; index < frames; ++index)
            {
                double white = (rng.NextDouble() * 2d) - 1d;
                b0 = (0.99886d * b0) + (white * 0.0555179d);
                b1 = (0.99332d * b1) + (white * 0.0750759d);
                b2 = (0.96900d * b2) + (white * 0.1538520d);
                b3 = (0.86650d * b3) + (white * 0.3104856d);
                b4 = (0.55000d * b4) + (white * 0.5329522d);
                b5 = (-0.7616d * b5) - (white * 0.0168980d);
                double pink = b0 + b1 + b2 + b3 + b4 + b5 + b6 + (white * 0.5362d);
                b6 = white * 0.115926d;
                buffer[index] = (float)(pink * 0.11d);
            }

            return buffer;
        }

        private static float[] GenerateBrownNoise(ulong seed, int frames)
        {
            SfxXoshiro256StarStar rng = new(seed);
            float[] buffer = new float[frames];
            double state = 0d;
            for (int index = 0; index < frames; ++index)
            {
                double white = (rng.NextDouble() * 2d) - 1d;
                state = (0.9995d * state) + (white * 0.02d);
                buffer[index] = (float)state;
            }

            return buffer;
        }

        private static float[] GenerateDecayingSine(float frequencyHz, float t60Seconds, int frames, int sampleRate = SampleRate, int attackFrames = 0)
        {
            float[] buffer = new float[frames];
            double phaseStep = 2d * Math.PI * frequencyHz / sampleRate;
            double decayPerSample = Math.Exp(Math.Log(0.001d) / ((double)t60Seconds * sampleRate));
            double envelope = 1d;
            for (int index = 0; index < frames; ++index)
            {
                double gain;
                if (index < attackFrames)
                {
                    gain = (double)index / attackFrames;
                }
                else
                {
                    gain = envelope;
                    envelope *= decayPerSample;
                }

                buffer[index] = (float)(gain * Math.Sin(phaseStep * index));
            }

            return buffer;
        }

        private static float[] InterleaveOppositeStereo(float[] mono)
        {
            int length = mono.Length;
            float[] stereo = new float[length * 2];
            for (int index = 0; index < length; ++index)
            {
                stereo[index * 2] = mono[index];
                stereo[(index * 2) + 1] = -mono[index];
            }

            return stereo;
        }

        private static double CentsError(double measuredHz, double expectedHz)
        {
            return Math.Abs(1200d * Math.Log(measuredHz / expectedHz) / Math.Log(2d));
        }

        [Test]
        public void SilenceMeasuresZeroLevelAndNegativeInfinityDecibels()
        {
            float[] silence = new float[1024];

            AudioLevelSummary summary = AudioMeasure.MeasureLevel(silence);

            Assert.That(summary.FrameCount, Is.EqualTo(1024));
            Assert.That(summary.Channels, Is.EqualTo(1));
            Assert.That(summary.HasNonFinite, Is.False);
            Assert.That(summary.Rms, Is.Zero);
            Assert.That(summary.Peak, Is.Zero);
            Assert.That(summary.DcOffset, Is.Zero);
            Assert.That(summary.CrestFactor, Is.Zero);
            Assert.That(summary.CrestDecibels, Is.Zero);
            Assert.That(float.IsNegativeInfinity(summary.RmsDecibels), Is.True);
            Assert.That(float.IsNegativeInfinity(summary.PeakDecibels), Is.True);
        }

        [TestCase(0.5f, TestName = "Positive constant DC measures unit crest and signed offset")]
        [TestCase(-0.25f, TestName = "Negative constant DC preserves sign and unit crest")]
        public void ConstantDcMeasuresExactOffsetAndUnitCrest(float dc)
        {
            float[] samples = new float[512];
            for (int index = 0, length = samples.Length; index < length; ++index)
            {
                samples[index] = dc;
            }

            AudioLevelSummary summary = AudioMeasure.MeasureLevel(samples);
            float magnitude = Math.Abs(dc);

            Assert.That(summary.HasNonFinite, Is.False);
            Assert.That(summary.Peak, Is.EqualTo(magnitude).Within(1e-6f));
            Assert.That(summary.Rms, Is.EqualTo(magnitude).Within(1e-6f));
            Assert.That(summary.DcOffset, Is.EqualTo(dc).Within(1e-6f));
            Assert.That(summary.CrestFactor, Is.EqualTo(1f).Within(1e-5f));
            Assert.That(summary.CrestDecibels, Is.EqualTo(0f).Within(1e-4f));
        }

        [TestCase(0.25f, TestName = "Sine at quarter scale measures sqrt(2) crest")]
        [TestCase(0.5f, TestName = "Sine at half scale measures sqrt(2) crest")]
        [TestCase(1.0f, TestName = "Sine at full scale measures sqrt(2) crest")]
        public void PureSineMeasuresAnalyticRmsPeakAndCrest(float amplitude)
        {
            // 4800 frames at 48 kHz holds exactly 48 cycles of 480 Hz.
            float[] sine = GenerateSine(480f, amplitude, 4800);

            AudioLevelSummary summary = AudioMeasure.MeasureLevel(sine);
            float expectedRms = (float)(amplitude / Math.Sqrt(2d));
            float expectedRmsDb = (float)(20d * Math.Log10(expectedRms));
            float expectedCrestDb = (float)(20d * Math.Log10(Math.Sqrt(2d)));

            Assert.That(summary.HasNonFinite, Is.False);
            Assert.That(summary.Peak, Is.EqualTo(amplitude).Within(1e-3f));
            Assert.That(summary.Rms, Is.EqualTo(expectedRms).Within(1e-4f));
            Assert.That(summary.RmsDecibels, Is.EqualTo(expectedRmsDb).Within(0.02f));
            Assert.That(summary.DcOffset, Is.EqualTo(0f).Within(1e-5f));
            Assert.That(summary.CrestFactor, Is.EqualTo((float)Math.Sqrt(2d)).Within(1e-3f));
            Assert.That(summary.CrestDecibels, Is.EqualTo(expectedCrestDb).Within(0.02f));
        }

        [Test]
        public void SquareWaveAndUnitImpulseMeasureAnalyticCrestFactors()
        {
            float[] square = new float[1024];
            for (int index = 0, length = square.Length; index < length; ++index)
            {
                square[index] = (index & 16) == 0 ? 0.8f : -0.8f;
            }

            AudioLevelSummary squareSummary = AudioMeasure.MeasureLevel(square);
            Assert.That(squareSummary.Peak, Is.EqualTo(0.8f).Within(1e-6f));
            Assert.That(squareSummary.Rms, Is.EqualTo(0.8f).Within(1e-6f));
            Assert.That(squareSummary.CrestFactor, Is.EqualTo(1f).Within(1e-5f));
            Assert.That(squareSummary.CrestDecibels, Is.EqualTo(0f).Within(1e-4f));

            float[] impulse = new float[1024];
            impulse[0] = 1f;
            AudioLevelSummary impulseSummary = AudioMeasure.MeasureLevel(impulse);
            Assert.That(impulseSummary.Peak, Is.EqualTo(1f).Within(1e-6f));
            Assert.That(impulseSummary.Rms, Is.EqualTo(1f / 32f).Within(1e-6f));
            Assert.That(impulseSummary.CrestFactor, Is.EqualTo(32f).Within(1e-4f));
            Assert.That(impulseSummary.CrestDecibels, Is.EqualTo((float)(20d * Math.Log10(32d))).Within(0.01f));
        }

        [Test]
        public void StereoOppositeDcOffsetsDoNotCancelEachOtherOut()
        {
            float[] stereo = new float[256];
            for (int frame = 0; frame < 128; ++frame)
            {
                stereo[frame * 2] = 0.4f;
                stereo[(frame * 2) + 1] = -0.4f;
            }

            AudioLevelSummary summary = AudioMeasure.MeasureLevel(stereo, channels: 2);

            Assert.That(summary.FrameCount, Is.EqualTo(128));
            Assert.That(summary.Channels, Is.EqualTo(2));
            Assert.That(Math.Abs(summary.DcOffset), Is.EqualTo(0.4f).Within(1e-5f));
        }

        [TestCase(1, 1f, 0f, 0f, TestName = "One channel loses nothing in mono")]
        [TestCase(2, 1f, 0f, 0f, TestName = "Two equal channels lose nothing in mono")]
        [TestCase(2, 0f, 0.8f, 3.0103f, TestName = "Two unrelated channels lose 3 dB in mono")]
        [TestCase(2, 0f, 0f, 3.0103f, TestName = "A sound in one of two channels loses 3 dB in mono")]
        [TestCase(2, -0.5f, 0f, 10f, TestName = "A channel against a louder one loses 10 dB in mono")]
        [TestCase(2, -1f, 0f, float.PositiveInfinity, TestName = "Two mirrored channels lose everything in mono")]
        [TestCase(4, 1f, 0f, 0f, TestName = "Four equal channels lose nothing in mono")]
        [TestCase(4, 0f, 0f, 6.0206f, TestName = "A sound in one of four channels loses 6 dB in mono")]
        public void MonoLossIsHowMuchQuieterTheMixOfTheChannelsIs(int channels, float sameWave, float quarterCycleLater, float expectedDecibels)
        {
            // Whole cycles, so a wave and the same wave a quarter cycle later are unrelated.
            const int frames = 4_800;
            float[] sine = GenerateSine(1_000f, 0.8f, frames);
            float[] later = GenerateSine(1_000f, 1f, frames, SampleRate, Math.PI / 2d);
            float[] samples = new float[1 + (frames * channels) + 1];
            samples[0] = float.NaN;
            samples[samples.Length - 1] = float.NaN;
            for (int frame = 0; frame < frames; ++frame)
            {
                for (int channel = 0; channel < channels; ++channel)
                {
                    samples[1 + (frame * channels) + channel] = channel == 0 ? sine[frame] : (sine[frame] * sameWave) + (later[frame] * quarterCycleLater);
                }
            }

            Assert.That(AudioMeasure.TryMeasureMonoLossDecibels(samples, 1, samples.Length - 2, out float loss, channels), Is.True);
            Assert.That(loss, float.IsPositiveInfinity(expectedDecibels) ? Is.EqualTo(expectedDecibels) : Is.EqualTo(expectedDecibels).Within(1e-3f));
            Assert.That(AudioMeasure.TryMeasureMonoLossDecibels(samples, out _, channels), Is.False, "a sample that is not finite has no level");
        }

        [Test]
        public void MonoLossRefusesWhatHasNoLevel()
        {
            float loss = 1f;
            Assert.That(AudioMeasure.TryMeasureMonoLossDecibels(null, out loss), Is.False, "no buffer");
            Assert.That(loss, Is.Zero);
            Assert.That(AudioMeasure.TryMeasureMonoLossDecibels(new float[64], out _), Is.False, "silence");
            Assert.That(AudioMeasure.TryMeasureMonoLossDecibels(new float[] { 1f, 1f, 1f }, out _), Is.False, "half a frame");
            Assert.That(AudioMeasure.TryMeasureMonoLossDecibels(new float[] { 1f, 1f }, 1, 2, out _), Is.False, "past the end");
            Assert.That(AudioMeasure.TryMeasureMonoLossDecibels(new float[] { 1f, float.PositiveInfinity }, out _), Is.False, "infinity");
            Assert.That(AudioMeasure.TryMeasureMonoLossDecibels(new float[] { float.MaxValue, float.MaxValue }, out loss), Is.True, "the loudest samples");
            Assert.That(loss, Is.Zero);
        }

        [TestCase(float.NaN, TestName = "NaN sample sets HasNonFinite")]
        [TestCase(float.PositiveInfinity, TestName = "Positive infinity sample sets HasNonFinite")]
        [TestCase(float.NegativeInfinity, TestName = "Negative infinity sample sets HasNonFinite")]
        public void NonFiniteSamplesAreFlaggedAndRefusedByTryMeasures(float poison)
        {
            float[] signal = GenerateSine(440f, 0.5f, 4096);
            signal[2048] = poison;

            AudioLevelSummary summary = AudioMeasure.MeasureLevel(signal);
            Assert.That(summary.HasNonFinite, Is.True);

            Assert.That(AudioMeasure.TryMeasureSpectralCentroid(signal, SampleRate, out float centroid), Is.False);
            Assert.That(centroid, Is.Zero);
            Assert.That(AudioMeasure.TryMeasureSpectralFlatness(signal, SampleRate, out float flatness), Is.False);
            Assert.That(flatness, Is.Zero);
            Assert.That(AudioMeasure.TryMeasureBandEnergyFraction(signal, SampleRate, 100f, 1000f, out float bandFraction), Is.False);
            Assert.That(bandFraction, Is.Zero);
            Assert.That(AudioMeasure.TryMeasureSpectralSlopeDecibelsPerOctave(signal, SampleRate, 100f, 10_000f, out float slope), Is.False);
            Assert.That(slope, Is.Zero);
            Assert.That(AudioMeasure.TryMeasureAliasFloorDecibels(signal, SampleRate, 440f, out float aliasDb), Is.False);
            Assert.That(aliasDb, Is.Zero);
            Assert.That(AudioMeasure.TryMeasureT60Seconds(signal, SampleRate, out float t60), Is.False);
            Assert.That(t60, Is.Zero);
            Assert.That(AudioMeasure.TryMeasurePitchHz(signal, SampleRate, out float pitch), Is.False);
            Assert.That(pitch, Is.Zero);
            Assert.That(AudioMeasure.TryMeasureAttackSeconds(signal, SampleRate, out float attack), Is.False);
            Assert.That(attack, Is.Zero);
            Assert.That(AudioMeasure.TryMeasureLoopSeam(signal, out AudioLoopSeam seam), Is.False);
            Assert.That(seam, Is.EqualTo(new AudioLoopSeam()));
        }

        [Test]
        public void InvalidLayoutsReturnEmptyLevelAndFalseFromTryMeasures()
        {
            float[] misaligned = new float[5];

            AudioLevelSummary nullBuffer = AudioMeasure.MeasureLevel(null);
            Assert.That(nullBuffer.FrameCount, Is.Zero);

            AudioLevelSummary empty = AudioMeasure.MeasureLevel(Array.Empty<float>());
            Assert.That(empty.FrameCount, Is.Zero);

            AudioLevelSummary badChannels = AudioMeasure.MeasureLevel(misaligned, channels: 0);
            Assert.That(badChannels.FrameCount, Is.Zero);

            AudioLevelSummary oddStereo = AudioMeasure.MeasureLevel(misaligned, channels: 2);
            Assert.That(oddStereo.FrameCount, Is.Zero);

            AudioLevelSummary badSlice = AudioMeasure.MeasureLevel(misaligned, offset: 3, count: 4);
            Assert.That(badSlice.FrameCount, Is.Zero);

            AudioLevelSummary overflowSlice = AudioMeasure.MeasureLevel(misaligned, offset: int.MaxValue, count: 2);
            Assert.That(overflowSlice.FrameCount, Is.Zero);

            Assert.That(AudioMeasure.TryMeasureSpectralCentroid(null, SampleRate, out _), Is.False);
            Assert.That(AudioMeasure.TryMeasureSpectralCentroid(misaligned, SampleRate, out _, channels: 2), Is.False);
            Assert.That(AudioMeasure.TryMeasureSpectralCentroid(new float[64], 0, out _), Is.False);
            Assert.That(AudioMeasure.TryMeasureLoopSeam(new float[1], out _), Is.False);

            // Valid slice isolates the inner sine window from outer silence/poison.
            float[] padded = new float[10_000];
            padded[0] = float.NaN;
            padded[padded.Length - 1] = float.PositiveInfinity;
            float[] innerSine = GenerateSine(1000f, 0.5f, 4096);
            Array.Copy(innerSine, 0, padded, 1000, innerSine.Length);

            AudioLevelSummary sliceLevel = AudioMeasure.MeasureLevel(padded, offset: 1000, count: innerSine.Length);
            Assert.That(sliceLevel.HasNonFinite, Is.False);
            Assert.That(sliceLevel.Peak, Is.EqualTo(0.5f).Within(1e-3f));

            Assert.That(AudioMeasure.TryMeasureSpectralCentroid(padded, offset: 1000, count: innerSine.Length, SampleRate, out float sliceCentroid), Is.True);
            Assert.That(sliceCentroid, Is.EqualTo(1000f).Within(10f));
        }

        [TestCase(220f, TestName = "Spectral centroid of 220 Hz sine matches frequency")]
        [TestCase(440f, TestName = "Spectral centroid of 440 Hz sine matches frequency")]
        [TestCase(1000f, TestName = "Spectral centroid of 1000 Hz sine matches frequency")]
        [TestCase(4000f, TestName = "Spectral centroid of 4000 Hz sine matches frequency")]
        [TestCase(10000f, TestName = "Spectral centroid of 10 kHz sine matches frequency")]
        public void PureSineSpectralCentroidMatchesFrequency(float frequencyHz)
        {
            float[] sine = GenerateSine(frequencyHz, 0.8f, SampleRate / 2);

            bool ok = AudioMeasure.TryMeasureSpectralCentroid(sine, SampleRate, out float centroidHz);

            Assert.That(ok, Is.True);
            float tolerance = Math.Max(5f, frequencyHz * 0.01f);
            Assert.That(centroidHz, Is.EqualTo(frequencyHz).Within(tolerance));
        }

        [Test]
        public void TwoEqualSinesAndWhiteNoiseMeasureExpectedSpectralCentroid()
        {
            int frames = SampleRate;
            float[] dual = new float[frames];
            double stepLow = 2d * Math.PI * 500d / SampleRate;
            double stepHigh = 2d * Math.PI * 1500d / SampleRate;
            for (int index = 0; index < frames; ++index)
            {
                dual[index] = (float)((0.5d * Math.Sin(stepLow * index)) + (0.5d * Math.Sin(stepHigh * index)));
            }

            Assert.That(AudioMeasure.TryMeasureSpectralCentroid(dual, SampleRate, out float dualCentroid), Is.True);
            Assert.That(dualCentroid, Is.EqualTo(1000f).Within(15f));

            float[] white = GenerateWhiteNoise(0x1234_5678UL, SampleRate * 2);
            Assert.That(AudioMeasure.TryMeasureSpectralCentroid(white, SampleRate, out float whiteCentroid), Is.True);
            Assert.That(whiteCentroid, Is.EqualTo(SampleRate * 0.25f).Within(SampleRate * 0.015f));
        }

        [Test]
        public void OppositePhaseStereoSinePreservesSpectralCentroidAndPitch()
        {
            float[] stereo = InterleaveOppositeStereo(GenerateSine(1000f, 0.7f, 16_384));

            Assert.That(AudioMeasure.TryMeasureSpectralCentroid(stereo, SampleRate, out float centroidHz, channels: 2), Is.True);
            Assert.That(centroidHz, Is.EqualTo(1000f).Within(10f));

            Assert.That(AudioMeasure.TryMeasurePitchHz(stereo, SampleRate, out float pitchHz, channels: 2), Is.True);
            Assert.That(CentsError(pitchHz, 1000d), Is.LessThan(5d));
        }

        [Test]
        public void SpectralFlatnessSeparatesPureToneFromWhiteNoise()
        {
            float[] sine = GenerateSine(1000f, 0.8f, 16_384);
            float[] white = GenerateWhiteNoise(0xCAFE_BABEUL, SampleRate * 2);

            Assert.That(AudioMeasure.TryMeasureSpectralFlatness(sine, SampleRate, out float toneFlatness), Is.True);
            Assert.That(AudioMeasure.TryMeasureSpectralFlatness(white, SampleRate, out float noiseFlatness), Is.True);

            Assert.That(toneFlatness, Is.LessThan(0.01f));
            Assert.That(noiseFlatness, Is.GreaterThan(0.85f));
            Assert.That(noiseFlatness, Is.LessThanOrEqualTo(1.001f));
        }

        [Test]
        public void BandEnergyFractionMeasuresToneAndWhiteNoiseBands()
        {
            float[] sine = GenerateSine(1000f, 0.8f, 16_384);
            Assert.That(AudioMeasure.TryMeasureBandEnergyFraction(sine, SampleRate, 800f, 1200f, out float inBand), Is.True);
            Assert.That(AudioMeasure.TryMeasureBandEnergyFraction(sine, SampleRate, 5000f, 24_000f, out float highBand), Is.True);
            Assert.That(inBand, Is.GreaterThan(0.99f));
            Assert.That(highBand, Is.LessThan(0.001f));

            float[] white = GenerateWhiteNoise(0x9999_1111UL, SampleRate * 2);
            Assert.That(AudioMeasure.TryMeasureBandEnergyFraction(white, SampleRate, 0f, 12_000f, out float lowerHalf), Is.True);
            Assert.That(AudioMeasure.TryMeasureBandEnergyFraction(white, SampleRate, 6000f, 12_000f, out float quarterBand), Is.True);
            Assert.That(lowerHalf, Is.EqualTo(0.50f).Within(0.04f));
            Assert.That(quarterBand, Is.EqualTo(0.25f).Within(0.04f));

            Assert.That(AudioMeasure.TryMeasureBandEnergyFraction(sine, SampleRate, 2000f, 1000f, out _), Is.False);
            Assert.That(AudioMeasure.TryMeasureBandEnergyFraction(sine, SampleRate, -10f, 1000f, out _), Is.False);
        }

        [Test]
        public void SpectralSlopeMatchesWhitePinkAndBrownNoise()
        {
            int frames = SampleRate * 4;
            float[] white = GenerateWhiteNoise(0xA11C_E001UL, frames);
            float[] pink = GenerateKelletPinkNoise(0xA11C_E002UL, frames);
            float[] brown = GenerateBrownNoise(0xA11C_E003UL, frames);

            Assert.That(AudioMeasure.TryMeasureSpectralSlopeDecibelsPerOctave(white, SampleRate, 100f, 10_000f, out float whiteSlope), Is.True);
            Assert.That(AudioMeasure.TryMeasureSpectralSlopeDecibelsPerOctave(pink, SampleRate, 100f, 10_000f, out float pinkSlope), Is.True);
            Assert.That(AudioMeasure.TryMeasureSpectralSlopeDecibelsPerOctave(brown, SampleRate, 100f, 10_000f, out float brownSlope), Is.True);

            Assert.That(whiteSlope, Is.EqualTo(0f).Within(0.4f));
            Assert.That(pinkSlope, Is.EqualTo(-3.01f).Within(0.35f));
            Assert.That(brownSlope, Is.EqualTo(-6.02f).Within(0.5f));
        }

        [TestCase(-20f, TestName = "Alias floor measures planted -20 dB inharmonic tone")]
        [TestCase(-40f, TestName = "Alias floor measures planted -40 dB inharmonic tone")]
        [TestCase(-60f, TestName = "Alias floor measures planted -60 dB inharmonic tone")]
        public void AliasFloorMeasuresPlantedInharmonicToneAccurately(float plantedDecibels)
        {
            int frames = 16_384;
            float aliasAmplitude = (float)Math.Pow(10d, plantedDecibels / 20d);
            float[] signal = GenerateSine(440f, 1f, frames);
            // 3300 Hz = 7.5 * 440 Hz sits halfway between the 7th (3080 Hz) and 8th (3520 Hz) harmonics.
            double aliasStep = 2d * Math.PI * 3300d / SampleRate;
            for (int index = 0; index < frames; ++index)
            {
                signal[index] += (float)(aliasAmplitude * Math.Sin(aliasStep * index));
            }

            bool ok = AudioMeasure.TryMeasureAliasFloorDecibels(signal, SampleRate, 440f, out float aliasFloorDb);

            Assert.That(ok, Is.True);
            Assert.That(aliasFloorDb, Is.EqualTo(plantedDecibels).Within(0.5f));
        }

        [Test]
        public void AliasFloorSeparatesBandlimitedSawtoothFromNaiveSawtooth()
        {
            // 1733 Hz is non-divisor of 48 kHz so naive sawtooth aliases land between true harmonics.
            int frames = 16_384;
            float[] bandlimited = GenerateBandlimitedSawtooth(1733f, frames);
            float[] naive = GenerateNaiveSawtooth(1733f, frames);
            float[] pureSine = GenerateSine(1733f, 1f, frames);

            Assert.That(AudioMeasure.TryMeasureAliasFloorDecibels(pureSine, SampleRate, 1733f, out float sineAliasDb), Is.True);
            Assert.That(AudioMeasure.TryMeasureAliasFloorDecibels(bandlimited, SampleRate, 1733f, out float cleanAliasDb), Is.True);
            Assert.That(AudioMeasure.TryMeasureAliasFloorDecibels(naive, SampleRate, 1733f, out float naiveAliasDb), Is.True);

            Assert.That(sineAliasDb, Is.LessThan(-80f));
            Assert.That(cleanAliasDb, Is.LessThan(-75f));
            Assert.That(naiveAliasDb, Is.GreaterThan(-20f));

            float highCutoff = Math.Min(20f * 1733f, SampleRate * 0.25f);
            Assert.That(AudioMeasure.TryMeasureAliasFloorDecibels(bandlimited, SampleRate, 1733f, highCutoff, out float cleanHighDb), Is.True);
            Assert.That(AudioMeasure.TryMeasureAliasFloorDecibels(naive, SampleRate, 1733f, highCutoff, out float naiveHighDb), Is.True);
            Assert.That(cleanHighDb, Is.LessThan(-75f));
            Assert.That(naiveHighDb, Is.GreaterThan(-25f));
        }

        [TestCase(0.05f, 0.2f, TestName = "T60 measures 50 ms exponential sine decay")]
        [TestCase(0.25f, 0.6f, TestName = "T60 measures 250 ms exponential sine decay")]
        [TestCase(1.0f, 1.5f, TestName = "T60 measures 1.0 s exponential sine decay")]
        public void T60MeasuresExponentialSineDecayAccurately(float authoredT60, float durationSeconds)
        {
            int frames = (int)Math.Round(durationSeconds * SampleRate);
            float[] decaying = GenerateDecayingSine(440f, authoredT60, frames);

            bool ok = AudioMeasure.TryMeasureT60Seconds(decaying, SampleRate, out float measuredT60);

            Assert.That(ok, Is.True);
            Assert.That(measuredT60, Is.EqualTo(authoredT60).Within(authoredT60 * 0.05f));
        }

        [Test]
        public void T60HandlesAttackRampDecayingNoiseAndPartialCaptures()
        {
            // Decaying noise burst
            int noiseFrames = SampleRate;
            float[] noise = GenerateWhiteNoise(0xBEEF_0042UL, noiseFrames);
            double decayPerSample = Math.Exp(Math.Log(0.001d) / (0.30d * SampleRate));
            double env = 1d;
            for (int index = 0; index < noiseFrames; ++index)
            {
                noise[index] = (float)(noise[index] * env);
                env *= decayPerSample;
            }

            Assert.That(AudioMeasure.TryMeasureT60Seconds(noise, SampleRate, out float noiseT60), Is.True);
            Assert.That(noiseT60, Is.EqualTo(0.30f).Within(0.04f));

            // 20 ms attack followed by 0.40 s T60
            int attackFrames = SampleRate / 50;
            float[] withAttack = GenerateDecayingSine(440f, 0.40f, SampleRate, SampleRate, attackFrames);
            Assert.That(AudioMeasure.TryMeasureT60Seconds(withAttack, SampleRate, out float attackT60), Is.True);
            Assert.That(attackT60, Is.EqualTo(0.40f).Within(0.04f));

            // Partial capture: 0.5 s of a 1.0 s decay (30 dB total drop)
            float[] partial30Db = GenerateDecayingSine(440f, 1.0f, SampleRate / 2);
            Assert.That(AudioMeasure.TryMeasureT60Seconds(partial30Db, SampleRate, out float partial30T60), Is.True);
            Assert.That(partial30T60, Is.EqualTo(1.0f).Within(0.10f));

            // Short partial capture: 0.3 s of a 1.0 s decay (18 dB total drop)
            float[] partial18Db = GenerateDecayingSine(440f, 1.0f, (int)(SampleRate * 0.3));
            Assert.That(AudioMeasure.TryMeasureT60Seconds(partial18Db, SampleRate, out float partial18T60), Is.True);
            Assert.That(partial18T60, Is.EqualTo(1.0f).Within(0.15f));
        }

        [Test]
        public void T60RejectsSteadySignalsGatedFlatBurstsAndSilence()
        {
            float[] steadySine = GenerateSine(440f, 0.8f, SampleRate);
            float[] steadyNoise = GenerateWhiteNoise(0x1010_2020UL, SampleRate);
            float[] silence = new float[SampleRate];
            float[] gatedBurst = new float[SampleRate];
            float[] halfSine = GenerateSine(440f, 0.8f, SampleRate / 2);
            Array.Copy(halfSine, 0, gatedBurst, 0, halfSine.Length);

            Assert.That(AudioMeasure.TryMeasureT60Seconds(steadySine, SampleRate, out _), Is.False);
            Assert.That(AudioMeasure.TryMeasureT60Seconds(steadyNoise, SampleRate, out _), Is.False);
            Assert.That(AudioMeasure.TryMeasureT60Seconds(silence, SampleRate, out _), Is.False);
            Assert.That(AudioMeasure.TryMeasureT60Seconds(gatedBurst, SampleRate, out _), Is.False);
        }

        [TestCase(65.41f, TestName = "Pitch measures C2 (65.41 Hz) within 5 cents")]
        [TestCase(110f, TestName = "Pitch measures A2 (110 Hz) within 5 cents")]
        [TestCase(261.63f, TestName = "Pitch measures C4 (261.63 Hz) within 5 cents")]
        [TestCase(440f, TestName = "Pitch measures A4 (440 Hz) within 5 cents")]
        [TestCase(1000f, TestName = "Pitch measures 1000 Hz within 5 cents")]
        [TestCase(1997f, TestName = "Pitch measures 1997 Hz within 5 cents")]
        public void PitchMeasuresPureSinesWithinFiveCents(float expectedHz)
        {
            float[] sine = GenerateSine(expectedHz, 0.8f, 8192);

            bool ok = AudioMeasure.TryMeasurePitchHz(sine, SampleRate, out float measuredHz);

            Assert.That(ok, Is.True);
            Assert.That(CentsError(measuredHz, expectedHz), Is.LessThan(5d));
        }

        [TestCase(110f, TestName = "Pitch finds fundamental of 110 Hz sawtooth without octave error")]
        [TestCase(220f, TestName = "Pitch finds fundamental of 220 Hz sawtooth without octave error")]
        [TestCase(440f, TestName = "Pitch finds fundamental of 440 Hz sawtooth without octave error")]
        public void PitchFindsFundamentalOfHarmonicSawtooth(float expectedHz)
        {
            float[] saw = GenerateBandlimitedSawtooth(expectedHz, 8192);

            bool ok = AudioMeasure.TryMeasurePitchHz(saw, SampleRate, out float measuredHz);

            Assert.That(ok, Is.True);
            Assert.That(CentsError(measuredHz, expectedHz), Is.LessThan(5d));
        }

        [Test]
        public void PitchMeasuresDecayingToneAndRejectsUnpitchedSignals()
        {
            float[] pluck = GenerateDecayingSine(220f, 0.25f, SampleRate / 2);
            Assert.That(AudioMeasure.TryMeasurePitchHz(pluck, SampleRate, out float pluckHz), Is.True);
            Assert.That(CentsError(pluckHz, 220d), Is.LessThan(10d));

            float[] white = GenerateWhiteNoise(0x7777_8888UL, 8192);
            float[] silence = new float[8192];
            float[] dc = new float[8192];
            for (int index = 0, length = dc.Length; index < length; ++index)
            {
                dc[index] = 0.5f;
            }

            Assert.That(AudioMeasure.TryMeasurePitchHz(white, SampleRate, out _), Is.False);
            Assert.That(AudioMeasure.TryMeasurePitchHz(silence, SampleRate, out _), Is.False);
            Assert.That(AudioMeasure.TryMeasurePitchHz(dc, SampleRate, out _), Is.False);
        }

        [TestCase(0.001f, TestName = "Attack time measures 1 ms exponential rise within one sample")]
        [TestCase(0.010f, TestName = "Attack time measures 10 ms exponential rise within one sample")]
        [TestCase(0.100f, TestName = "Attack time measures 100 ms exponential rise within one sample")]
        [TestCase(1.000f, TestName = "Attack time measures 1 s exponential rise within one sample")]
        public void AttackTimeMatchesExponentialRiseWithinOneSample(float authoredSeconds)
        {
            // 1 - exp(-ln(10) * t / T) reaches 0.90 at t = T; 7 * T brings the tail to 1.0f in float32.
            int frames = Math.Max(SampleRate / 10, (int)Math.Ceiling(authoredSeconds * SampleRate * 7d));
            float[] envelope = new float[frames];
            double rate = Math.Log(10d) / ((double)authoredSeconds * SampleRate);
            for (int index = 0; index < frames; ++index)
            {
                envelope[index] = (float)(1d - Math.Exp(-rate * index));
            }

            bool ok = AudioMeasure.TryMeasureAttackSeconds(envelope, SampleRate, out float measuredSeconds);

            Assert.That(ok, Is.True);
            Assert.That(measuredSeconds, Is.EqualTo(authoredSeconds).Within(1.5f / SampleRate));
        }

        [Test]
        public void AttackTimeHandlesInstantStepAndRejectsSilenceOrBadThreshold()
        {
            float[] impulse = new float[256];
            impulse[0] = 1f;

            Assert.That(AudioMeasure.TryMeasureAttackSeconds(impulse, SampleRate, out float attack), Is.True);
            Assert.That(attack, Is.Zero);

            Assert.That(AudioMeasure.TryMeasureAttackSeconds(new float[256], SampleRate, out _), Is.False);
            Assert.That(AudioMeasure.TryMeasureAttackSeconds(impulse, SampleRate, out _, thresholdFraction: 0f), Is.False);
            Assert.That(AudioMeasure.TryMeasureAttackSeconds(impulse, SampleRate, out _, thresholdFraction: 1.5f), Is.False);
        }

        [Test]
        public void LoopSeamDistinguishesSeamlessLoopFromDiscontinuousCutAndInteriorClick()
        {
            // Seamless: exactly 10 cycles in 480 frames.
            int frames = 480;
            float[] seamless = new float[frames];
            double step = 2d * Math.PI * 10d / frames;
            for (int index = 0; index < frames; ++index)
            {
                seamless[index] = (float)Math.Sin(step * index);
            }

            Assert.That(AudioMeasure.TryMeasureLoopSeam(seamless, out AudioLoopSeam goodSeam), Is.True);
            Assert.That(goodSeam.SeamStep, Is.EqualTo(Math.Abs(seamless[frames - 1] - seamless[0])).Within(1e-6f));
            Assert.That(goodSeam.Ratio, Is.LessThanOrEqualTo(1.01f));

            // Discontinuous: cosine shifted or half-cycle cut jumping from -1 to +1 at the boundary.
            float[] broken = new float[frames];
            double brokenStep = 2d * Math.PI * 10.5d / frames;
            for (int index = 0; index < frames; ++index)
            {
                broken[index] = (float)Math.Cos(brokenStep * index);
            }

            Assert.That(AudioMeasure.TryMeasureLoopSeam(broken, out AudioLoopSeam badSeam), Is.True);
            Assert.That(badSeam.SeamStep, Is.GreaterThan(1.9f));
            Assert.That(badSeam.Ratio, Is.GreaterThan(5f));

            // Stereo: seamless left, broken right — worst channel must surface.
            float[] stereo = new float[frames * 2];
            for (int index = 0; index < frames; ++index)
            {
                stereo[index * 2] = seamless[index];
                stereo[(index * 2) + 1] = broken[index];
            }

            Assert.That(AudioMeasure.TryMeasureLoopSeam(stereo, out AudioLoopSeam stereoSeam, channels: 2), Is.True);
            Assert.That(stereoSeam.Ratio, Is.GreaterThan(5f));

            // Interior click on seamless loop: MaxOrdinaryStep exceeds 3x Percentile99Step.
            float[] clicked = (float[])seamless.Clone();
            clicked[200] += 0.6f;
            Assert.That(AudioMeasure.TryMeasureLoopSeam(clicked, out AudioLoopSeam clickSeam), Is.True);
            Assert.That(clickSeam.MaxOrdinaryStep, Is.GreaterThan(3f * clickSeam.Percentile99Step));

            // Silent buffer: zero seam step and zero ratio.
            Assert.That(AudioMeasure.TryMeasureLoopSeam(new float[64], out AudioLoopSeam silentSeam), Is.True);
            Assert.That(silentSeam.SeamStep, Is.Zero);
            Assert.That(silentSeam.Percentile99Step, Is.Zero);
            Assert.That(silentSeam.Ratio, Is.Zero);
        }

        [Test]
        public void ShortNonPowerOfTwoSlicesMeasureCentroidAndFlatnessAndRejectDcOrSilence()
        {
            float[] shortSine = GenerateSine(1000f, 0.75f, 500);

            Assert.That(AudioMeasure.TryMeasureSpectralCentroid(shortSine, SampleRate, out float centroidHz), Is.True);
            Assert.That(centroidHz, Is.EqualTo(1000f).Within(30f));

            Assert.That(AudioMeasure.TryMeasureSpectralFlatness(shortSine, SampleRate, out float flatness), Is.True);
            Assert.That(flatness, Is.LessThan(0.05f));

            float[] silence = new float[512];
            float[] dc = new float[500];
            for (int index = 0, length = dc.Length; index < length; ++index)
            {
                dc[index] = 0.3f;
            }

            Assert.That(AudioMeasure.TryMeasureSpectralCentroid(silence, SampleRate, out _), Is.False);
            Assert.That(AudioMeasure.TryMeasureSpectralCentroid(dc, SampleRate, out _), Is.False);
            Assert.That(AudioMeasure.TryMeasureSpectralFlatness(silence, SampleRate, out _), Is.False);
            Assert.That(AudioMeasure.TryMeasureSpectralFlatness(dc, SampleRate, out _), Is.False);
            Assert.That(AudioMeasure.TryMeasureSpectralCentroid(new float[8], SampleRate, out _), Is.False);

            // Adding a large DC offset to a sine wave must not pull its spectral centroid down.
            float[] sineWithDc = GenerateSine(1000f, 0.5f, 8192);
            for (int index = 0, length = sineWithDc.Length; index < length; ++index)
            {
                sineWithDc[index] += 0.5f;
            }

            Assert.That(AudioMeasure.TryMeasureSpectralCentroid(sineWithDc, SampleRate, out float dcRemovedCentroid), Is.True);
            Assert.That(dcRemovedCentroid, Is.EqualTo(1000f).Within(10f));
        }

        [Test]
        public void PitchHandlesLeadingAndTrailingSilenceAndEnforcesFrequencyBounds()
        {
            float[] burst = GenerateSine(440f, 0.8f, 6000);
            float[] leadingSilence = new float[SampleRate];
            Array.Copy(burst, 0, leadingSilence, SampleRate / 2, burst.Length);

            Assert.That(AudioMeasure.TryMeasurePitchHz(leadingSilence, SampleRate, out float delayedHz), Is.True);
            Assert.That(CentsError(delayedHz, 440d), Is.LessThan(5d));

            float[] trailingSilence = new float[SampleRate];
            Array.Copy(burst, 0, trailingSilence, 0, burst.Length);
            Assert.That(AudioMeasure.TryMeasurePitchHz(trailingSilence, SampleRate, out float earlyHz), Is.True);
            Assert.That(CentsError(earlyHz, 440d), Is.LessThan(5d));

            // Out-of-bounds pitch and invalid bounds return false.
            Assert.That(AudioMeasure.TryMeasurePitchHz(burst, SampleRate, out _, minimumHz: 600f, maximumHz: 2000f), Is.False);
            Assert.That(AudioMeasure.TryMeasurePitchHz(burst, SampleRate, out _, minimumHz: 500f, maximumHz: 400f), Is.False);
            Assert.That(AudioMeasure.TryMeasurePitchHz(burst, SampleRate, out _, minimumHz: 0f, maximumHz: 1000f), Is.False);
            Assert.That(AudioMeasure.TryMeasurePitchHz(burst, SampleRate, out _, minimumHz: 50f, maximumHz: 25_000f), Is.False);
        }

        [Test]
        public void T60HandlesMultiModeResonatorAndOppositePhaseStereoAndRejectsGrowth()
        {
            // Two-mode resonator (T60 = 0.25 s and 0.35 s) must measure cleanly between the two mode decays.
            int frames = SampleRate;
            float[] modeA = GenerateDecayingSine(440f, 0.25f, frames);
            float[] modeB = GenerateDecayingSine(731f, 0.35f, frames);
            float[] multiMode = new float[frames];
            for (int index = 0; index < frames; ++index)
            {
                multiMode[index] = (modeA[index] * 0.5f) + (modeB[index] * 0.5f);
            }

            Assert.That(AudioMeasure.TryMeasureT60Seconds(multiMode, SampleRate, out float multiT60), Is.True);
            Assert.That(multiT60, Is.InRange(0.23f, 0.37f));

            float[] stereoDecay = InterleaveOppositeStereo(GenerateDecayingSine(440f, 0.30f, frames));
            Assert.That(AudioMeasure.TryMeasureT60Seconds(stereoDecay, SampleRate, out float stereoT60, channels: 2), Is.True);
            Assert.That(stereoT60, Is.EqualTo(0.30f).Within(0.03f));

            float[] growing = new float[frames];
            for (int index = 0; index < frames; ++index)
            {
                growing[index] = (float)index / frames;
            }

            Assert.That(AudioMeasure.TryMeasureT60Seconds(growing, SampleRate, out _), Is.False);
        }

        [Test]
        public void WideChannelCountLevelAndResultStructEqualityWorkAsExpected()
        {
            const int channels = 20;
            const int frames = 32;
            float[] wide = new float[channels * frames];
            for (int frame = 0; frame < frames; ++frame)
            {
                wide[(frame * channels) + 19] = -0.5f;
            }

            AudioLevelSummary wideSummary = AudioMeasure.MeasureLevel(wide, channels);
            Assert.That(wideSummary.FrameCount, Is.EqualTo(frames));
            Assert.That(wideSummary.Channels, Is.EqualTo(channels));
            Assert.That(wideSummary.Peak, Is.EqualTo(0.5f).Within(1e-6f));
            Assert.That(wideSummary.DcOffset, Is.EqualTo(-0.5f).Within(1e-6f));

            AudioLevelSummary same = AudioMeasure.MeasureLevel(wide, channels);
            AudioLevelSummary different = AudioMeasure.MeasureLevel(new float[channels * frames], channels);
            Assert.That(wideSummary.Equals(same), Is.True);
            Assert.That(wideSummary.Equals((object)same), Is.True);
            Assert.That(wideSummary.GetHashCode(), Is.EqualTo(same.GetHashCode()));
            Assert.That(wideSummary.Equals(different), Is.False);

            float[] allNonFinite = { float.NaN, float.PositiveInfinity, float.NegativeInfinity, float.NaN };
            AudioLevelSummary poisonSummary = AudioMeasure.MeasureLevel(allNonFinite);
            Assert.That(poisonSummary.HasNonFinite, Is.True);
            Assert.That(poisonSummary.Rms, Is.Zero);
            Assert.That(poisonSummary.Peak, Is.Zero);
            Assert.That(poisonSummary.DcOffset, Is.Zero);

            AudioLoopSeam seamA = new(0.1f, 0.2f, 0.3f, 0.5f);
            AudioLoopSeam seamB = new(0.1f, 0.2f, 0.3f, 0.5f);
            AudioLoopSeam seamC = new(0.2f, 0.2f, 0.3f, 1.0f);
            Assert.That(seamA.Equals(seamB), Is.True);
            Assert.That(seamA.Equals((object)seamB), Is.True);
            Assert.That(seamA.GetHashCode(), Is.EqualTo(seamB.GetHashCode()));
            Assert.That(seamA.Equals(seamC), Is.False);
        }

        [Test]
        public void AliasFloorHandlesZeroPaddedShortBuffersAndLowFundamentalsAccurately()
        {
            // Zero-padded non-power-of-two buffers widen the Blackman-Harris main lobe proportionally to fftSize / windowLength.
            float[] shortSine = GenerateSine(1000f, 1f, 2050);
            Assert.That(AudioMeasure.TryMeasureAliasFloorDecibels(shortSine, SampleRate, 1000f, out float shortSineAlias), Is.True);
            Assert.That(shortSineAlias, Is.LessThan(-80f));

            float[] shortSaw = GenerateBandlimitedSawtooth(1733f, 2100);
            Assert.That(AudioMeasure.TryMeasureAliasFloorDecibels(shortSaw, SampleRate, 1733f, out float shortSawAlias), Is.True);
            Assert.That(shortSawAlias, Is.LessThan(-75f));

            // Low fundamentals grow the FFT window up to 16384 when enough frames exist.
            float[] bassSine = GenerateSine(65.41f, 1f, 16_384);
            Assert.That(AudioMeasure.TryMeasureAliasFloorDecibels(bassSine, SampleRate, 65.41f, out float bassSineAlias), Is.True);
            Assert.That(bassSineAlias, Is.LessThan(-80f));

            float[] bassSaw = GenerateBandlimitedSawtooth(65.41f, 16_384);
            Assert.That(AudioMeasure.TryMeasureAliasFloorDecibels(bassSaw, SampleRate, 65.41f, out float bassSawAlias), Is.True);
            Assert.That(bassSawAlias, Is.LessThan(-75f));

            float highCutoff = Math.Min(20f * 65.41f, SampleRate * 0.25f);
            Assert.That(AudioMeasure.TryMeasureAliasFloorDecibels(bassSaw, SampleRate, 65.41f, highCutoff, out float bassHighAlias), Is.True);
            Assert.That(bassHighAlias, Is.LessThan(-75f));

            // A 4096-frame 65.41 Hz buffer cannot separate adjacent harmonics without overlapping main lobes, so it refuses cleanly.
            float[] tooShortBass = GenerateSine(65.41f, 1f, 4096);
            Assert.That(AudioMeasure.TryMeasureAliasFloorDecibels(tooShortBass, SampleRate, 65.41f, out _), Is.False);
            Assert.That(AudioMeasure.TryMeasureAliasFloorDecibels(bassSine, SampleRate, 1e-6f, out _), Is.False);
        }

        [TestCase(48_000, 3850f, TestName = "Pitch measures 3850 Hz near upper bound at 48 kHz")]
        [TestCase(48_000, 3900f, TestName = "Pitch measures 3900 Hz near upper bound at 48 kHz")]
        [TestCase(48_000, 3950f, TestName = "Pitch measures 3950 Hz near upper bound at 48 kHz")]
        [TestCase(44_100, 3850f, TestName = "Pitch measures 3850 Hz near upper bound at 44.1 kHz")]
        [TestCase(44_100, 3900f, TestName = "Pitch measures 3900 Hz near upper bound at 44.1 kHz")]
        [TestCase(44_100, 3950f, TestName = "Pitch measures 3950 Hz near upper bound at 44.1 kHz")]
        [TestCase(44_100, 3990f, TestName = "Pitch measures 3990 Hz near upper bound at 44.1 kHz")]
        public void PitchInterpolatesAccuratelyAtTheMinimumLagBoundary(int sampleRate, float expectedHz)
        {
            float[] sine = GenerateSine(expectedHz, 0.8f, 8192, sampleRate);

            bool ok = AudioMeasure.TryMeasurePitchHz(sine, sampleRate, out float measuredHz);

            Assert.That(ok, Is.True);
            Assert.That(CentsError(measuredHz, expectedHz), Is.LessThan(5d));
        }

        [Test]
        public void PitchInterpolatesAtMaximumLagBoundaryAndHandlesTinyBoundsSafely()
        {
            // At 48 kHz with minimumHz = 110f, maxLag = 437 (109.84 Hz < 110 Hz); interpolation must recover 110.2 Hz.
            float[] lowSine = GenerateSine(110.2f, 0.8f, 8192, SampleRate);
            Assert.That(AudioMeasure.TryMeasurePitchHz(lowSine, SampleRate, out float measuredHz, minimumHz: 110f, maximumHz: 1000f), Is.True);
            Assert.That(CentsError(measuredHz, 110.2d), Is.LessThan(5d));

            // Extreme tiny frequency bounds must not overflow lag calculations.
            Assert.That(AudioMeasure.TryMeasurePitchHz(lowSine, SampleRate, out _, minimumHz: 1e-6f, maximumHz: 1e-5f), Is.False);
        }

        [Test]
        public void SpectralFlatnessIsScaleInvariantAndSlopeAndLoopSeamHandleEdgeCases()
        {
            float[] ultraQuietSine = GenerateSine(1000f, 1e-18f, 4096);
            Assert.That(AudioMeasure.TryMeasureSpectralFlatness(ultraQuietSine, SampleRate, out float quietFlatness), Is.True);
            Assert.That(quietFlatness, Is.LessThan(0.01f));

            // Spectral slope refuses silence, DC, and invalid/too-narrow bands.
            float[] silence = new float[4096];
            float[] dc = new float[4096];
            for (int index = 0, length = dc.Length; index < length; ++index)
            {
                dc[index] = 0.25f;
            }

            Assert.That(AudioMeasure.TryMeasureSpectralSlopeDecibelsPerOctave(silence, SampleRate, 100f, 10_000f, out _), Is.False);
            Assert.That(AudioMeasure.TryMeasureSpectralSlopeDecibelsPerOctave(dc, SampleRate, 100f, 10_000f, out _), Is.False);
            Assert.That(AudioMeasure.TryMeasureSpectralSlopeDecibelsPerOctave(ultraQuietSine, SampleRate, 1000f, 1050f, out _), Is.False);
            Assert.That(AudioMeasure.TryMeasureSpectralSlopeDecibelsPerOctave(ultraQuietSine, SampleRate, 0f, 10_000f, out _), Is.False);
            Assert.That(AudioMeasure.TryMeasureSpectralSlopeDecibelsPerOctave(ultraQuietSine, SampleRate, 100f, 30_000f, out _), Is.False);

            // Loop seam with zero ordinary 99th percentile and non-zero seam reports +Infinity ratio cleanly.
            float[] stepAtEnd = new float[200];
            stepAtEnd[stepAtEnd.Length - 1] = 1f;
            Assert.That(AudioMeasure.TryMeasureLoopSeam(stepAtEnd, out AudioLoopSeam infiniteRatio), Is.True);
            Assert.That(infiniteRatio.SeamStep, Is.EqualTo(1f).Within(1e-6f));
            Assert.That(infiniteRatio.Percentile99Step, Is.Zero);
            Assert.That(float.IsPositiveInfinity(infiniteRatio.Ratio), Is.True);

            // Alternating +/-float.MaxValue must never yield NaN in Percentile99Step or Ratio.
            float[] extreme = { float.MaxValue, -float.MaxValue, float.MaxValue, -float.MaxValue };
            Assert.That(AudioMeasure.TryMeasureLoopSeam(extreme, out AudioLoopSeam extremeSeam), Is.True);
            Assert.That(float.IsNaN(extremeSeam.Percentile99Step), Is.False);
            Assert.That(float.IsNaN(extremeSeam.Ratio), Is.False);

            // Subnormal stereo comparison must select the higher-ratio channel in double before narrowing to float.
            float[] subnormalStereo = new float[102 * 2];
            for (int frame = 0; frame < 101; ++frame)
            {
                bool odd = (frame & 1) != 0;
                subnormalStereo[frame * 2] = odd ? 2f * float.Epsilon : 0f;
                subnormalStereo[(frame * 2) + 1] = odd ? float.Epsilon : 0f;
            }

            subnormalStereo[101 * 2] = 1f;
            subnormalStereo[(101 * 2) + 1] = 1f;
            Assert.That(AudioMeasure.TryMeasureLoopSeam(subnormalStereo, out AudioLoopSeam subnormalSeam, channels: 2), Is.True);
            Assert.That(subnormalSeam.Percentile99Step, Is.EqualTo(float.Epsilon).Within(float.Epsilon * 0.5f));
        }

        [Test]
        public void NyquistEndpointsHarmonicFoldingAndPitchWorkBoundsBehaveCorrectly()
        {
            float[] nyquistAlt = new float[4096];
            for (int index = 0, length = nyquistAlt.Length; index < length; ++index)
            {
                nyquistAlt[index] = (index & 1) == 0 ? 1f : -1f;
            }

            // Band energy includes the Nyquist bin when lowHz == Nyquist (Blackman-Harris center bin holds ~49.9% of lobe power).
            Assert.That(AudioMeasure.TryMeasureBandEnergyFraction(nyquistAlt, SampleRate, 24_000f, 24_001f, out float nyquistFraction), Is.True);
            Assert.That(nyquistFraction, Is.EqualTo(0.499f).Within(0.02f));

            // Alias cutoff at exact Nyquist measures a non-harmonic Nyquist component.
            float[] withNyquistAlias = GenerateSine(1875f, 1f, 4096);
            for (int index = 0, length = withNyquistAlias.Length; index < length; ++index)
            {
                withNyquistAlias[index] += (index & 1) == 0 ? 0.1f : -0.1f;
            }

            Assert.That(AudioMeasure.TryMeasureAliasFloorDecibels(withNyquistAlias, SampleRate, 1875f, 24_000f, out float nyquistAliasDb), Is.True);
            Assert.That(nyquistAliasDb, Is.GreaterThan(-30f));

            // A 3rd harmonic folded across Nyquist (24001.5 -> 23998.5 Hz) stays unmasked; 16384 frames averages a full beat cycle.
            float[] foldedHarmonic = GenerateSine(8000.5f, 1f, 16_384);
            double foldedStep = 2d * Math.PI * 23_998.5d / SampleRate;
            for (int index = 0, length = foldedHarmonic.Length; index < length; ++index)
            {
                foldedHarmonic[index] += (float)(0.1d * Math.Sin(foldedStep * index));
            }

            Assert.That(AudioMeasure.TryMeasureAliasFloorDecibels(foldedHarmonic, SampleRate, 8000.5f, out float foldedAliasDb), Is.True);
            Assert.That(foldedAliasDb, Is.EqualTo(-20f).Within(1.5f));

            // Exact integer period (zero raw difference) is not perturbed out of bounds by asymmetric neighbors.
            float[] impulseTrain = new float[26];
            impulseTrain[1] = 1f;
            impulseTrain[13] = 1f;
            impulseTrain[25] = 1f;
            Assert.That(AudioMeasure.TryMeasurePitchHz(impulseTrain, SampleRate, out float impulsePitch), Is.True);
            Assert.That(impulsePitch, Is.EqualTo(4000f).Within(1e-3f));

            // An unpitched dipole of +/-float.MaxValue must not overflow diff subtraction into Infinity and fake a pitch.
            float[] extremeDipole = new float[512];
            extremeDipole[0] = float.MaxValue;
            extremeDipole[1] = -float.MaxValue;
            Assert.That(AudioMeasure.TryMeasurePitchHz(extremeDipole, SampleRate, out _), Is.False);

            // Pathological infrasonic minimumHz over a 10-second buffer is rejected immediately by the work budget.
            float[] tenSeconds = new float[SampleRate * 10];
            tenSeconds[0] = 1f;
            Assert.That(AudioMeasure.TryMeasurePitchHz(tenSeconds, SampleRate, out _, minimumHz: 0.1f, maximumHz: 1000f), Is.False);
        }
    }
}
