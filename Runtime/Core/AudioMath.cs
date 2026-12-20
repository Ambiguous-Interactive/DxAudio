namespace WallstopStudios.DxAudio
{
    using System;
    using System.Diagnostics;
    using System.Runtime.CompilerServices;

    /// <summary>The handful of numeric helpers the audio types share.</summary>
    /// <remarks>
    /// Written here rather than taken from <c>Mathf</c> so the core types compile without the engine and
    /// their tests run on plain .NET.
    /// </remarks>
    internal static class AudioMath
    {
        /// <summary>The level a mixer treats as silence, in decibels.</summary>
        public const float SilentDecibels = -80f;

        /// <summary>Exact <c>double</c> representation of <see cref="long.MinValue"/> (<c>-2^63</c>).</summary>
        internal const double MinimumInt64AsDouble = -9223372036854775808d;

        /// <summary>Exact <c>double</c> representation of <c>2^63</c>; every <c>double</c> strictly below this fits in <see cref="long"/>.</summary>
        internal const double ExclusiveMaximumInt64AsDouble = 9223372036854775808d;

        /// <summary>Canonical IEEE-754 positive quiet <c>float</c> NaN bit pattern, shared across CoreCLR, Mono, and IL2CPP.</summary>
        internal const int CanonicalSingleNaNBits = 0x7FC00000;

        /// <summary>Canonical IEEE-754 positive quiet <c>double</c> NaN bit pattern, shared across CoreCLR, Mono, and IL2CPP.</summary>
        internal const long CanonicalDoubleNaNBits = 0x7FF8000000000000L;

        public static float Clamp(float value, float min, float max)
        {
            if (value < min)
            {
                return min;
            }

            return max < value ? max : value;
        }

        public static float Clamp01(float value)
        {
            return Clamp(value, 0f, 1f);
        }

        public static float Lerp(float from, float to, float t)
        {
            return from + ((to - from) * Clamp01(t));
        }

        /// <summary>The remainder of <paramref name="value"/> over <paramref name="divisor"/>, never negative.</summary>
        public static int PositiveMod(int value, int divisor)
        {
            int remainder = value % divisor;
            return remainder < 0 ? remainder + divisor : remainder;
        }

        /// <summary>A linear gain as mixer decibels, with zero and below as <see cref="SilentDecibels"/>.</summary>
        public static float LinearToDecibels(float linear)
        {
            if (linear <= 0f)
            {
                return SilentDecibels;
            }

            float decibels = 20f * (float)Math.Log10(linear);
            return Math.Max(SilentDecibels, decibels);
        }

        /// <summary>Mixer decibels as a linear gain, with <see cref="SilentDecibels"/> and below as zero.</summary>
        public static float DecibelsToLinear(float decibels)
        {
            if (decibels <= SilentDecibels)
            {
                return 0f;
            }

            return (float)Math.Pow(10.0, decibels / 20.0);
        }

        /// <summary>Whether <paramref name="value"/> is a real number, so a bad knob cannot poison a filter or envelope.</summary>
        /// <remarks>
        /// A serialized field can carry a NaN or an infinity. Every recursive stage keeps state, so one bad value
        /// would not be a one-block glitch: the effect would stay dead until it is reset. Setters refuse one rather
        /// than pass it on.
        /// </remarks>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsFinite(float value)
        {
            return float.NegativeInfinity < value && value < float.PositiveInfinity;
        }

        /// <summary>Whether <paramref name="value"/> is a finite double-precision number.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsFinite(double value)
        {
            return double.NegativeInfinity < value && value < double.PositiveInfinity;
        }

        /// <summary>Converts raw <see cref="Stopwatch"/> ticks into milliseconds.</summary>
        public static double TicksToMilliseconds(long ticks)
        {
            return ticks * (1000d / Stopwatch.Frequency);
        }

        /// <summary>Elapsed wall time in milliseconds since a <see cref="Stopwatch.GetTimestamp"/> reading.</summary>
        public static double ElapsedMilliseconds(long startTimestamp)
        {
            return TicksToMilliseconds(Stopwatch.GetTimestamp() - startTimestamp);
        }

        /// <summary>
        /// The per-sample coefficient of a one-pole smoother that closes about 63% of a step in
        /// <paramref name="seconds"/>.
        /// </summary>
        /// <remarks>
        /// A knob move that lands on the next block clicks; smoothing it per sample turns the step into a short
        /// ramp. A zero time yields a coefficient of one, so the smoother lands on its target at once instead of
        /// dividing by zero.
        /// </remarks>
        public static float OnePoleCoefficient(float seconds, int sampleRate)
        {
            return (float)OnePoleCoefficientDouble(seconds, sampleRate);
        }

        internal static double OnePoleCoefficientDouble(double seconds, int sampleRate)
        {
            if (seconds <= 0d || sampleRate <= 0)
            {
                return 1d;
            }

            /*
                The step is computed in double: a float product overflows for a long time constant, and the
                exponential then rounds to exactly one. A tiny step uses its series, 1 - exp(-x) ~ x, which keeps a
                very long smoother moving rather than freezing it at zero.
            */
            double step = 1.0 / (seconds * sampleRate);
            return step < 1e-8 ? step : 1.0 - Math.Exp(-step);
        }

        internal static float ClampFinite(float value, float minimum, float maximum, float fallback)
        {
            return IsFinite(value) ? Clamp(value, minimum, maximum) : fallback;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static int TruncateToInt(double value, int minimum, int maximum)
        {
            return TruncateToInt(value, minimum, maximum, minimum);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static int TruncateToInt(double value, int minimum, int maximum, int fallback)
        {
            if (minimum <= value && value <= maximum)
            {
                return (int)value;
            }

            if (value < minimum)
            {
                return minimum;
            }

            return maximum < value ? maximum : fallback;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static int RoundToInt(double value, int minimum, int maximum, MidpointRounding mode = MidpointRounding.ToEven)
        {
            return TruncateToInt(Math.Round(value, mode), minimum, maximum, minimum);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static int RoundToInt(double value, int minimum, int maximum, int fallback, MidpointRounding mode = MidpointRounding.ToEven)
        {
            return TruncateToInt(Math.Round(value, mode), minimum, maximum, fallback);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static int FloorToInt(double value, int minimum, int maximum)
        {
            return TruncateToInt(Math.Floor(value), minimum, maximum, minimum);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static int FloorToInt(double value, int minimum, int maximum, int fallback)
        {
            return TruncateToInt(Math.Floor(value), minimum, maximum, fallback);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static int CeilingToInt(double value, int minimum, int maximum)
        {
            return TruncateToInt(Math.Ceiling(value), minimum, maximum, minimum);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static int CeilingToInt(double value, int minimum, int maximum, int fallback)
        {
            return TruncateToInt(Math.Ceiling(value), minimum, maximum, fallback);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static long TruncateToInt64(double value, long minimum, long maximum)
        {
            return TruncateToInt64(value, minimum, maximum, minimum);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static long TruncateToInt64(double value, long minimum, long maximum, long fallback)
        {
            if (MinimumInt64AsDouble <= value && value < ExclusiveMaximumInt64AsDouble)
            {
                long converted = (long)value;
                if (converted < minimum)
                {
                    return minimum;
                }

                return maximum < converted ? maximum : converted;
            }

            if (value < MinimumInt64AsDouble)
            {
                return minimum;
            }

            return ExclusiveMaximumInt64AsDouble <= value ? maximum : fallback;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static long RoundToInt64(double value, long minimum, long maximum, MidpointRounding mode = MidpointRounding.ToEven)
        {
            return TruncateToInt64(Math.Round(value, mode), minimum, maximum, minimum);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static long RoundToInt64(double value, long minimum, long maximum, long fallback, MidpointRounding mode = MidpointRounding.ToEven)
        {
            return TruncateToInt64(Math.Round(value, mode), minimum, maximum, fallback);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static int CanonicalSingleBits(float value)
        {
            if (float.IsNaN(value))
            {
                return CanonicalSingleNaNBits;
            }

            return BitConverter.SingleToInt32Bits(value == 0f ? 0f : value);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static long CanonicalDoubleBits(double value)
        {
            if (double.IsNaN(value))
            {
                return CanonicalDoubleNaNBits;
            }

            return BitConverter.DoubleToInt64Bits(value == 0d ? 0d : value);
        }
    }
}
