namespace WallstopStudios.DxAudio
{
    using System;
    using UnityEngine;
    using UnityEngine.Audio;

    /// <summary>Changes one play of a cue on <see cref="SfxPlayer"/> without another cue asset.</summary>
    /// <remarks>
    /// Both <see cref="Default"/> and an uninitialized <c>new SfxPlayOptions()</c> play the cue as authored. Assign a
    /// property, or chain a fluent <c>With*</c> method, to change one value for one play. Every <c>With*</c> method
    /// returns a changed copy and leaves the source value as it was. The type has no implicit conversions. The player
    /// limits each value when it applies it, as each property says, so a bad value never reaches a voice.
    /// </remarks>
    public struct SfxPlayOptions : IEquatable<SfxPlayOptions>
    {
        /// <summary>Options that play a cue as authored.</summary>
        public static SfxPlayOptions Default => new();

        /// <summary>Multiplies the take's level for this play. Defaults to one.</summary>
        /// <remarks>
        /// The player limits the scale to [0, 1], reads NaN as one, and applies it to the take's level after limiting that
        /// level to [0, 1]. <see cref="SfxPlayer.TrySetLoopGain"/> scales the result, so a gain of one returns to it.
        /// </remarks>
        public float VolumeScale
        {
            readonly get => _volumeScale.HasValue ? _volumeScale.GetValueOrDefault() : 1f;
            set => _volumeScale = value;
        }

        /// <summary>Multiplies the take's pitch for this play. Defaults to one.</summary>
        /// <remarks>The player limits the scale with <see cref="AudioPitchMath.ClampPitchScale"/>. Unity limits the product to 3.</remarks>
        public float PitchScale
        {
            readonly get => _pitchScale.HasValue ? _pitchScale.GetValueOrDefault() : 1f;
            set => _pitchScale = value;
        }

        /// <summary>Where a positional cue plays. Null plays it flat, as <c>Play(cue)</c> does.</summary>
        /// <remarks>A cue with no spatial blend ignores it. For a positional cue, a position with a non-finite part drops the play as <see cref="SfxDropReason.NotPlayable"/>.</remarks>
        public Vector3? Position { readonly get; set; }

        /// <summary>The stereo pan for this play, from -1 (left) to 1 (right). Defaults to zero, the centre.</summary>
        /// <remarks>The player limits it to [-1, 1] and reads NaN as zero.</remarks>
        public float PanStereo { readonly get; set; }

        /// <summary>A low-pass cutoff in hertz for this play, such as an occlusion. Zero keeps the cue's own brightness.</summary>
        /// <remarks>
        /// A positive cutoff replaces the cue's drawn brightness, limited to [<see cref="SfxVariation.LowestLowPassHertz"/>,
        /// <see cref="SfxVariation.HighestLowPassHertz"/>]. Zero, a negative value and NaN keep the cue's.
        /// </remarks>
        public float LowPassHertz { readonly get; set; }

        /// <summary>The mixer group this play goes to, in place of the cue's override and the library's group. Null keeps them.</summary>
        public AudioMixerGroup MixerGroupOverride { readonly get; set; }

        /// <summary>The priority this play claims and keeps a voice with, in place of the cue's. Null keeps the cue's.</summary>
        /// <remarks>A value that names no <see cref="SfxPriority"/> member drops the play as <see cref="SfxDropReason.NotPlayable"/>.</remarks>
        public SfxPriority? PriorityOverride { readonly get; set; }

        /// <summary>Plays a take tagged with this gameplay context. An empty string plays an untagged take, and null draws from every take.</summary>
        public string Context { readonly get; set; }

        /// <summary>A transform the voice follows while it plays, in place of <see cref="Position"/>. Null leaves the voice where it starts.</summary>
        /// <remarks>
        /// A positional cue starts at the target and moves to it on every update of an enabled player, still heard centred when the cue says so. The voice
        /// stops following when the target is destroyed or <see cref="SfxPlayer.TrySetPosition"/> or <see cref="SfxPlayer.TrySetLoopPosition"/> places it.
        /// A cue with no spatial blend ignores the target. A destroyed target counts as none.
        /// </remarks>
        public Transform FollowTarget { readonly get; set; }

