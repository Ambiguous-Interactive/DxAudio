namespace WallstopStudios.DxAudio
{
    using UnityEngine;

    /// <summary>A noise gate stage with an adjustable threshold, attack, and release.</summary>
    [CreateAssetMenu(fileName = "DspNoiseGate", menuName = "Wallstop Studios/DxAudio/DSP/Noise Gate")]
    public sealed class DspNoiseGateAsset : DspEffectAsset
    {
        /// <inheritdoc cref="DspNoiseGate.ThresholdDecibels" path="/summary"/>
        public float ThresholdDecibels => _thresholdDecibels;

        /// <inheritdoc cref="DspNoiseGate.AttackSeconds" path="/summary"/>
        public float AttackSeconds => _attackSeconds;

        /// <inheritdoc cref="DspNoiseGate.ReleaseSeconds" path="/summary"/>
        public float ReleaseSeconds => _releaseSeconds;

        [Range(DspNoiseGate.MinimumThresholdDecibels, 0f)]
        [SerializeField]
        [Tooltip("The peak level that opens the gate, in dBFS.")]
        private float _thresholdDecibels = DspNoiseGate.DefaultThresholdDecibels;

        [Range(0f, DspNoiseGate.MaximumTimeSeconds)]
        [SerializeField]
        [Tooltip("The opening time constant in seconds. Zero opens at once.")]
        private float _attackSeconds = DspNoiseGate.DefaultAttackSeconds;

        [Range(0f, DspNoiseGate.MaximumTimeSeconds)]
        [SerializeField]
        [Tooltip("The closing time constant in seconds. Zero closes at once.")]
        private float _releaseSeconds = DspNoiseGate.DefaultReleaseSeconds;

        /// <summary>Builds a noise gate asset in code. A value out of range moves to the nearest limit, and an invalid one becomes the default.</summary>
        public static DspNoiseGateAsset Create(in DspNoiseGateOptions options)
        {
            // The effect owns the ranges, so its setters apply them.
            DspNoiseGate effect = new()
            {
                ThresholdDecibels = options.ThresholdDecibels,
                AttackSeconds = options.AttackSeconds,
                ReleaseSeconds = options.ReleaseSeconds,
            };
            return From(effect);
        }

        /// <summary>Builds an asset with the settings of <paramref name="effect"/>.</summary>
        internal static DspNoiseGateAsset From(DspNoiseGate effect)
        {
            DspNoiseGateAsset asset = CreateInstance<DspNoiseGateAsset>();
            asset._thresholdDecibels = effect.ThresholdDecibels;
            asset._attackSeconds = effect.AttackSeconds;
            asset._releaseSeconds = effect.ReleaseSeconds;
            return asset;
        }

        public override string Describe()
        {
            return $"{_thresholdDecibels:0.#} dBFS, attack {_attackSeconds * 1000f:0.##} ms, release {_releaseSeconds * 1000f:0.##} ms";
        }

        public override DspEffect CreateEffect()
        {
            return new DspNoiseGate
            {
                ThresholdDecibels = _thresholdDecibels,
                AttackSeconds = _attackSeconds,
                ReleaseSeconds = _releaseSeconds,
            };
        }
    }
}
