namespace WallstopStudios.DxAudio
{
    using UnityEngine;

    /// <summary>A deterministic white or pink noise source asset.</summary>
    [CreateAssetMenu(fileName = "DspNoise", menuName = "Wallstop Studios/DxAudio/DSP/Sources/Noise")]
    public sealed class DspNoiseAsset : DspSourceAsset
    {
        /// <summary>Whether this generator outputs white or pink noise.</summary>
        public DspNoiseColor Color => _color;

        /// <summary>Linear output level in [0, 1].</summary>
        public float Gain => _gain;

        [SerializeField]
        [Tooltip("White noise has a flat spectrum; pink noise rolls off at -3 dB per octave.")]
        private DspNoiseColor _color = DspNoiseColor.White;

        [Range(0f, 1f)]
        [SerializeField]
        [Tooltip("Linear output level.")]
        private float _gain = DspNoise.DefaultGain;

        /// <summary>Builds a noise source asset in code.</summary>
        public static DspNoiseAsset Create(DspNoiseColor color = DspNoiseColor.White, float gain = DspNoise.DefaultGain)
        {
            DspNoiseAsset asset = CreateInstance<DspNoiseAsset>();
            asset._color = color == DspNoiseColor.White || color == DspNoiseColor.Pink ? color : DspNoiseColor.White;
            asset._gain = AudioMath.ClampFinite(gain, 0f, 1f, DspNoise.DefaultGain);
            return asset;
        }

        public override string Describe()
        {
            string color;
            switch (_color)
            {
                case DspNoiseColor.White:
                    color = "white";
                    break;
                case DspNoiseColor.Pink:
                    color = "pink";
                    break;
                default:
                    color = "unset";
                    break;
            }

            return $"{color} noise, gain {_gain:0.##}";
        }

        public override DspSource CreateSource()
        {
            return new DspNoise { Color = _color, Gain = _gain };
        }
    }
}
