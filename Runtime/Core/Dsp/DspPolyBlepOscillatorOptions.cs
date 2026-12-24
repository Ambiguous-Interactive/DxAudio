namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>What <c>DspPolyBlepOscillatorAsset.Create</c> builds an asset from.</summary>
    /// <remarks>
    /// <see cref="Default"/> and <c>new DspPolyBlepOscillatorOptions()</c> are the same value, with the defaults of <see cref="DspPolyBlepOscillator"/>.
    /// Set any property, or chain <c>With*</c> methods, which each return a changed copy. A zero that you set replaces the default.
    /// </remarks>
    public struct DspPolyBlepOscillatorOptions : IEquatable<DspPolyBlepOscillatorOptions>
    {
        /// <summary>Options with every default, the same as <c>new DspPolyBlepOscillatorOptions()</c>.</summary>
        public static DspPolyBlepOscillatorOptions Default => new();

        /// <inheritdoc cref="DspPolyBlepOscillator.Waveform"/>
        public DspWaveform Waveform
        {
            readonly get => _waveform ?? DspPolyBlepOscillator.DefaultWaveform;
            set => _waveform = value;
        }

        /// <inheritdoc cref="DspPolyBlepOscillator.FrequencyHz"/>
        public float FrequencyHz
        {
            readonly get => _frequencyHz ?? DspPolyBlepOscillator.DefaultFrequencyHz;
            set => _frequencyHz = value;
        }

        /// <inheritdoc cref="DspPolyBlepOscillator.PulseWidth"/>
        public float PulseWidth
        {
            readonly get => _pulseWidth ?? DspPolyBlepOscillator.DefaultPulseWidth;
            set => _pulseWidth = value;
        }

        /// <inheritdoc cref="DspPolyBlepOscillator.Gain"/>
        public float Gain
        {
            readonly get => _gain ?? DspPolyBlepOscillator.DefaultGain;
            set => _gain = value;
        }

        private DspWaveform? _waveform;
        private float? _frequencyHz;
        private float? _pulseWidth;
        private float? _gain;

        public readonly DspPolyBlepOscillatorOptions WithWaveform(DspWaveform waveform)
        {
            DspPolyBlepOscillatorOptions copy = this;
            copy.Waveform = waveform;
            return copy;
        }

        public readonly DspPolyBlepOscillatorOptions WithFrequencyHz(float frequencyHz)
        {
            DspPolyBlepOscillatorOptions copy = this;
            copy.FrequencyHz = frequencyHz;
            return copy;
        }

        public readonly DspPolyBlepOscillatorOptions WithPulseWidth(float pulseWidth)
        {
            DspPolyBlepOscillatorOptions copy = this;
            copy.PulseWidth = pulseWidth;
            return copy;
        }

        public readonly DspPolyBlepOscillatorOptions WithGain(float gain)
        {
            DspPolyBlepOscillatorOptions copy = this;
            copy.Gain = gain;
            return copy;
        }

        public readonly bool Equals(DspPolyBlepOscillatorOptions other)
        {
            return Waveform == other.Waveform && FrequencyHz.Equals(other.FrequencyHz) && PulseWidth.Equals(other.PulseWidth) && Gain.Equals(other.Gain);
        }

        public override readonly bool Equals(object obj)
        {
            return obj is DspPolyBlepOscillatorOptions other && Equals(other);
        }

        public override readonly int GetHashCode()
        {
            DxAudioHashCode hash = new();
            hash.Add((int)Waveform);
            hash.Add(FrequencyHz);
            hash.Add(PulseWidth);
            hash.Add(Gain);
            return hash.ToHashCode();
        }
    }
}
