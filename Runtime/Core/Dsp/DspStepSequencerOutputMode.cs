namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>Selects which control signal a <see cref="DspStepSequencer"/> writes to its output stream.</summary>
    public enum DspStepSequencerOutputMode
    {
        [Obsolete("DspStepSequencerOutputMode.Unknown is unset. Pick Value, Gate, or StepIndex explicitly.", true)]
        Unknown = 0,

        /// <summary>Holds the active step's scaled value between triggers.</summary>
        Value = 1,

        /// <summary>Emits a gate pulse (1) on each triggered step whose raw value is positive, and 0 otherwise.</summary>
        Gate = 2,

        /// <summary>Outputs the zero-based active step index.</summary>
        StepIndex = 3,
    }
}
