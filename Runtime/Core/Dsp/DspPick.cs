namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>
    /// Softmax selector with temperature over candidate weights, using caller-supplied scratch storage and at most
    /// one RNG draw per pick (zero draws at temperature zero, which returns deterministic argmax).
    /// </summary>
    public sealed class DspPick : DspSource
    {
        public const int MaximumChoices = 32;
        public const float MinimumTemperature = 0f;
        public const float MaximumTemperature = 100f;
        public const float DefaultTemperature = 1f;

        public override string DisplayName => "Pick";

        public override DspPortKind OutputKind => DspPortKind.Control;

        /// <summary>Softmax temperature: 0 selects deterministic argmax; higher values approach uniform selection.</summary>
        public float Temperature
        {
            get => _temperature;
            set => _temperature = AudioMath.ClampFinite(value, MinimumTemperature, MaximumTemperature, DefaultTemperature);
        }

        /// <summary>Number of configured candidate choices in [0, <see cref="MaximumChoices"/>].</summary>
        public int ChoiceCount => _choiceCount;

        /// <summary>Most recently picked candidate index, or -1 if no choice is configured.</summary>
        public int SelectedIndex => _selectedIndex;

        /// <summary>Output value associated with <see cref="SelectedIndex"/>.</summary>
        public float SelectedValue => _selectedValue;

        private readonly float[] _weights = new float[MaximumChoices];
        private readonly float[] _values = new float[MaximumChoices];
        private readonly float[] _scratch = new float[MaximumChoices];
        private float _temperature = DefaultTemperature;
        private int _choiceCount;
        private int _selectedIndex = -1;
        private float _selectedValue;
        private SfxXoshiro256StarStar _rng;
        private int _channels;
        private int _pendingTriggerFrames = -1;

        public DspPick()
        {
            _rng = new SfxXoshiro256StarStar(Seed);
            RegisterParameter(
                new DspParameterDescriptor("temperature", "Temperature", MinimumTemperature, MaximumTemperature, DefaultTemperature, DspParameterUnit.None, DspPortKind.Control),
                () => _temperature,
                value => Temperature = value
            );
        }

        /// <summary>
        /// Picks one index in <c>[0, weightCount)</c> from <paramref name="weights"/> using softmax at
        /// <paramref name="temperature"/>, writing unnormalized weights into <paramref name="scratch"/> without
        /// allocating. Temperature 0 returns argmax and consumes zero draws; positive temperature consumes one draw.
        /// </summary>
        public static int PickIndex(float[] weights, int weightCount, float temperature, float[] scratch, ref SfxXoshiro256StarStar rng)
        {
            if (
                weights == null
                || scratch == null
                || weightCount <= 0
                || weights.Length < weightCount
                || scratch.Length < weightCount
                || !AudioMath.IsFinite(temperature)
                || temperature < 0f
            )
            {
                return -1;
            }

            int bestIndex = -1;
            float maxWeight = float.NegativeInfinity;
            for (int i = 0; i < weightCount; ++i)
            {
                float w = weights[i];
                if (AudioMath.IsFinite(w) && (bestIndex < 0 || maxWeight < w))
                {
                    maxWeight = w;
                    bestIndex = i;
                }
            }

            if (bestIndex < 0)
            {
                return -1;
            }

            if (temperature == 0f)
            {
                return bestIndex;
            }

            double invTemperature = 1d / temperature;
            double total = 0d;
            int lastPositive = bestIndex;
            for (int i = 0; i < weightCount; ++i)
            {
                float w = weights[i];
                if (!AudioMath.IsFinite(w))
                {
                    scratch[i] = 0f;
                    continue;
                }

                float p = (float)Math.Exp((w - maxWeight) * invTemperature);
                scratch[i] = p;
                if (0f < p)
                {
                    total += p;
                    lastPositive = i;
                }
            }

            if (total <= 0d || double.IsNaN(total) || double.IsInfinity(total))
            {
                return bestIndex;
            }

            double target = rng.NextDouble() * total;
            double cumulative = 0d;
            for (int i = 0; i < weightCount; ++i)
            {
                float p = scratch[i];
                if (p <= 0f)
                {
                    continue;
                }

                cumulative += p;
                if (target < cumulative)
                {
                    return i;
                }
            }

            return lastPositive;
        }

        /// <summary>Configures candidate weights and optional output values (defaults to index 0, 1, 2, ...).</summary>
        public bool TrySetChoices(float[] weights, int count, float[] values = null)
        {
            if (weights == null || count <= 0 || MaximumChoices < count || weights.Length < count)
            {
                return false;
            }

            if (values != null && values.Length < count)
            {
                return false;
            }

            for (int i = 0; i < count; ++i)
            {
                _weights[i] = AudioMath.IsFinite(weights[i]) ? weights[i] : 0f;
                _values[i] = values != null && AudioMath.IsFinite(values[i]) ? values[i] : i;
            }

            _choiceCount = count;
            return true;
        }

        /// <summary>Evaluates one softmax pick from the configured choices and updates <see cref="SelectedIndex"/> and <see cref="SelectedValue"/>.</summary>
        public int Evaluate()
        {
            if (_choiceCount <= 0)
            {
                _selectedIndex = -1;
                _selectedValue = 0f;
                return -1;
            }

            int chosen = PickIndex(_weights, _choiceCount, _temperature, _scratch, ref _rng);
            _selectedIndex = chosen;
            _selectedValue = 0 <= chosen && chosen < _choiceCount ? _values[chosen] : 0f;
            return chosen;
        }

        public override void Trigger(int sampleOffset)
        {
            _pendingTriggerFrames = sampleOffset < 0 ? 0 : sampleOffset;
        }

        public override void Reset()
        {
            _rng.Reset(Seed);
            _selectedIndex = -1;
            _selectedValue = 0f;
            _pendingTriggerFrames = -1;
        }

        public override void Process(float[] buffer, int offset, int count, int channels)
        {
            if (buffer == null || channels <= 0 || channels != _channels || offset < 0 || count <= 0 || count % channels != 0 || buffer.Length - count < offset)
            {
                return;
            }

            int frames = count / channels;
            for (int frame = 0; frame < frames; ++frame)
            {
                if (_pendingTriggerFrames == 0)
                {
                    _ = Evaluate();
                    _pendingTriggerFrames = -1;
                }
                else if (0 < _pendingTriggerFrames)
                {
                    --_pendingTriggerFrames;
                }

                float sample = _selectedValue;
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

        internal float GetChoiceWeight(int index)
        {
            return 0 <= index && index < _choiceCount ? _weights[index] : 0f;
        }

        internal float GetChoiceValue(int index)
        {
            return 0 <= index && index < _choiceCount ? _values[index] : 0f;
        }
    }
}
