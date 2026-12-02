namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>
    /// Self-describing metadata for one parameter on a <see cref="DspSource"/> or <see cref="DspEffect"/>: key,
    /// human-readable name, clamped range, default value, unit, port kind, and write-only flag.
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

        /// <summary>Display unit string (for example <c>"Hz"</c>, <c>"s"</c>, <c>"dB"</c>, or empty).</summary>
        public string Unit { get; }

        /// <summary>Signal kind accepted by this parameter's modulation socket.</summary>
        public DspPortKind Kind { get; }

        /// <summary>Whether this parameter accepts writes only (for example an edge trigger) and cannot be read back.</summary>
        public bool IsWriteOnly { get; }

        public DspParameterDescriptor(
            string key,
            string displayName,
            float minimumValue,
            float maximumValue,
            float defaultValue,
            string unit = "",
            DspPortKind kind = DspPortKind.Control,
            bool isWriteOnly = false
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
            Unit = unit ?? string.Empty;
            Kind = kind == DspPortKind.Audio ? DspPortKind.Audio : DspPortKind.Control;
            IsWriteOnly = isWriteOnly;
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
                && string.Equals(Unit, other.Unit, StringComparison.Ordinal)
                && Kind == other.Kind
                && IsWriteOnly == other.IsWriteOnly;
        }

        public override bool Equals(object obj)
        {
            return obj is DspParameterDescriptor other && Equals(other);
        }

        public override int GetHashCode()
        {
            HashCode hash = new HashCode();
            hash.Add(Key, StringComparer.Ordinal);
            hash.Add(DisplayName, StringComparer.Ordinal);
            hash.Add(MinimumValue);
            hash.Add(MaximumValue);
            hash.Add(DefaultValue);
            hash.Add(Unit, StringComparer.Ordinal);
            hash.Add((int)Kind);
            hash.Add(IsWriteOnly);
            return hash.ToHashCode();
        }
    }
}
