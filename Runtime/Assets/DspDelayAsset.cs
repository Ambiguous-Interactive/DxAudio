namespace WallstopStudios.DxAudio
{
    using UnityEngine;

    /// <summary>A delay stage with adjustable spacing, feedback, and echo level.</summary>
    [CreateAssetMenu(fileName = "DspDelay", menuName = "Wallstop Studios/DxAudio/DSP/Delay")]
    public sealed class DspDelayAsset : DspEffectAsset
    {
        /// <inheritdoc cref="DspDelay.DelaySeconds" path="/summary"/>
        public float DelaySeconds => _delaySeconds;

        /// <inheritdoc cref="DspDelay.Feedback" path="/summary"/>
        public float Feedback => _feedback;

        /// <inheritdoc cref="DspDelay.EchoLevel" path="/summary"/>
        public float EchoLevel => _echoLevel;

        [Range(DspDelay.MinimumDelaySeconds, DspDelay.MaximumDelaySeconds)]
        [SerializeField]
        [Tooltip("The time between repeats in seconds.")]
        private float _delaySeconds = DspDelay.DefaultDelaySeconds;

        [Range(0f, DspDelay.MaximumFeedback)]
        [SerializeField]
        [Tooltip("The fraction of each repeat fed back into the delay. Zero gives one repeat.")]
        private float _feedback = DspDelay.DefaultFeedback;

        [Range(0f, 1f)]
        [SerializeField]
        [Tooltip("The level of the first repeat. The dry signal stays at full level.")]
        private float _echoLevel = DspDelay.DefaultEchoLevel;

        /// <summary>Builds a delay asset in code. A value out of range moves to the nearest limit, and an invalid one becomes the default.</summary>
        public static DspDelayAsset Create(in DspDelayOptions options)
        {
            // The effect owns the ranges, so its setters apply them.
            DspDelay effect = new()
            {
                DelaySeconds = options.DelaySeconds,
                Feedback = options.Feedback,
                EchoLevel = options.EchoLevel,
            };
            return From(effect);
        }

        /// <summary>Builds an asset with the settings of <paramref name="effect"/>.</summary>
        internal static DspDelayAsset From(DspDelay effect)
        {
            DspDelayAsset asset = CreateInstance<DspDelayAsset>();
            asset._delaySeconds = effect.DelaySeconds;
            asset._feedback = effect.Feedback;
            asset._echoLevel = effect.EchoLevel;
            return asset;
        }

        public override string Describe()
        {
            return $"{_delaySeconds * 1000f:0.##} ms, feedback {_feedback:P0}, echo {_echoLevel:P0}";
        }

        public override DspEffect CreateEffect()
        {
            return new DspDelay
            {
                DelaySeconds = _delaySeconds,
                Feedback = _feedback,
                EchoLevel = _echoLevel,
            };
        }
    }
}
