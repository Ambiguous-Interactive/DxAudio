namespace WallstopStudios.DxAudio
{
    using UnityEngine;

    /// <summary>A pitch-envelope thud source asset for kicks and low impacts.</summary>
    [CreateAssetMenu(fileName = "DspThud", menuName = "Wallstop Studios/DxAudio/DSP/Sources/Thud")]
    public sealed class DspThudAsset : DspSourceAsset
    {
        /// <summary>Resting body frequency in hertz.</summary>
        public float FrequencyHz => _frequencyHz;

        /// <summary>Initial pitch at strike onset in hertz.</summary>
        public float StartFrequencyHz => _startFrequencyHz;

        /// <summary>Pitch-drop decay time in seconds.</summary>
        public float PitchDecaySeconds => _pitchDecaySeconds;

        /// <summary>Body amplitude T60 decay time in seconds.</summary>
        public float DecaySeconds => _decaySeconds;

        /// <summary>Optional attack-click level in [0, 1].</summary>
        public float ClickAmount => _clickAmount;

        /// <summary>Attack-click burst duration in seconds.</summary>
        public float ClickDurationSeconds => _clickDurationSeconds;

        /// <summary>Default strike velocity in [0, 1].</summary>
        public float Velocity => _velocity;

        [Range(DspThud.MinimumFrequencyHz, DspThud.MaximumFrequencyHz)]
        [SerializeField]
        [Tooltip("Resting body frequency in hertz.")]
        private float _frequencyHz = DspThud.DefaultFrequencyHz;

        [Range(DspThud.MinimumStartFrequencyHz, DspThud.MaximumStartFrequencyHz)]
        [SerializeField]
        [Tooltip("Initial strike frequency in hertz.")]
        private float _startFrequencyHz = DspThud.DefaultStartFrequencyHz;

        [Range(DspThud.MinimumPitchDecaySeconds, DspThud.MaximumPitchDecaySeconds)]
        [SerializeField]
        [Tooltip("Pitch-drop decay time in seconds.")]
        private float _pitchDecaySeconds = DspThud.DefaultPitchDecaySeconds;

        [Range(DspThud.MinimumDecaySeconds, DspThud.MaximumDecaySeconds)]
        [SerializeField]
        [Tooltip("Body amplitude T60 decay time in seconds.")]
        private float _decaySeconds = DspThud.DefaultDecaySeconds;

        [Range(0f, 1f)]
        [SerializeField]
        [Tooltip("Optional attack-click level.")]
        private float _clickAmount = DspThud.DefaultClickAmount;

        [Range(DspThud.MinimumClickDurationSeconds, DspThud.MaximumClickDurationSeconds)]
        [SerializeField]
        [Tooltip("Attack-click burst duration in seconds.")]
        private float _clickDurationSeconds = DspThud.DefaultClickDurationSeconds;

        [Range(0f, 1f)]
        [SerializeField]
        [Tooltip("Default strike velocity.")]
        private float _velocity = DspThud.DefaultVelocity;

        /// <summary>Builds a thud asset in code.</summary>
        public static DspThudAsset Create(
            float frequencyHz = DspThud.DefaultFrequencyHz,
            float startFrequencyHz = DspThud.DefaultStartFrequencyHz,
            float pitchDecaySeconds = DspThud.DefaultPitchDecaySeconds,
            float decaySeconds = DspThud.DefaultDecaySeconds,
            float clickAmount = DspThud.DefaultClickAmount,
            float clickDurationSeconds = DspThud.DefaultClickDurationSeconds,
            float velocity = DspThud.DefaultVelocity
        )
        {
            DspThudAsset asset = CreateInstance<DspThudAsset>();
            asset._frequencyHz = AudioMath.ClampFinite(frequencyHz, DspThud.MinimumFrequencyHz, DspThud.MaximumFrequencyHz, DspThud.DefaultFrequencyHz);
            asset._startFrequencyHz = AudioMath.ClampFinite(startFrequencyHz, DspThud.MinimumStartFrequencyHz, DspThud.MaximumStartFrequencyHz, DspThud.DefaultStartFrequencyHz);
            asset._pitchDecaySeconds = AudioMath.ClampFinite(
                pitchDecaySeconds,
                DspThud.MinimumPitchDecaySeconds,
                DspThud.MaximumPitchDecaySeconds,
                DspThud.DefaultPitchDecaySeconds
            );
            asset._decaySeconds = AudioMath.ClampFinite(decaySeconds, DspThud.MinimumDecaySeconds, DspThud.MaximumDecaySeconds, DspThud.DefaultDecaySeconds);
            asset._clickAmount = AudioMath.ClampFinite(clickAmount, 0f, 1f, DspThud.DefaultClickAmount);
            asset._clickDurationSeconds = AudioMath.ClampFinite(
                clickDurationSeconds,
                DspThud.MinimumClickDurationSeconds,
                DspThud.MaximumClickDurationSeconds,
                DspThud.DefaultClickDurationSeconds
            );
            asset._velocity = AudioMath.ClampFinite(velocity, 0f, 1f, DspThud.DefaultVelocity);
            return asset;
        }

        public override string Describe()
        {
            return $"thud {_startFrequencyHz:0.#}->{_frequencyHz:0.#} Hz, T60 {_decaySeconds:0.##} s";
        }

        public override DspSource CreateSource()
        {
            return new DspThud
            {
                FrequencyHz = _frequencyHz,
                StartFrequencyHz = _startFrequencyHz,
                PitchDecaySeconds = _pitchDecaySeconds,
                DecaySeconds = _decaySeconds,
                ClickAmount = _clickAmount,
                ClickDurationSeconds = _clickDurationSeconds,
                Velocity = _velocity,
            };
        }
    }
}
