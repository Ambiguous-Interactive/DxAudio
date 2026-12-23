namespace WallstopStudios.DxAudio
{
    using System;
    using System.Threading;

    /// <summary>Sustained source: up to 64 tones of one waveform, each with its own pitch, level and slow level drift.</summary>
    /// <remarks>
    /// A sine tone is a rotating phasor, so a sample costs a few multiplications and no trigonometry. The other waveforms
    /// share the band-limited shapes of <see cref="DspPolyBlepOscillator"/>, and one low-pass filter for the whole bank.
    /// The level of each tone follows its own seeded mean-reverting walk, the one <see cref="DspDrift"/> uses, with one
    /// more pole at the same time constant. Without that pole the walk is rough enough to add noise around a pure tone.
    /// Levels move in straight lines across 10 ms segments counted from <see cref="Reset"/>, so a seed swells the same way
    /// for every block size and for every sample rate that is a multiple of 100 Hz. The levels are divided by the sum of
    /// the authored amplitudes, and drift only lowers them, so the bank never peaks higher than one tone at the same
    /// <see cref="Gain"/>. The tones of one note start spread out, so a detuned stack starts about as loud as it goes on.
    /// Tones less than half a semitone apart are one note, before <see cref="DetuneCents"/>. Each note starts where one tone
    /// would, so sines start without a click. The cost grows with the tones that sound. Silent ones cost almost nothing, so
    /// <see cref="MaximumTones"/> costs only memory.
    /// </remarks>
    public sealed class DspToneBank : DspSource
    {
        public const int MaximumTones = 64;
        public const DspWaveform DefaultWaveform = DspWaveform.Sine;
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

        // Two to the power of 1 / 24.
        private const double HalfSemitoneRatio = 1.0293022366434921d;

        // Far above every tone index, so a higher MaximumTones would not change how a seed sounds.
        private const ulong StartPhaseStream = 1UL << 32;

        // Stationary deviation of the smoothed walk, for a walk of unit deviation and two equal time constants.
        private static readonly double SmoothedDeviation = Math.Sqrt(0.5d);

        public override string DisplayName => "Tone Bank";

        public override int LatencySamples => _waveform == DspWaveform.Sine ? 0 : DspHalfRateDecimator.LatencySamples;

        /// <summary>
        /// The waveform of every tone. Choose it before preparation: a graph reads <see cref="LatencySamples"/> then, and
        /// <see cref="DspWaveform.Sine"/> has none.
        /// </summary>
        public DspWaveform Waveform
        {
            get => _waveform;
            set
            {
                if (DspPolyBlepOscillator.IsWaveform(value))
                {
                    _waveform = value;
                }
            }
        }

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

        /// <inheritdoc cref="DspPolyBlepOscillator.PulseWidth"/>
        public float PulseWidth
        {
            get => _pulseWidth;
            set =>
                _pulseWidth = AudioMath.ClampFinite(
                    value,
                    DspPolyBlepOscillator.MinimumPulseWidth,
                    DspPolyBlepOscillator.MaximumPulseWidth,
                    DspPolyBlepOscillator.DefaultPulseWidth
                );
        }

        /// <summary>
        /// Linear output level in [0, 1]. A bank of sines never peaks above it. The other waveforms can overshoot it, as one
        /// <see cref="DspPolyBlepOscillator"/> does.
        /// </summary>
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

        private DspWaveform _waveform = DefaultWaveform;
        private float _baseFrequencyHz = DefaultBaseFrequencyHz;
        private float _pulseWidth = DspPolyBlepOscillator.DefaultPulseWidth;
        private float _gain = DefaultGain;
        private float _detuneCents;
        private float _driftDepth;
        private float _driftSeconds = DefaultDriftSeconds;
        private readonly DspTone[] _tones = new DspTone[MaximumTones];
        private int _toneCount;
        private readonly DspTone[] _tunedTones = new DspTone[MaximumTones];

        private readonly Voice[] _voices = new Voice[MaximumTones];
        private readonly int[] _startingVoices = new int[MaximumTones];
        private SfxXoshiro256StarStar _startPhaseRandom;
        private readonly DspHalfRateDecimator _decimator = new();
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
            RegisterParameter(
                new DspParameterDescriptor(
                    "pulseWidth",
                    "Pulse Width",
                    DspPolyBlepOscillator.MinimumPulseWidth,
                    DspPolyBlepOscillator.MaximumPulseWidth,
                    DspPolyBlepOscillator.DefaultPulseWidth,
                    DspParameterUnit.None,
                    DspPortKind.Control
                ),
                () => _pulseWidth,
                value => PulseWidth = value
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

        private static bool IsSameNote(float ratio, float other)
        {
            return ratio < other * HalfSemitoneRatio && other < ratio * HalfSemitoneRatio;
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
            SeedStreams(Seed);
            _decimator.Reset();
            _segmentFrame = 0;
            _started = false;
            for (int index = 0; index < MaximumTones; ++index)
            {
                ref Voice voice = ref _voices[index];
                voice.TargetLevel = 0d;
                voice.HasStarted = false;
            }
        }

        protected override void PrepareCore(int sampleRate, int maxBlockSize, int channels)
        {
            _sampleRate = sampleRate;
            _channels = channels;
            _segmentFrames = Math.Max(1, sampleRate / SegmentsPerSecond);
            int capacity = _segmentFrames * DspHalfRateDecimator.Factor;
            if (_mix.Length != capacity)
            {
                _mix = new double[capacity];
            }

            Volatile.Write(ref _tuningDirty, 1);
            Reset();
        }

        protected override void OnSeedChanged(ulong seed)
        {
            SeedStreams(seed);
        }

        /// <summary>Copies the authored tones to a new array, for JSON export and editor tools.</summary>
        internal DspTone[] CopyTones()
        {
            DspTone[] tones = new DspTone[_toneCount];
            Array.Copy(_tones, tones, tones.Length);
            return tones;
        }

        /// <summary>Gives each tone its own stream, so a higher <see cref="MaximumTones"/> would not change how a seed sounds.</summary>
        private void SeedStreams(ulong seed)
        {
            _startPhaseRandom.Reset(SfxRandomSeeds.Derive(seed, StartPhaseStream));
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
                voice.PhaseStep = frequencyHz / (DspHalfRateDecimator.Factor * (double)_sampleRate);
                voice.Weight = tone.Amplitude / amplitudeSum;
            }
        }

        /// <summary>Starts the drift and the phase of each voice that sounds for the first time.</summary>
        private void StartVoices()
        {
            int remaining = 0;
            for (int index = 0; index < MaximumTones; ++index)
            {
                ref Voice voice = ref _voices[index];
                if (voice.HasStarted || voice.Weight == 0d)
                {
                    continue;
                }

                DrawGaussianPair(ref voice, out double first, out double second);
                voice.SmoothedWalk = SmoothedDeviation * first;
                voice.Walk = voice.SmoothedWalk + (SmoothedDeviation * second);
                voice.HasStarted = true;

                // The first tones start at their level. One that joins later fades in from silence.
                voice.TargetLevel = _started ? 0d : DriftedLevel(in voice);
                _startingVoices[remaining] = index;
                ++remaining;
            }

            _started = true;
            while (0 < remaining)
            {
                // Collect the note of the last voice at the end of the list, then go on with the voices before it.
                int first = remaining - 1;
                float ratio = _tunedTones[_startingVoices[first]].Ratio;
                for (int slot = first - 1; 0 <= slot; --slot)
                {
                    int index = _startingVoices[slot];
                    if (IsSameNote(_tunedTones[index].Ratio, ratio))
                    {
                        --first;
                        _startingVoices[slot] = _startingVoices[first];
                        _startingVoices[first] = index;
                    }
                }

                SpreadNote(first, remaining - first);
                remaining = first;
            }
        }

        /// <summary>Sets the phases of the <paramref name="count"/> starting voices from <paramref name="first"/>, which play one note.</summary>
        /// <remarks>
        /// Equal phases would add up to a loud spike, and random ones to anything between silence and that spike. So each
        /// voice starts a quarter cycle past the sum of the voices before it. Two waves a quarter cycle apart add up their
        /// powers, so the fundamentals start at the level they keep on average, whatever the level of each voice. In their
        /// own order the voices would sweep through the detuning like one tone, so the seed shuffles them. Then the whole
        /// note turns until the sum of its fundamentals is at phase 0, where one tone starts.
        /// </remarks>
        private void SpreadNote(int first, int count)
        {
            int end = first + count;
            double sumPhase = 0d;
            double sumPower = 0d;
            for (int slot = first; slot < end; ++slot)
            {
                int left = end - slot;
                int pick = slot + AudioMath.TruncateToInt(_startPhaseRandom.NextDouble() * left, 0, left - 1);
                int index = _startingVoices[pick];
                _startingVoices[pick] = _startingVoices[slot];
                _startingVoices[slot] = index;

                ref Voice voice = ref _voices[index];
                double level = DriftedLevel(in voice);
                voice.Phase = sumPhase + 0.25d;
                sumPhase += Math.Atan2(level, Math.Sqrt(sumPower)) / (2d * Math.PI);
                sumPower += level * level;
            }

            for (int slot = first; slot < end; ++slot)
            {
                // Each voice moves the sum by at most a quarter cycle, so adding the count keeps the phase positive.
                ref Voice voice = ref _voices[_startingVoices[slot]];
                voice.Phase = (voice.Phase - sumPhase + count) % 1d;
                double angle = 2d * Math.PI * voice.Phase;
                voice.Sine = Math.Sin(angle);
                voice.Cosine = Math.Cos(angle);
            }
        }

        private void BeginSegment()
        {
            StartVoices();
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
        }

        private double DriftedLevel(in Voice voice)
        {
            // Maps the walk smoothly into (0, 1), so the level never clips flat at either end.
            double walk = voice.SmoothedWalk;
            double swell = 0.5d + ((0.5d * walk) / Math.Sqrt(0.5d + (walk * walk)));
            return voice.Weight * (1d - (_driftDepth * swell));
        }

        /// <summary>Adds up the voices for the next <paramref name="frames"/> frames at the start of <see cref="_mix"/>.</summary>
        private void MixVoices(int frames)
        {
            switch (_waveform)
            {
                case DspWaveform.Saw:
                    MixShapes(new DspPolyBlep.Saw(), frames);
                    break;
                case DspWaveform.Square:
                    MixShapes(new DspPolyBlep.Square(), frames);
                    break;
                case DspWaveform.Triangle:
                    MixShapes(new DspPolyBlep.Triangle(), frames);
                    break;
                case DspWaveform.Pulse:
                    MixShapes(new DspPolyBlep.Pulse(_pulseWidth), frames);
                    break;
                default:
                    MixSines(frames);
                    break;
            }
        }

        private void MixSines(int frames)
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

        private void MixShapes<TShape>(TShape shape, int frames)
            where TShape : struct, DspPolyBlep.IShape
        {
            double[] mix = _mix;
            int samples = frames * DspHalfRateDecimator.Factor;
            Array.Clear(mix, 0, samples);
            for (int index = 0; index < MaximumTones; ++index)
            {
                ref Voice voice = ref _voices[index];
                double level = voice.Level;
                double levelStep = voice.LevelStep / DspHalfRateDecimator.Factor;
                if (level == 0d && levelStep == 0d)
                {
                    continue;
                }

                double phase = voice.Phase;
                double phaseStep = voice.PhaseStep;
                for (int sample = 0; sample < samples; ++sample)
                {
                    mix[sample] += level * shape.Sample(phase, phaseStep);
                    level += levelStep;
                    phase += phaseStep;
                    if (1d <= phase)
                    {
                        phase -= 1d;
                    }
                }

                voice.Level = level;
                voice.Phase = phase;
            }

            for (int frame = 0; frame < frames; ++frame)
            {
                int sample = frame * DspHalfRateDecimator.Factor;
                mix[frame] = _decimator.Process(mix[sample], mix[sample + 1]);
            }
        }

        private struct Voice
        {
            public SfxXoshiro256StarStar Random;
            public double Sine;
            public double Cosine;
            public double StepSine;
            public double StepCosine;
            public double Phase;
            public double PhaseStep;
            public double Weight;
            public double Level;
            public double LevelStep;
            public double TargetLevel;
            public double Walk;
            public double SmoothedWalk;
            public bool HasStarted;
        }
    }
}
