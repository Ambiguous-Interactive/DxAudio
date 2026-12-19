namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>
    /// Snapshot of one parameter modulation socket on a <see cref="DspGraph"/> node: its descriptor, its current knob
    /// value, and its optional connected modulation wire (<see cref="SourceNode"/>, <see cref="Attenuator"/>, and
    /// <see cref="Offset"/>). When wired, the modulation stream overrides the knob as <c>Offset + (signal * Attenuator)</c>.
    /// </summary>
    public readonly struct DspModulationSocket : IEquatable<DspModulationSocket>
    {
        /// <summary>Descriptor of the target parameter.</summary>
        public DspParameterDescriptor Descriptor { get; }

        /// <summary>Current scalar knob value (zero when the parameter is write-only).</summary>
        public float KnobValue { get; }

        /// <summary>Whether a control wire is currently connected to this socket.</summary>
        public bool IsWired => 0 <= SourceNode;

        /// <summary>Graph node index driving this socket, or -1 when unwired.</summary>
        public int SourceNode { get; }

        /// <summary>Linear scale applied to the incoming control stream when wired.</summary>
        public float Attenuator { get; }

        /// <summary>Offset added after attenuation when wired so a bipolar or unipolar stream maps into the parameter range.</summary>
        public float Offset { get; }

        public DspModulationSocket(in DspParameterDescriptor descriptor, float knobValue, int sourceNode, float attenuator, float offset)
        {
            Descriptor = descriptor;
            KnobValue = knobValue;
            SourceNode = sourceNode;
            Attenuator = attenuator;
            Offset = offset;
        }

        /// <summary>Evaluates the effective target parameter value for a control sample <paramref name="wireSample"/>.</summary>
        public float Evaluate(float wireSample)
        {
            if (!IsWired)
            {
                return KnobValue;
            }

            float raw = Offset + (wireSample * Attenuator);
            return Descriptor.Clamp(raw);
        }

        public bool Equals(DspModulationSocket other)
        {
            return Descriptor.Equals(other.Descriptor)
                && KnobValue.Equals(other.KnobValue)
                && SourceNode == other.SourceNode
                && Attenuator.Equals(other.Attenuator)
                && Offset.Equals(other.Offset);
        }

        public override bool Equals(object obj)
        {
            return obj is DspModulationSocket other && Equals(other);
        }

        public override int GetHashCode()
        {
            DxAudioHashCode hash = new();
            hash.Add(Descriptor.GetHashCode());
            hash.Add(KnobValue);
            hash.Add(SourceNode);
            hash.Add(Attenuator);
            hash.Add(Offset);
            return hash.ToHashCode();
        }
    }
}
