namespace WallstopStudios.DxAudio
{
    using System;
    using System.Threading;

    /// <summary>Sustained additive source: up to 64 sine tones, each with its own slow level drift.</summary>
    /// <remarks>
    /// Every tone is a rotating phasor, so a sample costs a few multiplications and no trigonometry. The level of
    /// each tone follows its own seeded mean-reverting walk, the one <see cref="DspDrift"/> uses, with one more pole
    /// at the same time constant. Without that pole the walk is rough enough to add noise around a pure tone. Levels
    /// move in straight lines across 10 ms segments counted from <see cref="Reset"/>, so a seed swells the same way for
    /// every block size and for every sample rate that is a multiple of 100 Hz. The levels are divided by the sum of the
    /// authored amplitudes, and drift only lowers them, so the output never exceeds <see cref="Gain"/>. The cost grows
    /// with the tones that sound. Silent ones cost almost nothing, so <see cref="MaximumTones"/> costs only memory.
    /// </remarks>
    public sealed class DspToneBank : DspSource
    {
        public const int MaximumTones = 64;
        public const float MinimumBaseFrequencyHz = 20f;
        public const float MaximumBaseFrequencyHz = 8_000f;
        public const float DefaultBaseFrequencyHz = 220f;
        public const float DefaultGain = 1f;
        public const float MaximumDetuneCents = 50f;
        public const float MinimumDriftSeconds = 0.5f;
        public const float MaximumDriftSeconds = 60f;
        public const float DefaultDriftSeconds = 8f;

        private const int SegmentsPerSecond = 100;
        private const double MinimumToneHz = 1d;
        private const double CentsPerOctave = 1_200d;

        // Stationary deviation of the smoothed walk, for a walk of unit deviation and two equal time constants.
        private static readonly double SmoothedDeviation = Math.Sqrt(0.5d);

        public override string DisplayName => "Tone Bank";

        /// <summary>Frequency of a tone with a ratio of 1, in hertz.</summary>
        public float BaseFrequencyHz
        {
            get => _baseFrequencyHz;
            set
            {
                _baseFrequencyHz = AudioMath.ClampFinite(value, MinimumBaseFrequencyHz, MaximumBaseFrequencyHz, DefaultBaseFrequencyHz);
                Volatile.Write(ref _tuningDirty, 1);
            }
        }

        /// <summary>Linear output level in [0, 1], and the highest peak the bank can reach.</summary>
        public float Gain
        {
            get => _gain;
            set => _gain = AudioMath.ClampFinite(value, 0f, 1f, DefaultGain);
        }

        /// <summary>
        /// Fixed detuning in cents, in [0, 50]. It runs evenly from this far below pitch on the first tone to this
        /// far above on the last one. Two tones with one ratio then beat slowly against each other.
        /// </summary>
        public float DetuneCents
        {
            get => _detuneCents;
            set
            {
                _detuneCents = AudioMath.ClampFinite(value, 0f, MaximumDetuneCents, 0f);
                Volatile.Write(ref _tuningDirty, 1);
            }
        }

        /// <summary>How far each tone's level wanders below its authored level, in [0, 1]. At 1 a tone can fade out.</summary>
        public float DriftDepth
        {
            get => _driftDepth;
            set => _driftDepth = AudioMath.ClampFinite(value, 0f, 1f, 0f);
        }

        /// <summary>Time constant of the drift in seconds, in [0.5, 60]. A larger value swells more slowly.</summary>
        public float DriftSeconds
        {
            get => _driftSeconds;
            set => _driftSeconds = AudioMath.ClampFinite(value, MinimumDriftSeconds, MaximumDriftSeconds, DefaultDriftSeconds);
        }

        /// <summary>Number of authored tones, in [1, 64].</summary>
        public int ToneCount => _toneCount;

        private float _baseFrequencyHz = DefaultBaseFrequencyHz;
        private float _gain = DefaultGain;
        private float _detuneCents;
        private float _driftDepth;
        private float _driftSeconds = DefaultDriftSeconds;
        private readonly DspTone[] _tones = new DspTone[MaximumTones];
        private int _toneCount;
        private readonly DspTone[] _tunedTones = new DspTone[MaximumTones];

