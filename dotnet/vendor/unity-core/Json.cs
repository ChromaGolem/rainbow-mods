using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace RainbowAnalyticsSDK.Core
{
    /// <summary>
    /// Small JSON writer and reader, so the package needs no other packages. Writes
    /// dictionaries, lists, strings, bools and numbers; reads objects into
    /// Dictionary&lt;string, object&gt;, arrays into List&lt;object&gt;, numbers into long or double.
    /// </summary>
    public static class Json
    {
        // ─── Writing ───────────────────────────────────────────────

        // One builder per thread, reused for every event instead of allocating a new one each time
        [ThreadStatic] private static StringBuilder _builder;
        [ThreadStatic] private static bool _builderInUse;
        private const int MaxKeptBuilderSize = 16 * 1024;

        public static string Write(object value)
        {
            // A nested Write (a value whose ToString writes JSON) gets a builder of its own
            if (_builderInUse)
            {
                var own = new StringBuilder(256);
                WriteValue(own, value);
                return own.ToString();
            }
            var sb = _builder ?? (_builder = new StringBuilder(1024));
            _builderInUse = true;
            try
            {
                sb.Length = 0;
                WriteValue(sb, value);
                return sb.ToString();
            }
            finally
            {
                _builderInUse = false;
                if (sb.Capacity > MaxKeptBuilderSize) _builder = null;   // one huge event shouldn't pin its buffer forever
            }
        }

        private static void WriteValue(StringBuilder sb, object value)
        {
            if (value == null) sb.Append("null");
            else if (value is string s) WriteString(sb, s);
            else if (value is bool b) sb.Append(b ? "true" : "false");
            else if (value is double d) WriteDouble(sb, d);
            else if (value is float f) WriteDouble(sb, f);
            else if (value is int || value is long || value is short || value is byte || value is uint || value is ulong || value is decimal)
                sb.Append(Convert.ToString(value, CultureInfo.InvariantCulture));
            else if (value is IDictionary<string, object> dict) WriteObject(sb, dict);
            else if (value is IDictionary legacy) WriteLegacyObject(sb, legacy);
            else if (value is IEnumerable list) WriteArray(sb, list);
            else WriteString(sb, Convert.ToString(value, CultureInfo.InvariantCulture));
        }

        private static void WriteDouble(StringBuilder sb, double d)
        {
            // JSON has no NaN or Infinity
            if (double.IsNaN(d) || double.IsInfinity(d)) { sb.Append('0'); return; }
            sb.Append(d.ToString("R", CultureInfo.InvariantCulture));
        }

        private static void WriteObject(StringBuilder sb, IDictionary<string, object> obj)
        {
            sb.Append('{');
            bool first = true;
            foreach (var pair in obj)
            {
                if (pair.Value == null) continue;
                if (!first) sb.Append(',');
                first = false;
                WriteString(sb, pair.Key);
                sb.Append(':');
                WriteValue(sb, pair.Value);
            }
            sb.Append('}');
        }

        private static void WriteLegacyObject(StringBuilder sb, IDictionary obj)
        {
            sb.Append('{');
            bool first = true;
            foreach (DictionaryEntry pair in obj)
            {
                if (pair.Value == null) continue;
                if (!first) sb.Append(',');
                first = false;
                WriteString(sb, Convert.ToString(pair.Key, CultureInfo.InvariantCulture));
                sb.Append(':');
                WriteValue(sb, pair.Value);
            }
            sb.Append('}');
        }

        private static void WriteArray(StringBuilder sb, IEnumerable list)
        {
            sb.Append('[');
            bool first = true;
            foreach (var item in list)
            {
                if (!first) sb.Append(',');
                first = false;
                WriteValue(sb, item);
            }
            sb.Append(']');
        }

        private static void WriteString(StringBuilder sb, string s)
        {
            sb.Append('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }

        // ─── Reading ───────────────────────────────────────────────

        /// <summary>Parses JSON text. Returns null for empty or invalid input instead of throwing.</summary>
        public static object Read(string text)
        {
            if (string.IsNullOrEmpty(text)) return null;
            try
            {
                var reader = new Reader(text);
                object value = reader.ReadValue();
                reader.SkipWhitespace();
                return reader.AtEnd ? value : null;
            }
            catch (FormatException)
            {
                return null;
            }
        }

        private sealed class Reader
        {
            private readonly string _s;
            private int _i;

            public Reader(string s) { _s = s; }

            public bool AtEnd => _i >= _s.Length;

            public void SkipWhitespace()
            {
                while (_i < _s.Length && char.IsWhiteSpace(_s[_i])) _i++;
            }

            private char Peek()
            {
                if (_i >= _s.Length) throw new FormatException("Unexpected end of JSON");
                return _s[_i];
            }

            private void Expect(char c)
            {
                if (Peek() != c) throw new FormatException("Expected '" + c + "'");
                _i++;
            }

            public object ReadValue()
            {
                SkipWhitespace();
                char c = Peek();
                switch (c)
                {
                    case '{': return ReadObject();
                    case '[': return ReadArray();
                    case '"': return ReadString();
                    case 't': ReadWord("true"); return true;
                    case 'f': ReadWord("false"); return false;
                    case 'n': ReadWord("null"); return null;
                    default:
                        if (c == '-' || (c >= '0' && c <= '9')) return ReadNumber();
                        throw new FormatException("Unexpected character");
                }
            }

            private void ReadWord(string word)
            {
                if (string.CompareOrdinal(_s, _i, word, 0, word.Length) != 0) throw new FormatException("Bad literal");
                _i += word.Length;
            }

            private Dictionary<string, object> ReadObject()
            {
                var obj = new Dictionary<string, object>();
                Expect('{');
                SkipWhitespace();
                if (Peek() == '}') { _i++; return obj; }
                while (true)
                {
                    SkipWhitespace();
                    string key = ReadString();
                    SkipWhitespace();
                    Expect(':');
                    obj[key] = ReadValue();
                    SkipWhitespace();
                    if (Peek() == ',') { _i++; continue; }
                    Expect('}');
                    return obj;
                }
            }

            private List<object> ReadArray()
            {
                var list = new List<object>();
                Expect('[');
                SkipWhitespace();
                if (Peek() == ']') { _i++; return list; }
                while (true)
                {
                    list.Add(ReadValue());
                    SkipWhitespace();
                    if (Peek() == ',') { _i++; continue; }
                    Expect(']');
                    return list;
                }
            }

            private string ReadString()
            {
                Expect('"');
                var sb = new StringBuilder();
                while (true)
                {
                    char c = Peek();
                    _i++;
                    if (c == '"') return sb.ToString();
                    if (c != '\\') { sb.Append(c); continue; }

                    char esc = Peek();
                    _i++;
                    switch (esc)
                    {
                        case '"': sb.Append('"'); break;
                        case '\\': sb.Append('\\'); break;
                        case '/': sb.Append('/'); break;
                        case 'b': sb.Append('\b'); break;
                        case 'f': sb.Append('\f'); break;
                        case 'n': sb.Append('\n'); break;
                        case 'r': sb.Append('\r'); break;
                        case 't': sb.Append('\t'); break;
                        case 'u':
                            if (_i + 4 > _s.Length) throw new FormatException("Bad escape");
                            sb.Append((char)int.Parse(_s.Substring(_i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                            _i += 4;
                            break;
                        default: throw new FormatException("Bad escape");
                    }
                }
            }

            private object ReadNumber()
            {
                int start = _i;
                bool isFloat = false;
                while (_i < _s.Length)
                {
                    char c = _s[_i];
                    if (c >= '0' && c <= '9' || c == '-' || c == '+') { _i++; continue; }
                    if (c == '.' || c == 'e' || c == 'E') { isFloat = true; _i++; continue; }
                    break;
                }
                string token = _s.Substring(start, _i - start);
                if (!isFloat && long.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out long l)) return l;
                if (double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out double d)) return d;
                throw new FormatException("Bad number");
            }
        }
    }
}
