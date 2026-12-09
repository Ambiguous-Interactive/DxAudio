namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System;

    // Freeze the exact production kernel for sample and timing comparisons.
    internal sealed class ExactDistortion : DspEffect
    {
        /// <summary>A cutoff at the top of hearing, which passes the shaper's top through.</summary>
        public const float OpenToneHz = 20_000f;

        private const float MinimumToneHz = 20f;

        private const float SmoothingSeconds = 0.01f;

        public override string DisplayName => "Distortion";

        /// <summary>Pre-gain into the wave shaper; one is the shape's own curve, higher is more bend.</summary>
        public float Drive
        {
            get => _drive;
            set
            {
                if (AudioMath.IsFinite(value))
                {
                    _drive = AudioMath.Clamp(value, 0.01f, 100f);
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
                _toneCoefficient = Coefficient(CappedToneHz(_toneHz, _sampleRate), _sampleRate);
            }
        }

        private float _drive;
        private float _toneHz;
        private double _toneCoefficient;
        private double _activeDrive;
        private double _activeToneCoefficient;
        private double _smoothingCoefficient;
        private double[] _toneState;
        private int _sampleRate;
        private int _channels;

        internal ExactDistortion()
        {
            _drive = 1f;
            _toneHz = OpenToneHz;
            _toneCoefficient = 1d;
            _activeDrive = 1d;
            _activeToneCoefficient = 1d;
            _smoothingCoefficient = 1d;
            _toneState = Array.Empty<double>();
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

        public override void Process(float[] buffer, int offset, int count, int channels)
        {
            if (buffer == null || channels <= 0 || channels != _channels || offset < 0 || count <= 0 || count % channels != 0 || buffer.Length - count < offset)
            {
                return;
            }

            if (channels == 2)
            {
                ProcessStereo(buffer, offset, offset + count);
                return;
            }

            int stride = channels;
            double activeDrive = _activeDrive;
            double activeTone = _activeToneCoefficient;
            double targetDrive = _drive;
            double targetTone = _toneCoefficient;
            double smoothing = _smoothingCoefficient;
            double[] toneState = _toneState;

            int frames = count / stride;
            for (int frame = 0; frame < frames; ++frame)
            {
                activeDrive += (targetDrive - activeDrive) * smoothing;
                activeTone += (targetTone - activeTone) * smoothing;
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
            _toneCoefficient = Coefficient(CappedToneHz(_toneHz, sampleRate), sampleRate);
            _smoothingCoefficient = AudioMath.OnePoleCoefficientDouble(SmoothingSeconds, sampleRate);
            Reset();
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
    }
}
