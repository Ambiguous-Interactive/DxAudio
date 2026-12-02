namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>Probability evaluation mode used by <see cref="DspChance"/>.</summary>
    public enum DspChanceMode
    {
        [Obsolete("A chance node must declare its mode; Unknown is the value an unset field holds.", true)]
        Unknown = 0,

        /// <summary>Independent Bernoulli trials at the authored probability.</summary>
        Plain = 1,

        /// <summary>Chance rises by a fixed step after each consecutive miss, with an optional hard guarantee.</summary>
        Pity = 2,

        /// <summary>Pseudo-random distribution whose bisection-solved coefficient C matches mean attempts 1/p with shorter streaks.</summary>
        PseudoRandomDistribution = 3,
    }
}
