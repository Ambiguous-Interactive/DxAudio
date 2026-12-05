namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>Estimates the highest peak across a block's channels, including between samples.</summary>
    /// <remarks>
    /// ITU-R BS.1770-5 Annex 2: a 12-tap filter reads four points between two samples, so the estimate is the larger of
    /// the samples and those points. A frame's four points sit between its sixth and seventh newest samples.
    /// </remarks>
    internal sealed class TruePeakFilter
    {
        // Unity's widest speaker layout is 7.1.
        internal const int MaxChannels = 8;

        /// <summary>How many samples the filter reads for one frame's points, newest first.</summary>
        internal const int Taps = 12;

        // ITU-R BS.1770-5, Annex 2: the four phases' coefficients, one per history sample, newest first.
        private static readonly float[] PhaseZero =
        {
            0.001708984375f,
            0.010986328125f,
            -0.0196533203125f,
            0.033203125f,
            -0.0594482421875f,
            0.1373291015625f,
            0.97216796875f,
            -0.102294921875f,
            0.047607421875f,
            -0.026611328125f,
            0.014892578125f,
            -0.00830078125f,
        };

        private static readonly float[] PhaseOne =
        {
            -0.0291748046875f,
            0.029296875f,
            -0.0517578125f,
            0.089111328125f,
            -0.16650390625f,
            0.465087890625f,
            0.77978515625f,
            -0.2003173828125f,
            0.1015625f,
            -0.0582275390625f,
            0.0330810546875f,
            -0.0189208984375f,
        };

        private static readonly float[] PhaseTwo =
        {
            -0.0189208984375f,
            0.0330810546875f,
            -0.0582275390625f,
            0.1015625f,
            -0.2003173828125f,
            0.77978515625f,
            0.465087890625f,
            -0.16650390625f,
            0.089111328125f,
            -0.0517578125f,
            0.029296875f,
            -0.0291748046875f,
        };

        private static readonly float[] PhaseThree =
        {
            -0.00830078125f,
            0.014892578125f,
            -0.026611328125f,
            0.047607421875f,
            -0.102294921875f,
            0.97216796875f,
            0.1373291015625f,
            -0.0594482421875f,
            0.033203125f,
            -0.0196533203125f,
            0.010986328125f,
            0.001708984375f,
        };

        private static readonly float[] SpreadWeights = BuildSpreadWeights();

        private readonly float[] _history;
        private int _channels;
        private int _write;

        internal TruePeakFilter()
            : this(MaxChannels) { }

        /// <summary>A filter for blocks of up to <paramref name="capacity"/> channels.</summary>
        internal TruePeakFilter(int capacity)
        {
            _history = new float[capacity * 2 * Taps];
        }

        private static float[] BuildSpreadWeights()
        {
            // Phases 0 and 1 sit nearest history sample 6, phases 2 and 3 nearest sample 5.
            float[] weights = new float[Taps];
            for (int tap = 0; tap < Taps; ++tap)
            {
                float near6 = Math.Abs(tap - 6);
                float near5 = Math.Abs(tap - 5);
                float early = Math.Max(Math.Abs(PhaseZero[tap]), Math.Abs(PhaseOne[tap])) * near6;
                float late = Math.Max(Math.Abs(PhaseTwo[tap]), Math.Abs(PhaseThree[tap])) * near5;
                weights[tap] = Math.Max(early, late);
            }

            return weights;
        }

        internal void Reset()
        {
            Array.Clear(_history, 0, _history.Length);
            _write = 0;
        }

        internal float Observe(float[] samples, int offset, int count, int channels)
        {
            if (_channels != channels)
            {
                Reset();
                _channels = channels;
            }

            float samplePeak = 0f;
            float phasePeak = 0f;
            int lastFrame = offset + count - channels;
            for (int frame = offset; frame <= lastFrame; frame += channels)
            {
                int start = _write;
                for (int channel = 0; channel < channels; ++channel)
                {
                    float sample = samples[frame + channel];
                    float magnitude = Math.Abs(sample);
                    if (magnitude <= float.MaxValue)
                    {
                        samplePeak = Math.Max(samplePeak, magnitude);
                    }
                    else
                    {
                        sample = 0f;
                    }

                    phasePeak = Math.Max(phasePeak, Interpolate(start, sample));
                    start += 2 * Taps;
                }

                _write = _write == 0 ? Taps - 1 : _write - 1;
            }

            return phasePeak <= float.MaxValue ? Math.Max(samplePeak, phasePeak) : samplePeak;
        }

        /// <summary>Reads one frame: its true peak across channels, and how far a changing gain can move that reading.</summary>
        /// <remarks>
        /// <paramref name="spread"/> bounds the change. If the gain on the samples the filter reads changes by at most
        /// <c>s</c> per sample, a point reads at most <c>s * spread</c> above the steady-gain reading. Each sample's
        /// weight is the coefficient's size times its distance from the phase's centre sample.
        /// </remarks>
        internal float ObserveFrame(float[] samples, int frameStart, int channels, out float spread)
        {
            if (_channels != channels)
            {
                Reset();
                _channels = channels;
            }

            float peak = 0f;
            float widest = 0f;
            int start = _write;
            for (int channel = 0; channel < channels; ++channel)
            {
                float sample = samples[frameStart + channel];
                float magnitude = Math.Abs(sample);
                if (magnitude <= float.MaxValue)
                {
                    peak = Math.Max(peak, magnitude);
                }
                else
                {
                    sample = 0f;
                }

                // A point that overflows reads as infinite, so a limiter turns it down to silence rather than ignore it.
                peak = Math.Max(peak, Interpolate(start, sample));

                float channelSpread = 0f;
                for (int tap = 0; tap < Taps; ++tap)
                {
                    channelSpread += SpreadWeights[tap] * Math.Abs(_history[start + tap]);
                }

                widest = Math.Max(widest, channelSpread);
                start += 2 * Taps;
            }

            _write = _write == 0 ? Taps - 1 : _write - 1;
            spread = widest;
            return peak;
        }

        // Stores the sample and returns the largest of the four interpolated points for this channel.
        private float Interpolate(int start, float sample)
        {
            // Duplicate the circular history so each FIR read is contiguous.
            _history[start] = sample;
            _history[start + Taps] = sample;
            float phase0 = 0f;
            float phase1 = 0f;
            float phase2 = 0f;
            float phase3 = 0f;
            for (int tap = 0; tap < Taps; ++tap)
            {
                float input = _history[start + tap];
                phase0 += input * PhaseZero[tap];
                phase1 += input * PhaseOne[tap];
                phase2 += input * PhaseTwo[tap];
                phase3 += input * PhaseThree[tap];
            }

            float peak = Math.Abs(phase0);
            peak = Math.Max(peak, Math.Abs(phase1));
            peak = Math.Max(peak, Math.Abs(phase2));
            return Math.Max(peak, Math.Abs(phase3));
        }
    }
}
