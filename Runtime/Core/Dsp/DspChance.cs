namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>
    /// Probabilistic gate and control generator supporting plain Bernoulli trials, pity escalation with optional
    /// guarantee, and pseudo-random distribution (PRD) with bisection-solved coefficient C.
    /// </summary>
    /// <remarks>
    /// Follows sparing draw discipline: endpoint probabilities 0 and 1 (and guaranteed pity/PRD hits) consume zero
    /// draws from the underlying <see cref="SfxXoshiro256StarStar"/> stream.
    /// </remarks>
    public sealed class DspChance : DspSource
    {
        public const float DefaultProbability = 0.5f;
        public const float DefaultPityStep = 0.1f;
        public const int MaximumPityMaxMisses = 10_000;

        private const int PrdBisectionIterations = 64;
        private const int PrdMaximumStepGuard = 100_000;
        private const double PrdAsymptoticThreshold = 1e-3d;
        private const double PrdSurvivalTolerance = 1e-15d;

        public override string DisplayName => "Chance";

        public override DspPortKind OutputKind => DspPortKind.Control;

        /// <summary>Probability evaluation mode.</summary>
        public DspChanceMode Mode
        {
            get => _mode;
            set
            {
                if (value == DspChanceMode.Plain || value == DspChanceMode.Pity || value == DspChanceMode.PseudoRandomDistribution)
                {
                    _mode = value;
                }
            }
        }

        /// <summary>Target or base hit probability in [0, 1].</summary>
        public float Probability
        {
            get => _probability;
            set
            {
                float clamped = AudioMath.ClampFinite(value, 0f, 1f, DefaultProbability);
                if (clamped != _probability)
                {
                    _probability = clamped;
                    _prdDirty = true;
                }
            }
        }

        /// <summary>Probability increment added per consecutive miss in <see cref="DspChanceMode.Pity"/> mode.</summary>
        public float PityStep
        {
            get => _pityStep;
            set => _pityStep = AudioMath.ClampFinite(value, 0f, 1f, DefaultPityStep);
        }

        /// <summary>
        /// Optional hard guarantee in <see cref="DspChanceMode.Pity"/> mode: after this many consecutive misses, the
        /// next roll is guaranteed to hit without drawing. Zero disables the hard guarantee.
        /// </summary>
        public int PityMaxMisses
        {
            get => _pityMaxMisses;
            set => _pityMaxMisses = value < 0 ? 0 : (MaximumPityMaxMisses < value ? MaximumPityMaxMisses : value);
        }

        /// <summary>When <see langword="true"/>, holds the last hit/miss value (1 or 0) across frames; otherwise emits a 1-frame pulse.</summary>
        public bool HoldResult
        {
            get => _holdResult;
            set => _holdResult = value;
        }

        /// <summary>Bisection-solved PRD coefficient <c>C</c> such that attempt <c>n</c> succeeds with <c>min(1, C * p * n)</c>.</summary>
        public double PrdCoefficient
        {
            get
            {
                EnsurePrdCurrent();
                return _prdCoefficient;
            }
        }

        /// <summary>Most recent hit/miss outcome.</summary>
        public bool LastResult => _lastResult;

        /// <summary>Consecutive misses since the last hit.</summary>
        public int ConsecutiveMisses => _consecutiveMisses;

        /// <summary>Total RNG draws consumed since construction or the last <see cref="Reset"/>.</summary>
        public long RandomDrawsConsumed => _randomDrawsConsumed;

        private DspChanceMode _mode = DspChanceMode.Plain;
        private float _probability = DefaultProbability;
        private float _pityStep = DefaultPityStep;
        private int _pityMaxMisses;
        private bool _holdResult = true;
        private double _prdIncrement;
        private double _prdCoefficient;
        private bool _prdDirty = true;
        private SfxXoshiro256StarStar _rng;
        private int _consecutiveMisses;
        private bool _lastResult;
        private long _randomDrawsConsumed;
        private int _channels;
        private int _pendingTriggerFrames = -1;

        public DspChance()
        {
            _rng = new SfxXoshiro256StarStar(Seed);
            RegisterParameter(
                new DspParameterDescriptor("probability", "Probability", 0f, 1f, DefaultProbability, DspParameterUnit.None, DspPortKind.Control),
                () => _probability,
                value => Probability = value
            );
            RegisterParameter(
                new DspParameterDescriptor("pityStep", "Pity Step", 0f, 1f, DefaultPityStep, DspParameterUnit.None, DspPortKind.Control),
                () => _pityStep,
                value => PityStep = value
            );
            RegisterParameter(
                new DspParameterDescriptor("pityMaxMisses", "Pity Guarantee", 0f, MaximumPityMaxMisses, 0f, DspParameterUnit.None, DspPortKind.Control),
                () => _pityMaxMisses,
                value => PityMaxMisses = (int)Math.Round(AudioMath.ClampFinite(value, 0f, MaximumPityMaxMisses, 0f))
            );
            RegisterParameter(
                new DspParameterDescriptor("holdResult", "Hold Result", 0f, 1f, 1f, DspParameterUnit.None, DspPortKind.Control),
                () => _holdResult ? 1f : 0f,
                value => HoldResult = 0.5f <= value
            );
        }

        /// <summary>Solves the PRD coefficient <c>C</c> by bisection so mean attempts equal <c>1 / probability</c>.</summary>
        public static double SolvePrdCoefficient(double probability)
        {
            if (double.IsNaN(probability) || double.IsInfinity(probability) || probability <= 0d)
            {
                return 0d;
            }

            if (1d <= probability)
            {
                return 1d;
            }

            double increment = SolvePrdIncrement(probability);
            return increment / probability;
        }

        private static double SolvePrdIncrement(double probability)
        {
            if (probability <= 0d)
            {
                return 0d;
            }

            if (1d <= probability)
            {
                return 1d;
            }

            if (probability < PrdAsymptoticThreshold)
            {
                // Asymptotic solution of E(k) ~ sqrt(pi / (2 * k)) = 1 / p keeps tiny-p updates O(1).
                return Math.PI * 0.5d * probability * probability;
            }

            double targetExpectedAttempts = 1d / probability;
            double low = 0d;
            double high = probability;
            for (int iteration = 0; iteration < PrdBisectionIterations; ++iteration)
            {
                double mid = low + ((high - low) * 0.5d);
                double expected = ExpectedAttemptsForIncrement(mid);
                if (targetExpectedAttempts < expected)
                {
                    low = mid;
                }
                else
                {
                    high = mid;
                }
            }

            return low + ((high - low) * 0.5d);
        }

        private static double ExpectedAttemptsForIncrement(double increment)
        {
            if (increment <= 0d)
            {
                return double.PositiveInfinity;
            }

            if (1d <= increment)
            {
                return 1d;
            }

            double expected = 0d;
            double survival = 1d;
            for (int attempt = 1; attempt <= PrdMaximumStepGuard; ++attempt)
            {
                expected += survival;
                if (survival <= expected * PrdSurvivalTolerance)
                {
                    break;
                }

                double hitChance = increment * attempt;
                if (1d <= hitChance)
                {
                    break;
                }

                survival *= 1d - hitChance;
            }

            return expected;
        }

        /// <summary>Evaluates one trial according to <see cref="Mode"/> and updates state without allocating.</summary>
        public bool Evaluate()
        {
            double effectiveProbability = ComputeEffectiveProbability();
            bool hit;
            if (effectiveProbability <= 0d)
            {
                hit = false;
            }
            else if (1d <= effectiveProbability)
            {
                hit = true;
            }
            else
            {
                ++_randomDrawsConsumed;
                hit = _rng.NextDouble() < effectiveProbability;
            }

            if (hit)
            {
                _consecutiveMisses = 0;
            }
            else if (_consecutiveMisses < int.MaxValue)
            {
                ++_consecutiveMisses;
            }

            _lastResult = hit;
            return hit;
        }

        public override void Trigger(int sampleOffset)
        {
            _pendingTriggerFrames = sampleOffset < 0 ? 0 : sampleOffset;
        }

        public override void Reset()
        {
            _rng.Reset(Seed);
            _consecutiveMisses = 0;
            _lastResult = false;
            _randomDrawsConsumed = 0L;
            _pendingTriggerFrames = -1;
        }

        public override void Process(float[] buffer, int offset, int count, int channels)
        {
            if (buffer == null || channels <= 0 || channels != _channels || offset < 0 || count <= 0 || count % channels != 0 || buffer.Length - count < offset)
            {
                return;
            }

            int frames = count / channels;
            bool hold = _holdResult;
            for (int frame = 0; frame < frames; ++frame)
            {
                bool firedThisFrame = false;
                if (_pendingTriggerFrames == 0)
                {
                    _ = Evaluate();
                    firedThisFrame = true;
                    _pendingTriggerFrames = -1;
                }
                else if (0 < _pendingTriggerFrames)
                {
                    --_pendingTriggerFrames;
                }

                float sample = (hold || firedThisFrame) && _lastResult ? 1f : 0f;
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

        protected override void OnSeedChanged(ulong seed)
        {
            _rng.Reset(seed);
        }

        private double ComputeEffectiveProbability()
        {
            switch (_mode)
            {
                case DspChanceMode.Plain:
                    return _probability;
                case DspChanceMode.Pity:
                    if (0 < _pityMaxMisses && _pityMaxMisses <= _consecutiveMisses)
                    {
                        return 1d;
                    }

                    double pity = _probability + (_consecutiveMisses * (double)_pityStep);
                    return pity < 0d ? 0d : (1d < pity ? 1d : pity);
                case DspChanceMode.PseudoRandomDistribution:
                    if (_probability <= 0f)
                    {
                        return 0d;
                    }

                    if (1f <= _probability)
                    {
                        return 1d;
                    }

                    EnsurePrdCurrent();
                    double prd = _prdIncrement * (_consecutiveMisses + 1d);
                    return 1d < prd ? 1d : prd;
                default:
                    return 0d;
            }
        }

        private void EnsurePrdCurrent()
        {
            if (!_prdDirty)
            {
                return;
            }

            _prdIncrement = SolvePrdIncrement(_probability);
            _prdCoefficient = 0f < _probability ? _prdIncrement / _probability : 0d;
            _prdDirty = false;
        }
    }
}
