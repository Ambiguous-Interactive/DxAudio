namespace WallstopStudios.DxAudio
{
    using UnityEngine;

    /// <summary>A one-shot kick drum source asset.</summary>
    [CreateAssetMenu(fileName = "DspKickDrum", menuName = "Wallstop Studios/DxAudio/DSP/Sources/Kick Drum")]
    public sealed class DspKickDrumAsset : DspSourceAsset
    {
        public float FrequencyHz => _frequencyHz;

        public float StartFrequencyHz => _startFrequencyHz;

        public float PitchDecaySeconds => _pitchDecaySeconds;

        public float DecaySeconds => _decaySeconds;

        public float Tone => _tone;

        public float Click => _click;

        public float Accent => _accent;

        [Range(DspKickDrum.MinimumFrequencyHz, DspKickDrum.MaximumFrequencyHz)]
        [SerializeField]
        [Tooltip("Resting body frequency in hertz.")]
        private float _frequencyHz = DspKickDrum.DefaultFrequencyHz;

        [Range(DspKickDrum.MinimumStartFrequencyHz, DspKickDrum.MaximumStartFrequencyHz)]
        [SerializeField]
        [Tooltip("Initial onset pitch in hertz.")]
        private float _startFrequencyHz = DspKickDrum.DefaultStartFrequencyHz;

        [Range(DspKickDrum.MinimumPitchDecaySeconds, DspKickDrum.MaximumPitchDecaySeconds)]
        [SerializeField]
        [Tooltip("Pitch-envelope decay time in seconds.")]
        private float _pitchDecaySeconds = DspKickDrum.DefaultPitchDecaySeconds;

        [Range(DspKickDrum.MinimumDecaySeconds, DspKickDrum.MaximumDecaySeconds)]
        [SerializeField]
        [Tooltip("Amplitude T60 decay time in seconds.")]
        private float _decaySeconds = DspKickDrum.DefaultDecaySeconds;

        [Range(0f, 1f)]
        [SerializeField]
        [Tooltip("Harmonic warmth/saturation in [0, 1].")]
        private float _tone = DspKickDrum.DefaultTone;

        [Range(0f, 1f)]
        [SerializeField]
        [Tooltip("Attack click transient level in [0, 1].")]
        private float _click = DspKickDrum.DefaultClick;

        [Range(0f, 1f)]
        [SerializeField]
        [Tooltip("Default strike accent in [0, 1].")]
        private float _accent = DspKickDrum.DefaultAccent;

        /// <summary>Builds a kick drum asset in code. A value out of range moves to the nearest limit, and an invalid one becomes the default.</summary>
        public static DspKickDrumAsset Create(in DspKickDrumOptions options)
        {
            // The source owns the ranges, so its setters apply them.
            DspKickDrum source = new()
            {
                FrequencyHz = options.FrequencyHz,
                StartFrequencyHz = options.StartFrequencyHz,
                PitchDecaySeconds = options.PitchDecaySeconds,
                DecaySeconds = options.DecaySeconds,
                Tone = options.Tone,
                Click = options.Click,
                Accent = options.Accent,
            };
            return From(source);
        }

        /// <summary>Builds an asset with the settings of <paramref name="source"/>.</summary>
        internal static DspKickDrumAsset From(DspKickDrum source)
        {
            DspKickDrumAsset asset = CreateInstance<DspKickDrumAsset>();
            asset._frequencyHz = source.FrequencyHz;
            asset._startFrequencyHz = source.StartFrequencyHz;
            asset._pitchDecaySeconds = source.PitchDecaySeconds;
            asset._decaySeconds = source.DecaySeconds;
            asset._tone = source.Tone;
            asset._click = source.Click;
            asset._accent = source.Accent;
            return asset;
        }

        public override string Describe()
        {
            return $"kick {_startFrequencyHz:0.#}->{_frequencyHz:0.#} Hz, decay {_decaySeconds:0.##} s";
        }

        public override DspSource CreateSource()
        {
            return new DspKickDrum
            {
                FrequencyHz = _frequencyHz,
                StartFrequencyHz = _startFrequencyHz,
                PitchDecaySeconds = _pitchDecaySeconds,
                DecaySeconds = _decaySeconds,
                Tone = _tone,
                Click = _click,
                Accent = _accent,
            };
        }
    }
}
