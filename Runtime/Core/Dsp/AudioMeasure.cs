namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>
    /// Engine-free acoustic measurement kit for synthesis tests, vibe scoring, and editor tagging.
    /// </summary>
    /// <remarks>
    /// Measures level, crest, spectral shape, non-harmonic alias floor, T60 decay, fundamental pitch, attack time,
    /// loop-seam continuity, and the loss in a mono mix on mono or interleaved multi-channel PCM buffers. Spectral metrics share one
    /// Blackman-Harris windowed Welch FFT so power ratios stay accurate even for non-bin-aligned tones.
    /// </remarks>
    public static class AudioMeasure
    {
        /// <summary>Default FFT frame length used for Welch spectral averaging.</summary>
        public const int DefaultFftSize = 4096;

        private const int MinimumFftSize = 16;
        private const int MaximumAliasFftSize = 16_384;
        private const int StackChannelLimit = 16;
        private const long MaximumPitchComparisons = 32_000_000L;
        private const double FlatnessRelativeFloor = 1e-30d;
        private const double YinPrimaryThreshold = 0.20d;
        private const double YinFallbackThreshold = 0.25d;
        private const double T60MinimumEnvelopeDropDecibels = 10d;
        private const double T60SchroederMinimumDropDecibels = 25d;
        private const double T60SchroederHeadroomDecibels = 15d;
        private const double T60SchroederMinimumRSquared = 0.90d;
        private const double T60SchroederMaximumFitEnergyRatio = 0.50d;
        private const double T60EnvelopeMinimumRSquared = 0.80d;
        private const double BlackmanHarrisA0 = 0.35875d;
        private const double BlackmanHarrisA1 = 0.48829d;
        private const double BlackmanHarrisA2 = 0.14128d;
        private const double BlackmanHarrisA3 = 0.01168d;
        private const double BlackmanHarrisLobeHalfBins = 4d;

        /// <summary>
        /// Measures RMS, peak, signed worst-channel DC offset, crest factor, and non-finite presence in one pass.
        /// Allocates nothing for any channel count.
        /// </summary>
        public static AudioLevelSummary MeasureLevel(float[] samples, int channels = 1)
        {
            return MeasureLevel(samples, 0, samples != null ? samples.Length : 0, channels);
        }

        /// <summary>
        /// Measures RMS, peak, signed worst-channel DC offset, crest factor, and non-finite presence across a slice
        /// of <paramref name="samples"/>. Allocates nothing for any channel count.
        /// </summary>
        public static AudioLevelSummary MeasureLevel(float[] samples, int offset, int count, int channels = 1)
        {
            if (!TryGetFrameCount(samples, offset, count, channels, out int frameCount))
            {
                return new();
            }

            bool hasNonFinite = false;
            double sumSquares = 0d;
            double peak = 0d;
            int finiteSampleCount = 0;
            double dcOffset = 0d;
            double worstDcMagnitude = 0d;

            if (channels <= StackChannelLimit)
            {
                Span<double> channelSums = stackalloc double[StackChannelLimit];
                Span<int> channelCounts = stackalloc int[StackChannelLimit];
                channelSums.Clear();
                channelCounts.Clear();

                for (int frame = 0; frame < frameCount; ++frame)
                {
                    int frameOffset = offset + (frame * channels);
                    for (int channel = 0; channel < channels; ++channel)
                    {
                        float sample = samples[frameOffset + channel];
                        if (!AudioMath.IsFinite(sample))
                        {
                            hasNonFinite = true;
                            continue;
                        }

                        double value = sample;
                        double magnitude = Math.Abs(value);
                        if (peak < magnitude)
                        {
                            peak = magnitude;
                        }

                        sumSquares += value * value;
                        channelSums[channel] += value;
                        ++channelCounts[channel];
                        ++finiteSampleCount;
                    }
                }

                for (int channel = 0; channel < channels; ++channel)
                {
                    int channelCount = channelCounts[channel];
                    if (channelCount <= 0)
                    {
                        continue;
                    }

                    double mean = channelSums[channel] / channelCount;
                    double magnitude = Math.Abs(mean);
                    if (worstDcMagnitude < magnitude)
                    {
                        worstDcMagnitude = magnitude;
                        dcOffset = mean;
                    }
                }
            }
            else
            {
                for (int channel = 0; channel < channels; ++channel)
                {
                    double channelSum = 0d;
                    int channelCount = 0;
                    for (int frame = 0; frame < frameCount; ++frame)
                    {
                        float sample = samples[offset + (frame * channels) + channel];
                        if (!AudioMath.IsFinite(sample))
                        {
                            hasNonFinite = true;
                            continue;
                        }

                        double value = sample;
                        double magnitude = Math.Abs(value);
                        if (peak < magnitude)
                        {
                            peak = magnitude;
                        }

                        sumSquares += value * value;
                        channelSum += value;
                        ++channelCount;
                        ++finiteSampleCount;
                    }

                    if (0 < channelCount)
                    {
                        double mean = channelSum / channelCount;
                        double magnitude = Math.Abs(mean);
                        if (worstDcMagnitude < magnitude)
                        {
                            worstDcMagnitude = magnitude;
                            dcOffset = mean;
                        }
                    }
                }
            }

            double rms = 0 < finiteSampleCount ? Math.Sqrt(sumSquares / finiteSampleCount) : 0d;
            float rmsFloat = (float)rms;
            float peakFloat = (float)peak;
            float rmsDb = 0d < rms ? (float)(20d * Math.Log10(rms)) : float.NegativeInfinity;
            float peakDb = 0d < peak ? (float)(20d * Math.Log10(peak)) : float.NegativeInfinity;
            double crestRatio = 0d < rms ? (peak < rms ? 1d : peak / rms) : 0d;
            float crestFactor = (float)crestRatio;
            float crestDb = 0d < rms && 0d < peak ? (float)(20d * Math.Log10(crestRatio)) : 0f;

            return new AudioLevelSummary(frameCount, channels, hasNonFinite, rmsFloat, rmsDb, peakFloat, peakDb, (float)dcOffset, crestFactor, crestDb);
        }

        /// <summary>Measures the magnitude-weighted spectral centroid in hertz, excluding DC.</summary>
        public static bool TryMeasureSpectralCentroid(float[] samples, int sampleRate, out float centroidHz, int channels = 1)
        {
            return TryMeasureSpectralCentroid(samples, 0, samples != null ? samples.Length : 0, sampleRate, out centroidHz, channels);
        }

        /// <summary>Measures the magnitude-weighted spectral centroid in hertz across a slice, excluding DC.</summary>
        public static bool TryMeasureSpectralCentroid(float[] samples, int offset, int count, int sampleRate, out float centroidHz, int channels = 1)
        {
            if (!TryComputePowerSpectrum(samples, offset, count, sampleRate, channels, DefaultFftSize, out double[] power, out int fftSize, out _))
            {
                centroidHz = 0f;
                return false;
            }

            double binHz = sampleRate / (double)fftSize;
            int nyquistBin = fftSize / 2;
            double weightedSum = 0d;
            double magnitudeSum = 0d;
            for (int bin = 1; bin <= nyquistBin; ++bin)
            {
                double magnitude = Math.Sqrt(power[bin]);
                weightedSum += (bin * binHz) * magnitude;
                magnitudeSum += magnitude;
            }

            if (magnitudeSum <= 0d)
            {
                centroidHz = 0f;
                return false;
            }

            double centroid = weightedSum / magnitudeSum;
            if (!AudioMath.IsFinite(centroid))
            {
                centroidHz = 0f;
                return false;
            }

            centroidHz = (float)centroid;
            return true;
        }

        /// <summary>Measures Wiener spectral flatness in [0, 1] across AC bins (near 0 for tonal, near 1 for white noise).</summary>
        public static bool TryMeasureSpectralFlatness(float[] samples, int sampleRate, out float flatness, int channels = 1)
        {
            return TryMeasureSpectralFlatness(samples, 0, samples != null ? samples.Length : 0, sampleRate, out flatness, channels);
        }

        /// <summary>Measures Wiener spectral flatness in [0, 1] across AC bins of a slice.</summary>
        public static bool TryMeasureSpectralFlatness(float[] samples, int offset, int count, int sampleRate, out float flatness, int channels = 1)
        {
            if (!TryComputePowerSpectrum(samples, offset, count, sampleRate, channels, DefaultFftSize, out double[] power, out int fftSize, out _))
            {
                flatness = 0f;
                return false;
            }

            int nyquistBin = fftSize / 2;
            double arithmeticSum = 0d;
            for (int bin = 1; bin <= nyquistBin; ++bin)
            {
                arithmeticSum += power[bin];
            }

            if (arithmeticSum <= 0d)
            {
                flatness = 0f;
                return false;
            }

            double arithmeticMean = arithmeticSum / nyquistBin;
            double floor = arithmeticMean * FlatnessRelativeFloor;
            double logSum = 0d;
            for (int bin = 1; bin <= nyquistBin; ++bin)
            {
                double value = power[bin];
                logSum += Math.Log(value < floor ? floor : value);
            }

            double geometricMean = Math.Exp(logSum / nyquistBin);
            double ratio = geometricMean / arithmeticMean;
            if (!AudioMath.IsFinite(ratio))
            {
                flatness = 0f;
                return false;
            }

            flatness = AudioMath.Clamp01((float)ratio);
            return true;
        }

        /// <summary>Measures the fraction of AC spectral energy falling inside [<paramref name="lowHz"/>, <paramref name="highHz"/>].</summary>
        public static bool TryMeasureBandEnergyFraction(float[] samples, int sampleRate, float lowHz, float highHz, out float fraction, int channels = 1)
        {
            return TryMeasureBandEnergyFraction(samples, 0, samples != null ? samples.Length : 0, sampleRate, lowHz, highHz, out fraction, channels);
        }

        /// <summary>Measures the fraction of AC spectral energy falling inside [<paramref name="lowHz"/>, <paramref name="highHz"/>] for a slice.</summary>
        public static bool TryMeasureBandEnergyFraction(float[] samples, int offset, int count, int sampleRate, float lowHz, float highHz, out float fraction, int channels = 1)
        {
            if (!AudioMath.IsFinite(lowHz) || !AudioMath.IsFinite(highHz) || lowHz < 0f || !(lowHz < highHz))
            {
                fraction = 0f;
                return false;
            }

            if (sampleRate <= 0 || sampleRate * 0.5f < lowHz)
            {
                fraction = 0f;
                return false;
            }

            if (!TryComputePowerSpectrum(samples, offset, count, sampleRate, channels, DefaultFftSize, out double[] power, out int fftSize, out _))
            {
                fraction = 0f;
                return false;
            }

            double binHz = sampleRate / (double)fftSize;
            int nyquistBin = fftSize / 2;
            double totalEnergy = 0d;
            double bandEnergy = 0d;
            for (int bin = 1; bin <= nyquistBin; ++bin)
            {
                double energy = power[bin];
                totalEnergy += energy;
                double frequency = bin * binHz;
                if (lowHz <= frequency && frequency <= highHz)
                {
                    bandEnergy += energy;
                }
            }

            if (totalEnergy <= 0d)
            {
                fraction = 0f;
                return false;
            }

            fraction = AudioMath.Clamp01((float)(bandEnergy / totalEnergy));
            return true;
        }

        /// <summary>
        /// Measures the spectral slope in decibels per octave across [<paramref name="lowHz"/>, <paramref name="highHz"/>]
        /// using equal-width third-octave power bands.
        /// </summary>
        public static bool TryMeasureSpectralSlopeDecibelsPerOctave(float[] samples, int sampleRate, float lowHz, float highHz, out float slopeDecibelsPerOctave, int channels = 1)
        {
            return TryMeasureSpectralSlopeDecibelsPerOctave(samples, 0, samples != null ? samples.Length : 0, sampleRate, lowHz, highHz, out slopeDecibelsPerOctave, channels);
        }

        /// <summary>
        /// Measures the spectral slope in decibels per octave across [<paramref name="lowHz"/>, <paramref name="highHz"/>]
        /// for a slice, using equal-width third-octave power bands.
        /// </summary>
        public static bool TryMeasureSpectralSlopeDecibelsPerOctave(
            float[] samples,
            int offset,
            int count,
            int sampleRate,
            float lowHz,
            float highHz,
            out float slopeDecibelsPerOctave,
            int channels = 1
        )
        {
            if (!AudioMath.IsFinite(lowHz) || !AudioMath.IsFinite(highHz) || lowHz <= 0f || !(lowHz < highHz))
            {
                slopeDecibelsPerOctave = 0f;
                return false;
            }

            if (sampleRate <= 0 || sampleRate * 0.5f < highHz)
            {
                slopeDecibelsPerOctave = 0f;
                return false;
            }

            if (!TryComputePowerSpectrum(samples, offset, count, sampleRate, channels, DefaultFftSize, out double[] power, out int fftSize, out _))
            {
                slopeDecibelsPerOctave = 0f;
                return false;
            }

            double binHz = sampleRate / (double)fftSize;
            int nyquistBin = fftSize / 2;
            double bandRatio = Math.Pow(2d, 1d / 3d);
            double invLog2 = 1d / Math.Log(2d);

            int maxBands = AudioMath.CeilingToInt(Math.Log(highHz / (double)lowHz) * invLog2 * 3d, 1, int.MaxValue - 2) + 2;
            double[] bandOctaves = new double[maxBands];
            double[] bandDecibels = new double[maxBands];
            int bandCount = 0;

            double bandLow = lowHz;
            while (bandLow < highHz && bandCount < maxBands)
            {
                double bandHigh = Math.Min(highHz, bandLow * bandRatio);
                int firstBin = AudioMath.CeilingToInt(bandLow / binHz, 1, int.MaxValue);
                int lastBin = AudioMath.FloorToInt(bandHigh / binHz, 0, nyquistBin);
                if (firstBin <= lastBin)
                {
                    double sum = 0d;
                    int binHits = 0;
                    for (int bin = firstBin; bin <= lastBin; ++bin)
                    {
                        sum += power[bin];
                        ++binHits;
                    }

                    double meanPower = sum / binHits;
                    if (0d < meanPower)
                    {
                        double centerHz = Math.Sqrt(bandLow * bandHigh);
                        bandOctaves[bandCount] = Math.Log(centerHz) * invLog2;
                        bandDecibels[bandCount] = 10d * Math.Log10(meanPower);
                        ++bandCount;
                    }
                }

                bandLow = bandHigh;
            }

            if (bandCount < 3 || !TryFitLine(bandOctaves, bandDecibels, bandCount, out double slope, out _))
            {
                slopeDecibelsPerOctave = 0f;
                return false;
            }

            slopeDecibelsPerOctave = (float)slope;
            return true;
        }

        /// <summary>
        /// Measures total non-harmonic (aliased) energy across the full AC spectrum relative to the fundamental, in decibels.
        /// True harmonics <c>k * fundamentalHz</c> and DC are excluded.
        /// </summary>
        public static bool TryMeasureAliasFloorDecibels(float[] samples, int sampleRate, float fundamentalHz, out float aliasFloorDecibels, int channels = 1)
        {
            return TryMeasureAliasFloorDecibels(samples, 0, samples != null ? samples.Length : 0, sampleRate, fundamentalHz, 0f, out aliasFloorDecibels, channels);
        }

        /// <summary>
        /// Measures total non-harmonic (aliased) energy at or above <paramref name="minFrequencyHz"/> relative to the
        /// fundamental, in decibels. True harmonics <c>k * fundamentalHz</c> and DC are excluded.
        /// </summary>
        public static bool TryMeasureAliasFloorDecibels(float[] samples, int sampleRate, float fundamentalHz, float minFrequencyHz, out float aliasFloorDecibels, int channels = 1)
        {
            return TryMeasureAliasFloorDecibels(samples, 0, samples != null ? samples.Length : 0, sampleRate, fundamentalHz, minFrequencyHz, out aliasFloorDecibels, channels);
        }

        /// <summary>
        /// Measures total non-harmonic (aliased) energy at or above <paramref name="minFrequencyHz"/> across a slice
        /// relative to the fundamental, in decibels. True harmonics <c>k * fundamentalHz</c> and DC are excluded.
        /// </summary>
        public static bool TryMeasureAliasFloorDecibels(
            float[] samples,
            int offset,
            int count,
            int sampleRate,
            float fundamentalHz,
            float minFrequencyHz,
            out float aliasFloorDecibels,
            int channels = 1
        )
        {
            if (!AudioMath.IsFinite(fundamentalHz) || !AudioMath.IsFinite(minFrequencyHz) || fundamentalHz <= 0f || minFrequencyHz < 0f || sampleRate <= 0)
            {
                aliasFloorDecibels = 0f;
                return false;
            }

            double nyquistHz = sampleRate * 0.5d;
            if (nyquistHz <= fundamentalHz || nyquistHz < minFrequencyHz)
            {
                aliasFloorDecibels = 0f;
                return false;
            }

            if (!TryGetFrameCount(samples, offset, count, channels, out int frameCount))
            {
                aliasFloorDecibels = 0f;
                return false;
            }

            // Grow the FFT window up to MaximumAliasFftSize when needed so low fundamentals clear two full main lobes.
            int targetFftSize = DefaultFftSize;
            double requiredBinsDouble = (2.5d * BlackmanHarrisLobeHalfBins * sampleRate) / fundamentalHz;
            int requiredBins = AudioMath.CeilingToInt(requiredBinsDouble, 0, MaximumAliasFftSize);
            if (DefaultFftSize < requiredBins && DefaultFftSize < frameCount)
            {
                int desired = NextPowerOfTwo(requiredBins, MaximumAliasFftSize);
                int maxFromFrames = LargestPowerOfTwoAtMost(Math.Min(frameCount, MaximumAliasFftSize));
                targetFftSize = Math.Max(DefaultFftSize, Math.Min(desired, maxFromFrames));
            }

            if (!TryComputePowerSpectrum(samples, offset, count, sampleRate, channels, targetFftSize, out double[] power, out int fftSize, out int windowLength))
            {
                aliasFloorDecibels = 0f;
                return false;
            }

            double binHz = sampleRate / (double)fftSize;
            int nyquistBin = fftSize / 2;
            double fundamentalBin = fundamentalHz / binHz;
            // Zero-padding widens the 4-term Blackman-Harris main lobe proportionally to fftSize / windowLength.
            double lobeHalfBins = BlackmanHarrisLobeHalfBins * (fftSize / (double)windowLength);
            if (fundamentalBin <= 2d * lobeHalfBins)
            {
                aliasFloorDecibels = 0f;
                return false;
            }

            double guardHalfBins = lobeHalfBins;
            int fundStart = AudioMath.FloorToInt(fundamentalBin - guardHalfBins, 1, int.MaxValue);
            int fundEnd = AudioMath.CeilingToInt(fundamentalBin + guardHalfBins, 0, nyquistBin);
            double fundamentalEnergy = 0d;
            for (int bin = fundStart; bin <= fundEnd; ++bin)
            {
                if (Math.Abs(bin - fundamentalBin) <= guardHalfBins)
                {
                    fundamentalEnergy += power[bin];
                }
            }

            if (fundamentalEnergy <= 0d)
            {
                aliasFloorDecibels = 0f;
                return false;
            }

            int dcGuardBin = AudioMath.CeilingToInt(guardHalfBins, 1, int.MaxValue);
            int minBandBin = AudioMath.CeilingToInt(minFrequencyHz / binHz, 0, int.MaxValue);
            int startBin = Math.Max(dcGuardBin, minBandBin);

            double aliasEnergy = 0d;
            int aliasBinCount = 0;
            for (int bin = startBin; bin <= nyquistBin; ++bin)
            {
                double nearestHarmonic = Math.Round(bin / fundamentalBin);
                double harmonicBin = nearestHarmonic * fundamentalBin;
                bool isHarmonic = 1d <= nearestHarmonic && harmonicBin <= nyquistBin && Math.Abs(bin - harmonicBin) <= guardHalfBins;
                if (!isHarmonic)
                {
                    aliasEnergy += power[bin];
                    ++aliasBinCount;
                }
            }

            if (aliasBinCount == 0)
            {
                aliasFloorDecibels = 0f;
                return false;
            }

            aliasFloorDecibels = aliasEnergy <= 0d ? float.NegativeInfinity : (float)(10d * Math.Log10(aliasEnergy / fundamentalEnergy));
            return true;
        }

        /// <summary>
        /// Estimates the 60 dB decay time (T60) in seconds using Schroeder backward integration (or smoothed log-RMS
        /// regression for short partial captures). Returns <see langword="false"/> for steady, silent, or non-exponential signals.
        /// </summary>
        public static bool TryMeasureT60Seconds(float[] samples, int sampleRate, out float t60Seconds, int channels = 1)
        {
            return TryMeasureT60Seconds(samples, 0, samples != null ? samples.Length : 0, sampleRate, out t60Seconds, channels);
        }

        /// <summary>
        /// Estimates the 60 dB decay time (T60) in seconds across a slice using Schroeder backward integration (or
        /// smoothed log-RMS regression for short partial captures).
        /// </summary>
        public static bool TryMeasureT60Seconds(float[] samples, int offset, int count, int sampleRate, out float t60Seconds, int channels = 1)
        {
            if (sampleRate <= 0 || !TryGetFrameCount(samples, offset, count, channels, out int frameCount) || frameCount < 8)
            {
                t60Seconds = 0f;
                return false;
            }

            if (!AreAllSamplesFinite(samples, offset, count))
            {
                t60Seconds = 0f;
                return false;
            }

            int targetHop = Math.Max(1, sampleRate / 1000);
            int maxHopForResolution = Math.Max(1, frameCount / 128);
            int hopFrames = Math.Min(targetHop, maxHopForResolution);
            int binCount = frameCount / hopFrames;
            if (binCount < 8)
            {
                t60Seconds = 0f;
                return false;
            }

            double[] binEnergies = new double[binCount];
            double invBinSamples = 1d / ((double)hopFrames * channels);
            for (int bin = 0; bin < binCount; ++bin)
            {
                int frameStart = bin * hopFrames;
                double energy = 0d;
                for (int frameOffset = 0; frameOffset < hopFrames; ++frameOffset)
                {
                    int sampleBase = offset + ((frameStart + frameOffset) * channels);
                    for (int channel = 0; channel < channels; ++channel)
                    {
                        double value = samples[sampleBase + channel];
                        energy += value * value;
                    }
                }

                binEnergies[bin] = energy * invBinSamples;
            }

            // Smooth bin energy over ~10 ms to suppress waveform-cycle ripple when locating peak and tail levels.
            int smoothWindow = AudioMath.RoundToInt((sampleRate * 0.010d) / hopFrames, 1, binCount / 8);
            double[] smoothEnv = ComputeMovingAverage(binEnergies, smoothWindow);

            int peakBin = 0;
            double peakEnv = smoothEnv[0];
            for (int bin = 1; bin < binCount; ++bin)
            {
                if (peakEnv < smoothEnv[bin])
                {
                    peakEnv = smoothEnv[bin];
                    peakBin = bin;
                }
            }

            int postCount = binCount - peakBin;
            if (peakEnv <= 0d || postCount < 8)
            {
                t60Seconds = 0f;
                return false;
            }

            int tailBins = Math.Max(1, postCount / 10);
            double tailSum = 0d;
            for (int bin = binCount - tailBins; bin < binCount; ++bin)
            {
                tailSum += binEnergies[bin];
            }

            double tailEnv = tailSum / tailBins;
            double envelopeDropDb = tailEnv <= 0d ? double.PositiveInfinity : 10d * Math.Log10(peakEnv / tailEnv);
            if (envelopeDropDb < T60MinimumEnvelopeDropDecibels)
            {
                t60Seconds = 0f;
                return false;
            }

            double binSeconds = hopFrames / (double)sampleRate;
            double slope;
            double rSquared;
            if (T60SchroederMinimumDropDecibels <= envelopeDropDb)
            {
                double[] edc = new double[postCount];
                double cumulative = 0d;
                for (int index = postCount - 1; 0 <= index; --index)
                {
                    cumulative += binEnergies[peakBin + index];
                    edc[index] = cumulative;
                }

                double initialEdc = edc[0];
                if (initialEdc <= 0d)
                {
                    t60Seconds = 0f;
                    return false;
                }

                double upperDb = -5d;
                double lowerDb = double.IsPositiveInfinity(envelopeDropDb) ? -35d : Math.Max(-35d, -(envelopeDropDb - T60SchroederHeadroomDecibels));

                double[] times = new double[postCount];
                double[] levels = new double[postCount];
                int fitCount = 0;
                double fitEnergySum = 0d;
                for (int index = 0; index < postCount; ++index)
                {
                    if (edc[index] <= 0d)
                    {
                        break;
                    }

                    double db = 10d * Math.Log10(edc[index] / initialEdc);
                    if (lowerDb <= db && db <= upperDb)
                    {
                        times[fitCount] = index * binSeconds;
                        levels[fitCount] = db;
                        fitEnergySum += binEnergies[peakBin + index];
                        ++fitCount;
                    }
                }

                // A flat gated burst drops to zero abruptly, leaving instantaneous energy near peak inside the Schroeder window.
                if (
                    fitCount < 4
                    || T60SchroederMaximumFitEnergyRatio * peakEnv < fitEnergySum / fitCount
                    || !TryFitLine(times, levels, fitCount, out slope, out rSquared)
                    || rSquared < T60SchroederMinimumRSquared
                )
                {
                    t60Seconds = 0f;
                    return false;
                }
            }
            else
            {
                // Short partial capture (10 to 25 dB drop): fit smoothed log-RMS envelope directly to avoid Schroeder truncation bias.
                int trim = smoothWindow / 2;
                int usableCount = postCount - trim;
                if (usableCount < 4)
                {
                    t60Seconds = 0f;
                    return false;
                }

                double[] times = new double[usableCount];
                double[] levels = new double[usableCount];
                int fitCount = 0;
                for (int index = 0; index < usableCount; ++index)
                {
                    double value = smoothEnv[peakBin + index];
                    if (0d < value)
                    {
                        times[fitCount] = index * binSeconds;
                        levels[fitCount] = 10d * Math.Log10(value / peakEnv);
                        ++fitCount;
                    }
                }

                if (fitCount < 4 || !TryFitLine(times, levels, fitCount, out slope, out rSquared) || rSquared < T60EnvelopeMinimumRSquared)
                {
                    t60Seconds = 0f;
                    return false;
                }
            }

            if (!(slope < 0d))
            {
                t60Seconds = 0f;
                return false;
            }

            double t60 = -60d / slope;
            if (!AudioMath.IsFinite(t60) || t60 <= 0d)
            {
                t60Seconds = 0f;
                return false;
            }

            t60Seconds = (float)t60;
            return true;
        }

        /// <summary>
        /// Estimates the fundamental frequency in hertz using the YIN cumulative mean normalized difference function
        /// with parabolic lag interpolation. Returns <see langword="false"/> for noise, DC, silent buffers, or search
        /// ranges exceeding the bounded comparison budget.
        /// </summary>
        public static bool TryMeasurePitchHz(float[] samples, int sampleRate, out float pitchHz, int channels = 1, float minimumHz = 50f, float maximumHz = 4000f)
        {
            return TryMeasurePitchHz(samples, 0, samples != null ? samples.Length : 0, sampleRate, out pitchHz, channels, minimumHz, maximumHz);
        }

        /// <summary>
        /// Estimates the fundamental frequency in hertz across a slice using the YIN cumulative mean normalized
        /// difference function with parabolic lag interpolation.
        /// </summary>
        public static bool TryMeasurePitchHz(
            float[] samples,
            int offset,
            int count,
            int sampleRate,
            out float pitchHz,
            int channels = 1,
            float minimumHz = 50f,
            float maximumHz = 4000f
        )
        {
            if (
                sampleRate <= 0
                || !AudioMath.IsFinite(minimumHz)
                || !AudioMath.IsFinite(maximumHz)
                || minimumHz <= 0f
                || !(minimumHz < maximumHz)
                || sampleRate * 0.5f <= maximumHz
            )
            {
                pitchHz = 0f;
                return false;
            }

            if (!TryGetFrameCount(samples, offset, count, channels, out int frameCount) || !AreAllSamplesFinite(samples, offset, count))
            {
                pitchHz = 0f;
                return false;
            }

            int halfFrames = frameCount / 2;
            double minLagDouble = sampleRate / (double)maximumHz;
            if (halfFrames <= minLagDouble)
            {
                pitchHz = 0f;
                return false;
            }

            int minLag = AudioMath.FloorToInt(minLagDouble, 2, int.MaxValue);
            double maxLagDouble = sampleRate / (double)minimumHz;
            int maxLag = AudioMath.CeilingToInt(maxLagDouble, 0, halfFrames);
            if (maxLag <= minLag)
            {
                pitchHz = 0f;
                return false;
            }

            int evalMaxLag = Math.Min(halfFrames, maxLag + 1);
            int windowFrames = Math.Min(frameCount - evalMaxLag, Math.Max(evalMaxLag, 2048));
            if (windowFrames <= 0 || MaximumPitchComparisons < (long)evalMaxLag * windowFrames * channels)
            {
                pitchHz = 0f;
                return false;
            }

            int startFrame = FindPeakEnergyWindowStart(samples, offset, frameCount, channels, windowFrames + evalMaxLag);

            double[] diff = new double[evalMaxLag + 1];
            double[] cmndf = new double[evalMaxLag + 1];
            cmndf[0] = 1d;
            double runningSum = 0d;

            for (int lag = 1; lag <= evalMaxLag; ++lag)
            {
                double diffSum = 0d;
                for (int frame = 0; frame < windowFrames; ++frame)
                {
                    int firstBase = offset + ((startFrame + frame) * channels);
                    int secondBase = offset + ((startFrame + frame + lag) * channels);
                    for (int channel = 0; channel < channels; ++channel)
                    {
                        double delta = (double)samples[firstBase + channel] - samples[secondBase + channel];
                        diffSum += delta * delta;
                    }
                }

                diff[lag] = diffSum;
                runningSum += diffSum;
                cmndf[lag] = 0d < runningSum ? (diffSum * lag) / runningSum : 1d;
            }

            if (runningSum <= 0d)
            {
                pitchHz = 0f;
                return false;
            }

            // Pick the first dip below threshold and walk to its local minimum to prevent octave-down errors.
            int bestLag = -1;
            for (int lag = minLag; lag <= maxLag; ++lag)
            {
                if (cmndf[lag] < YinPrimaryThreshold)
                {
                    while (lag + 1 <= maxLag && cmndf[lag + 1] < cmndf[lag])
                    {
                        ++lag;
                    }

                    bestLag = lag;
                    break;
                }
            }

            if (bestLag < 0)
            {
                double globalMinimum = double.PositiveInfinity;
                for (int lag = minLag; lag <= maxLag; ++lag)
                {
                    if (cmndf[lag] < globalMinimum)
                    {
                        globalMinimum = cmndf[lag];
                        bestLag = lag;
                    }
                }

                if (bestLag < 0 || YinFallbackThreshold <= globalMinimum)
                {
                    pitchHz = 0f;
                    return false;
                }
            }

            // Parabolic interpolation on raw diff removes cumulative-mean bias; skip exact zero minima to preserve integer periods.
            double refinedLag = bestLag;
            if (1 < bestLag && bestLag < evalMaxLag && 0d < diff[bestLag])
            {
                double left = diff[bestLag - 1];
                double center = diff[bestLag];
                double right = diff[bestLag + 1];
                double denominator = left - (2d * center) + right;
                if (0d < denominator)
                {
                    double lagOffset = 0.5d * (left - right) / denominator;
                    if (-1d <= lagOffset && lagOffset <= 1d)
                    {
                        refinedLag = bestLag + lagOffset;
                    }
                }
            }

            double frequency = sampleRate / refinedLag;
            if (!AudioMath.IsFinite(frequency) || frequency < minimumHz || maximumHz < frequency)
            {
                pitchHz = 0f;
                return false;
            }

            pitchHz = (float)frequency;
            return true;
        }

        /// <summary>
        /// Measures the time in seconds from frame zero until the buffer first reaches
        /// <paramref name="thresholdFraction"/> of its peak magnitude. Allocates nothing.
        /// </summary>
        public static bool TryMeasureAttackSeconds(float[] samples, int sampleRate, out float attackSeconds, int channels = 1, float thresholdFraction = 0.9f)
        {
            return TryMeasureAttackSeconds(samples, 0, samples != null ? samples.Length : 0, sampleRate, out attackSeconds, channels, thresholdFraction);
        }

        /// <summary>
        /// Measures the time in seconds from the start of a slice until it first reaches
        /// <paramref name="thresholdFraction"/> of its peak magnitude. Allocates nothing.
        /// </summary>
        public static bool TryMeasureAttackSeconds(
            float[] samples,
            int offset,
            int count,
            int sampleRate,
            out float attackSeconds,
            int channels = 1,
            float thresholdFraction = 0.9f
        )
        {
            if (
                sampleRate <= 0
                || !AudioMath.IsFinite(thresholdFraction)
                || thresholdFraction <= 0f
                || 1f < thresholdFraction
                || !TryGetFrameCount(samples, offset, count, channels, out int frameCount)
            )
            {
                attackSeconds = 0f;
                return false;
            }

            float peak = 0f;
            int end = offset + count;
            for (int index = offset; index < end; ++index)
            {
                float sample = samples[index];
                if (!AudioMath.IsFinite(sample))
                {
                    attackSeconds = 0f;
                    return false;
                }

                float magnitude = Math.Abs(sample);
                if (peak < magnitude)
                {
                    peak = magnitude;
                }
            }

            if (peak <= 0f)
            {
                attackSeconds = 0f;
                return false;
            }

            double target = (double)peak * thresholdFraction;
            for (int frame = 0; frame < frameCount; ++frame)
            {
                int frameOffset = offset + (frame * channels);
                for (int channel = 0; channel < channels; ++channel)
                {
                    if (target <= Math.Abs((double)samples[frameOffset + channel]))
                    {
                        attackSeconds = (float)(frame / (double)sampleRate);
                        return true;
                    }
                }
            }

            attackSeconds = (float)((frameCount - 1) / (double)sampleRate);
            return true;
        }

        /// <summary>
        /// Measures the loop-seam jump <c>|x[last] - x[first]|</c> against the 99th percentile of ordinary interior
        /// steps. For multi-channel buffers, reports the channel with the highest seam-to-ordinary ratio.
        /// </summary>
        public static bool TryMeasureLoopSeam(float[] samples, out AudioLoopSeam seam, int channels = 1)
        {
            return TryMeasureLoopSeam(samples, 0, samples != null ? samples.Length : 0, out seam, channels);
        }

        /// <summary>
        /// Measures the loop-seam jump across a slice against the 99th percentile of ordinary interior steps.
        /// For multi-channel buffers, reports the channel with the highest seam-to-ordinary ratio.
        /// </summary>
        public static bool TryMeasureLoopSeam(float[] samples, int offset, int count, out AudioLoopSeam seam, int channels = 1)
        {
            if (!TryGetFrameCount(samples, offset, count, channels, out int frameCount) || frameCount < 2 || !AreAllSamplesFinite(samples, offset, count))
            {
                seam = new();
                return false;
            }

            int stepCount = frameCount - 1;
            double[] steps = new double[stepCount];
            double worstSeamStep = 0d;
            double worstPercentile99 = 0d;
            double worstMaxStep = 0d;
            double worstRatio = 0d;
            bool hasWorst = false;

            for (int channel = 0; channel < channels; ++channel)
            {
                double first = samples[offset + channel];
                double last = samples[offset + ((frameCount - 1) * channels) + channel];
                double seamStep = Math.Abs(last - first);

                double previous = first;
                double maxStep = 0d;
                for (int frame = 1; frame < frameCount; ++frame)
                {
                    double current = samples[offset + (frame * channels) + channel];
                    double delta = Math.Abs(current - previous);
                    steps[frame - 1] = delta;
                    if (maxStep < delta)
                    {
                        maxStep = delta;
                    }

                    previous = current;
                }

                Array.Sort(steps);
                double percentile99 = LinearPercentile(steps, 0.99d);
                double ratio = 0d < percentile99 ? seamStep / percentile99 : (0d < seamStep ? double.PositiveInfinity : 0d);

                if (
                    !hasWorst
                    || worstRatio < ratio
                    || (worstRatio.Equals(ratio) && worstSeamStep < seamStep)
                    || (worstRatio.Equals(ratio) && worstSeamStep.Equals(seamStep) && worstMaxStep < maxStep)
                )
                {
                    worstSeamStep = seamStep;
                    worstPercentile99 = percentile99;
                    worstMaxStep = maxStep;
                    worstRatio = ratio;
                    hasWorst = true;
                }
            }

            seam = new AudioLoopSeam((float)worstSeamStep, (float)worstPercentile99, (float)worstMaxStep, (float)worstRatio);
            return true;
        }

        /// <summary>
        /// Measures how much quieter a sound gets when its channels are mixed to mono, as they are for a cue in 3D: 0 dB
        /// for equal channels, 3 dB for two unrelated ones, and infinity for two that cancel each other.
        /// </summary>
        /// <returns><see langword="false"/> for silence, for a sample that is not finite, and for a buffer that does not fit <paramref name="channels"/>.</returns>
        public static bool TryMeasureMonoLossDecibels(float[] samples, out float lossDecibels, int channels = 2)
        {
            return TryMeasureMonoLossDecibels(samples, 0, samples != null ? samples.Length : 0, out lossDecibels, channels);
        }

        /// <inheritdoc cref="TryMeasureMonoLossDecibels(float[], out float, int)"/>
        public static bool TryMeasureMonoLossDecibels(float[] samples, int offset, int count, out float lossDecibels, int channels = 2)
        {
            MonoMix mix = new();
            if (TryGetFrameCount(samples, offset, count, channels, out int frameCount))
            {
                mix.Add(samples, offset, frameCount, channels);
            }

            return mix.TryGetLossDecibels(out lossDecibels);
        }

        private static bool TryGetFrameCount(float[] samples, int offset, int count, int channels, out int frameCount)
        {
            if (samples == null || channels <= 0 || offset < 0 || count <= 0 || samples.Length - offset < count || count % channels != 0)
            {
                frameCount = 0;
                return false;
            }

            frameCount = count / channels;
            return true;
        }

        private static bool AreAllSamplesFinite(float[] samples, int offset, int count)
        {
            int end = offset + count;
            for (int index = offset; index < end; ++index)
            {
                if (!AudioMath.IsFinite(samples[index]))
                {
                    return false;
                }
            }

            return true;
        }

        private static bool TryComputePowerSpectrum(
            float[] samples,
            int offset,
            int count,
            int sampleRate,
            int channels,
            int maxFftSize,
            out double[] power,
            out int fftSize,
            out int windowLength
        )
        {
            if (sampleRate <= 0 || !TryGetFrameCount(samples, offset, count, channels, out int frameCount) || frameCount < MinimumFftSize)
            {
                power = null;
                fftSize = 0;
                windowLength = 0;
                return false;
            }

            if (!AreAllSamplesFinite(samples, offset, count))
            {
                power = null;
                fftSize = 0;
                windowLength = 0;
                return false;
            }

            int length;
            int size;
            if (frameCount < maxFftSize)
            {
                length = frameCount;
                size = NextPowerOfTwo(frameCount, maxFftSize);
            }
            else
            {
                length = maxFftSize;
                size = maxFftSize;
            }

            double[] window = BuildBlackmanHarrisWindow(length);
            double[] real = new double[size];
            double[] imag = new double[size];
            int binCount = (size / 2) + 1;
            double[] accumulated = new double[binCount];

            int hop = Math.Max(1, length / 2);
            int segmentCount = 0;
            int start = 0;
            int maxStart = frameCount - length;
            while (start <= maxStart)
            {
                AccumulateSegment(samples, offset, channels, start, length, window, real, imag, accumulated);
                ++segmentCount;
                start += hop;
            }

            if (0 < maxStart && (segmentCount == 0 || start - hop != maxStart))
            {
                AccumulateSegment(samples, offset, channels, maxStart, length, window, real, imag, accumulated);
                ++segmentCount;
            }

            double scale = 1d / ((double)segmentCount * channels);
            accumulated[0] *= scale;
            accumulated[binCount - 1] *= scale;
            // Double interior bins for one-sided Parseval energy conservation.
            double interiorScale = 2d * scale;
            for (int bin = 1; bin < binCount - 1; ++bin)
            {
                accumulated[bin] *= interiorScale;
            }

            power = accumulated;
            fftSize = size;
            windowLength = length;
            return true;
        }

        private static void AccumulateSegment(
            float[] samples,
            int offset,
            int channels,
            int frameStart,
            int windowLength,
            double[] window,
            double[] real,
            double[] imag,
            double[] accumulated
        )
        {
            int fftSize = real.Length;
            int binCount = accumulated.Length;
            for (int channel = 0; channel < channels; ++channel)
            {
                double mean = 0d;
                for (int index = 0; index < windowLength; ++index)
                {
                    mean += samples[offset + ((frameStart + index) * channels) + channel];
                }

                mean /= windowLength;

                // Remove DC before windowing so the window main lobe does not leak DC into low AC bins.
                double acEnergy = 0d;
                for (int index = 0; index < windowLength; ++index)
                {
                    double centered = samples[offset + ((frameStart + index) * channels) + channel] - mean;
                    acEnergy += centered * centered;
                    real[index] = centered * window[index];
                    imag[index] = 0d;
                }

                double dcFloor = (mean * mean) * windowLength * 1e-24d;
                if (acEnergy <= dcFloor)
                {
                    continue;
                }

                for (int index = windowLength; index < fftSize; ++index)
                {
                    real[index] = 0d;
                    imag[index] = 0d;
                }

                ComputeRadix2Fft(real, imag);
                for (int bin = 0; bin < binCount; ++bin)
                {
                    double r = real[bin];
                    double i = imag[bin];
                    accumulated[bin] += (r * r) + (i * i);
                }
            }
        }

        private static double[] BuildBlackmanHarrisWindow(int length)
        {
            double[] window = new double[length];
            double step = (2d * Math.PI) / length;
            for (int index = 0; index < length; ++index)
            {
                double phase = step * index;
                window[index] = BlackmanHarrisA0 - (BlackmanHarrisA1 * Math.Cos(phase)) + (BlackmanHarrisA2 * Math.Cos(2d * phase)) - (BlackmanHarrisA3 * Math.Cos(3d * phase));
            }

            return window;
        }

        private static void ComputeRadix2Fft(double[] real, double[] imag)
        {
            int length = real.Length;
            for (int index = 1, reversed = 0; index < length; ++index)
            {
                int bit = length >> 1;
                while ((reversed & bit) != 0)
                {
                    reversed ^= bit;
                    bit >>= 1;
                }

                reversed ^= bit;
                if (index < reversed)
                {
                    double tempReal = real[index];
                    real[index] = real[reversed];
                    real[reversed] = tempReal;

                    double tempImag = imag[index];
                    imag[index] = imag[reversed];
                    imag[reversed] = tempImag;
                }
            }

            for (int half = 1; half < length; half <<= 1)
            {
                int width = half << 1;
                double angleStep = -Math.PI / half;
                double wStepReal = Math.Cos(angleStep);
                double wStepImag = Math.Sin(angleStep);

                for (int start = 0; start < length; start += width)
                {
                    double wReal = 1d;
                    double wImag = 0d;
                    for (int binOffset = 0; binOffset < half; ++binOffset)
                    {
                        int lower = start + binOffset;
                        int upper = lower + half;

                        double oddReal = (real[upper] * wReal) - (imag[upper] * wImag);
                        double oddImag = (real[upper] * wImag) + (imag[upper] * wReal);

                        double evenReal = real[lower];
                        double evenImag = imag[lower];

                        real[lower] = evenReal + oddReal;
                        imag[lower] = evenImag + oddImag;
                        real[upper] = evenReal - oddReal;
                        imag[upper] = evenImag - oddImag;

                        double nextReal = (wReal * wStepReal) - (wImag * wStepImag);
                        wImag = (wReal * wStepImag) + (wImag * wStepReal);
                        wReal = nextReal;
                    }
                }
            }
        }

        private static int NextPowerOfTwo(int value, int maximum)
        {
            int power = MinimumFftSize;
            while (power < value && power < maximum)
            {
                power <<= 1;
            }

            return power;
        }

        private static int LargestPowerOfTwoAtMost(int value)
        {
            int power = MinimumFftSize;
            while ((power << 1) <= value)
            {
                power <<= 1;
            }

            return power;
        }

        private static double[] ComputeMovingAverage(double[] values, int window)
        {
            int length = values.Length;
            double[] output = new double[length];
            if (window <= 1)
            {
                Array.Copy(values, output, length);
                return output;
            }

            double[] prefix = new double[length + 1];
            for (int index = 0; index < length; ++index)
            {
                prefix[index + 1] = prefix[index] + values[index];
            }

            int halfLeft = window / 2;
            int halfRight = window - halfLeft;
            for (int index = 0; index < length; ++index)
            {
                int start = Math.Max(0, index - halfLeft);
                int end = Math.Min(length, index + halfRight);
                output[index] = (prefix[end] - prefix[start]) / (end - start);
            }

            return output;
        }

        private static int FindPeakEnergyWindowStart(float[] samples, int offset, int frameCount, int channels, int spanFrames)
        {
            if (frameCount <= spanFrames)
            {
                return 0;
            }

            int hop = Math.Max(1, spanFrames / 4);
            int maxStart = frameCount - spanFrames;
            int bestStart = 0;
            double bestEnergy = -1d;

            for (int start = 0; start <= maxStart; start += hop)
            {
                double energy = WindowEnergy(samples, offset, start, spanFrames, channels);
                if (bestEnergy < energy)
                {
                    bestEnergy = energy;
                    bestStart = start;
                }
            }

            if (bestStart != maxStart)
            {
                double tailEnergy = WindowEnergy(samples, offset, maxStart, spanFrames, channels);
                if (bestEnergy < tailEnergy)
                {
                    bestStart = maxStart;
                }
            }

            return bestStart;
        }

        private static double WindowEnergy(float[] samples, int offset, int startFrame, int spanFrames, int channels)
        {
            double energy = 0d;
            int startSample = offset + (startFrame * channels);
            int endSample = startSample + (spanFrames * channels);
            for (int index = startSample; index < endSample; ++index)
            {
                double value = samples[index];
                energy += value * value;
            }

            return energy;
        }

        private static bool TryFitLine(double[] xs, double[] ys, int count, out double slope, out double rSquared)
        {
            if (count < 2)
            {
                slope = 0d;
                rSquared = 0d;
                return false;
            }

            double sumX = 0d;
            double sumY = 0d;
            for (int index = 0; index < count; ++index)
            {
                sumX += xs[index];
                sumY += ys[index];
            }

            double meanX = sumX / count;
            double meanY = sumY / count;

            double sumXX = 0d;
            double sumXY = 0d;
            double sumYY = 0d;
            for (int index = 0; index < count; ++index)
            {
                double dx = xs[index] - meanX;
                double dy = ys[index] - meanY;
                sumXX += dx * dx;
                sumXY += dx * dy;
                sumYY += dy * dy;
            }

            if (sumXX <= 0d)
            {
                slope = 0d;
                rSquared = 0d;
                return false;
            }

            double computedSlope = sumXY / sumXX;
            double computedR2 = sumYY <= 0d ? 1d : (sumXY * sumXY) / (sumXX * sumYY);
            if (!AudioMath.IsFinite(computedSlope) || !AudioMath.IsFinite(computedR2))
            {
                slope = 0d;
                rSquared = 0d;
                return false;
            }

            slope = computedSlope;
            rSquared = computedR2;
            return true;
        }

        private static double LinearPercentile(double[] sorted, double percentile)
        {
            int length = sorted.Length;
            if (length == 0)
            {
                return 0d;
            }

            if (length == 1)
            {
                return sorted[0];
            }

            double position = percentile * (length - 1);
            int lower = AudioMath.FloorToInt(position, 0, length - 1);
            int upper = Math.Min(length - 1, lower + 1);
            double lowerValue = sorted[lower];
            double upperValue = sorted[upper];
            if (lowerValue.Equals(upperValue))
            {
                return lowerValue;
            }

            double fraction = position - lower;
            return lowerValue + ((upperValue - lowerValue) * fraction);
        }

        /// <summary>The power of a sound and of its mono mix, added up over any number of buffers.</summary>
        internal struct MonoMix
        {
            /// <summary>The power that the sum of the channels has when they are equal.</summary>
            private double _equalPower;
            private double _power;

            public void Add(float[] samples, int offset, int frameCount, int channels)
            {
                for (int frame = 0; frame < frameCount; ++frame)
                {
                    double sum = 0d;
                    double squares = 0d;
                    for (int channel = 0; channel < channels; ++channel)
                    {
                        double sample = samples[offset + channel];
                        sum += sample;
                        squares += sample * sample;
                    }

                    _equalPower += channels * squares;
                    _power += sum * sum;
                    offset += channels;
                }
            }

            /// <inheritdoc cref="AudioMeasure.TryMeasureMonoLossDecibels(float[], out float, int)"/>
            public readonly bool TryGetLossDecibels(out float lossDecibels)
            {
                // Any sample that is not finite reaches this sum of squares.
                if (!(0d < _equalPower && _equalPower <= double.MaxValue))
                {
                    lossDecibels = 0f;
                    return false;
                }

                lossDecibels = (float)Math.Max(0d, 10d * Math.Log10(_equalPower / _power));
                return true;
            }
        }
    }
}
