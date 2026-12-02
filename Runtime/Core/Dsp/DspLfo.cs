namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>
    /// Low-frequency control oscillator supporting sine, triangle, saw, and square waveforms with optional tempo sync.
    /// </summary>
    public sealed class DspLfo : DspSource
    {
        public const float MinimumFrequencyHz = 0.01f;
        public const float MaximumFrequencyHz = 100f;
        public const float DefaultFrequencyHz = 1f;
        public const float MinimumTempoBpm = 20f;
        public const float MaximumTempoBpm = 300f;
        public const float DefaultTempoBpm = 120f;
        public const float MinimumBeatsPerCycle = 0.0625f;
        public const float MaximumBeatsPerCycle = 32f;
        public const float DefaultBeatsPerCycle = 1f;
        public const float DefaultDepth = 1f;

        private const double TwoPi = 2d * Math.PI;

        public override string DisplayName => "LFO";

        public override DspPortKind OutputKind => DspPortKind.Control;

        /// <summary>Periodic waveform shape.</summary>
        public DspLfoWaveform Waveform
        {
            get => _waveform;
            set
            {
                if (value == DspLfoWaveform.Sine || value == DspLfoWaveform.Triangle || value == DspLfoWaveform.Saw || value == DspLfoWaveform.Square)
                {
                    _waveform = value;
                }
            }
        }

        /// <summary>Free-running frequency in hertz when <see cref="TempoSync"/> is <see langword="false"/>.</summary>
        public float FrequencyHz
        {
            get => _frequencyHz;
            set => _frequencyHz = AudioMath.ClampFinite(value, MinimumFrequencyHz, MaximumFrequencyHz, DefaultFrequencyHz);
        }

        /// <summary>When <see langword="true"/>, derives rate from <see cref="TempoBpm"/> and <see cref="BeatsPerCycle"/>.</summary>
        public bool TempoSync
        {
            get => _tempoSync;
            set => _tempoSync = value;
        }

        /// <summary>Musical tempo in beats per minute used when <see cref="TempoSync"/> is <see langword="true"/>.</summary>
        public float TempoBpm
        {
            get => _tempoBpm;
            set => _tempoBpm = AudioMath.ClampFinite(value, MinimumTempoBpm, MaximumTempoBpm, DefaultTempoBpm);
        }

        /// <summary>Number of beats per complete LFO cycle when <see cref="TempoSync"/> is <see langword="true"/>.</summary>
        public float BeatsPerCycle
        {
            get => _beatsPerCycle;
            set => _beatsPerCycle = AudioMath.ClampFinite(value, MinimumBeatsPerCycle, MaximumBeatsPerCycle, DefaultBeatsPerCycle);
        }

        /// <summary>Initial and re-triggered phase offset in [0, 1].</summary>
        public float PhaseOffset
        {
            get => _phaseOffset;
            set => _phaseOffset = AudioMath.ClampFinite(value, 0f, 1f, 0f);
        }

        /// <summary>Output amplitude scale in [0, 1].</summary>
        public float Depth
        {
            get => _depth;
            set => _depth = AudioMath.ClampFinite(value, 0f, 1f, DefaultDepth);
        }

        /// <summary>DC offset added after <see cref="Depth"/> scaling, in [-1, 1].</summary>
        public float Offset
        {
            get => _offset;
            set => _offset = AudioMath.ClampFinite(value, -1f, 1f, 0f);
        }

        /// <summary>Effective oscillation frequency in hertz accounting for <see cref="TempoSync"/>.</summary>
        public float EffectiveFrequencyHz => _tempoSync ? (_tempoBpm / 60f) / _beatsPerCycle : _frequencyHz;

        private DspLfoWaveform _waveform = DspLfoWaveform.Sine;
        private float _frequencyHz = DefaultFrequencyHz;
        private bool _tempoSync;
        private float _tempoBpm = DefaultTempoBpm;
        private float _beatsPerCycle = DefaultBeatsPerCycle;
        private float _phaseOffset;
        private float _depth = DefaultDepth;
        private float _offset;
        private int _sampleRate;
        private int _channels;
        private double _phase;
        private int _pendingTriggerFrames = -1;

        public DspLfo()
        {
            RegisterParameter(
                new DspParameterDescriptor("frequencyHz", "Frequency", MinimumFrequencyHz, MaximumFrequencyHz, DefaultFrequencyHz, DspParameterUnit.Hertz, DspPortKind.Control),
                () => _frequencyHz,
                value => FrequencyHz = value
            );
            RegisterParameter(
                new DspParameterDescriptor("tempoSync", "Tempo Sync", 0f, 1f, 0f, DspParameterUnit.None, DspPortKind.Control),
                () => _tempoSync ? 1f : 0f,
                value => TempoSync = 0.5f <= value
            );
            RegisterParameter(
                new DspParameterDescriptor("tempoBpm", "Tempo", MinimumTempoBpm, MaximumTempoBpm, DefaultTempoBpm, DspParameterUnit.BeatsPerMinute, DspPortKind.Control),
                () => _tempoBpm,
                value => TempoBpm = value
            );
            RegisterParameter(
                new DspParameterDescriptor(
                    "beatsPerCycle",
                    "Beats Per Cycle",
                    MinimumBeatsPerCycle,
                    MaximumBeatsPerCycle,
                    DefaultBeatsPerCycle,
                    DspParameterUnit.Beats,
                    DspPortKind.Control
                ),
                () => _beatsPerCycle,
                value => BeatsPerCycle = value
            );
            RegisterParameter(
                new DspParameterDescriptor("phaseOffset", "Phase Offset", 0f, 1f, 0f, DspParameterUnit.None, DspPortKind.Control),
                () => _phaseOffset,
                value => PhaseOffset = value
            );
            RegisterParameter(new DspParameterDescriptor("depth", "Depth", 0f, 1f, DefaultDepth, DspParameterUnit.None, DspPortKind.Control), () => _depth, value => Depth = value);
            RegisterParameter(new DspParameterDescriptor("offset", "Offset", -1f, 1f, 0f, DspParameterUnit.None, DspPortKind.Control), () => _offset, value => Offset = value);
        }

        private static double Evaluate(DspLfoWaveform waveform, double phase)
        {
            switch (waveform)
            {
                case DspLfoWaveform.Sine:
                    return Math.Sin(TwoPi * phase);
                case DspLfoWaveform.Triangle:
                    if (phase < 0.25d)
                    {
                        return 4d * phase;
                    }

                    if (phase < 0.75d)
                    {
                        return 2d - (4d * phase);
                    }

                    return (4d * phase) - 4d;
                case DspLfoWaveform.Saw:
                    return (2d * phase) - 1d;
                case DspLfoWaveform.Square:
                    return phase < 0.5d ? 1d : -1d;
                default:
                    return 0d;
            }
        }

        public override void Trigger(int sampleOffset)
        {
            _pendingTriggerFrames = sampleOffset < 0 ? 0 : sampleOffset;
        }

        public override void Reset()
        {
            _phase = _phaseOffset;
            if (1d <= _phase)
            {
                _phase -= Math.Floor(_phase);
            }

            _pendingTriggerFrames = -1;
        }

        public override void Process(float[] buffer, int offset, int count, int channels)
        {
            if (buffer == null || _sampleRate <= 0 || channels <= 0 || channels != _channels || offset < 0 || count <= 0 || count % channels != 0 || buffer.Length - count < offset)
            {
                return;
            }

            int frames = count / channels;
            double phaseStep = EffectiveFrequencyHz / (double)_sampleRate;
            double depth = _depth;
            double dcOffset = _offset;
            DspLfoWaveform waveform = _waveform;

            for (int frame = 0; frame < frames; ++frame)
            {
                if (_pendingTriggerFrames == 0)
                {
                    _phase = _phaseOffset;
                    if (1d <= _phase)
                    {
                        _phase -= Math.Floor(_phase);
                    }

                    _pendingTriggerFrames = -1;
                }
                else if (0 < _pendingTriggerFrames)
                {
                    --_pendingTriggerFrames;
                }

                float sample = (float)(dcOffset + (depth * Evaluate(waveform, _phase)));
                int frameStart = offset + (frame * channels);
                for (int ch = 0; ch < channels; ++ch)
                {
                    buffer[frameStart + ch] = sample;
                }

                _phase += phaseStep;
                if (1d <= _phase)
                {
                    _phase -= Math.Floor(_phase);
                }
            }
        }

        protected override void PrepareCore(int sampleRate, int maxBlockSize, int channels)
        {
            _sampleRate = sampleRate;
            _channels = channels;
            Reset();
        }
    }
}
