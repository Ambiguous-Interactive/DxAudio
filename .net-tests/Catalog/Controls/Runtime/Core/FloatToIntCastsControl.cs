namespace WallstopStudios.DxAudio.Controls
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Linq;
    using UnityEngine;

    // Test data that nothing compiles or ships: run_checks.py checks that the source checks report each line marked "flagged: <rule>" for that rule, and no other.
    internal sealed class FloatToIntCastsControl
    {
        private const float ConstantInRange = 42.5f;
        private const float ConstantOutOfRange = 3e9f;
        private const float ShapeEnd = 1024f;

        private readonly double _readonlyNumber = 12d;
        private double _mutableNumber;

        private static ref double Identity(ref double value)
        {
            return ref value;
        }

        private static int Pair(double unused, int value)
        {
            return value + (int)ConstantInRange;
        }

        private static int Single(double unused)
        {
            return 0;
        }

        private static IDisposable Acquire(double unused)
        {
            return null;
        }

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

        internal int ReviewCounterexamples(float sample, float? nullableFloat, double wide, bool flag)
        {
            // Finding 1: lifted nullable casts must be checked.
            int nullableTarget = ((int?)sample).Value; // flagged: float-to-int
            int nullableSource = (int)nullableFloat; // flagged: float-to-int
            int? nullableBoth = (int?)nullableFloat; // flagged: float-to-int

            // Finding 2: named arguments must bind by parameter name.
            int namedRound = (int)Math.Round(digits: 2, value: wide); // flagged: float-to-int
            int namedClamp = (int)AudioMath.ClampFinite(minimum: 1e30f, maximum: 10f, fallback: 0f, value: 5f); // flagged: float-to-int

            // Finding 3: double-to-float round-down at strict upper bound.
            byte roundedUpByte = 0;
            if (0f <= sample && sample < 255.500001d)
            {
                roundedUpByte = (byte)Math.Round(sample); // flagged: float-to-int
            }

            short ceiledShort = 0;
            if (0f <= sample && sample < 32767.005d)
            {
                ceiledShort = (short)Math.Ceiling(sample); // flagged: float-to-int
            }

            // Finding 4: directed MidpointRounding modes.
            int roundToPosInf = 0;
            if (0d <= wide && wide <= 2147483647.1d)
            {
                roundToPosInf = (int)Math.Round(wide, MidpointRounding.ToPositiveInfinity); // flagged: float-to-int
            }

            sbyte roundToNegInf = (sbyte)Math.Round(-128.1d, MidpointRounding.ToNegativeInfinity); // flagged: float-to-int

            // Finding 5: floating-point cast to unresolved target type (e.g. unstubbed Unity enum).
            UnknownUnityEnum unresolvedEnum = (UnknownUnityEnum)sample; // flagged: float-to-int

            // Finding 6: switch section, try/finally, same-statement mutation, and nested label bypass.
            int cf = 0;
            if (0d <= wide && wide <= 100d)
            {
                switch (flag)
                {
                    case true:
                        wide = double.NaN;
                        cf += (int)wide; // flagged: float-to-int
                        break;
                }
            }

            if (0d <= wide && wide <= 100d)
            {
                try
                {
                    wide = double.NaN;
                }
                finally
                {
                    cf += (int)wide; // flagged: float-to-int
                }
            }

            if (0d <= wide && wide <= 100d)
            {
                cf += (double.IsNaN(wide = double.NaN) ? 0 : 0) + (int)wide; // flagged: float-to-int
            }

            if (flag)
            {
                goto NestedBypass;
            }

            if (!(0d <= wide && wide <= 100d))
            {
                return cf;
            }

            {
                NestedBypass:
                cf += 1;
            }

            cf += (int)wide; // flagged: float-to-int

            // Finding 7: tuple deconstruction, ref alias, and captured-variable mutation.
            if (0d <= wide && wide <= 100d)
            {
                (wide, _) = (double.NaN, 0);
                cf += (int)wide; // flagged: float-to-int
            }

            double aliased = wide;
            if (0d <= aliased && aliased <= 100d)
            {
                ref double handle = ref aliased;
                handle = double.NaN;
                cf += (int)aliased; // flagged: float-to-int
            }

            double captured = wide;
            Action clobber = () => captured = double.NaN;
            if (0d <= captured && captured <= 100d)
            {
                clobber();
                cf += (int)captured; // flagged: float-to-int
            }

            return nullableTarget
                + nullableSource
                + (nullableBoth ?? 0)
                + namedRound
                + namedClamp
                + roundedUpByte
                + ceiledShort
                + roundToPosInf
                + roundToNegInf
                + cf
                + (unresolvedEnum == null ? 0 : 1);
        }

        internal int ReviewRound2Counterexamples(double wide, bool flag, float[] samples, ref double refParamA, ref double refParamB)
        {
            int sum = 0;

            // Round 2 Finding 1: non-ExpressionSyntax sibling containers (ArgumentList, VariableDeclaration, SwitchExpressionArm).
            if (0d <= wide && wide <= 100d)
            {
                sum += Pair(wide = double.NaN, (int)wide); // flagged: float-to-int
            }

            if (0d <= wide && wide <= 100d)
            {
                int first = Single(wide = double.NaN),
                    second = (int)wide; // flagged: float-to-int
                sum += first + second;
            }

            if (0d <= wide && wide <= 100d)
            {
                sum += flag switch
                {
                    _ when double.IsNaN(wide = double.NaN) => (int)wide, // flagged: float-to-int
                    _ => 0,
                };
            }

            // Round 2 Finding 2: using header and catch when filter mutations.
            if (0d <= wide && wide <= 100d)
            {
                using (IDisposable scope = Acquire(wide = double.NaN))
                {
                    sum += (int)wide; // flagged: float-to-int
                }
            }

            if (0d <= wide && wide <= 100d)
            {
                try
                {
                    Mutate();
                }
                catch (InvalidOperationException) when (double.IsNaN(wide = double.NaN) && false)
                {
                    sum += 1;
                }
                catch (Exception)
                {
                    sum += (int)wide; // flagged: float-to-int
                }
            }

            // Round 2 Finding 3: ref parameter, ref local, ref-arg escape, and recursive local function.
            if (0d <= refParamA && refParamA <= 100d)
            {
                refParamB = double.NaN;
                sum += (int)refParamA; // flagged: float-to-int
            }

            double localForRef = wide;
            ref double refAlias = ref localForRef;
            if (0d <= refAlias && refAlias <= 100d)
            {
                localForRef = double.NaN;
                sum += (int)refAlias; // flagged: float-to-int
            }

            double escaped = wide;
            ref double escapedAlias = ref Identity(ref escaped);
            if (0d <= escaped && escaped <= 100d)
            {
                escapedAlias = double.NaN;
                sum += (int)escaped; // flagged: float-to-int
            }

            double outerCaptured = wide;
            void Recurse(bool clobber)
            {
                if (clobber)
                {
                    outerCaptured = double.NaN;
                    return;
                }

                if (0d <= outerCaptured && outerCaptured <= 100d)
                {
                    Recurse(true);
                    sum += (int)outerCaptured; // flagged: float-to-int
                }
            }

            Recurse(false);

            // Round 2 Finding 4: foreach explicit float-to-int element conversion.
            foreach (int value in samples) // flagged: float-to-int
            {
                sum += value;
            }

            return sum;
        }

        internal int ReviewRound3Counterexamples(UnknownUnityCollection unknownCollection, double wide, int[] items)
        {
            int sum = 0;

            // Round 3 Finding 1: unresolved collection element type fails closed.
            foreach (int value in unknownCollection) // flagged: float-to-int
            {
                sum += value;
            }

            // Round 3 Finding 2: captured variable mutated in outer scope across yield.
            IEnumerable<int> Iterate()
            {
                if (0d <= wide && wide <= 100d)
                {
                    yield return 0;
                    yield return (int)wide; // flagged: float-to-int
                }
            }

            using (IEnumerator<int> iterator = Iterate().GetEnumerator())
            {
                _ = iterator.MoveNext();
                wide = double.NaN;
                if (iterator.MoveNext())
                {
                    sum += iterator.Current;
                }
            }

            // Round 3 Finding 4: deferred query expression closure boundary.
            IEnumerable<int> query = null;
            if (0d <= wide && wide <= 100d)
            {
                query = from item in items select (int)wide; // flagged: float-to-int
            }

            wide = double.NaN;
            if (query != null)
            {
                foreach (int value in query)
                {
                    sum += value;
                }
            }

            return sum;
        }

        internal int ReviewRound4AndConvertObjectCounterexamples(float sample, object boxed, DayOfWeek day)
        {
            int a = Convert.ToInt32((object)sample); // flagged: float-to-int
            int b = Convert.ToInt32((object)float.NaN, CultureInfo.InvariantCulture); // flagged: float-to-int
            int c = Convert.ToInt32(boxed); // flagged: float-to-int
            int d = Convert.ToInt32(sample, CultureInfo.InvariantCulture); // flagged: float-to-int
            Func<object, int> boxedConvert = Convert.ToInt32; // flagged: float-to-int
            int allowedEnum = Convert.ToInt32(day, CultureInfo.InvariantCulture);
            int allowedNull = Convert.ToInt32((object)null);
            return a + b + c + d + boxedConvert(null) + allowedEnum + allowedNull;
        }

        internal int CodeRabbitCounterexamples(double wide, int integerValue, (double Left, double Right) tupleValue)
        {
            int sum = 0;

            // Tuple casts: unguarded element conversions must fail; constant/int tuples pass.
            (int, int) badTupleLiteral = ((int, int))(wide, 0d); // flagged: float-to-int
            (int, int) badTupleVar = ((int, int))tupleValue; // flagged: float-to-int
            (int, int) safeTupleLiteral = ((int, int))(1d, 2d);
            sum += badTupleLiteral.Item1 + badTupleVar.Item1 + safeTupleLiteral.Item1;

            // Mathf.FloorToInt implicit int->float conversion rounds 2147483600 up to 2^31.
            if (0 <= integerValue && integerValue <= 2147483600)
            {
                sum += Mathf.FloorToInt(integerValue); // flagged: float-to-int
            }

            if (0 <= integerValue && integerValue <= 2147483520)
            {
                sum += Mathf.FloorToInt(integerValue);
            }

            // Outer catch filter runs before inner finally in .NET exception handling.
            if (0d <= wide && wide <= 100d)
            {
                try
                {
                    try
                    {
                        Mutate();
                    }
                    finally
                    {
                        sum += (int)wide; // flagged: float-to-int
                    }
                }
                catch (Exception) when (double.IsNaN(wide = double.NaN) && false)
                {
                    sum += 1;
                }
            }

            // MidpointRounding.ToEven vs AwayFromZero at -128.5 -> sbyte.
            sbyte evenSafe = (sbyte)Math.Round(-128.5d);
            sbyte awayUnsafe = (sbyte)Math.Round(-128.5d, MidpointRounding.AwayFromZero); // flagged: float-to-int
            sum += evenSafe + awayUnsafe;

            // Lower endpoint truncation for -0.5 <= wide <= 255 -> byte passes; -1 <= wide <= 255 fails.
            if (-0.5d <= wide && wide <= 255d)
            {
                byte truncSafe = (byte)wide;
                sum += truncSafe;
            }

            if (-1d <= wide && wide <= 255d)
            {
                byte truncUnsafe = (byte)wide; // flagged: float-to-int
                sum += truncUnsafe;
            }

            return sum;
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

        private struct MutableStructWithReadonlyField
        {
            private readonly double _value;

            internal MutableStructWithReadonlyField(double value)
            {
                _value = value;
                if (0d <= _value && _value <= 100d)
                {
                    _value = double.NaN;
                    _ = (int)_value; // flagged: float-to-int
                }
            }

            internal int ReadAfterReplace()
            {
                if (0d <= _value && _value <= 100d)
                {
                    this = new MutableStructWithReadonlyField(double.NaN);
                    return (int)_value; // flagged: float-to-int
                }

                return 0;
            }
        }

        private readonly struct ReadonlyStructWithReadonlyField
        {
            private readonly double _value;

            internal ReadonlyStructWithReadonlyField(double value)
            {
                _value = value;
            }

            internal int ReadAfterAliasedWrite(ref ReadonlyStructWithReadonlyField other)
            {
                if (0d <= _value && _value <= 100d)
                {
                    other = new ReadonlyStructWithReadonlyField(double.NaN);
                    return (int)_value; // flagged: float-to-int
                }

                return 0;
            }
        }

        private sealed class InitAccessorReadonlyField
        {
            internal double Value
            {
                init
                {
                    _value = value;
                    ref double alias = ref _value;
                    if (0d <= _value && _value <= 100d)
                    {
                        alias = double.NaN;
                        _ = (int)_value; // flagged: float-to-int
                    }
                }
            }

            private readonly double _value;
        }
    }
}
