namespace WallstopStudios.DxAudio.Editor
{
    using System;
    using System.Collections.Generic;
    using UnityEngine;

    internal sealed class MixMonitorWaveforms
    {
        internal const int MaxSamples = 2_000_000;
        private const int MaxPeaks = 512;
        private const int ReadFrames = 4096;
        private const int Capacity = 64;

        private readonly Dictionary<AudioClip, Waveform> _cache = new(Capacity);
        private readonly AudioClip[] _order = new AudioClip[Capacity];
        private float[] _samples = Array.Empty<float>();
        private int _next;

        internal static float Peak(float[] peaks, float from, float to)
        {
            int first = Mathf.FloorToInt(from * peaks.Length);
            int last = Mathf.Max(first, Mathf.CeilToInt(to * peaks.Length) - 1);
            float peak = 0f;
            for (int bin = first; bin <= last; ++bin)
            {
                peak = Mathf.Max(peak, peaks[bin % peaks.Length]);
            }

            return Mathf.Clamp01(peak);
        }

        internal static Waveform FromPcm(float[] samples, int frames, int channels)
        {
            Waveform waveform = new(frames, channels);
            waveform.Add(samples, 0, frames);
            return waveform;
        }

        internal void Clear()
        {
            _cache.Clear();
            Array.Clear(_order, 0, _order.Length);
            _next = 0;
        }

        internal Waveform Observe(AudioClip clip, ref bool canRead)
        {
            if (clip == null)
            {
                return null;
            }

            if (_cache.TryGetValue(clip, out Waveform waveform))
            {
                return waveform;
            }

            if (!canRead || clip.loadType != AudioClipLoadType.DecompressOnLoad || clip.loadState != AudioDataLoadState.Loaded)
            {
                return null;
            }

            int frames = clip.samples;
            int channels = clip.channels;
            if (frames <= 0 || channels <= 0 || MaxSamples < (long)frames * channels)
            {
                return null;
            }

            canRead = false;
            waveform = Read(clip, frames, channels);
            AudioClip oldest = _order[_next];
            if (!ReferenceEquals(oldest, null))
            {
                _cache.Remove(oldest);
            }

            _cache.Add(clip, waveform);
            _order[_next] = clip;
            _next = (_next + 1) % Capacity;
            return waveform;
        }

        private Waveform Read(AudioClip clip, int frames, int channels)
        {
            int readFrames = Math.Min(ReadFrames, frames);
            int bufferSize = readFrames * channels;
            if (_samples.Length != bufferSize)
            {
                _samples = new float[bufferSize];
            }

            Waveform waveform = new(frames, channels);
            for (int offset = 0; offset < frames; offset += readFrames)
            {
                if (!clip.GetData(_samples, offset))
                {
                    return null;
                }

                // Unity wraps the final read to the beginning. Only keep frames before the end.
                int count = Math.Min(readFrames, frames - offset);
                waveform.Add(_samples, offset, count);
            }

            return waveform;
        }

        /// <summary>The peaks of a sound to draw, and what its mono mix loses.</summary>
        internal sealed class Waveform
        {
            internal float[] Peaks { get; }
            internal int Channels { get; }

            /// <summary>Zero for silence and for samples that are not finite.</summary>
            internal float MonoLossDecibels => _mono.TryGetLossDecibels(out float loss) ? loss : 0f;

            private readonly int _frames;
            private AudioMeasure.MonoMix _mono;

            internal Waveform(int frames, int channels)
            {
                _frames = frames;
                Channels = channels;
                Peaks = new float[Math.Min(MaxPeaks, frames)];
            }

            /// <summary>Adds the first <paramref name="count"/> frames of a buffer, which start at <paramref name="offset"/> in the sound.</summary>
            internal void Add(float[] samples, int offset, int count)
            {
                int channels = Channels;
                _mono.Add(samples, 0, count, channels);
                for (int frame = 0; frame < count; ++frame)
                {
                    int peak = (offset + frame) * Peaks.Length / _frames;
                    int first = frame * channels;
                    for (int sample = first; sample < first + channels; ++sample)
                    {
                        Peaks[peak] = Math.Max(Peaks[peak], Math.Abs(samples[sample]));
                    }
                }
            }
        }
    }
}
