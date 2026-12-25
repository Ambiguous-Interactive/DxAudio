namespace WallstopStudios.DxAudio
{
    using System;
    using System.Globalization;
    using System.Text;

    /// <summary>The notes that a pitch may land on: up to <see cref="MaximumNotes"/> of them, in semitones above a root, which repeat in every octave.</summary>
    /// <remarks>
    /// A scale made with <c>new()</c> has no notes and allows every pitch. A note outside the octave moves into it, and notes closer than
    /// 0.001 semitones are one note, so scales with the same notes are equal in any order.
    /// </remarks>
    public readonly struct DspScale : IEquatable<DspScale>
    {
        /// <summary>The most notes that a scale can have.</summary>
        public const int MaximumNotes = 24;

        // These are doubles, because a float loses a part of most notes an octave away, and how much depends on the runtime.
        private const double OctaveSemitones = 12d;
        private const double SameNoteSemitones = 0.001d;

        /// <summary>All 12 semitones.</summary>
        public static DspScale Chromatic { get; } = new(0f, 1f, 2f, 3f, 4f, 5f, 6f, 7f, 8f, 9f, 10f, 11f);

        /// <summary>The major scale: C D E F G A B from a root of C.</summary>
        public static DspScale Major { get; } = new(0f, 2f, 4f, 5f, 7f, 9f, 11f);

        /// <summary>The natural minor scale: A B C D E F G from a root of A.</summary>
        public static DspScale Minor { get; } = new(0f, 2f, 3f, 5f, 7f, 8f, 10f);

        /// <summary>The major pentatonic scale, whose notes go together in any order: C D E G A from a root of C.</summary>
        public static DspScale MajorPentatonic { get; } = new(0f, 2f, 4f, 7f, 9f);

        /// <summary>The minor pentatonic scale, whose notes go together in any order: A C D E G from a root of A.</summary>
        public static DspScale MinorPentatonic { get; } = new(0f, 3f, 5f, 7f, 10f);

        /// <summary>Whether a source can use this scale. A scale with no notes is valid.</summary>
        public bool IsValid => _content?.Problem == null;

        /// <summary>Why the scale is not valid, such as the note that is no number. Empty for a valid scale.</summary>
        public string Problem => _content?.Problem ?? string.Empty;

        /// <summary>Number of different notes in one octave, or 0 for a scale that is not valid.</summary>
        public int NoteCount => IsValid ? Notes.Length : 0;

        /// <summary>The notes in rising order, or the numbers as written when they are not valid. Every copy of the scale shares this array, so never write to it.</summary>
        private float[] Notes => _content?.Notes ?? Array.Empty<float>();

        private readonly Content _content;

        /// <summary>Creates a scale from up to <see cref="MaximumNotes"/> finite notes, in semitones above the root. It never throws: see <see cref="Problem"/>.</summary>
        public DspScale(params float[] semitones)
        {
            float[] written = semitones ?? Array.Empty<float>();
            string problem = FindProblem(written);
            _content = new Content(problem == null ? Normalize(written) : (float[])written.Clone(), problem);
        }

        private static string FindProblem(float[] semitones)
        {
            int count = semitones.Length;
            if (MaximumNotes < count)
            {
                return $"A scale has up to {MaximumNotes} notes, not {count}.";
            }

            for (int i = 0; i < count; ++i)
            {
                if (!AudioMath.IsFinite(semitones[i]))
                {
                    return $"Note {i + 1} of {count}, {semitones[i].ToString(CultureInfo.InvariantCulture)}, is not a finite number.";
                }
            }

            return null;
        }

        private static float[] Normalize(float[] semitones)
        {
            int written = semitones.Length;
            float[] notes = new float[written];
            for (int i = 0; i < written; ++i)
            {
                double wrapped = semitones[i] % OctaveSemitones;
                wrapped = wrapped < 0d ? wrapped + OctaveSemitones : wrapped;

                // A note just under the octave is the root of the next one, and a negative zero is a zero.
                notes[i] = SameNoteSemitones <= wrapped && wrapped <= OctaveSemitones - SameNoteSemitones ? (float)wrapped : 0f;
            }

            Array.Sort(notes);
            int count = 0;
            foreach (float note in notes)
            {
                if (count == 0 || SameNoteSemitones <= note - (double)notes[count - 1])
                {
                    notes[count++] = note;
                }
            }

            Array.Resize(ref notes, count);
            return notes;
        }

        /// <summary>The note at <paramref name="index"/> in rising order, from 0 to under 12 semitones above the root. A note outside the scale is 0.</summary>
        public float GetNote(int index)
        {
            return 0 <= index && index < NoteCount ? Notes[index] : 0f;
        }

        /// <summary>
        /// Moves a pitch to the nearest note of the scale whose root is <paramref name="rootSemitones"/>, or to the lower one when two are as near.
        /// A scale with no notes keeps the pitch, and a pitch that is not finite becomes 0.
        /// </summary>
        public float Quantize(float semitones, float rootSemitones = 0f)
        {
            float[] notes = Notes;
            int count = NoteCount;
            if (count == 0 || !AudioMath.IsFinite(semitones) || !AudioMath.IsFinite(rootSemitones))
            {
                return AudioMath.IsFinite(semitones) ? semitones : 0f;
            }

            // The root in the first octave has the same notes, and a root far away would leave no digits for the pitch.
            double root = rootSemitones % OctaveSemitones;
            double aboveRoot = semitones - root;
            double octave = Math.Floor(aboveRoot / OctaveSemitones) * OctaveSemitones;
            double target = aboveRoot - octave;

            // The nearest note can also be the last one of the octave below or the first one of the octave above.
            double nearest = notes[count - 1] - OctaveSemitones;
            for (int i = 0; i <= count; ++i)
            {
                double note = i < count ? notes[i] : notes[0] + OctaveSemitones;
                if (Math.Abs(note - target) < Math.Abs(nearest - target))
                {
                    nearest = note;
                }
            }

            return (float)(root + octave + nearest);
        }

        public bool Equals(DspScale other)
        {
            // The notes alone decide whether a scale is valid, and why not.
            float[] notes = Notes;
            float[] otherNotes = other.Notes;
            int count = notes.Length;
            if (count != otherNotes.Length)
            {
                return false;
            }

            for (int i = 0; i < count; ++i)
            {
                if (!notes[i].Equals(otherNotes[i]))
                {
                    return false;
                }
            }

            return true;
        }

        public override bool Equals(object obj)
        {
            return obj is DspScale other && Equals(other);
        }

        public override int GetHashCode()
        {
            DxAudioHashCode hash = new();
            foreach (float note in Notes)
            {
                hash.Add(note);
            }

            return hash.ToHashCode();
        }

        /// <summary>The notes in rising order, separated by spaces, or the numbers as written when they are not valid.</summary>
        public override string ToString()
        {
            StringBuilder text = new();
            foreach (float note in Notes)
            {
                text.Append(text.Length == 0 ? string.Empty : " ").Append(note.ToString("G9", CultureInfo.InvariantCulture));
            }

            return text.ToString();
        }

        /// <summary>
        /// Picks one of the notes that are within <paramref name="spread"/> semitones of the root and from <paramref name="lowest"/> to <paramref name="highest"/>.
        /// Each is as likely as the others for a <paramref name="draw"/> that is uniform from 0 to under 1. When the spread holds none of them, it is the one nearest to the root.
        /// </summary>
        internal float Pick(double lowest, double highest, double spread, double draw)
        {
            // Rounding must not lose a note that is exactly at the end of the spread.
            double reach = spread + (SameNoteSemitones / 2d);
            double from = Math.Max(lowest, -reach);
            double to = Math.Min(highest, reach);
            int count = FindNote(from, to, -1, out float note);
            if (count == 0)
            {
                // Limits less than an octave apart, at a sample rate under 90 Hz, can hold no note. The root then stands in for one.
                FindNote(lowest, highest, -1, out note);
                return note;
            }

            FindNote(from, to, AudioMath.TruncateToInt(draw * count, 0, count - 1), out note);
            return note;
        }

        /// <summary>The notes as an asset saves them, which are the numbers as written when the scale is not valid.</summary>
        internal float[] CopyNotes()
        {
            return (float[])Notes.Clone();
        }

        /// <summary>
        /// Finds the note at <paramref name="index"/> of those in the range, in rising order, and returns how many it passed.
        /// An index of -1 counts them all and finds the one nearest to the root, or 0 when there is none.
        /// </summary>
        private int FindNote(double lowest, double highest, int index, out float found)
        {
            int passed = 0;
            float nearest = 0f;
            for (double octave = Math.Floor(lowest / OctaveSemitones) * OctaveSemitones; octave <= highest; octave += OctaveSemitones)
            {
                foreach (float semitones in Notes)
                {
                    double note = octave + semitones;
                    if (note < lowest || highest < note)
                    {
                        continue;
                    }

                    if (passed == index)
                    {
                        found = (float)note;
                        return passed;
                    }

                    nearest = passed == 0 || Math.Abs(note) < Math.Abs(nearest) ? (float)note : nearest;
                    ++passed;
                }
            }

            found = nearest;
            return passed;
        }

        /// <summary>What every copy of one scale shares, so that passing a scale costs no more than a reference.</summary>
        private sealed class Content
        {
            public readonly float[] Notes;
            public readonly string Problem;

            public Content(float[] notes, string problem)
            {
                Notes = notes;
                Problem = problem;
            }
        }
    }
}
