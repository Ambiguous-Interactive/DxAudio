namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>What <c>DspToneBankAsset.Create</c> builds an asset from.</summary>
    /// <remarks>
    /// <see cref="Default"/> and <c>new DspToneBankOptions()</c> are the same value, with the defaults of
    /// <see cref="DspToneBank"/>. Assign any property or chain a fluent <c>With*</c> method, including zero, to
    /// change it. Every <c>With*</c> method returns a modified copy without mutating the source value.
    /// </remarks>
    public struct DspToneBankOptions : IEquatable<DspToneBankOptions>
    {
        /// <summary>Options with every default, the same as <c>new DspToneBankOptions()</c>.</summary>
        public static DspToneBankOptions Default => new();

        /// <summary>The tones to play, which the asset copies. Null plays the default tonic, fifth and ninth. Options compare this array by reference.</summary>
        public DspTone[] Tones
        {
            readonly get => _tones;
            set => _tones = value;
        }

        /// <inheritdoc cref="DspToneBank.Waveform"/>
        public DspWaveform Waveform
        {
            readonly get => _hasWaveform ? _waveform : DspToneBank.DefaultWaveform;
            set
            {
                _waveform = value;
                _hasWaveform = true;
            }
        }

        /// <inheritdoc cref="DspToneBank.BaseFrequencyHz"/>
        public float BaseFrequencyHz
        {
            readonly get => _hasBaseFrequencyHz ? _baseFrequencyHz : DspToneBank.DefaultBaseFrequencyHz;
            set
            {
                _baseFrequencyHz = value;
                _hasBaseFrequencyHz = true;
            }
        }

        /// <inheritdoc cref="DspToneBank.PulseWidth"/>
        public float PulseWidth
        {
            readonly get => _hasPulseWidth ? _pulseWidth : DspPolyBlepOscillator.DefaultPulseWidth;
            set
            {
                _pulseWidth = value;
                _hasPulseWidth = true;
            }
        }

        /// <inheritdoc cref="DspToneBank.Gain"/>
        public float Gain
        {
            readonly get => _hasGain ? _gain : DspToneBank.DefaultGain;
            set
            {
                _gain = value;
                _hasGain = true;
            }
        }

        /// <inheritdoc cref="DspToneBank.DetuneCents"/>
        public float DetuneCents
        {
            readonly get => _detuneCents;
            set => _detuneCents = value;
        }

        /// <inheritdoc cref="DspToneBank.DriftDepth"/>
        public float DriftDepth
        {
            readonly get => _driftDepth;
            set => _driftDepth = value;
        }

        /// <inheritdoc cref="DspToneBank.DriftSeconds"/>
        public float DriftSeconds
        {
            readonly get => _hasDriftSeconds ? _driftSeconds : DspToneBank.DefaultDriftSeconds;
            set
            {
                _driftSeconds = value;
                _hasDriftSeconds = true;
            }
        }

        /// <inheritdoc cref="DspToneBank.StereoWidth"/>
        public float StereoWidth
        {
            readonly get => _stereoWidth;
            set => _stereoWidth = value;
        }

        private DspTone[] _tones;
        private DspWaveform _waveform;
        private float _baseFrequencyHz;
        private float _pulseWidth;
        private float _gain;
        private float _detuneCents;
        private float _driftDepth;
        private float _driftSeconds;
        private float _stereoWidth;
        private bool _hasWaveform;
        private bool _hasBaseFrequencyHz;
        private bool _hasPulseWidth;
        private bool _hasGain;
        private bool _hasDriftSeconds;

        /// <summary>Creates options with <paramref name="tones"/> and default settings.</summary>
        public DspToneBankOptions(DspTone[] tones)
        {
            this = new();
            _tones = tones;
        }

        public readonly DspToneBankOptions WithTones(params DspTone[] tones)
        {
            DspToneBankOptions copy = this;
            copy.Tones = tones;
            return copy;
        }

        public readonly DspToneBankOptions WithWaveform(DspWaveform waveform)
        {
            DspToneBankOptions copy = this;
            copy.Waveform = waveform;
            return copy;
        }

        public readonly DspToneBankOptions WithBaseFrequencyHz(float baseFrequencyHz)
        {
            DspToneBankOptions copy = this;
            copy.BaseFrequencyHz = baseFrequencyHz;
            return copy;
        }

        public readonly DspToneBankOptions WithPulseWidth(float pulseWidth)
        {
            DspToneBankOptions copy = this;
            copy.PulseWidth = pulseWidth;
            return copy;
        }

        public readonly DspToneBankOptions WithGain(float gain)
        {
            DspToneBankOptions copy = this;
            copy.Gain = gain;
            return copy;
        }

        public readonly DspToneBankOptions WithDetuneCents(float detuneCents)
        {
            DspToneBankOptions copy = this;
            copy.DetuneCents = detuneCents;
            return copy;
        }

        public readonly DspToneBankOptions WithDriftDepth(float driftDepth)
        {
            DspToneBankOptions copy = this;
            copy.DriftDepth = driftDepth;
            return copy;
        }

        public readonly DspToneBankOptions WithDriftSeconds(float driftSeconds)
        {
            DspToneBankOptions copy = this;
            copy.DriftSeconds = driftSeconds;
            return copy;
        }

        public readonly DspToneBankOptions WithStereoWidth(float stereoWidth)
        {
            DspToneBankOptions copy = this;
            copy.StereoWidth = stereoWidth;
            return copy;
        }

        public readonly bool Equals(DspToneBankOptions other)
        {
            return ReferenceEquals(Tones, other.Tones)
                && Waveform == other.Waveform
                && BaseFrequencyHz.Equals(other.BaseFrequencyHz)
                && PulseWidth.Equals(other.PulseWidth)
                && Gain.Equals(other.Gain)
                && DetuneCents.Equals(other.DetuneCents)
                && DriftDepth.Equals(other.DriftDepth)
                && DriftSeconds.Equals(other.DriftSeconds)
                && StereoWidth.Equals(other.StereoWidth);
        }

        public override readonly bool Equals(object obj)
        {
            return obj is DspToneBankOptions other && Equals(other);
        }

        public override readonly int GetHashCode()
        {
            DxAudioHashCode hash = new();
            hash.AddReference(Tones);
            hash.Add((int)Waveform);
            hash.Add(BaseFrequencyHz);
            hash.Add(PulseWidth);
            hash.Add(Gain);
            hash.Add(DetuneCents);
            hash.Add(DriftDepth);
            hash.Add(DriftSeconds);
            hash.Add(StereoWidth);
            return hash.ToHashCode();
        }
    }
}
