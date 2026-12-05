namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System;
    using System.Collections.Generic;
    using NUnit.Framework;

    /// <summary>
    /// <see cref="DspRenderStream"/> output, chunk plan, refusals and allocations (#227). Runs on plain .NET and Unity EditMode.
    /// </summary>
    public sealed class DspRenderStreamTests
    {
        private const int SampleRate = 48_000;
        private const int Frames = 2_000;
        private const ulong Seed = 0x5EEDUL;

        private static IEnumerable<TestCaseData> StreamCases()
        {
            // Chunk sizes: one frame, a tail of 5 frames, a tail of 208 frames, an exact multiple, and the whole output.
            yield return new TestCaseData(1, 1, 0L, 1f).SetName("Stream.Chunk1.Mono");
            yield return new TestCaseData(7, 2, 300L, 0.5f).SetName("Stream.Chunk7.Stereo.Skip.Gain");
            yield return new TestCaseData(256, 1, 300L, 1f).SetName("Stream.Chunk256.Mono.Skip");
            yield return new TestCaseData(256, 2, 0L, 0.5f).SetName("Stream.Chunk256.Stereo.Gain");
            yield return new TestCaseData(1_000, 2, 300L, 0.5f).SetName("Stream.Chunk1000.Stereo.Skip.Gain");
            yield return new TestCaseData(Frames, 1, 0L, 1f).SetName("Stream.Whole.Mono");
            yield return new TestCaseData(Frames, 2, 300L, 0.5f).SetName("Stream.Whole.Stereo.Skip.Gain");
        }

        private static IEnumerable<TestCaseData> RefusalCases()
        {
            yield return new TestCaseData(true, 2, Frames + 1, 0L).SetName("Refuse.ChunkLongerThanOutput");
            yield return new TestCaseData(true, 2, 0, 0L).SetName("Refuse.EmptyChunk");
            yield return new TestCaseData(true, 2, -1, 0L).SetName("Refuse.NullChunk");
            yield return new TestCaseData(true, 2, -3, 0L).SetName("Refuse.PartialFrameChunk");
            yield return new TestCaseData(true, 1, 64, -1L).SetName("Refuse.NegativeSkip");
            yield return new TestCaseData(false, 1, 64, 0L).SetName("Refuse.UnpreparedRenderer");
        }

        private static DspRenderer Prepare(int channels, long totalFrames)
        {
            DspGraph graph = new();
            Assert.That(graph.TryAddSource(new DspNoise { Color = DspNoiseColor.Pink, Gain = 0.5f }, "noise", out int noiseNode), Is.True);
            DspChain chain = new();
            chain.Add(new DspFilter { Mode = DspFilterMode.LowPass, FrequencyHz = 2_000f });
            Assert.That(graph.TryAddNode(chain, "fx", out int fxNode), Is.True);
            Assert.That(graph.TryAddEdge(noiseNode, fxNode), Is.True);
            DspRenderer renderer = new();
            Assert.That(renderer.TryPrepare(graph, SampleRate, 256, channels, Seed, totalFrames, out string error), Is.True, error);
            return renderer;
        }

        private static float[] RenderOnePass(int channels, long skipFrames, float gain)
        {
            DspRenderer renderer = Prepare(channels, skipFrames + Frames);
            if (0L < skipFrames)
            {
                Assert.That(renderer.Render((int)skipFrames, new float[skipFrames * channels], 0), Is.EqualTo((int)skipFrames));
            }

            float[] output = new float[Frames * channels];
            Assert.That(renderer.Render(Frames, output, 0), Is.EqualTo(Frames));
            float peak = 0f;
            for (int index = 0, length = output.Length; index < length; ++index)
            {
                output[index] *= gain;
                peak = Math.Max(peak, Math.Abs(output[index]));
            }

            Assert.That(0.01f < peak, Is.True, "the fixture must render audible noise");
            return output;
        }

        [TestCaseSource(nameof(StreamCases))]
        public void StreamedChunksRebuildTheOnePassRenderAndNeverWrapPastTheEnd(int chunkFrames, int channels, long skipFrames, float gain)
        {
            float[] expected = RenderOnePass(channels, skipFrames, gain);
            DspRenderer renderer = Prepare(channels, skipFrames + Frames);
            WrappingClip clip = new(Frames, channels);

            bool streamed = DspRenderStream.TryStream(renderer, skipFrames, Frames, gain, new float[chunkFrames * channels], ref clip, out string error);

            Assert.That(streamed, Is.True, error);
            Assert.That(error, Is.Empty);
            Assert.That(clip.Samples, Is.EqualTo(expected));
            Assert.That(clip.Overran, Is.False, "a write that runs past the end wraps to the start of a Unity clip");
            Assert.That(clip.Writes, Is.EqualTo((Frames + chunkFrames - 1) / chunkFrames));
            Assert.That(renderer.IsComplete, Is.True);
        }

        [TestCase(1, 0L, 1f)]
        [TestCase(2, 300L, 0.5f)]
        public void FillRendersTheWholeDestinationAfterTheSkip(int channels, long skipFrames, float gain)
        {
            float[] expected = RenderOnePass(channels, skipFrames, gain);
            float[] destination = new float[Frames * channels];

            bool filled = DspRenderStream.TryFill(Prepare(channels, skipFrames + Frames), skipFrames, gain, destination, out string error);

            Assert.That(filled, Is.True, error);
            Assert.That(destination, Is.EqualTo(expected));
        }

        [TestCaseSource(nameof(RefusalCases))]
        public void StreamRefusesAShapeItCannotWriteWhole(bool prepared, int channels, int chunkFrames, long skipFrames)
        {
            DspRenderer renderer = prepared ? Prepare(channels, Frames) : new DspRenderer();
            // -1 means no chunk; -3 means three samples, which is not a whole number of stereo frames.
            float[] chunk = chunkFrames == -1 ? null : new float[chunkFrames == -3 ? 3 : chunkFrames * channels];
            WrappingClip clip = new(Frames, channels);

            bool streamed = DspRenderStream.TryStream(renderer, skipFrames, Frames, 1f, chunk, ref clip, out string error);

            Assert.That(streamed, Is.False);
            Assert.That(error, Does.Contain("render stream needs"));
            Assert.That(clip.Writes, Is.Zero);
        }

        [Test]
        public void ARefusedWriteStopsTheStreamWithTheSinksReason()
        {
            DspRenderer renderer = Prepare(1, Frames);
            RefusingSink sink = new(refuseAtWrite: 2);

            bool streamed = DspRenderStream.TryStream(renderer, 0L, Frames, 1f, new float[256], ref sink, out string error);

            Assert.That(streamed, Is.False);
            Assert.That(error, Is.EqualTo("refused write 2"));
            Assert.That(sink.Writes, Is.EqualTo(3));
            Assert.That(renderer.RenderedFrames, Is.EqualTo(3L * 256L));
        }

        [Test]
        public void AStreamThatRunsOutOfRenderedFramesReportsAStall()
        {
            DspRenderer renderer = Prepare(1, Frames - 1);
            WrappingClip clip = new(Frames, 1);

            bool streamed = DspRenderStream.TryStream(renderer, 0L, Frames, 1f, new float[256], ref clip, out string error);

            Assert.That(streamed, Is.False);
            Assert.That(error, Does.Contain("stalled before finishing"));
        }

        [Test]
        public void AWarmedStreamAllocatesNothing()
        {
            const long SkipFrames = 300L;
            DspRenderer renderer = Prepare(2, SkipFrames + Frames);
            float[] chunk = new float[256 * 2];
            WrappingClip clip = new(Frames, 2);
            bool streamed = true;
            void StreamOnce()
            {
                renderer.Reset();
                bool once = DspRenderStream.TryStream(renderer, SkipFrames, Frames, 0.5f, chunk, ref clip, out _);
                streamed = streamed && once;
            }

            StreamOnce();
            long allocated = AllocationCounter.Count(StreamOnce, 8);

            Assert.That(streamed, Is.True);
            Assert.That(allocated, Is.Zero);
        }

        /// <summary>Writes like Unity's <c>AudioClip.SetData</c>: the whole array at a frame offset, wrapping past the end to the start.</summary>
        private struct WrappingClip : IDspFrameSink
        {
            internal readonly float[] Samples;
            internal int Writes;
            internal bool Overran;
            private readonly int _channels;

            internal WrappingClip(int frames, int channels)
            {
                Samples = new float[frames * channels];
                Writes = 0;
                Overran = false;
                _channels = channels;
            }

            public bool TryWrite(float[] samples, int startFrame, out string error)
            {
                int clipFrames = Samples.Length / _channels;
                int writeFrames = samples.Length / _channels;
                bool overruns = clipFrames < startFrame + writeFrames;
                Overran = Overran || overruns;
                for (int frame = 0; frame < writeFrames; ++frame)
                {
                    Array.Copy(samples, frame * _channels, Samples, ((startFrame + frame) % clipFrames) * _channels, _channels);
                }

                ++Writes;
                error = string.Empty;
                return true;
            }
        }

        private struct RefusingSink : IDspFrameSink
        {
            internal int Writes;
            private readonly int _refuseAtWrite;

            internal RefusingSink(int refuseAtWrite)
            {
                Writes = 0;
                _refuseAtWrite = refuseAtWrite;
            }

            public bool TryWrite(float[] samples, int startFrame, out string error)
            {
                int write = Writes;
                ++Writes;
                if (write == _refuseAtWrite)
                {
                    error = $"refused write {write}";
                    return false;
                }

                error = string.Empty;
                return true;
            }
        }
    }
}
