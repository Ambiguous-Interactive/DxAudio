namespace WallstopStudios.DxAudio
{
    using System;
    using System.Globalization;

    /// <summary>Names one parameter of a graph: the node that holds it, its key and, in a chain, the effect.</summary>
    /// <remarks>
    /// <c>new("kick", "decay")</c> names a parameter of a source. In a chain, <c>new("tone", "gain", 1)</c> names the second effect, and
    /// <c>new("tone", "gain")</c> leaves the effect open: a change sets each effect that takes the key, and an edge needs exactly one that does. The text <c>1.gain</c>, which saved graphs hold, gives the same address as <c>new("tone", "gain", 1)</c>.
    /// To make or compare addresses allocates nothing.
    /// </remarks>
    public readonly struct DspParameterAddress : IEquatable<DspParameterAddress>
    {
        /// <summary>The node that holds the parameter.</summary>
        public DspNodePath Node { get; }

        /// <summary>The key of the parameter, such as <c>frequencyHz</c>.</summary>
        /// <remarks>When the address came from text such as <c>1.gain</c>, each read makes a string.</remarks>
        public string Key => _keyStart == 0 ? _text ?? string.Empty : _text.Substring(_keyStart);

        /// <summary>The position of the effect in its chain, from 0. Null for a source, or when the address does not name one effect.</summary>
        public int? EffectIndex => _hasEffect ? _effect : null;

        /// <summary>Whether the address names both a node and a key.</summary>
        internal bool IsComplete => !string.IsNullOrWhiteSpace(Node.Text) && !string.IsNullOrWhiteSpace(_text);

        /// <summary>The key as saved graphs hold it, with the effect in front. A source reads this text as its whole key.</summary>
        internal string KeyText => _hasEffect && _keyStart == 0 ? _effect.ToString(CultureInfo.InvariantCulture) + "." + _text : _text ?? string.Empty;

        // Whether the number in front of the key, if there is one, has no extra zero, so that the key and the effect give the same text again.
        private bool HasPlainNumber => _keyStart <= 2 || _text[0] != '0';

        // The text as given, so that an address from text such as "1.gain" makes no string. The key starts after the effect.
        private readonly string _text;
        private readonly int _keyStart;

        // Two fields and not an int?, which costs Unity's Mono more to compare.
        private readonly bool _hasEffect;
        private readonly int _effect;

        /// <summary>Names the parameter <paramref name="key"/> of <paramref name="node"/>.</summary>
        /// <param name="key">The key, which can start with the position of an effect, as in <c>1.gain</c>, when <paramref name="effectIndex"/> is null.</param>
        /// <param name="effectIndex">The position of one effect in a chain, from 0.</param>
        public DspParameterAddress(DspNodePath node, string key, int? effectIndex = null)
        {
            Node = node;
            _text = key;
            _keyStart = 0;
            _hasEffect = effectIndex.HasValue;
            _effect = effectIndex ?? 0;
            if (!_hasEffect && !string.IsNullOrEmpty(key) && '0' <= key[0] && key[0] <= '9')
            {
                (_hasEffect, _effect, _keyStart) = ReadEffect(key);
            }
        }

        private DspParameterAddress(DspNodePath node, int? effectIndex, string key)
        {
            Node = node;
            _text = key;
            _keyStart = 0;
            _hasEffect = effectIndex.HasValue;
            _effect = effectIndex ?? 0;
        }

        /// <summary>Reads the target of a saved edge, which holds the effect as a number and never in the key. Below 0, the edge names no effect.</summary>
        internal static DspParameterAddress OfEdge(string to, string parameterKey, int targetEffectIndex)
        {
            return new DspParameterAddress(to, targetEffectIndex < 0 ? null : targetEffectIndex, parameterKey);
        }

        // Called for text that starts with a digit.
        private static (bool hasEffect, int effect, int keyStart) ReadEffect(string text)
        {
            int effect = 0;
            int length = text.Length;
            for (int index = 0; index < length; ++index)
            {
                int digit = text[index] - '0';
                if (digit < 0 || 9 < digit)
                {
                    bool named = text[index] == '.' && !MemoryExtensions.IsWhiteSpace(text.AsSpan(index + 1));
                    return named ? (true, effect, index + 1) : (false, 0, 0);
                }

                if ((int.MaxValue - digit) / 10 < effect)
                {
                    break;
                }

                effect = (effect * 10) + digit;
            }

            return (false, 0, 0);
        }

        public bool Equals(DspParameterAddress other)
        {
            return Matches(other);
        }

        public override bool Equals(object obj)
        {
            return obj is DspParameterAddress other && Equals(other);
        }

        public override int GetHashCode()
        {
            DxAudioHashCode hash = new();
            hash.Add(Node.Text);
            hash.AddFrom(_text ?? string.Empty, _keyStart);
            hash.Add(_hasEffect ? _effect : -1);
            return hash.ToHashCode();
        }

        /// <summary>The address as text, such as <c>tone.1.gain</c>.</summary>
        public override string ToString()
        {
            return Node.Text + "." + KeyText;
        }

        /// <summary><see cref="Equals(DspParameterAddress)"/> without the copy, for a search on a live path.</summary>
        /// <remarks>Two addresses are equal when their text is. So <c>01.gain</c> is another address than <c>1.gain</c>, as a source can hold both keys.</remarks>
        internal bool Matches(in DspParameterAddress other)
        {
            if (_effect != other._effect || _hasEffect != other._hasEffect)
            {
                return false;
            }

            bool sameKey =
                _keyStart == other._keyStart
                    ? string.Equals(_text ?? string.Empty, other._text ?? string.Empty, StringComparison.Ordinal)
                    : HasPlainNumber && other.HasPlainNumber && MemoryExtensions.SequenceEqual(_text.AsSpan(_keyStart), other._text.AsSpan(other._keyStart));
            return sameKey && string.Equals(Node.Text, other.Node.Text, StringComparison.Ordinal);
        }

        /// <summary>Gives the key and the effect that an edge holds. <see cref="OfEdge"/> reads them back.</summary>
        /// <remarks>Text such as <c>01.gain</c> stays the whole key, because a source can hold it beside <c>1.gain</c>.</remarks>
        internal (string key, int targetEffectIndex) ToEdge()
        {
            return _hasEffect && HasPlainNumber ? (Key, _effect) : (_text ?? string.Empty, -1);
        }

        /// <summary>Whether <paramref name="chain"/> has the effect that the address names. An address that names no effect fits every chain.</summary>
        internal bool NamesEffectOf(DspChain chain)
        {
            return !_hasEffect || (0 <= _effect && _effect < chain.Count);
        }
    }
}
