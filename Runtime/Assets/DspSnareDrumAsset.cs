namespace WallstopStudios.DxAudio
{
    using UnityEngine;

    /// <summary>A one-shot snare drum source asset.</summary>
    [CreateAssetMenu(fileName = "DspSnareDrum", menuName = "Wallstop Studios/DxAudio/DSP/Sources/Snare Drum")]
    public sealed class DspSnareDrumAsset : DspSourceAsset
    {
        public float FrequencyHz => _frequencyHz;

        public float DecaySeconds => _decaySeconds;

        public float Snappy => _snappy;

        public float Tone => _tone;

        public float Accent => _accent;

        [Range(DspSnareDrum.MinimumFrequencyHz, DspSnareDrum.MaximumFrequencyHz)]
        [SerializeField]
        [Tooltip("Fundamental tonal body frequency in hertz.")]
        private float _frequencyHz = DspSnareDrum.DefaultFrequencyHz;

        [Range(DspSnareDrum.MinimumDecaySeconds, DspSnareDrum.MaximumDecaySeconds)]
        [SerializeField]
        [Tooltip("Snare wire noise T60 decay time in seconds.")]
        private float _decaySeconds = DspSnareDrum.DefaultDecaySeconds;

        [Range(0f, 1f)]
        [SerializeField]
        [Tooltip("Noise wire mix in [0, 1].")]
        private float _snappy = DspSnareDrum.DefaultSnappy;

        [Range(0f, 1f)]
        [SerializeField]
        [Tooltip("Noise brightness in [0, 1].")]
        private float _tone = DspSnareDrum.DefaultTone;

        [Range(0f, 1f)]
        [SerializeField]
        [Tooltip("Default strike accent in [0, 1].")]
        private float _accent = DspSnareDrum.DefaultAccent;

        public static DspSnareDrumAsset Create(
            float frequencyHz = DspSnareDrum.DefaultFrequencyHz,
            float decaySeconds = DspSnareDrum.DefaultDecaySeconds,
            float snappy = DspSnareDrum.DefaultSnappy,
            float tone = DspSnareDrum.DefaultTone,
            float accent = DspSnareDrum.DefaultAccent
        )
        {
            DspSnareDrumAsset asset = CreateInstance<DspSnareDrumAsset>();
            asset._frequencyHz = AudioMath.ClampFinite(frequencyHz, DspSnareDrum.MinimumFrequencyHz, DspSnareDrum.MaximumFrequencyHz, DspSnareDrum.DefaultFrequencyHz);
            asset._decaySeconds = AudioMath.ClampFinite(decaySeconds, DspSnareDrum.MinimumDecaySeconds, DspSnareDrum.MaximumDecaySeconds, DspSnareDrum.DefaultDecaySeconds);
            asset._snappy = AudioMath.ClampFinite(snappy, 0f, 1f, DspSnareDrum.DefaultSnappy);
            asset._tone = AudioMath.ClampFinite(tone, 0f, 1f, DspSnareDrum.DefaultTone);
            asset._accent = AudioMath.ClampFinite(accent, 0f, 1f, DspSnareDrum.DefaultAccent);
            return asset;
        }

        public override string Describe()
        {
            return $"snare {_frequencyHz:0.#} Hz, snappy {_snappy:0.##}, decay {_decaySeconds:0.##} s";
        }

        public override DspSource CreateSource()
        {
            return new DspSnareDrum
            {
                FrequencyHz = _frequencyHz,
                DecaySeconds = _decaySeconds,
                Snappy = _snappy,
                Tone = _tone,
                Accent = _accent,
            };
        }
    }
}
