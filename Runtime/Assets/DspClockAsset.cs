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

        public static DspClockAsset Create(
            float bpm = DspClock.DefaultBpm,
            int division = DspClock.DefaultDivision,
            float pulseWidth = DspClock.DefaultPulseWidth,
            float secondsPerPulse = 0f
        )
        {
            DspClockAsset asset = CreateInstance<DspClockAsset>();
            asset._bpm = AudioMath.ClampFinite(bpm, DspClock.MinimumBpm, DspClock.MaximumBpm, DspClock.DefaultBpm);
            asset._division = DspClock.SnapDivision(division);
            asset._pulseWidth = AudioMath.ClampFinite(pulseWidth, DspClock.MinimumPulseWidth, DspClock.MaximumPulseWidth, DspClock.DefaultPulseWidth);
            asset._secondsPerPulse = AudioMath.ClampFinite(secondsPerPulse, DspClock.MinimumSecondsPerPulse, DspClock.MaximumSecondsPerPulse, 0f);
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
