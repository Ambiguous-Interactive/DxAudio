#if UNITY_EDITOR
namespace WallstopStudios.DxAudio
{
    using System;
    using System.Threading;
    using UnityEngine;

    [DisallowMultipleComponent]
    internal sealed class MusicMeterTap : MonoBehaviour
    {
        private const double SignalTimeoutSeconds = 0.25d;

        private SampleWindow _window;
        private int _readers;
        private int _revision;

        internal static MusicMeterTap Attach(AudioSource source, int sampleCount)
        {
            if (!source.TryGetComponent(out MusicMeterTap tap))
            {
                tap = source.gameObject.AddComponent<MusicMeterTap>();
            }

            if (tap._readers == 0)
            {
                Volatile.Write(ref tap._window, new SampleWindow(sampleCount));
                tap.enabled = true;
            }
            ++tap._readers;
            return tap;
        }

        internal void Detach()
        {
            --_readers;
            if (_readers == 0)
            {
                enabled = false;
                Volatile.Write(ref _window, null);
            }
        }

        internal bool TryRead(float[] left, float[] right, double now)
        {
            SampleWindow window = Volatile.Read(ref _window);
            return window != null && window.TryRead(left, right, now, Volatile.Read(ref _revision));
        }

        internal void OnAudioConfigurationChanged(bool deviceChanged)
        {
            // Do not carry samples from a previous output rate into the next transform.
            Interlocked.Increment(ref _revision);
        }

        internal void OnAudioFilterRead(float[] samples, int channels)
        {
            SampleWindow window = Volatile.Read(ref _window);
            if (window != null && samples != null && 0 < channels && channels <= samples.Length)
            {
                window.Observe(samples, channels, Volatile.Read(ref _revision), AudioSettings.dspTime);
            }
        }

        private void OnEnable()
        {
            AudioSettings.OnAudioConfigurationChanged += OnAudioConfigurationChanged;
        }

        private void OnDisable()
        {
            AudioSettings.OnAudioConfigurationChanged -= OnAudioConfigurationChanged;
            OnAudioConfigurationChanged(false);
        }

        private sealed class SampleWindow
        {
            private readonly float[] _left;
            private readonly float[] _right;

            // Published with Volatile so readers reject pre-gap windows before the next block resets _count.
            private int _missedBlock;
            private int _busy;
            private int _capturedRevision;
            private int _channels;
            private int _next;
            private int _count;

            // Written and read only while _busy is held; the CAS publishes the whole window.
            private double _observedAt;

            internal SampleWindow(int sampleCount)
            {
                _left = new float[sampleCount];
                _right = new float[sampleCount];
            }

            internal void Observe(float[] samples, int channels, int revision, double now)
            {
                // Skip a contended window. The audio callback must never wait for the editor.
                if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
                {
                    Volatile.Write(ref _missedBlock, 1);
                    return;
                }

                try
                {
                    int size = _left.Length;
                    if (
                        Volatile.Read(ref _missedBlock) != 0
                        || _capturedRevision != revision
                        || _channels != channels
                        || now < _observedAt
                        || SignalTimeoutSeconds < now - _observedAt
                    )
                    {
                        Volatile.Write(ref _missedBlock, 0);
                        _capturedRevision = revision;
                        _channels = channels;
                        _count = 0;
                        _next = 0;
                    }
                    int frames = samples.Length / channels;
                    int first = Math.Max(0, frames - size) * channels;
                    int rightChannel = channels == 1 ? 0 : 1;
                    int index = first;
                    int next = _next;
                    int remaining = Math.Min(size, frames);
                    while (0 < remaining)
                    {
                        int length = Math.Min(remaining, size - next);
                        int limit = next + length;
                        for (; next < limit; ++next, index += channels)
                        {
                            _left[next] = samples[index];
                            _right[next] = samples[index + rightChannel];
                        }
                        remaining -= length;
                        if (next == size)
                        {
                            next = 0;
                        }
                    }
                    _next = next;
                    _count = Math.Min(size, _count + frames);
                    _observedAt = now;
                }
                finally
                {
                    Volatile.Write(ref _busy, 0);
                }
            }

            internal bool TryRead(float[] left, float[] right, double now, int revision)
            {
                if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
                {
                    return false;
                }

                try
                {
                    int size = _left.Length;
                    if (Volatile.Read(ref _missedBlock) != 0 || _capturedRevision != revision || _count < size || SignalTimeoutSeconds < now - _observedAt)
                    {
                        return false;
                    }

                    int tail = size - _next;
                    Array.Copy(_left, _next, left, 0, tail);
                    Array.Copy(_right, _next, right, 0, tail);
                    Array.Copy(_left, 0, left, tail, _next);
                    Array.Copy(_right, 0, right, tail, _next);
                    return true;
                }
                finally
                {
                    Volatile.Write(ref _busy, 0);
                }
            }
        }
    }
}
#endif
