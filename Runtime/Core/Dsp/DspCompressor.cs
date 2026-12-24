namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>Turns a signal down once it passes a threshold, by an amount that grows with the ratio.</summary>
    /// <remarks>
    /// A ratio of four means four decibels over the threshold leave as one: the loud part gets quieter without
    /// the quiet part moving. Attack and release smooth the gain, so a sudden hit is caught over a few
    /// milliseconds and does not choke, and the level comes back without pumping.
    ///
    /// The detector reads the peak of each frame, not the loudness of a passage, so it reacts to transients the
    /// way a drum hit needs. Makeup gain is applied after the reduction, which is where a mix uses it.
    /// </remarks>
    public sealed class DspCompressor : DspEffect
    {
        public const float DefaultThresholdDecibels = -24f;
        public const float DefaultRatio = 4f;

        internal const float MinimumThresholdDecibels = -60f;
        internal const float MinimumRatio = 1f;
        internal const float MaximumRatio = 100f;
        internal const float DefaultAttackSeconds = 0.005f;
        internal const float DefaultReleaseSeconds = 0.1f;
        internal const float MinimumMakeupDecibels = -60f;
        internal const float MaximumMakeupDecibels = 24f;

        public override string DisplayName => "Compressor";

        /// <summary>The level where reduction starts, from -60 to 0 dBFS.</summary>
        public float ThresholdDecibels
        {
            get => _thresholdDecibels;
            set
            {
                if (AudioMath.IsFinite(value))
                {
                    _thresholdDecibels = AudioMath.Clamp(value, MinimumThresholdDecibels, 0f);
                }
            }
        }

        /// <summary>Decibels over the threshold for each decibel that leaves, from 1 to 100.</summary>
        public float Ratio
        {
            get => _ratio;
            set
            {
                if (AudioMath.IsFinite(value))
                {
                    _ratio = AudioMath.Clamp(value, MinimumRatio, MaximumRatio);
                }
            }
        }

        /// <summary>How quickly the gain follows a louder signal, in seconds; zero follows at once.</summary>
        public float AttackSeconds
        {
            get => _attackSeconds;
            set
            {
                if (AudioMath.IsFinite(value))
                {
                    _attackSeconds = Math.Max(0f, value);
                }
            }
        }

        /// <summary>How quickly the gain recovers after a quieter signal, in seconds.</summary>
        public float ReleaseSeconds
        {
            get => _releaseSeconds;
            set
            {
                if (AudioMath.IsFinite(value))
                {
                    _releaseSeconds = Math.Max(0f, value);
                }
            }
        }

        /// <summary>Gain added after the reduction, in decibels.</summary>
        /// <remarks>
        /// A lift is a gain, so makeup can take a full-scale input above full scale; that is what the knob is for.
        /// A ceiling belongs to a limiter after the compressor, not to the compressor.
        /// </remarks>
        public float MakeupDecibels
        {
            get => _makeupDecibels;
            set
            {
                if (AudioMath.IsFinite(value))
                {
                    _makeupDecibels = AudioMath.Clamp(value, MinimumMakeupDecibels, MaximumMakeupDecibels);
                }
            }
        }

        /// <summary>How far the gain is currently held down, in decibels; zero is untouched.</summary>
        public override float GainReductionDecibels => _lastGainDecibels;

        private float _thresholdDecibels;
        private float _ratio;
        private float _attackSeconds;
        private float _releaseSeconds;
        private float _makeupDecibels;
        private float _appliedThresholdDecibels;
        private float _appliedAttackSeconds;
        private float _appliedReleaseSeconds;
        private float _appliedMakeupDecibels;
        private int _sampleRate;
        private float _thresholdLinear;
        private double _makeupLinear;
        private double _attackCoefficient;
        private double _releaseCoefficient;
        private int _channels;
        private double _gainDecibels;
        private float _lastGainDecibels;

        public DspCompressor()
        {
            _thresholdDecibels = DefaultThresholdDecibels;
            _ratio = DefaultRatio;
            _attackSeconds = DefaultAttackSeconds;
            _releaseSeconds = DefaultReleaseSeconds;
            _makeupDecibels = 0f;
            _appliedThresholdDecibels = float.NaN;
            _appliedAttackSeconds = float.NaN;
            _appliedReleaseSeconds = float.NaN;
            _appliedMakeupDecibels = float.NaN;
            SyncCoefficients();
        }

        public override void Process(float[] buffer, int offset, int count, int channels)
        {
            if (buffer == null || channels <= 0 || channels != _channels || offset < 0 || count <= 0 || count % channels != 0 || buffer.Length - count < offset)
            {
                return;
            }

            SyncCoefficients();

            int stride = channels;

            int frames = count / stride;
            double slope = 1d - (1d / _ratio);
            float thresholdLinear = _thresholdLinear;
            double thresholdDecibels = _appliedThresholdDecibels;
            double makeupLinear = _makeupLinear;
            double attack = _attackCoefficient;
            double release = _releaseCoefficient;
            double gainDecibels = _gainDecibels;
            for (int frame = 0; frame < frames; ++frame)
            {
                int frameStart = offset + (frame * stride);
                float peak = 0f;
                for (int channel = 0; channel < stride; ++channel)
                {
                    float magnitude = Math.Abs(buffer[frameStart + channel]);
                    if (peak < magnitude)
                    {
                        peak = magnitude;
                    }
                }

                double targetDecibels = 0d;
                if (thresholdLinear < peak)
                {
                    // Stays in double: AudioMath.LinearToDecibels rounds the level to a float.
                    double levelDecibels = 20d * Math.Log10(peak);
                    targetDecibels = -(levelDecibels - thresholdDecibels) * slope;
                }

                /*
                    The time constants are decibels, so the attack reaches its reduction in the time its name says.
                    A linear gain would arrive at half of it, because 15 dB is not halfway toward a gain of zero.
                */
                double coefficient = targetDecibels < gainDecibels ? attack : release;
                gainDecibels += (targetDecibels - gainDecibels) * coefficient;
                float gain = (float)(Math.Pow(10.0, gainDecibels / 20.0) * makeupLinear);
                for (int channel = 0; channel < stride; ++channel)
                {
                    int index = frameStart + channel;
                    buffer[index] *= gain;
                }
            }

            _gainDecibels = gainDecibels;
            _lastGainDecibels = (float)gainDecibels;
        }

        public override void Reset()
        {
            _gainDecibels = 0d;
            _lastGainDecibels = 0f;
        }

        protected override void PrepareCore(int sampleRate, int maxBlockSize, int channels)
        {
            _sampleRate = sampleRate;
            _channels = channels;
            _appliedThresholdDecibels = float.NaN;
            _appliedAttackSeconds = float.NaN;
            _appliedReleaseSeconds = float.NaN;
            _appliedMakeupDecibels = float.NaN;
            SyncCoefficients();
            Reset();
        }

        private void SyncCoefficients()
        {
            // Keep 64-bit coefficient writes on the render/prepare path so 32-bit setters never tear double fields.
            float thresholdDecibels = _thresholdDecibels;
            if (thresholdDecibels != _appliedThresholdDecibels)
            {
                _thresholdLinear = (float)Math.Pow(10.0, thresholdDecibels / 20.0);
                _appliedThresholdDecibels = thresholdDecibels;
            }

            float makeupDecibels = _makeupDecibels;
            if (makeupDecibels != _appliedMakeupDecibels)
            {
                _makeupLinear = Math.Pow(10.0, makeupDecibels / 20.0);
                _appliedMakeupDecibels = makeupDecibels;
            }

            float attackSeconds = _attackSeconds;
            if (attackSeconds != _appliedAttackSeconds)
            {
                _attackCoefficient = AudioMath.OnePoleCoefficientDouble(attackSeconds, _sampleRate);
                _appliedAttackSeconds = attackSeconds;
            }

            float releaseSeconds = _releaseSeconds;
            if (releaseSeconds != _appliedReleaseSeconds)
            {
                _releaseCoefficient = AudioMath.OnePoleCoefficientDouble(releaseSeconds, _sampleRate);
                _appliedReleaseSeconds = releaseSeconds;
            }
        }
    }
}
