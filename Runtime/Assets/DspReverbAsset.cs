namespace WallstopStudios.DxAudio
{
    using UnityEngine;

    /// <summary>A room reverb with adjustable decay, a faster decay for the highs, and a wet level.</summary>
    [CreateAssetMenu(fileName = "DspReverb", menuName = "Wallstop Studios/DxAudio/DSP/Reverb")]
    public sealed class DspReverbAsset : DspEffectAsset
    {
        /// <inheritdoc cref="DspReverb.DecaySeconds" path="/summary"/>
        public float DecaySeconds => _decaySeconds;

        /// <inheritdoc cref="DspReverb.HighDecayRatio" path="/summary"/>
        public float HighDecayRatio => _highDecayRatio;

        /// <inheritdoc cref="DspReverb.CrossoverHz" path="/summary"/>
        public float CrossoverHz => _crossoverHz;

        /// <inheritdoc cref="DspReverb.WetLevel" path="/summary"/>
        public float WetLevel => _wetLevel;

        [Range(DspReverb.MinimumDecaySeconds, DspReverb.MaximumDecaySeconds)]
        [SerializeField]
        [Tooltip("The time in seconds for the reflections to fall by 60 dB.")]
        private float _decaySeconds = DspReverb.DefaultDecaySeconds;

        [Range(DspReverb.MinimumHighDecayRatio, 1f)]
        [SerializeField]
        [Tooltip("The part of the decay time that the highs take. Lower is darker. One gives all frequencies the same decay.")]
        private float _highDecayRatio = DspReverb.DefaultHighDecayRatio;

        [Range(DspReverb.MinimumCrossoverHz, DspReverb.MaximumCrossoverHz)]
        [SerializeField]
        [Tooltip("The frequency in hertz between the lows and the highs. It has no effect while the ratio is one.")]
        private float _crossoverHz = DspReverb.DefaultCrossoverHz;

        [Range(0f, 1f)]
        [SerializeField]
        [Tooltip("The level of the reflections. The dry signal stays at full level.")]
        private float _wetLevel = DspReverb.DefaultWetLevel;

        /// <summary>Builds a reverb asset in code. A value out of range moves to the nearest limit, and an invalid one becomes the default.</summary>
        public static DspReverbAsset Create(in DspReverbOptions options)
        {
            // The effect owns the ranges, so its setters apply them.
            DspReverb effect = new()
            {
                DecaySeconds = options.DecaySeconds,
                HighDecayRatio = options.HighDecayRatio,
                CrossoverHz = options.CrossoverHz,
                WetLevel = options.WetLevel,
            };
            return From(effect);
        }

        /// <summary>Builds an asset with the settings of <paramref name="effect"/>.</summary>
        internal static DspReverbAsset From(DspReverb effect)
        {
            DspReverbAsset asset = CreateInstance<DspReverbAsset>();
            asset._decaySeconds = effect.DecaySeconds;
            asset._highDecayRatio = effect.HighDecayRatio;
            asset._crossoverHz = effect.CrossoverHz;
            asset._wetLevel = effect.WetLevel;
            return asset;
        }

        public override string Describe()
        {
            string highs = _highDecayRatio < 1f ? $", {_decaySeconds * _highDecayRatio:0.##} s above {_crossoverHz:0} Hz" : string.Empty;
            return $"{_decaySeconds:0.##} s decay{highs}, wet {_wetLevel:P0}";
        }

        public override DspEffect CreateEffect()
        {
            return new DspReverb
            {
                DecaySeconds = _decaySeconds,
                HighDecayRatio = _highDecayRatio,
                CrossoverHz = _crossoverHz,
                WetLevel = _wetLevel,
            };
        }
    }
}
