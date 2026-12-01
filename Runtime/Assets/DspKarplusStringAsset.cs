namespace WallstopStudios.DxAudio
{
    using UnityEngine;

    /// <summary>A Karplus-Strong plucked string source asset.</summary>
    [CreateAssetMenu(fileName = "DspKarplusString", menuName = "Wallstop Studios/DxAudio/DSP/Sources/Karplus-Strong String")]
    public sealed class DspKarplusStringAsset : DspSourceAsset
    {
        /// <summary>Fundamental string pitch in hertz.</summary>
        public float FrequencyHz => _frequencyHz;

        /// <summary>Target fundamental T60 decay time in seconds.</summary>
        public float DecaySeconds => _decaySeconds;

        /// <summary>Excitation low-pass brightness in [0, 1].</summary>
        public float Brightness => _brightness;

        /// <summary>In-loop low-pass damping in [0, 1].</summary>
        public float Damping => _damping;

        /// <summary>Duration of the initial noise-burst excitation in seconds.</summary>
        public float ExcitationDurationSeconds => _excitationDurationSeconds;

        /// <summary>Default pluck velocity in [0, 1].</summary>
        public float Velocity => _velocity;

        /// <summary>Loop feedback scale in [0, 1].</summary>
        public float Feedback => _feedback;

        [Range(DspKarplusString.MinimumFrequencyHz, DspKarplusString.MaximumFrequencyHz)]
        [SerializeField]
        [Tooltip("Fundamental pitch of the plucked string in hertz.")]
        private float _frequencyHz = DspKarplusString.DefaultFrequencyHz;

        [Range(DspKarplusString.MinimumDecaySeconds, DspKarplusString.MaximumDecaySeconds)]
        [SerializeField]
        [Tooltip("Target fundamental T60 decay time in seconds.")]
        private float _decaySeconds = DspKarplusString.DefaultDecaySeconds;

        [Range(0f, 1f)]
        [SerializeField]
        [Tooltip("Excitation low-pass brightness (0 dark, 1 bright).")]
        private float _brightness = DspKarplusString.DefaultBrightness;

        [Range(0f, 1f)]
        [SerializeField]
        [Tooltip("In-loop low-pass damping (0 bright ring, 1 muted pluck).")]
        private float _damping = DspKarplusString.DefaultDamping;

        [Range(DspKarplusString.MinimumExcitationSeconds, DspKarplusString.MaximumExcitationSeconds)]
        [SerializeField]
        [Tooltip("Duration of the noise-burst excitation in seconds.")]
        private float _excitationDurationSeconds = DspKarplusString.DefaultExcitationSeconds;

        [Range(0f, 1f)]
        [SerializeField]
        [Tooltip("Default pluck velocity.")]
        private float _velocity = DspKarplusString.DefaultVelocity;

        [Range(0f, 1f)]
        [SerializeField]
        [Tooltip("Loop feedback scale. Zero drains the burst without sustaining.")]
        private float _feedback = DspKarplusString.DefaultFeedback;

        /// <summary>Builds a Karplus-Strong string asset in code.</summary>
        public static DspKarplusStringAsset Create(
            float frequencyHz = DspKarplusString.DefaultFrequencyHz,
            float decaySeconds = DspKarplusString.DefaultDecaySeconds,
            float brightness = DspKarplusString.DefaultBrightness,
            float damping = DspKarplusString.DefaultDamping,
            float excitationDurationSeconds = DspKarplusString.DefaultExcitationSeconds,
            float velocity = DspKarplusString.DefaultVelocity,
            float feedback = DspKarplusString.DefaultFeedback
        )
        {
            DspKarplusStringAsset asset = CreateInstance<DspKarplusStringAsset>();
            asset._frequencyHz = AudioMath.ClampFinite(frequencyHz, DspKarplusString.MinimumFrequencyHz, DspKarplusString.MaximumFrequencyHz, DspKarplusString.DefaultFrequencyHz);
            asset._decaySeconds = AudioMath.ClampFinite(
                decaySeconds,
                DspKarplusString.MinimumDecaySeconds,
                DspKarplusString.MaximumDecaySeconds,
                DspKarplusString.DefaultDecaySeconds
            );
            asset._brightness = AudioMath.ClampFinite(brightness, 0f, 1f, DspKarplusString.DefaultBrightness);
            asset._damping = AudioMath.ClampFinite(damping, 0f, 1f, DspKarplusString.DefaultDamping);
            asset._excitationDurationSeconds = AudioMath.ClampFinite(
                excitationDurationSeconds,
                DspKarplusString.MinimumExcitationSeconds,
                DspKarplusString.MaximumExcitationSeconds,
                DspKarplusString.DefaultExcitationSeconds
            );
            asset._velocity = AudioMath.ClampFinite(velocity, 0f, 1f, DspKarplusString.DefaultVelocity);
            asset._feedback = AudioMath.ClampFinite(feedback, 0f, 1f, DspKarplusString.DefaultFeedback);
            return asset;
        }

        public override string Describe()
        {
            return $"string {_frequencyHz:0.#} Hz, T60 {_decaySeconds:0.##} s, damping {_damping:0.##}";
        }

        public override DspSource CreateSource()
        {
            return new DspKarplusString
            {
                FrequencyHz = _frequencyHz,
                DecaySeconds = _decaySeconds,
                Brightness = _brightness,
                Damping = _damping,
                ExcitationDurationSeconds = _excitationDurationSeconds,
                Velocity = _velocity,
                Feedback = _feedback,
            };
        }
    }
}
