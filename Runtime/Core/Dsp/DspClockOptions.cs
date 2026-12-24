namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>What <c>DspClockAsset.Create</c> builds an asset from.</summary>
    /// <remarks>
    /// <see cref="Default"/> and <c>new DspClockOptions()</c> are the same value, with the defaults of <see cref="DspClock"/>.
    /// Set any property, or chain <c>With*</c> methods, which each return a changed copy. A zero that you set replaces the default.
    /// </remarks>
    public struct DspClockOptions : IEquatable<DspClockOptions>
    {
        /// <summary>Options with every default, the same as <c>new DspClockOptions()</c>.</summary>
        public static DspClockOptions Default => new();

        /// <inheritdoc cref="DspClock.Bpm"/>
        public float Bpm
        {
            readonly get => _bpm ?? DspClock.DefaultBpm;
            set => _bpm = value;
        }

        /// <inheritdoc cref="DspClock.SecondsPerPulse"/>
        public float SecondsPerPulse { readonly get; set; }

        /// <inheritdoc cref="DspClock.Division"/>
        public int Division
        {
            readonly get => _division ?? DspClock.DefaultDivision;
            set => _division = value;
        }

        /// <inheritdoc cref="DspClock.PulseWidth"/>
        public float PulseWidth
        {
            readonly get => _pulseWidth ?? DspClock.DefaultPulseWidth;
            set => _pulseWidth = value;
        }

        private float? _bpm;
        private int? _division;
        private float? _pulseWidth;

        public readonly DspClockOptions WithBpm(float bpm)
        {
            DspClockOptions copy = this;
            copy.Bpm = bpm;
            return copy;
        }

        public readonly DspClockOptions WithSecondsPerPulse(float secondsPerPulse)
        {
            DspClockOptions copy = this;
            copy.SecondsPerPulse = secondsPerPulse;
            return copy;
        }

        public readonly DspClockOptions WithDivision(int division)
        {
            DspClockOptions copy = this;
            copy.Division = division;
            return copy;
        }

        public readonly DspClockOptions WithPulseWidth(float pulseWidth)
        {
            DspClockOptions copy = this;
            copy.PulseWidth = pulseWidth;
            return copy;
        }

        public readonly bool Equals(DspClockOptions other)
        {
            return Bpm.Equals(other.Bpm) && SecondsPerPulse.Equals(other.SecondsPerPulse) && Division == other.Division && PulseWidth.Equals(other.PulseWidth);
        }

        public override readonly bool Equals(object obj)
        {
            return obj is DspClockOptions other && Equals(other);
        }

        public override readonly int GetHashCode()
        {
            DxAudioHashCode hash = new();
            hash.Add(Bpm);
            hash.Add(SecondsPerPulse);
            hash.Add(Division);
            hash.Add(PulseWidth);
            return hash.ToHashCode();
        }
    }
}
