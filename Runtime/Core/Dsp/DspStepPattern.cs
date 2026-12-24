namespace WallstopStudios.DxAudio
{
    using System;
    using System.Globalization;
    using System.Text;

    /// <summary>1 to <see cref="DspStepSequencer.MaximumSteps"/> steps for a <see cref="DspStepSequencer"/>, each from 0 for a rest to 1 for full level.</summary>
    /// <remarks>
    /// Text converts by itself, as in <c>DspStepPattern kick = "1 0 0.5 0"</c>. The conversion never throws: <see cref="IsValid"/> tells you
    /// whether it worked, and <see cref="Problem"/> why not. Patterns with the same steps are equal, however their text is written.
    /// </remarks>
    public readonly struct DspStepPattern : IEquatable<DspStepPattern>
    {
        private static readonly string NoSteps = DescribeCount(0);

        /// <summary>Whether a sequencer can play this pattern. A pattern made with <c>new()</c> has no steps, so it is not valid.</summary>
        public bool IsValid => Steps != null;

        /// <summary>Why the pattern is not valid, such as the step that is no number. Empty for a valid pattern.</summary>
        public string Problem => IsValid ? string.Empty : _content?.Problem ?? NoSteps;

        /// <summary>Number of steps, or 0 for a pattern that is not valid.</summary>
        public int StepCount => Steps?.Length ?? 0;

        /// <summary>The steps, or null for a pattern that is not valid. Every copy of the pattern shares this array, so never write to it.</summary>
        internal float[] Steps => _content?.Steps;

        private readonly Content _content;

        /// <summary>Creates a pattern from a copy of <paramref name="steps"/>. A step out of range moves to the nearest limit, and every step must be finite.</summary>
        public DspStepPattern(params float[] steps)
        {
            _content = Read(steps ?? Array.Empty<float>(), null);
        }

        private DspStepPattern(Content content)
        {
            _content = content;
        }

        /// <summary>
        /// Creates a pattern of <paramref name="stepCount"/> steps that plays at full level on each step in <paramref name="hits"/> and rests on the others.
        /// The first step is 0, and every hit must be in the pattern.
        /// </summary>
        public static DspStepPattern Hits(int stepCount, params int[] hits)
        {
            if (!IsStepCount(stepCount))
            {
                return new DspStepPattern(new Content(null, null, DescribeCount(stepCount)));
            }

            float[] steps = new float[stepCount];
            foreach (int hit in hits ?? Array.Empty<int>())
            {
                if (hit < 0 || stepCount <= hit)
                {
                    return new DspStepPattern(new Content(null, null, $"Hit {hit} is not one of the steps 0 to {stepCount - 1}."));
                }

                steps[hit] = 1f;
            }

            return new DspStepPattern(new Content(steps, null, null));
        }

        /// <summary>Reads step values that are separated by white space, with a point for decimals.</summary>
        public static implicit operator DspStepPattern(string text)
        {
            string[] words = SplitWords(text ?? string.Empty);
            int count = words.Length;
            float[] steps = new float[count];
            for (int i = 0; i < count; ++i)
            {
                steps[i] = float.TryParse(words[i], NumberStyles.Float, CultureInfo.InvariantCulture, out float step) ? step : float.NaN;
            }

            return new DspStepPattern(Read(steps, text));
        }

        private static Content Read(float[] steps, string text)
        {
            int count = steps.Length;
            if (!IsStepCount(count))
            {
                return new Content(null, text ?? Format(steps), DescribeCount(count));
            }

            float[] copy = new float[count];
            for (int i = 0; i < count; ++i)
            {
                if (!AudioMath.IsFinite(steps[i]))
                {
                    string written = text ?? Format(steps);
                    return new Content(null, written, $"Step {i + 1} of {count}, \"{SplitWords(written)[i]}\", is not a finite number.");
                }

                copy[i] = AudioMath.Clamp01(steps[i]);
            }

            return new Content(copy, text, null);
        }

        private static string[] SplitWords(string text)
        {
            return text.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
        }

        private static string Format(float[] steps)
        {
            StringBuilder text = new();
            foreach (float step in steps)
            {
                text.Append(text.Length == 0 ? string.Empty : " ").Append(step.ToString("G9", CultureInfo.InvariantCulture));
            }

            return text.ToString();
        }

        private static bool IsStepCount(int count)
        {
            return 0 < count && count <= DspStepSequencer.MaximumSteps;
        }

        private static string DescribeCount(int count)
        {
            return $"A pattern has 1 to {DspStepSequencer.MaximumSteps} steps, not {count}.";
        }

        /// <summary>The level of the step at <paramref name="index"/>, where 0 is the first step. A step outside the pattern is 0.</summary>
        public float GetStep(int index)
        {
            return 0 <= index && index < StepCount ? Steps[index] : 0f;
        }

        public bool Equals(DspStepPattern other)
        {
            int count = StepCount;
            if (count != other.StepCount)
            {
                return false;
            }

            for (int i = 0; i < count; ++i)
            {
                if (!GetStep(i).Equals(other.GetStep(i)))
                {
                    return false;
                }
            }

            return IsValid || (string.Equals(Problem, other.Problem, StringComparison.Ordinal) && string.Equals(ToString(), other.ToString(), StringComparison.Ordinal));
        }

        public override bool Equals(object obj)
        {
            return obj is DspStepPattern other && Equals(other);
        }

        public override int GetHashCode()
        {
            DxAudioHashCode hash = new();
            hash.Add(Problem);
            int count = StepCount;
            for (int i = 0; i < count; ++i)
            {
                hash.Add(GetStep(i));
            }

            return hash.ToHashCode();
        }

        /// <summary>The text that the pattern was made from, or else its numbers as text. Both convert back to an equal pattern. Empty for <see cref="Hits"/> that do not fit.</summary>
        public override string ToString()
        {
            return _content?.Text ?? (IsValid ? Format(Steps) : string.Empty);
        }

        /// <summary>What every copy of one pattern shares, so that passing a pattern costs no more than a reference.</summary>
        private sealed class Content
        {
            public readonly float[] Steps;
            public readonly string Text;
            public readonly string Problem;

            public Content(float[] steps, string text, string problem)
            {
                Steps = steps;
                Text = text;
                Problem = problem;
            }
        }
    }
}
