namespace WallstopStudios.DxAudio
{
    using UnityEngine;

    /// <summary>A 16-step control sequencer source asset.</summary>
    [CreateAssetMenu(fileName = "DspStepSequencer", menuName = "Wallstop Studios/DxAudio/DSP/Sources/Step Sequencer")]
    public sealed class DspStepSequencerAsset : DspSourceAsset
    {
        public string Pattern => _pattern;

        public float MinimumValue => _minimumValue;

        public float MaximumValue => _maximumValue;

        public DspStepSequencerOutputMode OutputMode => _outputMode;

        public int GatePulseFrames => _gatePulseFrames;

        /// <summary>Whether <see cref="Pattern"/> parses as 1 to 16 finite step values.</summary>
        public bool HasValidPattern => DspStepSequencer.TryValidatePattern(_pattern, out _);

        [SerializeField]
        [Tooltip("Up to 16 space-separated step values in [0, 1].")]
        private string _pattern = "1 0 0 0";

        [SerializeField]
        [Tooltip("Scaled output value corresponding to step 0.")]
        private float _minimumValue;

        [SerializeField]
        [Tooltip("Scaled output value corresponding to step 1.")]
        private float _maximumValue = 1f;

        [SerializeField]
        [Tooltip("Which control signal this sequencer outputs (Value, Gate, or StepIndex).")]
        private DspStepSequencerOutputMode _outputMode = DspStepSequencerOutputMode.Gate;

        [Min(1)]
        [SerializeField]
        [Tooltip("Pulse length in frames when OutputMode is Gate.")]
        private int _gatePulseFrames = DspStepSequencer.DefaultGatePulseFrames;

        public static DspStepSequencerAsset Create(
            string pattern = "1 0 0 0",
            DspStepSequencerOutputMode outputMode = DspStepSequencerOutputMode.Gate,
            float minimumValue = 0f,
            float maximumValue = 1f,
            int gatePulseFrames = DspStepSequencer.DefaultGatePulseFrames
        )
        {
            DspStepSequencerAsset asset = CreateInstance<DspStepSequencerAsset>();
            asset._pattern = string.IsNullOrWhiteSpace(pattern) ? "1 0 0 0" : pattern;
            asset._outputMode =
                outputMode == DspStepSequencerOutputMode.Value || outputMode == DspStepSequencerOutputMode.Gate || outputMode == DspStepSequencerOutputMode.StepIndex
                    ? outputMode
                    : DspStepSequencerOutputMode.Gate;
            asset._minimumValue = AudioMath.ClampFinite(minimumValue, DspStepSequencer.MinimumValueBound, DspStepSequencer.MaximumValueBound, 0f);
            asset._maximumValue = AudioMath.ClampFinite(maximumValue, DspStepSequencer.MinimumValueBound, DspStepSequencer.MaximumValueBound, 1f);
            asset._gatePulseFrames =
                gatePulseFrames < 1 ? 1 : (DspStepSequencer.MaximumGatePulseFrames < gatePulseFrames ? DspStepSequencer.MaximumGatePulseFrames : gatePulseFrames);
            return asset;
        }

        public override string Describe()
        {
            return $"step sequencer ({_outputMode}): {_pattern}";
        }

        public override DspSource CreateSource()
        {
            DspStepSequencer sequencer = new()
            {
                MinimumValue = _minimumValue,
                MaximumValue = _maximumValue,
                OutputMode = _outputMode,
                GatePulseFrames = _gatePulseFrames,
            };
            return sequencer.TrySetPattern(_pattern) ? sequencer : null;
        }
    }
}
