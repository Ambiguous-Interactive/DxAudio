namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>Computes sample-accurate DSP hand-off times for an optional non-looping intro followed by a main clip.</summary>
    internal static class MusicIntroSchedule
    {
        /// <summary>Lead-in buffer before the first scheduled start so both sources lock to the same DSP sample boundary.</summary>
        internal const double DefaultLeadInSeconds = 0.05d;

        /// <summary>How far short of a clip's end playback clamps when a start offset lands past the clip.</summary>
        internal const double MinimumAudibleSeconds = 0.01d;

        /// <summary>Exact DSP duration remaining from <paramref name="currentSample"/> to <paramref name="totalSamples"/> at <paramref name="pitch"/>.</summary>
        internal static double RemainingDspSeconds(int totalSamples, int sampleRate, int currentSample, float pitch)
        {
            if (totalSamples <= 0 || sampleRate <= 0)
            {
                return 0d;
            }

            int clamped = currentSample <= 0 ? 0 : (totalSamples <= currentSample ? totalSamples : currentSample);
            int remainingSamples = totalSamples - clamped;
            if (remainingSamples <= 0)
            {
                return 0d;
            }

            double boundedPitch = AudioMath.IsFinite(pitch) ? AudioPitchMath.ClampPitchScale(pitch) : 1d;
            return remainingSamples / (sampleRate * boundedPitch);
        }

        /// <summary>Clamps <paramref name="startTimeSeconds"/> to a valid audible start sample inside a clip.</summary>
        internal static int ClampStartSamples(int totalSamples, int sampleRate, double startTimeSeconds)
        {
            if (totalSamples <= 1 || sampleRate <= 0 || !AudioMath.IsFinite(startTimeSeconds) || startTimeSeconds <= 0d)
            {
                return 0;
            }

            double duration = (double)totalSamples / sampleRate;
            double latestSeconds = MinimumAudibleSeconds < duration ? duration - MinimumAudibleSeconds : 0d;
            double clampedSeconds = latestSeconds < startTimeSeconds ? latestSeconds : startTimeSeconds;
            return AudioMath.RoundToInt(clampedSeconds * sampleRate, 0, totalSamples - 1);
        }

        /// <summary>Splits a requested start offset across an optional intro clip and its following main clip.</summary>
        internal static Plan PlanStart(
            int introSamples,
            int introSampleRate,
            int mainSamples,
            int mainSampleRate,
            float startTimeSeconds,
            float pitch,
            double dspNow,
            double leadInSeconds = DefaultLeadInSeconds
        )
        {
            double now = SanitizeNonNegative(dspNow);
            double leadIn = SanitizeNonNegative(leadInSeconds);
            double start = AudioMath.IsFinite(startTimeSeconds) && 0f < startTimeSeconds ? startTimeSeconds : 0d;
            if (introSamples <= 0 || introSampleRate <= 0)
            {
                return new Plan(
                    playsIntro: false,
                    introStartSamples: 0,
                    mainStartSamples: ClampStartSamples(mainSamples, mainSampleRate, start),
                    introStartDspTime: 0d,
                    mainStartDspTime: 0d
                );
            }

            double introDuration = (double)introSamples / introSampleRate;
            if (start < introDuration)
            {
                int introStart = AudioMath.RoundToInt(start * introSampleRate, 0, introSamples);
                if (introStart < introSamples)
                {
                    double remaining = RemainingDspSeconds(introSamples, introSampleRate, introStart, pitch);
                    double introStartDsp = now + leadIn;
                    double mainStartDsp = introStartDsp + remaining;
                    return new Plan(playsIntro: true, introStartSamples: introStart, mainStartSamples: 0, introStartDspTime: introStartDsp, mainStartDspTime: mainStartDsp);
                }

                return new Plan(playsIntro: false, introStartSamples: 0, mainStartSamples: 0, introStartDspTime: 0d, mainStartDspTime: 0d);
            }

            double mainOffset = start - introDuration;
            return new Plan(
                playsIntro: false,
                introStartSamples: 0,
                mainStartSamples: ClampStartSamples(mainSamples, mainSampleRate, mainOffset),
                introStartDspTime: 0d,
                mainStartDspTime: 0d
            );
        }

        /// <summary>Computes fresh DSP start times to resume a paused or reset intro from <paramref name="savedIntroSample"/>.</summary>
        internal static bool TryPlanResume(
            int introSamples,
            int introSampleRate,
            int savedIntroSample,
            float pitch,
            double dspNow,
            double leadInSeconds,
            out double introStartDspTime,
            out double mainStartDspTime
        )
        {
            if (introSamples <= 0 || introSampleRate <= 0 || introSamples <= savedIntroSample)
            {
                introStartDspTime = 0d;
                mainStartDspTime = 0d;
                return false;
            }

            int clampedSample = savedIntroSample < 0 ? 0 : savedIntroSample;
            double now = SanitizeNonNegative(dspNow);
            double leadIn = SanitizeNonNegative(leadInSeconds);
            introStartDspTime = now + leadIn;
            mainStartDspTime = introStartDspTime + RemainingDspSeconds(introSamples, introSampleRate, clampedSample, pitch);
            return true;
        }

        /// <summary>Computes an updated hand-off DSP time after a live pitch change while an intro is scheduled or playing.</summary>
        internal static bool TryRescheduleMainStart(
            int introSamples,
            int introSampleRate,
            int introOriginSample,
            int currentIntroSample,
            double introStartDspTime,
            float newPitch,
            double dspNow,
            out double mainStartDspTime
        )
        {
            if (introSamples <= 0 || introSampleRate <= 0)
            {
                mainStartDspTime = 0d;
                return false;
            }

            double now = SanitizeNonNegative(dspNow);
            if (AudioMath.IsFinite(introStartDspTime) && now < introStartDspTime)
            {
                int clampedOrigin = introOriginSample < 0 ? 0 : (introSamples < introOriginSample ? introSamples : introOriginSample);
                if (introSamples <= clampedOrigin)
                {
                    mainStartDspTime = 0d;
                    return false;
                }

                mainStartDspTime = introStartDspTime + RemainingDspSeconds(introSamples, introSampleRate, clampedOrigin, newPitch);
                return true;
            }

            int clampedCurrent = currentIntroSample < 0 ? 0 : currentIntroSample;
            if (introSamples <= clampedCurrent)
            {
                mainStartDspTime = 0d;
                return false;
            }

            mainStartDspTime = now + RemainingDspSeconds(introSamples, introSampleRate, clampedCurrent, newPitch);
            return true;
        }

        private static double SanitizeNonNegative(double value)
        {
            return AudioMath.IsFinite(value) && 0d <= value ? value : 0d;
        }

        /// <summary>Resolved clip start samples and DSP hand-off timestamps for one play request.</summary>
        internal readonly struct Plan : IEquatable<Plan>
        {
            /// <summary>Whether playback starts in the intro clip and schedules the main clip after it.</summary>
            public readonly bool playsIntro;

            /// <summary>Sample offset inside the intro clip when <see cref="playsIntro"/> is true.</summary>
            public readonly int introStartSamples;

            /// <summary>Sample offset inside the main clip when <see cref="playsIntro"/> is false.</summary>
            public readonly int mainStartSamples;

            /// <summary>DSP timestamp when the intro starts when <see cref="playsIntro"/> is true.</summary>
            public readonly double introStartDspTime;

            /// <summary>DSP timestamp when the intro ends and the main clip starts when <see cref="playsIntro"/> is true.</summary>
            public readonly double mainStartDspTime;

            public Plan(bool playsIntro, int introStartSamples, int mainStartSamples, double introStartDspTime, double mainStartDspTime)
            {
                this.playsIntro = playsIntro;
                this.introStartSamples = introStartSamples;
                this.mainStartSamples = mainStartSamples;
                this.introStartDspTime = introStartDspTime;
                this.mainStartDspTime = mainStartDspTime;
            }

            public bool Equals(Plan other)
            {
                return playsIntro == other.playsIntro
                    && introStartSamples == other.introStartSamples
                    && mainStartSamples == other.mainStartSamples
                    && introStartDspTime.Equals(other.introStartDspTime)
                    && mainStartDspTime.Equals(other.mainStartDspTime);
            }

            public override bool Equals(object obj)
            {
                return obj is Plan other && Equals(other);
            }

            public override int GetHashCode()
            {
                DxAudioHashCode hash = new();
                hash.Add(playsIntro);
                hash.Add(introStartSamples);
                hash.Add(mainStartSamples);
                hash.Add(introStartDspTime);
                hash.Add(mainStartDspTime);
                return hash.ToHashCode();
            }
        }
    }
}
