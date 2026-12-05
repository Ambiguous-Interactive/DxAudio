namespace WallstopStudios.DxAudio
{
    using UnityEngine;

    /// <summary>A limiter stage: a ceiling, the lookahead that lets it anticipate a peak, a release, and an optional true-peak mode.</summary>
    [CreateAssetMenu(fileName = "DspLimiter", menuName = "Wallstop Studios/DxAudio/DSP/Limiter")]
    public sealed class DspLimiterAsset : DspEffectAsset
    {
        /// <summary>The loudest sample that leaves this stage, in dBFS; with <see cref="TruePeak"/>, the loudest true peak in dBTP.</summary>
        public float CeilingDecibels => _ceilingDecibels;

        public float LookaheadSeconds => _lookaheadSeconds;

        public float ReleaseSeconds => _releaseSeconds;

        /// <summary>Whether the ceiling also holds the peaks between samples; see <see cref="DspLimiter.TruePeak"/>.</summary>
        public bool TruePeak => _truePeak;

        [Range(-48f, 0f)]
        [SerializeField]
        [Tooltip(
            "The loudest sample that leaves the limiter, in dBFS. With True Peak on, the loudest true peak, in dBTP. Without it, leave room under zero for inter-sample peaks."
        )]
        private float _ceilingDecibels = DspLimiter.DefaultCeilingDecibels;

        [Min(0f)]
        [SerializeField]
        [Tooltip("How far ahead the gain comes down, so a peak is turned down before it arrives. A new value reaches the voices that have not met this chain yet.")]
        private float _lookaheadSeconds = 0.005f;

        [Min(0f)]
        [SerializeField]
        [Tooltip("How quickly the gain returns after a peak. Too short pumps; too long stays quiet.")]
        private float _releaseSeconds = 0.05f;

        [SerializeField]
        [Tooltip(
            "Hold the peaks between samples under the ceiling too, as a true-peak (dBTP) meter reads them. Raises the delay to at least 48 samples (1 ms at 48 kHz) and costs more CPU."
        )]
        private bool _truePeak;

        /// <summary>Builds a limiter asset in code, for tests and for games that author audio at runtime.</summary>
        public static DspLimiterAsset Create(float ceilingDecibels = DspLimiter.DefaultCeilingDecibels, float lookaheadSeconds = 0.005f, float releaseSeconds = 0.05f)
        {
            return Create(ceilingDecibels, lookaheadSeconds, releaseSeconds, false);
        }

        /// <summary>Builds a limiter asset in code; <paramref name="truePeak"/> holds the peaks between samples under the ceiling too.</summary>
        public static DspLimiterAsset Create(float ceilingDecibels, float lookaheadSeconds, float releaseSeconds, bool truePeak)
        {
            DspLimiterAsset asset = CreateInstance<DspLimiterAsset>();
            asset._ceilingDecibels = Mathf.Clamp(ceilingDecibels, -48f, 0f);
            asset._lookaheadSeconds = Mathf.Max(0f, lookaheadSeconds);
            asset._releaseSeconds = Mathf.Max(0f, releaseSeconds);
            asset._truePeak = truePeak;
            return asset;
        }

        public override string Describe()
        {
            string ceiling = _truePeak ? $"ceiling {_ceilingDecibels:0.#} dBTP" : $"ceiling {_ceilingDecibels:0.#} dB";
            return $"{ceiling}, lookahead {_lookaheadSeconds * 1000f:0.#} ms, release {_releaseSeconds * 1000f:0.#} ms";
        }

        public override DspEffect CreateEffect()
        {
            return new DspLimiter
            {
                Ceiling = AudioMath.DecibelsToLinear(_ceilingDecibels),
                LookaheadSeconds = _lookaheadSeconds,
                ReleaseSeconds = _releaseSeconds,
                TruePeak = _truePeak,
            };
        }
    }
}
