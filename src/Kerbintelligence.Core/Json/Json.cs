using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Kerbintelligence.Core.Json
{
    public enum JsonType { Null, Bool, Number, String, Array, Object }

    /// <summary>
    /// Minimal JSON value. Deliberately self-contained so the mod does not ship Newtonsoft.Json
    /// (several KSP mods ship their own copy and version conflicts are common).
    /// </summary>
    public sealed class JsonValue
    {
        public static readonly JsonValue Null = new JsonValue(JsonType.Null);

        public JsonType Type { get; private set; }
        private bool _bool;
        private double _number;
        private string _string;
        private List<JsonValue> _array;
        private List<KeyValuePair<string, JsonValue>> _object;

        private JsonValue(JsonType type) { Type = type; }

        public static JsonValue From(string s) { return s == null ? Null : new JsonValue(JsonType.String) { _string = s }; }
        public static JsonValue From(double d) { return new JsonValue(JsonType.Number) { _number = d }; }
        public static JsonValue From(bool b) { return new JsonValue(JsonType.Bool) { _bool = b }; }
        public static JsonValue NewArray() { return new JsonValue(JsonType.Array) { _array = new List<JsonValue>() }; }
        public static JsonValue NewObject() { return new JsonValue(JsonType.Object) { _object = new List<KeyValuePair<string, JsonValue>>() }; }

        public bool IsNull { get { return Type == JsonType.Null; } }
        public bool IsObject { get { return Type == JsonType.Object; } }
        public bool IsArray { get { return Type == JsonType.Array; } }
        public bool IsString { get { return Type == JsonType.String; } }

        public JsonValue this[string key]
        {
            get
            {
                if (Type != JsonType.Object) return Null;
                for (int i = 0; i < _object.Count; i++)
                    if (_object[i].Key == key) return _object[i].Value ?? Null;
                return Null;
            }
        }

        public JsonValue this[int index]
        {
            get
            {
                if (Type != JsonType.Array || index < 0 || index >= _array.Count) return Null;
                return _array[index] ?? Null;
            }
        }

        public int Count
        {
            get
            {
                if (Type == JsonType.Array) return _array.Count;
                if (Type == JsonType.Object) return _object.Count;
                return 0;
            }
        }

        public IEnumerable<JsonValue> Items
        {
            get { if (Type == JsonType.Array) foreach (var v in _array) yield return v; }
        }

        public IEnumerable<KeyValuePair<string, JsonValue>> Properties
        {
            get { if (Type == JsonType.Object) foreach (var kv in _object) yield return kv; }
        }

        public bool Has(string key)
        {
            if (Type != JsonType.Object) return false;
            foreach (var kv in _object) if (kv.Key == key) return true;
            return false;
        }

        /// <summary>String value; numbers and bools are converted. Null/objects return null.</summary>
        public string AsString
        {
            get
            {
                switch (Type)
                {
                    case JsonType.String: return _string;
                    case JsonType.Number: return _number.ToString("R", CultureInfo.InvariantCulture);
                    case JsonType.Bool: return _bool ? "true" : "false";
                    default: return null;
                }
            }
        }

        public double AsNumber(double fallback = 0)
        {
            if (Type == JsonType.Number) return _number;
            double d;
            if (Type == JsonType.String && double.TryParse(_string, NumberStyles.Float, CultureInfo.InvariantCulture, out d)) return d;
            return fallback;
        }

        public bool AsBool(bool fallback = false)
        {
            if (Type == JsonType.Bool) return _bool;
            return fallback;
        }

        // --- building ---
        public JsonValue Set(string key, JsonValue value)
        {
            if (Type != JsonType.Object) throw new InvalidOperationException("Not an object");
            for (int i = 0; i < _object.Count; i++)
                if (_object[i].Key == key) { _object[i] = new KeyValuePair<string, JsonValue>(key, value ?? Null); return this; }
            _object.Add(new KeyValuePair<string, JsonValue>(key, value ?? Null));
            return this;
        }
        public JsonValue Set(string key, string value) { return Set(key, From(value)); }
        public JsonValue Set(string key, double value) { return Set(key, From(value)); }
        public JsonValue Set(string key, bool value) { return Set(key, From(value)); }

        public JsonValue Add(JsonValue value)
        {
            if (Type != JsonType.Array) throw new InvalidOperationException("Not an array");
            _array.Add(value ?? Null);
            return this;
        }

        public override string ToString() { return JsonWriter.Write(this); }
    }

    public sealed class JsonParseException : Exception
    {
        public int Position { get; private set; }
        public JsonParseException(string message, int position) : base(message + " at position " + position) { Position = position; }
    }

    public static class JsonParser
    {
        public static JsonValue Parse(string text)
        {
            if (text == null) throw new JsonParseException("Input is null", 0);
            int pos = 0;
            SkipWs(text, ref pos);
            var v = ParseValue(text, ref pos, 0);
            SkipWs(text, ref pos);
            if (pos != text.Length) throw new JsonParseException("Unexpected trailing characters", pos);
            return v;
        }

        public static bool TryParse(string text, out JsonValue value, out string error)
        {
            try { value = Parse(text); error = null; return true; }
            catch (JsonParseException e) { value = JsonValue.Null; error = e.Message; return false; }
        }

        private static void SkipWs(string s, ref int p)
        {
            while (p < s.Length && (s[p] == ' ' || s[p] == '\t' || s[p] == '\n' || s[p] == '\r' || s[p] == '\uFEFF')) p++;
        }

        private static JsonValue ParseValue(string s, ref int p, int depth)
        {
            if (depth > 256) throw new JsonParseException("Nesting too deep", p);
            if (p >= s.Length) throw new JsonParseException("Unexpected end of input", p);
            char c = s[p];
            switch (c)
            {
                case '{': return ParseObject(s, ref p, depth);
                case '[': return ParseArray(s, ref p, depth);
                case '"': return JsonValue.From(ParseString(s, ref p));
                case 't': Expect(s, ref p, "true"); return JsonValue.From(true);
                case 'f': Expect(s, ref p, "false"); return JsonValue.From(false);
                case 'n': Expect(s, ref p, "null"); return JsonValue.Null;
                default:
                    if (c == '-' || (c >= '0' && c <= '9')) return ParseNumber(s, ref p);
                    throw new JsonParseException("Unexpected character '" + c + "'", p);
            }
        }

        private static void Expect(string s, ref int p, string word)
        {
            if (string.CompareOrdinal(s, p, word, 0, word.Length) != 0) throw new JsonParseException("Expected '" + word + "'", p);
            p += word.Length;
        }

        private static JsonValue ParseObject(string s, ref int p, int depth)
        {
            var obj = JsonValue.NewObject();
            p++;
            SkipWs(s, ref p);
            if (p < s.Length && s[p] == '}') { p++; return obj; }
            while (true)
            {
                SkipWs(s, ref p);
                if (p >= s.Length || s[p] != '"') throw new JsonParseException("Expected property name", p);
                string key = ParseString(s, ref p);
                SkipWs(s, ref p);
                if (p >= s.Length || s[p] != ':') throw new JsonParseException("Expected ':'", p);
                p++;
                SkipWs(s, ref p);
                obj.Set(key, ParseValue(s, ref p, depth + 1));
                SkipWs(s, ref p);
                if (p >= s.Length) throw new JsonParseException("Unterminated object", p);
                if (s[p] == ',') { p++; continue; }
                if (s[p] == '}') { p++; return obj; }
                throw new JsonParseException("Expected ',' or '}'", p);
            }
        }

        private static JsonValue ParseArray(string s, ref int p, int depth)
        {
            var arr = JsonValue.NewArray();
            p++;
            SkipWs(s, ref p);
            if (p < s.Length && s[p] == ']') { p++; return arr; }
            while (true)
            {
                SkipWs(s, ref p);
                arr.Add(ParseValue(s, ref p, depth + 1));
                SkipWs(s, ref p);
                if (p >= s.Length) throw new JsonParseException("Unterminated array", p);
                if (s[p] == ',') { p++; continue; }
                if (s[p] == ']') { p++; return arr; }
                throw new JsonParseException("Expected ',' or ']'", p);
            }
        }

        private static string ParseString(string s, ref int p)
        {
            p++; // opening quote
            var sb = new StringBuilder();
            while (true)
            {
                if (p >= s.Length) throw new JsonParseException("Unterminated string", p);
                char c = s[p++];
                if (c == '"') return sb.ToString();
                if (c != '\\') { sb.Append(c); continue; }
                if (p >= s.Length) throw new JsonParseException("Unterminated escape", p);
                char e = s[p++];
                switch (e)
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
                        if (p + 4 > s.Length) throw new JsonParseException("Bad unicode escape", p);
                        int code;
                        if (!int.TryParse(s.Substring(p, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code))
                            throw new JsonParseException("Bad unicode escape", p);
                        sb.Append((char)code);
                        p += 4;
                        break;
                    default: throw new JsonParseException("Bad escape '\\" + e + "'", p - 1);
                }
            }
        }

        private static JsonValue ParseNumber(string s, ref int p)
        {
            int start = p;
            if (s[p] == '-') p++;
            while (p < s.Length && ((s[p] >= '0' && s[p] <= '9') || s[p] == '.' || s[p] == 'e' || s[p] == 'E' || s[p] == '+' || s[p] == '-')) p++;
            double d;
            if (!double.TryParse(s.Substring(start, p - start), NumberStyles.Float, CultureInfo.InvariantCulture, out d))
                throw new JsonParseException("Bad number", start);
            return JsonValue.From(d);
        }
    }

    public static class JsonWriter
    {
        public static string Write(JsonValue v)
        {
            var sb = new StringBuilder();
            WriteValue(sb, v);
            return sb.ToString();
        }

        private static void WriteValue(StringBuilder sb, JsonValue v)
        {
            if (v == null) { sb.Append("null"); return; }
            switch (v.Type)
            {
                case JsonType.Null: sb.Append("null"); break;
                case JsonType.Bool: sb.Append(v.AsBool() ? "true" : "false"); break;
                case JsonType.Number:
                    double d = v.AsNumber();
                    if (double.IsNaN(d) || double.IsInfinity(d)) sb.Append("null");
                    else if (Math.Abs(d - Math.Round(d)) < 1e-12 && Math.Abs(d) < 1e15) sb.Append(((long)Math.Round(d)).ToString(CultureInfo.InvariantCulture));
                    else sb.Append(d.ToString("R", CultureInfo.InvariantCulture));
                    break;
                case JsonType.String: WriteString(sb, v.AsString); break;
                case JsonType.Array:
                    sb.Append('[');
                    bool first = true;
                    foreach (var item in v.Items) { if (!first) sb.Append(','); first = false; WriteValue(sb, item); }
                    sb.Append(']');
                    break;
                case JsonType.Object:
                    sb.Append('{');
                    bool f = true;
                    foreach (var kv in v.Properties)
                    {
                        if (!f) sb.Append(',');
                        f = false;
                        WriteString(sb, kv.Key);
                        sb.Append(':');
                        WriteValue(sb, kv.Value);
                    }
                    sb.Append('}');
                    break;
            }
        }

        public static void WriteString(StringBuilder sb, string s)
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
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }
    }
}
