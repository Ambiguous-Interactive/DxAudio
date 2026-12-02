namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>One deterministic build-time or editor bake outcome recorded for auditing and parity checks.</summary>
    public readonly struct DspBakeLogEntry : IEquatable<DspBakeLogEntry>
    {
        /// <summary>Project-relative path of the source graph or cue asset.</summary>
        public string SourceAssetPath { get; }

        /// <summary>Project-relative path of the baked WAV asset.</summary>
        public string OutputAssetPath { get; }

        /// <summary>Lowercase 16-character hexadecimal content hash for this bake.</summary>
        public string HashHex { get; }

        /// <summary>Number of audio sample frames in the baked WAV.</summary>
        public int FrameCount { get; }

        /// <summary>Sample rate in hertz of the baked WAV.</summary>
        public int SampleRate { get; }

        /// <summary>Channel count of the baked WAV.</summary>
        public int Channels { get; }

        /// <summary>Duration of the baked WAV in seconds.</summary>
        public double DurationSeconds => 0 < SampleRate ? FrameCount / (double)SampleRate : 0d;

        /// <summary>Whether the WAV was rendered or skipped because its stored hash already matched.</summary>
        public DspBakeAction Action { get; }

        public DspBakeLogEntry(string sourceAssetPath, string outputAssetPath, string hashHex, int frameCount, int sampleRate, int channels, DspBakeAction action)
        {
            SourceAssetPath = sourceAssetPath ?? string.Empty;
            OutputAssetPath = outputAssetPath ?? string.Empty;
            HashHex = hashHex ?? string.Empty;
            FrameCount = frameCount;
            SampleRate = sampleRate;
            Channels = channels;
            Action = action;
        }

        public static bool operator ==(DspBakeLogEntry left, DspBakeLogEntry right)
        {
            return left.Equals(right);
        }

        public static bool operator !=(DspBakeLogEntry left, DspBakeLogEntry right)
        {
            return !left.Equals(right);
        }

        public bool Equals(DspBakeLogEntry other)
        {
            return string.Equals(SourceAssetPath, other.SourceAssetPath, StringComparison.Ordinal)
                && string.Equals(OutputAssetPath, other.OutputAssetPath, StringComparison.Ordinal)
                && string.Equals(HashHex, other.HashHex, StringComparison.Ordinal)
                && FrameCount == other.FrameCount
                && SampleRate == other.SampleRate
                && Channels == other.Channels
                && Action == other.Action;
        }

        public override bool Equals(object obj)
        {
            return obj is DspBakeLogEntry other && Equals(other);
        }

        public override int GetHashCode()
        {
            HashCode hash = new();
            hash.Add(SourceAssetPath, StringComparer.Ordinal);
            hash.Add(OutputAssetPath, StringComparer.Ordinal);
            hash.Add(HashHex, StringComparer.Ordinal);
            hash.Add(FrameCount);
            hash.Add(SampleRate);
            hash.Add(Channels);
            hash.Add((int)Action);
            return hash.ToHashCode();
        }
    }
}
