namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>Attack-decay envelope generator with linear or exponential curves and sample-accurate triggering.</summary>
    /// <remarks>
    /// <see cref="AttackSeconds"/> is the time from trigger until the envelope reaches 90% of peak, matching acoustic
    /// attack measurements. <see cref="DecaySeconds"/> is the linear fall time or exponential T60 (-60 dB) time.
    /// Completing decay sets <see cref="IsActive"/> to <see langword="false"/> and records the completion frame in
    /// <see cref="CompletedThisBlock"/> and <see cref="CompletionSampleOffset"/>.
    /// </remarks>
    public sealed class DspAdEnvelope : DspSource
    {
        public const float MinimumAttackSeconds = 0f;
        public const float MaximumAttackSeconds = 10f;
        public const float DefaultAttackSeconds = 0.005f;
        public const float MinimumDecaySeconds = 0f;
        public const float MaximumDecaySeconds = 30f;
        public const float DefaultDecaySeconds = 0.25f;

        private const int StageIdle = 0;
        private const int StageAttack = 1;
        private const int StageDecay = 2;

        // Analog RC overshoot target so an exponential attack crosses 0.9 at AttackSeconds and reaches 1.0 cleanly.
        private const double ExponentialAttackTarget = 1.1d;
        private const double AttackThreshold = 0.9d;
        private const double CompletionFloor = 1e-4d;
        private const double GateHighThreshold = 0.5d;
        private static readonly double LogExponentialAttackTargetRatio = Math.Log(1d - (AttackThreshold / ExponentialAttackTarget));
        private static readonly double LogThousandth = Math.Log(0.001d);

        public override string DisplayName => "AD Envelope";

        public override bool IsActive => _stage != StageIdle || 0 <= _pendingTriggerFrames;

        /// <summary>Whether the envelope finished its decay stage during the most recent <see cref="Process"/> call.</summary>
        public bool CompletedThisBlock => _completedThisBlock;

        /// <summary>The frame offset within the last processed block where decay completed, or -1 if it did not finish.</summary>
        public int CompletionSampleOffset => _completionSampleOffset;

        /// <summary>Time in seconds from trigger until the envelope crosses 90% of peak.</summary>
        public float AttackSeconds
        {
            get => _attackSeconds;
            set => _attackSeconds = AudioMath.ClampFinite(value, MinimumAttackSeconds, MaximumAttackSeconds, DefaultAttackSeconds);
        }

        /// <summary>Linear decay duration or exponential T60 decay time, in seconds.</summary>
        public float DecaySeconds
        {
            get => _decaySeconds;
            set => _decaySeconds = AudioMath.ClampFinite(value, MinimumDecaySeconds, MaximumDecaySeconds, DefaultDecaySeconds);
        }

        /// <summary>The curve used for attack and decay stages.</summary>
        public DspEnvelopeCurve Curve
        {
            get => _curve;
            set
            {
                if (value == DspEnvelopeCurve.Linear || value == DspEnvelopeCurve.Exponential)
                {
                    _curve = value;
                }
            }
        }

        private float _attackSeconds = DefaultAttackSeconds;
        private float _decaySeconds = DefaultDecaySeconds;
        private DspEnvelopeCurve _curve = DspEnvelopeCurve.Exponential;
        private int _sampleRate;
        private int _channels;
        private int _stage = StageIdle;
        private int _pendingTriggerFrames = -1;
        private double _value;
        private bool _gateHigh;
        private bool _completedThisBlock;
        private int _completionSampleOffset = -1;

        /// <summary>Updates the block-level gate state, triggering on a rising edge.</summary>
        public void SetGate(bool isHigh)
        {
            if (isHigh && !_gateHigh)
            {
                Trigger(0);
            }

            _gateHigh = isHigh;
        }

        public override void Trigger(int sampleOffset)
        {
            _pendingTriggerFrames = sampleOffset < 0 ? 0 : sampleOffset;
        }

        public override void Process(float[] buffer, int offset, int count, int channels)
        {
            ProcessInternal(buffer, offset, count, channels, null, 0);
        }

        /// <summary>
        /// Renders the envelope while watching a mono gate buffer (one sample per frame). A rising edge above 0.5
        /// triggers the envelope at that exact frame.
        /// </summary>
        public void ProcessWithGate(float[] buffer, int offset, int count, int channels, float[] gate, int gateOffset)
        {
            if (gate != null)
            {
                int frames = 0 < channels ? count / channels : 0;
                if (gateOffset < 0 || gate.Length - frames < gateOffset)
                {
                    return;
                }
            }

            ProcessInternal(buffer, offset, count, channels, gate, gateOffset);
        }

        public override void Reset()
        {
            _stage = StageIdle;
            _pendingTriggerFrames = -1;
            _value = 0d;
            _gateHigh = false;
            _completedThisBlock = false;
            _completionSampleOffset = -1;
        }

        public override bool TrySetParameter(string parameterKey, float value)
        {
            if (string.IsNullOrEmpty(parameterKey) || !AudioMath.IsFinite(value))
            {
                return false;
            }

            if (string.Equals(parameterKey, "attackSeconds", StringComparison.Ordinal))
            {
                AttackSeconds = value;
                return true;
            }

            if (string.Equals(parameterKey, "decaySeconds", StringComparison.Ordinal))
            {
                DecaySeconds = value;
                return true;
            }

            return base.TrySetParameter(parameterKey, value);
        }

        public override bool TryGetParameter(string parameterKey, out float value)
        {
            if (string.Equals(parameterKey, "attackSeconds", StringComparison.Ordinal))
            {
                value = _attackSeconds;
                return true;
            }

            if (string.Equals(parameterKey, "decaySeconds", StringComparison.Ordinal))
            {
                value = _decaySeconds;
                return true;
            }

            value = 0f;
            return false;
        }

        protected override void PrepareCore(int sampleRate, int maxBlockSize, int channels)
        {
            _sampleRate = sampleRate;
            _channels = channels;
            Reset();
        }

        private void ProcessInternal(float[] buffer, int offset, int count, int channels, float[] gate, int gateOffset)
        {
            if (buffer == null || _sampleRate <= 0 || channels <= 0 || channels != _channels || offset < 0 || count <= 0 || count % channels != 0 || buffer.Length - count < offset)
            {
                return;
            }

            int frames = count / channels;
            _completedThisBlock = false;
            _completionSampleOffset = -1;

            double attackSeconds = _attackSeconds;
            double decaySeconds = _decaySeconds;
            bool isLinear = _curve == DspEnvelopeCurve.Linear;
            double sampleRate = _sampleRate;

            double attackLinearStep = 0d < attackSeconds ? AttackThreshold / (attackSeconds * sampleRate) : 1d;
            double attackExpCoeff = 0d < attackSeconds ? Math.Exp(LogExponentialAttackTargetRatio / (attackSeconds * sampleRate)) : 0d;
            double decayLinearStep = 0d < decaySeconds ? 1d / (decaySeconds * sampleRate) : 1d;
            double decayExpCoeff = 0d < decaySeconds ? Math.Exp(LogThousandth / (decaySeconds * sampleRate)) : 0d;

            for (int frame = 0; frame < frames; ++frame)
            {
                if (gate != null)
                {
                    bool high = GateHighThreshold < gate[gateOffset + frame];
                    if (high && !_gateHigh)
                    {
                        StartEnvelope(attackSeconds);
                    }

                    _gateHigh = high;
                }

                if (_pendingTriggerFrames == 0)
                {
                    _pendingTriggerFrames = -1;
                    StartEnvelope(attackSeconds);
                }
                else if (0 < _pendingTriggerFrames)
                {
                    --_pendingTriggerFrames;
                }

                float sample = (float)_value;
                int frameOffset = offset + (frame * channels);
                for (int channel = 0; channel < channels; ++channel)
                {
                    buffer[frameOffset + channel] = sample;
                }

                AdvanceStage(frame, isLinear, attackLinearStep, attackExpCoeff, decayLinearStep, decayExpCoeff);
            }
        }

        private void StartEnvelope(double attackSeconds)
        {
            if (attackSeconds <= 0d)
            {
                _value = 1d;
                _stage = StageDecay;
                return;
            }

            _stage = StageAttack;
        }

        private void AdvanceStage(int frame, bool isLinear, double attackLinearStep, double attackExpCoeff, double decayLinearStep, double decayExpCoeff)
        {
            if (_stage == StageAttack)
            {
                if (isLinear)
                {
                    _value += attackLinearStep;
                }
                else
                {
                    _value = ExponentialAttackTarget - ((ExponentialAttackTarget - _value) * attackExpCoeff);
                }

                if (1d <= _value)
                {
                    _value = 1d;
                    _stage = StageDecay;
                }

                return;
            }

            if (_stage == StageDecay)
            {
                if (isLinear)
                {
                    _value -= decayLinearStep;
                    if (_value <= 0d)
                    {
                        CompleteAt(frame);
                    }
                }
                else
                {
                    _value *= decayExpCoeff;
                    if (_value <= CompletionFloor)
                    {
                        CompleteAt(frame);
                    }
                }
            }
        }

        private void CompleteAt(int frame)
        {
            _value = 0d;
            _stage = StageIdle;
            _completedThisBlock = true;
            _completionSampleOffset = frame;
        }
    }
}
