namespace WallstopStudios.DxAudio
{
    using System;
    using System.Threading;

    /// <summary>Sustained source: up to 64 tones of one waveform, each with its own pitch, level and slow level drift.</summary>
    /// <remarks>
    /// A sine tone is a rotating phasor, so a sample costs a few multiplications and no trigonometry. The other waveforms
    /// share the band-limited shapes of <see cref="DspPolyBlepOscillator"/>, and one low-pass filter for the whole bank,
    /// or two when it is wide. The level of each tone follows its own seeded mean-reverting walk, the one
    /// <see cref="DspDrift"/> uses, with one more pole at the same time constant. Without that pole the walk is rough
    /// enough to add noise around a pure tone. Levels move in straight lines across 10 ms segments counted from
    /// <see cref="Reset"/>, so a seed swells the same way for every block size and for every sample rate that is a multiple
    /// of 100 Hz. The levels are divided by the sum of the authored amplitudes, and drift only lowers them, so the bank
    /// never peaks higher than one tone at the same <see cref="Gain"/>, whatever the <see cref="StereoWidth"/>. The tones of
    /// one note start spread out, so a detuned stack starts about as loud as it goes on. Before <see cref="DetuneCents"/>, a
    /// gap of half a semitone or more between two neighboring tones starts a new note. Each note starts where one tone
    /// would, so sines start without a click. Tones at one pitch never beat, so they stay below one tone: seven equal sines
    /// without drift by 8.5 dB. When they lose their detuning in the middle of a beat, join late or drift, their pitches move
    /// by up to 2 Hz for about a second, until they are that loud again. So they never cancel for long, neither in one
    /// channel nor in a mono mix of both. The cost grows with the tones that sound. Silent ones cost almost nothing, so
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

        // Tones closer than this need more than 100 s for one beat, so they count as one pitch.
        private const double UnisonHz = 0.01d;

        // Ends a full cancellation in about half a second. A tone turns within its side and along with it, so by up to twice as much.
        private const double MaximumTurnHz = 1d;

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

        /// <summary>
        /// How far the tones move apart on a stereo output, in [0, 1]. At 0 all are in the center. At 1 neighbors in pitch
        /// take turns on the far left and the far right. The side with the louder tones stays closer to the center, so the
        /// channels are equally loud. Every other output ignores it.
        /// </summary>
        public float StereoWidth
        {
            get => _stereoWidth;
            set => _stereoWidth = AudioMath.ClampFinite(value, 0f, 1f, 0f);
        }

        /// <summary>Number of authored tones, in [1, 64].</summary>
        public int ToneCount => _toneCount;

        /// <summary>Whether this segment has a side signal, or the filter still holds the end of one.</summary>
        private bool IsWide => 0 < _sideSegments;

        private DspWaveform _waveform = DefaultWaveform;
        private float _baseFrequencyHz = DefaultBaseFrequencyHz;
        private float _pulseWidth = DspPolyBlepOscillator.DefaultPulseWidth;
        private float _gain = DefaultGain;
        private float _detuneCents;
        private float _driftDepth;
        private float _driftSeconds = DefaultDriftSeconds;
        private float _stereoWidth;
        private readonly DspTone[] _tones = new DspTone[MaximumTones];
        private int _toneCount;
        private readonly DspTone[] _tunedTones = new DspTone[MaximumTones];

