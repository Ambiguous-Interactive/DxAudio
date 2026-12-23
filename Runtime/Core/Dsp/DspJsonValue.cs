namespace WallstopStudios.DxAudio
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;

    /// <summary>Minimal, strict RFC 8259 JSON value, parser, and canonical formatter for engine-free graph interchange.</summary>
    internal sealed class DspJsonValue
    {
        private const int MaximumParseDepth = 64;
        private const int KindNull = 0;
        private const int KindBool = 1;
        private const int KindNumber = 2;
        private const int KindString = 3;
        private const int KindArray = 4;
        private const int KindObject = 5;

        internal bool IsNull => _kind == KindNull;
        internal bool IsBool => _kind == KindBool;
        internal bool IsNumber => _kind == KindNumber;
        internal bool IsString => _kind == KindString;
        internal bool IsArray => _kind == KindArray;
        internal bool IsObject => _kind == KindObject;

        internal bool BoolValue => _boolValue;
        internal double NumberValue => _numberValue;
        internal string StringValue => _stringValue;

        /// <summary>The enum that <see cref="FromEnum{TEnum}"/> took this name from, or null for any other value.</summary>
        internal Type EnumType => _enumType;
        internal List<DspJsonValue> ArrayItems => _array;
        internal List<KeyValuePair<string, DspJsonValue>> ObjectEntries => _object;

        private readonly int _kind;
        private readonly bool _boolValue;
        private readonly double _numberValue;
        private readonly bool _isIntegerNumber;
        private readonly long _integerValue;
        private readonly bool _isSingleFloat;
        private readonly float _singleValue;
        private readonly string _stringValue;
        private readonly Type _enumType;
        private readonly List<DspJsonValue> _array;
        private readonly List<KeyValuePair<string, DspJsonValue>> _object;

        private DspJsonValue(int kind)
        {
            _kind = kind;
        }

        private DspJsonValue(bool value)
        {
            _kind = KindBool;
            _boolValue = value;
        }

        private DspJsonValue(long value)
        {
            _kind = KindNumber;
            _isIntegerNumber = true;
            _integerValue = value;
            _numberValue = value;
        }

        private DspJsonValue(float value)
        {
            _kind = KindNumber;
            _isSingleFloat = true;
            _singleValue = value;
            _numberValue = value;
        }

        private DspJsonValue(double value, bool isInteger, long integerValue)
        {
            _kind = KindNumber;
            _numberValue = value;
            _isIntegerNumber = isInteger;
            _integerValue = integerValue;
        }

        private DspJsonValue(string value, Type enumType)
        {
            _kind = KindString;
            _stringValue = value ?? string.Empty;
            _enumType = enumType;
        }

        private DspJsonValue(List<DspJsonValue> array)
        {
            _kind = KindArray;
            _array = array;
        }

        private DspJsonValue(List<KeyValuePair<string, DspJsonValue>> entries)
        {
            _kind = KindObject;
            _object = entries;
        }

        internal static DspJsonValue Null()
        {
            return new DspJsonValue(KindNull);
        }

        internal static DspJsonValue FromBool(bool value)
        {
            return new DspJsonValue(value);
        }

        internal static DspJsonValue FromInt(int value)
        {
            return new DspJsonValue((long)value);
        }

        internal static DspJsonValue FromFloat(float value)
        {
            return new DspJsonValue(value);
        }

        internal static DspJsonValue FromString(string value)
        {
            return new DspJsonValue(value, null);
        }

        internal static DspJsonValue FromEnum<TEnum>(TEnum value)
            where TEnum : struct, Enum
        {
            return new DspJsonValue(value.ToString(), typeof(TEnum));
        }

        internal static DspJsonValue Array()
        {
            return new DspJsonValue(new List<DspJsonValue>());
        }

        internal static DspJsonValue Object()
        {
            return new DspJsonValue(new List<KeyValuePair<string, DspJsonValue>>());
        }

        internal static bool TryParse(string text, out DspJsonValue root, out string error)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                root = null;
                error = "JSON document is empty.";
                return false;
            }

            Parser parser = new(text);
            if (!parser.TryParseRoot(out DspJsonValue parsed, out string parseError))
            {
                root = null;
                error = parseError;
                return false;
            }

            root = parsed;
            error = string.Empty;
            return true;
        }

        private static void AppendIndent(StringBuilder builder, int spaces)
        {
            for (int index = 0; index < spaces; ++index)
            {
                builder.Append(' ');
            }
        }

        private static void WriteEscapedString(StringBuilder builder, string value)
        {
            builder.Append('"');
            if (!string.IsNullOrEmpty(value))
            {
                int length = value.Length;
                for (int index = 0; index < length; ++index)
                {
                    char ch = value[index];
                    switch (ch)
                    {
                        case '"':
                            builder.Append("\\\"");
                            break;
                        case '\\':
                            builder.Append("\\\\");
                            break;
                        case '\b':
                            builder.Append("\\b");
                            break;
                        case '\f':
                            builder.Append("\\f");
                            break;
                        case '\n':
                            builder.Append("\\n");
                            break;
                        case '\r':
                            builder.Append("\\r");
                            break;
                        case '\t':
                            builder.Append("\\t");
                            break;
                        default:
                            if (ch < 0x20)
                            {
                                builder.Append("\\u");
                                builder.Append(((int)ch).ToString("x4", CultureInfo.InvariantCulture));
                            }
                            else
                            {
                                builder.Append(ch);
                            }

                            break;
                    }
                }
            }

            builder.Append('"');
        }

        internal void Add(DspJsonValue item)
        {
            _array.Add(item ?? Null());
        }

        internal void Set(string key, DspJsonValue value)
        {
            string normalized = key ?? string.Empty;
            DspJsonValue item = value ?? Null();
            for (int index = 0; index < _object.Count; ++index)
            {
                if (string.Equals(_object[index].Key, normalized, StringComparison.Ordinal))
                {
                    _object[index] = new KeyValuePair<string, DspJsonValue>(normalized, item);
                    return;
                }
            }

            _object.Add(new KeyValuePair<string, DspJsonValue>(normalized, item));
        }

        internal bool TryGetProperty(string key, out DspJsonValue value)
        {
            if (_object != null)
            {
                foreach (KeyValuePair<string, DspJsonValue> entry in _object)
                {
                    if (string.Equals(entry.Key, key, StringComparison.Ordinal))
                    {
                        value = entry.Value;
                        return true;
                    }
                }
            }

            value = null;
            return false;
        }

        internal bool TryGetInt32(out int value)
        {
            if (_kind != KindNumber)
            {
                value = 0;
                return false;
            }

            if (_isIntegerNumber)
            {
                if (int.MinValue <= _integerValue && _integerValue <= int.MaxValue)
                {
                    value = (int)_integerValue;
                    return true;
                }

                value = 0;
                return false;
            }

            if (AudioMath.IsFinite(_numberValue) && Math.Floor(_numberValue) == _numberValue && int.MinValue <= _numberValue && _numberValue <= int.MaxValue)
            {
                value = (int)_numberValue;
                return true;
            }

            value = 0;
            return false;
        }

        internal bool TryGetSingle(out float value)
        {
            if (_kind != KindNumber)
            {
                value = 0f;
                return false;
            }

            float converted = _isSingleFloat ? _singleValue : (float)_numberValue;
            if (!AudioMath.IsFinite(converted))
            {
                value = 0f;
                return false;
            }

            value = converted;
            return true;
        }

        internal string ToFormattedJson()
        {
            StringBuilder builder = new();
            WriteValue(builder, 0);
            builder.Append('\n');
            return builder.ToString();
        }

        private void WriteValue(StringBuilder builder, int indent)
        {
            switch (_kind)
            {
                case KindNull:
                    builder.Append("null");
                    return;
                case KindBool:
                    builder.Append(_boolValue ? "true" : "false");
                    return;
                case KindNumber:
                    WriteNumber(builder);
                    return;
                case KindString:
                    WriteEscapedString(builder, _stringValue);
                    return;
                case KindArray:
                    WriteArray(builder, indent);
                    return;
                case KindObject:
                    WriteObject(builder, indent);
                    return;
                default:
                    builder.Append("null");
                    return;
            }
        }

        private void WriteNumber(StringBuilder builder)
        {
            if (_isIntegerNumber)
            {
                builder.Append(_integerValue.ToString(CultureInfo.InvariantCulture));
                return;
            }

            if (_isSingleFloat)
            {
                float safe = AudioMath.IsFinite(_singleValue) ? _singleValue : 0f;
                builder.Append(safe.ToString("G9", CultureInfo.InvariantCulture));
                return;
            }

            double safeDouble = AudioMath.IsFinite(_numberValue) ? _numberValue : 0d;
            builder.Append(safeDouble.ToString("G17", CultureInfo.InvariantCulture));
        }

        private void WriteArray(StringBuilder builder, int indent)
        {
            if (_array.Count == 0)
            {
                builder.Append("[]");
                return;
            }

            bool allPrimitives = true;
            foreach (DspJsonValue item in _array)
            {
                int itemKind = item._kind;
                if (itemKind == KindArray || itemKind == KindObject)
                {
                    allPrimitives = false;
                    break;
                }
            }

            if (allPrimitives && _array.Count <= 16)
            {
                builder.Append('[');
                for (int index = 0; index < _array.Count; ++index)
                {
                    if (0 < index)
                    {
                        builder.Append(", ");
                    }

                    _array[index].WriteValue(builder, indent);
                }

                builder.Append(']');
                return;
            }

            builder.Append("[\n");
            int nextIndent = indent + 2;
            for (int index = 0; index < _array.Count; ++index)
            {
                if (0 < index)
                {
                    builder.Append(",\n");
                }

                AppendIndent(builder, nextIndent);
                _array[index].WriteValue(builder, nextIndent);
            }

            builder.Append('\n');
            AppendIndent(builder, indent);
            builder.Append(']');
        }

        private void WriteObject(StringBuilder builder, int indent)
        {
            if (_object.Count == 0)
            {
                builder.Append("{}");
                return;
            }

            builder.Append("{\n");
            int nextIndent = indent + 2;
            for (int index = 0; index < _object.Count; ++index)
            {
                if (0 < index)
                {
                    builder.Append(",\n");
                }

                AppendIndent(builder, nextIndent);
                WriteEscapedString(builder, _object[index].Key);
                builder.Append(": ");
                _object[index].Value.WriteValue(builder, nextIndent);
            }

            builder.Append('\n');
            AppendIndent(builder, indent);
            builder.Append('}');
        }

        private struct Parser
        {
            private readonly string _text;
            private int _index;
            private int _line;
            private int _column;
            private int _depth;

            internal Parser(string text)
            {
                _text = text;
                _index = 0;
                _line = 1;
                _column = 1;
                _depth = 0;
            }

            internal bool TryParseRoot(out DspJsonValue root, out string error)
            {
                SkipWhitespace();
                if (!TryParseValue(out DspJsonValue value, out string valueError))
                {
                    root = null;
                    error = valueError;
                    return false;
                }

                SkipWhitespace();
                if (_index < _text.Length)
                {
                    root = null;
                    error = FormatError($"Unexpected trailing character '{_text[_index]}'.");
                    return false;
                }

                root = value;
                error = string.Empty;
                return true;
            }

            private bool TryParseValue(out DspJsonValue value, out string error)
            {
                SkipWhitespace();
                if (_text.Length <= _index)
                {
                    value = null;
                    error = FormatError("Unexpected end of JSON input.");
                    return false;
                }

                char ch = _text[_index];
                if (ch == '{')
                {
                    return TryParseObject(out value, out error);
                }

                if (ch == '[')
                {
                    return TryParseArray(out value, out error);
                }

                if (ch == '"')
                {
                    if (!TryParseString(out string str, out string strError))
                    {
                        value = null;
                        error = strError;
                        return false;
                    }

                    value = FromString(str);
                    error = string.Empty;
                    return true;
                }

                if (ch == 't')
                {
                    return TryParseLiteral("true", FromBool(true), out value, out error);
                }

                if (ch == 'f')
                {
                    return TryParseLiteral("false", FromBool(false), out value, out error);
                }

                if (ch == 'n')
                {
                    return TryParseLiteral("null", Null(), out value, out error);
                }

                if (ch == '-' || ('0' <= ch && ch <= '9'))
                {
                    return TryParseNumber(out value, out error);
                }

                value = null;
                error = FormatError($"Unexpected token starting with '{ch}'.");
                return false;
            }

            private bool TryParseObject(out DspJsonValue value, out string error)
            {
                if (MaximumParseDepth <= _depth)
                {
                    value = null;
                    error = FormatError($"JSON nesting depth exceeds {MaximumParseDepth}.");
                    return false;
                }

                ++_depth;
                Advance(); // '{'
                SkipWhitespace();

                List<KeyValuePair<string, DspJsonValue>> entries = new();
                HashSet<string> keys = new(StringComparer.Ordinal);

                if (_index < _text.Length && _text[_index] == '}')
                {
                    Advance();
                    --_depth;
                    value = new DspJsonValue(entries);
                    error = string.Empty;
                    return true;
                }

                while (true)
                {
                    SkipWhitespace();
                    if (_text.Length <= _index || _text[_index] != '"')
                    {
                        --_depth;
                        value = null;
                        error = FormatError("Expected string property name in JSON object.");
                        return false;
                    }

                    if (!TryParseString(out string key, out string keyError))
                    {
                        --_depth;
                        value = null;
                        error = keyError;
                        return false;
                    }

                    if (!keys.Add(key))
                    {
                        --_depth;
                        value = null;
                        error = FormatError($"Duplicate property \"{key}\" in JSON object.");
                        return false;
                    }

                    SkipWhitespace();
                    if (_text.Length <= _index || _text[_index] != ':')
                    {
                        --_depth;
                        value = null;
                        error = FormatError($"Expected ':' after property \"{key}\".");
                        return false;
                    }

                    Advance(); // ':'
                    if (!TryParseValue(out DspJsonValue propValue, out string propError))
                    {
                        --_depth;
                        value = null;
                        error = propError;
                        return false;
                    }

                    entries.Add(new KeyValuePair<string, DspJsonValue>(key, propValue));
                    SkipWhitespace();
                    if (_text.Length <= _index)
                    {
                        --_depth;
                        value = null;
                        error = FormatError("Unterminated JSON object.");
                        return false;
                    }

                    char next = _text[_index];
                    if (next == '}')
                    {
                        Advance();
                        --_depth;
                        value = new DspJsonValue(entries);
                        error = string.Empty;
                        return true;
                    }

                    if (next != ',')
                    {
                        --_depth;
                        value = null;
                        error = FormatError($"Expected ',' or '}}' in JSON object, found '{next}'.");
                        return false;
                    }

                    Advance(); // ','
                }
            }

            private bool TryParseArray(out DspJsonValue value, out string error)
            {
                if (MaximumParseDepth <= _depth)
                {
                    value = null;
                    error = FormatError($"JSON nesting depth exceeds {MaximumParseDepth}.");
                    return false;
                }

                ++_depth;
                Advance(); // '['
                SkipWhitespace();

                List<DspJsonValue> items = new();
                if (_index < _text.Length && _text[_index] == ']')
                {
                    Advance();
                    --_depth;
                    value = new DspJsonValue(items);
                    error = string.Empty;
                    return true;
                }

                while (true)
                {
                    if (!TryParseValue(out DspJsonValue item, out string itemError))
                    {
                        --_depth;
                        value = null;
                        error = itemError;
                        return false;
                    }

                    items.Add(item);
                    SkipWhitespace();
                    if (_text.Length <= _index)
                    {
                        --_depth;
                        value = null;
                        error = FormatError("Unterminated JSON array.");
                        return false;
                    }

                    char next = _text[_index];
                    if (next == ']')
                    {
                        Advance();
                        --_depth;
                        value = new DspJsonValue(items);
                        error = string.Empty;
                        return true;
                    }

                    if (next != ',')
                    {
                        --_depth;
                        value = null;
                        error = FormatError($"Expected ',' or ']' in JSON array, found '{next}'.");
                        return false;
                    }

                    Advance(); // ','
                }
            }

            private bool TryParseString(out string value, out string error)
            {
                Advance(); // '"'
                StringBuilder builder = new();

                while (_index < _text.Length)
                {
                    char ch = _text[_index];
                    if (ch == '"')
                    {
                        Advance();
                        value = builder.ToString();
                        error = string.Empty;
                        return true;
                    }

                    if (ch < 0x20)
                    {
                        value = null;
                        error = FormatError("Unescaped control character in JSON string.");
                        return false;
                    }

                    if (ch == '\\')
                    {
                        Advance();
                        if (_text.Length <= _index)
                        {
                            value = null;
                            error = FormatError("Unterminated escape sequence in JSON string.");
                            return false;
                        }

                        char escaped = _text[_index];
                        Advance();
                        switch (escaped)
                        {
                            case '"':
                                builder.Append('"');
                                break;
                            case '\\':
                                builder.Append('\\');
                                break;
                            case '/':
                                builder.Append('/');
                                break;
                            case 'b':
                                builder.Append('\b');
                                break;
                            case 'f':
                                builder.Append('\f');
                                break;
                            case 'n':
                                builder.Append('\n');
                                break;
                            case 'r':
                                builder.Append('\r');
                                break;
                            case 't':
                                builder.Append('\t');
                                break;
                            case 'u':
                                if (!TryParseHex4(out int codeUnit, out string hexError))
                                {
                                    value = null;
                                    error = hexError;
                                    return false;
                                }

                                builder.Append((char)codeUnit);
                                break;
                            default:
                                value = null;
                                error = FormatError($"Invalid escape sequence '\\{escaped}'.");
                                return false;
                        }
                    }
                    else
                    {
                        builder.Append(ch);
                        Advance();
                    }
                }

                value = null;
                error = FormatError("Unterminated JSON string.");
                return false;
            }

            private bool TryParseHex4(out int value, out string error)
            {
                if (_text.Length < _index + 4)
                {
                    value = 0;
                    error = FormatError("Incomplete \\uXXXX escape sequence.");
                    return false;
                }

                int result = 0;
                for (int i = 0; i < 4; ++i)
                {
                    char ch = _text[_index];
                    int nibble;
                    if ('0' <= ch && ch <= '9')
                    {
                        nibble = ch - '0';
                    }
                    else if ('a' <= ch && ch <= 'f')
                    {
                        nibble = 10 + (ch - 'a');
                    }
                    else if ('A' <= ch && ch <= 'F')
                    {
                        nibble = 10 + (ch - 'A');
                    }
                    else
                    {
                        value = 0;
                        error = FormatError($"Invalid hex digit '{ch}' in \\uXXXX escape.");
                        return false;
                    }

                    result = (result << 4) | nibble;
                    Advance();
                }

                value = result;
                error = string.Empty;
                return true;
            }

            private bool TryParseLiteral(string literal, DspJsonValue result, out DspJsonValue value, out string error)
            {
                int literalLength = literal.Length;
                if (_text.Length < _index + literalLength)
                {
                    value = null;
                    error = FormatError($"Expected '{literal}'.");
                    return false;
                }

                for (int i = 0; i < literalLength; ++i)
                {
                    if (_text[_index + i] != literal[i])
                    {
                        value = null;
                        error = FormatError($"Expected '{literal}'.");
                        return false;
                    }
                }

                for (int i = 0; i < literalLength; ++i)
                {
                    Advance();
                }

                value = result;
                error = string.Empty;
                return true;
            }

            private bool TryParseNumber(out DspJsonValue value, out string error)
            {
                int start = _index;
                if (_text[_index] == '-')
                {
                    Advance();
                }

                if (_text.Length <= _index || _text[_index] < '0' || '9' < _text[_index])
                {
                    value = null;
                    error = FormatError("Expected digit in JSON number.");
                    return false;
                }

                if (_text[_index] == '0')
                {
                    Advance();
                }
                else
                {
                    while (_index < _text.Length && '0' <= _text[_index] && _text[_index] <= '9')
                    {
                        Advance();
                    }
                }

                bool hasFractionOrExponent = false;
                if (_index < _text.Length && _text[_index] == '.')
                {
                    hasFractionOrExponent = true;
                    Advance();
                    if (_text.Length <= _index || _text[_index] < '0' || '9' < _text[_index])
                    {
                        value = null;
                        error = FormatError("Expected digit after decimal point in JSON number.");
                        return false;
                    }

                    while (_index < _text.Length && '0' <= _text[_index] && _text[_index] <= '9')
                    {
                        Advance();
                    }
                }

                if (_index < _text.Length && (_text[_index] == 'e' || _text[_index] == 'E'))
                {
                    hasFractionOrExponent = true;
                    Advance();
                    if (_index < _text.Length && (_text[_index] == '+' || _text[_index] == '-'))
                    {
                        Advance();
                    }

                    if (_text.Length <= _index || _text[_index] < '0' || '9' < _text[_index])
                    {
                        value = null;
                        error = FormatError("Expected digit in JSON number exponent.");
                        return false;
                    }

                    while (_index < _text.Length && '0' <= _text[_index] && _text[_index] <= '9')
                    {
                        Advance();
                    }
                }

                string slice = _text.Substring(start, _index - start);
                if (!hasFractionOrExponent && long.TryParse(slice, NumberStyles.Integer, CultureInfo.InvariantCulture, out long intValue))
                {
                    value = new DspJsonValue((double)intValue, true, intValue);
                    error = string.Empty;
                    return true;
                }

                if (double.TryParse(slice, NumberStyles.Float, CultureInfo.InvariantCulture, out double doubleValue) && AudioMath.IsFinite(doubleValue))
                {
                    value = new DspJsonValue(doubleValue, false, 0L);
                    error = string.Empty;
                    return true;
                }

                value = null;
                error = FormatError($"Invalid or non-finite JSON number \"{slice}\".");
                return false;
            }

            private void SkipWhitespace()
            {
                while (_index < _text.Length)
                {
                    char ch = _text[_index];
                    if (ch == ' ' || ch == '\t' || ch == '\r' || ch == '\n')
                    {
                        Advance();
                    }
                    else
                    {
                        break;
                    }
                }
            }

            private void Advance()
            {
                if (_text[_index] == '\n')
                {
                    ++_line;
                    _column = 1;
                }
                else
                {
                    ++_column;
                }

                ++_index;
            }

            private string FormatError(string message)
            {
                return $"JSON syntax error at line {_line}, column {_column}: {message}";
            }
        }
    }
}
