namespace WallstopStudios.DxAudio
{
    using UnityEngine;

    /// <summary>A sustained source asset: up to 64 tones of one waveform with slow seeded drift.</summary>
    [CreateAssetMenu(fileName = "DspToneBank", menuName = "Wallstop Studios/DxAudio/DSP/Sources/Tone Bank")]
    public sealed class DspToneBankAsset : DspSourceAsset
    {
        /// <summary>Waveform of every tone.</summary>
        public DspWaveform Waveform => _waveform;

        /// <summary>Frequency of a tone with a ratio of 1, in hertz.</summary>
        public float BaseFrequencyHz => _baseFrequencyHz;

        /// <summary>Duty cycle used when <see cref="Waveform"/> is <see cref="DspWaveform.Pulse"/>.</summary>
        public float PulseWidth => _pulseWidth;

        /// <summary>Linear output level in [0, 1].</summary>
        public float Gain => _gain;

        /// <summary>Fixed detuning in cents, in [0, 50], spread evenly from the first tone to the last.</summary>
        public float DetuneCents => _detuneCents;

        /// <summary>How far each tone's level wanders below its authored level, in [0, 1].</summary>
        public float DriftDepth => _driftDepth;

        /// <summary>Time constant of the drift in seconds.</summary>
        public float DriftSeconds => _driftSeconds;

        /// <summary>How far the tones move apart on a stereo output, in [0, 1].</summary>
        public float StereoWidth => _stereoWidth;

        /// <summary>
        /// Whether the tones can play: 1 to 64 of them, each with a ratio above 0 and an amplitude of at least 0, and
        /// one amplitude above 0. When they cannot, <see cref="CreateSource"/> returns <see langword="null"/>.
        /// </summary>
        public bool HasValidTones => _tones != null && DspToneBank.AreTonesValid(_tones, _tones.Length);

        [SerializeField]
        [Tooltip("Waveform of every tone. Sine is a pure tone; the others are band-limited.")]
        private DspWaveform _waveform = DspToneBank.DefaultWaveform;

        [Range(DspToneBank.MinimumBaseFrequencyHz, DspToneBank.MaximumBaseFrequencyHz)]
        [SerializeField]
        [Tooltip("Frequency of a tone with a ratio of 1, in hertz.")]
        private float _baseFrequencyHz = DspToneBank.DefaultBaseFrequencyHz;

        [Range(DspPolyBlepOscillator.MinimumPulseWidth, DspPolyBlepOscillator.MaximumPulseWidth)]
        [SerializeField]
        [Tooltip("Duty cycle for Pulse waveform.")]
        private float _pulseWidth = DspPolyBlepOscillator.DefaultPulseWidth;

        [Range(0f, 1f)]
        [SerializeField]
        [Tooltip("Linear output level.")]
        private float _gain = DspToneBank.DefaultGain;

        [SerializeField]
        [Tooltip("1 to 64 tones: a frequency ratio to the base, and a level relative to the others.")]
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

        [Range(0f, 1f)]
        [SerializeField]
        [Tooltip("How far the tones move apart on a stereo output. At 0 all are in the center. At 1 they take turns on the far left and right.")]
        private float _stereoWidth;

        /// <summary>
        /// Builds a tone bank asset in code. It copies the tones, also when <see cref="HasValidTones"/> refuses them. Any
        /// other value out of range moves to the nearest limit, and an invalid one becomes the default.
        /// </summary>
        public static DspToneBankAsset Create(in DspToneBankOptions options)
        {
            // The source owns the ranges, so its setters apply them.
            DspToneBank source = new()
            {
                Waveform = options.Waveform,
                BaseFrequencyHz = options.BaseFrequencyHz,
                PulseWidth = options.PulseWidth,
                Gain = options.Gain,
                DetuneCents = options.DetuneCents,
                DriftDepth = options.DriftDepth,
                DriftSeconds = options.DriftSeconds,
                StereoWidth = options.StereoWidth,
            };
            DspToneBankAsset asset = From(source);
            if (options.Tones != null)
            {
                asset._tones = (DspTone[])options.Tones.Clone();
            }

            return asset;
        }

        /// <summary>Builds an asset with the settings of <paramref name="source"/>.</summary>
        internal static DspToneBankAsset From(DspToneBank source)
        {
            DspToneBankAsset asset = CreateInstance<DspToneBankAsset>();
            asset._tones = source.CopyTones();
            asset._waveform = source.Waveform;
            asset._baseFrequencyHz = source.BaseFrequencyHz;
            asset._pulseWidth = source.PulseWidth;
            asset._gain = source.Gain;
            asset._detuneCents = source.DetuneCents;
            asset._driftDepth = source.DriftDepth;
            asset._driftSeconds = source.DriftSeconds;
            asset._stereoWidth = source.StereoWidth;
            return asset;
        }

        public override string Describe()
        {
            string wave = DspPolyBlepOscillatorAsset.DescribeWaveform(_waveform);
            return HasValidTones
                ? $"{_tones.Length} {wave} tones, {_baseFrequencyHz:0.#} Hz, drift {_driftDepth:P0} over {_driftSeconds:0.#} s"
                : $"invalid tones, {_baseFrequencyHz:0.#} Hz";
        }

        public override DspSource CreateSource()
        {
            DspToneBank bank = new()
            {
                Waveform = _waveform,
                BaseFrequencyHz = _baseFrequencyHz,
                PulseWidth = _pulseWidth,
                Gain = _gain,
                DetuneCents = _detuneCents,
                DriftDepth = _driftDepth,
                DriftSeconds = _driftSeconds,
                StereoWidth = _stereoWidth,
            };
            return HasValidTones && bank.TrySetTones(_tones, _tones.Length) ? bank : null;
        }
    }
}
