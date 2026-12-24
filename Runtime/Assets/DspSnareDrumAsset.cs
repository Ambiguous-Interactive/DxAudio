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

        /// <summary>Builds a snare drum asset in code. A value out of range moves to the nearest limit, and an invalid one becomes the default.</summary>
        public static DspSnareDrumAsset Create(in DspSnareDrumOptions options)
        {
            // The source owns the ranges, so its setters apply them.
            DspSnareDrum source = new()
            {
                FrequencyHz = options.FrequencyHz,
                DecaySeconds = options.DecaySeconds,
                Snappy = options.Snappy,
                Tone = options.Tone,
                Accent = options.Accent,
            };
            return From(source);
        }

        /// <summary>Builds an asset with the settings of <paramref name="source"/>.</summary>
        internal static DspSnareDrumAsset From(DspSnareDrum source)
        {
            DspSnareDrumAsset asset = CreateInstance<DspSnareDrumAsset>();
            asset._frequencyHz = source.FrequencyHz;
            asset._decaySeconds = source.DecaySeconds;
            asset._snappy = source.Snappy;
            asset._tone = source.Tone;
            asset._accent = source.Accent;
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