        private readonly Voice[] _voices = new Voice[MaximumTones];
        private double[] _mix = Array.Empty<double>();
        private int _sampleRate;
        private int _channels;
        private int _segmentFrames;
        private int _segmentFrame;
        private bool _started;
        private int _tuningDirty = 1;

        public DspToneBank()
        {
            DspTone[] defaults = CreateDefaultTones();
            _toneCount = defaults.Length;
            Array.Copy(defaults, _tones, _toneCount);

            RegisterParameter(
                new DspParameterDescriptor(
                    "baseFrequencyHz",
                    "Base Frequency",
                    MinimumBaseFrequencyHz,
                    MaximumBaseFrequencyHz,
                    DefaultBaseFrequencyHz,
                    DspParameterUnit.Hertz,
                    DspPortKind.Control
                ),
                () => _baseFrequencyHz,
                value => BaseFrequencyHz = value
            );
            RegisterParameter(new DspParameterDescriptor("gain", "Gain", 0f, 1f, DefaultGain, DspParameterUnit.None, DspPortKind.Control), () => _gain, value => Gain = value);
            RegisterParameter(
                new DspParameterDescriptor("detuneCents", "Detune", 0f, MaximumDetuneCents, 0f, DspParameterUnit.Custom, DspPortKind.Control, false, "cents"),
                () => _detuneCents,
                value => DetuneCents = value
            );
            RegisterParameter(
                new DspParameterDescriptor("driftDepth", "Drift Depth", 0f, 1f, 0f, DspParameterUnit.None, DspPortKind.Control),
                () => _driftDepth,
                value => DriftDepth = value
            );
            RegisterParameter(
                new DspParameterDescriptor(
                    "driftSeconds",
                    "Drift Time",
                    MinimumDriftSeconds,
                    MaximumDriftSeconds,
                    DefaultDriftSeconds,
                    DspParameterUnit.Seconds,
                    DspPortKind.Control
                ),
                () => _driftSeconds,
                value => DriftSeconds = value
            );
        }

        /// <summary>A tonic, a fifth and a ninth: an open pad that fits a major or a minor key.</summary>
        internal static DspTone[] CreateDefaultTones()
        {
            return new DspTone[] { new DspTone(1f, 1f), new DspTone(1.5f, 0.5f), new DspTone(2.25f, 0.25f) };
        }

        /// <summary>Whether <see cref="TrySetTones"/> accepts the first <paramref name="count"/> entries of <paramref name="tones"/>.</summary>
        internal static bool AreTonesValid(DspTone[] tones, int count)
        {
            if (tones == null || count <= 0 || MaximumTones < count || tones.Length < count)
            {
                return false;
            }

            bool audible = false;
            for (int index = 0; index < count; ++index)
            {
                if (!tones[index].IsValid)
                {
                    return false;
                }

                audible = audible || 0f < tones[index].Amplitude;
            }

            return audible;
        }

        private static void DrawGaussianPair(ref Voice voice, out double first, out double second)
        {
            SfxRandomMath.GaussianPairFromUniform(voice.Random.NextDouble(), voice.Random.NextDouble(), 0d, 1d, out first, out second);
        }

        /// <summary>
        /// Replaces the tones with the first <paramref name="count"/> entries of <paramref name="tones"/> without
        /// allocating. During playback, levels fade to the new values. A pitch changes at once, but a tone that turns
        /// silent keeps its last pitch while it fades.
        /// </summary>
        /// <returns><see langword="false"/>, with the tones unchanged, unless there are 1 to 64, each is <see cref="DspTone.IsValid"/>, and at least one has a level above 0.</returns>
        public bool TrySetTones(DspTone[] tones, int count)
        {
            if (!AreTonesValid(tones, count))
            {
                return false;
            }

            Array.Copy(tones, _tones, count);
            _toneCount = count;
            Volatile.Write(ref _tuningDirty, 1);
            return true;
        }

