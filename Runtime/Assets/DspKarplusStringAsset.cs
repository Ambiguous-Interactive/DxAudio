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

        /// <summary>Builds a Karplus-Strong string asset in code. A value out of range moves to the nearest limit, and an invalid one becomes the default.</summary>
        public static DspKarplusStringAsset Create(in DspKarplusStringOptions options)
        {
            // The source owns the ranges, so its setters apply them.
            DspKarplusString source = new()
            {
                FrequencyHz = options.FrequencyHz,
                DecaySeconds = options.DecaySeconds,
                Brightness = options.Brightness,
                Damping = options.Damping,
                ExcitationDurationSeconds = options.ExcitationDurationSeconds,
                Velocity = options.Velocity,
                Feedback = options.Feedback,
            };
            return From(source);
        }

        /// <summary>Builds an asset with the settings of <paramref name="source"/>.</summary>
        internal static DspKarplusStringAsset From(DspKarplusString source)
        {
            DspKarplusStringAsset asset = CreateInstance<DspKarplusStringAsset>();
            asset._frequencyHz = source.FrequencyHz;
            asset._decaySeconds = source.DecaySeconds;
            asset._brightness = source.Brightness;
            asset._damping = source.Damping;
            asset._excitationDurationSeconds = source.ExcitationDurationSeconds;
            asset._velocity = source.Velocity;
            asset._feedback = source.Feedback;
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
