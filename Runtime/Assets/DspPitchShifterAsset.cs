namespace WallstopStudios.DxAudio
{
    using UnityEngine;

    /// <summary>A pitch shifter stage: how far it moves the pitch, and how long the read head sweeps.</summary>
    [CreateAssetMenu(fileName = "DspPitchShifter", menuName = "Wallstop Studios/DxAudio/DSP/Pitch Shifter")]
    public sealed class DspPitchShifterAsset : DspEffectAsset
    {
        /// <inheritdoc cref="DspPitchShifter.Semitones" path="/summary"/>
        public float Semitones => _semitones;

        /// <inheritdoc cref="DspPitchShifter.WindowSeconds" path="/summary"/>
        public float WindowSeconds => _windowSeconds;

        [Range(DspPitchShifter.MinimumSemitones, DspPitchShifter.MaximumSemitones)]
        [SerializeField]
        [Tooltip("How far the pitch moves, in semitones. Zero delays the signal by half the window and changes nothing else.")]
        private float _semitones;

        [Range(DspPitchShifter.MinimumWindowSeconds, DspPitchShifter.MaximumWindowSeconds)]
        [SerializeField]
        [Tooltip("How long each read head sweeps. The delay is half this window, so a short window lowers the latency and adds warble.")]
        private float _windowSeconds = DspPitchShifter.DefaultWindowSeconds;

        /// <summary>Builds a pitch shifter asset in code. A value out of range moves to the nearest limit, and an invalid one becomes the default.</summary>
        public static DspPitchShifterAsset Create(in DspPitchShifterOptions options)
        {
            // The effect owns the ranges, so its setters apply them.
            DspPitchShifter effect = new() { Semitones = options.Semitones, WindowSeconds = options.WindowSeconds };
            return From(effect);
        }

        /// <summary>Builds an asset with the settings of <paramref name="effect"/>.</summary>
        internal static DspPitchShifterAsset From(DspPitchShifter effect)
        {
            DspPitchShifterAsset asset = CreateInstance<DspPitchShifterAsset>();
            asset._semitones = effect.Semitones;
            asset._windowSeconds = effect.WindowSeconds;
            return asset;
        }

        public override string Describe()
        {
            return $"pitch {_semitones:0.##} st, window {_windowSeconds * 1000f:0.#} ms";
        }

        public override DspEffect CreateEffect()
        {
            return new DspPitchShifter { Semitones = _semitones, WindowSeconds = _windowSeconds };
        }
    }
}
