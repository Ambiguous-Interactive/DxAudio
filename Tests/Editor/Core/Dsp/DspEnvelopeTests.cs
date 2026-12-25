namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System;
    using System.Collections.Generic;
    using NUnit.Framework;

    [TestFixture]
    public sealed class DspEnvelopeTests
    {
        private const int SampleRate = 48_000;
        private const int BlockFrames = 256;
        private const DspEnvelopeCurve Linear = DspEnvelopeCurve.Linear;
        private const DspEnvelopeCurve Exponential = DspEnvelopeCurve.Exponential;

        private static DspEnvelope Prepared(DspEnvelope envelope)
        {
            Assert.That(envelope.TryPrepare(SampleRate, BlockFrames, 1), Is.True);
            return envelope;
        }

        private static float[] Render(DspSource source, int frames, int blockFrames = BlockFrames)
        {
            float[] samples = new float[frames];
            for (int start = 0; start < frames; start += blockFrames)
            {
                source.Process(samples, start, Math.Min(blockFrames, frames - start), 1);
            }

            return samples;
        }

        private static DspGraph GraphOf(params (string Path, DspSource Source)[] nodes)
        {
            DspGraph graph = new();
            foreach ((string path, DspSource source) in nodes)
            {
                Assert.That(graph.TryAddSource(source, path, out _), Is.True, path);
            }

            return graph;
        }

        /// <summary>Renders the last node of <paramref name="graph"/>, with changes to its parameters at exact frames.</summary>
        private static float[] Render(DspGraph graph, int frames, int blockFrames, params (long Frame, string Address, float Value)[] changes)
        {
            Assert.That(graph.TryPrepare(SampleRate, blockFrames, 1, graph.NodeCount - 1, out string error), Is.True, error);
            DspRenderer renderer = new();
            Assert.That(renderer.TryPrepare(graph, SampleRate, blockFrames, 1, 7UL, frames), Is.True);
            foreach ((long frame, string address, float value) in changes)
            {
                int split = address.IndexOf('.');
                Assert.That(renderer.TryScheduleParameter(frame, new(address.Substring(0, split), address.Substring(split + 1)), value), Is.True, address);
            }

            float[] samples = new float[frames];
            Assert.That(renderer.Render(frames, samples, 0), Is.EqualTo(frames));
            return samples;
        }

        private static double LargestStep(float[] samples)
        {
            double largest = 0d;
            int count = samples.Length;
            for (int index = 1; index < count; ++index)
            {
                largest = Math.Max(largest, Math.Abs((double)samples[index] - samples[index - 1]));
            }

            return largest;
        }

        private static double ZeroCrossingHz(float[] samples, int start, int end)
        {
            double first = -1d;
            double last = -1d;
            int cycles = -1;
            for (int index = start + 1; index < end; ++index)
            {
                if (samples[index - 1] < 0f && 0f <= samples[index])
                {
                    last = index - (samples[index] / ((double)samples[index] - samples[index - 1]));
                    first = first < 0d ? last : first;
                    ++cycles;
                }
            }

            return cycles * SampleRate / (last - first);
        }

        [Test]
        public void AttackStartsAtTheExactFrameOfTheGate([Values(1, 64, 256)] int blockFrames, [Values] bool wired)
        {
            const int Open = 1_000;
            const int Close = 3_001;
            const int Frames = 6_000;
            DspControlEnvelope envelope = new() { AttackSeconds = 0.05f, ReleaseSeconds = 0.05f };
            float[] samples;
            if (wired)
            {
                DspGraph graph = GraphOf(("wire", new Pulse(Open, Close)), ("envelope", envelope));
                Assert.That(graph.TryAddModulationEdge(0, 1, "gate"), Is.True);
                samples = Render(graph, Frames, blockFrames);
            }
            else
            {
                samples = Render(GraphOf(("envelope", envelope)), Frames, blockFrames, (Open, "envelope.gate", 1f), (Close, "envelope.gate", 0f));
            }

            // The first frame of the gate has the level that the attack starts from.
            for (int frame = 0; frame <= Open; ++frame)
            {
                Assert.That(samples[frame], Is.Zero, $"frame {frame}");
            }

            for (int frame = Open + 1; frame <= Close; ++frame)
            {
                Assert.That(samples[frame - 1] < samples[frame], Is.True, $"frame {frame} rises");
            }

            for (int frame = Close + 1; frame < Frames; ++frame)
            {
                Assert.That(samples[frame] < samples[frame - 1], Is.True, $"frame {frame} falls");
            }
        }

        [TestCase(Linear, 0.002f)]
        [TestCase(Linear, 0.5f)]
        [TestCase(Exponential, 0.002f)]
        [TestCase(Exponential, 0.5f)]
        public void AttackReachesNinetyPercentOfThePeakInItsTime(DspEnvelopeCurve curve, float seconds)
        {
            DspEnvelope envelope = Prepared(new DspEnvelope { Curve = curve, AttackSeconds = seconds });
            envelope.SetGate(true);
            float[] samples = Render(envelope, 2 * SampleRate);
            int crossed = Array.FindIndex(samples, sample => 0.9f <= sample);
            Assert.That(crossed, Is.EqualTo(seconds * SampleRate).Within(1.001d));
        }

        [Test]
        public void HoldKeepsThePeakForItsTime()
        {
            DspEnvelope envelope = Prepared(
                new DspEnvelope
                {
                    AttackSeconds = 0f,
                    HoldSeconds = 0.01f,
                    DecaySeconds = 0f,
                    SustainLevel = 0.25f,
                }
            );
            envelope.SetGate(true);
            const int Frames = 1_000;
            float[] samples = Render(envelope, Frames);
            for (int frame = 0; frame < Frames; ++frame)
            {
                Assert.That(samples[frame], Is.EqualTo(frame < 480 ? 1f : 0.25f), $"frame {frame}");
            }
        }

        [Test]
        public void AnOpenGateHoldsTheSustainForTenSeconds([Values] bool linear, [Values(0f, 0.3f, 0.7f, 1f)] float sustain)
        {
            DspEnvelope envelope = Prepared(new DspEnvelope { Curve = linear ? Linear : Exponential, SustainLevel = sustain });
            envelope.SetGate(true);

            // An exponential decay is 60 dB nearer after its time, and arrives after another third of it.
            int arrived = (int)(SampleRate * (2d * envelope.AttackSeconds + 1.4d * envelope.DecaySeconds));
            Render(envelope, arrived);
            float[] held = Render(envelope, 10 * SampleRate);
            foreach (float sample in held)
            {
                Assert.That(sample, Is.EqualTo(sustain).Within(1e-6f));
            }

            Assert.That(envelope.IsActive, Is.True, "An open gate keeps the envelope active, also at a sustain of 0.");
        }

        [Test]
        public void ReleaseIsSixtyDecibelsDownAtItsTimeFromEveryStage(
            [Values(0.1f, 1f, 3f)] float releaseSeconds,
            [Values(300, 1_000, 12_000)] int openFrames,
            [Values(0.004f, 0.7f)] float sustain
        )
        {
            DspEnvelope envelope = Prepared(new DspEnvelope { ReleaseSeconds = releaseSeconds, SustainLevel = sustain });
            envelope.SetGate(true);
            Render(envelope, openFrames);
            envelope.SetGate(false);
            float[] samples = Render(envelope, (int)(releaseSeconds * 1.5f * SampleRate));
            int crossed = Array.FindIndex(samples, sample => sample <= samples[0] * 0.001f);
            Assert.That(crossed, Is.EqualTo(releaseSeconds * SampleRate).Within(1).Percent, $"from {samples[0]}");
            Assert.That(samples[samples.Length - 1], Is.Zero);
            Assert.That(envelope.IsActive, Is.False);
        }

        [Test]
        public void ALinearFallTakesItsTimeFromAnyLevel([Values(300, 12_000)] int openFrames)
        {
            DspEnvelope envelope = Prepared(
                new DspEnvelope
                {
                    Curve = Linear,
                    AttackSeconds = 0.01f,
                    ReleaseSeconds = 0.5f,
                }
            );
            envelope.SetGate(true);
            Render(envelope, openFrames);
            envelope.SetGate(false);
            float[] samples = Render(envelope, SampleRate);
            Assert.That(Array.FindIndex(samples, sample => sample == 0f), Is.EqualTo(SampleRate / 2).Within(1));
            Assert.That(samples[SampleRate / 4], Is.EqualTo(samples[0] / 2f).Within(1e-5f));
        }

        [Test]
        public void ARetriggerStartsFromTheCurrentLevel([Values] bool linear, [Values(200, 3_000, 9_000)] int releasedFrames, [Values] bool byTrigger)
        {
            DspEnvelope envelope = Prepared(
                new DspEnvelope
                {
                    Curve = linear ? Linear : Exponential,
                    AttackSeconds = 0.02f,
                    DecaySeconds = 0.5f,
                    ReleaseSeconds = 0.5f,
                }
            );
            envelope.SetGate(true);
            float[] first = Render(envelope, 10_000);
            envelope.SetGate(false);
            float[] released = Render(envelope, releasedFrames);
            if (byTrigger)
            {
                envelope.Trigger();
            }
            else
            {
                envelope.SetGate(true);
            }

            float[] again = Render(envelope, 5_000);
            float[] joined = new float[releasedFrames + again.Length];
            released.CopyTo(joined, 0);
            again.CopyTo(joined, releasedFrames);

            // The first frames of an attack from silence are the steepest ones.
            double attackIncrement = (double)first[1] - first[0];
            Assert.That(again[0], Is.GreaterThan(0f).And.LessThan(released[releasedFrames - 1]), "the last level before the new attack");
            Assert.That(again[1], Is.GreaterThan(again[0]));
            Assert.That(LargestStep(joined), Is.LessThanOrEqualTo(attackIncrement + 1e-7d));
        }

        [Test]
        public void ATriggerPlaysTheEnvelopeOnceWithNoGate()
        {
            DspEnvelope envelope = Prepared(
                new DspEnvelope
                {
                    Curve = Linear,
                    AttackSeconds = 0.009f,
                    HoldSeconds = 0.01f,
                    DecaySeconds = 0.01f,
                    SustainLevel = 0.5f,
                    ReleaseSeconds = 0.01f,
                }
            );
            envelope.Trigger(300);
            Assert.That(envelope.IsActive, Is.True);
            float[] samples = Render(envelope, 3_000, 128);
            Assert.That(samples[300], Is.Zero);
            Assert.That(samples[301], Is.GreaterThan(0f));
            Assert.That(samples[300 + 480 + 240], Is.EqualTo(1f), "in the middle of the hold");
            Assert.That(samples[300 + 480 + 480 + 240], Is.EqualTo(0.75f).Within(0.005f), "in the middle of the decay");
            Assert.That(samples[300 + 480 + 480 + 480 + 240], Is.EqualTo(0.25f).Within(0.005f), "in the middle of the release");
            Assert.That(samples[300 + (4 * 480) + 10], Is.Zero);
            Assert.That(envelope.IsActive, Is.False);
        }

        [Test]
        public void AnyFastStageCanTakeNoTime()
        {
            DspEnvelope envelope = Prepared(
                new DspEnvelope
                {
                    AttackSeconds = 0f,
                    DecaySeconds = 0f,
                    SustainLevel = 0.5f,
                    ReleaseSeconds = 0f,
                }
            );
            envelope.SetGate(true);
            Assert.That(Render(envelope, 4), Is.EqualTo(new[] { 0.5f, 0.5f, 0.5f, 0.5f }));
            envelope.SetGate(false);
            Assert.That(Render(envelope, 4), Is.EqualTo(new float[4]));
            Assert.That(envelope.IsActive, Is.False);
        }

        [Test]
        public void AnOpenGateFollowsAChangeOfTheSustainWithoutAStep([Values(0.2f, 0.9f)] float sustain)
        {
            DspEnvelope envelope = Prepared(new DspEnvelope { SustainLevel = 0.5f, DecaySeconds = 0.1f });
            envelope.SetGate(true);
            Render(envelope, SampleRate);
            Assert.That(envelope.TrySetParameter("sustainLevel", sustain), Is.True);
            float[] samples = Render(envelope, SampleRate);
            Assert.That(samples[0], Is.EqualTo(0.5f));
            Assert.That(LargestStep(samples), Is.LessThan(0.001d));
            Assert.That(samples[samples.Length - 1], Is.EqualTo(sustain));
        }

        [Test]
        public void ALinearChangeOfTheSustainTakesTheDecayTime()
        {
            DspEnvelope envelope = Prepared(
                new DspEnvelope
                {
                    Curve = Linear,
                    SustainLevel = 0.5f,
                    DecaySeconds = 0.1f,
                }
            );
            envelope.SetGate(true);
            Render(envelope, SampleRate);
            envelope.SustainLevel = 0.3f;
            float[] samples = Render(envelope, SampleRate);
            Assert.That(samples[2_400], Is.EqualTo(0.4f).Within(1e-4f));
            Assert.That(Array.FindIndex(samples, sample => sample == 0.3f), Is.EqualTo(4_800).Within(1));
        }

        [Test]
        public void AMovingSustainDoesNotHoldUpTheDecay([Values] bool linear, [Values(0.0001f, 0.05f)] float depth)
        {
            DspEnvelope envelope = new()
            {
                Curve = linear ? Linear : Exponential,
                AttackSeconds = 0f,
                DecaySeconds = 0.1f,
            };
            DspGraph graph = GraphOf(("wire", new DspLfo { FrequencyHz = 5f }), ("envelope", envelope));
            Assert.That(graph.TryAddModulationEdge(0, 1, "sustainLevel", depth, 0.2f), Is.True);
            float[] samples = Render(graph, SampleRate, BlockFrames, (0, "envelope.gate", 1f));

            // The wire moves the end of the decay, so the decay can arrive up to 1% late.
            for (int frame = 4_848; frame < SampleRate; ++frame)
            {
                Assert.That(samples[frame], Is.EqualTo(0.2f).Within(depth + 0.002f), $"frame {frame}");
            }

            Assert.That(LargestStep(samples), Is.LessThan(0.002d));
        }

        [TestCase(0.9f, 0.88f, 2_200, 2_400, TestName = "A rise to a sustain that comes nearer keeps its time")]
        [TestCase(0.1f, 0.12f, 2_200, 2_400, TestName = "A fall to a sustain that comes nearer keeps its time")]
        [TestCase(0.9f, 0.6f, 4_799, 4_801, TestName = "A rise that is past the new sustain turns and takes the whole time")]
        [TestCase(0.1f, 0.4f, 4_799, 4_801, TestName = "A fall that is past the new sustain turns and takes the whole time")]
        public void AChangeOnTheWayToTheSustain(float first, float second, int earliest, int latest)
        {
            DspEnvelope envelope = Prepared(
                new DspEnvelope
                {
                    Curve = Linear,
                    AttackSeconds = 0f,
                    DecaySeconds = 0.1f,
                    SustainLevel = 0.5f,
                }
            );
            envelope.SetGate(true);
            Render(envelope, SampleRate);

            // The change comes in the middle of the way.
            envelope.SustainLevel = first;
            Render(envelope, 2_400);
            envelope.SustainLevel = second;
            float[] samples = Render(envelope, SampleRate);
            Assert.That(Array.FindIndex(samples, sample => sample == second), Is.InRange(earliest, latest));
            Assert.That(samples[samples.Length - 1], Is.EqualTo(second));
        }

        [Test]
        public void AJumpOfTheSustainMakesNoStep([Values(0f, 0.25f, 0.6f, 1f)] float sustain, [Values(1, 2_400, 4_799, 4_800, 4_801)] int decayedFrames)
        {
            DspEnvelope envelope = Prepared(
                new DspEnvelope
                {
                    Curve = Linear,
                    AttackSeconds = 0f,
                    DecaySeconds = 0.1f,
                    SustainLevel = 0.5f,
                }
            );
            envelope.SetGate(true);
            float before = Render(envelope, decayedFrames)[decayedFrames - 1];
            envelope.SustainLevel = sustain;
            float[] samples = Render(envelope, SampleRate);
            Assert.That(Math.Abs(samples[0] - before), Is.LessThanOrEqualTo((1d / 4_800d) + 1e-7d));
            Assert.That(LargestStep(samples), Is.LessThanOrEqualTo((1d / 4_800d) + 1e-7d));
            Assert.That(samples[4_801], Is.EqualTo(sustain));
        }

        [TestCase(0.49f, false)]
        [TestCase(0.5f, true)]
        public void AGateOpensAtOneHalf(float value, bool expected)
        {
            DspEnvelope envelope = Prepared(new DspEnvelope());
            Assert.That(envelope.TrySetParameter("gate", value), Is.True);
            Assert.That(envelope.IsActive, Is.EqualTo(expected));
            envelope.SetGate(true);
            Assert.That(envelope.TrySetParameter("gate", value), Is.True);
            Render(envelope, 2 * SampleRate);
            Assert.That(envelope.IsActive, Is.EqualTo(expected));
        }

        [Test]
        public void TheSameGateAgainChangesNothing()
        {
            DspEnvelope once = Prepared(new DspEnvelope());
            DspEnvelope often = Prepared(new DspEnvelope());
            foreach (bool isOpen in new[] { true, false })
            {
                once.SetGate(isOpen);
                float[] expected = Render(once, 6_000, 60);
                for (int block = 0; block < 100; ++block)
                {
                    often.SetGate(isOpen);
                    Assert.That(Render(often, 60, 60), Is.EqualTo(new ArraySegment<float>(expected, block * 60, 60)), $"{isOpen}, block {block}");
                }
            }
        }

        [Test]
        public void EachParameterMovesItsSetting()
        {
            DspEnvelope envelope = new();
            Assert.That(envelope.TrySetParameter("attackSeconds", 0.1f), Is.True);
            Assert.That(envelope.TrySetParameter("holdSeconds", 0.2f), Is.True);
            Assert.That(envelope.TrySetParameter("decaySeconds", 0.3f), Is.True);
            Assert.That(envelope.TrySetParameter("sustainLevel", 0.4f), Is.True);
            Assert.That(envelope.TrySetParameter("releaseSeconds", 0.5f), Is.True);
            Assert.That(
                new[] { envelope.AttackSeconds, envelope.HoldSeconds, envelope.DecaySeconds, envelope.SustainLevel, envelope.ReleaseSeconds },
                Is.EqualTo(new[] { 0.1f, 0.2f, 0.3f, 0.4f, 0.5f })
            );
        }

        [Test]
        public void AnUnknownCurveIsIgnored()
        {
            DspEnvelope envelope = new() { Curve = Linear };
            envelope.Curve = (DspEnvelopeCurve)99;
            Assert.That(envelope.Curve, Is.EqualTo(Linear));
        }

        [Test]
        public void EachChannelHasTheSameLevelAndAWrongShapeIsLeftAlone()
        {
            DspEnvelope envelope = new();
            Assert.That(envelope.TryPrepare(SampleRate, BlockFrames, 2), Is.True);
            envelope.SetGate(true);
            float[] samples = new float[2 * BlockFrames];
            Array.Fill(samples, 7f);
            float[] untouched = (float[])samples.Clone();
            envelope.Process(null, 0, 16, 2);
            envelope.Process(samples, -2, 16, 2);
            envelope.Process(samples, 0, 15, 2);
            envelope.Process(samples, 0, 16, 1);
            envelope.Process(samples, samples.Length - 8, 16, 2);
            Assert.That(samples, Is.EqualTo(untouched));

            envelope.Process(samples, 0, samples.Length, 2);
            for (int frame = 0; frame < BlockFrames; ++frame)
            {
                Assert.That(samples[2 * frame], Is.EqualTo(samples[(2 * frame) + 1]), $"frame {frame}");
            }

            Assert.That(samples[0], Is.Zero);
            Assert.That(samples[2], Is.GreaterThan(0f), "no refused call moved the envelope");
            Assert.That(samples[2], Is.LessThan(0.01f));
        }

        [Test]
        public void ASustainJustBelowThePeakStillReleases()
        {
            // The whole decay is one bit of a float, so rounding stops it before it arrives.
            DspEnvelope envelope = new()
            {
                AttackSeconds = 0f,
                DecaySeconds = DspEnvelope.MaximumDecaySeconds,
                SustainLevel = 0.99999994f,
                ReleaseSeconds = 0f,
            };
            Assert.That(envelope.TryPrepare(192_000, BlockFrames, 1), Is.True);
            envelope.Trigger();
            Render(envelope, 192_000 * 45);
            Assert.That(envelope.IsActive, Is.False);
        }

        [Test]
        public void TheSameChangesGiveTheSameBitsAtEveryBlockSize([Values] bool linear)
        {
            (long, string, float)[] changes =
            {
                (13, "envelope.gate", 1f),
                (2_000, "envelope.sustainLevel", 0.8f),
                (4_801, "envelope.gate", 0f),
                (4_990, "envelope.trigger", 1f),
                (5_300, "envelope.decaySeconds", 0.02f),
                (7_777, "envelope.gate", 1f),
                (7_778, "envelope.gate", 0f),
            };
            float[] expected = null;
            foreach (int blockFrames in new[] { 512, 1, 37, 256 })
            {
                DspEnvelope envelope = new() { Curve = linear ? Linear : Exponential, HoldSeconds = 0.003f };
                float[] samples = Render(GraphOf(("envelope", envelope)), 24_000, blockFrames, changes);
                expected ??= samples;
                Assert.That(samples, Is.EqualTo(expected), $"{blockFrames} frames");
            }
        }

        [Test]
        public void ResetClosesTheGateAndRepeatsTheSameBits()
        {
            DspEnvelope envelope = Prepared(new DspEnvelope { HoldSeconds = 0.002f });
            envelope.SetGate(true);
            float[] first = Render(envelope, 5_000);
            envelope.Trigger(100);
            envelope.Reset();
            Assert.That(envelope.IsActive, Is.False);
            Assert.That(Render(envelope, 500), Is.EqualTo(new float[500]));
            envelope.SetGate(true);
            Assert.That(Render(envelope, 5_000), Is.EqualTo(first));

            Prepared(envelope);
            Assert.That(envelope.IsActive, Is.False, "A new preparation starts with a closed gate.");
            envelope.SetGate(true);
            Assert.That(Render(envelope, 5_000), Is.EqualTo(first));
        }

        [Test]
        public void ATriggerBeforeTheBlockStartsAtItsFirstFrame()
        {
            DspEnvelope envelope = Prepared(new DspEnvelope());
            envelope.Trigger(-5);
            Assert.That(envelope.IsActive, Is.True);
            float[] early = Render(envelope, 1_000);
            envelope.Reset();
            envelope.Trigger(0);
            Assert.That(envelope.IsActive, Is.True);
            Assert.That(Render(envelope, 1_000), Is.EqualTo(early));
            Assert.That(early[1], Is.GreaterThan(0f));
        }

        [Test]
        public void AControlEnvelopeSweepsThePitchOfAnOscillator()
        {
            DspControlEnvelope envelope = new()
            {
                AttackSeconds = 0.1f,
                SustainLevel = 1f,
                ReleaseSeconds = 0.05f,
            };
            DspGraph graph = GraphOf(("envelope", envelope), ("tone", new DspPolyBlepOscillator { Waveform = DspWaveform.Sine }));
            Assert.That(graph.TryAddModulationEdge(0, 1, "frequencyHz", 200f, 400f), Is.True);
            float[] samples = Render(graph, 3 * SampleRate, BlockFrames, (SampleRate, "envelope.gate", 1f), (2 * SampleRate, "envelope.gate", 0f));
            Assert.That(ZeroCrossingHz(samples, 0, SampleRate), Is.EqualTo(400d).Within(1).Percent);
            Assert.That(ZeroCrossingHz(samples, SampleRate + (SampleRate / 4), SampleRate * 2), Is.EqualTo(600d).Within(1).Percent);
            Assert.That(ZeroCrossingHz(samples, (2 * SampleRate) + (SampleRate / 4), samples.Length), Is.EqualTo(400d).Within(1).Percent);
        }

        [Test]
        public void AClockWireOpensAndClosesTheGateOnEachPulse()
        {
            DspClock clock = new() { SecondsPerPulse = 0.1f, PulseWidth = 0.5f };
            DspEnvelope envelope = new()
            {
                Curve = Linear,
                AttackSeconds = 0f,
                DecaySeconds = 0f,
                SustainLevel = 1f,
                ReleaseSeconds = 0f,
            };
            DspGraph graph = GraphOf(("clock", clock), ("envelope", envelope));
            Assert.That(graph.TryAddModulationEdge(0, 1, "gate"), Is.True);
            float[] samples = Render(graph, SampleRate, 333);
            for (int frame = 0; frame < SampleRate; ++frame)
            {
                Assert.That(samples[frame], Is.EqualTo(frame % 4_800 < 2_400 ? 1f : 0f), $"frame {frame}");
            }
        }

        [Test]
        public void OnlyAGateHearsTheFallOfAWire()
        {
            Listener listener = new();
            DspGraph graph = GraphOf(("wire", new Pulse(10, 45)), ("listener", listener));
            Assert.That(graph.TryAddModulationEdge(0, 1, "hit", 0.9f, 0.05f), Is.True);
            Assert.That(graph.TryAddModulationEdge(0, 1, "gate", 0.9f, 0.05f), Is.True);
            Assert.That(graph.TryAddModulationEdge(0, 1, "level", 0.9f, 0.05f), Is.True);
            Render(graph, 200, 64);
            Assert.That(listener.Log, Is.EqualTo(new[] { "10 hit 0.95 at 0.95", "10 gate 0.95 at 0.95", "45 gate 0.05 at 0.05" }));

            // A new pass starts with a closed gate, so the same wire opens it again.
            Render(graph, 200, 1);
            Assert.That(listener.Log, Has.Count.EqualTo(3));
        }

        [TestCase(null, 0f, 1f, null, ExpectedResult = "0:1 9000:1", TestName = "A render with no player triggers a source, and again at the loop")]
        [TestCase("trigger", 0.4f, 1f, null, ExpectedResult = "0:0.4 9000:0.4", TestName = "A trigger knob replaces the trigger")]
        [TestCase("trigger", 0f, 1f, null, ExpectedResult = "0:0 9000:0", TestName = "A trigger knob of zero keeps a source silent")]
        [TestCase("velocity", 0.3f, 1f, null, ExpectedResult = "0:0.3 9000:0.3", TestName = "A velocity knob sets the strength of the trigger")]
        [TestCase("velocity", 0f, 1f, null, ExpectedResult = "", TestName = "A velocity knob of zero triggers nothing")]
        [TestCase(null, 0f, 0.6f, null, ExpectedResult = "0:0.6 9000:0.6", TestName = "The velocity of the source sets the strength of the trigger")]
        [TestCase(null, 0f, float.NaN, null, ExpectedResult = "", TestName = "A velocity that is not a number triggers nothing")]
        [TestCase("gate", 1f, 1f, null, ExpectedResult = "0:gate", TestName = "A gate knob starts the source instead of a trigger")]
        [TestCase("gate", 0f, 1f, null, ExpectedResult = "0:gate", TestName = "A closed gate knob keeps the source silent")]
        [TestCase(null, 0f, 1f, "gate", ExpectedResult = "", TestName = "A wire into the gate starts the source instead of a trigger")]
        [TestCase(null, 0f, 1f, "trigger", ExpectedResult = "", TestName = "A wire into the trigger starts the source instead of a trigger")]
        [TestCase(null, 0f, 1f, "velocity", ExpectedResult = "0:1 9000:1", TestName = "A wire into the velocity does not start the source")]
        public string ARenderStartsEachSourceThatNothingElseStarts(string knob, float value, float velocity, string wired)
        {
            Starter starter = new(velocity);
            Starter other = new(0.25f);
            DspGraph graph = GraphOf(("source", starter), ("other", other), ("wire", new Pulse(int.MaxValue, 0)));
            Assert.That(graph.TryAddNode(new DspChain(), "out", out int output), Is.True);
            Assert.That(graph.TryAddEdge(0, output) && graph.TryAddEdge(1, output), Is.True);
            Assert.That(graph.TryAddModulationEdge(2, 0, wired ?? "unused"), Is.True);
            Assert.That(graph.TryPrepare(SampleRate, BlockFrames, 1, output, out string error), Is.True, error);
            DspRenderer renderer = new();
            Assert.That(renderer.TryPrepare(graph, SampleRate, BlockFrames, 1, 7UL, 10_000L), Is.True);
            if (knob != null)
            {
                Assert.That(renderer.TryScheduleParameter(0L, new("source", knob), value), Is.True);
            }

            Assert.That(renderer.TryStartSources(9_000L, out string refused), Is.True, refused);
            Assert.That(renderer.Render(10_000, new float[10_000], 0), Is.EqualTo(10_000));
            Assert.That(string.Join(" ", other.Log), Is.EqualTo("0:0.25 9000:0.25"), "Nothing that starts one source affects another.");
            return string.Join(" ", starter.Log);
        }

        [Test]
        public void ARenderNamesTheSourceThatTakesNoTrigger()
        {
            DspGraph graph = GraphOf(("source", new Starter(float.PositiveInfinity)));
            Assert.That(graph.TryPrepare(SampleRate, BlockFrames, 1, 0, out string error), Is.True, error);
            DspRenderer renderer = new();
            Assert.That(renderer.TryPrepare(graph, SampleRate, BlockFrames, 1, 7UL, 10_000L), Is.True);
            Assert.That(renderer.TryStartSources(0L, out string refused), Is.False);
            Assert.That(refused, Is.EqualTo("source"));
        }

        [TestCase(1f, DspVibeRejectionReason.Silent)]
        [TestCase(float.PositiveInfinity, DspVibeRejectionReason.RenderFailed)]
        public void AVibeRejectsATakeWithASourceThatTakesNoTrigger(float velocity, DspVibeRejectionReason expected)
        {
            DspModuleDefinition template = new(
                "Starter",
                new[] { DspModuleNodeDefinition.ForSource("source", () => new Starter(velocity)) },
                Array.Empty<DspModuleEdgeDefinition>(),
                string.Empty,
                "source",
                new[] { new DspExposedKnob("unused", new("source", "unused"), 0.5f, 0f, 1f) }
            );
            DspVibeDefinition vibe = new("Starter", template, new[] { new DspKnobRange("source", "unused", 0f, 1f) }, candidateCount: 1);
            Assert.That(DspVibeGenerator.TryGenerate(vibe, DspVibeAmount.Roll, 7UL, 1, out DspVibeBatchResult batch, out string error), Is.True, error);
            Assert.That(batch.Rejected[0].Rejection, Is.EqualTo(expected));
        }

        [Test]
        public void AGateSaysThatItIsAWriteOnlyParameter()
        {
            DspEnvelope envelope = new();
            Assert.That(envelope.TryGetParameterDescriptor("gate", out DspParameterDescriptor gate), Is.True);
            Assert.That(gate.IsGate && gate.IsWriteOnly, Is.True);
            Assert.That(envelope.TryGetParameterDescriptor("trigger", out DspParameterDescriptor trigger), Is.True);
            Assert.That(trigger.IsGate, Is.False);

            DspParameterDescriptor hit = new("gate", "Gate", 0f, 1f, 0f, isWriteOnly: true);
            DspParameterDescriptor same = new("gate", "Gate", 0f, 1f, 0f, isGate: true);
            Assert.That(gate, Is.EqualTo(same));
            Assert.That(gate.GetHashCode(), Is.EqualTo(same.GetHashCode()));
            Assert.That(gate, Is.Not.EqualTo(hit));
            Assert.That(gate.GetHashCode(), Is.Not.EqualTo(hit.GetHashCode()));
        }

        private sealed class Pulse : DspSource
        {
            public override string DisplayName => "Pulse";
            public override DspPortKind OutputKind => DspPortKind.Control;

            private readonly int _open;
            private readonly int _close;
            private int _frame;

            public Pulse(int open, int close)
            {
                _open = open;
                _close = close;
            }

            public override void Reset()
            {
                _frame = 0;
            }

            public override void Process(float[] buffer, int offset, int count, int channels)
            {
                for (int index = 0; index < count; ++index, ++_frame)
                {
                    buffer[offset + index] = _open <= _frame && _frame < _close ? 1f : 0f;
                }
            }

            protected override void PrepareCore(int sampleRate, int maxBlockSize, int channels) { }
        }

        private sealed class Starter : DspSource
        {
            public override string DisplayName => "Starter";
            public List<string> Log { get; } = new();

            private int _frame;
            private float _velocity;
            private float _unused;

            public Starter(float velocity)
            {
                _velocity = velocity;
                RegisterParameter("velocity", () => _velocity, value => _velocity = value);
                RegisterParameter("unused", () => _unused, value => _unused = value);
                RegisterWriteOnlyParameter("trigger", value => Log.Add(FormattableString.Invariant($"{_frame}:{value}")));
                RegisterWriteOnlyParameter(new DspParameterDescriptor("gate", "Gate", 0f, 1f, 0f, isGate: true), _ => Log.Add($"{_frame}:gate"));
            }

            public override void Process(float[] buffer, int offset, int count, int channels)
            {
                _frame += count;
            }

            protected override void PrepareCore(int sampleRate, int maxBlockSize, int channels) { }
        }

        private sealed class Listener : DspSource
        {
            public override string DisplayName => "Listener";
            public List<string> Log { get; } = new();

            private int _frame;
            private float _level;

            public Listener()
            {
                RegisterParameter("level", () => _level, value => _level = value);
                RegisterWriteOnlyParameter("hit", value => Write("hit", value));
                RegisterWriteOnlyParameter(new DspParameterDescriptor("gate", "Gate", 0f, 1f, 0f, isGate: true), value => Write("gate", value));
            }

            public override void Reset()
            {
                Log.Clear();
                _frame = 0;
            }

            public override void Process(float[] buffer, int offset, int count, int channels)
            {
                _frame += count;
            }

            protected override void PrepareCore(int sampleRate, int maxBlockSize, int channels) { }

            private void Write(string key, float value)
            {
                Log.Add(FormattableString.Invariant($"{_frame} {key} {value} at {_level}"));
            }
        }
    }
}
