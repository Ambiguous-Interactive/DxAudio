namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System;
    using NUnit.Framework;
    using WallstopStudios.DxAudio.Editor;
#if UNITY_5_3_OR_NEWER
    using UnityEngine;
#endif

    public sealed class MixMonitorPlayerMeterTests
    {
#if UNITY_5_3_OR_NEWER
        [TestCase(false, false)]
        [TestCase(false, true)]
        [TestCase(true, false)]
        public void MusicWaitsForACompleteNewWindow(bool layoutOnly, bool deviceChanged)
        {
            using MadeObjects made = new();
            AudioSource source = made.Track(new GameObject("Music window")).AddComponent<AudioSource>();
            const int Frames = MixMonitorPlayerMeter.SampleCount;
            MusicMeterTap tap = MusicMeterTap.Attach(source, Frames);
            MusicMeterTap second = MusicMeterTap.Attach(source, Frames);
            try
            {
                double now = AudioSettings.dspTime;
                float[] left = new float[Frames];
                float[] right = new float[Frames];
                float[] old = new float[Frames];
                Array.Fill(old, 0.75f);
                tap.OnAudioFilterRead(old, 1);
                Assert.That(second.TryRead(left, right, now), Is.True);
                Assert.That(right[0], Is.EqualTo(0.75f));
                if (!layoutOnly)
                {
                    tap.OnAudioConfigurationChanged(deviceChanged);
                    Assert.That(second.TryRead(left, right, now), Is.False);
                }

                int channels = layoutOnly ? 2 : 1;
                float[] fresh = new float[channels * (Frames / 4)];
                for (int index = 0, count = fresh.Length; index < count; ++index)
                {
                    fresh[index] = (layoutOnly && index % 2 != 0) ? -0.25f : 0.25f;
                }

                for (int block = 0; block < 3; ++block)
                {
                    tap.OnAudioFilterRead(fresh, channels);
                    Assert.That(tap.TryRead(left, right, now), Is.False);
                }

                tap.OnAudioFilterRead(fresh, channels);
                Assert.That(second.TryRead(left, right, now), Is.True);
                Assert.That(left, Is.All.EqualTo(0.25f));
                Assert.That(right, Is.All.EqualTo(layoutOnly ? -0.25f : 0.25f));
            }
            finally
            {
                second.Detach();
                tap.Detach();
            }
        }
#endif

        [Test]
        public void SpectrumBandsCoverEachPositiveFrequencyExactlyOnce()
        {
            ReadOnlySpan<int> edges = MixMonitorPlayerMeter.SpectrumBandEdges;
            int count = edges.Length;
            Assert.That(count, Is.EqualTo(33));
            Assert.That(edges[0], Is.EqualTo(1));
            Assert.That(edges[count - 1], Is.EqualTo(MixMonitorPlayerMeter.SampleCount / 2 + 1));
            for (int band = 1; band < count; ++band)
            {
                Assert.That(edges[band], Is.GreaterThan(edges[band - 1]));
            }
        }

        [Test]
        public void StereoPeaksReadTheSumOfActiveVoices()
        {
            MixMonitorPlayerMeter meter = new();
            float[] samples = new float[MixMonitorPlayerMeter.SampleCount];
            samples[23] = -0.5f;
            meter.AddChannel(samples, right: false);
            meter.AddChannel(samples, right: false);
            samples[23] = 0.25f;
            meter.AddChannel(samples, right: true);
            samples[23] = -0.125f;
            meter.AddChannel(samples, right: true);
            meter.FinishSample(0d);

            Assert.That(meter.Left.Level, Is.EqualTo(1f));
            Assert.That(meter.Right.Level, Is.EqualTo(0.125f));
            Assert.That(meter.Spectrum.Length, Is.Zero);
        }

        [TestCase(float.NaN)]
        [TestCase(float.PositiveInfinity)]
        [TestCase(float.NegativeInfinity)]
        public void ANonFiniteSampleDoesNotEraseTheOtherVoices(float invalid)
        {
            MixMonitorPlayerMeter meter = new();
            float[] samples = new float[MixMonitorPlayerMeter.SampleCount];
            samples[23] = 0.5f;
            meter.AddChannel(samples, right: false);
            samples[23] = invalid;
            meter.AddChannel(samples, right: false);
            meter.FinishSample(0d);

            Assert.That(meter.Left.Level, Is.EqualTo(0.5f));
        }

        [Test]
        public void AQuietWindowClearsTheLevelAndKeepsThePeakForOneSecond()
        {
            MixMonitorPlayerMeter meter = new();
            float[] samples = new float[MixMonitorPlayerMeter.SampleCount];
            samples[11] = 0.5f;
            meter.AddChannel(samples, right: false);
            meter.FinishSample(10d);

            meter.FinishSample(10.999d);

            Assert.That(meter.Left.Level, Is.Zero);
            Assert.That(meter.Left.Held, Is.EqualTo(0.5f));
            Assert.That(meter.Right.Held, Is.Zero);

            meter.FinishSample(11d);

            Assert.That(meter.Left.Held, Is.Zero);
        }

        [Test]
        public void InterleavedSpectrumPreservesTheEnergyOfBothChannels()
        {
            const int Bin = 48;
            const int Frames = MixMonitorPlayerMeter.SampleCount;
            float[] interleaved = new float[2 * Frames];
            for (int frame = 0; frame < Frames; ++frame)
            {
                float sample = 0.25f * (float)Math.Sin(2d * Math.PI * Bin * frame / Frames);
                interleaved[2 * frame] = sample;
                interleaved[2 * frame + 1] = -sample;
            }

            MixMonitorPlayerMeter meter = new(spectrum: true);
            meter.AddChannel(interleaved, right: false, offset: 0, stride: 2);
            meter.AddChannel(interleaved, right: true, offset: 1, stride: 2);
            meter.FinishSample(0d);

            Assert.That(meter.Spectrum[Bin], Is.EqualTo(0.25f).Within(0.00001f));
            Assert.That(meter.Spectrum[Bin / 2], Is.LessThan(0.00001f));
        }

        [Test]
        public void TheMusicSpectrumKeepsOppositeStereoSignalsAndClearsWithSilence()
        {
            const int toneBin = 48;
            const float amplitude = 0.25f;
            MixMonitorPlayerMeter meter = new(spectrum: true);
            const int sampleCount = MixMonitorPlayerMeter.SampleCount;
            float[] samples = new float[sampleCount];
            for (int index = 0; index < sampleCount; ++index)
            {
                samples[index] = amplitude * (float)Math.Sin(2d * Math.PI * toneBin * index / sampleCount);
            }
            meter.AddChannel(samples, right: false);
            for (int index = 0; index < sampleCount; ++index)
            {
                samples[index] = -samples[index];
            }
            meter.AddChannel(samples, right: true);
            meter.FinishSample(0d, 48000);

            Assert.That(meter.SpectrumSampleRate, Is.EqualTo(48000));
            Assert.That(meter.Spectrum[toneBin], Is.EqualTo(amplitude).Within(0.00001f));
            Assert.That(meter.Spectrum[toneBin / 2], Is.LessThan(0.00001f));

            meter.FinishSample(0.05d, 44100);

            Assert.That(meter.SpectrumSampleRate, Is.EqualTo(44100));
            Assert.That(meter.Spectrum[toneBin], Is.Zero);
            Assert.That(meter.Left.Held, Is.EqualTo(amplitude));
            meter.Clear();
            Assert.That(meter.SpectrumSampleRate, Is.Zero);
            Assert.That(meter.Left.Held, Is.Zero);
            Assert.That(meter.Right.Held, Is.Zero);
        }
    }
}
