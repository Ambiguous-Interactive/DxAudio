namespace WallstopStudios.DxAudio
{
    using UnityEngine;

    /// <summary>A sustained additive source asset: up to 16 sine partials with slow seeded drift.</summary>
    [CreateAssetMenu(fileName = "DspPartialBank", menuName = "Wallstop Studios/DxAudio/DSP/Sources/Partial Bank")]
    public sealed class DspPartialBankAsset : DspSourceAsset
    {
        /// <summary>Frequency of a partial with a ratio of 1, in hertz.</summary>
        public float BaseFrequencyHz => _baseFrequencyHz;

        /// <summary>Linear output level in [0, 1].</summary>
        public float Gain => _gain;

        /// <summary>Fixed detuning in cents, in [0, 50], spread evenly from the first partial to the last.</summary>
        public float DetuneCents => _detuneCents;

        /// <summary>How far each partial's level wanders below its authored level, in [0, 1].</summary>
        public float DriftDepth => _driftDepth;

        /// <summary>Time constant of the drift in seconds.</summary>
        public float DriftSeconds => _driftSeconds;

        /// <summary>
        /// Whether the partials can play: 1 to 16 of them, each with a ratio above 0 and an amplitude of at least 0, and
        /// one amplitude above 0. When they cannot, <see cref="CreateSource"/> returns <see langword="null"/>.
        /// </summary>
        public bool HasValidPartials => _partials != null && DspPartialBank.ArePartialsValid(_partials, _partials.Length);

        [Range(DspPartialBank.MinimumBaseFrequencyHz, DspPartialBank.MaximumBaseFrequencyHz)]
        [SerializeField]
        [Tooltip("Frequency of a partial with a ratio of 1, in hertz.")]
        private float _baseFrequencyHz = DspPartialBank.DefaultBaseFrequencyHz;

        [Range(0f, 1f)]
        [SerializeField]
        [Tooltip("Linear output level.")]
        private float _gain = DspPartialBank.DefaultGain;

        [SerializeField]
        [Tooltip("1 to 16 sine partials: a frequency ratio to the base, and a level relative to the others.")]
        private DspPartial[] _partials = DspPartialBank.CreateDefaultPartials();

        [Range(0f, DspPartialBank.MaximumDetuneCents)]
        [SerializeField]
        [Tooltip("Fixed detuning in cents, spread evenly from the first partial to the last.")]
        private float _detuneCents;

        [Range(0f, 1f)]
        [SerializeField]
        [Tooltip("How far each partial's level wanders below its own level.")]
        private float _driftDepth;

        [Range(DspPartialBank.MinimumDriftSeconds, DspPartialBank.MaximumDriftSeconds)]
        [SerializeField]
        [Tooltip("Time constant of the drift in seconds. A larger value swells more slowly.")]
        private float _driftSeconds = DspPartialBank.DefaultDriftSeconds;

        /// <summary>Builds a partial bank asset in code. A null <paramref name="partials"/> keeps the default tonic, fifth and ninth.</summary>
        public static DspPartialBankAsset Create(
            DspPartial[] partials = null,
            float baseFrequencyHz = DspPartialBank.DefaultBaseFrequencyHz,
            float gain = DspPartialBank.DefaultGain,
            float detuneCents = 0f,
            float driftDepth = 0f,
            float driftSeconds = DspPartialBank.DefaultDriftSeconds
        )
        {
            DspPartialBankAsset asset = CreateInstance<DspPartialBankAsset>();
            if (partials != null)
            {
                asset._partials = (DspPartial[])partials.Clone();
            }

            asset._baseFrequencyHz = AudioMath.ClampFinite(
                baseFrequencyHz,
                DspPartialBank.MinimumBaseFrequencyHz,
                DspPartialBank.MaximumBaseFrequencyHz,
                DspPartialBank.DefaultBaseFrequencyHz
            );
            asset._gain = AudioMath.ClampFinite(gain, 0f, 1f, DspPartialBank.DefaultGain);
            asset._detuneCents = AudioMath.ClampFinite(detuneCents, 0f, DspPartialBank.MaximumDetuneCents, 0f);
            asset._driftDepth = AudioMath.ClampFinite(driftDepth, 0f, 1f, 0f);
            asset._driftSeconds = AudioMath.ClampFinite(driftSeconds, DspPartialBank.MinimumDriftSeconds, DspPartialBank.MaximumDriftSeconds, DspPartialBank.DefaultDriftSeconds);
            return asset;
        }

        public override string Describe()
        {
            return HasValidPartials
                ? $"{_partials.Length} partials, {_baseFrequencyHz:0.#} Hz, drift {_driftDepth:P0} over {_driftSeconds:0.#} s"
                : $"invalid partials, {_baseFrequencyHz:0.#} Hz";
        }

        public override DspSource CreateSource()
        {
            DspPartialBank bank = new()
            {
                BaseFrequencyHz = _baseFrequencyHz,
                Gain = _gain,
                DetuneCents = _detuneCents,
                DriftDepth = _driftDepth,
                DriftSeconds = _driftSeconds,
            };
            return HasValidPartials && bank.TrySetPartials(_partials, _partials.Length) ? bank : null;
        }
    }
}
