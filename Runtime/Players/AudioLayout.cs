namespace WallstopStudios.DxAudio
{
    using System;
    using System.Collections.Generic;
    using System.Runtime.ExceptionServices;
    using UnityEngine;

    /// <summary>The output rate, block size and channel count an audio stage prepares its chains for.</summary>
    /// <remarks>
    /// Unity can report no device before one starts, so every figure falls back to a stereo 48 kHz, 1,024-frame layout
    /// rather than to zero. A device change invalidates the layout: a delay line is sized from the sample rate, so a
    /// prepared chain is wrong the moment the device moves.
    /// </remarks>
    internal sealed class AudioLayout
    {
        private const int MaxChanges = 8;
        private const int FallbackSampleRate = 48_000;
        private const int FallbackBlockSize = 1_024;
        private const int FallbackChannels = 2;

        /// <summary>The output sample rate, or its fallback when the device reports none.</summary>
        public int SampleRate { get; private set; }

        /// <summary>The DSP buffer size, or its fallback when the device reports none.</summary>
        public int BlockSize { get; private set; }

        /// <summary>The device channel count, which is the widest block a stage must run.</summary>
        public int Channels { get; private set; }

        public int Version { get; private set; }
        public bool Rebuilding { get; private set; }
        private int _depth;

        private static int ChannelCountOf(AudioSpeakerMode mode)
        {
            switch (mode)
            {
                case AudioSpeakerMode.Mono:
                    return 1;
                case AudioSpeakerMode.Quad:
                    return 4;
                case AudioSpeakerMode.Surround:
                    return 5;
                case AudioSpeakerMode.Mode5point1:
                    return 6;
                case AudioSpeakerMode.Mode7point1:
                    return 8;
                default:
                    /*
                        Stereo, Prologic, and an uninitialised device all render two channels, which is what a 2D
                        source is mixed into.
                    */
                    return FallbackChannels;
            }
        }

        /// <summary>Reads the device figures once, until <see cref="Invalidate" /> asks for them again.</summary>
        public void Refresh()
        {
            if (0 < SampleRate)
            {
                return;
            }

            SampleRate = 0 < AudioSettings.outputSampleRate ? AudioSettings.outputSampleRate : FallbackSampleRate;
            Channels = ChannelCountOf(AudioSettings.speakerMode);
            AudioSettings.GetDSPBufferSize(out int blockSize, out _);
            BlockSize = 0 < blockSize ? blockSize : FallbackBlockSize;
        }

        /// <summary>Makes the next <see cref="Refresh" /> read the device again.</summary>
        public void Invalidate()
        {
            Version = unchecked(Version + 1);
            SampleRate = 0;
        }

        // Factories can switch devices or request another stage. Never cache the superseded layout.
        public void Prepare(IStage target)
        {
            if (MaxChanges <= _depth)
            {
                throw new InvalidOperationException("Audio setup kept requesting new effects.");
            }
            ++_depth;
            try
            {
                for (int pass = 0; pass < MaxChanges; ++pass)
                {
                    Refresh();
                    int version = Version;
                    target.Prepare(SampleRate, BlockSize, Channels);
                    if (version == Version)
                    {
                        return;
                    }
                }
                throw new InvalidOperationException("The output layout kept changing while preparing effects.");
            }
            finally
            {
                --_depth;
            }
        }

        // A device change inside a rebuild invalidates the whole pass, including earlier stages.
        public void Rebuild(Action rebuild)
        {
            Invalidate();
            Refresh();
            if (Rebuilding)
            {
                return;
            }
            Rebuilding = true;
            try
            {
                for (int pass = 0; pass < MaxChanges; ++pass)
                {
                    int version = Version;
                    rebuild();
                    if (version == Version)
                    {
                        return;
                    }
                }
                throw new InvalidOperationException("The output layout kept changing during a rebuild.");
            }
            finally
            {
                Rebuilding = false;
            }
        }

        /// <summary>Whether the prepared figures still match the device: rate, channel count and DSP buffer size.</summary>
        /// <remarks>
        /// A device can change its speaker layout without changing its rate, and a chain prepared for stereo passes a
        /// 5.1 block through. A stage that is disabled across the change never hears the event, so it asks this on
        /// enable.
        /// </remarks>
        public bool MatchesDevice()
        {
            if (SampleRate == 0)
            {
                return false;
            }

            int rate = 0 < AudioSettings.outputSampleRate ? AudioSettings.outputSampleRate : FallbackSampleRate;
            int channels = ChannelCountOf(AudioSettings.speakerMode);
            AudioSettings.GetDSPBufferSize(out int blockSize, out _);
            int frames = 0 < blockSize ? blockSize : FallbackBlockSize;
            return SampleRate == rate && Channels == channels && BlockSize == frames;
        }

        internal interface IStage
        {
            void Prepare(int sampleRate, int blockSize, int shapes);
        }

        /*
            Factories may ask for a different stage while this one is being built.
            Only the last choice needs to play. Finish the current pass before calling another factory.
        */
        internal struct Selection<T>
            where T : class
        {
            public bool Active { get; private set; }
            public bool Selecting { get; private set; }
            private T _requested;
            private T _preparing;
            private Stack<T> _warming;

            public void Run<THost, TStage>(THost host, T asset, Func<THost, T, TStage> prepare, Action<THost, TStage> publish, bool warm = false)
            {
                if (Active)
                {
                    if (!warm)
                    {
                        Selecting = true;
                        _requested = asset;
                    }
                    else if (!ReferenceEquals(asset, _preparing))
                    {
                        // A factory can warm a second asset that also asks to warm the first.
                        _warming ??= new();
                        if (!_warming.Contains(asset))
                        {
                            _warming.Push(asset);
                            try
                            {
                                _ = prepare(host, asset);
                            }
                            finally
                            {
                                _ = _warming.TryPop(out _);
                            }
                        }
                    }
                    return;
                }

                Active = true;
                Selecting = !warm;
                _requested = asset;
                ExceptionDispatchInfo failure = null;
                try
                {
                    for (int pass = 0; pass < MaxChanges; ++pass)
                    {
                        _preparing = _requested;
                        try
                        {
                            TStage prepared = prepare(host, _preparing);
                            if (Selecting && ReferenceEquals(_preparing, _requested))
                            {
                                publish(host, prepared);
                            }
                        }
                        catch (Exception error)
                        {
                            failure ??= ExceptionDispatchInfo.Capture(error);
                        }
                        if (ReferenceEquals(_preparing, _requested))
                        {
                            failure?.Throw();
                            return;
                        }
                    }
                    failure?.Throw();
                    throw new InvalidOperationException("An effect factory kept replacing its own stage.");
                }
                finally
                {
                    this = new();
                }
            }
        }
    }
}
