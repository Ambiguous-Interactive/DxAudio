namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>The periodic waveform shape a <see cref="DspPolyBlepOscillator"/> generates.</summary>
    public enum DspWaveform
    {
        [Obsolete("An oscillator must declare its waveform; Unknown is the value an unset field holds.", true)]
        Unknown = 0,

        /// <summary>Band-limited sawtooth wave.</summary>
        Saw = 1,

        /// <summary>Band-limited 50% duty-cycle square wave.</summary>
        Square = 2,

        /// <summary>Band-limited triangle wave.</summary>
        Triangle = 3,

        /// <summary>Band-limited variable-duty-cycle pulse wave, DC-compensated.</summary>
        Pulse = 4,

        /// <summary>Pure sine wave: one partial, with no harmonics and no latency.</summary>
        Sine = 5,
    }
}
