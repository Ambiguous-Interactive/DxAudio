namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>Lets any sound ring the modes of a glass, a bowl or a bell.</summary>
    /// <remarks>
    /// The modes have the settings, ranges and defaults of a <see cref="DspResonatorBank"/>, but the sound that comes in
    /// rings them, not a strike. A steady tone on the loudest mode comes out about as loud as it goes in, whatever the
    /// decay and the number of modes, and no sound comes out more than four times as loud while the settings stay. Hits and
    /// noise spend little time on a mode, so they ring it quietly.
    ///
    /// Every setting can change while the modes ring: they go on at the new settings, and a mode that is taken away fades
    /// out. A mode below 20 Hz or above 45% of the sample rate does not ring, and no mode fades faster than in about one
    /// of its cycles.
    /// </remarks>
    public sealed class DspResonatorFilter : DspEffect
    {
        public const float DefaultMix = 0.5f;

        // The part of the power of all modes that counts when more than ten are as loud as the loudest one.
        private const double CrowdShare = 0.1;

        // Far below the smallest float, so clearing it changes no sample. It keeps old modes off slow subnormal numbers.
        private const double SilentLevel = 1e-200;

        public override string DisplayName => "Resonator";

        /// <inheritdoc cref="DspResonatorBank.ModeCount"/>
        public int ModeCount
        {
            get => _modes.ModeCount;
            set => _modes.ModeCount = value;
        }

        /// <inheritdoc cref="DspResonatorBank.BaseFrequencyHz"/>
        public float BaseFrequencyHz
        {
            get => _modes.BaseFrequencyHz;
            set => _modes.BaseFrequencyHz = value;
        }

        /// <inheritdoc cref="DspResonatorBank.RatioSet"/>
        public DspResonatorRatioSet RatioSet
        {
            get => _modes.RatioSet;
            set => _modes.RatioSet = value;
        }

        /// <inheritdoc cref="DspResonatorBank.DecaySeconds"/>
        public float DecaySeconds
        {
            get => _modes.DecaySeconds;
            set => _modes.DecaySeconds = value;
        }

        /// <inheritdoc cref="DspResonatorBank.BrightnessTilt"/>
        public float BrightnessTilt
        {
            get => _modes.BrightnessTilt;
            set => _modes.BrightnessTilt = value;
        }

        /// <inheritdoc cref="DspResonatorBank.DampingSpread"/>
        public float DampingSpread
        {
            get => _modes.DampingSpread;
            set => _modes.DampingSpread = value;
        }

        /// <summary>The part of the output that comes from the modes. The rest is the sound that came in.</summary>
        /// <remarks>At zero the modes are silent, but they keep ringing, so that a live change can bring them in.</remarks>
        public float Mix
        {
            get => _mix;
            set => _mix = AudioMath.ClampFinite(value, 0f, 1f, DefaultMix);
        }

        internal DspModes Modes => _modes;

        private readonly DspModes _modes = new();
        private readonly Band[] _bands = new Band[DspResonatorBank.MaximumModeCount];
        private readonly double[] _turnX = new double[DspResonatorBank.MaximumModeCount];
        private readonly double[] _turnY = new double[DspResonatorBank.MaximumModeCount];
        private readonly double[] _gainX = new double[DspResonatorBank.MaximumModeCount];
        private readonly double[] _gainY = new double[DspResonatorBank.MaximumModeCount];
        private double[] _x = Array.Empty<double>();
        private double[] _y = Array.Empty<double>();
        private double _directGain;
        private float _mix = DefaultMix;
        private DspRamp _mixRamp;
        private int _mixFramesLeft;
        private int _mixRampFrames;
        private int _sampleRate;
        private int _channels;

        public DspResonatorFilter()
        {
            _modes.RegisterParameters(RegisterParameter);
            RegisterParameter(new DspParameterDescriptor("mix", "Mix", 0f, 1f, DefaultMix), () => _mix, value => Mix = value);
        }

        /// <inheritdoc cref="DspResonatorBank.TrySetCustomRatios"/>
        public bool TrySetCustomRatios(float[] ratios)
        {
            return _modes.TrySetCustomRatios(ratios);
        }

        /// <inheritdoc cref="DspResonatorBank.ClearCustomRatios"/>
        public void ClearCustomRatios()
        {
            _modes.ClearCustomRatios();
        }

        /// <inheritdoc cref="DspResonatorBank.CopyModeRatios"/>
        public int CopyModeRatios(float[] destination)
        {
            return _modes.CopyRatios(destination);
        }

        public override void Process(float[] buffer, int offset, int count, int channels)
        {
            if (buffer == null || channels <= 0 || channels != _channels || offset < 0 || count <= 0 || count % channels != 0 || buffer.Length - count < offset)
            {
                return;
            }

            if (_modes.TryUpdate(_sampleRate, out DspModes.Mode[] modes))
            {
                Tune(modes);
            }

            float mix = _mix;
            if (mix != _mixRamp.Target)
            {
                _mixRamp.Aim(mix, _mixFramesLeft, _mixRampFrames);
                _mixFramesLeft = _mixRampFrames;
            }

            for (int channel = 0; channel < channels; ++channel)
            {
                Ring(buffer, offset + channel, offset + count, channel * DspResonatorBank.MaximumModeCount);
            }

            _mixFramesLeft = Math.Max(0, _mixFramesLeft - (count / channels));
        }

        public override void Reset()
        {
            _mixRamp = new DspRamp { Target = _mix };
            _mixFramesLeft = 0;
            Array.Clear(_x, 0, _x.Length);
            Array.Clear(_y, 0, _y.Length);
        }

        protected override void PrepareCore(int sampleRate, int maxBlockSize, int channels)
        {
            _sampleRate = sampleRate;
            _channels = channels;
            _mixRampFrames = AudioMath.CeilingToInt(DspRamp.Seconds * sampleRate, 1, int.MaxValue);
            _x = new double[checked(DspResonatorBank.MaximumModeCount * channels)];
            _y = new double[_x.Length];
            Reset();
        }

        /// <summary>Turns the settings into the gains of each mode, so that the loudest steady tone comes out as loud as it goes in.</summary>
        /// <remarks>
        /// Each mode passes one narrow band, with the same gain at its peak for any decay: a resonator with a constant peak
        /// gain, <c>(1 - r^2) / 2 * (1 - z^-2) / (1 - 2 r cos(w) z^-1 + r^2 z^-2)</c>. It runs as a point (x, y) that turns and
        /// shrinks in each frame, which stays bounded while the settings move.
        /// </remarks>
        private void Tune(DspModes.Mode[] modes)
        {
            double lowestTurn = 2d * Math.PI * DspResonatorBank.MinimumBaseFrequencyHz / _sampleRate;
            for (int index = 0; index < DspResonatorBank.MaximumModeCount; ++index)
            {
                DspModes.Mode mode = modes[index];
                ref Band band = ref _bands[index];
                if (mode.Weight != 0d && lowestTurn <= mode.Turn)
                {
                    band.Weight = mode.Weight;
                    band.Turn = mode.Turn;
                }
                else
                {
                    // The mode gets no more sound. What still rings keeps its pitch and fades out.
                    band.Weight = 0d;
                }

                // A faster decay than this has no tone left, and its band would reach down to 0 Hz.
                double radius = Math.Exp(Math.Max(mode.LogDecay, -band.Turn));
                double power = radius * radius;
                double cosine = Math.Cos(band.Turn);
                _turnX[index] = radius * cosine;
                _turnY[index] = radius * Math.Sin(band.Turn);
                band.Power = power;
                band.Width = (1d - power) / (1d + power);
                band.Cosine = 2d * radius * cosine / (1d + power);
                band.Sine = Math.Sqrt(1d - (band.Cosine * band.Cosine));
            }

            double scale = 0.5d / Math.Sqrt(FindLoudestPower());
            _directGain = 0d;
            for (int index = 0; index < DspResonatorBank.MaximumModeCount; ++index)
            {
                Band band = _bands[index];
                _gainX[index] = 0d;
                _gainY[index] = 0d;
                if (band.Weight != 0d)
                {
                    double gain = band.Weight * scale * (1d - band.Power);
                    double older = gain / band.Power;
                    _gainX[index] = gain + older;
                    _gainY[index] = (older - gain) * _turnX[index] / _turnY[index];
                    _directGain -= older;
                }
            }
        }

        /// <summary>The highest power that all modes together give to a steady tone at the peak of one of them. No other tone is much louder.</summary>
        /// <remarks>Many modes of one level can add up for other sounds, so their powers also count. That keeps the peak of any sound under four.</remarks>
        private double FindLoudestPower()
        {
            double loudest = 0d;
            double total = 0d;
            foreach (Band tone in _bands)
            {
                if (tone.Weight == 0d)
                {
                    continue;
                }

                total += tone.Weight * tone.Weight;
                double real = 0d;
                double imaginary = 0d;
                foreach (Band band in _bands)
                {
                    if (band.Weight != 0d)
                    {
                        double distance = (tone.Cosine - band.Cosine) / (tone.Sine * band.Width);
                        double level = band.Weight / (1d + (distance * distance));
                        real += level;
                        imaginary += level * distance;
                    }
                }

                loudest = Math.Max(loudest, (real * real) + (imaginary * imaginary));
            }

            return Math.Max(loudest, CrowdShare * total);
        }

        /// <summary>Rings the modes of one channel with its sound, and mixes the two.</summary>
        /// <param name="first">Where the modes of the channel start.</param>
        private void Ring(float[] buffer, int sample, int end, int first)
        {
            double[] turnX = _turnX;
            double[] turnY = _turnY;
            double[] gainX = _gainX;
            double[] gainY = _gainY;
            double[] x = _x;
            double[] y = _y;
            int modeCount = CountModes(first);
            int channels = _channels;
            int framesLeft = _mixFramesLeft;
            double directGain = _directGain;
            double mix = _mixRamp.Target;
            for (; sample < end; sample += channels)
            {
                double input = buffer[sample];
                double ring = input * directGain;
                for (int index = 0; index < modeCount; ++index)
                {
                    int mode = first + index;
                    double oldX = x[mode];
                    double oldY = y[mode];
                    double newX = (turnX[index] * oldX) - (turnY[index] * oldY) + (gainX[index] * input);
                    x[mode] = newX;
                    y[mode] = (turnY[index] * oldX) + (turnX[index] * oldY) + (gainY[index] * input);
                    ring += newX;
                }

                if (0 < framesLeft)
                {
                    --framesLeft;
                    mix = _mixRamp.At(framesLeft);
                }

                // A ring below the smallest float becomes 0 or -0. Adding 0 gives 0 for both, as when the ring is over.
                buffer[sample] = (float)((input * (1d - mix)) + (ring * mix)) + 0f;
            }

            for (int mode = first; mode < first + modeCount; ++mode)
            {
                if (Math.Abs(x[mode]) + Math.Abs(y[mode]) < SilentLevel)
                {
                    x[mode] = 0d;
                    y[mode] = 0d;
                }
            }
        }

        /// <summary>Leaves out the last modes of a channel, up to the first one that gets sound or still rings.</summary>
        private int CountModes(int first)
        {
            int count = DspResonatorBank.MaximumModeCount;
            while (0 < count && _bands[count - 1].Weight == 0d && _x[first + count - 1] == 0d && _y[first + count - 1] == 0d)
            {
                --count;
            }

            return count;
        }

        /// <summary>The shape of the band that one mode passes. A band with a weight of zero passes nothing.</summary>
        private struct Band
        {
            public double Weight;
            public double Turn;
            public double Power;
            public double Width;
            public double Cosine;
            public double Sine;
        }
    }
}
