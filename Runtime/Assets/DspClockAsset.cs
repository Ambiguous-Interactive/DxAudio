namespace WallstopStudios.DxAudio
{
    using UnityEngine;

    /// <summary>A sample-accurate control clock source asset.</summary>
    [CreateAssetMenu(fileName = "DspClock", menuName = "Wallstop Studios/DxAudio/DSP/Sources/Clock")]
    public sealed class DspClockAsset : DspSourceAsset
    {
        public float Bpm => _bpm;

        public float SecondsPerPulse => _secondsPerPulse;

        public int Division => _division;

        public float PulseWidth => _pulseWidth;

        [Range(DspClock.MinimumBpm, DspClock.MaximumBpm)]
        [SerializeField]
        [Tooltip("Tempo in beats per minute.")]
        private float _bpm = DspClock.DefaultBpm;

        [Range(DspClock.MinimumSecondsPerPulse, DspClock.MaximumSecondsPerPulse)]
        [SerializeField]
        [Tooltip("Optional fixed pulse interval in seconds; zero derives interval from BPM and division.")]
        private float _secondsPerPulse;

        [Range(DspClock.MinimumDivision, DspClock.MaximumDivision)]
        [SerializeField]
        [Tooltip("Pulses per beat (snapped to powers of two: 1, 2, 4, 8, 16, 32).")]
        private int _division = DspClock.DefaultDivision;

        [Range(DspClock.MinimumPulseWidth, DspClock.MaximumPulseWidth)]
        [SerializeField]
        [Tooltip("Gate high duration as a fraction of the tick interval.")]
        private float _pulseWidth = DspClock.DefaultPulseWidth;

        /// <summary>Builds a clock asset in code. A value out of range moves to the nearest limit, and an invalid one becomes the default.</summary>
        public static DspClockAsset Create(in DspClockOptions options)
        {
            // The source owns the ranges, so its setters apply them.
            DspClock source = new()
            {
                Bpm = options.Bpm,
                SecondsPerPulse = options.SecondsPerPulse,
                Division = options.Division,
                PulseWidth = options.PulseWidth,
            };
            return From(source);
        }

        /// <summary>Builds an asset with the settings of <paramref name="source"/>.</summary>
        internal static DspClockAsset From(DspClock source)
        {
            DspClockAsset asset = CreateInstance<DspClockAsset>();
            asset._bpm = source.Bpm;
            asset._secondsPerPulse = source.SecondsPerPulse;
            asset._division = source.Division;
            asset._pulseWidth = source.PulseWidth;
            return asset;
        }

        public override string Describe()
        {
            return 0f < _secondsPerPulse ? $"clock {_secondsPerPulse:0.###} s/pulse" : $"clock {_bpm:0.#} BPM, div {DspClock.SnapDivision(_division)}";
        }

        public override DspSource CreateSource()
        {
            return new DspClock
            {
                Bpm = _bpm,
                SecondsPerPulse = _secondsPerPulse,
                Division = _division,
                PulseWidth = _pulseWidth,
            };
        }
    }
}
