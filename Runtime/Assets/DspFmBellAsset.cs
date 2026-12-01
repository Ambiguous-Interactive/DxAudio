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

        /// <summary>Builds an FM bell asset in code.</summary>
        public static DspFmBellAsset Create(
            float baseFrequencyHz = DspFmBell.DefaultBaseFrequencyHz,
            float modulatorRatio = DspFmBell.DefaultModulatorRatio,
            float modulationIndex = DspFmBell.DefaultModulationIndex,
            float decaySeconds = DspFmBell.DefaultDecaySeconds,
            float indexDecaySeconds = DspFmBell.DefaultIndexDecaySeconds,
            float velocity = DspFmBell.DefaultVelocity
        )
        {
            DspFmBellAsset asset = CreateInstance<DspFmBellAsset>();
            asset._baseFrequencyHz = AudioMath.ClampFinite(baseFrequencyHz, DspFmBell.MinimumBaseFrequencyHz, DspFmBell.MaximumBaseFrequencyHz, DspFmBell.DefaultBaseFrequencyHz);
            asset._modulatorRatio = AudioMath.ClampFinite(modulatorRatio, DspFmBell.MinimumModulatorRatio, DspFmBell.MaximumModulatorRatio, DspFmBell.DefaultModulatorRatio);
            asset._modulationIndex = AudioMath.ClampFinite(modulationIndex, DspFmBell.MinimumModulationIndex, DspFmBell.MaximumModulationIndex, DspFmBell.DefaultModulationIndex);
            asset._decaySeconds = AudioMath.ClampFinite(decaySeconds, DspFmBell.MinimumDecaySeconds, DspFmBell.MaximumDecaySeconds, DspFmBell.DefaultDecaySeconds);
            asset._indexDecaySeconds = AudioMath.ClampFinite(
                indexDecaySeconds,
                DspFmBell.MinimumIndexDecaySeconds,
                DspFmBell.MaximumIndexDecaySeconds,
                DspFmBell.DefaultIndexDecaySeconds
            );
            asset._velocity = AudioMath.ClampFinite(velocity, 0f, 1f, DspFmBell.DefaultVelocity);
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
