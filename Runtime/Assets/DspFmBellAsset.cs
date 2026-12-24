namespace WallstopStudios.DxAudio
{
    using UnityEngine;

    /// <summary>A two-operator FM bell source asset.</summary>
    [CreateAssetMenu(fileName = "DspFmBell", menuName = "Wallstop Studios/DxAudio/DSP/Sources/FM Bell")]
    public sealed class DspFmBellAsset : DspSourceAsset
    {
        /// <summary>Carrier frequency in hertz.</summary>
        public float BaseFrequencyHz => _baseFrequencyHz;

        /// <summary>Modulator-to-carrier frequency ratio.</summary>
        public float ModulatorRatio => _modulatorRatio;

        /// <summary>Initial modulation index in radians.</summary>
        public float ModulationIndex => _modulationIndex;

        /// <summary>Carrier amplitude T60 decay time in seconds.</summary>
        public float DecaySeconds => _decaySeconds;

        /// <summary>Modulation index T60 decay time in seconds.</summary>
        public float IndexDecaySeconds => _indexDecaySeconds;

        /// <summary>Default strike velocity in [0, 1].</summary>
        public float Velocity => _velocity;

        [Range(DspFmBell.MinimumBaseFrequencyHz, DspFmBell.MaximumBaseFrequencyHz)]
        [SerializeField]
        [Tooltip("Carrier frequency in hertz.")]
        private float _baseFrequencyHz = DspFmBell.DefaultBaseFrequencyHz;

        [Range(DspFmBell.MinimumModulatorRatio, DspFmBell.MaximumModulatorRatio)]
        [SerializeField]
        [Tooltip("Modulator-to-carrier frequency ratio.")]
        private float _modulatorRatio = DspFmBell.DefaultModulatorRatio;

        [Range(DspFmBell.MinimumModulationIndex, DspFmBell.MaximumModulationIndex)]
        [SerializeField]
        [Tooltip("Initial FM modulation index in radians.")]
        private float _modulationIndex = DspFmBell.DefaultModulationIndex;

        [Range(DspFmBell.MinimumDecaySeconds, DspFmBell.MaximumDecaySeconds)]
        [SerializeField]
        [Tooltip("Carrier amplitude T60 decay time in seconds.")]
        private float _decaySeconds = DspFmBell.DefaultDecaySeconds;

        [Range(DspFmBell.MinimumIndexDecaySeconds, DspFmBell.MaximumIndexDecaySeconds)]
        [SerializeField]
        [Tooltip("Modulation index T60 decay time in seconds.")]
        private float _indexDecaySeconds = DspFmBell.DefaultIndexDecaySeconds;

        [Range(0f, 1f)]
        [SerializeField]
        [Tooltip("Default strike velocity.")]
        private float _velocity = DspFmBell.DefaultVelocity;

        /// <summary>Builds an FM bell asset in code. A value out of range moves to the nearest limit, and an invalid one becomes the default.</summary>
        public static DspFmBellAsset Create(in DspFmBellOptions options)
        {
            // The source owns the ranges, so its setters apply them.
            DspFmBell source = new()
            {
                BaseFrequencyHz = options.BaseFrequencyHz,
                ModulatorRatio = options.ModulatorRatio,
                ModulationIndex = options.ModulationIndex,
                DecaySeconds = options.DecaySeconds,
                IndexDecaySeconds = options.IndexDecaySeconds,
                Velocity = options.Velocity,
            };
            return From(source);
        }

        /// <summary>Builds an asset with the settings of <paramref name="source"/>.</summary>
        internal static DspFmBellAsset From(DspFmBell source)
        {
            DspFmBellAsset asset = CreateInstance<DspFmBellAsset>();
            asset._baseFrequencyHz = source.BaseFrequencyHz;
            asset._modulatorRatio = source.ModulatorRatio;
            asset._modulationIndex = source.ModulationIndex;
            asset._decaySeconds = source.DecaySeconds;
            asset._indexDecaySeconds = source.IndexDecaySeconds;
            asset._velocity = source.Velocity;
            return asset;
        }

        public override string Describe()
        {
            return $"FM bell {_baseFrequencyHz:0.#} Hz, ratio {_modulatorRatio:0.##}, index {_modulationIndex:0.##}, T60 {_decaySeconds:0.##} s";
        }

        public override DspSource CreateSource()
        {
            return new DspFmBell
            {
                BaseFrequencyHz = _baseFrequencyHz,
                ModulatorRatio = _modulatorRatio,
                ModulationIndex = _modulationIndex,
                DecaySeconds = _decaySeconds,
                IndexDecaySeconds = _indexDecaySeconds,
                Velocity = _velocity,
            };
        }
    }
}
