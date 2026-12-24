namespace WallstopStudios.DxAudio
{
    using UnityEngine;

    /// <summary>A one-shot metallic hi-hat source asset.</summary>
    [CreateAssetMenu(fileName = "DspHiHat", menuName = "Wallstop Studios/DxAudio/DSP/Sources/Hi-Hat")]
    public sealed class DspHiHatAsset : DspSourceAsset
    {
        public float DecaySeconds => _decaySeconds;

        public float Tone => _tone;

        public float Accent => _accent;

        [Range(DspHiHat.MinimumDecaySeconds, DspHiHat.MaximumDecaySeconds)]
        [SerializeField]
        [Tooltip("Amplitude T60 decay time in seconds (short = closed, long = open).")]
        private float _decaySeconds = DspHiHat.DefaultDecaySeconds;

        [Range(0f, 1f)]
        [SerializeField]
        [Tooltip("Metallic brightness and high-pass cutoff in [0, 1].")]
        private float _tone = DspHiHat.DefaultTone;

        [Range(0f, 1f)]
        [SerializeField]
        [Tooltip("Default strike accent in [0, 1].")]
        private float _accent = DspHiHat.DefaultAccent;

        /// <summary>Builds a hi-hat asset in code. A value out of range moves to the nearest limit, and an invalid one becomes the default.</summary>
        public static DspHiHatAsset Create(in DspHiHatOptions options)
        {
            // The source owns the ranges, so its setters apply them.
            DspHiHat source = new()
            {
                DecaySeconds = options.DecaySeconds,
                Tone = options.Tone,
                Accent = options.Accent,
            };
            return From(source);
        }

        /// <summary>Builds an asset with the settings of <paramref name="source"/>.</summary>
        internal static DspHiHatAsset From(DspHiHat source)
        {
            DspHiHatAsset asset = CreateInstance<DspHiHatAsset>();
            asset._decaySeconds = source.DecaySeconds;
            asset._tone = source.Tone;
            asset._accent = source.Accent;
            return asset;
        }

        public override string Describe()
        {
            return $"hi-hat decay {_decaySeconds:0.###} s, tone {_tone:0.##}";
        }

        public override DspSource CreateSource()
        {
            return new DspHiHat
            {
                DecaySeconds = _decaySeconds,
                Tone = _tone,
                Accent = _accent,
            };
        }
    }
}