        /// <summary>Seconds to wait before the sound starts, as <c>AudioSource.PlayDelayed</c> does. Zero starts it at once.</summary>
        /// <remarks>
        /// The play claims its voice at once, and the voice counts as busy while it waits. A negative delay starts the sound at once, and a delay
        /// that is not finite drops the play as <see cref="SfxDropReason.NotPlayable"/>. With a <see cref="StartDspTime"/>, the delay counts from it.
        /// </remarks>
        public float DelaySeconds { readonly get; set; }

        /// <summary>The <c>AudioSettings.dspTime</c> to start the sound at, sample-accurate, as <c>AudioSource.PlayScheduled</c> does. Zero leaves the start to <see cref="DelaySeconds"/>.</summary>
        /// <remarks>
        /// The play claims its voice at once, and the voice counts as busy while it waits. A time already past starts the sound as soon as Unity
        /// can. A negative time counts as zero, since the DSP clock is never negative, and a time that is not finite drops the play as
        /// <see cref="SfxDropReason.NotPlayable"/>.
        /// </remarks>
        public double StartDspTime { readonly get; set; }

        /// <summary>Seconds over which the level rises from silence to the play's level. Zero starts at the full level.</summary>
        /// <remarks>
        /// The rise starts with the sound, after any delay, and holds while the player or the listener is paused. It moves in the player's
        /// update, so it also holds while the player is disabled. A zero, negative or non-finite time starts at the full level.
        /// <see cref="SfxPlayer.Volume"/> and <see cref="SfxPlayer.TrySetLoopGain"/> scale the rising level.
        /// </remarks>
        public float FadeInSeconds { readonly get; set; }

        /// <summary>The shape of the fade-in. Defaults to <see cref="MusicEase.Linear"/>.</summary>
        public MusicEase FadeInEase
        {
            readonly get => _fadeInEase.HasValue ? _fadeInEase.GetValueOrDefault() : MusicEase.Linear;
            set => _fadeInEase = value;
        }

        /// <summary>The position in <see cref="SfxCue.Variants"/> of the take to play, in place of a drawn one. Null draws a take as the cue says.</summary>
        /// <remarks>
        /// The index counts every authored take, an empty one included. An index outside the list, or on a take with no clip or renderable
        /// recipe, drops the play as <see cref="SfxDropReason.NotPlayable"/>. The take keeps the cue's pitch, level and brightness draws, and
        /// <see cref="Context"/> has no effect on it. It leaves the cue's shuffle bag and take history alone, so the next drawn play, and a cue
        /// that follows this one's take, see only drawn takes.
        /// </remarks>
        public int? VariantIndex { readonly get; set; }

        /// <summary>The chain <see cref="ChainMode"/> runs in place of the cue's chain or after it. Null runs none.</summary>
        /// <remarks>
        /// Only <see cref="SfxDspOverrideMode.ReplaceCue"/> and <see cref="SfxDspOverrideMode.AppendAfterCue"/> run it. Call
        /// <see cref="SfxPlayer.Warm(DspChainAsset, int)"/> before the first play, so the play takes a prepared slot and allocates nothing.
        /// A play that appends the cue's own chain runs it twice, so it needs two slots for each voice.
        /// </remarks>
        public DspChainAsset Chain { readonly get; set; }

        /// <summary>How <see cref="Chain"/> combines with the cue's chain. Defaults to <see cref="SfxDspOverrideMode.UseCue"/>.</summary>
        /// <remarks>
        /// <see cref="SfxDspOverrideMode.ReplaceCue"/> runs <see cref="Chain"/> in the cue chain's place, <see cref="SfxDspOverrideMode.AppendAfterCue"/>
        /// runs it after the cue's chain and before the graph, as <see cref="AudioFilterHost.PlayChain"/>, and <see cref="SfxDspOverrideMode.BypassCue"/>
        /// runs no chain. A value that names no mode drops the play as <see cref="SfxDropReason.NotPlayable"/>.
        /// </remarks>
        public SfxDspOverrideMode ChainMode
        {
            readonly get => _chainMode.HasValue ? _chainMode.GetValueOrDefault() : SfxDspOverrideMode.UseCue;
            set => _chainMode = value;
        }

