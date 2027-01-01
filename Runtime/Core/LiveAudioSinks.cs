namespace WallstopStudios.DxAudio
{
    using System;
    using System.Threading;

    /// <summary>
    /// Registry for the platform live audio sink factory (for example, the WebGL Web Audio bridge).
    /// Native players leave this unset and use <see cref="NativeLiveAudioRingSink"/>.
    /// </summary>
    public static class LiveAudioSinks
    {
        /// <summary>Creates a platform <see cref="ILiveAudioSink"/> for the requested stream format and render lead.</summary>
        public delegate bool Factory(int sampleRate, int channels, double leadSeconds, out ILiveAudioSink sink);

        /// <summary>Whether a platform sink factory is currently registered.</summary>
        public static bool HasFactory => Volatile.Read(ref _factory) != null;

        private static Factory _factory;

        /// <summary>Registers the platform sink factory used by <see cref="TryCreate"/>. Pass <see langword="null"/> to clear.</summary>
        public static void Register(Factory factory)
        {
            Volatile.Write(ref _factory, factory);
        }

        /// <summary>
        /// Creates a platform <see cref="ILiveAudioSink"/> through the registered factory.
        /// Returns <see langword="false"/> when no factory is registered, the layout is invalid, or the factory refuses.
        /// </summary>
        public static bool TryCreate(int sampleRate, int channels, double leadSeconds, out ILiveAudioSink sink)
        {
            Factory factory = Volatile.Read(ref _factory);
            if (
                factory == null
                || sampleRate <= 0
                || channels < 1
                || 2 < channels
                || !AudioMath.IsFinite(leadSeconds)
                || leadSeconds < LiveAudioPump.MinimumLeadSeconds
                || LiveAudioPump.MaximumPreparedLeadSeconds < leadSeconds
            )
            {
                sink = null;
                return false;
            }

            if (
                factory(sampleRate, channels, leadSeconds, out ILiveAudioSink created)
                && created != null
                && created.IsOpen
                && created.SampleRate == sampleRate
                && created.Channels == channels
            )
            {
                sink = created;
                return true;
            }

            if (created is IDisposable disposable)
            {
                disposable.Dispose();
            }

            sink = null;
            return false;
        }
    }
}
