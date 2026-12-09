namespace WallstopStudios.DxAudio.Controls
{
    using System;
    using UnityEngine;

    // Test data that nothing compiles or ships: run_checks.py checks that the source checks report each line marked "flagged: <rule>" for that rule, and no other.
    internal sealed class FloatToIntCastsControl
    {
        private const float ConstantInRange = 42.5f;
        private const float ConstantOutOfRange = 3e9f;
        private const float ShapeEnd = 1024f;

        private readonly double _readonlyNumber = 12d;
        private double _mutableNumber;

        internal int UnguardedForms(float sample, double wide)
        {
            int a = (int)sample; // flagged: float-to-int
            long b = (long)wide; // flagged: float-to-int
            short c = (short)Math.Round(sample); // flagged: float-to-int
            byte d = (byte)Math.Floor(wide); // flagged: float-to-int
            uint e = (uint)Math.Ceiling(wide); // flagged: float-to-int
            int f = (int)AudioMath.Clamp(sample, -1f, 1f); // flagged: float-to-int
            int g = Mathf.FloorToInt(sample); // flagged: float-to-int
            int h = Mathf.CeilToInt(sample); // flagged: float-to-int
            int i = Mathf.RoundToInt(sample); // flagged: float-to-int
            int j = Convert.ToInt32(wide); // flagged: float-to-int
            long k = Convert.ToInt64(sample); // flagged: float-to-int
            Func<float, int> methodGroup = Mathf.RoundToInt; // flagged: float-to-int
            int l = (int)float.NaN; // flagged: float-to-int
            int m = (int)ConstantOutOfRange; // flagged: float-to-int
            int n = (int)Math.Round(AudioMath.ClampFinite(sample, 0f, 3e9f, 0f)); // flagged: float-to-int
            return a + (int)b + c + d + (int)e + f + g + h + i + j + (int)k + methodGroup(0f) + l + m + n;
        }

        internal int IncompleteGuards(float value, double wide)
        {
            // Classic NaN bug: < and > comparisons are false for NaN, so NaN slips past both checks.
            if (value < 0f || 100f < value)
            {
                return 0;
            }

            int slipped = (int)value; // flagged: float-to-int

            // Missing upper bound (WebLiveAudioSink pattern before fix).
            if (!AudioMath.IsFinite(wide) || wide < 0d)
            {
                return slipped;
            }

            long missingUpper = (long)Math.Round(wide); // flagged: float-to-int
            return slipped + (int)missingUpper;
        }

        internal int FloatBoundaryTrap(float value, double wide)
        {
            // (float)int.MaxValue rounds up to 2^31 (2147483648f), which overflows (int).
            if (0f <= value && value <= int.MaxValue)
            {
                return (int)value; // flagged: float-to-int
            }

            // (double)long.MaxValue rounds up to 2^63, which overflows (long).
            if (0d <= wide && wide <= long.MaxValue)
            {
                return (int)(long)wide; // flagged: float-to-int
            }

            return 0;
        }

        internal int ReassignedAfterGuard(double value)
        {
            if (!(0d <= value && value <= 100d))
            {
                return 0;
            }

            value = value * 2d;
            return (int)value; // flagged: float-to-int
        }

        internal int MutableFieldInvalidatedByCall()
        {
            if (!(0d <= _mutableNumber && _mutableNumber <= 100d))
            {
                return 0;
            }

            Mutate();
            return (int)_mutableNumber; // flagged: float-to-int
        }

        internal int UnresolvedAndControlFlowTraps(UnknownRuntimeValue unknown, double wide, bool flag)
        {
            int unresolved = (int)unknown; // flagged: float-to-int

            // Strict 2^31 upper bound does not keep Math.Round inside int (2147483647.6 rounds up to 2^31).
            if (0d <= wide && wide < 2147483648d)
            {
                int roundedOverflow = (int)Math.Round(wide); // flagged: float-to-int
                int truncatedSafe = (int)wide;
                unresolved += roundedOverflow + truncatedSafe;
            }

            // Guard inside a non-exiting if does not protect code after the if.
            if (0d <= wide && wide <= 100d)
            {
                unresolved += (int)wide;
            }

            int afterNonExitingIf = (int)wide; // flagged: float-to-int

            // A goto label breaks dominance of an earlier exit guard.
            if (flag)
            {
                goto AfterGuard;
            }

            if (!(0d <= wide && wide <= 100d))
            {
                return unresolved + afterNonExitingIf;
            }

            AfterGuard:
            return unresolved + afterNonExitingIf + (int)wide; // flagged: float-to-int
        }

        internal int MutationInsideBranchOrLoop(double value, UnknownRuntimeValue unknown)
        {
            int total = Convert.ToInt32(unknown); // flagged: float-to-int
            if (0d <= value && value <= 100d)
            {
                value = double.NaN;
                total += (int)value; // flagged: float-to-int
            }

            if (0d <= _mutableNumber && _mutableNumber <= 100d)
            {
                Mutate();
                total += (int)_mutableNumber; // flagged: float-to-int
            }

            if (0d <= value && value <= 100d)
            {
                for (int step = 0; step < 2; ++step)
                {
                    total += (int)value; // flagged: float-to-int
                    value = double.NaN;
                }
            }

            return total;
        }

        internal int AllowedForms(float value, double wide, int minimum, int maximum)
        {
            int fromConst = (int)ConstantInRange;
            int fromClampFinite = (int)Math.Round(AudioMath.ClampFinite(value, 0f, 100f, 0f));

            int fromPositiveIf = 0;
            if (0f <= value && value <= ShapeEnd)
            {
                fromPositiveIf = (int)value;
            }

            int fromReadonlyField = 0;
            if (AudioMath.IsFinite(_readonlyNumber) && Math.Floor(_readonlyNumber) == _readonlyNumber && int.MinValue <= _readonlyNumber && _readonlyNumber <= int.MaxValue)
            {
                fromReadonlyField = (int)_readonlyNumber;
            }

            int fromElseChain;
            if (!AudioMath.IsFinite(wide) || int.MaxValue <= wide)
            {
                fromElseChain = int.MaxValue;
            }
            else if (wide <= 0d)
            {
                fromElseChain = 0;
            }
            else
            {
                fromElseChain = (int)wide;
            }

            // Negated conjunction rejects NaN and out-of-range values.
            if (!(0f <= value && value <= ShapeEnd))
            {
                return fromConst + fromClampFinite + fromPositiveIf + fromReadonlyField + fromElseChain;
            }

            int fromNegatedExit = (int)value;

            // Strict upper bound at 2^63 is safe for double -> long.
            if (double.IsNaN(wide) || wide < -9223372036854775808d || 9223372036854775808d <= wide)
            {
                return fromNegatedExit;
            }

            long safeLong = (long)wide;

            // Integral int bounds in double comparison are exact and in range for (int).
            if (double.IsNaN(wide))
            {
                return 0;
            }

            if (wide <= minimum)
            {
                return minimum;
            }

            if (maximum <= wide)
            {
                return maximum;
            }

            int safeBounded = (int)wide;
            int viaHelpers =
                AudioMath.TruncateToInt(value, 0, 10)
                + AudioMath.RoundToInt(wide, 0, 10, MidpointRounding.AwayFromZero)
                + AudioMath.FloorToInt(wide, 0, 10)
                + AudioMath.CeilingToInt(wide, 0, 10)
                + (int)AudioMath.TruncateToInt64(wide, 0L, 10L)
                + (int)AudioMath.RoundToInt64(wide, 0L, 10L);
            return fromConst + fromClampFinite + fromPositiveIf + fromReadonlyField + fromElseChain + fromNegatedExit + (int)safeLong + safeBounded + viaHelpers;
        }

        private void Mutate()
        {
            _mutableNumber = double.NaN;
        }
    }
}
