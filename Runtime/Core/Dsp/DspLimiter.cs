namespace WallstopStudios.DxAudio
{
    using System;
    using System.Threading;

    /// <summary>Holds a signal under a ceiling by lowering its gain before the loudest sample arrives.</summary>
    /// <remarks>
    /// A limiter that reacts on the sample it hears is too late: the peak has already left for the output. So the
    /// signal is delayed by the lookahead, the gain is lowered on the way in, and the loud sample reaches the
    /// output already turned down. The delay is reported as <see cref="LatencySamples"/>.
    ///
    /// Attack is instant because the lookahead did the anticipation. Only the release is smoothed: a gain that
    /// jumped back up between two peaks would pump the level audibly.
    ///
    /// <see cref="TruePeak"/> also holds the peaks between samples under the ceiling, as a 4x oversampled meter reads
    /// them (ITU-R BS.1770-5). A peak detector alone is not enough there: a gain that moves while the meter's
    /// 12-sample filter reads it can push the interpolated peak over the ceiling. So true-peak mode averages the held
    /// gain over a ramp. While a peak is held, every gain the ramp averages is at or under that peak's own gain, so
    /// the ramp moves at most that gain over its length per sample. The limiter adds the most that slope can lift the
    /// meter's reading to the peak before it chooses the gain, and the output of a finite signal then measures at or
    /// under the ceiling, apart from float rounding.
    /// </remarks>
    public sealed class DspLimiter : DspEffect
    {
        /// <summary>A ceiling that leaves room for inter-sample peaks, in dBFS.</summary>
        public const float DefaultCeilingDecibels = -1f;

        /// <summary>The shortest delay true-peak mode runs with, in samples: 1 ms at 48 kHz.</summary>
        /// <remarks>
        /// A shorter delay leaves a shorter gain ramp, which costs level. The ramp is 10 samples shorter than the delay,
        /// and a ramp of <c>n</c> samples turns a limited peak down by up to a factor of 1 + 3.2 / <c>n</c> more than
        /// the ceiling needs: about 0.7 dB at 48 samples of delay and 0.12 dB at 240 (5 ms at 48 kHz), however hard
        /// the limiter works up to about 120 dB of reduction.
        /// </remarks>
        public const int MinimumTruePeakLatencySamples = 48;

        private const float QuietestCeiling = 0.0001f;
        private const float MaximumLookaheadSeconds = 1f;

        /*
            The meter's points at frame n read samples n - 11 to n, so the gain has to be down for all twelve. A peak
            found at frame n is held through frame n + delay, when sample n leaves. The ramp is this many frames
            shorter than the delay, so sample n - 11 leaves on an average of frames n onwards only.
        */
        private const int RampLead = TruePeakFilter.Taps - 2;

        /*
            Held gains enter the ramp as whole multiples of 2^-30, rounded down, so the ramp's integer sum is exact:
            it never drifts or goes negative, whatever mix of loud and quiet gains it holds. A gain under 2^-30, more
            than 180 dB of reduction, rounds to silence, which still holds the ceiling.
        */
        private const int RampUnit = 1 << 30;

        // A non-negative float's bits order as the float does, so a larger peak is a larger int; -1 is below them all.
        private const int NoUnreadTruePeak = -1;

        public override string DisplayName => "Limiter";

        /// <summary>The loudest sample that leaves the limiter, as a linear gain; with <see cref="TruePeak"/>, the loudest true peak.</summary>
        /// <remarks>
        /// Clamped between a hair above silence and full scale; a limiter never lifts a signal. A lowered ceiling
        /// holds every sample at once. In true-peak mode it holds the peaks between samples again 11 samples after the
        /// lookahead has passed, when the samples measured against the old ceiling have left the meter's window.
        /// </remarks>
        public float Ceiling
        {
            get => _ceiling;
            set
            {
                if (AudioMath.IsFinite(value))
                {
                    _ceiling = AudioMath.Clamp(value, QuietestCeiling, 1f);
                }
            }
        }

        /// <summary>How far ahead the limiter lowers its gain, in seconds.</summary>
        /// <remarks>
        /// It sizes the delay line, so a new value applies at the next <see cref="TryPrepare"/>. It is clamped to one
        /// second: a longer delay is a wrong setting, not a limiter. True-peak mode raises the delay to at least
        /// <see cref="MinimumTruePeakLatencySamples"/>.
        /// </remarks>
        public float LookaheadSeconds
        {
            get => _lookaheadSeconds;
            set
            {
                if (AudioMath.IsFinite(value))
                {
                    _lookaheadSeconds = AudioMath.Clamp(value, 0f, MaximumLookaheadSeconds);
                }
            }
        }

        /// <summary>How quickly the gain returns to unity after a peak, in seconds.</summary>
        public float ReleaseSeconds
        {
            get => _releaseSeconds;
            set
            {
                if (!AudioMath.IsFinite(value))
                {
                    return;
                }

                _releaseSeconds = Math.Max(0f, value);
                _releaseCoefficient = AudioMath.OnePoleCoefficient(_releaseSeconds, _sampleRate);
            }
        }

        /// <summary>Whether the ceiling also holds the peaks between samples, in dBTP, as ITU-R BS.1770 measures them.</summary>
        /// <remarks>
        /// Off by default. It sizes the delay line and the detector, so a change applies at the next
        /// <see cref="TryPrepare"/>. It runs the BS.1770 filter on the input and on the output, which costs more than 10
        /// times the CPU of sample-peak mode, and a short delay costs level; see <see cref="MinimumTruePeakLatencySamples"/>.
        /// </remarks>
        public bool TruePeak { get; set; }

        public override int LatencySamples => _delayFrames;

        /// <summary>How far the gain is currently held down, in decibels; zero is not limiting.</summary>
        public override float GainReductionDecibels => AudioMath.LinearToDecibels(_gain);

        private float _ceiling;
        private float _lookaheadSeconds;
        private float _releaseSeconds;
        private float[] _delay;
        private int _delayFrames;
        private int _delayIndex;
        private int _channels;
        private int _sampleRate;
        private float _releaseCoefficient;
        private float _gain;
        private int _holdFrames;
        private TruePeakFilter _detector;
        private TruePeakFilter _meter;
        private int[] _ramp;
        private long _rampSum;
        private int _rampIndex;
        private float _held;
        private int _unreadTruePeak;

        public DspLimiter()
        {
            _ceiling = AudioMath.DecibelsToLinear(DefaultCeilingDecibels);
            _lookaheadSeconds = 0.005f;
            _releaseSeconds = 0.05f;
            _delay = Array.Empty<float>();
            _ramp = Array.Empty<int>();
            _gain = 1f;
            _held = 1f;
            _unreadTruePeak = NoUnreadTruePeak;
        }

        public override void Process(float[] buffer, int offset, int count, int channels)
        {
            if (buffer == null || channels <= 0 || channels != _channels || offset < 0 || count <= 0 || count % channels != 0 || buffer.Length - count < offset)
            {
                return;
            }

            int stride = channels;
            if (_detector != null)
            {
                ProcessTruePeak(buffer, offset, count, stride);
                return;
            }

            int frames = count / stride;
            for (int frame = 0; frame < frames; ++frame)
            {
                int frameStart = offset + (frame * stride);
                int slot = _delayIndex * stride;
                float incomingPeak = 0f;
                float outgoingPeak = 0f;
                for (int channel = 0; channel < stride; ++channel)
                {
                    float incoming = Math.Abs(buffer[frameStart + channel]);
                    if (incomingPeak < incoming)
                    {
                        incomingPeak = incoming;
                    }

                    /*
                        The frame that leaves now was measured by an earlier block, so a ceiling lowered since
                        then has to be enforced against it as well.
                    */
                    if (0 < _delayFrames)
                    {
                        float outgoing = Math.Abs(_delay[slot + channel]);
                        if (outgoingPeak < outgoing)
                        {
                            outgoingPeak = outgoing;
                        }
                    }
                }

                /*
                    The hold keeps the gain steady while a peak travels the lookahead, so only an arriving peak
                    renews it. The countdown still runs whenever nothing renews it, even while a peak in flight holds
                    the gain down; otherwise a sustained passage would extend the hold by its own length.
                */
                if (_ceiling < incomingPeak)
                {
                    _holdFrames = _delayFrames;
                }
                else if (0 < _holdFrames)
                {
                    _holdFrames--;
                }

                float peak = outgoingPeak < incomingPeak ? incomingPeak : outgoingPeak;
                if (_ceiling < peak)
                {
                    /*
                        The frame that leaves is measured against the ceiling of its own block too, so a ceiling
                        lowered since it was stored still holds.
                    */
                    float neededGain = _ceiling / peak;
                    if (neededGain < _gain)
                    {
                        _gain = neededGain;
                    }
                }
                else if (0 == _holdFrames)
                {
                    _gain += (1f - _gain) * _releaseCoefficient;
                }

                if (0 < _delayFrames)
                {
                    for (int channel = 0; channel < stride; ++channel)
                    {
                        int index = frameStart + channel;
                        float delayed = _delay[slot + channel];
                        _delay[slot + channel] = buffer[index];
                        buffer[index] = delayed * _gain;
                    }

                    ++_delayIndex;
                    if (_delayIndex == _delayFrames)
                    {
                        _delayIndex = 0;
                    }
                }
                else
                {
                    for (int channel = 0; channel < stride; ++channel)
                    {
                        int index = frameStart + channel;
                        buffer[index] *= _gain;
                    }
                }
            }
        }

        public override void Reset()
        {
            _gain = 1f;
            _holdFrames = 0;
            _delayIndex = 0;
            if (_delay != null)
            {
                Array.Clear(_delay, 0, _delay.Length);
            }

            _held = 1f;
            _rampIndex = 0;
            _rampSum = (long)_ramp.Length * RampUnit;
            for (int index = 0, length = _ramp.Length; index < length; ++index)
            {
                _ramp[index] = RampUnit;
            }

            _detector?.Reset();
            _meter?.Reset();
            Interlocked.Exchange(ref _unreadTruePeak, NoUnreadTruePeak);
        }

        /// <summary>Reads the loudest true peak, in dBTP, that left the limiter since the last read, and starts a new interval.</summary>
        /// <remarks>
        /// The audio thread measures each block that leaves a limiter prepared in true-peak mode with the BS.1770 4x
        /// filter and keeps the loudest until a read, so a meter that reads less often than blocks arrive misses no
        /// peak. Safe to call from another thread. Returns false, with <see cref="AudioMath.SilentDecibels"/>, when no
        /// block has left since the last read, prepare or reset; sample-peak mode does not measure it.
        /// </remarks>
        public bool TryReadTruePeak(out float decibels)
        {
            int bits = Interlocked.Exchange(ref _unreadTruePeak, NoUnreadTruePeak);
            if (bits < 0)
            {
                decibels = AudioMath.SilentDecibels;
                return false;
            }

            decibels = AudioMath.LinearToDecibels(BitConverter.Int32BitsToSingle(bits));
            return true;
        }

        protected override void PrepareCore(int sampleRate, int maxBlockSize, int channels)
        {
            _sampleRate = sampleRate;
            _channels = channels;
            _delayFrames = (int)Math.Round(_lookaheadSeconds * sampleRate);
            if (TruePeak)
            {
                _delayFrames = Math.Max(_delayFrames, MinimumTruePeakLatencySamples);
                _detector = new TruePeakFilter(channels);
                _meter = new TruePeakFilter(channels);
                _ramp = new int[_delayFrames - RampLead];
            }
            else
            {
                _detector = null;
                _meter = null;
                _ramp = Array.Empty<int>();
            }

            _delay = 0 < _delayFrames ? new float[_delayFrames * channels] : Array.Empty<float>();
            _releaseCoefficient = AudioMath.OnePoleCoefficient(_releaseSeconds, sampleRate);
            Reset();
        }

        private void ProcessTruePeak(float[] buffer, int offset, int count, int stride)
        {
            float ceiling = _ceiling;
            int span = _ramp.Length;
            float slope = 1f / span;
            double unitAverage = 1.0 / ((double)span * RampUnit);
            int frames = count / stride;
            for (int frame = 0; frame < frames; ++frame)
            {
                int frameStart = offset + (frame * stride);
                float peak = _detector.ObserveFrame(buffer, frameStart, stride, out float spread);

                /*
                    While this frame's peak is held, the ramp averages gains no higher than the one chosen here, so
                    it moves at most needed / span per sample. That can lift the meter's reading by needed * spread /
                    span, so the gain is chosen for the peak plus that lift.
                */
                float lifted = peak + (spread * slope);
                if (ceiling < lifted)
                {
                    float needed = ceiling / lifted;
                    if (needed < _held)
                    {
                        _held = needed;
                    }

                    _holdFrames = _delayFrames + 1;
                }
                else
                {
                    if (0 < _holdFrames)
                    {
                        _holdFrames--;
                    }

                    if (0 == _holdFrames)
                    {
                        _held += (1f - _held) * _releaseCoefficient;
                    }
                }

                // Truncation rounds down, so the ramp never averages above a held gain.
                int units = (int)(_held * RampUnit);
                _rampSum += units - _ramp[_rampIndex];
                _ramp[_rampIndex] = units;
                if (++_rampIndex == span)
                {
                    _rampIndex = 0;
                }

                float gain = (float)(_rampSum * unitAverage);
                int slot = _delayIndex * stride;
                float outgoingPeak = 0f;
                for (int channel = 0; channel < stride; ++channel)
                {
                    outgoingPeak = Math.Max(outgoingPeak, Math.Abs(_delay[slot + channel]));
                }

                // The frame that leaves was measured against the ceiling of its own block, so a lowered ceiling still holds.
                if (ceiling < outgoingPeak && ceiling / outgoingPeak < gain)
                {
                    gain = ceiling / outgoingPeak;
                }

                for (int channel = 0; channel < stride; ++channel)
                {
                    int index = frameStart + channel;
                    float delayed = _delay[slot + channel];
                    _delay[slot + channel] = buffer[index];
                    buffer[index] = delayed * gain;
                }

                if (++_delayIndex == _delayFrames)
                {
                    _delayIndex = 0;
                }

                _gain = gain;
            }

            PublishTruePeak(_meter.Observe(buffer, offset, count, stride));
        }

        private void PublishTruePeak(float peak)
        {
            int bits = BitConverter.SingleToInt32Bits(peak);
            int previous = _unreadTruePeak;
            while (previous < bits)
            {
                int observed = Interlocked.CompareExchange(ref _unreadTruePeak, bits, previous);
                if (observed == previous)
                {
                    return;
                }

                previous = observed;
            }
        }
    }
}
