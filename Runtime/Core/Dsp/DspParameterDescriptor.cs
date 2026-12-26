namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>
    /// Self-describing metadata for one parameter on a <see cref="DspSource"/> or <see cref="DspEffect"/>: key,
    /// human-readable name, clamped range, default value, strongly typed unit (with custom extension point), port
    /// kind, and whether it is write-only or a gate.
    /// </summary>
    public readonly struct DspParameterDescriptor : IEquatable<DspParameterDescriptor>
    {
        /// <summary>Canonical parameter key used by <see cref="DspSource.TrySetParameter"/> and modulation edges.</summary>
        public string Key { get; }

        /// <summary>Human-readable label shown in inspectors and graph sockets.</summary>
        public string DisplayName { get; }

        /// <summary>Lowest valid finite value for this parameter.</summary>
        public float MinimumValue { get; }

        /// <summary>Highest valid finite value for this parameter.</summary>
        public float MaximumValue { get; }

        /// <summary>Default finite value within [<see cref="MinimumValue"/>, <see cref="MaximumValue"/>].</summary>
        public float DefaultValue { get; }

        /// <summary>Strongly typed physical or musical unit for this parameter.</summary>
        public DspParameterUnit Unit { get; }

        /// <summary>User-defined unit suffix when <see cref="Unit"/> is <see cref="DspParameterUnit.Custom"/>; empty otherwise.</summary>
        public string CustomUnit { get; }

        /// <summary>Display suffix derived from <see cref="Unit"/> (or <see cref="CustomUnit"/> when custom).</summary>
        public string UnitLabel => FormatUnit(Unit, CustomUnit);

        /// <summary>Signal kind accepted by this parameter's modulation socket.</summary>
        public DspPortKind Kind { get; }

        /// <summary>Whether this parameter accepts writes only (for example an edge trigger) and cannot be read back.</summary>
        public bool IsWriteOnly { get; }

        /// <summary>Whether this write-only parameter is a gate, which stays open until a value below 0.5 closes it.</summary>
        /// <remarks>
        /// A wire writes to a gate when it rises to 0.5 and when it falls below. It writes to another write-only parameter only
        /// when it rises. A live voice opens a held gate again after a change of the output device. A custom node closes its gates
        /// in <c>Reset</c>, because each pass starts with them closed.
        /// </remarks>
        public bool IsGate { get; }

        public DspParameterDescriptor(
            string key,
            string displayName,
            float minimumValue,
            float maximumValue,
            float defaultValue,
            DspParameterUnit unit = DspParameterUnit.None,
            DspPortKind kind = DspPortKind.Control,
            bool isWriteOnly = false,
            string customUnit = "",
            bool isGate = false
        )
        {
            Key = key ?? string.Empty;
            DisplayName = string.IsNullOrWhiteSpace(displayName) ? Key : displayName;
            float min = AudioMath.IsFinite(minimumValue) ? minimumValue : float.MinValue;
            float max = AudioMath.IsFinite(maximumValue) ? maximumValue : float.MaxValue;
            if (max < min)
            {
                float swap = min;
                min = max;
                max = swap;
            }

            MinimumValue = min;
            MaximumValue = max;
            DefaultValue = AudioMath.IsFinite(defaultValue) ? AudioMath.Clamp(defaultValue, min, max) : min;
            Unit = NormalizeUnit(unit);
            CustomUnit = Unit == DspParameterUnit.Custom ? (customUnit ?? string.Empty) : string.Empty;
            Kind = kind == DspPortKind.Audio ? DspPortKind.Audio : DspPortKind.Control;
            IsWriteOnly = isWriteOnly || isGate;
            IsGate = isGate;
        }

        private static DspParameterUnit NormalizeUnit(DspParameterUnit unit)
        {
            switch (unit)
            {
                case DspParameterUnit.None:
                case DspParameterUnit.Hertz:
                case DspParameterUnit.Seconds:
                case DspParameterUnit.Decibels:
                case DspParameterUnit.Radians:
                case DspParameterUnit.Semitones:
                case DspParameterUnit.BeatsPerMinute:
                case DspParameterUnit.Beats:
                case DspParameterUnit.Custom:
                    return unit;
                default:
                    return DspParameterUnit.None;
            }
        }

        private static string FormatUnit(DspParameterUnit unit, string customUnit)
        {
            switch (unit)
            {
                case DspParameterUnit.Hertz:
                    return "Hz";
                case DspParameterUnit.Seconds:
                    return "s";
                case DspParameterUnit.Decibels:
                    return "dB";
                case DspParameterUnit.Radians:
                    return "rad";
                case DspParameterUnit.Semitones:
                    return "st";
                case DspParameterUnit.BeatsPerMinute:
                    return "BPM";
                case DspParameterUnit.Beats:
                    return "beats";
                case DspParameterUnit.Custom:
                    return customUnit ?? string.Empty;
                default:
                    return string.Empty;
            }
        }

        /// <summary>Clamps <paramref name="value"/> into [<see cref="MinimumValue"/>, <see cref="MaximumValue"/>], returning <see cref="DefaultValue"/> when non-finite.</summary>
        public float Clamp(float value)
        {
            return AudioMath.ClampFinite(value, MinimumValue, MaximumValue, DefaultValue);
        }

        public bool Equals(DspParameterDescriptor other)
        {
            return string.Equals(Key, other.Key, StringComparison.Ordinal)
                && string.Equals(DisplayName, other.DisplayName, StringComparison.Ordinal)
                && MinimumValue.Equals(other.MinimumValue)
                && MaximumValue.Equals(other.MaximumValue)
                && DefaultValue.Equals(other.DefaultValue)
                && Unit == other.Unit
                && string.Equals(CustomUnit, other.CustomUnit, StringComparison.Ordinal)
                && Kind == other.Kind
                && IsWriteOnly == other.IsWriteOnly
                && IsGate == other.IsGate;
        }

        public override bool Equals(object obj)
        {
            return obj is DspParameterDescriptor other && Equals(other);
        }

        public override int GetHashCode()
        {
            DxAudioHashCode hash = new();
            hash.Add(Key);
            hash.Add(DisplayName);
            hash.Add(MinimumValue);
            hash.Add(MaximumValue);
            hash.Add(DefaultValue);
            hash.Add((int)Unit);
            hash.Add(CustomUnit);
            hash.Add((int)Kind);
            hash.Add(IsWriteOnly);
            hash.Add(IsGate);
            return hash.ToHashCode();
        }
    }
}
