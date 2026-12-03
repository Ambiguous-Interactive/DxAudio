namespace WallstopStudios.DxAudio
{
    using System;
    using System.Globalization;

    /// <summary>Deterministic 64-bit FNV-1a streaming hasher for build-time DSP bake fingerprints.</summary>
    public struct DspBakeHash : IEquatable<DspBakeHash>
    {
        /// <summary>Prefix used when storing a source bake fingerprint in Unity <c>AssetImporter.userData</c>.</summary>
        public const string TagPrefix = "dxaudio-bake-hash:";

        /// <summary>Prefix used when storing the baked WAV payload fingerprint in Unity <c>AssetImporter.userData</c>.</summary>
        public const string OutputTagPrefix = "dxaudio-bake-wav:";

        private const ulong OffsetBasis = 0xCBF29CE484222325UL;
        private const ulong Prime = 0x00000100000001B3UL;
        private const int HexLength = 16;

        /// <summary>Current 64-bit hash value.</summary>
        public ulong Value => _state;

        private ulong _state;

        private DspBakeHash(ulong initialState)
        {
            _state = initialState;
        }

        /// <summary>Starts a fresh hasher initialized to the FNV-1a 64-bit offset basis.</summary>
        public static DspBakeHash Create()
        {
            return new DspBakeHash(OffsetBasis);
        }

        /// <summary>Formats <paramref name="hash"/> as a 16-character lowercase hexadecimal string.</summary>
        public static string FormatHex(ulong hash)
        {
            return hash.ToString("x16", CultureInfo.InvariantCulture);
        }

        /// <summary>Computes a deterministic 64-bit FNV-1a hash over <paramref name="bytes"/>.</summary>
        public static ulong ComputeBytes(byte[] bytes)
        {
            DspBakeHash hash = Create();
            if (bytes == null)
            {
                hash.AddInt32(-1);
                return hash.Value;
            }

            hash.AddInt32(bytes.Length);
            foreach (byte value in bytes)
            {
                hash.AddByte(value);
            }

            return hash.Value;
        }

        /// <summary>Formats <paramref name="hash"/> as a metadata tag for storage in <c>AssetImporter.userData</c>.</summary>
        public static string FormatTag(ulong hash)
        {
            return TagPrefix + FormatHex(hash);
        }

        /// <summary>Formats <paramref name="hash"/> with a custom <paramref name="prefix"/>.</summary>
        public static string FormatTag(string prefix, ulong hash)
        {
            return (prefix ?? TagPrefix) + FormatHex(hash);
        }

        /// <summary>
        /// Replaces an existing tag with <paramref name="prefix"/> inside <paramref name="existingUserData"/> or
        /// appends it on a new line, preserving any unrelated metadata.
        /// </summary>
        public static string UpsertTag(string existingUserData, string prefix, ulong hash)
        {
            string resolvedPrefix = string.IsNullOrEmpty(prefix) ? TagPrefix : prefix;
            string replacement = resolvedPrefix + FormatHex(hash);
            if (string.IsNullOrEmpty(existingUserData))
            {
                return replacement;
            }

            int start = existingUserData.IndexOf(resolvedPrefix, StringComparison.Ordinal);
            if (start < 0)
            {
                string separator = existingUserData.EndsWith("\n", StringComparison.Ordinal) ? string.Empty : "\n";
                return existingUserData + separator + replacement;
            }

            int valueStart = start + resolvedPrefix.Length;
            int valueEnd = valueStart;
            int totalLength = existingUserData.Length;
            while (valueEnd < totalLength)
            {
                char ch = existingUserData[valueEnd];
                if (ch == '\r' || ch == '\n' || ch == ';' || ch == ' ')
                {
                    break;
                }

                ++valueEnd;
            }

            return existingUserData.Substring(0, start) + replacement + existingUserData.Substring(valueEnd);
        }

        /// <summary>Parses a bake fingerprint tag written by <see cref="FormatTag(ulong)"/>.</summary>
        public static bool TryParseTag(string userData, out ulong hash)
        {
            return TryParseTag(userData, TagPrefix, out hash);
        }

        /// <summary>Parses a bake fingerprint tag with the specified <paramref name="prefix"/>.</summary>
        public static bool TryParseTag(string userData, string prefix, out ulong hash)
        {
            if (string.IsNullOrEmpty(userData) || string.IsNullOrEmpty(prefix))
            {
                hash = 0UL;
                return false;
            }

            int prefixIndex = userData.IndexOf(prefix, StringComparison.Ordinal);
            if (prefixIndex < 0)
            {
                hash = 0UL;
                return false;
            }

            int hexStart = prefixIndex + prefix.Length;
            if (userData.Length < hexStart + HexLength)
            {
                hash = 0UL;
                return false;
            }

            int hexEnd = hexStart + HexLength;
            if (hexEnd < userData.Length)
            {
                char trailing = userData[hexEnd];
                if (trailing != '\r' && trailing != '\n' && trailing != ';' && trailing != ' ')
                {
                    hash = 0UL;
                    return false;
                }
            }

            for (int index = hexStart; index < hexEnd; ++index)
            {
                char ch = userData[index];
                bool isHex = ('0' <= ch && ch <= '9') || ('a' <= ch && ch <= 'f') || ('A' <= ch && ch <= 'F');
                if (!isHex)
                {
                    hash = 0UL;
                    return false;
                }
            }

            string hex = userData.Substring(hexStart, HexLength);
            if (!ulong.TryParse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out ulong parsed))
            {
                hash = 0UL;
                return false;
            }

            hash = parsed;
            return true;
        }

        public void AddByte(byte value)
        {
            unchecked
            {
                _state ^= value;
                _state *= Prime;
            }
        }

        public void AddBool(bool value)
        {
            AddByte(value ? (byte)1 : (byte)0);
        }

        public void AddInt32(int value)
        {
            uint bits = unchecked((uint)value);
            AddByte((byte)(bits & 0xFFU));
            AddByte((byte)((bits >> 8) & 0xFFU));
            AddByte((byte)((bits >> 16) & 0xFFU));
            AddByte((byte)((bits >> 24) & 0xFFU));
        }

        public void AddInt64(long value)
        {
            AddUInt64(unchecked((ulong)value));
        }

        public void AddUInt64(ulong value)
        {
            AddByte((byte)(value & 0xFFUL));
            AddByte((byte)((value >> 8) & 0xFFUL));
            AddByte((byte)((value >> 16) & 0xFFUL));
            AddByte((byte)((value >> 24) & 0xFFUL));
            AddByte((byte)((value >> 32) & 0xFFUL));
            AddByte((byte)((value >> 40) & 0xFFUL));
            AddByte((byte)((value >> 48) & 0xFFUL));
            AddByte((byte)((value >> 56) & 0xFFUL));
        }

        public void AddSingle(float value)
        {
            float normalized = float.IsNaN(value) ? float.NaN : (value == 0f ? 0f : value);
            AddInt32(BitConverter.SingleToInt32Bits(normalized));
        }

        public void AddDouble(double value)
        {
            double normalized = double.IsNaN(value) ? double.NaN : (value == 0d ? 0d : value);
            AddInt64(BitConverter.DoubleToInt64Bits(normalized));
        }

        public void AddString(string value)
        {
            if (value == null)
            {
                AddInt32(-1);
                return;
            }

            int length = value.Length;
            AddInt32(length);
            for (int index = 0; index < length; ++index)
            {
                char ch = value[index];
                AddByte((byte)(ch & 0xFF));
                AddByte((byte)((ch >> 8) & 0xFF));
            }
        }

        public void AddSamples(float[] samples)
        {
            if (samples == null)
            {
                AddInt32(-1);
                return;
            }

            AddInt32(samples.Length);
            foreach (float sample in samples)
            {
                AddSingle(sample);
            }
        }

        /// <summary>Returns the current hash formatted as 16 lowercase hexadecimal characters.</summary>
        public string ToHexString()
        {
            return FormatHex(_state);
        }

        public bool Equals(DspBakeHash other)
        {
            return _state == other._state;
        }

        public override bool Equals(object obj)
        {
            return obj is DspBakeHash other && Equals(other);
        }

        public override int GetHashCode()
        {
            return _state.GetHashCode();
        }
    }
}
