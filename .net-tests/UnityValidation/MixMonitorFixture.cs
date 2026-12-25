namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System;
    using System.IO;
    using System.Reflection;
    using UnityEngine;
    using UnityEngine.UIElements;
    using WallstopStudios.DxAudio.Editor;

    /// <summary>Drives only temporary objects in the disposable graphics project. No running audio device or clock is required.</summary>
    internal static class MixMonitorFixture
    {
        private const int Last = 200;
        private const int Rate = 20;
        private const int Selection = 162;
        private const BindingFlags InstanceFields = BindingFlags.Instance | BindingFlags.NonPublic;

        public static void Capture(string output, Action<VisualElement, string> paint)
        {
            using MadeObjects made = new();
            DxAudioMixMonitorWindow window = made.Track(ScriptableObject.CreateInstance<DxAudioMixMonitorWindow>());
            SfxPlayer sfx = made.Track(new GameObject("World")).AddComponent<SfxPlayer>();
            MusicPlayer music = made.Track(new GameObject("Score")).AddComponent<MusicPlayer>();
            window.SelectPlayers(sfx, music);
            Populate(made, window);
            FeedMeters(made, window);
            window.ToggleCapture(10d);
            if (
                !window.SelectClip(Selection, 5)
                || window.SelectedVoiceStart != 52
                || window.SelectedClip().clip == null
                || !string.Equals(window.SelectedClip().clip.name, "Hit", StringComparison.Ordinal)
                || !window.Timeline.VoiceWasStolen(51, 5, 0.1d)
            )
            {
                throw new InvalidOperationException("Missing selected take or voice steal.");
            }

            // The Monitor hosts EditorGUILayout. Its container needs an editor panel even for offscreen capture.
            Type type = typeof(IPanel).Assembly.GetType("UnityEngine.UIElements.Panel", true);
            MethodInfo create = type.GetMethod("CreateEditorPanel", BindingFlags.Static | BindingFlags.NonPublic)
                ?? throw new MissingMethodException(type.FullName, "CreateEditorPanel");
            IPanel panel = (IPanel)create.Invoke(null, new object[] { window });
            using IDisposable owner = (IDisposable)panel;
            VisualElement view = window.rootVisualElement;
            view.style.width = 1440;
            view.style.height = 1080;
            panel.visualTree.Add(view);
            window.CreateGUI();
            paint(view, "monitor");
            paint(view, "monitor-repeat");
            if (!(bool)Field("_themeReady").GetValue(window))
            {
                throw new InvalidOperationException("The timeline could not resolve its theme colors.");
            }
            File.WriteAllText(Path.Combine(output, "monitor.json"), window.ExportJson());
            window.Scrub(70);
            paint(view, "monitor-scrub");
            if (!window.SelectClip(Selection, 5))
            {
                throw new InvalidOperationException("The selected take disappeared after scrubbing.");
            }
            window.ShowIdleVoices = true;
            Field("_scroll").SetValue(window, new Vector2(0f, 5000f));
            paint(view, "monitor-mix");
        }

        private static FieldInfo Field(string name, Type owner = null)
        {
            return (owner ?? typeof(DxAudioMixMonitorWindow)).GetField(name, InstanceFields) ?? throw new MissingFieldException(name);
        }

        private static void FeedMeters(MadeObjects made, DxAudioMixMonitorWindow window)
        {
            GameObject listener = made.Track(new GameObject("Master"));
            listener.AddComponent<AudioListener>();
            AudioMixBus bus = listener.AddComponent<AudioMixBus>();
            Field("_masterBus").SetValue(window, bus);
            MixMonitorPlayerMeter sfx = (MixMonitorPlayerMeter)Field("_sfxMeter").GetValue(window);
            MixMonitorPlayerMeter music = (MixMonitorPlayerMeter)Field("_musicMeter").GetValue(window);
            MixMonitorMasterMeter master = (MixMonitorMasterMeter)Field("_masterMeter").GetValue(window);
            const int Samples = MixMonitorPlayerMeter.SampleCount;
            float duck = window.Timeline.DuckGain(Selection) ?? throw new InvalidOperationException("Missing duck gain.");
            float[] effects = new float[2 * Samples];
            float[] score = new float[2 * Samples];
            float[] stereo = new float[2 * Samples];
            for (int i = 0; i < Samples; ++i)
            {
                float phase = i * (2f * Mathf.PI / Samples);
                int left = 2 * i;
                int right = left + 1;
                effects[left] = 0.24f * Mathf.Sin(7 * phase);
                effects[right] = effects[left] * 0.6f;
                score[left] = duck * (0.52f * Mathf.Sin(4 * phase) + 0.22f * Mathf.Sin(11 * phase) + 0.12f * Mathf.Sin(35 * phase));
                score[right] = score[left] * 0.9f;
                stereo[left] = effects[left] + score[left];
                stereo[right] = effects[right] + score[right];
            }
            sfx.AddChannel(effects, false, 0, 2);
            sfx.AddChannel(effects, true, 1, 2);
            music.AddChannel(score, false, 0, 2);
            music.AddChannel(score, true, 1, 2);
            sfx.FinishSample(0);
            // Keep the fixture as the only producer. The listener may receive device callbacks in Edit Mode.
            const int SampleRate = 48_000;
            music.FinishSample(0, SampleRate);
            StereoPeakTap tap = new(SampleRate);
            Field("_tap", typeof(MixMonitorMasterMeter)).SetValue(master, tap);
            for (int frame = 0; frame < 4 * SampleRate; frame += Samples)
            {
                tap.Observe(stereo, 2);
                master.ReadCapturedAudio(tap, (double)frame / SampleRate);
            }
            // Reference peaks use the two-channel PCM above. FFmpeg ebur128 supplies the loudness and true peak.
            static bool Near(double? reading, double expected, double tolerance = 0.001d)
            {
                return reading.HasValue && Math.Abs(reading.Value - expected) < tolerance;
            }
            if (
                !Near(sfx.Left.Level, 0.240d)
                || !Near(sfx.Right.Level, 0.144d)
                || !Near(music.Left.Level, 0.280d)
                || !Near(music.Right.Level, 0.252d)
                || music.SpectrumSampleRate != SampleRate
                || !Near(music.Spectrum[4], 0.173d)
            )
            {
                throw new InvalidOperationException("The player levels or music spectrum differ from the reference mix.");
            }
            if (
                !master.IsAttached
                || !master.HasSignal
                || master.TruePeakOverrun
                || !Near(master.Left.Level, 0.473d)
                || !Near(master.Right.Level, 0.353d)
                || !Near(master.TruePeak, 0.473d)
                || !Near(master.ShortTermLufs, -11.955d, 0.02d)
                || !Near(master.IntegratedLufs, -11.960d, 0.02d)
            )
            {
                throw new InvalidOperationException(
                    $"Check the master mix. Short-term {master.ShortTermLufs} LUFS, integrated {master.IntegratedLufs} LUFS, true peak {master.TruePeak}."
                );
            }
        }

        private static void Populate(MadeObjects made, DxAudioMixMonitorWindow window)
        {
            const int SampleRate = 8000;
            MixMonitorTimeline<AudioClip, MusicTrack> timeline = window.Timeline;
            timeline.Reset(16);
            string[] names = { "Wind", "Step", "Chime", "Growl", "Coin", "Land", "Torch", "Step", "Debris", "Strike", "Jump", "Hit" };
            AudioClip[] clips = new AudioClip[names.Length];
            float[][] peaks = new float[names.Length][];
            for (int i = 0, count = names.Length; i < count; ++i)
            {
                bool held = i == 0 || i == 6;
                float[] samples = new float[
                    (
                        held ? 2
                        : i == 11 ? 6
                        : 4
                    ) * SampleRate
                ];
                AudioClip clip = made.Track(AudioClip.Create(names[i], samples.Length, 1, SampleRate, false));
                for (int frame = 0, frames = samples.Length; frame < frames; ++frame)
                {
                    float t = (float)frame / SampleRate;
                    float level = held ? 0.45f + 0.18f * Mathf.Sin(t * 3f * Mathf.PI) : 0.85f * Mathf.Exp(-t * (0.42f + (i % 3) * 0.3f));
                    samples[frame] = level * Mathf.Sin(t * (300f + i * 210f));
                }
                if (!clip.SetData(samples, 0))
                {
                    throw new InvalidOperationException("Cannot load the monitor waveform.");
                }
                clips[i] = clip;
                peaks[i] = MixMonitorWaveforms.FromPcm(samples, samples.Length, 1).Peaks;
            }

            MusicTrack first = made.Track(MusicTrack.Create(new MusicTrackOptions(clips[0]) { Context = "Cave" }));
            MusicTrack second = made.Track(MusicTrack.Create(new MusicTrackOptions(clips[6]) { Context = "Chase" }));
            first.name = "Cave";
            second.name = "Chase";
            MusicDuck dialogue = made.Track(MusicDuck.Create(new(MusicDuckHolders.Many) { VolumeScale = 0.5f }));
            MusicDuck pause = made.Track(MusicDuck.Create(new(MusicDuckHolders.One) { VolumeScale = 0.35f }));
            dialogue.name = "Dialogue";
            pause.name = "Pause";
            IMusicDuckReason[] reasons = { dialogue, pause };
            long[] ids = { 1, 2 };
            for (int frame = 0; frame <= Last; ++frame)
            {
                SfxDropCounts counts = new(frame < 76 ? 0 : 1, frame < 90 ? 0 : 1, 0, frame < 108 ? 0 : 1, 0);
                window.Capture.Sample(counts);
                int holds =
                    frame < 60 ? 0
                    : 144 <= frame && frame < 178 ? 2
                    : 1;
                float gain =
                    holds == 0 ? 1f
                    : holds == 1 ? dialogue.Attenuation.volumeScale
                    : MusicAttenuation.MostRestrictive(dialogue.Attenuation, pause.Attenuation).volumeScale;
                timeline.Sample((double)frame / Rate, counts, gain);
                timeline.SetDuckHolds(reasons, ids, holds);
                float fade = Mathf.Clamp01((frame - 138f) / 46f);
                if (fade < 1f)
                {
                    timeline.SetDeck(0, first, 1f - fade);
                }
                if (0f < fade)
                {
                    timeline.SetDeck(1, second, fade);
                }
                for (int i = 0; i < 16; ++i)
                {
                    timeline.SetVoice(i, SfxVoiceState.Idle);
                }
                void Play(int slot, int begin, int end, int clip, int victim = 0)
                {
                    if (frame < begin || end <= frame)
                    {
                        return;
                    }
                    bool held = slot == 0 || slot == 6;
                    bool paused = slot == 3 && 66 <= frame && frame < 92;
                    int elapsed = slot == 3 ? Math.Min(46, frame - begin) : frame - begin;
                    SfxVoiceState state = new(true, !paused, held, clip == 11 ? SfxPriority.High : SfxPriority.Medium, (float)begin / Rate, paused);
                    timeline.SetVoice(slot, state, clips[clip], ((float)elapsed / Rate) % clips[clip].length, peaks[clip], begin + 1, frame == begin ? victim : 0);
                }
                Play(0, 0, 201, 0);
                for (int step = 4; step < 201; step += 56)
                {
                    Play(1, step, step + 26, 1);
                }
                Play(2, 16, 78, 2);
                Play(2, 122, 171, 2);
                Play(3, 20, 92, 3);
                for (int coin = 40; coin <= 144; coin += 52)
                {
                    Play(4, coin, coin + 16, 4);
                }
                Play(5, 0, 52, 5);
                Play(5, 52, 172, 11, 1);
                Play(6, 92, 201, 6);
                Play(7, 10, 54, 7);
                Play(7, 128, 169, 7);
                Play(8, 72, 132, 8);
                Play(9, 146, 201, 9);
                Play(10, 30, 55, 10);
                Play(10, 156, 201, 10);
            }
        }
    }
}
