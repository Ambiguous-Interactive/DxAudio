namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>
    /// Control-rate pitch quantizer that snaps an input pitch in semitones relative to <see cref="BaseSemitones"/>
    /// onto the nearest note in a repeating 12-semitone scale.
    /// </summary>
    public sealed class DspQuantizer : DspSource
    {
        public const int MaximumScaleNotes = 24;
        public const float MinimumSemitones = -128f;
        public const float MaximumSemitones = 128f;

        private const float OctaveSemitones = 12f;

        public override string DisplayName => "Quantizer";

        public override DspPortKind OutputKind => DspPortKind.Control;

        /// <summary>Input pitch in semitones.</summary>
        public float InputSemitones
        {
            get => _inputSemitones;
            set => _inputSemitones = AudioMath.ClampFinite(value, MinimumSemitones, MaximumSemitones, 0f);
        }

        /// <summary>Reference root pitch in semitones.</summary>
        public float BaseSemitones
        {
            get => _baseSemitones;
            set => _baseSemitones = AudioMath.ClampFinite(value, MinimumSemitones, MaximumSemitones, 0f);
        }

        /// <summary>Number of configured notes in the scale.</summary>
        public int ScaleCount => _scaleCount;

        /// <summary>Most recently quantized pitch in semitones.</summary>
        public float QuantizedSemitones => QuantizeSemitones(_inputSemitones, _scale, _scaleCount, _baseSemitones);

        private readonly float[] _scale = new float[MaximumScaleNotes];
        private int _scaleCount;
        private float _inputSemitones;
        private float _baseSemitones;
        private int _channels;

        public DspQuantizer()
        {
            // Default to major scale degrees: C D E F G A B.
            _scale[0] = 0f;
            _scale[1] = 2f;
            _scale[2] = 4f;
            _scale[3] = 5f;
            _scale[4] = 7f;
            _scale[5] = 9f;
            _scale[6] = 11f;
            _scaleCount = 7;

            RegisterParameter(
                new DspParameterDescriptor("input", "Input Semitones", MinimumSemitones, MaximumSemitones, 0f, DspParameterUnit.None, DspPortKind.Control),
                () => _inputSemitones,
                value => InputSemitones = value
            );
            RegisterParameter(
                new DspParameterDescriptor("baseSemitones", "Base Semitones", MinimumSemitones, MaximumSemitones, 0f, DspParameterUnit.None, DspPortKind.Control),
                () => _baseSemitones,
                value => BaseSemitones = value
            );
        }

        /// <summary>Snaps <paramref name="semitones"/> to the nearest scale degree relative to <paramref name="baseSemitones"/> without allocating.</summary>
        public static float QuantizeSemitones(float semitones, float[] scaleSemitones, int count, float baseSemitones = 0f)
        {
            if (!AudioMath.IsFinite(semitones) || !AudioMath.IsFinite(baseSemitones) || scaleSemitones == null || count <= 0 || scaleSemitones.Length < count)
            {
                return AudioMath.IsFinite(semitones) ? semitones : 0f;
            }

            double relative = (double)semitones - baseSemitones;
            double octave = Math.Floor(relative / OctaveSemitones);
            double inOctave = relative - (octave * OctaveSemitones);

            double bestCandidate = inOctave;
            double bestDistance = double.PositiveInfinity;
            bool found = false;

            for (int i = 0; i < count; ++i)
            {
                float raw = scaleSemitones[i];
                if (!AudioMath.IsFinite(raw))
                {
                    continue;
                }

                double wrapped = WrapOctave(raw);
                EvaluateCandidate(wrapped - OctaveSemitones, inOctave, ref bestCandidate, ref bestDistance, ref found);
                EvaluateCandidate(wrapped, inOctave, ref bestCandidate, ref bestDistance, ref found);
                EvaluateCandidate(wrapped + OctaveSemitones, inOctave, ref bestCandidate, ref bestDistance, ref found);
            }

            if (!found)
            {
                return semitones;
            }

            return (float)(baseSemitones + (octave * OctaveSemitones) + bestCandidate);
        }

        private static double WrapOctave(double value)
        {
            double mod = value % OctaveSemitones;
            return mod < 0d ? mod + OctaveSemitones : mod;
        }

        private static void EvaluateCandidate(double candidate, double target, ref double bestCandidate, ref double bestDistance, ref bool found)
        {
            double distance = Math.Abs(candidate - target);
            if (!found || distance < bestDistance)
            {
                bestDistance = distance;
                bestCandidate = candidate;
                found = true;
            }
        }

        /// <summary>Configures the repeating 12-semitone scale note list without allocating.</summary>
        public bool TrySetScale(float[] scaleSemitones, int count)
        {
            if (scaleSemitones == null || count <= 0 || MaximumScaleNotes < count || scaleSemitones.Length < count)
            {
                return false;
            }

            for (int i = 0; i < count; ++i)
            {
                if (!AudioMath.IsFinite(scaleSemitones[i]))
                {
                    return false;
                }
            }

            for (int i = 0; i < count; ++i)
            {
                _scale[i] = (float)WrapOctave(scaleSemitones[i]);
            }

            _scaleCount = count;
            return true;
        }

        public override void Process(float[] buffer, int offset, int count, int channels)
        {
            if (buffer == null || channels <= 0 || channels != _channels || offset < 0 || count <= 0 || count % channels != 0 || buffer.Length - count < offset)
            {
                return;
            }

            float quantized = QuantizeSemitones(_inputSemitones, _scale, _scaleCount, _baseSemitones);
            int frames = count / channels;
            for (int frame = 0; frame < frames; ++frame)
            {
                int frameStart = offset + (frame * channels);
                for (int ch = 0; ch < channels; ++ch)
                {
                    buffer[frameStart + ch] = quantized;
                }
            }
        }

        protected override void PrepareCore(int sampleRate, int maxBlockSize, int channels)
        {
            _channels = channels;
        }

        internal float GetScaleNote(int index)
        {
            return 0 <= index && index < _scaleCount ? _scale[index] : 0f;
        }
    }
}
