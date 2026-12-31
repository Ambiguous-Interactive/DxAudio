namespace WallstopStudios.DxAudio.Editor
{
    using UnityEditor;
    using UnityEngine;
    using UnityEngine.Audio;

    /// <summary>Plays one cue take from the point the game would, through a hidden, unsaved source.</summary>
    /// <remarks>
    /// Auditioning answers the cue question the fields cannot show: what the take sounds like after its lead-in is
    /// skipped. The source belongs to no scene, so previewing adds nothing to save, and it stops when the editor
    /// leaves edit mode.
    /// </remarks>
    public static class SfxAudition
    {
        private const string PreviewName = "DxAudio Preview Source";

        private static readonly float[] Samples = new float[MixMonitorPlayerMeter.SampleCount];
        private static readonly MixMonitorPlayerMeter Meter = new();
        private static AudioSource _previewSource;
        private static AudioClip _previewSyntheticClip;
        private static object _previewOwner;
        private static SceneView _enabledSceneAudio;
        private static double _releaseCheckAfter;

        static SfxAudition()
        {
            AssemblyReloadEvents.beforeAssemblyReload += DestroyPreview;
            EditorApplication.playModeStateChanged += OnPlayModeChanged;
        }

        /// <summary>Plays <paramref name="variant" /> with its authored trim and level at original pitch.</summary>
        /// <returns>The preview source, or null when the take has no clip or valid render recipe to play.</returns>
        public static AudioSource Play(SfxCue cue, SfxVariant variant)
        {
            return Play(cue, variant, cue, null);
        }

        /// <summary>Stops the preview source, if one exists.</summary>
        public static void Stop()
        {
            if (_previewSource != null)
            {
                _previewSource.Stop();
            }

            ReleaseSceneAudio();
        }

        /// <summary>Destroys the preview source, so it does not outlive a test or an editor session.</summary>
        public static void DestroyPreview()
        {
            Stop();
            if (_previewSource != null)
            {
                Object.DestroyImmediate(_previewSource.gameObject);
                _previewSource = null;
            }

            DestroySyntheticPreviewClip();
            _previewOwner = null;
        }

        internal static AudioSource Play(SfxCue cue, SfxVariant variant, object owner, AudioMixerGroup output)
        {
            if (cue == null || variant == null)
            {
                return null;
            }

            AudioClip clip = variant.Clip;
            AudioClip ownedSynthetic = null;
            if (clip == null)
            {
                if (!variant.HasRecipe || !DspClipSink.TryRender(variant.Recipe, out ownedSynthetic, out _))
                {
                    return null;
                }

                clip = ownedSynthetic;
            }

            AudioClip previousSynthetic = _previewSyntheticClip;
            _previewSyntheticClip = ownedSynthetic;
            float startSeconds = cue.IsLooping ? 0f : AudioClipStart.Clamped(clip, variant.StartTimeSeconds);
            AudioSource source = PlayClip(owner, clip, cue.Volume * variant.Gain, startSeconds, output);
            if (previousSynthetic != null && !ReferenceEquals(previousSynthetic, ownedSynthetic))
            {
                Object.DestroyImmediate(previousSynthetic);
            }

            return source;
        }

        internal static bool IsPlaying(object owner)
        {
            return OwnsPreview(owner) && _previewSource != null && _previewSource.isPlaying;
        }

        internal static bool TrySamplePeak(object owner, out float peak)
        {
            if (!IsPlaying(owner))
            {
                peak = 0f;
                return false;
            }

            DxAudioMixMonitorWindow.SampleSfxSource(_previewSource, AudioSettings.speakerMode != AudioSpeakerMode.Mono, Samples, Meter);
            Meter.FinishSample(EditorApplication.timeSinceStartup);
            peak = Mathf.Max(Meter.Left.Level, Meter.Right.Level);
            return true;
        }

        internal static AudioSource Play(MusicTrack track)
        {
            return Play(track, track, null);
        }

        internal static AudioSource Play(MusicTrack track, object owner, AudioMixerGroup output)
        {
            if (track == null || track.Clip == null)
            {
                return null;
            }

            AudioClip previousSynthetic = _previewSyntheticClip;
            _previewSyntheticClip = null;
            AudioClip clipToPlay = track.Clip;
            float startSeconds = track.StartTimeSeconds;
            if (track.IntroClip != null)
            {
                MusicIntroSchedule.Plan plan = MusicIntroSchedule.PlanStart(
                    track.IntroClip.samples,
                    track.IntroClip.frequency,
                    track.Clip.samples,
                    track.Clip.frequency,
                    startSeconds,
                    1f,
                    0d,
                    0d
                );
                if (plan.playsIntro)
                {
                    clipToPlay = track.IntroClip;
                    startSeconds = AudioClipStart.Clamped(track.IntroClip, (float)((double)plan.introStartSamples / track.IntroClip.frequency));
                }
                else
                {
                    startSeconds = AudioClipStart.Clamped(track.Clip, (float)((double)plan.mainStartSamples / track.Clip.frequency));
                }
            }

            AudioSource source = PlayClip(owner, clipToPlay, track.VolumeScale, startSeconds, output);
            if (previousSynthetic != null)
            {
                Object.DestroyImmediate(previousSynthetic);
            }

            return source;
        }

        internal static void DestroyPreview(object owner)
        {
            if (OwnsPreview(owner))
            {
                DestroyPreview();
            }
        }

        private static bool OwnsPreview(object owner)
        {
            return owner is Object asset ? asset != null && asset == _previewOwner as Object : owner != null && ReferenceEquals(_previewOwner, owner);
        }

        private static void DestroySyntheticPreviewClip()
        {
            if (_previewSyntheticClip != null)
            {
                Object.DestroyImmediate(_previewSyntheticClip);
                _previewSyntheticClip = null;
            }
        }

        private static AudioSource PlayClip(object owner, AudioClip clip, float volume, float start, AudioMixerGroup output = null)
        {
            DspAuditionPanel.StopCurrent();
            if (_enabledSceneAudio == null && DspAuditionPanel.TryEnableSceneAudio(out SceneView enabled) && enabled != null)
            {
                _enabledSceneAudio = enabled;
                EditorApplication.update -= ReleaseEndedPreview;
                EditorApplication.update += ReleaseEndedPreview;
            }

            // Allow Unity to start the source before treating it as finished.
            _releaseCheckAfter = EditorApplication.timeSinceStartup + 0.25d;
            AudioSource source = Source();
            _previewOwner = owner;
            Meter.Clear();
            source.Stop();
            source.outputAudioMixerGroup = output;
            source.clip = clip;
            source.loop = false;
            source.volume = volume;
            // Pitch jitter belongs to a voice draw, and a loop never restarts where the preview started.
            source.pitch = 1f;
            source.time = start;
            source.Play();
            return source;
        }

        private static void ReleaseEndedPreview()
        {
            if (_releaseCheckAfter <= EditorApplication.timeSinceStartup && (_previewSource == null || !_previewSource.isPlaying))
            {
                ReleaseSceneAudio();
            }
        }

        private static void ReleaseSceneAudio()
        {
            EditorApplication.update -= ReleaseEndedPreview;
            if (_enabledSceneAudio != null)
            {
                _enabledSceneAudio.audioPlay = false;
            }

            _enabledSceneAudio = null;
        }

        private static void OnPlayModeChanged(PlayModeStateChange change)
        {
            if (change.IsExitingMode())
            {
                DestroyPreview();
            }
        }

        private static AudioSource Source()
        {
            if (_previewSource == null)
            {
                GameObject host = EditorUtility.CreateGameObjectWithHideFlags(PreviewName, HideFlags.HideAndDontSave, typeof(AudioSource));
                _previewSource = host.GetComponent<AudioSource>();
                if (_previewSource == null)
                {
                    _previewSource = host.AddComponent<AudioSource>();
                }
            }

            _previewSource.playOnAwake = false;
            _previewSource.spatialBlend = 0f;
            return _previewSource;
        }
    }
}
