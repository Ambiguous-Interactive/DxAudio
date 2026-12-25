namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using NUnit.Framework;

    /// <summary>Checks <see cref="DspScale"/>, and that a <see cref="DspParticle"/> hops only to its notes. Runs on plain .NET and Unity EditMode.</summary>
    [TestFixture]
    public sealed class DspScaleTests
    {
        private const int SampleRate = 48_000;

        private static IEnumerable<TestCaseData> ScalesAndTheirNotes()
        {
            yield return Notes("0 2 4 7 9", 0f, 2f, 4f, 7f, 9f).SetName("Scale.AsWritten");
            yield return Notes("0 2 4 7 9", 9f, 0f, 7f, 4f, 2f).SetName("Scale.InAnyOrder");
            yield return Notes("0 2 11", -1f, 14f, 24f).SetName("Scale.NotesOutsideTheOctave");
            yield return Notes("0 7", 0f, 7f, 7f, 12f, 19f, -12f).SetName("Scale.TheSameNoteTwice");
            yield return Notes("0 3.85999966", 3.86f, 0f, 15.86f).SetName("Scale.TheSameNoteAfterRounding");
            yield return Notes("0", 11.9996f).SetName("Scale.JustUnderTheOctave");
            yield return Notes("11.9989996", 11.999f).SetName("Scale.TheHighestNote");
            yield return Notes("0", -1e-30f).SetName("Scale.JustUnderTheRoot");
            yield return Notes("0", 0.0009f).SetName("Scale.JustAboveTheRoot");
            yield return Notes("0", -12f).SetName("Scale.AnOctaveBelowTheRoot");
            yield return Notes("0.5 0.50150001", 0.5f, 0.5005f, 0.5015f).SetName("Scale.CloserThanTheSmallestStep");
            yield return Notes("4 8", 1e10f, -1e10f).SetName("Scale.HugeNumbers");
            yield return Notes(string.Empty).SetName("Scale.NoNotes");
            yield return Notes(string.Empty, null).SetName("Scale.Null");
        }

        private static TestCaseData Notes(string expected, params float[] written)
        {
            return new TestCaseData(written, expected);
        }

        private static DspParticle Particle(DspScale scale, float baseFrequencyHz, float spreadSemitones, ulong seed, int sampleRate = SampleRate)
        {
            DspParticle particle = new()
            {
                BaseFrequencyHz = baseFrequencyHz,
                SpreadSemitones = spreadSemitones,
                RandomRateHz = DspParticle.MaximumRandomRateHz,
                DensityHz = 60f,
            };
            Assert.That(particle.TrySetScale(scale), Is.True);
            particle.SetSeed(seed);
            Assert.That(particle.TryPrepare(sampleRate, 256, 1), Is.True);
            return particle;
        }

        /// <summary>The frequencies of the next <paramref name="count"/> hops.</summary>
        private static float[] Hop(DspParticle particle, int count, int sampleRate = SampleRate)
        {
            float[] block = new float[(int)(sampleRate / DspParticle.MaximumRandomRateHz)];
            float[] hops = new float[count];
            for (int i = 0; i < count; ++i)
            {
                particle.Process(block, 0, block.Length, 1);
                hops[i] = particle.CurrentFrequencyHz;
            }

            return hops;
        }

        /// <summary>Counts the hops on each allowed note. It fails when a hop is more than 1e-3 Hz from all of them.</summary>
        private static int[] CountHops(float[] hops, float baseFrequencyHz, params float[] allowed)
        {
            int[] counts = new int[allowed.Length];
            foreach (float hop in hops)
            {
                int nearest = Array.FindIndex(allowed, note => Math.Abs((baseFrequencyHz * Math.Pow(2d, note / 12d)) - hop) <= 1e-3d);
                Assert.That(nearest, Is.Not.EqualTo(-1), $"{hop} Hz is {12d * Math.Log(hop / baseFrequencyHz, 2d)} semitones from the base.");
                ++counts[nearest];
            }

            return counts;
        }

        [TestCaseSource(nameof(ScalesAndTheirNotes))]
        public void AScaleKeepsEachNoteOnceInRisingOrder(float[] written, string expected)
        {
            float[] before = (float[])written?.Clone();
            DspScale scale = new(written);

            Assert.That(scale.IsValid, Is.True);
            Assert.That(scale.Problem, Is.Empty);
            Assert.That(scale.ToString(), Is.EqualTo(expected));
            Assert.That(scale.NoteCount, Is.EqualTo(expected.Length == 0 ? 0 : expected.Split(' ').Length));
            Assert.That(new DspScale(scale.CopyNotes()), Is.EqualTo(scale), "an asset reads back what it saved");
            Assert.That(written, Is.EqualTo(before), "the numbers of the caller");
        }

        [Test]
        public void AScaleIsNotValidWithANoteThatIsNoNumberOrTooManyNotes()
        {
            (DspScale Scale, string Problem)[] cases =
            {
                (new DspScale(0f, float.NaN), "Note 2 of 2, NaN, is not a finite number."),
                (new DspScale(float.PositiveInfinity, 1f, 2f), "Note 1 of 3, Infinity, is not a finite number."),
                (new DspScale(new float[25]), "A scale has up to 24 notes, not 25."),
            };
            foreach ((DspScale scale, string problem) in cases)
            {
                Assert.That(scale.IsValid, Is.False);
                Assert.That(scale.Problem, Is.EqualTo(problem));
                Assert.That(scale.NoteCount, Is.Zero);
                Assert.That(scale.GetNote(0), Is.Zero);
                Assert.That(scale.Quantize(3.4f), Is.EqualTo(3.4f));
                Assert.That(new DspScale(scale.CopyNotes()), Is.EqualTo(scale), "an asset saves the numbers as written");
                Assert.That(new DspParticle().TrySetScale(scale), Is.False);
            }

            Assert.That(new DspScale(new float[24]).IsValid, Is.True);
        }

        [Test]
        public void AScaleKeepsItsNotesWhenTheCallerChangesTheArray()
        {
            float[] notes = { 0f, 4f };
            DspScale scale = new(notes);
            float[] refused = { 0f, float.NaN };
            DspScale notValid = new(refused);
            notes[1] = 5f;
            refused[1] = 5f;
            Assert.That(notValid.ToString(), Is.EqualTo("0 NaN"));
            scale.CopyNotes()[1] = 6f;
            Assert.That(scale.GetNote(1), Is.EqualTo(4f));
            Assert.That(scale.GetNote(2), Is.Zero);
            Assert.That(scale.GetNote(-1), Is.Zero);
        }

        [Test]
        public void ScalesAreEqualWhenTheirNotesAre()
        {
            DspScale[] different =
            {
                new(),
                new(0f),
                new(0f, 4f),
                new(0f, 5f),
                new(0f, 4f, 7f),
                new(float.NaN),
                new(float.NaN, 0f),
                new(new float[25]),
                DspScale.Chromatic,
                DspScale.Major,
                DspScale.Minor,
                DspScale.MajorPentatonic,
                DspScale.MinorPentatonic,
            };
            int count = different.Length;
            for (int i = 0; i < count; ++i)
            {
                for (int j = 0; j < count; ++j)
                {
                    Assert.That(different[i].Equals(different[j]), Is.EqualTo(i == j), $"{i} and {j}");
                    Assert.That(different[i].GetHashCode() == different[j].GetHashCode(), Is.EqualTo(i == j), $"the hashes of {i} and {j}");
                }
            }

            DspScale rotated = new(16f, 12f);
            Assert.That(rotated, Is.EqualTo(new DspScale(0f, 4f)));
            Assert.That(rotated.GetHashCode(), Is.EqualTo(new DspScale(0f, 4f).GetHashCode()));
            Assert.That(rotated.Equals("0 4"), Is.False);
            Assert.That(new DspScale(Array.Empty<float>()), Is.EqualTo(new DspScale()));
            Assert.That(new DspScale(Array.Empty<float>()).GetHashCode(), Is.EqualTo(new DspScale().GetHashCode()));
        }

        [Test]
        public void TheNamedScalesHaveTheirNotes()
        {
            Assert.That(DspScale.Chromatic.ToString(), Is.EqualTo("0 1 2 3 4 5 6 7 8 9 10 11"));
            Assert.That(DspScale.Major.ToString(), Is.EqualTo("0 2 4 5 7 9 11"));
            Assert.That(DspScale.Minor.ToString(), Is.EqualTo("0 2 3 5 7 8 10"));
            Assert.That(DspScale.MajorPentatonic.ToString(), Is.EqualTo("0 2 4 7 9"));
            Assert.That(DspScale.MinorPentatonic.ToString(), Is.EqualTo("0 3 5 7 10"));
        }

        [TestCase(0.3f, 0f, 0f)]
        [TestCase(3.6f, 0f, 4f)]
        [TestCase(11.6f, 0f, 12f)]
        [TestCase(-0.4f, 0f, 0f)]
        [TestCase(-2.6f, 0f, -3f)]
        [TestCase(-99.6f, 0f, -99f)]
        [TestCase(14.1f, 2f, 14f)]
        [TestCase(1f, 0f, 0f, TestName = "ATieGoesToTheLowerNote")]
        [TestCase(10.5f, 0f, 9f, TestName = "ATieAtTheOctaveGoesToTheLowerNote")]
        [TestCase(float.NaN, 0f, 0f)]
        [TestCase(float.PositiveInfinity, 0f, 0f)]
        [TestCase(3.6f, float.NaN, 3.6f)]
        public void QuantizeMovesAPitchToTheNearestNote(float semitones, float root, float expected)
        {
            Assert.That(DspScale.MajorPentatonic.Quantize(semitones, root), Is.EqualTo(expected));
        }

        [Test]
        public void QuantizeReachesTheNotesOfTheNextOctaves()
        {
            DspScale high = new(11f);
            Assert.That(high.Quantize(0f), Is.EqualTo(-1f));
            DspScale low = new(1f);
            Assert.That(low.Quantize(11f), Is.EqualTo(13f));
            Assert.That(new DspScale().Quantize(3.4f), Is.EqualTo(3.4f));

            // A float keeps neither 17.9 nor -11.9 exactly, so a tie needs more precision than that.
            const float written = 5.9f;
            Assert.That(new DspScale(written).Quantize(written - 6f), Is.EqualTo(written - 12f), "a tie with the octave above");
            const float lowest = 0.1f;
            Assert.That(new DspScale(lowest).Quantize(lowest - 6f), Is.EqualTo(lowest - 12f), "a tie with the octave below");
        }

        [Test]
        public void QuantizeKeepsTheNotesOfARootFarAway()
        {
            // 2^60 is 4 semitones above a multiple of 12.
            const float far = 1_152_921_504_606_846_976f;
            Assert.That(new DspScale(0f).Quantize(0f, far), Is.EqualTo(4f));
            Assert.That(new DspScale(0f).Quantize(0f, -far), Is.EqualTo(-4f));
            Assert.That(new DspScale(0f).Quantize(far, far), Is.EqualTo(far));
        }

        [TestCase(1UL)]
        [TestCase(537UL)]
        [TestCase(0xDEAD_BEEFUL)]
        public void AParticleHopsToEachNoteInItsSpreadEquallyOften(ulong seed)
        {
            const int count = 10_000;
            float[] hops = Hop(Particle(DspScale.MajorPentatonic, 440f, 12f, seed), count);
            float[] allowed = { -12f, -10f, -8f, -5f, -3f, 0f, 2f, 4f, 7f, 9f, 12f };
            foreach (int hits in CountHops(hops, 440f, allowed))
            {
                Assert.That(hits * allowed.Length, Is.EqualTo(count).Within(count / 10));
            }
        }

        [Test]
        public void AParticleHopsOnlyToNotesInItsSpread()
        {
            (string Name, DspScale Scale, float Spread, float[] Allowed)[] cases =
            {
                ("three octaves each way", new DspScale(0f), 36f, new[] { -36f, -24f, -12f, 0f, 12f, 24f, 36f }),
                ("a note at the end of the spread", new DspScale(0.7f), 12.7f, new[] { -11.3f, 0.7f, 12.7f }),
                ("a note at the low end of the spread, after rounding", new DspScale(1.06f), 10.94f, new[] { -10.94f, 1.06f }),
                ("a note at the high end of the spread, after rounding", new DspScale(0.06f), 24.06f, new[] { -23.94f, -11.94f, 0.06f, 12.06f, 24.06f }),
                ("a note just past the spread", new DspScale(0f, 5f), 4.99f, new[] { 0f }),
                ("notes below the base", DspScale.MajorPentatonic, 5f, new[] { -5f, -3f, 0f, 2f, 4f }),
                ("no spread", DspScale.Major, 0f, new[] { 0f }),
                ("no note in the spread", new DspScale(5f, 6f), 2f, new[] { 5f }),
                ("no note in the spread, two as near", new DspScale(6f), 2f, new[] { -6f }),
                ("no note in the spread, the nearest one below", new DspScale(8f), 2f, new[] { -4f }),
            };
            foreach ((string name, DspScale scale, float spread, float[] allowed) in cases)
            {
                foreach (int hits in CountHops(Hop(Particle(scale, 1_000f, spread, 7UL), 500), 1_000f, allowed))
                {
                    Assert.That(hits, Is.GreaterThan(0), name);
                }
            }
        }

        [TestCase(6_000f, 22_050, 12f, new[] { -12f, -10f, -8f, -5f, -3f, 0f, 2f, 4f, 7f }, TestName = "AHighNote")]
        [TestCase(12_000f, 22_050, 12f, new[] { -12f, -10f, -8f, -5f }, TestName = "ABaseAboveTheFilter")]
        [TestCase(45f, 48_000, 24f, new[] { -12f, -10f, -8f, -5f, -3f, 0f, 2f, 4f, 7f, 9f, 12f, 14f, 16f, 19f, 21f, 24f }, TestName = "ALowNote")]
        public void AParticleLeavesOutANoteThatItsFilterCannotPlay(float baseFrequencyHz, int sampleRate, float spread, float[] allowed)
        {
            float[] hops = Hop(Particle(DspScale.MajorPentatonic, baseFrequencyHz, spread, 11UL, sampleRate), 1_000, sampleRate);
            foreach (int hits in CountHops(hops, baseFrequencyHz, allowed))
            {
                Assert.That(hits, Is.GreaterThan(0));
            }
        }

        [TestCase(12_000f, 22_050, 2f, -5f, new[] { 0f, 2f, 4f, 7f, 9f })]
        [TestCase(12_000f, 24_000, 1f, -3f, new[] { 0f, 2f, 4f, 5f, 7f, 9f, 11f })]
        [TestCase(12_000f, 32_000, 2f, -7f, new[] { 5f })]
        [TestCase(8_000f, 8_000, 12f, -15f, new[] { 0f, 2f, 4f, 5f, 7f, 9f, 11f })]
        public void AParticleWithNoNoteInItsSpreadTakesTheNearestThatItsFilterCanPlay(float baseFrequencyHz, int sampleRate, float spread, float expected, float[] notes)
        {
            float[] hops = Hop(Particle(new DspScale(notes), baseFrequencyHz, spread, 13UL, sampleRate), 20, sampleRate);
            CountHops(hops, baseFrequencyHz, expected);
        }

        [Test]
        public void AParticleStaysOnItsBaseWhenItsFilterCanPlayNoNote()
        {
            // At 64 frames a second the filter reaches from 20 to 28.8 Hz, and the notes next to it are at 15.9 and 31.7 Hz.
            DspParticle particle = Particle(new DspScale(8f), DspParticle.MinimumBaseFrequencyHz, 12f, 3UL, 64);
            float[] output = new float[64];
            particle.Process(output, 0, output.Length, 1);
            Assert.That(particle.CurrentFrequencyHz, Is.EqualTo(28.8f).Within(1e-3f));
            Assert.That(output, Has.All.Matches<float>(AudioMath.IsFinite));
        }

        [Test]
        public void AScaleStaysInKeyWhileTheBaseAndTheSpreadMove()
        {
            DspParticle particle = Particle(DspScale.Minor, 440f, 12f, 5UL);
            foreach (float baseFrequencyHz in new[] { 440f, 660f, 220f })
            {
                Assert.That(particle.TrySetParameter("baseFrequencyHz", baseFrequencyHz), Is.True);
                CountHops(new[] { particle.CurrentFrequencyHz }, baseFrequencyHz, -12f, -10f, -9f, -7f, -5f, -4f, -2f, 0f, 2f, 3f, 5f, 7f, 8f, 10f, 12f);
                Assert.That(particle.TrySetParameter("spreadSemitones", 3f), Is.True);
                CountHops(Hop(particle, 50), baseFrequencyHz, -2f, 0f, 2f, 3f);
                Assert.That(particle.TrySetParameter("spreadSemitones", 12f), Is.True);
            }
        }

        [Test]
        public void AScaleTakesOneDrawAHopSoOnlyThePitchChanges()
        {
            DspParticle free = Particle(new(), 440f, 12f, 21UL);
            DspParticle chromatic = Particle(DspScale.Chromatic, 440f, 12f, 21UL);
            float[] expected = Hop(free, 2_000);
            float[] actual = Hop(chromatic, 2_000);
            int count = expected.Length;
            for (int i = 0; i < count; ++i)
            {
                // The free pitch is part of the way through 24 semitones, and the note is the same part of the way through 25 notes.
                double part = ((12d * Math.Log(expected[i] / 440d, 2d)) + 12d) / 24d;
                double note = 12d * Math.Log(actual[i] / 440d, 2d);
                Assert.That(note, Is.EqualTo((part * 25d) - 12.5d).Within(0.5001d), $"hop {i}");
            }
        }

        [Test]
        public void ANewScaleActsFromTheNextHopAndAResetKeepsIt()
        {
            DspParticle particle = Particle(new DspScale(4f), 440f, 6f, 3UL);
            CountHops(Hop(particle, 3), 440f, 4f);
            Assert.That(particle.TrySetScale(new(float.NaN)), Is.False);
            Assert.That(particle.Scale, Is.EqualTo(new DspScale(4f)), "a scale that is not valid changes nothing");

            Assert.That(particle.TrySetScale(new(5f)), Is.True);
            CountHops(new[] { particle.CurrentFrequencyHz }, 440f, 4f);
            CountHops(Hop(particle, 3), 440f, 5f);
            particle.Reset();
            CountHops(Hop(particle, 3), 440f, 5f);

            Assert.That(particle.TrySetScale(new()), Is.True);
            float[] free = Hop(particle, 2);
            Assert.That(free[0], Is.Not.EqualTo(free[1]));
        }

        [Test]
        public void TheSameSeedHopsToTheSameNotesInBlocksOfAnySize()
        {
            float[] expected = null;
            foreach (int blockFrames in new[] { 1, 7, 64, 256 })
            {
                DspParticle particle = Particle(DspScale.Minor, 880f, 12f, 99UL);
                const int frames = 20_000;
                float[] output = new float[frames];
                for (int offset = 0; offset < frames; offset += blockFrames)
                {
                    particle.Process(output, offset, Math.Min(blockFrames, frames - offset), 1);
                }

                expected ??= output;
                Assert.That(output, Is.EqualTo(expected), $"blocks of {blockFrames}");

                float[] again = new float[frames];
                particle.Reset();
                particle.Process(again, 0, frames, 1);
                Assert.That(again, Is.EqualTo(expected), $"after a reset, blocks of {blockFrames}");
            }

            Assert.That(Array.TrueForAll(expected, sample => sample == 0f), Is.False);
        }

        [Test]
        public void ANoteIsTextWithAPointInEveryCulture()
        {
            CultureInfo culture = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = new CultureInfo("de-DE");
                Assert.That(new DspScale(0f, 1.5f).ToString(), Is.EqualTo("0 1.5"));
                Assert.That(new DspScale(0f, float.NegativeInfinity).Problem, Is.EqualTo("Note 2 of 2, -Infinity, is not a finite number."));
            }
            finally
            {
                CultureInfo.CurrentCulture = culture;
            }
        }
    }
}
