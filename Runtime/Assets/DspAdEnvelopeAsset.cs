namespace WallstopStudios.DxAudio
{
    using UnityEngine;

    /// <summary>An attack-decay envelope generator asset with linear or exponential curves.</summary>
    [CreateAssetMenu(fileName = "DspAdEnvelope", menuName = "Wallstop Studios/DxAudio/DSP/Sources/AD Envelope")]
    public sealed class DspAdEnvelopeAsset : DspSourceAsset
    {
        /// <summary>Time in seconds from trigger until the envelope reaches 90% of peak.</summary>
        public float AttackSeconds => _attackSeconds;

        /// <summary>Linear decay duration or exponential T60 time, in seconds.</summary>
        public float DecaySeconds => _decaySeconds;

        /// <summary>The curve used for attack and decay stages.</summary>
        public DspEnvelopeCurve Curve => _curve;

        [Range(DspAdEnvelope.MinimumAttackSeconds, DspAdEnvelope.MaximumAttackSeconds)]
        [SerializeField]
        [Tooltip("Attack rise time in seconds (0 to 90% of peak).")]
        private float _attackSeconds = DspAdEnvelope.DefaultAttackSeconds;

        [Range(DspAdEnvelope.MinimumDecaySeconds, DspAdEnvelope.MaximumDecaySeconds)]
        [SerializeField]
        [Tooltip("Linear decay duration or exponential T60 decay time, in seconds.")]
        private float _decaySeconds = DspAdEnvelope.DefaultDecaySeconds;

        [SerializeField]
        [Tooltip("Whether the envelope uses a linear or exponential curve.")]
        private DspEnvelopeCurve _curve = DspEnvelopeCurve.Exponential;

        /// <summary>Builds an AD envelope asset in code.</summary>
        public static DspAdEnvelopeAsset Create(
            float attackSeconds = DspAdEnvelope.DefaultAttackSeconds,
            float decaySeconds = DspAdEnvelope.DefaultDecaySeconds,
            DspEnvelopeCurve curve = DspEnvelopeCurve.Exponential
        )
        {
            DspAdEnvelopeAsset asset = CreateInstance<DspAdEnvelopeAsset>();
            asset._attackSeconds = AudioMath.ClampFinite(attackSeconds, DspAdEnvelope.MinimumAttackSeconds, DspAdEnvelope.MaximumAttackSeconds, DspAdEnvelope.DefaultAttackSeconds);
            asset._decaySeconds = AudioMath.ClampFinite(decaySeconds, DspAdEnvelope.MinimumDecaySeconds, DspAdEnvelope.MaximumDecaySeconds, DspAdEnvelope.DefaultDecaySeconds);
            asset._curve = curve == DspEnvelopeCurve.Linear || curve == DspEnvelopeCurve.Exponential ? curve : DspEnvelopeCurve.Exponential;
            return asset;
        }

        public override string Describe()
        {
            string curve = _curve == DspEnvelopeCurve.Linear ? "linear" : "exponential";
            return $"{curve}, attack {_attackSeconds:0.###} s, decay {_decaySeconds:0.###} s";
        }

        public override DspSource CreateSource()
        {
            return new DspAdEnvelope
            {
                AttackSeconds = _attackSeconds,
                DecaySeconds = _decaySeconds,
                Curve = _curve,
            };
        }
    }
}
