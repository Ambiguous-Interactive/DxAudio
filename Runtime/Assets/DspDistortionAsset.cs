namespace WallstopStudios.DxAudio
{
    using UnityEngine;

    /// <summary>A distortion stage: pre-gain into the wave shaper, and the tone control after it.</summary>
    [CreateAssetMenu(fileName = "DspDistortion", menuName = "Wallstop Studios/DxAudio/DSP/Distortion")]
    public sealed class DspDistortionAsset : DspEffectAsset
    {
        /// <inheritdoc cref="DspDistortion.Drive" path="/summary"/>
        public float Drive => _drive;

        /// <inheritdoc cref="DspDistortion.ToneHz" path="/summary"/>
        public float ToneHz => _toneHz;

        [Range(DspDistortion.MinimumDrive, DspDistortion.MaximumDrive)]
        [SerializeField]
        [Tooltip("Pre-gain into the shape. One is its own curve; higher bends more of the signal.")]
        private float _drive = DspDistortion.DefaultDrive;

        [Min(DspDistortion.MinimumToneHz)]
        [SerializeField]
        [Tooltip("The corner of the tone control, in hertz. Lower is darker; twenty kilohertz passes the shaper's top.")]
        private float _toneHz = DspDistortion.OpenToneHz;

        /// <summary>Builds a distortion asset in code. A value out of range moves to the nearest limit, and an invalid one becomes the default.</summary>
        public static DspDistortionAsset Create(in DspDistortionOptions options)
        {
            // The effect owns the ranges, so its setters apply them.
            DspDistortion effect = new() { Drive = options.Drive, ToneHz = options.ToneHz };
            return From(effect);
        }

        /// <summary>Builds an asset with the settings of <paramref name="effect"/>.</summary>
        internal static DspDistortionAsset From(DspDistortion effect)
        {
            DspDistortionAsset asset = CreateInstance<DspDistortionAsset>();
            asset._drive = effect.Drive;
            asset._toneHz = effect.ToneHz;
            return asset;
        }

        public override string Describe()
        {
            return $"drive {_drive:0.##}, tone {_toneHz:0.#} Hz";
        }

        public override DspEffect CreateEffect()
        {
            return new DspDistortion { Drive = _drive, ToneHz = _toneHz };
        }
    }
}
