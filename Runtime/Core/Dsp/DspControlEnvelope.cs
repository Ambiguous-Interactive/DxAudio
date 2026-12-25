namespace WallstopStudios.DxAudio
{
    /// <summary>A <see cref="DspEnvelope"/> that drives a parameter of another node, such as the gain or the pitch of a source.</summary>
    /// <remarks>
    /// Wire it with <see cref="DspGraph.TryAddModulationEdge"/>. A wire with an offset of 400 and an attenuator of 200 moves
    /// a frequency from 400 Hz to 600 Hz and back. A graph updates a wired parameter every 32 frames, 0.67 ms at 48 kHz.
    /// </remarks>
    public sealed class DspControlEnvelope : DspEnvelope
    {
        public override string DisplayName => "Control Envelope";

        public override DspPortKind OutputKind => DspPortKind.Control;
    }
}
