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

        // The 33 samples that the filter reads, rounded up to whole input pairs.
        private const int Capacity = (HalfOrder * 2) + Factor;

        // Holds every sample twice, one capacity apart, so the newest 33 always lie in one straight run.
        private readonly double[] _history = new double[Capacity * 2];
        private int _position;

        /// <summary>Takes the next two input samples and returns the next output sample.</summary>
        public double Process(double first, double second)
        {
            double[] history = _history;
            int position = _position;
            int newest = position + Capacity + 1;
            history[position] = first;
            history[position + 1] = second;
            history[newest - 1] = first;
            history[newest] = second;
            _position = (position + Factor) % Capacity;

            /*
                Symmetric Kaiser-windowed low-pass FIR (fc = 0.20 of the 2x rate = 0.40 * sampleRate, beta = 6.5), from
                the center tap and then from the outer pairs in. Taps 1, 6 and 11 of each half are 0. Written out because
                a loop over a table of taps doubles the cost of an oscillator.
            */
            int oldest = newest - (HalfOrder * 2);
            return (4.00059559018076050e-01d * history[oldest + HalfOrder])
                + (1.78031579634712830e-04d * (history[oldest] + history[newest]))
                - (1.11931686386051890e-03d * (history[oldest + 2] + history[newest - 2]))
                - (1.27699096544684723e-03d * (history[oldest + 3] + history[newest - 3]))
                + (2.15065089699755180e-03d * (history[oldest + 4] + history[newest - 4]))
                + (5.49895623450726272e-03d * (history[oldest + 5] + history[newest - 5]))
                - (1.20622210810399141e-02d * (history[oldest + 7] + history[newest - 7]))
                - (1.05603906735392324e-02d * (history[oldest + 8] + history[newest - 8]))
                + (1.46810712594971499e-02d * (history[oldest + 9] + history[newest - 9]))
                + (3.26758883799985814e-02d * (history[oldest + 10] + history[newest - 10]))
                - (6.26271596011439835e-02d * (history[oldest + 12] + history[newest - 12]))
                - (5.61068418926275042e-02d * (history[oldest + 13] + history[newest - 13]))
                + (8.92796873196855939e-02d * (history[oldest + 14] + history[newest - 14]))
                + (2.99258855898299370e-01d * (history[oldest + 15] + history[newest - 15]));
        }

        public void Reset()
        {
            Array.Clear(_history, 0, _history.Length);
            _position = 0;
        }
    }
}
