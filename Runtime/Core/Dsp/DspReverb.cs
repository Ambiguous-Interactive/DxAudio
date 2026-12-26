namespace WallstopStudios.DxAudio
{
    using System;
    using System.Runtime.CompilerServices;

    /// <summary>Adds a decaying room tail to the immediate dry signal.</summary>
    /// <remarks>
    /// Four delay lines feed each other at half the sample rate, and each trip through a line makes the tail quieter.
    /// Every setting can change while the tail plays: the sound moves to it in 10 ms, and the tail goes on.
    /// </remarks>
    public sealed class DspReverb : DspEffect
    {
        public const float MinimumDecaySeconds = 0.15f;
        public const float MaximumDecaySeconds = 10f;
        public const float DefaultDecaySeconds = 0.9f;
        public const float MinimumHighDecayRatio = 0.1f;
        public const float DefaultHighDecayRatio = 1f;
        public const float MinimumCrossoverHz = 500f;
        public const float MaximumCrossoverHz = 10_000f;
        public const float DefaultCrossoverHz = 3_000f;
        public const float DefaultWetLevel = 0.25f;

        private const int ReferenceRate = 24_000;
        private const float TailFloor = 1e-20f;

        // Keeps a filter off subnormal values, and is small enough for the tail's floor to remove.
        private const float FilterFloor = 1e-30f;

        private const int MaximumPassFrames = 256;

        // The tangent of the filter runs away at half the rate of the network.
        private const double MaximumCrossoverShare = 0.45;
        private const double RampSeconds = 0.01;

        // The first reflections spread across about 17 to 43 ms.
        private static readonly int[] ReferenceFrames = { 419, 563, 751, 1_031 };

        public override string DisplayName => "Reverb";

        /// <summary>The nominal time for reflections to fall by 60 dB.</summary>
        public float DecaySeconds
        {
            get => _decaySeconds;
            set => _decaySeconds = AudioMath.ClampFinite(value, MinimumDecaySeconds, MaximumDecaySeconds, DefaultDecaySeconds);
        }

        /// <summary>The part of <see cref="DecaySeconds"/> that the highs take to fall by 60 dB. One gives all frequencies the same decay.</summary>
        public float HighDecayRatio
        {
            get => _highDecayRatio;
            set => _highDecayRatio = AudioMath.ClampFinite(value, MinimumHighDecayRatio, 1f, DefaultHighDecayRatio);
        }

        /// <summary>The frequency where the lows end and the highs begin. The change is gradual, and the tail fades at a speed between the two there.</summary>
        /// <remarks>The prepared sample rate caps it at 22.5% of that rate.</remarks>
        public float CrossoverHz
        {
            get => _crossoverHz;
            set => _crossoverHz = AudioMath.ClampFinite(value, MinimumCrossoverHz, MaximumCrossoverHz, DefaultCrossoverHz);
        }

        /// <summary>The gain of the added reflections. At zero they are silent, but the room keeps filling.</summary>
        public float WetLevel
        {
            get => _wetLevel;
            set => _wetLevel = AudioMath.ClampFinite(value, 0f, 1f, DefaultWetLevel);
        }

        private bool HasEvenDecay => _decayFramesLeft == 0 && _aimedHighDecayRatio == 1f;

        private readonly DelayLine[] _lines = new DelayLine[ReferenceFrames.Length];
        private float _decaySeconds = DefaultDecaySeconds;
        private float _highDecayRatio = DefaultHighDecayRatio;
        private float _crossoverHz = DefaultCrossoverHz;
        private float _wetLevel = DefaultWetLevel;
        private float _aimedDecaySeconds;
        private float _aimedHighDecayRatio;
        private float _aimedCrossoverHz;
        private Ramp _crossover;
        private Ramp _wet;
        private int _decayFramesLeft;
        private int _wetFramesLeft;
        private int _rampFrames;
        private double _networkRate;
        private int _channels;
        private float[] _history = Array.Empty<float>();
        private float[] _filters = Array.Empty<float>();
        private float[] _feeds = Array.Empty<float>();
        private float[] _pending = Array.Empty<float>();
        private float[] _tails = Array.Empty<float>();
        private bool _hasPending;

        public DspReverb()
        {
            RegisterParameter(
                new DspParameterDescriptor("decaySeconds", "Decay", MinimumDecaySeconds, MaximumDecaySeconds, DefaultDecaySeconds, DspParameterUnit.Seconds),
                () => _decaySeconds,
                value => DecaySeconds = value
            );
            RegisterParameter(
                new DspParameterDescriptor("highDecayRatio", "High Decay Ratio", MinimumHighDecayRatio, 1f, DefaultHighDecayRatio),
                () => _highDecayRatio,
                value => HighDecayRatio = value
            );
            RegisterParameter(
                new DspParameterDescriptor("crossoverHz", "Crossover", MinimumCrossoverHz, MaximumCrossoverHz, DefaultCrossoverHz, DspParameterUnit.Hertz),
                () => _crossoverHz,
                value => CrossoverHz = value
            );
            RegisterParameter(new DspParameterDescriptor("wetLevel", "Wet Level", 0f, 1f, DefaultWetLevel), () => _wetLevel, value => WetLevel = value);
        }

        public override void Process(float[] buffer, int offset, int count, int channels)
        {
            if (buffer == null || channels <= 0 || channels != _channels || offset < 0 || count <= 0 || count % channels != 0 || buffer.Length - count < offset)
            {
                return;
            }

            AimAtSettings();
            int lineCount = _lines.Length;
            int stop = offset + count;
            while (offset < stop)
            {
                // A pass ends where a ring starts over and where a new decay is reached, so the size of a block never changes the sound.
                bool hasEvenDecay = HasEvenDecay;
                int frames = _decayFramesLeft == 0 ? MaximumPassFrames : Math.Min(_decayFramesLeft, MaximumPassFrames);
                foreach (DelayLine line in _lines)
                {
                    frames = Math.Min(frames, line.Frames - line.Position);
                }

                // Two frames of audio make one frame of the network. A block can end between them.
                int waiting = _hasPending ? 1 : 0;
                int audioFrames = Math.Min((stop - offset) / channels, 2 * frames);
                int end = offset + (audioFrames * channels);
                frames = (audioFrames + waiting) / 2;
                Reflect(buffer, offset, end, hasEvenDecay);
                for (int index = 0; index < lineCount; ++index)
                {
                    if (!hasEvenDecay)
                    {
                        FadeHighsFaster(index, frames);
                    }

                    ref DelayLine line = ref _lines[index];
                    line.Position = (line.Position + frames) % line.Frames;
                }

                _hasPending = 2 * frames < audioFrames + waiting;
                _wetFramesLeft = Math.Max(0, _wetFramesLeft - frames);
                _decayFramesLeft = Math.Max(0, _decayFramesLeft - frames);
                offset = end;
            }
        }

        public override void Reset()
        {
            AimAtSettings();
            _decayFramesLeft = 0;
            _wetFramesLeft = 0;
            _hasPending = false;
            Array.Clear(_history, 0, _history.Length);
            Array.Clear(_filters, 0, _filters.Length);
            Array.Clear(_tails, 0, _tails.Length);
            for (int index = 0, lineCount = _lines.Length; index < lineCount; ++index)
            {
                _lines[index].Position = 0;
            }
        }

        protected override void PrepareCore(int sampleRate, int maxBlockSize, int channels)
        {
            _channels = channels;
            _networkRate = sampleRate * 0.5d;
            _rampFrames = AudioMath.CeilingToInt(RampSeconds * _networkRate, 1, int.MaxValue);
            int samples = 0;
            int lineCount = _lines.Length;
            for (int index = 0; index < lineCount; ++index)
            {
                int frames = AudioMath.RoundToInt(ReferenceFrames[index] * _networkRate / ReferenceRate, 1, int.MaxValue);
                _lines[index] = new DelayLine { Start = samples, Frames = frames };
                samples = checked(samples + (frames * channels));
            }

            _history = new float[samples];
            _filters = new float[lineCount * channels];
            _feeds = new float[MaximumPassFrames * channels];
            _pending = new float[channels];
            _tails = new float[channels];
            _aimedDecaySeconds = float.NaN;
            Reset();
        }

        /// <summary>Starts to move from the present sound to each setting that changed.</summary>
        private void AimAtSettings()
        {
            if (_channels == 0)
            {
                return;
            }

            float wetLevel = _wetLevel;
            if (wetLevel != _wet.Target)
            {
                _wet.Aim(wetLevel, _wetFramesLeft, _rampFrames);
                _wetFramesLeft = _rampFrames;
            }

            float decaySeconds = _decaySeconds;
            float highDecayRatio = _highDecayRatio;
            float crossoverHz = _crossoverHz;
            bool isCrossoverAimed = crossoverHz == _aimedCrossoverHz || highDecayRatio == 1f;
            if (decaySeconds == _aimedDecaySeconds && highDecayRatio == _aimedHighDecayRatio && isCrossoverAimed)
            {
                return;
            }

            double tangent = Math.Tan(Math.PI * Math.Min(crossoverHz / _networkRate, MaximumCrossoverShare));
            float crossover = (float)(2d * tangent / (1d + tangent));
            if (HasEvenDecay)
            {
                // The filters did not run, so they hold an old sound and an old crossover.
                Array.Clear(_filters, 0, _filters.Length);
                _crossover = new Ramp { Target = crossover };
            }

            for (int index = 0, lineCount = _lines.Length; index < lineCount; ++index)
            {
                ref DelayLine line = ref _lines[index];
                line.LowGain.Aim(GainOf(line.Frames, decaySeconds), _decayFramesLeft, _rampFrames);
                line.HighGain.Aim(GainOf(line.Frames, (double)decaySeconds * highDecayRatio), _decayFramesLeft, _rampFrames);
            }

            _crossover.Aim(crossover, _decayFramesLeft, _rampFrames);
            _decayFramesLeft = _rampFrames;
            _aimedDecaySeconds = decaySeconds;
            _aimedHighDecayRatio = highDecayRatio;
            _aimedCrossoverHz = crossoverHz;
        }

        /// <summary>The gain of one trip through a line, for a tail that falls by 60 dB in <paramref name="seconds"/>.</summary>
        private float GainOf(int frames, double seconds)
        {
            return (float)Math.Pow(10d, frames * (-3d / (_networkRate * seconds)));
        }

        /// <summary>Adds the tail to the audio and feeds the lines. An uneven decay only collects the feeds, for the filters.</summary>
        private void Reflect(float[] buffer, int offset, int end, bool hasEvenDecay)
        {
            int channels = _channels;
            float[] history = _history;
            float[] feeds = _feeds;
            // A constant costs more than a local in each use on Mono.
            float floor = TailFloor;
            float gainA = _lines[0].LowGain.Target;
            float gainB = _lines[1].LowGain.Target;
            float gainC = _lines[2].LowGain.Target;
            float gainD = _lines[3].LowGain.Target;
            for (int channel = 0; channel < channels; ++channel)
            {
                int a = _lines[0].SampleAt(channel, channels);
                int b = _lines[1].SampleAt(channel, channels);
                int c = _lines[2].SampleAt(channel, channels);
                int d = _lines[3].SampleAt(channel, channels);
                int framesLeft = _wetFramesLeft;
                float wetLevel = _wet.Target;
                float first = _pending[channel];
                float tail = _tails[channel];
                int fed = channel;
                int sample = offset + channel;
                if (!_hasPending)
                {
                    first = buffer[sample];
                    buffer[sample] = first + tail;
                    sample += channels;
                }

                while (sample < end)
                {
                    ref float tapA = ref history[a];
                    ref float tapB = ref history[b];
                    ref float tapC = ref history[c];
                    ref float tapD = ref history[d];
                    float reflection = (tapA + tapB + tapC + tapD) * 0.5f;
                    float second = buffer[sample];
                    // Subtracting half the sum forms an orthogonal Householder feedback matrix.
                    float feed = ((second + first) * 0.25f) - reflection;
                    if (hasEvenDecay)
                    {
                        // Add and remove a tiny floor to suppress subnormal samples in the feedback path.
                        tapA = (((tapA + feed) * gainA) + floor) - floor;
                        tapB = (((tapB + feed) * gainB) + floor) - floor;
                        tapC = (((tapC + feed) * gainC) + floor) - floor;
                        tapD = (((tapD + feed) * gainD) + floor) - floor;
                    }
                    else
                    {
                        feeds[fed] = feed;
                        fed += channels;
                    }

                    if (0 < framesLeft)
                    {
                        --framesLeft;
                        wetLevel = _wet.At(framesLeft);
                    }

                    // The cast ends any extra precision, so a tail that waits for the next block is the same number.
                    tail = (float)(reflection * wetLevel);
                    buffer[sample] = second + tail;
                    a += channels;
                    b += channels;
                    c += channels;
                    d += channels;
                    sample += channels;
                    if (sample < end)
                    {
                        first = buffer[sample];
                        buffer[sample] = first + tail;
                        sample += channels;
                    }
                }

                _pending[channel] = first;
                _tails[channel] = tail;
            }
        }

        /// <summary>Feeds one line through a filter that splits the sound at the crossover and gives each part its own gain.</summary>
        private void FadeHighsFaster(int index, int frames)
        {
            int channels = _channels;
            float[] history = _history;
            float[] feeds = _feeds;
            float floor = TailFloor;
            float filterFloor = FilterFloor;
            DelayLine line = _lines[index];
            for (int channel = 0; channel < channels; ++channel)
            {
                int framesLeft = _decayFramesLeft;
                float crossover = _crossover.Target;
                float lowGain = line.LowGain.Target;
                float highGain = line.HighGain.Target;
                int filter = (index * channels) + channel;
                float held = _filters[filter];
                int sample = line.SampleAt(channel, channels);
                int fed = channel;
                for (int frame = 0; frame < frames; ++frame)
                {
                    if (0 < framesLeft)
                    {
                        --framesLeft;
                        crossover = _crossover.At(framesLeft);
                        lowGain = line.LowGain.At(framesLeft);
                        highGain = line.HighGain.At(framesLeft);
                    }

                    ref float tap = ref history[sample];
                    float input = tap + feeds[fed] + filterFloor;
                    // Each frame waits for the held value of the one before, so its path stays short.
                    float next = (float)(held + ((input - held) * crossover));
                    float low = (held + next) * 0.5f;
                    held = next;
                    // The cast ends any extra precision, which would keep the floor of the filter in the tail.
                    tap = (float)((low * lowGain) + ((input - low) * highGain) + floor) - floor;
                    sample += channels;
                    fed += channels;
                }

                _filters[filter] = held;
            }
        }

        private struct DelayLine
        {
            public int Start;
            public int Frames;
            public int Position;
            public Ramp LowGain;
            public Ramp HighGain;

            public readonly int SampleAt(int channel, int channels)
            {
                return Start + (Position * channels) + channel;
            }
        }

        /// <summary>A value on a straight line to its target. Only the frames that are left decide it, so no rounding error builds up.</summary>
        private struct Ramp
        {
            public float Target;

            private float _step;

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public readonly float At(int framesLeft)
            {
                return Target - (_step * framesLeft);
            }

            /// <summary>Starts a new line from where the old one is with <paramref name="framesLeft"/> frames left.</summary>
            public void Aim(float target, int framesLeft, int frames)
            {
                _step = (target - At(framesLeft)) / frames;
                Target = target;
            }
        }
    }
}
