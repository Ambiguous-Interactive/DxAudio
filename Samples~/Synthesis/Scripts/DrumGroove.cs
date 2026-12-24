namespace WallstopStudios.DxAudio.Samples
{
    using System;

    /// <summary>One bar of drums, with either short, dry hits or ringing tails.</summary>
    public static class DrumGroove
    {
        public const int SampleRate = 48_000;
        public const ulong Seed = 81UL;

        public static readonly DspStepPattern Kick = "1 0 0 0 1 0 0 0 1 0 0 0 1 0 1 0";
        public static readonly DspStepPattern Snare = "0 0 0 0 1 0 0 0 0 0 0 0 1 0 0 0";
        public static readonly DspStepPattern Hat = "0 0 1 0 0 0 1 0 0 0 1 0 0 0 1 0";

        public static bool TryRender(bool open, ulong seed, out float[] samples, out string error)
        {
            samples = null;
            DspDrumPatternOptions options = new()
            {
                Bpm = 120f,
                KickPattern = Kick,
                SnarePattern = Snare,
                HatPattern = Hat,
            };
            if (!DspLoopRenderer.TryCreateDrumPatternModule(options, out DspModuleDefinition drums, out error))
            {
                return false;
            }

            DspKnobRange[] ranges = open
                ? new[] { new DspKnobRange("kick", "kickDecay", 0.35f, 0.55f), new DspKnobRange("hat", "hatDecay", 0.12f, 0.18f) }
                : new[] { new DspKnobRange("kick", "kickDecay", 0.06f, 0.10f), new DspKnobRange("hat", "hatDecay", 0.02f, 0.04f) };

            DspVibeDefinition vibe = new(open ? "Open" : "Tight", drums, ranges, sampleRate: SampleRate, candidateCount: 1);
            if (!DspVibeGenerator.TryGenerate(vibe, DspVibeAmount.Roll, seed, 1, out DspVibeBatchResult batch, out error))
            {
                return false;
            }
            if (batch.Selected.Count == 0)
            {
                error = $"The {vibe.Name} vibe rejected this take ({batch.Rejected[0].Rejection}).";
                return false;
            }

            DspVibeCandidate take = batch.Selected[0];
            DspModuleNodeDefinition groove = DspModuleNodeDefinition.ForModule("groove", drums, take.KnobValues);
            DspModuleDefinition bar = new(vibe.Name, new[] { groove }, Array.Empty<DspModuleEdgeDefinition>(), string.Empty, "groove", loopLength: drums.LoopLength);
            if (!DspLoopRenderer.TryRenderLoop(bar, SampleRate, 1, take.Seed, out samples, out error))
            {
                return false;
            }

            // Leave room for kick and snare to hit together on the backbeat.
            int count = samples.Length;
            for (int i = 0; i < count; ++i)
            {
                samples[i] *= 0.5f;
            }
            return true;
        }
    }
}
