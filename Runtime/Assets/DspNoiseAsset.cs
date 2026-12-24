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
        private DspNoiseColor _color = DspNoise.DefaultColor;

        [Range(0f, 1f)]
        [SerializeField]
        [Tooltip("Linear output level.")]
        private float _gain = DspNoise.DefaultGain;

        /// <summary>Builds a noise asset in code. A value out of range moves to the nearest limit, and an invalid one becomes the default.</summary>
        public static DspNoiseAsset Create(in DspNoiseOptions options)
        {
            // The source owns the ranges, so its setters apply them.
            DspNoise source = new() { Color = options.Color, Gain = options.Gain };
            return From(source);
        }

        /// <summary>Builds an asset with the settings of <paramref name="source"/>.</summary>
        internal static DspNoiseAsset From(DspNoise source)
        {
            DspNoiseAsset asset = CreateInstance<DspNoiseAsset>();
            asset._color = source.Color;
            asset._gain = source.Gain;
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
