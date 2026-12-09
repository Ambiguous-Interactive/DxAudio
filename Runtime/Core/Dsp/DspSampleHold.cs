namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>
    /// Sample-and-hold control generator that latches either <see cref="InputValue"/> or a deterministic uniform draw
    /// on <see cref="Trigger(int)"/> or an optional internal clock, with optional one-pole slew smoothing.
    /// </summary>
    public sealed class DspSampleHold : DspSource
    {
        public const float MinimumValueBound = -1_000f;
        public const float MaximumValueBound = 1_000f;
        public const float MinimumRateHz = 0f;
        public const float MaximumRateHz = 100f;
        public const float MinimumSlewSeconds = 0f;
        public const float MaximumSlewSeconds = 10f;

        public override string DisplayName => "Sample & Hold";

        public override DspPortKind OutputKind => DspPortKind.Control;

        /// <summary>Most recently latched target value.</summary>
        public float HeldValue => _heldValue;

        /// <summary>External scalar input latched when <see cref="UseRandomInput"/> is <see langword="false"/>.</summary>
        public float InputValue
        {
            get => _inputValue;
            set => _inputValue = AudioMath.ClampFinite(value, MinimumValueBound, MaximumValueBound, 0f);
        }

        /// <summary>Optional internal trigger rate in hertz; zero disables internal clocking.</summary>
        public float RateHz
        {
            get => _rateHz;
            set => _rateHz = AudioMath.ClampFinite(value, MinimumRateHz, MaximumRateHz, 0f);
        }

        /// <summary>Lower bound for uniform random samples when <see cref="UseRandomInput"/> is <see langword="true"/>.</summary>
        public float MinimumValue
        {
            get => _minimumValue;
            set => _minimumValue = AudioMath.ClampFinite(value, MinimumValueBound, MaximumValueBound, -1f);
        }

        /// <summary>Upper bound for uniform random samples when <see cref="UseRandomInput"/> is <see langword="true"/>.</summary>
        public float MaximumValue
        {
            get => _maximumValue;
            set => _maximumValue = AudioMath.ClampFinite(value, MinimumValueBound, MaximumValueBound, 1f);
        }

        /// <summary>When <see langword="true"/>, each trigger draws uniformly from [<see cref="MinimumValue"/>, <see cref="MaximumValue"/>].</summary>
        public bool UseRandomInput
        {
            get => _useRandomInput;
            set => _useRandomInput = value;
        }

        /// <summary>Optional one-pole slew time constant in seconds; zero holds crisp steps.</summary>
        public float SlewSeconds
        {
            get => _slewSeconds;
            set => _slewSeconds = AudioMath.ClampFinite(value, MinimumSlewSeconds, MaximumSlewSeconds, 0f);
        }

        private float _inputValue;
        private float _rateHz;
        private float _minimumValue = -1f;
        private float _maximumValue = 1f;
        private bool _useRandomInput = true;
        private float _slewSeconds;
        private float _appliedSlewSeconds = float.NaN;
        private float _heldValue;
        private double _outputValue;
        private double _slewCoefficient = 1d;
        private SfxXoshiro256StarStar _rng;
        private int _sampleRate;
        private int _channels;
        private int _pendingTriggerFrames = -1;
        private double _clockPhase;

        public DspSampleHold()
        {
            _rng = new SfxXoshiro256StarStar(Seed);
            RegisterParameter(
                new DspParameterDescriptor("input", "Input", MinimumValueBound, MaximumValueBound, 0f, DspParameterUnit.None, DspPortKind.Control),
                () => _inputValue,
                value => InputValue = value
            );
            RegisterParameter(
                new DspParameterDescriptor("rateHz", "Rate", MinimumRateHz, MaximumRateHz, 0f, DspParameterUnit.Hertz, DspPortKind.Control),
                () => _rateHz,
                value => RateHz = value
            );
            RegisterParameter(
                new DspParameterDescriptor("minimumValue", "Minimum", MinimumValueBound, MaximumValueBound, -1f, DspParameterUnit.None, DspPortKind.Control),
                () => _minimumValue,
                value => MinimumValue = value
            );
            RegisterParameter(
                new DspParameterDescriptor("maximumValue", "Maximum", MinimumValueBound, MaximumValueBound, 1f, DspParameterUnit.None, DspPortKind.Control),
                () => _maximumValue,
                value => MaximumValue = value
            );
            RegisterParameter(
                new DspParameterDescriptor("useRandomInput", "Random Input", 0f, 1f, 1f, DspParameterUnit.None, DspPortKind.Control),
                () => _useRandomInput ? 1f : 0f,
                value => UseRandomInput = 0.5f <= value
            );
            RegisterParameter(
                new DspParameterDescriptor("slewSeconds", "Slew", MinimumSlewSeconds, MaximumSlewSeconds, 0f, DspParameterUnit.Seconds, DspPortKind.Control),
                () => _slewSeconds,
                value => SlewSeconds = value
            );
        }

        public override void Trigger(int sampleOffset)
        {
            _pendingTriggerFrames = sampleOffset < 0 ? 0 : sampleOffset;
        }

        public override void Reset()
        {
            _rng.Reset(Seed);
            _heldValue = 0f;
            _outputValue = 0d;
            _pendingTriggerFrames = -1;
            _clockPhase = 0d;
            _appliedSlewSeconds = float.NaN;
            SyncSlewCoefficient();
        }

        public override void Process(float[] buffer, int offset, int count, int channels)
        {
            if (buffer == null || _sampleRate <= 0 || channels <= 0 || channels != _channels || offset < 0 || count <= 0 || count % channels != 0 || buffer.Length - count < offset)
            {
                return;
            }

            SyncSlewCoefficient();

            int frames = count / channels;
            double clockStep = 0f < _rateHz ? _rateHz / (double)_sampleRate : 0d;
            double slew = _slewCoefficient;
            double outputValue = _outputValue;
            double heldValue = _heldValue;
            double clockPhase = _clockPhase;
            int pendingTriggerFrames = _pendingTriggerFrames;

            for (int frame = 0; frame < frames; ++frame)
            {
                bool shouldLatch = false;
                if (pendingTriggerFrames == 0)
                {
                    shouldLatch = true;
                    pendingTriggerFrames = -1;
                }
                else if (0 < pendingTriggerFrames)
                {
                    --pendingTriggerFrames;
                }

                if (0d < clockStep)
                {
                    clockPhase += clockStep;
                    if (1d <= clockPhase)
                    {
                        clockPhase -= Math.Floor(clockPhase);
                        shouldLatch = true;
                    }
                }

                if (shouldLatch)
                {
                    LatchNow();
                    heldValue = _heldValue;
                }

                if (1d <= slew)
                {
                    outputValue = heldValue;
                }
                else
                {
                    outputValue += (heldValue - outputValue) * slew;
                }

                float sample = (float)outputValue;
                int frameStart = offset + (frame * channels);
                for (int ch = 0; ch < channels; ++ch)
                {
                    buffer[frameStart + ch] = sample;
                }
            }

            _outputValue = outputValue;
            _clockPhase = clockPhase;
            _pendingTriggerFrames = pendingTriggerFrames;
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
        }

        private void LatchNow()
        {
            if (!_useRandomInput)
            {
                _heldValue = _inputValue;
                return;
            }

            float low = _minimumValue <= _maximumValue ? _minimumValue : _maximumValue;
            float high = _minimumValue <= _maximumValue ? _maximumValue : _minimumValue;
            if (low == high)
            {
                _heldValue = low;
                return;
            }

            double u = _rng.NextDouble();
            _heldValue = (float)(low + ((high - low) * u));
        }

        private void SyncSlewCoefficient()
        {
            float slewSeconds = _slewSeconds;
            if (slewSeconds == _appliedSlewSeconds)
            {
                return;
            }

            _slewCoefficient = _sampleRate <= 0 || slewSeconds <= 0f ? 1d : AudioMath.OnePoleCoefficientDouble(slewSeconds, _sampleRate);
            _appliedSlewSeconds = slewSeconds;
        }
    }
}
