namespace WallstopStudios.DxAudio
{
    using System.Runtime.CompilerServices;

    /// <summary>A value on a straight line to its target. Only the frames that are left decide it, so no rounding error builds up.</summary>
    internal struct DspRamp
    {
        /// <summary>How long a setting takes to reach a new value while it plays.</summary>
        internal const double Seconds = 0.01;

        internal float Target;

        private float _step;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal readonly float At(int framesLeft)
        {
            return Target - (_step * framesLeft);
        }

        /// <summary>Starts a new line from where the old one is with <paramref name="framesLeft"/> frames left.</summary>
        internal void Aim(float target, int framesLeft, int frames)
        {
            _step = (target - At(framesLeft)) / frames;
            Target = target;
        }
    }
}