        public override void Process(float[] buffer, int offset, int count, int channels)
        {
            if (buffer == null || _sampleRate <= 0 || channels <= 0 || channels != _channels || offset < 0 || count <= 0 || count % channels != 0 || buffer.Length - count < offset)
            {
                return;
            }

            // Taken in one step before the tones are read, so a change from another thread is never lost.
            if (Interlocked.Exchange(ref _tuningDirty, 0) != 0)
            {
                Retune();
            }

            double gain = _gain;
            int position = offset;
            int end = offset + count;
            while (position < end)
            {
                if (_segmentFrame == 0)
                {
                    BeginSegment();
                }

                int frames = Math.Min((end - position) / channels, _segmentFrames - _segmentFrame);
                MixVoices(frames);
                for (int frame = 0; frame < frames; ++frame)
                {
                    float output = (float)(_mix[frame] * gain);
                    for (int channel = 0; channel < channels; ++channel)
                    {
                        buffer[position + channel] = output;
                    }

                    position += channels;
                }

                _segmentFrame = (_segmentFrame + frames) % _segmentFrames;
            }
        }

        public override void Reset()
        {
            SeedWalks(Seed);
            _segmentFrame = 0;
            _started = false;
            for (int index = 0; index < MaximumTones; ++index)
            {
                ref Voice voice = ref _voices[index];
                voice.Sine = 0d;
                voice.Cosine = 1d;
                voice.TargetLevel = 0d;
                voice.HasWalk = false;
            }
        }

        protected override void PrepareCore(int sampleRate, int maxBlockSize, int channels)
        {
            _sampleRate = sampleRate;
            _channels = channels;
            _segmentFrames = Math.Max(1, sampleRate / SegmentsPerSecond);
            if (_mix.Length != _segmentFrames)
            {
                _mix = new double[_segmentFrames];
            }

            Volatile.Write(ref _tuningDirty, 1);
            Reset();
        }

        protected override void OnSeedChanged(ulong seed)
        {
            SeedWalks(seed);
        }

        /// <summary>Copies the authored tones to a new array, for JSON export and editor tools.</summary>
        internal DspTone[] CopyTones()
        {
            DspTone[] tones = new DspTone[_toneCount];
            Array.Copy(_tones, tones, tones.Length);
            return tones;
        }

        /// <summary>Gives each tone its own stream, so a higher <see cref="MaximumTones"/> would not change how a seed sounds.</summary>
        private void SeedWalks(ulong seed)
        {
            for (int index = 0; index < MaximumTones; ++index)
            {
                _voices[index].Random.Reset(SfxRandomSeeds.Derive(seed, (ulong)index));
            }
        }

        private void Retune()
        {
            /*
                Another thread can set tones during this call, so read each shared value once. The copy can mix old and
                new tones. Its levels are divided by its own sum, so they never pass full scale, and a copy with no level
                is ignored. The writer raises the flag last, which tunes again on the next block.
            */
            int toneCount = _toneCount;
            double baseFrequencyHz = _baseFrequencyHz;
            double detuneCents = _detuneCents;
            Array.Copy(_tones, _tunedTones, MaximumTones);

            double amplitudeSum = 0d;
            for (int index = 0; index < toneCount; ++index)
            {
                amplitudeSum += _tunedTones[index].Amplitude;
            }

            if (amplitudeSum <= 0d)
            {
                // Only a half-finished write has no level. Keep the last tuning until it is complete.
                return;
            }

            double maximumHz = _sampleRate * 0.45d;
            double centsStep = 1 < toneCount ? (2d * detuneCents) / (toneCount - 1) : 0d;
            double cents = 1 < toneCount ? -detuneCents : 0d;
            for (int index = 0; index < MaximumTones; ++index)
            {
                // A tone that turns silent fades out at the last pitch it played. The others keep their level.
                ref Voice voice = ref _voices[index];
                voice.Weight = 0d;
                if (toneCount <= index || _tunedTones[index].Amplitude <= 0f)
                {
                    continue;
                }

                DspTone tone = _tunedTones[index];
                double frequencyHz = baseFrequencyHz * tone.Ratio * Math.Pow(2d, (cents + (index * centsStep)) / CentsPerOctave);
                if (frequencyHz < MinimumToneHz || maximumHz <= frequencyHz)
                {
                    continue;
                }

                double angle = (2d * Math.PI * frequencyHz) / _sampleRate;
                voice.StepSine = Math.Sin(angle);
                voice.StepCosine = Math.Cos(angle);
                voice.Weight = tone.Amplitude / amplitudeSum;
            }
        }

