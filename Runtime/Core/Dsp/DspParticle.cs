namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>Stochastic resonant bandpass texture driven by Poisson impulses and random centre-frequency hops.</summary>
    /// <remarks>
    /// Feeds Poisson impulses at <see cref="DensityHz"/> through a topology-preserving-transform (TPT) two-pole state
    /// variable bandpass filter whose centre frequency hops uniformly within <c>±SpreadSemitones</c> around
    /// <see cref="BaseFrequencyHz"/> at rate <see cref="RandomRateHz"/>. With a <see cref="Scale"/>, it hops only to the
    /// notes of that scale in the same range, each as likely as the others.
    /// </remarks>
    public sealed class DspParticle : DspSource
    {
        public const float MinimumDensityHz = 0f;
        public const float MaximumDensityHz = 500f;
        public const float DefaultDensityHz = 12f;
        public const float MinimumBaseFrequencyHz = 40f;
        public const float MaximumBaseFrequencyHz = 12_000f;
        public const float DefaultBaseFrequencyHz = 1_000f;
        public const float MinimumSpreadSemitones = 0f;
        public const float MaximumSpreadSemitones = 36f;
        public const float DefaultSpreadSemitones = 12f;
        public const float MinimumRandomRateHz = 0.1f;
        public const float MaximumRandomRateHz = 200f;
        public const float DefaultRandomRateHz = 8f;
        public const float MinimumResonance = 1f;
        public const float MaximumResonance = 40f;
        public const float DefaultResonance = 12f;
        public const float MinimumGain = 0f;
        public const float MaximumGain = 2f;
        public const float DefaultGain = 1f;

        private const double MinimumUniform = 1e-12d;
        private const double MinimumFilterHz = 20d;
        private const double MaximumFilterRatio = 0.45d;

        public override string DisplayName => "Particle";

        /// <summary>Mean Poisson impulse rate in events per second.</summary>
        public float DensityHz
        {
            get => _densityHz;
            set
            {
                float clamped = AudioMath.ClampFinite(value, MinimumDensityHz, MaximumDensityHz, DefaultDensityHz);
                if (clamped != _densityHz)
                {
                    _densityHz = clamped;
                    _impulseScheduleDirty = true;
                }
            }
        }

        /// <summary>Centre frequency around which the bandpass filter hops, in hertz.</summary>
        public float BaseFrequencyHz
        {
            get => _baseFrequencyHz;
            set
            {
                float clamped = AudioMath.ClampFinite(value, MinimumBaseFrequencyHz, MaximumBaseFrequencyHz, DefaultBaseFrequencyHz);
                if (clamped != _baseFrequencyHz)
                {
                    _baseFrequencyHz = clamped;
                    ApplyCurrentFrequency();
                }
            }
        }

        /// <summary>Maximum pitch hop distance on either side of <see cref="BaseFrequencyHz"/>, in semitones. A hop goes further only when the <see cref="Scale"/> has no note there.</summary>
        public float SpreadSemitones
        {
            get => _spreadSemitones;
            set => _spreadSemitones = AudioMath.ClampFinite(value, MinimumSpreadSemitones, MaximumSpreadSemitones, DefaultSpreadSemitones);
        }

        /// <summary>Rate at which the bandpass centre frequency hops to a new random pitch, in hertz.</summary>
        public float RandomRateHz
        {
            get => _randomRateHz;
            set
            {
                float clamped = AudioMath.ClampFinite(value, MinimumRandomRateHz, MaximumRandomRateHz, DefaultRandomRateHz);
                if (clamped != _randomRateHz)
                {
                    _randomRateHz = clamped;
                    if (0 < _sampleRate)
                    {
                        _hopIntervalSamples = _sampleRate / (double)_randomRateHz;
                        if (_hopIntervalSamples < _samplesUntilNextHop)
                        {
                            _samplesUntilNextHop = _hopIntervalSamples;
                        }
                    }
                }
            }
        }

        /// <summary>Bandpass resonance Q factor in [1, 40].</summary>
        public float Resonance
        {
            get => _resonance;
            set
            {
                float clamped = AudioMath.ClampFinite(value, MinimumResonance, MaximumResonance, DefaultResonance);
                if (clamped != _resonance)
                {
                    _resonance = clamped;
                    UpdateFilterCoefficients(_currentFrequencyHz);
                }
            }
        }

        /// <summary>Output gain scale in [0, 2].</summary>
        public float Gain
        {
            get => _gain;
            set => _gain = AudioMath.ClampFinite(value, MinimumGain, MaximumGain, DefaultGain);
        }

        /// <summary>The notes that the centre frequency hops to, in semitones above <see cref="BaseFrequencyHz"/>. With no notes, the default, it hops to any pitch.</summary>
        public DspScale Scale => _scale;

        /// <summary>Most recently chosen bandpass centre frequency in hertz.</summary>
        public float CurrentFrequencyHz => _currentFrequencyHz;

        private float _densityHz = DefaultDensityHz;
        private float _baseFrequencyHz = DefaultBaseFrequencyHz;
        private float _spreadSemitones = DefaultSpreadSemitones;
        private float _randomRateHz = DefaultRandomRateHz;
        private float _resonance = DefaultResonance;
        private float _gain = DefaultGain;
        private float _currentFrequencyHz = DefaultBaseFrequencyHz;
        private double _currentOffsetSemitones;
        private DspScale _scale;

        private SfxXoshiro256StarStar _rng;
        private int _sampleRate;
        private int _channels;
        private double _samplesUntilNextImpulse;
        private double _samplesUntilNextHop;
        private double _hopIntervalSamples;
        private bool _impulseScheduleDirty = true;
        private double _svfA1;
        private double _svfA2;
        private double _svfA3;
        private double _svfIc1Eq;
        private double _svfIc2Eq;

        public DspParticle()
        {
            _rng = new SfxXoshiro256StarStar(Seed);
            RegisterParameter(
                new DspParameterDescriptor("densityHz", "Density", MinimumDensityHz, MaximumDensityHz, DefaultDensityHz, DspParameterUnit.Hertz, DspPortKind.Control),
                () => _densityHz,
                value => DensityHz = value
            );
            RegisterParameter(
                new DspParameterDescriptor(
                    "baseFrequencyHz",
                    "Base Frequency",
                    MinimumBaseFrequencyHz,
                    MaximumBaseFrequencyHz,
                    DefaultBaseFrequencyHz,
                    DspParameterUnit.Hertz,
                    DspPortKind.Control
                ),
                () => _baseFrequencyHz,
                value => BaseFrequencyHz = value
            );
            RegisterParameter(
                new DspParameterDescriptor(
                    "spreadSemitones",
                    "Spread",
                    MinimumSpreadSemitones,
                    MaximumSpreadSemitones,
                    DefaultSpreadSemitones,
                    DspParameterUnit.Semitones,
                    DspPortKind.Control
                ),
                () => _spreadSemitones,
                value => SpreadSemitones = value
            );
            RegisterParameter(
                new DspParameterDescriptor(
                    "randomRateHz",
                    "Random Rate",
                    MinimumRandomRateHz,
                    MaximumRandomRateHz,
                    DefaultRandomRateHz,
                    DspParameterUnit.Hertz,
                    DspPortKind.Control
                ),
                () => _randomRateHz,
                value => RandomRateHz = value
            );
            RegisterParameter(
                new DspParameterDescriptor("resonance", "Resonance", MinimumResonance, MaximumResonance, DefaultResonance, DspParameterUnit.None, DspPortKind.Control),
                () => _resonance,
                value => Resonance = value
            );
            RegisterParameter(
                new DspParameterDescriptor("gain", "Gain", MinimumGain, MaximumGain, DefaultGain, DspParameterUnit.None, DspPortKind.Control),
                () => _gain,
                value => Gain = value
            );
        }

        /// <summary>Sets the <see cref="Scale"/> from the next hop on, without allocating. A scale that is not valid changes nothing.</summary>
        /// <remarks>
        /// A hop leaves out a note that the filter cannot play at the sample rate. When no other note is within <see cref="SpreadSemitones"/>,
        /// it takes the one nearest to <see cref="BaseFrequencyHz"/>.
        /// </remarks>
        public bool TrySetScale(DspScale scale)
        {
            if (!scale.IsValid)
            {
                return false;
            }

            _scale = scale;
            return true;
        }

        public override void Reset()
        {
            _rng.Reset(Seed);
            _svfIc1Eq = 0d;
            _svfIc2Eq = 0d;
            _samplesUntilNextImpulse = 0d;
            _impulseScheduleDirty = true;
            _currentOffsetSemitones = 0d;
            _currentFrequencyHz = _baseFrequencyHz;
            if (0 < _sampleRate)
            {
                _hopIntervalSamples = _sampleRate / (double)_randomRateHz;
                _samplesUntilNextHop = 0d;
                ApplyCurrentFrequency();
            }
        }

        public override void Process(float[] buffer, int offset, int count, int channels)
        {
            if (buffer == null || count <= 0 || channels <= 0 || channels != _channels || _sampleRate <= 0)
            {
                return;
            }

            int bufferLength = buffer.Length;
            if (offset < 0 || bufferLength < offset || bufferLength - offset < count || count % channels != 0)
            {
                return;
            }

            if (_impulseScheduleDirty && 0f < _densityHz)
            {
                _samplesUntilNextImpulse = DrawImpulseIntervalSamples();
                _impulseScheduleDirty = false;
            }

            int frames = count / channels;
            for (int frame = 0; frame < frames; ++frame)
            {
                _samplesUntilNextHop -= 1d;
                if (_samplesUntilNextHop <= 0d)
                {
                    HopFrequency();
                    _samplesUntilNextHop += _hopIntervalSamples;
                    if (_samplesUntilNextHop <= 0d)
                    {
                        _samplesUntilNextHop = _hopIntervalSamples;
                    }
                }

                double impulse = 0d;
                if (0f < _densityHz)
                {
                    _samplesUntilNextImpulse -= 1d;
                    while (_samplesUntilNextImpulse <= 0d)
                    {
                        double sign = 0.5d <= _rng.NextDouble() ? 1d : -1d;
                        impulse += sign;
                        _samplesUntilNextImpulse += DrawImpulseIntervalSamples();
                    }
                }

                // TPT SVF bandpass (Cytomic form): unconditionally stable across instantaneous cutoff jumps.
                double v3 = impulse - _svfIc2Eq;
                double v1 = (_svfA1 * _svfIc1Eq) + (_svfA2 * v3);
                double v2 = _svfIc2Eq + (_svfA2 * _svfIc1Eq) + (_svfA3 * v3);
                _svfIc1Eq = (2d * v1) - _svfIc1Eq;
                _svfIc2Eq = (2d * v2) - _svfIc2Eq;

                float output = (float)(v1 * _gain);
                int frameOffset = offset + (frame * channels);
                for (int channel = 0; channel < channels; ++channel)
                {
                    buffer[frameOffset + channel] = output;
                }
            }
        }

        protected override void PrepareCore(int sampleRate, int maxBlockSize, int channels)
        {
            _sampleRate = sampleRate;
            _channels = channels;
            Reset();
        }

        protected override void OnSeedChanged(ulong seed)
        {
            _rng.Reset(seed);
            _impulseScheduleDirty = true;
            _samplesUntilNextHop = 0d;
        }

        private double DrawImpulseIntervalSamples()
        {
            double u = 1d - _rng.NextDouble();
            if (u < MinimumUniform)
            {
                u = MinimumUniform;
            }

            return (-Math.Log(u) / _densityHz) * _sampleRate;
        }

        private void HopFrequency()
        {
            double draw = _rng.NextDouble();

            // Read once, because TrySetScale can run on another thread.
            DspScale scale = _scale;
            if (scale.NoteCount == 0)
            {
                _currentOffsetSemitones = ((draw * 2d) - 1d) * _spreadSemitones;
            }
            else
            {
                // A note that the filter cannot play would move to its limit, off the scale.
                double lowest = SemitonesAboveBase(MinimumFilterHz);
                double highest = SemitonesAboveBase(_sampleRate * MaximumFilterRatio);
                _currentOffsetSemitones = scale.Pick(lowest, highest, _spreadSemitones, draw);
            }

            ApplyCurrentFrequency();
        }

        private double SemitonesAboveBase(double frequencyHz)
        {
            return 12d * Math.Log(frequencyHz / _baseFrequencyHz, 2d);
        }

        private void ApplyCurrentFrequency()
        {
            double candidate = _baseFrequencyHz * Math.Pow(2d, _currentOffsetSemitones / 12d);
            double nyquistCap = 0 < _sampleRate ? _sampleRate * MaximumFilterRatio : MaximumBaseFrequencyHz;
            if (candidate < MinimumFilterHz)
            {
                candidate = MinimumFilterHz;
            }
            else if (nyquistCap < candidate)
            {
                candidate = nyquistCap;
            }

            _currentFrequencyHz = (float)candidate;
            UpdateFilterCoefficients(candidate);
        }

        private void UpdateFilterCoefficients(double frequencyHz)
        {
            if (_sampleRate <= 0)
            {
                return;
            }

            double nyquistCap = _sampleRate * MaximumFilterRatio;
            double clamped = frequencyHz < MinimumFilterHz ? MinimumFilterHz : (nyquistCap < frequencyHz ? nyquistCap : frequencyHz);
            double g = Math.Tan((Math.PI * clamped) / _sampleRate);
            double k = 1d / _resonance;
            _svfA1 = 1d / (1d + (g * (g + k)));
            _svfA2 = g * _svfA1;
            _svfA3 = g * _svfA2;
        }
    }
}
