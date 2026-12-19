namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System;
    using NUnit.Framework;
    using UnityEngine;

    /// <summary>Checks the playhead of a voice that may have sounded since a marked moment.</summary>
    /// <remarks>
    /// The mixer moves a sounding voice a whole block at a time on its own thread, so a fixed tolerance fails when a block lands
    /// between a seek and the read (#498). This bound grows with the DSP time that the mixer ran since the mark. It adds one block at
    /// each end, for a block whose clock tick falls on the other side of the mark or the read. It holds for a voice that played on,
    /// and it still refuses one that went back to its start. A voice that has not sounded since its seek needs no bound: compare it
    /// exactly.
    /// </remarks>
    public sealed class Playhead
    {
        /// <summary>How far Unity can report a playhead from its seek or start with no block mixed, in samples.</summary>
        public const int Slack = 64;

        private readonly double _marked;

        private Playhead(double marked)
        {
            _marked = marked;
        }

        /// <summary>Marks the moment before a seek, play or resume that leaves a voice sounding.</summary>
        public static Playhead Mark()
        {
            return new Playhead(AudioSettings.dspTime);
        }

        /// <summary>The most samples <paramref name="voice"/> can move while the mixer runs <paramref name="mixedSeconds"/>, with a block at each end.</summary>
        internal static int MostAhead(AudioSource voice, double mixedSeconds)
        {
            AudioSettings.GetDSPBufferSize(out int blockFrames, out _);
            int rate = AudioSettings.outputSampleRate;
            double block = 0 < rate ? (double)blockFrames / rate : 0d;
            return (int)Math.Ceiling((Math.Max(0d, mixedSeconds) + (2d * block)) * voice.clip.frequency * Math.Abs(voice.pitch));
        }

        /// <summary>Whether a voice heard from <paramref name="expected"/> can be at <paramref name="position"/> after moving at most <paramref name="ahead"/> samples.</summary>
        internal static bool Allows(AudioSource voice, int expected, int position, int ahead)
        {
            long span = ahead + (2L * Slack);
            long distance = (long)position - expected + Slack;
            if (voice.loop)
            {
                long samples = voice.clip.samples;
                // A span as long as the clip can end anywhere in it, so it cannot tell a restart from a voice that played on.
                if (samples <= span)
                {
                    return false;
                }

                distance = ((distance % samples) + samples) % samples;
            }

            return 0 <= distance && distance <= span;
        }

        /// <summary>Asserts that <paramref name="voice"/> went on from sample <paramref name="expected"/> no further than the mixer ran since <see cref="Mark"/>.</summary>
        public void AssertFrom(AudioSource voice, int expected)
        {
            Assert.That(voice != null && voice.clip != null, Is.True, "A playhead check needs a voice with a clip.");
            int position = voice.timeSamples;
            double mixed = AudioSettings.dspTime - _marked;
            int ahead = MostAhead(voice, mixed);
            Assert.That(
                Allows(voice, expected, position, ahead),
                Is.True,
                $"The playhead is at {position}, outside {expected - Slack} to {expected + ahead + Slack} of {voice.clip.samples}, after {mixed * 1_000d:0.0} ms of mixing."
            );
        }

        /// <summary>Asserts as <see cref="AssertFrom(AudioSource, int)"/>, from <paramref name="seconds"/> into the clip.</summary>
        public void AssertFromSeconds(AudioSource voice, double seconds)
        {
            Assert.That(voice != null && voice.clip != null, Is.True, "A playhead check needs a voice with a clip.");
            AssertFrom(voice, (int)Math.Round(seconds * voice.clip.frequency));
        }
    }
}
