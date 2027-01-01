namespace WallstopStudios.DxAudio.Tests
{
    using System;
    using NUnit.Framework;

    public sealed class DspBakeTests
    {
        private static float[] MakeSine(int frameCount, int channels, int sampleRate, float frequencyHz, float amplitude)
        {
            float[] samples = new float[frameCount * channels];
            for (int frame = 0; frame < frameCount; ++frame)
            {
                float t = frame / (float)sampleRate;
                float left = MathF.Sin(2f * MathF.PI * frequencyHz * t) * amplitude;
                float right = MathF.Sin(2f * MathF.PI * (frequencyHz * 1.25f) * t) * amplitude;
                int offset = frame * channels;
                for (int ch = 0; ch < channels; ++ch)
                {
                    samples[offset + ch] = ch == 0 ? left : right;
                }
            }

            return samples;
        }

        [TestCase(DspWavBitDepth.Pcm16, 1, 48_000, 1_024, 1e-4f)]
        [TestCase(DspWavBitDepth.Pcm16, 2, 44_100, 1_024, 1e-4f)]
        [TestCase(DspWavBitDepth.Pcm24, 1, 48_000, 1_023, 1e-6f)]
        [TestCase(DspWavBitDepth.Pcm24, 2, 48_000, 1_024, 1e-6f)]
        public void WavWriterRoundTripsPcm16AndPcm24AcrossChannelLayouts(DspWavBitDepth bitDepth, int channels, int sampleRate, int frames, float maxSampleError)
        {
            float[] source = MakeSine(frames, channels, sampleRate, 440f, 0.8f);

            bool wrote = DspWavWriter.TryWriteBytes(source, frames, channels, sampleRate, bitDepth, out byte[] wavBytes, out string writeError);
            Assert.That(wrote, Is.True, writeError);
            Assert.That(writeError, Is.Empty);
            Assert.That(wavBytes != null, Is.True);

            int bytesPerSample = bitDepth == DspWavBitDepth.Pcm16 ? 2 : 3;
            int dataBytes = frames * channels * bytesPerSample;
            int padByte = dataBytes & 1;
            Assert.That(wavBytes.Length, Is.EqualTo(44 + dataBytes + padByte));

            bool read = DspWavWriter.TryRead(
                wavBytes,
                out float[] decoded,
                out int decodedFrames,
                out int decodedChannels,
                out int decodedRate,
                out DspWavBitDepth decodedDepth,
                out string readError
            );
            Assert.That(read, Is.True, readError);
            Assert.That(decodedFrames, Is.EqualTo(frames));
            Assert.That(decodedChannels, Is.EqualTo(channels));
            Assert.That(decodedRate, Is.EqualTo(sampleRate));
            Assert.That(decodedDepth, Is.EqualTo(bitDepth));
            Assert.That(decoded.Length, Is.EqualTo(source.Length));

            float worstError = 0f;
            int sourceLength = source.Length;
            for (int index = 0; index < sourceLength; ++index)
            {
                Assert.That(AudioMath.IsFinite(decoded[index]), Is.True, $"Decoded sample {index} is non-finite.");
                float diff = MathF.Abs(source[index] - decoded[index]);
                if (worstError < diff)
                {
                    worstError = diff;
                }
            }

            Assert.That(worstError, Is.LessThanOrEqualTo(maxSampleError));
        }

        [Test]
        public void WavWriterClampsOutOfRangeSamplesAndSanitizesNonFiniteValues()
        {
            float[] source = new float[] { -2.5f, 2.5f, float.NaN, float.PositiveInfinity, float.NegativeInfinity, 0.5f };

            bool wrote = DspWavWriter.TryWriteBytes(source, frameCount: 6, channels: 1, sampleRate: 48_000, DspWavBitDepth.Pcm24, out byte[] wavBytes, out string writeError);
            Assert.That(wrote, Is.True, writeError);

            bool read = DspWavWriter.TryRead(wavBytes, out float[] decoded, out int frames, out int channels, out int rate, out DspWavBitDepth depth, out string readError);
            Assert.That(read, Is.True, readError);
            Assert.That(frames, Is.EqualTo(6));
            Assert.That(channels, Is.EqualTo(1));
            Assert.That(rate, Is.EqualTo(48_000));
            Assert.That(depth, Is.EqualTo(DspWavBitDepth.Pcm24));
            Assert.That(decoded[0], Is.EqualTo(-1f).Within(1e-6f));
            Assert.That(decoded[1], Is.EqualTo(1f).Within(1e-6f));
            Assert.That(decoded[2], Is.EqualTo(0f));
            Assert.That(decoded[3], Is.EqualTo(0f));
            Assert.That(decoded[4], Is.EqualTo(0f));
            Assert.That(decoded[5], Is.EqualTo(0.5f).Within(1e-6f));
        }

        [Test]
        public void WavWriterRefusesInvalidArgumentsAndCorruptInput()
        {
            float[] valid = new float[] { 0f, 0.25f };

            Assert.That(DspWavWriter.TryWriteBytes(null, 2, 1, 48_000, DspWavBitDepth.Pcm16, out _, out string nullError), Is.False);
            Assert.That(nullError, Is.Not.Empty);

            Assert.That(DspWavWriter.TryWriteBytes(valid, 0, 1, 48_000, DspWavBitDepth.Pcm16, out _, out string frameError), Is.False);
            Assert.That(frameError, Is.Not.Empty);

            Assert.That(DspWavWriter.TryWriteBytes(valid, 2, 0, 48_000, DspWavBitDepth.Pcm16, out _, out string channelError), Is.False);
            Assert.That(channelError, Is.Not.Empty);

            Assert.That(DspWavWriter.TryWriteBytes(valid, 2, 1, 0, DspWavBitDepth.Pcm16, out _, out string rateError), Is.False);
            Assert.That(rateError, Is.Not.Empty);

            Assert.That(DspWavWriter.TryWriteBytes(valid, 2, 1, 48_000, (DspWavBitDepth)32, out _, out string depthError), Is.False);
            Assert.That(depthError, Is.Not.Empty);

            Assert.That(DspWavWriter.TryWriteBytes(valid, 4, 1, 48_000, DspWavBitDepth.Pcm16, out _, out string shortError), Is.False);
            Assert.That(shortError, Is.Not.Empty);

            Assert.That(DspWavWriter.TryRead(new byte[] { 1, 2, 3, 4 }, out _, out _, out _, out _, out _, out string corruptError), Is.False);
            Assert.That(corruptError, Is.Not.Empty);
        }

        [Test]
        public void ClipProcessorMatchesNativeChainThenGraphOrderBitForBitAndWavWithinZeroPointOneDecibels()
        {
            const int sampleRate = 48_000;
            const int channels = 2;
            const int frames = 4_096;
            const int blockFrames = 256;

            float[] dry = MakeSine(frames, channels, sampleRate, 880f, 0.7f);

            DspChain bakedChain = new();
            bakedChain.Add(new DspFilter { Mode = DspFilterMode.LowPass, FrequencyHz = 250f });
            bakedChain.Add(new DspDistortion { Drive = 3f });

            DspGraph bakedGraph = new();
            DspChain branchChain = new();
            branchChain.Add(new DspFilter { Mode = DspFilterMode.HighPass, FrequencyHz = 200f });
            Assert.That(bakedGraph.TryAddNode(new DspChain(), out int inNode), Is.True);
            Assert.That(bakedGraph.TryAddNode(branchChain, out int branchNode), Is.True);
            Assert.That(bakedGraph.TryAddNode(new DspChain(), out int outNode), Is.True);
            Assert.That(bakedGraph.TryAddEdge(inNode, branchNode), Is.True);
            Assert.That(bakedGraph.TryAddEdge(branchNode, outNode), Is.True);
            Assert.That(bakedGraph.TryPrepare(sampleRate, blockFrames, channels, inNode, outNode), Is.True);

            bool processedOk = DspClipProcessor.TryProcess(dry, frames, channels, sampleRate, bakedChain, bakedGraph, blockFrames, out float[] bakedPcm, out string error);
            Assert.That(processedOk, Is.True, error);
            Assert.That(bakedPcm.Length, Is.EqualTo(dry.Length));

            // Run native AudioFilterHost order (Chain then Graph) block-by-block on a fresh copy.
            DspChain nativeChain = new();
            nativeChain.Add(new DspFilter { Mode = DspFilterMode.LowPass, FrequencyHz = 250f });
            nativeChain.Add(new DspDistortion { Drive = 3f });
            Assert.That(nativeChain.TryPrepare(sampleRate, blockFrames, channels), Is.True);

            DspGraph nativeGraph = new();
            DspChain nativeBranchChain = new();
            nativeBranchChain.Add(new DspFilter { Mode = DspFilterMode.HighPass, FrequencyHz = 200f });
            Assert.That(nativeGraph.TryAddNode(new DspChain(), out int nIn), Is.True);
            Assert.That(nativeGraph.TryAddNode(nativeBranchChain, out int nBranch), Is.True);
            Assert.That(nativeGraph.TryAddNode(new DspChain(), out int nOut), Is.True);
            Assert.That(nativeGraph.TryAddEdge(nIn, nBranch), Is.True);
            Assert.That(nativeGraph.TryAddEdge(nBranch, nOut), Is.True);
            Assert.That(nativeGraph.TryPrepare(sampleRate, blockFrames, channels, nIn, nOut), Is.True);

            float[] nativePcm = (float[])dry.Clone();
            int nativeLength = nativePcm.Length;
            int samplesPerBlock = blockFrames * channels;
            for (int offset = 0; offset < nativeLength; offset += samplesPerBlock)
            {
                int count = Math.Min(samplesPerBlock, nativeLength - offset);
                nativeChain.Process(nativePcm, offset, count, channels);
                nativeGraph.Process(nativePcm, offset, count, channels);
            }

            for (int index = 0; index < nativeLength; ++index)
            {
                Assert.That(BitConverter.SingleToInt32Bits(bakedPcm[index]), Is.EqualTo(BitConverter.SingleToInt32Bits(nativePcm[index])), $"Mismatch at sample {index}");
            }

            // Round-trip through 16-bit WAV and verify parity within 0.1 dB RMS against native.
            Assert.That(DspWavWriter.TryWriteBytes(bakedPcm, frames, channels, sampleRate, DspWavBitDepth.Pcm16, out byte[] wavBytes, out string wavError), Is.True, wavError);
            Assert.That(DspWavWriter.TryRead(wavBytes, out float[] wavPcm, out _, out _, out _, out _, out string readError), Is.True, readError);

            double nativeRmsDb = AudioMeasure.MeasureLevel(nativePcm, channels).RmsDecibels;
            double wavRmsDb = AudioMeasure.MeasureLevel(wavPcm, channels).RmsDecibels;
            double dryRmsDb = AudioMeasure.MeasureLevel(dry, channels).RmsDecibels;

            Assert.That(Math.Abs(wavRmsDb - nativeRmsDb), Is.LessThanOrEqualTo(0.1d));
            Assert.That(Math.Abs(nativeRmsDb - dryRmsDb), Is.GreaterThan(1.0d));
        }

        [Test]
        public void BakeHashIsDeterministicSensitiveToChangesAndRoundTripsMetadataTag()
        {
            DspBakeHash first = DspBakeHash.Create();
            first.AddString("graph-a");
            first.AddInt32(48_000);
            first.AddUInt64(42UL);
            first.AddSingle(-0f);
            first.AddSamples(new float[] { 0.1f, -0.25f, 0.5f });

            DspBakeHash second = DspBakeHash.Create();
            second.AddString("graph-a");
            second.AddInt32(48_000);
            second.AddUInt64(42UL);
            second.AddSingle(0f);
            second.AddSamples(new float[] { 0.1f, -0.25f, 0.5f });

            DspBakeHash changed = DspBakeHash.Create();
            changed.AddString("graph-a");
            changed.AddInt32(48_000);
            changed.AddUInt64(43UL);
            changed.AddSingle(0f);
            changed.AddSamples(new float[] { 0.1f, -0.25f, 0.5f });

            Assert.That(first.Value, Is.EqualTo(second.Value));
            Assert.That(first.ToHexString(), Is.EqualTo(second.ToHexString()));
            Assert.That(first.Value, Is.Not.EqualTo(changed.Value));

            string tag = DspBakeHash.FormatTag(first.Value);
            Assert.That(DspBakeHash.TryParseTag(tag, out ulong parsed), Is.True);
            Assert.That(parsed, Is.EqualTo(first.Value));

            Assert.That(DspBakeHash.TryParseTag(string.Empty, out _), Is.False);
            Assert.That(DspBakeHash.TryParseTag("dxaudio-bake-hash:nothex", out _), Is.False);

            string existing = "custom-meta=keep-me";
            string upserted = DspBakeHash.UpsertTag(existing, DspBakeHash.TagPrefix, first.Value);
            upserted = DspBakeHash.UpsertTag(upserted, DspBakeHash.OutputTagPrefix, changed.Value);
            string updated = DspBakeHash.UpsertTag(upserted, DspBakeHash.TagPrefix, changed.Value);
            Assert.That(updated, Does.Contain("custom-meta=keep-me"));
            Assert.That(DspBakeHash.TryParseTag(updated, DspBakeHash.TagPrefix, out ulong updatedSource), Is.True);
            Assert.That(updatedSource, Is.EqualTo(changed.Value));
            Assert.That(DspBakeHash.TryParseTag(updated, DspBakeHash.OutputTagPrefix, out ulong updatedOutput), Is.True);
            Assert.That(updatedOutput, Is.EqualTo(changed.Value));
            Assert.That(DspBakeHash.ComputeBytes(new byte[] { 1, 2, 3 }), Is.Not.EqualTo(DspBakeHash.ComputeBytes(new byte[] { 1, 2, 4 })));
        }

        [Test]
        public void BakeHashCanonicalizesEveryFloatAndDoubleNaNBitPattern()
        {
            const int canonicalFloatBits = 0x7FC00000;
            const long canonicalDoubleBits = 0x7FF8000000000000L;

            DspBakeHash expectedSingle = DspBakeHash.Create();
            expectedSingle.AddInt32(canonicalFloatBits);

            float[] singleNans =
            {
                float.NaN,
                BitConverter.Int32BitsToSingle(canonicalFloatBits),
                BitConverter.Int32BitsToSingle(unchecked((int)0xFFC00000U)),
                BitConverter.Int32BitsToSingle(0x7FC12345),
            };
            foreach (float nan in singleNans)
            {
                DspBakeHash actual = DspBakeHash.Create();
                actual.AddSingle(nan);
                Assert.That(actual.Value, Is.EqualTo(expectedSingle.Value));
            }

            DspBakeHash expectedDouble = DspBakeHash.Create();
            expectedDouble.AddInt64(canonicalDoubleBits);

            double[] doubleNans =
            {
                double.NaN,
                BitConverter.Int64BitsToDouble(canonicalDoubleBits),
                BitConverter.Int64BitsToDouble(unchecked((long)0xFFF8000000000000UL)),
                BitConverter.Int64BitsToDouble(0x7FF8000000000001L),
            };
            foreach (double nan in doubleNans)
            {
                DspBakeHash actual = DspBakeHash.Create();
                actual.AddDouble(nan);
                Assert.That(actual.Value, Is.EqualTo(expectedDouble.Value));
            }
        }

        [Test]
        public void RenderVersionIsPositiveAndDistinguishesBakes()
        {
            Assert.That(0 < DspRenderer.RenderVersion, Is.True);

            DspBakeHash current = DspBakeHash.Create();
            current.AddInt32(1);
            current.AddInt32(DspRenderer.RenderVersion);

            DspBakeHash other = DspBakeHash.Create();
            other.AddInt32(1);
            other.AddInt32(DspRenderer.RenderVersion + 1);

            Assert.That(other.Value, Is.Not.EqualTo(current.Value));
        }

        [Test]
        public void BakeLogEntryRecordsAssetHashFramesAndDuration()
        {
            DspBakeLogEntry entry = new("Assets/Audio/Kick.asset", "Assets/Audio/Kick.wav", "0123456789abcdef", 48_000, 48_000, 1, DspBakeAction.Baked);

            Assert.That(entry.SourceAssetPath, Is.EqualTo("Assets/Audio/Kick.asset"));
            Assert.That(entry.OutputAssetPath, Is.EqualTo("Assets/Audio/Kick.wav"));
            Assert.That(entry.HashHex, Is.EqualTo("0123456789abcdef"));
            Assert.That(entry.FrameCount, Is.EqualTo(48_000));
            Assert.That(entry.SampleRate, Is.EqualTo(48_000));
            Assert.That(entry.Channels, Is.EqualTo(1));
            Assert.That(entry.DurationSeconds, Is.EqualTo(1.0d).Within(1e-9d));
            Assert.That(entry.Action, Is.EqualTo(DspBakeAction.Baked));
        }
    }
}
