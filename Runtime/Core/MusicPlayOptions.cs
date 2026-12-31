namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>Overrides per-transition fades and start position for one <c>MusicPlayer</c> play request.</summary>
    /// <remarks>
    /// Both <see cref="Default"/> and an uninitialized <c>new MusicPlayOptions()</c> leave every setting unset so the
    /// player uses its library's fade settings and the track's authored start time. Assign a property, or chain a fluent
    /// <c>With*</c> method, to override one value for one call. Every <c>With*</c> method returns a changed copy and
    /// leaves the source value as it was. The type has no implicit conversions. The player sanitizes each value when it
    /// applies it, so invalid durations become zero and unknown ease values evaluate as <see cref="MusicEase.Linear"/>.
    /// </remarks>
    public struct MusicPlayOptions : IEquatable<MusicPlayOptions>
    {
        /// <summary>Options with every setting unset, using library fades and the track's start time.</summary>
        public static MusicPlayOptions Default => new();

        /// <summary>Seconds over which the incoming track fades in. Null uses the library's fade-in time.</summary>
        /// <remarks>Zero, negative, and non-finite values start the incoming track at full level immediately.</remarks>
        public float? FadeInSeconds { readonly get; set; }

        /// <summary>The shape of the incoming fade-in. Null uses the library's fade-in ease.</summary>
        /// <remarks>An unknown enum value evaluates as <see cref="MusicEase.Linear"/>.</remarks>
        public MusicEase? FadeInEase { readonly get; set; }

        /// <summary>Seconds over which the outgoing track fades out. Null uses the library's fade-out time.</summary>
        /// <remarks>Zero, negative, and non-finite values cut the outgoing track out immediately.</remarks>
        public float? FadeOutSeconds { readonly get; set; }

        /// <summary>The shape of the outgoing fade-out. Null uses the library's fade-out ease.</summary>
        /// <remarks>An unknown enum value evaluates as <see cref="MusicEase.Linear"/>.</remarks>
        public MusicEase? FadeOutEase { readonly get; set; }

        /// <summary>Where the incoming track begins in seconds when a new voice starts. Null uses the track's authored start time.</summary>
        /// <remarks>
        /// Zero, negative, and non-finite values start at zero; values past the clip's end clamp short of the end.
        /// A track that keeps sounding or is reclaimed from an outgoing fade keeps its playhead.
        /// </remarks>
        public float? StartTimeSeconds { readonly get; set; }

        internal static MusicEase SanitizeEase(MusicEase ease)
        {
            return MusicEase.Linear <= ease && ease <= MusicEase.InOutCubic ? ease : MusicEase.Linear;
        }

        internal static float SanitizeStartTimeSeconds(float seconds)
        {
            return 0f < seconds && AudioMath.IsFinite(seconds) ? seconds : 0f;
        }

        private static bool NullableFloatEquals(float? first, float? second)
        {
            return first.HasValue == second.HasValue && (!first.HasValue || first.GetValueOrDefault().Equals(second.GetValueOrDefault()));
        }

        public readonly MusicPlayOptions WithFadeInSeconds(float? fadeInSeconds)
        {
            MusicPlayOptions copy = this;
            copy.FadeInSeconds = fadeInSeconds;
            return copy;
        }

        public readonly MusicPlayOptions WithFadeInEase(MusicEase? fadeInEase)
        {
            MusicPlayOptions copy = this;
            copy.FadeInEase = fadeInEase;
            return copy;
        }

        public readonly MusicPlayOptions WithFadeOutSeconds(float? fadeOutSeconds)
        {
            MusicPlayOptions copy = this;
            copy.FadeOutSeconds = fadeOutSeconds;
            return copy;
        }

        public readonly MusicPlayOptions WithFadeOutEase(MusicEase? fadeOutEase)
        {
            MusicPlayOptions copy = this;
            copy.FadeOutEase = fadeOutEase;
            return copy;
        }

        public readonly MusicPlayOptions WithStartTimeSeconds(float? startTimeSeconds)
        {
            MusicPlayOptions copy = this;
            copy.StartTimeSeconds = startTimeSeconds;
            return copy;
        }

        public readonly bool Equals(MusicPlayOptions other)
        {
            return NullableFloatEquals(FadeInSeconds, other.FadeInSeconds)
                && FadeInEase == other.FadeInEase
                && NullableFloatEquals(FadeOutSeconds, other.FadeOutSeconds)
                && FadeOutEase == other.FadeOutEase
                && NullableFloatEquals(StartTimeSeconds, other.StartTimeSeconds);
        }

        public override readonly bool Equals(object obj)
        {
            return obj is MusicPlayOptions other && Equals(other);
        }

        public override readonly int GetHashCode()
        {
            DxAudioHashCode hash = new();
            hash.Add(FadeInSeconds.HasValue);
            hash.Add(FadeInSeconds.GetValueOrDefault());
            hash.Add(FadeInEase.HasValue);
            hash.Add((int)FadeInEase.GetValueOrDefault());
            hash.Add(FadeOutSeconds.HasValue);
            hash.Add(FadeOutSeconds.GetValueOrDefault());
            hash.Add(FadeOutEase.HasValue);
            hash.Add((int)FadeOutEase.GetValueOrDefault());
            hash.Add(StartTimeSeconds.HasValue);
            hash.Add(StartTimeSeconds.GetValueOrDefault());
            return hash.ToHashCode();
        }

        internal readonly float ResolveFadeInSeconds(float fallbackSeconds)
        {
            return MusicRamp.ClampDuration(FadeInSeconds.HasValue ? FadeInSeconds.GetValueOrDefault() : fallbackSeconds);
        }

        internal readonly MusicEase ResolveFadeInEase(MusicEase fallbackEase)
        {
            return SanitizeEase(FadeInEase.HasValue ? FadeInEase.GetValueOrDefault() : fallbackEase);
        }

        internal readonly float ResolveFadeOutSeconds(float fallbackSeconds)
        {
            return MusicRamp.ClampDuration(FadeOutSeconds.HasValue ? FadeOutSeconds.GetValueOrDefault() : fallbackSeconds);
        }

        internal readonly MusicEase ResolveFadeOutEase(MusicEase fallbackEase)
        {
            return SanitizeEase(FadeOutEase.HasValue ? FadeOutEase.GetValueOrDefault() : fallbackEase);
        }

        internal readonly float ResolveStartTimeSeconds(float fallbackSeconds)
        {
            return SanitizeStartTimeSeconds(StartTimeSeconds.HasValue ? StartTimeSeconds.GetValueOrDefault() : fallbackSeconds);
        }
    }
}
