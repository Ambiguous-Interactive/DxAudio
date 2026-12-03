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

        public static DspHiHatAsset Create(float decaySeconds = DspHiHat.DefaultDecaySeconds, float tone = DspHiHat.DefaultTone, float accent = DspHiHat.DefaultAccent)
        {
            DspHiHatAsset asset = CreateInstance<DspHiHatAsset>();
            asset._decaySeconds = AudioMath.ClampFinite(decaySeconds, DspHiHat.MinimumDecaySeconds, DspHiHat.MaximumDecaySeconds, DspHiHat.DefaultDecaySeconds);
            asset._tone = AudioMath.ClampFinite(tone, 0f, 1f, DspHiHat.DefaultTone);
            asset._accent = AudioMath.ClampFinite(accent, 0f, 1f, DspHiHat.DefaultAccent);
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
