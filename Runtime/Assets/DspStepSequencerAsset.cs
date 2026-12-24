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
        private string _pattern = DspStepSequencer.DefaultPattern;

        [SerializeField]
        [Tooltip("Scaled output value corresponding to step 0.")]
        private float _minimumValue;

        [SerializeField]
        [Tooltip("Scaled output value corresponding to step 1.")]
        private float _maximumValue = DspStepSequencer.DefaultMaximumValue;

        [SerializeField]
        [Tooltip("Which control signal this sequencer outputs (Value, Gate, or StepIndex).")]
        private DspStepSequencerOutputMode _outputMode = DspStepSequencer.DefaultOutputMode;

        [Min(1)]
        [SerializeField]
        [Tooltip("Pulse length in frames when OutputMode is Gate.")]
        private int _gatePulseFrames = DspStepSequencer.DefaultGatePulseFrames;

        /// <summary>
        /// Builds a step sequencer asset in code. A value out of range moves to the nearest limit, and an invalid one becomes the default.
        /// The asset keeps a pattern that does not parse, and <see cref="HasValidPattern"/> reports it.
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
            asset._pattern = options.Pattern;
            return asset;
        }

        /// <summary>Builds an asset with the settings of <paramref name="source"/>.</summary>
        internal static DspStepSequencerAsset From(DspStepSequencer source)
        {
            DspStepSequencerAsset asset = CreateInstance<DspStepSequencerAsset>();
            asset._pattern = source.FormatPattern();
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
