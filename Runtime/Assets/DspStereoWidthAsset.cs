namespace WallstopStudios.DxAudio
{
    using UnityEngine;

    /// <summary>A stereo width stage with adjustable side gain.</summary>
    [CreateAssetMenu(fileName = "DspStereoWidth", menuName = "Wallstop Studios/DxAudio/DSP/Stereo Width")]
    public sealed class DspStereoWidthAsset : DspEffectAsset
    {
        /// <inheritdoc cref="DspStereoWidth.Width" path="/summary"/>
        public float Width => _width;

        [Range(DspStereoWidth.MinimumWidth, DspStereoWidth.MaximumWidth)]
        [SerializeField]
        [Tooltip("Zero folds stereo to mono. One keeps the original width. Two doubles the channel difference.")]
        private float _width = DspStereoWidth.DefaultWidth;

        /// <summary>Builds a stereo width asset in code. A value out of range moves to the nearest limit, and an invalid one becomes the default.</summary>
        public static DspStereoWidthAsset Create(in DspStereoWidthOptions options)
        {
            // The effect owns the ranges, so its setters apply them.
            DspStereoWidth effect = new() { Width = options.Width };
            return From(effect);
        }

        /// <summary>Builds an asset with the settings of <paramref name="effect"/>.</summary>
        internal static DspStereoWidthAsset From(DspStereoWidth effect)
        {
            DspStereoWidthAsset asset = CreateInstance<DspStereoWidthAsset>();
            asset._width = effect.Width;
            return asset;
        }

        public override string Describe()
        {
            return $"Width {DspStereoWidth.ClampWidth(_width):P0}";
        }

        public override DspEffect CreateEffect()
        {
            return new DspStereoWidth { Width = _width };
        }
    }
}