        private void BeginSegment()
        {
            double decay = Math.Exp(-_segmentFrames / ((double)_driftSeconds * _sampleRate));
            double innovation = Math.Sqrt(1d - (decay * decay));
            for (int index = 0; index < MaximumTones; ++index)
            {
                ref Voice voice = ref _voices[index];
                if (voice.Weight == 0d && voice.TargetLevel == 0d)
                {
                    // Silent, with no fade left. Its walk waits, which changes no other tone.
                    voice.Level = 0d;
                    voice.LevelStep = 0d;
                    continue;
                }

                if (!voice.HasWalk)
                {
                    DrawGaussianPair(ref voice, out double first, out double second);
                    voice.SmoothedWalk = SmoothedDeviation * first;
                    voice.Walk = voice.SmoothedWalk + (SmoothedDeviation * second);
                    voice.HasWalk = true;

                    // The first tones start at their level. One that joins later fades in from silence.
                    voice.TargetLevel = _started ? 0d : DriftedLevel(in voice);
                }

                // Rounding stretches the phasor over hours, which would lift the peak above the gain.
                double lengthCorrection = 1.5d - (0.5d * ((voice.Sine * voice.Sine) + (voice.Cosine * voice.Cosine)));
                voice.Sine *= lengthCorrection;
                voice.Cosine *= lengthCorrection;

                DrawGaussianPair(ref voice, out double gaussian, out _);
                voice.Walk = (voice.Walk * decay) + (innovation * gaussian);
                voice.SmoothedWalk += (1d - decay) * (voice.Walk - voice.SmoothedWalk);
                voice.Level = voice.TargetLevel;
                voice.TargetLevel = DriftedLevel(in voice);
                voice.LevelStep = (voice.TargetLevel - voice.Level) / _segmentFrames;
            }

            _started = true;
        }

        private double DriftedLevel(in Voice voice)
        {
            // Maps the walk smoothly into (0, 1), so the level never clips flat at either end.
            double walk = voice.SmoothedWalk;
            double swell = 0.5d + ((0.5d * walk) / Math.Sqrt(0.5d + (walk * walk)));
            return voice.Weight * (1d - (_driftDepth * swell));
        }

        private void MixVoices(int frames)
        {
            double[] mix = _mix;
            Array.Clear(mix, 0, frames);
            for (int index = 0; index < MaximumTones; ++index)
            {
                ref Voice voice = ref _voices[index];
                double level = voice.Level;
                double levelStep = voice.LevelStep;
                if (level == 0d && levelStep == 0d)
                {
                    continue;
                }

                double sine = voice.Sine;
                double cosine = voice.Cosine;
                double stepSine = voice.StepSine;
                double stepCosine = voice.StepCosine;
                for (int frame = 0; frame < frames; ++frame)
                {
                    mix[frame] += level * sine;
                    level += levelStep;
                    double nextSine = (sine * stepCosine) + (cosine * stepSine);
                    cosine = (cosine * stepCosine) - (sine * stepSine);
                    sine = nextSine;
                }

                voice.Level = level;
                voice.Sine = sine;
                voice.Cosine = cosine;
            }
        }

        private struct Voice
        {
            public SfxXoshiro256StarStar Random;
            public double Sine;
            public double Cosine;
            public double StepSine;
            public double StepCosine;
            public double Weight;
            public double Level;
            public double LevelStep;
            public double TargetLevel;
            public double Walk;
            public double SmoothedWalk;
            public bool HasWalk;
        }
    }
}
