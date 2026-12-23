namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>
    /// Turns a signal at twice the output rate into one at the output rate, with a 33-tap linear-phase low-pass filter
    /// that removes what would alias.
    /// </summary>
    internal sealed class DspHalfRateDecimator
    {
        /// <summary>The input samples that make one output sample.</summary>
        public const int Factor = 2;

        /// <summary>The constant delay of the filter, in output samples.</summary>
        public const int LatencySamples = HalfOrder / Factor;

        private const int HalfOrder = 16;
        private const int HistoryMask = 63;

        /*
            33-tap symmetric Kaiser-windowed low-pass FIR (fc = 0.20 of the 2x rate = 0.40 * sampleRate, beta = 6.5).
            Stored as the 17 unique half-taps from outer edge [0] to center [16].
        */
        private static readonly double[] HalfTaps =
        {
            +1.78031579634712830e-04d,
            0d,
            -1.11931686386051890e-03d,
            -1.27699096544684723e-03d,
            +2.15065089699755180e-03d,
            +5.49895623450726272e-03d,
            0d,
            -1.20622210810399141e-02d,
            -1.05603906735392324e-02d,
            +1.46810712594971499e-02d,
            +3.26758883799985814e-02d,
            0d,
            -6.26271596011439835e-02d,
            -5.61068418926275042e-02d,
            +8.92796873196855939e-02d,
            +2.99258855898299370e-01d,
            +4.00059559018076050e-01d,
        };

        private readonly double[] _history = new double[HistoryMask + 1];
        private int _position;

        /// <summary>Takes the next two input samples and returns the next output sample.</summary>
        public double Process(double first, double second)
        {
            double[] history = _history;
            double[] halfTaps = HalfTaps;
            int newest = (_position + 1) & HistoryMask;
            history[_position] = first;
            history[newest] = second;
            _position = (newest + 1) & HistoryMask;

            // Symmetric convolution over the 33 most recent input samples.
            int oldest = (newest - (HalfOrder * 2)) & HistoryMask;
            double sum = halfTaps[HalfOrder] * history[(newest - HalfOrder) & HistoryMask];
            for (int k = 0; k < HalfOrder; ++k)
            {
                double tap = halfTaps[k];
                if (tap != 0d)
                {
                    int left = (oldest + k) & HistoryMask;
                    int right = (newest - k) & HistoryMask;
                    sum += tap * (history[left] + history[right]);
                }
            }

            return sum;
        }

        public void Reset()
        {
            Array.Clear(_history, 0, _history.Length);
            _position = 0;
        }
    }
}
