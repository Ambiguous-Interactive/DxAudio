namespace WallstopStudios.DxAudio
{
    using UnityEngine;

    /// <summary>A compressor stage: a threshold, a ratio, and the times its gain follows the signal.</summary>
    [CreateAssetMenu(fileName = "DspCompressor", menuName = "Wallstop Studios/DxAudio/DSP/Compressor")]
    public sealed class DspCompressorAsset : DspEffectAsset
    {
        /// <inheritdoc cref="DspCompressor.ThresholdDecibels" path="/summary"/>
        public float ThresholdDecibels => _thresholdDecibels;

        /// <inheritdoc cref="DspCompressor.Ratio" path="/summary"/>
        public float Ratio => _ratio;

        /// <inheritdoc cref="DspCompressor.AttackSeconds" path="/summary"/>
        public float AttackSeconds => _attackSeconds;

        /// <inheritdoc cref="DspCompressor.ReleaseSeconds" path="/summary"/>
        public float ReleaseSeconds => _releaseSeconds;

        /// <inheritdoc cref="DspCompressor.MakeupDecibels" path="/summary"/>
        public float MakeupDecibels => _makeupDecibels;

        [Range(DspCompressor.MinimumThresholdDecibels, 0f)]
        [SerializeField]
        [Tooltip("The level where reduction starts, in dBFS. A cue sitting under it passes untouched.")]
        private float _thresholdDecibels = DspCompressor.DefaultThresholdDecibels;

        [Range(DspCompressor.MinimumRatio, DspCompressor.MaximumRatio)]
        [SerializeField]
        [Tooltip("Decibels over the threshold for each decibel that leaves. Four is a gentle squeeze.")]
        private float _ratio = DspCompressor.DefaultRatio;

        [Min(0f)]
        [SerializeField]
        [Tooltip("How quickly the gain follows a louder signal. Set before audio starts: a new value is not ramped.")]
        private float _attackSeconds = DspCompressor.DefaultAttackSeconds;

        [Min(0f)]
        [SerializeField]
        [Tooltip("How quickly the gain recovers after a quieter signal. Set before audio starts: a new value is not ramped.")]
        private float _releaseSeconds = DspCompressor.DefaultReleaseSeconds;

        [Range(DspCompressor.MinimumMakeupDecibels, DspCompressor.MaximumMakeupDecibels)]
        [SerializeField]
        [Tooltip("Gain added after the reduction. A lift can pass full scale, so put a limiter last if a ceiling is needed.")]
        private float _makeupDecibels;

        /// <summary>Builds a compressor asset in code. A value out of range moves to the nearest limit, and an invalid one becomes the default.</summary>
        public static DspCompressorAsset Create(in DspCompressorOptions options)
        {
            // The effect owns the ranges, so its setters apply them.
            DspCompressor effect = new()
            {
                ThresholdDecibels = options.ThresholdDecibels,
                Ratio = options.Ratio,
                AttackSeconds = options.AttackSeconds,
                ReleaseSeconds = options.ReleaseSeconds,
                MakeupDecibels = options.MakeupDecibels,
            };
            return From(effect);
        }

        /// <summary>Builds an asset with the settings of <paramref name="effect"/>.</summary>
        internal static DspCompressorAsset From(DspCompressor effect)
        {
            DspCompressorAsset asset = CreateInstance<DspCompressorAsset>();
            asset._thresholdDecibels = effect.ThresholdDecibels;
            asset._ratio = effect.Ratio;
            asset._attackSeconds = effect.AttackSeconds;
            asset._releaseSeconds = effect.ReleaseSeconds;
            asset._makeupDecibels = effect.MakeupDecibels;
            return asset;
        }

        public override string Describe()
        {
            return $"{_thresholdDecibels:0.#} dB at {_ratio:0.#}:1, attack {_attackSeconds * 1000f:0.#} ms, release {_releaseSeconds * 1000f:0.#} ms, makeup {_makeupDecibels:0.#} dB";
        }

        public override DspEffect CreateEffect()
        {
            return new DspCompressor
            {
                ThresholdDecibels = _thresholdDecibels,
                Ratio = _ratio,
                AttackSeconds = _attackSeconds,
                ReleaseSeconds = _releaseSeconds,
                MakeupDecibels = _makeupDecibels,
            };
        }
    }
}
