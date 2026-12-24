namespace WallstopStudios.DxAudio
{
    using UnityEngine;

    /// <summary>A 16-step control sequencer source asset.</summary>
    [CreateAssetMenu(fileName = "DspStepSequencer", menuName = "Wallstop Studios/DxAudio/DSP/Sources/Step Sequencer")]
    public sealed class DspStepSequencerAsset : DspSourceAsset
    {
        /// <summary>What is wrong with the <see cref="Pattern"/>, or empty when it can play.</summary>
        public override string Problem => Pattern.Problem;

        /// <summary>The steps in the asset, which each read converts from text.</summary>
        public DspStepPattern Pattern => _pattern;

        public float MinimumValue => _minimumValue;

        public float MaximumValue => _maximumValue;

        public DspStepSequencerOutputMode OutputMode => _outputMode;

        public int GatePulseFrames => _gatePulseFrames;

        [SerializeField]
        [Tooltip("Up to 16 space-separated step values in [0, 1].")]
        private string _pattern = DspStepSequencer.DefaultPattern.ToString();

        [SerializeField]
        [Tooltip("Scaled output value corresponding to step 0.")]
        private float _minimumValue;

        [SerializeField]
        [Tooltip("Scaled output value corresponding to step 1.")]
        private float _maximumValue = DspStepSequencer.DefaultMaximumValue;

        [SerializeField]
        [Tooltip("Which control signal this sequencer outputs (Value, Gate, or StepIndex).")]
        private DspStepSequencerOutputMode _outputMode = DspStepSequencer.DefaultOutputMode;

        [Range(1, DspStepSequencer.MaximumGatePulseFrames)]
        [SerializeField]
        [Tooltip("Pulse length in frames when OutputMode is Gate.")]
        private int _gatePulseFrames = DspStepSequencer.DefaultGatePulseFrames;

        /// <summary>
        /// Builds a step sequencer asset in code. A value out of range moves to the nearest limit, and an invalid one becomes the default.
        /// The asset saves the pattern as text, also when it is not valid, and <see cref="Problem"/> says why. <see cref="DspStepPattern.Hits"/> that
        /// do not fit have no text, so check the <see cref="DspStepPattern.Problem"/> of the pattern first.
        /// </summary>
        public static DspStepSequencerAsset Create(in DspStepSequencerOptions options)
        {
            // The source owns the ranges, so its setters apply them.
            DspStepSequencer source = new()
            {
                MinimumValue = options.MinimumValue,
                MaximumValue = options.MaximumValue,
                OutputMode = options.OutputMode,
                GatePulseFrames = options.GatePulseFrames,
            };
            DspStepSequencerAsset asset = From(source);
            asset._pattern = options.Pattern.ToString();
            return asset;
        }

        /// <summary>Builds an asset with the settings of <paramref name="source"/>.</summary>
        internal static DspStepSequencerAsset From(DspStepSequencer source)
        {
            DspStepSequencerAsset asset = CreateInstance<DspStepSequencerAsset>();
            asset._pattern = source.CopyPattern().ToString();
            asset._minimumValue = source.MinimumValue;
            asset._maximumValue = source.MaximumValue;
            asset._outputMode = source.OutputMode;
            asset._gatePulseFrames = source.GatePulseFrames;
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