        private readonly Voice[] _voices = new Voice[MaximumTones];
        private readonly int[] _sortedVoices = new int[MaximumTones];
        private readonly int[] _voicesByPitch = new int[MaximumTones];
        private readonly int[] _startingVoices = new int[MaximumTones];
        private SfxXoshiro256StarStar _startPhaseRandom;
        private readonly DspHalfRateDecimator _midFilter = new();
        private readonly DspHalfRateDecimator _sideFilter = new();
        private double[] _mid = Array.Empty<double>();
        private double[] _side = Array.Empty<double>();
        private int _sortedCount;
        private int _sampleRate;
        private int _channels;
        private int _segmentFrames;
        private int _segmentFrame;
        private int _sideSegments;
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
            RegisterParameter(
                new DspParameterDescriptor("stereoWidth", "Stereo Width", 0f, 1f, 0f, DspParameterUnit.None, DspPortKind.Control),
                () => _stereoWidth,
                value => StereoWidth = value
            );
        }

        /// <summary>A tonic, a fifth and a ninth: an open pad that fits a major or a minor key.</summary>
        internal static DspTone[] CreateDefaultTones()
        {
            return new DspTone[] { new DspTone(1f, 1f), new DspTone(1.5f, 0.5f), new DspTone(2.25f, 0.25f) };
        }

        /// <summary>Why <see cref="TrySetTones"/> refuses all of <paramref name="tones"/>, as one sentence, or empty when it accepts them.</summary>
        internal static string FindProblem(DspTone[] tones)
        {
            int count = tones?.Length ?? 0;
            if (AreTonesValid(tones, count))
            {
                return string.Empty;
            }

            if (count == 0 || MaximumTones < count)
            {
                return $"A tone bank has 1 to {MaximumTones} tones, not {count}.";
            }

            for (int index = 0; index < count; ++index)
            {
                DspTone tone = tones[index];
                if (!tone.IsValid)
                {
                    return FormattableString.Invariant(
                        $"Tone {index + 1} of {count} needs a finite ratio above 0 and a finite amplitude of at least 0, not {tone.Ratio} and {tone.Amplitude}."
                    );
                }
            }

            return "At least one tone needs an amplitude above 0.";
        }

        /// <summary>Whether <see cref="TrySetTones"/> accepts the first <paramref name="count"/> entries of <paramref name="tones"/>.</summary>
        private static bool AreTonesValid(DspTone[] tones, int count)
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

        private static void Decimate(DspHalfRateDecimator filter, double[] mix, int frames)
        {
            for (int frame = 0; frame < frames; ++frame)
            {
                int sample = frame * DspHalfRateDecimator.Factor;
                mix[frame] = filter.Process(mix[sample], mix[sample + 1]);
            }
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
                if (IsWide)
                {
                    for (int frame = 0; frame < frames; ++frame)
                    {
                        buffer[position] = (float)((_mid[frame] - _side[frame]) * gain);
                        buffer[position + 1] = (float)((_mid[frame] + _side[frame]) * gain);
                        position += channels;
                    }
                }
                else
                {
                    for (int frame = 0; frame < frames; ++frame)
                    {
                        float output = (float)(_mid[frame] * gain);
                        for (int channel = 0; channel < channels; ++channel)
                        {
                            buffer[position + channel] = output;
                        }

                        position += channels;
                    }
                }

                _segmentFrame = (_segmentFrame + frames) % _segmentFrames;
            }
        }

        public override void Reset()
        {
            SeedStreams(Seed);
            _midFilter.Reset();
            _sideFilter.Reset();
            _segmentFrame = 0;
            _sideSegments = 0;
            _started = false;
            for (int index = 0; index < MaximumTones; ++index)
            {
                ref Voice voice = ref _voices[index];
                voice.Mid.Target = 0d;
                voice.Side.Target = 0d;
                voice.HasStarted = false;
            }
        }

        protected override void PrepareCore(int sampleRate, int maxBlockSize, int channels)
        {
            _sampleRate = sampleRate;
            _channels = channels;
            _segmentFrames = Math.Max(1, sampleRate / SegmentsPerSecond);
            int capacity = _segmentFrames * DspHalfRateDecimator.Factor;
            if (_mid.Length != capacity)
            {
                _mid = new double[capacity];
                _side = new double[capacity];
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
            _sortedCount = 0;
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

                voice.FrequencyHz = frequencyHz;
                voice.UpdateStep(_sampleRate);
                voice.Weight = tone.Amplitude / amplitudeSum;
                voice.Ratio = tone.Ratio;

                int slot = _sortedCount;
                while (0 < slot && voice.Ratio < _voices[_sortedVoices[slot - 1]].Ratio)
                {
                    _sortedVoices[slot] = _sortedVoices[slot - 1];
                    --slot;
                }

                _sortedVoices[slot] = index;

                // Detuning can move a tone past another one, so the pitches have an order of their own.
                slot = _sortedCount;
                while (0 < slot && voice.FrequencyHz < _voices[_voicesByPitch[slot - 1]].FrequencyHz)
                {
                    _voicesByPitch[slot] = _voicesByPitch[slot - 1];
                    --slot;
                }

                _voicesByPitch[slot] = index;
                ++_sortedCount;
            }

            // Neighbors in pitch take turns on the two sides, so the copies of one note stay around the center.
            for (int slot = 0; slot < _sortedCount; ++slot)
            {
                _voices[_sortedVoices[slot]].IsLeft = slot % 2 == 0;
            }
        }

        /// <summary>Starts the drift and the phase of each voice that sounds for the first time.</summary>
        private void StartVoices()
        {
            int count = 0;
            for (int slot = 0; slot < _sortedCount; ++slot)
            {
                int index = _sortedVoices[slot];
                ref Voice voice = ref _voices[index];
                if (voice.HasStarted)
                {
                    continue;
                }

                DrawGaussianPair(ref voice, out double first, out double second);
                voice.SmoothedWalk = SmoothedDeviation * first;
                voice.Walk = voice.SmoothedWalk + (SmoothedDeviation * second);
                voice.HasStarted = true;

                /*
                    The first tones start at their level. One that joins later fades in from silence. All start in the
                    center, where their sum starts at zero, and move apart within the first segment.
                */
                voice.Level = DriftedLevel(in voice);
                voice.Mid.Target = _started ? 0d : voice.Level;
                _startingVoices[count] = index;
                ++count;
            }

            _started = true;

            // From the lowest voice to the highest, a wide gap ends one note and starts the next.
            int noteStart = 0;
            for (int slot = 1; slot <= count; ++slot)
            {
                if (slot == count || _voices[_startingVoices[slot - 1]].Ratio * HalfSemitoneRatio <= _voices[_startingVoices[slot]].Ratio)
                {
                    SpreadNote(noteStart, slot);
                    noteStart = slot;
                }
            }
        }

        /// <summary>Sets the phases of the starting voices from <paramref name="start"/> up to <paramref name="end"/>, which play one note.</summary>
        /// <remarks>
        /// Equal phases would add up to a loud spike, and random ones to anything between silence and that spike. So the
        /// voices of each side add up their powers, and so do the two sides. Then every mix of the sides starts at the level
        /// it keeps on average, whatever the level of each voice. In their own order the voices would sweep through the
        /// detuning like one tone, so the seed shuffles them. Then the whole note turns until the sum of its fundamentals is
        /// at phase 0, where one tone starts.
        /// </remarks>
        private void SpreadNote(int start, int end)
        {
            WaveSum left = new();
            WaveSum right = new();
            for (int slot = start; slot < end; ++slot)
            {
                int remaining = end - slot;
                int pick = slot + AudioMath.TruncateToInt(_startPhaseRandom.NextDouble() * remaining, 0, remaining - 1);
                int index = _startingVoices[pick];
                _startingVoices[pick] = _startingVoices[slot];
                _startingVoices[slot] = index;

                ref Voice voice = ref _voices[index];
                voice.Phase = voice.IsLeft ? left.Add(voice.Level) : right.Add(voice.Level);
            }

            WaveSum note = left;
            double rightTurn = note.Add(Math.Sqrt(right.Power)) - right.Phase;

            // Powers add up in either direction, so the seed picks one. Without this, a pair would always beat the same way.
            double direction = _startPhaseRandom.NextDouble() < 0.5d ? -1d : 1d;
            for (int slot = start; slot < end; ++slot)
            {
                // A wave moves its sum by at most a quarter cycle, so this many whole cycles keep the phase positive.
                ref Voice voice = ref _voices[_startingVoices[slot]];
                double turn = voice.IsLeft ? 0d : rightTurn;
                voice.Phase = ((direction * (voice.Phase + turn - note.Phase)) + MaximumTones) % 1d;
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
                if (voice.Weight == 0d && voice.Mid.Target == 0d)
                {
                    // Silent, with no fade left. Its walk waits, which changes no other tone.
                    voice.Level = 0d;
                    continue;
                }

                // Rounding stretches the phasor over hours, which would lift the peak above the gain.
                double lengthCorrection = 1.5d - (0.5d * ((voice.Sine * voice.Sine) + (voice.Cosine * voice.Cosine)));
                voice.Sine *= lengthCorrection;
                voice.Cosine *= lengthCorrection;

                DrawGaussianPair(ref voice, out double gaussian, out _);
                voice.Walk = (voice.Walk * decay) + (innovation * gaussian);
                voice.SmoothedWalk += (1d - decay) * (voice.Walk - voice.SmoothedWalk);
                voice.Level = DriftedLevel(in voice);
            }

            HoldUnisons();

            // One more segment after the last side signal empties the filter.
            _sideSegments = Math.Max(0, _sideSegments - 1);
            FindPans(out Pan left, out Pan right);
            for (int index = 0; index < MaximumTones; ++index)
            {
                ref Voice voice = ref _voices[index];
                Pan pan = voice.IsLeft ? left : right;
                voice.Mid.Aim(voice.Level * pan.Mid, _segmentFrames);
                voice.Side.Aim(voice.Level * pan.Side, _segmentFrames);
                if (voice.Side.IsAudible)
                {
                    _sideSegments = 2;
                }
            }
        }

        /// <summary>Keeps the tones of each pitch as loud as they started, for as long as they share it.</summary>
        /// <remarks>
        /// Tones at one pitch keep their phases, so a stack that lost its detuning in the middle of a beat would stay silent.
        /// So the tones turn toward their sum while it is too quiet, and away from it while it is too loud. The two sides
        /// turn in the same way toward the sum of both, so a mono mix does not cancel either. A turn is a small change of
        /// pitch that ends as the level arrives.
        /// </remarks>
        private void HoldUnisons()
        {
            int start = 0;
            while (start < _sortedCount)
            {
                double frequencyHz = _voices[_voicesByPitch[start]].FrequencyHz;
                int end = start + 1;
                while (end < _sortedCount && _voices[_voicesByPitch[end]].FrequencyHz - frequencyHz < UnisonHz)
                {
                    ++end;
                }

                HoldUnison(start, end);
                start = end;
            }
        }

        /// <summary>Turns the voices from slot <paramref name="start"/> up to <paramref name="end"/>, which play one pitch.</summary>
        private void HoldUnison(int start, int end)
        {
            UnisonSum left = new();
            UnisonSum right = new();
            bool isAlone = end - start == 1;
            for (int slot = start; slot < end && !isAlone; ++slot)
            {
                ref Voice voice = ref _voices[_voicesByPitch[slot]];
                if (_waveform != DspWaveform.Sine)
                {
                    double angle = 2d * Math.PI * voice.Phase;
                    voice.Sine = Math.Sin(angle);
                    voice.Cosine = Math.Cos(angle);
                }

                ref UnisonSum side = ref voice.IsLeft ? ref left : ref right;
                side.Add(voice.Level * voice.Sine, voice.Level * voice.Cosine);
            }

            UnisonSum both = new();
            both.Add(left.Sine, left.Cosine);
            both.Add(right.Sine, right.Cosine);
            double leftTurnHz = both.TurnHz(left.Sine, left.Cosine);
            double rightTurnHz = both.TurnHz(right.Sine, right.Cosine);
            for (int slot = start; slot < end; ++slot)
            {
                ref Voice voice = ref _voices[_voicesByPitch[slot]];
                double turnHz = voice.IsLeft ? leftTurnHz + left.TurnHz(voice.Sine, voice.Cosine) : rightTurnHz + right.TurnHz(voice.Sine, voice.Cosine);
                if (voice.TurnHz != turnHz)
                {
                    voice.TurnHz = turnHz;
                    voice.UpdateStep(_sampleRate);
                }
            }
        }

        private double DriftedLevel(in Voice voice)
        {
            // Maps the walk smoothly into (0, 1), so the level never clips flat at either end.
            double walk = voice.SmoothedWalk;
            double swell = 0.5d + ((0.5d * walk) / Math.Sqrt(0.5d + (walk * walk)));
            return voice.Weight * (1d - (_driftDepth * swell));
        }

        /// <summary>Finds where the voices of each side sit in the stereo field at the end of this segment.</summary>
        /// <remarks>
        /// The side with more power sits closer to the center, just so much that both channels end up with the same power.
        /// The levels in one channel then add up to at most the levels of all voices plus <c>lean</c>, so dividing by 1 plus
        /// <c>lean</c> keeps the peak of one tone.
        /// </remarks>
        private void FindPans(out Pan left, out Pan right)
        {
            double leftLevel = 0d;
            double leftPower = 0d;
            double rightLevel = 0d;
            double rightPower = 0d;
            for (int slot = 0; slot < _sortedCount; ++slot)
            {
                ref Voice voice = ref _voices[_sortedVoices[slot]];
                if (voice.IsLeft)
                {
                    leftLevel += voice.Level;
                    leftPower += voice.Level * voice.Level;
                }
                else
                {
                    rightLevel += voice.Level;
                    rightPower += voice.Level * voice.Level;
                }
            }

            double loudest = Math.Max(leftPower, rightPower);
            if (loudest == 0d)
            {
                left = new Pan(0d, 1d);
                right = left;
                return;
            }

            double width = _channels == 2 ? _stereoWidth : 0d;
            double leftPlace = -width * rightPower / loudest;
            double rightPlace = width * leftPower / loudest;
            double lean = 0.5d * Math.Abs((leftLevel * leftPlace) + (rightLevel * rightPlace));
            double gain = 1d / (1d + lean);
            left = new Pan(leftPlace, gain);
            right = new Pan(rightPlace, gain);
        }

        /// <summary>
        /// Adds up the voices for the next <paramref name="frames"/> frames at the start of <see cref="_mid"/>, and of
        /// <see cref="_side"/> when the bank is wide.
        /// </summary>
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
            double[] mid = _mid;
            double[] side = _side;
            bool isWide = IsWide;

            // Sines need no filter, and nothing old may come out of one when the waveform changes back.
            _midFilter.Reset();
            _sideFilter.Reset();
            Array.Clear(mid, 0, frames);
            if (isWide)
            {
                Array.Clear(side, 0, frames);
            }

            for (int index = 0; index < MaximumTones; ++index)
            {
                ref Voice voice = ref _voices[index];
                if (!voice.Mid.IsAudible)
                {
                    continue;
                }

                double midLevel = voice.Mid.Level;
                double midStep = voice.Mid.Step;
                double sideLevel = voice.Side.Level;
                double sideStep = voice.Side.Step;
                double sine = voice.Sine;
                double cosine = voice.Cosine;
                double stepSine = voice.StepSine;
                double stepCosine = voice.StepCosine;
                for (int frame = 0; frame < frames; ++frame)
                {
                    mid[frame] += midLevel * sine;
                    midLevel += midStep;
                    if (isWide)
                    {
                        side[frame] += sideLevel * sine;
                        sideLevel += sideStep;
                    }

                    double nextSine = (sine * stepCosine) + (cosine * stepSine);
                    cosine = (cosine * stepCosine) - (sine * stepSine);
                    sine = nextSine;
                }

                voice.Mid.Level = midLevel;
                voice.Side.Level = sideLevel;
                voice.Sine = sine;
                voice.Cosine = cosine;
            }
        }

        private void MixShapes<TShape>(TShape shape, int frames)
            where TShape : struct, DspPolyBlep.IShape
        {
            double[] mid = _mid;
            double[] side = _side;
            int samples = frames * DspHalfRateDecimator.Factor;
            bool isWide = IsWide;
            Array.Clear(mid, 0, samples);
            if (isWide)
            {
                Array.Clear(side, 0, samples);
            }

            for (int index = 0; index < MaximumTones; ++index)
            {
                ref Voice voice = ref _voices[index];
                if (!voice.Mid.IsAudible)
                {
                    continue;
                }

                double midLevel = voice.Mid.Level;
                double midStep = voice.Mid.Step / DspHalfRateDecimator.Factor;
                double sideLevel = voice.Side.Level;
                double sideStep = voice.Side.Step / DspHalfRateDecimator.Factor;
                double phase = voice.Phase;
                double phaseStep = voice.PhaseStep;
                for (int sample = 0; sample < samples; ++sample)
                {
                    double wave = shape.Sample(phase, phaseStep);
                    mid[sample] += midLevel * wave;
                    midLevel += midStep;
                    if (isWide)
                    {
                        side[sample] += sideLevel * wave;
                        sideLevel += sideStep;
                    }

                    phase += phaseStep;
                    if (1d <= phase)
                    {
                        phase -= 1d;
                    }
                }

                voice.Mid.Level = midLevel;
                voice.Side.Level = sideLevel;
                voice.Phase = phase;
            }

            Decimate(_midFilter, mid, frames);
            if (isWide)
            {
                Decimate(_sideFilter, side, frames);
            }
        }

        /// <summary>A sum of waves that adds up their powers: each starts a quarter cycle past the sum of those before it.</summary>
        private struct WaveSum
        {
            /// <summary>The phase of the sum, in cycles.</summary>
            public double Phase;

            public double Power;

            /// <returns>The phase at which the new wave starts.</returns>
            public double Add(double level)
            {
                double phase = Phase + 0.25d;
                Phase += Math.Atan2(level, Math.Sqrt(Power)) / (2d * Math.PI);
                Power += level * level;
                return phase;
            }
        }

        /// <summary>The sum of waves that share one pitch.</summary>
        private struct UnisonSum
        {
            public double Sine;
            public double Cosine;

            /// <summary>The power of the sum when the waves neither help nor cancel each other.</summary>
            private double _power;
            private bool _isAheadInLine;

            public void Add(double sine, double cosine)
            {
                Sine += sine;
                Cosine += cosine;
                _power += (sine * sine) + (cosine * cosine);
            }

            /// <returns>The change of pitch that turns one of the waves toward a sum that is too quiet, or away from one that is too loud.</returns>
            /// <remarks>Waves exactly in line with the sum are ahead by turns. If they all turned the same way, they would stay in line.</remarks>
            public double TurnHz(double sine, double cosine)
            {
                if (_power == 0d)
                {
                    return 0d;
                }

                double power = (Sine * Sine) + (Cosine * Cosine);
                double turnHz = MaximumTurnHz * (_power - power) / (_power + power);
                double lag = (Sine * cosine) - (Cosine * sine);
                if (lag == 0d)
                {
                    _isAheadInLine = !_isAheadInLine;
                }

                bool isAhead = lag < 0d || (lag == 0d && _isAheadInLine);
                return isAhead ? -turnHz : turnHz;
            }
        }

        /// <summary>The gains for a place in the stereo field, from -1 at the far left to 1 at the far right. Every place is equally loud.</summary>
        private readonly struct Pan
        {
            /// <summary>The gain in the average of the two channels.</summary>
            public readonly double Mid;

            /// <summary>The gain in half of their difference, right minus left.</summary>
            public readonly double Side;

            public Pan(double place, double gain)
            {
                double left = Math.Sqrt(1d - place);
                double right = Math.Sqrt(1d + place);
                Mid = gain * 0.5d * (right + left);
                Side = gain * 0.5d * (right - left);
            }
        }

        /// <summary>A level that moves in a straight line across one segment.</summary>
        private struct Ramp
        {
            public readonly bool IsAudible => Level != 0d || Step != 0d;

            public double Level;
            public double Step;
            public double Target;

            /// <summary>Starts a segment at the last target, toward the next one.</summary>
            public void Aim(double target, int frames)
            {
                Level = Target;
                Target = target;
                Step = (Target - Level) / frames;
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
            public double FrequencyHz;
            public double TurnHz;
            public double Weight;
            public double Ratio;
            public double Level;
            public bool IsLeft;
            public Ramp Mid;
            public Ramp Side;
            public double Walk;
            public double SmoothedWalk;
            public bool HasStarted;

            public void UpdateStep(int sampleRate)
            {
                // A turn can slow the lowest tones to a stop, but a wave must not run backward.
                double frequencyHz = Math.Max(0d, FrequencyHz + TurnHz);
                double angle = (2d * Math.PI * frequencyHz) / sampleRate;
                StepSine = Math.Sin(angle);
                StepCosine = Math.Cos(angle);
                PhaseStep = frequencyHz / (DspHalfRateDecimator.Factor * (double)sampleRate);
            }
        }
    }
}
