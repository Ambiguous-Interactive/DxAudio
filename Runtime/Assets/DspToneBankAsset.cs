namespace WallstopStudios.DxAudio
{
    using UnityEngine;

    /// <summary>A sustained additive source asset: up to 64 sine tones with slow seeded drift.</summary>
    [CreateAssetMenu(fileName = "DspToneBank", menuName = "Wallstop Studios/DxAudio/DSP/Sources/Tone Bank")]
    public sealed class DspToneBankAsset : DspSourceAsset
    {
        /// <summary>Frequency of a tone with a ratio of 1, in hertz.</summary>
        public float BaseFrequencyHz => _baseFrequencyHz;

        /// <summary>Linear output level in [0, 1].</summary>
        public float Gain => _gain;

        /// <summary>Fixed detuning in cents, in [0, 50], spread evenly from the first tone to the last.</summary>
        public float DetuneCents => _detuneCents;

        /// <summary>How far each tone's level wanders below its authored level, in [0, 1].</summary>
        public float DriftDepth => _driftDepth;

        /// <summary>Time constant of the drift in seconds.</summary>
        public float DriftSeconds => _driftSeconds;

        /// <summary>
        /// Whether the tones can play: 1 to 64 of them, each with a ratio above 0 and an amplitude of at least 0, and
        /// one amplitude above 0. When they cannot, <see cref="CreateSource"/> returns <see langword="null"/>.
        /// </summary>
        public bool HasValidTones => _tones != null && DspToneBank.AreTonesValid(_tones, _tones.Length);

        [Range(DspToneBank.MinimumBaseFrequencyHz, DspToneBank.MaximumBaseFrequencyHz)]
        [SerializeField]
        [Tooltip("Frequency of a tone with a ratio of 1, in hertz.")]
        private float _baseFrequencyHz = DspToneBank.DefaultBaseFrequencyHz;

        [Range(0f, 1f)]
        [SerializeField]
        [Tooltip("Linear output level.")]
        private float _gain = DspToneBank.DefaultGain;

        [SerializeField]
        [Tooltip("1 to 64 sine tones: a frequency ratio to the base, and a level relative to the others.")]
        private DspTone[] _tones = DspToneBank.CreateDefaultTones();

        [Range(0f, DspToneBank.MaximumDetuneCents)]
        [SerializeField]
        [Tooltip("Fixed detuning in cents, spread evenly from the first tone to the last.")]
        private float _detuneCents;

        [Range(0f, 1f)]
        [SerializeField]
        [Tooltip("How far each tone's level wanders below its own level.")]
        private float _driftDepth;

        [Range(DspToneBank.MinimumDriftSeconds, DspToneBank.MaximumDriftSeconds)]
        [SerializeField]
        [Tooltip("Time constant of the drift in seconds. A larger value swells more slowly.")]
        private float _driftSeconds = DspToneBank.DefaultDriftSeconds;

        /// <summary>Builds a tone bank asset in code. It copies the tones and brings every other value into its range.</summary>
        public static DspToneBankAsset Create(in DspToneBankOptions options)
        {
            DspToneBankAsset asset = CreateInstance<DspToneBankAsset>();
            if (options.Tones != null)
            {
                asset._tones = (DspTone[])options.Tones.Clone();
            }

            // The bank owns the ranges, so its setters apply them.
            DspToneBank bank = new()
            {
                BaseFrequencyHz = options.BaseFrequencyHz,
                Gain = options.Gain,
                DetuneCents = options.DetuneCents,
                DriftDepth = options.DriftDepth,
                DriftSeconds = options.DriftSeconds,
            };
            asset._baseFrequencyHz = bank.BaseFrequencyHz;
            asset._gain = bank.Gain;
            asset._detuneCents = bank.DetuneCents;
            asset._driftDepth = bank.DriftDepth;
            asset._driftSeconds = bank.DriftSeconds;
            return asset;
        }

        public override string Describe()
        {
            return HasValidTones
                ? $"{_tones.Length} tones, {_baseFrequencyHz:0.#} Hz, drift {_driftDepth:P0} over {_driftSeconds:0.#} s"
                : $"invalid tones, {_baseFrequencyHz:0.#} Hz";
        }

        public override DspSource CreateSource()
        {
            DspToneBank bank = new()
            {
                BaseFrequencyHz = _baseFrequencyHz,
                Gain = _gain,
                DetuneCents = _detuneCents,
                DriftDepth = _driftDepth,
                DriftSeconds = _driftSeconds,
            };
            return HasValidTones && bank.TrySetTones(_tones, _tones.Length) ? bank : null;
        }
    }
}
