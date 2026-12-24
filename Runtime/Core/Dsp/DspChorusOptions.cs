namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>What <c>DspChorusAsset.Create</c> builds an asset from.</summary>
    /// <remarks>
    /// <see cref="Default"/> and <c>new DspChorusOptions()</c> are the same value, with the defaults of <see cref="DspChorus"/>.
    /// Set any property, or chain <c>With*</c> methods, which each return a changed copy. A zero that you set replaces the default.
    /// </remarks>
    public struct DspChorusOptions : IEquatable<DspChorusOptions>
    {
        /// <summary>Options with every default, the same as <c>new DspChorusOptions()</c>.</summary>
        public static DspChorusOptions Default => new();

        /// <inheritdoc cref="DspChorus.RateHertz" path="/summary"/>
        public float RateHertz
        {
            readonly get => _rateHertz ?? DspChorus.DefaultRateHertz;
            set => _rateHertz = value;
        }

        /// <inheritdoc cref="DspChorus.DepthSeconds" path="/summary"/>
        public float DepthSeconds
        {
            readonly get => _depthSeconds ?? DspChorus.DefaultDepthSeconds;
            set => _depthSeconds = value;
        }

        /// <inheritdoc cref="DspChorus.Mix" path="/summary"/>
        public float Mix
        {
            readonly get => _mix ?? DspChorus.DefaultMix;
            set => _mix = value;
        }

        private float? _rateHertz;
        private float? _depthSeconds;
        private float? _mix;

        public readonly DspChorusOptions WithRateHertz(float rateHertz)
        {
            DspChorusOptions copy = this;
            copy.RateHertz = rateHertz;
            return copy;
        }

        public readonly DspChorusOptions WithDepthSeconds(float depthSeconds)
        {
            DspChorusOptions copy = this;
            copy.DepthSeconds = depthSeconds;
            return copy;
        }

        public readonly DspChorusOptions WithMix(float mix)
        {
            DspChorusOptions copy = this;
            copy.Mix = mix;
            return copy;
        }

        public readonly bool Equals(DspChorusOptions other)
        {
            return RateHertz.Equals(other.RateHertz) && DepthSeconds.Equals(other.DepthSeconds) && Mix.Equals(other.Mix);
        }

        public override readonly bool Equals(object obj)
        {
            return obj is DspChorusOptions other && Equals(other);
        }

        public override readonly int GetHashCode()
        {
            DxAudioHashCode hash = new();
            hash.Add(RateHertz);
            hash.Add(DepthSeconds);
            hash.Add(Mix);
            return hash.ToHashCode();
        }
    }
}
