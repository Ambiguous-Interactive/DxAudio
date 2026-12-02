namespace WallstopStudios.DxAudio
{
    using System;
    using System.Globalization;

    /// <summary>Deterministic 64-bit FNV-1a streaming hasher for build-time DSP bake fingerprints.</summary>
    public struct DspBakeHash : IEquatable<DspBakeHash>
    {
        /// <summary>Prefix used when storing a bake fingerprint in Unity <c>AssetImporter.userData</c>.</summary>
        public const string TagPrefix = "dxaudio-bake-hash:";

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

        /// <summary>Formats <paramref name="hash"/> as a metadata tag for storage in <c>AssetImporter.userData</c>.</summary>
        public static string FormatTag(ulong hash)
        {
            return TagPrefix + FormatHex(hash);
        }

        /// <summary>Parses a bake fingerprint tag written by <see cref="FormatTag(ulong)"/>.</summary>
        public static bool TryParseTag(string userData, out ulong hash)
        {
            if (string.IsNullOrEmpty(userData))
            {
                hash = 0UL;
                return false;
            }

            int prefixIndex = userData.IndexOf(TagPrefix, StringComparison.Ordinal);
            if (prefixIndex < 0)
            {
                hash = 0UL;
                return false;
            }

            int hexStart = prefixIndex + TagPrefix.Length;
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

        public static bool operator ==(DspBakeHash left, DspBakeHash right)
        {
            return left.Equals(right);
        }

        public static bool operator !=(DspBakeHash left, DspBakeHash right)
        {
            return !left.Equals(right);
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

            int length = samples.Length;
            AddInt32(length);
            for (int index = 0; index < length; ++index)
            {
                AddSingle(samples[index]);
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
