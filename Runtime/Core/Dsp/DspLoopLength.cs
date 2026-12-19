namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>
    /// Declares a graph or module's loop length either musically (<see cref="Bars"/>, <see cref="BeatsPerBar"/>,
    /// <see cref="StepsPerBeat"/>, <see cref="Bpm"/>) or explicitly in seconds (<see cref="LoopSeconds"/>).
    /// </summary>
    [Serializable]
    public struct DspLoopLength : IEquatable<DspLoopLength>
    {
        public const int DefaultBeatsPerBar = 4;
        public const int DefaultStepsPerBeat = 4;
        public const int MaximumBars = 256;
        public const int MaximumBeatsPerBar = 32;
        public const int MaximumStepsPerBeat = 32;
        public const float MinimumLoopSeconds = 0.01f;
        public const float MaximumLoopSeconds = 300f;

        /// <summary>Unset loop length (non-looped graph or module).</summary>
        public static DspLoopLength None => new();

        /// <summary>Whether this declaration specifies a loop length (either bars or explicit seconds).</summary>
        public readonly bool IsLooped => 0 < Bars || 0f < LoopSeconds;

        /// <summary>Whether a musical bar-based loop length is declared.</summary>
        public readonly bool HasMusicalLength => 0 < Bars;

        /// <summary>Whether an explicit duration in seconds is declared.</summary>
        public readonly bool HasExplicitSeconds => 0f < LoopSeconds;

        /// <summary>Effective beats per bar (defaults to 4 when <see cref="BeatsPerBar"/> is 0).</summary>
        public readonly int ResolvedBeatsPerBar => BeatsPerBar == 0 ? DefaultBeatsPerBar : BeatsPerBar;

        /// <summary>Effective steps per beat (defaults to 4 when <see cref="StepsPerBeat"/> is 0).</summary>
        public readonly int ResolvedStepsPerBeat => StepsPerBeat == 0 ? DefaultStepsPerBeat : StepsPerBeat;

        /// <summary>Whether this declaration is internally valid (an unset declaration is always valid).</summary>
        public readonly bool IsValid
        {
            get
            {
                if (Bars < 0 || BeatsPerBar < 0 || StepsPerBeat < 0 || !AudioMath.IsFinite(Bpm) || !AudioMath.IsFinite(LoopSeconds) || LoopSeconds < 0f)
                {
                    return false;
                }

                if (0 < Bars && 0f < LoopSeconds)
                {
                    return false;
                }

                if (0 < Bars)
                {
                    int beats = ResolvedBeatsPerBar;
                    int steps = ResolvedStepsPerBeat;
                    return Bars <= MaximumBars
                        && 1 <= beats
                        && beats <= MaximumBeatsPerBar
                        && 1 <= steps
                        && steps <= MaximumStepsPerBeat
                        && DspClock.MinimumBpm <= Bpm
                        && Bpm <= DspClock.MaximumBpm;
                }

                if (0f < LoopSeconds)
                {
                    return MinimumLoopSeconds <= LoopSeconds && LoopSeconds <= MaximumLoopSeconds;
                }

                return true;
            }
        }

        /// <summary>Number of musical bars in the loop, or 0 when unset.</summary>
        public int Bars;

        /// <summary>Beats per bar (0 defaults to 4 for 4/4 time).</summary>
        public int BeatsPerBar;

        /// <summary>Sequencer steps per beat (0 defaults to 4 for 16th notes).</summary>
        public int StepsPerBeat;

        /// <summary>Tempo in beats per minute when <see cref="Bars"/> is positive.</summary>
        public float Bpm;

        /// <summary>Explicit loop duration in seconds, or 0 when unset.</summary>
        public float LoopSeconds;

        /// <summary>Creates a musical loop length from bar count, tempo, and meter.</summary>
        public static DspLoopLength FromBars(int bars, float bpm, int stepsPerBeat = DefaultStepsPerBeat, int beatsPerBar = DefaultBeatsPerBar)
        {
            return new DspLoopLength
            {
                Bars = bars,
                BeatsPerBar = beatsPerBar,
                StepsPerBeat = stepsPerBeat,
                Bpm = bpm,
                LoopSeconds = 0f,
            };
        }

        /// <summary>Creates an explicit loop length in seconds.</summary>
        public static DspLoopLength FromSeconds(float loopSeconds)
        {
            return new DspLoopLength
            {
                Bars = 0,
                BeatsPerBar = 0,
                StepsPerBeat = 0,
                Bpm = 0f,
                LoopSeconds = loopSeconds,
            };
        }

        /// <summary>
        /// Returns <see langword="true"/> when <paramref name="parent"/>'s loop duration is a positive whole multiple
        /// of <paramref name="child"/>'s loop duration within <paramref name="tolerance"/>.
        /// </summary>
        public static bool IsWholeMultiple(DspLoopLength parent, DspLoopLength child, double tolerance = 1e-4d)
        {
            if (!parent.TryGetDurationSeconds(out double parentSeconds) || !child.TryGetDurationSeconds(out double childSeconds) || childSeconds <= 0d)
            {
                return false;
            }

            double ratio = parentSeconds / childSeconds;
            if (ratio < 1d - tolerance)
            {
                return false;
            }

            double nearest = Math.Round(ratio);
            return 1d <= nearest && Math.Abs(ratio - nearest) <= tolerance;
        }

        /// <summary>Computes the loop duration in seconds when <see cref="IsLooped"/> and <see cref="IsValid"/> are true.</summary>
        public readonly bool TryGetDurationSeconds(out double seconds)
        {
            if (!IsLooped || !IsValid)
            {
                seconds = 0d;
                return false;
            }

            if (0 < Bars)
            {
                double totalBeats = (double)Bars * ResolvedBeatsPerBar;
                seconds = (totalBeats * 60d) / Bpm;
                return 0d < seconds && AudioMath.IsFinite(seconds);
            }

            seconds = LoopSeconds;
            return 0d < seconds && AudioMath.IsFinite(seconds);
        }

        /// <summary>Computes the exact loop frame count at <paramref name="sampleRate"/>.</summary>
        public readonly bool TryGetLoopFrames(int sampleRate, out long frames)
        {
            if (sampleRate <= 0 || !TryGetDurationSeconds(out double seconds))
            {
                frames = 0L;
                return false;
            }

            long computed = AudioMath.RoundToInt64(seconds * sampleRate, 0L, long.MaxValue, MidpointRounding.AwayFromZero);
            if (computed < 1L)
            {
                frames = 0L;
                return false;
            }

            frames = computed;
            return true;
        }

        public bool Equals(DspLoopLength other)
        {
            return Bars == other.Bars && BeatsPerBar == other.BeatsPerBar && StepsPerBeat == other.StepsPerBeat && Bpm.Equals(other.Bpm) && LoopSeconds.Equals(other.LoopSeconds);
        }

        public override bool Equals(object obj)
        {
            return obj is DspLoopLength other && Equals(other);
        }

        public override int GetHashCode()
        {
            DxAudioHashCode hash = new();
            hash.Add(Bars);
            hash.Add(BeatsPerBar);
            hash.Add(StepsPerBeat);
            hash.Add(Bpm);
            hash.Add(LoopSeconds);
            return hash.ToHashCode();
        }
    }
}
