namespace WallstopStudios.DxAudio
{
    using UnityEngine;

    /// <summary>An envelope with a gate, as an asset: attack, hold, decay, sustain and release.</summary>
    [CreateAssetMenu(fileName = "DspEnvelope", menuName = "Wallstop Studios/DxAudio/DSP/Sources/Envelope")]
    public sealed class DspEnvelopeAsset : DspSourceAsset
    {
        /// <inheritdoc cref="DspEnvelopeOptions.Output"/>
        public DspPortKind Output => _output == DspPortKind.Control ? DspPortKind.Control : DspPortKind.Audio;

        /// <inheritdoc cref="DspEnvelope.AttackSeconds"/>
        public float AttackSeconds => _attackSeconds;

        /// <inheritdoc cref="DspEnvelope.HoldSeconds"/>
        public float HoldSeconds => _holdSeconds;

        /// <inheritdoc cref="DspEnvelope.DecaySeconds"/>
        public float DecaySeconds => _decaySeconds;

        /// <inheritdoc cref="DspEnvelope.SustainLevel"/>
        public float SustainLevel => _sustainLevel;

        /// <inheritdoc cref="DspEnvelope.ReleaseSeconds"/>
        public float ReleaseSeconds => _releaseSeconds;

        /// <inheritdoc cref="DspEnvelope.Curve"/>
        public DspEnvelopeCurve Curve => _curve;

        [SerializeField]
        [Tooltip("Audio, or control for a wire into a parameter such as a gain or a pitch.")]
        private DspPortKind _output = DspPortKind.Audio;

        [Range(DspEnvelope.MinimumAttackSeconds, DspEnvelope.MaximumAttackSeconds)]
        [SerializeField]
        [Tooltip("Time in seconds from silence to 90% of the peak.")]
        private float _attackSeconds = DspEnvelope.DefaultAttackSeconds;

        [Range(DspEnvelope.MinimumHoldSeconds, DspEnvelope.MaximumHoldSeconds)]
        [SerializeField]
        [Tooltip("Time in seconds at the peak, before the decay.")]
        private float _holdSeconds = DspEnvelope.DefaultHoldSeconds;

        [Range(DspEnvelope.MinimumDecaySeconds, DspEnvelope.MaximumDecaySeconds)]
        [SerializeField]
        [Tooltip("Time in seconds of the fall to the sustain level.")]
        private float _decaySeconds = DspEnvelope.DefaultDecaySeconds;

        [Range(DspEnvelope.MinimumSustainLevel, DspEnvelope.MaximumSustainLevel)]
        [SerializeField]
        [Tooltip("Level that the envelope keeps while its gate stays open.")]
        private float _sustainLevel = DspEnvelope.DefaultSustainLevel;

        [Range(DspEnvelope.MinimumReleaseSeconds, DspEnvelope.MaximumReleaseSeconds)]
        [SerializeField]
        [Tooltip("Time in seconds of the fall to silence after the gate closes.")]
        private float _releaseSeconds = DspEnvelope.DefaultReleaseSeconds;

        [SerializeField]
        [Tooltip("Whether the envelope uses a linear or exponential curve.")]
        private DspEnvelopeCurve _curve = DspEnvelope.DefaultCurve;

        /// <summary>Builds an envelope asset in code. A value out of range moves to the nearest limit, and an invalid one becomes the default.</summary>
        public static DspEnvelopeAsset Create(in DspEnvelopeOptions options)
        {
            // The source owns the ranges, so its setters apply them.
            DspEnvelope source = NewSource(options.Output);
            source.AttackSeconds = options.AttackSeconds;
            source.HoldSeconds = options.HoldSeconds;
            source.DecaySeconds = options.DecaySeconds;
            source.SustainLevel = options.SustainLevel;
            source.ReleaseSeconds = options.ReleaseSeconds;
            source.Curve = options.Curve;
            return From(source);
        }

        /// <summary>Builds an asset with the settings of <paramref name="source"/>.</summary>
        internal static DspEnvelopeAsset From(DspEnvelope source)
        {
            DspEnvelopeAsset asset = CreateInstance<DspEnvelopeAsset>();
            asset._output = source.OutputKind;
            asset._attackSeconds = source.AttackSeconds;
            asset._holdSeconds = source.HoldSeconds;
            asset._decaySeconds = source.DecaySeconds;
            asset._sustainLevel = source.SustainLevel;
            asset._releaseSeconds = source.ReleaseSeconds;
            asset._curve = source.Curve;
            return asset;
        }

        private static DspEnvelope NewSource(DspPortKind output)
        {
            return output == DspPortKind.Control ? new DspControlEnvelope() : new DspEnvelope();
        }

        public override string Describe()
        {
            string output = Output == DspPortKind.Control ? "control" : "audio";
            string curve = _curve == DspEnvelopeCurve.Linear ? "linear" : "exponential";
            return $"{output}, {curve}, attack {_attackSeconds:0.###} s, hold {_holdSeconds:0.###} s, decay {_decaySeconds:0.###} s, "
                + $"sustain {_sustainLevel:0.###}, release {_releaseSeconds:0.###} s";
        }

        public override DspSource CreateSource()
        {
            DspEnvelope source = NewSource(Output);
            source.AttackSeconds = _attackSeconds;
            source.HoldSeconds = _holdSeconds;
            source.DecaySeconds = _decaySeconds;
            source.SustainLevel = _sustainLevel;
            source.ReleaseSeconds = _releaseSeconds;
            source.Curve = _curve;
            return source;
        }
    }
}
