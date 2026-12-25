namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>Envelope that rises when its gate opens, holds for as long as the gate stays open, and fades when it closes.</summary>
    /// <remarks>
    /// The stages are attack, hold, decay, sustain and release. The <c>gate</c> parameter opens the gate at 0.5 or above and
    /// closes it below, from a wire, a schedule or a live change, and <see cref="SetGate"/> does the same from code. The
    /// attack and the release start from the current level, so the envelope makes no step at a new gate or an early close. A
    /// trigger plays the envelope once with no gate: it releases where it would sustain.
    ///
    /// This source gives audio. <see cref="DspControlEnvelope"/> is the same envelope for a parameter, such as the gain or
    /// the pitch of another source.
    /// </remarks>
    public class DspEnvelope : DspSource
    {
        public const float MinimumAttackSeconds = 0f;
        public const float MaximumAttackSeconds = 10f;
        public const float DefaultAttackSeconds = 0.01f;
        public const float MinimumHoldSeconds = 0f;
        public const float MaximumHoldSeconds = 10f;
        public const float DefaultHoldSeconds = 0f;
        public const float MinimumDecaySeconds = 0f;
        public const float MaximumDecaySeconds = 30f;
        public const float DefaultDecaySeconds = 0.1f;
        public const float MinimumSustainLevel = 0f;
        public const float MaximumSustainLevel = 1f;
        public const float DefaultSustainLevel = 0.7f;
        public const float MinimumReleaseSeconds = 0f;
        public const float MaximumReleaseSeconds = 30f;
        public const float DefaultReleaseSeconds = 0.3f;
        internal const DspEnvelopeCurve DefaultCurve = DspEnvelopeCurve.Exponential;

        private const int StageIdle = 0;
        private const int StageAttack = 1;
        private const int StageHold = 2;
        private const int StageDecay = 3; // The sustain is a decay that has arrived.
        private const int StageRelease = 4;
        private const double Peak = 1d;

        // An exponential fall aims this far past its end, as a part of its whole distance, so that it arrives without a step.
        private const double FallOvershoot = 1e-4d;
        private static readonly double LogFall = Math.Log((0.001d + FallOvershoot) / (1d + FallOvershoot));

        public override string DisplayName => "Envelope";

        /// <summary>Whether the envelope still moves or holds. An open gate keeps it active, also at a sustain of 0.</summary>
        public override bool IsActive => _stage != StageIdle || 0 <= _pendingTriggerFrames;

        /// <summary>Time in seconds that the attack takes from silence to 90% of the peak.</summary>
        public float AttackSeconds
        {
            get => _attackSeconds;
            set => _attackSeconds = AudioMath.ClampFinite(value, MinimumAttackSeconds, MaximumAttackSeconds, DefaultAttackSeconds);
        }

        /// <summary>Time in seconds at the peak, between the attack and the decay.</summary>
        public float HoldSeconds
        {
            get => _holdSeconds;
            set => _holdSeconds = AudioMath.ClampFinite(value, MinimumHoldSeconds, MaximumHoldSeconds, DefaultHoldSeconds);
        }

        /// <summary>Time in seconds that the decay takes to the sustain level, or on an exponential curve to 60 dB nearer to it.</summary>
        public float DecaySeconds
        {
            get => _decaySeconds;
            set => _decaySeconds = AudioMath.ClampFinite(value, MinimumDecaySeconds, MaximumDecaySeconds, DefaultDecaySeconds);
        }

        /// <summary>Level from 0 to 1 that the envelope keeps while the gate stays open. A change after the decay moves there in <see cref="DecaySeconds"/>.</summary>
        public float SustainLevel
        {
            get => _sustainLevel;
            set => _sustainLevel = AudioMath.ClampFinite(value, MinimumSustainLevel, MaximumSustainLevel, DefaultSustainLevel);
        }

        /// <summary>Time in seconds that the release takes to silence, or on an exponential curve to 60 dB down, from any level.</summary>
        public float ReleaseSeconds
        {
            get => _releaseSeconds;
            set => _releaseSeconds = AudioMath.ClampFinite(value, MinimumReleaseSeconds, MaximumReleaseSeconds, DefaultReleaseSeconds);
        }

        /// <summary>The curve of the attack, the decay and the release.</summary>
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
        private float _holdSeconds = DefaultHoldSeconds;
        private float _decaySeconds = DefaultDecaySeconds;
        private float _sustainLevel = DefaultSustainLevel;
        private float _releaseSeconds = DefaultReleaseSeconds;
        private DspEnvelopeCurve _curve = DefaultCurve;
        private int _sampleRate;
        private int _channels;
        private bool _isGateOpen;
        private int _pendingTriggerFrames = -1;
        private int _stage = StageIdle;
        private int _heldFrames;

        // Until the level reaches the end of its stage, each frame moves it to level * scale + step.
        private double _level;
        private double _start;
        private double _end;
        private double _scale;
        private double _step;

        public DspEnvelope()
        {
            RegisterParameter(
                new DspParameterDescriptor("attackSeconds", "Attack", MinimumAttackSeconds, MaximumAttackSeconds, DefaultAttackSeconds, DspParameterUnit.Seconds),
                () => _attackSeconds,
                value => AttackSeconds = value
            );
            RegisterParameter(
                new DspParameterDescriptor("holdSeconds", "Hold", MinimumHoldSeconds, MaximumHoldSeconds, DefaultHoldSeconds, DspParameterUnit.Seconds),
                () => _holdSeconds,
                value => HoldSeconds = value
            );
            RegisterParameter(
                new DspParameterDescriptor("decaySeconds", "Decay", MinimumDecaySeconds, MaximumDecaySeconds, DefaultDecaySeconds, DspParameterUnit.Seconds),
                () => _decaySeconds,
                value => DecaySeconds = value
            );
            RegisterParameter(
                new DspParameterDescriptor("sustainLevel", "Sustain", MinimumSustainLevel, MaximumSustainLevel, DefaultSustainLevel),
                () => _sustainLevel,
                value => SustainLevel = value
            );
            RegisterParameter(
                new DspParameterDescriptor("releaseSeconds", "Release", MinimumReleaseSeconds, MaximumReleaseSeconds, DefaultReleaseSeconds, DspParameterUnit.Seconds),
                () => _releaseSeconds,
                value => ReleaseSeconds = value
            );
            RegisterWriteOnlyParameter(new DspParameterDescriptor("gate", "Gate", 0f, 1f, 0f, isGate: true), value => SetGate(0.5f <= value));
        }

        /// <summary>Opens or closes the gate from the next frame. Nothing changes when it is already so.</summary>
        public void SetGate(bool isOpen)
        {
            if (isOpen == _isGateOpen)
            {
                return;
            }

            _isGateOpen = isOpen;
            Enter(isOpen ? StageAttack : StageRelease);
        }

        public override void Trigger(int sampleOffset)
        {
            _pendingTriggerFrames = sampleOffset < 0 ? 0 : sampleOffset;
        }

        public override void Reset()
        {
            _isGateOpen = false;
            _pendingTriggerFrames = -1;
            _level = 0d;
            _end = 0d;
            _stage = StageIdle;
        }

        public override void Process(float[] buffer, int offset, int count, int channels)
        {
            if (buffer == null || _sampleRate <= 0 || channels <= 0 || channels != _channels || offset < 0 || count <= 0 || count % channels != 0 || buffer.Length - count < offset)
            {
                return;
            }

            Plan();
            int end = offset + count;
            for (int position = offset; position < end; position += channels)
            {
                if (_pendingTriggerFrames == 0)
                {
                    Enter(StageAttack);
                    Plan();
                }

                if (0 <= _pendingTriggerFrames)
                {
                    --_pendingTriggerFrames;
                }

                float sample = (float)_level;
                for (int channel = 0; channel < channels; ++channel)
                {
                    buffer[position + channel] = sample;
                }

                if (_level != _end)
                {
                    Move();
                }
                else if (_stage == StageHold)
                {
                    ++_heldFrames;
                    Plan();
                }
            }
        }

        protected override void PrepareCore(int sampleRate, int maxBlockSize, int channels)
        {
            _sampleRate = sampleRate;
            _channels = channels;
            Reset();
        }

        private void Enter(int stage)
        {
            _stage = stage;
            _start = _level;
            _heldFrames = 0;
        }

        /// <summary>Goes past each stage that is over, then sets how the level moves in the one that is not.</summary>
        private void Plan()
        {
            if (_stage == StageAttack)
            {
                _end = Peak;
                if (_level < Peak && 0f < _attackSeconds)
                {
                    double frames = _attackSeconds * (double)_sampleRate;
                    if (_curve == DspEnvelopeCurve.Linear)
                    {
                        MoveBy(DspAdEnvelope.AttackThreshold / frames);
                    }
                    else
                    {
                        MoveTowards(DspAdEnvelope.ExponentialAttackTarget, DspAdEnvelope.LogExponentialAttackTargetRatio / frames);
                    }

                    return;
                }

                _level = Peak;
                Enter(StageHold);
            }

            if (_stage == StageHold)
            {
                if (_heldFrames < _holdSeconds * (double)_sampleRate)
                {
                    return;
                }

                Enter(StageDecay);
            }

            if (_stage == StageDecay)
            {
                if (_end != _sustainLevel)
                {
                    // A decay on its way there keeps its start, so that a moving sustain does not hold it up.
                    bool isOnItsWay = _level != _end && (_start < _level ? _level < _sustainLevel : _level < _start && _sustainLevel < _level);
                    _start = isOnItsWay ? _start : _level;
                    _end = _sustainLevel;
                }

                if (TryFall(_decaySeconds) || _isGateOpen)
                {
                    return;
                }

                Enter(StageRelease);
            }

            if (_stage == StageRelease)
            {
                _end = 0d;
                if (!TryFall(_releaseSeconds))
                {
                    _stage = StageIdle;
                }
            }
        }

        /// <summary>Sets the way from the start of the stage to its end, or ends it at once when there is none or it takes no time.</summary>
        private bool TryFall(float seconds)
        {
            if (_level == _end || seconds <= 0f)
            {
                _level = _end;
                return false;
            }

            double frames = seconds * (double)_sampleRate;
            double distance = _end - _start;
            if (_curve == DspEnvelopeCurve.Linear)
            {
                MoveBy(distance / frames);
            }
            else
            {
                MoveTowards(_end + (distance * FallOvershoot), LogFall / frames);
            }

            return true;
        }

        private void MoveBy(double step)
        {
            _scale = 1d;
            _step = step;
        }

        private void MoveTowards(double target, double logScale)
        {
            _scale = Math.Exp(logScale);
            _step = target * (1d - _scale);
        }

        private void Move()
        {
            double next = (_level * _scale) + _step;

            // Rounding can stop a very slow curve just before its end.
            bool isOver = next == _level || (_level < _end ? _end <= next : next <= _end);
            _level = isOver ? _end : next;
            if (isOver)
            {
                Plan();
            }
        }
    }
}
