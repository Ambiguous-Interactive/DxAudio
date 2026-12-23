namespace WallstopStudios.DxAudio
{
    using System;
    using System.Runtime.CompilerServices;

    /// <summary>The band-limited waveforms, one struct for each, so a render loop that is generic over them picks the waveform once and not for each sample.</summary>
    /// <remarks>
    /// Implements the published 2-point polynomial BLEP residual (Valimaki and Huovilainen 2007; Stilson 2006) for
    /// step discontinuities (saw, square, variable pulse) and the matching cubic PolyBLAMP residual for slope corners
    /// (triangle). A sine needs no correction, so its sources render it themselves.
    /// </remarks>
    internal static class DspPolyBlep
    {
        /// <summary>The correction around an upward step of 2 at phase 0. Subtract it around a downward one.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static double Step(double t, double dt)
        {
            if (t < dt)
            {
                double u = t / dt;
                return u + u - (u * u) - 1d;
            }

            if (1d - dt < t)
            {
                double u = (t - 1d) / dt;
                return (u * u) + u + u + 1d;
            }

            return 0d;
        }

        /// <summary>The correction around an upward corner at phase 0, for a slope that grows by 1 for each cycle.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static double Corner(double t, double dt)
        {
            if (t < dt)
            {
                double u = 1d - (t / dt);
                return (dt * u * u * u) / 6d;
            }

            if (1d - dt < t)
            {
                double v = ((t - 1d) / dt) + 1d;
                return (dt * v * v * v) / 6d;
            }

            return 0d;
        }

        /// <summary>One band-limited waveform.</summary>
        internal interface IShape
        {
            /// <summary>The waveform at <paramref name="phase"/>, in cycles in [0, 1), for a tone that moves <paramref name="phaseStep"/> cycles per sample.</summary>
            double Sample(double phase, double phaseStep);
        }

        internal readonly struct Saw : IShape
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public double Sample(double phase, double phaseStep)
            {
                return ((2d * phase) - 1d) - Step(phase, phaseStep);
            }
        }

        internal readonly struct Square : IShape
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public double Sample(double phase, double phaseStep)
            {
                double shifted = phase + 0.5d;
                if (1d <= shifted)
                {
                    shifted -= 1d;
                }

                double naive = phase < 0.5d ? 1d : -1d;
                return naive + Step(phase, phaseStep) - Step(shifted, phaseStep);
            }
        }

        internal readonly struct Triangle : IShape
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public double Sample(double phase, double phaseStep)
            {
                double shifted = phase + 0.5d;
                if (1d <= shifted)
                {
                    shifted -= 1d;
                }

                double naive = phase < 0.5d ? -1d + (4d * phase) : 3d - (4d * phase);
                return naive + (8d * Corner(phase, phaseStep)) - (8d * Corner(shifted, phaseStep));
            }
        }

        /// <summary>A pulse with its average removed, scaled so that its longer side peaks at 1.</summary>
        internal readonly struct Pulse : IShape
        {
            private readonly double _width;
            private readonly double _average;
            private readonly double _scale;

            public Pulse(double width)
            {
                _width = width;
                _average = (2d * width) - 1d;
                _scale = 1d / (2d * Math.Max(width, 1d - width));
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public double Sample(double phase, double phaseStep)
            {
                double shifted = phase - _width;
                if (shifted < 0d)
                {
                    shifted += 1d;
                }

                double naive = phase < _width ? 1d : -1d;
                return (naive + Step(phase, phaseStep) - Step(shifted, phaseStep) - _average) * _scale;
            }
        }
    }
}
