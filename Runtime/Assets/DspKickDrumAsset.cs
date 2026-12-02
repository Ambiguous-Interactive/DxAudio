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

        public static DspKickDrumAsset Create(
            float frequencyHz = DspKickDrum.DefaultFrequencyHz,
            float startFrequencyHz = DspKickDrum.DefaultStartFrequencyHz,
            float pitchDecaySeconds = DspKickDrum.DefaultPitchDecaySeconds,
            float decaySeconds = DspKickDrum.DefaultDecaySeconds,
            float tone = DspKickDrum.DefaultTone,
            float click = DspKickDrum.DefaultClick,
            float accent = DspKickDrum.DefaultAccent
        )
        {
            DspKickDrumAsset asset = CreateInstance<DspKickDrumAsset>();
            asset._frequencyHz = AudioMath.ClampFinite(frequencyHz, DspKickDrum.MinimumFrequencyHz, DspKickDrum.MaximumFrequencyHz, DspKickDrum.DefaultFrequencyHz);
            asset._startFrequencyHz = AudioMath.ClampFinite(
                startFrequencyHz,
                DspKickDrum.MinimumStartFrequencyHz,
                DspKickDrum.MaximumStartFrequencyHz,
                DspKickDrum.DefaultStartFrequencyHz
            );
            asset._pitchDecaySeconds = AudioMath.ClampFinite(
                pitchDecaySeconds,
                DspKickDrum.MinimumPitchDecaySeconds,
                DspKickDrum.MaximumPitchDecaySeconds,
                DspKickDrum.DefaultPitchDecaySeconds
            );
            asset._decaySeconds = AudioMath.ClampFinite(decaySeconds, DspKickDrum.MinimumDecaySeconds, DspKickDrum.MaximumDecaySeconds, DspKickDrum.DefaultDecaySeconds);
            asset._tone = AudioMath.ClampFinite(tone, 0f, 1f, DspKickDrum.DefaultTone);
            asset._click = AudioMath.ClampFinite(click, 0f, 1f, DspKickDrum.DefaultClick);
            asset._accent = AudioMath.ClampFinite(accent, 0f, 1f, DspKickDrum.DefaultAccent);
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