        /// <summary>The graph <see cref="GraphMode"/> runs in place of the cue's graph. Null runs none.</summary>
        /// <remarks>
        /// Only <see cref="SfxDspOverrideMode.ReplaceCue"/> runs it. Call <see cref="SfxPlayer.Warm(DspGraphAsset, int)"/> before the first play,
        /// so the play takes a prepared slot and allocates nothing.
        /// </remarks>
        public DspGraphAsset Graph { readonly get; set; }

        /// <summary>How <see cref="Graph"/> combines with the cue's graph. Defaults to <see cref="SfxDspOverrideMode.UseCue"/>.</summary>
        /// <remarks>
        /// <see cref="SfxDspOverrideMode.ReplaceCue"/> runs <see cref="Graph"/> in the cue graph's place, and <see cref="SfxDspOverrideMode.BypassCue"/>
        /// runs no graph. A voice runs one graph, so <see cref="SfxDspOverrideMode.AppendAfterCue"/>, like a value that names no mode, drops the
        /// play as <see cref="SfxDropReason.NotPlayable"/>.
        /// </remarks>
        public SfxDspOverrideMode GraphMode
        {
            readonly get => _graphMode.HasValue ? _graphMode.GetValueOrDefault() : SfxDspOverrideMode.UseCue;
            set => _graphMode = value;
        }

        // Every play reads these. Mono copies a nullable for ??, so the getters test HasValue instead.
        private float? _volumeScale;
        private float? _pitchScale;
        private MusicEase? _fadeInEase;
        private SfxDspOverrideMode? _chainMode;
        private SfxDspOverrideMode? _graphMode;

        public readonly SfxPlayOptions WithVolumeScale(float volumeScale)
        {
            SfxPlayOptions copy = this;
            copy.VolumeScale = volumeScale;
            return copy;
        }

        public readonly SfxPlayOptions WithPitchScale(float pitchScale)
        {
            SfxPlayOptions copy = this;
            copy.PitchScale = pitchScale;
            return copy;
        }

        /// <summary>A copy whose <see cref="PitchScale"/> moves the take by <paramref name="semitones"/>.</summary>
        public readonly SfxPlayOptions WithPitchSemitones(float semitones)
        {
            SfxPlayOptions copy = this;
            copy.PitchScale = AudioPitchMath.SemitonesToPitchScale(semitones);
            return copy;
        }

        /// <summary>A copy whose <see cref="PitchScale"/> moves the take by <paramref name="cents"/>.</summary>
        public readonly SfxPlayOptions WithPitchCents(float cents)
        {
            SfxPlayOptions copy = this;
            copy.PitchScale = AudioPitchMath.CentsToPitchScale(cents);
            return copy;
        }

        public readonly SfxPlayOptions WithPosition(Vector3? position)
        {
            SfxPlayOptions copy = this;
            copy.Position = position;
            return copy;
        }

        public readonly SfxPlayOptions WithPanStereo(float panStereo)
        {
            SfxPlayOptions copy = this;
            copy.PanStereo = panStereo;
            return copy;
        }

        public readonly SfxPlayOptions WithLowPassHertz(float lowPassHertz)
        {
            SfxPlayOptions copy = this;
            copy.LowPassHertz = lowPassHertz;
            return copy;
        }

        public readonly SfxPlayOptions WithMixerGroupOverride(AudioMixerGroup mixerGroupOverride)
        {
            SfxPlayOptions copy = this;
            copy.MixerGroupOverride = mixerGroupOverride;
            return copy;
        }

        public readonly SfxPlayOptions WithPriorityOverride(SfxPriority? priorityOverride)
        {
            SfxPlayOptions copy = this;
            copy.PriorityOverride = priorityOverride;
            return copy;
        }

        public readonly SfxPlayOptions WithContext(string context)
        {
            SfxPlayOptions copy = this;
            copy.Context = context;
            return copy;
        }

        public readonly SfxPlayOptions WithFollowTarget(Transform followTarget)
        {
            SfxPlayOptions copy = this;
            copy.FollowTarget = followTarget;
            return copy;
        }

