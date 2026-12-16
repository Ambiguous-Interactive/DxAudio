namespace WallstopStudios.DxAudio.Editor
{
    using System;
    using System.Buffers;
    using System.Collections.Generic;
    using UnityEngine;

    /// <summary>Suggests safe relative levels for short, readable one-shot clips.</summary>
    public static class SfxCueClipDefaults
    {
        private const int MaximumDurationSeconds = 10;
        private const int MaximumSamples = 2_000_000;
        private const int BlockSamples = 65_536;
        private const int WindowsPerSecond = 20;
        private const double SilenceRms = 0.001;
        private const float MaximumBalanceCutDecibels = -6f;

        private static readonly ArrayPool<float> SampleBuffers = ArrayPool<float>.Create(BlockSamples, maxArraysPerBucket: 1);
        private static readonly ArrayPool<double> PowerBuffers = ArrayPool<double>.Create(BlockSamples, maxArraysPerBucket: 1);

        /// <summary>Returns the suggested attenuation in decibels for each input, in the original order.</summary>
        /// <remarks>Missing, silent and unreadable clips receive zero. Null returns an empty array.</remarks>
        public static float[] AttenuationsFor(IReadOnlyList<AudioClip> clips)
        {
            return Calculate(clips, null);
        }

        /// <summary>Returns the same cuts and tells you why a clip kept its original level, without a second read.</summary>
        public static float[] AttenuationsFor(IReadOnlyList<AudioClip> clips, out LevelStatus[] status)
        {
            status = clips == null ? Array.Empty<LevelStatus>() : new LevelStatus[clips.Count];
            return Calculate(clips, status);
        }

        private static float[] Calculate(IReadOnlyList<AudioClip> clips, LevelStatus[] status)
        {
            int count = clips?.Count ?? 0;
            if (count == 0)
            {
                return Array.Empty<float>();
            }

            float[] attenuation = new float[count];
            float[] levels = new float[count];
            float targetLevel = float.PositiveInfinity;
            for (int index = 0; index < count; ++index)
            {
                LevelStatus result = Measure(clips[index], out float level, out float peak);
                if (status != null)
                {
                    status[index] = result;
                }

                if (result == LevelStatus.Measured)
                {
                    levels[index] = level;
                    attenuation[index] = Math.Min(0f, AudioLoudness.DefaultPeakCeilingDbfs - peak);
                    targetLevel = Math.Min(targetLevel, level + attenuation[index]);
                }
                else
                {
                    levels[index] = float.NaN;
                }
            }

            for (int index = 0, levelsLength = levels.Length; index < levelsLength; ++index)
            {
                if (AudioMath.IsFinite(levels[index]))
                {
                    float balance = Math.Max(MaximumBalanceCutDecibels, targetLevel - levels[index]);
                    attenuation[index] = Math.Min(attenuation[index], balance);
                }
            }

            return attenuation;
        }

        private static LevelStatus Measure(AudioClip clip, out float level, out float peak)
        {
            if (clip == null)
            {
                level = 0f;
                peak = 0f;
                return LevelStatus.Missing;
            }
            if (clip.loadType != AudioClipLoadType.DecompressOnLoad)
            {
                level = 0f;
                peak = 0f;
                return LevelStatus.UnsupportedImport;
            }
            if (clip.loadState != AudioDataLoadState.Loaded)
            {
                level = 0f;
                peak = 0f;
                return LevelStatus.NotLoaded;
            }

            int frequency = clip.frequency;
            int channels = clip.channels;
            int frames = clip.samples;
            long count = (long)frames * channels;
            if (frequency <= 0 || channels <= 0 || frames <= 0)
            {
                level = 0f;
                peak = 0f;
                return LevelStatus.Unreadable;
            }
            if (MaximumSamples < count || (long)frequency * MaximumDurationSeconds < frames)
            {
                level = 0f;
                peak = 0f;
                return LevelStatus.TooLarge;
            }

            int windowFrames = Math.Min(frames, Math.Max(1, frequency / WindowsPerSecond));
            double loudest = 0d;
            double peakPower = 0d;
            float[] samples = SampleBuffers.Rent(Math.Min((int)count, Math.Max(BlockSamples, channels)));
            double[] history = null;
            try
            {
                history = PowerBuffers.Rent(windowFrames);
                Array.Clear(history, 0, windowFrames);
                int next = 0;
                double energy = 0d;

                // GetData offsets count frames. Ignore any partial frame and any data wrapped past the end.
                int blockFrames = samples.Length / channels;
                for (int start = 0; start < frames; start += blockFrames)
                {
                    if (!clip.GetData(samples, start))
                    {
                        level = 0f;
                        peak = 0f;
                        return LevelStatus.Unreadable;
                    }

                    int readFrames = Math.Min(blockFrames, frames - start);
                    int offset = 0;
                    for (int frame = 0; frame < readFrames; ++frame)
                    {
                        double framePower = 0d;
                        for (int channel = 0; channel < channels; ++channel)
                        {
                            double sample = samples[offset++];
                            double power = sample * sample;
                            peakPower = Math.Max(peakPower, power);
                            framePower += power;
                        }

                        // Slide the 50 ms window once per complete frame, carrying its energy across reads.
                        energy += framePower - history[next];
                        history[next] = framePower;
                        if (++next == windowFrames)
                        {
                            next = 0;
                        }
                        loudest = Math.Max(loudest, energy);
                    }
                }
            }
            finally
            {
                SampleBuffers.Return(samples);
                if (history != null)
                {
                    PowerBuffers.Return(history);
                }
            }

            double rms = Math.Sqrt(loudest / (windowFrames * channels));
            if (!AudioMath.IsFinite(peakPower))
            {
                level = 0f;
                peak = 0f;
                return LevelStatus.Unreadable;
            }
            if (rms < SilenceRms)
            {
                level = 0f;
                peak = 0f;
                return LevelStatus.BelowThreshold;
            }

            level = AudioMath.LinearToDecibels((float)rms);
            peak = AudioMath.LinearToDecibels((float)Math.Sqrt(peakPower));
            return LevelStatus.Measured;
        }

        /// <summary>Result for one input to the clip level calculation.</summary>
        public enum LevelStatus
        {
            [Obsolete("Use the result of AttenuationsFor.", true)]
            Unknown = 0,
            Measured = 1,
            Missing = 2,
            UnsupportedImport = 3,
            NotLoaded = 4,
            TooLarge = 5,
            Unreadable = 6,
            BelowThreshold = 7,
        }
    }
}
