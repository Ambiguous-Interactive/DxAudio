namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>What <c>DspDelayAsset.Create</c> builds an asset from.</summary>
    /// <remarks>
    /// <see cref="Default"/> and <c>new DspDelayOptions()</c> are the same value, with the defaults of <see cref="DspDelay"/>.
    /// Set any property, or chain <c>With*</c> methods, which each return a changed copy. A zero that you set replaces the default.
    /// </remarks>
    public struct DspDelayOptions : IEquatable<DspDelayOptions>
    {
        /// <summary>Options with every default, the same as <c>new DspDelayOptions()</c>.</summary>
        public static DspDelayOptions Default => new();

        /// <inheritdoc cref="DspDelay.DelaySeconds" path="/summary"/>
        public float DelaySeconds
        {
            readonly get => _delaySeconds ?? DspDelay.DefaultDelaySeconds;
            set => _delaySeconds = value;
        }

        /// <inheritdoc cref="DspDelay.Feedback" path="/summary"/>
        public float Feedback
        {
            readonly get => _feedback ?? DspDelay.DefaultFeedback;
            set => _feedback = value;
        }

        /// <inheritdoc cref="DspDelay.EchoLevel" path="/summary"/>
        public float EchoLevel
        {
            readonly get => _echoLevel ?? DspDelay.DefaultEchoLevel;
            set => _echoLevel = value;
        }

        private float? _delaySeconds;
        private float? _feedback;
        private float? _echoLevel;

        public readonly DspDelayOptions WithDelaySeconds(float delaySeconds)
        {
            DspDelayOptions copy = this;
            copy.DelaySeconds = delaySeconds;
            return copy;
        }

        public readonly DspDelayOptions WithFeedback(float feedback)
        {
            DspDelayOptions copy = this;
            copy.Feedback = feedback;
            return copy;
        }

        public readonly DspDelayOptions WithEchoLevel(float echoLevel)
        {
            DspDelayOptions copy = this;
            copy.EchoLevel = echoLevel;
            return copy;
        }

        public readonly bool Equals(DspDelayOptions other)
        {
            return DelaySeconds.Equals(other.DelaySeconds) && Feedback.Equals(other.Feedback) && EchoLevel.Equals(other.EchoLevel);
        }

        public override readonly bool Equals(object obj)
        {
            return obj is DspDelayOptions other && Equals(other);
        }

        public override readonly int GetHashCode()
        {
            DxAudioHashCode hash = new();
            hash.Add(DelaySeconds);
            hash.Add(Feedback);
            hash.Add(EchoLevel);
            return hash.ToHashCode();
        }
    }
}
