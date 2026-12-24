namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>What <see cref="DspLoopRenderer.TryCreateDrumPatternModule"/> builds a drum loop from.</summary>
    /// <remarks>
    /// <see cref="Default"/> and <c>new DspDrumPatternOptions()</c> are the same value: one bar of a steady beat at 120 BPM.
    /// Set any property, or chain <c>With*</c> methods, which each return a changed copy. A zero that you set replaces the default.
    /// </remarks>
    public struct DspDrumPatternOptions : IEquatable<DspDrumPatternOptions>
    {
        /// <summary>Options with every default, the same as <c>new DspDrumPatternOptions()</c>.</summary>
        public static DspDrumPatternOptions Default => new();

        private static readonly DspStepPattern DefaultKickPattern = DspStepPattern.Hits(16, 0, 4, 8, 12);
        private static readonly DspStepPattern DefaultSnarePattern = DspStepPattern.Hits(16, 4, 12);
        private static readonly DspStepPattern DefaultHatPattern = DspStepPattern.Hits(16, 0, 2, 4, 6, 8, 10, 12, 14);

        /// <inheritdoc cref="DspClock.Bpm"/>
        public float Bpm
        {
            readonly get => _bpm ?? DspClock.DefaultBpm;
            set => _bpm = value;
        }

        /// <summary>Length of the loop in bars of four beats, from 1 to <see cref="DspLoopLength.MaximumBars"/>. Every pattern must repeat evenly in it. The default is 1.</summary>
        public int Bars
        {
            readonly get => _bars ?? 1;
            set => _bars = value;
        }

        /// <summary>Pattern steps in each beat: 1, 2, 4, 8, 16 or 32. Another number becomes the nearest of these. The default is 4, and the default patterns are one bar long at 4.</summary>
        public int StepsPerBeat
        {
            readonly get => _stepsPerBeat ?? DspClock.DefaultDivision;
            set => _stepsPerBeat = value;
        }

        /// <summary>Steps of the kick drum, by default a hit on every fourth of 16 steps, which is each beat at 4 steps per beat.</summary>
        public DspStepPattern KickPattern
        {
            readonly get => _kickPattern ?? DefaultKickPattern;
            set => _kickPattern = value;
        }

        /// <summary>Steps of the snare drum, by default a hit on the second and fourth beats at 4 steps per beat.</summary>
        public DspStepPattern SnarePattern
        {
            readonly get => _snarePattern ?? DefaultSnarePattern;
            set => _snarePattern = value;
        }

        /// <summary>Steps of the hi-hat, by default a hit on every second of 16 steps.</summary>
        public DspStepPattern HatPattern
        {
            readonly get => _hatPattern ?? DefaultHatPattern;
            set => _hatPattern = value;
        }

        /// <summary>Chance from 0 to 1 that each hi-hat hit plays. The default is 1.</summary>
        public float HatChanceProbability
        {
            readonly get => _hatChanceProbability ?? 1f;
            set => _hatChanceProbability = value;
        }

        /// <summary>Level from 0 to 1 of a short reverb on all three drums. The default 0 leaves the reverb out.</summary>
        public float ReverbMix { readonly get; set; }

        /// <summary>Whether to leave out the noise of the kick and snare, so that every pass of the loop is the same.</summary>
        public bool DeterministicDrums { readonly get; set; }

        private float? _bpm;
        private int? _bars;
        private int? _stepsPerBeat;
        private DspStepPattern? _kickPattern;
        private DspStepPattern? _snarePattern;
        private DspStepPattern? _hatPattern;
        private float? _hatChanceProbability;

        public readonly DspDrumPatternOptions WithBpm(float bpm)
        {
            DspDrumPatternOptions copy = this;
            copy.Bpm = bpm;
            return copy;
        }

        public readonly DspDrumPatternOptions WithBars(int bars)
        {
            DspDrumPatternOptions copy = this;
            copy.Bars = bars;
            return copy;
        }

        public readonly DspDrumPatternOptions WithStepsPerBeat(int stepsPerBeat)
        {
            DspDrumPatternOptions copy = this;
            copy.StepsPerBeat = stepsPerBeat;
            return copy;
        }

        public readonly DspDrumPatternOptions WithKickPattern(DspStepPattern kickPattern)
        {
            DspDrumPatternOptions copy = this;
            copy.KickPattern = kickPattern;
            return copy;
        }

        public readonly DspDrumPatternOptions WithSnarePattern(DspStepPattern snarePattern)
        {
            DspDrumPatternOptions copy = this;
            copy.SnarePattern = snarePattern;
            return copy;
        }

        public readonly DspDrumPatternOptions WithHatPattern(DspStepPattern hatPattern)
        {
            DspDrumPatternOptions copy = this;
            copy.HatPattern = hatPattern;
            return copy;
        }

        public readonly DspDrumPatternOptions WithHatChanceProbability(float hatChanceProbability)
        {
            DspDrumPatternOptions copy = this;
            copy.HatChanceProbability = hatChanceProbability;
            return copy;
        }

        public readonly DspDrumPatternOptions WithReverbMix(float reverbMix)
        {
            DspDrumPatternOptions copy = this;
            copy.ReverbMix = reverbMix;
            return copy;
        }

        public readonly DspDrumPatternOptions WithDeterministicDrums(bool deterministicDrums = true)
        {
            DspDrumPatternOptions copy = this;
            copy.DeterministicDrums = deterministicDrums;
            return copy;
        }

        public readonly bool Equals(DspDrumPatternOptions other)
        {
            return Bpm.Equals(other.Bpm)
                && Bars == other.Bars
                && StepsPerBeat == other.StepsPerBeat
                && KickPattern.Equals(other.KickPattern)
                && SnarePattern.Equals(other.SnarePattern)
                && HatPattern.Equals(other.HatPattern)
                && HatChanceProbability.Equals(other.HatChanceProbability)
                && ReverbMix.Equals(other.ReverbMix)
                && DeterministicDrums == other.DeterministicDrums;
        }

        public override readonly bool Equals(object obj)
        {
            return obj is DspDrumPatternOptions other && Equals(other);
        }

        public override readonly int GetHashCode()
        {
            DxAudioHashCode hash = new();
            hash.Add(Bpm);
            hash.Add(Bars);
            hash.Add(StepsPerBeat);
            hash.Add(KickPattern.GetHashCode());
            hash.Add(SnarePattern.GetHashCode());
            hash.Add(HatPattern.GetHashCode());
            hash.Add(HatChanceProbability);
            hash.Add(ReverbMix);
            hash.Add(DeterministicDrums);
            return hash.ToHashCode();
        }
    }
}
