namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System;

    // Shared by Unity wall-time measurements and the Linux instruction regression check.
    internal sealed class DspRenderWorkload
    {
        internal const int Rate = 48_000;
        internal const int Frames = 1_024;
        internal const int Passes = 240;
        internal const int WarmupPasses = 64;
        private const int Channels = 2;

        // Covers DSP effect chains plus the modal resonator source (strike and bow) hot paths.
        internal static readonly (int Voices, string Effect, bool Bursts)[] Cases =
        {
            (1, "Delay", false),
            (8, "Delay", false),
            (1, "Distortion", false),
            (8, "Distortion", false),
            (1, "Noise Gate", false),
            (8, "Noise Gate", false),
            (8, "Noise Gate", true),
            (1, "Chorus", false),
            (8, "Chorus", false),
            (1, "Tremolo", false),
            (8, "Tremolo", false),
            (1, "Phaser", false),
            (8, "Phaser", false),
            (8, "Phaser", true),
            (1, "Reverb", false),
            (8, "Reverb", false),
            (8, "Reverb", true),
            (1, "Stereo Width", false),
            (8, "Stereo Width", false),
            (1, "Resonator", false),
            (8, "Resonator", false),
            (1, "Resonator Bank", false),
            (1, "Resonator Bow", false),
        };

        internal ReadOnlySpan<float> Output => _block;

        private readonly float[] _input = new float[Frames * Channels];
        private readonly float[] _block = new float[Frames * Channels];
        private readonly DspChain[] _chains;
        private readonly DspSource[] _sources;

        internal DspRenderWorkload(int voices, string effect, bool bursts, bool enabled, Func<DspEffect> createEffect = null)
        {
            if (enabled && createEffect == null && IsSourceCase(effect))
            {
                _sources = new DspSource[voices];
                for (int voice = 0; voice < voices; ++voice)
                {
                    DspSource source = CreateSource(effect);
                    if (!source.TryPrepare(Rate, Frames, Channels))
                    {
                        throw new InvalidOperationException("Could not prepare the DSP render source.");
                    }

                    StartSource(effect, source);
                    _sources[voice] = source;
                }
            }
            else
            {
                _chains = new DspChain[voices];
                for (int voice = 0; voice < voices; ++voice)
                {
                    DspChain chain = new();
                    if (enabled)
                    {
                        chain.Add(createEffect == null ? CreateEffect(effect) : createEffect());
                    }

                    if (!chain.TryPrepare(Rate, Frames, Channels))
                    {
                        throw new InvalidOperationException("Could not prepare the DSP render chain.");
                    }

                    _chains[voice] = chain;
                }
            }

            bool gate = string.Equals(effect, "Noise Gate", StringComparison.Ordinal);
            for (int frame = 0; frame < Frames; ++frame)
            {
                float amplitude = 0.1f;
                if (bursts && gate && frame % 128 < 64)
                {
                    amplitude = 0.0001f;
                }
                else if (bursts && !gate && 64 <= frame)
                {
                    amplitude = 0f;
                }

                _input[frame * Channels] = amplitude * (float)Math.Sin(2d * Math.PI * frame / 64d);
                _input[frame * Channels + 1] = amplitude * (float)Math.Cos(2d * Math.PI * frame / 64d);
            }
        }

        private static bool IsSourceCase(string name)
        {
            return string.Equals(name, "Resonator Bank", StringComparison.Ordinal) || string.Equals(name, "Resonator Bow", StringComparison.Ordinal);
        }

        private static DspSource CreateSource(string name)
        {
            return name switch
            {
                "Resonator Bank" => new DspResonatorBank
                {
                    ModeCount = DspResonatorBank.MaximumModeCount,
                    DecaySeconds = DspResonatorBank.MaximumDecaySeconds,
                    DampingSpread = 0f,
                },
                "Resonator Bow" => new DspResonatorBank { ModeCount = DspResonatorBank.MaximumModeCount, BowVelocity = 1f },
                _ => throw new ArgumentOutOfRangeException(nameof(name)),
            };
        }

        private static void StartSource(string name, DspSource source)
        {
            if (source is DspResonatorBank bank)
            {
                if (string.Equals(name, "Resonator Bow", StringComparison.Ordinal))
                {
                    bank.SetGate(true);
                }
                else
                {
                    bank.Trigger(0, 1f);
                }
            }
        }

        private static DspEffect CreateEffect(string effect)
        {
            return effect switch
            {
                "Delay" => new DspDelay { DelaySeconds = DspDelay.MaximumDelaySeconds, Feedback = DspDelay.MaximumFeedback },
                "Distortion" => new DspDistortion { Drive = 20f, ToneHz = 3_000f },
                "Chorus" => new DspChorus { DepthSeconds = DspChorus.MaximumDepthSeconds, RateHertz = DspChorus.MaximumRateHertz },
                "Tremolo" => new DspTremolo { RateHertz = DspTremolo.MaximumRateHertz, Depth = 1f },
                "Phaser" => new DspPhaser { RateHertz = DspPhaser.MaximumRateHertz, Depth = 1f },
                "Reverb" => new DspReverb { DecaySeconds = DspReverb.MaximumDecaySeconds, WetLevel = 1f },
                "Stereo Width" => new DspStereoWidth { Width = DspStereoWidth.MaximumWidth },
                "Noise Gate" => new DspNoiseGate(),
                "Resonator" => new DspResonatorFilter { ModeCount = DspResonatorBank.MaximumModeCount, Mix = 1f },
                _ => throw new ArgumentOutOfRangeException(nameof(effect)),
            };
        }

        internal void CopyInput()
        {
            Array.Copy(_input, _block, _input.Length);
        }

        internal void Process(int voice)
        {
            if (_sources != null)
            {
                _sources[voice].Process(_block, 0, _block.Length, Channels);
                return;
            }

            _chains[voice].Process(_block, 0, _block.Length, Channels);
        }
    }
}
