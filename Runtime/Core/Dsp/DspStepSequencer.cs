namespace WallstopStudios.DxAudio
{
    using System;
    using System.Globalization;
    using System.Text;

    /// <summary>
    /// Control-rate step sequencer holding up to 16 normalized step values (0..1), scaled to
    /// [<see cref="MinimumValue"/>, <see cref="MaximumValue"/>], advancing on rising trigger edges with a reset input.
    /// </summary>
    public sealed class DspStepSequencer : DspSource
    {
        public const int MaximumSteps = 16;
        public const float MinimumValueBound = -10_000f;
        public const float MaximumValueBound = 10_000f;
        public const int DefaultGatePulseFrames = 1;
        public const int MaximumGatePulseFrames = 48_000;

        internal const string DefaultPattern = "1 0 0 0";
        internal const float DefaultMaximumValue = 1f;
        internal const DspStepSequencerOutputMode DefaultOutputMode = DspStepSequencerOutputMode.Gate;

        public override string DisplayName => "Step Sequencer";

        public override DspPortKind OutputKind => DspPortKind.Control;

        /// <summary>Number of active steps in [1, <see cref="MaximumSteps"/>].</summary>
        public int StepCount => _stepCount;

        /// <summary>Zero-based index of the current step, or -1 before the first trigger.</summary>
        public int CurrentStep => _currentStep;

        /// <summary>Scaled value of the current step.</summary>
        public float CurrentValue => _currentValue;

        /// <summary>Whether the current step's gate pulse is active.</summary>
        public bool CurrentGate => 0 < _gateRemainingFrames;

        /// <summary>Lower bound corresponding to step value 0.</summary>
        public float MinimumValue
        {
            get => _minimumValue;
            set => _minimumValue = AudioMath.ClampFinite(value, MinimumValueBound, MaximumValueBound, 0f);
        }

        /// <summary>Upper bound corresponding to step value 1.</summary>
        public float MaximumValue
        {
            get => _maximumValue;
            set => _maximumValue = AudioMath.ClampFinite(value, MinimumValueBound, MaximumValueBound, DefaultMaximumValue);
        }

        /// <summary>Which signal <see cref="Process"/> writes to the control stream.</summary>
        public DspStepSequencerOutputMode OutputMode
        {
            get => _outputMode;
            set
            {
                if (value == DspStepSequencerOutputMode.Value || value == DspStepSequencerOutputMode.Gate || value == DspStepSequencerOutputMode.StepIndex)
                {
                    _outputMode = value;
                }
            }
        }

        /// <summary>Length in frames of each emitted gate pulse in <see cref="DspStepSequencerOutputMode.Gate"/> mode.</summary>
        public int GatePulseFrames
        {
            get => _gatePulseFrames;
            set => _gatePulseFrames = value < 1 ? 1 : (MaximumGatePulseFrames < value ? MaximumGatePulseFrames : value);
        }

        private readonly float[] _steps = new float[MaximumSteps];
        private int _stepCount;
        private float _minimumValue;
        private float _maximumValue = DefaultMaximumValue;
        private DspStepSequencerOutputMode _outputMode = DefaultOutputMode;
        private int _gatePulseFrames = DefaultGatePulseFrames;
        private int _channels;
        private int _currentStep = -1;
        private float _currentValue;
        private int _gateRemainingFrames;
        private int _pendingTriggerFrames = -1;
        private int _pendingResetFrames = -1;

        public DspStepSequencer()
        {
            TrySetPattern(DefaultPattern);
            RegisterParameter(
                new DspParameterDescriptor("minimumValue", "Minimum", MinimumValueBound, MaximumValueBound, 0f, DspParameterUnit.None, DspPortKind.Control),
                () => _minimumValue,
                value => MinimumValue = value
            );
            RegisterParameter(
                new DspParameterDescriptor("maximumValue", "Maximum", MinimumValueBound, MaximumValueBound, DefaultMaximumValue, DspParameterUnit.None, DspPortKind.Control),
                () => _maximumValue,
                value => MaximumValue = value
            );
            RegisterParameter(
                new DspParameterDescriptor("outputMode", "Output Mode", 1f, 3f, (float)DefaultOutputMode, DspParameterUnit.None, DspPortKind.Control),
                () => (float)_outputMode,
                HandleOutputModeParameter
            );
            RegisterParameter(
                new DspParameterDescriptor("gatePulseFrames", "Gate Pulse Frames", 1f, MaximumGatePulseFrames, DefaultGatePulseFrames, DspParameterUnit.None, DspPortKind.Control),
                () => _gatePulseFrames,
                value => GatePulseFrames = (int)Math.Round(AudioMath.ClampFinite(value, 1f, MaximumGatePulseFrames, DefaultGatePulseFrames))
            );
            RegisterWriteOnlyParameter(new DspParameterDescriptor("reset", "Reset", 0f, 1f, 0f, DspParameterUnit.None, DspPortKind.Control, true), HandleResetParameter);
        }

        /// <summary>Validates a space-separated pattern of up to 16 finite step values and reports its step count.</summary>
        public static bool TryValidatePattern(string pattern, out int stepCount)
        {
            if (string.IsNullOrWhiteSpace(pattern))
            {
                stepCount = 0;
                return false;
            }

            int parsedCount = 0;
            int length = pattern.Length;
            int index = 0;

            while (index < length)
            {
                while (index < length && char.IsWhiteSpace(pattern[index]))
                {
                    ++index;
                }

                if (length <= index)
                {
                    break;
                }

                int tokenStart = index;
                while (index < length && !char.IsWhiteSpace(pattern[index]))
                {
                    ++index;
                }

                if (MaximumSteps <= parsedCount)
                {
                    stepCount = 0;
                    return false;
                }

                string token = pattern.Substring(tokenStart, index - tokenStart);
                if (!float.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out float raw) || !AudioMath.IsFinite(raw))
                {
                    stepCount = 0;
                    return false;
                }

                ++parsedCount;
            }

            if (parsedCount <= 0)
            {
                stepCount = 0;
                return false;
            }

            stepCount = parsedCount;
            return true;
        }

        /// <summary>Parses a space-separated string of up to 16 normalized step values in [0, 1].</summary>
        public bool TrySetPattern(string pattern)
        {
            if (string.IsNullOrWhiteSpace(pattern))
            {
                return false;
            }

            float[] parsed = new float[MaximumSteps];
            int parsedCount = 0;
            int length = pattern.Length;
            int index = 0;

            while (index < length)
            {
                while (index < length && char.IsWhiteSpace(pattern[index]))
                {
                    ++index;
                }

                if (length <= index)
                {
                    break;
                }

                int tokenStart = index;
                while (index < length && !char.IsWhiteSpace(pattern[index]))
                {
                    ++index;
                }

                if (MaximumSteps <= parsedCount)
                {
                    return false;
                }

                string token = pattern.Substring(tokenStart, index - tokenStart);
                if (!float.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out float raw) || !AudioMath.IsFinite(raw))
                {
                    return false;
                }

                parsed[parsedCount] = AudioMath.Clamp01(raw);
                ++parsedCount;
            }

            if (parsedCount <= 0)
            {
                return false;
            }

            for (int i = 0; i < parsedCount; ++i)
            {
                _steps[i] = parsed[i];
            }

            for (int i = parsedCount; i < MaximumSteps; ++i)
            {
                _steps[i] = 0f;
            }

            _stepCount = parsedCount;
            if (_stepCount <= _currentStep)
            {
                _currentStep = -1;
            }

            return true;
        }

        /// <summary>Copies <paramref name="count"/> normalized step values from <paramref name="values"/> without allocating.</summary>
        public bool TrySetSteps(float[] values, int count)
        {
            if (values == null || count <= 0 || MaximumSteps < count || values.Length < count)
            {
                return false;
            }

            for (int i = 0; i < count; ++i)
            {
                _steps[i] = AudioMath.ClampFinite(values[i], 0f, 1f, 0f);
            }

            for (int i = count; i < MaximumSteps; ++i)
            {
                _steps[i] = 0f;
            }

            _stepCount = count;
            if (_stepCount <= _currentStep)
            {
                _currentStep = -1;
            }

            return true;
        }

        /// <summary>Returns the raw normalized value in [0, 1] for <paramref name="index"/>, or 0 if out of range.</summary>
        public float GetStep(int index)
        {
            if (index < 0 || _stepCount <= index)
            {
                return 0f;
            }

            return _steps[index];
        }

        /// <summary>Schedules a sequence reset to before step 0 at <paramref name="sampleOffset"/>.</summary>
        public void TriggerReset(int sampleOffset = 0)
        {
            _pendingResetFrames = sampleOffset < 0 ? 0 : sampleOffset;
        }

        public override void Trigger(int sampleOffset)
        {
            _pendingTriggerFrames = sampleOffset < 0 ? 0 : sampleOffset;
        }

        public override void Reset()
        {
            _currentStep = -1;
            _currentValue = _minimumValue;
            _gateRemainingFrames = 0;
            _pendingTriggerFrames = -1;
            _pendingResetFrames = -1;
        }

        public override void Process(float[] buffer, int offset, int count, int channels)
        {
            if (buffer == null || channels <= 0 || channels != _channels || offset < 0 || count <= 0 || count % channels != 0 || buffer.Length - count < offset)
            {
                return;
            }

            int frames = count / channels;
            DspStepSequencerOutputMode mode = _outputMode;

            for (int frame = 0; frame < frames; ++frame)
            {
                if (_pendingResetFrames == 0)
                {
                    _currentStep = -1;
                    _currentValue = _minimumValue;
                    _gateRemainingFrames = 0;
                    _pendingResetFrames = -1;
                }
                else if (0 < _pendingResetFrames)
                {
                    --_pendingResetFrames;
                }

                if (_pendingTriggerFrames == 0)
                {
                    AdvanceStep();
                    _pendingTriggerFrames = -1;
                }
                else if (0 < _pendingTriggerFrames)
                {
                    --_pendingTriggerFrames;
                }

                float sample;
                if (mode == DspStepSequencerOutputMode.Gate)
                {
                    sample = 0 < _gateRemainingFrames ? 1f : 0f;
                }
                else if (mode == DspStepSequencerOutputMode.StepIndex)
                {
                    sample = 0 <= _currentStep ? _currentStep : 0f;
                }
                else
                {
                    sample = _currentValue;
                }

                if (0 < _gateRemainingFrames)
                {
                    --_gateRemainingFrames;
                }

                int frameStart = offset + (frame * channels);
                for (int ch = 0; ch < channels; ++ch)
                {
                    buffer[frameStart + ch] = sample;
                }
            }
        }

        protected override void PrepareCore(int sampleRate, int maxBlockSize, int channels)
        {
            _channels = channels;
            Reset();
        }

        /// <summary>Writes the steps as text that <see cref="TrySetPattern"/> reads back to the same values.</summary>
        internal string FormatPattern()
        {
            StringBuilder pattern = new();
            for (int i = 0; i < _stepCount; ++i)
            {
                if (0 < i)
                {
                    pattern.Append(' ');
                }

                pattern.Append(_steps[i].ToString("G9", CultureInfo.InvariantCulture));
            }

            return pattern.ToString();
        }

        private void AdvanceStep()
        {
            if (_stepCount <= 0)
            {
                _currentStep = -1;
                _currentValue = _minimumValue;
                _gateRemainingFrames = 0;
                return;
            }

            _currentStep = (_currentStep + 1) % _stepCount;
            float raw = _steps[_currentStep];
            _currentValue = _minimumValue + (raw * (_maximumValue - _minimumValue));
            _gateRemainingFrames = 0f < raw ? _gatePulseFrames : 0;
        }

        private void HandleResetParameter(float value)
        {
            if (0.5f <= value)
            {
                TriggerReset(0);
            }
        }

        private void HandleOutputModeParameter(float value)
        {
            int rounded = (int)Math.Round(AudioMath.ClampFinite(value, 1f, 3f, (float)DefaultOutputMode));
            if (rounded == 1)
            {
                _outputMode = DspStepSequencerOutputMode.Value;
            }
            else if (rounded == 2)
            {
                _outputMode = DspStepSequencerOutputMode.Gate;
            }
            else if (rounded == 3)
            {
                _outputMode = DspStepSequencerOutputMode.StepIndex;
            }
        }
    }
}