        public readonly SfxPlayOptions WithDelaySeconds(float delaySeconds)
        {
            SfxPlayOptions copy = this;
            copy.DelaySeconds = delaySeconds;
            return copy;
        }

        public readonly SfxPlayOptions WithStartDspTime(double startDspTime)
        {
            SfxPlayOptions copy = this;
            copy.StartDspTime = startDspTime;
            return copy;
        }

        public readonly SfxPlayOptions WithFadeInSeconds(float fadeInSeconds)
        {
            SfxPlayOptions copy = this;
            copy.FadeInSeconds = fadeInSeconds;
            return copy;
        }

        public readonly SfxPlayOptions WithFadeInEase(MusicEase fadeInEase)
        {
            SfxPlayOptions copy = this;
            copy.FadeInEase = fadeInEase;
            return copy;
        }

        public readonly SfxPlayOptions WithVariantIndex(int? variantIndex)
        {
            SfxPlayOptions copy = this;
            copy.VariantIndex = variantIndex;
            return copy;
        }

        public readonly SfxPlayOptions WithChain(DspChainAsset chain)
        {
            SfxPlayOptions copy = this;
            copy.Chain = chain;
            return copy;
        }

        public readonly SfxPlayOptions WithChainMode(SfxDspOverrideMode chainMode)
        {
            SfxPlayOptions copy = this;
            copy.ChainMode = chainMode;
            return copy;
        }

        public readonly SfxPlayOptions WithGraph(DspGraphAsset graph)
        {
            SfxPlayOptions copy = this;
            copy.Graph = graph;
            return copy;
        }

        public readonly SfxPlayOptions WithGraphMode(SfxDspOverrideMode graphMode)
        {
            SfxPlayOptions copy = this;
            copy.GraphMode = graphMode;
            return copy;
        }

        public readonly bool Equals(SfxPlayOptions other)
        {
            return VolumeScale.Equals(other.VolumeScale)
                && PitchScale.Equals(other.PitchScale)
                && Position.HasValue == other.Position.HasValue
                && (!Position.HasValue || Position.GetValueOrDefault().Equals(other.Position.GetValueOrDefault()))
                && PanStereo.Equals(other.PanStereo)
                && LowPassHertz.Equals(other.LowPassHertz)
                && MixerGroupOverride == other.MixerGroupOverride
                && PriorityOverride == other.PriorityOverride
                && string.Equals(Context, other.Context, StringComparison.Ordinal)
                && FollowTarget == other.FollowTarget
                && DelaySeconds.Equals(other.DelaySeconds)
                && StartDspTime.Equals(other.StartDspTime)
                && FadeInSeconds.Equals(other.FadeInSeconds)
                && FadeInEase == other.FadeInEase
                && VariantIndex == other.VariantIndex
                && Chain == other.Chain
                && ChainMode == other.ChainMode
                && Graph == other.Graph
                && GraphMode == other.GraphMode;
        }

        public override readonly bool Equals(object obj)
        {
            return obj is SfxPlayOptions other && Equals(other);
        }

        public override readonly int GetHashCode()
        {
            DxAudioHashCode hash = new();
            hash.Add(VolumeScale);
            hash.Add(PitchScale);
            hash.Add(Position.HasValue);
            Vector3 position = Position.GetValueOrDefault();
            hash.Add(position.x);
            hash.Add(position.y);
            hash.Add(position.z);
            hash.Add(PanStereo);
            hash.Add(LowPassHertz);
            hash.Add(MixerGroupOverride);
            hash.Add(PriorityOverride.HasValue);
            hash.Add((int)PriorityOverride.GetValueOrDefault());
            hash.Add(Context);
            hash.Add(FollowTarget);
            hash.Add(DelaySeconds);
            hash.Add(StartDspTime);
            hash.Add(FadeInSeconds);
            hash.Add((int)FadeInEase);
            hash.Add(VariantIndex.HasValue);
            hash.Add(VariantIndex.GetValueOrDefault());
            hash.Add(Chain);
            hash.Add((int)ChainMode);
            hash.Add(Graph);
            hash.Add((int)GraphMode);
            return hash.ToHashCode();
        }
    }
}
