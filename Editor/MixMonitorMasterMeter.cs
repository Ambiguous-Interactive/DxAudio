namespace WallstopStudios.DxAudio.Editor
{
    using UnityEngine;

    /// <summary>Meter and temporary audition controls for the listener bus selected in the Mix Monitor.</summary>
    public sealed class MixMonitorMasterMeter
    {
        /// <summary>Lowest audition fader setting in decibels.</summary>
        public const float MinimumFaderDecibels = -60f;

        // A listener block can span more than one editor poll.
        private const double SignalTimeoutSeconds = 0.25d;

        /// <summary>Current audition fader setting in decibels.</summary>
        public float FaderDecibels { get; private set; }

        /// <summary>Whether the master audition is muted.</summary>
        public bool Muted { get; private set; }

        /// <summary>Left channel or the mono signal.</summary>
        public (float Level, float Held) Left => (_left.Level, _left.Held);

        /// <summary>Right channel or the mono signal.</summary>
        public (float Level, float Held) Right => (_right.Level, _right.Held);

        /// <summary>Short-term loudness in LUFS, or null without a reading.</summary>
        public double? ShortTermLufs => HasSignal ? _loudness.ShortTerm : null;

        /// <summary>Integrated loudness in LUFS, or null without a reading.</summary>
        public double? IntegratedLufs => _loudness.Integrated;

        /// <summary>Held linear true peak. Null without a reading or after an overrun.</summary>
        public float? TruePeak { get; private set; }

        /// <summary>Whether a gap interrupted true peak measurement.</summary>
        public bool TruePeakOverrun { get; private set; }

        /// <summary>Whether the selected listener bus is connected.</summary>
        public bool IsAttached => _tap != null;

        /// <summary>Whether the meter received recent listener blocks, including silence.</summary>
        public bool HasSignal { get; private set; }

        private readonly MasterLoudness _loudness = new();
        private AudioMixBus _bus;
        private StereoPeakTap _tap;
        private MixMonitorPeakChannel _left;
        private MixMonitorPeakChannel _right;
        private MixMonitorPeakChannel _truePeak;
        private double _lastSignalTime;

        internal MixMonitorMasterMeter() { }

        /// <summary>Whether the bus has an active listener and no competing source.</summary>
        public static bool CanMonitor(AudioMixBus bus)
        {
            return bus != null
                && bus.isActiveAndEnabled
                && bus.TryGetComponent(out AudioListener listener)
                && listener.isActiveAndEnabled
                && !bus.TryGetComponent<AudioSource>(out _);
        }

        /// <summary>Set temporary gain in dB and mute. Returns false for nonfinite gain or a disconnected bus.</summary>
        public bool SetAudition(float decibels, bool muted)
        {
            if (_tap == null || !AudioMath.IsFinite(decibels))
            {
                return false;
            }

            FaderDecibels = Mathf.Clamp(decibels, MinimumFaderDecibels, 0f);
            Muted = muted;
            _tap.AuditionGain = muted ? 0f : AudioMath.DecibelsToLinear(FaderDecibels);
            return true;
        }

        internal void Sample(AudioMixBus bus, double now)
        {
            if (!CanMonitor(bus))
            {
                Clear();
                return;
            }

            if (_bus != bus)
            {
                Clear();
                if (!bus.TryAttachPeakTap(out _tap))
                {
                    return;
                }

                _bus = bus;
            }

            ReadCapturedAudio(_tap, now);
        }

        internal void ReadCapturedAudio(StereoPeakTap tap, double now)
        {
            bool received = tap.TryRead(out float left, out float right);
            if (received)
            {
                _lastSignalTime = now;
            }

            bool hasSignal = received || (HasSignal && now < _lastSignalTime + SignalTimeoutSeconds);
            if (HasSignal && !hasSignal)
            {
                _loudness.Reset();
            }

            HasSignal = hasSignal;
            _left.Sample(received ? left : null, HasSignal, now);
            _right.Sample(received ? right : null, HasSignal, now);

            bool receivedTruePeak = tap.TryReadTruePeak(out float peak, out bool overrun, _loudness);
            if (overrun)
            {
                TruePeakOverrun = true;
                TruePeak = null;
                _truePeak = new();
                return;
            }
            if (receivedTruePeak)
            {
                TruePeakOverrun = false;
            }

            _truePeak.Sample(receivedTruePeak ? peak : null, receivedTruePeak, now);
            TruePeak = receivedTruePeak || 0f < _truePeak.Held ? _truePeak.Held : null;
        }

        internal void Clear()
        {
            if (_bus != null)
            {
                _bus.DetachPeakTap(_tap);
            }

            _bus = null;
            _tap = null;
            FaderDecibels = 0f;
            Muted = false;
            HasSignal = false;
            _left = new();
            _right = new();
            _truePeak = new();
            _loudness.Reset();
            TruePeak = null;
            TruePeakOverrun = false;
        }
    }
}
