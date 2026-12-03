namespace WallstopStudios.DxAudio
{
    using System;
    using System.Buffers;
    using System.IO;

    /// <summary>Engine-free RIFF/WAVE linear PCM encoder and decoder for 16-bit and 24-bit baked clips.</summary>
    public static class DspWavWriter
    {
        private const int HeaderBytes = 44;
        private const int FormatChunkSize = 16;
        private const ushort LinearPcmFormatTag = 1;
        private const double Pcm16Scale = 32_767d;
        private const double Pcm24Scale = 8_388_607d;
        private const int Pcm24MinValue = -8_388_608;
        private const int Pcm24MaxValue = 8_388_607;
        private const int WriteChunkSamples = 4_096;

        /// <summary>Encodes interleaved float PCM into a RIFF/WAVE byte array in a single exact-sized allocation.</summary>
        public static bool TryWriteBytes(float[] interleavedSamples, int frameCount, int channels, int sampleRate, DspWavBitDepth bitDepth, out byte[] wavBytes, out string error)
        {
            if (
                !TryValidateWriteLayout(
                    interleavedSamples,
                    frameCount,
                    channels,
                    sampleRate,
                    bitDepth,
                    out int bytesPerSample,
                    out int sampleTotal,
                    out long dataByteCount,
                    out long padByte,
                    out int blockAlign,
                    out uint byteRate,
                    out string validationError
                )
            )
            {
                wavBytes = null;
                error = validationError;
                return false;
            }

            byte[] result = new byte[HeaderBytes + dataByteCount + padByte];
            WriteHeader(result, channels, sampleRate, bytesPerSample, blockAlign, byteRate, dataByteCount, padByte);
            EncodeSamples(interleavedSamples, 0, sampleTotal, bitDepth, result, HeaderBytes);

            wavBytes = result;
            error = string.Empty;
            return true;
        }

        /// <summary>Encodes interleaved float PCM as a RIFF/WAVE file into <paramref name="output"/> using pooled scratch buffers.</summary>
        public static bool TryWrite(Stream output, float[] interleavedSamples, int frameCount, int channels, int sampleRate, DspWavBitDepth bitDepth, out string error)
        {
            if (output == null)
            {
                error = "WAV output stream is null.";
                return false;
            }

            if (!output.CanWrite)
            {
                error = "WAV output stream is not writable.";
                return false;
            }

            if (
                !TryValidateWriteLayout(
                    interleavedSamples,
                    frameCount,
                    channels,
                    sampleRate,
                    bitDepth,
                    out int bytesPerSample,
                    out int sampleTotal,
                    out long dataByteCount,
                    out long padByte,
                    out int blockAlign,
                    out uint byteRate,
                    out string validationError
                )
            )
            {
                error = validationError;
                return false;
            }

            int chunkSamples = sampleTotal < WriteChunkSamples ? sampleTotal : WriteChunkSamples;
            int chunkBytes = chunkSamples * bytesPerSample;
            int bufferSize = HeaderBytes < chunkBytes ? chunkBytes : HeaderBytes;
            byte[] scratch = ArrayPool<byte>.Shared.Rent(bufferSize);
            try
            {
                WriteHeader(scratch, channels, sampleRate, bytesPerSample, blockAlign, byteRate, dataByteCount, padByte);
                output.Write(scratch, 0, HeaderBytes);

                int cursor = 0;
                while (cursor < sampleTotal)
                {
                    int remaining = sampleTotal - cursor;
                    int batch = remaining < chunkSamples ? remaining : chunkSamples;
                    int writtenBytes = EncodeSamples(interleavedSamples, cursor, batch, bitDepth, scratch, 0);
                    output.Write(scratch, 0, writtenBytes);
                    cursor += batch;
                }

                if (padByte == 1L)
                {
                    output.WriteByte(0);
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(scratch);
            }

            error = string.Empty;
            return true;
        }

        /// <summary>Decodes a 16-bit or 24-bit linear PCM RIFF/WAVE buffer into interleaved float samples.</summary>
        public static bool TryRead(byte[] wavBytes, out float[] samples, out int frameCount, out int channels, out int sampleRate, out DspWavBitDepth bitDepth, out string error)
        {
            if (wavBytes == null || wavBytes.Length < HeaderBytes)
            {
                samples = null;
                frameCount = 0;
                channels = 0;
                sampleRate = 0;
                bitDepth = default;
                error = "WAV data is null or shorter than a 44-byte RIFF header.";
                return false;
            }

            if (!MatchesAscii4(wavBytes, 0, 'R', 'I', 'F', 'F') || !MatchesAscii4(wavBytes, 8, 'W', 'A', 'V', 'E'))
            {
                samples = null;
                frameCount = 0;
                channels = 0;
                sampleRate = 0;
                bitDepth = default;
                error = "Input bytes do not start with a valid RIFF/WAVE header.";
                return false;
            }

            uint declaredRiffSize = ReadUInt32LittleEndian(wavBytes, 4);
            long riffEndLong = 8L + declaredRiffSize;
            if (declaredRiffSize < 4U || wavBytes.Length < riffEndLong || int.MaxValue < riffEndLong)
            {
                samples = null;
                frameCount = 0;
                channels = 0;
                sampleRate = 0;
                bitDepth = default;
                error = "WAV RIFF chunk size is invalid or exceeds input buffer length.";
                return false;
            }

            int riffEnd = (int)riffEndLong;
            bool foundFmt = false;
            bool foundData = false;
            int parsedChannels = 0;
            int parsedRate = 0;
            uint parsedByteRate = 0U;
            int parsedBlockAlign = 0;
            int bitsPerSample = 0;
            int dataOffset = 0;
            int dataSize = 0;

            int offset = 12;
            while (offset + 8 <= riffEnd)
            {
                uint chunkSizeUnsigned = ReadUInt32LittleEndian(wavBytes, offset + 4);
                if (int.MaxValue < chunkSizeUnsigned)
                {
                    samples = null;
                    frameCount = 0;
                    channels = 0;
                    sampleRate = 0;
                    bitDepth = default;
                    error = "WAV chunk size exceeds 32-bit signed range.";
                    return false;
                }

                int chunkSize = (int)chunkSizeUnsigned;
                int payloadStart = offset + 8;
                if (riffEnd - payloadStart < chunkSize)
                {
                    samples = null;
                    frameCount = 0;
                    channels = 0;
                    sampleRate = 0;
                    bitDepth = default;
                    error = "WAV chunk payload is truncated.";
                    return false;
                }

                if (MatchesAscii4(wavBytes, offset, 'f', 'm', 't', ' '))
                {
                    if (chunkSize < FormatChunkSize)
                    {
                        samples = null;
                        frameCount = 0;
                        channels = 0;
                        sampleRate = 0;
                        bitDepth = default;
                        error = "WAV fmt chunk is smaller than 16 bytes.";
                        return false;
                    }

                    ushort formatTag = ReadUInt16LittleEndian(wavBytes, payloadStart);
                    if (formatTag != LinearPcmFormatTag)
                    {
                        samples = null;
                        frameCount = 0;
                        channels = 0;
                        sampleRate = 0;
                        bitDepth = default;
                        error = $"Unsupported WAV format tag {formatTag}; only linear PCM (1) is supported.";
                        return false;
                    }

                    parsedChannels = ReadUInt16LittleEndian(wavBytes, payloadStart + 2);
                    uint rateUnsigned = ReadUInt32LittleEndian(wavBytes, payloadStart + 4);
                    if (rateUnsigned == 0U || int.MaxValue < rateUnsigned)
                    {
                        samples = null;
                        frameCount = 0;
                        channels = 0;
                        sampleRate = 0;
                        bitDepth = default;
                        error = "WAV sample rate is out of supported range.";
                        return false;
                    }

                    parsedRate = (int)rateUnsigned;
                    parsedByteRate = ReadUInt32LittleEndian(wavBytes, payloadStart + 8);
                    parsedBlockAlign = ReadUInt16LittleEndian(wavBytes, payloadStart + 12);
                    bitsPerSample = ReadUInt16LittleEndian(wavBytes, payloadStart + 14);
                    foundFmt = true;
                }
                else if (MatchesAscii4(wavBytes, offset, 'd', 'a', 't', 'a'))
                {
                    dataOffset = payloadStart;
                    dataSize = chunkSize;
                    foundData = true;
                }

                int paddedSize = (chunkSize & 1) == 1 ? chunkSize + 1 : chunkSize;
                if (riffEnd - payloadStart < paddedSize)
                {
                    samples = null;
                    frameCount = 0;
                    channels = 0;
                    sampleRate = 0;
                    bitDepth = default;
                    error = "WAV odd-sized chunk is missing its trailing RIFF pad byte.";
                    return false;
                }

                offset = payloadStart + paddedSize;
            }

            if (offset < riffEnd)
            {
                samples = null;
                frameCount = 0;
                channels = 0;
                sampleRate = 0;
                bitDepth = default;
                error = "WAV stream contains a truncated trailing chunk header.";
                return false;
            }

            if (!foundFmt || !foundData)
            {
                samples = null;
                frameCount = 0;
                channels = 0;
                sampleRate = 0;
                bitDepth = default;
                error = "WAV stream is missing a required fmt or data chunk.";
                return false;
            }

            if (parsedChannels <= 0 || parsedRate <= 0)
            {
                samples = null;
                frameCount = 0;
                channels = 0;
                sampleRate = 0;
                bitDepth = default;
                error = "WAV fmt chunk has invalid channel count or sample rate.";
                return false;
            }

            DspWavBitDepth parsedDepth;
            int bytesPerSample;
            if (bitsPerSample == 16)
            {
                parsedDepth = DspWavBitDepth.Pcm16;
                bytesPerSample = 2;
            }
            else if (bitsPerSample == 24)
            {
                parsedDepth = DspWavBitDepth.Pcm24;
                bytesPerSample = 3;
            }
            else
            {
                samples = null;
                frameCount = 0;
                channels = 0;
                sampleRate = 0;
                bitDepth = default;
                error = $"Unsupported WAV bit depth {bitsPerSample}; only 16-bit and 24-bit PCM are supported.";
                return false;
            }

            int blockAlign = parsedChannels * bytesPerSample;
            long expectedByteRate = (long)parsedRate * blockAlign;
            if (parsedBlockAlign != blockAlign || parsedByteRate != expectedByteRate)
            {
                samples = null;
                frameCount = 0;
                channels = 0;
                sampleRate = 0;
                bitDepth = default;
                error = $"WAV fmt header blockAlign ({parsedBlockAlign}) or byteRate ({parsedByteRate}) does not match expected ({blockAlign}, {expectedByteRate}).";
                return false;
            }

            if (dataSize <= 0 || (dataSize % blockAlign) != 0)
            {
                samples = null;
                frameCount = 0;
                channels = 0;
                sampleRate = 0;
                bitDepth = default;
                error = "WAV data chunk length is empty or not aligned to sample frames.";
                return false;
            }

            int parsedFrames = dataSize / blockAlign;
            int totalSamples = parsedFrames * parsedChannels;
            float[] decoded = new float[totalSamples];

            if (parsedDepth == DspWavBitDepth.Pcm16)
            {
                for (int index = 0; index < totalSamples; ++index)
                {
                    int pos = dataOffset + (index * 2);
                    short raw = unchecked((short)(wavBytes[pos] | (wavBytes[pos + 1] << 8)));
                    float value = (float)(raw / Pcm16Scale);
                    decoded[index] = value < -1f ? -1f : value;
                }
            }
            else
            {
                for (int index = 0; index < totalSamples; ++index)
                {
                    int pos = dataOffset + (index * 3);
                    int raw = wavBytes[pos] | (wavBytes[pos + 1] << 8) | (wavBytes[pos + 2] << 16);
                    if ((raw & 0x800000) != 0)
                    {
                        raw |= unchecked((int)0xFF000000);
                    }

                    float value = (float)(raw / Pcm24Scale);
                    decoded[index] = value < -1f ? -1f : value;
                }
            }

            samples = decoded;
            frameCount = parsedFrames;
            channels = parsedChannels;
            sampleRate = parsedRate;
            bitDepth = parsedDepth;
            error = string.Empty;
            return true;
        }

        private static bool TryValidateWriteLayout(
            float[] interleavedSamples,
            int frameCount,
            int channels,
            int sampleRate,
            DspWavBitDepth bitDepth,
            out int bytesPerSample,
            out int sampleTotal,
            out long dataByteCount,
            out long padByte,
            out int blockAlign,
            out uint byteRate,
            out string error
        )
        {
            if (interleavedSamples == null)
            {
                bytesPerSample = 0;
                sampleTotal = 0;
                dataByteCount = 0L;
                padByte = 0L;
                blockAlign = 0;
                byteRate = 0U;
                error = "WAV source sample buffer is null.";
                return false;
            }

            if (frameCount <= 0)
            {
                bytesPerSample = 0;
                sampleTotal = 0;
                dataByteCount = 0L;
                padByte = 0L;
                blockAlign = 0;
                byteRate = 0U;
                error = "WAV frame count must be positive.";
                return false;
            }

            if (channels <= 0 || ushort.MaxValue < channels)
            {
                bytesPerSample = 0;
                sampleTotal = 0;
                dataByteCount = 0L;
                padByte = 0L;
                blockAlign = 0;
                byteRate = 0U;
                error = "WAV channel count must be between 1 and 65535.";
                return false;
            }

            if (sampleRate <= 0)
            {
                bytesPerSample = 0;
                sampleTotal = 0;
                dataByteCount = 0L;
                padByte = 0L;
                blockAlign = 0;
                byteRate = 0U;
                error = "WAV sample rate must be positive.";
                return false;
            }

            int resolvedBytesPerSample;
            switch (bitDepth)
            {
                case DspWavBitDepth.Pcm16:
                    resolvedBytesPerSample = 2;
                    break;
                case DspWavBitDepth.Pcm24:
                    resolvedBytesPerSample = 3;
                    break;
                default:
                    bytesPerSample = 0;
                    sampleTotal = 0;
                    dataByteCount = 0L;
                    padByte = 0L;
                    blockAlign = 0;
                    byteRate = 0U;
                    error = $"Unsupported WAV bit depth '{(int)bitDepth}'. Choose Pcm16 or Pcm24.";
                    return false;
            }

            long totalSamples = (long)frameCount * channels;
            if (interleavedSamples.Length < totalSamples)
            {
                bytesPerSample = 0;
                sampleTotal = 0;
                dataByteCount = 0L;
                padByte = 0L;
                blockAlign = 0;
                byteRate = 0U;
                error = $"WAV sample buffer holds {interleavedSamples.Length} sample(s), fewer than required {totalSamples}.";
                return false;
            }

            long resolvedDataBytes = totalSamples * resolvedBytesPerSample;
            long resolvedPadByte = resolvedDataBytes & 1L;
            long maxDataBytes = (long)int.MaxValue - HeaderBytes - resolvedPadByte;
            if (resolvedDataBytes <= 0L || maxDataBytes < resolvedDataBytes)
            {
                bytesPerSample = 0;
                sampleTotal = 0;
                dataByteCount = 0L;
                padByte = 0L;
                blockAlign = 0;
                byteRate = 0U;
                error = "WAV payload size exceeds the 32-bit RIFF size limit.";
                return false;
            }

            int resolvedBlockAlign = channels * resolvedBytesPerSample;
            if (ushort.MaxValue < resolvedBlockAlign)
            {
                bytesPerSample = 0;
                sampleTotal = 0;
                dataByteCount = 0L;
                padByte = 0L;
                blockAlign = 0;
                byteRate = 0U;
                error = "WAV block align exceeds 16-bit header capacity.";
                return false;
            }

            long byteRateLong = (long)sampleRate * resolvedBlockAlign;
            if (uint.MaxValue < byteRateLong)
            {
                bytesPerSample = 0;
                sampleTotal = 0;
                dataByteCount = 0L;
                padByte = 0L;
                blockAlign = 0;
                byteRate = 0U;
                error = "WAV byte rate exceeds 32-bit header capacity.";
                return false;
            }

            bytesPerSample = resolvedBytesPerSample;
            sampleTotal = (int)totalSamples;
            dataByteCount = resolvedDataBytes;
            padByte = resolvedPadByte;
            blockAlign = resolvedBlockAlign;
            byteRate = (uint)byteRateLong;
            error = string.Empty;
            return true;
        }

        private static void WriteHeader(byte[] destination, int channels, int sampleRate, int bytesPerSample, int blockAlign, uint byteRate, long dataByteCount, long padByte)
        {
            WriteAscii4(destination, 0, 'R', 'I', 'F', 'F');
            WriteUInt32LittleEndian(destination, 4, (uint)(36L + dataByteCount + padByte));
            WriteAscii4(destination, 8, 'W', 'A', 'V', 'E');
            WriteAscii4(destination, 12, 'f', 'm', 't', ' ');
            WriteUInt32LittleEndian(destination, 16, FormatChunkSize);
            WriteUInt16LittleEndian(destination, 20, LinearPcmFormatTag);
            WriteUInt16LittleEndian(destination, 22, (ushort)channels);
            WriteUInt32LittleEndian(destination, 24, (uint)sampleRate);
            WriteUInt32LittleEndian(destination, 28, byteRate);
            WriteUInt16LittleEndian(destination, 32, (ushort)blockAlign);
            WriteUInt16LittleEndian(destination, 34, (ushort)(bytesPerSample * 8));
            WriteAscii4(destination, 36, 'd', 'a', 't', 'a');
            WriteUInt32LittleEndian(destination, 40, (uint)dataByteCount);
        }

        private static int EncodeSamples(float[] source, int sourceOffset, int sampleCount, DspWavBitDepth bitDepth, byte[] destination, int destinationOffset)
        {
            int byteOffset = destinationOffset;
            if (bitDepth == DspWavBitDepth.Pcm16)
            {
                for (int index = 0; index < sampleCount; ++index)
                {
                    float sample = SanitizeSample(source[sourceOffset + index]);
                    int quantized = (int)Math.Round(sample * Pcm16Scale, MidpointRounding.AwayFromZero);
                    if (quantized < short.MinValue)
                    {
                        quantized = short.MinValue;
                    }
                    else if (short.MaxValue < quantized)
                    {
                        quantized = short.MaxValue;
                    }

                    destination[byteOffset] = (byte)(quantized & 0xFF);
                    destination[byteOffset + 1] = (byte)((quantized >> 8) & 0xFF);
                    byteOffset += 2;
                }
            }
            else
            {
                for (int index = 0; index < sampleCount; ++index)
                {
                    float sample = SanitizeSample(source[sourceOffset + index]);
                    int quantized = (int)Math.Round(sample * Pcm24Scale, MidpointRounding.AwayFromZero);
                    if (quantized < Pcm24MinValue)
                    {
                        quantized = Pcm24MinValue;
                    }
                    else if (Pcm24MaxValue < quantized)
                    {
                        quantized = Pcm24MaxValue;
                    }

                    destination[byteOffset] = (byte)(quantized & 0xFF);
                    destination[byteOffset + 1] = (byte)((quantized >> 8) & 0xFF);
                    destination[byteOffset + 2] = (byte)((quantized >> 16) & 0xFF);
                    byteOffset += 3;
                }
            }

            return byteOffset - destinationOffset;
        }

        private static float SanitizeSample(float sample)
        {
            if (!AudioMath.IsFinite(sample))
            {
                return 0f;
            }

            if (sample < -1f)
            {
                return -1f;
            }

            if (1f < sample)
            {
                return 1f;
            }

            return sample;
        }

        private static void WriteAscii4(byte[] buffer, int offset, char a, char b, char c, char d)
        {
            buffer[offset] = (byte)a;
            buffer[offset + 1] = (byte)b;
            buffer[offset + 2] = (byte)c;
            buffer[offset + 3] = (byte)d;
        }

        private static bool MatchesAscii4(byte[] buffer, int offset, char a, char b, char c, char d)
        {
            return buffer[offset] == (byte)a && buffer[offset + 1] == (byte)b && buffer[offset + 2] == (byte)c && buffer[offset + 3] == (byte)d;
        }

        private static void WriteUInt16LittleEndian(byte[] buffer, int offset, ushort value)
        {
            buffer[offset] = (byte)(value & 0xFFU);
            buffer[offset + 1] = (byte)((value >> 8) & 0xFFU);
        }

        private static void WriteUInt32LittleEndian(byte[] buffer, int offset, uint value)
        {
            buffer[offset] = (byte)(value & 0xFFU);
            buffer[offset + 1] = (byte)((value >> 8) & 0xFFU);
            buffer[offset + 2] = (byte)((value >> 16) & 0xFFU);
            buffer[offset + 3] = (byte)((value >> 24) & 0xFFU);
        }

        private static ushort ReadUInt16LittleEndian(byte[] buffer, int offset)
        {
            return (ushort)(buffer[offset] | (buffer[offset + 1] << 8));
        }

        private static uint ReadUInt32LittleEndian(byte[] buffer, int offset)
        {
            return (uint)buffer[offset] | ((uint)buffer[offset + 1] << 8) | ((uint)buffer[offset + 2] << 16) | ((uint)buffer[offset + 3] << 24);
        }
    }
}
