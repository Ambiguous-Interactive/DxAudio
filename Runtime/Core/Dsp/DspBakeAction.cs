namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>Outcome recorded for one asset in a <see cref="DspBakeLogEntry"/>.</summary>
    public enum DspBakeAction
    {
        [Obsolete("Unset bake action. Pick Baked or Skipped explicitly.", error: true)]
        Unknown = 0,

        /// <summary>The asset was rendered and written to a WAV file.</summary>
        Baked = 1,

        /// <summary>The existing WAV already matched the computed content hash and was left untouched.</summary>
        Skipped = 2,
    }
}
