namespace WallstopStudios.DxAudio
{
    using UnityEngine;

    /// <summary>One authored signal generator, stored as an asset so a <see cref="DspGraphAsset"/> can root synthesis in data.</summary>
    /// <remarks>
    /// Mirrors <see cref="DspEffectAsset"/>: this asset holds parameters only, and every graph built from it creates
    /// its own <see cref="DspSource"/> instance so oscillator phase, resonator state, and RNG streams are never shared.
    /// </remarks>
    public abstract class DspSourceAsset : ScriptableObject
    {
        /// <summary>Why <see cref="CreateSource"/> returns <see langword="null"/>, as one sentence, or empty when it creates a source.</summary>
        /// <remarks>
        /// A graph that holds this asset adds the sentence to its own problem, so name the setting to change. Override this
        /// together with <see cref="CreateSource"/> when some settings cannot play.
        /// </remarks>
        public virtual string Problem => string.Empty;

        /// <summary>The settings this source holds, as one line an inspector shows.</summary>
        public abstract string Describe();

        /// <summary>Builds a source carrying this asset's settings, ready for <see cref="DspSource.TryPrepare"/>, or returns <see langword="null"/> when they cannot play.</summary>
        public abstract DspSource CreateSource();
    }
}
