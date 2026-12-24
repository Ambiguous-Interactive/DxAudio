namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>Shapes the spectrum around one corner: a low pass, high pass, band pass, notch, peak or bell.</summary>
    /// <remarks>
    /// The core is a topology-preserving state-variable filter, so the same two integrators answer every mode and the
    /// filter stays stable while a knob moves. A low pass keeps everything below the corner and rolls off above it, a
    /// high pass does the reverse, a band pass keeps a window around the corner, a notch removes it, and a peak or a
    /// bell lifts or cuts it by <see cref="PeakDecibels" /> while leaving the rest alone.
    ///
    /// <see cref="FrequencyHz" />, <see cref="Quality" /> and <see cref="PeakDecibels" /> are read every frame and
    /// reached over a 10 ms time constant, because a corner that jumps clicks. The mode is
    /// read once per block and only swaps the output mix, except that <see cref="DspFilterMode.Bell" /> also moves its
    /// damping with the gain; the output itself steps either way, so switch the mode at a quiet moment. A non-finite
    /// sample latches both integrators until <see cref="Reset" />, because the core feeds its own state back.
    /// </remarks>
    public sealed class DspFilter : DspEffect
    {
        /// <summary>The corner a new filter starts at, in hertz.</summary>
        public const float DefaultFrequencyHz = 1_000f;

        /// <summary>A quality that gives a flat passband and no lift at the corner, the usual starting point.</summary>
        public const float DefaultQuality = 0.7071f;

        /// <summary>The highest corner an author may choose, in hertz; a lower rate caps it further.</summary>
        public const float MaximumFrequencyHz = 20_000f;

        /// <summary>The lowest corner a filter accepts, in hertz.</summary>
        public const float MinimumFrequencyHz = 10f;

        /// <summary>The lowest quality a filter accepts, which makes the widest band.</summary>
        public const float MinimumQuality = 0.1f;

        /// <summary>The highest quality a filter accepts, which makes the narrowest band.</summary>
        public const float MaximumQuality = 20f;

        /// <summary>The lowest peak gain a filter accepts, in decibels.</summary>
        public const float MinimumPeakDecibels = -24f;

        /// <summary>The highest peak gain a filter accepts, in decibels.</summary>
        public const float MaximumPeakDecibels = 24f;

        internal const DspFilterMode DefaultMode = DspFilterMode.LowPass;

        /// <summary>How long a knob move takes to close about 63% of its step, in seconds.</summary>
        private const float SmoothingSeconds = 0.01f;

        public override string DisplayName => "Filter";

        /// <summary>Which part of the spectrum the stage keeps.</summary>
        public DspFilterMode Mode
        {
            get => _mode;
            set => _mode = value;
        }

        /// <summary>The corner of the band, from 10 to 20,000 Hz.</summary>
        /// <remarks>The prepared sample rate caps it at 45% of that rate.</remarks>
        public float FrequencyHz
        {
            get => _frequencyHz;
            set
            {
                if (AudioMath.IsFinite(value))
                {
                    _frequencyHz = LimitFrequencyHz(value);
                }
            }
        }

        /// <summary>
        /// How narrow the band is: higher narrows it and lifts the corner of a low pass or a high pass, lower is wider
        /// and gentler.
        /// </summary>
        /// <remarks>
        /// A band pass stays at unity in its centre and a notch stays a null at every quality; those two only narrow.
        /// </remarks>
        public float Quality
        {
            get => _quality;
            set
            {
                if (AudioMath.IsFinite(value))
                {
                    _quality = LimitQuality(value);
                }
            }
        }

        /// <summary>
        /// How far <see cref="DspFilterMode.Peak" /> or <see cref="DspFilterMode.Bell" /> moves the band, in decibels;
        /// every other mode ignores it.
        /// </summary>
        public float PeakDecibels
        {
            get => _peakDecibels;
            set
            {
                if (AudioMath.IsFinite(value))
                {
                    _peakDecibels = LimitPeakDecibels(value);
                }
            }
        }

        private DspFilterMode _mode;
        private float _frequencyHz;
        private float _quality;
        private float _peakDecibels;
        private float _appliedFrequencyHz;
        private float _appliedQuality;
        private float _appliedPeakDecibels;
        private double _targetG;
        private double _targetK;
        private double _targetPeakGain;
        private double _activeG;
        private double _activeK;
        private double _activePeakGain;
        private double _smoothingCoefficient;
        private double[] _integratorOne;
        private double[] _integratorTwo;
        private int _sampleRate;
        private int _channels;

        public DspFilter()
        {
            _mode = DefaultMode;
            _frequencyHz = DefaultFrequencyHz;
            _quality = DefaultQuality;
            _peakDecibels = 0f;
            _appliedFrequencyHz = float.NaN;
            _appliedQuality = DefaultQuality;
            _appliedPeakDecibels = 0f;
            _targetG = 0d;
            _targetK = 1d / DefaultQuality;
            _targetPeakGain = 1d;
            _activeG = 0d;
            _activeK = _targetK;
            _activePeakGain = 1d;
            _smoothingCoefficient = 1d;
            _integratorOne = Array.Empty<double>();
            _integratorTwo = Array.Empty<double>();
            RegisterParameter(
                new DspParameterDescriptor("frequencyHz", "Frequency", MinimumFrequencyHz, MaximumFrequencyHz, DefaultFrequencyHz, DspParameterUnit.Hertz, DspPortKind.Control),
                () => _frequencyHz,
                value => FrequencyHz = value
            );
            RegisterParameter(
                new DspParameterDescriptor("quality", "Quality", MinimumQuality, MaximumQuality, DefaultQuality, DspParameterUnit.None, DspPortKind.Control),
                () => _quality,
                value => Quality = value
            );
            RegisterParameter(
                new DspParameterDescriptor("peakDecibels", "Peak Gain", MinimumPeakDecibels, MaximumPeakDecibels, 0f, DspParameterUnit.Decibels, DspPortKind.Control),
                () => _peakDecibels,
                value => PeakDecibels = value
            );
        }

        /// <summary>The nearest frequency that a filter takes, or the default for a value that is not finite.</summary>
        internal static float LimitFrequencyHz(float value)
        {
            return AudioMath.ClampFinite(value, MinimumFrequencyHz, MaximumFrequencyHz, DefaultFrequencyHz);
        }

        /// <summary>The nearest quality that a filter takes, or the default for a value that is not finite.</summary>
        internal static float LimitQuality(float value)
        {
            return AudioMath.ClampFinite(value, MinimumQuality, MaximumQuality, DefaultQuality);
        }

        /// <summary>The nearest peak that a filter takes, or 0 dB for a value that is not finite.</summary>
        internal static float LimitPeakDecibels(float value)
        {
            return AudioMath.ClampFinite(value, MinimumPeakDecibels, MaximumPeakDecibels, 0f);
        }

        private static double Shape(DspFilterMode mode, double input, double band, double low, double damping, double peakGain)
        {
            switch (mode)
            {
                case DspFilterMode.LowPass:
                    return low;
                case DspFilterMode.HighPass:
                    return input - (damping * band) - low;
                case DspFilterMode.BandPass:
                    // The band output of this core peaks at the quality; the damping turns that into unity.
                    return damping * band;
                case DspFilterMode.Notch:
                    return input - (damping * band);
                case DspFilterMode.Peak:
                case DspFilterMode.Bell:
                    /*
                        Both mix the band under the dry signal; a bell moves the damping with the gain, so the skirts
                        mirror. At the corner the band reads 1 / damping, which leaves exactly the gain for either mode.
                    */
                    return input + ((peakGain - 1d) * damping * band);
                default:
                    // An unset mode passes the block through rather than guessing a band the author did not ask for.
                    return input;
            }
        }

        public override void Process(float[] buffer, int offset, int count, int channels)
        {
            if (buffer == null || channels <= 0 || channels != _channels || offset < 0 || count <= 0 || count % channels != 0 || buffer.Length - count < offset)
            {
                return;
            }

            SyncTargets();

            int stride = channels;
            int frames = count / stride;

            // A knob move is a ramp, not a step: each frame follows its target a little, so a sweep does not click.
            double g = _activeG;
            double k = _activeK;
            double peakGain = _activePeakGain;
            double targetG = _targetG;
            double targetK = _targetK;
            double targetPeakGain = _targetPeakGain;
            double smoothing = _smoothingCoefficient;
            DspFilterMode mode = _mode;
            double[] integratorOne = _integratorOne;
            double[] integratorTwo = _integratorTwo;

            if (stride == 2)
            {
                double oneLeft = integratorOne[0];
                double twoLeft = integratorTwo[0];
                double oneRight = integratorOne[1];
                double twoRight = integratorTwo[1];
                int end = offset + count;
                for (int index = offset; index < end; index += 2)
                {
                    g += (targetG - g) * smoothing;
                    k += (targetK - k) * smoothing;
                    peakGain += (targetPeakGain - peakGain) * smoothing;

                    double damping = mode == DspFilterMode.Bell ? k / Math.Sqrt(peakGain) : k;
                    double a1 = 1d / (1d + (g * (g + damping)));
                    double a2 = g * a1;
                    double a3 = g * a2;

                    int rightIndex = index + 1;
                    double inputLeft = buffer[index];
                    double v3Left = inputLeft - twoLeft;
                    double bandLeft = (a1 * oneLeft) + (a2 * v3Left);
                    double lowLeft = twoLeft + (a2 * oneLeft) + (a3 * v3Left);
                    oneLeft = (2d * bandLeft) - oneLeft;
                    twoLeft = (2d * lowLeft) - twoLeft;
                    buffer[index] = (float)Shape(mode, inputLeft, bandLeft, lowLeft, damping, peakGain);

                    double inputRight = buffer[rightIndex];
                    double v3Right = inputRight - twoRight;
                    double bandRight = (a1 * oneRight) + (a2 * v3Right);
                    double lowRight = twoRight + (a2 * oneRight) + (a3 * v3Right);
                    oneRight = (2d * bandRight) - oneRight;
                    twoRight = (2d * lowRight) - twoRight;
                    buffer[rightIndex] = (float)Shape(mode, inputRight, bandRight, lowRight, damping, peakGain);
                }

                integratorOne[0] = oneLeft;
                integratorTwo[0] = twoLeft;
                integratorOne[1] = oneRight;
                integratorTwo[1] = twoRight;
            }
            else if (stride == 1)
            {
                double one = integratorOne[0];
                double two = integratorTwo[0];
                int end = offset + count;
                for (int index = offset; index < end; ++index)
                {
                    g += (targetG - g) * smoothing;
                    k += (targetK - k) * smoothing;
                    peakGain += (targetPeakGain - peakGain) * smoothing;

                    double damping = mode == DspFilterMode.Bell ? k / Math.Sqrt(peakGain) : k;
                    double a1 = 1d / (1d + (g * (g + damping)));
                    double a2 = g * a1;
                    double a3 = g * a2;

                    double input = buffer[index];
                    double v3 = input - two;
                    double band = (a1 * one) + (a2 * v3);
                    double low = two + (a2 * one) + (a3 * v3);
                    one = (2d * band) - one;
                    two = (2d * low) - two;
                    buffer[index] = (float)Shape(mode, input, band, low, damping, peakGain);
                }

                integratorOne[0] = one;
                integratorTwo[0] = two;
            }
            else
            {
                for (int frame = 0; frame < frames; ++frame)
                {
                    g += (targetG - g) * smoothing;
                    k += (targetK - k) * smoothing;
                    peakGain += (targetPeakGain - peakGain) * smoothing;

                    /*
                        The integrator coefficients follow from the smoothed corner every frame, so a moving corner never
                        jumps between two sets of poles.
                        A bell moves its damping with the gain, so an equally sized boost and cut have the same width. The
                        gain is clamped to -24 dB, so its square root never reaches zero on the audio thread.
                    */
                    double damping = mode == DspFilterMode.Bell ? k / Math.Sqrt(peakGain) : k;
                    double a1 = 1d / (1d + (g * (g + damping)));
                    double a2 = g * a1;
                    double a3 = g * a2;

                    int frameStart = offset + (frame * stride);
                    for (int channel = 0; channel < stride; ++channel)
                    {
                        int index = frameStart + channel;
                        double input = buffer[index];
                        double one = integratorOne[channel];
                        double two = integratorTwo[channel];
                        double v3 = input - two;
                        double band = (a1 * one) + (a2 * v3);
                        double low = two + (a2 * one) + (a3 * v3);
                        integratorOne[channel] = (2d * band) - one;
                        integratorTwo[channel] = (2d * low) - two;
                        buffer[index] = (float)Shape(mode, input, band, low, damping, peakGain);
                    }
                }
            }

            _activeG = g;
            _activeK = k;
            _activePeakGain = peakGain;
        }

        public override void Reset()
        {
            SyncTargets();
            _activeG = _targetG;
            _activeK = _targetK;
            _activePeakGain = _targetPeakGain;
            if (_integratorOne != null)
            {
                Array.Clear(_integratorOne, 0, _integratorOne.Length);
            }

            if (_integratorTwo != null)
            {
                Array.Clear(_integratorTwo, 0, _integratorTwo.Length);
            }
        }

        protected override void PrepareCore(int sampleRate, int maxBlockSize, int channels)
        {
            _sampleRate = sampleRate;
            _channels = channels;
            _integratorOne = new double[channels];
            _integratorTwo = new double[channels];
            _smoothingCoefficient = AudioMath.OnePoleCoefficientDouble(SmoothingSeconds, sampleRate);
            _appliedFrequencyHz = float.NaN;
            _appliedQuality = float.NaN;
            _appliedPeakDecibels = float.NaN;
            Reset();
        }

        private void SyncTargets()
        {
            // Keep 64-bit target writes on the render/reset path so 32-bit setters never tear double fields.
            float frequencyHz = _frequencyHz;
            if (frequencyHz != _appliedFrequencyHz && 0 < _sampleRate)
            {
                // A corner at or above Nyquist makes the tangent run away, so it stops at 45% of the rate.
                double hertz = Math.Min((double)frequencyHz, 0.45d * _sampleRate);
                _targetG = Math.Tan((Math.PI * hertz) / _sampleRate);
                _appliedFrequencyHz = frequencyHz;
            }

            float quality = _quality;
            if (quality != _appliedQuality)
            {
                _targetK = 1d / quality;
                _appliedQuality = quality;
            }

            float peakDecibels = _peakDecibels;
            if (peakDecibels != _appliedPeakDecibels)
            {
                _targetPeakGain = Math.Pow(10d, peakDecibels / 20d);
                _appliedPeakDecibels = peakDecibels;
            }
        }
    }
}
