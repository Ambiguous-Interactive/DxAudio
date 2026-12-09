namespace WallstopStudios.DxAudio.Controls
{
    using System;

    // Test data that nothing compiles or ships: Runtime/Core/Dsp/ is inside the Runtime/ float-to-int scope.
    internal sealed class FloatToIntCastsDspControl
    {
        internal int UnguardedDspCast(double sample)
        {
            return (int)Math.Round(sample); // flagged: float-to-int
        }

        internal int GuardedDspCast(double sample)
        {
            return AudioMath.RoundToInt(sample, -32768, 32767);
        }
    }
}
