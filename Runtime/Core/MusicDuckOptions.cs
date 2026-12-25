namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>What <c>MusicDuck.Create</c> builds a duck from.</summary>
    /// <remarks>
    /// A duck must say its <see cref="Holders"/>, as in <c>new MusicDuckOptions(MusicDuckHolders.One)</c>. The other defaults halve the volume of the music.
    /// Set any property, or chain <c>With*</c> methods, which each return a changed copy. A zero that you set replaces the default.
    /// </remarks>
    public struct MusicDuckOptions : IEquatable<MusicDuckOptions>
    {
        /// <summary>Options with every default and no <see cref="Holders"/>, the same as <c>new MusicDuckOptions()</c>.</summary>
        public static MusicDuckOptions Default => new();

        /// <summary>What a release means: a state that is on or off, or a claim that several things can hold. No default is safe, so <c>MusicDuck.Create</c> refuses a duck that does not say it.</summary>
        public MusicDuckHolders Holders { readonly get; set; }

        /// <summary>How loud the music stays while it is held back, from 0 to 1. The default is 0.5.</summary>
        public float VolumeScale
        {
            readonly get => _volumeScale ?? 0.5f;
            set => _volumeScale = value;
        }

        /// <summary>The cutoff of the low-pass filter, in hertz. A lower cutoff muffles more, and the default, <see cref="MusicAttenuation.OpenLowPassCutoffHz"/>, filters nothing.</summary>
        public float LowPassCutoffHz
        {
            readonly get => _lowPassCutoffHz ?? MusicAttenuation.OpenLowPassCutoffHz;
            set => _lowPassCutoffHz = value;
        }

        /// <summary>The cutoff of the high-pass filter, in hertz. A higher cutoff thins more, and the default, <see cref="MusicAttenuation.OpenHighPassCutoffHz"/>, filters nothing.</summary>
        public float HighPassCutoffHz
        {
            readonly get => _highPassCutoffHz ?? MusicAttenuation.OpenHighPassCutoffHz;
            set => _highPassCutoffHz = value;
        }

        /// <summary>How long the music takes to go down, in seconds. The default is 0.4.</summary>
        public float ApplySeconds
        {
            readonly get => _applySeconds ?? 0.4f;
            set => _applySeconds = value;
        }

        /// <summary>The shape of the way down. The default is <see cref="MusicEase.OutQuad"/>.</summary>
        public MusicEase ApplyEase
        {
            readonly get => _applyEase ?? MusicEase.OutQuad;
            set => _applyEase = value;
        }

        /// <summary>How long the music takes to come back, in seconds. The default is 0.8.</summary>
        public float ReleaseSeconds
        {
            readonly get => _releaseSeconds ?? 0.8f;
            set => _releaseSeconds = value;
        }

        /// <summary>The shape of the way back. The default is <see cref="MusicEase.InOutSine"/>.</summary>
        public MusicEase ReleaseEase
        {
            readonly get => _releaseEase ?? MusicEase.InOutSine;
            set => _releaseEase = value;
        }

        private float? _volumeScale;
        private float? _lowPassCutoffHz;
        private float? _highPassCutoffHz;
        private float? _applySeconds;
        private MusicEase? _applyEase;
        private float? _releaseSeconds;
        private MusicEase? _releaseEase;

        /// <summary>Creates options that say what a release means, and set nothing else.</summary>
        public MusicDuckOptions(MusicDuckHolders holders)
        {
            this = new();
            Holders = holders;
        }

        public readonly MusicDuckOptions WithHolders(MusicDuckHolders holders)
        {
            MusicDuckOptions copy = this;
            copy.Holders = holders;
            return copy;
        }

        public readonly MusicDuckOptions WithVolumeScale(float volumeScale)
        {
            MusicDuckOptions copy = this;
            copy.VolumeScale = volumeScale;
            return copy;
        }

        public readonly MusicDuckOptions WithLowPassCutoffHz(float lowPassCutoffHz)
        {
            MusicDuckOptions copy = this;
            copy.LowPassCutoffHz = lowPassCutoffHz;
            return copy;
        }

        public readonly MusicDuckOptions WithHighPassCutoffHz(float highPassCutoffHz)
        {
            MusicDuckOptions copy = this;
            copy.HighPassCutoffHz = highPassCutoffHz;
            return copy;
        }

        public readonly MusicDuckOptions WithApplySeconds(float applySeconds)
        {
            MusicDuckOptions copy = this;
            copy.ApplySeconds = applySeconds;
            return copy;
        }

        public readonly MusicDuckOptions WithApplyEase(MusicEase applyEase)
        {
            MusicDuckOptions copy = this;
            copy.ApplyEase = applyEase;
            return copy;
        }

        public readonly MusicDuckOptions WithReleaseSeconds(float releaseSeconds)
        {
            MusicDuckOptions copy = this;
            copy.ReleaseSeconds = releaseSeconds;
            return copy;
        }

        public readonly MusicDuckOptions WithReleaseEase(MusicEase releaseEase)
        {
            MusicDuckOptions copy = this;
            copy.ReleaseEase = releaseEase;
            return copy;
        }

        public readonly bool Equals(MusicDuckOptions other)
        {
            return Holders == other.Holders
                && VolumeScale.Equals(other.VolumeScale)
                && LowPassCutoffHz.Equals(other.LowPassCutoffHz)
                && HighPassCutoffHz.Equals(other.HighPassCutoffHz)
                && ApplySeconds.Equals(other.ApplySeconds)
                && ApplyEase == other.ApplyEase
                && ReleaseSeconds.Equals(other.ReleaseSeconds)
                && ReleaseEase == other.ReleaseEase;
        }

        public override readonly bool Equals(object obj)
        {
            return obj is MusicDuckOptions other && Equals(other);
        }

        public override readonly int GetHashCode()
        {
            DxAudioHashCode hash = new();
            hash.Add((int)Holders);
            hash.Add(VolumeScale);
            hash.Add(LowPassCutoffHz);
            hash.Add(HighPassCutoffHz);
            hash.Add(ApplySeconds);
            hash.Add((int)ApplyEase);
            hash.Add(ReleaseSeconds);
            hash.Add((int)ReleaseEase);
            return hash.ToHashCode();
        }
    }
}
