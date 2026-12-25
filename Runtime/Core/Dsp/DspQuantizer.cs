namespace WallstopStudios.DxAudio
{
    /// <summary>
    /// Control-rate pitch quantizer that snaps an input pitch in semitones relative to <see cref="BaseSemitones"/>
    /// onto the nearest note of its <see cref="Scale"/>.
    /// </summary>
    public sealed class DspQuantizer : DspSource
    {
        public const float MinimumSemitones = -128f;
        public const float MaximumSemitones = 128f;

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

        /// <summary>The notes that the output can have, in semitones above <see cref="BaseSemitones"/>. The default is <see cref="DspScale.Major"/>.</summary>
        public DspScale Scale => _scale;

        /// <summary>Most recently quantized pitch in semitones.</summary>
        public float QuantizedSemitones
        {
            get
            {
                // Read once, because TrySetScale can run on another thread.
                DspScale scale = _scale;
                return scale.Quantize(_inputSemitones, _baseSemitones);
            }
        }

        private DspScale _scale = DspScale.Major;
        private float _inputSemitones;
        private float _baseSemitones;
        private int _channels;

        public DspQuantizer()
        {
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

        /// <summary>Sets the <see cref="Scale"/> without allocating. A scale that is not valid or has no notes changes nothing.</summary>
        public bool TrySetScale(DspScale scale)
        {
            if (scale.NoteCount == 0)
            {
                return false;
            }

            _scale = scale;
            return true;
        }

        public override void Process(float[] buffer, int offset, int count, int channels)
        {
            if (buffer == null || channels <= 0 || channels != _channels || offset < 0 || count <= 0 || count % channels != 0 || buffer.Length - count < offset)
            {
                return;
            }

            float quantized = QuantizedSemitones;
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
    }
}
