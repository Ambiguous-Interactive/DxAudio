namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>Drives a signal into a wave shaper and then a tone control, the way a distortion pedal does.</summary>
    /// <remarks>
    /// A hyperbolic tangent is the shape: gentle near zero, hard against one, and smooth everywhere, so the
    /// rounding it adds is not the fizz of a hard clip. Drive is pre-gain into that curve, so more drive means
    /// more of the signal sits in the bend.
    ///
    /// Tone is a one-pole low-pass after the shaper, because the harmonics drive adds land on top of the sound
    /// and a bright top is what makes distortion sound like a broken speaker rather than a loud guitar.
    /// </remarks>
    public sealed class DspDistortion : DspEffect
    {
        /// <summary>A cutoff at the top of hearing, which passes the shaper's top through.</summary>
        public const float OpenToneHz = 20_000f;

        internal const float DefaultDrive = 1f;
        internal const float MinimumDrive = 0.01f;
        internal const float MaximumDrive = 100f;
        internal const float MinimumToneHz = 20f;

        private const float SmoothingSeconds = 0.01f;

        // The signed table covers [-2.5, 2.5] in steps of 1/512.
        private const int StepsPerUnit = 512;
        private const int ShapeOrigin = 1_280;
        private const int ShapeEnd = 2 * ShapeOrigin;

        private static readonly ShaperSegment[] ShapeTable;

        public override string DisplayName => "Distortion";

        /// <summary>Pre-gain into the wave shaper; one is the shape's own curve, higher is more bend.</summary>
        public float Drive
        {
            get => _drive;
            set
            {
                if (AudioMath.IsFinite(value))
                {
                    _drive = AudioMath.Clamp(value, MinimumDrive, MaximumDrive);
                }
            }
        }

        /// <summary>The corner of the tone control, in hertz.</summary>
        public float ToneHz
        {
            get => _toneHz;
            set
            {
                if (!AudioMath.IsFinite(value))
                {
                    return;
                }

                _toneHz = Math.Max(MinimumToneHz, value);
            }
        }

        private float _drive;
        private float _toneHz;
        private float _appliedToneHz;
        private double _toneCoefficient;
        private double _activeDrive;
        private double _activeToneCoefficient;
        private double _smoothingCoefficient;
        private double[] _toneState;
        private int _sampleRate;
        private int _channels;

        public DspDistortion()
        {
            _drive = DefaultDrive;
            _toneHz = OpenToneHz;
            _appliedToneHz = float.NaN;
            _toneCoefficient = 1d;
            _activeDrive = DefaultDrive;
            _activeToneCoefficient = 1d;
            _smoothingCoefficient = 1d;
            _toneState = Array.Empty<double>();
        }

        static DspDistortion()
        {
            // Build this table before an effect can reach the audio thread.
            ShapeTable = new ShaperSegment[ShapeEnd + 1];
            double current = Math.Tanh((double)-ShapeOrigin / StepsPerUnit);
            for (int index = 0; index <= ShapeEnd; ++index)
            {
                double next = Math.Tanh((double)(index + 1 - ShapeOrigin) / StepsPerUnit);
                ShapeTable[index] = new ShaperSegment((float)current, (float)(next - current));
                current = next;
            }
        }

        private static float MaxToneHz(int sampleRate)
        {
            return 0.45f * sampleRate;
        }

        private static float CappedToneHz(float toneHz, int sampleRate)
        {
            return 0 < sampleRate ? Math.Min(toneHz, MaxToneHz(sampleRate)) : toneHz;
        }

        private static double Coefficient(float toneHz, int sampleRate)
        {
            if (sampleRate <= 0)
            {
                return 1d;
            }

            return AudioMath.OnePoleCoefficientDouble(1d / (2d * Math.PI * toneHz), sampleRate);
        }

        private static int ShapeStereoPrefix(float[] buffer, int offset, int end, float drive)
        {
            ShaperSegment[] table = ShapeTable;
            float scale = drive * StepsPerUnit;
            int index = offset;
            for (; index < end; index += 2)
            {
                ref float leftSample = ref buffer[index];
                ref float rightSample = ref buffer[index + 1];
                float leftPosition = (scale * leftSample) + ShapeOrigin;
                float rightPosition = (scale * rightSample) + ShapeOrigin;
                if (!(0f <= leftPosition && leftPosition <= ShapeEnd && 0f <= rightPosition && rightPosition <= ShapeEnd))
                {
                    break;
                }

                int leftSegment = (int)leftPosition;
                int rightSegment = (int)rightPosition;
                ref readonly ShaperSegment left = ref table[leftSegment];
                ref readonly ShaperSegment right = ref table[rightSegment];
                leftSample = left.Value + ((leftPosition - leftSegment) * left.Delta);
                rightSample = right.Value + ((rightPosition - rightSegment) * right.Delta);
            }

            return index;
        }

        public override void Process(float[] buffer, int offset, int count, int channels)
        {
            if (buffer == null || channels <= 0 || channels != _channels || offset < 0 || count <= 0 || count % channels != 0 || buffer.Length - count < offset)
            {
                return;
            }

            SyncToneCoefficient();

            if (channels == 2)
            {
                double drive = _activeDrive;
                double tone = _activeToneCoefficient;
                double smoothing = _smoothingCoefficient;
                // A floating-point ramp can stop changing before it reaches the target.
                double nextDrive = drive + ((_drive - drive) * smoothing);
                double nextTone = tone + ((_toneCoefficient - tone) * smoothing);
                if (drive == nextDrive && tone == nextTone)
                {
                    int end = offset + count;
                    int firstUnshaped = ShapeStereoPrefix(buffer, offset, end, (float)drive);
                    if (offset < firstUnshaped)
                    {
                        FilterStereoPrefix(buffer, offset, firstUnshaped, tone);
                    }

                    if (firstUnshaped < end)
                    {
                        ProcessSettledStereo(buffer, firstUnshaped, end, drive, tone);
                    }
                }
                else
                {
                    ProcessStereo(buffer, offset, offset + count);
                }

                return;
            }

            int stride = channels;
            double activeDrive = _activeDrive;
            double activeTone = _activeToneCoefficient;
            double targetDrive = _drive;
            double targetTone = _toneCoefficient;
            double smooth = _smoothingCoefficient;
            double[] toneState = _toneState;

            int frames = count / stride;
            for (int frame = 0; frame < frames; ++frame)
            {
                activeDrive += (targetDrive - activeDrive) * smooth;
                activeTone += (targetTone - activeTone) * smooth;
                int frameStart = offset + (frame * stride);
                for (int channel = 0; channel < stride; ++channel)
                {
                    ref float sample = ref buffer[frameStart + channel];
                    ref double tone = ref toneState[channel];
                    double shaped = Math.Tanh(activeDrive * sample);
                    double filtered = tone + ((shaped - tone) * activeTone);
                    tone = filtered;
                    sample = (float)filtered;
                }
            }

            _activeDrive = activeDrive;
            _activeToneCoefficient = activeTone;
        }

        public override void Reset()
        {
            SyncToneCoefficient();
            _activeDrive = _drive;
            _activeToneCoefficient = _toneCoefficient;
            if (_toneState != null)
            {
                Array.Clear(_toneState, 0, _toneState.Length);
            }
        }

        protected override void PrepareCore(int sampleRate, int maxBlockSize, int channels)
        {
            _sampleRate = sampleRate;
            _channels = channels;
            _toneState = new double[channels];
            _appliedToneHz = float.NaN;
            _smoothingCoefficient = AudioMath.OnePoleCoefficientDouble(SmoothingSeconds, sampleRate);
            Reset();
        }

        private void SyncToneCoefficient()
        {
            float toneHz = _toneHz;
            if (toneHz != _appliedToneHz)
            {
                _toneCoefficient = Coefficient(CappedToneHz(toneHz, _sampleRate), _sampleRate);
                _appliedToneHz = toneHz;
            }
        }

        private void FilterStereoPrefix(float[] buffer, int offset, int end, double toneCoefficient)
        {
            double[] toneState = _toneState;
            double left = toneState[0];
            double right = toneState[1];
            for (int index = offset; index < end; index += 2)
            {
                ref float leftSample = ref buffer[index];
                ref float rightSample = ref buffer[index + 1];
                left += (leftSample - left) * toneCoefficient;
                right += (rightSample - right) * toneCoefficient;
                leftSample = (float)left;
                rightSample = (float)right;
            }

            toneState[0] = left;
            toneState[1] = right;
        }

        private void ProcessSettledStereo(float[] buffer, int offset, int end, double drive, double toneCoefficient)
        {
            double[] toneState = _toneState;
            double left = toneState[0];
            double right = toneState[1];

            for (int index = offset; index < end; index += 2)
            {
                ref float leftSample = ref buffer[index];
                ref float rightSample = ref buffer[index + 1];
                double shapedLeft = Math.Tanh(drive * leftSample);
                double shapedRight = Math.Tanh(drive * rightSample);
                left += (shapedLeft - left) * toneCoefficient;
                right += (shapedRight - right) * toneCoefficient;
                leftSample = (float)left;
                rightSample = (float)right;
            }

            toneState[0] = left;
            toneState[1] = right;
        }

        // Keep the stereo tone history and ramp values local across the block.
        private void ProcessStereo(float[] buffer, int offset, int end)
        {
            double activeDrive = _activeDrive;
            double activeTone = _activeToneCoefficient;
            double targetDrive = _drive;
            double targetTone = _toneCoefficient;
            double smoothing = _smoothingCoefficient;
            double[] toneState = _toneState;
            double left = toneState[0];
            double right = toneState[1];

            for (int index = offset; index < end; index += 2)
            {
                activeDrive += (targetDrive - activeDrive) * smoothing;
                activeTone += (targetTone - activeTone) * smoothing;
                ref float leftSample = ref buffer[index];
                ref float rightSample = ref buffer[index + 1];
                double shapedLeft = Math.Tanh(activeDrive * leftSample);
                double shapedRight = Math.Tanh(activeDrive * rightSample);
                left += (shapedLeft - left) * activeTone;
                right += (shapedRight - right) * activeTone;
                leftSample = (float)left;
                rightSample = (float)right;
            }

            toneState[0] = left;
            toneState[1] = right;
            _activeDrive = activeDrive;
            _activeToneCoefficient = activeTone;
        }

        private readonly struct ShaperSegment
        {
            internal readonly float Value;
            internal readonly float Delta;

            internal ShaperSegment(float value, float delta)
            {
                Value = value;
                Delta = delta;
            }
        }
    }
}
