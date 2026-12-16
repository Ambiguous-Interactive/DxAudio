namespace WallstopStudios.DxAudio.Editor
{
    using System;
    using System.Numerics;

    /// <summary>Peaks from the selected player and the latest spectrum from the music player.</summary>
    public sealed class MixMonitorPlayerMeter
    {
        internal const int SampleCount = 1024;

        /// <summary>Bin edges of the music spectrum bars. Each band includes its first bin and excludes the next edge.</summary>
        public static ReadOnlySpan<int> SpectrumBandEdges => BandEdges;

        private static readonly int[] BandEdges = MakeBandEdges();

        /// <summary>Left channel or the mono signal.</summary>
        public (float Level, float Held) Left => (_left.Level, _left.Held);

        /// <summary>Right channel or the mono signal.</summary>
        public (float Level, float Held) Right => (_right.Level, _right.Held);

        /// <summary>Music spectrum until the next sample. Empty on the effects player.</summary>
        public ReadOnlySpan<float> Spectrum => _spectrum;

        /// <summary>Spectrum sample rate in hertz. Zero before a measurement.</summary>
        public int SpectrumSampleRate { get; private set; }

        private readonly float[] _leftMix = new float[SampleCount];
        private readonly float[] _rightMix = new float[SampleCount];
        private readonly float[] _spectrum;
        private readonly Complex[] _transform;
        private readonly Complex[] _rotations;
        private readonly double[] _window;
        private MixMonitorPeakChannel _left;
        private MixMonitorPeakChannel _right;

        internal MixMonitorPlayerMeter(bool spectrum = false)
        {
            if (!spectrum)
            {
                _spectrum = Array.Empty<float>();
                return;
            }

            _spectrum = new float[SampleCount / 2 + 1];
            _transform = new Complex[SampleCount];
            _rotations = new Complex[SampleCount / 2];
            _window = new double[SampleCount];
            for (int index = 0; index < SampleCount; ++index)
            {
                double phase = 2d * Math.PI * index / SampleCount;
                // Periodic Hann, normalized for the amplitude of a tone centered in a bin.
                _window[index] = (0.5d - 0.5d * Math.Cos(phase)) * (4d / SampleCount);
                if (index < _rotations.Length)
                {
                    _rotations[index] = Complex.FromPolarCoordinates(1d, -phase);
                }
            }
        }

        private static int[] MakeBandEdges()
        {
            const int Bands = 32;
            const int Nyquist = SampleCount / 2;
            int[] edges = new int[Bands + 1];
            edges[0] = 1;
            for (int band = 1; band < Bands; ++band)
            {
                int bin = (int)Math.Ceiling(Math.Pow(Nyquist, (double)band / Bands));
                edges[band] = Math.Max(edges[band - 1] + 1, bin);
            }
            edges[Bands] = Nyquist + 1;
            return edges;
        }

        private static float Peak(float[] mix)
        {
            float peak = 0f;
            foreach (float sample in mix)
            {
                peak = Math.Max(peak, Math.Abs(sample));
            }
            return peak;
        }

        internal void AddChannel(float[] samples, bool right, int offset = 0, int stride = 1)
        {
            float[] mix = right ? _rightMix : _leftMix;
            for (int index = 0; index < SampleCount; ++index)
            {
                float sample = samples[offset];
                offset += stride;
                if (-float.MaxValue <= sample && sample <= float.MaxValue)
                {
                    mix[index] += sample;
                }
            }
        }

        internal void FinishSample(double now, int sampleRate = 0)
        {
            float left = Peak(_leftMix);
            float right = Peak(_rightMix);
            _left.Sample(left, hasSignal: true, now);
            _right.Sample(right, hasSignal: true, now);

            int binCount = _spectrum.Length;
            if (0 < binCount)
            {
                SpectrumSampleRate = sampleRate;
                Array.Clear(_spectrum, 0, binCount);
                if (0f < left || 0f < right)
                {
                    AccumulateSpectrum(_leftMix);
                    AccumulateSpectrum(_rightMix);
                    for (int bin = 0; bin < binCount; ++bin)
                    {
                        _spectrum[bin] = (float)Math.Sqrt(_spectrum[bin] * 0.5f);
                    }
                }
            }

            ClearMix();
        }

        internal void Clear()
        {
            _left = new();
            _right = new();
            SpectrumSampleRate = 0;
            Array.Clear(_spectrum, 0, _spectrum.Length);
            ClearMix();
        }

        private void ClearMix()
        {
            Array.Clear(_leftMix, 0, _leftMix.Length);
            Array.Clear(_rightMix, 0, _rightMix.Length);
        }

        private void AccumulateSpectrum(float[] mix)
        {
            // Order the windowed samples by reversed index, then combine adjacent frequency transforms.
            for (int index = 0, reversed = 0; index < SampleCount; ++index)
            {
                _transform[reversed] = mix[index] * _window[index];
                int bit = SampleCount >> 1;
                while ((reversed & bit) != 0)
                {
                    reversed ^= bit;
                    bit >>= 1;
                }
                reversed ^= bit;
            }

            for (int half = 1; half < SampleCount; half *= 2)
            {
                int width = half * 2;
                int stride = SampleCount / width;
                for (int start = 0; start < SampleCount; start += width)
                {
                    for (int offset = 0; offset < half; ++offset)
                    {
                        int lower = start + offset;
                        int upper = lower + half;
                        Complex even = _transform[lower];
                        Complex odd = _transform[upper] * _rotations[offset * stride];
                        _transform[lower] = even + odd;
                        _transform[upper] = even - odd;
                    }
                }
            }

            int binCount = _spectrum.Length;
            for (int bin = 0; bin < binCount; ++bin)
            {
                Complex value = _transform[bin];
                double power = value.Real * value.Real + value.Imaginary * value.Imaginary;
                // DC and Nyquist have no corresponding negative-frequency contribution.
                _spectrum[bin] += (float)(bin == 0 || bin == SampleCount / 2 ? power * 0.25d : power);
            }
        }
    }
}
