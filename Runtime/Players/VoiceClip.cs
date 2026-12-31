namespace WallstopStudios.DxAudio
{
    using UnityEngine;

    /// <summary>Whether a pool voice still has a clip that can make sound.</summary>
    /// <remarks>
    /// A source reports playback when it has no sound left to make. Unity clears the source's clip when the clip's asset
    /// is destroyed, and leaves it assigned when the clip's audio data is unloaded, so neither the clip nor
    /// <c>isPlaying</c> alone answers the question. Both players ask here so a stranded voice frees at the same moment
    /// on both paths.
    /// </remarks>
    internal static class VoiceClip
    {
        /// <summary>Playback can request missing data or wait for a pending load.</summary>
        internal static bool CanStart(AudioClip clip)
        {
            return clip != null && clip.loadState != AudioDataLoadState.Failed;
        }

        /// <summary>Whether <paramref name="source"/> holds a clip whose audio data can play.</summary>
        internal static bool HoldsSound(AudioSource source)
        {
            return !HasLostSound(source, requireData: true);
        }

        internal static bool IsSounding(AudioSource source)
        {
            return HoldsSound(source) && source.isPlaying;
        }

        /// <summary>Whether the clip disappeared, failed to load or was unloaded during playback.</summary>
        /// <remarks>
        /// A paused or starting voice can wait for data. A failed load cannot recover on its own.
        /// Pass <paramref name="requireData"/> when the caller already knows the source is playing.
        /// </remarks>
        internal static bool HasLostSound(AudioSource source, bool requireData = false)
        {
            if (source == null)
            {
                return true;
            }

            AudioClip clip = source.clip;
            if (clip == null)
            {
                return true;
            }

            AudioDataLoadState state = clip.loadState;
            return state == AudioDataLoadState.Failed || (state == AudioDataLoadState.Unloaded && (requireData || source.isPlaying));
        }

        /// <summary>Checks clip availability when the caller has already verified a live source and read <c>isPlaying</c>.</summary>
        internal static bool HasLostSoundForSource(AudioSource source, bool isPlaying)
        {
            AudioClip clip = source.clip;
            if (clip == null)
            {
                return true;
            }

            AudioDataLoadState state = clip.loadState;
            return state == AudioDataLoadState.Failed || (isPlaying && state == AudioDataLoadState.Unloaded);
        }

        /// <summary>Whether a source that is not playing sits where a sound that ran out leaves it, not where a pause holds one.</summary>
        /// <remarks>A clip that runs out reads its length in that frame, and then the last position that was set. <c>Stop</c> reads zero.</remarks>
        internal static bool IsAtRest(AudioSource source, int originSamples)
        {
            AudioClip clip = source.clip;
            if (clip == null)
            {
                return true;
            }

            int playhead = source.timeSamples;
            return playhead <= originSamples || clip.samples <= playhead;
        }
    }
}
