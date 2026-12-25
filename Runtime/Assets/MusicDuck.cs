namespace WallstopStudios.DxAudio
{
    using System;
    using UnityEngine;

    /// <summary>One reason the music is held back, and how far: a dialogue, a menu, a level ending.</summary>
    /// <remarks>
    /// Taken with <see cref="MusicPlayer.Duck"/> and released with the lease that returns. Every live duck
    /// composes into the most restrictive of each setting, so systems duck and release independently.
    /// </remarks>
    [CreateAssetMenu(fileName = "MusicDuck", menuName = "Wallstop Studios/DxAudio/Music Duck")]
    public sealed class MusicDuck : ScriptableObject, IMusicDuckReason, ISerializationCallbackReceiver
    {
        private const int CurrentEaseVersion = 1;

        public MusicDuckHolders Holders => _holders;

        public float ApplySeconds => _applySeconds;

        public MusicEase ApplyEase => _applyEase;

        public float ReleaseSeconds => _releaseSeconds;

        public MusicEase ReleaseEase => _releaseEase;

        public MusicAttenuation Attenuation => new(_volumeScale, _lowPassCutoffHz, _highPassCutoffHz);

        [SerializeField]
        [Tooltip(
            "One: a state that is on or off, such as a menu; asserting it again changes nothing and one release "
                + "ends it. Many: a claim several things can make at once, such as two speakers; the music "
                + "stays down until the last releases."
        )]
        private MusicDuckHolders _holders = MusicDuckHolders.One;

        [Range(0f, 1f)]
        [SerializeField]
        [Tooltip("Multiplier on the music's gain while held. The player's own volume setting is separate.")]
        private float _volumeScale = MusicDuckOptions.Default.VolumeScale;

        [Range(MusicAttenuation.OpenHighPassCutoffHz, MusicAttenuation.OpenLowPassCutoffHz)]
        [SerializeField]
        [Tooltip("Lower muffles more. 22000 leaves the low-pass doing nothing.")]
        private float _lowPassCutoffHz = MusicDuckOptions.Default.LowPassCutoffHz;

        [Range(MusicAttenuation.OpenHighPassCutoffHz, MusicAttenuation.OpenLowPassCutoffHz)]
        [SerializeField]
        [Tooltip("Higher thins more. 10 leaves the high-pass doing nothing.")]
        private float _highPassCutoffHz = MusicDuckOptions.Default.HighPassCutoffHz;

        [Min(0f)]
        [SerializeField]
        private float _applySeconds = MusicDuckOptions.Default.ApplySeconds;

        [SerializeField]
        private MusicEase _applyEase = MusicDuckOptions.Default.ApplyEase;

        [Min(0f)]
        [SerializeField]
        private float _releaseSeconds = MusicDuckOptions.Default.ReleaseSeconds;

        [SerializeField]
        private MusicEase _releaseEase = MusicDuckOptions.Default.ReleaseEase;

        // Zero means the asset was written before the Unknown sentinel, when Linear was zero.
        [SerializeField]
        [HideInInspector]
        private int _easeVersion = CurrentEaseVersion;

        /// <summary>Builds a duck in code, for tests and for games that author audio at runtime. It holds the volume and cutoffs that play.</summary>
        /// <exception cref="ArgumentException"><see cref="MusicDuckOptions.Holders"/> is not set.</exception>
        public static MusicDuck Create(in MusicDuckOptions options)
        {
            if (options.Holders != MusicDuckHolders.One && options.Holders != MusicDuckHolders.Many)
            {
                throw new ArgumentException("Say who can hold the duck, as in new MusicDuckOptions(MusicDuckHolders.One).", nameof(options));
            }

            // The attenuation owns the ranges, and the ramp owns the durations.
            MusicAttenuation attenuation = new(options.VolumeScale, options.LowPassCutoffHz, options.HighPassCutoffHz);
            MusicDuck duck = CreateInstance<MusicDuck>();
            duck._holders = options.Holders;
            duck._volumeScale = attenuation.volumeScale;
            duck._lowPassCutoffHz = attenuation.lowPassCutoffHz;
            duck._highPassCutoffHz = attenuation.highPassCutoffHz;
            duck._applySeconds = MusicRamp.ClampDuration(options.ApplySeconds);
            duck._applyEase = options.ApplyEase;
            duck._releaseSeconds = MusicRamp.ClampDuration(options.ReleaseSeconds);
            duck._releaseEase = options.ReleaseEase;
            return duck;
        }

        /// <inheritdoc />
        public void OnAfterDeserialize()
        {
            _applySeconds = MusicRamp.ClampDuration(_applySeconds);
            _releaseSeconds = MusicRamp.ClampDuration(_releaseSeconds);
            if (CurrentEaseVersion <= _easeVersion)
            {
                return;
            }

            _applyEase = MusicEasing.FromStoredBeforeUnknown((int)_applyEase);
            _releaseEase = MusicEasing.FromStoredBeforeUnknown((int)_releaseEase);
            _easeVersion = CurrentEaseVersion;
        }

        /// <inheritdoc />
        public void OnBeforeSerialize() { }

        public override string ToString()
        {
            return name;
        }
    }
}
